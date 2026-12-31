using AzMud.App.Controls;
using AzMud.App.Scripting;
using AzMud.App.Spelling;
using AzMud.App.Tests.Support;
using AzMud.App.ViewModels;
using AzMud.App.Views;
using AzMud.Core.Model;
using AzMud.Import.Xml;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;

namespace AzMud.App.Tests;

/// <summary>
/// The package editor's menu bar, laid out as cMUD's Package Editor menus (File, Edit, View, Editor, Help), and the
/// commands it gained: settings as XML (copy, cut, paste, import, export), Enabled, new windows and modules, the package
/// properties, the toolbars and panels, the Show kinds, Show only this class, sorting, Auto Update, the script tools
/// (load, save, reformat, spelling, execute, find) and the script editors' switches. None of them saves anything.
/// </summary>
public class PackageEditorMenuTests
{
    private sealed class Rig
    {
        public Rig(SettingsEditorOptions? options = null, params SettingItem[] items)
        {
            Profile = new Profile { Name = "Menus" };
            foreach (var item in items) Profile.Root.Add(item);
            Editor = new SettingsEditorViewModel(Profile, Changes.Add, () => Saves++, options);
            Editor.SetClipboardText = text =>
            {
                Clipboard = text;
                return Task.CompletedTask;
            };
            Editor.GetClipboardText = () => Task.FromResult(Clipboard);
        }

        public Profile Profile { get; }
        public SettingsEditorViewModel Editor { get; }
        public List<SettingItem?> Changes { get; } = [];
        public int Saves { get; private set; }
        public string? Clipboard { get; set; }

        public SettingNodeViewModel Select(string label)
        {
            var node = Editor.AllNodes().Single(n => n.Label == label);
            Editor.Selected = node;
            return node;
        }
    }

    private static ClassFolder Folder(string name, int priority, params SettingItem[] items)
    {
        var folder = new ClassFolder { Name = name, Priority = priority };
        foreach (var item in items) folder.Add(item);
        return folder;
    }

    private static (SettingsEditorWindow Window, SettingsEditorViewModel Editor) Open(SettingsEditorViewModel editor)
    {
        var window = new SettingsEditorWindow { DataContext = editor, Width = 1100, Height = 720 };
        window.Show();
        Ui.Drain();
        return (window, editor);
    }

    private static NativeMenu Submenu(NativeMenu menu, string header) =>
        menu.Items.OfType<NativeMenuItem>().Single(i => i.Header == header).Menu!;

    private static IEnumerable<NativeMenuItem> AllItems(NativeMenu menu) =>
        menu.Items.OfType<NativeMenuItem>().Where(i => i is not NativeMenuItemSeparator).SelectMany(i => i.Menu is { } sub ? AllItems(sub).Prepend(i) : [i]);

    // Hidden items (Ask Claude… without Claude Code) are not part of the menu the user sees.
    private static List<string?> Headers(NativeMenu menu) => menu.Items.OfType<NativeMenuItem>().Where(i => i is not NativeMenuItemSeparator && i.IsVisible).Select(i => i.Header).ToList();

    private static NativeMenuItem Find(NativeMenu bar, params string[] path)
    {
        var menu = bar;
        for (var i = 0; i < path.Length - 1; i++) menu = Submenu(menu, path[i]);
        return menu.Items.OfType<NativeMenuItem>().Single(i => i.Header == path[^1]);
    }

    private static void Run(NativeMenuItem item)
    {
        Assert.True(item.Command!.CanExecute(item.CommandParameter), $"{item.Header} is disabled");
        item.Command.Execute(item.CommandParameter);
        Ui.Drain();
    }

    // ------------------------------------------------------------------ the menus

