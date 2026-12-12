using System.Formats.Tar;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AzMud.App.Preferences;
using AzMud.App.Tests.Support;
using AzMud.App.Updates;
using AzMud.App.Views;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;

namespace AzMud.App.Tests;

/// <summary>
/// Updates (the <c>AutoUpdate</c> preference): reading GitHub's latest release, downloading and checking the package for
/// this install, unpacking it beside the install and swapping it in at exit. Nothing fails loudly: no network, a private
/// repository or a bad download only wait for the next check.
/// </summary>
public sealed class UpdaterTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("azmud-update-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); }
        catch (IOException) { }
    }

    // ------------------------------------------------------------------ versions and releases

    [Theory]
    [InlineData("v0.2.15", "0.2.14", 1)]
    [InlineData("0.2.15", "0.2.15", 0)]
    [InlineData("0.2.16-alpha.0.3", "0.2.15", 1)]
    [InlineData("0.2.16-alpha.0.3", "0.2.16", -1)]
    [InlineData("0.2.16-alpha.0.10", "0.2.16-alpha.0.9", 1)]
    [InlineData("1.0.0+abc", "0.99.99", 1)]
    [InlineData("0.10.0", "0.9.0", 1)]
    public void Versions_compare_as_semantic_versions(string a, string b, int sign)
    {
        Assert.Equal(sign, Math.Sign(ReleaseVersion.Parse(a)!.Value.CompareTo(ReleaseVersion.Parse(b)!.Value)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("v1.2")]
    [InlineData("1.2.x")]
    [InlineData("1.2.3-")]
    public void Not_a_version(string text) => Assert.Null(ReleaseVersion.Parse(text));

    [Fact]
    public void A_release_is_read_from_GitHubs_JSON()
    {
        var release = GitHubReleases.Parse(Json(ReleaseJson("v0.3.0", ("azMUD-0.3.0-linux-x64.tar.gz", "https://example.com/a.tgz", "sha256:ABC")))!.Value)!;
        Assert.Equal(ReleaseVersion.Parse("0.3.0"), release.Version);
        var asset = release.Asset("azMUD-0.3.0-linux-x64.tar.gz")!;
        Assert.Equal("abc", asset.Sha256);
        Assert.Equal(new Uri("https://example.com/a.tgz"), asset.DownloadUrl);
        Assert.Equal(new Uri("https://github.com/peter-dolkens/azMUD/releases/tag/v0.3.0"), release.Page);

        Assert.Null(GitHubReleases.Parse(Json(ReleaseJson("v0.3.0", prerelease: true))!.Value));
        Assert.Null(GitHubReleases.Parse(Json(ReleaseJson("nightly"))!.Value));
        // Only https downloads.
        Assert.Empty(GitHubReleases.Parse(Json(ReleaseJson("v0.3.0", ("x.zip", "http://example.com/x.zip", null)))!.Value)!.Assets);
    }

    [Fact]
    public async Task No_release_when_GitHub_says_no_or_cannot_be_reached()
    {
        using var notFound = new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound))); // a private repository
        Assert.Null(await GitHubReleases.LatestAsync(notFound, CancellationToken.None));
        using var offline = new HttpClient(new StubHandler(_ => throw new HttpRequestException("no network")));
        Assert.Null(await GitHubReleases.LatestAsync(offline, CancellationToken.None));
        using var garbage = new HttpClient(new StubHandler(_ => Ok("not json")));
        Assert.Null(await GitHubReleases.LatestAsync(garbage, CancellationToken.None));
        using var ok = new HttpClient(new StubHandler(_ => Ok(ReleaseJson("v9.9.9"))));
        Assert.Equal(ReleaseVersion.Parse("9.9.9"), (await GitHubReleases.LatestAsync(ok, CancellationToken.None))!.Version);
    }

    // ------------------------------------------------------------------ the install

    [Fact]
    public void The_newest_desktop_package_is_found_among_the_touch_apps_releases()
    {
        // The fork's releases: touch-app ones (v0.1.x, an APK only) and desktop ones (packages named with their version).
        var list = "[" + string.Join(",",
            ReleaseJson("v0.1.4.1-sht-is-bananas", ("com.azmud.android-Signed.apk", "https://example.com/a.apk", null)),
            ReleaseJson("v0.2.3", ("azMUD-0.2.3-linux-x64.tar.gz", "https://example.com/3.tar.gz", null), ("azMUD-0.2.3-win-x64.zip", "https://example.com/3.zip", null)),
            ReleaseJson("v0.2.4", ("azMUD-0.2.4-win-x64.zip", "https://example.com/4.zip", null))) + "]";
        var linux = new InstallTarget(UpdatePlatform.Linux, "/opt/azmud", "x64", "azmud");
        var windows = new InstallTarget(UpdatePlatform.Windows, @"C:\azMUD", "x64", "azMUD.exe");
        Assert.Equal("0.2.3", GitHubReleases.NewestFor(Json(list)!.Value, linux)?.Version.ToString());
        Assert.Equal("0.2.4", GitHubReleases.NewestFor(Json(list)!.Value, windows)?.Version.ToString());
        Assert.Null(GitHubReleases.NewestFor(Json("[" + ReleaseJson("v0.1.4.1-sht-is-bananas", ("com.azmud.android-Signed.apk", "https://example.com/a.apk", null)) + "]")!.Value, linux));
    }

    [Fact]
    public void Each_platform_downloads_its_own_package()
    {
        var v = ReleaseVersion.Parse("0.3.0")!.Value;
        Assert.Equal("azMUD-0.3.0-macos-universal.zip", new InstallTarget(UpdatePlatform.MacOS, "/Applications/azMUD.app", "universal", "azMUD").AssetName(v));
        Assert.Equal("azMUD-0.3.0-macos-arm64.zip", new InstallTarget(UpdatePlatform.MacOS, "/Applications/azMUD.app", "arm64", "azMUD").AssetName(v));
        Assert.Equal("azMUD-0.3.0-win-x64.zip", new InstallTarget(UpdatePlatform.Windows, @"C:\azMUD", "x64", "azMUD.exe").AssetName(v));
        Assert.Equal("azMUD-0.3.0-linux-arm64.tar.gz", new InstallTarget(UpdatePlatform.Linux, "/opt/azmud", "arm64", "azmud").AssetName(v));
        // Unpacked beside the install, under a name that is not an .app.
        var app = Path.Combine(_dir, "Applications", "azMUD.app");
        Assert.Equal(Path.Combine(_dir, "Applications", ".azMUD.app.update"), new InstallTarget(UpdatePlatform.MacOS, app, "arm64", "azMUD").Staging);
    }

    [Fact]
    public async Task A_Linux_package_is_unpacked_beside_the_install_and_swapped_in_at_exit()
    {
        var target = LinuxInstall("0.2.15");
        var archive = Path.Combine(_dir, "pkg.tar.gz");
        File.WriteAllBytes(archive, LinuxPackage("0.3.0"));
        Assert.Null(target.CannotInstallReason());

        await target.UnpackAsync(archive, ReleaseVersion.Parse("0.3.0")!.Value, CancellationToken.None);
        Assert.Equal(ReleaseVersion.Parse("0.3.0"), target.StagedVersion());
        Assert.Equal("0.2.15", File.ReadAllText(Path.Combine(target.Root, "azmud"))); // the install is untouched until exit

        Assert.True(target.InstallOnExit(relaunch: false));
        Assert.Equal("0.3.0", File.ReadAllText(Path.Combine(target.Root, "azmud")));
        Assert.True(File.Exists(Path.Combine(target.Root, "lib", "AzMud.App.dll")));
        Assert.False(Directory.Exists(target.Staging));
        if (!OperatingSystem.IsWindows())
            Assert.True(File.GetUnixFileMode(Path.Combine(target.Root, "azmud")).HasFlag(UnixFileMode.UserExecute)); // still runnable
    }

    [Fact]
    public async Task A_Windows_package_is_unpacked_from_its_folder()
    {
        var root = Path.Combine(_dir, "azMUD-0.2.15-win-x64");
        Directory.CreateDirectory(root);
        var target = new InstallTarget(UpdatePlatform.Windows, root, "x64", "azMUD.exe");
        var archive = Path.Combine(_dir, "pkg.zip");
        using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create))
        {
            using (var w = new StreamWriter(zip.CreateEntry("azMUD-0.3.0-win-x64/azMUD.exe").Open())) w.Write("new");
            zip.CreateEntry("azMUD-0.3.0-win-x64/AzMud.App.dll").Open().Dispose();
        }
        await target.UnpackAsync(archive, ReleaseVersion.Parse("0.3.0")!.Value, CancellationToken.None);
        Assert.Equal(ReleaseVersion.Parse("0.3.0"), target.StagedVersion());
        Assert.True(File.Exists(Path.Combine(target.Staging, "ready", "azMUD.exe")));
    }

    [Fact]
    public async Task A_macOS_package_is_unpacked_with_ditto_and_the_bundle_is_swapped_with_its_signature_intact()
    {
        if (!OperatingSystem.IsMacOS()) return; // ditto and codesign are macOS's
        // The installed bundle, and a newer one zipped as package-macos.sh does (ditto -c -k --sequesterRsrc --keepParent).
        var root = Path.Combine(_dir, "Applications", "azMUD.app");
        MakeBundle(root, "old");
        var newer = Path.Combine(_dir, "build", "azMUD.app");
        MakeBundle(newer, "new");
        Run("/usr/bin/codesign", "-s", "-", "--force", newer);
        var archive = Path.Combine(_dir, "azMUD-0.3.0-macos-arm64.zip");
        Run("/usr/bin/ditto", "-c", "-k", "--sequesterRsrc", "--keepParent", newer, archive);

        var target = new InstallTarget(UpdatePlatform.MacOS, root, "arm64", "azMUD");
        await target.UnpackAsync(archive, ReleaseVersion.Parse("0.3.0")!.Value, CancellationToken.None);
        Assert.Equal(ReleaseVersion.Parse("0.3.0"), target.StagedVersion());
        Assert.DoesNotContain(Directory.GetDirectories(Path.GetDirectoryName(root)!, "*.app"), d => d != root); // no second .app beside it

        Assert.True(target.InstallOnExit(relaunch: false));
        Assert.Equal("new", File.ReadAllText(Path.Combine(root, "Contents", "Resources", "version.txt")));
        Run("/usr/bin/codesign", "--verify", "--deep", "--strict", root); // throws when the signature did not survive
    }

    private static void MakeBundle(string app, string version)
    {
        Directory.CreateDirectory(Path.Combine(app, "Contents", "MacOS"));
        Directory.CreateDirectory(Path.Combine(app, "Contents", "Resources"));
        File.Copy("/bin/echo", Path.Combine(app, "Contents", "MacOS", "azMUD"));
        File.WriteAllText(Path.Combine(app, "Contents", "Resources", "version.txt"), version);
        File.WriteAllText(Path.Combine(app, "Contents", "Info.plist"),
            "<?xml version=\"1.0\" encoding=\"UTF-8\"?><plist version=\"1.0\"><dict><key>CFBundleExecutable</key><string>azMUD</string>" +
            "<key>CFBundleIdentifier</key><string>test.azmud.update</string><key>CFBundlePackageType</key><string>APPL</string></dict></plist>");
    }

    private static void Run(string program, params string[] args)
    {
        var start = new System.Diagnostics.ProcessStartInfo(program) { UseShellExecute = false, RedirectStandardError = true };
        foreach (var a in args) start.ArgumentList.Add(a);
        using var p = System.Diagnostics.Process.Start(start)!;
        var error = p.StandardError.ReadToEnd();
        p.WaitForExit();
        Assert.True(p.ExitCode == 0, $"{Path.GetFileName(program)} failed: {error}");
    }

    [Fact]
    public async Task A_package_without_azMUD_in_it_is_refused()
    {
        var target = LinuxInstall("0.2.15");
        var archive = Path.Combine(_dir, "pkg.tar.gz");
        File.WriteAllBytes(archive, TarGz(("something/else.txt", "x")));
        await Assert.ThrowsAsync<InvalidDataException>(() => target.UnpackAsync(archive, ReleaseVersion.Parse("0.3.0")!.Value, CancellationToken.None));
        Assert.Null(target.StagedVersion());
        Assert.False(target.InstallOnExit(relaunch: false));
    }

    // ------------------------------------------------------------------ the updater

    [Fact]
    public async Task A_newer_release_is_downloaded_checked_and_ready_to_install()
    {
        var package = LinuxPackage("0.3.0");
        var target = LinuxInstall("0.2.15");
        using var http = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(package) });
        using var updater = Updater("0.2.15", target, http, Release("0.3.0", Sha(package)));
        var ready = 0;
        updater.ReadyToInstall += (_, _) => ready++;

        await updater.CheckAsync(manual: false);
        Assert.Equal(UpdateState.Ready, updater.State);
        Assert.Equal(ReleaseVersion.Parse("0.3.0"), updater.ReadyVersion);
        Assert.Equal(1, ready);
        Assert.Contains("0.3.0 is ready", updater.StatusText, StringComparison.Ordinal);

        Assert.True(updater.InstallOnExit());
        Assert.Equal("0.3.0", File.ReadAllText(Path.Combine(target.Root, "azmud")));
    }

    [Fact]
    public async Task A_download_that_does_not_match_GitHubs_checksum_is_thrown_away()
    {
        var target = LinuxInstall("0.2.15");
        using var http = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(LinuxPackage("0.3.0")) });
        using var updater = Updater("0.2.15", target, http, Release("0.3.0", new string('0', 64)));
        await updater.CheckAsync(manual: false);
        Assert.Equal(UpdateState.Failed, updater.State);
        Assert.Contains("checksum", updater.StatusText, StringComparison.Ordinal);
        Assert.Null(target.StagedVersion());
        Assert.False(updater.InstallOnExit());
    }

    [Fact]
    public async Task Up_to_date_unreachable_or_switched_off_changes_nothing()
    {
        var target = LinuxInstall("0.2.15");
        using var http = new StubHandler(_ => throw new InvalidOperationException("no download expected"));

        using (var same = Updater("0.2.15", target, http, Release("0.2.15", null)))
        {
            await same.CheckAsync(manual: false);
            Assert.Equal(UpdateState.UpToDate, same.State);
        }
        using (var offline = Updater("0.2.15", target, http, null))
        {
            await offline.CheckAsync(manual: false);
            Assert.Equal(UpdateState.Failed, offline.State);
            Assert.Contains("try again later", offline.StatusText, StringComparison.Ordinal);
        }
        using (var off = Updater("0.2.15", target, http, Release("0.3.0", null), UpdateMode.Off))
        {
            await off.CheckAsync(manual: false); // the timer's check: nothing while Off
            Assert.Equal(UpdateState.Idle, off.State);
        }
        Assert.Null(target.StagedVersion());
    }

    [Fact]
    public async Task Development_builds_and_dev_runs_do_not_update_themselves()
    {
        using var http = new StubHandler(_ => throw new InvalidOperationException("no request expected"));
        using var dev = Updater("0.2.16-alpha.0.3", LinuxInstall("x"), http, Release("0.3.0", null));
        await dev.CheckAsync(manual: true);
        Assert.Equal(UpdateState.Unavailable, dev.State);
        using var bin = new AppUpdater(() => UpdateMode.OnExit, ReleaseVersion.Parse("0.2.15"), target: null, http, (_, _) => Task.FromResult<GitHubRelease?>(null));
        Assert.Equal(UpdateState.Unavailable, bin.State);
    }

    [Fact]
    public async Task A_release_already_unpacked_is_ready_at_the_next_start_and_cleared_once_installed()
    {
        var target = LinuxInstall("0.2.15");
        var archive = Path.Combine(_dir, "pkg.tar.gz");
        File.WriteAllBytes(archive, LinuxPackage("0.3.0"));
        await target.UnpackAsync(archive, ReleaseVersion.Parse("0.3.0")!.Value, CancellationToken.None);
        using var http = new StubHandler(_ => throw new InvalidOperationException("no request expected"));

        using (var next = Updater("0.2.15", target, http, null))
            Assert.Equal(UpdateState.Ready, next.State); // azMUD crashed before it could install: it installs at this exit

        using (var updated = Updater("0.3.0", target, http, null))
            Assert.Equal(UpdateState.Idle, updated.State);
        // Already this version: the leftovers go, in the background.
        for (var i = 0; i < 100 && Directory.Exists(target.Staging); i++) await Task.Delay(20, TestContext.Current.CancellationToken);
        Assert.False(Directory.Exists(target.Staging));
    }

    // ------------------------------------------------------------------ preference and prompt

    [AvaloniaFact]
    public async Task The_Updates_preference_is_on_by_default_and_installs_at_exit()
    {
        await using var h = TransportHarness.Create();
        var d = h.ViewModel.Prefs.Definition(PreferenceCatalog.AutoUpdateId);
        Assert.Equal(("User Interface", "Updates"), (d.Category, d.Page));
        Assert.Equal(["ask", "exit", "notify", "now", "off"], d.Choices.Select(c => c.Value));
        Assert.Equal(UpdateMode.Ask, PreferenceCatalog.UpdateModeOf(h.ViewModel.Prefs.Get(PreferenceCatalog.AutoUpdateId, null)));
        Assert.Equal(UpdateMode.OnExit, PreferenceCatalog.UpdateModeOf("exit"));
        Assert.Equal(UpdateMode.Off, PreferenceCatalog.UpdateModeOf("off"));
        Assert.Equal(UpdateMode.Notify, PreferenceCatalog.UpdateModeOf("notify"));
        Assert.Equal(UpdateMode.Now, PreferenceCatalog.UpdateModeOf("now"));
    }

    [AvaloniaFact]
    public async Task The_update_prompt_answers_Restart_Now_or_When_I_Quit()
    {
        var owner = new Window();
        owner.Show();
        foreach (var (button, expected) in new[] { ("RestartButton", true), ("LaterButton", false) })
        {
            var ask = UpdateReadyWindow.AskAsync(owner, "0.3.0", new Uri("https://example.com/notes"));
            Ui.Drain();
            var prompt = owner.OwnedWindows.OfType<UpdateReadyWindow>().Single();
            Assert.Equal("azMUD 0.3.0 is ready to install", prompt.FindControl<TextBlock>("Heading")!.Text);
            using (var frame = prompt.CaptureRenderedFrame()) TestShots.Save(frame!, "update-ready.png");
            prompt.FindControl<Button>(button)!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Ui.Drain();
            Assert.Equal(expected, await ask);
        }
        owner.Close();
    }

    // ------------------------------------------------------------------ helpers

    private InstallTarget LinuxInstall(string version)
    {
        var root = Path.Combine(_dir, "opt", "azmud");
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "azmud"), version);
        return new InstallTarget(UpdatePlatform.Linux, root, "x64", "azmud");
    }

    private static AppUpdater Updater(string current, InstallTarget target, HttpMessageHandler http, GitHubRelease? release,
        UpdateMode mode = UpdateMode.OnExit) =>
        new(() => mode, ReleaseVersion.Parse(current), target, http, (_, _) => Task.FromResult(release));

    private static GitHubRelease Release(string version, string? sha)
    {
        var v = ReleaseVersion.Parse(version)!.Value;
        return new GitHubRelease(v, "v" + version, new Uri("https://example.com/release"),
            [new ReleaseAsset($"azMUD-{version}-linux-x64.tar.gz", new Uri("https://example.com/pkg"), 0, sha)]);
    }

    /// <summary>A package as package-linux.sh makes it: azMUD-&lt;v&gt;-linux-x64/app/azmud (executable) and more.</summary>
    private static byte[] LinuxPackage(string version) =>
        TarGz(($"azMUD-{version}-linux-x64/app/azmud", version), ($"azMUD-{version}-linux-x64/app/lib/AzMud.App.dll", "dll"),
            ($"azMUD-{version}-linux-x64/install.sh", "#!/bin/sh"));

    private static byte[] TarGz(params (string Path, string Text)[] files)
    {
        using var ms = new MemoryStream();
        using (var gzip = new GZipStream(ms, CompressionLevel.Fastest, leaveOpen: true))
        using (var tar = new TarWriter(gzip, TarEntryFormat.Pax))
        {
            foreach (var (path, text) in files)
            {
                var entry = new PaxTarEntry(TarEntryType.RegularFile, path)
                {
                    Mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.OtherRead,
                    DataStream = new MemoryStream(Encoding.UTF8.GetBytes(text)),
                };
                tar.WriteEntry(entry);
            }
        }
        return ms.ToArray();
    }

    private static string Sha(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));

    private static string ReleaseJson(string tag, params (string Name, string Url, string? Digest)[] assets) => ReleaseJson(tag, false, assets);

    private static string ReleaseJson(string tag, bool prerelease, params (string Name, string Url, string? Digest)[] assets) =>
        JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["tag_name"] = tag,
            ["draft"] = false,
            ["prerelease"] = prerelease,
            ["html_url"] = $"https://github.com/peter-dolkens/azMUD/releases/tag/{tag}",
            ["assets"] = assets.Select(a => new Dictionary<string, object?>
            {
                ["name"] = a.Name, ["browser_download_url"] = a.Url, ["size"] = 10, ["digest"] = a.Digest,
            }).ToList(),
        });

    private static JsonElement? Json(string text) => JsonDocument.Parse(text).RootElement;

    private static HttpResponseMessage Ok(string json) => new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }
}
