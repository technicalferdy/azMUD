using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input.TextInput;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using AzMud.App.Session;
using AzMud.Core.Model;
using Button = Avalonia.Controls.Button;
using MenuItem = Avalonia.Controls.MenuItem;

namespace AzMud.Mobile.Views;

/// <summary>
/// The touch version of cMUD's package editor: the session's settings as a list (filtered by kind, searchable) above
/// an editor for the selected one. Aliases, triggers, variables, events and functions can be added; every kind can be
/// edited, enabled or deleted. Saving applies the change to the running session at once and saves the session.
/// </summary>
internal sealed class SettingsEditorView : UserControl, ISettingsEditor
{
    private static readonly (string Label, SettingKind? Kind)[] Filters =
    [
        ("All settings", null), ("Classes", SettingKind.Class), ("Aliases", SettingKind.Alias), ("Triggers", SettingKind.Trigger),
        ("Variables", SettingKind.Variable), ("Events", SettingKind.Event), ("Functions", SettingKind.Function),
        ("Alarms", SettingKind.Alarm), ("Macros", SettingKind.Macro), ("Buttons", SettingKind.Button),
        ("Menu items", SettingKind.Menu), ("Paths", SettingKind.Path),
    ];

    /// <summary>The kinds that can be created here (the others come from imports and the desktop app).</summary>
    public static readonly SettingKind[] Creatable =
        [SettingKind.Class, SettingKind.Alias, SettingKind.Trigger, SettingKind.Variable, SettingKind.Event, SettingKind.Function,
         SettingKind.Path, SettingKind.Macro, SettingKind.Button];

    private readonly IMudSession _session;
    private readonly Func<bool> _save;
    private readonly ObservableCollection<SettingItem> _items = [];
    private readonly ComboBox _filter, _classFilter, _sort;
    private const string AllClasses = "All classes", TopLevel = "Top level only";
    private static readonly string[] SortOrders = ["Sort by class", "Sort by name", "Sort by kind"];
    private readonly TextBox _search;
    private readonly ListBox _list;

    // The editor.
    private readonly StackPanel _editor;
    private readonly TextBlock _heading, _nameLabel, _valueLabel, _scriptLabel, _message, _classLabel;
    private readonly TextBox _name, _value, _script, _class;
    private readonly CheckBox _regex, _enabled;
    private readonly ComboBox _language;
    private readonly Button _delete;
    private SettingItem? _item;
    private bool _isNew, _confirmDelete, _loading;

