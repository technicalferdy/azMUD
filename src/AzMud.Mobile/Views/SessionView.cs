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
using Avalonia.Threading;
using AzMud.App.Session;
using AzMud.Core.Model;
using AzMud.Core.Text;
using AzMud.Mobile.Sessions;
using Button = Avalonia.Controls.Button;
using MenuItem = Avalonia.Controls.MenuItem;

namespace AzMud.Mobile.Views;

/// <summary>
/// One session, laid out like the desktop app: a toolbar (Sessions, the settings editors, view and connection buttons),
/// the output with the command line and gauges below it, the named windows (#CAPTURE, #WINDOW, MXP &lt;DEST&gt;) as tabs
/// on the right, and the status bar along the bottom. The package editor opens in the right-hand panel. On a narrow
/// screen (an iPhone, or an iPad in Split View) the right-hand panel takes the whole screen instead.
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
    private readonly WrapPanel _gauges = new() { Margin = new Thickness(8, 0, 8, 4) };
    private readonly Dictionary<string, (ProgressBar Bar, TextBlock Caption, TextBlock Percent)> _gaugeViews = new(StringComparer.OrdinalIgnoreCase);
    private readonly TabControl _windows = new() { TabStripPlacement = Dock.Bottom };
    private readonly Dictionary<string, (TabItem Tab, OutputView View)> _windowViews = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<(string Id, string Text)> _statusItems = [];
    private readonly TextBlock _connection, _statusText, _status;
    private readonly Ellipse _connectionDot = new() { Width = 9, Height = 9, Margin = new Thickness(0, 0, 6, 0) };
    private readonly ToolButton _connectButton;
    private readonly Grid _body;
    private readonly ContentControl _side = new();
    private readonly GridSplitter _splitter;
    private readonly DockPanel _root;
    private readonly List<string> _history = [];
    private SettingsEditorView? _editor;
    private bool _editorOpen, _windowsOpen = true;
    private double _sideWidth = 420;
    private int _historyIndex;
    private bool _password;
    private int _columns, _rows;
    private IInputPane? _inputPane;

    public SessionView(MainView main, IMudSession session)
    {
        _main = main;
        Session = session;
        _linkCommand = new DelegateCommand(p => { if (p is string link) ActivateLink(link); });
        _output = new OutputView(_linkCommand);

        // ---- toolbar
        _connectButton = new ToolButton("⏻", "Connect", ToggleConnection);
        var toolbar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 2,
            Margin = new Thickness(6, 4),
            Children =
            {
                new ToolButton("☰", "Sessions", _main.ShowList),
                Divider(),
                new ToolButton("⚙", "Settings", () => OpenEditor(null)),
                new ToolButton("abc", "Aliases", () => OpenEditor(SettingKind.Alias)),
                new ToolButton("@A", "Variables", () => OpenEditor(SettingKind.Variable)),
                new ToolButton("⚡", "Triggers", () => OpenEditor(SettingKind.Trigger)),
                new ToolButton("✦", "Events", () => OpenEditor(SettingKind.Event)),
                new ToolButton("ƒ", "Functions", () => OpenEditor(SettingKind.Function)),
                Divider(),
                new ToolButton("⇩", "Import", ImportSettings),
                ExportButton(),
                Divider(),
                new ToolButton("▥", "Windows", ToggleWindows),
                new ToolButton("✥", "Moves", ToggleQuickRow),
                new ToolButton("A−", "Smaller", () => ChangeTextSize(-1)),
                new ToolButton("A+", "Larger", () => ChangeTextSize(+1)),
                Divider(),
                _connectButton,
                new ToolButton("■", "Stop", () => Session.AbortScripts()),
                new ToolButton("✕", "Close", () => _main.Close(this)),
            },
        };
        var title = new TextBlock
        {
            Text = $"{session.Profile.Name} — azMUD", FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0), TextTrimming = TextTrimming.CharacterEllipsis,
        };
        var toolbarRow = new DockPanel();
        DockPanel.SetDock(title, Dock.Right);
        toolbarRow.Children.Add(title);
        toolbarRow.Children.Add(new ScrollViewer
        {
            Content = toolbar, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
        });
        var toolbarBorder = new Border { Child = toolbarRow, Background = new SolidColorBrush(Color.FromRgb(0x2B, 0x2B, 0x2E)) };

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
            Background = Brushes.Black,
        };
        TextInputOptions.SetAutoCapitalization(_input, false);
        TextInputOptions.SetShowSuggestions(_input, false);
        TextInputOptions.SetReturnKeyType(_input, TextInputReturnKeyType.Send);
        _input.AddHandler(KeyDownEvent, OnInputKeyDown, RoutingStrategies.Tunnel);
        var sendButton = new Button { Content = "Send", Margin = new Thickness(6, 0, 0, 0) };
        sendButton.Click += (_, _) => SubmitInput();
        var inputRow = new DockPanel { Margin = new Thickness(8, 6, 8, 6) };
        DockPanel.SetDock(sendButton, Dock.Right);
        inputRow.Children.Add(sendButton);
        inputRow.Children.Add(_input);

        // ---- the output column: output, movement buttons, command line, gauges
        var mainColumn = new DockPanel();
        DockPanel.SetDock(_gauges, Dock.Bottom);
        DockPanel.SetDock(inputRow, Dock.Bottom);
        DockPanel.SetDock(_quickRow, Dock.Bottom);
        mainColumn.Children.Add(_gauges);
        mainColumn.Children.Add(inputRow);
        mainColumn.Children.Add(_quickRow);
        mainColumn.Children.Add(_output);

        // ---- body: output column | splitter | right-hand panel (windows or package editor)
        _splitter = new GridSplitter { Width = 6, ResizeDirection = GridResizeDirection.Columns, Background = new SolidColorBrush(Color.FromRgb(0x2B, 0x2B, 0x2E)) };
        _body = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,0") };
        Grid.SetColumn(mainColumn, 0);
        Grid.SetColumn(_splitter, 1);
        Grid.SetColumn(_side, 2);
        _body.Children.Add(mainColumn);
        _body.Children.Add(_splitter);
        _body.Children.Add(_side);

        // ---- status bar
        _connection = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0) };
        _statusText = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        _status = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Opacity = 0.7, Margin = new Thickness(16, 0, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 360 };
        var statusRow = new DockPanel { Margin = new Thickness(10, 4) };
        DockPanel.SetDock(_connectionDot, Dock.Left);
        DockPanel.SetDock(_connection, Dock.Left);
        DockPanel.SetDock(_status, Dock.Right);
        statusRow.Children.Add(_connectionDot);
        statusRow.Children.Add(_connection);
        statusRow.Children.Add(_status);
        statusRow.Children.Add(_statusText);
        var statusBar = new Border { Child = statusRow, Background = new SolidColorBrush(Color.FromRgb(0x2B, 0x2B, 0x2E)) };

        _root = new DockPanel();
        DockPanel.SetDock(toolbarBorder, Dock.Top);
        DockPanel.SetDock(statusBar, Dock.Bottom);
        _root.Children.Add(toolbarBorder);
        _root.Children.Add(statusBar);
        _root.Children.Add(_body);
        Content = _root;

        _output.SizeChanged += (_, e) => ReportWindowSize(e.NewSize);
        SizeChanged += (_, _) => LayoutPanels();

        // Session events can come from any thread (the demo raises them on its own); handle them in order on the UI thread.
        session.LineAdded += (_, line) => Ui(() => _output.AddLine(line));
        session.PromptUpdated += (_, line) => Ui(() => _output.SetPrompt(line));
        session.OutputCleared += (_, _) => Ui(_output.Clear);
        session.Connected += (_, _) => Ui(UpdateConnection);
        session.Disconnected += (_, reason) => Ui(() =>
        {
            UpdateConnection();
            _status.Text = reason is { Length: > 0 } ? $"Disconnected: {reason}" : "Disconnected";
        });
        session.StatusChanged += (_, text) => Ui(() => _status.Text = text);
        session.EchoModeChanged += (_, password) => Ui(() =>
        {
            _password = password;
            _input.PasswordChar = password ? '•' : '\0';
            TextInputOptions.SetIsSensitive(_input, password);
        });

        // Scripts' windows, status items and gauges (real sessions only; the demo has no scripts).
        if (session is MobileClientSession { Ui: var ui })
        {
            ui.WindowLine += WindowLine;
            ui.WindowCleared += name => { if (_windowViews.TryGetValue(name, out var w)) w.View.Clear(); };
            ui.WindowClosed += CloseWindow;
            ui.StatusItem += SetStatusItem;
            ui.Gauge += UpdateGauge;
            ui.Message += text => _status.Text = text;
            ui.CommandLine += (text, _) => SetInput(text);
            ui.UrlRequested += OpenUrl;
            ui.SaveRequested += () => _main.Save(Session.Profile);
        }
        UpdateConnection();
        LayoutPanels();
    }

    public IMudSession Session { get; }

    public void Connect()
    {
        _status.Text = $"Connecting to {Session.Profile.Host}:{Session.Profile.Port}…";
        Session.Connect(Session.Profile.Host, Session.Profile.Port);
    }

    private static void Ui(Action action) => Dispatcher.UIThread.Post(action);

    private static Control Divider() => new Border
    {
        Width = 1, Margin = new Thickness(6, 8), Background = new SolidColorBrush(Color.FromArgb(0x50, 0xFF, 0xFF, 0xFF)),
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
        _connection.Text = connected
            ? $"Connected — {Session.Profile.Host}:{Session.Profile.Port}"
            : "Not connected";
    }

    private void OpenEditor(SettingKind? kind)
    {
        _editor ??= new SettingsEditorView(Session, () => _main.Save(Session.Profile), CloseEditor);
        _editor.ShowKind(kind);
        _editor.Refresh();
        _editorOpen = true;
        LayoutPanels();
    }

    private void CloseEditor()
    {
        _editorOpen = false;
        LayoutPanels();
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

    private Control ExportButton()
    {
        var flyout = new MenuFlyout();
        foreach (var (header, package) in new[] { ("cMUD XML (.xml)…", false), ("cMUD package (.pkg)…", true) })
        {
            var item = new MenuItem { Header = header };
            item.Click += async (_, _) =>
            {
                if (TopLevel.GetTopLevel(this) is not { } top) return;
                if (await SettingsFiles.ExportAsync(top, Session, package) is { } summary) Note(summary);
            };
            flyout.Items.Add(item);
        }
        return new ToolButton("⇧", "Export", static () => { }) { Flyout = flyout };
    }

    /// <summary>A message from the app (not the MUD): shown in the output and the status bar.</summary>
    private void Note(string text)
    {
        _output.AddLine(new StyledLine(text, new TextStyle(new RgbColor(0x5F, 0xD7, 0xFF), RgbColor.Default)) { IsLocal = true });
        _status.Text = text;
    }

    private void ToggleWindows()
    {
        if (_editorOpen) _editorOpen = false;
        else _windowsOpen = !_windowsOpen;
        LayoutPanels();
    }

    private void ToggleQuickRow() => _quickRow.IsVisible = !_quickRow.IsVisible;

    private void ChangeTextSize(int delta)
    {
        _output.TextSize += delta;
        foreach (var (_, view) in _windowViews.Values) view.TextSize = _output.TextSize;
    }

    /// <summary>
    /// The right-hand panel: the package editor while it is open, else the named windows (when there are any and they are
    /// shown). Wide screens show it beside the output; narrow ones show it instead of the output.
    /// </summary>
    private void LayoutPanels()
    {
        Control? side = _editorOpen ? _editor : _windowsOpen && _windowViews.Count > 0 ? _windows : null;
        var columns = _body.ColumnDefinitions;
        if (_side.Content is not null && columns[2].ActualWidth > 100 && Bounds.Width >= WideLayout) _sideWidth = columns[2].ActualWidth;
        _side.Content = side;
        if (side is null)
        {
            columns[0].Width = GridLength.Star;
            columns[2].Width = new GridLength(0);
            _splitter.IsVisible = false;
        }
        else if (Bounds.Width >= WideLayout || Bounds.Width == 0)
        {
            columns[0].Width = GridLength.Star;
            columns[2].Width = new GridLength(Math.Min(_sideWidth, Math.Max(300, Bounds.Width * 0.6)));
            _splitter.IsVisible = true;
        }
        else
        {
            columns[0].Width = new GridLength(0);
            columns[2].Width = GridLength.Star;
            _splitter.IsVisible = false;
        }
    }

    // ------------------------------------------------------------------ named windows, status bar, gauges

    private void WindowLine(string name, StyledLine? line)
    {
        if (!_windowViews.TryGetValue(name, out var window))
        {
            var view = new OutputView(_linkCommand) { TextSize = _output.TextSize };
            var tab = new TabItem { Header = name, Content = view, FontSize = 14 };
            _windows.Items.Add(tab);
            window = (tab, view);
            _windowViews[name] = window;
            if (_windows.SelectedItem is null) _windows.SelectedItem = tab;
            LayoutPanels();
        }
        if (line is not null) window.View.AddLine(line);
    }

    private void CloseWindow(string name)
    {
        if (!_windowViews.Remove(name, out var window)) return;
        _windows.Items.Remove(window.Tab);
        LayoutPanels();
    }

    private void SetStatusItem(string id, string text)
    {
        var index = _statusItems.FindIndex(i => string.Equals(i.Id, id, StringComparison.OrdinalIgnoreCase));
        if (text.Length == 0)
        {
            if (index >= 0) _statusItems.RemoveAt(index);
        }
        else if (index >= 0) _statusItems[index] = (id, text);
        else _statusItems.Add((id, text));
        _statusText.Text = string.Join("   ", _statusItems.Select(i => i.Text));
    }

    private void UpdateGauge(string id, string caption, double value, double max, string? color)
    {
        if (!_gaugeViews.TryGetValue(id, out var gauge))
        {
            var label = new TextBlock { FontFamily = OutputView.Mono, FontWeight = FontWeight.Bold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
            var bar = new ProgressBar { Width = 140, MinHeight = 14, Height = 14, Minimum = 0, VerticalAlignment = VerticalAlignment.Center };
            var percent = new TextBlock { FontFamily = OutputView.Mono, FontWeight = FontWeight.Bold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 18, 0), MinWidth = 44 };
            _gauges.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2), Children = { label, bar, percent } });
            gauge = (bar, label, percent);
            _gaugeViews[id] = gauge;
        }
        gauge.Caption.Text = caption.Length > 0 ? caption : id;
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
        _input.Text = "";
        Send(text, remember: !_password);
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

    private void OnInputPaneChanged(object? sender, InputPaneStateEventArgs e)
    {
        var height = _inputPane is { State: InputPaneState.Open } pane ? pane.OccludedRect.Height : 0;
        _root.Margin = new Thickness(0, 0, 0, height);
        _output.ScrollToEnd();
    }

    /// <summary>A toolbar button: a symbol over a short label, as in the desktop app's toolbar.</summary>
    private sealed class ToolButton : Button
    {
        private readonly TextBlock _label;

        public ToolButton(string glyph, string label, Action action)
        {
            _label = new TextBlock { Text = label, FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center };
            Content = new StackPanel
            {
                Spacing = 1,
                Children =
                {
                    new TextBlock { Text = glyph, FontSize = 18, FontWeight = FontWeight.SemiBold, HorizontalAlignment = HorizontalAlignment.Center },
                    _label,
                },
            };
            MinWidth = 64;
            Padding = new Thickness(6, 4);
            Background = Brushes.Transparent;
            BorderThickness = new Thickness(0);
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
