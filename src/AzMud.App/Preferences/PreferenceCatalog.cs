using System.Globalization;
using AzMud.App.Services;
using AzMud.Client.Ansi;
using AzMud.Client.Gmcp;
using AzMud.Core.Model;
using AzMud.Mapper.Services;
using AzMud.Mapper.Tracking;
using static AzMud.App.Preferences.PreferenceValues;

namespace AzMud.App.Preferences;

/// <summary>
/// The preferences registry: every preference azMUD implements, with its cMUD <c>%pref</c> ID (or azMUD's own id), its
/// place in the Preferences window, type, default, scope and storage. Consumers read the values through
/// <see cref="PreferenceService"/>; <see cref="PreferenceDefinition.Target"/> says which of them re-apply a change.
/// </summary>
/// <remarks>
/// Storage keeps the keys azMUD used before the registry, so existing files load unchanged: the typed properties of
/// <see cref="AppPreferences"/>, the <c>azmud.mapper.*</c>, <c>azmud.gmcp.*</c>, <c>azmud.sounds</c> and
/// <c>pref.zMUDCompat</c> profile options and <see cref="Profile.Syntax"/>. New application-wide values go to
/// <see cref="AppPreferences.Values"/> under the id, new per-session values to <c>Profile.Options["pref.&lt;id&gt;"]</c>,
/// which is also where <c>%pref</c> kept every value before (so those are re-applied now).
/// </remarks>
public sealed partial class PreferenceCatalog
{
    /// <summary>
    /// The categories of the Preferences window (the list on the left), in order, each with its pages (the tabs across
    /// the top) in order: cMUD 3.34's, as <c>docs/reference/cmud-preferences-ui.md</c> transcribes them, with azMUD's own
    /// pages (<see cref="AzMudPages"/>) after cMUD's in their category and azMUD's Mapper category last. A page or category
    /// without a preference azMUD implements is not shown (Backups, Packages, DNS Lookup, the GSL tabs, SSH...). The
    /// Mapper category and GMCP room data only open Map Preferences, where their options are (<see cref="LinkPages"/>).
    /// </summary>
    public static IReadOnlyList<(string Category, string[] Pages)> Layout { get; } =
    [
        ("User Interface", ["Command line", "Spelling", "Window options", "Backups", "Buttons", "Package editor", "Updates"]),
        ("Session", ["Emulation", "Keyboard", "Scrollback", "Logging", "Word wrap", "Prompt", "Anti spam"]),
        ("Scripting", ["General Scripting", "Special Characters", "Slow walking", "Packages", "Tick timer", "cMUD Compatibility"]),
        ("Network", ["Proxy server", "Connection", "DNS Lookup"]),
        // cMUD's Styles is a tree of styles; azMUD's tabs are the tree's folders, and its colour schemes.
        ("Styles", ["General", "Session", "Syntax Editor", "Schemes"]),
        ("ANSI Colors", ["Attributes", "Foreground Colors", "Background Colors", "Color Syntax"]),
        ("Sounds", ["Sounds"]),
        ("MSP", ["Sound Protocol (MSP) Options", "MSP Sounds"]),
        ("MXP", ["MXP/HTML Options", "MXP Elements", "MXP Entities", "MXP Tags"]),
        ("Protocols", ["GMCP", "General GSL", "GSL Colors", "GSL Variables", "GSL Values", "GMCP room data"]),
        ("SSH", ["General", "Algorithms", "Terminal", "Environment"]),
        // azMUD's: the Claude assistant, shown only while Claude Code is installed (PreferenceCatalog.Agents.cs).
        ("Agents", ["Claude"]),
        ("Mapper", ["Map Preferences"]),
    ];

    /// <summary>The pages ("Category/Page") and categories of <see cref="Layout"/> that are azMUD's own, not cMUD's.</summary>
    public static IReadOnlySet<string> AzMudPages { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "User Interface/Package editor", "User Interface/Updates", "Scripting/Tick timer", "Scripting/cMUD Compatibility", "Styles/Schemes", "Protocols/GMCP room data",
        "Mapper", "Mapper/Map Preferences", "Agents", "Agents/Claude",
    };

    /// <summary>
    /// The pages whose options moved to Map Preferences (<see cref="MapPreferenceCatalog"/>, cMUD's mapper window, with
    /// the map's own options): the page says so and its button opens Map Preferences where they are. Their
    /// <c>%pref</c> IDs are unchanged.
    /// </summary>
    public static IReadOnlyDictionary<string, PreferenceLink> LinkPages { get; } = new Dictionary<string, PreferenceLink>(StringComparer.OrdinalIgnoreCase)
    {
        ["Mapper/Map Preferences"] = new(
            "The mapper's preferences are in Map Preferences, as in cMUD: the map's own (saved in the map's .ini, for every " +
            "session that uses the map) and this session's (the room capture, failed moves and walking). The map panel's " +
            "Edit › Map Properties and Config › Configuration Settings open it too.",
            "Open Map Preferences…", null),
        ["Protocols/GMCP room data"] = new(
            "Where the mapper finds the room in GMCP (the message and the paths of its fields) is set in Map Preferences › " +
            "Configuration › Room data, with the other ways the mapper reads rooms.",
            "Open Room data…", MapPreferenceCatalog.RoomDataPath),
    };

    /// <summary>
    /// cMUD's order of the options on a page, where the definitions' order differs: the ids listed come first, in this
    /// order, and the page's other preferences (azMUD's own) follow in the order they are defined.
    /// </summary>
    /// <summary>azMUD's <c>AutoCorrectList</c>: the auto-correct list (<see cref="AzMud.App.Spelling.AutoCorrectList"/>).</summary>
    public const string AutoCorrectListId = "AutoCorrectList";

    /// <summary>azMUD's <c>CommandLinePosition</c>: "bottom" (cMUD's) or "top".</summary>
    public const string CommandLinePositionId = "CommandLinePosition";

    private static Dictionary<string, string[]> PageOrder => new(StringComparer.OrdinalIgnoreCase)
    {
        ["User Interface/Command line"] =
        [
            "SmartCom", "AutoClear", "WrapCommand", "MacroOverride", "CtrlAlt", "Clock", "TwentyFourhr", "ShowTickTimer", "AnyMacro", "CharMacros",
            "TabExpandAliases", "TabOutputWords", "ForceLower", "HistoryNum", "HistoryMinLength", "BellColumn", "ColumnNum",
        ],
        ["Session/Keyboard"] = ["CharMode", "LocalEcho"],
        ["User Interface/Window options"] = ["AutoFront", "Activity", "AutoCopySelection"],
        ["User Interface/Buttons"] = ["Toolbar1", "Toolbar2", "Toolbar3", "Toolbar4", "DefButtonWidth", "DefButtonHeight"],
        ["User Interface/Spelling"] = ["SpellCheck", "AutoCorrect", "SpellCommands", "SpellFunctions", "SpellVars", "SpellAliases", "IgnoreFirst"],
        ["Session/Emulation"] = ["DoVT100", "DoMCP", "DoPueblo", "TelnetOptions", "DoMXP", "DoMCCP", "DoNAWS", "DoEOR", "TermType"],
        ["Session/Scrollback"] = ["MemMain", "MemChild", "SplitScroll", "ShowTime", "DeltaTime", TimestampFormatId],
        ["Session/Logging"] = ["LogCommands", "LogAfterTrig", "LogANSI", "LogTimestamps", "SaveScrollback"],
        ["Scripting/Special Characters"] =
        [
            "iComChar", "ComCharEn", "iSepChar", "SepCharEn", "iVarChar", "VarCharEn", "iParamChar", "ParamCharEn", "iFocusChar", "FocusCharEn",
            "ClassCharEn", "iLineQuoteChar", "LineQuoteCharEn", "iHistChar", "HistCharEn", "iQuoteChar", "QuoteCharEn", "DBCharEn", "iMoveChar", "MoveCharEn",
            "iMapDirChar", "MapDirCharEn",
        ],
        ["Scripting/Slow walking"] = ["AbortWalk", "WalkTimeout"],
        ["Network/Connection"] = ["AutoConnect", "ConnTime", "ConnTime2", "ConnTimeout", "ConnTimer"],
        ["Styles/General"] = ["InputFontName", "InputFontSize", "StatusFontName", "StatusFontSize", "StatusColor", "StatusBackColor", "EditorFontName", "EditorFontSize"],
        ["Styles/Session"] = ["OutputFontName", "OutputFontSize", "VerticalAdjust", "DefColor", "DefBackColor", "MessageColor", "CommandColor", "CommandStyle", "HighlightColor", "UrlLinks"],
        ["ANSI Colors/Foreground Colors"] = [.. Enumerable.Range(0, 16).Select(n => $"ForeCol{n}")],
        ["ANSI Colors/Background Colors"] = [.. Enumerable.Range(0, 8).Select(n => $"BackCol{n}"), "LockBack"],
        ["MSP/Sound Protocol (MSP) Options"] = ["DoMSP", "EchoMSP", "InlineMSP", "DownloadSound", "DownloadPlay", "SoundURL"],
        ["MXP/MXP/HTML Options"] = ["ReportRelocate", "PuebloDetect", "PuebloPopup", "MXPCommandMenu", "MXPStatus", "DownloadImage", "MXPGauges", "MXPStatbar", "MXPDebug"],
    };

    /// <summary>
    /// How a page's options fall into groups (the window shows each group as a block of its own): the id that starts each
    /// group after the first, with the group's title if it has one. They follow cMUD's gaps between options and its group
    /// boxes (Proxy server's SOCKS and Telnet; <c>docs/reference/cmud-preferences-ui.md</c>), with azMUD's own options in
    /// a group after cMUD's. A page not listed is one group.
    /// </summary>
    public static IReadOnlyDictionary<string, (string FirstId, string? Title)[]> PageGroups { get; } =
        new Dictionary<string, (string, string?)[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["User Interface/Command line"] = [("AnyMacro", null), ("HistoryNum", null), ("ScrollOnInput", null)],
            ["Session/Keyboard"] = [("KeypadNav", null)],
            ["User Interface/Spelling"] = [("SpellCommands", null), ("SpellCheckEditor", null), (AutoCorrectListId, null)],
            ["User Interface/Window options"] =
                [("AutoCopySelection", null), ("ThemeName", null), ("ShowSessionsOnStartup", null), ("AutoSaveLayout", null), ("StayOnTop", null)],
            ["User Interface/Buttons"] = [("DefButtonWidth", null), ("ButtonBarStyle", null)],
            ["Session/Emulation"] = [("TelnetOptions", null), ("DoCharset", null)],
            ["Session/Scrollback"] = [("SplitScroll", null), ("ShowTime", null)],
            ["Session/Logging"] = [("LogGagged", null)],
            ["Session/Word wrap"] = [("WrapCol", null)],
            ["Scripting/Tick timer"] = [("TickMargin", null)],
            ["Network/Proxy server"] = [("ProxyHost", "SOCKS"), ("TelnetHost", "Telnet")],
            ["Network/Connection"] = [("ConnTimeout", null), ("UseTls", null)],
            ["Styles/General"] = [("StatusFontName", null), ("EditorFontName", null)],
            ["Styles/Syntax Editor"] = [("ppSpaceBefore", "Pretty printing")],
            ["Styles/Session"] = [("MessageColor", null)],
            ["ANSI Colors/Background Colors"] = [("LockBack", null)],
            ["ANSI Colors/Color Syntax"] = [("colsyxFore", null), ("colstxFore0", null), ("colstxBack0", null)],
            ["Sounds/Sounds"] = [("BeepSound", null), ("SoundDir", null)],
            ["MSP/Sound Protocol (MSP) Options"] = [("DownloadSound", null)],
            ["MXP/MXP/HTML Options"] = [("PuebloDetect", "Pueblo emulation"), ("MXPCommandMenu", null)],
            ["Protocols/GMCP"] = [("GmcpModulesAdd", null), ("GmcpMerge", null), ("GmcpVitalsGauges", null), ("GmcpMedia", null)],
        };

