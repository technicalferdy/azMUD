using System.Text.RegularExpressions;

namespace AzMud.Mobile.LevelUp;

/// <summary>
/// Which room the character is in, read from the game's text: DSL (like most ROM MUDs) shows a room as its name on a
/// line of its own, the description (its first line indented two spaces), a blank line and " [Exits: …]". At the exits
/// line the name is the line before the description (with brief descriptions, the last line before the exits).
/// UI thread.
/// </summary>
public sealed class RoomTracker
{
    private static readonly Regex ExitsLine = new(@"^\s*\[\s*Exits:", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private readonly List<string> _recent = new();

    /// <summary>The room's name, or null until a room has been shown.</summary>
    public string? Room { get; private set; }

    /// <summary>The room's ways out as the commands that take them (n, e, u, enter…); empty until a room is shown.</summary>
    public IReadOnlyList<string> Exits { get; private set; } = [];

    private static readonly Dictionary<string, string> ShortDirections = new(StringComparer.OrdinalIgnoreCase)
    {
        ["north"] = "n", ["south"] = "s", ["east"] = "e", ["west"] = "w", ["up"] = "u", ["down"] = "d",
        ["northeast"] = "ne", ["northwest"] = "nw", ["southeast"] = "se", ["southwest"] = "sw",
    };

    /// <summary>" [Exits: north east (west) up]": the ways out as commands; doors in brackets count.</summary>
    private static List<string> ParseExits(string line)
    {
        var start = line.IndexOf(':');
        var end = line.LastIndexOf(']');
        var list = new List<string>();
        if (start < 0 || end <= start) return list;
        foreach (var word in line[(start + 1)..end].Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var dir = word.Trim('(', ')', '[', ']', '<', '>', '*', '.', ',');
            if (dir.Length == 0 || dir.Equals("none", StringComparison.OrdinalIgnoreCase)) continue;
            var command = ShortDirections.GetValueOrDefault(dir, dir.ToLowerInvariant());
            if (!list.Contains(command)) list.Add(command);
        }
        return list;
    }

    public event Action? Changed;

    public void OnLine(string text)
    {
        if (!ExitsLine.IsMatch(text))
        {
            _recent.Add(text);
            if (_recent.Count > 40) _recent.RemoveAt(0);
            return;
        }
        string? name = null;
        for (var i = _recent.Count - 1; i >= 0 && name is null; i--)
        {
            var line = _recent[i];
            if (line.Length > 2 && line.StartsWith("  ") && line[2] != ' ')
                name = i > 0 ? _recent[i - 1] : null;
        }
        name ??= _recent.LastOrDefault(l => l.Trim().Length > 0);
        _recent.Clear();
        var exits = ParseExits(text);
        var exitsChanged = !exits.SequenceEqual(Exits);
        if (exitsChanged) Exits = exits;
        name = name?.Trim();
        if (name is not { Length: > 0 and <= 80 } || name.EndsWith('>') || name.StartsWith('[') || name == Room)
        {
            if (exitsChanged) Changed?.Invoke();
            return;
        }
        Room = name;
        Changed?.Invoke();
    }

    /// <summary>Whether two room names are the same room (case and spacing aside).</summary>
    public static bool Same(string? a, string? b) =>
        a is not null && b is not null && string.Equals(Normal(a), Normal(b), StringComparison.OrdinalIgnoreCase);

    private static string Normal(string name) => Regex.Replace(name.Trim().TrimEnd('.'), @"\s+", " ");
}
