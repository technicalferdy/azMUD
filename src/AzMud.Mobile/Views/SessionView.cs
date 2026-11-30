using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Platform;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.TextInput;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using AzMud.App.Session;
using AzMud.Mobile.Sessions;

namespace AzMud.Mobile.Views;

/// <summary>
/// One session: a bar with the session's name and state, the output, a row of movement buttons and the command line.
/// </summary>
internal sealed class SessionView : UserControl
{
    private static readonly string[] QuickCommands = ["look", "n", "s", "e", "w", "ne", "nw", "se", "sw", "u", "d"];

    private readonly MainView _main;
    private readonly OutputView _output;
    private readonly TextBox _input;
    private readonly TextBlock _status;
    private readonly Button _connect;
    private readonly DockPanel _root;
    private readonly List<string> _history = [];
    private int _historyIndex;
    private bool _password;
    private int _columns, _rows;
    private IInputPane? _inputPane;

    public SessionView(MainView main, IMudSession session)
    {
        _main = main;
        Session = session;
        _output = new OutputView(new DelegateCommand(p => { if (p is string link) ActivateLink(link); }));

        // The bar: back to the list, the session's name and status, connect/disconnect, close.
        var back = new Button { Content = "‹ Sessions" };
        back.Click += (_, _) => _main.ShowList();
        _connect = new Button { Content = "Connect", Margin = new Thickness(0, 0, 6, 0) };
        _connect.Click += (_, _) =>
        {
            if (Session.IsConnected) Session.Disconnect();
            else Connect();
        };
        var close = new Button { Content = "Close" };
        close.Click += (_, _) => _main.Close(this);
        _status = new TextBlock { FontSize = 12, Opacity = 0.7, TextTrimming = TextTrimming.CharacterEllipsis };
        var titles = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 0),
            Children =
            {
                new TextBlock { Text = session.Profile.Name, FontSize = 16, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis },
                _status,
            },
        };
        var bar = new DockPanel { Margin = new Thickness(8, 6) };
        DockPanel.SetDock(back, Dock.Left);
        DockPanel.SetDock(close, Dock.Right);
        DockPanel.SetDock(_connect, Dock.Right);
        bar.Children.Add(back);
        bar.Children.Add(close);
        bar.Children.Add(_connect);
        bar.Children.Add(titles);

        // Movement and look, one tap each.
        var quick = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(8, 6, 8, 0) };
        foreach (var command in QuickCommands)
        {
            var button = new Button { Content = command, MinWidth = 44, HorizontalContentAlignment = HorizontalAlignment.Center };
            button.Click += (_, _) => Send(command, remember: false);
            quick.Children.Add(button);
        }
        var quickRow = new ScrollViewer
        {
            Content = quick,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };

        // The command line: Return sends; Up and Down (hardware keyboard) go through the history.
        _input = new TextBox { PlaceholderText = "Type a command", FontFamily = OutputView.Mono, FontSize = 16 };
        TextInputOptions.SetAutoCapitalization(_input, false);
        TextInputOptions.SetShowSuggestions(_input, false);
        TextInputOptions.SetReturnKeyType(_input, TextInputReturnKeyType.Send);
        _input.AddHandler(KeyDownEvent, OnInputKeyDown, RoutingStrategies.Tunnel);
        var sendButton = new Button { Content = "Send", Margin = new Thickness(6, 0, 0, 0) };
        sendButton.Click += (_, _) => SubmitInput();
        var inputRow = new DockPanel { Margin = new Thickness(8, 6, 8, 8) };
        DockPanel.SetDock(sendButton, Dock.Right);
        inputRow.Children.Add(sendButton);
        inputRow.Children.Add(_input);

        _root = new DockPanel();
        DockPanel.SetDock(bar, Dock.Top);
        DockPanel.SetDock(inputRow, Dock.Bottom);
        DockPanel.SetDock(quickRow, Dock.Bottom);
        _root.Children.Add(bar);
        _root.Children.Add(inputRow);
        _root.Children.Add(quickRow);
        _root.Children.Add(_output);
        Content = _root;

        _output.SizeChanged += (_, e) => ReportWindowSize(e.NewSize);

        // Session events can come from any thread (the demo raises them on its own); handle them in order on the UI thread.
        session.LineAdded += (_, line) => Ui(() => _output.AddLine(line));
        session.PromptUpdated += (_, line) => Ui(() => _output.SetPrompt(line));
        session.OutputCleared += (_, _) => Ui(_output.Clear);
        session.Connected += (_, _) => Ui(UpdateConnectButton);
        session.Disconnected += (_, reason) => Ui(() =>
        {
            UpdateConnectButton();
            _status.Text = reason is { Length: > 0 } ? $"Disconnected: {reason}" : "Disconnected";
        });
        session.StatusChanged += (_, text) => Ui(() => _status.Text = text);
        session.EchoModeChanged += (_, password) => Ui(() =>
        {
            _password = password;
            _input.PasswordChar = password ? '•' : '\0';
            TextInputOptions.SetIsSensitive(_input, password);
        });
    }

    public IMudSession Session { get; }

    public void Connect()
    {
        _status.Text = $"Connecting to {Session.Profile.Host}:{Session.Profile.Port}…";
        Session.Connect(Session.Profile.Host, Session.Profile.Port);
    }

    private static void Ui(Action action) => Dispatcher.UIThread.Post(action);

    private void UpdateConnectButton() => _connect.Content = Session.IsConnected ? "Disconnect" : "Connect";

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
        if (url is not null && Uri.TryCreate(url, UriKind.Absolute, out var uri) && TopLevel.GetTopLevel(this) is { } top)
            _ = top.Launcher.LaunchUriAsync(uri);
    }

    // Telnet NAWS: the output's size in character cells.
    private void ReportWindowSize(Size size)
    {
        var columns = Math.Max(20, (int)((size.Width - 16) / (OutputView.LineFontSize * 0.6)));
        var rows = Math.Max(5, (int)(size.Height / (OutputView.LineFontSize * 1.2)));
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
        UpdateConnectButton();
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
}
