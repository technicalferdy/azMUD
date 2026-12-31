using System.Text;
using AzMud.Core.Mapping;
using AzMud.Core.Model;

namespace AzMud.ZScript.Runtime;

/// <summary>A speedwalk direction (built from a <see cref="DirectionSetting"/>).</summary>
/// <param name="Char">The single speedwalk character.</param>
/// <param name="Reverse">The reverse direction character, if any.</param>
/// <param name="Commands">MUD commands for this direction; the first is what speedwalking sends.</param>
/// <param name="MapDirection">The mapper direction; null when the direction is not a map direction.</param>
public sealed record DirectionDefinition(char Char, char? Reverse, IReadOnlyList<string> Commands, Direction? MapDirection);

/// <summary>
/// The speedwalk direction table, built from the profile's enabled <see cref="DirectionSetting"/>s
/// (<c>#DIR</c>). A profile without any direction setting uses cMUD's stock "English Directions"
/// (<c>n s e w u d</c> plus <c>h</c>=nw, <c>j</c>=ne, <c>k</c>=sw, <c>l</c>=se), as the mapper does.
/// </summary>
public sealed class DirectionTable
{
    /// <summary>The profile option older versions of azMUD kept <c>#DIR</c> directions in (migrated to settings).</summary>
    public const string LegacyOptionKey = "ZScript.Directions";

    private readonly Dictionary<char, DirectionDefinition> _byChar = new();

    /// <summary>A table with the stock directions.</summary>
    public DirectionTable()
    {
        foreach (var d in Stock) Add(d);
    }

    /// <summary>cMUD's stock English directions.</summary>
    public static IReadOnlyList<DirectionDefinition> Stock { get; } =
    [
        new('n', 's', ["n", "north"], Direction.North),
        new('s', 'n', ["s", "south"], Direction.South),
        new('e', 'w', ["e", "east"], Direction.East),
        new('w', 'e', ["w", "west"], Direction.West),
        new('u', 'd', ["u", "up"], Direction.Up),
        new('d', 'u', ["d", "down"], Direction.Down),
        new('h', 'l', ["nw", "northwest"], Direction.NorthWest),
        new('j', 'k', ["ne", "northeast"], Direction.NorthEast),
        new('k', 'j', ["sw", "southwest"], Direction.SouthWest),
        new('l', 'h', ["se", "southeast"], Direction.SouthEast),
    ];

    /// <summary>The stock directions as settings (to materialise them before the first <c>#DIR</c>/<c>#UNDIR</c>).</summary>
    public static IEnumerable<DirectionSetting> CreateStockSettings() => Stock.Select(ToSetting);

    public static DirectionSetting ToSetting(DirectionDefinition d)
    {
        var setting = new DirectionSetting
        {
            Character = d.Char.ToString(),
            ReverseCharacter = d.Reverse?.ToString(),
            MapDirection = d.MapDirection,
        };
        setting.Commands.AddRange(d.Commands);
        return setting;
    }

    /// <summary>Builds the table of a profile: its enabled directions, or the stock ones when it has none.</summary>
    public static DirectionTable For(Profile profile)
    {
        MigrateLegacyOption(profile);
        if (!profile.All<DirectionSetting>().Any()) return new DirectionTable();
        var table = new DirectionTable();
        table._byChar.Clear();
        foreach (var d in profile.Active<DirectionSetting>())
        {
            if (d.Character.Length == 0) continue;
            var c = d.Character[0];
            if (table._byChar.ContainsKey(char.ToLowerInvariant(c))) continue; // the first definition wins
            char? rev = string.IsNullOrEmpty(d.ReverseCharacter) ? null : d.ReverseCharacter[0];
            var commands = d.Commands.Where(x => x.Length > 0).ToList();
            if (commands.Count == 0) commands.Add(d.Character);
            table.Add(new DirectionDefinition(c, rev, commands, d.MapDirection));
        }
        return table;
    }

    /// <summary>
    /// Converts directions stored by older versions in <see cref="Profile.Options"/> into <see cref="DirectionSetting"/>s
    /// (in the root class) and removes the option. Returns true if something was migrated.
    /// </summary>
    public static bool MigrateLegacyOption(Profile profile)
    {
        if (!profile.Options.Remove(LegacyOptionKey, out var data)) return false;
        if (string.IsNullOrWhiteSpace(data) || profile.All<DirectionSetting>().Any()) return true;
        foreach (var line in data.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = line.Split('\t');
            if (parts.Length < 4 || parts[0].Length != 1) continue;
            char? rev = parts[1].Length == 1 ? parts[1][0] : null;
            Direction? dir = Enum.TryParse<Direction>(parts[3], out var d) ? d : null;
            profile.Root.Add(ToSetting(new DirectionDefinition(parts[0][0], rev, parts[2].Split('|'), dir)));
        }
        return true;
    }

