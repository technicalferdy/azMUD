using System.Net.Http.Headers;
using System.Security.Cryptography;

namespace AzMud.App.Updates;

/// <summary>What azMUD does with a newer release (the <c>AutoUpdate</c> preference).</summary>
public enum UpdateMode
{
    /// <summary>Does not check (Help › Check for Updates… still does).</summary>
    Off,

    /// <summary>
    /// Checks, and when there is a newer release says so with its notes (what's new): Update Now downloads it and restarts
    /// azMUD to install it; Later leaves it until the next start (the default).
    /// </summary>
    Ask,

    /// <summary>Downloads in the background while azMUD runs; installs as azMUD quits (the default).</summary>
    OnExit,

    /// <summary>Downloads in the background, then asks: restart now, or install as azMUD quits.</summary>
    Notify,

    /// <summary>Downloads in the background, then restarts azMUD to install it.</summary>
    Now,
}

/// <summary>Where the updater is.</summary>
public enum UpdateState
{
    Idle,
    Checking,
    UpToDate,

    /// <summary>A newer release was found and offered (<see cref="AppUpdater.UpdateAvailable"/>); nothing is downloaded yet.</summary>
    Available,

    Downloading,

    /// <summary>A newer release is unpacked beside the install: it goes in when azMUD exits.</summary>
    Ready,

    /// <summary>The last check or download failed (no network, GitHub unavailable): the next check tries again.</summary>
    Failed,

    /// <summary>This copy cannot update itself (a development build, an install folder it cannot write).</summary>
    Unavailable,
}

/// <summary>
/// azMUD's updater. It runs only inside azMUD, while azMUD runs: no service, agent or scheduled task. It checks GitHub's
/// latest release a while after start-up and every <c>every</c> after that, off the UI thread and with time limits, so
/// it never slows start-up, and any failure only waits for the next check. A newer release's package is downloaded
/// (checked against GitHub's SHA-256), unpacked beside the install and put in place when azMUD exits
/// (<see cref="InstallTarget"/>). <see cref="ReadyToInstall"/> tells the app, which asks (Notify) or restarts (Now).
/// </summary>
public sealed class AppUpdater : IDisposable
{
    private readonly Func<UpdateMode> _mode;
    private readonly ReleaseVersion? _current;
    private readonly InstallTarget? _target;
    private readonly HttpClient _http;
    private readonly Func<HttpClient, CancellationToken, Task<GitHubRelease?>> _latest;
    private readonly SemaphoreSlim _busy = new(1, 1);
    private readonly CancellationTokenSource _stop = new();
    private Timer? _timer;

    /// <param name="mode">The <c>AutoUpdate</c> preference, read at each check.</param>
    /// <param name="current">This build's version (null: unknown).</param>
    /// <param name="target">This install (null: not one a release can replace).</param>
    /// <param name="handler">The HTTP handler (tests); the default one otherwise.</param>
    /// <param name="latest">Reads the latest release (tests); GitHub's otherwise.</param>
    public AppUpdater(Func<UpdateMode> mode, ReleaseVersion? current, InstallTarget? target, HttpMessageHandler? handler = null,
        Func<HttpClient, CancellationToken, Task<GitHubRelease?>>? latest = null)
    {
        _mode = mode;
        _current = current;
        _target = target;
        _http = handler is null ? new HttpClient() : new HttpClient(handler, disposeHandler: false);
        _http.Timeout = Timeout.InfiniteTimeSpan; // each request has its own limit (CancelAfter)
        _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("azMUD", current?.ToString() ?? "0"));
        // The newest release with a package for this computer (the fork's releases also hold the touch app's).
        _latest = latest ?? ((http, cancel) => GitHubReleases.NewestForAsync(http, target, cancel));

