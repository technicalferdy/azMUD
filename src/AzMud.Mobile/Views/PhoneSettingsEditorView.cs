using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using AzMud.App.Session;
using AzMud.Core.Model;
using AzMud.ZScript.Patterns;
using AzMud.ZScript.Runtime;
using Button = Avalonia.Controls.Button;
using MenuItem = Avalonia.Controls.MenuItem;

namespace AzMud.Mobile.Views;

/// <summary>
/// The phone's package editor, one page at a time: the settings as a list (the classes as folders, each with its own
/// on/off switch; kind chips with counts; a search), and a setting's editor full screen (Save at the top, a dot while
/// there are unsaved changes; for a trigger, a box to test the pattern against a line from the game). A setting's class
/// is picked from the class tree rather than typed. Press and hold a row for Turn off, Duplicate, Move to class and Delete.
/// On a tablet it lives in a floating window: when that is wide enough (<see cref="SplitWidth"/>) the list and the
/// setting sit side by side; narrower, it goes a page at a time as on the phone.
/// </summary>
internal sealed class PhoneSettingsEditorView : UserControl, ISettingsEditor
{
    /// <summary>The chips, in this order (each shown only when the session has some).</summary>
    private static readonly SettingKind[] ChipKinds =
    [
        SettingKind.Trigger, SettingKind.Alias, SettingKind.Variable, SettingKind.Event, SettingKind.Function,
        SettingKind.Path, SettingKind.Macro, SettingKind.Button, SettingKind.Alarm, SettingKind.Menu,
    ];

    private static readonly IBrush Track = AppTheme.Track;
    private static readonly IBrush Folder = AppTheme.AccentText;
    private static readonly IBrush Good = new SolidColorBrush(Color.FromRgb(0x7F, 0xBF, 0x5F));
    private static readonly IBrush GoodBack = new SolidColorBrush(Color.FromRgb(0x18, 0x20, 0x0F));
    private static readonly IBrush Dim = new SolidColorBrush(Color.FromArgb(0x99, 0x08, 0x06, 0x04));

    /// <summary>From this width the list and the setting show side by side.</summary>
    public const double SplitWidth = 720;

    private const double SplitListWidth = 380;

    private readonly IMudSession _session;
    private readonly Func<bool> _save;
    private readonly Action _close;
    private readonly Panel _overlay = new() { IsVisible = false, ZIndex = 10 };

    // ---- the list
    private readonly Grid _listPage;
    private readonly TextBlock _listTitle;
    private readonly Button _upButton;
    private readonly StackPanel _chips = new() { Orientation = Orientation.Horizontal, Spacing = 6 };
    private readonly TextBox _search;
    private readonly WrapPanel _crumbs = new() { Margin = new Thickness(14, 2, 14, 6) };
    private readonly StackPanel _rows = new();
    private readonly ScrollViewer _rowsScroll;
    private ClassFolder? _folder;
    private SettingKind? _kind;

    // ---- the editor
    private readonly Grid _editPage;
    private readonly Grid _pages = new();
    private readonly Panel _editHost = new();
    private readonly Border _listHost;
    private readonly TextBlock _placeholder;
    private readonly Button _backButton, _doneButton;
    private bool _split;
    private readonly TextBlock _editTitle, _nameLabel, _valueLabel, _hint, _message;
    private readonly Border _dirtyDot;
    private readonly TextBox _name, _value, _script, _testLine;
    private readonly Button _regexChip, _patternChip, _classButton, _delete, _enabledSwitch;
    private readonly ComboBox _language;
    private readonly StackPanel _patternTypes, _valueBlock, _scriptBlock, _testBlock;
    private readonly Border _testResultBox;
    private readonly TextBlock _testResult, _testCaptures;
    private readonly ScrollViewer _editScroll;
    private SettingItem? _item;
    private ClassFolder? _target;
    private bool _isNew, _dirty, _loading, _regex, _enabled, _confirmDelete;

    /// <param name="save">Saves the session's profile; false when that failed.</param>
    /// <param name="close">Closes the editor (Done).</param>
    public PhoneSettingsEditorView(IMudSession session, Func<bool> save, Action close)
    {
        _session = session;
        _save = save;
        _close = close;

        // ================================================================ the list page
        _upButton = IconButton(Icons.ChevronLeft, "Up one class", () => Open(_folder?.Parent is { IsRoot: false } up ? up : null));
        _listTitle = Title("Package Editor");
        _doneButton = TextButton("Done", () => _close());
        var listBar = Bar(_upButton, _listTitle, _doneButton);

        _search = new TextBox
        {
            PlaceholderText = "Search names, patterns, scripts", Height = 40, VerticalContentAlignment = VerticalAlignment.Center,
            CornerRadius = new CornerRadius(10), Background = AppTheme.InputBackground, BorderBrush = AppTheme.Border,
        };
        SettingsEditorView.NoAutoCorrect(_search);
        _search.TextChanged += (_, _) => Refresh();

        _rowsScroll = new ScrollViewer { Content = _rows, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        var newMenu = new MenuFlyout();
        foreach (var kind in SettingsEditorView.Creatable)
        {
            var target = kind;
            var item = new MenuItem { Header = SettingsEditorView.KindName(kind) };
            item.Click += (_, _) => NewItem(target);
            newMenu.Items.Add(item);
        }
        var newButton = new Button
        {
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 6,
                Children = { new PathIcon { Data = Icons.Plus, Width = 18, Height = 18 }, new TextBlock { Text = "New", FontSize = 16, FontWeight = FontWeight.Bold, VerticalAlignment = VerticalAlignment.Center } },
            },
            Flyout = newMenu, Height = 52, Padding = new Thickness(16, 0, 20, 0), CornerRadius = new CornerRadius(26),
            Background = AppTheme.Accent, Foreground = AppTheme.OnAccent, BorderThickness = new Thickness(0),
            VerticalContentAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 16, 18),
            ZIndex = 2,
        };
        Avalonia.Automation.AutomationProperties.SetName(newButton, "New setting");

        _listPage = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto,*") };
        Place(_listPage, listBar, 0);
        Place(_listPage, new ScrollViewer
        {
            Content = _chips, Padding = new Thickness(12, 10, 12, 6),
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
        }, 1);
        Place(_listPage, new Border { Child = _search, Padding = new Thickness(12, 2, 12, 8) }, 2);
        Place(_listPage, _crumbs, 3);
        Place(_listPage, new Panel { Children = { _rowsScroll, newButton } }, 4);

