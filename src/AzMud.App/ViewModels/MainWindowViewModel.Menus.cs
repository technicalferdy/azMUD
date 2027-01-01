using AzMud.App.Preferences;
using AzMud.App.Services;
using AzMud.Core.Model;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AzMud.App.ViewModels;

/// <summary>
/// The commands of cMUD's session-window menus (File, Edit, View, Options, Actions, Tools, Layout, Window, Help) that
/// the older menu did not have. Each acts on the active tab.
/// </summary>
public sealed partial class MainWindowViewModel
{
    // ------------------------------------------------------------------ File

    /// <summary>File › Close All: closes every session tab (unsaved package-editor edits are asked about first).</summary>
    [RelayCommand]
    private async Task CloseAll()
    {
        foreach (var tab in Sessions.Where(s => s.HasSession).ToList())
        {
            if (!Sessions.Contains(tab)) continue;
            if (tab.HasUnsavedEdits && !await tab.ResolveUnsavedEditsAsync()) return; // Cancel stops closing the rest
            await CloseSessionCommand.ExecuteAsync(tab);
        }
    }

    /// <summary>File › Import from Putty: PuTTY's saved telnet and raw sessions become azMUD sessions.</summary>
    [RelayCommand]
    private async Task ImportPutty()
    {
        IReadOnlyList<PuttySession> found;
        try { found = PuttySessions.ReadInstalled(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            await Windows.ShowMessageAsync("Import from PuTTY", $"Could not read PuTTY's sessions: {ex.Message}");
            return;
        }
        await Windows.ShowMessageAsync("Import from PuTTY", ImportPuttySessions(found));
    }

    /// <summary>Imports <paramref name="found"/> (see <see cref="PuttySessions.Import"/>); returns what happened, for the user.</summary>
    public string ImportPuttySessions(IReadOnlyList<PuttySession> found)
    {
        if (found.Count == 0)
            return OperatingSystem.IsWindows()
                ? "PuTTY has no saved sessions."
                : $"PuTTY has no saved sessions ({PuttySessions.SessionsDirectory} is empty or missing).";
        var added = PuttySessions.Import(found, Library);
        var other = found.Count(s => !s.IsMudProtocol);
        var existing = found.Count(s => s.IsMudProtocol) - added.Count;
        var text = added.Count switch
        {
            0 => "No new sessions were imported.",
            1 => $"Imported 1 session: {added[0].Name}.",
            _ => $"Imported {added.Count} sessions: {string.Join(", ", added.Select(p => p.Name))}.",
        };
        if (existing > 0) text += $" {existing} already existed.";
        if (other > 0) text += $" {other} use SSH or another protocol a MUD client cannot use and were left out.";
        StatusText = text;
        return text;
    }

    /// <summary>The toolbar's Sessions ▾: opens a saved session (a new tab, connected).</summary>
    [RelayCommand]
    private void OpenProfile(Profile? profile)
    {
        if (profile is not null) ConnectTo(profile);
    }

    /// <summary>File › New Log…: asks for a file and logs to it from its start (an existing file is replaced).</summary>
    [RelayCommand]
    private async Task NewLog()
    {
        if (!_active.HasSession) return;
        var path = await Windows.PickSaveFileAsync("New log", _active.SuggestedLogName(),
            [new FileFilter("Text log", "*.txt"), new FileFilter("HTML log", "*.html"), new FileFilter("ANSI log", "*.ans")]);
        if (path is not null) _active.StartLog(path, append: false);
    }

    /// <summary>File › Append Log…: asks for an existing log and adds to its end.</summary>
    [RelayCommand]
    private async Task AppendLog()
    {
        if (!_active.HasSession) return;
        var path = await Windows.PickFileAsync("Append to log", [new FileFilter("Logs", "*.txt", "*.log", "*.html", "*.htm", "*.ans"), new FileFilter("All files", "*")]);
        if (path is not null) _active.StartLog(path, append: true);
    }

    /// <summary>File › Log: logging on (to the session's log folder, under the default name) or off.</summary>
    [RelayCommand]
    private void ToggleDefaultLog()
    {
        if (_active.IsLogging) _active.StopLog();
        else if (_active.HasSession) _active.StartLog(null, append: true);
    }

    /// <summary>File › Close Log.</summary>
    [RelayCommand]
    private void CloseLog() => _active.StopLog();

    /// <summary>Raised when the macros of a tab may have changed (the menus give their shortcuts to macros: MacroOverride).</summary>
    public event EventHandler? MacrosChanged;

    private void MacrosChangedForPreferences() => MacrosChanged?.Invoke(this, EventArgs.Empty);

    internal void OnMacrosChanged(SessionViewModel tab)
    {
        if (ReferenceEquals(tab, _active)) MacrosChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Raised when the #MENU items or menu classes of the active tab may have changed (the menu bar's Scripts menu is
    /// rebuilt; it is also rebuilt when the active tab changes).
    /// </summary>
    public event EventHandler? ScriptMenusChanged;

    internal void OnScriptMenusChanged(SessionViewModel tab)
    {
        if (ReferenceEquals(tab, _active)) ScriptMenusChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The menu bar's Scripts menu for the active tab: its #MENU items and menu classes (empty: no Scripts menu).</summary>
    public IReadOnlyList<AzMud.App.Controls.OutputMenuEntry> ScriptMenu() => _active.ScriptMenuBarEntries();

    /// <summary>
    /// cMUD's "Macros override menu shortcuts" (<c>MacroOverride</c>): a menu shortcut the active session has a macro on is
    /// taken off the menu item, so the key reaches the macro (on macOS the menu would otherwise take ⌘ keys first).
    /// </summary>
    public bool MacroTakesShortcut(Avalonia.Input.KeyGesture gesture) =>
        Prefs.GetBool("MacroOverride", null)
        && AzMud.App.Input.KeyNames.From(gesture.Key, gesture.KeyModifiers) is { } name
        && _active.MacroHandler.HasMacro(name);

    // ------------------------------------------------------------------ Edit

    /// <summary>Edit › Spell Check: the command line's misspelt words, one by one.</summary>
    [RelayCommand]
    private Task SpellCheck() => _active.SpellCheckCommandLine();

    // ------------------------------------------------------------------ View

    /// <summary>View › Classes, Aliases...: the package editor on one kind of setting ("All" or null: every kind).</summary>
    [RelayCommand]
    private async Task ShowSettingsOf(string? kind)
    {
        SettingKind? only = Enum.TryParse<SettingKind>(kind, ignoreCase: true, out var k) ? k : null;
        if (!_active.ShowSettingsOf(only)) await ShowSessionsAsync();
    }

    // ------------------------------------------------------------------ Options

    /// <summary>
    /// Options › General, Colours, Fonts, Sounds...: the Preferences window at a category or tab ("Category" or
    /// "Category/Page"), with the active session's own values, as cMUD's "Preferences for Module: name" edits the
    /// current module (All sessions when no session is open).
    /// </summary>
    [RelayCommand]
    private Task ShowPreferencesPage(string? page) => ShowPreferencesAsync(page, sessionScope: true);

    /// <summary>Options › Session Properties: the Preferences window with the active session's own values, at Network › Connection.</summary>
    [RelayCommand]
    private Task ShowSessionProperties() => ShowPreferencesAsync("Network/Connection", sessionScope: true);

    /// <summary>Options › Theme: Dark, Light, System or a named theme (azMUD's themes stand in for cMUD's Windows ones).</summary>
    [RelayCommand]
    private void SetTheme(string? theme)
    {
        if (theme is "Dark" or "Light" or "System" || AzMud.App.Themes.NamedThemes.Find(theme) is not null) Prefs.Set("ThemeName", null, theme!);
    }

    /// <summary>The theme chosen (Options › Theme's check mark).</summary>
    public string ThemeName => Prefs.Get("ThemeName", null);

    /// <summary>Options › Enable Triggers (#IGNORE): the active session's triggers run.</summary>
    public bool TriggersEnabled => _active.TriggersEnabled;

    [RelayCommand]
    private void ToggleTriggers()
    {
        _active.TriggersEnabled = !_active.TriggersEnabled;
        OnPropertyChanged(nameof(TriggersEnabled));
    }

    // ------------------------------------------------------------------ Actions

    [RelayCommand]
    private Task RecordAlias() => _active.RecordAlias();

    [RelayCommand]
    private Task SpeedwalkToPath() => _active.SpeedwalkToPath();

    /// <summary>The toolbar's Fast Walk: opens the active session's window, or closes it when open.</summary>
    [RelayCommand]
    private void ToggleFastWalk() => _active.ToggleFastWalk();

    /// <summary>Actions › Simple Trigger Wizard: a new trigger in the package editor, on the Pattern Wizard.</summary>
    [RelayCommand]
    private Task NewTriggerWizard() => NewSettingAsync(SettingKind.Trigger, EditorTab.Pattern,
        "New trigger: type or paste a line from the MUD in the Pattern Wizard, mark the parts that change, then Save.");

    /// <summary>Actions › Make Button.</summary>
    [RelayCommand]
    private Task MakeButton() => NewSettingAsync(SettingKind.Button);

    /// <summary>Actions › Define Status Bar.</summary>
    [RelayCommand]
    private Task DefineStatusBar() => NewSettingAsync(SettingKind.StatusBar);

    private async Task NewSettingAsync(SettingKind kind, EditorTab? tab = null, string? status = null)
    {
        if (!_active.NewSetting(kind, tab, status)) await ShowSessionsAsync();
    }

    [RelayCommand]
    private Task AddTabWord() => _active.AddTabWord();

    /// <summary>Actions › Pick Colour… (cMUD's Ctrl-I): a colour's name or code into the command line.</summary>
    [RelayCommand]
    private Task PickColor() => _active.PickColor();

    /// <summary>Actions › Tick Timer: the tick timer's preferences (its interval, warning and command) for the session.</summary>
    [RelayCommand]
    private Task ShowTickTimer() => ShowPreferencesAsync("Scripting/Tick timer", sessionScope: true);

    [RelayCommand]
    private Task SyncTimer() => _active.SyncTickTimer();

    /// <summary>Actions › Level Up…: the active session's Level Up window (opens it, or closes it when open).</summary>
    [RelayCommand]
    private void ToggleLevelUp() => _active.ToggleLevelUpCommand.Execute(null);

    /// <summary>Tools › Map › Update Mapped Areas: downloads DSL's world map again.</summary>
    [RelayCommand]
    private Task UpdateMappedAreas() => _active.UpdateMappedAreasCommand.ExecuteAsync(null);

    [RelayCommand]
    private Task SendFileToServer() => _active.SendFileToServer();

    [RelayCommand]
    private Task ExecuteScript() => _active.ExecuteScriptFile();

    // ------------------------------------------------------------------ Tools

    /// <summary>Tools › Room Properties: the selected (or current) room of the active session's map.</summary>
    [RelayCommand]
    private async Task RoomProperties()
    {
        if (!_active.Mapper.HasMap)
        {
            StatusText = "Open a map to see its rooms' properties.";
            return;
        }
        if (!await _active.Mapper.EditSelectedOrCurrentRoomAsync())
            StatusText = "Select a room on the map (or walk into one) to see its properties.";
    }

    [RelayCommand]
    private Task CommandHistory() => _active.ShowCommandHistory();

    [RelayCommand]
    private void ShowStatusWindow() => _active.ShowStatusWindow();

    [RelayCommand]
    private void ShowRoomPane() => _active.ShowRoomPane();

    /// <summary>Tools › Claude Assistant: the active tab's Claude pane, the keyboard in its message box.</summary>
    [RelayCommand]
    private void ShowClaudeAssistant() => _active.AskClaude();

    [RelayCommand]
    private Task Statistics() => _active.ShowStatistics();

    // ------------------------------------------------------------------ Layout

    /// <summary>Layout › Auto-save Layout: each session's layout is saved when it closes.</summary>
    public bool AutoSaveLayout => Prefs.GetBool("AutoSaveLayout", null);

    [RelayCommand]
    private void ToggleAutoSaveLayout() => Prefs.Set("AutoSaveLayout", null, PreferenceValues.Bool(!AutoSaveLayout));

    /// <summary>Layout › Main Toolbar: cMUD's toolbar (Sessions, Settings, Library, Aliases...) is shown.</summary>
    public bool ShowToolbar => Prefs.GetBool("Toolbar", null);

    [RelayCommand]
    private void ToggleToolbar() => Prefs.Set("Toolbar", null, PreferenceValues.Bool(!ShowToolbar));

    /// <summary>Layout › Lock Layout: the panels of every tab stay where they are.</summary>
    public bool IsLayoutLocked => Prefs.GetBool("LockLayout", null);

    [RelayCommand]
    private void ToggleLockLayout() => Prefs.Set("LockLayout", null, PreferenceValues.Bool(!IsLayoutLocked));

    /// <summary>
    /// Layout › Lock Buttons (cMUD's "toggle the Lock Buttons option in Layout menu" to drag buttons): on, a click runs a
    /// button; off, every tab's buttons are dragged to a place on a bar or over the output instead. Locked whenever azMUD
    /// starts (cMUD's help does not say whether it keeps the option), so buttons are not moved by accident.
    /// </summary>
    [ObservableProperty] public partial bool AreButtonsLocked { get; set; } = true;

    partial void OnAreButtonsLockedChanged(bool value)
    {
        foreach (var tab in Sessions) tab.ApplyButtonLock();
        _active.StatusText = value ? "Buttons locked." : "Buttons unlocked: drag a button to a bar or over the text to move it (Layout › Lock Buttons locks them).";
    }

    [RelayCommand]
    private void ToggleLockButtons() => AreButtonsLocked = !AreButtonsLocked;

    /// <summary>Applies Layout › Lock Layout to every tab (and raises the menus' check marks).</summary>
    /// <summary>macOS: the Keychain through the security tool or per app (<c>%pref(KeychainAccess)</c>).</summary>
    private void ApplyKeychainPreference()
    {
        if (Library.Credentials is AzMud.App.Services.MacCredentialStore mac) mac.PerApp = Prefs.Get("KeychainAccess", null) == "app";
    }

    private void ApplyLayoutPreferences()
    {
        foreach (var tab in Sessions) tab.Layout.IsLocked = IsLayoutLocked;
        OnPropertyChanged(nameof(IsLayoutLocked));
        OnPropertyChanged(nameof(AutoSaveLayout));
        OnPropertyChanged(nameof(ShowToolbar));
        OnPropertyChanged(nameof(ThemeName));
        RaiseWindowPreferences();
    }

    [RelayCommand]
    private void ClearWindow() => _active.ClearWindow();

    [RelayCommand]
    private void SaveSessionLayout() => _active.SaveSessionLayout();

    // ------------------------------------------------------------------ Help

    /// <summary>Help › Contents, Search, Reference...: the command reference at a topic (its list when null).</summary>
    [RelayCommand]
    private void ShowHelpTopic(string? topic) => ShowHelp(topic);

    /// <summary>Help › cMUD Online Help: Zugg Software's knowledge base, which azMUD's reference follows.</summary>
    [RelayCommand]
    private void OpenOnlineHelp() => Windows.OpenUri(HelpLibrary.OnlineUri(null));

    // ------------------------------------------------------------------ #MENU {File|Exit}

    /// <summary>
    /// Runs the item of the window's menu bar at a caption path (<c>File</c>, <c>Exit</c>), or returns false when there is
    /// no such item. Set by the main window when it builds its menu bar (<see cref="Views.MainMenu.ExecutePath"/>).
    /// </summary>
    public Func<IReadOnlyList<string>, bool>? MenuPathRunner { get; set; }

    /// <summary>The execute form of #MENU: the menu bar item at <paramref name="path"/> (captions, case and "…" ignored).</summary>
    public bool ExecuteMenuPath(IReadOnlyList<string> path) => MenuPathRunner?.Invoke(path) ?? false;
}
