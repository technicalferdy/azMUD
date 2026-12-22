using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AzMud.App.Updates;

/// <summary>A file attached to a release: its name, where to download it, its size and (when GitHub gives one) its SHA-256.</summary>
public sealed record ReleaseAsset(string Name, Uri DownloadUrl, long Size, string? Sha256);

/// <summary>A published release: its version, its page, its files, and its title and notes (what's new).</summary>
public sealed record GitHubRelease(ReleaseVersion Version, string Tag, Uri? Page, IReadOnlyList<ReleaseAsset> Assets,
    string Title = "", string Notes = "")
{
    public ReleaseAsset? Asset(string name) => Assets.FirstOrDefault(a => string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// The latest release of azMUD on GitHub (<c>GET /repos/{owner}/{repo}/releases/latest</c>: the newest release that is not
/// a draft or a pre-release). Anonymous requests: GitHub allows 60 an hour from one address, and azMUD makes one at
/// start-up and one every few hours.
/// </summary>
public static partial class GitHubReleases
{
    /// <summary>The repository azMUD's releases are published in (this fork's, which also holds the touch app's).</summary>
    public const string Repository = "technicalferdy/azMUD";

    public static Uri LatestUrl { get; } = new($"https://api.github.com/repos/{Repository}/releases/latest");

    public static Uri ListUrl { get; } = new($"https://api.github.com/repos/{Repository}/releases?per_page=30");

    /// <summary>A desktop package's name: <c>azMUD-&lt;version&gt;-&lt;macos|win|linux&gt;-&lt;arch&gt;.&lt;zip|tar.gz&gt;</c>.</summary>
    [GeneratedRegex(@"^azMUD-(?<v>\d+\.\d+\.\d+(?:\.\d+)?(?:-[0-9A-Za-z.]+)?)-(?:macos|win|linux)-[0-9a-z]+\.(?:zip|tar\.gz)$", RegexOptions.IgnoreCase)]
    private static partial Regex PackageName();

    /// <summary>
    /// The newest release that has a desktop package for this computer (<paramref name="target"/>'s name for it; any
    /// desktop package without one). The releases also hold the touch app's (tagged v0.1.x, with an APK and no desktop
    /// package), so the version comes from the package's name, not the tag. Null when there is none, or GitHub cannot
    /// be read; never throws for those; cancellation does throw.
    /// </summary>
    public static async Task<GitHubRelease?> NewestForAsync(HttpClient http, InstallTarget? target, CancellationToken cancel)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, ListUrl);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
        try
        {
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseContentRead, cancel).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return null;
            await using var body = await response.Content.ReadAsStreamAsync(cancel).ConfigureAwait(false);
            using var json = await JsonDocument.ParseAsync(body, cancellationToken: cancel).ConfigureAwait(false);
            return NewestFor(json.RootElement, target);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or IOException
                                       || (ex is TaskCanceledException && !cancel.IsCancellationRequested))
        {
            return null;
        }
    }

    /// <summary>The newest release in a list from the GitHub API with a desktop package for <paramref name="target"/>.</summary>
    public static GitHubRelease? NewestFor(JsonElement list, InstallTarget? target)
    {
        if (list.ValueKind != JsonValueKind.Array) return null;
        GitHubRelease? best = null;
        foreach (var release in list.EnumerateArray())
        {
            if (release.ValueKind != JsonValueKind.Object || Bool(release, "draft") || Bool(release, "prerelease")) continue;
            var assets = Assets(release);
            foreach (var asset in assets)
            {
                var match = PackageName().Match(asset.Name);
                if (!match.Success || ReleaseVersion.Parse(match.Groups["v"].Value) is not { } version) continue;
                if (target is not null && !string.Equals(asset.Name, target.AssetName(version), StringComparison.OrdinalIgnoreCase)) continue;
                if (best is not null && version <= best.Version) continue;
                Uri.TryCreate(Text(release, "html_url"), UriKind.Absolute, out var page);
                best = new GitHubRelease(version, Text(release, "tag_name") ?? "", page, assets,
                    Text(release, "name") ?? "", Text(release, "body") ?? "");
            }
        }
        return best;
    }

    /// <summary>The releases page, for a download by hand.</summary>
    public static Uri ReleasesPage { get; } = new($"https://github.com/{Repository}/releases");

    /// <summary>
    /// The latest release, or null when there is none to read: no network, GitHub unavailable, the repository private or
    /// without releases, a tag that is not a version. Never throws for those; cancellation does throw.
    /// </summary>
    public static async Task<GitHubRelease?> LatestAsync(HttpClient http, CancellationToken cancel)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, LatestUrl);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
        try
        {
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseContentRead, cancel).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return null;
            await using var body = await response.Content.ReadAsStreamAsync(cancel).ConfigureAwait(false);
            using var json = await JsonDocument.ParseAsync(body, cancellationToken: cancel).ConfigureAwait(false);
            return Parse(json.RootElement);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or IOException
                                       || (ex is TaskCanceledException && !cancel.IsCancellationRequested))
        {
            return null; // offline, refused, timed out (HttpClient.Timeout), unreadable
        }
    }

    /// <summary>A release from the GitHub API's JSON; null for a draft, a pre-release or a tag that is not a version.</summary>
    public static GitHubRelease? Parse(JsonElement release)
    {
        if (release.ValueKind != JsonValueKind.Object) return null;
        if (Bool(release, "draft") || Bool(release, "prerelease")) return null;
        var tag = Text(release, "tag_name");
        if (ReleaseVersion.Parse(tag) is not { IsPrerelease: false } version) return null;
        Uri.TryCreate(Text(release, "html_url"), UriKind.Absolute, out var page);
        return new GitHubRelease(version, tag!, page, Assets(release), Text(release, "name") ?? "", Text(release, "body") ?? "");
    }

    private static List<ReleaseAsset> Assets(JsonElement release)
    {
        var assets = new List<ReleaseAsset>();
        if (release.TryGetProperty("assets", out var list) && list.ValueKind == JsonValueKind.Array)
        {
            foreach (var a in list.EnumerateArray())
            {
                var name = Text(a, "name");
                if (name is null || !Uri.TryCreate(Text(a, "browser_download_url"), UriKind.Absolute, out var url)) continue;
                if (url.Scheme != Uri.UriSchemeHttps) continue;
                var size = a.TryGetProperty("size", out var s) && s.TryGetInt64(out var n) ? n : 0;
                // GitHub's digest: "sha256:<hex>" (assets uploaded since mid-2025).
                var digest = Text(a, "digest");
                var sha = digest is not null && digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) ? digest[7..].ToLowerInvariant() : null;
                assets.Add(new ReleaseAsset(name, url, size, sha));
            }
        }
        return assets;
    }

    private static string? Text(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static bool Bool(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
}
