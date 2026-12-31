using System.ComponentModel;
using AzMud.App.Controls;
using AzMud.App.ViewModels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace AzMud.App.Views;

/// <summary>
/// View glue of a session's output document: the find bar's keys, the #STYLE colours on the output, the output's
/// mouse state for scripts (%selline, %selected), and character mode's typing target (the output or the command line). It registers with its <see cref="SessionView"/> when shown.
/// </summary>
public partial class OutputDocumentView : UserControl
{
    /// <summary>The last selection made was in the output (cMUD: Copy copies it, whatever the command line has selected).</summary>
    public bool OutputSelectionIsLatest { get; private set; }

    private SessionViewModel? _subscribed;

    public OutputDocumentView()
    {
        InitializeComponent();
        // After a click or a selection the command line has the keyboard again; in character mode the output keeps it.
        OutputView.SelectionCompleted += (_, _) =>
        {
            if (ViewModel is { CharMode: true }) OutputView.Focus();
            else CommandLine.Focus();
            // The output's selection is now the latest: Copy takes it, though the command line keeps its own selection.
            OutputSelectionIsLatest = OutputView.HasSelection;
        };
        // Selecting in the command line again (typing, Enter selecting the command, Shift+arrows) makes it the latest.
        CommandLine.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBox.SelectionStartProperty || e.Property == TextBox.SelectionEndProperty) OutputSelectionIsLatest = false;
        };
        // Character mode: a click on the output (text or not) makes it the typing target.
        OutputView.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (ViewModel is { CharMode: true } && e.GetCurrentPoint(OutputView).Properties.IsLeftButtonPressed) OutputView.Focus();
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel | Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo: true);
        OutputView.PropertyChanged += (_, e) =>
        {
            if (e.Property == IsKeyboardFocusWithinProperty) UpdateCharTyping();
        };
        CommandLine.GotFocus += (_, _) => _typingInOutput = false;
        OutputView.Clicked += (_, click) =>
        {
            if (ViewModel is { } vm) vm.LastClick = click;
        };
        FindBox.KeyDown += OnFindKeyDown;
        HistoryFlyout.Opening += (_, _) => FillHistory();
        CommandLineGrip.PointerPressed += OnGripPressed;
        CommandLineGrip.PointerReleased += OnGripReleased;
        CommandLineGrip.PointerCaptureLost += (_, _) => _gripFrom = null;
    }

    // ------------------------------------------------------------------ the command line's toolbar

    /// <summary>The command line's toolbar (its border; tests).</summary>
    public Border InputAreaBorder => InputArea;

    /// <summary>The toolbar's history button (▾).</summary>
    public Button CommandHistoryButton => HistoryButton;

    private MenuFlyout HistoryFlyout => (MenuFlyout)HistoryButton.Flyout!;

    /// <summary>The ▾'s menu: the last commands sent (the latest first); one picked goes on the command line.</summary>
    internal void FillHistory()
    {
        HistoryFlyout.Items.Clear();
        if (ViewModel is not { } vm) return;
        var items = vm.Input.History.Items.Reverse().Distinct(StringComparer.Ordinal).Take(20).ToList();
        if (items.Count == 0)
        {
            HistoryFlyout.Items.Add(new MenuItem { Header = "No commands sent yet", IsEnabled = false });
            return;
        }
        foreach (var command in items)
        {
            var item = new MenuItem { Header = command.Length > 80 ? command[..80] + "…" : command };
            item.Click += (_, _) =>
            {
                vm.Input.SetText(command);
                CommandLine.Focus();
                CommandLine.CaretIndex = command.Length;
            };
            HistoryFlyout.Items.Add(item);
        }
        HistoryFlyout.Items.Add(new Separator());
        HistoryFlyout.Items.Add(new MenuItem { Header = "Command History…", Command = vm.ShowCommandHistoryCommand });
    }

    private Point? _gripFrom;

    private void OnGripPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        _gripFrom = e.GetPosition(this);
        e.Pointer.Capture(CommandLineGrip);
        e.Handled = true;
    }

    /// <summary>The grip dropped: the command line docks at the top or the bottom, whichever half of the output it is in.</summary>
    private void OnGripReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_gripFrom is not { } from) return;
        _gripFrom = null;
        e.Pointer.Capture(null);
        var at = e.GetPosition(this);
        if (Math.Abs(at.Y - from.Y) < 8) return; // a click, not a drag
        DropCommandLineAt(at.Y);
        e.Handled = true;
    }

    /// <summary>Docks the command line at the edge nearest <paramref name="y"/> (in this view's coordinates).</summary>
    internal void DropCommandLineAt(double y)
    {
        if (ViewModel is not { } vm) return;
        var top = y < Bounds.Height / 2;
        if (top != vm.IsCommandLineAtTop) vm.SetCommandLinePosition(top);
        Dispatcher.UIThread.Post(() => CommandLine.Focus(), DispatcherPriority.Input);
    }

    private SessionViewModel? ViewModel => DataContext as SessionViewModel;

    /// <summary>The main output.</summary>
    public MudOutputView Output => OutputView;

    /// <summary>The command line.</summary>
    public CommandTextBox CommandInput => CommandLine;

    /// <summary>The find bar's text box.</summary>
    public TextBox FindTextBox => FindBox;

    private bool _typingInOutput;

    /// <summary>Character mode, and the output has the keyboard: keys go to the MUD as they are pressed.</summary>
    public bool IsCharTyping => ViewModel is { CharMode: true } && OutputView.IsKeyboardFocusWithin;

    /// <summary>Shift+Tab in character mode (TeSSH: "toggle between main session window and command line").</summary>
    public void ToggleCharTyping()
    {
        if (IsCharTyping) CommandLine.Focus();
        else if (ViewModel is { CharMode: true }) OutputView.Focus();
    }

    /// <summary>
    /// Focuses where typing went last: the command line, or in character mode the output when it had the keyboard last
    /// (cMUD "remembers if the command line last had focus or if the main window last had focus").
    /// </summary>
    public void FocusTypingTarget()
    {
        if (ViewModel is { CharMode: true } && _typingInOutput) OutputView.Focus();
        else CommandLine.Focus();
    }

    private void UpdateCharTyping()
    {
        if (ViewModel is not { } vm) return;
        var typing = IsCharTyping;
        if (typing) _typingInOutput = true;
        vm.IsCharTyping = typing;
    }

    private void ApplyCharMode()
    {
        if (ViewModel is not { } vm) return;
        OutputView.Focusable = vm.CharMode;
        if (!vm.CharMode)
        {
            _typingInOutput = false;
            if (OutputView.IsKeyboardFocusWithin) CommandLine.Focus();
        }
        UpdateCharTyping();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (this.FindAncestorOfType<SessionView>() is { } host) host.Document = this;
    }

    private Func<string>? _selectedText;
    private Func<string>? _outputSelection;
    private Func<AzMud.App.Output.PrintScope, IReadOnlyList<AzMud.Core.Text.StyledLine>>? _printLines;

    /// <summary>
    /// This view replaces <paramref name="old"/>: the session's view moved into another window, and Dock built its document
    /// again there. The command line's text, caret and selection and the typing target carry over, and the old view lets
    /// the session go.
    /// </summary>
    internal void TakeOver(OutputDocumentView old)
    {
        var text = old.CommandLine.Text ?? "";
        if (text.Length > 0 && (CommandLine.Text ?? "").Length == 0)
        {
            CommandLine.Text = text;
            CommandLine.SelectionStart = Math.Clamp(old.CommandLine.SelectionStart, 0, text.Length);
            CommandLine.SelectionEnd = Math.Clamp(old.CommandLine.SelectionEnd, 0, text.Length);
            CommandLine.CaretIndex = Math.Clamp(old.CommandLine.CaretIndex, 0, text.Length);
        }
        _typingInOutput = old._typingInOutput;
        old.DataContext = null;
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_subscribed is { } old)
        {
            old.PropertyChanged -= OnViewModelPropertyChanged;
            old.LevelUpBarChanged -= ShowLevelUpBar;
            old.Find.RevealRequested -= OnRevealRequested;
            old.Find.FocusRequested -= OnFindFocusRequested;
            // Only this view's: a view built since (the session's view moved to another window) has set its own.
            if (old.SelectedTextProvider == _selectedText) old.SelectedTextProvider = null;
            if (old.OutputSelectionProvider == _outputSelection) old.OutputSelectionProvider = null;
            if (old.PrintLinesProvider == _printLines) old.PrintLinesProvider = null;
        }
        _subscribed = ViewModel;
        ShowLevelUpBar();
        if (ViewModel is not { } vm) return;
        vm.PropertyChanged += OnViewModelPropertyChanged;
        vm.LevelUpBarChanged += ShowLevelUpBar;
        vm.Find.RevealRequested += OnRevealRequested;
        vm.Find.FocusRequested += OnFindFocusRequested;
        vm.SelectedTextProvider = _selectedText ??= () => !string.IsNullOrEmpty(CommandLine.SelectedText) ? CommandLine.SelectedText : OutputView.SelectedText;
        vm.OutputSelectionProvider = _outputSelection ??= () => OutputView.SelectedText;
        vm.PrintLinesProvider = _printLines ??= scope => scope == AzMud.App.Output.PrintScope.Selection ? OutputView.GetSelectedLines() : OutputView.GetScreenLines();
        ApplyStyles();
        ApplyCharMode();
    }

    /// <summary>Level Up's buttons over the text (they show themselves while a run is going).</summary>
    private void ShowLevelUpBar()
    {
        LevelUpLayer.Children.Clear();
        if (ViewModel?.NewLevelUpBar() is { } bar) LevelUpLayer.Children.Add(bar);
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(SessionViewModel.OutputForeground) or nameof(SessionViewModel.OutputBackground) or nameof(SessionViewModel.LinkForeground):
                ApplyStyles();
                break;
            case nameof(SessionViewModel.IsActive) when ViewModel?.IsActive == true:
                Dispatcher.UIThread.Post(FocusTypingTarget, DispatcherPriority.Input);
                break;
            case nameof(SessionViewModel.CharMode):
                ApplyCharMode();
                break;
        }
    }

    private void OnRevealRequested(OutputMatch match) => OutputView.Main.RevealLine(match.Line);

    private void OnFindFocusRequested() => Dispatcher.UIThread.Post(() =>
    {
        FindBox.Focus();
        FindBox.SelectAll();
    }, DispatcherPriority.Input);

    private void OnFindKeyDown(object? sender, KeyEventArgs e)
    {
        if (ViewModel is not { } vm) return;
        switch (e.Key)
        {
            case Key.Enter:
                if (e.KeyModifiers.HasFlag(KeyModifiers.Shift)) vm.Find.Previous();
                else vm.Find.Next();
                e.Handled = true;
                break;
            case Key.Escape:
                vm.Find.Close();
                CommandLine.Focus();
                e.Handled = true;
                break;
        }
    }

    /// <summary>#STYLE 0/4: script-set colours of the output, else the theme's.</summary>
    private void ApplyStyles()
    {
        if (ViewModel is not { } vm) return;
        foreach (var view in new[] { OutputView.Main, OutputView.Live })
        {
            Set(view, MudTextView.ForegroundProperty, vm.OutputForeground);
            Set(view, MudTextView.LinkForegroundProperty, vm.LinkForeground);
        }
        Set(OutputView.Main, MudTextView.BackgroundProperty, vm.OutputBackground);
        Set(OutputView, BackgroundProperty, vm.OutputBackground);
    }

    private static void Set(AvaloniaObject target, StyledProperty<Avalonia.Media.IBrush?> property, Avalonia.Media.IBrush? value)
    {
        if (value is null) target.ClearValue(property);
        else target.SetValue(property, value);
    }
}