    [AvaloniaFact]
    public void The_menu_bar_has_cMUDs_Package_Editor_menus_and_every_item_does_something()
    {
        var rig = new Rig(null, new Alias { Name = "eb", Script = "eat bread" });
        var (window, _) = Open(rig.Editor);
        var bar = NativeMenu.GetMenu(window)!;
        Assert.Equal(["File", "Edit", "View", "Editor", "Help"], Headers(bar));
        Assert.All(AllItems(bar), i => Assert.True(i.Command is not null || i.Menu is not null, $"{i.Header} does nothing"));

        Assert.Equal(["New Package…", "Open…", "Save", "Save Package As…", "Remove Package", "Import XML…", "Export XML (All)…", "Compatibility Report", "Close"],
            Headers(Submenu(bar, "File")));
        Assert.Equal(["Undo", "Redo", "Cut", "Copy", "Paste", "Insert Colour…", "Enabled", "Export Selection to XML…", "New", "Delete Setting", "Package Properties…"], Headers(Submenu(bar, "Edit")));
        var newMenu = Headers(Submenu(Submenu(bar, "Edit"), "New"));
        foreach (var header in new[] { "New class", "New Alias", "New Variable", "New Function", "New Path", "New Trigger", "New Button", "New Menu",
                     "New Statusbar", "New Event", "New Direction", "New Window", "New Module", "New Map Module" })
            Assert.Contains(header, newMenu);
        var view = Headers(Submenu(bar, "View"));
        foreach (var header in new[] { "Find", "Group by class", "Toolbars", "Panels", "Show", "Sort by Name", "Sort by Priority", "Use script wizard",
                     "Show hidden classes", "Show default packages", "Show options panels", "Show advanced tabs", "Auto Update", "Restore default layout", "Refresh" })
            Assert.Contains(header, view);
        Assert.Equal(["Filter", "Main Toolbar", "Search", "Packages", "Save Change"], Headers(Submenu(Submenu(bar, "View"), "Toolbars")));
        Assert.Equal(["Tree panel", "Editor panel"], Headers(Submenu(Submenu(bar, "View"), "Panels")));
        var show = Headers(Submenu(Submenu(bar, "View"), "Show"));
        foreach (var header in new[] { "All", "Show only this class", "Classes", "Aliases", "Variables", "Functions", "Paths", "Triggers", "Macros", "Buttons",
                     "Menus", "Status Lines", "Directions", "Locations" })
            Assert.Contains(header, show);
        var editorMenu = Headers(Submenu(bar, "Editor"));
        foreach (var header in new[] { "Load script from file…", "Save script to file…", "Reformat script", "Check syntax", "Check spelling…", "Execute script",
                     "Find…", "Find Again", "Replace…", "Auto spell checking", "Syntax Highlighting", "Show code completion", "Show syntax tips",
                     "Show line numbers", "Show folding", "Word wrap" })
            Assert.Contains(header, editorMenu);
        Assert.Equal(["Contents", "Getting Started", "Package Editor"], Headers(Submenu(bar, "Help")));

        // Items azMUD does not have are left out rather than shown disabled.
        var all = AllItems(bar).Select(i => i.Header).ToList();
        foreach (var missing in new[] { "View Package", "New child setting", "Reset Priorities", "Options", "Customize", "Show dock panels", "Class panel",
                     "Styles", "Refresh Script" })
            Assert.DoesNotContain(missing, all);

        // Delete Setting has no shortcut (the Delete key belongs to the text boxes), and no item uses an F-key (cMUD's
        // F3–F11 are the window's: as menu key equivalents macOS would take them from a macro's key box).
        Assert.Null(Find(bar, "Edit", "Delete Setting").Gesture);
        Assert.All(AllItems(bar), i => Assert.False(i.Gesture?.Key is >= Avalonia.Input.Key.F1 and <= Avalonia.Input.Key.F24, $"{i.Header} uses an F-key"));
        window.Close();
    }

    [AvaloniaFact]
    public void Switches_are_check_boxes_and_choices_are_radio_items()
    {
        var rig = new Rig(null, new Alias { Name = "eb", Script = "eat bread" });
        var (window, _) = Open(rig.Editor);
        var bar = NativeMenu.GetMenu(window)!;
        string[][] toggles =
        [
            ["Edit", "Enabled"], ["View", "Group by class"], ["View", "Show", "Show only this class"], ["View", "Use script wizard"],
            ["View", "Show hidden classes"], ["View", "Show options panels"], ["View", "Show advanced tabs"], ["View", "Auto Update"],
            ["Editor", "Auto spell checking"], ["Editor", "Syntax Highlighting"], ["Editor", "Show code completion"], ["Editor", "Show syntax tips"],
            ["Editor", "Show line numbers"], ["Editor", "Show folding"], ["Editor", "Word wrap"],
        ];
        foreach (var path in toggles) Assert.Equal(MenuItemToggleType.CheckBox, Find(bar, path).ToggleType);
        Assert.All(Submenu(Submenu(bar, "View"), "Toolbars").Items.OfType<NativeMenuItem>(), i => Assert.Equal(MenuItemToggleType.CheckBox, i.ToggleType));
        Assert.All(Submenu(Submenu(bar, "View"), "Panels").Items.OfType<NativeMenuItem>(), i => Assert.Equal(MenuItemToggleType.CheckBox, i.ToggleType));
        string[][] choices = [["View", "Sort by Name"], ["View", "Sort by Priority"], ["View", "Show", "All"], ["View", "Show", "Aliases"], ["View", "Show", "Status Lines"]];
        foreach (var path in choices) Assert.Equal(MenuItemToggleType.Radio, Find(bar, path).ToggleType);
        // Commands are plain items.
        Assert.Equal(MenuItemToggleType.None, Find(bar, "File", "Save").ToggleType);
        Assert.Equal(MenuItemToggleType.None, Find(bar, "View", "Refresh").ToggleType);

        // The marks follow the view model, including changes made elsewhere (the toolbar, the filter bar).
        rig.Editor.SortOrder = TreeSortOrder.Priority;
        rig.Editor.EditorSettings.WordWrap = true;
        rig.Editor.ShowOnly(SettingKind.Alias);
        Assert.True(Find(bar, "View", "Sort by Priority").IsChecked);
        Assert.False(Find(bar, "View", "Sort by Name").IsChecked);
        Assert.True(Find(bar, "Editor", "Word wrap").IsChecked);
        Assert.True(Find(bar, "View", "Show", "Aliases").IsChecked);
        Assert.False(Find(bar, "View", "Show", "All").IsChecked);
        window.Close();
    }

