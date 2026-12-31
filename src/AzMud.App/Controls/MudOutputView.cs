using System.Windows.Input;
using AzMud.App.Output;
using AzMud.Core.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;

namespace AzMud.App.Controls;

/// <summary>An entry of the output's context menu added by its owner (a #MENU item, an MXP link's command); "-" is a separator.</summary>
/// <param name="Caption">The text shown.</param>
/// <param name="Run">What choosing it does (null: nothing, or a sub-menu).</param>
/// <param name="Children">A sub-menu.</param>
/// <param name="ToolTip">A hint shown over the entry.</param>
public sealed record OutputMenuEntry(string Caption, Action? Run = null, IReadOnlyList<OutputMenuEntry>? Children = null, string? ToolTip = null)
{
    public bool IsSeparator => Caption == "-";
}

/// <summary>The owner's part of the context menu: its entries, and whether they replace the standard ones (an MXP link's menu).</summary>
public sealed record OutputMenuContent(IReadOnlyList<OutputMenuEntry> Entries, bool ReplaceStandard = false)
{
    public static OutputMenuContent None { get; } = new([]);
}

/// <summary>Supplies the owner's entries each time the output's context menu opens, for the right-clicked place.</summary>
public interface IOutputMenuProvider
{
    OutputMenuContent MenuFor(OutputClick? click);
}

/// <summary>
/// The MUD output area: a <see cref="MudTextView"/> with a scroll bar, a "more output below" indicator and
/// zMUD-style split-screen scrollback (while scrolled back, a live pane at the bottom keeps showing new output).
/// Reports the terminal size in character cells for NAWS. FontFamily/FontSize are inherited by the text views.
/// </summary>
/// <remarks>
/// cMUD's VT102 emulation: the rows a MUD keeps outside its scroll region (<see cref="StatusTopRows"/>,
/// <see cref="StatusBottomRows"/>: a status bar) are fixed panes above and below the scrollback, and a full-screen
/// program's alternate screen (<see cref="ScreenRows"/>) covers it. The panes take rows from the scrollback, not from the
/// size reported by NAWS, which stays the whole area's: the MUD's screen is the scrollback and its status rows together.
/// </remarks>
public sealed class MudOutputView : UserControl
{
    /// <summary>The rows above the MUD's scroll region, shown in a fixed pane above the scrollback (empty or null: none).</summary>
    public static readonly StyledProperty<IReadOnlyList<StyledLine>?> StatusTopRowsProperty =
        AvaloniaProperty.Register<MudOutputView, IReadOnlyList<StyledLine>?>(nameof(StatusTopRows));

    /// <summary>The rows below the MUD's scroll region, shown in a fixed pane below the scrollback.</summary>
    public static readonly StyledProperty<IReadOnlyList<StyledLine>?> StatusBottomRowsProperty =
        AvaloniaProperty.Register<MudOutputView, IReadOnlyList<StyledLine>?>(nameof(StatusBottomRows));

    /// <summary>A full-screen program's screen, shown over the scrollback (null: the scrollback).</summary>
    public static readonly StyledProperty<IReadOnlyList<StyledLine>?> ScreenRowsProperty =
        AvaloniaProperty.Register<MudOutputView, IReadOnlyList<StyledLine>?>(nameof(ScreenRows));

    public static readonly StyledProperty<OutputBuffer?> BufferProperty =
        MudTextView.BufferProperty.AddOwner<MudOutputView>();

    public static readonly StyledProperty<int> WrapColumnProperty =
        MudTextView.WrapColumnProperty.AddOwner<MudOutputView>();

    public static readonly StyledProperty<bool> SplitScrollbackProperty =
        AvaloniaProperty.Register<MudOutputView, bool>(nameof(SplitScrollback), true);

    /// <summary>The colour behind selected text (cMUD's <c>HighlightColor</c>); null keeps the theme's.</summary>
    public static readonly StyledProperty<IBrush?> SelectionBrushProperty =
        AvaloniaProperty.Register<MudOutputView, IBrush?>(nameof(SelectionBrush));

    /// <summary>Executed with the link text (string) when a link in the output is clicked.</summary>
    public static readonly StyledProperty<ICommand?> LinkCommandProperty =
        AvaloniaProperty.Register<MudOutputView, ICommand?>(nameof(LinkCommand));

