using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Platform;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Input.TextInput;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using AzMud.App.Session;
using AzMud.Core.Model;
using AzMud.Core.Text;
using AzMud.App.Docking;
using AzMud.Mobile.Docking;
using AzMud.Mobile.Sessions;
using AzMud.ZScript.Runtime;
using DockControl = Dock.Avalonia.Controls.DockControl;
using StyledTextBlock = AzMud.App.Controls.StyledTextBlock;
using Button = Avalonia.Controls.Button;
using MenuItem = Avalonia.Controls.MenuItem;

namespace AzMud.Mobile.Views;

/// <summary>
/// One session, laid out like the desktop app: a toolbar (Sessions, the settings editors, import and export, view and
/// connection buttons), the status bar along the bottom, and between them a dock layout (<see cref="SessionDock"/>):
/// the output with the command line in the centre and the panes around it (gauges, named windows from #CAPTURE,
/// #WINDOW and MXP &lt;DEST&gt;, the package editor), which can be dragged to other docks or into each other's tabs,
/// resized and closed. Toolbar › Windows shows and hides them. The layout is saved with the session.
/// </summary>
internal sealed class SessionView : UserControl
{
    private const double WideLayout = 900;

    private static readonly string[] QuickCommands = ["look", "n", "s", "e", "w", "ne", "nw", "se", "sw", "u", "d"];

    private readonly MainView _main;
    private readonly DelegateCommand _linkCommand;
    private readonly OutputView _output;
    private readonly TextBox _input;
    private readonly Control _quickRow;
    /// <summary>
    /// The profile's push buttons in enabled classes, each floating over the output where it was dragged to
    /// ("phone.float.&lt;name&gt;" = "x,y").
    /// </summary>
    private readonly Canvas _floatLayer = new();
    private readonly Canvas _levelUpLayer = new();
    private readonly List<(Border View, string Key)> _floating = [];
    private string? _scriptButtonsShown;
    private const string FloatOption = "phone.float.";
    private readonly Border? _movePad;
    private readonly Button? _movePadButton;
    private readonly Grid _gauges = new() { Margin = new Thickness(12, 8), ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
    private readonly Dictionary<string, (ProgressBar Bar, TextBlock Caption, TextBlock Percent)> _gaugeViews = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (WindowPane Pane, OutputView View)> _windowViews = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<(string Id, string Text)> _statusItems = [];
    private Border? _statusStrip;
    private const double StatusFontSizePhone = 11;
    private readonly StackPanel _statusItemsPanel = new() { Orientation = Orientation.Horizontal, Spacing = 18, VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel _statusWindowLines = new();
    /// <summary>The Affects window's spells, fighting, language and Level Up (GMCP); its view is the status window pane.</summary>
    private readonly Affects.AffectsTracker _affects = new();
    private Affects.AffectsView? _affectsView;
    private StatusWindowPane? _statusWindowPane;
    private readonly TextBlock _connection, _status, _size, _logIndicator;
    private readonly DispatcherTimer _statusTimer;
    private readonly Ellipse _connectionDot = new() { Width = 9, Height = 9, Margin = new Thickness(0, 0, 6, 0) };
    private readonly ToolButton _connectButton;
    private readonly SessionDock _dock;
    private readonly DockControl _dockControl;
    private readonly GaugesPane _gaugesPane;
    private readonly HashSet<string> _closedByUser = new(StringComparer.Ordinal);

    /// <summary>The Gauges window was closed (its ✕, or Windows): it stays closed, next time too, until Windows shows it again.</summary>
    private const string GaugesOffOption = "tablet.gauges.off";

    private bool GaugesOff => Session.Profile.Options.GetValueOrDefault(GaugesOffOption) == "1";

    private void SetGaugesOff(bool off)
    {
        if (off == GaugesOff) return;
        if (off) Session.Profile.Options[GaugesOffOption] = "1";
        else Session.Profile.Options.Remove(GaugesOffOption);
        _saveTimer.Stop();
        _saveTimer.Start();
    }
    private readonly DockPanel _root;
    private readonly Border _toolbar;
    private ToolButton? _mapButton, _walkButton, _levelUpButton;

    // ---- a tablet's vitals strip, under the toolbar: each gauge's number, a thin bar, and the tick at the end
    private readonly Grid _vitalsCells = new() { Margin = new Thickness(4) };
    private readonly Border _vitalsStrip = new() { IsVisible = false, BorderThickness = new Thickness(0, 0, 0, 1) };
    private readonly TextBlock _stripTick = new() { FontSize = 20, FontWeight = FontWeight.Bold, HorizontalAlignment = HorizontalAlignment.Center };
    private Control? _stripTickCell;
    private readonly Dictionary<string, VitalCell> _vitals = new(StringComparer.OrdinalIgnoreCase);

    private sealed class VitalCell
    {
        public required Border Cell;
        public required PathIcon Icon;
        public required TextBlock Value, Max, Percent;
        public required Border Track, Fill;
        public required bool IsHp;
        public required int Column;
        public double Share;
    }

    /// <summary>A gauge in the tablet's vitals strip (made the first time; the first four gauges).</summary>
    private void UpdateStripGauge(string id, string caption, double value, double max, string? color)
    {
        if (!_vitals.TryGetValue(id, out var v))
        {
            if (_vitals.Count >= 4) return;
            var column = _vitals.Count;
            var name = (caption.Length > 0 ? DisplayText.StripAnsi(caption) : id).ToUpperInvariant();
            var hp = name.StartsWith("HP") || name.Contains("HEALTH") || name.StartsWith("HIT") || column == 0 && !name.StartsWith("M");
            var icon = new PathIcon
            {
                Data = hp ? Icons.Heart : name.StartsWith("MV") || name.StartsWith("MOV") ? Icons.Boot : name.StartsWith("M") ? Icons.Star : Icons.Heart,
                Width = 14, Height = 14, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0),
            };
            var valueText = new TextBlock { FontSize = 22, FontWeight = FontWeight.Bold, VerticalAlignment = VerticalAlignment.Bottom };
            var maxText = new TextBlock { FontSize = 12, Foreground = AppTheme.Muted, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(5, 0, 0, 3) };
            var percent = new TextBlock { FontSize = 13, FontWeight = FontWeight.Bold, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 3) };
            DockPanel.SetDock(percent, Avalonia.Controls.Dock.Right);
            var top = new DockPanel { Children = { percent, new StackPanel { Orientation = Orientation.Horizontal, Children = { icon, valueText, maxText } } } };
            var fill = new Border { Height = 6, CornerRadius = new CornerRadius(3), HorizontalAlignment = HorizontalAlignment.Left };
            var track = new Border { Height = 6, CornerRadius = new CornerRadius(3), Background = AppTheme.Track, Child = fill, Margin = new Thickness(0, 5, 0, 0) };
            var cell = new Border
            {
                Padding = new Thickness(10, 6), CornerRadius = new CornerRadius(10), Margin = new Thickness(2, 0),
                Child = new StackPanel { Children = { top, track } },
            };
            v = new VitalCell { Cell = cell, Icon = icon, Value = valueText, Max = maxText, Percent = percent, Track = track, Fill = fill, IsHp = hp, Column = column };
            var cellRef = v;
            track.SizeChanged += (_, _) => cellRef.Fill.Width = Math.Max(0, cellRef.Track.Bounds.Width * cellRef.Share);
            _vitals[id] = v;
            // Columns: one a gauge, then the tick at the end.
            _vitalsCells.ColumnDefinitions.Insert(column, new ColumnDefinition(GridLength.Star));
            Grid.SetColumn(cell, column);
            _vitalsCells.Children.Add(cell);
            if (_stripTickCell is not null) Grid.SetColumn(_stripTickCell, _vitals.Count);
            _vitalsStrip.IsVisible = true;
            ShowTick();
        }
        var brush = color is { Length: > 0 } && Color.TryParse(color, out var c) ? new SolidColorBrush(c) : GaugeBrush(caption, v.Column);
        v.Share = max > 0 ? Math.Clamp(value / max, 0, 1) : 0;
        v.Value.Text = $"{value:N0}";
        v.Max.Text = max > 0 ? $"/ {max:N0}" : "";
        v.Percent.Text = $"{Math.Round(v.Share * 100)}%";
        v.Percent.Foreground = brush;
        v.Icon.Foreground = brush;
        v.Fill.Background = brush;
        v.Fill.Width = Math.Max(0, v.Track.Bounds.Width * v.Share);
        // Low HP: the cell tinted red, its number in red.
        var low = v.IsHp && v.Share < 0.3;
        v.Cell.Background = low ? new SolidColorBrush(Color.FromArgb(0x2E, 0xFF, 0x5A, 0x4A)) : Brushes.Transparent;
        v.Value.Foreground = low ? AppTheme.Hp : AppTheme.Text;
    }