        // ================================================================ the editor page
        _backButton = IconButton(Icons.ChevronLeft, "Back to the list", Back);
        _editTitle = Title("");
        _dirtyDot = new Border { Width = 8, Height = 8, CornerRadius = new CornerRadius(4), Background = AppTheme.AccentText, IsVisible = false, VerticalAlignment = VerticalAlignment.Center };
        Avalonia.Automation.AutomationProperties.SetName(_dirtyDot, "Unsaved changes");
        var saveButton = new Button
        {
            Content = "Save", Height = 36, Padding = new Thickness(16, 0), CornerRadius = new CornerRadius(8), FontWeight = FontWeight.Bold,
            Background = AppTheme.Accent, Foreground = AppTheme.OnAccent, BorderThickness = new Thickness(0), VerticalContentAlignment = VerticalAlignment.Center,
        };
        saveButton.Click += (_, _) => Save();
        var editBar = Bar(_backButton, _editTitle, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _dirtyDot, saveButton } });

        _nameLabel = Caption("NAME");
        _name = Field(mono: true);
        _regexChip = TypeChip("Regex", () => SetRegex(true));
        _patternChip = TypeChip("Pattern", () => SetRegex(false));
        _patternTypes = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { _regexChip, _patternChip } };

        _testLine = Field(mono: true);
        _testLine.PlaceholderText = "Paste a line from the game";
        _testLine.TextChanged += (_, _) => RunTest();
        _testResult = new TextBlock { FontSize = 14, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
        _testCaptures = new TextBlock { FontFamily = OutputView.Mono, FontSize = 13, Foreground = AppTheme.Muted, TextWrapping = TextWrapping.Wrap };
        _testResultBox = new Border
        {
            CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1), BorderBrush = AppTheme.Border, Padding = new Thickness(12, 10),
            Child = new StackPanel { Spacing = 8, Children = { _testLine, _testResult, _testCaptures } },
        };
        _testBlock = Block(Caption("TEST IT · PASTE A LINE FROM THE GAME"), _testResultBox);

        _valueLabel = Caption("VALUE");
        _value = Field(mono: true, multiline: true);
        _valueBlock = Block(_valueLabel, _value);

        _language = new ComboBox { ItemsSource = new[] { "zScript", "Lua" }, SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Right };
        _language.SelectionChanged += (_, _) => Changed();
        _script = Field(mono: true, multiline: true);
        _script.AcceptsTab = true;
        _script.TextWrapping = TextWrapping.NoWrap;
        _script.MinHeight = 110;
        var scriptHead = new DockPanel();
        DockPanel.SetDock(_language, Avalonia.Controls.Dock.Right);
        scriptHead.Children.Add(_language);
        scriptHead.Children.Add(Caption("SCRIPT"));
        _scriptBlock = Block(scriptHead, _script);

        _classButton = new Button
        {
            Height = 46, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            CornerRadius = new CornerRadius(10), Background = AppTheme.Key, BorderBrush = AppTheme.Border, BorderThickness = new Thickness(1),
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        _classButton.Click += (_, _) => PickClass(_target, folder => { _target = folder; ShowTarget(); Changed(); RunTest(); }, _item as ClassFolder, "Class");

        _enabledSwitch = Switch(false, () => { _enabled = !_enabled; SetSwitch(_enabledSwitch, _enabled); Changed(); RunTest(); });
        var enabledRow = new DockPanel { MinHeight = 44 };
        DockPanel.SetDock(_enabledSwitch, Avalonia.Controls.Dock.Right);
        enabledRow.Children.Add(_enabledSwitch);
        enabledRow.Children.Add(new TextBlock { Text = "Enabled", FontSize = 16, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center });

        _hint = new TextBlock { FontSize = 13, Foreground = AppTheme.Muted, TextWrapping = TextWrapping.Wrap };
        _message = new TextBlock { FontSize = 13, Foreground = AppTheme.AccentText, TextWrapping = TextWrapping.Wrap };
        _delete = new Button
        {
            Content = "Delete", Height = 44, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center, CornerRadius = new CornerRadius(10), Background = Brushes.Transparent,
            BorderBrush = AppTheme.Danger, BorderThickness = new Thickness(1), Foreground = AppTheme.Warning, Margin = new Thickness(0, 10, 0, 0),
        };
        _delete.Click += (_, _) => DeleteFromEditor();

        var form = new StackPanel
        {
            Spacing = 14, Margin = new Thickness(14, 14, 14, 40),
            Children =
            {
                Block(_nameLabel, _name, _patternTypes), _testBlock, _valueBlock, _scriptBlock,
                Block(Caption("CLASS"), _classButton), enabledRow, _hint, _message, _delete,
            },
        };
        _name.TextChanged += (_, _) => { Changed(); RunTest(); };
        _value.TextChanged += (_, _) => Changed();
        _script.TextChanged += (_, _) => Changed();
        _editScroll = new ScrollViewer { Content = form, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        _editPage = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), IsVisible = false };
        Place(_editPage, editBar, 0);
        Place(_editPage, _editScroll, 1);

        _placeholder = new TextBlock
        {
            Text = "Pick a setting to edit it here, or tap New.", Foreground = AppTheme.Muted, FontSize = 15,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center, Margin = new Thickness(24),
        };
        _editHost.Children.Add(_editPage);
        _editHost.Children.Add(_placeholder);
        _listHost = new Border { Child = _listPage, BorderBrush = AppTheme.Line };
        _pages.Children.Add(_listHost);
        _pages.Children.Add(_editHost);
        Content = new Panel { Background = AppTheme.Background, Children = { _pages, _overlay } };
        SizeChanged += (_, e) =>
        {
            var split = e.NewSize.Width >= SplitWidth;
            if (split == _split) return;
            _split = split;
            Arrange();
            Refresh();
        };
        Arrange();
        Refresh();
    }

    private ClassFolder Root => _session.Profile.Root;

    // ------------------------------------------------------------------ ISettingsEditor

    /// <summary>Shows or hides Done (a floating window has its own close button).</summary>
    public void SetDoneVisible(bool visible) => _doneButton.IsVisible = visible;

    /// <summary>
    /// Side by side (list left, setting right) or a page at a time, by the width: what shows follows whether a setting
    /// is open.
    /// </summary>
    private void Arrange()
    {
        _pages.ColumnDefinitions = _split ? new ColumnDefinitions($"{SplitListWidth},*") : new ColumnDefinitions("*");
        Grid.SetColumn(_listHost, 0);
        Grid.SetColumn(_editHost, _split ? 1 : 0);
        _listHost.BorderThickness = new Thickness(0, 0, _split ? 1 : 0, 0);
        _listHost.IsVisible = _split || _item is null;
        _editHost.IsVisible = _split || _item is not null;
        _editPage.IsVisible = _item is not null;
        _placeholder.IsVisible = _split && _item is null;
        _backButton.IsVisible = !_split;
    }

    public void ShowKind(SettingKind? kind)
    {
        _kind = kind is { } k && (ChipKinds.Contains(k) || k == SettingKind.Class) ? k : null;
        Refresh();
    }

    public void Refresh()
    {
        // The class it was in may have gone (deleted, or the settings were replaced).
        if (_folder is not null && !IsInTree(_folder)) _folder = null;
        var here = _folder ?? Root;
        _upButton.IsVisible = _folder is not null;
        _listTitle.Text = _folder?.Name ?? "Package Editor";
        RefreshChips();
        RefreshCrumbs();

        var query = _search.Text?.Trim() ?? "";
        _rows.Children.Clear();
        if (_kind == SettingKind.Class)
        {
            // Classes: every class in this one (and inside those), each with its place and its switch.
            foreach (var folder in SettingsEditorView.ClassesByName(here)
                         .Where(f => query.Length == 0 || f.Name.Contains(query, StringComparison.OrdinalIgnoreCase)))
                _rows.Children.Add(FolderRow(folder, showPath: true));
        }
        else if (query.Length > 0)
        {
            // A search looks through this class and everything inside it, saying where each one is.
            foreach (var folder in SettingsEditorView.ByName(here.Descendants().OfType<ClassFolder>().Where(f => _kind is null && f.Name.Contains(query, StringComparison.OrdinalIgnoreCase))))
                _rows.Children.Add(FolderRow(folder, showPath: true));
            foreach (var item in SettingsEditorView.ByName(here.Descendants().Where(i => i is not ClassFolder && OfKind(i) && Matches(i, query))))
                _rows.Children.Add(SettingRow(item, showPath: true));
        }
        else
        {
            // The classes first (with a kind chosen, only those that have some of that kind), then this class's own settings,
            // each A to Z.
            foreach (var folder in SettingsEditorView.ByName(here.Children.OfType<ClassFolder>().Where(f => _kind is null || Count(f) > 0)))
                _rows.Children.Add(FolderRow(folder, showPath: false));
            foreach (var item in SettingsEditorView.ByName(here.Children.Where(i => i is not ClassFolder && OfKind(i))))
                _rows.Children.Add(SettingRow(item, showPath: false));
        }
        if (_rows.Children.Count == 0)
            _rows.Children.Add(new TextBlock
            {
                Text = query.Length > 0 ? "Nothing matches." : _kind is null ? "Nothing here yet: tap New." : $"No {Plural(_kind.Value).ToLowerInvariant()} here.",
                Foreground = AppTheme.Muted, FontSize = 15, Margin = new Thickness(16, 20), TextWrapping = TextWrapping.Wrap,
            });
        // Room under the last row for the New button.
        _rows.Children.Add(new Border { Height = 84 });
    }

    /// <summary>Starts a new setting of <paramref name="kind"/> in the class being shown (added when saved).</summary>
    public void NewItem(SettingKind kind)
    {
        var item = SettingsEditorView.Create(kind);
        Edit(item, isNew: true, inClass: _folder);
        Dispatcher.UIThread.Post(() => _name.Focus());
    }

    // ------------------------------------------------------------------ the list

    private void Open(ClassFolder? folder)
    {
        _folder = folder is { IsRoot: true } ? null : folder;
        _search.Text = "";
        Refresh();
        _rowsScroll.Offset = default;
    }

    private bool OfKind(SettingItem item) => _kind is not { } k || item.Kind == k;

    private static bool Matches(SettingItem item, string query) =>
        SettingsEditorView.Title(item).Contains(query, StringComparison.OrdinalIgnoreCase)
        || item.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
        || item is ScriptedSetting s && s.Script.Contains(query, StringComparison.OrdinalIgnoreCase);

    /// <summary>The settings inside a class (and its classes), of the chosen kind.</summary>
    private int Count(ClassFolder folder) =>
        folder.Descendants().Count(i => i is not ClassFolder && (_kind == SettingKind.Class || OfKind(i)));

    private bool IsInTree(ClassFolder folder)
    {
        for (var p = folder; p is not null; p = p.Parent)
            if (ReferenceEquals(p, Root)) return true;
        return false;
    }

    private void RefreshChips()
    {
        _chips.Children.Clear();
        var all = Root.Descendants().Where(i => i is not ClassFolder).ToList();
        _chips.Children.Add(KindChip("All", all.Count, _kind is null, () => ShowKind(null)));
        // Classes: every class at once, to find one or turn it on or off.
        var classes = Root.Descendants().Count(i => i is ClassFolder);
        if (classes > 0 || _kind == SettingKind.Class)
            _chips.Children.Add(KindChip("Classes", classes, _kind == SettingKind.Class, () => ShowKind(SettingKind.Class)));
        foreach (var kind in ChipKinds)
        {
            var count = all.Count(i => i.Kind == kind);
            if (count == 0 && _kind != kind) continue;
            var target = kind;
            _chips.Children.Add(KindChip(Plural(kind), count, _kind == kind, () => ShowKind(target)));
        }
    }

    private void RefreshCrumbs()
    {
        _crumbs.Children.Clear();
        var trail = new List<ClassFolder?>();
        for (var p = _folder; p is { IsRoot: false }; p = p.Parent) trail.Insert(0, p);
        trail.Insert(0, null);
        for (var i = 0; i < trail.Count; i++)
        {
            var folder = trail[i];
            var last = i == trail.Count - 1;
            if (i > 0) _crumbs.Children.Add(new TextBlock { Text = " › ", Foreground = AppTheme.Muted, FontSize = 14, VerticalAlignment = VerticalAlignment.Center });
            var crumb = new Button
            {
                Content = folder?.Name ?? "All", Padding = new Thickness(2, 6), MinHeight = 32, Background = Brushes.Transparent, BorderThickness = new Thickness(0),
                Foreground = last ? AppTheme.Text : AppTheme.AccentText, FontSize = 14, FontWeight = last ? FontWeight.SemiBold : FontWeight.Normal,
                IsHitTestVisible = !last,
            };
            crumb.Click += (_, _) => Open(folder);
            _crumbs.Children.Add(crumb);
        }
    }

    private Control FolderRow(ClassFolder folder, bool showPath)
    {
        var count = Count(folder);
        var detail = !folder.Enabled
            ? $"Off: its {count} setting{(count == 1 ? "" : "s")} {(count == 1 ? "is" : "are")} off"
            : showPath && folder.Parent is { IsRoot: false } parent ? $"in {parent.FullPath} · {count} settings"
            : $"{count} setting{(count == 1 ? "" : "s")}";
        var row = RowButton(
            new PathIcon { Data = Icons.Sessions, Width = 22, Height = 22, Foreground = Folder },
            folder.Name, detail, mono: false, warn: !folder.Enabled, dim: !folder.IsEffectivelyEnabled,
            chevron: true, () => Open(folder));
        AttachHold(row, folder);
        return RowWithSwitch(row, folder);
    }

    private Control SettingRow(SettingItem item, bool showPath)
    {
        var (title, detail) = RowText(item);
        if (showPath && item.Parent is { IsRoot: false } parent) detail = $"{parent.FullPath} · {detail}";
        var row = RowButton(KindIcon(item.Kind), title, detail, mono: item is Trigger, warn: false, dim: !item.IsEffectivelyEnabled,
            chevron: false, () => OpenSetting(item));
        if (_split && ReferenceEquals(item, _item)) row.Background = AppTheme.KeyMain;
        AttachHold(row, item);
        return RowWithSwitch(row, item);
    }

    /// <summary>Opens a setting from the list; side by side, unsaved changes to the open one are asked about first.</summary>
    private void OpenSetting(SettingItem item)
    {
        if (ReferenceEquals(item, _item)) return;
        if (!_dirty || _item is null)
        {
            Edit(item, isNew: false, inClass: null);
            return;
        }
        Ask(_isNew ? "Keep the new setting?" : "Save your changes first?", "",
            ("Save", true, () => { if (Save()) Edit(item, isNew: false, inClass: null); }),
            ("Discard", false, () => Edit(item, isNew: false, inClass: null)),
            ("Keep editing", false, () => { }));
    }

    /// <summary>A row's two lines: what it is called and what it does.</summary>
    private static (string Title, string Detail) RowText(SettingItem item)
    {
        static string First(string text)
        {
            var line = text.ReplaceLineEndings("\n").Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0) ?? "";
            var more = text.ReplaceLineEndings("\n").Trim().Contains('\n') ? " …" : "";
            return line + more;
        }
        return item switch
        {
            Trigger t => (t.Pattern.Length > 0 ? t.Pattern : t.Name, t.Name.Length > 0 && t.Pattern.Length > 0 && t.Name != t.Pattern ? $"{t.Name} · {First(t.Script)}" : First(t.Script)),
            Variable v => (v.Name, First(v.Value)),
            PathSetting p => (p.Name, p.Speedwalk),
            EventSetting e => (e.EventName, First(e.Script)),
            AzMud.Core.Model.Button b => (b.Caption.Length > 0 ? b.Caption : b.Name, First(b.Script)),
            AzMud.Core.Model.MenuItem m => (m.Caption.Length > 0 ? m.Caption : m.Name, First(m.Script)),
            ScriptedSetting s => (s.Name, First(s.Script)),
            _ => (item.Name, SettingsEditorView.KindName(item.Kind)),
        };
    }

    private Button RowButton(Control icon, string title, string detail, bool mono, bool warn, bool dim, bool chevron, Action open)
    {
        var titleText = new TextBlock { Text = title, FontSize = 15, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        if (mono) titleText.FontFamily = OutputView.Mono;
        var detailText = new TextBlock
        {
            Text = detail, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, IsVisible = detail.Length > 0,
            Foreground = warn ? AppTheme.Warning : AppTheme.Muted,
        };
        if (!warn) detailText.FontFamily = OutputView.Mono;
        var lines = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center, Children = { titleText, detailText } };
        var content = new DockPanel { LastChildFill = true };
        icon.VerticalAlignment = VerticalAlignment.Center;
        icon.Margin = new Thickness(0, 0, 12, 0);
        DockPanel.SetDock(icon, Avalonia.Controls.Dock.Left);
        content.Children.Add(icon);
        if (chevron)
        {
            var arrow = new PathIcon { Data = Icons.ChevronRight, Width = 16, Height = 16, Foreground = AppTheme.Muted, Margin = new Thickness(8, 0, 0, 0) };
            DockPanel.SetDock(arrow, Avalonia.Controls.Dock.Right);
            content.Children.Add(arrow);
        }
        content.Children.Add(lines);
        var button = new Button
        {
            Content = content, MinHeight = 58, Padding = new Thickness(14, 6, 6, 6), Background = Brushes.Transparent,
            BorderThickness = new Thickness(0), CornerRadius = new CornerRadius(0),
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Center, Opacity = dim ? 0.55 : 1,
        };
        button.Click += (_, _) =>
        {
            // The finger lifting after a hold is not a tap.
            if (_held)
            {
                _held = false;
                return;
            }
            open();
        };
        return button;
    }

    private bool _held;

    /// <summary>
    /// Press and hold on a row (or right-click): its actions in a card. A timer of our own rather than a context menu,
    /// which on a phone closed again as the finger lifted (and the lift opened the row).
    /// </summary>
    private void AttachHold(Button row, SettingItem item)
    {
        DispatcherTimer? timer = null;
        var start = new Point();
        void Cancel()
        {
            timer?.Stop();
            timer = null;
        }
        row.AddHandler(PointerPressedEvent, (_, e) =>
        {
            _held = false;
            Cancel();
            if (!e.GetCurrentPoint(row).Properties.IsLeftButtonPressed) return;
            start = e.GetPosition(row);
            timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
            timer.Tick += (_, _) =>
            {
                Cancel();
                _held = true;
                ShowActions(item);
            };
            timer.Start();
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        row.AddHandler(PointerMovedEvent, (_, e) =>
        {
            if (timer is null) return;
            var moved = e.GetPosition(row) - start;
            // Scrolling the list is not a hold.
            if (Math.Abs(moved.X) > 10 || Math.Abs(moved.Y) > 10) Cancel();
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        row.AddHandler(PointerReleasedEvent, (_, _) => Cancel(), RoutingStrategies.Tunnel, handledEventsToo: true);
        row.PointerCaptureLost += (_, _) => Cancel();
        row.ContextRequested += (_, e) =>
        {
            e.Handled = true;
            if (!_overlay.IsVisible) ShowActions(item);
        };
    }

    /// <summary>The row with its on/off switch on the right, and a line under it.</summary>
    private Control RowWithSwitch(Button row, SettingItem item)
    {
        var toggle = Switch(item.Enabled, () => SetEnabled(item, !item.Enabled));
        toggle.Margin = new Thickness(4, 0, 12, 0);
        Avalonia.Automation.AutomationProperties.SetName(toggle, item.Enabled ? "Turn off" : "Turn on");
        var line = new DockPanel();
        DockPanel.SetDock(toggle, Avalonia.Controls.Dock.Right);
        line.Children.Add(toggle);
        line.Children.Add(row);
        return new Border { Child = line, BorderBrush = AppTheme.Line, BorderThickness = new Thickness(0, 0, 0, 1) };
    }

    /// <summary>A row's actions, in a card over the list (stays open when the finger lifts; tap outside to close).</summary>
    private void ShowActions(SettingItem item)
    {
        var actions = new List<(string Label, Action Act, bool Danger)>
        {
            (item.Enabled ? "Turn off" : "Turn on", () => SetEnabled(item, !item.Enabled), false),
        };
        if (item is ClassFolder folder)
        {
            actions.Add(("Rename…", () => Edit(folder, isNew: false, inClass: null), false));
            actions.Add(("Move to class…", () => PickClass(folder.Parent, into => MoveTo(folder, into), folder), false));
        }
        else
        {
            actions.Add(("Edit", () => Edit(item, isNew: false, inClass: null), false));
            actions.Add(("Duplicate", () => Duplicate(item), false));
            actions.Add(("Move to class…", () => PickClass(item.Parent, into => MoveTo(item, into), null), false));
            if (item is Trigger)
                actions.Add(("Test against a line…", () => { Edit(item, isNew: false, inClass: null); Dispatcher.UIThread.Post(() => _testLine.Focus()); }, false));
        }
        actions.Add(("Delete…", () => ConfirmDelete(item), true));

        var list = new StackPanel { Spacing = 2, Margin = new Thickness(0, 10, 0, 0) };
        foreach (var (label, act, danger) in actions)
        {
            var button = new Button
            {
                Content = label, MinHeight = 48, Padding = new Thickness(12, 0), FontSize = 16,
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left,
                VerticalContentAlignment = VerticalAlignment.Center, CornerRadius = new CornerRadius(9),
                Background = Brushes.Transparent, BorderThickness = new Thickness(0),
                Foreground = danger ? AppTheme.Warning : AppTheme.Text,
            };
            // Each action closes the card first: some open another (Move to class, Delete's question).
            button.Click += (_, _) => { CloseOverlay(); act(); };
            list.Children.Add(button);
        }
        var (title, _) = item is ClassFolder f ? (f.Name, "") : RowText(item);
        ShowOverlay(new Border
        {
            Width = 310, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Padding = new Thickness(10, 14, 10, 8),
            CornerRadius = new CornerRadius(16), Background = AppTheme.Bar, BorderBrush = AppTheme.Border, BorderThickness = new Thickness(1),
            BoxShadow = BoxShadows.Parse("0 16 40 0 #B0000000"),
            Child = new StackPanel
            {
                Children =
                {
                    new TextBlock { Text = title, FontSize = 15, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(12, 0), Foreground = AppTheme.Muted },
                    list,
                },
            },
        });
    }

    private void SetEnabled(SettingItem item, bool on)
    {
        item.Enabled = on;
        _session.NotifySettingsChanged(item);
        _save();
        Refresh();
    }

    private void Duplicate(SettingItem item)
    {
        var copy = item.Clone();
        var parent = item.Parent ?? Root;
        var index = parent.Children.ToList().IndexOf(item);
        if (index >= 0) parent.Insert(index + 1, copy);
        else parent.Add(copy);
        _session.NotifySettingsChanged(copy);
        _save();
        Refresh();
        Edit(copy, isNew: false, inClass: null);
    }

    private void MoveTo(SettingItem item, ClassFolder? into)
    {
        var target = into ?? Root;
        if (ReferenceEquals(item.Parent, target)) return;
        target.Add(item);
        _session.NotifySettingsChanged(item);
        _save();
        Refresh();
    }

    private void ConfirmDelete(SettingItem item)
    {
        var inside = item is ClassFolder folder ? folder.Descendants().Count(d => d is not ClassFolder) : 0;
        var what = item is ClassFolder f ? $"the class {f.Name}" + (inside > 0 ? $" and the {inside} setting{(inside == 1 ? "" : "s")} in it" : "")
            : $"this {SettingsEditorView.KindName(item.Kind).ToLowerInvariant()}";
        Ask($"Delete {what}?", "It cannot be undone.", ("Delete", true, () => Delete(item)), ("Cancel", false, () => { }));
    }

    private void Delete(SettingItem item)
    {
        item.Parent?.Remove(item);
        _session.NotifySettingsChanged();
        _save();
        if (ReferenceEquals(item, _item)) ShowList();
        Refresh();
    }

    // ------------------------------------------------------------------ the editor

    private void Edit(SettingItem item, bool isNew, ClassFolder? inClass)
    {
        _loading = true;
        _item = item;
        _isNew = isNew;
        _confirmDelete = false;
        _target = isNew ? inClass : item.Parent is { IsRoot: false } p ? p : null;
        var kind = SettingsEditorView.KindName(item.Kind);
        _editTitle.Text = isNew ? $"New {kind.ToLowerInvariant()}" : kind;
        _nameLabel.Text = item switch
        {
            Trigger => "PATTERN",
            EventSetting => "EVENT",
            AzMud.Core.Model.MenuItem or AzMud.Core.Model.Button => "CAPTION",
            ClassFolder => "CLASS NAME",
            Macro => "KEY (F1, CTRL-A, ALT-F2, KEY_PAD8…)",
            _ => "NAME",
        };
        _name.Text = item switch
        {
            Trigger t => t.Pattern,
            EventSetting e => e.EventName,
            AzMud.Core.Model.MenuItem m => m.Caption,
            AzMud.Core.Model.Button b => b.Caption,
            _ => item.Name,
        };
        _patternTypes.IsVisible = _testBlock.IsVisible = item is Trigger;
        _regex = item is Trigger { PatternType: TriggerPatternType.Regex };
        ShowRegex();
        _testLine.Text = "";
        _valueBlock.IsVisible = item is Variable or PathSetting;
        _valueLabel.Text = item is PathSetting ? "SPEEDWALK (3n2e.s)" : "VALUE";
        _value.Text = item switch { Variable v => v.Value, PathSetting w => w.Speedwalk, _ => "" };
        var scripted = item as ScriptedSetting;
        _scriptBlock.IsVisible = scripted is not null;
        _script.Text = scripted?.Script ?? "";
        _language.SelectedIndex = scripted?.Language == ScriptLanguage.Lua ? 1 : 0;
        _enabled = item.Enabled;
        SetSwitch(_enabledSwitch, _enabled);
        ShowTarget();
        _hint.Text = isNew ? SettingsEditorView.Hint(item) : "";
        _hint.IsVisible = isNew;
        _message.Text = "";
        _delete.IsVisible = !isNew;
        _delete.Content = "Delete";
        _loading = false;
        SetDirty(isNew);
        RunTest();
        Arrange();
        if (_split) Refresh(); // the open setting is marked in the list
        _editScroll.Offset = default;
    }

    private void ShowList()
    {
        _item = null;
        Arrange();
        Refresh();
    }

    /// <summary>Back: straight to the list, or first ask about unsaved changes.</summary>
    private void Back()
    {
        if (!_dirty)
        {
            ShowList();
            return;
        }
        Ask(_isNew ? "Keep this new setting?" : "Save your changes?", "",
            ("Save", true, () => Save()), ("Discard", false, ShowList), ("Keep editing", false, () => { }));
    }

    private void Changed()
    {
        if (!_loading) SetDirty(true);
    }

    private void SetDirty(bool dirty)
    {
        _dirty = dirty;
        _dirtyDot.IsVisible = dirty;
    }

    private void SetRegex(bool regex)
    {
        if (_regex == regex) return;
        _regex = regex;
        ShowRegex();
        Changed();
        RunTest();
    }

    private void ShowRegex()
    {
        StyleChip(_regexChip, _regex);
        StyleChip(_patternChip, !_regex);
    }

    private void ShowTarget()
    {
        var folder = _target;
        _classButton.Content = ClassLine(folder is null ? "Top level" : folder.FullPath.Replace("/", " › "), folder is not null && !folder.IsEffectivelyEnabled);
    }

    /// <summary>Tries the trigger's pattern on the pasted line: whether it matches, and what %1, %2… would be.</summary>
    private void RunTest()
    {
        if (!_testBlock.IsVisible) return;
        var line = _testLine.Text ?? "";
        var pattern = _name.Text ?? "";
        if (line.Length == 0)
        {
            ShowTest(null, "Paste a line to see whether the pattern matches it.", "");
            return;
        }
        if (pattern.Length == 0)
        {
            ShowTest(null, "The pattern is empty.", "");
            return;
        }
        Regex regex;
        try
        {
            var caseSensitive = _item is Trigger t && t.Has(TriggerFlags.CaseSensitive);
            regex = new PatternCompiler(new TestVariables(_session)).Compile(pattern, _regex, caseSensitive);
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or InvalidOperationException)
        {
            ShowTest(false, "The pattern has a mistake: " + ex.Message, "");
            return;
        }
        Match match;
        try
        {
            match = regex.Match(line);
        }
        catch (RegexMatchTimeoutException)
        {
            ShowTest(false, "The pattern took too long on this line.", "");
            return;
        }
        if (!match.Success)
        {
            ShowTest(false, "✗  No match: the trigger would not fire on this line.", "");
            return;
        }
        var captures = new List<string>();
        for (var i = 1; i < match.Groups.Count && captures.Count < 9; i++)
        {
            var group = match.Groups[i];
            if (int.TryParse(group.Name, out _)) captures.Add($"%{captures.Count + 1} = {group.Value}");
        }
        var off = _target;
        while (off is { Enabled: true }) off = off.Parent;
        if (!_enabled) ShowTest(null, "✓  Matches, but this trigger is off.", string.Join("\n", captures));
        else if (off is not null) ShowTest(null, $"✓  Matches, but it won't fire: the class {off.Name} is off.", string.Join("\n", captures));
        else ShowTest(true, "✓  Matches: the trigger would fire.", string.Join("\n", captures));
    }

    /// <summary>
    /// What <c>@variables</c> in a tested pattern stand for (a list's items, a record's keys, or the value), found whether
    /// or not their class is on: that a class is off is said beside the result.
    /// </summary>
    private sealed class TestVariables(IMudSession session) : IPatternEnvironment
    {
        public IReadOnlyList<string>? GetVariableItems(string name)
        {
            if (session.Profile.FindVariable(name[(name.LastIndexOf('/') + 1)..]) is not { } variable) return null;
            var text = variable.Value ?? "";
            var value = ZValue.FromString(text);
            if (variable.Type == VariableType.Record || value.LooksLikeRecord) return value.AsRecord().Keys.ToList();
            if (variable.Type is VariableType.StringList or VariableType.Array || value.LooksLikeList) return value.AsList().Strings.ToList();
            return text.Length == 0 ? [] : [text];
        }

        public string CallFunction(string call) => "";

        public IEnumerable<string> DirectionCommands => ["n", "s", "e", "w", "ne", "nw", "se", "sw", "u", "d", "north", "south", "east", "west",
            "northeast", "northwest", "southeast", "southwest", "up", "down"];
    }

    private void ShowTest(bool? matched, string text, string captures)
    {
        _testResult.Text = text;
        _testResult.Foreground = matched switch { true => Good, false => AppTheme.Warning, _ => AppTheme.Muted };
        _testCaptures.Text = captures;
        _testCaptures.IsVisible = captures.Length > 0;
        _testResultBox.BorderBrush = matched == true ? Good : AppTheme.Border;
        _testResultBox.Background = matched == true ? GoodBack : Brushes.Transparent;
    }

    private bool Save()
    {
        if (_item is not { } item) return false;
        var name = _name.Text?.Trim() ?? "";
        if (name.Length == 0)
        {
            _message.Text = $"The {_nameLabel.Text?.ToLowerInvariant() ?? "name"} is empty.";
            return false;
        }
        if (item is ClassFolder moving && _target is { } into && (ReferenceEquals(into, moving) || SettingsEditorView.IsInside(into, moving)))
        {
            _message.Text = "A class cannot go inside itself.";
            return false;
        }
        switch (item)
        {
            case Trigger trigger:
                trigger.Pattern = name;
                trigger.PatternType = _regex ? TriggerPatternType.Regex : TriggerPatternType.ZMud;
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
        item.Enabled = _enabled;
        var target = _target is not null && IsInTree(_target) ? _target : Root;
        if (!ReferenceEquals(item.Parent, target)) target.Add(item);

        _session.NotifySettingsChanged(item);
        var saved = _save();
        // Back to the class it is in, with the change in the list.
        _folder = target.IsRoot ? null : target;
        _search.Text = "";
        // Side by side the setting stays open (saved); a page at a time it goes back to the list.
        if (_split) Edit(item, isNew: false, inClass: null);
        else ShowList();
        if (!saved) Ask("Applied, but not saved", "The change works in this session, but the session could not be saved.", ("OK", true, () => { }));
        return true;
    }

    private void DeleteFromEditor()
    {
        if (_item is not { } item || _isNew) return;
        if (!_confirmDelete)
        {
            _confirmDelete = true;
            _delete.Content = item is ClassFolder folder && folder.Descendants().Any(d => d is not ClassFolder)
                ? $"Tap again to delete the class and its {folder.Descendants().Count(d => d is not ClassFolder)} settings"
                : "Tap again to delete";
            return;
        }
        Delete(item);
    }

    // ------------------------------------------------------------------ the class picker and questions

    /// <summary>
    /// A sheet listing the class tree (Top level first; classes that are off say so): picking one calls
    /// <paramref name="picked"/>. <paramref name="moving"/> is a class being moved, which cannot go inside itself.
    /// </summary>
    private void PickClass(ClassFolder? current, Action<ClassFolder?> picked, ClassFolder? moving, string heading = "Move to class")
    {
        var list = new StackPanel();
        void Option(ClassFolder? folder, int depth)
        {
            var name = folder?.Name ?? "Top level";
            var selected = ReferenceEquals(folder, current) || folder is null && current is { IsRoot: true };
            var blocked = moving is not null && folder is not null && (ReferenceEquals(folder, moving) || SettingsEditorView.IsInside(folder, moving));
            var row = new DockPanel();
            if (selected)
            {
                var tick = new TextBlock { Text = "✓", Foreground = AppTheme.AccentText, FontSize = 18, VerticalAlignment = VerticalAlignment.Center };
                DockPanel.SetDock(tick, Avalonia.Controls.Dock.Right);
                row.Children.Add(tick);
            }
            else if (folder is not null && !folder.Enabled)
            {
                var off = new TextBlock { Text = "off", Foreground = AppTheme.Warning, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
                DockPanel.SetDock(off, Avalonia.Controls.Dock.Right);
                row.Children.Add(off);
            }
            var icon = new PathIcon { Data = Icons.Sessions, Width = 20, Height = 20, Foreground = Folder, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(icon, Avalonia.Controls.Dock.Left);
            row.Children.Add(icon);
            row.Children.Add(new TextBlock { Text = name, FontSize = 16, VerticalAlignment = VerticalAlignment.Center });
            var button = new Button
            {
                Content = row, MinHeight = 50, Padding = new Thickness(16 + 22 * depth, 0, 16, 0),
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                VerticalContentAlignment = VerticalAlignment.Center, CornerRadius = new CornerRadius(0),
                Background = selected ? AppTheme.KeyMain : Brushes.Transparent, BorderBrush = AppTheme.Line, BorderThickness = new Thickness(0, 1, 0, 0),
                IsEnabled = !blocked, Opacity = folder is not null && !folder.IsEffectivelyEnabled ? 0.6 : 1,
            };
            button.Click += (_, _) => { CloseOverlay(); picked(folder); };
            list.Children.Add(button);
        }
        Option(null, 0);
        void Walk(ClassFolder parent, int depth)
        {
            foreach (var folder in SettingsEditorView.ByName(parent.Children.OfType<ClassFolder>()))
            {
                Option(folder, depth);
                Walk(folder, depth + 1);
            }
        }
        Walk(Root, 0);

        // A new class, by name (Combat/Healing for one inside another).
        var newName = Field(mono: false);
        newName.PlaceholderText = "New class (Combat/Healing for one inside another)";
        var add = new Button
        {
            Content = "Add", Height = 40, Padding = new Thickness(16, 0), CornerRadius = new CornerRadius(8), Background = AppTheme.Accent,
            Foreground = AppTheme.OnAccent, BorderThickness = new Thickness(0), VerticalContentAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0),
        };
        add.Click += (_, _) =>
        {
            var path = newName.Text?.Trim().Trim('/') ?? "";
            if (path.Length == 0) return;
            var folder = Root.ResolveClass(path, create: true);
            if (folder is null) return;
            _session.NotifySettingsChanged(folder);
            _save();
            CloseOverlay();
            picked(folder);
        };
        var addRow = new DockPanel { Margin = new Thickness(16, 10, 16, 16) };
        DockPanel.SetDock(add, Avalonia.Controls.Dock.Right);
        addRow.Children.Add(add);
        addRow.Children.Add(newName);
        list.Children.Add(addRow);

        var title = new TextBlock { Text = heading, Classes = { "title" }, FontSize = 16, FontWeight = FontWeight.Bold, VerticalAlignment = VerticalAlignment.Center };
        var close = IconButton(Icons.ChevronDown, "Close", CloseOverlay);
        var head = new DockPanel { Margin = new Thickness(16, 6, 6, 6) };
        DockPanel.SetDock(close, Avalonia.Controls.Dock.Right);
        head.Children.Add(close);
        head.Children.Add(title);
        var sheetGrid = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        Place(sheetGrid, head, 0);
        Place(sheetGrid, new ScrollViewer { Content = list, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled }, 1);
        ShowOverlay(new Border
        {
            Child = sheetGrid, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 120, 0, 0),
            CornerRadius = new CornerRadius(18, 18, 0, 0), Background = AppTheme.Bar, BorderBrush = AppTheme.Border, BorderThickness = new Thickness(0, 1, 0, 0),
            BoxShadow = BoxShadows.Parse("0 -16 40 0 #99000000"),
        });
    }

    /// <summary>A question in a card over the page: the first answer marked as the main one.</summary>
    private void Ask(string question, string detail, params (string Label, bool Main, Action Act)[] answers)
    {
        var buttons = new StackPanel { Spacing = 8, Margin = new Thickness(0, 14, 0, 0) };
        foreach (var (label, main, act) in answers)
        {
            var button = new Button
            {
                Content = label, Height = 44, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center, CornerRadius = new CornerRadius(10), FontSize = 15, FontWeight = main ? FontWeight.Bold : FontWeight.Normal,
                Background = main ? (label == "Delete" ? AppTheme.Danger : AppTheme.Accent) : AppTheme.Key,
                Foreground = main ? AppTheme.OnAccent : AppTheme.Text, BorderBrush = AppTheme.Border, BorderThickness = new Thickness(main ? 0 : 1),
            };
            button.Click += (_, _) => { CloseOverlay(); act(); };
            buttons.Children.Add(button);
        }
        ShowOverlay(new Border
        {
            Width = 320, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Padding = new Thickness(18),
            CornerRadius = new CornerRadius(16), Background = AppTheme.Bar, BorderBrush = AppTheme.Border, BorderThickness = new Thickness(1),
            BoxShadow = BoxShadows.Parse("0 16 40 0 #B0000000"),
            Child = new StackPanel
            {
                Children =
                {
                    new TextBlock { Text = question, FontSize = 17, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap },
                    new TextBlock { Text = detail, FontSize = 14, Foreground = AppTheme.Muted, TextWrapping = TextWrapping.Wrap, IsVisible = detail.Length > 0, Margin = new Thickness(0, 6, 0, 0) },
                    buttons,
                },
            },
        });
    }

    private void ShowOverlay(Control card)
    {
        var shade = new Border { Background = Dim };
        // Closes on a tap outside the card: pressed and lifted on the shade (the lift ending a hold is not that).
        var pressed = false;
        shade.PointerPressed += (_, e) => { pressed = true; e.Handled = true; };
        shade.PointerReleased += (_, e) =>
        {
            if (!pressed) return;
            pressed = false;
            e.Handled = true;
            CloseOverlay();
        };
        _overlay.Children.Clear();
        _overlay.Children.Add(shade);
        _overlay.Children.Add(card);
        _overlay.IsVisible = true;
    }

    private void CloseOverlay()
    {
        _overlay.IsVisible = false;
        _overlay.Children.Clear();
    }

    // ------------------------------------------------------------------ small parts

    private static string Plural(SettingKind kind) => kind switch
    {
        SettingKind.Alias => "Aliases",
        SettingKind.Class => "Classes",
        SettingKind.Menu => "Menu items",
        _ => SettingsEditorView.KindName(kind) + "s",
    };

    private static Control KindIcon(SettingKind kind)
    {
        Geometry? geometry = kind switch
        {
            SettingKind.Trigger => Icons.Triggers,
            SettingKind.Path => Icons.Paths,
            SettingKind.Macro => Icons.Macros,
            SettingKind.Button => Icons.Buttons,
            _ => null,
        };
        if (geometry is not null) return new PathIcon { Data = geometry, Width = 20, Height = 20, Foreground = AppTheme.Muted };
        var text = kind switch
        {
            SettingKind.Alias => "abc", SettingKind.Variable => "@", SettingKind.Event => "ev", SettingKind.Function => "f()",
            SettingKind.Alarm => "⏰", SettingKind.Menu => "≡", _ => "•",
        };
        return new TextBlock
        {
            Text = text, Width = 22, TextAlignment = TextAlignment.Center, FontSize = text.Length > 2 ? 11 : 15,
            FontWeight = FontWeight.Bold, Foreground = AppTheme.Muted,
        };
    }

    private static Control ClassLine(string path, bool off)
    {
        var line = new DockPanel();
        var arrow = new PathIcon { Data = Icons.ChevronRight, Width = 16, Height = 16, Foreground = AppTheme.Muted };
        DockPanel.SetDock(arrow, Avalonia.Controls.Dock.Right);
        line.Children.Add(arrow);
        if (off)
        {
            var note = new TextBlock { Text = "off", FontSize = 12, Foreground = AppTheme.Warning, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(note, Avalonia.Controls.Dock.Right);
            line.Children.Add(note);
        }
        var icon = new PathIcon { Data = Icons.Sessions, Width = 20, Height = 20, Foreground = Folder, Margin = new Thickness(0, 0, 10, 0) };
        DockPanel.SetDock(icon, Avalonia.Controls.Dock.Left);
        line.Children.Add(icon);
        line.Children.Add(new TextBlock { Text = path, FontSize = 15, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
        return line;
    }

    /// <summary>An on/off switch drawn in the app's colours (a pill with a knob).</summary>
    internal static Button Switch(bool on, Action toggle)
    {
        var button = new Button
        {
            Width = 48, Height = 44, Padding = new Thickness(0), Background = Brushes.Transparent, BorderThickness = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center, HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
        };
        button.Click += (_, _) => toggle();
        SetSwitch(button, on);
        return button;
    }

    internal static void SetSwitch(Button button, bool on)
    {
        button.Content = new Border
        {
            Width = 44, Height = 26, CornerRadius = new CornerRadius(13), Background = on ? AppTheme.Accent : Track,
            Child = new Border
            {
                Width = 20, Height = 20, CornerRadius = new CornerRadius(10), Background = on ? AppTheme.OnAccent : AppTheme.Muted,
                HorizontalAlignment = on ? HorizontalAlignment.Right : HorizontalAlignment.Left, Margin = new Thickness(3, 0),
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
    }

    private static Button KindChip(string label, int count, bool on, Action pick)
    {
        var chip = new Button
        {
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 5,
                Children =
                {
                    new TextBlock { Text = label, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center },
                    new TextBlock { Text = count.ToString(), Opacity = 0.75, VerticalAlignment = VerticalAlignment.Center },
                },
            },
            Height = 34, Padding = new Thickness(12, 0), CornerRadius = new CornerRadius(17), FontSize = 14,
            VerticalContentAlignment = VerticalAlignment.Center,
            Background = on ? AppTheme.Accent : AppTheme.Key, Foreground = on ? AppTheme.OnAccent : AppTheme.Text,
            BorderBrush = on ? AppTheme.Accent : AppTheme.Border, BorderThickness = new Thickness(1),
        };
        chip.Click += (_, _) => pick();
        return chip;
    }

    private static Button TypeChip(string label, Action pick)
    {
        var chip = new Button
        {
            Content = label, Height = 32, Padding = new Thickness(12, 0), CornerRadius = new CornerRadius(16), FontSize = 13,
            VerticalContentAlignment = VerticalAlignment.Center, BorderThickness = new Thickness(1),
        };
        chip.Click += (_, _) => pick();
        return chip;
    }

    private static void StyleChip(Button chip, bool on)
    {
        chip.Background = on ? AppTheme.KeyMain : Brushes.Transparent;
        chip.BorderBrush = on ? AppTheme.Accent : AppTheme.Border;
        chip.Foreground = on ? AppTheme.Text : AppTheme.Muted;
    }

    internal static Control Bar(Control left, Control title, Control right)
    {
        var bar = new DockPanel { MinHeight = 56, Margin = new Thickness(6, 4, 10, 4) };
        DockPanel.SetDock(left, Avalonia.Controls.Dock.Left);
        DockPanel.SetDock(right, Avalonia.Controls.Dock.Right);
        bar.Children.Add(left);
        bar.Children.Add(right);
        title.Margin = new Thickness(6, 0, 6, 0);
        bar.Children.Add(title);
        return new Border { Child = bar, Background = AppTheme.Bar, BorderBrush = AppTheme.Line, BorderThickness = new Thickness(0, 0, 0, 1) };
    }

    internal static TextBlock Title(string text) => new()
    {
        Text = text, Classes = { "title" }, FontSize = 17, FontWeight = FontWeight.Bold, LetterSpacing = 1,
        VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
    };

    internal static Button IconButton(Geometry icon, string name, Action act)
    {
        var button = new Button
        {
            Content = new PathIcon { Data = icon, Width = 20, Height = 20 }, Width = 44, Height = 44, CornerRadius = new CornerRadius(22),
            Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(0),
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Avalonia.Automation.AutomationProperties.SetName(button, name);
        button.Click += (_, _) => act();
        return button;
    }

    internal static Button TextButton(string text, Action act)
    {
        var button = new Button
        {
            Content = text, Height = 36, Padding = new Thickness(14, 0), CornerRadius = new CornerRadius(8), FontWeight = FontWeight.SemiBold,
            Background = AppTheme.Key, BorderBrush = AppTheme.Border, BorderThickness = new Thickness(1), VerticalContentAlignment = VerticalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        button.Click += (_, _) => act();
        return button;
    }

    internal static TextBlock Caption(string text) => new()
    {
        Text = text, FontSize = 12, FontWeight = FontWeight.Bold, LetterSpacing = 1, Foreground = AppTheme.Muted,
    };

    private static TextBox Field(bool mono, bool multiline = false)
    {
        var box = new TextBox
        {
            MinHeight = 44, CornerRadius = new CornerRadius(10), Background = AppTheme.InputBackground, BorderBrush = AppTheme.Border,
            VerticalContentAlignment = multiline ? VerticalAlignment.Top : VerticalAlignment.Center, FontSize = 15,
            AcceptsReturn = multiline, TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap,
        };
        if (mono) box.FontFamily = OutputView.Mono;
        if (multiline) box.MinHeight = 64;
        SettingsEditorView.NoAutoCorrect(box);
        return box;
    }

    private static StackPanel Block(params Control[] children)
    {
        var block = new StackPanel { Spacing = 6 };
        foreach (var child in children) block.Children.Add(child);
        return block;
    }

    private static void Place(Grid grid, Control child, int row)
    {
        Grid.SetRow(child, row);
        grid.Children.Add(child);
    }
}
