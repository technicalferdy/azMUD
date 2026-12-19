using System.Net.Http.Headers;
using System.Text.Json;

namespace AzMud.Mobile;

/// <summary>What the platform does for <see cref="AppUpdates"/>: Android's (the iOS app is updated by TestFlight).</summary>
public interface IAppInstaller
{
    /// <summary>The version installed (e.g. "0.1.1").</summary>
    string InstalledVersion { get; }

    /// <summary>Where downloaded updates are kept (the app's cache).</summary>
    string DownloadFolder { get; }

    /// <summary>Whether this app may ask Android to install an app (Android's "install unknown apps" switch for it).</summary>
    bool CanInstallPackages { get; }

    /// <summary>Opens Android's switch letting this app install apps.</summary>
    void OpenInstallPermission();

    /// <summary>Hands a downloaded APK to Android's installer (which asks the user to confirm).</summary>
    void Install(string apkFile);
}

/// <summary>A newer release: its version, its notes and its APK.</summary>
public sealed record AppUpdate(Version Version, string Tag, string Title, string Notes, string ApkUrl, string ApkName, long ApkSize);

/// <summary>
/// Updates from the project's GitHub releases (the touch app's test builds): the newest release that has an APK and a
/// version (from its tag, v0.1.2-test → 0.1.2) above the installed one. Downloads it into the app's cache with progress;
/// the platform installs it. Android only (<see cref="Platform"/> is null on iOS).
/// </summary>
public static class AppUpdates
{
    /// <summary>The releases asked for (public: read without signing in).</summary>
    public const string Repository = "technicalferdy/azMUD";

    /// <summary>The platform's installer, set by the app's head before the app starts (Android).</summary>
    public static IAppInstaller? Platform { get; set; }

    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("azMUD", "1.0"));
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return client;
    }

    /// <summary>The version in a tag or version name: its leading numbers (v0.1.2-test → 0.1.2), or null.</summary>
    public static Version? ParseVersion(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var digits = new string(text.TrimStart('v', 'V').TakeWhile(c => char.IsDigit(c) || c == '.').ToArray()).Trim('.');
        if (digits.Length == 0) return null;
        if (!digits.Contains('.')) digits += ".0";
        return Version.TryParse(digits, out var version) ? version : null;
    }

    /// <summary>The newest release above the installed version, or null (none, or no platform). Throws when GitHub can't be reached.</summary>
    public static async Task<AppUpdate?> CheckAsync(CancellationToken cancel = default)
    {
        if (Platform is null || ParseVersion(Platform.InstalledVersion) is not { } installed) return null;
        using var response = await Http.GetAsync($"https://api.github.com/repos/{Repository}/releases?per_page=20", cancel).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancel).ConfigureAwait(false);
        using var json = await JsonDocument.ParseAsync(stream, cancellationToken: cancel).ConfigureAwait(false);
        AppUpdate? best = null;
        foreach (var release in json.RootElement.EnumerateArray())
        {
            if (release.TryGetProperty("draft", out var draft) && draft.GetBoolean()) continue;
            var tag = release.GetProperty("tag_name").GetString() ?? "";
            if (ParseVersion(tag) is not { } version || version <= installed || best is not null && version <= best.Version) continue;
            foreach (var asset in release.GetProperty("assets").EnumerateArray())
            {
                var name = asset.GetProperty("name").GetString() ?? "";
                // The Galaxy Watch app (azMUD-wear-<version>.apk) shares the release; it is not the phone's.
                if (!name.EndsWith(".apk", StringComparison.OrdinalIgnoreCase) || IsWatchApk(name)) continue;
                best = new AppUpdate(version, tag,
                    release.TryGetProperty("name", out var title) && title.GetString() is { Length: > 0 } t ? t : tag,
                    release.TryGetProperty("body", out var body) ? body.GetString() ?? "" : "",
                    asset.GetProperty("browser_download_url").GetString() ?? "", name, asset.GetProperty("size").GetInt64());
                break;
            }
        }
        return best;
    }

    /// <summary>The Galaxy Watch (Wear OS) app's APK in a release: azMUD-wear-0.3.1.apk.</summary>
    public static bool IsWatchApk(string name) =>
        name.EndsWith(".apk", StringComparison.OrdinalIgnoreCase) && name.Contains("-wear", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The newest release with a Galaxy Watch APK above the watch's version (it says which it has when it connects), or
    /// null. Throws when GitHub can't be reached.
    /// </summary>
    public static async Task<AppUpdate?> CheckWatchAsync(Version watchVersion, CancellationToken cancel = default)
    {
        using var response = await Http.GetAsync($"https://api.github.com/repos/{Repository}/releases?per_page=20", cancel).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancel).ConfigureAwait(false);
        using var json = await JsonDocument.ParseAsync(stream, cancellationToken: cancel).ConfigureAwait(false);
        AppUpdate? best = null;
        foreach (var release in json.RootElement.EnumerateArray())
        {
            if (release.TryGetProperty("draft", out var draft) && draft.GetBoolean()) continue;
            var tag = release.GetProperty("tag_name").GetString() ?? "";
            if (ParseVersion(tag) is not { } version || version <= watchVersion || best is not null && version <= best.Version) continue;
            foreach (var asset in release.GetProperty("assets").EnumerateArray())
            {
                var name = asset.GetProperty("name").GetString() ?? "";
                if (!IsWatchApk(name)) continue;
                best = new AppUpdate(version, tag,
                    release.TryGetProperty("name", out var title) && title.GetString() is { Length: > 0 } t ? t : tag,
                    release.TryGetProperty("body", out var body) ? body.GetString() ?? "" : "",
                    asset.GetProperty("browser_download_url").GetString() ?? "", name, asset.GetProperty("size").GetInt64());
                break;
            }
        }
        return best;
    }

    /// <summary>Downloads an update's APK (progress from 0 to 1), and returns the file.</summary>
    public static async Task<string> DownloadAsync(AppUpdate update, IProgress<double> progress, CancellationToken cancel = default)
    {
        if (Platform is null) throw new InvalidOperationException("Updates are not available here.");
        var folder = Platform.DownloadFolder;
        Directory.CreateDirectory(folder);
        // Only the newest download is kept.
        foreach (var old in Directory.EnumerateFiles(folder, "*.apk"))
            try { File.Delete(old); }
            catch (IOException) { }
        var file = Path.Combine(folder, $"azMUD-{update.Version}.apk");
        using var response = await Http.GetAsync(update.ApkUrl, HttpCompletionOption.ResponseHeadersRead, cancel).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var total = response.Content.Headers.ContentLength ?? update.ApkSize;
        await using (var source = await response.Content.ReadAsStreamAsync(cancel).ConfigureAwait(false))
        await using (var target = File.Create(file))
        {
            var buffer = new byte[81920];
            long done = 0;
            int read;
            while ((read = await source.ReadAsync(buffer, cancel).ConfigureAwait(false)) > 0)
            {
                await target.WriteAsync(buffer.AsMemory(0, read), cancel).ConfigureAwait(false);
                done += read;
                if (total > 0) progress.Report(Math.Min(1, (double)done / total));
            }
        }
        progress.Report(1);
        return file;
    }
}
