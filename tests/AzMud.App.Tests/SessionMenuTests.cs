using AzMud.App.Docking;
using AzMud.App.Services;
using AzMud.App.Tests.Support;
using AzMud.App.ViewModels;
using AzMud.App.Views;
using AzMud.Core.Model;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;

namespace AzMud.App.Tests;

/// <summary>
/// The session window's menus, laid out as cMUD's (File, Edit, View, Options, Actions, Tools, Layout, Window, Help), and
/// the commands they gained: the package editor on one kind, Close All, Import from PuTTY, the logs, Enable Triggers,
/// Record Alias, Speedwalk to Path, Add Tab Word, Send File, Execute Script, Command History, Statistics, Spell Check,
/// Clear Window, Auto-save Layout and Lock Layout.
/// </summary>
public class SessionMenuTests
{
    private static MainWindow Show(MainWindowViewModel vm)
    {
        var window = new MainWindow { DataContext = vm, Width = 1000, Height = 700 };
        window.Show();
        Ui.Drain();
        return window;
    }

    private static NativeMenu Submenu(NativeMenu menu, string header) =>
        menu.Items.OfType<NativeMenuItem>().Single(i => i.Header == header).Menu!;

    private static IEnumerable<NativeMenuItem> AllItems(NativeMenu menu) =>
        menu.Items.OfType<NativeMenuItem>().Where(i => i is not NativeMenuItemSeparator).SelectMany(i => i.Menu is { } sub ? AllItems(sub).Prepend(i) : [i]);

    [AvaloniaFact]
    public async Task The_menu_bar_has_cMUDs_menus_and_every_item_does_something()
    {
        await using var h = TransportHarness.Create();
        await h.ConnectAsync("Menus");
        var window = Show(h.ViewModel);
        var bar = NativeMenu.GetMenu(window)!;
        Assert.Equal(["File", "Edit", "View", "Options", "Actions", "Tools", "Layout", "Window", "Help"],
            bar.Items.OfType<NativeMenuItem>().Select(i => i.Header));

        // No dead entries: every item runs a command or opens a submenu.
        Assert.All(AllItems(bar), i => Assert.True(i.Command is not null || i.Menu is not null, $"{i.Header} does nothing"));

        // cMUD's items, by name.
        var file = Submenu(bar, "File").Items.OfType<NativeMenuItem>().Select(i => i.Header).ToList();
        foreach (var header in new[] { "New Connection…", "Open Session…", "Open Recent", "Save Session As…", "Reconnect", "Disconnect", "Close Window", "Close All",
                     "Import from zMUD or cMUD…", "Import from PuTTY…", "New Log…", "Append Log…", "Log", "Close Log", "Save Buffer…" })
            Assert.Contains(header, file);
        var view = Submenu(bar, "View").Items.OfType<NativeMenuItem>().Select(i => i.Header).ToList();
        foreach (var header in new[] { "All Settings", "Library (not available yet)", "Classes", "Aliases", "Variables", "Paths", "Triggers", "Macro Keys", "Buttons", "Menus",
                     "Status Bars", "Tab Completion", "Directions", "Locations" })
            Assert.Contains(header, view);
        var actions = Submenu(bar, "Actions").Items.OfType<NativeMenuItem>().Select(i => i.Header).ToList();
        foreach (var header in new[] { "Make Alias…", "Record Alias", "Record Path", "Speedwalk to Path…", "Simple Trigger Wizard…", "Make Trigger…",
                     "Define Macro Key…", "Make Button…", "Add Tab Word…", "Pick Colour…", "Define Status Bar…", "Tick Timer…", "Sync Timer", "Send File To Server…",
                     "Execute Script…" })
            Assert.Contains(header, actions);
        var layout = Submenu(bar, "Layout").Items.OfType<NativeMenuItem>().Select(i => i.Header).ToList();
        foreach (var header in new[] { "Auto-save Layout", "Lock Layout", "Split Window", "Clear Window", "Empty Scrollback", "Save Session Layout" })
            Assert.Contains(header, layout);
        window.Close();
    }

