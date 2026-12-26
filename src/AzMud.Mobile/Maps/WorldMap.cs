using System.Text.RegularExpressions;
using AzMud.Mapper.Model;
using AzMud.Mapper.Services;
using AzMud.Mapper.UI;

namespace AzMud.Mobile.Maps;

/// <summary>
/// The world map on this device (Shattered Archive's, imported by <see cref="ShatteredMaps"/>): shared by every session,
/// loaded once. Finds rooms by name (where the character is, an area's start) and paths between rooms. UI thread.
/// </summary>
public sealed class WorldMap
{
    public static string FilePath => Path.Combine(MobilePaths.Home, "maps", "DSLMud.dbm");

    public static bool Exists => File.Exists(FilePath);

    /// <summary>Where the map on the device came from: "bundle:&lt;build id&gt;" (shipped with the app) or "download:&lt;date&gt;".</summary>
    private static string SourcePath => Path.Combine(MobilePaths.Home, "maps", "source.txt");

    private const string BundledResource = "preset/DSLMud.dbm";

    /// <summary>
    /// The map this build ships with (build/mobile.sh map-fetch), copied into place when the device has none, or has the
    /// one an older build shipped. A map the player downloaded themselves is kept (it may be newer).
    /// </summary>
    internal static void InstallBundled()
    {
        try
        {
            var assembly = typeof(WorldMap).Assembly;
            using var bundled = assembly.GetManifestResourceStream(BundledResource);
            if (bundled is null) return;
            var build = "bundle:" + assembly.ManifestModule.ModuleVersionId;
            var source = File.Exists(SourcePath) ? File.ReadAllText(SourcePath).Trim() : null;
            if (File.Exists(FilePath) && (source == build || source?.StartsWith("download:", StringComparison.Ordinal) == true)) return;
            // A map the player has mapped in since it was put there (saved after the note of where it came from) is
            // theirs: a new build does not replace it, or a night's mapping would be lost at the next update.
            if (File.Exists(FilePath) && File.Exists(SourcePath)
                && File.GetLastWriteTimeUtc(FilePath) > File.GetLastWriteTimeUtc(SourcePath).AddMinutes(1)) return;
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            var temp = FilePath + ".new";
            using (var target = File.Create(temp)) bundled.CopyTo(target);
            File.Move(temp, FilePath, overwrite: true);
            File.WriteAllText(SourcePath, build);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // No room or no access: the page offers the download instead.
        }
    }

    /// <summary>The loaded map, or null (none downloaded yet, or not loaded).</summary>
    public static WorldMap? Current { get; private set; }

    /// <summary>Raised (UI thread) when the map is loaded or replaced.</summary>
    public static event Action? Loaded;

    private static Task<WorldMap?>? _loading;

    /// <summary>Loads the map (once; off the UI thread), or null when none is downloaded or it can't be read.</summary>
    public static Task<WorldMap?> LoadAsync()
    {
        if (Current is not null) return Task.FromResult<WorldMap?>(Current);
        return _loading ??= LoadCore();

        static async Task<WorldMap?> LoadCore()
        {
            try
            {
                await Task.Run(InstallBundled);
                if (!Exists) return null;
                var db = await Task.Run(() => MapDatabase.Load(FilePath));
                Current = new WorldMap(db);
                Loaded?.Invoke();
                return Current;
            }
            catch (Exception)
            {
                return null;
            }
            finally
            {
                _loading = null;
            }
        }
    }

    /// <summary>Downloads Shattered Archive's map again and loads it.</summary>
    public static async Task<(int Areas, int Rooms)> DownloadAsync(IProgress<string> progress, CancellationToken cancel = default)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        var result = await ShatteredMaps.DownloadAsync(FilePath, progress, cancel);
        File.WriteAllText(SourcePath, "download:" + DateTime.UtcNow.ToString("O"));
        Current = null;
        await LoadAsync();
        return result;
    }

    private readonly Dictionary<string, List<int>> _byName = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Finding rooms by name in any map (the desktop's map panel, whatever file it has open): the same Locate and
    /// FindRoom as the world map's, over that map.
    /// </summary>
    public static WorldMap Index(MapDatabase database) => new(database);

    /// <summary>How many rooms the index holds (a map that has grown since needs a new one).</summary>
    public int RoomCount { get; private set; }

    private WorldMap(MapDatabase database)
    {
        Database = database;
        Service = new MapService(database);
        foreach (var room in database.Rooms.Where(r => !r.IsDeleted))
        {
            var key = Key(room.Name);
            if (!_byName.TryGetValue(key, out var list)) _byName[key] = list = new List<int>();
            list.Add(room.Id);
            RoomCount++;
        }
    }

    public MapDatabase Database { get; }
    public MapService Service { get; }

    public static string Key(string name) => Regex.Replace(name.Trim().TrimEnd('.'), @"\s+", " ");

    /// <summary>The rooms with this name.</summary>
    public IReadOnlyList<int> RoomsNamed(string name) => _byName.TryGetValue(Key(name), out var list) ? list : [];

    /// <summary>
    /// Where the character is, from the room name the game just showed: the only room of that name, else one an exit of
    /// the previous room leads to, else one in the previous room's zone, else (unsure) the first. Null: no room of that name.
    /// </summary>
    public (int RoomId, bool Sure)? Locate(string name, int previous)
    {
        var candidates = RoomsNamed(name);
        if (candidates.Count == 0) return null;
        if (candidates.Count == 1) return (candidates[0], true);
        if (previous > 0)
        {
            var next = Database.ExitsFrom(previous).Select(e => e.ToId).Where(candidates.Contains).Distinct().ToList();
            if (next.Count == 1) return (next[0], true);
            if (candidates.Contains(previous)) return (previous, true);
            var zone = Database.GetRoom(previous)?.ZoneId;
            var same = candidates.Where(c => Database.GetRoom(c)?.ZoneId == zone).ToList();
            if (same.Count == 1) return (same[0], true);
            if (same.Count > 1) return (same[0], false);
        }
        return (candidates[0], false);
    }

    /// <summary>A room of this name, preferring one in a zone named like <paramref name="zoneHint"/> (an area's name).</summary>
    public int? FindRoom(string name, string? zoneHint = null)
    {
        var candidates = RoomsNamed(name);
        if (candidates.Count == 0) return null;
        if (zoneHint is { Length: > 0 })
            foreach (var id in candidates)
                if (Database.GetRoom(id) is { } room && Database.Zones.Get(room.ZoneId)?.Name is { } zone
                    && (zone.Contains(zoneHint, StringComparison.OrdinalIgnoreCase) || zoneHint.Contains(zone, StringComparison.OrdinalIgnoreCase)))
                    return id;
        return candidates[0];
    }

    /// <summary>The commands that walk from one room to another (shortest), or null when the map has no way.</summary>
    public IReadOnlyList<string>? PathCommands(int from, int to)
    {
        if (from == to) return [];
        Service.SetCurrentRoom(from);
        return Service.PathToRoom(to)?.Commands;
    }

    /// <summary>The way from one room to another with the rooms on it, as the travel scripts would go, or null when the map has none.</summary>
    public AzMud.Mapper.Pathing.MapPath? PathBetween(int from, int to)
    {
        if (from == to) return null;
        Service.SetCurrentRoom(from);
        return Service.Way(from, to);
    }

    /// <summary>A room's zone name ("Crystal Fields").</summary>
    public string ZoneOf(int roomId) => Database.GetRoom(roomId) is { } room ? Database.Zones.Get(room.ZoneId)?.Name ?? "" : "";
}
