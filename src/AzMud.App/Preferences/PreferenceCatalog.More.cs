using System.Globalization;
using AzMud.App.Services;
using AzMud.App.Spelling;
using AzMud.Client.Mxp;
using AzMud.Core.Model;
using static AzMud.App.Preferences.PreferenceValues;

namespace AzMud.App.Preferences;

/// <summary>
/// The preferences added with the sessions, logging, MXP, fonts, spelling and special-character work: restoring the
/// window and the open sessions, the command-line and status fonts, line spacing and wrap indent, <c>LogAfterTrig</c>,
/// cMUD's anti-spam, colour syntax, the MXP options and line tags, spelling and the special-character switches.
/// </summary>
public sealed partial class PreferenceCatalog
{
    /// <summary>The window position and size, as cMUD's <c>%pref</c> IDs (read back by scripts; not listed in the window).</summary>
    public static string[] WindowBoundsIds => ["WindowLeft", "WindowTop", "WindowWidth", "WindowHeight"];

    private static string PrefKey(string id) => "pref." + id;

    /// <summary>
    /// cMUD's window transparency (<c>%pref(Alpha)</c>): 0–255 as Delphi's AlphaBlendValue, 255 opaque. cMUD's help does
    /// not give the range; azMUD keeps at least <see cref="MinAlpha"/> so the window cannot vanish.
    /// </summary>
    public const string AlphaId = "Alpha";

    /// <summary>The lowest <c>Alpha</c> azMUD applies (a fifth opaque).</summary>
    public const int MinAlpha = 51;

    /// <summary>How long the splash screen shows at startup, in seconds (0: not at all). Hidden: no editor in the app.</summary>
    public const string SplashSecondsId = "SplashSeconds";

    public const int DefaultSplashSeconds = 0; // off: no donation splash at startup (set SplashSeconds to bring it back)

    /// <summary>The app icon azMUD shows while it runs (an id of <see cref="AppIcons.All"/>).</summary>
    public const string AppIconId = "AppIcon";

    /// <summary>What azMUD does with a newer release (<see cref="Updates.UpdateMode"/>): exit, notify, now or off.</summary>
    public const string AutoUpdateId = "AutoUpdate";

    /// <summary>The <see cref="AutoUpdateId"/> value for a mode.</summary>
    public static Updates.UpdateMode UpdateModeOf(string value) => value switch
    {
        "off" => Updates.UpdateMode.Off,
        "exit" => Updates.UpdateMode.OnExit,
        "notify" => Updates.UpdateMode.Notify,
        "now" => Updates.UpdateMode.Now,
        _ => Updates.UpdateMode.Ask,
    };

    /// <summary>The first-launch icon picker was answered (Use This Icon or Not Now): it is not shown again. Hidden.</summary>
    public const string AppIconChosenId = "AppIconChosen";