    [AvaloniaFact]
    public void cMUDs_other_keyboard_shortcuts_are_on_their_menu_items()
    {
        var vm = Ui.CreateMainViewModel(new FakeSessionFactory(p => new FakeMudSession(p)));
        var window = Show(vm);
        var bar = NativeMenu.GetMenu(window)!;
        NativeMenuItem Item(string menu, string header) => Submenu(bar, menu).Items.OfType<NativeMenuItem>().Single(i => i.Header == header);
        var primary = PlatformInfo.IsMacOS ? Avalonia.Input.KeyModifiers.Meta : Avalonia.Input.KeyModifiers.Control;
        // cMUD's Ctrl-B, Ctrl-S and Ctrl-H (⌘H hides the application on macOS, so ⌘Y there).
        Assert.Equal(new Avalonia.Input.KeyGesture(Avalonia.Input.Key.B, primary), Item("Actions", "Make Button…").Gesture);
        Assert.Equal(new Avalonia.Input.KeyGesture(Avalonia.Input.Key.S, primary), Item("Actions", "Speedwalk to Path…").Gesture);
        Assert.Equal(new Avalonia.Input.KeyGesture(PlatformInfo.IsMacOS ? Avalonia.Input.Key.Y : Avalonia.Input.Key.H, primary),
            Item("Tools", "Command History…").Gesture);
        // Ctrl-Up and Ctrl-Down: View's items scroll the output one line (the keys are the command line's).
        for (var i = 0; i < 400; i++) vm.Active.Output.Append(new AzMud.Core.Text.StyledLine($"line {i}"));
        Ui.Drain();
        var output = window.ActiveView!.Output.Main;
        Item("View", "Scroll Up One Line").Command!.Execute(null);
        Ui.Drain();
        Assert.True(output.IsScrolledBack);
        Item("View", "Scroll Down One Line").Command!.Execute(null);
        Ui.Drain();
        Assert.False(output.IsScrolledBack);
        window.Close();
    }

    [AvaloniaFact]
    public async Task The_toolbar_has_cMUDs_buttons_and_they_open_what_cMUDs_do()
    {
        using var errors = new BindingErrors();
        await using var h = TransportHarness.Create();
        var tab = await h.ConnectAsync("Toolbar");
        var window = Show(h.ViewModel);
        var toolbar = window.FindControl<StackPanel>("MainToolbar")!;
        string Caption(Control c) => ((StackPanel)((ContentControl)c).Content!).Children.OfType<TextBlock>().Last().Text!;
        var buttons = toolbar.Children.OfType<ContentControl>().ToList();
        Assert.Equal(["Sessions", "Settings", "Library", "Aliases", "Variables", "Paths", "Triggers", "Macros", "Buttons", "Prefs", "Map"],
            buttons.Select(Caption));
        UiShots.Save(window, "main-toolbar.png");

        // Triggers: the package editor on triggers.
        var triggers = (Avalonia.Controls.Button)buttons.Single(b => Caption(b) == "Triggers");
        triggers.Command!.Execute(triggers.CommandParameter);
        Ui.Drain();
        var editor = Assert.Single(h.Windows.SettingsEditors);
        Assert.Equal([SettingKind.Trigger], editor.KindFilters.Where(f => f.IsChecked).Select(f => f.Kind));

        // Map toggles the map panel.
        var map = (ToggleButton)buttons.Single(b => Caption(b) == "Map");
        var shown = h.ViewModel.IsMapperVisible;
        map.IsChecked = !shown;
        Ui.Drain();
        Assert.Equal(!shown, h.ViewModel.IsMapperVisible);

        // Layout › Main Toolbar hides it.
        h.ViewModel.ToggleToolbarCommand.Execute(null);
        Ui.Drain();
        Assert.False(toolbar.IsEffectivelyVisible);
        h.ViewModel.ToggleToolbarCommand.Execute(null);
        window.Close();
        Assert.Empty(errors.Errors);
    }

