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
internal sealed class SettingsEditorView : UserControl
{
    private static readonly (string Label, SettingKind? Kind)[] Filters =
    [
        ("All settings", null), ("Aliases", SettingKind.Alias), ("Triggers", SettingKind.Trigger),
        ("Variables", SettingKind.Variable), ("Events", SettingKind.Event), ("Functions", SettingKind.Function),
        ("Alarms", SettingKind.Alarm), ("Macros", SettingKind.Macro), ("Buttons", SettingKind.Button),
        ("Menu items", SettingKind.Menu), ("Paths", SettingKind.Path),
    ];

    /// <summary>The kinds that can be created here (the others come from imports and the desktop app).</summary>
    public static readonly SettingKind[] Creatable =
        [SettingKind.Alias, SettingKind.Trigger, SettingKind.Variable, SettingKind.Event, SettingKind.Function,
         SettingKind.Path, SettingKind.Macro, SettingKind.Button];

    private readonly IMudSession _session;
    private readonly Func<bool> _save;
    private readonly ObservableCollection<SettingItem> _items = [];
    private readonly ComboBox _filter;
    private readonly TextBox _search;
    private readonly ListBox _list;

    // The editor.
    private readonly StackPanel _editor;
    private readonly TextBlock _heading, _nameLabel, _valueLabel, _scriptLabel, _message;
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

        // Filter and search.
        _filter = new ComboBox { ItemsSource = Filters.Select(f => f.Label).ToList(), SelectedIndex = 0, MinWidth = 140 };
        _filter.SelectionChanged += (_, _) => Refresh();
        _search = new TextBox { PlaceholderText = "Search", Margin = new Thickness(6, 0, 0, 0) };
        NoAutoCorrect(_search);
        _search.TextChanged += (_, _) => Refresh();
        var filterRow = new DockPanel { Margin = new Thickness(10, 0, 10, 6) };
        DockPanel.SetDock(_filter, Avalonia.Controls.Dock.Left);
        filterRow.Children.Add(_filter);
        filterRow.Children.Add(_search);

        // The settings.
        _list = new ListBox
        {
            ItemsSource = _items,
            ItemTemplate = new FuncDataTemplate<SettingItem>((item, _) => item is null ? new TextBlock() : Row(item)),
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
                _heading, _nameLabel, _name, _regex, _valueLabel, _value, scriptRow, _script, Label("Class"), _class, _enabled,
                new StackPanel { Orientation = Orientation.Horizontal, Children = { saveButton, revert, _delete } },
                _message,
            },
        };
        var editorScroll = new ScrollViewer { Content = _editor };

        var grid = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,2*,Auto,3*") };
        var splitter = new GridSplitter { Height = 6, ResizeDirection = GridResizeDirection.Rows, Background = Brushes.Transparent };
        Grid.SetRow(header, 0);
        Grid.SetRow(filterRow, 1);
        Grid.SetRow(_list, 2);
        Grid.SetRow(splitter, 3);
        Grid.SetRow(editorScroll, 4);
        grid.Children.Add(header);
        grid.Children.Add(filterRow);
        grid.Children.Add(_list);
        grid.Children.Add(splitter);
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
        var kind = Filters[Math.Max(0, _filter.SelectedIndex)].Kind;
        var query = _search.Text?.Trim() ?? "";
        var selected = _item;
        _items.Clear();
        foreach (var item in Root.Descendants())
        {
            if (item is ClassFolder) continue;
            if (kind is { } k && item.Kind != k) continue;
            if (query.Length > 0 && !Title(item).Contains(query, StringComparison.OrdinalIgnoreCase)
                && !(item is ScriptedSetting s && s.Script.Contains(query, StringComparison.OrdinalIgnoreCase)))
                continue;
            _items.Add(item);
        }
        if (selected is not null && _items.Contains(selected)) _list.SelectedItem = selected;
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
        if (item is PathSetting path) path.Speedwalk = (_value.Text ?? "").Trim();
        if (item is ScriptedSetting scripted)
        {
            scripted.Script = (_script.Text ?? "").ReplaceLineEndings("\n");
            scripted.Language = _language.SelectedIndex == 1 ? ScriptLanguage.Lua : ScriptLanguage.ZScript;
        }
        item.Enabled = _enabled.IsChecked != false;
        var path = _class.Text?.Trim() ?? "";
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
            _delete.Content = "Tap again to delete";
            return;
        }
        item.Parent?.Remove(item);
        _session.NotifySettingsChanged();
        _save();
        ShowEmpty();
        Refresh();
    }

    private static SettingItem Create(SettingKind kind) => kind switch
    {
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

    private static string Hint(SettingItem item) => item switch
    {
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

    private static string KindName(SettingKind kind) => kind switch
    {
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

    private static string Title(SettingItem item) => item switch
    {
        Trigger t => t.Pattern.Length > 0 ? t.Pattern : t.Name,
        EventSetting e => e.EventName,
        Variable v => $"{v.Name} = {v.Value.ReplaceLineEndings(" ")}",
        PathSetting p => $"{p.Name} = {p.Speedwalk}",
        AzMud.Core.Model.Button b => b.Caption.Length > 0 ? b.Caption : b.Name,
        AzMud.Core.Model.MenuItem m => m.Caption.Length > 0 ? m.Caption : m.Name,
        _ => item.Name,
    };

    private static Control Row(SettingItem item)
    {
        var where = item.Parent is { IsRoot: false } folder ? folder.FullPath : "";
        var detail = string.Join(" · ", new[] { KindName(item.Kind), where, item.Enabled ? "" : "disabled" }.Where(s => s.Length > 0));
        return new StackPanel
        {
            Opacity = item.Enabled ? 1 : 0.55,
            Children =
            {
                new TextBlock { Text = Title(item), FontFamily = OutputView.Mono, TextTrimming = TextTrimming.CharacterEllipsis },
                new TextBlock { Text = detail, FontSize = 12, Opacity = 0.65 },
            },
        };
    }

    private static TextBlock Label(string text) => new() { Text = text, FontSize = 12, Opacity = 0.7, Margin = new Thickness(0, 4, 0, 0) };

    private static void NoAutoCorrect(TextBox box)
    {
        TextInputOptions.SetAutoCapitalization(box, false);
        TextInputOptions.SetShowSuggestions(box, false);
    }
}
