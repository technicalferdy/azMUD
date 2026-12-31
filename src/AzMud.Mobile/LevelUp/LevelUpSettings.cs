using System.Text.Json.Nodes;
using AzMud.Core.Model;

namespace AzMud.Mobile.LevelUp;

/// <summary>A spell to keep up: its name as the game reports it (GMCP) and the command that casts it again.</summary>
public sealed record LevelUpBuff(string Spell, string Command);

/// <summary>
/// Level Up's settings for a session, kept in the session (its options, "levelup"): the area chosen, resting, fleeing,
/// buffs, laps, the routes made in Level Up and the names given to the scripts' areas.
/// </summary>
public sealed class LevelUpSettings
{
    private const string Option = "levelup";

    public string? AreaId { get; set; }

    /// <summary>The area list shows only areas for this level (0: all).</summary>
    public int MyLevel { get; set; }

    /// <summary>Rest when HP (or mana) falls below these percentages, out of a fight; 0: never for that one.</summary>
    public int RestBelowHp { get; set; } = 40;
    public int RestBelowMana { get; set; } = 20;
    /// <summary>Get up again when both are at least this.</summary>
    public int RestUntil { get; set; } = 95;
    public string RestCommand { get; set; } = "sleep";
    public string WakeCommand { get; set; } = "wake";

    /// <summary>Flee (and stop) when HP falls below this in a fight; 0: off.</summary>
    public int FleeBelowHp { get; set; }
    public string FleeCommand { get; set; } = "flee";

    /// <summary>One per line: "sanctuary = q sanc".</summary>
    public string BuffsText { get; set; } = "";

    /// <summary>Class folders of the session turned on when a run starts and off when it ends, one per line: "AutoSanc".</summary>
    public string ClassesText { get; set; } = "";

    public IReadOnlyList<string> Classes => ClassesText.Replace("\r", "").Split('\n', ',')
        .Select(c => c.Trim().Trim('"', '{', '}').Trim())
        .Where(c => c.Length > 0)
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToList();

    /// <summary>The speeds offered: 1 waits a second and a half after each step and each kill, 2 half that.</summary>
    public static readonly double[] Speeds = [0.5, 1, 1.5, 2, 3];

    public double Speed { get; set; } = 1;

    /// <summary>"1.5×".</summary>
    public static string SpeedText(double speed) => speed.ToString("0.#", System.Globalization.CultureInfo.CurrentCulture) + "×";

    /// <summary>How many times round the route; 0: until stopped.</summary>
    public int Laps { get; set; } = 1;
    /// <summary>Seconds to wait between laps (for the area to fill again).</summary>
    public int LapWait { get; set; }
    /// <summary>Sent at the end of each lap that has another after it (back to the start: "recall", a speedwalk).</summary>
    public string BetweenLaps { get; set; } = "";

    public List<LevelUpArea> Routes { get; } = new();
    public Dictionary<string, string> Names { get; } = new(StringComparer.Ordinal);

    /// <summary>The start rooms learnt for the scripts' areas and the routes made here, by id.</summary>
    public Dictionary<string, string> StartRooms { get; } = new(StringComparer.Ordinal);

    /// <summary>What was chosen for Shattered Archive's areas (its attack, walking to the start, the targets left out), by id.</summary>
    private readonly Dictionary<string, JsonObject> _catalog = new(StringComparer.Ordinal);

    /// <summary>Keeps what was chosen for one of Shattered Archive's areas.</summary>
    public void Remember(LevelUpArea area)
    {
        if (area.Kind != LevelUpKind.Catalog) return;
        _catalog[area.Id] = new JsonObject
        {
            ["attack"] = area.Attack, ["walk"] = area.WalkToStart,
            ["off"] = new JsonArray(area.TargetsOff.Select(t => (JsonNode?)t).ToArray()),
        };
    }

    public IReadOnlyList<LevelUpBuff> Buffs => BuffsText.Replace("\r", "").Split('\n')
        .Select(l => l.Split('=', 2))
        .Where(p => p.Length == 2 && p[0].Trim().Length > 0 && p[1].Trim().Length > 0)
        .Select(p => new LevelUpBuff(p[0].Trim(), p[1].Trim()))
        .ToList();

    /// <summary>These settings as they are now: what is typed after does not change it (the run's own copy).</summary>
    public LevelUpSettings Copy() => (LevelUpSettings)MemberwiseClone();