    private void Add(DirectionDefinition d) => _byChar[char.ToLowerInvariant(d.Char)] = d with { Char = char.ToLowerInvariant(d.Char) };

    public IReadOnlyCollection<DirectionDefinition> All => _byChar.Values;

    public DirectionDefinition? Get(char c) => _byChar.GetValueOrDefault(char.ToLowerInvariant(c));

    /// <summary>Every command that is a movement (for <c>%t</c> and slow walking).</summary>
    public IEnumerable<string> AllCommands => _byChar.Values.SelectMany(d => d.Commands).Distinct(StringComparer.OrdinalIgnoreCase);

    /// <summary>The direction whose command list contains <paramref name="command"/>.</summary>
    public DirectionDefinition? FindByCommand(string command)
    {
        command = command.Trim();
        foreach (var d in _byChar.Values)
            if (d.Commands.Any(c => string.Equals(c, command, StringComparison.OrdinalIgnoreCase))) return d;
        return null;
    }

    public bool IsMovement(string command) => FindByCommand(command) is not null;

    /// <summary>Parses a mapper direction name (<c>n ne e se s sw w nw u d in out other</c> or the long names); unknown names are <see cref="Direction.Other"/>.</summary>
    public static Direction ParseMapDirection(string s) => TryParseMapDirection(s, out var d) ? d ?? Direction.Other : Direction.Other;

    /// <summary>
    /// Parses a mapper direction name. <c>none</c> (or an empty name) gives null: not a map direction. Returns false
    /// for unknown names.
    /// </summary>
    public static bool TryParseMapDirection(string s, out Direction? direction)
    {
        direction = s.Trim().ToLowerInvariant() switch
        {
            "n" or "north" => Direction.North,
            "ne" or "northeast" => Direction.NorthEast,
            "e" or "east" => Direction.East,
            "se" or "southeast" => Direction.SouthEast,
            "s" or "south" => Direction.South,
            "sw" or "southwest" => Direction.SouthWest,
            "w" or "west" => Direction.West,
            "nw" or "northwest" => Direction.NorthWest,
            "u" or "up" => Direction.Up,
            "d" or "down" => Direction.Down,
            "in" => Direction.In,
            "out" => Direction.Out,
            "other" => Direction.Other,
            _ => null,
        };
        return direction is not null || s.Trim().Length == 0 || s.Trim().Equals("none", StringComparison.OrdinalIgnoreCase);
    }

    // ------------------------------------------------------------------ speedwalk strings

    /// <summary>True if <paramref name="s"/> consists only of counts, direction characters and <c>(commands)</c>.</summary>
    public bool IsSpeedwalk(string s)
    {
        if (s.Length == 0) return false;
        for (var i = 0; i < s.Length; i++)
        {
            var c = s[i];
            if (char.IsAsciiDigit(c) || char.IsWhiteSpace(c)) continue;
            if (c == '(')
            {
                var close = s.IndexOf(')', i);
                if (close < 0) return false;
                i = close;
                continue;
            }
            if (Get(c) is null) return false;
        }
        return true;
    }