    /// <param name="save">Saves the session's profile; false when that failed.</param>
    /// <param name="close">Closes the editor (Done).</param>
    public SettingsEditorView(IMudSession session, Func<bool> save, Action close)
    {
        _session = session;
        _save = save;

        // Header: title, New ▾, Done.
        var newMenu = new MenuFlyout();
        foreach (var kind in Creatable)
        {
            var item = new MenuItem { Header = KindName(kind) };
            item.Click += (_, _) => NewItem(kind);
            newMenu.Items.Add(item);
        }
        var newButton = new Button { Content = "New ▾", Flyout = newMenu, Margin = new Thickness(0, 0, 6, 0) };
        var done = new Button { Content = "Done" };
        done.Click += (_, _) => close();
        var header = new DockPanel { Margin = new Thickness(10, 8) };
        DockPanel.SetDock(done, Avalonia.Controls.Dock.Right);
        DockPanel.SetDock(newButton, Avalonia.Controls.Dock.Right);
        header.Children.Add(done);
        header.Children.Add(newButton);
        header.Children.Add(new TextBlock
        {
            Text = "Package Editor", FontSize = 17, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center,
        });

        // The toolbar: what kind, which class, the search, the order.
        _filter = new ComboBox { ItemsSource = Filters.Select(f => f.Label).ToList(), SelectedIndex = 0, MinWidth = 140 };
        _filter.SelectionChanged += (_, _) => Refresh();
        _classFilter = new ComboBox { MinWidth = 160, Margin = new Thickness(6, 0, 0, 0), HorizontalAlignment = HorizontalAlignment.Stretch };
        _classFilter.SelectionChanged += (_, _) => { if (!_refreshingClasses) Refresh(); };
        _sort = new ComboBox { ItemsSource = SortOrders, SelectedIndex = 0, MinWidth = 140, Margin = new Thickness(6, 0, 0, 0) };
        _sort.SelectionChanged += (_, _) => Refresh();
        _search = new TextBox { PlaceholderText = "Search" };
        NoAutoCorrect(_search);
        _search.TextChanged += (_, _) => Refresh();
        var kindRow = new DockPanel { Margin = new Thickness(10, 0, 10, 6) };
        DockPanel.SetDock(_filter, Avalonia.Controls.Dock.Left);
        kindRow.Children.Add(_filter);
        kindRow.Children.Add(_classFilter);
        var searchRow = new DockPanel { Margin = new Thickness(10, 0, 10, 6) };
        DockPanel.SetDock(_sort, Avalonia.Controls.Dock.Right);
        searchRow.Children.Add(_sort);
        searchRow.Children.Add(_search);
        var filterRow = new StackPanel { Children = { kindRow, searchRow } };

        // The settings.
        _list = new ListBox
        {
            ItemsSource = _items,
            ItemTemplate = new FuncDataTemplate<SettingItem>((item, _) => item is null ? new TextBlock() : Row(item, _grouped)),
            Margin = new Thickness(10, 0),
        };
        _list.SelectionChanged += (_, _) =>
        {
            if (_list.SelectedItem is SettingItem item && !ReferenceEquals(item, _item)) Load(item, isNew: false);
        };

        // The editor of the selected setting.
        _heading = new TextBlock { FontSize = 15, FontWeight = FontWeight.SemiBold };
        _nameLabel = Label("Name");
        _name = new TextBox { FontFamily = OutputView.Mono };
        NoAutoCorrect(_name);
        _regex = new CheckBox { Content = "Regular expression" };
        _valueLabel = Label("Value");
        _value = new TextBox { FontFamily = OutputView.Mono, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 60 };
        NoAutoCorrect(_value);
        _scriptLabel = Label("Script");
        _language = new ComboBox { ItemsSource = new[] { "zScript", "Lua" }, SelectedIndex = 0 };
        _script = new TextBox
        {
            FontFamily = OutputView.Mono, AcceptsReturn = true, AcceptsTab = true, TextWrapping = TextWrapping.NoWrap,
            MinHeight = 160, MaxHeight = 400,
        };
        NoAutoCorrect(_script);
        _classLabel = Label("Class");
        _class = new TextBox { PlaceholderText = "Class (blank = top level), e.g. Combat/Healing" };
        NoAutoCorrect(_class);
        _enabled = new CheckBox { Content = "Enabled", IsChecked = true };
        var saveButton = new Button { Content = "Save", Margin = new Thickness(0, 0, 6, 0) };
        saveButton.Click += (_, _) => Save();
        var revert = new Button { Content = "Revert", Margin = new Thickness(0, 0, 6, 0) };
        revert.Click += (_, _) => { if (_item is { } item) Load(item, _isNew); };
        _delete = new Button { Content = "Delete" };
        _delete.Click += (_, _) => Delete();
        _message = new TextBlock { Opacity = 0.8, TextWrapping = TextWrapping.Wrap };
        var scriptRow = new DockPanel();
        DockPanel.SetDock(_language, Avalonia.Controls.Dock.Right);
        scriptRow.Children.Add(_language);
        scriptRow.Children.Add(_scriptLabel);
        _editor = new StackPanel
        {
            Spacing = 6,
            Margin = new Thickness(10),
            Children =
            {
                _heading, _nameLabel, _name, _regex, _valueLabel, _value, scriptRow, _script, _classLabel, _class, _enabled,
                new StackPanel { Orientation = Orientation.Horizontal, Children = { saveButton, revert, _delete } },
                _message,
            },
        };
        var editorScroll = new ScrollViewer { Content = _editor };

        var grid = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,2*,Auto,3*") };
        Grid.SetRow(header, 0);
        Grid.SetRow(filterRow, 1);
        Grid.SetRow(_list, 2);
        Grid.SetRow(editorScroll, 4);
        grid.Children.Add(header);
        grid.Children.Add(filterRow);
        grid.Children.Add(_list);
        TouchSplitter.AddRows(grid, 3, out _);
        grid.Children.Add(editorScroll);
        Content = grid;

        Refresh();
        ShowEmpty();
    }

