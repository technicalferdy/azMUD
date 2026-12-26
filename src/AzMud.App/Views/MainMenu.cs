using System.Windows.Input;
using AzMud.App.Docking;
using AzMud.App.Output;
using AzMud.App.Services;
using AzMud.App.ViewModels;
using AzMud.Core.Model;
using Avalonia.Controls;
using Avalonia.Input;
using CommunityToolkit.Mvvm.Input;

namespace AzMud.App.Views;

/// <summary>Edit-menu actions that need the view (clipboard, focus), implemented by <see cref="MainWindow"/>.</summary>
public interface IEditActions
{
    void Cut();
    Task CopyAsync();
    /// <summary>Copies the output selection with its colours (HTML or ANSI).</summary>
    Task CopyAsync(AzMud.App.Output.OutputCopyFormat format);
    /// <summary>Copies the output selection as text, each line with its timestamp.</summary>
    Task CopyWithTimestampsAsync();
    void Paste();
    /// <summary>Edit › Paste without Colour Codes (Ctrl+Shift+V, ⌘⇧V): the command line gets the clipboard's text as it is.</summary>
    void PastePlain();
    void SelectAll();
    /// <summary>Edit › Clear: deletes the command line's selection (the whole line without one).</summary>
    void Clear();
    /// <summary>View › Scroll Up/Down One Line: the active session's output by <paramref name="rowsUp"/> rows (cMUD's Ctrl-Up/Down).</summary>
    void ScrollOutput(int rowsUp);
    void Minimize();
    void Zoom();
}

/// <summary>
/// Builds the native (macOS global) menu bar. On Windows/Linux the same menu is rendered in-window by
/// <see cref="NativeMenuBar"/>. Items are bound to view-model commands directly (NativeMenu isn't in the
/// visual tree, so there's no DataContext to bind against).
/// </summary>
public static class MainMenu
{
    private static readonly KeyModifiers Primary = PlatformInfo.IsMacOS ? KeyModifiers.Meta : KeyModifiers.Control;

    /// <summary>macOS application menu (the "azMUD" menu): About, Preferences. Avalonia adds Hide/Quit.</summary>
    public static NativeMenu BuildApplicationMenu(MainWindowViewModel vm) =>
    [
        Item("About azMUD", vm.AboutCommand),
        Item("Check for Updates…", vm.CheckForUpdatesCommand),
        Item("Check for PNP Updates…", vm.CheckForPnpUpdatesCommand),
        new NativeMenuItemSeparator(),
        Item("Preferences…", vm.ShowPreferencesCommand, new KeyGesture(Key.OemComma, Primary)),
    ];