    [AvaloniaFact]
    public async Task Options_General_Colours_Fonts_and_Sounds_open_their_Preferences_tab_for_the_session()
    {
        await using var h = TransportHarness.Create();
        await h.ConnectAsync("Prefs");
        var window = Show(h.ViewModel);
        var options = Submenu(NativeMenu.GetMenu(window)!, "Options");
        NativeMenuItem Item(string header) => options.Items.OfType<NativeMenuItem>().Single(i => i.Header == header);
        foreach (var (header, page) in new[]
                 {
                     ("General…", "User Interface/Command line"), ("Colours…", "ANSI Colors/Attributes"), ("Fonts…", "Styles/Session"),
                     ("Sounds…", "Sounds/Sounds"),
                 })
        {
            Item(header).Command!.Execute(Item(header).CommandParameter);
            Ui.Drain();
            var prefs = h.Windows.PreferencesShown[^1];
            Assert.Equal(page, prefs.SelectedNode!.Path);
            // cMUD's "Preferences for Module: name": the session's own values.
            Assert.True(prefs.IsSessionScope, header);
            Assert.Equal("Preferences for Prefs", prefs.WindowTitle);
        }
        // The fonts tab has the output font; the sounds page has cMUD's Sounds options.
        Assert.Contains(h.Windows.PreferencesShown[2].VisibleItems, i => i.Definition.Id == "OutputFontName");
        Assert.Contains(h.Windows.PreferencesShown[3].VisibleItems, i => i.Definition.Id == "BeepSound");
        window.Close();
    }

    [AvaloniaFact]
    public void The_title_area_drags_the_window_except_on_its_controls()
    {
        var bar = new Border();
        var panel = new StackPanel();
        var button = new Avalonia.Controls.Button { Content = new TextBlock { Text = "Map" } };
        panel.Children.Add(button);
        bar.Child = panel;
        var window = new Window { Content = bar };
        window.Show();
        Ui.Drain();
        Assert.False(MainWindow.IsOnControl(bar));
        Assert.False(MainWindow.IsOnControl(panel));
        Assert.True(MainWindow.IsOnControl(button));
        Assert.True(MainWindow.IsOnControl(button.Content)); // the caption inside a button
        window.Close();
    }

    [AvaloniaFact]
    public async Task The_Window_menu_lists_the_sessions_numbered_with_the_active_one_checked()
    {
        await using var h = TransportHarness.Create();
        var first = await h.ConnectAsync("Alpha");
        var second = await h.ConnectAsync("Beta");
        var window = Show(h.ViewModel);
        var menu = Submenu(NativeMenu.GetMenu(window)!, "Window");
        NativeMenuItem Entry(string header) => menu.Items.OfType<NativeMenuItem>().Single(i => i.Header == header);
        Assert.True(Entry("2) Beta").IsChecked);
        Assert.False(Entry("1) Alpha").IsChecked);

        Entry("1) Alpha").Command!.Execute(Entry("1) Alpha").CommandParameter);
        Ui.Drain();
        Assert.Same(first, h.ViewModel.Active);
        Assert.True(Entry("1) Alpha").IsChecked);

        await h.ViewModel.CloseSessionCommand.ExecuteAsync(second);
        Ui.Drain();
        Assert.DoesNotContain(menu.Items.OfType<NativeMenuItem>(), i => i.Header == "2) Beta");
        window.Close();
    }

    [AvaloniaFact]
    public async Task View_menu_items_open_the_package_editor_on_one_kind()
    {
        await using var h = TransportHarness.Create();
        var tab = await h.ConnectAsync("Kinds");
        tab.Session!.Profile.Root.Add(new Alias { Name = "a1", Script = "look" });
        tab.Session.Profile.Root.Add(new Trigger { Pattern = "p1", Script = "x" });

        await h.ViewModel.ShowSettingsOfCommand.ExecuteAsync("Trigger");
        var editor = Assert.Single(h.Windows.SettingsEditors);
        Assert.Equal([SettingKind.Trigger], editor.KindFilters.Where(f => f.IsChecked).Select(f => f.Kind));

        await h.ViewModel.ShowSettingsOfCommand.ExecuteAsync("All");
        Assert.False(editor.IsKindFiltered);

        Assert.True(tab.ExecuteUiCommand("Aliases"));
        Assert.Equal([SettingKind.Alias], editor.KindFilters.Where(f => f.IsChecked).Select(f => f.Kind));
    }