    /// <summary>
    /// The pages of the window before it followed cMUD's layout, and cMUD 2's names, mapped to where they are now, so a
    /// "Category/Page" saved or typed with the older names still opens the right tab (<see cref="ResolvePage"/>).
    /// </summary>
    private static readonly Dictionary<string, string> PageAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["General"] = "User Interface",
        ["General/Appearance"] = "User Interface/Window options",
        ["General/Startup"] = "User Interface/Window options",
        ["General/Buttons"] = "User Interface/Buttons",
        ["General/Package editor"] = "User Interface/Package editor",
        ["General/Editor colours"] = "Styles/Syntax Editor",
        ["Display"] = "Styles/Session",
        ["Display/Fonts"] = "Styles/Session",
        ["Display/Scrollback"] = "Session/Scrollback",
        ["Display/Timestamps"] = "Session/Scrollback",
        ["Display/Word wrap"] = "Session/Word wrap",
        ["Display/Links"] = "Styles/Session",
        ["Fonts"] = "Styles/Session",
        ["Colours"] = "ANSI Colors",
        ["Colors"] = "ANSI Colors",
        ["ANSI Color"] = "ANSI Colors",
        ["Colours/Schemes"] = "Styles/Schemes",
        ["Colors/Schemes"] = "Styles/Schemes",
        ["Colours/ANSI attributes"] = "ANSI Colors/Attributes",
        ["Colours/Foreground"] = "ANSI Colors/Foreground Colors",
        ["Colours/Background"] = "ANSI Colors/Background Colors",
        ["Colours/Colour syntax"] = "ANSI Colors/Color Syntax",
        ["Colors/Color Syntax"] = "ANSI Colors/Color Syntax",
        ["Command line"] = "User Interface/Command line",
        ["Command line/Command line"] = "User Interface/Command line",
        ["Command line/Completion"] = "User Interface/Command line",
        ["Command line/Spelling"] = "User Interface/Spelling",
        ["Keyboard"] = "Session/Keyboard",
        ["Keyboard/Keys"] = "Session/Keyboard",
        ["Scripting/General"] = "Scripting/General Scripting",
        ["Session/Connection"] = "Network/Connection",
        ["Session/Proxy"] = "Network/Proxy server",
        ["Session/Prompt and echo"] = "Session/Prompt",
        ["Session/Anti-spam"] = "Session/Anti spam",
        ["Telnet and protocols"] = "Session/Emulation",
        ["Telnet and protocols/Emulation"] = "Session/Emulation",
        ["Telnet and protocols/GMCP"] = "Protocols/GMCP",
        ["Telnet and protocols/GMCP room data"] = "Protocols/GMCP room data",
        ["Telnet and protocols/MXP"] = "MXP",
        ["Telnet and protocols/MSP"] = "MSP",
        ["Logging"] = "Session/Logging",
        ["Logging/Logging"] = "Session/Logging",
        ["Sounds/Downloads"] = "MSP",
        ["Simutronics"] = "Protocols",
    };

    /// <summary>
    /// The current "Category/Page" (or "Category") for <paramref name="path"/>: an older name is mapped to where the page
    /// is now (<see cref="PageAliases"/>); any other path is returned as it is. A page the older category did not have
    /// falls back to where the category went.
    /// </summary>
    public static string ResolvePage(string path)
    {
        var parts = path.Split('/', 2, StringSplitOptions.TrimEntries);
        var trimmed = string.Join('/', parts);
        if (PageAliases.TryGetValue(trimmed, out var alias)) return alias;
        if (parts.Length == 2 && !Layout.Any(c => string.Equals(c.Category, parts[0], StringComparison.OrdinalIgnoreCase)) &&
            PageAliases.TryGetValue(parts[0], out var category))
            return category;
        return trimmed;
    }

    /// <summary>
    /// cMUD's knowledge base topic for a page or category (its help pages 2791–2837), which the window's Help opens; 2791
    /// is the Preferences topic.
    /// </summary>
    public static int HelpTopic(string category, string? page)
    {
        int? Topic(string key) => key.ToLowerInvariant() switch
        {
            "user interface" => 2792, "user interface/command line" => 2793, "user interface/spelling" => 2794,
            "user interface/window options" => 2795, "user interface/buttons" => 2796,
            "session" => 2797, "session/emulation" => 2807, "session/scrollback" => 2808, "session/logging" => 2809,
            "session/word wrap" => 2810, "session/prompt" => 2811, "session/anti spam" => 2812,
            "scripting" => 2798, "scripting/general scripting" => 2813, "scripting/special characters" => 2814,
            "scripting/slow walking" => 2815, "scripting/packages" => 2816,
            "network" => 2799, "network/proxy server" => 2817, "network/connection" => 2818, "network/dns lookup" => 2819,
            "styles" => 2802, "styles/schemes" => 2820,
            "ansi colors" => 2801, "ansi colors/attributes" => 2822, "ansi colors/foreground colors" => 2823,
            "ansi colors/background colors" => 2824, "ansi colors/color syntax" => 2821,
            "sounds" => 2803,
            "msp" => 2804, "msp/sound protocol (msp) options" => 2825, "msp/msp sounds" => 2826,
            "mxp" => 2805, "mxp/mxp/html options" => 2827, "mxp/mxp elements" => 2828, "mxp/mxp entities" => 2829, "mxp/mxp tags" => 2830,
            "protocols/general gsl" => 2831, "protocols/gsl colors" => 2832, "protocols/gsl variables" => 2833, "protocols/gsl values" => 2834,
            _ => null,
        };
        return (page is null ? null : Topic($"{category}/{page}")) ?? Topic(category) ?? 2791;
    }

    /// <summary>cMUD's colour numbers (DOS order: 1 blue, 4 red…), which the ForeCol and BackCol IDs use.</summary>
    internal static readonly string[] DosColorNames =
    [
        "Black", "Blue", "Green", "Cyan", "Red", "Magenta", "Brown", "Grey",
        "Dark grey", "Light blue", "Light green", "Light cyan", "Light red", "Light magenta", "Yellow", "White",
    ];

    /// <summary>What an ANSI attribute can do (cMUD's Attributes page); "highlight" means only a brighter colour here.</summary>
    internal static readonly PreferenceChoice[] AttributeChoices =
    [
        new("highlight", "Highlight (brighter colour)"), new("disable", "Disabled"), new("toggle", "Toggle bright/dim"), new("bold", "Bold font"),
        new("underline", "Underline"), new("blink", "Blink"), new("reverse", "Reverse video"), new("italic", "Italic"), new("strike", "Strikeout"),
    ];

    /// <summary>The edges a button bar can be on (cMUD's Buttons page).</summary>
    internal static readonly PreferenceChoice[] ButtonBarEdgeChoices =
        [new("top", "Top"), new("bottom", "Bottom"), new("left", "Left"), new("right", "Right"), new("none", "None (hidden)")];

    /// <summary>The shared catalog (after the static data it uses).</summary>
    public static PreferenceCatalog Default { get; } = new();

    private readonly Dictionary<string, PreferenceDefinition> _byName = new(StringComparer.OrdinalIgnoreCase);

    public PreferenceCatalog()
    {
        var list = new List<PreferenceDefinition>();
        General(list);
        Display(list);
        Colours(list);
        CommandLine(list);
        Scripting(list);
        Session(list);
        Protocols(list);
        Logging(list);
        Sounds(list);
        Mapper(list);
        More(list); // the sessions, logging, MXP, font, spelling and special-character additions (PreferenceCatalog.More.cs)
        Agents(list); // the Claude assistant (PreferenceCatalog.Agents.cs)
        Definitions = InWindowOrder(list);
        foreach (var d in list)
        {
            if (!_byName.TryAdd(d.Id, d)) throw new InvalidOperationException($"Duplicate preference id {d.Id}.");
            foreach (var alias in d.Aliases)
                if (!_byName.TryAdd(alias, d)) throw new InvalidOperationException($"Duplicate preference alias {alias}.");
        }
    }

    /// <summary>Every preference, in the Preferences window's order.</summary>
    public IReadOnlyList<PreferenceDefinition> Definitions { get; }

    /// <summary>The definitions by page (in <see cref="Layout"/>'s order), each page's in cMUD's order (<see cref="PageOrder"/>).</summary>
    private static List<PreferenceDefinition> InWindowOrder(List<PreferenceDefinition> list)
    {
        var pages = Layout.SelectMany(c => c.Pages.Select(p => $"{c.Category}/{p}")).ToList();
        var order = PageOrder;
        int PageIndex(PreferenceDefinition d) => pages.FindIndex(p => string.Equals(p, $"{d.Category}/{d.Page}", StringComparison.OrdinalIgnoreCase)) is var i and >= 0 ? i : int.MaxValue;
        int Rank(PreferenceDefinition d) =>
            order.TryGetValue($"{d.Category}/{d.Page}", out var ids) && Array.FindIndex(ids, id => string.Equals(id, d.Id, StringComparison.OrdinalIgnoreCase)) is var r and >= 0
                ? r : int.MaxValue;
        // OrderBy is stable: the rest keep the order they are defined in.
        return list.OrderBy(PageIndex).ThenBy(Rank).ToList();
    }

    /// <summary>The preference a <c>%pref</c> name (id or alias, any case) refers to, or null.</summary>
    public PreferenceDefinition? Find(string name) => _byName.GetValueOrDefault(name.Trim());

    /// <summary>The preference with this id; throws for an unknown id (a programming error).</summary>
    public PreferenceDefinition this[string id] =>
        _byName.TryGetValue(id, out var d) ? d : throw new KeyNotFoundException($"No preference {id}.");

    // ------------------------------------------------------------------ storage helpers

    private static AppSlot AppBool(Func<AppPreferences, bool> get, Action<AppPreferences, bool> set, bool defaultValue) =>
        new(p => Bool(get(p)), (p, v) => set(p, v is null ? defaultValue : v == "1"));

    private static AppSlot AppInt(Func<AppPreferences, int> get, Action<AppPreferences, int> set, int defaultValue) =>
        new(p => Int(get(p)), (p, v) => set(p, v is null ? defaultValue : int.Parse(v, CultureInfo.InvariantCulture)));

    private static AppSlot AppText(Func<AppPreferences, string> get, Action<AppPreferences, string> set, string defaultValue) =>
        new(p => get(p), (p, v) => set(p, v ?? defaultValue));

    private static ProfileSlot SyntaxChar(Func<ScriptSyntaxOptions, char> get, Action<ScriptSyntaxOptions, char> set, char defaultValue) =>
        new(p => get(p.Syntax) is var c && c != defaultValue ? c.ToString() : null,
            (p, v) => set(p.Syntax, string.IsNullOrEmpty(v) ? defaultValue : v[0]));

    private static string? ValidSpecialChar(string value) =>
        value.Length == 1 && (char.IsLetterOrDigit(value[0]) || char.IsWhiteSpace(value[0]))
            ? "Use a punctuation character (letters, digits and spaces would break ordinary commands)."
            : null;

    private static string? ValidRegex(string value) =>
        MapperSettings.ValidatePattern(value) is { } error ? $"Not a valid regular expression: {error}" : null;

    private static string Pref(string id) => "pref." + id;

    /// <summary>The option numbers of a <c>TelnetExtraOptions</c> value (separated by spaces, commas or semicolons), or the error.</summary>
    internal static (IReadOnlyList<byte> Options, string? Error) TelnetOptionList(string value)
    {
        var list = new List<byte>();
        foreach (var part in value.Split([' ', ',', ';', '\t'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (!byte.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var b))
                return ([], $"\"{part}\" is not a telnet option number (0–255).");
            if (!list.Contains(b)) list.Add(b);
        }
        return (list, null);
    }

    // ------------------------------------------------------------------ General

    private static void General(List<PreferenceDefinition> l)
    {
        l.Add(new("AutoFront", "User Interface", "Window options", "Automatically bring to front window with activity", PreferenceKind.Bool, "0")
        {
            IsCmud = true,
            AppStorage = AppSlot.Value("AutoFront"),
            Target = PreferenceTarget.App,
            Help = "A named window (#WIN, #CAPTURE, MXP <DEST>) that receives text comes to the front: its tab is selected, an " +
                   "Auto Hide window flies out and a floating window is raised. The command line keeps the keyboard.",
            Keywords = "activity front window tab capture autohide",
        });
        l.Add(new("Activity", "User Interface", "Window options", "Update main icon with status", PreferenceKind.Bool, "1")
        {
            IsCmud = true,
            AppStorage = AppSlot.Value("Activity"),
            Target = PreferenceTarget.App,
            Help = "The app's icon shows the sessions' activity: on macOS the Dock icon's badge counts the sessions with new text you " +
                   "have not seen; elsewhere the window icon has the shown tab's dot (green new text, red disconnected, yellow " +
                   "reconnected). The tabs always show theirs. Off: MUD activity leaves the icon alone (a script's %iconstate still shows).",
            Keywords = "activity icon dock badge status unread taskbar",
        });
        l.Add(new("AutoCopySelection", "User Interface", "Window options", "Automatically copy highlighted text to clipboard", PreferenceKind.Bool, "1")
        {
            AppStorage = AppSlot.Value("AutoCopySelection"),
            Target = PreferenceTarget.Output,
            Help = "Selecting text in a session's output (or a window's) copies it as you let go of the mouse, as cMUD does. " +
                   "Off: copy with ⌘C or the right-click menu.",
            Keywords = "copy clipboard selection highlight",
        });
        l.Add(new("ThemeName", "User Interface", "Window options", "Theme", PreferenceKind.Choice, "Dark")
        {
            IsCmud = true,
            Aliases = ["Theme"],
            Help = "Dark suits most MUDs' colours. System follows the operating system's light or dark mode. The named " +
                   "themes (Tavern, Midnight, Phosphor Terminal…) are the touch app's too; the game's own colours stay as they are.",
            Choices = [new("Dark", "Dark"), new("Light", "Light"), new("System", "Follow the system"),
                       .. AzMud.App.Themes.NamedThemes.All.Select(t => new PreferenceChoice(t.Id, t.Name))],
            AppStorage = AppText(p => p.Theme, (p, v) => p.Theme = v, "Dark"),
            Target = PreferenceTarget.Theme,
        });
        l.Add(new(AppIconId, "User Interface", "Window options", "App icon", PreferenceKind.Choice, AppIcons.DefaultId)
        {
            Choices = AppIcons.All.Select(c => new PreferenceChoice(c.Id, c.Name)).ToList(),
            AppStorage = AppSlot.Value(AppIconId),
            Target = PreferenceTarget.App,
            Help = "The icon azMUD shows: in the Dock or the taskbar and on its windows. On macOS the app in Finder and " +
                   "Launchpad takes it too (as a custom icon, like one pasted in Get Info). On Windows and Linux, shortcuts and " +
                   "the Start menu keep the Soft Terminal icon.",
            Keywords = "icon dock taskbar logo picture",
        });
        l.Add(new("ShowSessionsOnStartup", "User Interface", "Window options", "Show the sessions list on startup and when the last session is closed",
            PreferenceKind.Bool, "1")
        {
            AppStorage = AppBool(p => p.ShowSessionsOnStartup, (p, v) => p.ShowSessionsOnStartup = v, true),
            Target = PreferenceTarget.App,
            Help = "Off: azMUD starts with an empty tab; File › Open Session… opens the list.",
        });
        // cMUD's User Interface › Buttons: where each of the four button bars goes, and the size of auto-sized buttons.
        string[] edges = ["top", "bottom", "left", "right"];
        for (var bar = 1; bar <= 4; bar++)
            l.Add(new($"Toolbar{bar}", "User Interface", "Buttons", $"Toolbar {bar}", PreferenceKind.Choice, edges[bar - 1])
            {
                IsCmud = true,
                Choices = ButtonBarEdgeChoices,
                Scope = PreferenceScope.ProfileWithAppDefault,
                AppStorage = AppSlot.Value($"Toolbar{bar}"),
                ProfileStorage = ProfileSlot.Option(Pref($"Toolbar{bar}")),
                Target = PreferenceTarget.Buttons,
                Help = bar == 1
                    ? "Buttons go on bar 1 unless their Toolbar option (#BUTTON's PanelNum) names another. None hides the bar."
                    : "The edge of the output this bar is on. None hides the bar.",
                Keywords = "toolbar button bar panel position edge",
            });
        l.Add(new("ButtonBarStyle", "User Interface", "Buttons", "Button bars", PreferenceKind.Choice, "dock")
        {
            Choices = [new("dock", "Dockable strips (drag, float, pin or close them)"), new("fixed", "Fixed on the output's edges (cMUD)")],
            Scope = PreferenceScope.ProfileWithAppDefault,
            AppStorage = AppSlot.Value("ButtonBarStyle"),
            ProfileStorage = ProfileSlot.Option(Pref("ButtonBarStyle")),
            Target = PreferenceTarget.Buttons,
            Help = "Dockable strips start on their edge and can then be moved like the other panels; fixed bars always stay on their edge.",
            Keywords = "toolbar button bar dock fixed",
        });
        l.Add(new("DefButtonWidth", "User Interface", "Buttons", "Default button width", PreferenceKind.Integer, "0")
        {
            IsCmud = true,
            Min = 0, Max = 600, Unit = "px",
            Scope = PreferenceScope.ProfileWithAppDefault,
            AppStorage = AppSlot.Value("DefButtonWidth"),
            ProfileStorage = ProfileSlot.Option(Pref("DefButtonWidth")),
            Target = PreferenceTarget.Buttons,
            Help = "The width of buttons with Auto Size on. 0: as wide as the caption.",
        });
        l.Add(new("DefButtonHeight", "User Interface", "Buttons", "Default button height", PreferenceKind.Integer, "0")
        {
            IsCmud = true,
            Min = 0, Max = 400, Unit = "px",
            Scope = PreferenceScope.ProfileWithAppDefault,
            AppStorage = AppSlot.Value("DefButtonHeight"),
            ProfileStorage = ProfileSlot.Option(Pref("DefButtonHeight")),
            Target = PreferenceTarget.Buttons,
            Help = "The height of buttons with Auto Size on. 0: the theme's button height.",
        });
        l.Add(new("HideScriptWizard", "User Interface", "Package editor", "Hide the wizard by default", PreferenceKind.Bool, "0")
        {
            AppStorage = AppBool(p => p.HideScriptWizard, (p, v) => p.HideScriptWizard = v, false),
            Target = PreferenceTarget.App,
            Help = "The package editor shows the Script Text tab first instead of the Pattern and Script wizards.",
        });
        // cMUD's syntax editor colours (the stx IDs of %pref): empty keeps azMUD's colour, which reads on light and dark.
        foreach (var (id, label, help) in EditorColors)
            l.Add(new(id, "Styles", "Syntax Editor", label, PreferenceKind.Color, "")
            {
                IsCmud = true,
                AllowEmpty = true, Placeholder = id is "stxBackground" or "stxText" ? "the theme's" : "azMUD's",
                AppStorage = AppSlot.Value(id),
                Target = PreferenceTarget.App,
                Help = help,
                Keywords = "syntax highlighting script editor colour color",
            });
        // cMUD's pretty printing (the pp IDs of %pref, in their order; zMUD's Pretty Printing page): what Editor › Reformat
        // script does. ppMouseEval, ppMouseVar and ppClickVar come between ppSingleBlock and ppIndent in cMUD's list.
        void Pretty(string id, string label, string def, string help) =>
            l.Add(new(id, "Styles", "Syntax Editor", label, PreferenceKind.Bool, def)
            {
                IsCmud = true,
                AppStorage = AppSlot.Value(id),
                Target = PreferenceTarget.App,
                Help = help,
                Keywords = "pretty printing reformat script format",
            });
        Pretty("ppSpaceBefore", "Add space before function arguments", "1",
            "Reformat writes %function( arg1, arg2) with a space before each argument; off, %function(arg1,arg2).");
        Pretty("ppCapCom", "Auto capitalize #command names", "0", "Reformat writes #coMMands as #COMMANDS.");
        Pretty("ppExpandCom", "Auto expand command names", "0", "Reformat writes abbreviated commands with their full names (#tr becomes #trigger).");
        Pretty("ppLowerFunc", "Auto lowercase function names", "0", "Reformat writes %FunCtionS as %functions.");
        Pretty("ppAlignBlock", "Align closing braces with their command", "1",
            "Reformat puts the } that closes a block under the start of its command; off, it is indented with the block (cMUD does not describe the option).");
        Pretty("ppSingleBlock", "Keep single-command blocks on one line", "0",
            "Reformat leaves {#SAY hi} on its command's line when the block holds one command (cMUD does not describe the option).");
        l.Add(new("ppIndent", "Styles", "Syntax Editor", "Indent Amount", PreferenceKind.Integer, "2")
        {
            IsCmud = true,
            Min = 0, Max = 16, Unit = "spaces",
            AppStorage = AppSlot.Value("ppIndent"),
            Target = PreferenceTarget.App,
            Help = "How many spaces Reformat indents the commands of a block (#IF, #LOOP...) by.",
            Keywords = "pretty printing reformat script format indent",
        });
    }

    /// <summary>
    /// The package editor's colours (cMUD's syntax editor colours), in the order the page shows them. A property: the
    /// catalog's static <see cref="Default"/> is built before static fields declared after it are initialised.
    /// </summary>
    internal static (string Id, string Label, string Help)[] EditorColors =>
    [
        ("stxBackground", "Background", "The script editor's background."),
        ("stxText", "Text", "Text that is none of the kinds below (what is sent to the MUD)."),
        ("stxComment", "Comments", "// and /* */ comments (Lua: --)."),
        ("stxCommand", "Commands", "#commands (Lua: keywords)."),
        ("stxVariable", "Variables", "@variables, $locals and %1 parameters."),
        ("stxFunction", "Functions", "%functions (Lua: the standard library names)."),
        ("stxOperator", "Operators", "= == != < > + * / and the other operators."),
        ("stxLogical", "Logical operators", "and, or, not, xor, && and ||."),
        ("stxDelim", "Delimiters", "Braces, parentheses, brackets and ;."),
    ];

    // ------------------------------------------------------------------ Display

    private static void Display(List<PreferenceDefinition> l)
    {
        l.Add(new("OutputFontName", "Styles", "Session", "Default session text: font", PreferenceKind.Font, PlatformInfo.DefaultMonospaceFont)
        {
            IsCmud = true,
            Aliases = ["FontName"],
            Scope = PreferenceScope.ProfileWithAppDefault,
            AppStorage = AppText(p => p.FontFamily, (p, v) => p.FontFamily = v, PlatformInfo.DefaultMonospaceFont),
            ProfileStorage = ProfileSlot.Option(Pref("OutputFontName")),
            Target = PreferenceTarget.Output,
            Help = "The font of the MUD output and the command line. A monospaced font keeps MUD maps and tables aligned.",
        });
        l.Add(new("OutputFontSize", "Styles", "Session", "Default session text: font size", PreferenceKind.Integer, Number(PlatformInfo.DefaultFontSize))
        {
            IsCmud = true,
            Aliases = ["FontSize"],
            Min = 6, Max = 48, Unit = "pt",
            Scope = PreferenceScope.ProfileWithAppDefault,
            AppStorage = new(p => Number(p.FontSize), (p, v) => p.FontSize = v is null ? PlatformInfo.DefaultFontSize : double.Parse(v, CultureInfo.InvariantCulture)),
            ProfileStorage = ProfileSlot.Option(Pref("OutputFontSize")),
            Target = PreferenceTarget.Output,
            Help = "View › Bigger/Smaller Text changes the size for all sessions.",
        });
        l.Add(new("MemMain", "Session", "Scrollback", "Maximum lines to save in scrollback window", PreferenceKind.Integer, "20000")
        {
            IsCmud = true,
            Aliases = ["ScrollBack", "ScrollbackLines", "BufferSize"],
            Min = 500, Max = 1_000_000, Step = 1000, Unit = "lines",
            Scope = PreferenceScope.ProfileWithAppDefault,
            AppStorage = AppInt(p => p.ScrollbackLines, (p, v) => p.ScrollbackLines = v, 20_000),
            ProfileStorage = ProfileSlot.Option(Pref("MemMain")),
            Target = PreferenceTarget.Output,
            Help = "How many lines of the main output are kept; older lines are dropped.",
        });
        l.Add(new("MemChild", "Session", "Scrollback", "Scrollback lines of named windows", PreferenceKind.Integer, "5000")
        {
            IsCmud = true,
            Min = 100, Max = 1_000_000, Step = 500, Unit = "lines",
            Scope = PreferenceScope.ProfileWithAppDefault,
            AppStorage = AppSlot.Value("MemChild"),
            ProfileStorage = ProfileSlot.Option(Pref("MemChild")),
            Target = PreferenceTarget.Output,
            Help = "The windows #WIN, #CAPTURE and MXP <DEST> create.",
        });
        l.Add(new("SplitScroll", "Session", "Scrollback", "Splitscreen scrolling", PreferenceKind.Bool, "1")
        {
            Aliases = ["SplitScrollback"],
            AppStorage = AppBool(p => p.SplitScrollback, (p, v) => p.SplitScrollback = v, true),
            Target = PreferenceTarget.Output,
            Help = "While you read the scrollback, the newest output stays visible in a pane at the bottom (zMUD's split screen).",
        });
        l.Add(new("ShowTime", "Session", "Scrollback", "Show timestamps", PreferenceKind.Bool, "0")
        {
            IsCmud = true,
            Aliases = ["Timestamps"],
            Scope = PreferenceScope.ProfileWithAppDefault,
            AppStorage = AppSlot.Value("ShowTime"),
            ProfileStorage = ProfileSlot.Option(Pref("ShowTime")),
            Target = PreferenceTarget.Output,
            Help = "A column with the time each line arrived (cMUD 2.11's timestamps). View › Timestamps switches it for the session; #STYLE 3 sets its colour.",
            Keywords = "time stamp clock column",
        });
        l.Add(new("DeltaTime", "Session", "Scrollback", "Show delta time", PreferenceKind.Bool, "0")
        {
            IsCmud = true,
            Scope = PreferenceScope.ProfileWithAppDefault,
            AppStorage = AppSlot.Value("DeltaTime"),
            ProfileStorage = ProfileSlot.Option(Pref("DeltaTime")),
            Target = PreferenceTarget.Output,
            Help = "Instead of the time: seconds since the line before, to a microsecond (+0.004125), for timing the MUD.",
            Keywords = "delta time stamp",
        });
        l.Add(new("ShowTimeWindows", "Session", "Scrollback", "Timestamps in named windows (#WIN, #CAPTURE)", PreferenceKind.Choice, "main")
        {
            Choices = [new("main", "As in the main output"), new("1", "Always"), new("0", "Never")],
            Scope = PreferenceScope.ProfileWithAppDefault,
            AppStorage = AppSlot.Value("ShowTimeWindows"),
            ProfileStorage = ProfileSlot.Option(Pref("ShowTimeWindows")),
            Target = PreferenceTarget.Output,
            Help = "cMUD keeps timestamps per window; azMUD's named windows follow the main output unless this says otherwise. Delta times and the format are the main output's.",
            Keywords = "time stamp capture window chat",
        });
        l.Add(new(TimestampFormatId, "Session", "Scrollback", "Timestamp format", PreferenceKind.Text, DefaultTimestampFormat)
        {
            Scope = PreferenceScope.ProfileWithAppDefault,
            AppStorage = AppSlot.Value(TimestampFormatId),
            ProfileStorage = ProfileSlot.Option(Pref(TimestampFormatId)),
            Target = PreferenceTarget.Output | PreferenceTarget.Logging,
            Help = "The %time codes: hh hours, nn minutes, ss seconds, zzz milliseconds, am/pm, yyyy-mm-dd, \"quoted text\". Logs with timestamps use it too, as in cMUD.",
            Keywords = "time stamp format %time",
        });
        l.Add(new("WordWrap", "Session", "Word wrap", "Word Wrap", PreferenceKind.Bool, "1")
        {
            IsCmud = true,
            Scope = PreferenceScope.ProfileWithAppDefault,
            AppStorage = AppSlot.Value("WordWrap"),
            ProfileStorage = ProfileSlot.Option(Pref("WordWrap")),
            Target = PreferenceTarget.Output,
            Help = "Off: long lines are cut at the right edge. #WRAP changes it for the session until the next change here.",
        });
        l.Add(new("AutoWrap", "Session", "Word wrap", "Auto Wrap", PreferenceKind.Bool, "1")
        {
            IsCmud = true,
            Scope = PreferenceScope.ProfileWithAppDefault,
            AppStorage = AppSlot.Value("AutoWrap"),
            ProfileStorage = ProfileSlot.Option(Pref("AutoWrap")),
            Target = PreferenceTarget.Output,
            Help = "Lines wrap at the window's width (and again when it changes). Off: at the wrap column below.",
        });
        l.Add(new("WrapCol", "Session", "Word wrap", "Wrap Column", PreferenceKind.Integer, "80")
        {
            IsCmud = true,
            Min = 20, Max = 1000, Unit = "columns",
            Scope = PreferenceScope.ProfileWithAppDefault,
            AppStorage = AppSlot.Value("WrapCol"),
            ProfileStorage = ProfileSlot.Option(Pref("WrapCol")),
            Target = PreferenceTarget.Output,
            Help = "Used when Auto Wrap is off.",
        });
        l.Add(new("UrlLinks", "Styles", "Session", "URLs: web addresses in the text are links", PreferenceKind.Bool, "1")
        {
            Scope = PreferenceScope.ProfileWithAppDefault,
            AppStorage = AppSlot.Value("UrlLinks"),
            ProfileStorage = ProfileSlot.Option(Pref("UrlLinks")),
            Target = PreferenceTarget.Output,
            Help = "http://, https:// and www. addresses in the MUD's text are underlined and open in the browser when clicked, in the link colour (#STYLE 4).",
            Keywords = "url web address hyperlink browser",
        });
    }

    /// <summary>The timestamp format preference (azMUD's; cMUD keeps it on the Scrollback tab without a <c>%pref</c> ID).</summary>
    public const string TimestampFormatId = "TimeFormat";

    /// <summary>The default timestamp format (%time codes).</summary>
    public const string DefaultTimestampFormat = "hh:nn:ss";

    // ------------------------------------------------------------------ Colours

    private static void Colours(List<PreferenceDefinition> l)
    {
        l.Add(new(ColorSchemeLibrary.SchemeId, "Styles", "Schemes", "Colour scheme", PreferenceKind.Scheme, ColorSchemeLibrary.DefaultName)
        {
            IsCmud = true,
            Scope = PreferenceScope.ProfileWithAppDefault,
            AppStorage = AppSlot.Value(ColorSchemeLibrary.SchemeId),
            ProfileStorage = ProfileSlot.Option(Pref(ColorSchemeLibrary.SchemeId)),
            Target = PreferenceTarget.Output | PreferenceTarget.Colors | PreferenceTarget.StatusBar,
            Timing = PreferenceTiming.NewText,
            Help = "Choosing a scheme sets the colours of Styles › Session, the ANSI colours and the status window's. \"Save as\" keeps the colours shown under a name of your own (for all sessions).",
            Keywords = "palette theme vt100 ansi windows",
        });
        l.Add(new("DefColor", "Styles", "Session", "Default session text: text color", PreferenceKind.Color, "")
        {
            IsCmud = true,
            AllowEmpty = true, Placeholder = "the theme's",
            Scope = PreferenceScope.ProfileWithAppDefault,
            AppStorage = AppSlot.Value("DefColor"),
            ProfileStorage = ProfileSlot.Option(Pref("DefColor")),
            Target = PreferenceTarget.Output,
            Help = "Text the MUD sends without colour codes. Empty: the theme's (light grey on dark, dark grey on light). #STYLE 0 changes it for the session.",
        });
        l.Add(new("DefBackColor", "Styles", "Session", "Default session text: background color", PreferenceKind.Color, "")
        {
            AllowEmpty = true, Placeholder = "the theme's",
            Scope = PreferenceScope.ProfileWithAppDefault,
            AppStorage = AppSlot.Value("DefBackColor"),
            ProfileStorage = ProfileSlot.Option(Pref("DefBackColor")),
            Target = PreferenceTarget.Output,
            Help = "The output's background. Empty: the theme's.",
        });
        l.Add(new("MessageColor", "Styles", "Session", "Information messages: text color", PreferenceKind.Color, "#4F9DDE")
        {
            IsCmud = true,
            Scope = PreferenceScope.ProfileWithAppDefault,
            AppStorage = AppSlot.Value("MessageColor"),
            ProfileStorage = ProfileSlot.Option(Pref("MessageColor")),
            Target = PreferenceTarget.Output,
            Help = "\"Connecting to…\", \"Disconnected\" and azMUD's other messages in the output (#STYLE 1).",
        });
        l.Add(new("CommandColor", "Styles", "Session", "Command echo: text color", PreferenceKind.Color, "#C0C000")
        {
            IsCmud = true,
            Scope = PreferenceScope.ProfileWithAppDefault,
            AppStorage = AppSlot.Value("CommandColor"),
            ProfileStorage = ProfileSlot.Option(Pref("CommandColor")),
            Target = PreferenceTarget.Output,
            Help = "The commands you send, as echoed in the output (#STYLE 2).",
        });
        l.Add(new("CommandStyle", "Styles", "Session", "Command echo: style", PreferenceKind.Choice, "normal")
        {
            Choices = [new("normal", "Normal"), new("bold", "Bold"), new("italic", "Italic"), new("underline", "Underlined")],
            Scope = PreferenceScope.ProfileWithAppDefault,
            AppStorage = AppSlot.Value("CommandStyle"),
            ProfileStorage = ProfileSlot.Option(Pref("CommandStyle")),
            Target = PreferenceTarget.Output,
        });
        l.Add(new("HighlightColor", "Styles", "Session", "Selected text: background color", PreferenceKind.Color, "")
        {
            IsCmud = true,
            AllowEmpty = true, Placeholder = "the theme's",
            Scope = PreferenceScope.ProfileWithAppDefault,
            AppStorage = AppSlot.Value("HighlightColor"),
            ProfileStorage = ProfileSlot.Option(Pref("HighlightColor")),
            Target = PreferenceTarget.Output,
            Help = "The colour behind text selected with the mouse, in the output and the named windows.",
            Keywords = "selection highlight",
        });
        l.Add(new("StatusColor", "Styles", "General", "Status window: text color", PreferenceKind.Color, "")
        {
            IsCmud = true,
            AllowEmpty = true, Placeholder = "the theme's",
            Scope = PreferenceScope.ProfileWithAppDefault,
            AppStorage = AppSlot.Value("StatusColor"),
            ProfileStorage = ProfileSlot.Option(Pref("StatusColor")),
            Target = PreferenceTarget.StatusBar,
            Help = "Text without colours of its own in the status window (#STWIN). The status bar under the output keeps the theme's colours.",
            Keywords = "status window stwin",
        });
        l.Add(new("StatusBackColor", "Styles", "General", "Status window: background color", PreferenceKind.Color, "")
        {
            AllowEmpty = true, Placeholder = "the theme's",
            Scope = PreferenceScope.ProfileWithAppDefault,
            AppStorage = AppSlot.Value("StatusBackColor"),
            ProfileStorage = ProfileSlot.Option(Pref("StatusBackColor")),
            Target = PreferenceTarget.StatusBar,
            Help = "cMUD's StatusColor has a text and a background colour; this is the background.",
            Keywords = "status window stwin",
        });
        l.Add(new("ANSIBold", "ANSI Colors", "Attributes", "Bold ESC[1m", PreferenceKind.Choice, "highlight")
        {
            IsCmud = true,
            Choices = [new("highlight", "Brighter colour (and bold font)"), new("bright", "Brighter colour only (cMUD's Highlight)"), .. AttributeChoices.Skip(1)],
            Scope = PreferenceScope.ProfileWithAppDefault,
            AppStorage = AppSlot.Value("ANSIBold"),
            ProfileStorage = ProfileSlot.Option(Pref("ANSIBold")),
            Target = PreferenceTarget.Colors,
            Timing = PreferenceTiming.NewText,
            Help = "zMUD and cMUD show bold as the bright colour (bold red is light red). Colour triggers follow the setting.",
            Keywords = "bold as bright highlight",
        });
        void Attribute(string id, string label, string def, string help) =>
            l.Add(new(id, "ANSI Colors", "Attributes", label, PreferenceKind.Choice, def)
            {
                IsCmud = true,
                Choices = AttributeChoices,
                Scope = PreferenceScope.ProfileWithAppDefault,
                AppStorage = AppSlot.Value(id),
                ProfileStorage = ProfileSlot.Option(Pref(id)),
                Target = PreferenceTarget.Colors,
                Timing = PreferenceTiming.NewText,
                Help = help,
                Keywords = "ansi attribute mapping",
            });
        Attribute("ANSIUnderline", "Underline ESC[4m", "underline", "What underlined text from the MUD looks like.");
        Attribute("ANSIBlink", "Blink ESC[5m", "blink", "Blinking text is shown steady (blink is not animated).");
        Attribute("ANSIReverse", "Reverse ESC[7m", "reverse", "Reverse video swaps the text and background colours.");
        Attribute("ANSIStrike", "Strikeout ESC[9m", "strike", "A line through the text.");
        // The IDs use cMUD's colour numbers (DOS order: 1 blue, 4 red), which its Foreground Colors tab shows 0 to 15;
        // PageOrder lists them in that order.
        foreach (var ansi in Enumerable.Range(0, 16))
        {
            var dos = DosOfAnsi(ansi);
            l.Add(new($"ForeCol{dos}", "ANSI Colors", "Foreground Colors", $"{dos,2}  {DosColorNames[dos]}", PreferenceKind.Color, AnsiPalette.ZMud[ansi].ToHex())
            {
                IsCmud = true,
                Scope = PreferenceScope.ProfileWithAppDefault,
                AppStorage = AppSlot.Value($"ForeCol{dos}"),
                ProfileStorage = ProfileSlot.Option(Pref($"ForeCol{dos}")),
                Target = PreferenceTarget.Colors,
                Timing = PreferenceTiming.NewText,
                Help = ansi < 8 ? $"ANSI colour {30 + ansi} (ESC[{30 + ansi}m)." : $"ANSI colour {30 + ansi - 8} with bold, or {90 + ansi - 8}.",
                Keywords = "palette ansi",
            });
        }
        foreach (var ansi in Enumerable.Range(0, 8))
        {
            var dos = DosOfAnsi(ansi);
            l.Add(new($"BackCol{dos}", "ANSI Colors", "Background Colors", $"{dos,2}  {DosColorNames[dos]}", PreferenceKind.Color, AnsiPalette.ZMud[ansi].ToHex())
            {
                IsCmud = true,
                Scope = PreferenceScope.ProfileWithAppDefault,
                AppStorage = AppSlot.Value($"BackCol{dos}"),
                ProfileStorage = ProfileSlot.Option(Pref($"BackCol{dos}")),
                Target = PreferenceTarget.Colors,
                Timing = PreferenceTiming.NewText,
                Help = $"ANSI background {40 + ansi} (ESC[{40 + ansi}m).",
                Keywords = "palette ansi",
            });
        }
        l.Add(new("LockBack", "ANSI Colors", "Background Colors", "Lock Background", PreferenceKind.Bool, "0")
        {
            IsCmud = true,
            Help = "The MUD's background colours are ignored.",
            Scope = PreferenceScope.ProfileWithAppDefault,
            AppStorage = AppSlot.Value("LockBack"),
            ProfileStorage = ProfileSlot.Option(Pref("LockBack")),
            Target = PreferenceTarget.Colors,
            Timing = PreferenceTiming.NewText,
        });
    }

    /// <summary>cMUD's colour number (DOS order) of an ANSI palette index 0..15.</summary>
    internal static int DosOfAnsi(int ansi)
    {
        for (var dos = 0; dos < 16; dos++)
            if (CmudColors.AnsiIndexOfDos(dos) == ansi) return dos;
        return ansi;
    }

    // ------------------------------------------------------------------ Command line and keyboard

    private static void CommandLine(List<PreferenceDefinition> l)
    {
        l.Add(new("HistoryNum", "User Interface", "Command line", "Number of commands to save in history", PreferenceKind.Integer, "500")
        {
            IsCmud = true,
            Aliases = ["HistorySize", "CmdHistory"],
            Min = 10, Max = 100_000, Step = 50, Unit = "commands",
            AppStorage = AppInt(p => p.HistorySize, (p, v) => p.HistorySize = v, 500),
            Target = PreferenceTarget.CommandLine | PreferenceTarget.Scripting,
            Help = "Up and Down recall them; the history is saved with each session. Also the size of the ! history.",
        });
        l.Add(new("HistoryMinLength", "User Interface", "Command line", "Minimum command length to save", PreferenceKind.Integer, "2")
        {
            Min = 0, Max = 100, Unit = "characters",
            AppStorage = AppSlot.Value("HistoryMinLength"),
            Target = PreferenceTarget.CommandLine,
            Help = "Shorter commands (single-letter directions, say) are not added to the history. 0 or 1 saves every command.",
            Keywords = "history short",
        });
        l.Add(new("MacroOverride", "User Interface", "Command line", "Macros override menu shortcuts", PreferenceKind.Bool, "1")
        {
            IsCmud = true,
            AppStorage = AppSlot.Value("MacroOverride"),
            Target = PreferenceTarget.App,
            Help = "A menu shortcut on a key the session has a macro on is given to the macro (the menu item keeps working from the menu). " +
                   "Keys macOS itself reserves (Mission Control's ⌃↑ ⌃↓ ⌃← ⌃→, F11, the media keys) never reach any app: free them in " +
                   "System Settings › Keyboard › Keyboard Shortcuts.",
            Keywords = "macro key shortcut menu",
        });
        l.Add(new("SmartCom", "User Interface", "Command line", "Smart command line", PreferenceKind.Bool, "1")
        {
            IsCmud = true,
            Scope = PreferenceScope.Profile,
            ProfileStorage = ProfileSlot.Option(Pref("SmartCom")),
            Target = PreferenceTarget.Scripting,
            Help = "A typed line that does not compile and does not start with a #command or an alias is sent to the MUD as typed " +
                   "(say {grin} is text, not a script error), and name: sends to a window only when one of that name is open. " +
                   "Off: the command line is always parsed as a script.",
            Keywords = "smart parse verbatim command line",
        });
        l.Add(new("AutoClear", "User Interface", "Command line", "Auto-clear command line", PreferenceKind.Bool, "0")
        {
            IsCmud = true,
            AppStorage = new(p => Bool(!p.KeepInputSelected), (p, v) => p.KeepInputSelected = v == "0"),
            Target = PreferenceTarget.CommandLine,
            Help = "On: the command line is cleared after sending. Off (cMUD's default): the command stays, selected, so Enter sends it again and typing replaces it.",
        });
        l.Add(new("KeepSelected", "User Interface", "Command line", "Keep the command after sending, selected", PreferenceKind.Bool, "1")
        {
            Aliases = ["KeepInput"],
            Hidden = true, // AutoClear's inverse, kept for older scripts
            AppStorage = AppBool(p => p.KeepInputSelected, (p, v) => p.KeepInputSelected = v, true),
            Target = PreferenceTarget.CommandLine,
        });
        l.Add(new("ScrollOnInput", "User Interface", "Command line", "Scroll to the end when sending a command", PreferenceKind.Bool, "0")
        {
            Aliases = ["ScrollOnEnter", "ScrollToEndOnInput"],
            AppStorage = AppBool(p => p.ScrollToEndOnInput, (p, v) => p.ScrollToEndOnInput = v, false),
            Target = PreferenceTarget.CommandLine,
            Help = "On: sending a command jumps to the newest output and ends the split. Off (cMUD's behaviour): the split stays until Ctrl+Z, or until you scroll back down.",
        });
        l.Add(new("HistoryPrefix", "User Interface", "Command line", "Up recalls the last command starting with the typed text", PreferenceKind.Bool, "1")
        {
            Aliases = ["PrefixRecall"],
            AppStorage = AppSlot.Value("HistoryPrefix"),
            Target = PreferenceTarget.CommandLine,
            Help = "cMUD: type the first few letters of a previous command and press Up. On an empty line Up walks the whole history; Down on a typed line keeps it in the history without sending it.",
            Keywords = "history search",
        });
        l.Add(new("Clock", "User Interface", "Command line", "Show clock", PreferenceKind.Bool, "1")
        {
            IsCmud = true,
            Help = "A clock at the right of the command line.",
            AppStorage = AppSlot.Value("Clock"),
            Target = PreferenceTarget.CommandLine,
        });
        l.Add(new("TwentyFourhr", "User Interface", "Command line", "24-hour clock", PreferenceKind.Bool, "0")
        {
            IsCmud = true,
            Aliases = ["TwentyFourHour"],
            AppStorage = AppSlot.Value("TwentyFourhr"),
            Target = PreferenceTarget.CommandLine,
            Help = "Off: a 12-hour clock with am/pm.",
        });
        // cMUD's command line is a toolbar that docks at the bottom or the top of the window; azMUD's own id.
        l.Add(new(CommandLinePositionId, "User Interface", "Command line", "Command line position", PreferenceKind.Choice, "bottom")
        {
            Choices = [new("bottom", "At the bottom, below the output (cMUD's default)"), new("top", "At the top, above the output")],
            Scope = PreferenceScope.ProfileWithAppDefault,
            AppStorage = AppSlot.Value(CommandLinePositionId),
            ProfileStorage = ProfileSlot.Option(Pref(CommandLinePositionId)),
            Target = PreferenceTarget.CommandLine,
            Help = "Where the command line and its buttons are docked in the session's window. Drag the command line's grip to the " +
                   "top or the bottom of the window, or right-click its buttons, to move it there.",
            Keywords = "command line input toolbar dock top bottom position",
        });
        l.Add(new("ColumnNum", "User Interface", "Command line", "Show column number", PreferenceKind.Bool, "0")
        {
            IsCmud = true,
            Help = "The caret's column in the command line, in the status bar.",
            AppStorage = AppSlot.Value("ColumnNum"),
            Target = PreferenceTarget.CommandLine,
        });
        l.Add(new("BellColumn", "User Interface", "Command line", "Bell Column", PreferenceKind.Integer, "-1")
        {
            IsCmud = true,
            Min = -1, Max = 10_000, Unit = "(-1: off)",
            Scope = PreferenceScope.ProfileWithAppDefault,
            AppStorage = AppSlot.Value("BellColumn"),
            ProfileStorage = ProfileSlot.Option(Pref("BellColumn")),
            Target = PreferenceTarget.CommandLine,
            Help = "For MUDs with a line-length limit: the command line beeps once when the line reaches this column.",
        });
        l.Add(new("TabOutputWords", "User Interface", "Command line", "Tab also completes words from the MUD output", PreferenceKind.Bool, "1")
        {
            Scope = PreferenceScope.ProfileWithAppDefault,
            AppStorage = AppSlot.Value("TabOutputWords"),
            ProfileStorage = ProfileSlot.Option(Pref("TabOutputWords")),
            Target = PreferenceTarget.CommandLine,
            Help = "Tab completes the tab words (#TAB) first, then words seen in recent output. Off: only the tab words; Shift+Tab still completes from the output.",
            Keywords = "tab completion words",
        });
        l.Add(new("ForceLower", "User Interface", "Command line", "Lower-case words completed from the MUD output (Shift+Tab)", PreferenceKind.Bool, "0")
        {
            IsCmud = true,
            AppStorage = AppSlot.Value("ForceLower"),
            Target = PreferenceTarget.CommandLine,
            Keywords = "tab completion",
        });
        l.Add(new("WrapCommand", "User Interface", "Command line", "Word-wrap command line", PreferenceKind.Bool, "1")
        {
            IsCmud = true,
            AppStorage = AppSlot.Value("WrapCommand"),
            Target = PreferenceTarget.CommandLine,
            Help = "A long command wraps at a word and the command line grows to show it. Off: it stays on one line and scrolls sideways.",
            Keywords = "wrap command line",
        });
        l.Add(new("CtrlAlt", "User Interface", "Command line", "Ctrl-Alt-key sends Ctrl-key", PreferenceKind.Bool, "0")
        {
            IsCmud = true,
            Scope = PreferenceScope.ProfileWithAppDefault,
            AppStorage = AppSlot.Value("CtrlAlt"),
            ProfileStorage = ProfileSlot.Option(Pref("CtrlAlt")),
            Target = PreferenceTarget.CommandLine,
            Help = "Ctrl+Alt+key sends the control code of Ctrl+key to the MUD at once (Ctrl+Alt+C sends ^C). On a Mac it is ⌃⌥+key " +
                   "(Control and Option). A macro on the key wins. Off by default: on some keyboards Ctrl+Alt (AltGr) types characters.",
            Keywords = "control code ctrl key send",
        });
        l.Add(new("AnyMacro", "User Interface", "Command line", "Allow any key to be a macro", PreferenceKind.Bool, "0")
        {
            IsCmud = true,
            Scope = PreferenceScope.ProfileWithAppDefault,
            AppStorage = AppSlot.Value("AnyMacro"),
            ProfileStorage = ProfileSlot.Option(Pref("AnyMacro")),
            Target = PreferenceTarget.CommandLine,
            Help = "Macros on the keys that type text (letters, digits, punctuation, space; with or without Shift) run. Off: those keys " +
                   "always type, whatever macros they have.",
            Keywords = "macro key letter",
        });
        l.Add(new("CharMacros", "User Interface", "Command line", "Enable Macros in Character Mode", PreferenceKind.Bool, "1")
        {
            IsCmud = true,
            Scope = PreferenceScope.ProfileWithAppDefault,
            AppStorage = AppSlot.Value("CharMacros"),
            ProfileStorage = ProfileSlot.Option(Pref("CharMacros")),
            Target = PreferenceTarget.CommandLine,
            Help = "In character mode, a macro on a Ctrl-key runs instead of the key's control code going to the MUD. Off: Ctrl-keys " +
                   "always go to the MUD there.",
            Keywords = "character mode macro ctrl",
        });
        l.Add(new("TabExpandAliases", "User Interface", "Command line", "Expand Aliases with tab completion", PreferenceKind.Bool, "0")
        {
            Aliases = ["ExpandAliases"],
            Scope = PreferenceScope.ProfileWithAppDefault,
            AppStorage = AppSlot.Value("TabExpandAliases"),
            ProfileStorage = ProfileSlot.Option(Pref("TabExpandAliases")),
            Target = PreferenceTarget.CommandLine,
            Help = "cMUD's option (no %pref ID; off by default, as in cMUD): Tab on a command line that is just an alias's name replaces it " +
                   "with the alias's script. A tab word of the same name wins.",
            Keywords = "tab completion alias expand",
        });
        l.Add(new("CharMode", "Session", "Keyboard", "Character mode", PreferenceKind.Bool, "0")
        {
            IsCmud = true,
            Scope = PreferenceScope.ProfileWithAppDefault,
            AppStorage = AppSlot.Value("CharMode"),
            ProfileStorage = ProfileSlot.Option(Pref("CharMode")),
            Target = PreferenceTarget.CommandLine,
            Help = "Click the output and type: each key goes to the MUD as you press it, control keys too (Enter, Backspace, Esc, Tab, " +
                   "the arrows, Home, End, F1–F12, Ctrl+letters). PageUp and PageDown still scroll, ⌘ keys stay shortcuts, and Shift+Tab " +
                   "moves between the output and the command line, which still sends a line at a time.",
            Keywords = "character mode telnet raw keys",
        });
        l.Add(new("LocalEcho", "Session", "Keyboard", "Local echo", PreferenceKind.Bool, "0")
        {
            IsCmud = true,
            Scope = PreferenceScope.ProfileWithAppDefault,
            AppStorage = AppSlot.Value("LocalEcho"),
            ProfileStorage = ProfileSlot.Option(Pref("LocalEcho")),
            Target = PreferenceTarget.CommandLine,
            Help = "In character mode, the keys typed are shown in the output at once. Off: only what the MUD echoes back is shown.",
            Keywords = "character mode echo",
        });
        l.Add(new("KeypadNav", "Session", "Keyboard", "The numeric keypad walks (8 north, 2 south, …)", PreferenceKind.Bool, "1")
        {
            Aliases = ["Keypad", "KeypadNavigation"],
            AppStorage = AppBool(p => p.KeypadNavigation, (p, v) => p.KeypadNavigation = v, true),
            Target = PreferenceTarget.CommandLine,
            Help = "cMUD's English Keypad package: 8 2 4 6 7 9 1 3 walk, + and - go up and down. A macro on the key wins.",
        });
    }

    // ------------------------------------------------------------------ Scripting

    private static void Scripting(List<PreferenceDefinition> l)
    {
        l.Add(new("EchoCom", "Scripting", "General Scripting", "Echo commands", PreferenceKind.Bool, "1")
        {
            IsCmud = true,
            Scope = PreferenceScope.ProfileWithAppDefault,
            AppStorage = AppSlot.Value("EchoCom"),
            ProfileStorage = ProfileSlot.Option(Pref("EchoCom")),
            Target = PreferenceTarget.Scripting,
            Help = "The commands you send are shown in the output. Off: only the MUD's own echo shows them (remote echo). Passwords are never echoed.",
            Keywords = "local echo",
        });
        l.Add(new("SendDelay", "Scripting", "General Scripting", "Delay between speedwalk steps", PreferenceKind.Integer, "0")
        {
            IsCmud = true,
            Min = 0, Max = 60_000, Step = 50, Unit = "ms",
            Scope = PreferenceScope.ProfileWithAppDefault,
            AppStorage = AppSlot.Value("SendDelay"),
            ProfileStorage = ProfileSlot.Option(Pref("SendDelay")),
            Target = PreferenceTarget.Scripting,
            Help = "Milliseconds between the steps of a speedwalk (.3n2e or a stored path). 0 sends them all at once; with a delay the " +
                   "script waits for the walk, and #ABORT ALL stops it. The mapper's walks have their own modes (Fast, Safe, Slow).",
            Keywords = "speedwalk delay send lines",
        });
        l.Add(new("SpeedwalkRun", "Scripting", "General Scripting", "Speedwalk run command", PreferenceKind.Text, "")
        {
            IsCmud = false,
            AllowEmpty = true, Placeholder = "none (a line per step)",
            Scope = PreferenceScope.Profile,
            ProfileStorage = ProfileSlot.Option(Pref("SpeedwalkRun")),
            Target = PreferenceTarget.Scripting,
            Help = "azMUD's own: the MUD's speedwalk command (Aardwolf: run), used by #RUN: #RUN temple or #RUN 2n3s6e sends the path as " +
                   "one command, run 3en, instead of a line per step; doors and other commands are sent between the runs. %1 marks where " +
                   "the path goes (else after a space). The mapper still follows every step. Empty: #RUN walks as #WALK. #WALK and " +
                   "speedwalks (.2n3e) never use it.",
            Keywords = "run speedwalk aardwolf",
        });
        l.Add(new("zMUDCompat", "Scripting", "General Scripting", "zMUD compatibility: single | and & are OR and AND", PreferenceKind.Bool, "0")
        {
            IsCmud = true,
            Scope = PreferenceScope.Profile,
            ProfileStorage = ProfileSlot.Option(AzMud.ZScript.ZScriptEngine.ZMudCompatOption),
            Target = PreferenceTarget.Scripting,
            Help = "cMUD treats | as the string-list separator and needs || and && (or OR and AND). Turn this on for old zMUD scripts.",
        });
        l.Add(new("zMUDParams", "Scripting", "General Scripting", "zMUD compatibility: %1 and %%1 in settings made by scripts", PreferenceKind.Bool, "0")
        {
            Scope = PreferenceScope.Profile,
            ProfileStorage = ProfileSlot.Option(AzMud.ZScript.ZScriptEngine.ZMudParamsOption),
            Target = PreferenceTarget.Scripting,
            Help = "When an alias or trigger creates a setting, zMUD put the alias's %1 in everywhere and turned %%1 into %1 " +
                   "(#ALIAS make {#ALIAS %1 {cast %1 %%1}}). cMUD reversed this: inside the new setting %1 is its own " +
                   "parameter and %%1 is the creating alias's (#ALIAS make {#ALIAS %1 {cast %%1 %1}}). Turn this on for old " +
                   "zMUD scripts; off is cMUD's behaviour.",
            Keywords = "zmud parameters %%1 delayed",
        });

        // azMUD's: cMUD 3.34 bugs a session can opt in to, for scripts that were written around them. Off by default; azMUD
        // behaves correctly. Packages loaded from cMUD files turn them all on (docs: Breaking changes, "on purpose").
        void CmudBug(string id, string label, string help) =>
            l.Add(new(id, "Scripting", "cMUD Compatibility", label, PreferenceKind.Bool, "0")
            {
                IsCmud = false,
                Scope = PreferenceScope.Profile,
                ProfileStorage = ProfileSlot.Option(Pref(id)),
                Target = PreferenceTarget.Scripting,
                Help = help,
                Keywords = "cmud compatibility bug legacy",
            });
        // In the order of CmudBugs.All (a test checks that every switch has its row).
        CmudBug(AzMud.ZScript.ZScriptEngine.CmudBugs.Truth32, "Conditions test only the low 32 bits of a whole number",
            "cMUD 3.34 bug: #IF, #WHILE, %if, AND and OR look only at the low 32 bits of a whole number, so #IF (4294967296) " +
            "takes the false branch (NOT still sees it as true). Off: any number that is not 0 is true.");
        CmudBug(AzMud.ZScript.ZScriptEngine.CmudBugs.CaseCompare, "Text comparisons see case",
            "cMUD 3.34 compares text case-sensitively, although its help says comparisons ignore case: abc=ABC is 0 and " +
            "\"a\"<\"B\" is 0. Off: =, <>, <, >, <= and >= (and #SWITCH's matching) ignore case, so abc=ABC is 1.");
        CmudBug(AzMud.ZScript.ZScriptEngine.CmudBugs.TextSubtract, "Text after a minus makes the result 0",
            "cMUD 3.34: 5-abc is 0 and 7-\"2\" is 0, while abc-5 is -5. Off: text that is not a number counts as 0 on either " +
            "side, so 5-abc is 5.");
        CmudBug(AzMud.ZScript.ZScriptEngine.CmudBugs.DivideByZero, "Dividing by zero gives 0",
            "cMUD 3.34: 5/0, 5\0, 5.0/0 and %mod(5,0) are 0, with no message. Off: dividing by zero is an error that stops " +
            "the script and says where.");
        CmudBug(AzMud.ZScript.ZScriptEngine.CmudBugs.BigNumbers, "Whole numbers beyond 2^53 lose digits",
            "cMUD 3.34 works out +, - and * in floating point once the result passes 2^53: 9007199254740992+1 is 9007199254740992, " +
            "a result past 2^63 is 0, and digits after the 17th print as zeros. Off: whole numbers are exact up to 2^63.");
        CmudBug(AzMud.ZScript.ZScriptEngine.CmudBugs.FoldSums, "Numbers join a sum when the line compiles",
            "cMUD 3.34 adds a number to a sum that ends in a number before the line runs: abc+1+2 is abc3 and 1+2+abc+3+4 " +
            "is 3abc7. Off: + works left to right, so abc+1+2 is abc12.");
        CmudBug(AzMud.ZScript.ZScriptEngine.CmudBugs.AmpersandFields, "&name inside a word is a database field",
            "cMUD 3.34 reads &D in R&D as the database field D, so R&D is just R (and a&&b is a&). Off: & starts a field " +
            "only at the start of a word, so R&D stays R&D.");
        CmudBug(AzMud.ZScript.ZScriptEngine.CmudBugs.BarSpace, "The space before the first | is dropped",
            "cMUD 3.34: an assigned value that is not an expression loses the space before its first |, so zr = a b | c " +
            "stores \"a b| c\". Off: the value is stored as written.");
        CmudBug(AzMud.ZScript.ZScriptEngine.CmudBugs.ListInPlace, "{X|@t.hp} changes @t.hp",
            "cMUD 3.34 bug: a braced list that holds a key or item reference adds the other items to that member as well as " +
            "giving the list: after #SHOW {X|@t.hp}, t.hp is 50|X. Off: the braces only give the list (X|50).");
        CmudBug(AzMud.ZScript.ZScriptEngine.CmudBugs.ReexpandResults, "Stored function results are expanded again",
            "cMUD 3.34 expands the result of a function call again when an assignment or #VAR stores it, and trims its end: " +
            "zr = %upper(\"@zv\") stores zv's value, zr = %upper(\"%1\") stores nothing. Off: the result is stored as returned (@ZV).");
        CmudBug(AzMud.ZScript.ZScriptEngine.CmudBugs.PackagePaths, "//name paths reach only packages, modules and windows",
            "cMUD 3.34: @//Combat/hp reads hp from the package, module or window Combat; for an ordinary top-level class Combat " +
            "it is empty. Off: //Combat/hp also reaches an ordinary top-level class.");
        CmudBug(AzMud.ZScript.ZScriptEngine.CmudBugs.TableOrder, "Tables keep their keys in hash order",
            "cMUD 3.34 keeps a table's keys in a hash tree: a stored table lists them in that order (level=20|name=Zugg after " +
            "adding name then level), and %iskey(\"Name=Zugg|Level=20\",level) is 1. Off: keys stay in the order they were added.");
        CmudBug(AzMud.ZScript.ZScriptEngine.CmudBugs.StringQuirks, "String functions' edge cases",
            "cMUD 3.34: %begins(x,\"\") is 0 (while %ends(x,\"\") is 1), %numwords(\"a b  c\") is 4 and %word counts the empty " +
            "word between two spaces, %hexnum reads a character that is not a hex digit as -1 (%hexnum(12g) is 287), and " +
            "%concat(\"00\",5678) is 5678. Off: an empty prefix matches, a run of spaces is one separator, %hexnum gives 0 " +
            "for text that is not hex, and %concat keeps the text (005678).");
        CmudBug(AzMud.ZScript.ZScriptEngine.CmudBugs.ReadStatements, "#READ works statement by statement",
            "cMUD 3.34's #READ skips lines that start with ;, joins lines until their { and } balance (so a multi-line " +
            "#ALIAS {...} is one statement), and runs each statement on its own, so a $local set on one line is gone on " +
            "the next. Off: each line runs by itself (a { } block must be on one line) and ; follows the comment setting.");

        void Special(string id, string label, char def, Func<ScriptSyntaxOptions, char> get, Action<ScriptSyntaxOptions, char> set, string help) =>
            l.Add(new(id, "Scripting", "Special Characters", label, PreferenceKind.Char, def.ToString())
            {
                IsCmud = !id.StartsWith("iLine", StringComparison.Ordinal),
                Scope = PreferenceScope.Profile,
                ProfileStorage = SyntaxChar(get, set, def),
                Validate = ValidSpecialChar,
                Target = PreferenceTarget.Scripting,
                Help = help,
            });
        Special("iComChar", "Command Char", '#', s => s.CommandChar, (s, c) => s.CommandChar = c, "Starts a command (#SAY). #DEFAULT also changes it.");
        Special("iSepChar", "Separator Char", ';', s => s.SeparatorChar, (s, c) => s.SeparatorChar = c, "Separates commands on one line.");
        Special("iVarChar", "Variable Char", '@', s => s.VariableChar, (s, c) => s.VariableChar = c, "Starts a variable (@hp).");
        Special("iParamChar", "Parameter Char", '%', s => s.ParamChar, (s, c) => s.ParamChar = s.FunctionChar = c, "Starts a function (%len) or a parameter (%1).");
        Special("iMoveChar", "Movement Char", '.', s => s.SpeedwalkChar, (s, c) => s.SpeedwalkChar = c, "Starts a speedwalk (.3n2e).");
        Special("iQuoteChar", "Quote Char", '~', s => s.EscapeChar, (s, c) => s.EscapeChar = s.VerbatimChar = c, "Makes the next character plain text (~@).");
        Special("iLineQuoteChar", "Line Quote Char", '`', s => s.DirectChar, (s, c) => s.DirectChar = c, "At the start of the command line, sends the line as it is.");

        void EngineChar(string id, string label, char def, string help) =>
            l.Add(new(id, "Scripting", "Special Characters", label, PreferenceKind.Char, def.ToString())
            {
                IsCmud = true,
                Scope = PreferenceScope.Profile,
                ProfileStorage = ProfileSlot.Option(Pref(id)),
                Validate = ValidSpecialChar,
                Target = PreferenceTarget.Scripting,
                Help = help,
            });
        EngineChar("iHistChar", "History Char", '!', "!n repeats a command from the history, !text the last one starting with the text.");
        EngineChar("iFocusChar", "Focus Char", ':', "name:command runs the command in another session's window.");
        EngineChar("iMapDirChar", "MapDir Char", '>', ">dir tells the mapper about a move it cannot see.");

        l.Add(new("TickTime", "Scripting", "Tick timer", "Tick interval", PreferenceKind.Integer, "60")
        {
            IsCmud = true,
            Min = 1, Max = 3600, Unit = "s",
            Scope = PreferenceScope.Profile,
            ProfileStorage = ProfileSlot.Option(Pref("TickTime")),
            Target = PreferenceTarget.Scripting,
            Help = "The tick timer (#TICK, #TS, #TON): the MUD's tick. #TSET changes it for the session.",
        });
        l.Add(new("TickMargin", "Scripting", "Tick timer", "Warn this long before the tick", PreferenceKind.Integer, "5")
        {
            IsCmud = true,
            Min = 1, Max = 3600, Unit = "s",
            Scope = PreferenceScope.Profile,
            ProfileStorage = ProfileSlot.Option(Pref("TickMargin")),
            Target = PreferenceTarget.Scripting,
        });
        l.Add(new("TickMess", "Scripting", "Tick timer", "Show the tick warning", PreferenceKind.Bool, "1")
        {
            IsCmud = true,
            Scope = PreferenceScope.Profile,
            ProfileStorage = ProfileSlot.Option(Pref("TickMess")),
            Target = PreferenceTarget.Scripting,
        });
        l.Add(new("TickCommand", "Scripting", "Tick timer", "Command run at the warning", PreferenceKind.Text, "")
        {
            IsCmud = true,
            AllowEmpty = true, Placeholder = "none",
            Scope = PreferenceScope.Profile,
            ProfileStorage = ProfileSlot.Option(Pref("TickCommand")),
            Target = PreferenceTarget.Scripting,
        });
        l.Add(new("ShowTickTimer", "User Interface", "Command line", "Show tick timer", PreferenceKind.Bool, "0")
        {
            Scope = PreferenceScope.ProfileWithAppDefault,
            AppStorage = AppSlot.Value("ShowTickTimer"),
            ProfileStorage = ProfileSlot.Option(Pref("ShowTickTimer")),
            Target = PreferenceTarget.StatusBar,
            Help = "cMUD's \"Show tick timer\" (no %pref ID): the seconds to the next tick while the tick timer runs (#TON, #TSET).",
            Keywords = "tick timer countdown status bar",
        });
    }

    // ------------------------------------------------------------------ Session

    private static void Session(List<PreferenceDefinition> l)
    {
        l.Add(new("UseTls", "Network", "Connection", "Connect with TLS (encrypted)", PreferenceKind.Bool, "0")
        {
            Scope = PreferenceScope.Profile,
            ProfileStorage = new(p => p.UseTls ? "1" : null, (p, v) => p.UseTls = v == "1"),
            Target = PreferenceTarget.Protocols,
            Timing = PreferenceTiming.NextConnection,
            Help = "For MUDs with a TLS port. Self-signed certificates are accepted, as most MUDs use them.",
            Keywords = "ssl secure",
        });
        l.Add(new("ConnTimer", "Network", "Connection", "Show connection timer", PreferenceKind.Bool, "1")
        {
            IsCmud = true,
            Scope = PreferenceScope.ProfileWithAppDefault,
            AppStorage = AppSlot.Value("ConnTimer"),
            ProfileStorage = ProfileSlot.Option(Pref("ConnTimer")),
            Target = PreferenceTarget.StatusBar,
            Help = "How long the session has been connected (h:mm:ss), at the right of the status bar.",
            Keywords = "connection timer time connected clock",
        });
        l.Add(new("AutoConnect", "Network", "Connection", "Auto reconnect", PreferenceKind.Bool, "1")
        {
            IsCmud = true,
            Aliases = ["AutoReconnect"],
            Scope = PreferenceScope.ProfileWithAppDefault,
            AppStorage = AppSlot.Value("AutoConnect"),
            ProfileStorage = ProfileSlot.Option(Pref("AutoConnect")),
            Target = PreferenceTarget.Connection,
            Help = "Reconnects when the MUD closes the connection or the network fails; not after Disconnect, #DISCONNECT or a quit command. The output counts down, with a Cancel link.",
            Keywords = "auto reconnect retry",
        });
        l.Add(new("ConnTime", "Network", "Connection", "Reconnect retry interval (first 10 attempts)", PreferenceKind.Integer, "10")
        {
            IsCmud = true,
            Min = 1, Max = 3600, Unit = "s",
            Scope = PreferenceScope.ProfileWithAppDefault,
            AppStorage = AppSlot.Value("ConnTime"),
            ProfileStorage = ProfileSlot.Option(Pref("ConnTime")),
            Target = PreferenceTarget.Connection,
            Help = "Seconds between the first 10 tries (cMUD's label says 20; its help says 10, as azMUD does).",
            Keywords = "auto reconnect retry interval",
        });
        l.Add(new("ConnTime2", "Network", "Connection", "Reconnect retry interval (later attempts)", PreferenceKind.Integer, "60")
        {
            IsCmud = true,
            Min = 1, Max = 3600, Unit = "s",
            Scope = PreferenceScope.ProfileWithAppDefault,
            AppStorage = AppSlot.Value("ConnTime2"),
            ProfileStorage = ProfileSlot.Option(Pref("ConnTime2")),
            Target = PreferenceTarget.Connection,
            Help = "Seconds between the tries after the tenth.",
            Keywords = "auto reconnect retry interval backoff",
        });
        l.Add(new("ConnRetries", "Network", "Connection", "Tries before giving up", PreferenceKind.Integer, "20")
        {
            Min = 1, Max = AzMud.Client.Net.ReconnectSettings.MostAttempts, Unit = "tries",
            Scope = PreferenceScope.ProfileWithAppDefault,
            AppStorage = AppSlot.Value("ConnRetries"),
            ProfileStorage = ProfileSlot.Option(Pref("ConnRetries")),
            Target = PreferenceTarget.Connection,
            Help = "cMUD always tries 20 times and never more, so a session left unattended does not flood the MUD with connection attempts.",
            Keywords = "auto reconnect retry count",
        });
        l.Add(new("DefPackages", "Scripting", "Packages", "List of default packages loaded for new session", PreferenceKind.MultilineText, "")
        {
            IsCmud = true,
            AllowEmpty = true,
            AppStorage = AppSlot.Value("DefPackages"),
            Target = PreferenceTarget.App,
            Help = "One per line: a package in the shared library (by name, as in the package editor) or a package file. Sessions made " +
                   "with New in the sessions list start with them. cMUD's defaults (English directions, the keypad, clickable URLs) are built in.",
            Keywords = "package library default new session",
        });
        l.Add(new("QuitCommands", "Network", "Connection", "Commands after which the MUD closing the connection is expected", PreferenceKind.MultilineText, "quit\nlogout\nlogoff")
        {
            AllowEmpty = true,
            Scope = PreferenceScope.ProfileWithAppDefault,
            AppStorage = AppSlot.Value("QuitCommands"),
            ProfileStorage = ProfileSlot.Option(Pref("QuitCommands")),
            Target = PreferenceTarget.Connection,
            Help = "One per line. When the MUD closes the connection within a minute of a command starting with one of these words, azMUD does not reconnect.",
            Keywords = "auto reconnect quit logout",
        });
        l.Add(new("ConnTimeout", "Network", "Connection", "Connect timeout", PreferenceKind.Integer, "30")
        {
            IsCmud = true,
            Aliases = ["ConnectTimeout"],
            Min = 1, Max = 600, Unit = "s",
            Scope = PreferenceScope.ProfileWithAppDefault,
            AppStorage = AppSlot.Value("ConnTimeout"),
            ProfileStorage = ProfileSlot.Option(Pref("ConnTimeout")),
            Target = PreferenceTarget.Protocols | PreferenceTarget.Connection,
            Timing = PreferenceTiming.NextConnection,
            Help = "cMUD's connect timeout: how long a connection attempt may take (through the proxy and the TLS handshake too).",
            Keywords = "connect timeout",
        });
        l.Add(new("KeychainAccess", "Network", "Connection", "macOS: how azMUD reaches the saved passwords in the Keychain", PreferenceKind.Choice, "tool")
        {
            Choices =
            [
                new("tool", "Through Apple's security tool: no Keychain prompts (testing builds)"),
                new("app", "Per app: only azMUD may read them (needs a Developer ID-signed build)"),
            ],
            AppStorage = AppSlot.Value("KeychainAccess"),
            Target = PreferenceTarget.App,
            Help = "azMUD's builds are signed without an Apple Developer ID, so per app every new build is a stranger to the Keychain " +
                   "and asks once. Through the security tool no build asks, but any program running as you could read the passwords " +
                   "with that tool. Switching keeps the passwords; the first read of each may ask once.",
            Keywords = "keychain password prompt security developer id",
        });
        Proxy(l);
        l.Add(new("PromptTimeout", "Session", "Prompt", "A line without a newline is a prompt after", PreferenceKind.Integer, "250")
        {
            Min = 0, Max = 10_000, Step = 50, Unit = "ms",
            Scope = PreferenceScope.ProfileWithAppDefault,
            AppStorage = AppSlot.Value("PromptTimeout"),
            ProfileStorage = ProfileSlot.Option(Pref("PromptTimeout")),
            Target = PreferenceTarget.Protocols,
            Help = "Prompt triggers fire and the prompt shows when the MUD sends nothing more for this long. 0: only GA/EOR mark prompts.",
        });
        l.Add(new("PromptMarkerEndsLine", "Session", "Prompt", "GA/EOR end the line (Mudlet style)", PreferenceKind.Bool, "0")
        {
            Scope = PreferenceScope.ProfileWithAppDefault,
            AppStorage = AppSlot.Value("PromptMarkerEndsLine"),
            ProfileStorage = ProfileSlot.Option(Pref("PromptMarkerEndsLine")),
            Target = PreferenceTarget.Protocols,
            Help = "Off (zMUD): the prompt stays open until the next line, so your command is echoed after it.",
        });
        l.Add(new("EchoOnPromptLine", "Session", "Prompt", "Echo commands on the prompt line", PreferenceKind.Bool, "1")
        {
            Scope = PreferenceScope.ProfileWithAppDefault,
            AppStorage = AppSlot.Value("EchoOnPromptLine"),
            ProfileStorage = ProfileSlot.Option(Pref("EchoOnPromptLine")),
            Target = PreferenceTarget.Protocols,
            Help = "zMUD style: \"<100hp> look\". Off: the command gets its own line.",
        });
    }

    // ------------------------------------------------------------------ Network › Proxy server

    /// <summary>The proxy kinds cMUD offers (SOCKS4, SOCKS5 with a login, a telnet proxy with a connect command).</summary>
    internal static PreferenceChoice[] ProxyChoices =>
        [new("none", "None (connect directly)"), new("socks4", "SOCKS4"), new("socks5", "SOCKS5"), new("telnet", "Telnet proxy")];

    private static void Proxy(List<PreferenceDefinition> l)
    {
        PreferenceDefinition Def(string id, string label, PreferenceKind kind, string def, string help, bool secret = false) =>
            new(id, "Network", "Proxy server", label, kind, def)
            {
                IsCmud = true,
                Scope = PreferenceScope.ProfileWithAppDefault,
                AppStorage = secret ? PreferenceSecrets.App(id) : AppSlot.Value(id),
                ProfileStorage = secret ? PreferenceSecrets.Profile(id) : ProfileSlot.Option(Pref(id)),
                Target = PreferenceTarget.Protocols | PreferenceTarget.Connection,
                Timing = PreferenceTiming.NextConnection,
                Help = help,
                AllowEmpty = kind == PreferenceKind.Text,
                IsSecret = secret,
                Keywords = "proxy firewall socks",
            };

        l.Add(Def("ProxyType", "Connect through", PreferenceKind.Choice, "none",
            "cMUD's proxy types: a SOCKS4 or SOCKS5 proxy (firewalls usually run one on port 1080), or a telnet proxy (a shell you log in to, which then connects to the MUD).")
            with { Choices = ProxyChoices });
        l.Add(Def("ProxyHost", "SOCKS proxy host", PreferenceKind.Text, "", "The SOCKS proxy's host name or address.") with { Placeholder = "proxy.example.com" });
        l.Add(Def("ProxyPort", "SOCKS proxy port", PreferenceKind.Integer, "1080", "") with { Min = 1, Max = 65535 });
        l.Add(Def("ProxyUser", "SOCKS user name", PreferenceKind.Text, "", "SOCKS5: the login, if the proxy asks for one (SOCKS4 sends it as the user id)."));
        l.Add(Def("ProxyPassword", "SOCKS password", PreferenceKind.Text, "", "SOCKS5: the password. Kept in the credential store, not in a file.", secret: true));
        l.Add(Def("TelnetHost", "Telnet proxy host", PreferenceKind.Text, "", "The computer to log in to.") with { Placeholder = "shell.example.com" });
        l.Add(Def("TelnetPort", "Telnet proxy port", PreferenceKind.Integer, "23", "") with { Min = 1, Max = 65535 });
        l.Add(Def("TelnetUser", "Telnet proxy login", PreferenceKind.Text, "", "Sent at the proxy's login prompt (leave empty when it asks for none)."));
        l.Add(Def("TelnetPassword", "Telnet proxy password", PreferenceKind.Text, "", "Sent at the proxy's password prompt. Kept in the credential store, not in a file.", secret: true));
        l.Add(Def("ProxyCommand", "Telnet connect command", PreferenceKind.Text, AzMud.Client.Net.TelnetProxyConnector.DefaultConnectCommand,
            "Sent to the telnet proxy once you are logged in; %host and %port are the MUD's.") with { AllowEmpty = false });
    }

    // ------------------------------------------------------------------ Telnet and protocols

    private static void Protocols(List<PreferenceDefinition> l)
    {
        PreferenceDefinition Switch(string id, bool cmud, string page, string label, string help, bool def = true,
            PreferenceTiming timing = PreferenceTiming.NextConnection, PreferenceTarget target = PreferenceTarget.Protocols, string category = "Session") =>
            new(id, category, page, label, PreferenceKind.Bool, Bool(def))
            {
                IsCmud = cmud,
                Scope = PreferenceScope.ProfileWithAppDefault,
                AppStorage = AppSlot.Value(id),
                ProfileStorage = ProfileSlot.Option(Pref(id)),
                Target = target,
                Timing = timing,
                Help = help,
            };

        l.Add(Switch("DoNAWS", true, "Emulation", "Send window resize (NAWS)", "Telnet option 31: the MUD formats its text for the output's width."));
        l.Add(Switch("DoEOR", true, "Emulation", "Use GA/EOR for prompt", "Telnet option 25: the MUD marks the end of each prompt."));
        l.Add(Switch("DoMCCP", true, "Emulation", "Compression (MCCP)", "Telnet options 85 and 86: the MUD compresses what it sends."));
        l.Add(Switch("DoCharset", false, "Emulation", "Negotiate the character set (CHARSET)", "Telnet option 42: agree on UTF-8 with the MUD."));
        l.Add(Switch("DoMSDP", false, "Emulation", "MSDP", "Telnet option 69: the MUD Server Data Protocol (%msdp, the MSDP events)."));
        l.Add(Switch("DoMSSP", false, "Emulation", "MSSP", "Telnet option 70: the MUD Server Status Protocol (%mssp)."));
        l.Add(Switch("DoVT100", true, "Emulation", "VT102 emulation",
            "The MUD's cursor codes: cursor movement, erase and scroll regions, as a VT100 terminal. A status bar the MUD keeps outside " +
            "its scroll region is shown above or below the output and updated in place, while the text in the region still goes to " +
            "the scrollback and the triggers; a full-screen program (vi, less) is shown over the output. Off: the codes are dropped.",
            timing: PreferenceTiming.Immediately) with { Keywords = "vt100 vt102 terminal cursor scroll region status bar keypad" });
        l.Add(Switch("DoMCP", true, "Emulation", "MCP Emulation", "Answer MCP 2.1 when the MUD starts it; its out-of-band lines are not shown.",
            timing: PreferenceTiming.Immediately));
        l.Add(Switch("DoPueblo", true, "Emulation", "Pueblo emulation",
            "The subset of Pueblo's HTML that cMUD reads (links with xch_cmd, <IMG>, xch_mudtext, xch_pane), in the MXP engine, once the " +
            "MUD says it is Pueblo-enhanced (MXP › Auto-detect Pueblo) or #PUEBLO turns it on. Needs MXP/HTML.",
            timing: PreferenceTiming.Immediately));
        l.Add(new("TermType", "Session", "Emulation", "Terminal Type", PreferenceKind.Text, "XTERM-256COLOR")
        {
            IsCmud = true,
            Scope = PreferenceScope.ProfileWithAppDefault,
            AppStorage = AppSlot.Value("TermType"),
            ProfileStorage = ProfileSlot.Option(Pref("TermType")),
            Target = PreferenceTarget.Protocols,
            Timing = PreferenceTiming.NextConnection,
            Help = "What azMUD answers to TTYPE after its name (and before the MTTS flags). cMUD answered \"cmud\"; some MUDs pick colours by it.",
        });
        l.Add(Switch("TelnetOptions", true, "Emulation", "Telnet options",
            "Telnet option negotiation. Off: azMUD answers no telnet option requests at all (for old MUDs that mishandle them), and the telnet switches below do nothing."));
        l.Add(new("TelnetExtraOptions", "Session", "Emulation", "Also accept these telnet options", PreferenceKind.Text, "")
        {
            AllowEmpty = true,
            Placeholder = "e.g. 200 201",
            Scope = PreferenceScope.ProfileWithAppDefault,
            AppStorage = AppSlot.Value("TelnetExtraOptions"),
            ProfileStorage = ProfileSlot.Option(Pref("TelnetExtraOptions")),
            Target = PreferenceTarget.Protocols,
            Timing = PreferenceTiming.NextConnection,
            Validate = v => TelnetOptionList(v).Error,
            Help = "Option numbers (0–255) azMUD agrees to although it has no support of its own, so the MUD sends their data to Telnet triggers " +
                   "(cMUD's Telnet trigger type, e.g. ATCP is 200). An enabled Telnet trigger's option is accepted without being listed here.",
            Keywords = "telnet trigger atcp custom protocol",
        });

        // GMCP (docs/reference/gmcp.md: the azmud.gmcp.* profile options).
        l.Add(new("DoGMCP", "Protocols", "GMCP", "GMCP Emulation", PreferenceKind.Bool, "1")
        {
            Scope = PreferenceScope.ProfileWithAppDefault,
            AppStorage = AppSlot.Value("DoGMCP"),
            ProfileStorage = ProfileSlot.Option(GmcpSettings.KeyPrefix + "enabled"),
            Target = PreferenceTarget.Protocols | PreferenceTarget.Gmcp,
            Timing = PreferenceTiming.NextConnection,
            Help = "Telnet option 201: accept GMCP when the MUD offers it (%gmcp, GMCP triggers, the mapper's Room.Info).",
        });
        PreferenceDefinition Gmcp(string id, string key, string label, PreferenceKind kind, string def, string help) =>
            new(id, "Protocols", "GMCP", label, kind, def)
            {
                Scope = PreferenceScope.Profile,
                ProfileStorage = ProfileSlot.Option(GmcpSettings.KeyPrefix + key),
                AllowEmpty = true,
                Target = PreferenceTarget.Gmcp,
                Help = help,
                Keywords = GmcpSettings.KeyPrefix + key,
            };
        l.Add(Gmcp("GmcpModulesAdd", "modules.add", "Packages to announce as well", PreferenceKind.MultilineText, "",
            "One per line, with the version: IRE.Composer 1. A new version replaces the standard one. Applies on the next connection.")
            with { Timing = PreferenceTiming.NextConnection });
        l.Add(Gmcp("GmcpModulesRemove", "modules.remove", "Standard packages not to announce", PreferenceKind.MultilineText, "",
            $"One per line (Group). The standard list: {string.Join(", ", GmcpModules.Standard)}.") with { Timing = PreferenceTiming.NextConnection });
        l.Add(Gmcp("GmcpMerge", "merge", "Merge messages into the stored data", PreferenceKind.Bool, "1",
            "cMUD 3.x: the keys a message sends replace the stored ones and the others stay. Off: each message replaces the package (Mudlet)."));
        l.Add(Gmcp("GmcpChannelWindow", "channels.window", "Show Comm.Channel.Text in the window", PreferenceKind.Text, "",
            "A named window; {channel} in the name gives one window per channel. Empty: off."));
        l.Add(Gmcp("GmcpVitalsGauges", "vitals.gauges", "Gauges for the vitals", PreferenceKind.Bool, "0",
            "A gauge for every x / maxx pair of the vitals package (hp/maxhp, mp/maxmp…)."));
        l.Add(Gmcp("GmcpVitalsPackage", "vitals.package", "Vitals package", PreferenceKind.Text, "Char.Vitals", "The package those gauges read."));
        l.Add(Gmcp("GmcpGauges", "gauges", "Gauges bound to GMCP values", PreferenceKind.MultilineText, "",
            "One per line: HP = char.vitals.hp / char.maxstats.maxhp."));
        l.Add(Gmcp("GmcpMedia", "media", "Play Client.Media sounds and music", PreferenceKind.Bool, "1", "The standard Client.Media package, through the session's sounds."));
        l.Add(Gmcp("GmcpPing", "ping", "Core.Ping every", PreferenceKind.Integer, "0", "Measures the round trip. 0: never.") with { Min = 0, Max = 3600, Unit = "s" });

        // GMCP room data: in Map Preferences › Configuration › Room data, with the other ways the mapper reads rooms.
        var room = GmcpRoomMapping.Default;
        PreferenceDefinition Room(string id, string key, string label, string def, string help) =>
            new(id, "Configuration", MapPreferenceCatalog.RoomDataPage, label, PreferenceKind.Text, def)
            {
                MapPreference = true,
                Scope = PreferenceScope.Profile,
                ProfileStorage = ProfileSlot.Option(GmcpRoomMapping.KeyPrefix + key),
                AllowEmpty = true,
                Target = PreferenceTarget.Gmcp | PreferenceTarget.Mapper,
                Help = help,
                Keywords = "mapper " + GmcpRoomMapping.KeyPrefix + key,
            };
        static string Paths(List<string> paths) => string.Join("|", paths);
        l.Add(Room("GmcpRoomPackage", "package", "Message with the room data", room.Package, "The mapper reads rooms from this GMCP message."));
        l.Add(Room("GmcpRoomMaxNum", "maxnum", "Highest room number", "", "Numbers above it are not rooms (IRE: 0x70000000). Empty: no limit.") with { Placeholder = "no limit" });
        l.Add(Room("GmcpRoomNum", "num", "Room number", Paths(room.Num), "Paths tried in order, separated by |."));
        l.Add(Room("GmcpRoomName", "name", "Name", Paths(room.Name), "Paths tried in order, separated by |."));
        l.Add(Room("GmcpRoomZone", "zone", "Zone", Paths(room.Zone), "Paths tried in order, separated by |."));
        l.Add(Room("GmcpRoomTerrain", "terrain", "Terrain", Paths(room.Terrain), "Paths tried in order, separated by |."));
        l.Add(Room("GmcpRoomDesc", "desc", "Description", Paths(room.Description), "Paths tried in order, separated by |."));
        l.Add(Room("GmcpRoomExits", "exits", "Exits", Paths(room.Exits), "Paths tried in order, separated by |."));
        l.Add(Room("GmcpRoomFlags", "flags", "Flags", Paths(room.Flags), "Stored as the room's flags in Map mode. Empty: none."));
        l.Add(Room("GmcpRoomX", "x", "X coordinate", Paths(room.X), "#n is the n-th comma-separated part of a string."));
        l.Add(Room("GmcpRoomY", "y", "Y coordinate", Paths(room.Y), "#n is the n-th comma-separated part of a string."));

        l.Add(Switch("DoMXP", true, "Emulation", "MXP/HTML", "Telnet option 91: MXP colours, links, sounds, images, room tags and gauges."));
        const string mxp = "MXP/HTML Options";
        l.Add(Switch("MXPGauges", true, mxp, "Automatic Gauges", "The MUD's <GAUGE hp Max=maxhp Caption=HP> tags make gauges in the status bar that follow the entities.",
            timing: PreferenceTiming.Immediately, target: PreferenceTarget.StatusBar, category: "MXP"));
        l.Add(Switch("MXPStatbar", true, mxp, "Automatic Stat Bar", "The MUD's <STAT> tags make status bar items that show the entities.",
            timing: PreferenceTiming.Immediately, target: PreferenceTarget.StatusBar, category: "MXP"));
        l.Add(Switch("MXPStatus", true, mxp, "Allow MXP in Status Window", "Off: MXP tags in #STWIN (and #STATUS) items are shown as text.",
            timing: PreferenceTiming.Immediately, target: PreferenceTarget.StatusBar, category: "MXP"));
        l.Add(Switch("PuebloDetect", true, mxp, "Auto-detect Pueblo",
            "\"This world is Pueblo … enhanced\" from the MUD is answered with PUEBLOCLIENT 2.01 (as #PUEBLO does) and turns Pueblo " +
            "emulation on. Off: only #PUEBLO does.", timing: PreferenceTiming.Immediately, category: "MXP"));
        l.Add(Switch("PuebloPopup", true, mxp, "Popup Pueblo windows",
            "Pueblo's <xch_pane> may open windows (as MXP frames). Off: the MUD cannot open windows that way.",
            timing: PreferenceTiming.Immediately, category: "MXP"));
        const string msp = "Sound Protocol (MSP) Options";
        l.Add(Switch("DoMSP", true, msp, "Enable Sound Protocol (MSP)", "Telnet option 90 and the !!SOUND and !!MUSIC triggers.",
                target: PreferenceTarget.Protocols | PreferenceTarget.Sound, category: "MSP")
            with { Timing = PreferenceTiming.Immediately });
        l.Add(Switch("InlineMSP", true, msp, "Allow inline MSP",
            "The original MSP needed each trigger on a line of its own; off, triggers inside a line (in chat, say) are shown as text.",
            timing: PreferenceTiming.Immediately, category: "MSP"));
        l.Add(Switch("EchoMSP", true, msp, "Echo MSP triggers", "For debugging: the !!SOUND(…) text stays in the line.", def: false,
            timing: PreferenceTiming.Immediately, category: "MSP"));
    }

    // ------------------------------------------------------------------ Logging

    private static void Logging(List<PreferenceDefinition> l)
    {
        PreferenceDefinition Log(string id, bool cmud, string label, bool def, string help, PreferenceTiming timing = PreferenceTiming.NextUse) =>
            new(id, "Session", "Logging", label, PreferenceKind.Bool, Bool(def))
            {
                IsCmud = cmud,
                Scope = PreferenceScope.ProfileWithAppDefault,
                AppStorage = AppSlot.Value(id),
                ProfileStorage = ProfileSlot.Option(Pref(id)),
                Target = PreferenceTarget.Logging,
                Timing = timing,
                Help = help,
            };
        l.Add(Log("LogANSI", true, "Log ANSI color", false,
            "Writes the ANSI colour codes. Logs named .ans are always ANSI and .htm/.html always HTML; this is for the others (.txt, .log, no extension)."));
        l.Add(Log("LogTimestamps", false, "Log timestamps", false,
            "[12:34:56] before each line, in the timestamp format of Session › Scrollback (cMUD's option, which has no %pref ID)."));
        l.Add(Log("LogCommands", true, "Log Commands", true, "The echoed commands (never passwords).", PreferenceTiming.Immediately));
        l.Add(Log("SaveScrollback", true, "Save scrollback buffer to log when log opened", false, "The log then starts with what is already in the output."));
        l.Add(Log("LogGagged", false, "Log gagged lines", false, "Lines triggers hid (#GAG) still go to the log.", PreferenceTiming.Immediately));
    }

    // ------------------------------------------------------------------ Sounds

    private static void Sounds(List<PreferenceDefinition> l)
    {
        l.Add(new("Sound", "Sounds", "Sounds", "Enable Sounds", PreferenceKind.Bool, "1")
        {
            IsCmud = true,
            Scope = PreferenceScope.ProfileWithAppDefault,
            AppStorage = AppSlot.Value("Sound"),
            ProfileStorage = ProfileSlot.Option("azmud.sounds"),
            Target = PreferenceTarget.Sound,
            Help = "MSP and MXP sounds, #PLAY, #BEEP and the bell. View › Sounds switches them for the session.",
        });
        PreferenceDefinition File(string id, string label, string help) =>
            new(id, "Sounds", "Sounds", label, PreferenceKind.Text, "")
            {
                IsCmud = true,
                AllowEmpty = true, Placeholder = id == "BeepSound" ? "the system beep" : "none",
                AppStorage = AppSlot.Value(id),
                Target = PreferenceTarget.Sound,
                Help = help,
                Keywords = "file wav mp3",
            };
        l.Add(File("BeepSound", "Beep Sound", "The sound file for #BEEP and the bell (full path, or in the session's sounds folder)."));
        l.Add(File("StartupSound", "Startup Sound", "A sound file played when azMUD starts."));
        l.Add(File("ConnectSound", "Connect Sound", "A sound file played when a session connects."));
        l.Add(File("DisconnectSound", "Disconnect Sound", "A sound file played when the MUD disconnects."));
        l.Add(File("SoundDir", "Sound Directory",
            "A folder searched for sounds after the session's sounds folder. MSP, #PLAY and the sound files above use it."));
        l.Add(new("DownloadSound", "MSP", "Sound Protocol (MSP) Options", "Enable sound downloading", PreferenceKind.Bool, "1")
        {
            IsCmud = true,
            Scope = PreferenceScope.ProfileWithAppDefault,
            AppStorage = AppSlot.Value("DownloadSound"),
            ProfileStorage = ProfileSlot.Option(Pref("DownloadSound")),
            Target = PreferenceTarget.Sound,
            Help = "Missing MSP sounds are downloaded from the URL the MUD gives (at most 20 MB each), into the session's sounds folder.",
        });
        l.Add(new("DownloadPlay", "MSP", "Sound Protocol (MSP) Options", "Play sound after download", PreferenceKind.Bool, "1")
        {
            IsCmud = true,
            Scope = PreferenceScope.ProfileWithAppDefault,
            AppStorage = AppSlot.Value("DownloadPlay"),
            ProfileStorage = ProfileSlot.Option(Pref("DownloadPlay")),
            Target = PreferenceTarget.Sound,
        });
        l.Add(new("SoundURL", "MSP", "Sound Protocol (MSP) Options", "Default URL path", PreferenceKind.Text, "")
        {
            IsCmud = true,
            AllowEmpty = true, Placeholder = "the MUD's",
            Scope = PreferenceScope.Profile,
            ProfileStorage = ProfileSlot.Option(Pref("SoundURL")),
            Target = PreferenceTarget.Sound,
            Help = "Where missing sounds are downloaded from until the MUD names a URL (!!SOUND(Off U=…)).",
        });
    }

    // ------------------------------------------------------------------ Mapper

    /// <summary>
    /// The mapper's per-session preferences (<c>azmud.mapper.*</c>), edited in Map Preferences: each is on its tab there
    /// (<see cref="MapPreferenceCatalog.Tabs"/>), with cMUD's label where cMUD's window has the same option (the label
    /// azMUD had before is in the keywords, for the search). WalkTimeout and AbortWalk are cMUD's Scripting › Slow
    /// walking, and on Map Preferences' Speedwalking too.
    /// </summary>
    private static void Mapper(List<PreferenceDefinition> l)
    {
        var defaults = new MapperSettings();
        PreferenceDefinition M(string id, string page, string key, string label, PreferenceKind kind, string def, string help = "", string category = "Configuration",
            string formerly = "") =>
            new(id, category, page, label, kind, def)
            {
                MapPreference = category != "Scripting",
                AllowEmpty = kind is PreferenceKind.Text or PreferenceKind.MultilineText,
                Scope = PreferenceScope.Profile,
                ProfileStorage = ProfileSlot.Option(MapperSettings.KeyPrefix + key),
                Target = PreferenceTarget.Mapper,
                Help = help,
                Keywords = "map mapper " + MapperSettings.KeyPrefix + key + " " + formerly,
            };
        l.Add(M("MapCapture", MapPreferenceCatalog.RoomDataPage, "capture", "Room data from", PreferenceKind.Choice, "Auto",
            "Auto: GMCP Room.Info when the MUD sends it, else MXP room tags, else the text capture (the Room Name, Room Description, Room Exits " +
            "and MUD Prompt tabs).") with { Choices = [new("Auto", "Automatic"), new("Gmcp", "GMCP"), new("Mxp", "MXP room tags"), new("Text", "Text capture"), new("Scripts", "Scripts (#TAG)")] });

        // Configuration › Room Name (cMUD's "Manual Mapper configuration", page 1).
        const string name = "Room Name";
        l.Add(M("MapCaptureName", name, "capture.name", "Room Name", PreferenceKind.Bool, Bool(defaults.CaptureName),
            "The MUD shows room names. Off: rooms are told apart without them.", formerly: "The MUD shows room names"));
        l.Add(M("MapNameLine", name, "capture.name.line", "Name Start Line", PreferenceKind.Integer, "0",
            "The name's line in the paragraph; 0 = the first line. Used without a colour or pattern.", formerly: "Name line in the paragraph") with { Min = 0, Max = 50 });
        l.Add(M("MapVnumPattern", name, "capture.vnum.pattern", "Parse vNum in Name", PreferenceKind.Text, "",
            "A regular expression on the name line; group 1 is the room number (cMUD's switch looks for it itself). Empty: no number.",
            formerly: "Room number pattern (Parse vNUM)") with { Validate = ValidRegex, Placeholder = "none" });
        l.Add(M("MapNameAfterPrompt", name, "capture.name.afterprompt", "Match Room Name at End of line", PreferenceKind.Bool, Bool(defaults.NameAfterPrompt),
            "The name may follow a prompt on its line (many MUDs show the prompt before the room name).",
            formerly: "Match room names at the end of the line (after a prompt)"));
        l.Add(M("MapNamePeriod", name, "capture.name.period", "Name ends with period", PreferenceKind.Bool, Bool(defaults.NameEndsWithPeriod),
            formerly: "Room names end with a period"));
        l.Add(M("MapNameProperCase", name, "capture.name.propercase", "Room Name uses Proper-case", PreferenceKind.Bool, Bool(defaults.NameProperCase),
            formerly: "Room names are in proper case"));
        l.Add(M("MapNameColor", name, "capture.name.color", "Room name colour", PreferenceKind.Text, "",
            "#RRGGBB or a cMUD colour name (bold yellow, high cyan, 14). Empty: any colour.") with { Suggestion = new PreferenceSuggestion("Use the last room's colour") } with { Placeholder = "any" });
        l.Add(M("MapNamePattern", name, "capture.name.pattern", "Room name pattern", PreferenceKind.Text, "",
            "A regular expression; group 1 is the name.") with { Validate = ValidRegex });

        // Room Description, Room Exits, MUD Prompt.
        l.Add(M("MapCaptureDesc", "Room Description", "capture.desc", "Room Description", PreferenceKind.Bool, Bool(defaults.CaptureDescription),
            "Capture the room description: every line between the name and the exits.", formerly: "Capture the room description"));
        l.Add(M("MapExitPattern", "Room Exits", "capture.exits.pattern", "Exit line keyword (a pattern)", PreferenceKind.Text, TextCaptureOptions.DefaultExitPattern,
            "A regular expression for the exit line, keyword included; group 1 is the exit list. The mapper finds rooms by their exit line.",
            formerly: "Exit line pattern") with { Validate = ValidRegex, AllowEmpty = false });
        l.Add(M("MapExitsFirst", "Room Exits", "capture.exits.first", "Exits come before the description", PreferenceKind.Bool, Bool(defaults.ExitsBeforeDescription)));
        l.Add(M("MapExitsMultiline", "Room Exits", "capture.exits.multiline", "Multiline Exits", PreferenceKind.Bool, Bool(defaults.MultiLineExits),
            "The exit list goes on over the lines after the exit line: a list wrapped onto the next line, or one exit per line " +
            "(North - The Church). The room then ends with its paragraph (a prompt or a blank line), not with the exit line."));
        l.Add(M("MapExitsInPrompt", "Room Exits", "capture.exits.prompt", "Exit in Prompt", PreferenceKind.Bool, Bool(defaults.ExitsInPrompt),
            "The exits are in the MUD prompt after the room (<100hp Exits: north, south>): a room text without an exit line takes them."));
        l.Add(M("MapExitsInName", "Room Exits", "capture.exits.name", "Exit in Room Name", PreferenceKind.Bool, Bool(defaults.ExitsInName),
            "The exits are in brackets at the end of the room name line (Market Street (n, e, s)); they are taken off the name."));
        const string prompt = "MUD Prompt";
        l.Add(M("MapAutoPrompt", prompt, "capture.prompt.auto", "Auto Prompt detect", PreferenceKind.Bool, Bool(defaults.AutoPromptDetect),
            "Lines such as text>, [text] or mostly numbers are taken for prompts.", formerly: "Detect the prompt automatically"));
        l.Add(M("MapPromptChar", prompt, "capture.prompt.char", "Prompt char", PreferenceKind.Char, "", "A line starting with it is a prompt.",
            formerly: "Prompt character") with { AllowEmpty = true });
        l.Add(M("MapPromptPattern", prompt, "capture.prompt.pattern", "Prompt trigger pattern", PreferenceKind.Text, "",
            "Always a regular expression (cMUD's PERL Regular Expression). A trigger's #TAG prompt works too.", formerly: "Prompt pattern") with { Validate = ValidRegex });
        l.Add(M("MapBlankLineEnds", prompt, "capture.prompt.blank", "A blank line ends the room", PreferenceKind.Bool, Bool(defaults.BlankLineEndsParagraph),
            "For the text capture, a blank line ends the room's paragraph, as a prompt does. (Allow blank line to trigger speedwalking " +
            "as prompt, above, is cMUD's option for the walks' prompt waits.)"));

        l.Add(M("MapFailures", MapPreferenceCatalog.FailedMovesPage, "failures", "Messages that cancel a move", PreferenceKind.MultilineText,
            string.Join("\n", MoveFailureDetector.DefaultPatterns),
            "One regular expression per line (plain text matches literally). A match cancels the last queued move, like a #NODIR trigger; a Slow walk pauses.")
            with { AllowEmpty = true });

        // Speedwalking.
        const string walking = "Speedwalking";
        l.Add(M("MapWalkMode", walking, "walk", "Speedwalking Mode", PreferenceKind.Choice, "",
            "Fast: every step is sent at once, the map jumps to the destination and the MUD's output is ignored (a locked door or lag desyncs it); " +
            "in Follow mode the directions you type move the map as they are sent, too, without room matching (GMCP included). " +
            "Safe: the steps are sent in bursts, and the map moves only as the MUD confirms each room; a blocked step stops it. " +
            "Slow: one step at a time, the next only when the MUD has confirmed the last.", category: walking, formerly: "Walk mode")
            with { Choices = [new("", "The map's default (MapSpeed)"), new("Fast", "Fast"), new("Safe", "Safe"), new("Slow", "Slow")] });
        l.Add(M("MapStepConfirm", walking, "walk.confirm", "Automatic step confirmation", PreferenceKind.Choice, nameof(StepConfirmation.Name),
            "What confirms each step of a Safe or Slow walk in Follow mode. Match first line of room Description: the room's description " +
            "(its name when the MUD sends no description); Match Room Name: its name (and number, with Use vNum to match rooms); Disable: only " +
            "#OK confirms a step (a trigger of your own, or a Slow walk's timeout). Fast walks ignore the MUD's output; Map mode always reads it.",
            category: walking)
            with { Choices = [new(nameof(StepConfirmation.Description), "Match first line of room Description"), new(nameof(StepConfirmation.Name), "Match Room Name"),
                new(nameof(StepConfirmation.None), "Disable automatic confirmation")] });
        l.Add(M("MapMazeStop", walking, "walk.maze", "Walks stop at a maze", PreferenceKind.Choice, "Inside",
            "A walk whose path goes through a maze (rooms marked Maze in Room Properties; paths avoid them when there is another " +
            "way) stops there for you to find the way through by hand, and goes on to its destination once you are out. In its " +
            "first room: the walk goes into the maze and stops before its first step out of a Maze room. Before entering it: the " +
            "walk stops in the room before (for a maze entered by a one-way exit). #WALK, #RUN and the map's walks.", category: walking)
            with { Choices = [new("Inside", "In its first room"), new("Before", "Before entering it")] });
        l.Add(M("MapUseVnum", walking, "vnummatch", "Use vNum to match rooms", PreferenceKind.Bool, "1",
            "The MUD's room numbers (GMCP, a vnum pattern) identify the room you are in; only numbers the MUD " +
            "gave are trusted outright. Off: the mapper follows the links you walk and the room names.", category: walking));
        l.Add(M("MapSafeBurst", walking, "walk.burst", "Maximum steps in Safe mode", PreferenceKind.Integer, "",
            "A Safe walk sends this many steps, then the next ones once the MUD has confirmed them. 0: every step at once. " +
            "Empty: the map's own setting (MaxSteps in the map's .ini).", category: walking, formerly: "Safe mode: steps sent before waiting")
            with { Min = 0, Max = 1000, Unit = "steps", AllowEmpty = true, Placeholder = "the map's setting" });
        l.Add(M("MapRecordVnums", walking, "vnumrecord", "Record the MUD's room numbers while walking in Follow mode", PreferenceKind.Bool, "0",
            "cMUD v3 fills in the MUD's numbers on an old map's rooms as you walk (Safe and Slow; Fast one step at a time), so the map " +
            "gets more reliable. Off (the default): in Follow mode the map is written only when you ask (#LOOK, an edit).", category: walking));
        // cMUD's Scripting › Slow walking tab (also on Map Preferences › Speedwalking).
        l.Add(M("WalkTimeout", "Slow walking", "walk.timeout", "Timeout value (1000 = 1 sec)", PreferenceKind.Integer, Int(defaults.SlowWalkTimeoutMs),
            "How long a Slow walk (#SLOW, the mapper's Slow mode) waits for each step to be confirmed.", "Scripting")
            with { IsCmud = true } with { Min = 100, Max = 600_000, Unit = "ms" } with { Step = 500 });
        l.Add(M("AbortWalk", "Slow walking", "walk.timeoutaborts", "Timeout aborts walk", PreferenceKind.Bool,
            Bool(defaults.TimeoutAbortsWalk), "Off: a step without an answer in time is confirmed and the walk goes on.", "Scripting") with { IsCmud = true });

        // Appearance › Colors.
        l.Add(M("MapCmudColors", "Colors", "cmudcolors", "Use cMUD's colours (a white map) instead of the app theme", PreferenceKind.Bool, Bool(defaults.UseCmudColors),
            "Maps whose .ini sets a background colour, and zones with their own colour, always use cMUD's colours.", category: "Appearance"));
    }
}
