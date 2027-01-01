using AzMud.App.ViewModels;
using AzMud.Core.Model;
using AzMud.Core.Scripting;

namespace AzMud.App.Services;

public sealed record FileFilter(string Name, params string[] Patterns);

/// <summary>A session chosen in the sessions list: the profile, and whether to open it without connecting.</summary>
public sealed record SessionChoice(Profile Profile, bool Offline = false);

/// <summary>Window / dialog operations the view models need, implemented by the view layer (<c>Views/WindowService</c>).</summary>
public interface IWindowService
{
    /// <summary>Shows the sessions (character) list; returns the profile to connect to, or null if cancelled.</summary>
    Task<Profile?> ShowSessionsAsync();

    /// <summary>
    /// Shows the sessions list; returns the session to open and how (connected, or offline: cMUD's "Open session
    /// offline"), or null if cancelled.
    /// </summary>
    async Task<SessionChoice?> ChooseSessionAsync() => await ShowSessionsAsync() is { } profile ? new SessionChoice(profile) : null;

    /// <summary>
    /// The session shows its package editor (its Package Editor tool, in front). The desktop has nothing to add: the
    /// editor's pane owns its dialogs (tests record the editors shown).
    /// </summary>
    void ShowSettingsEditor(SettingsEditorViewModel editor) { }

    Task ShowPreferencesAsync(PreferencesViewModel preferences);

    Task<string?> PickFileAsync(string title, IReadOnlyList<FileFilter> filters);

    /// <summary>Asks for a file to create; returns its path, or null if cancelled.</summary>
    Task<string?> PickSaveFileAsync(string title, string suggestedName, IReadOnlyList<FileFilter> filters);

    /// <summary>
    /// Shows a Room Properties window, not modal, over the map (the mapper keeps one per map and retargets it). The window
    /// closes on <see cref="RoomPropertiesViewModel.CloseRequested"/>, comes to the front on
    /// <see cref="RoomPropertiesViewModel.ActivateRequested"/> and calls <see cref="RoomPropertiesViewModel.WindowClosed"/>
    /// once closed.
    /// </summary>
    void ShowRoomProperties(RoomPropertiesViewModel room);

    Task ShowMessageAsync(string title, string message);

    /// <summary>The app icon picker over the window in front, with <paramref name="current"/> selected: the icon picked, or null.</summary>
    Task<string?> PickAppIconAsync(string current) => Task.FromResult<string?>(null);

    void OpenUri(Uri uri);

    void Quit();

    /// <summary>Shows the command reference window (#HELP, Help › Commands and Functions).</summary>
    void ShowHelp(HelpViewModel help) { }

    /// <summary>Shows a text report (the Compatibility Report after an import) that can be copied or saved.</summary>
    Task ShowReportAsync(ReportViewModel report) => Task.CompletedTask;

    /// <summary>File › Export Settings: what to export, the format, and where.</summary>
    Task ShowExportSettingsAsync(ExportSettingsViewModel export) => Task.CompletedTask;

    /// <summary>Tools › Check Scripts: the Syntax and Compatibility Report (a window that stays open beside the editor).</summary>
    void ShowScriptCheck(ScriptCheckViewModel report) { }

    /// <summary>
    /// A session's tool window (Level Up): shown when it is not open, closed when it is (the toolbar button toggles it).
    /// <paramref name="content"/> makes its content (an Avalonia control); <paramref name="closed"/> runs when the window
    /// closes, however it is closed. True when it is open now.
    /// </summary>
    bool ToggleToolWindow(object key, string title, Func<object> content, Action? closed = null) => false;

    /// <summary>
    /// A session's Fast Walk window: its paths or typed directions, with a Reverse switch (<paramref name="reverse"/> turns
    /// directions into the way back). It stays open, in front of azMUD's windows, and calls <paramref name="walk"/> with
    /// the directions each time. Open already: it gets the keyboard, or closes when it has it or with
    /// <paramref name="toggle"/>. True when it is open now.
    /// </summary>
    bool ShowFastWalk(object key, string title, Func<IReadOnlyList<WalkPath>> paths, Func<string, string> reverse, Action<string> walk,
        Action closed, bool toggle) => false;

    /// <summary>File › View Log…: a log in its colours, in a window of its own.</summary>
    void ShowLogViewer(LogViewerViewModel log) { }

    /// <summary>MCP simpleedit: text the MUD sent to edit, in a window of its own (Save sends it back, Cancel discards).</summary>
    void ShowMcpEditor(McpEditorViewModel editor) { }

    /// <summary>Options › MSP Sounds…: the sounds the MUD asked for, with Save and Cancel.</summary>
    Task ShowSoundListAsync(SoundListViewModel sounds) => Task.CompletedTask;

    /// <summary>Actions › Define Macro Key…: press a key, type its command, Save or Cancel (modal).</summary>
    Task ShowDefineMacroAsync(DefineMacroViewModel macro) => Task.CompletedTask;

