using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Avalonia.Threading;
using AzMud.Client.Gmcp;

namespace AzMud.Mobile;

/// <summary>
/// The link to the Apple Watch companion app (the iOS app: WatchConnectivity, see AzMud.iOS/WatchLink.cs). Set by the
/// app's head; null where there is no watch (Android, the Mac preview).
/// </summary>
public interface IWatchLink
{
    /// <summary>Sends the watch the latest state (JSON). Only the newest matters; older ones may be dropped.</summary>
    void Publish(string json);

    /// <summary>A message from the watch (JSON: a command, a reply, or a request for the state), on any thread.</summary>
    Action<string>? Received { get; set; }
}

/// <summary>
/// What the watch shows, gathered from one session: the character, the connection, the gauges (HP, Mana, Moves), the
/// room, the tick, and the last lines of each captured window. The session that connected last owns the watch; what the
/// watch sends (a command, a reply to a window) goes to that session. UI thread.
/// </summary>
public sealed class WatchFeed
{
    public static IWatchLink? Platform { get; private set; }
    private static WatchFeed? _current;

    /// <summary>The Galaxy Watch app's version, once it has said (its "hello"); null for none or an Apple Watch.</summary>
    public static Version? WearVersion { get; private set; }

    /// <summary>Raised (UI thread) the first time a Galaxy Watch says which version it has.</summary>
    public static event Action<Version>? WearVersionKnown;

    // An update the phone offers the Galaxy Watch (More › Check for Updates): sent with the state until the watch has it.
    private static (string Version, string Url)? _wearUpdate;

    /// <summary>Tells a Galaxy Watch to download and install a version (it asks there before installing).</summary>
    public static void OfferWearUpdate(string version, string url)
    {
        _wearUpdate = (version, url);
        _current?.Changed();
    }

    /// <summary>Called by the app's head with its link (once, at start).</summary>
    public static void Start(IWatchLink link)
    {
        Platform = link;
        link.Received = json => Dispatcher.UIThread.Post(() => _current?.OnMessage(json));
    }

    private const int LinesPerWindow = 25;

    private readonly string _profile;
    private readonly Action<string> _send;
    private readonly Func<string, string?> _replyCommand;
    private readonly Func<string, bool> _inChat;
    private readonly Func<IReadOnlyList<string>> _chatWindows;
    private readonly Action<string> _sendQuietly;
    private List<string> _affects = new();
    /// <summary>Spells from GMCP (DSL's affect_data, add_affect, remove_affect): ticks left (negative: permanent) and the most seen.</summary>
    private readonly Dictionary<string, (int Ticks, int Longest)> _spells = new(StringComparer.OrdinalIgnoreCase);
    private bool _spellsFromGmcp;
    private string? _language;
    private IReadOnlyList<string>? _languages;
    private readonly List<GroupMember> _group = new();
    private long _lastGroupLine;      // ticks (UTC) of the last group line: a new "group" starts after a pause
    private long _quietGroupUntil;    // ticks (UTC): the reply to the watch's own "group" is kept off the screen until then

    private sealed record GroupMember(int Level, string Class, string Name, int Hp, int Mana, int Moves);

    // Level Up and the map, for the watch's Level Up and Here pages (set by the session view).
    private JsonObject? _levelUpInfo;
    private JsonArray _levelUpAreas = new();
    private string? _zone;
    private List<string> _exits = new();
    // The latest wrist tap (a run that fled, stopped or finished): the watch taps once per id while it is open.
    private JsonObject? _alert;
    private long _alertId;

    /// <summary>
    /// What the watch asks of Level Up: ("pause" | "resume" | "stop" | "start" | "walkstart" | "walk", area id or null).
    /// "start" starts where you are, "walkstart" walks to the area's start first, "walk" only walks there.
    /// </summary>
    public Action<string, string?>? LevelUpAction { get; set; }

    /// <summary>Whom you told or who told you lately, newest first (tell notifications offer them too).</summary>
    public IReadOnlyList<string> RecentTellPartners => _tellPartners;