    /// <summary>
    /// Expands a speedwalk (<c>3n2e(open door;n)s</c>) into commands. <c>;</c> outside parentheses separates
    /// literal commands (<c>%pathexpand("3nwe;open door;n")</c>), and a segment that starts with the speedwalk
    /// character is a speedwalk of its own (<c>.4n;.(escape storm)es</c>, as the mapper writes them). Counts are limited
    /// to 999.
    /// </summary>
    /// <param name="path">The speedwalk to expand.</param>
    /// <param name="keepLeadingCommand">
    /// cMUD 3.34's <c>%pathexpand</c>: a later segment's leading <c>.(command)</c> is kept as it is
    /// (<c>%pathexpand(.3n;.(port aylor)2e)</c> is <c>n|n|n|.(port aylor)|e|e</c>).
    /// </param>
    public List<string> Expand(string path, bool keepLeadingCommand = false)
    {
        var result = new List<string>();
        foreach (var segment in SplitTopLevel(path))
        {
            var seg = segment.Trim();
            if (seg.Length == 0) continue;
            if (seg.StartsWith(".(", StringComparison.Ordinal) && seg.IndexOf(')') is var end and > 0
                && (end == seg.Length - 1 || IsSpeedwalk(seg[(end + 1)..])))
            {
                if (keepLeadingCommand)
                {
                    result.Add(seg[..(end + 1)]);
                    seg = seg[(end + 1)..];
                    if (seg.Length == 0) continue;
                }
                else seg = seg[1..];
            }
            else if (seg.Length > 1 && seg[0] == '.' && IsSpeedwalk(seg[1..])) seg = seg[1..];
            if (!IsSpeedwalk(seg))
            {
                result.Add(seg);
                continue;
            }
            var i = 0;
            while (i < seg.Length)
            {
                var count = 0;
                var hasCount = false;
                while (i < seg.Length && char.IsAsciiDigit(seg[i]))
                {
                    count = Math.Min(999, count * 10 + (seg[i] - '0'));
                    hasCount = true;
                    i++;
                }
                if (!hasCount) count = 1;
                if (i >= seg.Length) break;
                var c = seg[i];
                if (char.IsWhiteSpace(c))
                {
                    i++;
                    continue;
                }
                if (c == '(')
                {
                    var close = seg.IndexOf(')', i);
                    var inner = seg[(i + 1)..close];
                    for (var k = 0; k < count; k++)
                        foreach (var cmd in inner.Split(';'))
                            if (cmd.Trim().Length > 0) result.Add(cmd.Trim());
                    i = close + 1;
                    continue;
                }
                var def = Get(c);
                var send = def is { Commands.Count: > 0 } ? def.Commands[0] : c.ToString();
                for (var k = 0; k < count; k++) result.Add(send);
                i++;
            }
        }
        return result;
    }

    private static IEnumerable<string> SplitTopLevel(string path)
    {
        var depth = 0;
        var start = 0;
        for (var i = 0; i < path.Length; i++)
        {
            if (path[i] == '(') depth++;
            else if (path[i] == ')' && depth > 0) depth--;
            else if (path[i] == ';' && depth == 0)
            {
                yield return path[start..i];
                start = i + 1;
            }
        }
        yield return path[start..];
    }

    /// <summary>Compresses commands into a speedwalk string: <c>n|n|n|e|w</c> → <c>3new</c>.</summary>
    /// <param name="commands">The commands to compress.</param>
    /// <param name="segmentBreak">
    /// Written before a command that follows directions (cMUD 3.34's %pathcompress starts a new speedwalk there:
    /// <c>.n;.(open door)n</c>).
    /// </param>
    public string Compress(IEnumerable<string> commands, string? segmentBreak = null)
    {
        var sb = new StringBuilder();
        char? last = null;
        var count = 0;
        void Flush()
        {
            if (last is null) return;
            if (count > 1) sb.Append(count);
            sb.Append(last.Value);
            last = null;
            count = 0;
        }
        foreach (var raw in commands)
        {
            var cmd = raw.Trim();
            if (cmd.Length == 0) continue;
            var d = FindByCommand(cmd);
            if (d is null)
            {
                if (last is not null && segmentBreak is not null)
                {
                    Flush();
                    sb.Append(segmentBreak);
                }
                Flush();
                sb.Append('(').Append(cmd).Append(')');
                continue;
            }
            if (last == d.Char && count < 999) count++;
            else
            {
                Flush();
                last = d.Char;
                count = 1;
            }
        }
        Flush();
        return sb.ToString();
    }

    /// <summary>
    /// True for a path written as commands with <c>;</c> between them (<c>se;s;give 10 gold troll;e</c>): every part is a
    /// movement command or text that is no speedwalk. <c>se</c> is then southeast, not south and east; one counted part
    /// (<c>3n;open door;2e</c>) makes the path a speedwalk with commands in it.
    /// </summary>
    public bool IsCommandList(string path)
    {
        var parts = SplitTopLevel(path).Select(p => p.Trim()).Where(p => p.Length > 0).ToList();
        return parts.Count > 1 && parts.All(p => IsMovement(p) || !IsSpeedwalk(p) && p[0] != '.');
    }

    /// <summary>The commands of a path to walk: a command list as it is written, anything else as <see cref="Expand"/> does.</summary>
    public List<string> ExpandPath(string path) =>
        IsCommandList(path) ? SplitTopLevel(path).Select(p => p.Trim()).Where(p => p.Length > 0).ToList() : Expand(path);

    /// <summary>The opposite of a movement command (<c>down</c> → <c>up</c>, <c>se</c> → <c>nw</c>); any other command as it is.</summary>
    private string ReverseCommand(string command)
    {
        if (FindByCommand(command) is not { Reverse: { } back } d || Get(back) is not { Commands.Count: > 0 } opposite) return command;
        var form = d.Commands.ToList().FindIndex(c => string.Equals(c, command, StringComparison.OrdinalIgnoreCase));
        return opposite.Commands[Math.Clamp(form, 0, opposite.Commands.Count - 1)];
    }

