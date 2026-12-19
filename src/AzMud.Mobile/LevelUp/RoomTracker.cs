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
        name = name?.Trim();
        if (name is not { Length: > 0 and <= 80 } || name.EndsWith('>') || name.StartsWith('[')) return;
        if (name == Room) return;
        Room = name;
        Changed?.Invoke();
    }

    /// <summary>Whether two room names are the same room (case and spacing aside).</summary>
    public static bool Same(string? a, string? b) =>
        a is not null && b is not null && string.Equals(Normal(a), Normal(b), StringComparison.OrdinalIgnoreCase);

    private static string Normal(string name) => Regex.Replace(name.Trim().TrimEnd('.'), @"\s+", " ");
}
