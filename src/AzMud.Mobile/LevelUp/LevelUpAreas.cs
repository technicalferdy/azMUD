using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AzMud.Core.Model;

namespace AzMud.Mobile.LevelUp;

/// <summary>
/// Where a Level Up area comes from: the session's own levelling scripts, a route made in Level Up, or Shattered
/// Archive's area list (see <see cref="LevelUpCatalog"/>).
/// </summary>
public enum LevelUpKind { Scripts, Route, Catalog }

/// <summary>A monster worth fighting in a Shattered Archive area: how it shows in the room, and what to attack it as.</summary>
public sealed record LevelUpTarget(string Look, string Engage, int Level);

/// <summary>One room of an area's route: the commands that walk there, and what to fight in it.</summary>
public sealed record LevelUpRoom(IReadOnlyList<string> Moves, IReadOnlyList<string> Attacks);

/// <summary>
/// An area Level Up can run. <see cref="LevelUpKind.Scripts"/>: a class of the session's levelling scripts (DSLPNP's
/// Level_Scripts) with a "…begin" alias that sets a step counter (<c>#VAR asylum 1</c>) and a "…start" alias that walks
/// to the room of that step and attacks (<c>#CASE {@asylum} {e;u;@scriptact elf} {…}</c>); its own triggers move on
/// ("They aren't here.") and attack again after a kill, and Level Up turns the class on and off around them.
/// <see cref="LevelUpKind.Route"/>: rooms and targets kept by Level Up, which then walks and fights itself.
/// </summary>
public sealed class LevelUpArea
{
    public required string Id { get; init; }
    public required LevelUpKind Kind { get; init; }
    public string Name { get; set; } = "";
    public List<LevelUpRoom> Rooms { get; set; } = new();

    // ---- from the scripts
    /// <summary>The class with the area's triggers (turned on to run, off to pause).</summary>
    public string ClassPath { get; init; } = "";
    public string BeginAlias { get; init; } = "";
    public string StartAlias { get; init; } = "";
    /// <summary>The step counter (without @).</summary>
    public string StepVariable { get; init; } = "";