    [AvaloniaFact]
    public async Task MENU_runs_menu_bar_items_by_caption_path_and_CMD_knows_more_of_cMUDs_names()
    {
        await using var h = TransportHarness.Create();
        var tab = await h.ConnectAsync("Paths");
        var window = Show(h.ViewModel);
        // #MENU {Actions|Make Button}: the menu bar's item, captions matched regardless of case and "…".
        Assert.True(tab.ExecuteUiCommand("actions|make button"));
        var editor = Assert.Single(h.Windows.SettingsEditors);
        Assert.Equal(SettingKind.Button, editor.Selected!.Kind);
        Assert.True(h.ViewModel.ExecuteMenuPath(["View", "Aliases"]));
        Assert.Equal([SettingKind.Alias], editor.KindFilters.Where(f => f.IsChecked).Select(f => f.Kind));
        Assert.False(h.ViewModel.ExecuteMenuPath(["View", "Nothing Here"]));
        Assert.False(h.ViewModel.ExecuteMenuPath(["View"])); // a submenu is not an item to run
        // cMUD's New... names start a new setting of that kind; EnableTriggers toggles the triggers.
        Assert.True(tab.ExecuteUiCommand("NewTrigger"));
        Assert.Equal(SettingKind.Trigger, editor.Selected!.Kind);
        Assert.True(editor.Selected.IsNew);
        var triggers = tab.TriggersEnabled;
        Assert.True(tab.ExecuteUiCommand("EnableTriggers"));
        Assert.NotEqual(triggers, tab.TriggersEnabled);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Make_Button_and_the_trigger_wizard_start_new_settings_that_need_Save()
    {
        await using var h = TransportHarness.Create();
        var tab = await h.ConnectAsync("Makers");
        await h.ViewModel.MakeButtonCommand.ExecuteAsync(null);
        var editor = Assert.Single(h.Windows.SettingsEditors);
        Assert.Equal(SettingKind.Button, editor.Selected!.Kind);
        Assert.True(editor.Selected.IsNew);

        await h.ViewModel.NewTriggerWizardCommand.ExecuteAsync(null);
        Assert.Equal(SettingKind.Trigger, editor.Selected!.Kind);
        Assert.Equal(EditorTab.Pattern, editor.ActiveTab?.Tab);
        Assert.Empty(tab.Session!.Profile.All<Trigger>());
    }

    [AvaloniaFact]
    public async Task Close_All_closes_every_session_tab()
    {
        await using var h = TransportHarness.Create();
        await h.ConnectAsync("One");
        await h.ConnectAsync("Two");
        await h.ViewModel.CloseAllCommand.ExecuteAsync(null);
        Ui.Drain();
        Assert.DoesNotContain(h.ViewModel.Sessions, s => s.HasSession);
    }

    [AvaloniaFact]
    public async Task Enable_Triggers_turns_trigger_processing_off_and_on()
    {
        await using var h = TransportHarness.Create();
        var tab = await h.ConnectAsync("Trig");
        Assert.True(h.ViewModel.TriggersEnabled);
        h.ViewModel.ToggleTriggersCommand.Execute(null);
        Assert.False(h.ViewModel.TriggersEnabled);
        Assert.True(tab.Client!.Client.Triggers.IgnoreTriggers);
        h.ViewModel.ToggleTriggersCommand.Execute(null);
        Assert.False(tab.Client.Client.Triggers.IgnoreTriggers);
    }

    [AvaloniaFact]
    public async Task Record_Alias_saves_the_commands_sent_under_a_name()
    {
        await using var h = TransportHarness.Create();
        var tab = await h.ConnectAsync("Recorder");
        await tab.RecordAlias();
        foreach (var command in new[] { "get all", "wear all" }) tab.Input.Submit(command);
        await h.WaitSent(tab, "wear all\r\n");

        h.Windows.DialogAnswers.Enqueue("gear");
        await tab.RecordAlias();
        Assert.Contains(h.Windows.Dialogs, d => d.Kind == "prompt" && d.Caption == "Save the alias (get all;wear all) as:");
        var alias = Assert.Single(tab.Session!.Profile.All<Alias>());
        Assert.Equal(("gear", "get all;wear all"), (alias.Name, alias.Script));
    }

    [AvaloniaFact]
    public async Task Speedwalk_to_Path_walks_the_path_picked()
    {
        await using var h = TransportHarness.Create();
        var tab = await h.ConnectAsync("Paths");
        tab.Session!.Profile.Root.Add(new PathSetting { Name = "bank", Speedwalk = "2ne" });
        tab.Session.NotifySettingsChanged();
        h.Windows.DialogAnswers.Enqueue("2ne");
        await tab.SpeedwalkToPath();
        Assert.Contains(h.Windows.Dialogs, d => d.Kind == "walk" && d.Details == "bank=2ne/w2s");
        await h.WaitSent(tab, "e\r\n");
        Assert.Contains("n\r\nn\r\ne\r\n", h.Sent(tab), StringComparison.Ordinal);

        h.Windows.DialogAnswers.Enqueue("se;open gate;up");
        await tab.SpeedwalkToPath();
        await h.WaitSent(tab, "u\r\n");
        Assert.Contains("se\r\nopen gate\r\nu\r\n", h.Sent(tab), StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task Add_Tab_Word_adds_to_the_completion_list()
    {
        await using var h = TransportHarness.Create();
        var tab = await h.ConnectAsync("Tabs");
        h.Windows.DialogAnswers.Enqueue("fireball");
        await tab.AddTabWord();
        Assert.Contains(tab.Session!.Profile.All<TabWord>(), w => w.Name == "fireball");
    }

    [AvaloniaFact]
    public async Task Send_File_To_Server_sends_the_lines_as_they_are()
    {
        await using var h = TransportHarness.Create();
        var tab = await h.ConnectAsync("Sender");
        var file = h.Dir.File("note.txt");
        await File.WriteAllLinesAsync(file, ["first line", "#not a command"]);
        h.Windows.PickResult = file;
        await tab.SendFileToServer();
        await h.WaitSent(tab, "#not a command\r\n");
        Assert.Contains("first line\r\n#not a command\r\n", h.Sent(tab), StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task Execute_Script_runs_a_script_file_in_the_session()
    {
        await using var h = TransportHarness.Create();
        var tab = await h.ConnectAsync("Runner");
        var file = h.Dir.File("setup.txt");
        await File.WriteAllTextAsync(file, "#VAR hp 100\n#SEND {say ready}");
        h.Windows.PickResult = file;
        await tab.ExecuteScriptFile();
        await h.WaitSent(tab, "say ready\r\n");
        Assert.Contains(tab.Session!.Profile.All<Variable>(), v => v.Name == "hp" && v.Value == "100");
    }

    [AvaloniaFact]
    public async Task Command_History_puts_the_command_picked_on_the_command_line()
    {
        await using var h = TransportHarness.Create();
        var tab = await h.ConnectAsync("History");
        tab.Input.Submit("look");
        tab.Input.Submit("score");
        h.Windows.DialogAnswers.Enqueue(new[] { 1 });
        await tab.ShowCommandHistory();
        Assert.Contains(h.Windows.Dialogs, d => d.Kind == "pick" && d.Details == "score|look");
        Assert.Equal("look", tab.Input.Text);
    }

    [AvaloniaFact]
    public async Task Statistics_reports_what_the_session_received_and_sent()
    {
        await using var h = TransportHarness.Create();
        var tab = await h.ConnectAsync("Stats");
        h.ServerSend(tab, "Hello there.\r\nWelcome.\r\n");
        await Ui.WaitUntil(() => TransportHarness.Lines(tab).Contains("Welcome."), what: "the lines");
        tab.Input.Submit("look");
        await h.WaitSent(tab, "look\r\n");

        await h.ViewModel.StatisticsCommand.ExecuteAsync(null);
        var report = Assert.Single(h.Windows.Reports);
        Assert.Equal("Statistics — Stats", report.Title);
        Assert.Contains("Lines received: 2 (0 gagged)", report.Text, StringComparison.Ordinal);
        Assert.Contains("1 commands", report.Text, StringComparison.Ordinal);
        Assert.Contains("Connections:    1", report.Text, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task Spell_Check_replaces_a_misspelt_word_with_the_suggestion_picked()
    {
        await using var h = TransportHarness.Create();
        var tab = await h.ConnectAsync("Speller");
        tab.Input.SetText("say recieve there");
        h.Windows.DialogAnswers.Enqueue(new[] { 0 });
        await tab.SpellCheckCommandLine();
        var pick = Assert.Single(h.Windows.Dialogs, d => d.Kind == "pick");
        Assert.Contains("\"recieve\"", pick.Caption, StringComparison.Ordinal);
        var first = pick.Details.Split('|')[0];
        Assert.Equal($"say {first} there", tab.Input.Text);
    }

    [AvaloniaFact]
    public async Task Clear_Window_blanks_the_screen_but_keeps_the_scrollback()
    {
        await using var h = TransportHarness.Create();
        var tab = await h.ConnectAsync("Clear");
        h.ServerSend(tab, "Keep me.\r\n");
        await Ui.WaitUntil(() => TransportHarness.Lines(tab).Contains("Keep me."), what: "the line");
        tab.TerminalRows = 10;
        tab.ClearWindow();
        var lines = TransportHarness.Lines(tab);
        Assert.Contains("Keep me.", lines);
        Assert.All(lines.TakeLast(10), l => Assert.Equal("", l));
        Assert.True(tab.ExecuteUiCommand("Empty Scrollback"));
        Assert.DoesNotContain("Keep me.", TransportHarness.Lines(tab));
    }

    [AvaloniaFact]
    public async Task Lock_Layout_keeps_every_tool_where_it_is()
    {
        await using var h = TransportHarness.Create();
        var tab = await h.ConnectAsync("Locked");
        h.ViewModel.ToggleLockLayoutCommand.Execute(null);
        Assert.True(h.ViewModel.IsLayoutLocked);
        Assert.True(tab.Layout.IsLocked);
        Assert.False(tab.Layout.Map.CanDrag);
        Assert.False(tab.Layout.Map.CanFloat);
        // A window made while locked is locked too; a new tab starts locked.
        tab.OpenWindow("chat", new Dictionary<string, string>());
        Ui.Drain();
        Assert.False(tab.Layout.Tools.OfType<NamedWindowTool>().Single().CanDrag);
        var other = await h.ConnectAsync("Locked2");
        Assert.True(other.Layout.IsLocked);

        h.ViewModel.ToggleLockLayoutCommand.Execute(null);
        Assert.True(tab.Layout.Map.CanDrag);
        Assert.True(tab.Layout.Tools.OfType<NamedWindowTool>().Single().CanFloat);
    }

    [AvaloniaFact]
    public async Task Without_Auto_save_Layout_only_Save_Session_Layout_saves_it()
    {
        await using var h = TransportHarness.Create();
        var layouts = new MemoryLayoutStore();
        h.ViewModel.Layouts = layouts;
        var profile = h.ViewModel.Library.Add(new Profile { Name = "Saver", Host = "saver.invalid", Port = 4000 });
        var tab = await h.ConnectAsync(profile);
        h.ViewModel.ToggleAutoSaveLayoutCommand.Execute(null);
        Assert.False(h.ViewModel.AutoSaveLayout);

        tab.SaveLayout();
        Assert.Null(layouts.Load(profile));
        h.ViewModel.SaveSessionLayoutCommand.Execute(null);
        Assert.NotNull(layouts.Load(profile));
    }

    [AvaloniaFact]
    public async Task The_logs_start_new_append_toggle_and_close()
    {
        await using var h = TransportHarness.Create();
        var tab = await h.ConnectAsync("Logger");
        var path = h.Dir.File("mine.txt");
        await File.WriteAllTextAsync(path, "old\n");

        h.Windows.SaveResult = path;
        await h.ViewModel.NewLogCommand.ExecuteAsync(null);
        Assert.True(tab.IsLogging);
        Assert.Equal(path, tab.LogPath);
        h.ViewModel.CloseLogCommand.Execute(null);
        Assert.False(tab.IsLogging);
        Assert.DoesNotContain("old", await File.ReadAllTextAsync(path), StringComparison.Ordinal);

        h.Windows.PickResult = path;
        await h.ViewModel.AppendLogCommand.ExecuteAsync(null);
        Assert.Equal(path, tab.LogPath);
        h.ViewModel.CloseLogCommand.Execute(null);

        // File › Log: the default log in the session's log folder.
        h.ViewModel.ToggleDefaultLogCommand.Execute(null);
        Assert.True(tab.IsLogging);
        Assert.StartsWith("Logger-", Path.GetFileName(tab.LogPath), StringComparison.Ordinal);
        h.ViewModel.ToggleDefaultLogCommand.Execute(null);
        Assert.False(tab.IsLogging);
    }

    // ------------------------------------------------------------------ PuTTY

    [Fact]
    public void PuTTY_session_files_are_read_with_their_names_decoded()
    {
        using var dir = new TempDir();
        var sessions = Directory.CreateDirectory(Path.Combine(dir.Path, "sessions")).FullName;
        File.WriteAllLines(Path.Combine(sessions, "My%20MUD"), ["HostName=aardmud.org", "PortNumber=4000", "Protocol=telnet", "UserName=bob"]);
        File.WriteAllLines(Path.Combine(sessions, "Raw%20one"), ["HostName=me@raw.example", "PortNumber=23", "Protocol=raw"]);
        File.WriteAllLines(Path.Combine(sessions, "Server"), ["HostName=ssh.example", "Protocol=ssh"]);
        File.WriteAllLines(Path.Combine(sessions, "Default%20Settings"), ["HostName=", "Protocol=ssh"]);

        var found = PuttySessions.ReadDirectory(sessions);
        Assert.Equal(3, found.Count);
        var mud = Assert.Single(found, s => s.Name == "My MUD");
        Assert.Equal(("aardmud.org", 4000, "telnet", "bob"), (mud.Host, mud.Port, mud.Protocol, mud.User));
        var raw = Assert.Single(found, s => s.Name == "Raw one");
        Assert.Equal(("raw.example", "me"), (raw.Host, raw.User));
        Assert.False(Assert.Single(found, s => s.Name == "Server").IsMudProtocol);
        Assert.Empty(PuttySessions.ReadDirectory(Path.Combine(dir.Path, "missing")));
    }

    [AvaloniaFact]
    public async Task Import_from_PuTTY_adds_the_telnet_sessions_once()
    {
        await using var h = TransportHarness.Create();
        PuttySession[] found =
        [
            new("Aard", "aardmud.org", 4000, "telnet", "bob"),
            new("Box", "ssh.example", 22, "ssh", null),
        ];
        var text = h.ViewModel.ImportPuttySessions(found);
        var profile = Assert.Single(h.ViewModel.Library.Profiles, p => p.Name == "Aard");
        Assert.Equal(("aardmud.org", 4000, "bob"), (profile.Host, profile.Port, profile.Character));
        Assert.DoesNotContain(h.ViewModel.Library.Profiles, p => p.Name == "Box");
        Assert.Contains("Imported 1 session: Aard.", text, StringComparison.Ordinal);
        Assert.Contains("SSH", text, StringComparison.Ordinal);

        Assert.Contains("No new sessions", h.ViewModel.ImportPuttySessions(found), StringComparison.Ordinal);
        Assert.Contains("PuTTY has no saved sessions", h.ViewModel.ImportPuttySessions([]), StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task A_macro_on_a_menu_shortcut_takes_the_key_while_Macros_override_menu_shortcuts_is_on()
    {
        await using var h = TransportHarness.Create();
        var tab = await h.ConnectAsync("Override");
        var window = Show(h.ViewModel);
        var close = AllItems(NativeMenu.GetMenu(window)!).Single(i => i.Header == "Close Window");
        var gesture = close.Gesture!;
        var key = AzMud.App.Input.KeyNames.From(gesture.Key, gesture.KeyModifiers)!;

        // cMUD writes modifiers in any order; the macro still matches the key.
        var parts = key.Split('-');
        tab.Session!.Profile.Root.Add(new Macro { Key = string.Join('-', parts[..^1].Reverse().Append(parts[^1])), Script = "say hi" });
        h.ViewModel.OnMacrosChanged(tab);
        Assert.True(tab.MacroHandler.HasMacro(key));
        Assert.Null(close.Gesture); // the macro gets the key

        h.ViewModel.Prefs.Set("MacroOverride", null, "0");
        Ui.Drain();
        Assert.Equal(gesture, close.Gesture); // the menu keeps it

        h.ViewModel.Prefs.Set("MacroOverride", null, "1");
        tab.Session.Profile.Root.Children.OfType<Macro>().Single().Enabled = false;
        h.ViewModel.OnMacrosChanged(tab);
        Assert.Equal(gesture, close.Gesture); // a disabled macro doesn't take it
        window.Close();
    }
}