        if (current is null or { IsPrerelease: true })
            Unavailable("This is a development build: it does not update itself.");
        else if (target is null)
            Unavailable("azMUD is not running from an installed copy, so it does not update itself.");
        else if (target.StagedVersion() is { } staged)
        {
            if (staged > current.Value) MarkReady(staged, null);
            else _ = Task.Run(target.ClearStaging); // what this build was updated from, or older: off the start-up path
        }
    }

    /// <summary>The updater for this copy of azMUD: its version and install.</summary>
    public static AppUpdater CreateDefault(Func<UpdateMode> mode) =>
        new(mode, ReleaseVersion.Parse(Services.AppInfo.Version), InstallTarget.Detect());

    public UpdateState State { get; private set; } = UpdateState.Idle;

    /// <summary>What the updater last found, for Help › Check for Updates….</summary>
    public string StatusText { get; private set; } = "azMUD has not checked for updates yet.";

    /// <summary>The release unpacked and ready to install, once <see cref="State"/> is <see cref="UpdateState.Ready"/>.</summary>
    public ReleaseVersion? ReadyVersion { get; private set; }

    /// <summary>The ready release's page (its notes), when known.</summary>
    public Uri? ReadyPage { get; private set; }

    /// <summary>Installing at exit should start azMUD again (Restart Now, or the Now mode).</summary>
    public bool RelaunchAfterInstall { get; set; }

    /// <summary>A newer release is ready to install. Raised on a thread-pool thread.</summary>
    public event EventHandler? ReadyToInstall;

    /// <summary>
    /// A newer release was found and is offered (the Ask mode, or Help › Check for Updates…): the app shows it with its
    /// notes, and <see cref="InstallAsync"/> gets it. Raised on a thread-pool thread.
    /// </summary>
    public event EventHandler<GitHubRelease>? UpdateAvailable;

    /// <summary>The release last offered (<see cref="UpdateState.Available"/>).</summary>
    public GitHubRelease? Available { get; private set; }

    /// <summary>Checks after <paramref name="first"/> and then every <paramref name="every"/>, while the mode is not Off.</summary>
    public void Start(TimeSpan first, TimeSpan every)
    {
        if (State == UpdateState.Unavailable) return;
        _timer?.Dispose();
        _timer = new Timer(_ =>
        {
            if (_mode() != UpdateMode.Off) _ = CheckAsync(manual: false);
        }, null, first, every);
    }

    /// <summary>
    /// Checks for a newer release and downloads it (automatic checks only when the mode is not Off; Help › Check for
    /// Updates… always). Never throws: the outcome is <see cref="State"/> and <see cref="StatusText"/>.
    /// </summary>
    public async Task CheckAsync(bool manual)
    {
        if (State is UpdateState.Unavailable or UpdateState.Ready) return;
        if (!manual && _mode() == UpdateMode.Off) return;
        if (!await _busy.WaitAsync(0).ConfigureAwait(false)) return; // a check is already running
        try
        {
            await CheckCoreAsync(manual).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            // Nothing may escape a background check: it waits for the next one.
            Set(UpdateState.Failed, $"The update could not be downloaded: {ex.Message}");
        }
        finally
        {
            _busy.Release();
        }
    }

    private async Task CheckCoreAsync(bool manual)
    {
        var target = _target!;
        Set(UpdateState.Checking, "Checking for updates…");
        GitHubRelease? release;
        using (var check = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token))
        {
            check.CancelAfter(TimeSpan.FromSeconds(20));
            release = await _latest(_http, check.Token).ConfigureAwait(false);
        }
        if (release is null)
        {
            Set(UpdateState.Failed, "azMUD could not reach GitHub to check for updates. It will try again later.");
            return;
        }
        if (release.Version <= _current!.Value)
        {
            Set(UpdateState.UpToDate, $"azMUD {_current} is the latest version.");
            return;
        }
        if (release.Asset(target.AssetName(release.Version)) is not { } asset)
        {
            Set(UpdateState.Failed, $"azMUD {release.Version} has no package for this computer yet.");
            return;
        }
        if (target.CannotInstallReason() is { } reason)
        {
            Unavailable($"azMUD {release.Version} is available. {reason} Download it from {release.Page ?? GitHubReleases.ReleasesPage}.");
            return;
        }

        if (manual || _mode() == UpdateMode.Ask)
        {
            // Offered first: nothing is downloaded until the user says Update Now.
            Available = release;
            Set(UpdateState.Available, $"azMUD {release.Version} is available.");
            UpdateAvailable?.Invoke(this, release);
            return;
        }
        await StageAsync(release, asset).ConfigureAwait(false);
        ReadyToInstall?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Update Now: downloads the offered <paramref name="release"/>, checks it and unpacks it beside the install, ready
    /// to go in as azMUD exits (the caller then restarts azMUD). False when it could not (<see cref="StatusText"/> says why).
    /// </summary>
    public async Task<bool> InstallAsync(GitHubRelease release)
    {
        if (State == UpdateState.Ready) return true;
        if (_target is not { } target || release.Asset(target.AssetName(release.Version)) is not { } asset) return false;
        await _busy.WaitAsync().ConfigureAwait(false);
        try
        {
            await StageAsync(release, asset).ConfigureAwait(false);
            return State == UpdateState.Ready;
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception ex)
        {
            Set(UpdateState.Failed, $"The update could not be downloaded: {ex.Message}");
            return false;
        }
        finally
        {
            _busy.Release();
        }
    }

    private async Task StageAsync(GitHubRelease release, ReleaseAsset asset)
    {
        var target = _target!;
        Set(UpdateState.Downloading, $"Downloading azMUD {release.Version}…");
        Directory.CreateDirectory(target.Staging);
        var archive = Path.Combine(target.Staging, asset.Name);
        using (var download = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token))
        {
            download.CancelAfter(TimeSpan.FromMinutes(30));
            await DownloadAsync(asset, archive, download.Token).ConfigureAwait(false);
            await target.UnpackAsync(archive, release.Version, download.Token).ConfigureAwait(false);
        }
        MarkReady(release.Version, release.Page);
    }

    private async Task DownloadAsync(ReleaseAsset asset, string path, CancellationToken cancel)
    {
        using var response = await _http.GetAsync(asset.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, cancel).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        using var sha = SHA256.Create();
        await using (var body = await response.Content.ReadAsStreamAsync(cancel).ConfigureAwait(false))
        await using (var file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
        {
            var buffer = new byte[81920];
            int read;
            while ((read = await body.ReadAsync(buffer, cancel).ConfigureAwait(false)) > 0)
            {
                sha.TransformBlock(buffer, 0, read, null, 0);
                await file.WriteAsync(buffer.AsMemory(0, read), cancel).ConfigureAwait(false);
            }
        }
        sha.TransformFinalBlock([], 0, 0);
        var actual = Convert.ToHexStringLower(sha.Hash!);
        if (asset.Sha256 is { } expected && !string.Equals(expected, actual, StringComparison.OrdinalIgnoreCase))
        {
            File.Delete(path);
            throw new InvalidDataException($"{asset.Name} did not match GitHub's checksum.");
        }
    }

    /// <summary>
    /// As azMUD exits: puts a ready release in place (unless updates were turned Off after it downloaded and azMUD is not
    /// restarting for it), starting azMUD again when <see cref="RelaunchAfterInstall"/>. False when nothing was installed.
    /// </summary>
    public bool InstallOnExit()
    {
        _stop.Cancel();
        if (State != UpdateState.Ready || _target is null) return false;
        if (_mode() == UpdateMode.Off && !RelaunchAfterInstall) return false;
        return _target.InstallOnExit(RelaunchAfterInstall);
    }

    private void MarkReady(ReleaseVersion version, Uri? page)
    {
        ReadyVersion = version;
        ReadyPage = page;
        Set(UpdateState.Ready, $"azMUD {version} is ready. It installs when azMUD quits.");
    }

    private void Unavailable(string why) => Set(UpdateState.Unavailable, why);

    private void Set(UpdateState state, string text)
    {
        State = state;
        StatusText = text;
    }

    public void Dispose()
    {
        _stop.Cancel();
        _timer?.Dispose();
        _http.Dispose();
    }
}