    private ClassFolder Root => _session.Profile.Root;

    /// <summary>Starts a new setting of <paramref name="kind"/> (added to the settings when saved).</summary>
    public void NewItem(SettingKind kind)
    {
        // Show it under its kind (or All), so the new setting appears in the list once saved.
        var index = Array.FindIndex(Filters, f => f.Kind == kind);
        if (_filter.SelectedIndex != 0 && index >= 0) _filter.SelectedIndex = index;
        Load(Create(kind), isNew: true);
        _list.SelectedItem = null;
        Dispatcher.UIThread.Post(() => _name.Focus());
    }

    /// <summary>Shows only settings of <paramref name="kind"/> (null: all).</summary>
    public void ShowKind(SettingKind? kind)
    {
        var index = Array.FindIndex(Filters, f => f.Kind == kind);
        _filter.SelectedIndex = Math.Max(0, index);
    }

    /// <summary>Lists the settings again (filter, search; after the session or the editor changed them).</summary>
    public void Refresh()
    {
        RefreshClasses();
        var kind = Filters[Math.Max(0, _filter.SelectedIndex)].Kind;
        var query = _search.Text?.Trim() ?? "";
        var order = Math.Max(0, _sort.SelectedIndex);
        var scope = _classFilter.SelectedItem as string ?? AllClasses;
        var selected = _item;

        bool InScope(SettingItem item)
        {
            if (scope == AllClasses) return true;
            var parent = item.Parent;
            if (scope == TopLevel) return parent is null || parent.IsRoot;
            // The class and everything inside it (the class's own header too).
            var path = item is ClassFolder f ? f.FullPath : parent?.FullPath ?? "";
            return path.Equals(scope, StringComparison.OrdinalIgnoreCase) || path.StartsWith(scope + "/", StringComparison.OrdinalIgnoreCase);
        }
        bool Matches(SettingItem item) =>
            (kind is not { } k || item.Kind == k)
            && (query.Length == 0 || Title(item).Contains(query, StringComparison.OrdinalIgnoreCase)
                || item is ScriptedSetting s && s.Script.Contains(query, StringComparison.OrdinalIgnoreCase));

        var settings = Root.Descendants().Where(i => i is not ClassFolder && InScope(i) && Matches(i)).ToList();
        _grouped = order == 0;
        _items.Clear();
        if (_grouped)
        {
            // By class: each class as a header with its settings under it, both A to Z; classes with nothing to
            // show are left out while a kind or a search narrows the list, except when Classes is the kind.
            var narrowed = kind is not null && kind != SettingKind.Class || query.Length > 0;
            foreach (var folder in ClassesByName(Root).Where(InScope))
            {
                var own = ByName(settings.Where(i => ReferenceEquals(i.Parent, folder))).ToList();
                var showFolder = kind == SettingKind.Class
                    ? query.Length == 0 || folder.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                    : !narrowed || own.Count > 0;
                if (showFolder) _items.Add(folder);
                foreach (var item in own) _items.Add(item);
            }
            // What is in no class comes after the classes, as on the desktop and the phone.
            foreach (var item in ByName(settings.Where(i => i.Parent is null || i.Parent.IsRoot))) _items.Add(item);
        }
        else
        {
            if (kind == SettingKind.Class)
                settings = Root.Descendants().OfType<ClassFolder>().Where(f => InScope(f) && Matches(f)).Cast<SettingItem>().ToList();
            var sorted = order == 1
                ? settings.OrderBy(SortName, StringComparer.CurrentCultureIgnoreCase)
                : settings.OrderBy(i => KindName(i.Kind)).ThenBy(SortName, StringComparer.CurrentCultureIgnoreCase);
            foreach (var item in sorted) _items.Add(item);
        }
        if (selected is not null && _items.Contains(selected)) _list.SelectedItem = selected;
    }

    private bool _grouped = true, _refreshingClasses;

