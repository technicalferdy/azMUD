using System.Net.Http.Headers;
using System.Text.Json.Nodes;

namespace AzMud.Mobile.LevelUp;

/// <summary>
/// Shattered Archive's levelling areas (the site's autopilot catalog, read without signing in): each area's route as
/// single steps, the path to its start, and the monsters worth fighting there. Downloaded on request (Level Up › Get areas
/// from Shattered Archive) and kept on the device, so Level Up works without the site afterwards.
/// </summary>
public static class LevelUpCatalog
{
    public const string Site = "https://shatteredarchive.com";

    private static string FilePath => Path.Combine(MobilePaths.Home, "levelup", "shatteredarchive.json");

    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("azMUD", "1.0"));
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        return client;
    }

    /// <summary>When the kept copy was downloaded, or null for none.</summary>
    public static DateTime? Downloaded => File.Exists(FilePath) ? File.GetLastWriteTime(FilePath) : null;

    /// <summary>The areas this build ships with (build/mobile.sh map-fetch), used until they are updated on the device.</summary>
    private const string BundledResource = "preset/levelup-areas.json";

    /// <summary>The areas from the kept copy (the shipped one before the first update).</summary>
    public static List<LevelUpArea> Load()
    {
        try
        {
            if (!File.Exists(FilePath) && typeof(LevelUpCatalog).Assembly.GetManifestResourceStream(BundledResource) is { } bundled)
                using (bundled)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                    using var target = File.Create(FilePath);
                    bundled.CopyTo(target);
                }
            if (!File.Exists(FilePath) || JsonNode.Parse(File.ReadAllText(FilePath)) is not JsonObject root || root["areas"] is not JsonArray list)
                return new();
            return list.Select(Parse).OfType<LevelUpArea>().OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidOperationException)
        {
            return new();
        }
    }

    /// <summary>Downloads every area (the list, then each one) and keeps them; returns how many. Throws when the site can't be reached.</summary>
    public static async Task<int> DownloadAsync(IProgress<string> progress, CancellationToken cancel = default)
    {
        progress.Report("Getting the list of areas…");
        var index = await GetAsync("/maps/autoleveling/areas", cancel).ConfigureAwait(false);
        var slugs = (index?["areas"] as JsonArray ?? new JsonArray())
            .Select(a => (string?)a?["slug"]).OfType<string>().Where(s => s.Length > 0).ToList();
        var areas = new JsonArray();
        for (var i = 0; i < slugs.Count; i++)
        {
            progress.Report($"Area {i + 1} of {slugs.Count}…");
            try
            {
                if (await GetAsync("/maps/autoleveling/areas/" + Uri.EscapeDataString(slugs[i]), cancel).ConfigureAwait(false) is JsonObject area)
                    areas.Add(area);
            }
            catch (HttpRequestException)
            {
                // One area missing: keep the others.
            }
        }
        if (areas.Count == 0) throw new HttpRequestException("No areas came back.");
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        await File.WriteAllTextAsync(FilePath, new JsonObject { ["areas"] = areas }.ToJsonString(), cancel).ConfigureAwait(false);
        return areas.Count;
    }

    private static async Task<JsonNode?> GetAsync(string path, CancellationToken cancel)
    {
        using var response = await Http.GetAsync(Site + path, cancel).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var text = await response.Content.ReadAsStringAsync(cancel).ConfigureAwait(false);
        return JsonNode.Parse(text);
    }

    /// <summary>
    /// One area: {slug, areaName, levelRange:[a,b], startRoom, speedwalkToStart, requiredActions:[…], dirs:[…],
    /// recommendedTargets:[{lookName, engageName, level}]}.
    /// </summary>
    private static LevelUpArea? Parse(JsonNode? node)
    {
        if (node is not JsonObject o || (string?)o["slug"] is not { Length: > 0 } slug) return null;
        var dirs = (o["dirs"] as JsonArray ?? new JsonArray()).Select(d => (string?)d).OfType<string>().Where(d => d.Trim().Length > 0).ToList();
        if (dirs.Count == 0) return null;
        var (min, max) = o["levelRange"] is JsonArray range && range.Count == 2 ? ((int?)range[0] ?? 0, (int?)range[1] ?? 0) : (0, 0);
        var levels = max > 0 ? $"{min}–{max}" : "";
        var setup = (o["requiredActions"] as JsonArray ?? new JsonArray()).Select(a => (string?)a).OfType<string>();
        return new LevelUpArea
        {
            Id = "sa:" + slug, Kind = LevelUpKind.Catalog, Name = (string?)o["areaName"] ?? slug, Levels = levels, LevelMin = min, LevelMax = max,
            Rooms = dirs.Select(d => new LevelUpRoom([d.Trim()], [])).ToList(),
            StartRoom = (string?)o["startRoom"] ?? "", StartPath = (string?)o["speedwalkToStart"] ?? "",
            Setup = string.Join(';', setup),
            Targets = (o["recommendedTargets"] as JsonArray ?? new JsonArray()).OfType<JsonObject>()
                .Select(t => new LevelUpTarget((string?)t["lookName"] ?? "", (string?)t["engageName"] ?? "", (int?)t["level"] ?? 0))
                .Where(t => t.Look.Length > 0 && t.Engage.Length > 0).ToList(),
        };
    }
}