    /// <summary>#FREEZE: the output stays still (split) while text keeps arriving; scrolling to the end unfreezes it.</summary>
    public static readonly StyledProperty<bool> FrozenProperty =
        AvaloniaProperty.Register<MudOutputView, bool>(nameof(Frozen), defaultBindingMode: BindingMode.TwoWay);

    public static readonly StyledProperty<bool> WordWrapProperty =
        MudTextView.WordWrapProperty.AddOwner<MudOutputView>();

    public static readonly StyledProperty<bool> ShowTimestampsProperty =
        MudTextView.ShowTimestampsProperty.AddOwner<MudOutputView>();

    public static readonly StyledProperty<bool> DeltaTimestampsProperty =
        MudTextView.DeltaTimestampsProperty.AddOwner<MudOutputView>();

    public static readonly StyledProperty<string> TimestampFormatProperty =
        MudTextView.TimestampFormatProperty.AddOwner<MudOutputView>();

    public static readonly StyledProperty<IBrush?> TimestampForegroundProperty =
        MudTextView.TimestampForegroundProperty.AddOwner<MudOutputView>();

    public static readonly StyledProperty<bool> DetectUrlsProperty =
        MudTextView.DetectUrlsProperty.AddOwner<MudOutputView>();

    public static readonly StyledProperty<double> LineSpacingProperty =
        MudTextView.LineSpacingProperty.AddOwner<MudOutputView>();

    public static readonly StyledProperty<int> WrapIndentProperty =
        MudTextView.WrapIndentProperty.AddOwner<MudOutputView>();

    public static readonly StyledProperty<bool> UnderlineLinksProperty =
        MudTextView.UnderlineLinksProperty.AddOwner<MudOutputView>();

    public static readonly StyledProperty<IInlineImageSource?> ImageSourceProperty =
        MudTextView.ImageSourceProperty.AddOwner<MudOutputView>();

    /// <summary>A finished selection goes to the clipboard (cMUD's "Automatically copy highlighted text to clipboard").</summary>
    public static readonly StyledProperty<bool> AutoCopySelectionProperty =
        AvaloniaProperty.Register<MudOutputView, bool>(nameof(AutoCopySelection));

    public bool AutoCopySelection
    {
        get => GetValue(AutoCopySelectionProperty);
        set => SetValue(AutoCopySelectionProperty, value);
    }

    /// <summary>The owner's context-menu entries (#MENU items, MXP link menus); null: the standard menu only.</summary>
    public static readonly StyledProperty<IOutputMenuProvider?> MenuProviderProperty =
        AvaloniaProperty.Register<MudOutputView, IOutputMenuProvider?>(nameof(MenuProvider));

    public static readonly StyledProperty<System.Text.RegularExpressions.Regex?> SearchPatternProperty =
        MudTextView.SearchPatternProperty.AddOwner<MudOutputView>();

    public static readonly StyledProperty<OutputMatch?> CurrentMatchProperty =
        MudTextView.CurrentMatchProperty.AddOwner<MudOutputView>();

    /// <summary>Context menu: Find… (null hides the item).</summary>
    public static readonly StyledProperty<ICommand?> FindCommandProperty =
        AvaloniaProperty.Register<MudOutputView, ICommand?>(nameof(FindCommand));

    /// <summary>Context menu: Save Scrollback… (null hides the item).</summary>
    public static readonly StyledProperty<ICommand?> SaveCommandProperty =
        AvaloniaProperty.Register<MudOutputView, ICommand?>(nameof(SaveCommand));

    /// <summary>Context menu: Clear (null hides the item).</summary>
    public static readonly StyledProperty<ICommand?> ClearCommandProperty =
        AvaloniaProperty.Register<MudOutputView, ICommand?>(nameof(ClearCommand));

    public static readonly DirectProperty<MudOutputView, int> TerminalColumnsProperty =
        AvaloniaProperty.RegisterDirect<MudOutputView, int>(nameof(TerminalColumns), o => o.TerminalColumns,
            (o, v) => { }, defaultBindingMode: BindingMode.OneWayToSource);

    public static readonly DirectProperty<MudOutputView, int> TerminalRowsProperty =
        AvaloniaProperty.RegisterDirect<MudOutputView, int>(nameof(TerminalRows), o => o.TerminalRows,
            (o, v) => { }, defaultBindingMode: BindingMode.OneWayToSource);