    // ---- from Shattered Archive
    /// <summary>The monsters to look for in each room (and fight when one is there).</summary>
    public List<LevelUpTarget> Targets { get; init; } = new();
    /// <summary>Targets left out (their Look).</summary>
    public HashSet<string> TargetsOff { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>
    /// The room the route starts in: Shattered Archive's own, or for the other areas the room a run was first started
    /// from (or set on the page); empty while not known. The speedwalk is Shattered Archive's path to it.
    /// </summary>
    public string StartRoom { get; set; } = "";
    public string StartPath { get; init; } = "";
    /// <summary>Walk the path to the start before the first lap.</summary>
    public bool WalkToStart { get; set; }
    public string Levels { get; init; } = "";
    /// <summary>The levels the area suits (0 when not known).</summary>
    public int LevelMin { get; init; }
    public int LevelMax { get; init; }

    // ---- a route of Level Up's own
    /// <summary>Sent once at the start (and before each lap).</summary>
    public string Setup { get; set; } = "";
    /// <summary>How to attack: {target} is the monster ("kill {target}", "@scriptact {target}").</summary>
    public string Attack { get; set; } = "kill {target}";

    /// <summary>The route as text: one room per line, "moves ; moves : target, target".</summary>
    public string RouteText
    {
        get => string.Join('\n', Rooms.Select(r => string.Join(';', r.Moves) + (r.Attacks.Count > 0 ? " : " + string.Join(", ", r.Attacks) : "")));
        set => Rooms = value.Replace("\r", "").Split('\n').Where(l => l.Trim().Length > 0).Select(line =>
        {
            var at = line.LastIndexOf(':');
            var moves = (at >= 0 ? line[..at] : line).Split(';').Select(m => m.Trim()).Where(m => m.Length > 0).ToList();
            var targets = at >= 0 ? line[(at + 1)..].Split(',').Select(t => t.Trim()).Where(t => t.Length > 0).ToList() : new List<string>();
            return new LevelUpRoom(moves, targets);
        }).ToList();
    }

    public JsonObject ToJson() => new()
    {
        ["id"] = Id, ["name"] = Name, ["setup"] = Setup, ["attack"] = Attack, ["route"] = RouteText,
    };

    public static LevelUpArea? FromJson(JsonNode? node)
    {
        if (node is not JsonObject o || (string?)o["id"] is not { Length: > 0 } id) return null;
        return new LevelUpArea
        {
            Id = id, Kind = LevelUpKind.Route, Name = (string?)o["name"] ?? "Area", Setup = (string?)o["setup"] ?? "",
            Attack = (string?)o["attack"] ?? "kill {target}", RouteText = (string?)o["route"] ?? "",
        };
    }
}

/// <summary>Finds the levelling areas in a session's scripts (see <see cref="LevelUpArea"/>).</summary>
public static class LevelUpScripts
{
    private static readonly Regex SetsCounter = new(@"#var\s+(\w+)\s+1\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex CaseHead = new(@"^\s*#case\s*\{\s*@(\w+)\s*\}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>Commands that walk (or open the way) rather than fight: the rest of a room's lines are its attack.</summary>
    private static readonly Regex Walks = new(
        @"^(n|s|e|w|u|d|ne|nw|se|sw|north|south|east|west|up|down|northeast|northwest|southeast|southwest|" +
        @"(open|close|un|unl|unlock|lock|enter|climb|go|push|pull|knock|leave|swim|jump)\b.*|#wa(it)?\b.*|#\w+.*)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>Every area: a "…begin" alias in a class under one named like "Level_Scripts", with its "…start" alias.</summary>
    public static List<LevelUpArea> Find(Profile profile)
    {
        var areas = new List<LevelUpArea>();
        foreach (var begin in profile.All<Alias>())
        {
            if (!begin.Name.EndsWith("begin", StringComparison.OrdinalIgnoreCase) || begin.Name.Length <= 5) continue;
            if (begin.Parent is not { } cls || !UnderLevelScripts(cls)) continue;
            var prefix = begin.Name[..^5];
            var start = profile.All<Alias>().FirstOrDefault(a => string.Equals(a.Name, prefix + "start", StringComparison.OrdinalIgnoreCase));
            if (start is null || CaseHead.Match(start.Script) is not { Success: true } head) continue;
            if (!SetsCounter.IsMatch(begin.Script)) continue;
            var rooms = Blocks(start.Script[head.Length..]).Select(Room).ToList();
            if (rooms.Count == 0) continue;
            areas.Add(new LevelUpArea
            {
                Id = "scripts:" + cls.FullPath, Kind = LevelUpKind.Scripts, Name = Pretty(cls.Name), Rooms = rooms,
                ClassPath = cls.FullPath, BeginAlias = begin.Name, StartAlias = start.Name, StepVariable = head.Groups[1].Value,
            });
        }
        return areas.OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static bool UnderLevelScripts(ClassFolder cls)
    {
        for (var c = cls.Parent; c is not null && !c.IsRoot; c = c.Parent)
            if (c.Name.Replace("_", "").Replace(" ", "").StartsWith("level", StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    /// <summary>The top-level {…} blocks after #CASE {@x}: one per room.</summary>
    private static List<string> Blocks(string text)
    {
        var blocks = new List<string>();
        var depth = 0;
        var start = -1;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '{')
            {
                if (depth == 0) start = i + 1;
                depth++;
            }
            else if (text[i] == '}' && depth > 0)
            {
                depth--;
                if (depth == 0 && start >= 0) blocks.Add(text[start..i]);
            }
        }
        return blocks;
    }

    private static LevelUpRoom Room(string block)
    {
        var lines = block.Replace("\r", "").Split('\n', ';').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        return new LevelUpRoom(lines.Where(l => Walks.IsMatch(l)).ToList(), lines.Where(l => !Walks.IsMatch(l)).ToList());
    }

    /// <summary>A class name for people: AF → Ancient Forest where known, "MarauderBastille" → "Marauder Bastille".</summary>
    private static string Pretty(string name) => name.ToLowerInvariant() switch
    {
        "af" => "Ancient Forest",
        "tog" => "Temple of Good",
        "cfields" => "Crystal Fields",
        "iceiprison" => "Ice Prison",
        "jixpk" => "Jix",
        "rip" => "Rip",
        "boom" => "Boom",
        _ => Regex.Replace(name.Replace('_', ' '), "(?<=[a-z])(?=[A-Z])", " "),
    };
}
