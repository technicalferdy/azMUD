using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using AzMud.Mapper.Editing;
using AzMud.Mapper.Model;
using AzMud.Mapper.Storage;

namespace AzMud.Mobile.Maps;

/// <summary>
/// Shattered Archive's world map (its public map API: the same audited map its website and app draw), imported into an
/// azMUD map (a cMUD <c>.dbm</c> file): a zone per continent with a zone per area inside it, the rooms with their exits,
/// and the exits between areas. Shattered Archive gives rooms and exits but usually no positions, so the rooms are laid
/// out from their exits (one grid step per move; a room whose place is taken goes to the nearest free one).
/// </summary>
public static class ShatteredMaps
{
    public const string Site = "https://shatteredarchive.com";
    private const int Page = 300;

    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("azMUD", "1.0"));
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        return client;
    }

    /// <summary>Shattered Archive's directions (N … D) as azMUD's.</summary>
    private static readonly Dictionary<string, MapDir> Dirs = new(StringComparer.OrdinalIgnoreCase)
    {
        ["N"] = MapDir.North, ["NE"] = MapDir.NorthEast, ["E"] = MapDir.East, ["SE"] = MapDir.SouthEast, ["S"] = MapDir.South,
        ["SW"] = MapDir.SouthWest, ["W"] = MapDir.West, ["NW"] = MapDir.NorthWest, ["U"] = MapDir.Up, ["D"] = MapDir.Down,
    };

    private sealed record Room(string Id, string Title, Dictionary<MapDir, string> Exits, (int X, int Y, int Z)? Coords);
    private sealed record Link(string Id, string From, MapDir Dir, string? To);
    private sealed record Area(string Id, string Name, string ContinentId, List<(string Name, List<Room> Rooms)> Parts, List<Link> Links);

    /// <summary>
    /// Downloads the whole map and writes it to <paramref name="path"/> (replacing it only once it is complete). Returns
    /// the number of areas and rooms. Throws when the site can't be reached or answers something else.
    /// </summary>
    public static async Task<(int Areas, int Rooms)> DownloadAsync(string path, IProgress<string> progress, CancellationToken cancel = default)
    {
        progress.Report("Getting the list of areas…");
        var index = await GetAsync("/api/world-map/index", cancel).ConfigureAwait(false) as JsonObject
                    ?? throw new InvalidDataException("The map index was not understood.");
        if ((bool?)index["available"] == false) throw new InvalidDataException("No map is published right now.");
        var continents = (index["continents"] as JsonArray ?? new JsonArray()).OfType<JsonObject>()
            .ToDictionary(c => (string?)c["id"] ?? "", c => (string?)c["name"] ?? (string?)c["id"] ?? "Continent");
        var list = (index["areas"] as JsonArray ?? new JsonArray()).OfType<JsonObject>()
            .Select(a => ((string?)a["id"], (string?)a["name"]))
            .Where(a => a.Item1 is { Length: > 0 }).ToList();
        if (list.Count == 0) throw new InvalidDataException("The map has no areas.");

        var areas = new List<Area>();
        for (var i = 0; i < list.Count; i++)
        {
            cancel.ThrowIfCancellationRequested();
            progress.Report($"Area {i + 1} of {list.Count}: {list[i].Item2}");
            try
            {
                if (await AreaAsync(list[i].Item1!, cancel).ConfigureAwait(false) is { } area) areas.Add(area);
            }
            catch (HttpRequestException)
            {
                // One area missing: keep the rest.
            }
        }
        progress.Report("Laying out the rooms…");
        var temp = path + ".new";
        var rooms = await Task.Run(() => Build(temp, areas, continents), cancel).ConfigureAwait(false);
        File.Move(temp, path, overwrite: true);
        return (areas.Count, rooms);
    }

    private static async Task<Area?> AreaAsync(string id, CancellationToken cancel)
    {
        var parts = new List<(string Name, List<Room> Rooms)>();
        var byPart = new Dictionary<string, List<Room>>(StringComparer.Ordinal);
        var links = new List<Link>();
        string? name = null, continent = null;
        var offset = 0;
        for (var page = 0; page < 200; page++)
        {
            var body = await GetAsync($"/api/world-map/area/{Uri.EscapeDataString(id)}?limit={Page}&offset={offset}", cancel).ConfigureAwait(false) as JsonObject;
            if (body?["area"] is not JsonObject area) return null;
            name ??= (string?)area["name"] ?? id;
            continent ??= (string?)area["continentId"] ?? "";
            foreach (var part in (area["subzones"] as JsonArray ?? new JsonArray()).OfType<JsonObject>())
            {
                var partId = (string?)part["id"] ?? "";
                if (!byPart.TryGetValue(partId, out var into))
                {
                    byPart[partId] = into = new List<Room>();
                    parts.Add(((string?)part["name"] ?? "", into));
                }
                foreach (var r in (part["rooms"] as JsonArray ?? new JsonArray()).OfType<JsonObject>())
                    if (ParseRoom(r) is { } room) into.Add(room);
            }
            foreach (var l in (body["links"] as JsonArray ?? new JsonArray()).OfType<JsonObject>())
                if ((string?)l["id"] is { Length: > 0 } linkId && (string?)l["from"] is { Length: > 0 } from
                    && Dirs.TryGetValue((string?)l["dir"] ?? "", out var dir))
                    links.Add(new Link(linkId, from, dir, l["to"] is JsonValue to && (string?)to is { Length: > 0 } target ? target : null));
            if (body["nextOffset"] is not JsonValue next || !next.TryGetValue<int>(out var nextOffset) || nextOffset <= offset) break;
            offset = nextOffset;
        }
        return name is null ? null : new Area(id, name, continent ?? "", parts, links);
    }

    private static Room? ParseRoom(JsonObject r)
    {
        if ((string?)r["id"] is not { Length: > 0 } id || r["aliasOf"] is not null) return null;
        var exits = new Dictionary<MapDir, string>();
        if (r["exits"] is JsonObject e)
            foreach (var (dir, link) in e)
                if (Dirs.TryGetValue(dir, out var d) && (string?)link is { Length: > 0 } l) exits[d] = l;
        (int, int, int)? coords = r["coords"] is JsonObject c && c["x"] is not null && c["y"] is not null
            ? ((int)Math.Round((double)c["x"]!), (int)Math.Round((double)c["y"]!), (int)Math.Round((double?)c["z"] ?? 0))
            : null;
        return new Room(id, (string?)r["title"] ?? "", exits, coords);
    }

    private static async Task<JsonNode?> GetAsync(string path, CancellationToken cancel)
    {
        using var response = await Http.GetAsync(Site + path, cancel).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        return JsonNode.Parse(await response.Content.ReadAsStringAsync(cancel).ConfigureAwait(false));
    }

    // ------------------------------------------------------------------ building the azMUD map

    private static int Build(string path, List<Area> areas, Dictionary<string, string> continents)
    {
        if (File.Exists(path)) File.Delete(path);
        var db = CmudMapStore.CreateFile(path);
        var editor = new MapEditor(db) { RecordUndo = false };
        var continentZones = new Dictionary<string, int>(StringComparer.Ordinal);
        var roomIds = new Dictionary<string, int>(StringComparer.Ordinal);
        var links = new Dictionary<string, Link>(StringComparer.Ordinal);
        var count = 0;
        foreach (var area in areas)
        {
            if (!continentZones.TryGetValue(area.ContinentId, out var parent))
                continentZones[area.ContinentId] = parent = editor.AddZone(continents.GetValueOrDefault(area.ContinentId, area.ContinentId)).Id;
            var zone = editor.AddZone(area.Name, parent);
            foreach (var link in area.Links) links[link.Id] = link;
            // The parts of an area (mazes, separate sections) side by side.
            var left = 0;
            foreach (var (_, rooms) in area.Parts)
            {
                var placed = Layout(rooms, links, zone, left);
                foreach (var (room, (x, y, z)) in placed)
                {
                    roomIds[room.Id] = editor.AddRoom(zone.Id, x, y, z, room.Title).Id;
                    count++;
                }
                if (placed.Count > 0) left = placed.Values.Max(p => p.X) + zone.SpacingX * 3;
            }
        }
        // The exits, once every room exists (exits between areas too): two halves that lead to each other are one link.
        var done = new HashSet<string>(StringComparer.Ordinal);
        var byEnds = new Dictionary<(string From, string To, MapDir Dir), Link>();
        foreach (var link in links.Values)
            if (link.To is not null) byEnds.TryAdd((link.From, link.To, link.Dir), link);
        foreach (var link in links.Values)
        {
            if (done.Contains(link.Id) || link.To is null || !roomIds.TryGetValue(link.From, out var from) || !roomIds.TryGetValue(link.To, out var to)) continue;
            done.Add(link.Id);
            if (byEnds.TryGetValue((link.To, link.From, link.Dir.Reverse()), out var back) && !done.Contains(back.Id))
            {
                done.Add(back.Id);
                editor.LinkRooms(from, link.Dir, to, link.Dir.Reverse());
            }
            else editor.AddExit(from, to, link.Dir, MapDir.None);
        }
        db.Save();
        return count;
    }

    /// <summary>
    /// Places one part's rooms: Shattered Archive's own coordinates when it has them, otherwise from the first room
    /// outwards, one grid step per exit, the nearest free place when the step's is taken; rooms not reached start again
    /// to the right.
    /// </summary>
    private static Dictionary<Room, (int X, int Y, int Z)> Layout(List<Room> rooms, Dictionary<string, Link> links, MapZone zone, int left)
    {
        var placed = new Dictionary<Room, (int X, int Y, int Z)>();
        if (rooms.Count == 0) return placed;
        var (sx, sy) = (zone.SpacingX, zone.SpacingY);
        if (rooms.All(r => r.Coords is not null))
        {
            var minX = rooms.Min(r => r.Coords!.Value.X);
            var minY = rooms.Min(r => r.Coords!.Value.Y);
            foreach (var room in rooms)
            {
                var (x, y, z) = room.Coords!.Value;
                placed[room] = (left + (x - minX) * sx, (y - minY) * sy, z);
            }
            return placed;
        }
        var byId = rooms.ToDictionary(r => r.Id, StringComparer.Ordinal);
        var taken = new HashSet<(int, int, int)>();
        var nextStart = (X: left, Y: 0);
        foreach (var seed in rooms)
        {
            if (placed.ContainsKey(seed)) continue;
            var start = Free(taken, (nextStart.X, nextStart.Y, 0), sx, sy);
            placed[seed] = start;
            taken.Add(start);
            var queue = new Queue<Room>();
            queue.Enqueue(seed);
            while (queue.Count > 0)
            {
                var room = queue.Dequeue();
                var at = placed[room];
                foreach (var (dir, linkId) in room.Exits)
                {
                    if (!links.TryGetValue(linkId, out var link) || link.To is null || !byId.TryGetValue(link.To, out var next) || placed.ContainsKey(next)) continue;
                    var (dx, dy, dz) = dir.Delta();
                    var spot = Free(taken, (at.X + dx * sx, at.Y + dy * sy, at.Z + dz), sx, sy);
                    placed[next] = spot;
                    taken.Add(spot);
                    queue.Enqueue(next);
                }
            }
            // The next unreached group starts to the right of everything so far.
            nextStart = (placed.Values.Max(p => p.X) + sx * 2, 0);
        }
        return placed;
    }

    /// <summary>The wanted place if free, else the nearest free one around it (same level).</summary>
    private static (int X, int Y, int Z) Free(HashSet<(int, int, int)> taken, (int X, int Y, int Z) want, int sx, int sy)
    {
        if (!taken.Contains(want)) return want;
        for (var ring = 1; ring < 50; ring++)
            for (var dy = -ring; dy <= ring; dy++)
                for (var dx = -ring; dx <= ring; dx++)
                {
                    if (Math.Abs(dx) != ring && Math.Abs(dy) != ring) continue;
                    var spot = (want.X + dx * sx, want.Y + dy * sy, want.Z);
                    if (!taken.Contains(spot)) return spot;
                }
        return want;
    }
}