    /// <summary>The Class filter's choices: all, the top level, and every class by its path (kept when it still exists).</summary>
    private void RefreshClasses()
    {
        var current = _classFilter.SelectedItem as string ?? AllClasses;
        var choices = new List<string> { AllClasses, TopLevel };
        choices.AddRange(ClassesByName(Root).Select(f => f.FullPath).Where(p => p.Length > 0));
        _refreshingClasses = true;
        _classFilter.ItemsSource = choices;
        _classFilter.SelectedItem = choices.Contains(current) ? current : AllClasses;
        _refreshingClasses = false;
    }

    /// <summary>Shows only the settings of one class (and its classes); null: all.</summary>
    public void ShowClass(string? path)
    {
        RefreshClasses();
        _classFilter.SelectedItem = path ?? AllClasses;
    }

    private void ShowEmpty()
    {
        _item = null;
        _editor.IsVisible = false;
    }

    private void Load(SettingItem item, bool isNew)
    {
        _loading = true;
        _item = item;
        _isNew = isNew;
        _confirmDelete = false;
        _delete.Content = "Delete";
        _delete.IsVisible = !isNew;
        _editor.IsVisible = true;
        _heading.Text = isNew ? $"New {KindName(item.Kind).ToLowerInvariant()}" : KindName(item.Kind);
        _nameLabel.Text = item switch
        {
            Trigger => "Pattern",
            EventSetting => "Event",
            AzMud.Core.Model.MenuItem or AzMud.Core.Model.Button => "Caption",
            ClassFolder => "Class name",
            Macro => "Key (e.g. F1, CTRL-A, ALT-F2, KEY_PAD8)",
            _ => "Name",
        };
        _name.Text = item switch
        {
            Trigger t => t.Pattern,
            EventSetting e => e.EventName,
            AzMud.Core.Model.MenuItem m => m.Caption,
            AzMud.Core.Model.Button b => b.Caption,
            _ => item.Name,
        };
        _regex.IsVisible = item is Trigger;
        _regex.IsChecked = item is Trigger { PatternType: TriggerPatternType.Regex };
        _valueLabel.IsVisible = _value.IsVisible = item is Variable or PathSetting;
        _valueLabel.Text = item is PathSetting ? "Speedwalk (e.g. 3n2e.s)" : "Value";
        _value.Text = item switch
        {
            Variable v => v.Value,
            PathSetting p => p.Speedwalk,
            _ => "",
        };
        var scripted = item as ScriptedSetting;
        _scriptLabel.IsVisible = _script.IsVisible = _language.IsVisible = scripted is not null;
        _script.Text = scripted?.Script ?? "";
        _language.SelectedIndex = scripted?.Language == ScriptLanguage.Lua ? 1 : 0;
        _class.Text = item.Parent is { IsRoot: false } folder ? folder.FullPath : "";
        _enabled.IsChecked = item.Enabled;
        _enabled.Content = item is ClassFolder ? "Enabled (off: everything in the class is off)" : "Enabled";
        _classLabel.Text = item is ClassFolder ? "Inside class (blank = top level)" : "Class";
        _message.Text = isNew ? Hint(item) : "";
        _loading = false;
    }

    private void Save()
    {
        if (_item is not { } item || _loading) return;
        var name = _name.Text?.Trim() ?? "";
        if (name.Length == 0)
        {
            _message.Text = $"The {(_nameLabel.Text ?? "name").ToLowerInvariant()} is empty.";
            return;
        }
        switch (item)
        {
            case Trigger trigger:
                trigger.Pattern = name;
                trigger.PatternType = _regex.IsChecked == true ? TriggerPatternType.Regex : TriggerPatternType.ZMud;
                break;
            case EventSetting e:
                e.EventName = name;
                break;
            case AzMud.Core.Model.MenuItem m:
                m.Caption = name;
                break;
            case AzMud.Core.Model.Button b:
                b.Caption = name;
                break;
            default:
                item.Name = name;
                break;
        }
        if (item is Variable variable) variable.Value = _value.Text ?? "";
        if (item is PathSetting walk) walk.Speedwalk = (_value.Text ?? "").Trim();
        if (item is ScriptedSetting scripted)
        {
            scripted.Script = (_script.Text ?? "").ReplaceLineEndings("\n");
            scripted.Language = _language.SelectedIndex == 1 ? ScriptLanguage.Lua : ScriptLanguage.ZScript;
        }
        item.Enabled = _enabled.IsChecked != false;
        var path = _class.Text?.Trim() ?? "";
        if (item is ClassFolder moving && path.Length > 0 && Root.ResolveClass(path) is { } into
            && (ReferenceEquals(into, moving) || IsInside(into, moving)))
        {
            _message.Text = "A class cannot go inside itself.";
            return;
        }
        var target = path.Length == 0 ? Root : Root.ResolveClass(path, create: true) ?? Root;
        if (!ReferenceEquals(item.Parent, target)) target.Add(item);

        _session.NotifySettingsChanged(item);
        var saved = _save();
        _isNew = false;
        _delete.IsVisible = true;
        Refresh();
        _list.SelectedItem = item;
        Load(item, isNew: false);
        _message.Text = saved ? "Saved." : "Applied to the session, but the session could not be saved.";
    }