    [AvaloniaFact]
    public void Check_marks_follow_the_editor()
    {
        var rig = new Rig(null, new Alias { Name = "eb", Script = "eat bread" }, new Trigger { Pattern = "hungry", Script = "eat" });
        var (window, editor) = Open(rig.Editor);
        var bar = NativeMenu.GetMenu(window)!;
        rig.Select("eb");
        Assert.True(Find(bar, "Edit", "Enabled").IsChecked);
        Assert.True(Find(bar, "View", "Show", "All").IsChecked);
        Assert.True(Find(bar, "View", "Group by class").IsChecked);

        Run(Find(bar, "View", "Show", "Triggers"));
        Assert.Equal([SettingKind.Trigger], editor.KindFilters.Where(f => f.IsChecked).Select(f => f.Kind));
        Assert.True(Find(bar, "View", "Show", "Triggers").IsChecked);
        Assert.False(Find(bar, "View", "Show", "All").IsChecked);
        Run(Find(bar, "View", "Show", "All"));
        Assert.False(editor.IsKindFiltered);

        Run(Find(bar, "View", "Group by class"));
        Assert.False(editor.ShowClassFolders);
        Assert.False(Find(bar, "View", "Group by class").IsChecked);
        Run(Find(bar, "View", "Show hidden classes"));
        Assert.True(editor.ShowHidden);
        Assert.True(Find(bar, "View", "Show hidden classes").IsChecked);
        window.Close();
    }

    // ------------------------------------------------------------------ Edit

    [AvaloniaFact]
    public void Enabled_switches_the_selected_setting_as_an_unsaved_edit()
    {
        var alias = new Alias { Name = "eb", Script = "eat bread" };
        var rig = new Rig(null, alias);
        var node = rig.Select("eb");
        rig.Editor.ToggleEnabledCommand.Execute(null);
        Assert.False(node.Enabled);
        Assert.True(alias.Enabled);
        Assert.True(rig.Editor.IsDirty);
        rig.Editor.Save();
        Assert.False(alias.Enabled);
        Assert.Equal([alias], rig.Changes);
    }

    [AvaloniaFact]
    public async Task Copy_and_paste_put_settings_on_the_clipboard_as_XML_and_back_as_new_settings()
    {
        var alias = new Alias { Name = "eb", Script = "eat bread" };
        var rig = new Rig(null, Folder("Food", 0, alias));
        rig.Select("eb");
        await rig.Editor.CopySettingCommand.ExecuteAsync(null);
        Assert.Contains("<alias name=\"eb\"", rig.Clipboard);

        await rig.Editor.PasteSettingCommand.ExecuteAsync(null);
        var pasted = rig.Editor.Selected!;
        Assert.True(pasted.IsNew);
        Assert.Equal("eb", pasted.Label);
        Assert.Equal("Food", pasted.Parent!.Label);
        Assert.Single(rig.Profile.All<Alias>()); // nothing reaches the live settings before Save
        rig.Editor.Save();
        Assert.Equal(2, rig.Profile.All<Alias>().Count());
        Assert.All(rig.Profile.All<Alias>(), a => Assert.Equal("eat bread", a.Script));

        rig.Clipboard = "just some text";
        await rig.Editor.PasteSettingCommand.ExecuteAsync(null);
        Assert.Contains("No settings", rig.Editor.StatusText);
        Assert.False(rig.Editor.IsDirty);
    }

    [AvaloniaFact]
    public async Task Cut_copies_the_setting_and_deletes_it_on_Save()
    {
        var rig = new Rig(null, new Alias { Name = "eb", Script = "eat bread" }, new Alias { Name = "dr", Script = "drink" });
        rig.Select("eb");
        await rig.Editor.CutSettingCommand.ExecuteAsync(null);
        Assert.Contains("<alias name=\"eb\"", rig.Clipboard);
        Assert.DoesNotContain(rig.Editor.AllNodes(), n => n.Label == "eb");
        Assert.Equal(2, rig.Profile.All<Alias>().Count());
        rig.Editor.Save();
        Assert.Equal("dr", Assert.Single(rig.Profile.All<Alias>()).Name);
    }

