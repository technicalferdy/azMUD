using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Media;

namespace AzMud.Mapper.UI;

/// <summary>
/// What the app themes' drawing (<see cref="MapRenderSettings.UsesTheme"/>) works out once per level: the rooms' middles,
/// the links run from middle to middle (the rooms are drawn over their ends, so nothing gapes between a room and its
/// link), and the places worth a name on the map.
/// </summary>
internal sealed partial class SoftLevel
{
    private static readonly ConditionalWeakTable<LevelGeometry, SoftLevel> Levels = new();

    /// <summary>A name in more of an area's rooms than this says nothing about any of them ("Temple hallway").</summary>
    private const double CommonShare = 0.2;

    private readonly Dictionary<int, Point> _middles = [];
    private readonly Dictionary<LinkVisual, Point[]> _lines = [];
    private readonly HashSet<int> _places = [];

    public static SoftLevel Of(LevelGeometry level) => Levels.GetValue(level, static l => new SoftLevel(l));

    private SoftLevel(LevelGeometry level)
    {
        foreach (var room in level.Rooms) _middles[room.Room.Id] = room.Bounds.Center;
        var names = level.Rooms.GroupBy(r => r.Room.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
        foreach (var word in level.Rooms.Select(r => (r.Room, Word: PlaceWord().Match(r.Room.Name))).Where(x => x.Word.Success)
                     .GroupBy(x => x.Word.Value, StringComparer.OrdinalIgnoreCase))
        {
            if (word.Count() > Math.Max(3, level.Rooms.Count * CommonShare)) continue;
            foreach (var (room, _) in word)
                if (names[room.Name] <= 2) _places.Add(room.Id);
        }
    }

    public bool IsPlace(int roomId) => _places.Contains(roomId);

    /// <summary>The link's line, from the middle of its room (and to the middle of the other, when that is on this level).</summary>
    public Point[] Line(LinkVisual link)
    {
        if (_lines.TryGetValue(link, out var line)) return line;
        var points = new List<Point>(link.Points.Length + 2);
        points.AddRange(link.Points);
        if (_middles.TryGetValue(link.Exit.FromId, out var from))
        {
            _middles.TryGetValue(link.Exit.ToId, out var to);
            var both = !link.IsStub && _middles.ContainsKey(link.Exit.ToId);
            // Whichever end is the room's own.
            if (Near(from, points[0], points[^1]))
            {
                points.Insert(0, from);
                if (both) points.Add(to);
            }
            else
            {
                points.Add(from);
                if (both) points.Insert(0, to);
            }
        }
        return _lines[link] = [.. points];
    }

    private static bool Near(Point at, Point a, Point b) => Far(at, a) <= Far(at, b);

    private static double Far(Point a, Point b) => (a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y);

    // Where one goes on purpose: shops and services, temples, gates and ports.
    [GeneratedRegex(@"\b(bank|healer|temple|shrine|chapel|shop|shoppe|store|emporium|market|blacksmith|smithy|armou?ry|armou?rer|weaponsmith|tavern|inn|pub|bakery|jewell?er|tailor|alchemist|apothecary|library|fountain|post office|guild|portal|moongates?|donation|stables?|docks?|gates?|altar)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PlaceWord();
}
