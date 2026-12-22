using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Threading;
using AzMud.Client.Gmcp;

namespace AzMud.Mobile.Affects;

/// <summary>
/// What the Affects window shows, from GMCP: the spells on the character (DSL's affect_data sets them all, add_affect one,
/// remove_affect drops one, each tick counts them down), whether it is fighting and the language it speaks (char_data),
/// and whether Level Up is running (set by its owner). Shared by the phone, tablet and desktop. Changes are made on the UI
/// thread; <see cref="OnGmcp"/> may be called from any thread.
/// </summary>
public sealed class AffectsTracker
{
    /// <summary>
    /// A spell: ticks left (negative: permanent), the most it has had (for the bar), and, once it has worn off, the ticks
    /// since (0 to <see cref="KeepTicks"/>; null while it is on).
    /// </summary>
    public sealed record Spell(string Name, int Ticks, int Longest, int? Off)
    {
        public bool Permanent => Ticks < 0 && Off is null;
        public bool WornOff => Off is not null;
    }

    /// <summary>A spell that wore off stays listed (at 0, then -1, -2, -3) for this many ticks, so it can be cast again.</summary>
    public const int KeepTicks = 3;

    /// <summary>About how long a game tick is (DSL's), for the "~8m" beside the ticks.</summary>
    public const double TickSeconds = 41;

    /// <summary>About how long so many ticks are: "~8m", "~1h 5m", "&lt;1m".</summary>
    public static string Duration(int ticks)
    {
        var minutes = (int)Math.Round(ticks * TickSeconds / 60);
        if (minutes < 1) return "<1m";
        return minutes >= 60 ? $"~{minutes / 60}h {minutes % 60}m" : $"~{minutes}m";
    }

    private sealed class Entry
    {
        public int Ticks;
        public int Longest;
        public int? Off;
    }

    private readonly Dictionary<string, Entry> _spells = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The game has sent its spells over GMCP: the window lists them instead of the status window's text.</summary>
    public bool FromGmcp { get; private set; }

    public bool Fighting { get; private set; }

    /// <summary>The language spoken now, or null while not known.</summary>
    public string? Language { get; private set; }

    public bool LevelUp { get; private set; }

    public event Action? Changed;

    /// <summary>The spells: the ones that wore off first (to cast again), then the soonest to wear off, the permanent ones last.</summary>
    public IReadOnlyList<Spell> Spells => _spells
        .Select(s => new Spell(s.Key, s.Value.Ticks, s.Value.Longest, s.Value.Off))
        .OrderBy(s => s.WornOff ? 0 : s.Permanent ? 2 : 1).ThenByDescending(s => s.Off ?? 0).ThenBy(s => s.Ticks)
        .ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
        .ToList();

    public void SetLevelUp(bool running)
    {
        if (running == LevelUp) return;
        LevelUp = running;
        Changed?.Invoke();
    }

    /// <summary>A GMCP package arrived (any thread): read now, applied on the UI thread.</summary>
    public void OnGmcp(GmcpStore store, string package)
    {
        var name = package.ToLowerInvariant();
        if (name.StartsWith("char_data", StringComparison.Ordinal))
        {
            var fighting = store.GetText("char_data.is_fighting") is { } f ? f.Trim() is not ("0" or "" or "false") : (bool?)null;
            var language = store.GetText("char_data.language")?.Trim();
            Dispatcher.UIThread.Post(() =>
            {
                var changed = false;
                if (fighting is { } now && now != Fighting) { Fighting = now; changed = true; }
                if (language is { Length: > 0 } && !string.Equals(language, Language, StringComparison.OrdinalIgnoreCase)) { Language = language; changed = true; }
                if (changed) Changed?.Invoke();
            });
            return;
        }
        if (name is not ("affect_data" or "add_affect" or "remove_affect" or "tick")) return;
        JsonNode? data = null;
        if (name != "tick" && store.Data.TryGetValue(package, out var json))
        {
            try { data = JsonNode.Parse(json); }
            catch (JsonException) { return; }
        }
        Dispatcher.UIThread.Post(() =>
        {
            switch (name)
            {
                case "affect_data":
                    // Every spell on the character: one that is no longer there has worn off (kept for a few ticks).
                    var now = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    if (data?["affects"] is JsonArray list)
                        foreach (var spell in list)
                            if (Add(spell) is { } added) now.Add(added);
                    foreach (var (key, entry) in _spells)
                        if (!now.Contains(key)) WearOff(entry);
                    break;
                case "add_affect":
                    Add(data);
                    break;
                case "remove_affect":
                    if (Text(data?["n"]) is { Length: > 0 } gone && _spells.TryGetValue(gone, out var off)) WearOff(off);
                    break;
                case "tick":
                    if (_spells.Count == 0) return;
                    foreach (var (key, entry) in _spells.ToList())
                    {
                        if (entry.Off is { } since)
                        {
                            if (since >= KeepTicks) _spells.Remove(key);
                            else entry.Off = since + 1;
                        }
                        else if (entry.Ticks > 0) entry.Ticks--;
                    }
                    break;
            }
            if (name != "tick") FromGmcp = true;
            Changed?.Invoke();
        });
    }

    /// <summary>A spell (cast again, if it had worn off); its name, or null if it has none.</summary>
    private string? Add(JsonNode? spell)
    {
        if (Text(spell?["n"]) is not { Length: > 0 } name) return null;
        var ticks = int.TryParse(Text(spell?["d"]), out var d) ? d : -1;
        if (!_spells.TryGetValue(name, out var entry)) _spells[name] = entry = new Entry { Longest = ticks };
        entry.Ticks = ticks;
        entry.Longest = Math.Max(entry.Longest, ticks);
        entry.Off = null;
        return name;
    }

    private static void WearOff(Entry entry)
    {
        if (entry.Off is not null) return;
        entry.Off = 0;
        entry.Ticks = 0;
    }

    private static string? Text(JsonNode? node) => node is JsonValue value
        ? value.TryGetValue<string>(out var s) ? s : value.ToJsonString()
        : null;
}