    private void Delete()
    {
        if (_item is not { } item || _isNew) return;
        if (!_confirmDelete)
        {
            _confirmDelete = true;
            _delete.Content = item is ClassFolder folder && folder.Descendants().Any()
                ? $"Tap again to delete the class and its {folder.Descendants().Count(d => d is not ClassFolder)} settings"
                : "Tap again to delete";
            return;
        }
        item.Parent?.Remove(item);
        _session.NotifySettingsChanged();
        _save();
        ShowEmpty();
        Refresh();
    }

    internal static SettingItem Create(SettingKind kind) => kind switch
    {
        SettingKind.Class => new ClassFolder(),
        SettingKind.Alias => new Alias(),
        SettingKind.Trigger => new Trigger(),
        SettingKind.Variable => new Variable(),
        SettingKind.Event => new EventSetting(),
        SettingKind.Function => new FunctionSetting(),
        SettingKind.Path => new PathSetting(),
        SettingKind.Macro => new Macro(),
        SettingKind.Button => new AzMud.Core.Model.Button(),
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Not created in the touch editor."),
    };

    internal static string Hint(SettingItem item) => item switch
    {
        ClassFolder => "A class groups settings: turning it off turns off everything in it (#T- name), and packages are made of classes.",
        Alias => "An alias replaces a command you type: name \"hi\", script \"say Hello there!\".",
        Trigger => "A trigger runs its script when a line from the MUD matches the pattern: \"^You are hungry\" → \"eat bread\". %1, %2… are the parts in parentheses.",
        Variable => "A variable holds a value scripts use as @name.",
        EventSetting => "An event runs its script when the event is raised: onConnect, onLoad, gmcp.Char.Vitals, or your own #RAISE name.",
        FunctionSetting => "A function returns a value with #RETURN and is called as @name(…).",
        PathSetting => "A path is a named speedwalk: type .name (or #PATH name) to walk it. 3n2e.s means north three times, east twice, south once.",
        Macro => "A macro runs its script when its key is pressed on a hardware keyboard: F1, CTRL-A, ALT-F2, KEY_PAD8…",
        AzMud.Core.Model.Button => "A button runs its script when it is clicked; the caption is the text on it.",
        _ => "",
    };

    internal static string KindName(SettingKind kind) => kind switch
    {
        SettingKind.Class => "Class",
        SettingKind.Alias => "Alias",
        SettingKind.Trigger => "Trigger",
        SettingKind.Variable => "Variable",
        SettingKind.Event => "Event",
        SettingKind.Function => "Function",
        SettingKind.Alarm => "Alarm",
        SettingKind.Macro => "Macro",
        SettingKind.Button => "Button",
        SettingKind.Menu => "Menu item",
        SettingKind.Path => "Path",
        SettingKind.Gauge => "Gauge",
        SettingKind.StatusBar => "Status bar item",
        SettingKind.TabWord => "Tab word",
        SettingKind.Direction => "Direction",
        SettingKind.Location => "Location",
        _ => kind.ToString(),
    };

    /// <summary><paramref name="items"/> A to Z by the name they are listed under, as the desktop's package editor sorts them (the settings keep their order).</summary>
    internal static IEnumerable<T> ByName<T>(IEnumerable<T> items) where T : SettingItem =>
        items.OrderBy(i => SortName(i), StringComparer.CurrentCultureIgnoreCase);