    /// <summary>
    /// The window menu bar, laid out as cMUD's session window menus (File, Edit, View, Options, Actions, Tools, Layout,
    /// Window, Help), with azMUD's own additions beside the cMUD items they belong with. A floating tool window gets its
    /// own copy (macOS shows the key window's menu), which stops following the view model when <paramref name="lifetime"/>
    /// closes.
    /// </summary>
    /// <remarks>
    /// cMUD items azMUD does not have are left out rather than shown disabled: Print Setup (the print dialog has it), the
    /// thesaurus, the database, FTP, the Editor (cMUD's plain file editor), the message log, Windows
    /// themes, and the licence and update items.
    /// </remarks>
    public static NativeMenu BuildWindowMenu(MainWindowViewModel vm, IEditActions edit, Window? lifetime = null)
    {
        // Check marks follow the view model (the active tab's state, the display settings) and are refreshed as a menu opens.
        var checks = new List<(NativeMenuItem Item, string Property, Func<bool> Value)>();
        NativeMenuItem Check(string header, ICommand command, string property, Func<bool> value, KeyGesture? gesture = null, object? parameter = null,
            bool radio = false)
        {
            var item = new NativeMenuItem(header)
            {
                Command = command, CommandParameter = parameter, Gesture = gesture, IsChecked = value(),
                ToggleType = radio ? MenuItemToggleType.Radio : MenuItemToggleType.CheckBox,
            };
            checks.Add((item, property, value));
            return item;
        }
        void RefreshChecks()
        {
            foreach (var (item, _, value) in checks) item.IsChecked = value();
        }
        NativeMenu Menu(params NativeMenuItemBase[] items)
        {
            var menu = new NativeMenu();
            foreach (var item in items) menu.Add(item);
            menu.Opening += (_, _) => RefreshChecks();
            return menu;
        }
        NativeMenuItem Settings(string header, SettingKind? kind, KeyGesture? gesture = null) =>
            new(header) { Command = vm.ShowSettingsOfCommand, CommandParameter = kind?.ToString() ?? "All", Gesture = gesture };
        NativeMenuItem Page(string header, string page, KeyGesture? gesture = null) =>
            new(header) { Command = vm.ShowPreferencesPageCommand, CommandParameter = page, Gesture = gesture };
        NativeMenuItem Help(string header, string? topic, KeyGesture? gesture = null) =>
            new(header) { Command = vm.ShowHelpTopicCommand, CommandParameter = topic, Gesture = gesture };
        NativeMenuItemSeparator Separator() => new();

        // ---------------------------------------------------------------- File
        // Open Recent: the sessions connected last (azMUD's stand-in for cMUD's desktop session icons), rebuilt as it opens.
        var recent = new NativeMenu();
        void RebuildRecent() => FillRecent(recent, vm);
        RebuildRecent();
        recent.Opening += (_, _) => RebuildRecent();
        var file = Menu(
            Item("New Connection…", vm.NewSessionCommand, Gesture(Key.N)),
            Item("Open Session…", vm.ConnectCommand, Gesture(Key.O)),
            Submenu("Open Recent", recent),
            Item("Save Session As…", vm.SaveSessionAsCommand),
            Separator(),
            // Ctrl+R is cMUD's parse toggle, so on Windows and Linux Reconnect takes Ctrl+Shift+R.
            Item("Reconnect", vm.ReconnectCommand, PlatformInfo.IsMacOS ? Gesture(Key.R) : Gesture(Key.R, KeyModifiers.Shift)),
            Item("Disconnect", vm.DisconnectCommand, Gesture(Key.D, KeyModifiers.Shift)),
            Item("Close Window", vm.CloseSessionCommand, Gesture(Key.W)),
            Item("Close All", vm.CloseAllCommand, Gesture(Key.W, KeyModifiers.Alt)),
            Separator(),
            Item("Import from zMUD or cMUD…", vm.ImportSettingsCommand),
            Item("Import from PuTTY…", vm.ImportPuttyCommand),
            Item("Import cMUD Layout…", vm.ImportCmudLayoutCommand),
            Item("Export Settings…", vm.ExportSettingsCommand),
            Separator(),
            Item("New Log…", vm.NewLogCommand),
            Item("Append Log…", vm.AppendLogCommand),
            Check("Log", vm.ToggleDefaultLogCommand, nameof(MainWindowViewModel.IsLogging), () => vm.IsLogging, Gesture(Key.L, KeyModifiers.Shift)),
            Item("Close Log", vm.CloseLogCommand),
            Item("Save Buffer…", vm.SaveScrollbackCommand, Gesture(Key.S, KeyModifiers.Shift)),
            Item("View Log…", vm.ViewLogCommand),
            Separator(),
            // cMUD's Print: the screen, the selection or the scrollback, in colour or black and white.
            Submenu("Print", Menu(
                new NativeMenuItem("Screen…") { Command = vm.PrintCommand, CommandParameter = "Screen" },
                new NativeMenuItem("Selection…") { Command = vm.PrintCommand, CommandParameter = "Selection" },
                new NativeMenuItem("Scrollback…") { Command = vm.PrintCommand, CommandParameter = "Scrollback" },
                Separator(),
                Check("Colour", vm.TogglePrintColourCommand, nameof(MainWindowViewModel.PrintInColour), () => vm.PrintInColour))));
        if (!PlatformInfo.IsMacOS)
        {
            // On macOS Quit lives in the application menu.
            file.Add(Separator());
            file.Add(Item("Exit", vm.QuitCommand, Gesture(Key.Q)));
        }

        // ---------------------------------------------------------------- Edit
        var edits = Menu(
            Item("Cut", new RelayCommand(edit.Cut), Gesture(Key.X)),
            Item("Copy", new AsyncRelayCommand(edit.CopyAsync), Gesture(Key.C)),
            Item("Paste", new RelayCommand(edit.Paste), Gesture(Key.V)),
            Item("Paste without Colour Codes", new RelayCommand(edit.PastePlain), Gesture(Key.V, KeyModifiers.Shift)),
            Submenu("Copy Special", Menu(
                Item("Copy as HTML", new AsyncRelayCommand(() => edit.CopyAsync(OutputCopyFormat.Html)), Gesture(Key.C, KeyModifiers.Shift)),
                Item("Copy with ANSI Colours", new AsyncRelayCommand(() => edit.CopyAsync(OutputCopyFormat.Ansi))),
                Item("Copy with Timestamps", new AsyncRelayCommand(edit.CopyWithTimestampsAsync)))),
            Separator(),
            Item("Select All", new RelayCommand(edit.SelectAll), Gesture(Key.A)),
            Item("Clear", new RelayCommand(edit.Clear)),
            Separator(),
            Item("Spell Check", vm.SpellCheckCommand),
            Separator(),
            Item("Find…", vm.OpenFindCommand, Gesture(Key.F)),
            Item("Find Next", vm.FindNextCommand, Gesture(Key.G)),
            Item("Find Previous", vm.FindPreviousCommand, Gesture(Key.G, KeyModifiers.Shift)));

        // ---------------------------------------------------------------- View
        var view = Menu(
            Settings("All Settings", null, Gesture(Key.E, KeyModifiers.Shift)),
            // cMUD's community package library: not in azMUD yet, shown disabled.
            Item("Library (not available yet)", new RelayCommand(() => { }, () => false)),
            Separator(),
            Settings("Classes", SettingKind.Class),
            Settings("Aliases", SettingKind.Alias),
            Settings("Variables", SettingKind.Variable),
            Settings("Paths", SettingKind.Path),
            Settings("Triggers", SettingKind.Trigger),
            Settings("Macro Keys", SettingKind.Macro),
            Settings("Buttons", SettingKind.Button),
            Settings("Menus", SettingKind.Menu),
            Settings("Status Bars", SettingKind.StatusBar),
            Separator(),
            Settings("Tab Completion", SettingKind.TabWord),
            Settings("Directions", SettingKind.Direction),
            Settings("Locations", SettingKind.Location),
            Separator(),
            Check("Timestamps", vm.ToggleTimestampsCommand, nameof(MainWindowViewModel.ShowTimestamps), () => vm.ShowTimestamps, Gesture(Key.T, KeyModifiers.Alt)),
            Check("Freeze Output", vm.ToggleFreezeCommand, nameof(MainWindowViewModel.IsFrozen), () => vm.IsFrozen),
            Check("Sounds", vm.ToggleSoundsCommand, nameof(MainWindowViewModel.SoundsOn), () => vm.SoundsOn),
            Separator(),
            // cMUD's Ctrl-Up and Ctrl-Down: the keys are the command line's (on an empty line; with text typed they search the
            // history by its start), so the items have none.
            Item("Scroll Up One Line", new RelayCommand(() => edit.ScrollOutput(1))),
            Item("Scroll Down One Line", new RelayCommand(() => edit.ScrollOutput(-1))),
            Separator(),
            Item("Bigger Text", vm.IncreaseFontSizeCommand, Gesture(Key.OemPlus)),
            Item("Smaller Text", vm.DecreaseFontSizeCommand, Gesture(Key.OemMinus)),
            Item("Actual Size", vm.ResetFontSizeCommand, Gesture(Key.D0)));

        // ---------------------------------------------------------------- Options
        // Dark, Light and Follow the System, then the named themes (the touch app's too).
        var theme = Menu(
        [
            Check("Dark", vm.SetThemeCommand, nameof(MainWindowViewModel.ThemeName), () => vm.ThemeName == "Dark", parameter: "Dark", radio: true),
            Check("Light", vm.SetThemeCommand, nameof(MainWindowViewModel.ThemeName), () => vm.ThemeName == "Light", parameter: "Light", radio: true),
            Check("Follow the System", vm.SetThemeCommand, nameof(MainWindowViewModel.ThemeName), () => vm.ThemeName == "System", parameter: "System", radio: true),
            Separator(),
            .. AzMud.App.Themes.NamedThemes.All.Select(t => (NativeMenuItemBase)Check(t.Name, vm.SetThemeCommand, nameof(MainWindowViewModel.ThemeName),
                () => string.Equals(vm.ThemeName, t.Id, StringComparison.OrdinalIgnoreCase), parameter: t.Id, radio: true)),
        ]);
        var options = Menu(
            // cMUD's Preferences window at a category or tab, for the session (PreferenceCatalog.Layout). On macOS ⌘, is
            // Preferences… in the application menu.
            Page("General…", "User Interface", PlatformInfo.IsMacOS ? null : Gesture(Key.OemComma)),
            Page("Colours…", "ANSI Colors"),
            Page("Fonts…", "Styles/Session"),
            Page("Sounds…", "Sounds"),
            Submenu("Theme", theme),
            Separator(),
            Check("Parse", vm.ToggleParsingCommand, nameof(MainWindowViewModel.IsParsing), () => vm.IsParsing),
            Check("Lua Command Line", vm.ToggleLuaModeCommand, nameof(MainWindowViewModel.IsLuaMode), () => vm.IsLuaMode),
            Check("Enable Triggers", vm.ToggleTriggersCommand, nameof(MainWindowViewModel.TriggersEnabled), () => vm.TriggersEnabled),
            Separator(),
            Item("Session Properties…", vm.ShowSessionPropertiesCommand),
            Item("Map Preferences…", vm.ShowMapperPreferencesCommand),
            Item("Set Up Auto-Login…", vm.DetectLoginCommand),
            Item("MSP Sounds…", vm.ShowSoundListCommand));

        // ---------------------------------------------------------------- Actions
        // cMUD's quick-create keys (Ctrl-A, Ctrl-Y, Ctrl-K, Ctrl-E) are menu commands here: plain Ctrl letters are macros.
        // Speedwalk to Path and Make Button keep cMUD's Ctrl-S and Ctrl-B (⌘S, ⌘B on macOS).
        var actions = Menu(
            Item("Make Alias…", vm.MakeAliasCommand),
            Item("Record Alias", vm.RecordAliasCommand),
            Separator(),
            Item("Record Path", vm.RecordPathCommand),
            Item("Speedwalk to Path…", vm.SpeedwalkToPathCommand, Gesture(Key.S)),
            Separator(),
            Item("Simple Trigger Wizard…", vm.NewTriggerWizardCommand),
            Item("Make Trigger…", vm.MakeTriggerCommand),
            Item("Define Macro Key…", vm.DefineMacroCommand),
            Item("Make Button…", vm.MakeButtonCommand, Gesture(Key.B)),
            Item("Add Tab Word…", vm.AddTabWordCommand),
            // cMUD's Ctrl-I "pick color" (⌘I on macOS).
            Item("Pick Colour…", vm.PickColorCommand, Gesture(Key.I)),
            Item("Define Status Bar…", vm.DefineStatusBarCommand),
            Separator(),
            Item("Tick Timer…", vm.ShowTickTimerCommand),
            Item("Sync Timer", vm.SyncTimerCommand),
            Separator(),
            Item("Level Up…", vm.ToggleLevelUpCommand),
            Separator(),
            Item("Send File To Server…", vm.SendFileToServerCommand),
            Item("Execute Script…", vm.ExecuteScriptCommand));

        // ---------------------------------------------------------------- Tools
        var map = Menu(
            Item("Mapper Window", vm.FloatMapperCommand, Gesture(Key.M, KeyModifiers.Alt)),
            // cMUD's Stay on Top for the mapper window (a docked map floats first); and the map docked above the output.
            Check("Stay on Top", vm.ToggleMapStayOnTopCommand, nameof(MainWindowViewModel.IsMapStayOnTop), () => vm.IsMapStayOnTop),
            Item("Dock at Top", vm.DockMapAtTopCommand),
            Check("Map Edit Mode", vm.ToggleMapEditModeCommand, nameof(MainWindowViewModel.MapEditMode), () => vm.MapEditMode),
            Separator(),
            Item("Open Map…", vm.OpenMapCommand),
            Item("New Map…", vm.NewMapCommand),
            Item("Save Map", vm.SaveMapCommand, Gesture(Key.S, KeyModifiers.Alt)),
            Item("Import Map…", vm.ImportMapCommand),
            Item("Export Map Image…", vm.ExportMapImageCommand),
            Separator(),
            Item("Update Mapped Areas", vm.UpdateMappedAreasCommand));
        // azMUD's Claude assistant: only while Claude Code is installed (hidden, not disabled, otherwise).
        var claudeAssistant = new NativeMenuItem("Claude Assistant") { Command = vm.ShowClaudeAssistantCommand, IsVisible = vm.IsClaudeAvailable };
        var tools = Menu(
            Check("AutoMapper", vm.ToggleMapperPanelCommand, nameof(MainWindowViewModel.IsMapperVisible), () => vm.IsMapperVisible, Gesture(Key.M, KeyModifiers.Shift)),
            Submenu("Map", map),
            Item("Room Properties…", vm.RoomPropertiesCommand),
            Item("Room Properties Pane", vm.ShowRoomPaneCommand),
            Separator(),
            // cMUD's Ctrl-H; ⌘H hides the application on macOS, so there it is ⌘Y (Safari's and Finder's history key).
            Item("Command History…", vm.CommandHistoryCommand, PlatformInfo.IsMacOS ? Gesture(Key.Y) : Gesture(Key.H)),
            Item("Script Debugger", vm.ShowDebuggerCommand, Gesture(Key.D, KeyModifiers.Alt)),
            Item("Status Window", vm.ShowStatusWindowCommand),
            claudeAssistant,
            Separator(),
            Item("Statistics…", vm.StatisticsCommand),
            Item("Check Scripts…", vm.CheckScriptsCommand));

        // ---------------------------------------------------------------- Layout
        // Layout › Panels (open/close) and Float Panel (float/dock): the active tab's tools, rebuilt as they change.
        var panels = new NativeMenu();
        var floating = new NativeMenu();
        void RebuildPanels()
        {
            var layout = vm.Active.Layout;
            panels.Items.Clear();
            floating.Items.Clear();
            var named = false;
            foreach (var tool in layout.Tools)
            {
                if (tool is ClaudeTool && !vm.IsClaudeAvailable) continue; // only while Claude Code is installed
                if (tool is NamedWindowTool && !named)
                {
                    named = true;
                    panels.Items.Add(new NativeMenuItemSeparator());
                    floating.Items.Add(new NativeMenuItemSeparator());
                }
                panels.Items.Add(new NativeMenuItem(tool.MenuTitle)
                {
                    Command = vm.TogglePanelCommand, CommandParameter = tool.Id,
                    ToggleType = MenuItemToggleType.CheckBox, IsChecked = layout.IsEnabled(tool),
                });
                floating.Items.Add(new NativeMenuItem(tool.MenuTitle)
                {
                    Command = vm.ToggleFloatPanelCommand, CommandParameter = tool.Id,
                    ToggleType = MenuItemToggleType.CheckBox, IsChecked = layout.IsFloating(tool),
                });
            }
        }
        RebuildPanels();

        var layoutMenu = Menu(
            Check("Auto-save Layout", vm.ToggleAutoSaveLayoutCommand, nameof(MainWindowViewModel.AutoSaveLayout), () => vm.AutoSaveLayout),
            Check("Lock Layout", vm.ToggleLockLayoutCommand, nameof(MainWindowViewModel.IsLayoutLocked), () => vm.IsLayoutLocked),
            Check("Lock Buttons", vm.ToggleLockButtonsCommand, nameof(MainWindowViewModel.AreButtonsLocked), () => vm.AreButtonsLocked),
            Check("Main Toolbar", vm.ToggleToolbarCommand, nameof(MainWindowViewModel.ShowToolbar), () => vm.ShowToolbar),
            // cMUD's command line is a toolbar docked at the bottom of the window, or moved to the top.
            Check("Command Line at Top", vm.ToggleCommandLinePositionCommand, nameof(MainWindowViewModel.IsCommandLineAtTop), () => vm.IsCommandLineAtTop),
            Separator(),
            Submenu("Panels", panels),
            Submenu("Float Panel", floating),
            Item("Dock Floating Panels", vm.DockAllPanelsCommand),
            Separator(),
            Check("Split Window", vm.ToggleSplitScrollbackCommand, nameof(MainWindowViewModel.SplitScrollback), () => vm.SplitScrollback),
            Item("Clear Window", vm.ClearWindowCommand),
            // Ctrl+K is cMUD's syntax check, so on Windows and Linux Empty Scrollback takes cMUD's Ctrl+J ("clear window").
            Item("Empty Scrollback", vm.ClearOutputCommand, PlatformInfo.IsMacOS ? Gesture(Key.K) : Gesture(Key.J)),
            Separator(),
            Item("Save Session Layout", vm.SaveSessionLayoutCommand),
            Item("Save Layout As…", vm.SaveLayoutAsCommand),
            Item("Load Layout…", vm.LoadLayoutCommand),
            Item("Save Layout as Default", vm.SaveDefaultLayoutCommand),
            Item("Reset Layout", vm.ResetLayoutCommand));

        // ---------------------------------------------------------------- Window
        var window = new NativeMenu();
        void RebuildWindow()
        {
            window.Items.Clear();
            if (PlatformInfo.IsMacOS)
            {
                window.Items.Add(Item("Minimize", new RelayCommand(edit.Minimize), Gesture(Key.M)));
                window.Items.Add(Item("Zoom", new RelayCommand(edit.Zoom)));
                window.Items.Add(Separator());
            }
            // cMUD's system menu: Stay on Top and Transparency for the main window.
            window.Items.Add(new NativeMenuItem("Stay on Top")
            {
                Command = vm.ToggleStayOnTopCommand, ToggleType = MenuItemToggleType.CheckBox, IsChecked = vm.IsStayOnTop,
            });
            var transparency = new NativeMenu();
            foreach (var percent in MainWindowViewModel.TransparencySteps)
                transparency.Add(new NativeMenuItem(percent == 0 ? "Opaque" : $"{percent} %")
                {
                    Command = vm.SetTransparencyCommand, CommandParameter = percent,
                    ToggleType = MenuItemToggleType.Radio, IsChecked = vm.TransparencyPercent == percent,
                });
            window.Items.Add(Submenu("Transparency", transparency));
            window.Items.Add(Separator());
            window.Items.Add(Item("Next Window", vm.NextSessionCommand, Gesture(Key.OemCloseBrackets, KeyModifiers.Shift)));
            window.Items.Add(Item("Previous Window", vm.PreviousSessionCommand, Gesture(Key.OemOpenBrackets, KeyModifiers.Shift)));
            // cMUD's session windows float and dock: a tab torn off into a window of its own, and back.
            window.Items.Add(vm.IsActiveDetached
                ? new NativeMenuItem("Merge into Main Window") { Command = vm.MergeIntoMainCommand }
                : new NativeMenuItem("Move to New Window") { Command = vm.MoveToNewWindowCommand, IsEnabled = vm.CanMoveToNewWindow(vm.Active) });
            window.Items.Add(Separator());
            window.Items.Add(Item("Status Window", vm.ShowStatusWindowCommand));
            window.Items.Add(Help("Reference", null));
            window.Items.Add(Item("Script Debugger", vm.ShowDebuggerCommand));
            window.Items.Add(Item("Mapper Window", vm.FloatMapperCommand));
            if (vm.IsClaudeAvailable) window.Items.Add(Item("Claude Assistant", vm.ShowClaudeAssistantCommand));
            // cMUD lists the session windows, numbered.
            var tabs = vm.Sessions.Where(s => s.HasSession).ToList();
            if (tabs.Count > 0) window.Items.Add(Separator());
            for (var i = 0; i < tabs.Count; i++)
            {
                var tab = tabs[i];
                window.Items.Add(new NativeMenuItem($"{i + 1}) {tab.SessionName}")
                {
                    Command = vm.SelectSessionCommand, CommandParameter = tab,
                    ToggleType = MenuItemToggleType.Radio, IsChecked = ReferenceEquals(tab, vm.Active),
                });
            }
        }
        RebuildWindow();
        window.Opening += (_, _) => RebuildWindow();

        // ---------------------------------------------------------------- Help
        var help = Menu(
            Help("Contents", null),
            Help("Search…", null),
            // azMUD's own user guide.
            Help("Getting Started", "Getting started"),
            Help("Importing from cMUD and zMUD", "Importing from cMUD and zMUD"),
            Help("Differences from cMUD", "Differences from cMUD"),
            Separator(),
            Help("Language Reference", "zScript language reference"),
            Help("Mapper Reference", "cMUD automapper"),
            Separator(),
            // F1 (⌘? on macOS) opens it at the command line's word, as cMUD's F1 does.
            Item("Commands and Functions", vm.OpenHelpCommand, PlatformInfo.IsMacOS ? Gesture(Key.OemQuestion, KeyModifiers.Shift) : new KeyGesture(Key.F1)),
            Separator(),
            Item("cMUD Online Help", vm.OpenOnlineHelpCommand));
        // On the Mac too: the azMUD menu has them as well, but macOS can keep Avalonia's default app menu in its place.
        help.Add(Separator());
        help.Add(Item("Check for Updates…", vm.CheckForUpdatesCommand));
        help.Add(Item("Check for PNP Updates…", vm.CheckForPnpUpdatesCommand));
        help.Add(Item("About azMUD", vm.AboutCommand));

        // cMUD's "Macros override menu shortcuts": a shortcut the active session has a macro on leaves the menu item while
        // it does (every shortcut of the bar, remembered once, restored when the macro goes).
        var shortcuts = new List<(NativeMenuItem Item, KeyGesture Gesture)>();
        void Collect(NativeMenu menu)
        {
            foreach (var item in menu.Items.OfType<NativeMenuItem>())
            {
                if (item.Gesture is { } g) shortcuts.Add((item, g));
                if (item.Menu is { } sub) Collect(sub);
            }
        }
        // (The Window menu rebuilds its items as it opens; its shortcuts stay.)
        foreach (var top in new[] { file, edits, view, options, actions, tools, layoutMenu, help }) Collect(top);
        void ApplyShortcuts()
        {
            foreach (var (item, gesture) in shortcuts) item.Gesture = vm.MacroTakesShortcut(gesture) ? null : gesture;
        }
        ApplyShortcuts();
        void OnMacrosChanged(object? sender, EventArgs e) => ApplyShortcuts();
        vm.MacrosChanged += OnMacrosChanged;

        void OnPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(MainWindowViewModel.Active)) ApplyShortcuts();
            foreach (var (item, property, value) in checks)
                if (e.PropertyName == property || e.PropertyName == nameof(MainWindowViewModel.Active)) item.IsChecked = value();
            if (e.PropertyName is nameof(MainWindowViewModel.Active) or nameof(MainWindowViewModel.SessionName)
                or nameof(MainWindowViewModel.IsActiveDetached)) RebuildWindow();
            if (e.PropertyName == nameof(MainWindowViewModel.IsClaudeAvailable))
            {
                claudeAssistant.IsVisible = vm.IsClaudeAvailable;
                RebuildPanels();
                RebuildWindow();
            }
        }
        void OnPanelsChanged(object? sender, EventArgs e)
        {
            RebuildPanels();
            RefreshChecks();
        }
        void OnSessionsChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e) => RebuildWindow();
        void OnRecentChanged(object? sender, EventArgs e) => RebuildRecent();
        vm.RecentSessionsChanged += OnRecentChanged;
        vm.PropertyChanged += OnPropertyChanged;
        vm.PanelsChanged += OnPanelsChanged;
        vm.Sessions.CollectionChanged += OnSessionsChanged;
        if (lifetime is not null)
            lifetime.Closed += (_, _) =>
            {
                vm.PropertyChanged -= OnPropertyChanged;
                vm.RecentSessionsChanged -= OnRecentChanged;
                vm.PanelsChanged -= OnPanelsChanged;
                vm.Sessions.CollectionChanged -= OnSessionsChanged;
                vm.MacrosChanged -= OnMacrosChanged;
            };

        NativeMenu bar =
        [
            Submenu("File", file),
            Submenu("Edit", edits),
            Submenu("View", view),
            Submenu("Options", options),
            Submenu("Actions", actions),
            Submenu("Tools", tools),
            Submenu("Layout", layoutMenu),
            Submenu("Window", window),
            Submenu("Help", help),
        ];
        ScriptMenuBar.Attach(vm, bar, lifetime); // the session's #MENU items and menu classes, while it has some
        return bar;
    }

    /// <summary>
    /// The execute form of cMUD's #MENU (<c>#MENU {File|Exit}</c>, <c>#MENU {Actions|Make Button}</c>): runs the item of
    /// <paramref name="bar"/> at the caption path, "as if the user clicked" it. Captions match regardless of case, spaces,
    /// "…" and "&amp;". Returns false when the path names no item, a submenu or an item that cannot run now.
    /// </summary>
    public static bool ExecutePath(NativeMenu bar, IReadOnlyList<string> path)
    {
        static string Key(string? caption) => new((caption ?? "").Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
        var menu = bar;
        for (var i = 0; i < path.Count; i++)
        {
            var key = Key(path[i]);
            if (menu.Items.OfType<NativeMenuItem>().FirstOrDefault(item => item is not NativeMenuItemSeparator && item.IsVisible && Key(item.Header) == key)
                is not { } found) return false;
            if (i < path.Count - 1)
            {
                if (found.Menu is not { } sub) return false;
                menu = sub;
                continue;
            }
            if (found.Menu is not null || found.Command is not { } command || !found.IsEnabled || !command.CanExecute(found.CommandParameter)) return false;
            command.Execute(found.CommandParameter);
            return true;
        }
        return false;
    }

    /// <summary>The recent sessions as items of <paramref name="menu"/> (the sessions list when there are none yet).</summary>
    private static void FillRecent(NativeMenu menu, MainWindowViewModel vm)
    {
        menu.Items.Clear();
        var recent = vm.RecentSessions();
        foreach (var profile in recent)
            menu.Items.Add(new NativeMenuItem(profile.Name) { Command = vm.OpenRecentCommand, CommandParameter = profile });
        if (recent.Count == 0) menu.Items.Add(new NativeMenuItem("No Recent Sessions: Open Session…") { Command = vm.ConnectCommand });
    }

    /// <summary>
    /// The Dock icon's menu (macOS; cMUD's desktop session icons open a session directly): the recent sessions, then the
    /// sessions list. AppKit adds the window list, Options and Quit.
    /// </summary>
    public static NativeMenu BuildDockMenu(MainWindowViewModel vm)
    {
        var menu = new NativeMenu();
        void Rebuild()
        {
            menu.Items.Clear();
            foreach (var profile in vm.RecentSessions())
                menu.Items.Add(new NativeMenuItem(profile.Name) { Command = vm.OpenRecentCommand, CommandParameter = profile });
            if (menu.Items.Count > 0) menu.Items.Add(new NativeMenuItemSeparator());
            menu.Items.Add(new NativeMenuItem("Sessions…") { Command = vm.ConnectCommand });
        }
        Rebuild();
        vm.RecentSessionsChanged += (_, _) => Rebuild();
        menu.Opening += (_, _) => Rebuild();
        return menu;
    }

    private static KeyGesture Gesture(Key key, KeyModifiers extra = KeyModifiers.None) => new(key, Primary | extra);

    private static NativeMenuItem Item(string header, ICommand command, KeyGesture? gesture = null) =>
        new(header) { Command = command, Gesture = gesture };

    private static NativeMenuItem Submenu(string header, NativeMenu menu) => new(header) { Menu = menu };
}