    /// <summary>
    /// Reverses a path: order reversed and each direction replaced by its reverse (<c>2s2wn</c> → <c>s2e2n</c>). A command
    /// list stays one (<c>se;s;open gate;down</c> → <c>up;open gate;n;nw</c>), and a command between speedwalks goes in
    /// parentheses (<c>3n;open door;2e</c> → <c>2w(open door)3s</c>).
    /// </summary>
    public string Reverse(string path)
    {
        if (!path.Contains(';')) return ReverseSpeedwalk(path);
        if (IsCommandList(path)) return string.Join(';', ReverseCommands(ExpandPath(path)));
        var parts = new List<string>();
        foreach (var part in SplitTopLevel(path).Select(p => p.Trim()).Where(p => p.Length > 0))
        {
            var walk = part.Length > 1 && part[0] == '.' ? part[1..] : part;
            parts.Add(IsSpeedwalk(walk) ? ReverseSpeedwalk(walk) : "(" + part + ")");
        }
        parts.Reverse();
        return string.Concat(parts);
    }

    /// <summary>
    /// A command list backwards. A door opened just before going through it is opened from the other side, again just
    /// before: <c>open east;e</c> → <c>open west;w</c>.
    /// </summary>
    private List<string> ReverseCommands(List<string> commands)
    {
        const string open = "open ";
        var result = new List<string>();
        for (var i = commands.Count - 1; i >= 0; i--)
        {
            result.Add(ReverseCommand(commands[i]));
            if (i == 0 || !commands[i - 1].StartsWith(open, StringComparison.OrdinalIgnoreCase)) continue;
            var side = commands[i - 1][open.Length..].Trim();
            if (FindByCommand(side) is not { } door || FindByCommand(commands[i])?.Char != door.Char) continue;
            result.Insert(result.Count - 1, open + ReverseCommand(side));
            i--;
        }
        return result;
    }

    private string ReverseSpeedwalk(string path)
    {
        var steps = new List<string>();
        var i = 0;
        while (i < path.Length)
        {
            var start = i;
            while (i < path.Length && char.IsAsciiDigit(path[i])) i++;
            if (i >= path.Length) break;
            if (path[i] == '(')
            {
                var close = path.IndexOf(')', i);
                if (close < 0) close = path.Length - 1;
                steps.Add(path[start..(close + 1)]);
                i = close + 1;
                continue;
            }
            if (char.IsWhiteSpace(path[i]) || path[i] == ';')
            {
                i++;
                continue;
            }
            var count = path[start..i];
            var def = Get(path[i]);
            var rev = def?.Reverse ?? path[i];
            steps.Add(count + rev);
            i++;
        }
        steps.Reverse();
        return string.Concat(steps);
    }

    // ------------------------------------------------------------------ the path editor (cMUD's Expand, Collapse, trashcan)

    /// <summary>One step of a speedwalk: <see cref="Count"/> times a direction character or a <c>(command)</c>.</summary>
    private readonly record struct Step(int Start, int End, int Count, string Body, bool IsDirection);

    /// <summary>
    /// The steps of a speedwalk segment <c>s[start..end)</c>: counted directions and <c>(commands)</c>; anything else
    /// (white space) is a step of its own that is not a direction.
    /// </summary>
    private static List<Step> Steps(string s, int start, int end)
    {
        var steps = new List<Step>();
        var i = start;
        while (i < end)
        {
            var from = i;
            var count = 0;
            while (i < end && char.IsAsciiDigit(s[i]))
            {
                count = Math.Min(999, count * 10 + (s[i] - '0'));
                i++;
            }
            if (i >= end)
            {
                steps.Add(new Step(from, end, 1, s[from..end], false)); // a count with nothing after it
                break;
            }
            if (i == from) count = 1;
            if (s[i] == '(' && s.IndexOf(')', i, end - i) is var close and >= 0)
            {
                steps.Add(new Step(from, close + 1, count, s[i..(close + 1)], true));
                i = close + 1;
                continue;
            }
            var isDirection = !char.IsWhiteSpace(s[i]) && s[i] != '(';
            steps.Add(new Step(from, i + 1, isDirection ? count : 1, isDirection ? s[i].ToString() : s[from..(i + 1)], isDirection));
            i++;
        }
        return steps;
    }