    [AvaloniaFact]
    public async Task Cut_Copy_and_Paste_act_on_the_focused_text_else_on_the_selected_setting()
    {
        var rig = new Rig(null, new Alias { Name = "eb", Script = "eat bread" });
        var (window, editor) = Open(rig.Editor);
        editor.SetClipboardText = text =>
        {
            rig.Clipboard = text;
            return Task.CompletedTask;
        };
        rig.Select("eb");
        window.FindControl<ListBox>("Tree")!.Focus();
        await window.CopyAsync();
        Assert.Contains("<alias name=\"eb\"", rig.Clipboard);

        // In a text box the text is copied (the setting is not).
        rig.Clipboard = null;
        var search = window.FindControl<TextBox>("SearchBox")!;
        search.Text = "bread";
        search.Focus();
        search.SelectAll();
        await window.CopyAsync();
        Assert.Null(rig.Clipboard);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Import_XML_and_the_exports_read_and_write_cMUD_XML_files()
    {
        using var dir = new TempDir();
        var rig = new Rig(null, Folder("Food", 0, new Alias { Name = "eb", Script = "eat bread" }),
            new Trigger { Pattern = "hungry", Script = "eb" });
        var editor = rig.Editor;
        var saved = new List<string>();
        editor.PickSaveFile = (_, name, _) =>
        {
            saved.Add(name);
            return Task.FromResult<string?>(dir.File(name));
        };

        // Export Selection to XML: the selected setting.
        rig.Select("hungry");
        await editor.ExportSelectionXmlCommand.ExecuteAsync(null);
        var one = CmudXmlReader.ReadFile(dir.File(saved[^1])).Profile;
        Assert.Equal("hungry", Assert.Single(one.All<Trigger>()).Pattern);
        Assert.Empty(one.All<Alias>());

        // Export XML (All) and Save Package As: the whole tab, whatever is selected.
        rig.Select("Food");
        await editor.ExportAllXmlCommand.ExecuteAsync(null);
        Assert.Equal("Menus.xml", saved[^1]);
        var all = CmudXmlReader.ReadFile(dir.File("Menus.xml")).Profile;
        Assert.Single(all.All<Alias>());
        Assert.Single(all.All<Trigger>());
        await editor.SavePackageAsCommand.ExecuteAsync(null);
        Assert.Equal("Menus.pkg", saved[^1]);
        Assert.Equal(2, AzMud.Import.SettingsImporter.Import(dir.File("Menus.pkg")).Profile.Root.Descendants().Count(i => i.Kind != SettingKind.Class));

        // Import XML: the file's settings become new settings in the selected class.
        editor.PickFile = (_, _) => Task.FromResult<string?>(dir.File("Menus.xml"));
        rig.Select("eb");
        await editor.ImportXmlCommand.ExecuteAsync(null);
        Assert.Contains("added from Menus.xml", editor.StatusText);
        Assert.Single(rig.Profile.All<Alias>());
        editor.Save();
        Assert.Equal(2, rig.Profile.All<Trigger>().Count());
        Assert.Contains(rig.Profile.All<ClassFolder>(), c => c.Name == "Food" && c.Children.OfType<ClassFolder>().Any(f => f.Name == "Food"));
    }

    [AvaloniaFact]
    public void New_Window_Module_and_Map_Module_add_top_level_objects_with_tabs_of_their_own()
    {
        var rig = new Rig(null, new Alias { Name = "eb", Script = "eat bread" });
        var editor = rig.Editor;
        editor.SelectedPackage = editor.Packages.Single(p => p.Kind == PackageTabKind.Session);
        foreach (var (type, kind) in new[] { (ClassObjectType.Window, "Window"), (ClassObjectType.Module, "Module"), (ClassObjectType.Map, "Map object") })
        {
            editor.AddObjectCommand.Execute(type);
            var node = Assert.IsType<ClassNodeViewModel>(editor.Selected);
            Assert.Null(node.Parent);
            Assert.Equal(kind, node.KindName);
            Assert.Same(node, editor.SelectedPackage!.Node);
        }
        Assert.Empty(rig.Profile.Root.Children.OfType<ClassFolder>());
        editor.Save();
        Assert.Equal([ClassObjectType.Window, ClassObjectType.Module, ClassObjectType.Map], rig.Profile.Root.Children.OfType<ClassFolder>().Select(c => c.ObjectType));
    }

    [AvaloniaFact]
    public void Package_Properties_describe_the_package_tab()
    {
        var rig = new Rig(null, Folder("Food", 0, new Alias { Name = "eb" }, new Alias { Name = "dr" }));
        rig.Editor.SelectedPackage = rig.Editor.Packages.Single(p => p.Kind == PackageTabKind.Session);
        var text = rig.Editor.PackageProperties();
        Assert.Contains("Package: Menus", text);
        Assert.Contains("the session's own settings", text);
        Assert.Contains("2 settings in 1 classes", text);
    }

    // ------------------------------------------------------------------ View

    [AvaloniaFact]
    public void Toolbars_and_panels_can_be_hidden_and_the_default_layout_restored()
    {
        var rig = new Rig(null, new Alias { Name = "eb", Script = "eat bread" });
        var (window, editor) = Open(rig.Editor);
        var bar = NativeMenu.GetMenu(window)!;
        var search = window.FindControl<TextBox>("SearchBox")!;
        Assert.True(search.IsEffectivelyVisible);
        Run(Find(bar, "View", "Toolbars", "Search"));
        Assert.False(search.IsEffectivelyVisible);
        Run(Find(bar, "View", "Toolbars", "Filter"));
        Assert.False(editor.ShowFilterToolbar);

        Run(Find(bar, "View", "Panels", "Tree panel"));
        Assert.Equal(0, window.TreeColumnWidth.Value);
        Assert.False(window.FindControl<ListBox>("Tree")!.IsEffectivelyVisible);

        Run(Find(bar, "View", "Restore default layout"));
        Assert.True(search.IsEffectivelyVisible);
        Assert.True(editor.ShowFilterToolbar);
        Assert.Equal(310, window.TreeColumnWidth.Value);
        window.Close();
    }

    [AvaloniaFact]
    public void Show_only_this_class_roots_the_tree_at_the_selected_setting_s_class()
    {
        var rig = new Rig(null, Folder("Food", 0, new Alias { Name = "eb" }), new Alias { Name = "dr" });
        var editor = rig.Editor;
        var eb = rig.Select("eb");
        editor.ToggleShowOnlyThisClassCommand.Execute(null);
        Assert.Equal("Food", editor.CurrentClass!.Label);
        Assert.Equal(["eb"], editor.TreeRoots.Select(n => n.Label));
        Assert.Same(eb, editor.Selected);
        editor.ToggleShowOnlyThisClassCommand.Execute(null);
        Assert.Null(editor.CurrentClass);
        Assert.Equal(["Food", "dr"], editor.TreeRoots.Select(n => n.Label));
    }

    [AvaloniaFact]
    public void Sort_by_Name_and_by_Priority_order_the_tree_but_not_the_settings()
    {
        var rig = new Rig(null,
            new Alias { Name = "zeta", Priority = 10 },
            Folder("Food", 30, new Alias { Name = "yb", Priority = 5 }, new Alias { Name = "ab", Priority = 1 }),
            new Alias { Name = "alpha", Priority = 20 });
        var (window, editor) = Open(rig.Editor);
        var zeta = rig.Select("zeta");
        var food = (ClassNodeViewModel)editor.AllNodes().Single(n => n.Label == "Food");

        editor.SortByCommand.Execute(TreeSortOrder.Name);
        Ui.Drain();
        Assert.Equal(["Food", "alpha", "zeta"], editor.TreeRoots.Select(n => n.Label));
        Assert.Equal(["ab", "yb"], food.TreeChildren!.Select(n => n.Label));
        Assert.Same(zeta, editor.Selected);

        // A setting added while sorted takes its place.
        editor.Add(SettingKind.Alias);
        ((AliasNodeViewModel)editor.Selected!).Name = "beta";
        editor.ApplyFilter();
        Assert.Equal(["Food", "alpha", "beta", "zeta"], editor.TreeRoots.Select(n => n.Label));

        editor.SortByCommand.Execute(TreeSortOrder.Priority);
        Ui.Drain();
        Assert.Equal(["beta", "zeta", "alpha", "Food"], editor.TreeRoots.Select(n => n.Label));
        Assert.Equal(["ab", "yb"], food.TreeChildren!.Select(n => n.Label));

        // Choosing the checked order again: the settings' own order, which never changed.
        editor.SortByCommand.Execute(TreeSortOrder.Priority);
        Assert.Equal(TreeSortOrder.None, editor.SortOrder);
        Assert.Equal(["zeta", "beta", "Food", "alpha"], editor.TreeRoots.Select(n => n.Label));
        Assert.Equal(["yb", "ab"], food.TreeChildren!.Select(n => n.Label));
        Assert.Equal(["zeta", "Food", "alpha"], rig.Profile.Root.Children.Select(c => c.Name));
        window.Close();
    }

    [AvaloniaFact]
    public void The_sort_order_is_the_one_kept_and_a_new_choice_is_saved()
    {
        TreeSortOrder? saved = null;
        var rig = new Rig(new SettingsEditorOptions { SortOrder = TreeSortOrder.Name, SaveSortOrder = o => saved = o },
            new Alias { Name = "zeta" }, new Alias { Name = "alpha" });
        Assert.Equal(["alpha", "zeta"], rig.Editor.TreeRoots.Select(n => n.Label));
        Assert.Null(saved);
        rig.Editor.SortByCommand.Execute(TreeSortOrder.Name);
        Assert.Equal(TreeSortOrder.None, saved);
        Assert.Equal(["zeta", "alpha"], rig.Editor.TreeRoots.Select(n => n.Label));
    }

    [AvaloniaFact]
    public void A_class_collapsed_while_filtering_stays_collapsed_when_the_settings_change()
    {
        var rig = new Rig(null, Folder("Food", 0, new Alias { Name = "eb" }), new Alias { Name = "dr" });
        var food = rig.Editor.AllNodes().Single(n => n.Label == "Food");
        food.IsExpanded = false;
        rig.Editor.SearchText = "eb";
        Assert.True(food.IsExpanded); // a new search shows what it finds
        food.IsExpanded = false;
        rig.Editor.Sync();
        rig.Editor.ApplyFilter();
        Assert.False(food.IsExpanded);
        rig.Editor.SearchText = "e";
        Assert.True(food.IsExpanded);
    }

    [AvaloniaFact]
    public void Use_script_wizard_and_Show_advanced_tabs_switch_the_editor_panel()
    {
        var hide = false;
        var rig = new Rig(new SettingsEditorOptions { GetHideWizard = () => hide, SetHideWizard = v => hide = v },
            new Alias { Name = "eb", Script = "eat bread" });
        var editor = rig.Editor;
        Assert.True(editor.UseScriptWizard);
        editor.ToggleScriptWizardCommand.Execute(null);
        Assert.True(hide);
        Assert.False(editor.UseScriptWizard);

        rig.Select("eb");
        Assert.Contains(editor.AvailableTabs, t => t.Tab == EditorTab.Xml);
        editor.ToggleAdvancedTabsCommand.Execute(null);
        Assert.Equal([EditorTab.Script, EditorTab.Wizard], editor.AvailableTabs.Select(t => t.Tab));
        editor.ToggleAdvancedTabsCommand.Execute(null);
        Assert.Contains(editor.AvailableTabs, t => t.Tab == EditorTab.Compiled);
    }

    [AvaloniaFact]
    public async Task With_Auto_Update_off_outside_changes_wait_for_Refresh()
    {
        var rig = new Rig(new SettingsEditorOptions { LiveRefreshInterval = TimeSpan.FromMilliseconds(5) }, new Alias { Name = "eb", Script = "eat bread" });
        var editor = rig.Editor;
        editor.ToggleAutoUpdateCommand.Execute(null);
        Assert.False(editor.AutoUpdate);
        rig.Profile.Root.Add(new Alias { Name = "dr", Script = "drink" });
        editor.QueueExternalChange(null);
        await Task.Delay(60);
        Ui.Drain();
        Assert.DoesNotContain(editor.AllNodes(), n => n.Label == "dr");

        editor.RefreshCommand.Execute(null);
        Assert.Contains(editor.AllNodes(), n => n.Label == "dr");

        // Switching it on again takes in what waited.
        rig.Profile.Root.Add(new Alias { Name = "sl", Script = "sleep" });
        editor.QueueExternalChange(null);
        editor.ToggleAutoUpdateCommand.Execute(null);
        Assert.Contains(editor.AllNodes(), n => n.Label == "sl");
        Assert.False(editor.IsDirty);
    }

    // ------------------------------------------------------------------ Editor

    [AvaloniaFact]
    public void Load_and_save_the_script_from_and_to_files()
    {
        using var dir = new TempDir();
        var alias = new Alias { Name = "eb", Script = "eat bread" };
        var rig = new Rig(null, alias);
        var node = (AliasNodeViewModel)rig.Select("eb");
        File.WriteAllText(dir.File("eat.lua"), "zs.send(\"eat bread\")\r\n");
        Assert.True(rig.Editor.LoadScriptFrom(dir.File("eat.lua")));
        Assert.Equal("zs.send(\"eat bread\")\n", node.Script);
        Assert.Equal(ScriptLanguage.Lua, node.Language);
        Assert.Equal("eat bread", alias.Script); // a draft
        Assert.True(rig.Editor.SaveScriptTo(dir.File("out.lua")));
        Assert.Equal("zs.send(\"eat bread\")\n", File.ReadAllText(dir.File("out.lua")));

        rig.Editor.Selected = null;
        Assert.False(rig.Editor.LoadScriptFromFileCommand.CanExecute(null));
    }

    [AvaloniaFact]
    public void Reformat_script_lays_the_script_out_as_indented_lines()
    {
        var rig = new Rig(null, new Alias { Name = "eb", Script = "#if (@hungry) {eat bread;drink water} {#say not hungry}" });
        var node = (AliasNodeViewModel)rig.Select("eb");
        rig.Editor.ReformatScriptCommand.Execute(null);
        Assert.Equal("#if (@hungry) {\n  eat bread\n  drink water\n} {\n  #say not hungry\n}", node.Script);
        Assert.True(rig.Editor.IsDirty);

        node.Script = "#if (@hungry {eat";
        rig.Editor.ReformatScriptCommand.Execute(null);
        Assert.Equal("#if (@hungry {eat", node.Script);
        Assert.Contains("syntax errors", rig.Editor.StatusText);
    }

    [AvaloniaTheory]
    [InlineData("look;score", "look\nscore")]
    [InlineData("#forall @list {#show %i;#if (%i = 2) {#say two}}", "#forall @list {\n  #show %i\n  #if (%i = 2) {\n    #say two\n  }\n}")]
    [InlineData("#if (@a) {one}\n#else {two;three}", "#if (@a) {\n  one\n}\n#else {\n  two\n  three\n}")]
    [InlineData("// greet\nwave;smile", "// greet\nwave\nsmile")]
    [InlineData("#var list {a|b|c};#tr {You get (%d) coins} {split %1;#say %1}",
        "#var list {a|b|c}\n#tr {You get (%d) coins} {\n  split %1\n  #say %1\n}")]
    [InlineData("#say {hello;world}", "#say {hello;world}")]
    public void The_formatter_indents_script_blocks_and_keeps_everything_else(string script, string expected) =>
        Assert.Equal(expected, ScriptFormatter.Format(script));

    [AvaloniaFact]
    public void The_formatter_leaves_scripts_with_errors_alone() => Assert.Null(ScriptFormatter.Format("#if (@a) {b"));

    [AvaloniaTheory]
    // ppSpaceBefore (on by default, as zMUD's) and off
    [InlineData("#show %concat(a,%upper(b))", "", "#show %concat( a, %upper( b))")]
    [InlineData("#show %concat( a, b)", "space-", "#show %concat(a,b)")]
    // ppCapCom, ppExpandCom (the #ELSE of an #IF too), ppLowerFunc
    [InlineData("#if (@a) {#sh %LEN(x)}\n#else {#sh no}", "cap", "#IF (@a) {\n  #SH %LEN( x)\n}\n#ELSE {\n  #SH no\n}")]
    [InlineData("#tr {x} {#sh hi}", "expand", "#trigger {x} {\n  #show hi\n}")]
    [InlineData("#tr {x} {#sh hi}", "expand cap", "#TRIGGER {x} {\n  #SHOW hi\n}")]
    [InlineData("say %UPPER(a)", "lower", "say %upper( a)")]
    // ppAlignBlock off: the } indented with the block; ppSingleBlock: one command stays on the line; ppIndent
    [InlineData("#if (@a) {one;two} {three}", "align-", "#if (@a) {\n  one\n  two\n  } {\n  three\n  }")]
    [InlineData("#if (@a) {#say hi} {one;two}", "single", "#if (@a) {#say hi} {\n  one\n  two\n}")]
    [InlineData("#if (@a) {#if (@b) {x}}", "single", "#if (@a) {\n  #if (@b) {x}\n}")]
    [InlineData("#if (@a) {one;two}", "indent4", "#if (@a) {\n    one\n    two\n}")]
    // Patterns keep their spelling whatever the options.
    [InlineData("#tr {%W(%d) %Upper(x)} {#show %Upper(x)}", "lower", "#tr {%W(%d) %Upper(x)} {\n  #show %upper( x)\n}")]
    public void The_formatter_applies_the_pretty_printing_options(string script, string options, string expected)
    {
        var words = options.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var o = new ScriptFormatOptions
        {
            SpaceBeforeArguments = !words.Contains("space-"),
            CapitalizeCommands = words.Contains("cap"),
            ExpandCommands = words.Contains("expand"),
            LowercaseFunctions = words.Contains("lower"),
            AlignBlocks = !words.Contains("align-"),
            SingleLineBlocks = words.Contains("single"),
            Indent = words.Contains("indent4") ? 4 : 2,
        };
        Assert.Equal(expected, ScriptFormatter.Format(script, o));
    }

    [AvaloniaFact]
    public void Reformat_script_uses_the_pretty_printing_preferences()
    {
        var options = new ScriptFormatOptions { CapitalizeCommands = true, Indent = 3 };
        var rig = new Rig(new SettingsEditorOptions { FormatOptions = () => options }, new Alias { Name = "eb", Script = "#if (@hungry) {eat bread}" });
        var node = (AliasNodeViewModel)rig.Select("eb");
        rig.Editor.ReformatScriptCommand.Execute(null);
        Assert.Equal("#IF (@hungry) {\n   eat bread\n}", node.Script);
    }

    private sealed class FakeSpelling : ISpellChecker
    {
        public string Name => "fake";
        public bool Check(string word) => word != "teh" && word != "wrold";
        public IReadOnlyList<string> Suggest(string word) => word == "teh" ? ["the", "tea"] : ["world"];
        public void Learn(string word) { }
        public void Ignore(string word) { }
    }

    [AvaloniaFact]
    public async Task Check_spelling_offers_the_suggestions_for_each_misspelled_word()
    {
        var rig = new Rig(new SettingsEditorOptions { SpellChecker = () => new FakeSpelling() }, new Alias { Name = "eb", Script = "#say \"teh wrold\"" });
        var node = (AliasNodeViewModel)rig.Select("eb");
        var asked = new List<string>();
        var answers = new Queue<int?>([2, 0]); // wrold: (Ignore); teh: the
        rig.Editor.Pick = (question, items) =>
        {
            asked.Add(question + " " + string.Join("|", items));
            return Task.FromResult(answers.Dequeue());
        };
        await rig.Editor.CheckSpellingCommand.ExecuteAsync(null);
        Assert.Equal(["\"wrold\" is not in the dictionary. Replace it with: world|(Ignore)", "\"teh\" is not in the dictionary. Replace it with: the|tea|(Ignore)"], asked);
        Assert.Equal("#say \"the wrold\"", node.Script);
        Assert.Contains("1 word replaced", rig.Editor.StatusText);
    }

    [AvaloniaFact]
    public void Execute_script_runs_the_script_as_edited()
    {
        var ran = new List<(string, ScriptLanguage)>();
        var rig = new Rig(new SettingsEditorOptions { RunScript = (code, language) => ran.Add((code, language)) }, new Alias { Name = "eb", Script = "eat bread" });
        var node = (AliasNodeViewModel)rig.Select("eb");
        node.Script = "eat cake";
        rig.Editor.ExecuteScriptCommand.Execute(null);
        Assert.Equal([("eat cake", ScriptLanguage.ZScript)], ran);
        Assert.Equal("eat bread", ((Alias)node.Model).Script);
    }

    [AvaloniaFact]
    public void The_Editor_menu_switches_apply_to_the_script_editors()
    {
        var rig = new Rig(null, new Alias { Name = "eb", Script = "#if (@a) {\n  eat\n}\n" });
        rig.Select("eb");
        var (window, editor) = Open(rig.Editor);
        var bar = NativeMenu.GetMenu(window)!;
        var script = window.GetVisualDescendants().OfType<ScriptEditor>().First(e => e.IsEffectivelyVisible);
        script.RefreshFoldings();
        Assert.True(script.LineNumbersShown);
        Assert.False(script.WrapsWords);
        Assert.True(script.IsHighlighted);
        Assert.NotEmpty(script.Foldings);
        Assert.True(script.IndentGuidesShown);

        Run(Find(bar, "Editor", "Show line numbers"));
        Run(Find(bar, "Editor", "Word wrap"));
        Run(Find(bar, "Editor", "Syntax Highlighting"));
        Run(Find(bar, "Editor", "Show folding"));
        Assert.False(script.LineNumbersShown);
        Assert.True(script.WrapsWords);
        Assert.False(script.IsHighlighted);
        Assert.Empty(script.Foldings);
        Assert.False(script.IndentGuidesShown); // they go with the folding
        Assert.False(Find(bar, "Editor", "Show line numbers").IsChecked);
        Assert.True(Find(bar, "Editor", "Word wrap").IsChecked);

        // Find, Find Again and Replace work in the script editor shown: Find opens its find bar.
        Assert.Same(script, window.CurrentScriptEditor);
        Run(Find(bar, "Editor", "Find…"));
        Assert.True(script.IsFindOpen);
        script.CloseFind();
        window.Close();
    }

    [AvaloniaFact]
    public void Auto_spell_checking_is_the_SpellCheckEditor_preference()
    {
        var saved = new List<bool>();
        var rig = new Rig(new SettingsEditorOptions { SaveSpellChecking = saved.Add });
        var before = ScriptSpellingRenderer.Enabled;
        try
        {
            ScriptSpellingRenderer.Enabled = false;
            rig.Editor.EditorSettings.ToggleAutoSpellCheckingCommand.Execute(null);
            Assert.True(ScriptSpellingRenderer.Enabled);
            Assert.Equal([true], saved);
        }
        finally { ScriptSpellingRenderer.Enabled = before; }
    }

    // ------------------------------------------------------------------ in a session

    [AvaloniaFact]
    public async Task In_a_session_the_report_help_and_Execute_script_reach_the_session()
    {
        await using var h = TransportHarness.Create();
        var tab = await h.ConnectAsync("Menus");
        tab.Session!.Profile.Root.Add(new Alias { Name = "ready", Script = "#VAR hp 100\n#SEND {say ready}" });
        await tab.ShowSettingsEditor();
        var editor = Assert.Single(h.Windows.SettingsEditors);

        editor.ShowCompatibilityReportCommand.Execute(null);
        Assert.Single(h.Windows.ScriptChecks);
        editor.ShowOnlineHelpCommand.Execute("Package Editor");
        Assert.Contains(h.Windows.OpenedUris, u => u.AbsoluteUri.Contains("search=Package%20Editor", StringComparison.Ordinal));

        editor.SelectItem(tab.Session.Profile.All<Alias>().Single());
        editor.ExecuteScriptCommand.Execute(null);
        await h.WaitSent(tab, "say ready\r\n");
        Assert.Contains(tab.Session.Profile.All<Variable>(), v => v.Name == "hp" && v.Value == "100");
        // The open editor follows the new variable (posted from the session's thread): let that finish inside the test.
        await Ui.WaitUntil(() => editor.AllNodes().Any(n => n.Label == "hp"), what: "the editor to show @hp");
    }
}