    private static void More(List<PreferenceDefinition> l)
    {
        // ---------------------------------------------------------- User Interface › Window options
        l.Add(new("RestoreWindow", "User Interface", "Window options", "Restore the window's position and size", PreferenceKind.Bool, "1")
        {
            AppStorage = AppSlot.Value("RestoreWindow"),
            Target = PreferenceTarget.App,
            Help = "The main window opens where and as large as it was when azMUD last closed (cMUD's WindowTop, WindowLeft, WindowWidth and WindowHeight).",
            Keywords = "window position size bounds",
        });
        l.Add(new("RestoreSessions", "User Interface", "Window options", "Reopen the sessions that were open when azMUD quit", PreferenceKind.Bool, "0")
        {
            AppStorage = AppSlot.Value("RestoreSessions"),
            Target = PreferenceTarget.App,
            Help = "Each tab opens again, in order: connected ones connect, the others open offline. The sessions list is then not shown.",
            Keywords = "tabs restore reopen startup",
        });
        l.Add(new("AutoSaveLayout", "User Interface", "Window options", "Save each session's window layout when it closes", PreferenceKind.Bool, "1")
        {
            AppStorage = AppSlot.Value("AutoSaveLayout"),
            Target = PreferenceTarget.App,
            Help = "cMUD's Layout › Auto-save Layout: off, a session opens with the layout last saved by Layout › Save Session Layout.",
            Keywords = "layout dock panels save",
        });
        l.Add(new("Toolbar", "User Interface", "Window options", "Show the main toolbar (Sessions, Settings, Aliases…)", PreferenceKind.Bool, "1")
        {
            IsCmud = true,
            AppStorage = AppSlot.Value("Toolbar"),
            Target = PreferenceTarget.App,
            Help = "cMUD's main toolbar under the menu bar (on macOS in the title bar); Layout › Main Toolbar turns it on and off.",
            Keywords = "toolbar buttons icons",
        });
        l.Add(new("LockLayout", "User Interface", "Window options", "Lock the window layout (panels cannot be moved)", PreferenceKind.Bool, "0")
        {
            AppStorage = AppSlot.Value("LockLayout"),
            Target = PreferenceTarget.App,
            Help = "cMUD's Layout › Lock Layout: the panels cannot be dragged, docked elsewhere or floated until it is unlocked.",
            Keywords = "layout dock panels lock",
        });
        // cMUD's system menu (every window's): Stay on Top and Transparency. azMUD's Window menu has both for the main window.
        l.Add(new("StayOnTop", "User Interface", "Window options", "Keep the main window above azMUD's other windows (Stay on Top)", PreferenceKind.Bool, "0")
        {
            AppStorage = AppSlot.Value("StayOnTop"),
            Target = PreferenceTarget.App,
            Help = "cMUD's Stay on Top (Window › Stay on Top): while azMUD is in front, the main window stays above azMUD's windows " +
                   "that it does not own (the reference, log viewers). Other applications' windows still cover it.",
            Keywords = "stay on top topmost pin float",
        });
        l.Add(new(AlphaId, "User Interface", "Window options", "Main window opacity (cMUD's Transparency; 255 is opaque)", PreferenceKind.Integer, "255")
        {
            IsCmud = true,
            Min = MinAlpha, Max = 255,
            AppStorage = AppSlot.Value(AlphaId),
            Target = PreferenceTarget.App,
            Help = "How opaque the main window is, from 255 (opaque) down to 51 (a fifth). Window › Transparency sets it too. " +
                   "A floating panel has its own (its header's ▾ › Transparency).",
            Keywords = "transparency transparent opacity alpha translucent",
        });
        foreach (var id in WindowBoundsIds)
            l.Add(new(id, "User Interface", "Window options", id, PreferenceKind.Integer, "-1")
            {
                IsCmud = true,
                Hidden = true,
                AppStorage = AppSlot.Value(id),
                Target = PreferenceTarget.App,
                Help = "Where the main window was last (pixels); -1: not saved yet.",
            });

        l.Add(new("WindowMaximized", "User Interface", "Window options", "WindowMaximized", PreferenceKind.Bool, "0")
        {
            Hidden = true,
            AppStorage = AppSlot.Value("WindowMaximized"),
            Target = PreferenceTarget.App,
            Help = "The main window was maximised (zoomed) when azMUD last closed.",
        });
        // Hidden on purpose: set it in azMUD.json or with %pref/#PREF; there is no editor for it in the app.
        l.Add(new(SplashSecondsId, "User Interface", "Window options", "Splash screen (seconds; 0: none)", PreferenceKind.Integer, DefaultSplashSeconds.ToString(CultureInfo.InvariantCulture))
        {
            Hidden = true,
            Min = 0, Max = 120,
            AppStorage = AppSlot.Value(SplashSecondsId),
            Target = PreferenceTarget.App,
            Timing = PreferenceTiming.NextUse,
            Help = "How long the splash screen shows when azMUD starts, in seconds; a click closes it sooner. 0 turns it off.",
            Keywords = "splash startup donate",
        });
        // ---------------------------------------------------------- User Interface › Updates
        l.Add(new(AutoUpdateId, "User Interface", "Updates", "Updates", PreferenceKind.Choice, "ask")
        {
            Choices =
            [
                new("ask", "Tell me when there is a new version, with what's new, and update when I say"),
                new("exit", "Download in the background and install when azMUD quits"),
                new("notify", "Download in the background and tell me when it is ready"),
                new("now", "Download in the background and restart to install it straight away"),
                new("off", "Don't check for updates"),
            ],
            AppStorage = AppSlot.Value(AutoUpdateId),
            Target = PreferenceTarget.App,
            Help = "azMUD looks for a newer release on GitHub shortly after it starts and every 12 hours while it runs. By " +
                   "default it then shows what's new and updates when you say (Update Now restarts azMUD to install it); " +
                   "the other choices download it while you play. Nothing runs when azMUD is closed. Help › Check for " +
                   "Updates… checks now and shows what's new, even when this is off.",
            Keywords = "update upgrade auto download release version new",
        });

        // Hidden: set when the first-launch icon picker is answered, so it asks only once.
        l.Add(new(AppIconChosenId, "User Interface", "Window options", "App icon chosen", PreferenceKind.Bool, "0")
        {
            Hidden = true,
            AppStorage = AppSlot.Value(AppIconChosenId),
            Target = PreferenceTarget.App,
            Help = "The icon picker shown at the first launch was answered; it is not shown again.",
        });

        // ---------------------------------------------------------- Styles (fonts) and Session › Word wrap
        l.Add(new("InputFontName", "Styles", "General", "Command line text: font", PreferenceKind.Font, "")
        {
            IsCmud = true,
            AllowEmpty = true, Placeholder = "the output font",
            AppStorage = AppSlot.Value("InputFontName"),
            Target = PreferenceTarget.Output,
            Help = "cMUD's Command Input font. Empty: the output font.",
        });
        l.Add(new("InputFontSize", "Styles", "General", "Command line text: font size", PreferenceKind.Integer, "0")
        {
            IsCmud = true,
            Min = 0, Max = 48, Unit = "pt",
            AppStorage = AppSlot.Value("InputFontSize"),
            Target = PreferenceTarget.Output,
            Help = "0: the output font's size.",
        });
        l.Add(new("StatusFontName", "Styles", "General", "Status window: font", PreferenceKind.Font, "")
        {
            IsCmud = true,
            AllowEmpty = true, Placeholder = "the output font",
            AppStorage = AppSlot.Value("StatusFontName"),
            Target = PreferenceTarget.StatusBar,
            Help = "The #STWIN status window. Empty: the output font.",
        });
        l.Add(new("StatusFontSize", "Styles", "General", "Status window: font size", PreferenceKind.Integer, "0")
        {
            IsCmud = true,
            Min = 0, Max = 48, Unit = "pt",
            AppStorage = AppSlot.Value("StatusFontSize"),
            Target = PreferenceTarget.StatusBar,
            Help = "0: the output font's size.",
        });
        l.Add(new("EditorFontName", "Styles", "General", "Text editor: font", PreferenceKind.Font, "")
        {
            IsCmud = true,
            AllowEmpty = true, Placeholder = "the monospace font",
            AppStorage = AppSlot.Value("EditorFontName"),
            Target = PreferenceTarget.App,
            Help = "cMUD's Text Editor style: the package editor's script boxes, its XML view and the other script editors. " +
                   "Empty: the monospace font.",
            Keywords = "editor script font package",
        });
        l.Add(new("EditorFontSize", "Styles", "General", "Text editor: font size", PreferenceKind.Integer, "0")
        {
            IsCmud = true,
            Min = 0, Max = 48, Unit = "pt",
            AppStorage = AppSlot.Value("EditorFontSize"),
            Target = PreferenceTarget.App,
            Help = "0: the editors' own size (14).",
        });
        l.Add(new("VerticalAdjust", "Styles", "Session", "Default session text: vertical space adjust", PreferenceKind.Integer, "0")
        {
            IsCmud = true,
            Min = -8, Max = 24, Unit = "px",
            Scope = PreferenceScope.ProfileWithAppDefault,
            AppStorage = AppSlot.Value("VerticalAdjust"),
            ProfileStorage = ProfileSlot.Option(PrefKey("VerticalAdjust")),
            Target = PreferenceTarget.Output,
            Help = "cMUD's Vertical Space adjust: more (or, below 0, less) space between the lines of the output and the named windows.",
            Keywords = "line spacing height leading",
        });
        l.Add(new("WrapIndent", "Session", "Word wrap", "Wrap Indent", PreferenceKind.Integer, "3")
        {
            IsCmud = true,
            Min = 0, Max = 40, Unit = "columns",
            Scope = PreferenceScope.ProfileWithAppDefault,
            AppStorage = AppSlot.Value("WrapIndent"),
            ProfileStorage = ProfileSlot.Option(PrefKey("WrapIndent")),
            Target = PreferenceTarget.Output,
            Help = "When a line is word-wrapped, the wrapped part starts this many columns in (cMUD's default is 3).",
            Keywords = "hanging indent wrap",
        });

        // ---------------------------------------------------------- ANSI Colors › Color Syntax
        l.Add(new("ColorSyntax", "ANSI Colors", "Color Syntax", "Syntax Enabled", PreferenceKind.Bool, "0")
        {
            IsCmud = true,
            Scope = PreferenceScope.Profile,
            ProfileStorage = new(p => p.ColorCodes.Enabled ? "1" : null, (p, v) => p.ColorCodes.Enabled = v == "1"),
            Target = PreferenceTarget.CommandLine | PreferenceTarget.Colors,
            Help = "Text copied from the output keeps its colours when it is pasted into the command line, as the MUD's colour codes " +
                   "(Aardwolf's @R…). The MUD's codes also show as colours in the output. Imported with the package (cMUD's Syntax Enabled).",
            Keywords = "colour code paste %colorsyntax",
        });
        PreferenceDefinition SyntaxText(string id, string label, string help, string placeholder) =>
            new(id, "ANSI Colors", "Color Syntax", label, PreferenceKind.Text, "")
            {
                IsCmud = true,
                AllowEmpty = true, Placeholder = placeholder,
                Scope = PreferenceScope.Profile,
                ProfileStorage = ProfileSlot.Option(PrefKey(id)),
                Target = PreferenceTarget.CommandLine,
                Help = help,
                Keywords = "colour syntax command",
            };
        l.Add(SyntaxText("colsyxFore", "Syntax for foreground color", "F is the colour's code: {F makes {R for red.", "the code prefix and F"));
        l.Add(SyntaxText("colsyxBack", "Syntax for background color", "B is the colour's code. Empty: backgrounds are not converted.", "none"));
        l.Add(SyntaxText("colsyxBoth", "Syntax for setting both colors", "F and B in one command (kept for cMUD; azMUD sends the two commands).", "none"));
        l.Add(SyntaxText("colsyxReset", "Syntax for resetting colors", "Sent where the text goes back to the default colour. Empty: nothing.", "none"));
        for (var dos = 0; dos < 16; dos++)
            l.Add(SyntaxText($"colstxFore{dos}", $"Foreground color code: {DosColorNames[dos]}", "The MUD's code for this text colour.", "the package's code"));
        for (var dos = 0; dos < 8; dos++)
            l.Add(SyntaxText($"colstxBack{dos}", $"Background color code: {DosColorNames[dos]}", "The MUD's code for this background.", "none"));
        l.Add(SyntaxText("colsyx256", "Syntax for a 256-colour foreground",
            "azMUD's own: a colour outside the 16 (xterm's 256) as its number, N in three digits. Empty: the code prefix, x and N (Aardwolf's @x196).",
            "the code prefix, x and N") with { IsCmud = false });

        // ---------------------------------------------------------- User Interface › Spelling
        l.Add(new("SpellCheck", "User Interface", "Spelling", "Enable spell checking", PreferenceKind.Bool, "1")
        {
            IsCmud = true,
            AppStorage = AppSlot.Value("SpellCheck"),
            Target = PreferenceTarget.CommandLine,
            Help = "Misspelled words on the command line are underlined; right-click one for suggestions. #commands, %functions, " +
                   "@variables, $locals and speedwalks are skipped.",
            Keywords = "spell spelling dictionary",
        });
        l.Add(new("AutoCorrect", "User Interface", "Spelling", "Auto Correct", PreferenceKind.Bool, "0")
        {
            IsCmud = true,
            AppStorage = AppSlot.Value("AutoCorrect"),
            Target = PreferenceTarget.CommandLine,
            Help = "Words in the auto-correct list (below) are replaced on the command line as you type the space or punctuation " +
                   "after them, and the last word when you press Enter. A misspelled word's right-click menu adds to the list.",
            Keywords = "autocorrect auto-correct correct typo replace",
        });
        l.Add(new("IgnoreFirst", "User Interface", "Spelling", "Ignore first word", PreferenceKind.Bool, "0")
        {
            IsCmud = true,
            AppStorage = AppSlot.Value("IgnoreFirst"),
            Target = PreferenceTarget.CommandLine,
            Help = "The first word is usually a MUD command (tell, say…), not a word to check.",
        });
        l.Add(new("SpellVars", "User Interface", "Spelling", "Spellcheck Variables", PreferenceKind.Bool, "0")
        {
            IsCmud = true,
            AppStorage = AppSlot.Value("SpellVars"),
            Target = PreferenceTarget.CommandLine,
            Help = "An @variable the session does not have is underlined.",
        });
        l.Add(new("SpellAliases", "User Interface", "Spelling", "Spellcheck Aliases", PreferenceKind.Bool, "0")
        {
            IsCmud = true,
            AppStorage = AppSlot.Value("SpellAliases"),
            Target = PreferenceTarget.CommandLine,
            Help = "The first word is underlined when it is neither an alias nor a correctly spelled word.",
        });
        l.Add(new("SpellCommands", "User Interface", "Spelling", "Spellcheck Commands", PreferenceKind.Bool, "0")
        {
            IsCmud = true,
            AppStorage = AppSlot.Value("SpellCommands"),
            Target = PreferenceTarget.CommandLine,
            Help = "A #command azMUD does not know is underlined.",
        });
        l.Add(new("SpellFunctions", "User Interface", "Spelling", "Spellcheck Functions", PreferenceKind.Bool, "0")
        {
            IsCmud = true,
            AppStorage = AppSlot.Value("SpellFunctions"),
            Target = PreferenceTarget.CommandLine,
            Help = "A %function azMUD does not know is underlined.",
        });
        l.Add(new("SpellCheckEditor", "User Interface", "Spelling", "Check spelling in the script editor", PreferenceKind.Bool, "0")
        {
            IsCmud = true,
            AppStorage = AppSlot.Value("SpellCheckEditor"),
            Target = PreferenceTarget.App,
            Help = "Misspelled words in quoted text and comments are underlined (the commands and names in scripts are not words to check).",
            Keywords = "spell spelling dictionary",
        });

        l.Add(new(AutoCorrectListId, "User Interface", "Spelling", "Auto-correct list", PreferenceKind.MultilineText, AutoCorrectList.DefaultText.ReplaceLineEndings("\n"))
        {
            AllowEmpty = true,
            Placeholder = "teh=the\ndont=don't",
            AppStorage = AppSlot.Value(AutoCorrectListId),
            Target = PreferenceTarget.CommandLine,
            Validate = v => v.Split('\n').FirstOrDefault(l => l.Trim().Length > 0 && !l.TrimStart().StartsWith("//", StringComparison.Ordinal)
                                                              && AutoCorrectList.Parse(l).Count == 0) is { } bad
                ? $"“{bad.Trim()}” is not typo=correction."
                : null,
            Help = "Used by Auto Correct: one typo=correction per line (the typo is one word; Teh and TEH are corrected as Teh → The, " +
                   "TEH → THE). azMUD starts with common typing slips; Reset puts them back.",
            Keywords = "autocorrect auto-correct list typo",
        });

        // ---------------------------------------------------------- Session › Anti spam
        l.Add(new("SpamLimit", "Session", "Anti spam", "Count (maximum number of times same command is sent)", PreferenceKind.Integer, "0")
        {
            IsCmud = true,
            Min = 0, Max = 1000,
            Scope = PreferenceScope.ProfileWithAppDefault,
            AppStorage = AppSlot.Value("SpamLimit"),
            ProfileStorage = ProfileSlot.Option(PrefKey("SpamLimit")),
            Target = PreferenceTarget.Protocols,
            Help = "cMUD's anti-spam: after this many identical commands in a row, the command below is sent in between so the MUD " +
                   "does not think you are spamming. 0: off.",
            Keywords = "spam repeat",
        });
        l.Add(new("SpamLen", "Session", "Anti spam", "Max command length (commands shorter than this are ignored)", PreferenceKind.Integer, "0")
        {
            IsCmud = true,
            Min = 0, Max = 1000, Unit = "characters",
            Scope = PreferenceScope.ProfileWithAppDefault,
            AppStorage = AppSlot.Value("SpamLen"),
            ProfileStorage = ProfileSlot.Option(PrefKey("SpamLen")),
            Target = PreferenceTarget.Protocols,
            Help = "Short commands (directions) are never counted.",
        });
        l.Add(new("SpamCommand", "Session", "Anti spam", "Command to send in between repeating text", PreferenceKind.Text, "")
        {
            IsCmud = true,
            AllowEmpty = true, Placeholder = "look",
            Scope = PreferenceScope.ProfileWithAppDefault,
            AppStorage = AppSlot.Value("SpamCommand"),
            ProfileStorage = ProfileSlot.Option(PrefKey("SpamCommand")),
            Target = PreferenceTarget.Protocols,
            Help = "A command that does nothing harmful on the MUD, such as look. Empty: the anti-spam is off.",
        });

        // ---------------------------------------------------------- Session › Logging
        l.Add(new("LogAfterTrig", "Session", "Logging", "Log after triggers are executed", PreferenceKind.Bool, "1")
        {
            IsCmud = true,
            Scope = PreferenceScope.ProfileWithAppDefault,
            AppStorage = AppSlot.Value("LogAfterTrig"),
            ProfileStorage = ProfileSlot.Option(PrefKey("LogAfterTrig")),
            Target = PreferenceTarget.Logging,
            Help = "On: the log has what #SUB, #PSUB and the other triggers made of a line (and no gagged lines). Off: the lines as the " +
                   "MUD sent them, before any trigger ran (#GAGLOG still keeps a line out).",
            Keywords = "log before after triggers sub",
        });

        // ---------------------------------------------------------- Scripting › Special Characters (each character's Enabled box)
        (string Id, string Label)[] switches =
        [
            ("ComCharEn", "Command Char enabled"), ("SepCharEn", "Separator Char enabled"), ("VarCharEn", "Variable Char enabled"),
            ("ParamCharEn", "Parameter Char enabled"), ("FocusCharEn", "Focus Char enabled"), ("ClassCharEn", "Class Char (/) enabled"),
            ("MoveCharEn", "Movement Char enabled"), ("HistCharEn", "History Char enabled"), ("QuoteCharEn", "Quote Char enabled"),
            ("MapDirCharEn", "MapDir Char enabled"), ("DBCharEn", "Database Char (&) enabled"),
            // azMUD's: cMUD's page has an Enabled box beside the Line Quote Char, but no %pref ID for it.
            ("LineQuoteCharEn", "Line Quote Char enabled"),
        ];
        foreach (var (id, label) in switches)
            l.Add(new(id, "Scripting", "Special Characters", label, PreferenceKind.Bool, "1")
            {
                IsCmud = id != "LineQuoteCharEn",
                Scope = PreferenceScope.Profile,
                ProfileStorage = new(p => p.Options.TryGetValue(PrefKey(id), out var v) ? v : null,
                    (p, v) =>
                    {
                        if (v is null or "1") p.Options.Remove(PrefKey(id));
                        else p.Options[PrefKey(id)] = v;
                    }),
                Target = PreferenceTarget.Scripting,
                Help = id switch
                {
                    "ClassCharEn" => "Off: typed on the command line, @class/name is the variable class followed by the text /name (stored scripts are not affected).",
                    "DBCharEn" => "Off: typed on the command line, &field is plain text rather than a database field (stored scripts are not affected).",
                    "LineQuoteCharEn" => "Off: a line typed with the Line Quote Char first is parsed like any other (stored scripts are not affected).",
                    _ => "Off: typed on the command line, the character is plain text (stored scripts are not affected).",
                },
                Keywords = "disable special character",
            });

        // ---------------------------------------------------------- MXP › MXP/HTML Options
        PreferenceDefinition Mxp(string id, bool cmud, string label, bool def, string help, PreferenceTarget target = PreferenceTarget.Protocols) =>
            new(id, "MXP", "MXP/HTML Options", label, PreferenceKind.Bool, Bool(def))
            {
                IsCmud = cmud,
                Scope = PreferenceScope.ProfileWithAppDefault,
                AppStorage = AppSlot.Value(id),
                ProfileStorage = ProfileSlot.Option(PrefKey(id)),
                Target = target,
                Timing = PreferenceTiming.NewText,
                Help = help,
            };
        l.Add(Mxp("MXPUnderline", true, "Underline MXP links", true, "<SEND> and <A> links are underlined; off, only their colour shows them.",
            PreferenceTarget.Protocols | PreferenceTarget.Output));
        l.Add(Mxp("ExpandMXP", true, "Expand MXP tags typed on the command line", false,
            "A typed line that starts with an MXP tag is shown as #MXP would show it instead of being sent. Normally #MXP is used for that."));
        l.Add(Mxp("ReportRelocate", true, "Report <RELOCATE> usage", true,
            "The MUD can move you to another server. On, azMUD asks first; off, it reconnects there at once."));
        l.Add(Mxp("MXPCommandMenu", true, "Allow commands in MXP menus", true,
            "azMUD commands in <SEND> links and their menus. Off: a link's text goes to the MUD as it is, even when it starts with # or contains ;."));
        l.Add(Mxp("DownloadImage", true, "Allow Image downloads", true, "Images the MUD names by URL (<IMAGE>) are downloaded; off, only files on disk are shown."));
        l.Add(Mxp("MXPDebug", true, "Debug MXP", false, "Every tag is also shown where it was received, in grey italics."));
        l.Add(new("MXPTags", "MXP", "MXP Tags", "Line tags 20–99", PreferenceKind.MultilineText, "")
        {
            AllowEmpty = true,
            Placeholder = "20 gag\n21 fore=red back=navy\n22 window=Chat\n23 off",
            Scope = PreferenceScope.ProfileWithAppDefault,
            AppStorage = AppSlot.Value("MXPTags"),
            ProfileStorage = ProfileSlot.Option(PrefKey("MXPTags")),
            Target = PreferenceTarget.Protocols,
            Timing = PreferenceTiming.NewText,
            Validate = v => MxpLineTagRows(v).Error,
            Help = "cMUD's MXP Tags page: one line per tag the MUD puts on lines (ESC[20z…): gag, fore=colour, back=colour, window=name " +
                   "(as #CAPTURE), or off (the line is shown normally).",
            Keywords = "mxp tag line gag capture window",
        });
        l.Add(new("MXPDisabledElements", "MXP", "MXP Elements", "MXP elements switched off", PreferenceKind.MultilineText, "")
        {
            AllowEmpty = true,
            Placeholder = "one element name per line",
            Scope = PreferenceScope.ProfileWithAppDefault,
            AppStorage = AppSlot.Value("MXPDisabledElements"),
            ProfileStorage = ProfileSlot.Option(PrefKey("MXPDisabledElements")),
            Target = PreferenceTarget.Protocols,
            Timing = PreferenceTiming.NewText,
            Help = "cMUD's MXP Elements page: the tags of these elements are ignored and their text shown plainly. The script debugger's " +
                   "MXP tab lists every element with a switch.",
            Keywords = "mxp element disable",
        });
    }

    /// <summary>The rows of an <c>MXPTags</c> value, or the first row's error.</summary>
    internal static (IReadOnlyList<MxpLineTagOptions> Rows, string? Error) MxpLineTagRows(string value)
    {
        var rows = new List<MxpLineTagOptions>();
        foreach (var line in value.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var row = MxpLineTagOptions.Parse(line, out var error);
            if (error is not null) return ([], error);
            if (row is not null) rows.Add(row);
        }
        return (rows, null);
    }
}