    /// <summary>The <c>;</c>-separated segments of a path (outside parentheses), as ranges.</summary>
    private static List<(int Start, int End)> Segments(string path)
    {
        var result = new List<(int, int)>();
        var depth = 0;
        var start = 0;
        for (var i = 0; i < path.Length; i++)
        {
            if (path[i] == '(') depth++;
            else if (path[i] == ')' && depth > 0) depth--;
            else if (path[i] == ';' && depth == 0)
            {
                result.Add((start, i));
                start = i + 1;
            }
        }
        result.Add((start, path.Length));
        return result;
    }

    /// <summary>Rewrites each speedwalk segment of <paramref name="path"/> (other segments, such as <c>open door</c>, stay).</summary>
    private string MapSpeedwalks(string path, Func<List<Step>, string> rewrite)
    {
        var sb = new StringBuilder();
        var pos = 0;
        foreach (var (start, end) in Segments(path))
        {
            sb.Append(path, pos, start - pos); // the ';' before the segment
            var segment = path[start..end];
            sb.Append(IsSpeedwalk(segment.Trim()) ? rewrite(Steps(path, start, end)) : segment);
            pos = end;
        }
        return sb.ToString();
    }

    /// <summary>cMUD's Expand: every count written out (<c>3n2e</c> → <c>nnnee</c>, <c>2(open)</c> → <c>(open)(open)</c>).</summary>
    public string ExpandCounts(string path) => MapSpeedwalks(path, steps =>
    {
        var sb = new StringBuilder();
        foreach (var step in steps)
            for (var k = 0; k < (step.IsDirection ? step.Count : 1); k++) sb.Append(step.Body);
        return sb.ToString();
    });

    /// <summary>cMUD's Collapse: the same step repeated becomes one counted step (<c>nnnee</c> → <c>3n2e</c>, <c>2nn</c> → <c>3n</c>).</summary>
    public string CollapseCounts(string path) => MapSpeedwalks(path, steps =>
    {
        var sb = new StringBuilder();
        for (var i = 0; i < steps.Count;)
        {
            var step = steps[i];
            if (!step.IsDirection)
            {
                sb.Append(step.Body);
                i++;
                continue;
            }
            var count = step.Count;
            var j = i + 1;
            while (j < steps.Count && steps[j].IsDirection && steps[j].Body == step.Body && count + steps[j].Count <= 999) count += steps[j++].Count;
            if (count > 1) sb.Append(count);
            sb.Append(step.Body);
            i = j;
        }
        return sb.ToString();
    });

    /// <summary>
    /// cMUD's trashcan: the direction before <paramref name="caret"/> is taken off the path. A counted direction loses one
    /// (<c>3n</c> → <c>2n</c>, <c>2n</c> → <c>n</c>); an uncounted one, or a <c>(command)</c>, is deleted. Outside a speedwalk
    /// it deletes the character before the caret, as Backspace. Returns the path and where the caret goes.
    /// </summary>
    public (string Path, int Caret) DeleteStepBefore(string path, int caret)
    {
        caret = Math.Clamp(caret, 0, path.Length);
        if (caret == 0) return (path, 0);
        var (start, end) = Segments(path).First(s => caret >= s.Start && caret <= s.End);
        if (!IsSpeedwalk(path[start..end].Trim())) return (path.Remove(caret - 1, 1), caret - 1);
        var step = Steps(path, start, end).LastOrDefault(s => s.IsDirection && s.End <= caret);
        if (step.Body is null) return (path.Remove(caret - 1, 1), caret - 1);
        var replacement = step.Count switch
        {
            > 2 => (step.Count - 1).ToString(System.Globalization.CultureInfo.InvariantCulture) + step.Body,
            2 => step.Body,
            _ => "",
        };
        var result = path[..step.Start] + replacement + path[step.End..];
        return (result, caret + replacement.Length - (step.End - step.Start));
    }

    /// <summary>
    /// The speedwalk text for one step in <paramref name="direction"/>: the character of the direction that maps to it
    /// (<c>n</c>, <c>h</c> for north-west in cMUD's English directions), or the direction's name in parentheses when the
    /// profile has none (<c>(in)</c>).
    /// </summary>
    public string StepFor(Direction direction)
    {
        if (_byChar.Values.FirstOrDefault(d => d.MapDirection == direction) is { } def) return def.Char.ToString();
        return "(" + direction switch
        {
            Direction.North => "n", Direction.NorthEast => "ne", Direction.East => "e", Direction.SouthEast => "se",
            Direction.South => "s", Direction.SouthWest => "sw", Direction.West => "w", Direction.NorthWest => "nw",
            Direction.Up => "u", Direction.Down => "d", Direction.In => "in", Direction.Out => "out",
            _ => direction.ToString().ToLowerInvariant(),
        } + ")";
    }
}
