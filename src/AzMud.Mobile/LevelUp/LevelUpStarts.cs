using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using AzMud.Mobile.Maps;

namespace AzMud.Mobile.LevelUp;

/// <summary>
/// The walk to an area's start before its first lap: what sets off, what stops it, and how to tell it is over. The run
/// begins once the character is there, not when the commands are sent (<see cref="LevelUpEngine"/>).
/// </summary>
public sealed class LevelUpWalk
{
    /// <summary>How many steps it is (0: already there; null: another continent, which only the travel scripts reach).</summary>
    public int? Steps { get; init; }
    /// <summary>The start's name, for showing.</summary>
    public string To { get; init; } = "";
    public required Action Go { get; init; }
    /// <summary>Drops the steps not taken yet.</summary>
    public required Action Halt { get; init; }
    /// <summary>The map has the character in the start room.</summary>
    public Func<bool>? Arrived { get; init; }
    /// <summary>The room shown last is called what the start is (the map may have lost the way).</summary>
    public Func<bool>? Alike { get; init; }
    /// <summary>Without the map: how many rooms the commands go through.</summary>
    public int Rooms { get; init; }
}

/// <summary>
/// Which room of DSL's map an area's route starts in. The area list names some start rooms, but not all, and several rooms
/// can share a name: so the route itself is laid over the map, and the start is the room from which its steps can be
/// walked through the area.
/// </summary>
public static class LevelUpStarts
{
    private static readonly Dictionary<string, string> Short = new(StringComparer.OrdinalIgnoreCase)
    {
        ["north"] = "n", ["south"] = "s", ["east"] = "e", ["west"] = "w", ["up"] = "u", ["down"] = "d",
        ["northeast"] = "ne", ["northwest"] = "nw", ["southeast"] = "se", ["southwest"] = "sw",
    };

    private static readonly HashSet<string> Directions = new(Short.Values, StringComparer.OrdinalIgnoreCase);

    /// <summary>What was worked out for a map (it does not change while the app runs, short of a new map).</summary>
    private sealed class Known
    {
        public readonly Dictionary<string, int?> Rooms = new(StringComparer.Ordinal);
        public Dictionary<(int Room, string Way), int>? Ways;
    }

    private static readonly ConditionalWeakTable<WorldMap, Known> Maps = new();

    /// <summary>The start room's id on the map, or null when the map can't tell for sure.</summary>
    public static int? Find(WorldMap world, LevelUpArea area)
    {
        if (area.Rooms.Count == 0) return null;
        var known = Maps.GetOrCreateValue(world);
        var key = area.Id + "\n" + area.StartRoom;
        lock (known)
        {
            if (known.Rooms.TryGetValue(key, out var room)) return room;
            return known.Rooms[key] = Work(world, area, known.Ways ??= ReadWays(world));
        }
    }

    /// <summary>
    /// The character stands in the start room although the map's marker says otherwise: the room shown has the start's name
    /// and exits, and the marked room does not have those exits (a town has many a "City street").
    /// </summary>
    public static bool Standing(WorldMap world, int start, int marked, RoomTracker room)
    {
        if (marked == start) return true;
        if (room.Exits.Count == 0 || !RoomTracker.Same(room.Room, world.Database.GetRoom(start)?.Name)) return false;
        bool Fits(int id) => world.Database.ExitsFrom(id).Where(e => e.ToId > 0).Select(e => Way(e.Direction.ToString())).OfType<string>()
            .ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(room.Exits.Where(Directions.Contains));
        return Fits(start) && !Fits(marked);
    }

    /// <summary>The command that takes a way, in its short form, or null for what does not walk (open a door, look).</summary>
    internal static string? Way(string command)
    {
        command = command.Trim();
        if (Short.TryGetValue(command, out var way)) return way;
        if (Directions.Contains(command)) return command.ToLowerInvariant();
        return command.StartsWith("enter ", StringComparison.OrdinalIgnoreCase) ? command.ToLowerInvariant() : null;
    }

    private static Dictionary<(int, string), int> ReadWays(WorldMap world)
    {
        var ways = new Dictionary<(int, string), int>();
        foreach (var room in world.Database.Rooms)
        {
            if (room.IsDeleted) continue;
            foreach (var exit in world.Database.ExitsFrom(room.Id))
            {
                if (exit.ToId <= 0) continue;
                if (Way(exit.Direction.ToString()) is { } direction) ways.TryAdd((room.Id, direction), exit.ToId);
                if (Way(exit.Command) is { } command) ways.TryAdd((room.Id, command), exit.ToId);
            }
        }
        return ways;
    }

    private static int? Work(WorldMap world, LevelUpArea area, Dictionary<(int Room, string Way), int> ways)
    {
        var steps = area.Rooms.SelectMany(r => r.Moves).Select(Way).OfType<string>().ToList();
        var named = area.StartRoom.Length > 0 ? world.RoomsNamed(area.StartRoom) : [];
        if (steps.Count >= 4)
        {
            var zones = new Dictionary<int, bool>();
            bool InArea(int id)
            {
                if (world.Database.GetRoom(id) is not { } room) return false;
                if (!zones.TryGetValue(room.ZoneId, out var same)) zones[room.ZoneId] = same = SameArea(area.Name, world.ZoneOf(id));
                return same;
            }
            // How far the route can be walked from a room, and how many rooms of the area (and in all) that goes through.
            (int Inside, int Walked, int Seen) Lay(int from)
            {
                var at = from;
                var walked = 0;
                foreach (var step in steps)
                {
                    if (!ways.TryGetValue((at, step), out var next)) break;
                    at = next;
                    walked++;
                }
                if (walked * 5 < steps.Count * 2) return (0, walked, 0);
                var seen = new HashSet<int> { from };
                at = from;
                for (var i = 0; i < walked; i++) seen.Add(at = ways[(at, steps[i])]);
                return (seen.Count(InArea), walked, seen.Count);
            }
            foreach (var candidates in new[] { named, world.Database.Rooms.Where(r => !r.IsDeleted).Select(r => r.Id).ToList() })
            {
                if (candidates.Count == 0) continue;
                var laid = candidates.Select(id => (Id: id, Fit: Lay(id))).OrderByDescending(r => r.Fit).Take(2).ToList();
                var best = laid[0];
                if (laid.Count > 1 && laid[1].Fit == best.Fit) continue; // two that fit as well: neither
                if (best.Fit.Inside >= 3 || ReferenceEquals(candidates, named) && best.Fit.Walked == steps.Count) return best.Id;
            }
        }
        return named.Count == 1 ? named[0] : null;
    }

    private static bool SameArea(string area, string zone)
    {
        static string Plain(string s) => Regex.Replace(Regex.Replace(s.ToLowerInvariant(), @"\bthe\b", ""), "[^a-z0-9]", "");
        string a = Plain(area), z = Plain(zone);
        return a.Length > 0 && z.Length > 0 && (a.Contains(z, StringComparison.Ordinal) || z.Contains(a, StringComparison.Ordinal));
    }
}