    /// <summary>cMUD's colour picker: the colour name or <c>$RRGGBB</c> to insert, or null (cancelled).</summary>
    Task<string?> PickColorAsync(ColorPickerViewModel picker) => Task.FromResult<string?>(null);

    /// <summary>Ctrl+Shift+Enter on the command line: cMUD's command editor, Send or Cancel (modal).</summary>
    Task ShowCommandEditorAsync(CommandEditorViewModel editor) => Task.CompletedTask;

    /// <summary>A window's ▾ (or right-click) › Font…: its font and size with a preview, Save or Cancel (modal).</summary>
    Task ShowWindowFontAsync(WindowFontViewModel font) => Task.CompletedTask;

    /// <summary>A capture window's right-click › Window Options…: its options, Save or Cancel (modal).</summary>
    Task ShowWindowOptionsAsync(WindowOptionsViewModel options) => Task.CompletedTask;

    /// <summary>
    /// File › Print: prints an HTML page (the output's HTML export) through the platform: the system print dialog on
    /// macOS, the default browser (which prints it) elsewhere. <paramref name="pageBackground"/> fills the pages when the
    /// print is in colour. Returns what happened, for the status bar.
    /// </summary>
    Task<string> PrintHtmlAsync(string html, string title, AzMud.Core.Text.RgbColor? pageBackground) =>
        Task.FromResult("Printing is not available here.");
}

/// <summary>
/// The dialogs scripts open (<c>#PROMPT</c>/<c>%prompt</c>, <c>#PICK</c>/<c>%pick</c>, <c>#YESNO</c>/<c>%yesno</c>), shown by the
/// view layer (<c>Views/WindowService</c>). Scripts await them without blocking the UI thread. Null results mean cancelled.
/// </summary>
public interface IScriptDialogService
{
    Task<string?> PromptAsync(string caption, string? defaultValue, bool password);

    Task<IReadOnlyList<int>?> PickAsync(string? caption, IReadOnlyList<PickItem> items, bool multiple);

    Task<int?> YesNoAsync(string question, IReadOnlyList<DialogButton> buttons);
}

/// <summary>
/// Hook for the importers (AzMud.Import). Placeholder until that project is wired in: the lead supplies an
/// implementation that loads zMUD .mud / cMUD package files and zMUD/cMUD map databases.
/// </summary>
public interface IImportService
{
    bool CanImportSettings { get; }
    bool CanImportMaps { get; }

    /// <summary>Imports settings from <paramref name="path"/> into <paramref name="target"/>; returns a summary for the status bar.</summary>
    Task<string> ImportSettingsAsync(string path, Profile target);

    /// <summary>
    /// Imports settings; with <paramref name="zmudSource"/> a zMUD text export is converted to cMUD syntax (cMUD's zMUD
    /// import) and the result has its Compatibility Report.
    /// </summary>
    async Task<SettingsImportOutcome> ImportSettingsAsync(string path, Profile target, bool zmudSource) =>
        new(await ImportSettingsAsync(path, target), null);

    /// <summary>
    /// For a zScript text export: whether it looks like zMUD's (File › Import then offers the conversion by default);
    /// null for other formats, which have no zMUD-source option.
    /// </summary>
    AzMud.Import.Text.ZMudSourceDetection? DetectZMudSource(string path) => null;

    /// <summary>Imports a map database for <paramref name="target"/> (copied into the session folder); returns a summary.</summary>
    Task<string> ImportMapAsync(string path, Profile target);

    /// <summary>
    /// Imports a map for <paramref name="target"/>: copied into the session folder, or with <paramref name="inPlace"/>
    /// the original file is used. Returns a summary.
    /// </summary>
    Task<string> ImportMapAsync(string path, Profile target, bool inPlace) => ImportMapAsync(path, target);

    /// <summary>
    /// Copies a package into the shared package library and adds it to <paramref name="target"/>'s packages by name;
    /// returns a summary.
    /// </summary>
    Task<string> ImportLibraryPackageAsync(string path, Profile target) =>
        Task.FromResult($"Package import is not available in this build ({Path.GetFileName(path)}).");
}

/// <summary>What a settings import did: the summary for the status bar and, for a zMUD-source import, its Compatibility Report.</summary>
public sealed record SettingsImportOutcome(string Summary, AzMud.Import.CompatibilityReport? Report);

public sealed class UnavailableImportService : IImportService
{
    public bool CanImportSettings => false;
    public bool CanImportMaps => false;

    public Task<string> ImportSettingsAsync(string path, Profile target) =>
        Task.FromResult($"Settings import is not available in this build ({Path.GetFileName(path)}).");

    public Task<string> ImportMapAsync(string path, Profile target) =>
        Task.FromResult($"Map import is not available in this build ({Path.GetFileName(path)}).");
}