    // Tells kept across restarts (group tells left out), and whom you told or who told you, newest first.
    private const int TellPartners = 8;
    private readonly List<string> _tellPartners = new();
    private readonly string _tellsFile;
    private bool _tellsDirty;
    private readonly DispatcherTimer _timer;
    private string? _character, _room;
    private bool _connected;
    private long _tickAt;   // when the tick comes (Unix ms), or 0: none known
    private long _nextId;
    private readonly List<(string Id, string Caption, double Value, double Max)> _gauges = new();
    private readonly List<WindowLines> _windows = new();
    private string? _lastSent;

    private sealed class WindowLines(string name)
    {
        public string Name { get; } = name;
        public string? Recipient;  // a tells window: whoever told you something last (or whom you told)
        public readonly List<(long Id, string Text)> Lines = new();
    }

    /// <param name="profile">The session's name (shown when the character's is not known yet).</param>
    /// <param name="send">Sends a command to the game, as typed.</param>
    /// <param name="replyCommand">A window's reply command ("tell", "gossip", …), or null when it has none.</param>
    /// <param name="inChat">Whether the phone's Chat lists a window (not the pinned Vitals, not one hidden from Chat).</param>
    /// <param name="chatWindows">Every window the phone's Chat lists, in its order: the watch lists them all, even empty.</param>
    /// <param name="sendQuietly">Sends a command without showing it (the watch's "group").</param>
    public WatchFeed(string profile, Action<string> send, Func<string, string?> replyCommand, Func<string, bool> inChat,
        Func<IReadOnlyList<string>> chatWindows, Action<string> sendQuietly)
    {
        _sendQuietly = sendQuietly;
        _chatWindows = chatWindows;
        _profile = profile;
        _send = send;
        _replyCommand = replyCommand;
        _inChat = inChat;
        _tellsFile = Path.Combine(MobilePaths.Home, "watch", "tells-" + string.Concat(profile.Select(c => char.IsLetterOrDigit(c) ? c : '_')) + ".json");
        LoadTells();
        // The watch follows the phone's theme (Prefs › Theme).
        AppTheme.Changed += () => Dispatcher.UIThread.Post(Changed);
        // At most one update a second: a busy fight changes the gauges many times a second.
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) =>
        {
            _timer.Stop();
            Publish();
        };
    }

    public void SetConnected(bool connected)
    {
        _lastSent = null;
        if (connected) _current = this;
        else if (_current != this) return;
        _connected = connected;
        if (!connected) _tickAt = 0;
        Changed();
    }

    /// <summary>A gauge (#GAUGE, the preset's HP/MP/MV from GMCP).</summary>
    public void Gauge(string id, string caption, double value, double max)
    {
        var index = _gauges.FindIndex(g => string.Equals(g.Id, id, StringComparison.OrdinalIgnoreCase));
        var gauge = (id, caption, value, max);
        if (index >= 0)
        {
            if (_gauges[index] == gauge) return;
            _gauges[index] = gauge;
        }
        else _gauges.Add(gauge);
        Changed();
    }

    private static readonly Regex TickText = new(@"\btick\s*:?\s*(\d+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>A status item's text (colour codes removed): "Tick: 23" (DSLPNP's TickBar) sets the tick.</summary>
    public void StatusItem(string text)
    {
        var match = TickText.Match(text);
        if (!match.Success || !int.TryParse(match.Groups[1].Value, out var seconds)) return;
        var at = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + seconds * 1000L;
        // The watch counts down by itself: send only when the phone's count disagrees (a new tick, a late timer).
        if (Math.Abs(at - _tickAt) < 1500) return;
        _tickAt = at;
        Changed();
    }

    /// <summary>A captured window's line (Chat).</summary>
    public void WindowLine(string window, string text)
    {
        text = text.Trim();
        if (text.Length == 0) return;
        var tells = _replyCommand(window) == "tell";
        // Group tells are the group's talk, not tells to answer: kept out of the tells window on the watch.
        if (tells && GroupTell.IsMatch(text)) return;
        var lines = _windows.Find(w => string.Equals(w.Name, window, StringComparison.OrdinalIgnoreCase));
        if (lines is null) lines = new WindowLines(window);
        else _windows.Remove(lines);
        // Newest window first, as Chat on the watch lists them.
        _windows.Insert(0, lines);
        lines.Lines.Add((++_nextId, text));
        if (lines.Lines.Count > LinesPerWindow) lines.Lines.RemoveAt(0);
        if (tells && TellLine.Match(text) is { Success: true } tell)
        {
            lines.Recipient = tell.Groups["from"].Success ? tell.Groups["from"].Value : tell.Groups["to"].Value;
            KeepPartner(lines.Recipient);
        }
        if (tells) _tellsDirty = true;
        Changed();
    }

    /// <summary>"Kael tells the group '…'", "You tell the group '…'", or a [Group] channel line.</summary>
    private static readonly Regex GroupTell = new(@"tells? the group|^\s*\[\s*group\s*\]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>Puts someone at the front of the tell partners (the watch's picker), as last told.</summary>
    private void KeepPartner(string name)
    {
        _tellPartners.RemoveAll(p => string.Equals(p, name, StringComparison.OrdinalIgnoreCase));
        _tellPartners.Insert(0, name);
        if (_tellPartners.Count > TellPartners) _tellPartners.RemoveAt(_tellPartners.Count - 1);
        _tellsDirty = true;
    }

    /// <summary>The tells windows' lines and the partners, as they were when the app last saved them.</summary>
    private void LoadTells()
    {
        try
        {
            if (!File.Exists(_tellsFile) || JsonNode.Parse(File.ReadAllText(_tellsFile)) is not JsonObject saved) return;
            if (saved["partners"] is JsonArray partners)
                foreach (var p in partners)
                    if ((string?)p is { Length: > 0 } name && _tellPartners.Count < TellPartners) _tellPartners.Add(name);
            if (saved["windows"] is JsonArray windows)
                foreach (var w in windows.OfType<JsonObject>())
                {
                    if ((string?)w["name"] is not { Length: > 0 } name) continue;
                    var lines = new WindowLines(name) { Recipient = (string?)w["to"] };
                    if (w["lines"] is JsonArray texts)
                        foreach (var t in texts)
                            if ((string?)t is { Length: > 0 } text) lines.Lines.Add((++_nextId, text));
                    _windows.Add(lines);
                }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidOperationException) { }
    }

    private void SaveTells()
    {
        _tellsDirty = false;
        try
        {
            var windows = new JsonArray();
            foreach (var w in _windows.Where(w => _replyCommand(w.Name) == "tell"))
                windows.Add((JsonNode)new JsonObject
                {
                    ["name"] = w.Name, ["to"] = w.Recipient,
                    ["lines"] = new JsonArray(w.Lines.Select(l => (JsonNode?)l.Text).ToArray()),
                });
            var saved = new JsonObject
            {
                ["partners"] = new JsonArray(_tellPartners.Select(p => (JsonNode?)p).ToArray()),
                ["windows"] = windows,
            };
            Directory.CreateDirectory(Path.GetDirectoryName(_tellsFile)!);
            File.WriteAllText(_tellsFile, saved.ToJsonString());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    // ------------------------------------------------------------------ Level Up and the map

    /// <summary>The run as the watch's Level Up page shows it (null: not running).</summary>
    public void SetLevelUpInfo(JsonObject? info)
    {
        if (info?.ToJsonString() == _levelUpInfo?.ToJsonString()) return;
        _levelUpInfo = info;
        Changed();
    }

    /// <summary>The areas the watch can start ({id, name, levels, steps, start, walk, chosen}), the chosen one first.</summary>
    public void SetLevelUpAreas(JsonArray areas)
    {
        if (areas.ToJsonString() == _levelUpAreas.ToJsonString()) return;
        _levelUpAreas = areas;
        Changed();
    }

    /// <summary>The map's area for the room the character is in (Here on the watch), or null.</summary>
    public void SetZone(string? zone)
    {
        if (zone == _zone) return;
        _zone = zone;
        Changed();
    }

    /// <summary>A tap on the wrist (a run fled, stopped or finished): the watch shows it and taps, if it is open.</summary>
    public void Alert(string title, string text)
    {
        _alert = new JsonObject { ["id"] = ++_alertId, ["title"] = title, ["text"] = text };
        Changed();
    }

    /// <summary>"Kael tells you '…'" (or "[Tells] Kael tells you…") and "You tell Kael '…'".</summary>
    private static readonly Regex TellLine = new(@"^\s*(?:\[[^\]]*\]\s*)?(?:(?<from>[A-Z][A-Za-z']+) tells you|You tell (?<to>[A-Za-z']+))");

    /// <summary>
    /// New GMCP data (the session's script thread: the store is read there). The character (login_data.name) and the
    /// room's name, from whichever package carries one.
    /// </summary>
    public void Gmcp(GmcpStore store, string package)
    {
        Spells(store, package);
        string? character = null, room = null;
        if (package.StartsWith("login_data", StringComparison.OrdinalIgnoreCase)) character = store.GetText("login_data.name");
        if (package.Contains("room", StringComparison.OrdinalIgnoreCase) || package.StartsWith("char", StringComparison.OrdinalIgnoreCase))
            room = RoomName(store);
        if (character is null && room is null) return;
        Dispatcher.UIThread.Post(() =>
        {
            var changed = false;
            if (character is { Length: > 0 } && character != _character) { _character = character; changed = true; }
            if (room is { Length: > 0 } && room != _room) { _room = room; changed = true; }
            if (changed) Changed();
        });
    }

    private string _levelUp = "";
    private bool _levelUpRunning;

    /// <summary>Level Up's line ("Asylum · room 4/39 · elf"; empty when it isn't running) for the watch's Vitals.</summary>
    public void SetLevelUp(string summary, bool running)
    {
        if (summary == _levelUp && running == _levelUpRunning) return;
        _levelUp = summary;
        _levelUpRunning = running;
        Changed();
    }

    /// <summary>The status window's text (the phone's affects panel, the shield): its lines, colour codes left out.</summary>
    public void Affects(string text)
    {
        var lines = AzMud.ZScript.Runtime.DisplayText.ToLines(text).Select(l => l.Text.TrimEnd()).Where(l => l.Trim().Length > 0).ToList();
        if (lines.SequenceEqual(_affects)) return;
        _affects = lines;
        Changed();
    }

    /// <summary>The language the character speaks now (GMCP char_data.language).</summary>
    public void SetLanguage(string? language)
    {
        language = language?.Trim().ToLowerInvariant();
        if (language == _language) return;
        _language = language;
        Changed();
    }

    /// <summary>The languages the character can speak (DSL's "You can speak: …"), or null while not known.</summary>
    public void SetKnownLanguages(IReadOnlyList<string>? languages)
    {
        _languages = languages;
        Changed();
    }

    /// <summary>A window's reply command is said in a language (gossip, clan, tells, kingdom): the watch offers the language.</summary>
    private static bool Spoken(string? command) => command is "gossip" or "cgossip" or "clan" or "tell" or "king";

    private static readonly Regex GroupLineText = new(
        @"^\s*\[\s*(\d+)\s+([^\]]+?)\s*\]\s+(\S+)\s+(\d+)%\s*hp\s+(\d+)%\s*mana\s+(\d+)%\s*mv",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex GroupHeader = new(@"^\s*\S+'s group:\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    /// A line from the game before the screen gets it (the connection's thread): DSL's group list ("[51 Ovt] Dontei 100%
    /// hp 100% mana 100% mv") updates the watch's Group. True keeps the line off the screen: the reply to a "group" the
    /// watch asked for.
    /// </summary>
    public bool GroupLine(string text)
    {
        var now = DateTime.UtcNow.Ticks;
        var quiet = now < Volatile.Read(ref _quietGroupUntil);
        if (GroupHeader.IsMatch(text)) return quiet;
        var match = GroupLineText.Match(text);
        if (!match.Success) return false;
        var member = new GroupMember(int.Parse(match.Groups[1].Value), match.Groups[2].Value.Trim(), match.Groups[3].Value,
            int.Parse(match.Groups[4].Value), int.Parse(match.Groups[5].Value), int.Parse(match.Groups[6].Value));
        Dispatcher.UIThread.Post(() =>
        {
            // The lines of one "group" come together: one after a pause starts the list again.
            if (now - _lastGroupLine > TimeSpan.FromSeconds(2).Ticks) _group.Clear();
            _lastGroupLine = now;
            _group.RemoveAll(m => string.Equals(m.Name, member.Name, StringComparison.OrdinalIgnoreCase));
            _group.Add(member);
            Changed();
        });
        return quiet;
    }

    private readonly List<string> _recent = new();
    private static readonly Regex ExitsLine = new(@"^\s*\[\s*Exits:", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    /// A line of the game's output. DSL (like most ROM MUDs) shows a room as its name on a line of its own, the
    /// description (its first line indented two spaces), a blank line and " [Exits: …]": at the exits line, the room's
    /// name is the line before the description (with brief descriptions, the last line before the exits).
    /// </summary>
    public void OutputLine(string text)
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
        // Brief: no description, so the name is the last line with text.
        name ??= _recent.LastOrDefault(l => l.Trim().Length > 0);
        _recent.Clear();
        var exits = Exits(text);
        var exitsChanged = !exits.SequenceEqual(_exits);
        if (exitsChanged) _exits = exits;
        name = name?.Trim();
        if (name is not { Length: > 0 and <= 80 } || name.EndsWith('>') || name.StartsWith('[') || name == _room)
        {
            if (exitsChanged) Changed();
            return;
        }
        _room = name;
        Changed();
    }

    private static readonly Dictionary<string, string> ShortDirections = new(StringComparer.OrdinalIgnoreCase)
    {
        ["north"] = "n", ["south"] = "s", ["east"] = "e", ["west"] = "w", ["up"] = "u", ["down"] = "d",
        ["northeast"] = "ne", ["northwest"] = "nw", ["southeast"] = "se", ["southwest"] = "sw",
    };

    /// <summary>" [Exits: north east (west) up]": the ways out as the commands that take them (n, e, w, u); doors in brackets too.</summary>
    private static List<string> Exits(string line)
    {
        var start = line.IndexOf(':');
        var end = line.LastIndexOf(']');
        if (start < 0 || end <= start) return [];
        var list = new List<string>();
        foreach (var word in line[(start + 1)..end].Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var dir = word.Trim('(', ')', '[', ']', '<', '>', '*', '.', ',');
            if (dir.Length == 0 || dir.Equals("none", StringComparison.OrdinalIgnoreCase)) continue;
            var command = ShortDirections.GetValueOrDefault(dir, dir.ToLowerInvariant());
            if (!list.Contains(command)) list.Add(command);
        }
        return list;
    }

    /// <summary>
    /// The affects as the watch lists them, from GMCP: affect_data (every spell, {"affects":[{"n":name,"d":ticks}]}) sets
    /// them all, add_affect one, remove_affect drops one, and each tick counts them down.
    /// </summary>
    private void Spells(GmcpStore store, string package)
    {
        var name = package.ToLowerInvariant();
        if (name is not ("affect_data" or "add_affect" or "remove_affect" or "tick")) return;
        JsonNode? data = null;
        if (name != "tick" && store.Data.TryGetValue(package, out var json))
        {
            try { data = JsonNode.Parse(json); }
            catch (System.Text.Json.JsonException) { return; }
        }
        Dispatcher.UIThread.Post(() =>
        {
            switch (name)
            {
                case "affect_data":
                    _spells.Clear();
                    if (data?["affects"] is JsonArray list)
                        foreach (var spell in list) AddSpell(spell);
                    break;
                case "add_affect":
                    AddSpell(data);
                    break;
                case "remove_affect":
                    if (Text(data?["n"]) is { Length: > 0 } gone) _spells.Remove(gone);
                    break;
                case "tick":
                    foreach (var key in _spells.Keys.ToList())
                        if (_spells[key].Ticks > 0) _spells[key] = (_spells[key].Ticks - 1, _spells[key].Longest);
                    break;
            }
            if (name != "tick") _spellsFromGmcp = true;
            Changed();
        });
    }

    private void AddSpell(JsonNode? spell)
    {
        if (Text(spell?["n"]) is not { Length: > 0 } name) return;
        var ticks = int.TryParse(Text(spell?["d"]), out var d) ? d : -1;
        var longest = _spells.TryGetValue(name, out var old) ? Math.Max(old.Longest, ticks) : ticks;
        _spells[name] = (ticks, Math.Max(longest, ticks));
    }

    /// <summary>A GMCP value as text, whether it came as a string or a number.</summary>
    private static string? Text(JsonNode? node) => node is JsonValue value
        ? value.TryGetValue<string>(out var s) ? s : value.ToJsonString()
        : null;

    /// <summary>The paths a MUD's room name usually comes in (IRE's Room.Info, DSL's, and the common variants).</summary>
    private static readonly string[] RoomPaths =
    [
        "room_data.name", "room_data.room_name", "room_data.title", "room.info.name", "room.name", "room_info.name",
        "char_data.room_name", "char_data.room", "char_data.location", "char.status.room",
    ];

    private static string? RoomName(GmcpStore store)
    {
        foreach (var path in RoomPaths)
            if (store.GetText(path) is { Length: > 0 } name && !name.StartsWith('{') && !name.StartsWith('['))
                return Plain(name);
        return null;
    }

    /// <summary>Colour codes ({R, ANSI) left out: the watch shows plain text.</summary>
    private static string Plain(string text) => AzMud.ZScript.Runtime.DisplayText.ToLine(text).Text.Trim();

    private void Changed()
    {
        if (_current != this && _current is not null) return;
        _current ??= this;
        if (!_timer.IsEnabled) _timer.Start();
    }

    private void Publish()
    {
        if (_tellsDirty) SaveTells();
        if (Platform is null) return;
        var json = State().ToJsonString();
        if (json == _lastSent) return;
        _lastSent = json;
        Platform.Publish(json);
    }

    /// <summary>The theme's colours the watch uses, as #RRGGBB.</summary>
    private static JsonObject ThemeColors()
    {
        static string Hex(Avalonia.Media.IBrush brush) =>
            brush is Avalonia.Media.ISolidColorBrush { Color: var c } ? $"#{c.R:X2}{c.G:X2}{c.B:X2}" : "#000000";
        return new JsonObject
        {
            ["id"] = AppTheme.Current.Id,
            ["background"] = Hex(AppTheme.OutputBackground), ["text"] = Hex(AppTheme.Text), ["muted"] = Hex(AppTheme.Muted),
            ["accent"] = Hex(AppTheme.Accent), ["onAccent"] = Hex(AppTheme.OnAccent), ["key"] = Hex(AppTheme.Key),
            ["track"] = Hex(AppTheme.Track), ["hp"] = Hex(AppTheme.Hp), ["mp"] = Hex(AppTheme.Mp), ["mv"] = Hex(AppTheme.Mv),
        };
    }

    private JsonObject State()
    {
        var gauges = new JsonArray();
        foreach (var (id, caption, value, max) in _gauges.Take(4))
            gauges.Add((JsonNode)new JsonObject { ["id"] = id, ["caption"] = caption.Length > 0 ? caption : id, ["value"] = value, ["max"] = max });
        var windows = new JsonArray();
        // Those with lines first, newest first; then the rest of Chat's windows, empty, in Chat's order.
        var all = _windows.Where(w => _inChat(w.Name)).ToList();
        foreach (var name in _chatWindows())
            if (!all.Any(w => string.Equals(w.Name, name, StringComparison.OrdinalIgnoreCase)))
                all.Add(new WindowLines(name));
        foreach (var window in all)
        {
            var lines = new JsonArray();
            foreach (var (id, text) in window.Lines) lines.Add((JsonNode)new JsonObject { ["id"] = id, ["text"] = text });
            var command = _replyCommand(window.Name);
            string? reply = command switch
            {
                null => null,
                "tell" when window.Recipient is { } who => $"tell {who.ToLowerInvariant()}",
                "tell" => _tellPartners.Count > 0 ? "tell" : null, // the watch picks whom
                _ => command,
            };
            windows.Add((JsonNode)new JsonObject
            {
                ["name"] = window.Name, ["reply"] = reply, ["to"] = command == "tell" ? window.Recipient : null,
                ["spoken"] = Spoken(command), ["lines"] = lines,
                // Tells: whom the watch can tell back (newest first), for its picker.
                ["partners"] = command == "tell" ? new JsonArray(_tellPartners.Select(p => (JsonNode?)p).ToArray()) : null,
            });
        }
        return new JsonObject
        {
            ["type"] = "state",
            ["levelUp"] = _levelUp.Length > 0 ? _levelUp : null,
            ["levelUpInfo"] = _levelUpInfo?.DeepClone(),
            ["levelUpAreas"] = _levelUpAreas.DeepClone(),
            ["zone"] = _zone,
            ["exits"] = new JsonArray(_exits.Select(e => (JsonNode?)e).ToArray()),
            ["alert"] = _alert?.DeepClone(),
            ["wearUpdate"] = _wearUpdate is { } update ? new JsonObject { ["version"] = update.Version, ["url"] = update.Url } : null,
            ["theme"] = ThemeColors(),
            ["character"] = _character ?? _profile,
            ["session"] = _profile,
            ["connected"] = _connected,
            ["room"] = _room,
            ["tickAt"] = _tickAt > 0 ? JsonValue.Create(_tickAt) : null,
            ["gauges"] = gauges,
            ["windows"] = windows,
            // From GMCP when the MUD sends spells (DSL); otherwise the status window's lines.
            ["affects"] = _spellsFromGmcp ? new JsonArray() : new JsonArray(_affects.Select(a => (JsonNode?)a).ToArray()),
            ["spells"] = new JsonArray(_spells.Select(s => (JsonNode?)new JsonObject
            {
                ["name"] = s.Key, ["ticks"] = s.Value.Ticks, ["longest"] = s.Value.Longest,
            }).ToArray()),
            ["group"] = new JsonArray(_group.Select(m => (JsonNode?)new JsonObject
            {
                ["level"] = m.Level, ["class"] = m.Class, ["name"] = m.Name, ["hp"] = m.Hp, ["mana"] = m.Mana, ["moves"] = m.Moves,
            }).ToArray()),
            ["language"] = _language,
            ["languages"] = _languages is null ? null : new JsonArray(_languages.Select(l => (JsonNode?)l).ToArray()),
        };
    }

    /// <summary>From the watch: {"type":"command","text":"n"}, {"type":"reply","window":"Tells","text":"omw"}, {"type":"hello"}.</summary>
    private void OnMessage(string json)
    {
        JsonObject? message;
        try { message = JsonNode.Parse(json) as JsonObject; }
        catch (System.Text.Json.JsonException) { return; }
        if (message is null) return;
        var type = (string?)message["type"];
        var text = ((string?)message["text"])?.Trim() ?? "";
        switch (type)
        {
            case "hello":
                if ((string?)message["platform"] == "wear" && AppUpdates.ParseVersion((string?)message["version"]) is { } wear)
                {
                    var first = WearVersion is null;
                    WearVersion = wear;
                    if (_wearUpdate is { } offered && AppUpdates.ParseVersion(offered.Version) is { } v && v <= wear) _wearUpdate = null;
                    if (first) WearVersionKnown?.Invoke(wear);
                }
                _lastSent = null;
                Publish();
                break;
            case "group" when _connected:
                Volatile.Write(ref _quietGroupUntil, DateTime.UtcNow.AddSeconds(5).Ticks);
                _sendQuietly("group");
                break;
            case "command" when text.Length > 0 && _connected:
                _send(text);
                break;
            case "reply" when text.Length > 0 && _connected:
                var window = _windows.Find(w => string.Equals(w.Name, (string?)message["window"], StringComparison.OrdinalIgnoreCase));
                var command = _replyCommand(window?.Name ?? (string?)message["window"] ?? "");
                // A tell goes to whom the watch picked ("to"), else to whoever told you last.
                var to = ((string?)message["to"])?.Trim();
                if (command == "tell" && (to is { Length: > 0 } ? to : window?.Recipient) is { } who)
                {
                    _send($"tell {who} {text}");
                    KeepPartner(who);
                    Changed();
                }
                else if (command is not null && command != "tell") _send($"{command} {text}");
                break;
            case "levelup" when _connected && (string?)message["action"] is { Length: > 0 } action:
                LevelUpAction?.Invoke(action, (string?)message["area"]);
                break;
        }
    }
}