    public static LevelUpSettings Load(Profile profile)
    {
        var settings = new LevelUpSettings();
        if (profile.Options.GetValueOrDefault(Option) is not { Length: > 0 } text) return settings;
        try
        {
            if (JsonNode.Parse(text) is not JsonObject o) return settings;
            settings.AreaId = (string?)o["area"];
            settings.MyLevel = (int?)o["myLevel"] ?? 0;
            settings.RestBelowHp = (int?)o["restHp"] ?? settings.RestBelowHp;
            settings.RestBelowMana = (int?)o["restMana"] ?? settings.RestBelowMana;
            settings.RestUntil = (int?)o["restUntil"] ?? settings.RestUntil;
            settings.RestCommand = (string?)o["rest"] ?? settings.RestCommand;
            settings.WakeCommand = (string?)o["wake"] ?? settings.WakeCommand;
            settings.FleeBelowHp = (int?)o["fleeHp"] ?? 0;
            settings.FleeCommand = (string?)o["flee"] ?? settings.FleeCommand;
            settings.BuffsText = (string?)o["buffs"] ?? "";
            settings.ClassesText = (string?)o["classes"] ?? "";
            settings.Speed = Math.Clamp((double?)o["speed"] ?? 1, Speeds[0], Speeds[^1]);
            settings.Laps = (int?)o["laps"] ?? 1;
            settings.LapWait = (int?)o["lapWait"] ?? 0;
            settings.BetweenLaps = (string?)o["betweenLaps"] ?? "";
            if (o["routes"] is JsonArray routes)
                foreach (var r in routes)
                    if (LevelUpArea.FromJson(r) is { } area) settings.Routes.Add(area);
            if (o["catalog"] is JsonObject catalog)
                foreach (var (id, prefs) in catalog)
                    if (prefs is JsonObject p) settings._catalog[id] = (JsonObject)p.DeepClone();
            if (o["starts"] is JsonObject starts)
                foreach (var (id, room) in starts)
                    if ((string?)room is { Length: > 0 } r) settings.StartRooms[id] = r;
            if (o["names"] is JsonObject names)
                foreach (var (id, name) in names)
                    if ((string?)name is { Length: > 0 } n) settings.Names[id] = n;
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidOperationException or FormatException) { }
        return settings;
    }

    public void Save(Profile profile)
    {
        var names = new JsonObject();
        foreach (var (id, name) in Names) names[id] = name;
        var starts = new JsonObject();
        foreach (var (id, room) in StartRooms) starts[id] = room;
        profile.Options[Option] = new JsonObject
        {
            ["area"] = AreaId, ["myLevel"] = MyLevel, ["restHp"] = RestBelowHp, ["restMana"] = RestBelowMana, ["restUntil"] = RestUntil,
            ["rest"] = RestCommand, ["wake"] = WakeCommand, ["fleeHp"] = FleeBelowHp, ["flee"] = FleeCommand,
            ["buffs"] = BuffsText, ["classes"] = ClassesText, ["speed"] = Speed, ["laps"] = Laps, ["lapWait"] = LapWait, ["betweenLaps"] = BetweenLaps,
            ["routes"] = new JsonArray(Routes.Select(r => (JsonNode?)r.ToJson()).ToArray()),
            ["names"] = names,
            ["catalog"] = Catalog(),
            ["starts"] = starts,
        }.ToJsonString();
    }

    private JsonObject Catalog()
    {
        var catalog = new JsonObject();
        foreach (var (id, prefs) in _catalog) catalog[id] = prefs.DeepClone();
        return catalog;
    }

    /// <summary>The areas Level Up offers: the mapped areas (Shattered Archive's catalog), lowest levels first.</summary>
    public List<LevelUpArea> Areas(Profile profile)
    {
        var areas = new List<LevelUpArea>();
        foreach (var area in LevelUpCatalog.Load().OrderBy(a => a.LevelMin).ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase))
        {
            if (_catalog.TryGetValue(area.Id, out var prefs))
            {
                area.Attack = (string?)prefs["attack"] is { Length: > 0 } attack ? attack : area.Attack;
                area.WalkToStart = (bool?)prefs["walk"] ?? false;
                if (prefs["off"] is JsonArray off)
                    foreach (var look in off) if ((string?)look is { Length: > 0 } l) area.TargetsOff.Add(l);
            }
            // Set on the page, for an area whose start the list doesn't name.
            if (area.StartRoom.Length == 0 && StartRooms.TryGetValue(area.Id, out var start)) area.StartRoom = start;
            areas.Add(area);
        }
        return areas;
    }
}