    /// <summary>Every class inside <paramref name="parent"/>, each followed by the classes in it, A to Z at every level.</summary>
    internal static IEnumerable<ClassFolder> ClassesByName(ClassFolder parent)
    {
        foreach (var folder in ByName(parent.Children.OfType<ClassFolder>()))
        {
            yield return folder;
            foreach (var inner in ClassesByName(folder)) yield return inner;
        }
    }

    /// <summary>What a setting is sorted by: its title without the value a variable's or path's shows.</summary>
    private static string SortName(SettingItem item) => item is Variable or PathSetting ? item.Name : Title(item);

    internal static string Title(SettingItem item) => item switch
    {
        Trigger t => t.Pattern.Length > 0 ? t.Pattern : t.Name,
        EventSetting e => e.EventName,
        Variable v => $"{v.Name} = {v.Value.ReplaceLineEndings(" ")}",
        PathSetting p => $"{p.Name} = {p.Speedwalk}",
        AzMud.Core.Model.Button b => b.Caption.Length > 0 ? b.Caption : b.Name,
        AzMud.Core.Model.MenuItem m => m.Caption.Length > 0 ? m.Caption : m.Name,
        _ => item.Name,
    };

    private static Control Row(SettingItem item, bool grouped)
    {
        // Grouped by class: classes are headers, indented by depth, and their settings sit under them.
        var depth = 0;
        for (var p = item is ClassFolder self ? self.Parent : item.Parent; p is { IsRoot: false }; p = p.Parent) depth++;
        if (item is ClassFolder folder)
        {
            var count = folder.Children.Count(c => c is not ClassFolder);
            return new DockPanel
            {
                Margin = new Thickness(grouped ? depth * 14 : 0, grouped ? 6 : 0, 0, 0),
                Opacity = folder.IsEffectivelyEnabled ? 1 : 0.55,
                Children =
                {
                    new TextBlock
                    {
                        Text = "▸ " + (grouped ? folder.Name : folder.FullPath), FontWeight = FontWeight.SemiBold,
                        Foreground = new SolidColorBrush(Color.FromRgb(0xF2, 0xC1, 0x4E)), VerticalAlignment = VerticalAlignment.Center,
                    },
                    new TextBlock
                    {
                        Text = $"  {count} setting{(count == 1 ? "" : "s")}{(folder.Enabled ? "" : " · off")}",
                        FontSize = 12, Opacity = 0.65, VerticalAlignment = VerticalAlignment.Center,
                    },
                },
            };
        }
        var where = item.Parent is { IsRoot: false } parent && !grouped ? parent.FullPath : "";
        var detail = string.Join(" · ", new[] { KindName(item.Kind), where, item.Enabled ? "" : "disabled" }.Where(s => s.Length > 0));
        return new StackPanel
        {
            Margin = new Thickness(grouped ? (depth + (item.Parent is { IsRoot: false } ? 1 : 0)) * 14 : 0, 0, 0, 0),
            Opacity = item.IsEffectivelyEnabled ? 1 : 0.55,
            Children =
            {
                new TextBlock { Text = Title(item), FontFamily = OutputView.Mono, TextTrimming = TextTrimming.CharacterEllipsis },
                new TextBlock { Text = detail, FontSize = 12, Opacity = 0.65 },
            },
        };
    }

    internal static bool IsInside(ClassFolder folder, ClassFolder ancestor)
    {
        for (var p = folder.Parent; p is not null; p = p.Parent)
            if (ReferenceEquals(p, ancestor)) return true;
        return false;
    }

    private static TextBlock Label(string text) => new() { Text = text, FontSize = 12, Opacity = 0.7, Margin = new Thickness(0, 4, 0, 0) };

    internal static void NoAutoCorrect(TextBox box)
    {
        TextInputOptions.SetAutoCapitalization(box, false);
        TextInputOptions.SetShowSuggestions(box, false);
    }
}

/// <summary>What the session view asks of a package editor: the iPad's (list above editor) or the phone's (page by page).</summary>
internal interface ISettingsEditor
{
    /// <summary>Shows only settings of a kind (null: all).</summary>
    void ShowKind(SettingKind? kind);

    /// <summary>Lists the settings again (after the session or the editor changed them).</summary>
    void Refresh();
}