    /// <summary>The strip's frame and its tick cell (a tablet; shown once the first gauge comes).</summary>
    private Control VitalsStrip()
    {
        var tickCell = new Border
        {
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF)), BorderThickness = new Thickness(1, 0, 0, 0),
            Padding = new Thickness(12, 0), VerticalAlignment = VerticalAlignment.Stretch, IsVisible = false,
            Child = new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Center,
                Children = { new TextBlock { Text = "TICK", FontSize = 11, Foreground = AppTheme.Muted, HorizontalAlignment = HorizontalAlignment.Center }, _stripTick },
            },
        };
        _stripTickCell = tickCell;
        _vitalsCells.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        Grid.SetColumn(tickCell, 0);
        _vitalsCells.Children.Add(tickCell);
        _vitalsStrip.Child = _vitalsCells;
        _vitalsStrip.Background = AppTheme.Bar;
        _vitalsStrip.BorderBrush = new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF));
        return _vitalsStrip;
    }

    // ---- a tablet's tick spot (the desktop's ⏱ on the status bar) and the trigger bolt beside the command line
    private readonly Border _tickSpot = new()
    {
        Padding = new Thickness(8, 1), CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1),
        VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0), IsVisible = false,
    };
    private readonly TextBlock _tickText = new() { FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    private DateTime? _tickAt;
    private DispatcherTimer? _tickTimer;
    private Button? _triggersBolt;

    private static readonly System.Text.RegularExpressions.Regex TickOnly =
        new(@"^\W*tick\s*:?\s*(\d+)\W*$", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>A status item that is only the game's tick ("Tick: 23", DSLPNP's TickBar): on a tablet, its own spot.</summary>
    private bool TickItem(string text)
    {
        if (_phone || TickOnly.Match(DisplayText.ToLine(OneLine(text)).Text.Trim()) is not { Success: true } match
            || !int.TryParse(match.Groups[1].Value, out var seconds)) return false;
        _tickAt = DateTime.UtcNow.AddSeconds(seconds);
        if (_tickTimer is null)
        {
            _tickTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _tickTimer.Tick += (_, _) => ShowTick();
            _tickTimer.Start();
        }
        ShowTick();
        return true;
    }

    /// <summary>The tick spot counting down; lit in the accent for the last five seconds; gone when the game stops sending it.</summary>
    private void ShowTick()
    {
        var left = _tickAt is { } at ? (int)Math.Ceiling((at - DateTime.UtcNow).TotalSeconds) : int.MinValue;
        if (left < -10 || !Session.IsConnected)
        {
            if (_stripTickCell is not null) _stripTickCell.IsVisible = false;
            _tickSpot.IsVisible = false;
            _tickAt = null;
            return;
        }
        left = Math.Max(0, left);
        // With the vitals strip up, the tick is at its end; otherwise its own spot on the status bar.
        if (_vitalsStrip.IsVisible && _stripTickCell is not null)
        {
            _tickSpot.IsVisible = false;
            _stripTickCell.IsVisible = true;
            _stripTick.Text = $"{left}";
            _stripTick.Foreground = left <= 5 ? AppTheme.Hp : AppTheme.AccentText;
            return;
        }
        _tickSpot.IsVisible = true;
        _tickText.Text = $"⏱ Tick {left}";
        var soon = left <= 5;
        _tickSpot.BorderBrush = AppTheme.Accent;
        _tickSpot.Background = soon ? AppTheme.Accent : Brushes.Transparent;
        _tickText.Foreground = soon ? AppTheme.OnAccent : AppTheme.AccentText;
    }

    /// <summary>The bolt: dimmed while the session's triggers are off (#IGNORE, or the bolt itself).</summary>
    private void ShowTriggersBolt()
    {
        if (_triggersBolt is not null && Session is MobileClientSession client) _triggersBolt.Opacity = client.TriggersEnabled ? 1 : 0.35;
    }

    /// <summary>The tablet toolbar's Map and Level Up: lit while their windows are open (Level Up also while it runs).</summary>
    private void LightToolbar()
    {
        if (_mapButton is not null) _mapButton.Lit = _mapWindow is not null;
        if (_walkButton is not null) _walkButton.Lit = _walkWindow is not null;
        if (_levelUpButton is not null) _levelUpButton.Lit = _levelUpWindow is not null || _levelUp?.IsActive == true;
    }
    private readonly Button _toolbarPill;
    private const string ToolbarOption = "ipad.toolbar";
    private const string AffectsOption = "phone.affects";
    private const string ChatHiddenOption = "phone.chat.hidden";
    private const string VitalsSizeOption = "phone.vitals.size";
    private const string ChatReplyOption = "phone.chat.reply";
    /// <summary>The languages a character can speak, per character: "phone.chat.languages.&lt;name&gt;" = "common|elvish|…".</summary>
    private const string ChatLanguagesOption = "phone.chat.languages.";

    private const string ChatOrderOption = "phone.chat.order";

    private const string MovePadOption = "phone.movepad.offset";
    private readonly TranslateTransform _movePadOffset = new();
    private readonly Panel _overlay = new();
    private ScriptQuestions? _questions;
    private readonly List<string> _history = [];
    private ISettingsEditor? _editor;
    private EditorPane? _editorPane;
    private FloatingWindow? _editorWindow;
    private const string EditorWindowOption = "tablet.editor.window";
    private readonly SessionPreferences _prefs;
    private readonly DispatcherTimer _saveTimer;
    private PreferencesPane? _prefsPane;
    private int _historyIndex;
    private bool _password;

    /// <summary>What the Apple Watch app shows of this session (the iOS app with a watch link only).</summary>
    private WatchFeed? _watch;

    /// <summary>Level Up (More › Level Up…): runs a levelling area on this session (real sessions only).</summary>
    private LevelUp.LevelUpEngine? _levelUp;
    /// <summary>The room the character is in (from the game's text), for Level Up's start check.</summary>
    private readonly LevelUp.RoomTracker _room = new();

    /// <summary>Where the character is on the world map (Maps.WorldMap), or -1.</summary>
    private int _mapRoom = -1;
    private MapPageView? _mapView;
    private MapPageHost? _mapHost;

    // The mini-map over the output (off until More › Mini-map turns it on), in a layer of its own.
    private readonly Canvas _miniLayer = new();
    private readonly MapMiniView _mini = new() { IsVisible = false };
    private const string MiniMapKey = "minimap", MiniMapOption = "phone.minimap", MiniMapSizeOption = "phone.minimap.size", MapSavedOption = "map.saved";
    private readonly Queue<string> _recentLines = new();
    private FloatingWindow? _mapWindow;
    private const string MapWindowOption = "tablet.map.window";
    private LevelUpView? _levelUpView;
    private FloatingWindow? _levelUpWindow;
    private const string LevelUpWindowOption = "tablet.levelup.window";
    private FloatingWindow? _walkWindow;
    private FastWalkView? _walkView;
    private const string WalkWindowOption = "tablet.fastwalk.window";
    private int _columns, _rows;
    private IInputPane? _inputPane;
    private readonly bool _phone;
    private readonly PhoneShell? _shell;
    private readonly OutputView? _allChat;

    /// <param name="phone">A phone-sized screen: tabs along the bottom (<see cref="PhoneShell"/>) instead of docked panes.</param>
    public SessionView(MainView main, IMudSession session, bool phone)
    {
        _main = main;
        _phone = phone;
        if (_phone)
        {
            // The phone's gauges are one row of columns (UpdatePhoneGauge), not the tablet's caption/bar/percent rows.
            _gauges.ColumnDefinitions.Clear();
            _gauges.Margin = new Thickness(2, 0);
        }
        Session = session;
        _prefs = new SessionPreferences(session.Profile);
        _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _saveTimer.Tick += (_, _) =>
        {
            _saveTimer.Stop();
            _main.Save(Session.Profile);
        };
        _linkCommand = new DelegateCommand(p => { if (p is string link) ActivateLink(link); });
        _output = new OutputView(_linkCommand);

        // ---- toolbar: the main things in reach, the rest under More
        _connectButton = new ToolButton(Icons.Power, "Connect", ToggleConnection);
        var left = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
        left.Children.Add(new ToolButton(Icons.Sessions, "Sessions", _main.ShowList));
        if (_phone) left.Children.Add(Divider());
        left.Children.Add(new ToolButton(Icons.Settings, "Settings", () => OpenEditor(null)));
        // A phone has room for the few main buttons only: the package editor's own kind filter reaches the rest. A
        // tablet has the desktop's toolbar, in its order: Sessions, Settings | Aliases … Buttons | Prefs | Map, Level Up.
        if (!_phone)
        {
            left.Children.Add(Divider());
            left.Children.Add(new ToolButton("abc", "Aliases", () => OpenEditor(SettingKind.Alias)));
            left.Children.Add(new ToolButton("@A", "Variables", () => OpenEditor(SettingKind.Variable)));
            left.Children.Add(new ToolButton(Icons.Paths, "Paths", () => OpenEditor(SettingKind.Path)));
            left.Children.Add(new ToolButton(Icons.Triggers, "Triggers", () => OpenEditor(SettingKind.Trigger)));
            left.Children.Add(new ToolButton(Icons.Macros, "Macros", () => OpenEditor(SettingKind.Macro)));
            left.Children.Add(new ToolButton(Icons.Buttons, "Buttons", () => OpenEditor(SettingKind.Button)));
            left.Children.Add(Divider());
        }
        left.Children.Add(new ToolButton(Icons.Prefs, "Prefs", OpenPreferences));
        left.Children.Add(WindowsButton());
        // A tablet's toolbar has Map and Level Up (a phone has them in its header, beside the shield): lit while open,
        // and Level Up while it runs.
        if (!_phone)
        {
            left.Children.Add(Divider());
            left.Children.Add(_mapButton = new ToolButton(Icons.Map, "Map", ToggleMap));
            OnHold(_mapButton, HoldMap);
            left.Children.Add(_walkButton = new ToolButton(Icons.FastWalk, "Fast Walk", ToggleFastWalk));
            left.Children.Add(_levelUpButton = new ToolButton(Icons.LevelUp, "Level Up", ToggleLevelUp));
            // The desktop's look: grey icons ("abc" and "@A" in italics), lit in the accent colour.
            foreach (var button in left.Children.OfType<ToolButton>()) button.UseDesktopLook();
        }
        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, Children = { _connectButton, MoreButton() } };
        var toolbarRow = new DockPanel { Margin = new Thickness(6, 3) };
        DockPanel.SetDock(right, Avalonia.Controls.Dock.Right);
        toolbarRow.Children.Add(right);
        toolbarRow.Children.Add(new ScrollViewer
        {
            Content = left, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
        });
        var toolbarBorder = _toolbar = new Border
        {
            Child = toolbarRow,
            Background = AppTheme.Bar,
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(0, 0, 0, 1),
        };

        // ---- movement buttons
        var quick = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(8, 6, 8, 0) };
        foreach (var command in QuickCommands)
        {
            var button = new Button { Content = command, MinWidth = 44, HorizontalContentAlignment = HorizontalAlignment.Center };
            button.Click += (_, _) => Send(command, remember: false);
            quick.Children.Add(button);
        }
        _quickRow = new ScrollViewer
        {
            Content = quick, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };

        // ---- command line: Return sends; Up and Down (hardware keyboard) go through the history.
        _input = new TextBox
        {
            PlaceholderText = "Type a command — Return to send", FontFamily = OutputView.Mono, FontSize = 16,
            Background = AppTheme.OutputBackground,
        };
        TextInputOptions.SetAutoCapitalization(_input, false);
        TextInputOptions.SetShowSuggestions(_input, false);
        // iOS puts the keyboard away when a Send (Done, Go, Search) key is pressed (Avalonia's iOS text input resigns
        // there), so the command line's key there is a plain Return: the keyboard stays up between commands, with no
        // flicker. Android keeps its Send key, which leaves the keyboard up.
        TextInputOptions.SetReturnKeyType(_input, OperatingSystem.IsIOS() ? TextInputReturnKeyType.Return : TextInputReturnKeyType.Send);
        _input.AddHandler(KeyDownEvent, OnInputKeyDown, RoutingStrategies.Tunnel);
        // A keyboard's Ctrl+S (or ⌘S): Fast Walk, as on the desktop.
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.S || e.KeyModifiers is not (KeyModifiers.Control or KeyModifiers.Meta)) return;
            OpenFastWalk();
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
        // Tapping the command line while the keyboard is down brings it back (the line may still have focus, and
        // tapping a focused box does not ask the system for the keyboard again).
        _input.AddHandler(PointerReleasedEvent, (_, _) => Dispatcher.UIThread.Post(EnsureKeyboard, DispatcherPriority.Background),
            RoutingStrategies.Tunnel, handledEventsToo: true);
        // A tap on the game text (not a scroll) puts the keyboard away; tapping the command line brings it back.
        _output.AddHandler(PointerPressedEvent, (_, e) => _outputTapStart = e.GetPosition(this), RoutingStrategies.Tunnel, handledEventsToo: true);
        _output.AddHandler(PointerReleasedEvent, (_, e) =>
        {
            if (_outputTapStart is not { } start) return;
            _outputTapStart = null;
            var moved = e.GetPosition(this) - start;
            if (Math.Abs(moved.X) < 10 && Math.Abs(moved.Y) < 10) HideKeyboard();
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        // Send never takes the focus, so tapping it leaves the keyboard up.
        var sendButton = new Button { Content = "Send", Margin = new Thickness(6, 0, 0, 0), Focusable = false };
        sendButton.Click += (_, _) => SubmitInput();
        var inputRow = new DockPanel { Margin = new Thickness(8, 6, 8, 6) };
        DockPanel.SetDock(sendButton, Avalonia.Controls.Dock.Right);
        inputRow.Children.Add(sendButton);
        DockPanel.SetDock(_focusSink, Avalonia.Controls.Dock.Right);
        inputRow.Children.Add(_focusSink);
        // A tablet has the desktop's trigger bolt beside the command line: tap to turn triggers off or on (dimmed while off).
        if (!_phone)
        {
            _triggersBolt = new Button
            {
                Content = new PathIcon { Data = Icons.Triggers, Width = 18, Height = 18, Foreground = AppTheme.Muted },
                Width = 40, Height = 40, Padding = new Thickness(0), Margin = new Thickness(6, 0, 0, 0), Focusable = false,
                Background = Brushes.Transparent, BorderThickness = new Thickness(0),
                HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
            };
            ToolTip.SetTip(_triggersBolt, "Triggers on or off (#IGNORE): dimmed, no trigger runs");
            _triggersBolt.Click += (_, _) =>
            {
                if (Session is not MobileClientSession client) return;
                var on = !client.TriggersEnabled;
                client.TriggersEnabled = on;
                ShowStatus(on ? "Triggers enabled." : "Triggers disabled (#IGNORE): no trigger runs until they are enabled again.");
            };
            DockPanel.SetDock(_triggersBolt, Avalonia.Controls.Dock.Right);
            inputRow.Children.Add(_triggersBolt);
        }

        // On a phone the movement buttons are a pad that pops up over the output from a compass button beside the
        // command line, so every direction is in reach without scrolling and the pad takes no room when closed.
        Control outputArea = _output;
        // The tablet has the same pad and compass button, beside the command line, in place of a row of buttons.
        {
            _movePad = MovementPad();
            _movePadButton = new Button
            {
                Content = new PathIcon { Data = Icons.Compass, Width = 22, Height = 22 },
                Width = 44, Height = 44, Padding = new Thickness(0), Margin = new Thickness(0, 0, 6, 0), CornerRadius = new CornerRadius(10),
                HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
            };
            Avalonia.Automation.AutomationProperties.SetName(_movePadButton, "Movement pad");
            _movePadButton.Focusable = false;
            _movePadButton.Click += (_, _) => SetMovePadOpen(!_movePad!.IsVisible);
            DockPanel.SetDock(_movePadButton, Avalonia.Controls.Dock.Left);
            inputRow.Children.Add(_movePadButton);
            var padArea = new Panel { Children = { _output, _movePad } };
            // Keep the pad on screen when the output gets smaller (the keyboard opening, the phone turning).
            padArea.SizeChanged += (_, _) => Dispatcher.UIThread.Post(() => MoveMovePad(_movePadOffset.X, _movePadOffset.Y));
            outputArea = padArea;
            _quickRow.IsVisible = false;
            SetMovePadOpen(false);
        }
        inputRow.Children.Add(_input);
        // Script buttons float over the output; keep them on screen when it gets smaller.
        // The mini-map floats under them: a tap opens the map, a drag moves it.
        _miniLayer.Children.Add(_mini);
        AttachFloating(_mini, MiniMapKey, OpenMap);
        _mini.Resized += () =>
        {
            Session.Profile.Options[MiniMapSizeOption] = FormattableString.Invariant($"{_mini.Width:0},{_mini.Height:0}");
            Session.Profile.Options[FloatOption + MiniMapKey] = FormattableString.Invariant($"{Canvas.GetLeft(_mini):0},{Canvas.GetTop(_mini):0}");
            _saveTimer.Stop();
            _saveTimer.Start();
        };
        outputArea = new Panel { Children = { outputArea, _miniLayer, _floatLayer, _levelUpLayer } };
        _floatLayer.SizeChanged += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            PlaceFloating();
            ShowMiniMap();
        });

        // ---- the output pane: output, movement buttons, command line
        var mainColumn = new DockPanel();
        DockPanel.SetDock(inputRow, Avalonia.Controls.Dock.Bottom);
        DockPanel.SetDock(_quickRow, Avalonia.Controls.Dock.Bottom);
        mainColumn.Children.Add(inputRow);
        mainColumn.Children.Add(_quickRow);
        mainColumn.Children.Add(outputArea);

        // ---- the dock layout: the output in the centre, the panes around it
        _dock = new SessionDock(new OutputPane(mainColumn)) { Resolve = MakePane };
        _gaugesPane = new GaugesPane(new ScrollViewer { Content = _gauges });
        _dock.Register(_gaugesPane);
        _dock.Factory.DockableClosed += (_, e) =>
        {
            if (e.Dockable is Pane pane) _closedByUser.Add(pane.Id);
            if (e.Dockable is GaugesPane) SetGaugesOff(true);
        };
        _dockControl = new DockControl
        {
            InitializeLayout = false, InitializeFactory = false, Factory = _dock.Factory, Layout = _dock.Root,
            // Dock draws its drag preview in this layer (DockSettings.UseManagedWindows, set by MobileApp).
            EnableManagedWindowLayer = true,
        };
        _dock.RootChanged += () => _dockControl.Layout = _dock.Root;
        RestoreLayout();

        // ---- status bar: connection | status items | messages, window size
        _connection = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Opacity = 0.85 };
        _status = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Opacity = 0.7, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 320, Margin = new Thickness(12, 0, 0, 0) };
        _size = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Opacity = 0.55, Margin = new Thickness(12, 0, 0, 0) };
        _logIndicator = new TextBlock
        {
            Text = "● LOG", FontSize = 11, FontWeight = FontWeight.Bold, VerticalAlignment = VerticalAlignment.Center,
            Foreground = AppTheme.Badge, Margin = new Thickness(12, 0, 0, 0), IsVisible = false,
        };
        var connection = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Children = { _connectionDot, _connection } };
        var items = new Border { Child = _statusItemsPanel, ClipToBounds = true, Margin = new Thickness(0, 0, 0, 0) };
        var statusRow = new Grid { Margin = new Thickness(10, 5), ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*,Auto,Auto,Auto,Auto") };
        _tickSpot.Child = _tickText;
        Grid.SetColumn(_tickSpot, 5);
        statusRow.Children.Add(_tickSpot);
        var divider = new Border { Width = 1, Margin = new Thickness(12, 2), Background = new SolidColorBrush(Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF)) };
        Grid.SetColumn(divider, 1);
        Grid.SetColumn(items, 2);
        Grid.SetColumn(_status, 3);
        Grid.SetColumn(_logIndicator, 4);
        Grid.SetColumn(_size, 6);
        statusRow.Children.Add(connection);
        statusRow.Children.Add(divider);
        statusRow.Children.Add(items);
        statusRow.Children.Add(_status);
        statusRow.Children.Add(_logIndicator);
        statusRow.Children.Add(_size);
        _statusTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
        _statusTimer.Tick += (_, _) =>
        {
            _statusTimer.Stop();
            _status.Text = "";
        };
        var statusBar = new Border
        {
            Child = statusRow,
            Background = AppTheme.Bar,
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(0, 1, 0, 0),
        };

        _root = new DockPanel();
        DockPanel.SetDock(toolbarBorder, Avalonia.Controls.Dock.Top);
        DockPanel.SetDock(statusBar, Avalonia.Controls.Dock.Bottom);
        _root.Children.Add(toolbarBorder);
        if (!_phone)
        {
            var strip = VitalsStrip();
            DockPanel.SetDock(strip, Avalonia.Controls.Dock.Top);
            _root.Children.Add(strip);
        }
        _root.Children.Add(statusBar);
        if (!_phone) _root.Children.Add(new Panel { Children = { _dockControl, _overlay } });
        // The pill that hides and shows the toolbar: centred on the toolbar's bottom edge, or at the top when it is hidden.
        _toolbarPill = new Button
        {
            Width = 56, Height = 22, Padding = new Thickness(0), CornerRadius = new CornerRadius(11),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top,
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
            Background = AppTheme.Pill,
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x50, 0xFF, 0xFF, 0xFF)), BorderThickness = new Thickness(1),
            Opacity = 0.75,
            ZIndex = 10,
        };
        _toolbarPill.Click += (_, _) => SetToolbarVisible(!_toolbar.IsVisible);
        _toolbar.SizeChanged += (_, _) => PlacePill();
        Content = new Panel { Children = { _root, _toolbarPill } };
        if (_phone)
        {
            // A phone: a header, pages and a tab bar (PhoneShell) instead of the toolbar, docked panes and status bar. The
            // dock layout still runs behind it (the Windows menu, pinned panes), but its DockControl is never shown.
            statusRow.Children.Remove(connection);
            statusRow.Children.Remove(_logIndicator);
            statusRow.Children.Remove(items);
            _connection.FontSize = 11;
            _connection.Opacity = 0.6;
            var title = new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Center,
                Children = { new TextBlock { Text = Session.Profile.Name, FontSize = 16, Classes = { "title" } }, connection },
            };
            var header = new DockPanel { Margin = new Thickness(14, 8, 14, 6) };
            DockPanel.SetDock(_logIndicator, Avalonia.Controls.Dock.Right);
            header.Children.Add(_logIndicator);
            header.Children.Add(title);
            // The scripts' status bar (#STATUS, #STW items) as a strip under the name: one item per line, so nothing is cut
            // off on a narrow screen. It shows only once the scripts have put something in it.
            _statusItemsPanel.Orientation = Orientation.Vertical;
            _statusItemsPanel.Spacing = 1;
            _statusStrip = new Border { Child = items, Margin = new Thickness(14, 0, 14, 6), IsVisible = _statusItems.Count > 0 };
            var headerBar = new Border
            {
                Child = new StackPanel { Children = { header, _statusStrip } },
                BorderBrush = AppTheme.Line, BorderThickness = new Thickness(0, 0, 0, 1), Background = AppTheme.Bar,
            };
            // Chat lists every window the scripts capture to from the start, not only those that have had text yet.
            foreach (var name in CaptureTargets(Session.Profile)) EnsureWindow(name);
            _allChat = new OutputView(_linkCommand);
            _shell = new PhoneShell(_dock, _gaugesPane, headerBar, mainColumn, _allChat, PhoneMenu(),
                Session.Profile.Options.GetValueOrDefault(AffectsOption) == "shown", shown =>
                {
                    Session.Profile.Options[AffectsOption] = shown ? "shown" : "hidden";
                    _saveTimer.Stop();
                    _saveTimer.Start();
                },
                () =>
                {
                    // The first time it makes the package editor; after that it goes back to it as it was left.
                    if (_editor is null) OpenEditor(null);
                    else _shell?.Select(PhoneShell.Tab.Scripts);
                },
                (Session.Profile.Options.GetValueOrDefault(ChatHiddenOption) ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries),
                hidden =>
                {
                    Session.Profile.Options[ChatHiddenOption] = string.Join('|', hidden);
                    _saveTimer.Stop();
                    _saveTimer.Start();
                },
                Session.Profile.Options.GetValueOrDefault(VitalsSizeOption),
                size =>
                {
                    Session.Profile.Options[VitalsSizeOption] = size;
                    _saveTimer.Stop();
                    _saveTimer.Start();
                });
            _shell.SetGaugeScaler(ScalePhoneGauges);
            if (_statusWindowPane is not null) _shell.SetAffects(_statusWindowPane.View);
            // Chat's reply box: windows' own commands are kept as "window=command|…".
            var replies = (Session.Profile.Options.GetValueOrDefault(ChatReplyOption) ?? "")
                .Split('|', StringSplitOptions.RemoveEmptyEntries)
                .Select(pair => pair.Split('=', 2))
                .Where(pair => pair.Length == 2)
                .GroupBy(pair => pair[0], StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.Last()[1], StringComparer.OrdinalIgnoreCase);
            var composer = new ChatComposer(text => Send(text, remember: true), replies, commands =>
            {
                Session.Profile.Options[ChatReplyOption] = string.Join('|', commands.Select(c => $"{c.Key}={c.Value}"));
                _saveTimer.Stop();
                _saveTimer.Start();
            });
            _shell.SetChatReply(composer);
            // Chat's filters in the order they were dragged into.
            _shell.SetChatOrder((Session.Profile.Options.GetValueOrDefault(ChatOrderOption) ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries), order =>
            {
                Session.Profile.Options[ChatOrderOption] = string.Join('|', order);
                _saveTimer.Stop();
                _saveTimer.Start();
            });
            // The language button shows what the game says the character speaks (DSL's GMCP char_data.language).
            if (Session is MobileClientSession client)
            {
                composer.SetLanguage(client.Gmcp.GetText("char_data.language"));

                // Which languages this character can speak: DSL's bare "speak" answers "You can speak: …" then "You are
                // currently speaking <L>.". Asked quietly once a character is in the game (its first char_data after
                // login_data), kept per character, and read again whenever the game prints that line.
                string? character = null;      // whose languages the menu shows
                string? fetchFor = null;       // a character whose list is still to be asked for
                var quietUntil = DateTime.MinValue; // the reply to our own "speak" is hidden until then
                void ShowKnown(string? name) => Dispatcher.UIThread.Post(() =>
                {
                    var saved = name is null ? null : Session.Profile.Options.GetValueOrDefault(ChatLanguagesOption + name.ToLowerInvariant());
                    composer.SetKnownLanguages(saved?.Split('|', StringSplitOptions.RemoveEmptyEntries));
                    _watch?.SetKnownLanguages(saved?.Split('|', StringSplitOptions.RemoveEmptyEntries));
                });
                void AskLanguages()
                {
                    quietUntil = DateTime.UtcNow.AddSeconds(10);
                    client.SendKeys("speak\r\n", localEcho: false);
                }
                composer.RefreshLanguages = AskLanguages;
                character = client.Gmcp.GetText("login_data.name");
                ShowKnown(character);
                client.HideLine = line =>
                {
                    // The watch's Group: DSL's group list, and the reply to the "group" the watch asked for kept off the screen.
                    if (_watch?.GroupLine(line.Text) == true) return true;
                    var text = line.Text.Trim();
                    var quiet = DateTime.UtcNow < quietUntil;
                    if (ChatComposer.ParseCanSpeak(text) is { } spoken)
                    {
                        if (character is { Length: > 0 } name)
                        {
                            var list = string.Join('|', spoken);
                            Dispatcher.UIThread.Post(() =>
                            {
                                Session.Profile.Options[ChatLanguagesOption + name.ToLowerInvariant()] = list;
                                _saveTimer.Stop();
                                _saveTimer.Start();
                            });
                        }
                        Dispatcher.UIThread.Post(() =>
                        {
                            composer.SetKnownLanguages(spoken);
                            _watch?.SetKnownLanguages(spoken);
                        });
                        return quiet;
                    }
                    if (quiet && text.StartsWith("You are currently speaking", StringComparison.OrdinalIgnoreCase))
                    {
                        quietUntil = DateTime.MinValue;
                        return true;
                    }
                    return false;
                };
                client.Gmcp.Updated += update =>
                {
                    var package = update.Package.ToLowerInvariant();
                    if (package.StartsWith("login_data"))
                    {
                        var name = client.Gmcp.GetText("login_data.name");
                        if (name is { Length: > 0 } && !string.Equals(name, character, StringComparison.OrdinalIgnoreCase))
                        {
                            character = name;
                            fetchFor = name;
                            ShowKnown(name);
                        }
                    }
                    if (package.StartsWith("char_data") && fetchFor is not null && fetchFor == character)
                    {
                        fetchFor = null;
                        AskLanguages();
                    }
                    if (package.StartsWith("char_data"))
                    {
                        var language = client.Gmcp.GetText("char_data.language");
                        if (language is not null) Dispatcher.UIThread.Post(() =>
                        {
                            composer.SetLanguage(language);
                            _watch?.SetLanguage(language);
                        });
                    }
                };
            }
            Content = new Panel { Children = { _shell, _overlay } };
        }
        SetToolbarVisible(Session.Profile.Options.GetValueOrDefault(ToolbarOption) != "hidden", save: false);
        ShowScriptButtons();
        if (Session is MobileClientSession buttons)
        {
            buttons.SettingsChanged += () => Dispatcher.UIThread.Post(ShowScriptButtons);
            buttons.ClassChanged += () => Dispatcher.UIThread.Post(SaveClassesSoon);
            // The bolt follows #IGNORE (#IG) as well as its own taps.
            buttons.TriggersChanged += () => Dispatcher.UIThread.Post(ShowTriggersBolt);
            ShowTriggersBolt();
        }

        _output.SizeChanged += (_, e) => ReportWindowSize(e.NewSize);
        // Menus fit the screen as it is now (the phone turning, a split screen).
        SizeChanged += (_, _) => MenuSizing.Fit(this);

        // Session events can come from any thread (the demo raises them on its own); handle them in order on the UI thread.
        session.LineAdded += (_, line) => Ui(() =>
        {
            _output.AddLine(line);
            NotifyIfWanted(line);
            if (!line.IsLocal)
            {
                _watch?.OutputLine(line.Text);
                _levelUp?.OnLine(line.Text);
                _room.OnLine(line.Text);
                if (line.Text.Trim().Length > 0)
                {
                    _recentLines.Enqueue(line.Text.TrimEnd());
                    while (_recentLines.Count > 4) _recentLines.Dequeue();
                    _mapView?.ShowLines();
                }
            }
        });
        session.PromptUpdated += (_, line) => Ui(() => _output.SetPrompt(line));
        session.OutputCleared += (_, _) => Ui(_output.Clear);
        session.Connected += (_, _) => Ui(() =>
        {
            KeepAlive.SetConnected(session, true);
            _watch?.SetConnected(true);
            UpdateConnection();
            if (_prefs.LogOnConnect && Session is MobileClientSession { IsLogging: false } client) client.StartLog();
        });
        if (session is MobileClientSession logged)
        {
            logged.Bell += () => Ui(OnBell);
            logged.Beep += () => Ui(PlayChime);
            logged.LoggingChanged += () => Ui(() =>
            {
                _logIndicator.IsVisible = logged.IsLogging;
                ToolTip.SetTip(_logIndicator, logged.LogPath);
            });
        }
        session.Disconnected += (_, reason) => Ui(() =>
        {
            KeepAlive.SetConnected(session, false);
            // A notification (on the watch too) while azMUD is in the background.
            if (_watch is not null && Notifications.Platform is { IsInBackground: true } notifier)
                notifier.Notify(Session.Profile.Name, "Disconnected from the game.", Session.Profile.Name);
            _watch?.SetConnected(false);
            _levelUp?.OnDisconnected();
            UpdateConnection();
            ShowStatus(reason is { Length: > 0 } ? $"Disconnected: {reason}" : "Disconnected");
        });
        // A real session's #STATUS items come through its UI (SetStatusItem); its status event repeats them, so only the
        // demo's (which has no UI) are shown from here.
        if (session is not MobileClientSession) session.StatusChanged += (_, text) => Ui(() => ShowStatus(text));
        session.EchoModeChanged += (_, password) => Ui(() =>
        {
            _password = password;
            _input.PasswordChar = password ? '•' : '\0';
            TextInputOptions.SetIsSensitive(_input, password);
        });

        // Scripts' windows, status items and gauges (real sessions only; the demo has no scripts).
        if (session is MobileClientSession { Ui: var ui })
        {
            ui.Questions = _questions = new ScriptQuestions(_overlay, () => _input.Focus(), HideKeyboard);
            ui.WindowLine += WindowLine;
            ui.WindowCleared += name => { if (_windowViews.TryGetValue(name, out var w)) w.View.Clear(); };
            ui.WindowClosed += CloseWindow;
            ui.StatusItem += SetStatusItem;
            ui.Gauge += UpdateGauge;
            ui.Message += text => ShowStatus(DisplayText.StripAnsi(text));
            ui.CommandLine += (text, _) => SetInput(text);
            ui.UrlRequested += OpenUrl;
            ui.SaveRequested += () => _main.Save(Session.Profile);
            // #WRAP: for this session until the next change in Prefs (not saved).
            ui.WordWrap += (enabled, column) =>
            {
                foreach (var view in OutputViews()) view.SetWordWrap(enabled, column);
            };
        }
        // The Apple Watch app: vitals, room, tick and Chat's windows, and commands and replies back (iOS only).
        if (WatchFeed.Platform is not null && session is MobileClientSession watched)
        {
            var feed = _watch = new WatchFeed(Session.Profile.Name, text => Send(text, remember: false), WatchReplyCommand,
                window => _shell?.ShowsInChat(window) ?? true, () => _shell?.ChatWindowNames() ?? [],
                text => watched.SendKeys(text + "\r\n", localEcho: false));
            feed.SetLanguage(watched.Gmcp.GetText("char_data.language"));
            feed.Affects(_statusWindowText);
            watched.Ui.Gauge += (id, caption, value, max, _) => feed.Gauge(id, caption, value, max);
            watched.Ui.StatusItem += (_, text) => feed.StatusItem(DisplayText.ToLine(OneLine(text)).Text);
            watched.Ui.WindowLine += (name, line) => { if (line is not null) feed.WindowLine(name, line.Text); };
            watched.Gmcp.Updated += update => feed.Gmcp(watched.Gmcp, update.Package);
        }
        // The world map: loaded once a map has been downloaded; each room the game shows places the character on it.
        _ = Maps.WorldMap.LoadAsync();
        _room.Changed += Locate;
        // The movement pad outlines the room's ways out.
        _room.Changed += ShowPadExits;
        Maps.WorldMap.Loaded += () => Dispatcher.UIThread.Post(Locate);

        // Level Up: the session's levelling areas, run from More › Level Up…
        if (session is MobileClientSession levelling)
        {
            levelling.Gmcp.Updated += update => _affects.OnGmcp(levelling.Gmcp, update.Package);
            _affects.Changed += () => { if (_affects.FromGmcp) EnsureAffectsPane(); };
            var engine = _levelUp = new LevelUp.LevelUpEngine(new LevelUp.LevelUpHost(
                command => levelling.SubmitInput(command),
                code => levelling.RunScript(code, AzMud.Core.Model.ScriptLanguage.ZScript),
                (variable, value) => levelling.Evaluate("@" + variable, value),
                Note));
            // Over the output while a run is going: play or pause, stop and the speed, dragged anywhere.
            _levelUpLayer.Children.Add(new LevelUpBar(engine, Session.Profile, () =>
            {
                _saveTimer.Stop();
                _saveTimer.Start();
            }, FloatOption + "levelup", touch: true));
            // The phone's header, next to the shield: 💪 opens and closes Level Up (lit while it runs), 🏃 Fast Walk, 🗺️ the map.
            // (Each one added goes to the left of the last.)
            var levelUpButton = _shell?.AddHeaderButton("💪", "Level Up", ToggleLevelUp);
            _shell?.AddHeaderButton("🏃", "Fast Walk", ToggleFastWalk);
            if (_shell?.AddHeaderButton("🗺️", "Map", ToggleMap) is { } mapButton) OnHold(mapButton, HoldMap);
            engine.Changed += () =>
            {
                if (levelUpButton is not null) PhoneShell.LightHeaderButton(levelUpButton, engine.IsActive);
                LightToolbar();
                SetStatusItem("levelup", engine.Summary.Length > 0 ? "Level Up: " + engine.Summary : "");
                _watch?.SetLevelUp(engine.Summary, engine.State is LevelUp.LevelUpState.Running or LevelUp.LevelUpState.Resting or LevelUp.LevelUpState.Walking);
                _affects.SetLevelUp(engine.IsActive);
                UpdateWatchLevelUp();
            };
            // A run that fled, was stopped by the game or finished: a tap on the wrist (the watch app, when open) and a
            // notification, which both watches show when the phone is away.
            engine.Alert += (title, text) =>
            {
                _watch?.Alert(title, text);
                if (Notifications.Platform is { IsInBackground: true } notifier) notifier.Notify(title, text, Session.Profile.Name);
            };
            if (_watch is { } levelUpFeed)
            {
                levelUpFeed.LevelUpAction = (action, areaId) => WatchLevelUpAction(engine, action, areaId);
                UpdateWatchAreas();
            }
            levelling.Gmcp.Updated += update =>
            {
                var package = update.Package.ToLowerInvariant();
                if (package.StartsWith("char_data"))
                {
                    static int Percent(string? value, string? max) =>
                        double.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) &&
                        double.TryParse(max, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var m) && m > 0
                            ? (int)Math.Round(v * 100 / m) : 100;
                    var gmcp = levelling.Gmcp;
                    var hp = Percent(gmcp.GetText("char_data.hp"), gmcp.GetText("char_data.max_hp"));
                    var mana = Percent(gmcp.GetText("char_data.mana"), gmcp.GetText("char_data.max_mana"));
                    var fighting = gmcp.GetText("char_data.is_fighting") is { } f && f.Trim() is not ("0" or "" or "false");
                    Dispatcher.UIThread.Post(() => engine.OnVitals(hp, mana, fighting));
                }
                else if (package == "remove_affect" && levelling.Gmcp.GetText("remove_affect.n") is { Length: > 0 } spell)
                    Dispatcher.UIThread.Post(() => engine.OnSpellDropped(spell));
                else if (package == "add_affect" && levelling.Gmcp.GetText("add_affect.n") is { Length: > 0 } added)
                    Dispatcher.UIThread.Post(() => engine.OnSpellAdded(added));
            };
        }
        UpdateConnection();
        ApplyPreferences();
        // Tell notifications are on by default: iOS asks once whether azMUD may show them.
        if (_prefs.NotifyTells && session is MobileClientSession) Notifications.Platform?.RequestPermission();
        CrashLog.Logged += message => Ui(() => Note(message));
        // A tell notification's Reply, for this session's notifications: told back in the game.
        Notifications.TellReplied += (thread, to, text) =>
        {
            if (thread == Session.Profile.Name && Session.IsConnected) Send($"tell {to} {text}", remember: false);
        };
    }

    public IMudSession Session { get; }

    public void Connect()
    {
        ShowStatus($"Connecting to {Session.Profile.Host}:{Session.Profile.Port}…");
        Session.Connect(Session.Profile.Host, Session.Profile.Port);
    }

    private DispatcherTimer? _classTimer;

    /// <summary>
    /// A script or a typed command turned a class on or off (InvestigateOn): saved a few seconds later, so that it is still
    /// so when the app ends without leaving the screen first. Scripts switch classes all the time, so what comes while a
    /// save is due waits for that one. Written on the script thread, where scripts change the settings.
    /// </summary>
    private void SaveClassesSoon()
    {
        if (_classTimer is null)
        {
            _classTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
            _classTimer.Tick += (_, _) =>
            {
                _classTimer.Stop();
                if (!_main.OpenSessions.Contains(this) || Session is not MobileClientSession client) return;
                client.OnScriptThread(() => _main.Save(client.Profile));
            };
        }
        if (!_classTimer.IsEnabled) _classTimer.Start();
    }

    /// <summary>Shows or hides the toolbar (the pill, More › Hide Toolbar); remembered with the session.</summary>
    private void SetToolbarVisible(bool visible, bool save = true)
    {
        _toolbar.IsVisible = visible;
        _toolbarPill.Content = new PathIcon { Data = visible ? Icons.ChevronUp : Icons.ChevronDown, Width = 14, Height = 14 };
        ToolTip.SetTip(_toolbarPill, visible ? "Hide the toolbar" : "Show the toolbar");
        PlacePill();
        if (!save) return;
        if (visible) Session.Profile.Options.Remove(ToolbarOption);
        else Session.Profile.Options[ToolbarOption] = "hidden";
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    // On the toolbar's bottom edge (half over it) while it shows; at the very top while it is hidden.
    private void PlacePill() =>
        _toolbarPill.Margin = new Thickness(0, _toolbar.IsVisible ? Math.Max(0, _toolbar.Bounds.Height - 11) : 2, 0, 0);

    /// <summary>A short message at the right of the status bar, gone after a few seconds.</summary>
    private void ShowStatus(string text)
    {
        _status.Text = text.ReplaceLineEndings(" ");
        _statusTimer.Stop();
        if (text.Length > 0) _statusTimer.Start();
    }

    private static void Ui(Action action) => Dispatcher.UIThread.Post(action);

    private static Control Divider() => new Border
    {
        Width = 1, Margin = new Thickness(6, 12), Background = new SolidColorBrush(Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF)),
    };

    // ------------------------------------------------------------------ toolbar actions

    private void ToggleConnection()
    {
        if (Session.IsConnected) Session.Disconnect();
        else Connect();
    }

    private void UpdateConnection()
    {
        var connected = Session.IsConnected;
        _connectButton.Label = connected ? "Disconnect" : "Connect";
        _connectionDot.Fill = connected ? Brushes.LimeGreen : Brushes.Gray;
        // The dot says whether it is connected; the text says where to.
        _connection.Text = $"{Session.Profile.Host}:{Session.Profile.Port}";
    }

    private void OpenEditor(SettingKind? kind)
    {
        if (!_phone)
        {
            OpenFloatingEditor(kind);
            return;
        }
        if (_editor is null)
        {
            Action close = () =>
            {
                if (_editorPane is not null) _dock.Hide(_editorPane);
                _shell?.Select(PhoneShell.Tab.Output);
            };
            // The phone edits page by page (list, then the setting full screen); the iPad keeps list above editor.
            Control view = _phone
                ? new PhoneSettingsEditorView(Session, () => _main.Save(Session.Profile), close)
                : new SettingsEditorView(Session, () => _main.Save(Session.Profile), close);
            _editor = (ISettingsEditor)view;
            _editorPane = new EditorPane(view);
            _dock.Register(_editorPane);
        }
        _editor.ShowKind(kind);
        _editor.Refresh();
        _dock.Show(_editorPane!);
        if (_shell is not null)
        {
            _shell.SetScripts(_editorPane!.View);
            _shell.Select(PhoneShell.Tab.Scripts);
        }
    }

    /// <summary>
    /// A tablet's package editor: a floating window over the session (moved by its bar, resized by its corner, ⤢ to fill
    /// the screen), the list and the setting side by side when it is wide enough. Closing keeps it as it was left.
    /// </summary>
    private void OpenFloatingEditor(SettingKind? kind)
    {
        if (_editorWindow is null)
        {
            var view = new PhoneSettingsEditorView(Session, () => _main.Save(Session.Profile), CloseFloatingEditor);
            view.SetDoneVisible(false);
            _editor = view;
            _editorWindow = new FloatingWindow("Package Editor", view, Session.Profile.Options.GetValueOrDefault(EditorWindowOption), frame =>
            {
                Session.Profile.Options[EditorWindowOption] = frame;
                _saveTimer.Stop();
                _saveTimer.Start();
            }, CloseFloatingEditor);
        }
        _editor!.ShowKind(kind);
        _editor.Refresh();
        // Under any question or note shown over the session, over the other floating window.
        _overlay.Children.Remove(_editorWindow);
        _overlay.Children.Insert(_overlay.Children.Count(c => c is FloatingWindow), _editorWindow);
    }

    private void CloseFloatingEditor()
    {
        if (_editorWindow is not null) _overlay.Children.Remove(_editorWindow);
    }

    // File › Import Settings / Export Settings, through the system's file picker.
    private async void ImportSettings()
    {
        if (TopLevel.GetTopLevel(this) is not { } top) return;
        var summary = await SettingsFiles.ImportAsync(top, Session, () => _main.Save(Session.Profile));
        if (summary is null) return;
        Note(summary);
        _editor?.Refresh();
    }

    /// <summary>Toolbar › More: the less used things (other editors, import and export, view, scripts, closing).</summary>
    private Control MoreButton()
    {
        MenuItem Item(string header, Action action)
        {
            var item = new MenuItem { Header = header };
            item.Click += (_, _) => action();
            return item;
        }
        async void Export(bool package)
        {
            if (TopLevel.GetTopLevel(this) is not { } top) return;
            if (await SettingsFiles.ExportAsync(top, Session, package) is { } summary) Note(summary);
        }
        // Items that switch something on and off (and the text size, tapped a few times in a row) leave the menu open,
        // showing their new state: tap outside it to close it.
        var logItem = new MenuItem { Header = "Start Log", StaysOpenOnClick = true };
        logItem.Click += (_, _) =>
        {
            ToggleLog();
            logItem.Header = Session is MobileClientSession { IsLogging: true } ? "Stop Log" : "Start Log";
        };
        var moves = new MenuItem { Header = "Movement Pad", ToggleType = MenuItemToggleType.CheckBox, IsChecked = _movePad?.IsVisible == true, StaysOpenOnClick = true };
        moves.Click += (_, _) =>
        {
            ToggleQuickRow();
            moves.IsChecked = _movePad?.IsVisible == true;
        };
        var mini = new MenuItem { Header = "Mini-map", ToggleType = MenuItemToggleType.CheckBox, IsChecked = MiniMapOn, StaysOpenOnClick = true };
        mini.Click += (_, _) =>
        {
            ToggleMiniMap();
            mini.IsChecked = MiniMapOn;
        };
        var larger = Item("Larger Text", () => ChangeTextSize(+1));
        var smaller = Item("Smaller Text", () => ChangeTextSize(-1));
        larger.StaysOpenOnClick = smaller.StaysOpenOnClick = true;
        var flyout = new MenuFlyout
        {
            Items =
            {
                Item("Level Up…", OpenLevelUp),
                Item("Map…", OpenMap),
                Item("Fast Walk…", OpenFastWalk),
                new Separator(),
                Item("Events…", () => OpenEditor(SettingKind.Event)),
                Item("Functions…", () => OpenEditor(SettingKind.Function)),
                new Separator(),
                Item("Import Settings…", ImportSettings),
                Item("Remove All Packages…", RemoveAllPackages),
                Item("Export as cMUD XML…", () => Export(false)),
                Item("Export as cMUD Package…", () => Export(true)),
                new Separator(),
                logItem,
                Item("Save Log As…", SaveLogAs),
                new Separator(),
                larger,
                smaller,
                moves,
                mini,
                Item("Hide Toolbar", () => SetToolbarVisible(false)),
                new Separator(),
                Item("Stop All Scripts", () => Session.AbortScripts()),
                Item("Close Session", () => _main.Close(this)),
            },
        };
        flyout.Items.Add(new Separator());
        flyout.Items.Add(Item("Check for PNP Updates…", () => _main.PnpUpdates.Check(asked: true)));
        // Android: a newer test build from GitHub, downloaded and installed from here.
        if (AppUpdates.Platform is not null)
        {
            flyout.Items.Add(Item("Check for Updates…", () => _main.Updates.Check(asked: true)));
        }
        flyout.Opening += (_, _) =>
        {
            MenuSizing.Fit(this);
            moves.IsChecked = _movePad?.IsVisible == true;
            mini.IsChecked = MiniMapOn;
            logItem.Header = Session is MobileClientSession { IsLogging: true } ? "Stop Log" : "Start Log";
            logItem.IsEnabled = Session is MobileClientSession;
        };
        return new ToolButton(Icons.More, "More", static () => { }) { Flyout = flyout };
    }

    /// <summary>
    /// The phone's More tab: the session's menu (More) with what the toolbar has on a tablet in front of it: Sessions,
    /// Connect, Preferences, keep-alive and the windows to show or hide.
    /// </summary>
    private MenuFlyout PhoneMenu()
    {
        var flyout = (MenuFlyout)((Button)MoreButton()).Flyout!;
        // The phone's More is long: tighter rows, and it scrolls inside the screen (MenuSizing).
        flyout.FlyoutPresenterClasses.Add("compact");
        foreach (var hide in flyout.Items.OfType<MenuItem>().Where(i => i.Header as string is "Hide Toolbar" or "Movement Buttons").ToList())
            flyout.Items.Remove(hide);
        var connect = Command("Connect", ToggleConnection);
        var keepAlive = new MenuItem { Header = "Keep Connection Alive in Background", ToggleType = MenuItemToggleType.CheckBox, StaysOpenOnClick = true };
        keepAlive.Click += (_, _) =>
        {
            KeepAlive.Enabled = !KeepAlive.Enabled;
            keepAlive.IsChecked = KeepAlive.Enabled;
        };
        keepAlive.IsVisible = KeepAlive.Platform is not null;
        var windows = new MenuItem { Header = "Windows", Items = { new MenuItem { Header = "…" } } };
        object[] first = [Command("Sessions", _main.ShowList), connect, Command("Preferences", OpenPreferences), keepAlive, windows, new Separator()];
        for (var i = 0; i < first.Length; i++) flyout.Items.Insert(i, first[i]);
        flyout.Opening += (_, _) =>
        {
            connect.Header = Session.IsConnected ? "Disconnect" : "Connect";
            keepAlive.IsChecked = KeepAlive.Enabled;
            windows.Items.Clear();
            foreach (var pane in _dock.Panes)
            {
                var item = new MenuItem { Header = pane.MenuTitle, ToggleType = MenuItemToggleType.CheckBox, IsChecked = _dock.IsShown(pane), StaysOpenOnClick = true };
                var target = pane;
                item.Click += (_, _) =>
                {
                    if (_dock.IsShown(target))
                    {
                        _dock.Hide(target);
                        if (target is GaugesPane) SetGaugesOff(true);
                    }
                    else
                    {
                        if (target is GaugesPane) SetGaugesOff(false);
                        _closedByUser.Remove(target.Id);
                        _dock.Show(target, target is GaugesPane ? SessionDock.BottomId : SessionDock.RightId);
                    }
                    item.IsChecked = _dock.IsShown(target);
                };
                windows.Items.Add(item);
            }
            if (windows.Items.Count == 0) windows.Items.Add(new MenuItem { Header = "No windows yet", IsEnabled = false });
        };
        return flyout;
    }

    // ------------------------------------------------------------------ logs

    /// <summary>More › Start Log / Stop Log: a log in the session's logs folder (Files › azMUD › sessions › name › logs).</summary>
    private void ToggleLog()
    {
        if (Session is not MobileClientSession client) return;
        if (client.IsLogging)
        {
            var file = client.LogPath;
            client.StopLog();
            Note(OperatingSystem.IsAndroid()
                ? $"Log stopped: {System.IO.Path.GetFileName(file)} (More › Save Log As… copies it where you can open it)."
                : $"Log stopped: {System.IO.Path.GetFileName(file)} (Files › On My iPad › azMUD › sessions › {MobileProfileStore.SafeName(Session.Profile.Name)} › logs).");
        }
        else if (client.StartLog() is { } file) Note($"Logging to {System.IO.Path.GetFileName(file)}.");
    }

    /// <summary>More › Save Log As…: a copy of the current (or last) log wherever the file picker says.</summary>
    private async void SaveLogAs()
    {
        try
        {
            if (Session is not MobileClientSession client || client.LastLogPath is not { } file || !File.Exists(file))
            {
                Note("There is no log yet: More › Start Log first.");
                return;
            }
            client.FlushLog();
            if (TopLevel.GetTopLevel(this) is not { } top) return;
            var target = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Save Log",
                SuggestedFileName = System.IO.Path.GetFileName(file),
                ShowOverwritePrompt = true,
            });
            if (target is null) return;
            await using (var source = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            await using (var destination = await target.OpenWriteAsync())
            {
                // Android's picked files cannot be resized (writing over them from the start is enough there).
                if (destination.CanSeek) try { destination.SetLength(0); } catch (NotSupportedException) { }
                await source.CopyToAsync(destination);
            }
            Note($"Log saved as {target.Name}.");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Note($"The log could not be saved: {ex.Message}");
        }
    }

    // ------------------------------------------------------------------ notifications

    private IReadOnlyList<System.Text.RegularExpressions.Regex>? _notifyPatterns;
    private string? _notifyPatternsSource, _lastNotified;
    private DateTime _lastNotifiedAt;

    /// <summary>
    /// A tell (or another line matching Prefs › Notifications) while azMUD is in the background: a notification with the
    /// system's chime. The same text twice within a few seconds (a tell shown in the output and a capture window) is
    /// posted once.
    /// </summary>
    private void NotifyIfWanted(StyledLine line)
    {
        if (!_prefs.NotifyTells || line.IsLocal || Notifications.Platform is not { IsInBackground: true }) return;
        var text = line.Text.Trim();
        if (text.Length == 0) return;
        if (!ReferenceEquals(_notifyPatternsSource, _prefs.NotifyPatterns))
        {
            _notifyPatternsSource = _prefs.NotifyPatterns;
            _notifyPatterns = Notifications.Compile(_notifyPatternsSource, out _);
        }
        try
        {
            if (!_notifyPatterns!.Any(p => p.IsMatch(text))) return;
        }
        catch (System.Text.RegularExpressions.RegexMatchTimeoutException)
        {
            return;
        }
        // With "only with a chime": the MUD's bell may come just before the line or just after it.
        if (_prefs.NotifyNeedsChime && DateTime.UtcNow - _lastBell > ChimeWindow)
        {
            _pendingTell = text;
            _pendingTellAt = DateTime.UtcNow;
            return;
        }
        PostNotification(text);
    }

    private static readonly TimeSpan ChimeWindow = TimeSpan.FromSeconds(1.5);
    private DateTime _lastBell = DateTime.MinValue, _pendingTellAt;
    private string? _pendingTell;

    /// <summary>The MUD's chime: rings for a tell that came just before it, and counts for one that comes just after.</summary>
    private void OnBell()
    {
        PlayChime();
        _lastBell = DateTime.UtcNow;
        if (_pendingTell is { } text && DateTime.UtcNow - _pendingTellAt <= ChimeWindow && Notifications.Platform is { IsInBackground: true })
            PostNotification(text);
        _pendingTell = null;
    }

    /// <summary>The bell while azMUD is in front (in the background the notification has its own sound).</summary>
    private void PlayChime()
    {
        if (_prefs.PlayBell && Notifications.Platform is { IsInBackground: false } notifier) notifier.Chime();
    }

    private void PostNotification(string text)
    {
        if (Notifications.Platform is not { } notifier) return;
        var now = DateTime.UtcNow;
        _pendingTell = null;
        if (text == _lastNotified && now - _lastNotifiedAt < TimeSpan.FromSeconds(3)) return;
        _lastNotified = text;
        _lastNotifiedAt = now;
        // A tell can be answered from the notification (on the phone, or on a watch showing it).
        if (Notifications.TellSender(text) is { } sender)
        {
            // Reply to the sender, or Tell the two people you talked with most lately besides.
            var others = (_watch?.RecentTellPartners ?? []).Where(p => !string.Equals(p, sender, StringComparison.OrdinalIgnoreCase)).Take(2).ToList();
            notifier.NotifyTell(Session.Profile.Name, text, Session.Profile.Name, sender, others);
        }
        else notifier.Notify(Session.Profile.Name, text, Session.Profile.Name);
    }

    /// <summary>A message from the app (not the MUD): shown in the output and the status bar.</summary>
    private void Note(string text)
    {
        _output.AddLine(new StyledLine(text, new TextStyle(new RgbColor(0x5F, 0xD7, 0xFF), RgbColor.Default)) { IsLocal = true });
        ShowStatus(text);
    }

    /// <summary>Toolbar › Windows: each pane with a check mark (shown or not), keep-alive, and Reset Layout.</summary>
    private Control WindowsButton()
    {
        var flyout = new MenuFlyout();
        flyout.Opening += (_, _) =>
        {
            flyout.Items.Clear();
            foreach (var pane in _dock.Panes)
            {
                var item = new MenuItem { Header = pane.MenuTitle, ToggleType = MenuItemToggleType.CheckBox, IsChecked = _dock.IsShown(pane), StaysOpenOnClick = true };
                item.Click += (_, _) =>
                {
                    if (_dock.IsShown(pane))
                    {
                        _dock.Hide(pane);
                        if (pane is GaugesPane) SetGaugesOff(true);
                    }
                    else
                    {
                        if (pane is GaugesPane) SetGaugesOff(false);
                        _closedByUser.Remove(pane.Id);
                        _dock.Show(pane, pane is GaugesPane ? SessionDock.BottomId : SessionDock.RightId);
                    }
                    item.IsChecked = _dock.IsShown(pane);
                };
                flyout.Items.Add(item);
            }
            if (flyout.Items.Count == 0) flyout.Items.Add(new MenuItem { Header = "No windows yet", IsEnabled = false });
            flyout.Items.Add(new Separator());
            if (KeepAlive.Platform is not null)
            {
                var keepAlive = new MenuItem
                {
                    Header = "Keep Connection Alive in Background", ToggleType = MenuItemToggleType.CheckBox, IsChecked = KeepAlive.Enabled,
                    StaysOpenOnClick = true,
                };
                keepAlive.Click += (_, _) =>
                {
                    KeepAlive.Enabled = !KeepAlive.Enabled;
                    keepAlive.IsChecked = KeepAlive.Enabled;
                };
                flyout.Items.Add(keepAlive);
            }
            flyout.Items.Add(new Separator());
            flyout.Items.Add(Command("Save Layout", () =>
            {
                Note(SaveLayout() ? "Layout saved." : "The layout could not be saved.");
            }));
            flyout.Items.Add(Command("Save Layout As…", () => Prompt("Save Layout As", "Layout name", name =>
            {
                var state = _dock.Capture();
                state.Name = name;
                Note(WriteLayout(_main.Store.NamedLayoutFile(Session.Profile, name), state)
                    ? $"Layout saved as \"{name}\"."
                    : "The layout could not be saved.");
            })));
            var load = new MenuItem { Header = "Load Layout" };
            foreach (var (name, file) in NamedLayouts())
                load.Items.Add(Command(name, () => LoadLayout(file, name)));
            if (File.Exists(DefaultLayoutFile))
            {
                if (load.Items.Count > 0) load.Items.Add(new Separator());
                load.Items.Add(Command("Default Layout", () => LoadLayout(DefaultLayoutFile, "the default layout")));
            }
            if (load.Items.Count == 0) load.Items.Add(new MenuItem { Header = "No saved layouts", IsEnabled = false });
            flyout.Items.Add(load);
            flyout.Items.Add(Command("Save as Default Layout", () =>
            {
                var state = _dock.Capture();
                state.Name = "Default";
                Note(WriteLayout(DefaultLayoutFile, state)
                    ? "Saved as the default layout: sessions without a layout of their own start with it."
                    : "The layout could not be saved.");
            }));
            flyout.Items.Add(new Separator());
            flyout.Items.Add(Command("Export Layout to File…", ExportLayoutToFile));
            flyout.Items.Add(Command("Import Layout from File…", ImportLayoutFromFile));
            flyout.Items.Add(Command("Reset Layout", ResetLayout));
        };
        flyout.Items.Add(new MenuItem { Header = "…" });
        return new ToolButton(Icons.Windows, "Windows", static () => { }) { Flyout = flyout };
    }

    /// <summary>A pane named by a saved layout that has not been made yet: a named window gets its (empty) window.</summary>
    private Pane? MakePane(LayoutItem item)
    {
        if (item.Id == PaneIds.StatusWindow)
        {
            _statusWindowPane ??= new StatusWindowPane(AffectsPane());
            return _statusWindowPane;
        }
        if (!item.Id.StartsWith(PaneIds.WindowPrefix, StringComparison.Ordinal)) return null;
        var name = item.Name ?? item.Id[PaneIds.WindowPrefix.Length..];
        return EnsureWindow(name).Pane;
    }

    private static MenuItem Command(string header, Action action)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) => action();
        return item;
    }

    /// <summary>
    /// The iPad's own layout of the session, else the desktop's (its folder copied from the Mac), else the default layout
    /// (Save as Default Layout), else the built-in one.
    /// </summary>
    private void RestoreLayout()
    {
        var store = _main.Store;
        foreach (var file in new[] { OwnLayoutFile, store.DesktopLayoutFile(Session.Profile), DefaultLayoutFile })
            if (ReadLayout(file) is { } state && _dock.Restore(state)) return;
        // A phone with none of those: the app's own phone layout (Layouts/layout.phone.json).
        if (_phone && BuiltInLayouts.Phone() is { } json && LayoutSerializer.Deserialize(json) is { } phone) _dock.Restore(phone);
    }

    private static LayoutState? ReadLayout(string file)
    {
        try
        {
            return File.Exists(file) ? LayoutSerializer.Deserialize(File.ReadAllText(file)) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.WriteLine($"azMUD: could not read the layout {file}: {ex.Message}");
            return null;
        }
    }

    private static bool WriteLayout(string file, LayoutState state)
    {
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
            var temp = file + ".tmp";
            File.WriteAllText(temp, LayoutSerializer.Serialize(state));
            File.Move(temp, file, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.WriteLine($"azMUD: could not save the layout {file}: {ex.Message}");
            return false;
        }
    }

    /// <summary>The session's own layout file: the tablet's <c>layout.ipad.json</c>, or the phone's <c>layout.phone.json</c>.</summary>
    private string OwnLayoutFile => _phone ? _main.Store.PhoneLayoutFile(Session.Profile) : _main.Store.LayoutFile(Session.Profile);

    /// <summary>The layout sessions start with when they have none of their own: one for tablets, one for phones.</summary>
    private string DefaultLayoutFile => _phone ? _main.Store.DefaultPhoneLayoutFile : _main.Store.DefaultLayoutFile;

    /// <summary>Saves the layout as the session's own (also done when going back to the list or closing the session).</summary>
    public bool SaveLayout() => WriteLayout(OwnLayoutFile, _dock.Capture());

    /// <summary>The session's named layouts: (name, file), by name. A layout's own name is used when it has one.</summary>
    private IEnumerable<(string Name, string File)> NamedLayouts()
    {
        var folder = _main.Store.NamedLayoutsFolder(Session.Profile);
        if (!Directory.Exists(folder)) return [];
        try
        {
            return Directory.EnumerateFiles(folder, "*.json")
                .Select(f => (Name: ReadLayout(f)?.Name ?? System.IO.Path.GetFileNameWithoutExtension(f), File: f))
                .OrderBy(l => l.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private void LoadLayout(string file, string name)
    {
        if (ReadLayout(file) is { } state && _dock.Restore(state))
        {
            _closedByUser.Clear();
            Note($"Loaded {(name.StartsWith("the ", StringComparison.Ordinal) ? name : $"the layout \"{name}\"")}.");
        }
        else Note($"The layout {name} could not be loaded.");
    }

    // ------------------------------------------------------------------ layouts as files

    /// <summary>Windows › Export Layout to File…: the arrangement as a layout file (the desktop's format), anywhere.</summary>
    private async void ExportLayoutToFile()
    {
        try
        {
            if (TopLevel.GetTopLevel(this) is not { } top) return;
            var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Export Layout",
                SuggestedFileName = $"{MobileProfileStore.SafeName(Session.Profile.Name)} layout.json",
                DefaultExtension = "json",
                ShowOverwritePrompt = true,
                FileTypeChoices = [new FilePickerFileType("azMUD layout") { Patterns = ["*.json"], AppleUniformTypeIdentifiers = ["public.json"], MimeTypes = ["application/json"] }],
            });
            if (file is null) return;
            var state = _dock.Capture();
            state.Name ??= Session.Profile.Name;
            var bytes = System.Text.Encoding.UTF8.GetBytes(LayoutSerializer.Serialize(state));
            await using (var stream = await file.OpenWriteAsync())
            {
                // Android's picked files cannot be resized (writing over them from the start is enough there).
                if (stream.CanSeek) try { stream.SetLength(0); } catch (NotSupportedException) { }
                await stream.WriteAsync(bytes);
            }
            Note($"Layout exported to {file.Name}.");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Note($"The layout could not be exported: {ex.Message}");
        }
    }

    /// <summary>
    /// Windows › Import Layout from File…: a layout file (this app's or the desktop's layout.json) becomes the session's
    /// arrangement; panes it names that the session does not have yet are made empty, those the iPad lacks are left out.
    /// </summary>
    private async void ImportLayoutFromFile()
    {
        try
        {
            if (TopLevel.GetTopLevel(this) is not { } top) return;
            var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Import Layout",
                AllowMultiple = false,
                FileTypeFilter =
                [
                    new FilePickerFileType("azMUD layout") { Patterns = ["*.json"], AppleUniformTypeIdentifiers = ["public.json"], MimeTypes = ["application/json"] },
                    FilePickerFileTypes.All,
                ],
            });
            if (files.Count == 0) return;
            string json;
            await using (var stream = await files[0].OpenReadAsync())
            using (var reader = new StreamReader(stream))
                json = await reader.ReadToEndAsync();
            if (LayoutSerializer.Deserialize(json) is { } state && _dock.Restore(state))
            {
                _closedByUser.Clear();
                SaveLayout();
                Note($"Layout imported from {files[0].Name}.");
            }
            else Note($"{files[0].Name} is not an azMUD layout (or has nothing this session can show).");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Note($"The layout could not be imported: {ex.Message}");
        }
    }

    // ------------------------------------------------------------------ packages

    /// <summary>
    /// More › Remove All Packages…: every setting of the session (its classes and everything in them, the imported cMUD
    /// data with them) goes, after asking; the connection, preferences and layout stay. Export first to keep a copy.
    /// </summary>
    private void RemoveAllPackages()
    {
        var root = Session.Profile.Root;
        var count = root.Descendants().Count(s => s is not ClassFolder);
        var classes = root.Descendants().Count(s => s is ClassFolder);
        if (count == 0 && classes == 0)
        {
            Note("This session has no settings to remove.");
            return;
        }
        Confirm("Remove All Packages",
            $"This removes all {count} setting{(count == 1 ? "" : "s")} and {classes} class{(classes == 1 ? "" : "es")} of {Session.Profile.Name}. " +
            "The connection, preferences and layout stay. It cannot be undone: More › Export first to keep a copy.",
            "Remove All", () =>
            {
                foreach (var item in root.Children.ToList()) root.Remove(item);
                AzMud.Import.Cmud.CmudProfileDataExtensions.SetCmudData(Session.Profile, new AzMud.Import.Cmud.CmudProfileData());
                Session.NotifySettingsChanged();
                _main.Save(Session.Profile);
                _editor?.Refresh();
                Note($"Removed {count} setting{(count == 1 ? "" : "s")} and {classes} class{(classes == 1 ? "" : "es")}.");
            });
    }

    /// <summary>A yes-or-no question over the session; <paramref name="yes"/> runs only on the confirming button.</summary>
    private void Confirm(string title, string message, string confirm, Action yes)
    {
        var ok = new Button { Content = confirm, Margin = new Thickness(0, 0, 8, 0), Background = AppTheme.Danger };
        var cancel = new Button { Content = "Cancel", IsCancel = true, IsDefault = true };
        var panel = new Border
        {
            Background = AppTheme.Panel,
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(16),
            Margin = new Thickness(0, 24, 0, 0),
            MaxWidth = 460,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            BoxShadow = BoxShadows.Parse("0 8 24 0 #80000000"),
            Child = new StackPanel
            {
                Spacing = 10,
                Children =
                {
                    new TextBlock { Text = title, FontSize = 16, FontWeight = FontWeight.SemiBold },
                    new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, Opacity = 0.85 },
                    new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Children = { ok, cancel } },
                },
            },
        };
        ok.Click += (_, _) =>
        {
            _overlay.Children.Remove(panel);
            yes();
        };
        cancel.Click += (_, _) => _overlay.Children.Remove(panel);
        _overlay.Children.Add(panel);
    }

    /// <summary>A small question over the session (a name to save under): <paramref name="ok"/> gets the trimmed answer.</summary>
    private void Prompt(string title, string placeholder, Action<string> ok)
    {
        var box = new TextBox { PlaceholderText = placeholder, MinWidth = 280 };
        TextInputOptions.SetReturnKeyType(box, TextInputReturnKeyType.Done);
        var save = new Button { Content = "Save", IsDefault = true, Margin = new Thickness(0, 0, 8, 0) };
        var cancel = new Button { Content = "Cancel", IsCancel = true };
        var panel = new Border
        {
            Background = AppTheme.Panel,
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(16),
            Margin = new Thickness(0, 24, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            BoxShadow = BoxShadows.Parse("0 8 24 0 #80000000"),
            Child = new StackPanel
            {
                Spacing = 10,
                Children =
                {
                    new TextBlock { Text = title, FontSize = 16, FontWeight = FontWeight.SemiBold },
                    box,
                    new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Children = { save, cancel } },
                },
            },
        };
        void Close() => _overlay.Children.Remove(panel);
        void Accept()
        {
            var answer = box.Text?.Trim() ?? "";
            if (answer.Length == 0) return;
            Close();
            ok(answer);
        }
        save.Click += (_, _) => Accept();
        cancel.Click += (_, _) => Close();
        box.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { Accept(); e.Handled = true; }
            else if (e.Key == Key.Escape) { Close(); e.Handled = true; }
        };
        _overlay.Children.Add(panel);
        Dispatcher.UIThread.Post(() => box.Focus());
    }

    /// <summary>Windows › Reset Layout: the output alone, then the gauges below it and the windows on the right.</summary>
    private void ResetLayout()
    {
        _closedByUser.Clear();
        _dock.Restore(new LayoutState
        {
            Root = new LayoutNode
            {
                Type = LayoutNode.SplitType,
                Id = SessionDock.MainId,
                Orientation = "horizontal",
                Children = [new LayoutNode { Type = LayoutNode.DocumentsType, Id = SessionDock.DocumentsId }],
            },
        });
        // The tablet's vitals are in the strip under the toolbar: the Gauges window only through Windows.
        foreach (var (pane, _) in _windowViews.Values) _dock.Show(pane);
    }

    /// <summary>
    /// Shows each push button (cMUD's button bar) whose class is on as a round button floating over the output, with
    /// its caption (an emoji makes an icon). A tap runs the button's command; a drag moves it, and it stays there.
    /// </summary>
    private void ShowScriptButtons()
    {
        // Settings change often (every #VAR): rebuild only when the buttons shown would differ.
        var shown = Session.Profile.All<AzMud.Core.Model.Button>()
            .Where(b => b.IsEffectivelyEnabled && b.Type == AzMud.Core.Model.ButtonType.Push && b.Script.Length > 0)
            .ToList();
        var signature = string.Join('\n', shown.Select(b => $"{b.Caption}\t{b.Name}\t{b.ToolTip}\t{b.Script}"));
        if (signature == _scriptButtonsShown) return;
        _scriptButtonsShown = signature;
        _floatLayer.Children.Clear();
        _floating.Clear();
        foreach (var model in shown)
        {
            var caption = model.Caption.Length > 0 ? model.Caption : model.Name;
            var key = (model.Name.Length > 0 ? model.Name : caption).Trim().ToLowerInvariant();
            var view = new Border
            {
                Width = 52, Height = 52, CornerRadius = new CornerRadius(26),
                Background = AppTheme.Floating, BorderBrush = AppTheme.Accent, BorderThickness = new Thickness(1.5),
                BoxShadow = BoxShadows.Parse("0 2 8 0 #66000000"),
                Child = new TextBlock
                {
                    Text = caption, FontSize = caption.Length <= 2 ? 26 : 13, Foreground = AppTheme.Text,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                    TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap,
                },
            };
            var label = model.ToolTip is { Length: > 0 } tip ? tip : caption;
            Avalonia.Automation.AutomationProperties.SetName(view, label);
            var script = model.Script;
            var language = model.Language;
            AttachFloating(view, key, () =>
            {
                if (Session is MobileClientSession client) client.RunScript(script, language);
                else Session.SubmitInput(script);
            });
            _floatLayer.Children.Add(view);
            _floating.Add((view, key));
        }
        PlaceFloating();
    }

    /// <summary>A tap runs <paramref name="run"/>; a drag (past a little slop) moves the button and keeps where it ends.</summary>
    private void AttachFloating(Border view, string key, Action run)
    {
        Point? start = null;
        var origin = new Point();
        var dragging = false;
        view.PointerPressed += (_, e) =>
        {
            start = e.GetPosition(_floatLayer);
            origin = new Point(Canvas.GetLeft(view), Canvas.GetTop(view));
            dragging = false;
            view.Opacity = 0.7;
            e.Pointer.Capture(view);
            e.Handled = true;
        };
        view.PointerMoved += (_, e) =>
        {
            if (start is not { } from) return;
            var delta = e.GetPosition(_floatLayer) - from;
            if (!dragging && Math.Abs(delta.X) + Math.Abs(delta.Y) < 10) return;
            dragging = true;
            SetFloating(view, origin.X + delta.X, origin.Y + delta.Y);
            e.Handled = true;
        };
        view.PointerReleased += (_, e) =>
        {
            if (start is null) return;
            start = null;
            view.Opacity = 1;
            e.Pointer.Capture(null);
            if (dragging)
            {
                Session.Profile.Options[FloatOption + key] = FormattableString.Invariant($"{Canvas.GetLeft(view):0},{Canvas.GetTop(view):0}");
                _saveTimer.Stop();
                _saveTimer.Start();
            }
            else run();
            e.Handled = true;
        };
        view.PointerCaptureLost += (_, _) =>
        {
            start = null;
            view.Opacity = 1;
        };
    }

    /// <summary>
    /// Puts each floating button where it was left (else down the right-hand side, above the bottom), kept inside the
    /// output.
    /// </summary>
    private void PlaceFloating()
    {
        var size = _floatLayer.Bounds.Size;
        if (size.Width <= 0 || size.Height <= 0) return;
        for (var i = 0; i < _floating.Count; i++)
        {
            var (view, key) = _floating[i];
            var saved = Session.Profile.Options.GetValueOrDefault(FloatOption + key)?.Split(',');
            if (saved is [var xs, var ys]
                && double.TryParse(xs, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var x)
                && double.TryParse(ys, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var y))
                SetFloating(view, x, y);
            else SetFloating(view, size.Width - 64, size.Height - 64 * (i + 1) - 8);
        }
    }

    private void SetFloating(Border view, double x, double y)
    {
        var size = _floatLayer.Bounds.Size;
        Canvas.SetLeft(view, Math.Clamp(x, 4, Math.Max(4, size.Width - view.Width - 4)));
        Canvas.SetTop(view, Math.Clamp(y, 4, Math.Max(4, size.Height - view.Height - 4)));
    }

    /// <summary>More › Movement Pad: opens or closes the pad (the compass button does the same).</summary>
    private void ToggleQuickRow() => SetMovePadOpen(_movePad?.IsVisible != true);

    /// <summary>
    /// The phone's movement pad: the eight directions round look, with up, down and scan beside them, floating over the
    /// bottom left of the output until dragged elsewhere by its handle. It stays open while you walk; the compass button closes it.
    /// </summary>
    private readonly List<(string Command, Button Key)> _padKeys = new();

    /// <summary>The pad's ways out of this room, outlined in the accent (once the game has shown the room's exits).</summary>
    private void ShowPadExits()
    {
        var exits = _room.Exits;
        foreach (var (command, key) in _padKeys)
        {
            var open = exits.Contains(command);
            key.BorderBrush = open ? AppTheme.Accent : AppTheme.Border;
            key.BorderThickness = new Thickness(open ? 2 : 1);
            key.Foreground = open || command == "look" ? AppTheme.AccentText : AppTheme.Text;
        }
    }

    private Border MovementPad()
    {
        (string Label, string Command, bool Main)[] keys =
        [
            ("nw", "nw", false), ("n", "n", true), ("ne", "ne", false), ("up", "u", true),
            ("w", "w", true), ("look", "look", false), ("e", "e", true), ("down", "d", true),
            ("sw", "sw", false), ("s", "s", true), ("se", "se", false), ("scan", "scan", false),
        ];
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*,*,*"), RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto") };
        grid.Children.Add(MovePadGrip());
        for (var i = 0; i < keys.Length; i++)
        {
            var (label, command, main) = keys[i];
            var key = new Button
            {
                Content = label, Height = 48, Margin = new Thickness(3), CornerRadius = new CornerRadius(9),
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center, FontSize = label.Length > 2 ? 13 : 15,
                Background = main ? AppTheme.KeyMain : AppTheme.Key,
                Foreground = label == "look" ? AppTheme.AccentText : AppTheme.Text,
                BorderBrush = AppTheme.Border, BorderThickness = new Thickness(1),
            };
            key.Focusable = false;
            key.Click += (_, _) => Send(command, remember: false);
            _padKeys.Add((command, key));
            Grid.SetColumn(key, i % 4);
            Grid.SetRow(key, i / 4 + 1);
            grid.Children.Add(key);
        }
        return new Border
        {
            Child = grid, Width = 260, Padding = new Thickness(7, 0, 7, 7), Margin = new Thickness(10, 0, 0, 8),
            RenderTransform = _movePadOffset,
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom, ZIndex = 5,
            CornerRadius = new CornerRadius(16),
            Background = AppTheme.Floating,
            BorderBrush = AppTheme.Border, BorderThickness = new Thickness(1),
            BoxShadow = BoxShadows.Parse("0 10 30 0 #B0000000"),
        };
    }

    /// <summary>
    /// The handle along the top of the movement pad: drag it to move the pad anywhere over the output (it stays where it
    /// was left, next time too); double-tap it to put the pad back in the bottom left corner.
    /// </summary>
    private Control MovePadGrip()
    {
        var grip = new Border
        {
            Height = 26, Background = Brushes.Transparent,
            Child = new Border
            {
                Width = 44, Height = 5, CornerRadius = new CornerRadius(3), Background = AppTheme.Border,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            },
        };
        Grid.SetColumnSpan(grip, 4);
        Avalonia.Automation.AutomationProperties.SetName(grip, "Move the movement pad");
        Point? start = null;
        var startOffset = new Point();
        grip.PointerPressed += (_, e) =>
        {
            if (_movePad?.Parent is not Visual area) return;
            start = e.GetPosition(area);
            startOffset = new Point(_movePadOffset.X, _movePadOffset.Y);
            e.Pointer.Capture(grip);
            e.Handled = true;
        };
        grip.PointerMoved += (_, e) =>
        {
            if (start is not { } from || _movePad?.Parent is not Visual area) return;
            var delta = e.GetPosition(area) - from;
            MoveMovePad(startOffset.X + delta.X, startOffset.Y + delta.Y);
            e.Handled = true;
        };
        void Finish()
        {
            if (start is null) return;
            start = null;
            Session.Profile.Options[MovePadOption] = FormattableString.Invariant($"{_movePadOffset.X:0},{_movePadOffset.Y:0}");
            _saveTimer.Stop();
            _saveTimer.Start();
        }
        grip.PointerReleased += (_, e) =>
        {
            Finish();
            e.Pointer.Capture(null);
        };
        grip.PointerCaptureLost += (_, _) => Finish();
        grip.DoubleTapped += (_, e) =>
        {
            MoveMovePad(0, 0);
            Session.Profile.Options.Remove(MovePadOption);
            _saveTimer.Stop();
            _saveTimer.Start();
            e.Handled = true;
        };
        // Where it was left last time.
        var saved = Session.Profile.Options.GetValueOrDefault(MovePadOption)?.Split(',');
        if (saved is [var x, var y]
            && double.TryParse(x, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var sx)
            && double.TryParse(y, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var sy))
        {
            _movePadOffset.X = sx;
            _movePadOffset.Y = sy;
        }
        return grip;
    }

    /// <summary>Moves the movement pad by the given offset from its corner, kept wholly inside the output.</summary>
    private void MoveMovePad(double x, double y)
    {
        if (_movePad?.Parent is not Control area || area.Bounds.Width <= 0 || _movePad.Bounds.Width <= 0)
        {
            _movePadOffset.X = x;
            _movePadOffset.Y = y;
            return;
        }
        var pad = _movePad.Bounds;
        _movePadOffset.X = Math.Clamp(x, -pad.X, Math.Max(-pad.X, area.Bounds.Width - pad.Right));
        _movePadOffset.Y = Math.Clamp(y, Math.Min(0, -pad.Y), Math.Max(0, area.Bounds.Height - pad.Bottom));
    }

    private void SetMovePadOpen(bool open)
    {
        if (_movePad is null || _movePadButton is null) return;
        _movePad.IsVisible = open;
        if (open)
        {
            Dispatcher.UIThread.Post(() => MoveMovePad(_movePadOffset.X, _movePadOffset.Y), DispatcherPriority.Loaded);
            _movePadButton.Background = AppTheme.Accent;
            _movePadButton.Foreground = AppTheme.OnAccent;
        }
        else
        {
            _movePadButton.ClearValue(BackgroundProperty);
            _movePadButton.ClearValue(ForegroundProperty);
        }
    }

    private void ChangeTextSize(int delta)
    {
        _prefs.FontSize = Math.Clamp(_prefs.FontSize + delta, 8, 32);
        PreferencesChanged();
    }

    // ------------------------------------------------------------------ Level Up

    /// <summary>More › Level Up…: the page on a phone, a floating window on a tablet (like Preferences).</summary>
    private void OpenLevelUp()
    {
        if (_levelUp is not { } engine)
        {
            Note("Level Up needs a game session (not the demo).");
            return;
        }
        void Save()
        {
            _saveTimer.Stop();
            _saveTimer.Start();
        }
        // A new page each time: it reads the scripts' areas again (they may have been edited).
        if (!_phone)
        {
            if (_levelUpWindow is not null) _overlay.Children.Remove(_levelUpWindow);
            _levelUpView = new LevelUpView(engine, _room, MapPathToStart, Session.Profile, Save, CloseLevelUp);
            _levelUpView.SetDoneVisible(false);
            _levelUpWindow = new FloatingWindow("Level Up", _levelUpView, Session.Profile.Options.GetValueOrDefault(LevelUpWindowOption), frame =>
            {
                Session.Profile.Options[LevelUpWindowOption] = frame;
                Save();
            }, CloseLevelUp, new Size(560, 720));
            _overlay.Children.Insert(_overlay.Children.Count(c => c is FloatingWindow), _levelUpWindow);
            LightToolbar();
            return;
        }
        _levelUpView = new LevelUpView(engine, _room, MapPathToStart, Session.Profile, Save, CloseLevelUp);
        _shell?.ShowExtra(_levelUpView);
    }

    /// <summary>The header's 💪: opens Level Up, or closes it when it is the page on screen.</summary>
    private void ToggleLevelUp()
    {
        if (_levelUpWindow is not null || _levelUpView is not null && _shell?.IsShowing(_levelUpView) == true) CloseLevelUp();
        else OpenLevelUp();
    }

    /// <summary>The header's 🗺️: opens the map, or closes it when it is the page on screen.</summary>
    private void ToggleMap()
    {
        if (_mapWindow is not null || _mapView is not null && _shell?.IsShowing(_mapView) == true) CloseMap();
        else OpenMap();
    }

    private void CloseLevelUp()
    {
        if (_levelUpWindow is not null)
        {
            _overlay.Children.Remove(_levelUpWindow);
            _levelUpWindow = null;
        }
        else _shell?.Select(PhoneShell.Tab.Output);
        _levelUpView = null;
        LightToolbar();
    }

    // ------------------------------------------------------------------ fast walk

    /// <summary>More › Fast Walk…: a page on a phone, a floating window on a tablet (like Level Up).</summary>
    private void OpenFastWalk()
    {
        HideKeyboard();
        // A new page each time: the paths may have been edited.
        var view = _walkView = new FastWalkView(Session.Profile, directions =>
        {
            // A phone's page makes way for the game; a tablet's window stays open over it.
            if (_phone) CloseFastWalk();
            if (AzMud.App.Services.FastWalkDirections.Command(Session.Profile, directions) is { } command) Session.SubmitInput(command);
        }, CloseFastWalk);
        if (_phone)
        {
            _shell?.ShowExtra(view);
            return;
        }
        if (_walkWindow is not null) _overlay.Children.Remove(_walkWindow);
        view.SetDoneVisible(false);
        _walkWindow = new FloatingWindow("Fast Walk", view, Session.Profile.Options.GetValueOrDefault(WalkWindowOption), frame =>
        {
            Session.Profile.Options[WalkWindowOption] = frame;
            _saveTimer.Stop();
            _saveTimer.Start();
        }, CloseFastWalk, new Size(520, 680));
        _overlay.Children.Insert(_overlay.Children.Count(c => c is FloatingWindow), _walkWindow);
        LightToolbar();
    }

    /// <summary>The header's 🏃 and the tablet toolbar's Fast Walk: opens it, or closes it when it is on screen.</summary>
    private void ToggleFastWalk()
    {
        if (_walkWindow is not null || _walkView is not null && _shell?.IsShowing(_walkView) == true) CloseFastWalk();
        else OpenFastWalk();
    }

    private void CloseFastWalk()
    {
        if (_walkWindow is not null)
        {
            _overlay.Children.Remove(_walkWindow);
            _walkWindow = null;
        }
        else _shell?.Select(PhoneShell.Tab.Output);
        _walkView = null;
        LightToolbar();
    }

    // ------------------------------------------------------------------ map

    /// <summary>The map DSL sessions' scripts use (travel, #WALK, %roomname…), on the world map's rooms; null until it loads.</summary>
    private AzMud.Mapper.Services.MapService? _scriptMap;

    /// <summary>
    /// Gives a DSL session's scripts the world map, as the desktop does: without it the bundled travel scripts (travel,
    /// healer, mapsync, continent…) find no rooms. Made once the map has loaded, and again if it is replaced.
    /// </summary>
    private void EnsureScriptMap(Maps.WorldMap world)
    {
        if (Session is not MobileClientSession client) return;
        if (!PresetSession.Is(Session.Profile) && !string.Equals(Session.Profile.Host?.Trim(), PresetSession.Host, StringComparison.OrdinalIgnoreCase)) return;
        if (_scriptMap is not null && ReferenceEquals(_scriptMap.Database, world.Database)) return;
        _scriptMap = new AzMud.Mapper.Services.MapService(world.Database);
        client.SetScriptMap(_scriptMap);
    }

    /// <summary>The game showed a room: where that is on the world map.</summary>
    private void Locate()
    {
        if (Maps.WorldMap.Current is { } loaded) EnsureScriptMap(loaded);
        if (_room.Room is not { } name || Maps.WorldMap.Current is not { } world) return;
        if (world.Locate(name, _mapRoom) is { } found)
        {
            _mapRoom = found.RoomId;
            // The scripts' map follows too (when the room is sure, or it is nowhere yet), as the desktop's marker does.
            if (_scriptMap is { } scripts && Session is MobileClientSession client)
            {
                var room = found.RoomId;
                var sure = found.Sure;
                client.OnScriptThread(() =>
                {
                    if (scripts.CurrentRoomId != room && (sure || scripts.CurrentRoomId < 0))
                        // Without clearing the walk queue: a travel walk under way carries on from the room it reached.
                        scripts.Teleport(room.ToString(System.Globalization.CultureInfo.InvariantCulture), clearQueue: false);
                });
            }
            var arrived = _mapHost?.Moved(_mapRoom) == true;
            _mapView?.SetCurrentRoom(_mapRoom, arrived);
            ShowMiniMap();
            _watch?.SetZone(world.ZoneOf(_mapRoom) is { Length: > 0 } zone ? zone : null);
        }
        // Where you are changes whether you are at an area's start, and the walk there.
        UpdateWatchAreas();
    }

    // ------------------------------------------------------------------ Level Up on the watch

    /// <summary>The run, for the watch's Level Up page.</summary>
    private void UpdateWatchLevelUp()
    {
        if (_watch is not { } feed || _levelUp is not { } engine) return;
        if (engine.State == LevelUp.LevelUpState.Idle || engine.Area is not { } area)
        {
            feed.SetLevelUpInfo(null);
            return;
        }
        feed.SetLevelUpInfo(new System.Text.Json.Nodes.JsonObject
        {
            ["state"] = engine.State switch
            {
                LevelUp.LevelUpState.Running => engine.Fighting ? "Fighting" : "Running",
                LevelUp.LevelUpState.Resting => "Resting",
                LevelUp.LevelUpState.Paused => "Paused",
                LevelUp.LevelUpState.Waiting => "Waiting for the next lap",
                LevelUp.LevelUpState.Walking => "Walking to the start",
                LevelUp.LevelUpState.Done => "Done",
                _ => "",
            },
            ["area"] = area.Name,
            ["step"] = engine.Room,
            ["steps"] = area.Rooms.Count,
            ["detail"] = engine.Detail,
            ["lap"] = engine.Lap,
            ["kills"] = engine.Kills,
            ["xp"] = engine.Experience,
            ["startedAt"] = new DateTimeOffset(DateTime.SpecifyKind(engine.StartedAt, DateTimeKind.Utc)).ToUnixTimeMilliseconds(),
            ["paused"] = engine.State == LevelUp.LevelUpState.Paused,
            ["active"] = engine.IsActive,
        });
    }

    /// <summary>
    /// The areas the watch can start: the chosen one first, then those for the character's level (Level Up's "For my
    /// level"), each with its start room, whether you are there, and how many steps the map takes to get there.
    /// </summary>
    private void UpdateWatchAreas()
    {
        if (_watch is not { } feed || _levelUp is null) return;
        var settings = LevelUp.LevelUpSettings.Load(Session.Profile);
        var areas = settings.Areas(Session.Profile);
        var chosen = areas.FirstOrDefault(a => a.Id == settings.AreaId);
        var level = settings.MyLevel;
        var list = new List<LevelUp.LevelUpArea>();
        if (chosen is not null) list.Add(chosen);
        list.AddRange(areas.Where(a => !ReferenceEquals(a, chosen) && (level <= 0 || a.LevelMax <= 0 || level >= a.LevelMin && level <= a.LevelMax)).Take(chosen is null ? 6 : 5));
        var json = new System.Text.Json.Nodes.JsonArray();
        foreach (var (area, index) in list.Select((a, i) => (a, i)))
        {
            // The map's walk, for the first few only (each is a search of the whole map).
            var way = index < 3 ? MapPathToStart(area) : null;
            var here = way is not null ? way.Steps == 0 : area.StartRoom.Length > 0 && LevelUp.RoomTracker.Same(_room.Room, area.StartRoom);
            var walk = here ? null : way?.Steps;
            json.Add((System.Text.Json.Nodes.JsonNode)new System.Text.Json.Nodes.JsonObject
            {
                ["id"] = area.Id, ["name"] = area.Name, ["levels"] = area.Levels, ["steps"] = area.Rooms.Count,
                ["start"] = area.StartRoom.Length > 0 ? area.StartRoom : way?.To ?? "", ["here"] = here, ["walk"] = walk, ["chosen"] = ReferenceEquals(area, chosen),
            });
        }
        feed.SetLevelUpAreas(json);
    }

    /// <summary>The watch's Level Up buttons: pause, resume, stop; start an area here, walk to its start first, or only walk there.</summary>
    private void WatchLevelUpAction(LevelUp.LevelUpEngine engine, string action, string? areaId)
    {
        switch (action)
        {
            case "pause": engine.Pause(); return;
            case "resume": engine.Resume(); return;
            case "stop": engine.Stop("stopped by you."); return;
        }
        if (action is not ("start" or "walkstart" or "walk")) return;
        var settings = LevelUp.LevelUpSettings.Load(Session.Profile);
        if (settings.Areas(Session.Profile).FirstOrDefault(a => a.Id == areaId) is not { } area) return;
        settings.AreaId = area.Id;
        settings.Save(Session.Profile);
        _saveTimer.Stop();
        _saveTimer.Start();
        var path = action == "start" ? null : MapPathToStart(area);
        if (path is null && action != "start")
        {
            Note($"Level Up: the map has no way to where {area.Name} starts. Go there yourself, then start.");
            return;
        }
        if (action == "walk")
        {
            if (path is not { Steps: 0 }) path?.Go();
        }
        else engine.Start(area, settings, path);
        UpdateWatchAreas();
    }

    /// <summary>
    /// Level Up: the way from here to an area's start room (null when the map can't tell): with the travel scripts, which
    /// also recall and take portals, else the map's own steps.
    /// </summary>
    private LevelUp.LevelUpWalk? MapPathToStart(LevelUp.LevelUpArea area)
    {
        if (Maps.WorldMap.Current is not { } world || _mapRoom <= 0 || LevelUp.LevelUpStarts.Find(world, area) is not { } start) return null;
        bool There() => LevelUp.LevelUpStarts.Standing(world, start, _mapRoom, _room);
        var commands = There() ? [] : world.PathCommands(_mapRoom, start);
        if (commands is null && !CanTravel) return null;
        var name = world.Database.GetRoom(start)?.Name ?? "";
        return new LevelUp.LevelUpWalk
        {
            Steps = commands?.Count, To = name, Go = () => MapHost().Go(start, commands), Halt = StopWalking,
            Arrived = There, Alike = () => LevelUp.RoomTracker.Same(_room.Room, name),
        };
    }

    /// <summary>Sends a walk, a command at a time.</summary>
    private void Walk(IReadOnlyList<string> commands)
    {
        foreach (var command in commands) Session.SubmitInput(command);
    }

    /// <summary>The bundled travel scripts are here and on: travel takes a room number, recalls and uses portals.</summary>
    private bool CanTravel => _scriptMap is not null && Session.Profile.FindAlias("travel") is not null;

    /// <summary>What the map page asks of this session (made once, so a walk outlives the page).</summary>
    private MapPageHost MapHost() => _mapHost ??= new MapPageHost
    {
        CurrentRoom = () => _mapRoom,
        CanTravel = () => CanTravel,
        Go = (room, commands) =>
        {
            if (CanTravel) Session.SubmitInput("travel " + room.ToString(System.Globalization.CultureInfo.InvariantCulture));
            else if (commands is not null) Walk(commands);
        },
        Recall = () => AskClan(clan =>
        {
            if (Session is not MobileClientSession client || clan is null) Session.SubmitInput("recall");
            else client.Evaluate($"%db(@RecallCmds, {clan})", command => Session.SubmitInput(command is { Length: > 0 } ? command : "recall"));
        }),
        Stop = StopWalking,
        ReadPlaces = ReadMapPlaces,
        Saved = () => (Session.Profile.Options.GetValueOrDefault(MapSavedOption) ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries)
            .Select(id => int.TryParse(id, out var room) ? room : 0).Where(room => room > 0).ToList(),
        SetSaved = rooms =>
        {
            Session.Profile.Options[MapSavedOption] = string.Join('|', rooms);
            _saveTimer.Stop();
            _saveTimer.Start();
        },
        Lines = () => _recentLines.ToList(),
    };

    /// <summary>The character's affiliation in the travel scripts ("justice"), or null without them.</summary>
    private void AskClan(Action<string?> then)
    {
        if (!CanTravel || Session is not MobileClientSession client) then(null);
        else client.Evaluate("@travelclan()", clan => then(clan is { Length: > 0 } && clan.All(c => char.IsLetterOrDigit(c) || c == '_') ? clan : null));
    }

    private void ReadMapPlaces(Action<MapPlaces> then) => AskClan(clan =>
    {
        if (clan is null || Session is not MobileClientSession client) return;
        static int Room(string? value) => int.TryParse(value, out var room) ? room : 0;
        client.Evaluate($"%db(@HealerRooms, {clan})", healer =>
            client.Evaluate($"%db(@HomeRooms, {clan})", home =>
                client.Evaluate($"@PortalRoom_{clan}", portal => then(new MapPlaces(Room(healer), Room(home), Room(portal))))));
    });

    /// <summary>
    /// Stops a walk: "~" makes DSL drop the commands it has not carried out yet, and the scripts forget the walk, so nothing
    /// starts it again (a portal still to enter, a door just opened, a recall about to land).
    /// </summary>
    private void StopWalking()
    {
        Session.SendKeys("~\r\n", localEcho: false);
        if (Session is not MobileClientSession client || !CanTravel) return;
        client.RunScript("#STOP;#NODIR 1;#var TravelEnter \"\";#var TravelLandRoom \"\";#var WalkDest \"\";#var DoorGuard \"\";#var PortalPending \"\"",
            AzMud.Core.Model.ScriptLanguage.ZScript);
        client.OnScriptThread(() =>
        {
            foreach (var waiting in Session.Profile.All<Trigger>().Where(t => t.Has(TriggerFlags.Temporary) && t.Script.Contains("travelgo", StringComparison.OrdinalIgnoreCase)).ToList())
                waiting.Parent?.Remove(waiting);
        });
        client.NotifySettingsChanged();
    }

    private bool MiniMapOn => Session.Profile.Options.GetValueOrDefault(MiniMapOption) == "shown";

    private void ToggleMiniMap()
    {
        Session.Profile.Options[MiniMapOption] = MiniMapOn ? "hidden" : "shown";
        _saveTimer.Stop();
        _saveTimer.Start();
        ShowMiniMap();
    }

    /// <summary>Holding the map button (🗺️, the toolbar's Map): the mini-map on or off, saying why if it can't be seen yet.</summary>
    private void HoldMap()
    {
        ToggleMiniMap();
        if (!MiniMapOn || _mini.IsVisible) return;
        Note(_mapRoom > 0 && Maps.WorldMap.Current is not null ? "The mini-map is on. It shows when the keyboard is closed."
            : "The mini-map is on. It shows once the map knows where you are (type look).");
    }

    /// <summary>
    /// Pressing and holding <paramref name="button"/> does <paramref name="held"/>, and letting go is then not a tap. Moving
    /// the finger (scrolling the toolbar) is not a hold.
    /// </summary>
    private static void OnHold(Button button, Action held)
    {
        var start = new Point();
        var done = false;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            done = true;
            held();
        };
        button.AddHandler(PointerPressedEvent, (_, e) =>
        {
            start = e.GetPosition(button);
            done = false;
            timer.Stop();
            timer.Start();
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        button.AddHandler(PointerMovedEvent, (_, e) =>
        {
            var moved = e.GetPosition(button) - start;
            if (Math.Abs(moved.X) > 10 || Math.Abs(moved.Y) > 10) timer.Stop();
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        button.AddHandler(PointerReleasedEvent, (_, e) =>
        {
            timer.Stop();
            if (!done) return;
            done = false;
            // Not a click. Letting go of the finger afterwards keeps the button from staying drawn as pressed.
            e.Handled = true;
            var pointer = e.Pointer;
            Dispatcher.UIThread.Post(() => { if (pointer.Captured is not null) pointer.Capture(null); });
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        button.PointerCaptureLost += (_, _) => timer.Stop();
        button.DetachedFromVisualTree += (_, _) => timer.Stop();
    }

    /// <summary>
    /// The mini-map: shown once the character is on the map, where it was left (else the top right corner), and put away
    /// while the output is too low for it (the keyboard is up). It keeps the size it was given, as far as it fits.
    /// </summary>
    private void ShowMiniMap()
    {
        var size = _miniLayer.Bounds.Size;
        if (!MiniMapOn || _mapRoom <= 0 || Maps.WorldMap.Current is not { } world || size.Height < MapMiniView.High * 1.8)
        {
            _mini.IsVisible = false;
            return;
        }
        _mini.IsVisible = true;
        _mini.Show(world, _mapRoom, _mapHost?.Trip?.Target ?? 0);
        if (_mini.Resizing) return;
        if (Session.Profile.Options.GetValueOrDefault(MiniMapSizeOption)?.Split(',') is [var ws, var hs]
            && double.TryParse(ws, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var w)
            && double.TryParse(hs, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var h))
            _mini.SetSize(w, h, size);
        if (Session.Profile.Options.GetValueOrDefault(FloatOption + MiniMapKey)?.Split(',') is [var xs, var ys]
            && double.TryParse(xs, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var x)
            && double.TryParse(ys, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var y))
            SetFloating(_mini, x, y);
        else SetFloating(_mini, size.Width - _mini.Width - 8, 8);
    }

    /// <summary>More › Map…: the page on a phone, a floating window on a tablet.</summary>
    private void OpenMap()
    {
        if (!_phone)
        {
            if (_mapWindow is not null) _overlay.Children.Remove(_mapWindow);
            _mapView = new MapPageView(MapHost(), CloseMap);
            _mapView.SetDoneVisible(false);
            _mapWindow = new FloatingWindow("Map", _mapView, Session.Profile.Options.GetValueOrDefault(MapWindowOption), frame =>
            {
                Session.Profile.Options[MapWindowOption] = frame;
                _saveTimer.Stop();
                _saveTimer.Start();
            }, CloseMap, new Size(640, 640));
            _overlay.Children.Insert(_overlay.Children.Count(c => c is FloatingWindow), _mapWindow);
            LightToolbar();
            return;
        }
        _mapView = new MapPageView(MapHost(), CloseMap);
        _shell?.ShowExtra(_mapView);
    }

    private void CloseMap()
    {
        if (_mapWindow is not null)
        {
            _overlay.Children.Remove(_mapWindow);
            _mapWindow = null;
        }
        else _shell?.Select(PhoneShell.Tab.Output);
        _mapView = null;
        LightToolbar();
    }

    // ------------------------------------------------------------------ preferences

    private void OpenPreferences()
    {
        if (!_phone)
        {
            // A tablet: a floating window, like the package editor (its own place and size).
            if (_prefsWindow is null)
            {
                var view = new PreferencesView(_prefs, PreferencesChanged, ClosePreferencesWindow, WindowFontAccess());
                view.SetDoneVisible(false);
                _prefsWindow = new FloatingWindow("Preferences", view, Session.Profile.Options.GetValueOrDefault(PrefsWindowOption), frame =>
                {
                    Session.Profile.Options[PrefsWindowOption] = frame;
                    _saveTimer.Stop();
                    _saveTimer.Start();
                }, ClosePreferencesWindow, new Size(780, 620));
            }
            if (!_overlay.Children.Contains(_prefsWindow)) _overlay.Children.Insert(0, _prefsWindow);
            else
            {
                // Already open: to the front, over the package editor.
                _overlay.Children.Remove(_prefsWindow);
                _overlay.Children.Insert(_overlay.Children.Count(c => c is FloatingWindow), _prefsWindow);
            }
            return;
        }
        if (_prefsPane is null)
        {
            _prefsPane = new PreferencesPane(new PreferencesView(_prefs, PreferencesChanged, () =>
            {
                _dock.Hide(_prefsPane!);
                _shell?.Select(PhoneShell.Tab.Output);
            }, WindowFontAccess()));
            _dock.Register(_prefsPane);
        }
        _dock.Show(_prefsPane);
        _shell?.ShowExtra(_prefsPane.View);
    }

    private FloatingWindow? _prefsWindow;
    private const string PrefsWindowOption = "tablet.prefs.window";

    private void ClosePreferencesWindow()
    {
        if (_prefsWindow is not null) _overlay.Children.Remove(_prefsWindow);
    }

    /// <summary>A preference changed: apply them, and save the session a moment later (not on every keystroke).</summary>
    private void PreferencesChanged()
    {
        ApplyPreferences();
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    /// <summary>The font, size and wrapping of the output, the windows and the command line, and the anti-spam.</summary>
    private void ApplyPreferences()
    {
        var font = MobileFonts.Family(_prefs.FontName);
        ApplyTo(_output);
        foreach (var (name, window) in _windowViews) ApplyTo(window.View, name);
        if (_allChat is not null) ApplyTo(_allChat);
        _input.FontFamily = font;
        if (Session is MobileClientSession client)
        {
            client.SetAntiSpam(_prefs.SpamLimit, _prefs.SpamMinLength, _prefs.SpamCommand);
            client.LogFormat = _prefs.LogFormat;
            client.LogTimestamps = _prefs.LogTimestamps;
        }
    }

    private void ApplyTo(OutputView view, string? window = null)
    {
        // A window's own font and size (Prefs › Window fonts; the desktop's Window Options › Font), else the output's.
        (string? Font, double Size) own = window is null ? (null, 0) : WindowFont(window);
        view.Font = MobileFonts.Family(own.Font is { Length: > 0 } font ? font : _prefs.FontName);
        view.TextSize = own.Size > 0 ? own.Size : _prefs.FontSize;
        view.SetWordWrap(_prefs.WordWrap, _prefs.AutoWrap ? 0 : _prefs.WrapColumn);
    }

    /// <summary>The key a window's own setting is kept under in the session (the desktop's, so both read it).</summary>
    private static string WindowOptionKey(string window, string option) => $"azmud.window.{window.Trim().ToLowerInvariant()}.{option}";

    /// <summary>A window's own font and size (null and 0: the output's).</summary>
    private (string? Font, double Size) WindowFont(string window)
    {
        var options = Session.Profile.Options;
        var font = options.GetValueOrDefault(WindowOptionKey(window, "font"));
        var size = double.TryParse(options.GetValueOrDefault(WindowOptionKey(window, "fontsize")), System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out var s) && s > 0 ? s : 0;
        return (string.IsNullOrWhiteSpace(font) ? null : font, size);
    }

    /// <summary>Prefs › Window fonts: the session's windows, and setting one's font (applied at once, saved shortly).</summary>
    private PreferencesView.WindowFonts WindowFontAccess() => new(
        () => _windowViews.Keys.Order(StringComparer.OrdinalIgnoreCase).ToList(),
        WindowFont,
        (window, font, size) =>
        {
            var options = Session.Profile.Options;
            if (font is { Length: > 0 }) options[WindowOptionKey(window, "font")] = font;
            else options.Remove(WindowOptionKey(window, "font"));
            if (size > 0) options[WindowOptionKey(window, "fontsize")] = size.ToString(System.Globalization.CultureInfo.InvariantCulture);
            else options.Remove(WindowOptionKey(window, "fontsize"));
            if (_windowViews.TryGetValue(window, out var open)) ApplyTo(open.View, window);
            _saveTimer.Stop();
            _saveTimer.Start();
        });

    private IEnumerable<OutputView> OutputViews()
    {
        var views = _windowViews.Values.Select(w => w.View).Prepend(_output);
        return _allChat is null ? views : views.Append(_allChat);
    }

    // ------------------------------------------------------------------ named windows, status bar, gauges

    private (WindowPane Pane, OutputView View) EnsureWindow(string name)
    {
        if (_windowViews.TryGetValue(name, out var window)) return window;
        var view = new OutputView(_linkCommand);
        ApplyTo(view, name);
        var pane = new WindowPane(name, view);
        _dock.Register(pane);
        window = (pane, view);
        _windowViews[name] = window;
        return window;
    }

    private static readonly System.Text.RegularExpressions.Regex CaptureCommand = new(
        @"#cap(?:ture)?[ \t]+\{?([A-Za-z0-9_'-]+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary>
    /// The windows the session's scripts capture to (<c>#CAP name</c>, <c>#CAPTURE name</c>), in the order the scripts
    /// first name them. A bare #CAPTURE (no window) is skipped.
    /// </summary>
    private static List<string> CaptureTargets(Profile profile)
    {
        var names = new List<string>();
        foreach (var setting in profile.Root.Descendants().OfType<ScriptedSetting>())
            foreach (System.Text.RegularExpressions.Match match in CaptureCommand.Matches(setting.Script))
            {
                var name = match.Groups[1].Value;
                if (!names.Contains(name, StringComparer.OrdinalIgnoreCase)) names.Add(name);
            }
        return names;
    }

    private void WindowLine(string name, StyledLine? line)
    {
        var window = EnsureWindow(name);
        // A window opens on the right the first time it gets text, unless the layout has it or the user closed it.
        if (!_dock.IsShown(window.Pane) && !_closedByUser.Contains(window.Pane.Id)) _dock.Show(window.Pane);
        if (line is not null)
        {
            window.View.AddLine(line);
            NotifyIfWanted(line);
            _shell?.ChatLine(window.Pane, line);
        }
    }

    private void CloseWindow(string name)
    {
        if (_windowViews.TryGetValue(name, out var window)) _dock.Hide(window.Pane);
    }

    /// <summary>
    /// A status item (#STATUS): its text with its colours in the status bar; empty text removes it. The status window's
    /// joined lines (#STWIN, id "stwin") go to the Status Window pane instead, as on the desktop.
    /// </summary>
    private void SetStatusItem(string id, string text)
    {
        if (string.Equals(id, "stwin", StringComparison.OrdinalIgnoreCase))
        {
            SetStatusWindow(text);
            return;
        }
        // A tablet shows the game's tick in its own spot, as the desktop does, instead of among the items.
        if (TickItem(text)) text = "";
        var index = _statusItems.FindIndex(i => string.Equals(i.Id, id, StringComparison.OrdinalIgnoreCase));
        if (text.Length == 0)
        {
            if (index >= 0) _statusItems.RemoveAt(index);
        }
        else if (index >= 0) _statusItems[index] = (id, text);
        else _statusItems.Add((id, text));
        _statusItemsPanel.Children.Clear();
        foreach (var (_, itemText) in _statusItems)
        {
            var item = Styled(DisplayText.ToLine(OneLine(itemText)));
            // The phone's status lines sit under the header in smaller text, to leave room for the game.
            if (_phone) item.FontSize = StatusFontSizePhone;
            _statusItemsPanel.Children.Add(item);
        }
        if (_statusStrip is not null) _statusStrip.IsVisible = _statusItems.Count > 0;
    }

    private string _statusWindowText = "";

    /// <summary>
    /// The Affects window (the phone's shield, the tablet's status window pane): the chips and spells from GMCP, or the
    /// status window's own lines while the game sends no spells.
    /// </summary>
    private Affects.AffectsView AffectsPane() => _affectsView ??= new Affects.AffectsView(_affects, _statusWindowLines)
    {
        Background = AppTheme.OutputBackground, TextSize = _phone ? 14 : 13,
    };

    /// <summary>Spells arrived before any status window text: the pane is made so the shield (and the tablet's menu) has it.</summary>
    private void EnsureAffectsPane()
    {
        if (_statusWindowPane is not null) return;
        _statusWindowPane = new StatusWindowPane(AffectsPane());
        _dock.Register(_statusWindowPane);
        _shell?.SetAffects(_statusWindowPane.View);
    }

    private void SetStatusWindow(string text)
    {
        _statusWindowText = text;
        _watch?.Affects(text);
        _statusWindowLines.Children.Clear();
        foreach (var line in DisplayText.ToLines(text)) _statusWindowLines.Children.Add(Styled(line, wrap: true));
        if (_statusWindowPane is null)
        {
            _statusWindowPane = new StatusWindowPane(AffectsPane());
            _dock.Register(_statusWindowPane);
        }
        _shell?.SetAffects(_statusWindowPane.View);
        if (text.Length > 0 && !_dock.IsShown(_statusWindowPane) && !_closedByUser.Contains(_statusWindowPane.Id)) _dock.Show(_statusWindowPane);
    }

    /// <summary>A line with its ANSI colours (and tappable links), in the output's font.</summary>
    private StyledTextBlock Styled(StyledLine line, bool wrap = false) => new()
    {
        Line = line,
        LinkCommand = _linkCommand,
        FontFamily = MobileFonts.Family(_prefs.FontName),
        Foreground = AppTheme.OutputText,
        VerticalAlignment = VerticalAlignment.Center,
        TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
        MinHeight = wrap ? 16 : 0,
    };

    private static string OneLine(string text) => text.Replace("\r\n", "  ").Replace('\r', ' ').Replace('\n', ' ');

    private void UpdateGauge(string id, string caption, double value, double max, string? color)
    {
        if (_phone)
        {
            UpdatePhoneGauge(id, caption, value, max, color);
            return;
        }
        // The vitals strip under the toolbar shows them; the Gauges window stays for Windows › Gauges.
        UpdateStripGauge(id, caption, value, max, color);
        if (!_gaugeViews.TryGetValue(id, out var gauge))
        {
            // One row per gauge: caption, a bar filling the pane's width, the percentage.
            var row = _gauges.RowDefinitions.Count;
            _gauges.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var label = new TextBlock { FontFamily = OutputView.Mono, FontWeight = FontWeight.Bold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 3, 10, 3) };
            var bar = new ProgressBar { MinHeight = 16, Height = 16, Minimum = 0, MinWidth = 60, VerticalAlignment = VerticalAlignment.Center, CornerRadius = new CornerRadius(3) };
            var percent = new TextBlock { FontFamily = OutputView.Mono, FontWeight = FontWeight.Bold, VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Right, Margin = new Thickness(10, 3, 0, 3), MinWidth = 48 };
            Grid.SetRow(label, row);
            Grid.SetRow(bar, row);
            Grid.SetRow(percent, row);
            Grid.SetColumn(bar, 1);
            Grid.SetColumn(percent, 2);
            _gauges.Children.Add(label);
            _gauges.Children.Add(bar);
            _gauges.Children.Add(percent);
            gauge = (bar, label, percent);
            _gaugeViews[id] = gauge;
        }
        gauge.Caption.Text = caption.Length > 0 ? DisplayText.StripAnsi(caption) : id;
        gauge.Bar.Maximum = max > 0 ? max : 100;
        gauge.Bar.Value = Math.Clamp(value, 0, gauge.Bar.Maximum);
        var share = max > 0 ? value / max : 0;
        gauge.Percent.Text = $"{Math.Round(share * 100)}%";
        if (color is { Length: > 0 } && Color.TryParse(color, out var c))
        {
            gauge.Bar.Foreground = new SolidColorBrush(c);
            gauge.Percent.Foreground = new SolidColorBrush(c);
        }
    }

    private readonly Dictionary<string, (ProgressBar Bar, TextBlock Label, StackPanel Cell)> _phoneGauges = new(StringComparer.OrdinalIgnoreCase);
    private double _phoneGaugeScale = 1;

    /// <summary>Lays the phone's gauges out at a size (Small 0.72, Medium 1, Large 1.35), in whole pixels so they stay sharp.</summary>
    private void ScalePhoneGauges(double scale)
    {
        _phoneGaugeScale = scale;
        _gauges.Margin = new Thickness(Math.Round(3 * scale), 0);
        foreach (var (bar, label, cell) in _phoneGauges.Values) SizePhoneGauge(bar, label, cell);
    }

    private void SizePhoneGauge(ProgressBar bar, TextBlock label, StackPanel cell)
    {
        var s = _phoneGaugeScale;
        label.FontSize = Math.Max(9, Math.Round(11 * s));
        bar.Height = bar.MinHeight = Math.Max(3, Math.Round(5 * s));
        cell.Spacing = Math.Max(2, Math.Round(3 * s));
        // A clear gap between the bars: 11 either side at Medium (22 between), never under 8 (16 between).
        cell.Margin = new Thickness(Math.Max(8, Math.Round(11 * s)), Math.Max(4, Math.Round(7 * s)));
    }

    /// <summary>
    /// A phone's gauges: one row, a column each, the caption and numbers ("HP 1851/1851") above a thin bar. However
    /// many there are, they share the width, so the row never wraps.
    /// </summary>
    private void UpdatePhoneGauge(string id, string caption, double value, double max, string? color)
    {
        caption = caption.Length > 0 ? DisplayText.StripAnsi(caption) : id;
        if (!_phoneGauges.TryGetValue(id, out var gauge))
        {
            var column = _gauges.ColumnDefinitions.Count;
            _gauges.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star));
            if (_gauges.RowDefinitions.Count == 0) _gauges.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var label = new TextBlock { FontSize = 11, Foreground = AppTheme.Muted, TextTrimming = TextTrimming.CharacterEllipsis };
            var brush = color is { Length: > 0 } && Color.TryParse(color, out var c) ? new SolidColorBrush(c) : GaugeBrush(caption, column);
            var bar = new ProgressBar
            {
                Height = 5, MinHeight = 5, MinWidth = 0, Minimum = 0, CornerRadius = new CornerRadius(3), Foreground = brush,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Background = AppTheme.Track,
            };
            // MinWidth 0: the theme's own minimum bar width could push the bars into each other on a narrow phone.
            var cell = new StackPanel { ClipToBounds = true, Children = { label, bar } };
            SizePhoneGauge(bar, label, cell);
            Grid.SetColumn(cell, column);
            _gauges.Children.Add(cell);
            gauge = (bar, label, cell);
            _phoneGauges[id] = gauge;
            if (!GaugesOff && !_dock.IsShown(_gaugesPane) && !_closedByUser.Contains(_gaugesPane.Id)) _dock.Show(_gaugesPane, SessionDock.BottomId);
        }
        gauge.Bar.Maximum = max > 0 ? max : 100;
        gauge.Bar.Value = Math.Clamp(value, 0, gauge.Bar.Maximum);
        gauge.Label.Text = max > 0 ? $"{caption} {value:0}/{max:0}" : $"{caption} {value:0}";
    }

    /// <summary>A gauge's colour when its source gives none: HP green, mana blue, move amber (the Tavern palette).</summary>
    private static IBrush GaugeBrush(string caption, int column)
    {
        var name = caption.ToUpperInvariant();
        // The theme's vitals colours (they change with it).
        return name.StartsWith("HP") || name.Contains("HEALTH") || name.StartsWith("HIT") ? AppTheme.Hp
            : name.StartsWith("M") && (name.StartsWith("MP") || name.StartsWith("MANA")) ? AppTheme.Mp
            : name.StartsWith("MV") || name.StartsWith("MOV") ? AppTheme.Mv
            : (column % 3) switch { 0 => AppTheme.Hp, 1 => AppTheme.Mp, _ => AppTheme.Mv };
    }

    // ------------------------------------------------------------------ command line

    private void OnInputKeyDown(object? sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Enter:
                SubmitInput();
                e.Handled = true;
                break;
            case Key.Up when _history.Count > 0:
                _historyIndex = Math.Max(0, _historyIndex - 1);
                SetInput(_history[_historyIndex]);
                e.Handled = true;
                break;
            case Key.Down when _history.Count > 0:
                _historyIndex = Math.Min(_history.Count, _historyIndex + 1);
                SetInput(_historyIndex < _history.Count ? _history[_historyIndex] : "");
                e.Handled = true;
                break;
        }
    }

    private void SetInput(string text)
    {
        _input.Text = text;
        _input.CaretIndex = text.Length;
    }

    private void SubmitInput()
    {
        var text = _input.Text ?? "";
        Send(text, remember: !_password);
        // cMUD's way (Prefs › Command line): the command stays, selected, so typing replaces it and Enter repeats it;
        // a password never stays, and Auto-clear empties the line.
        if (_password || _prefs.AutoClear) _input.Text = "";
        else SelectInput();
        _input.Focus();
        // Should the keyboard close anyway, open it again, ready for the next command. It may close a moment later
        // than this, so the keyboard's closing within a second of sending is caught too (once: OnInputPaneChanged).
        _reopenKeyboardUntil = DateTime.UtcNow.AddSeconds(1);
        Dispatcher.UIThread.Post(EnsureKeyboard, DispatcherPriority.Background);
    }

    private DateTime _reopenKeyboardUntil;
    private Point? _outputTapStart;

    /// <summary>Puts the on-screen keyboard away (the focus leaves the command line), if it is up.</summary>
    private void HideKeyboard()
    {
        if (_inputPane is not { State: InputPaneState.Open } || !_input.IsFocused) return;
        _reopenKeyboardUntil = default;
        _focusSink.Focus();
    }

    /// <summary>
    /// An invisible, zero-sized control beside the command line that the focus visits for a moment in
    /// <see cref="EnsureKeyboard"/>: moving off the command line and back makes the system show the keyboard again.
    /// </summary>
    private readonly Border _focusSink = new() { Focusable = true, Width = 0, Height = 0 };

    /// <summary>
    /// On a touchscreen, the keyboard is up for the command line: if it went down while the line kept its focus (Return
    /// on iOS), the focus is dropped and given back, which makes the system show the keyboard again. Nothing happens
    /// where there is no on-screen keyboard, or when it is already up.
    /// </summary>
    private void EnsureKeyboard()
    {
        if (_inputPane is null || _inputPane.State == InputPaneState.Open || !_input.IsEffectivelyVisible || _questions?.Asking == true) return;
        var start = _input.SelectionStart;
        var end = _input.SelectionEnd;
        _focusSink.Focus();
        _input.Focus();
        _input.SelectionStart = start;
        _input.SelectionEnd = end;
    }

    private void SelectInput()
    {
        _input.SelectionStart = 0;
        _input.SelectionEnd = _input.Text?.Length ?? 0;
        _input.Focus();
    }

    /// <summary>A window's reply command for the watch: the one set in Chat (press and hold its chip), else DSL's own.</summary>
    private string? WatchReplyCommand(string window)
    {
        // The last setting for a window wins (Enumerable.Reverse: an array's Reverse() would turn it round in place).
        foreach (var pair in Enumerable.Reverse((Session.Profile.Options.GetValueOrDefault(ChatReplyOption) ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries)))
        {
            var parts = pair.Split('=', 2);
            if (parts.Length == 2 && string.Equals(parts[0], window, StringComparison.OrdinalIgnoreCase))
                return parts[1].Trim().Length == 0 ? null : parts[1].Trim();
        }
        return ChatComposer.KnownCommand(window);
    }

    private void Send(string text, bool remember)
    {
        if (remember && text.Length > 0 && (_history.Count == 0 || _history[^1] != text)) _history.Add(text);
        _historyIndex = _history.Count;
        _output.ScrollToEnd();
        Session.SubmitInput(text);
    }

    private void ActivateLink(string link)
    {
        string? url;
        if (Session is MobileClientSession client) url = client.ActivateLink(link);
        else if (link.StartsWith("mxp:", StringComparison.OrdinalIgnoreCase)) url = null;
        else
        {
            Session.SubmitInput(link);
            url = null;
        }
        if (url is not null) OpenUrl(url);
    }

    private void OpenUrl(string url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && TopLevel.GetTopLevel(this) is { } top)
            _ = top.Launcher.LaunchUriAsync(uri);
    }

    // Telnet NAWS: the output's size in character cells.
    private void ReportWindowSize(Size size)
    {
        if (size.Width < 50) return;
        var columns = Math.Max(20, (int)((size.Width - 16) / (_output.TextSize * 0.6)));
        var rows = Math.Max(5, (int)(size.Height / (_output.TextSize * 1.2)));
        if (columns == _columns && rows == _rows) return;
        (_columns, _rows) = (columns, rows);
        _size.Text = $"{columns}×{rows}";
        Session.SetWindowSize(columns, rows);
    }

    // The on-screen keyboard: keep the command line above it.
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _inputPane = TopLevel.GetTopLevel(this)?.InputPane;
        if (_inputPane is not null) _inputPane.StateChanged += OnInputPaneChanged;
        UpdateConnection();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_inputPane is not null) _inputPane.StateChanged -= OnInputPaneChanged;
        _inputPane = null;
        base.OnDetachedFromVisualTree(e);
    }

    /// <summary>
    /// The on-screen keyboard opened or closed: the session moves up by as much as the keyboard covers it, so the command
    /// line sits just above the keyboard (on a phone the tab bar stays put underneath it).
    /// </summary>
    private void OnInputPaneChanged(object? sender, InputPaneStateEventArgs e)
    {
        if (_inputPane is { State: InputPaneState.Closed } && DateTime.UtcNow < _reopenKeyboardUntil)
        {
            _reopenKeyboardUntil = default;
            Dispatcher.UIThread.Post(EnsureKeyboard, DispatcherPriority.Background);
        }
        LiftForKeyboard();
        _output.ScrollToEnd();
    }

    /// <summary>
    /// Android 14 and older shrinks the window itself for the keyboard (adjustResize in MainActivity), so nothing is ever
    /// covered there. From Android 15 the window keeps its full height under the keyboard, as on iOS.
    /// </summary>
    private static readonly bool WindowShrinksForKeyboard = OperatingSystem.IsAndroid() && !OperatingSystem.IsAndroidVersionAtLeast(35);

    /// <summary>
    /// Lifts the session by what the open keyboard covers of it (nothing when it is closed). Not where the window shrinks:
    /// Avalonia's OccludedRect is measured up from the window's bottom edge, so in a window that already ends at the
    /// keyboard it lies a keyboard's height too high, and the session would move up twice.
    /// </summary>
    private void LiftForKeyboard()
    {
        var covered = 0.0;
        if (!WindowShrinksForKeyboard && _inputPane is { State: InputPaneState.Open } pane && TopLevel.GetTopLevel(this) is { } top
            && this.TranslatePoint(new Point(0, Bounds.Height), top) is { } bottom)
            covered = Math.Max(0, bottom.Y - pane.OccludedRect.Top);
        if (_shell is not null) _shell.SetKeyboardInset(covered);
        else _root.Margin = new Thickness(0, 0, 0, covered);
    }

    /// <summary>A toolbar button: an icon over a short label, as in the desktop app's toolbar (styled in MobileStyles.axaml).</summary>
    private sealed class ToolButton : Button
    {
        private readonly TextBlock _label;
        private readonly Control _icon;

        private bool _desktopLook;

        /// <summary>The desktop toolbar's look (a tablet): the icon in grey, a text icon ("abc", "@A") in italics.</summary>
        public void UseDesktopLook()
        {
            _desktopLook = true;
            if (_icon is TextBlock glyph) glyph.FontStyle = FontStyle.Italic;
            Lit = false;
        }

        /// <summary>Lit: the icon and label in the theme's accent (a window open, Level Up running).</summary>
        public bool Lit
        {
            set
            {
                // Unlit: the desktop's grey icon, or the theme's text colour.
                IBrush? icon = value ? AppTheme.AccentText : _desktopLook ? AppTheme.Muted : null;
                switch (_icon)
                {
                    case TemplatedControl c when icon is not null: c.Foreground = icon; break;
                    case TemplatedControl c: c.ClearValue(TemplatedControl.ForegroundProperty); break;
                    case TextBlock t when icon is not null: t.Foreground = icon; break;
                    case TextBlock t: t.ClearValue(TextBlock.ForegroundProperty); break;
                }
                if (value) _label.Foreground = AppTheme.AccentText;
                else _label.ClearValue(TextBlock.ForegroundProperty);
            }
        }

        /// <summary>A drawn icon (<see cref="Icons"/>).</summary>
        public ToolButton(Geometry icon, string label, Action action) : this(new PathIcon { Data = icon }, label, action)
        {
        }

        /// <summary>A text icon (the desktop's "abc" for aliases, "@A" for variables).</summary>
        public ToolButton(string glyph, string label, Action action) : this(new TextBlock { Text = glyph, Classes = { "glyph" } }, label, action)
        {
        }

        private ToolButton(Control icon, string label, Action action)
        {
            _label = new TextBlock { Text = label, Classes = { "label" } };
            _icon = icon;
            Content = new StackPanel { Children = { icon, _label } };
            Classes.Add("toolbar");
            Click += (_, _) => action();
        }

        protected override Type StyleKeyOverride => typeof(Button);

        public string Label
        {
            get => _label.Text ?? "";
            set => _label.Text = value;
        }
    }
}
