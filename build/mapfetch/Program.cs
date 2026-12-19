// Writes Shattered Archive's world map as an azMUD map for the touch app's release (see MapFetch.csproj), and Level Up's
// mapped areas beside it (levelup-areas.json: {"areas":[…each area as the site sends it…]}, as LevelUpCatalog keeps them).
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using AzMud.Mobile.Maps;

var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
var output = args.Length > 0 ? Path.GetFullPath(args[0]) : Path.Combine(root, "src", "AzMud.Mobile", "Presets", "Maps", "DSLMud.dbm");
Directory.CreateDirectory(Path.GetDirectoryName(output)!);
var progress = new Progress<string>(line => Console.WriteLine(line));
try
{
    var (areas, rooms) = await ShatteredMaps.DownloadAsync(output, progress);
    // Progress reports arrive on the thread pool: let the last ones print first.
    await Task.Delay(200);
    Console.WriteLine($"{areas} areas, {rooms:N0} rooms: {output} ({new FileInfo(output).Length / 1024.0 / 1024.0:0.0} MB)");

    using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
    http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("azMUD", "1.0"));
    async Task<JsonNode?> Get(string path) => JsonNode.Parse(await http.GetStringAsync(ShatteredMaps.Site + path));
    var slugs = ((await Get("/maps/autoleveling/areas"))?["areas"] as JsonArray ?? new JsonArray())
        .Select(a => (string?)a?["slug"]).OfType<string>().ToList();
    var list = new JsonArray();
    foreach (var slug in slugs)
    {
        Console.WriteLine("Level Up area: " + slug);
        if (await Get("/maps/autoleveling/areas/" + Uri.EscapeDataString(slug)) is JsonObject area) list.Add(area);
    }
    var levelUp = Path.Combine(Path.GetDirectoryName(output)!, "levelup-areas.json");
    await File.WriteAllTextAsync(levelUp, new JsonObject { ["areas"] = list }.ToJsonString());
    Console.WriteLine($"{list.Count} Level Up areas: {levelUp}");
    return 0;
}
catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or InvalidDataException or System.Text.Json.JsonException)
{
    Console.Error.WriteLine("error: the map could not be downloaded: " + ex.Message);
    return 1;
}
