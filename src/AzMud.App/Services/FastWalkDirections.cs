using System.Text.Json;
using System.Text.Json.Nodes;
using AzMud.Core.Model;
using AzMud.ZScript.Runtime;

namespace AzMud.App.Services;

/// <summary>
/// A path the fast walk dialog offers: its name and its directions. The directions azMUD ships with say where they start
/// (<paramref name="From"/>; null for the session's own paths) and whether somebody checked them.
/// </summary>
public sealed record WalkPath(string Name, string Directions, string? From = null, bool Verified = true);

/// <summary>
/// What Fast Walk offers (the desktop's Ctrl+S dialog, the touch app's page; this file is compiled into both): the session's
/// paths and, in a DSL session, the directions to DSL's areas this build ships with: from a
/// port to each area, as Shattered Archive records them. Kept on the build machine beside the map
/// (src/AzMud.Mobile/Presets/Maps/directions.json, not in git); without the file the dialog lists the session's own paths only.
/// </summary>
internal static class FastWalkDirections
{
    private const string Resource = "preset/directions.json";

    private static readonly Lazy<IReadOnlyList<WalkPath>> Bundled = new(Load);

    /// <summary>The session's own paths, then the shipped directions, each A to Z.</summary>
    public static List<WalkPath> Paths(Profile profile)
    {
        var paths = profile.All<PathSetting>().Where(p => p.IsEffectivelyEnabled && p.Name.Length > 0)
            .OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(p => new WalkPath(p.Name, p.Speedwalk.Trim().TrimStart(profile.Syntax.SpeedwalkChar))).ToList();
        paths.AddRange(For(profile));
        return paths;
    }

    /// <summary>The paths with every word of <paramref name="search"/> in their name or starting place (all without one).</summary>
    public static List<WalkPath> Search(IEnumerable<WalkPath> paths, string? search)
    {
        var words = (search ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return paths.Where(p => words.All(w => p.Name.Contains(w, StringComparison.OrdinalIgnoreCase)
            || p.From?.Contains(w, StringComparison.OrdinalIgnoreCase) == true)).ToList();
    }

    /// <summary>Under the list: where shipped directions start (or, turned round, end), and that nobody checked them.</summary>
    public static string StartText(WalkPath path, string from, bool reversed) =>
        (reversed ? $"Walks back to {from}." : $"Starts at {from}: be there first.")
        + (path.Verified ? "" : " Not checked: have a look at the steps first.");

    /// <summary>
    /// The command that walks <paramref name="directions"/>: one speedwalk statement, its commands in parentheses, so a ;
    /// in the directions doesn't split the line. Null when there is nothing to walk.
    /// </summary>
    public static string? Command(Profile profile, string directions)
    {
        var walkChar = profile.Syntax.SpeedwalkChar;
        var table = DirectionTable.For(profile);
        var walk = table.Compress(table.ExpandPath(directions.Trim().TrimStart(walkChar)));
        return walk.Length > 0 ? walkChar + walk : null;
    }

    /// <summary>The directions for <paramref name="profile"/>: DSL's for a session that connects to DSL, none for any other game.</summary>
    public static IReadOnlyList<WalkPath> For(Profile profile) =>
        profile.Host?.Trim().EndsWith("dsl-mud.org", StringComparison.OrdinalIgnoreCase) == true ? Bundled.Value : [];

    private static IReadOnlyList<WalkPath> Load()
    {
        try
        {
            using var stream = typeof(FastWalkDirections).Assembly.GetManifestResourceStream(Resource);
            if (stream is null || JsonNode.Parse(stream) is not JsonObject root || root["directions"] is not JsonArray list) return [];
            return list.OfType<JsonObject>()
                .Select(d => new WalkPath((string?)d["area"] ?? "", (string?)d["steps"] ?? "", (string?)d["from"], (bool?)d["verified"] ?? false))
                .Where(p => p.Name.Length > 0 && p.Directions.Length > 0)
                .OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or IOException)
        {
            System.Diagnostics.Trace.WriteLine($"azMUD: the bundled directions could not be read: {ex.Message}");
            return [];
        }
    }
}