    private readonly Grid _grid;
    private readonly RowsPane _statusTop, _statusBottom, _screen;
    private readonly ScrollBar _scrollBar, _hScrollBar;
    private readonly GridSplitter _splitter;
    private readonly Button _moreBelow;
    private bool _splitShown;
    private double _liveHeight = -1;
    private OutputClick? _lastClick;
    private int _columns, _rows;

    public MudOutputView()
    {
        Main = new MudTextView();
        Live = new MudTextView { IsLive = true, IsVisible = false };
        Live.Classes.Add("live");
        foreach (var view in new[] { Main, Live })
        {
            view.Bind(MudTextView.BufferProperty, this.GetObservable(BufferProperty));
            view.Bind(MudTextView.WrapColumnProperty, this.GetObservable(WrapColumnProperty));
            view.Bind(MudTextView.WordWrapProperty, this.GetObservable(WordWrapProperty));
            view.Bind(MudTextView.ShowTimestampsProperty, this.GetObservable(ShowTimestampsProperty));
            view.Bind(MudTextView.DeltaTimestampsProperty, this.GetObservable(DeltaTimestampsProperty));
            view.Bind(MudTextView.TimestampFormatProperty, this.GetObservable(TimestampFormatProperty));
            view.Bind(MudTextView.TimestampForegroundProperty, this.GetObservable(TimestampForegroundProperty));
            view.Bind(MudTextView.DetectUrlsProperty, this.GetObservable(DetectUrlsProperty));
            view.Bind(MudTextView.LineSpacingProperty, this.GetObservable(LineSpacingProperty));
            view.Bind(MudTextView.WrapIndentProperty, this.GetObservable(WrapIndentProperty));
            view.Bind(MudTextView.UnderlineLinksProperty, this.GetObservable(UnderlineLinksProperty));
            view.Bind(MudTextView.ImageSourceProperty, this.GetObservable(ImageSourceProperty));
            view.SelectionCompleted += (_, _) =>
            {
                if (AutoCopySelection && HasSelection) CopyInBackground(CopySelectionAsync());
                SelectionCompleted?.Invoke(this, EventArgs.Empty);
            };
            view.Clicked += (_, click) =>
            {
                _lastClick = click;
                Clicked?.Invoke(this, click);
            };
        }
        this.GetObservable(SelectionBrushProperty).Subscribe(new Avalonia.Reactive.AnonymousObserver<IBrush?>(brush =>
        {
            foreach (var view in new[] { Main, Live })
                if (brush is null) view.ClearValue(MudTextView.SelectionBrushProperty);
                else view.SetValue(MudTextView.SelectionBrushProperty, brush);
        }));
        Main.Bind(MudTextView.SearchPatternProperty, this.GetObservable(SearchPatternProperty));
        Main.Bind(MudTextView.CurrentMatchProperty, this.GetObservable(CurrentMatchProperty));

        _scrollBar = new ScrollBar { Orientation = Orientation.Vertical, Minimum = 0, SmallChange = 1, AllowAutoHide = true };
        _scrollBar.Scroll += (_, e) =>
        {
            if (Buffer is { } b) Main.ScrollToLine(b.FirstIndex + (long)Math.Round(e.NewValue));
        };
        // Word wrap off: the long lines scroll sideways (shown only while a line on screen is wider than the view).
        _hScrollBar = new ScrollBar { Orientation = Orientation.Horizontal, Minimum = 0, AllowAutoHide = true, Visibility = ScrollBarVisibility.Auto, Maximum = 0 };
        _hScrollBar.Scroll += (_, e) => Main.ScrollHorizontally(e.NewValue);

        _moreBelow = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 18, 8),
            IsVisible = false,
            Focusable = false,
        };
        _moreBelow.Classes.Add("moreBelow");
        _moreBelow.Click += (_, _) => ScrollToEnd();

        _splitter = new GridSplitter { ResizeDirection = GridResizeDirection.Rows, IsVisible = false, Focusable = false };
        _splitter.Classes.Add("outputSplitter");

        _statusTop = new RowsPane(this, "vtStatus", new Thickness(0, 0, 0, 1));
        _statusBottom = new RowsPane(this, "vtStatus", new Thickness(0, 1, 0, 0));
        _screen = new RowsPane(this, "vtScreen", default);
        // The full screen starts at the top, where the scrollback's first row would be.
        _screen.View.Padding = Main.Padding;
        _screen.View.VerticalAlignment = VerticalAlignment.Top;

        // Rows: the top status pane, the scrollback, the split's splitter and live pane, the bottom status pane.
        _grid = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,*,Auto,0,Auto"),
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
        };
        Add(_statusTop.Host, 0, 0, 2);
        Add(Main, 1, 0);
        _hScrollBar.VerticalAlignment = VerticalAlignment.Bottom;
        Add(_hScrollBar, 1, 0);
        Add(_scrollBar, 1, 1);
        Add(_moreBelow, 1, 0);
        Add(_splitter, 2, 0, 2);
        Add(Live, LiveRow, 0, 2);
        Add(_statusBottom.Host, 4, 0, 2);
        Add(_screen.Host, 0, 0, 2, rowSpan: 5); // over everything
        Content = _grid;

        // One selection over the split: from the live pane up into the scrollback.
        Main.SelectionPeer = Live;
        Live.SelectionPeer = Main;

        Main.ScrollStateChanged += (_, _) => SyncScrollBar();
        Main.PropertyChanged += (_, e) =>
        {
            if (e.Property == MudTextView.IsScrolledBackProperty || e.Property == MudTextView.NewLinesBelowProperty)
                UpdateScrolledBackState();
        };

        AddHandler(MudTextView.LinkClickedEvent, (_, e) =>
        {
            if (LinkCommand is { } cmd && cmd.CanExecute(e.Link)) cmd.Execute(e.Link);
            e.Handled = true;
        });
        // The live pane doesn't scroll; wheel over it scrolls the main view.
        AddHandler(PointerWheelChangedEvent, (_, e) =>
        {
            if (e.Handled) return;
            ScrollMain((int)Math.Round(e.Delta.Y * 3));
            e.Handled = true;
        });

        ContextMenu = BuildContextMenu();
    }

    public MudTextView Main { get; }
    public MudTextView Live { get; }

    /// <summary>The top status pane (the rows above the MUD's scroll region).</summary>
    public MudTextView StatusTop => _statusTop.View;

    /// <summary>The bottom status pane (the rows below the MUD's scroll region).</summary>
    public MudTextView StatusBottom => _statusBottom.View;

    /// <summary>The full-screen program's screen, over the scrollback.</summary>
    public MudTextView FullScreen => _screen.View;

    public IReadOnlyList<StyledLine>? StatusTopRows { get => GetValue(StatusTopRowsProperty); set => SetValue(StatusTopRowsProperty, value); }
    public IReadOnlyList<StyledLine>? StatusBottomRows { get => GetValue(StatusBottomRowsProperty); set => SetValue(StatusBottomRowsProperty, value); }
    public IReadOnlyList<StyledLine>? ScreenRows { get => GetValue(ScreenRowsProperty); set => SetValue(ScreenRowsProperty, value); }

    private const int LiveRow = 3;

    public OutputBuffer? Buffer { get => GetValue(BufferProperty); set => SetValue(BufferProperty, value); }
    public int WrapColumn { get => GetValue(WrapColumnProperty); set => SetValue(WrapColumnProperty, value); }
    public bool SplitScrollback { get => GetValue(SplitScrollbackProperty); set => SetValue(SplitScrollbackProperty, value); }
    public ICommand? LinkCommand { get => GetValue(LinkCommandProperty); set => SetValue(LinkCommandProperty, value); }
    public bool Frozen { get => GetValue(FrozenProperty); set => SetValue(FrozenProperty, value); }
    public bool WordWrap { get => GetValue(WordWrapProperty); set => SetValue(WordWrapProperty, value); }
    public System.Text.RegularExpressions.Regex? SearchPattern { get => GetValue(SearchPatternProperty); set => SetValue(SearchPatternProperty, value); }
    public OutputMatch? CurrentMatch { get => GetValue(CurrentMatchProperty); set => SetValue(CurrentMatchProperty, value); }
    public ICommand? FindCommand { get => GetValue(FindCommandProperty); set => SetValue(FindCommandProperty, value); }
    public ICommand? SaveCommand { get => GetValue(SaveCommandProperty); set => SetValue(SaveCommandProperty, value); }
    public ICommand? ClearCommand { get => GetValue(ClearCommandProperty); set => SetValue(ClearCommandProperty, value); }
    public IBrush? SelectionBrush { get => GetValue(SelectionBrushProperty); set => SetValue(SelectionBrushProperty, value); }
    public bool ShowTimestamps { get => GetValue(ShowTimestampsProperty); set => SetValue(ShowTimestampsProperty, value); }
    public bool DeltaTimestamps { get => GetValue(DeltaTimestampsProperty); set => SetValue(DeltaTimestampsProperty, value); }
    public string TimestampFormat { get => GetValue(TimestampFormatProperty); set => SetValue(TimestampFormatProperty, value); }
    public IBrush? TimestampForeground { get => GetValue(TimestampForegroundProperty); set => SetValue(TimestampForegroundProperty, value); }
    public bool DetectUrls { get => GetValue(DetectUrlsProperty); set => SetValue(DetectUrlsProperty, value); }
    public double LineSpacing { get => GetValue(LineSpacingProperty); set => SetValue(LineSpacingProperty, value); }
    public int WrapIndent { get => GetValue(WrapIndentProperty); set => SetValue(WrapIndentProperty, value); }
    public bool UnderlineLinks { get => GetValue(UnderlineLinksProperty); set => SetValue(UnderlineLinksProperty, value); }
    public IInlineImageSource? ImageSource { get => GetValue(ImageSourceProperty); set => SetValue(ImageSourceProperty, value); }
    public IOutputMenuProvider? MenuProvider { get => GetValue(MenuProviderProperty); set => SetValue(MenuProviderProperty, value); }

    /// <summary>Raised when the output (main or live pane) is right-clicked.</summary>
    public event EventHandler<OutputClick>? Clicked;

    /// <summary>The selected text (main view first, else the live pane).</summary>
    public string SelectedText => Main.HasSelection ? Main.GetSelectedText() : Live.HasSelection ? Live.GetSelectedText() : "";

    public int TerminalColumns { get => _columns; private set => SetAndRaise(TerminalColumnsProperty, ref _columns, value); }
    public int TerminalRows { get => _rows; private set => SetAndRaise(TerminalRowsProperty, ref _rows, value); }

    public bool HasSelection => Main.HasSelection || Live.HasSelection;

    /// <summary>Raised after a mouse selection gesture, so the host can return focus to the command line.</summary>
    public event EventHandler? SelectionCompleted;

    /// <summary>True while the output shows older text (scrolled back, or held by #FREEZE).</summary>
    public bool IsScrolledBack => Main.IsScrolledBack || Frozen;

    public void ScrollToEnd() => Main.ScrollToEnd();
    public void PageUp() => Main.PageUp();

    /// <summary>Scrolls the output by <paramref name="rowsUp"/> rows (towards older output when positive): cMUD's Ctrl-Up and Ctrl-Down.</summary>
    public void ScrollLines(int rowsUp) => ScrollMain(rowsUp);

    public void PageDown()
    {
        Main.PageDown();
        CloseSplitAtTheEnd();
    }

    /// <summary>Scrolls the scrollback; scrolling down into the live pane's rows ends the split.</summary>
    private void ScrollMain(int rowsUp)
    {
        Main.ScrollRows(rowsUp);
        if (rowsUp < 0) CloseSplitAtTheEnd();
    }

    /// <summary>
    /// The upper pane is the live pane's height further back than the screen it came from, so it meets the live pane's
    /// lines that many rows before the end: there the split closes and the output follows again.
    /// </summary>
    private void CloseSplitAtTheEnd()
    {
        if (!_splitShown || Frozen || Main.RowHeight <= 0) return;
        var splitter = double.IsNaN(_splitter.Height) ? 0 : _splitter.Height;
        var liveRows = (int)Math.Round((_grid.RowDefinitions[LiveRow].ActualHeight + splitter) / Main.RowHeight);
        if (Main.IsWithinRowsOfEnd(liveRows)) Main.ScrollToEnd();
    }
    public void ScrollToHome() => Main.ScrollToHome();

    public async Task<bool> CopySelectionAsync() =>
        Main.HasSelection ? await Main.CopySelectionAsync() : await Live.CopySelectionAsync();

    /// <summary>Copies the selection as text with each line's timestamp (whether or not the column is shown).</summary>
    public async Task<bool> CopySelectionWithTimestampsAsync() =>
        Main.HasSelection ? await Main.CopySelectionAsync(timestamps: true) : await Live.CopySelectionAsync(timestamps: true);

    /// <summary>The lines shown now: the main view's, then the live pane's when the scrollback is split (File › Print › Screen).</summary>
    public IReadOnlyList<StyledLine> GetScreenLines()
    {
        if (_screen.Rows > 0) return ScreenRows ?? [];
        IEnumerable<StyledLine> lines = Main.GetVisibleLines();
        if (Live.IsVisible) lines = lines.Concat(Live.GetVisibleLines());
        return [.. StatusTopRows ?? [], .. lines, .. StatusBottomRows ?? []];
    }

    /// <summary>The selected lines with their colours (the main view's selection, else the live pane's).</summary>
    public IReadOnlyList<StyledLine> GetSelectedLines() => (Main.HasSelection ? Main : Live).GetSelectedLines();

    /// <summary>Copies the selection with its colours: as HTML (and plain text), or as text with ANSI escape codes.</summary>
    public async Task<bool> CopySelectionAsync(OutputCopyFormat format)
    {
        var view = Main.HasSelection ? Main : Live;
        var lines = view.GetSelectedLines();
        if (lines.Count == 0 || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return false;
        await OutputFormatter.CopyAsync(clipboard, lines, format);
        return true;
    }

    /// <summary>
    /// Runs a clipboard copy from an event handler: a failing clipboard (the platform refused it) is logged instead of
    /// escaping an async void handler, which would end the app.
    /// </summary>
    private static async void CopyInBackground(Task<bool> copy)
    {
        try { await copy; }
        catch (Exception ex) { Services.CrashReporter.Report("copy to the clipboard", ex); }
    }

    public void SelectAll() => Main.SelectAll();

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == SplitScrollbackProperty) UpdateScrolledBackState();
        else if (change.Property == FrozenProperty && change.GetNewValue<bool>() != Main.IsFrozen) Main.SetFrozen(change.GetNewValue<bool>());
        else if (change.Property == StatusTopRowsProperty) ShowRows(_statusTop, StatusTopRows);
        else if (change.Property == StatusBottomRowsProperty) ShowRows(_statusBottom, StatusBottomRows);
        else if (change.Property == ScreenRowsProperty) ShowRows(_screen, ScreenRows);
        else if (change.Property == FontSizeProperty || change.Property == FontFamilyProperty || change.Property == LineSpacingProperty)
            UpdatePaneHeights();
    }

    private void ShowRows(RowsPane pane, IReadOnlyList<StyledLine>? rows)
    {
        pane.Show(rows);
        UpdatePaneHeights();
    }

    /// <summary>A status pane is exactly as tall as its rows, in the output's font.</summary>
    private void UpdatePaneHeights()
    {
        var rowHeight = Main.RowHeight;
        if (rowHeight <= 0) return;
        foreach (var pane in new[] { _statusTop, _statusBottom, _screen })
            if (pane.Rows > 0) pane.View.Height = pane.Rows * rowHeight + pane.View.Padding.Top + pane.View.Padding.Bottom;
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        UpdateTerminalSize();
    }

    private void Add(Control control, int row, int column, int columnSpan = 1, int rowSpan = 1)
    {
        Grid.SetRow(control, row);
        Grid.SetColumn(control, column);
        Grid.SetColumnSpan(control, columnSpan);
        Grid.SetRowSpan(control, rowSpan);
        _grid.Children.Add(control);
    }

    /// <summary>
    /// Rows of the VT100 screen in a text view of their own (a status pane, or the full screen): the output's font and
    /// colours, no wrapping, the rows as they are.
    /// </summary>
    private sealed class RowsPane
    {
        private readonly OutputBuffer _buffer = new(100);

        public RowsPane(MudOutputView owner, string className, Thickness border)
        {
            View = new MudTextView
            {
                Buffer = _buffer,
                IsLive = true,
                WordWrap = false,
                DetectUrls = false,
                Padding = new Thickness(owner.Main.Padding.Left, 0, owner.Main.Padding.Right, 0),
            };
            View.Classes.Add(className);
            // The scrollback's colours (#STYLE, the preferences) are the panes' too.
            View.Bind(MudTextView.ForegroundProperty, owner.Main.GetObservable(MudTextView.ForegroundProperty));
            View.Bind(MudTextView.BackgroundProperty, owner.Main.GetObservable(MudTextView.BackgroundProperty));
            View.Bind(MudTextView.LinkForegroundProperty, owner.Main.GetObservable(MudTextView.LinkForegroundProperty));
            View.Bind(MudTextView.LineSpacingProperty, owner.GetObservable(LineSpacingProperty));
            Host = new Border { Child = View, BorderThickness = border, IsVisible = false };
            Host.Classes.Add(className);
            Host.Bind(Border.BorderBrushProperty, Host.GetResourceObservable("MudSplitterBrush"));
            Host.Bind(Border.BackgroundProperty, owner.Main.GetObservable(MudTextView.BackgroundProperty));
        }

        public MudTextView View { get; }

        public Border Host { get; }

        /// <summary>The rows shown (0: the pane is hidden).</summary>
        public int Rows { get; private set; }

        public void Show(IReadOnlyList<StyledLine>? rows)
        {
            _buffer.Clear();
            Rows = rows?.Count ?? 0;
            if (Rows > 0)
            {
                _buffer.Capacity = Math.Max(100, Rows);
                _buffer.AppendRange(rows!);
            }
            Host.IsVisible = Rows > 0;
        }
    }

    private void SyncScrollBar()
    {
        var max = Main.ScrollMaximum;
        var viewport = Math.Max(1, Main.ViewportRows);
        _scrollBar.Maximum = max;
        _scrollBar.ViewportSize = viewport;
        _scrollBar.LargeChange = viewport;
        _scrollBar.Value = Main.ScrollValue;
        _scrollBar.IsEnabled = max > viewport;
        var hMax = Main.HorizontalMaximum;
        _hScrollBar.Maximum = hMax;
        _hScrollBar.ViewportSize = Main.HorizontalViewport;
        _hScrollBar.LargeChange = Main.HorizontalViewport * 0.9;
        _hScrollBar.SmallChange = Math.Max(1, Main.CharWidth * 4);
        _hScrollBar.Value = Main.HorizontalOffset;
        UpdateTerminalSize();
    }

    /// <summary>The scroll bar for long lines while word wrap is off (tests).</summary>
    internal ScrollBar HorizontalScrollBar => _hScrollBar;

    private void UpdateTerminalSize()
    {
        if (_splitShown) return; // the split pane is temporary; don't renegotiate NAWS for it
        var rowHeight = Main.RowHeight;
        if (rowHeight <= 0 || Bounds.Height <= 0) return;
        TerminalColumns = Main.Columns;
        // The whole area, the status panes' rows included: the MUD's screen is its scroll region and its status rows.
        TerminalRows = Math.Max(1, (int)Math.Floor((Bounds.Height - Main.Padding.Top - Main.Padding.Bottom) / rowHeight));
        UpdatePaneHeights();
    }

    private void UpdateScrolledBackState()
    {
        var scrolledBack = Main.IsScrolledBack;
        if (!scrolledBack && Frozen) SetCurrentValue(FrozenProperty, false); // scrolled to the end: unfrozen
        _moreBelow.IsVisible = scrolledBack;
        _moreBelow.Content = Main.IsFrozen
            ? Main.NewLinesBelow > 0 ? $"❄ Frozen — {Main.NewLinesBelow:N0} new line{(Main.NewLinesBelow == 1 ? "" : "s")} below" : "❄ Frozen"
            : Main.NewLinesBelow > 0
            ? $"▼ {Main.NewLinesBelow:N0} new line{(Main.NewLinesBelow == 1 ? "" : "s")} below"
            : "▼ More output below";

        var show = scrolledBack && SplitScrollback;
        if (show == _splitShown) return;
        _splitShown = show;
        var liveRow = _grid.RowDefinitions[LiveRow];
        if (show)
        {
            var height = Math.Min(_liveHeight > 0 ? _liveHeight : Math.Max(Main.RowHeight * 5, Bounds.Height * 0.3), Bounds.Height * 0.7);
            liveRow.Height = new GridLength(height);
            // The screen stays as it was: the live pane now covers the bottom rows (showing the newest output), so the
            // scrollback moves up by as many rows and its rows stay where they were on screen, instead of the first
            // wheel step bringing the bottom of the buffer back into the upper pane.
            var splitter = double.IsNaN(_splitter.Height) ? 0 : _splitter.Height;
            if (Main.RowHeight > 0 && !Frozen) Main.ScrollRows((int)Math.Round((height + splitter) / Main.RowHeight));
        }
        else
        {
            _liveHeight = liveRow.ActualHeight;
            liveRow.Height = new GridLength(0);
        }
        _splitter.IsVisible = show;
        Live.IsVisible = show;
        // (The selection is both panes' own: closing the split leaves it in the scrollback.)
    }

    private ContextMenu BuildContextMenu()
    {
        var copy = new MenuItem { Header = "Copy" };
        copy.Click += (_, _) => CopyInBackground(CopySelectionAsync());
        var copyHtml = new MenuItem { Header = "Copy as HTML" };
        copyHtml.Click += (_, _) => CopyInBackground(CopySelectionAsync(OutputCopyFormat.Html));
        var copyAnsi = new MenuItem { Header = "Copy with ANSI Colours" };
        copyAnsi.Click += (_, _) => CopyInBackground(CopySelectionAsync(OutputCopyFormat.Ansi));
        var copyStamps = new MenuItem { Header = "Copy with Timestamps" };
        copyStamps.Click += (_, _) => CopyInBackground(CopySelectionWithTimestampsAsync());
        var selectAll = new MenuItem { Header = "Select All" };
        selectAll.Click += (_, _) => SelectAll();
        var find = new MenuItem { Header = "Find…" };
        find.Click += (_, _) => Run(FindCommand);
        var save = new MenuItem { Header = "Save Scrollback…" };
        save.Click += (_, _) => Run(SaveCommand);
        var clear = new MenuItem { Header = "Clear" };
        clear.Click += (_, _) => Run(ClearCommand);
        var end = new MenuItem { Header = "Scroll to End" };
        end.Click += (_, _) => ScrollToEnd();
        var toolsSeparator = new Separator();
        var standard = new List<Control> { copy, copyHtml, copyAnsi, copyStamps, selectAll, toolsSeparator, find, save, clear, new Separator(), end };
        var menu = new ContextMenu();
        foreach (var item in standard) menu.Items.Add(item);
        var added = new List<Control>();
        menu.Opening += (_, _) =>
        {
            copy.IsEnabled = copyHtml.IsEnabled = copyAnsi.IsEnabled = copyStamps.IsEnabled = HasSelection;

            // The owner's entries (#MENU items, an MXP link's commands) above the standard ones, or instead of them.
            foreach (var old in added) menu.Items.Remove(old);
            added.Clear();
            var content = MenuProvider?.MenuFor(_lastClick) ?? OutputMenuContent.None;
            foreach (var entry in content.Entries) added.Add(BuildEntry(entry));
            var showStandard = !content.ReplaceStandard || added.Count == 0;
            if (added.Count > 0 && showStandard) added.Add(new Separator { Tag = "owner" });
            for (var i = 0; i < added.Count; i++) menu.Items.Insert(i, added[i]);
            foreach (var item in standard) item.IsVisible = showStandard;
            if (!showStandard) return;
            find.IsVisible = FindCommand is not null;
            save.IsVisible = SaveCommand is not null;
            clear.IsVisible = ClearCommand is not null;
            toolsSeparator.IsVisible = find.IsVisible || save.IsVisible || clear.IsVisible;
        };
        return menu;
    }

    /// <summary>The entries the owner added the last time the menu opened (tests).</summary>
    public IReadOnlyList<Control> OwnerMenuItems =>
        ContextMenu?.Items.OfType<Control>().TakeWhile(c => c.Tag is OutputMenuEntry).ToList() ?? [];

    private static Control BuildEntry(OutputMenuEntry entry)
    {
        if (entry.IsSeparator) return new Separator { Tag = entry };
        var item = new MenuItem { Header = entry.Caption, Tag = entry };
        if (entry.ToolTip is { Length: > 0 } tip) ToolTip.SetTip(item, tip);
        if (entry.Children is { Count: > 0 } children)
            foreach (var child in children) item.Items.Add(BuildEntry(child));
        else if (entry.Run is { } run) item.Click += (_, _) => run();
        return item;
    }

    private static void Run(ICommand? command)
    {
        if (command?.CanExecute(null) == true) command.Execute(null);
    }
}
