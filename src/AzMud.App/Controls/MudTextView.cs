using System.Text;
using AzMud.App.Output;
using AzMud.Core.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.Immutable;
using Avalonia.Media.TextFormatting;
using Avalonia.Utilities;

namespace AzMud.App.Controls;

/// <summary>A position in the output: absolute buffer line index (the prompt is <see cref="OutputBuffer.EndIndex"/>) and character column.</summary>
public readonly record struct OutputPosition(long Line, int Column) : IComparable<OutputPosition>
{
    public int CompareTo(OutputPosition other) => Line != other.Line ? Line.CompareTo(other.Line) : Column.CompareTo(other.Column);
    public static bool operator <(OutputPosition a, OutputPosition b) => a.CompareTo(b) < 0;
    public static bool operator >(OutputPosition a, OutputPosition b) => a.CompareTo(b) > 0;
    public static bool operator <=(OutputPosition a, OutputPosition b) => a.CompareTo(b) <= 0;
    public static bool operator >=(OutputPosition a, OutputPosition b) => a.CompareTo(b) >= 0;
}

/// <summary>A find match: absolute line index, start column and length.</summary>
public readonly record struct OutputMatch(long Line, int Start, int Length);

public sealed class LinkClickedEventArgs(RoutedEvent routedEvent, string link) : RoutedEventArgs(routedEvent)
{
    public string Link { get; } = link;
}

/// <summary>Where the output was last right-clicked (cMUD's %selline, %selword, %selpos).</summary>
/// <param name="Line">The text of the line.</param>
/// <param name="Word">The word under the pointer ("" between words).</param>
/// <param name="Column">The 1-based column.</param>
/// <param name="Link">The link under the pointer (an MXP link's encoded form, a URL), or null.</param>
public sealed record OutputClick(string Line, string Word, int Column, string? Link = null);

/// <summary>
/// Virtualized renderer for an <see cref="OutputBuffer"/>. Lays out only the lines that are visible (bottom-up
/// from an anchor line), caches one <see cref="TextLayout"/> per line for the current width, and supports
/// row-accurate scrolling, mouse selection and clickable links. Not focusable: the command line keeps focus.
/// </summary>
public sealed class MudTextView : Control
{
    public static readonly StyledProperty<OutputBuffer?> BufferProperty =
        AvaloniaProperty.Register<MudTextView, OutputBuffer?>(nameof(Buffer));

    public static readonly StyledProperty<FontFamily> FontFamilyProperty =
        TextElement.FontFamilyProperty.AddOwner<MudTextView>();

    public static readonly StyledProperty<double> FontSizeProperty =
        TextElement.FontSizeProperty.AddOwner<MudTextView>();

    public static readonly StyledProperty<IBrush?> ForegroundProperty =
        AvaloniaProperty.Register<MudTextView, IBrush?>(nameof(Foreground), Brushes.LightGray);

    public static readonly StyledProperty<IBrush?> BackgroundProperty =
        AvaloniaProperty.Register<MudTextView, IBrush?>(nameof(Background), Brushes.Black);

    public static readonly StyledProperty<IBrush?> SelectionBrushProperty =
        AvaloniaProperty.Register<MudTextView, IBrush?>(nameof(SelectionBrush), new ImmutableSolidColorBrush(Color.FromArgb(0x70, 0x3A, 0x7B, 0xD5)));

    public static readonly StyledProperty<IBrush?> LinkForegroundProperty =
        AvaloniaProperty.Register<MudTextView, IBrush?>(nameof(LinkForeground), Brushes.DeepSkyBlue);

    public static readonly StyledProperty<Thickness> PaddingProperty =
        AvaloniaProperty.Register<MudTextView, Thickness>(nameof(Padding), new Thickness(6, 4));

    /// <summary>A live view always shows the newest output and ignores scrolling (used for the split-screen pane).</summary>
    public static readonly StyledProperty<bool> IsLiveProperty =
        AvaloniaProperty.Register<MudTextView, bool>(nameof(IsLive));

    /// <summary>Wrap at this many columns instead of at the control width (0 = control width).</summary>
    public static readonly StyledProperty<int> WrapColumnProperty =
        AvaloniaProperty.Register<MudTextView, int>(nameof(WrapColumn));

    /// <summary>Word wrap (#WRAP). Off: long lines are cut at the right edge.</summary>
    public static readonly StyledProperty<bool> WordWrapProperty =
        AvaloniaProperty.Register<MudTextView, bool>(nameof(WordWrap), true);

    /// <summary>Find in scrollback: every match of this pattern is highlighted (null = none).</summary>
    public static readonly StyledProperty<System.Text.RegularExpressions.Regex?> SearchPatternProperty =
        AvaloniaProperty.Register<MudTextView, System.Text.RegularExpressions.Regex?>(nameof(SearchPattern));

    /// <summary>The current find match (line index, start column, length), drawn with <see cref="CurrentMatchBrush"/>.</summary>
    public static readonly StyledProperty<OutputMatch?> CurrentMatchProperty =
        AvaloniaProperty.Register<MudTextView, OutputMatch?>(nameof(CurrentMatch));

    public static readonly StyledProperty<IBrush?> SearchHighlightBrushProperty =
        AvaloniaProperty.Register<MudTextView, IBrush?>(nameof(SearchHighlightBrush), new ImmutableSolidColorBrush(Color.FromArgb(0x80, 0xF2, 0xC9, 0x4C)));

    public static readonly StyledProperty<IBrush?> CurrentMatchBrushProperty =
        AvaloniaProperty.Register<MudTextView, IBrush?>(nameof(CurrentMatchBrush), new ImmutableSolidColorBrush(Color.FromArgb(0xC0, 0xF5, 0x8A, 0x1F)));

    /// <summary>cMUD's timestamps: a column with each line's time (<c>ShowTime</c>).</summary>
    public static readonly StyledProperty<bool> ShowTimestampsProperty =
        AvaloniaProperty.Register<MudTextView, bool>(nameof(ShowTimestamps));

    /// <summary>Delta timestamps (<c>DeltaTime</c>): the time since the previous line, to a microsecond.</summary>
    public static readonly StyledProperty<bool> DeltaTimestampsProperty =
        AvaloniaProperty.Register<MudTextView, bool>(nameof(DeltaTimestamps));

    /// <summary>The timestamps' format (<c>%time</c> codes).</summary>
    public static readonly StyledProperty<string> TimestampFormatProperty =
        AvaloniaProperty.Register<MudTextView, string>(nameof(TimestampFormat), "hh:nn:ss");

    /// <summary>The timestamps' colour (#STYLE 3); null: the text colour, dimmed.</summary>
    public static readonly StyledProperty<IBrush?> TimestampForegroundProperty =
        AvaloniaProperty.Register<MudTextView, IBrush?>(nameof(TimestampForeground));

    /// <summary>Web addresses in plain text (http://, https://, www.) are links (cMUD's URL style, #STYLE 4).</summary>
    public static readonly StyledProperty<bool> DetectUrlsProperty =
        AvaloniaProperty.Register<MudTextView, bool>(nameof(DetectUrls), true);

    /// <summary>cMUD's Vertical Space adjust (<c>VerticalAdjust</c>): pixels added to (or, below 0, taken from) each row.</summary>
    public static readonly StyledProperty<double> LineSpacingProperty =
        AvaloniaProperty.Register<MudTextView, double>(nameof(LineSpacing));

    /// <summary>cMUD's <c>WrapIndent</c>: the wrapped part of a word-wrapped line starts this many columns in.</summary>
    public static readonly StyledProperty<int> WrapIndentProperty =
        AvaloniaProperty.Register<MudTextView, int>(nameof(WrapIndent));

    /// <summary>Links are underlined (MXP's own underline, cMUD's <c>MXPUnderline</c>, comes with the text).</summary>
    public static readonly StyledProperty<bool> UnderlineLinksProperty =
        AvaloniaProperty.Register<MudTextView, bool>(nameof(UnderlineLinks), true);

    /// <summary>Where the lines' inline images (MXP &lt;IMAGE&gt;) come from; null: their places stay blank.</summary>
    public static readonly StyledProperty<IInlineImageSource?> ImageSourceProperty =
        AvaloniaProperty.Register<MudTextView, IInlineImageSource?>(nameof(ImageSource));

    /// <summary>How often blinking text (ANSI blink, <c>ANSIBlink</c>) turns on or off.</summary>
    public static TimeSpan BlinkInterval { get; set; } = TimeSpan.FromMilliseconds(500);

    public static readonly DirectProperty<MudTextView, bool> IsScrolledBackProperty =
        AvaloniaProperty.RegisterDirect<MudTextView, bool>(nameof(IsScrolledBack), o => o.IsScrolledBack);

    public static readonly DirectProperty<MudTextView, int> NewLinesBelowProperty =
        AvaloniaProperty.RegisterDirect<MudTextView, int>(nameof(NewLinesBelow), o => o.NewLinesBelow);

    public static readonly RoutedEvent<LinkClickedEventArgs> LinkClickedEvent =
        RoutedEvent.Register<MudTextView, LinkClickedEventArgs>(nameof(LinkClicked), RoutingStrategies.Bubble);

    private static readonly Cursor HandCursor = new(StandardCursorType.Hand);
    private static readonly Cursor IBeamCursor = new(StandardCursorType.Ibeam);
    private static readonly Dictionary<uint, IBrush> BrushCache = new();

    /// <summary>
    /// How many laid-out lines are kept before those not drawn in the last frames are dropped (or four screens' worth,
    /// if more). A line's layout takes about 13 KB (40 times the line itself), so a flood that scrolls thousands of
    /// lines past must not leave them all laid out; a few screens are kept for scrolling back and forth.
    /// </summary>
    private const int LayoutCacheSize = 512;

    private readonly Dictionary<StyledLine, LineLayout> _layouts = new(ReferenceEqualityComparer.Instance);
    private readonly List<VisibleLine> _visible = []; // bottom-up, as rendered
    private readonly Typeface[] _typefaces = new Typeface[4];
    private TextDecorationCollection? _underlineStrike;
    private double _charWidth, _rowHeight;
    private double _gutter = -1;
    private string? _hoverLink;
    private double _layoutWidth = -1;
    private int _frame;
    private double _baseline;

    // Word wrap off: how far the text is scrolled to the left, and the widest line drawn last.
    private double _hOffset, _hExtent;

    // Blinking text: hidden in every other phase while a line on screen has some.
    private Avalonia.Threading.DispatcherTimer? _blinkTimer;
    private bool _blinkHidden;
    private IInlineImageSource? _imageSubscribed;

    // Scroll state: when not following, _anchor is the bottom-most visible item and _rowsBelow is how many of
    // its wrapped rows are hidden below the bottom edge.
    private bool _follow = true;
    private long _anchor;
    private int _rowsBelow;
    private double _wheelAccumulator;

    private OutputPosition? _selAnchor, _selActive;
    private bool _selecting;

    /// <summary>
    /// The other pane of a split output, showing the same buffer: the two have one selection, so a drag that starts in the
    /// live pane goes on up into the scrollback and takes everything between, shown or not.
    /// </summary>
    internal MudTextView? SelectionPeer { get; set; }

    /// <summary>Gives the peer this view's selection and draws both.</summary>
    private void SelectionChanged()
    {
        InvalidateVisual();
        if (SelectionPeer is not { } peer) return;
        (peer._selAnchor, peer._selActive) = (_selAnchor, _selActive);
        peer.InvalidateVisual();
    }
    private string? _pendingLink;
    private Point _pressPoint;

    private OutputBuffer? _subscribed;
    private bool _isScrolledBack;
    private int _newLinesBelow;

    static MudTextView()
    {
        AffectsRender<MudTextView>(SelectionBrushProperty, SearchPatternProperty, CurrentMatchProperty, SearchHighlightBrushProperty,
            CurrentMatchBrushProperty);
        FocusableProperty.OverrideDefaultValue<MudTextView>(false);
        ClipToBoundsProperty.OverrideDefaultValue<MudTextView>(true);
    }

    public MudTextView()
    {
        Cursor = IBeamCursor;
    }

    public OutputBuffer? Buffer { get => GetValue(BufferProperty); set => SetValue(BufferProperty, value); }
    public FontFamily FontFamily { get => GetValue(FontFamilyProperty); set => SetValue(FontFamilyProperty, value); }
    public double FontSize { get => GetValue(FontSizeProperty); set => SetValue(FontSizeProperty, value); }
    public IBrush? Foreground { get => GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }
    public IBrush? Background { get => GetValue(BackgroundProperty); set => SetValue(BackgroundProperty, value); }
    public IBrush? SelectionBrush { get => GetValue(SelectionBrushProperty); set => SetValue(SelectionBrushProperty, value); }
    public IBrush? LinkForeground { get => GetValue(LinkForegroundProperty); set => SetValue(LinkForegroundProperty, value); }
    public Thickness Padding { get => GetValue(PaddingProperty); set => SetValue(PaddingProperty, value); }
    public bool IsLive { get => GetValue(IsLiveProperty); set => SetValue(IsLiveProperty, value); }
    public int WrapColumn { get => GetValue(WrapColumnProperty); set => SetValue(WrapColumnProperty, value); }
    public bool WordWrap { get => GetValue(WordWrapProperty); set => SetValue(WordWrapProperty, value); }
    public System.Text.RegularExpressions.Regex? SearchPattern { get => GetValue(SearchPatternProperty); set => SetValue(SearchPatternProperty, value); }
    public bool ShowTimestamps { get => GetValue(ShowTimestampsProperty); set => SetValue(ShowTimestampsProperty, value); }
    public bool DeltaTimestamps { get => GetValue(DeltaTimestampsProperty); set => SetValue(DeltaTimestampsProperty, value); }
    public string TimestampFormat { get => GetValue(TimestampFormatProperty); set => SetValue(TimestampFormatProperty, value); }
    public IBrush? TimestampForeground { get => GetValue(TimestampForegroundProperty); set => SetValue(TimestampForegroundProperty, value); }
    public bool DetectUrls { get => GetValue(DetectUrlsProperty); set => SetValue(DetectUrlsProperty, value); }
    public double LineSpacing { get => GetValue(LineSpacingProperty); set => SetValue(LineSpacingProperty, value); }
    public int WrapIndent { get => GetValue(WrapIndentProperty); set => SetValue(WrapIndentProperty, value); }
    public bool UnderlineLinks { get => GetValue(UnderlineLinksProperty); set => SetValue(UnderlineLinksProperty, value); }
    public OutputMatch? CurrentMatch { get => GetValue(CurrentMatchProperty); set => SetValue(CurrentMatchProperty, value); }
    public IBrush? SearchHighlightBrush { get => GetValue(SearchHighlightBrushProperty); set => SetValue(SearchHighlightBrushProperty, value); }
    public IBrush? CurrentMatchBrush { get => GetValue(CurrentMatchBrushProperty); set => SetValue(CurrentMatchBrushProperty, value); }
    public IInlineImageSource? ImageSource { get => GetValue(ImageSourceProperty); set => SetValue(ImageSourceProperty, value); }

    // ---------------------------------------------------------------- horizontal scrolling (word wrap off)

    /// <summary>With word wrap off: how far the text is scrolled to the left, in pixels (0 with word wrap on).</summary>
    public double HorizontalOffset => WordWrap ? 0 : _hOffset;

    /// <summary>The width of the widest line drawn last (its text only), in pixels.</summary>
    public double HorizontalExtent => _hExtent;

    /// <summary>The width the text is shown in (the control's, less the padding and the timestamp column).</summary>
    public double HorizontalViewport => Math.Max(1, Bounds.Width - Padding.Left - Padding.Right - Gutter);

    /// <summary>The largest <see cref="HorizontalOffset"/>: the widest line's end at the right edge.</summary>
    public double HorizontalMaximum => WordWrap ? 0 : Math.Max(0, _hExtent - HorizontalViewport);

    /// <summary>With word wrap off, scrolls the text sideways to <paramref name="offset"/> pixels (clamped).</summary>
    public void ScrollHorizontally(double offset)
    {
        var clamped = Math.Clamp(offset, 0, HorizontalMaximum);
        if (Math.Abs(clamped - _hOffset) < 0.01) return;
        _hOffset = clamped;
        ScrollChanged();
    }

    // ---------------------------------------------------------------- blinking text

    /// <summary>Blinking text is in its hidden phase (tests).</summary>
    internal bool IsBlinkHidden => _blinkHidden;

    /// <summary>The blink timer runs: a line on screen has blinking text (tests).</summary>
    internal bool IsBlinking => _blinkTimer?.IsEnabled == true;

    /// <summary>Turns blinking text on or off (the timer's tick; tests call it).</summary>
    internal void BlinkTick()
    {
        _blinkHidden = !_blinkHidden;
        InvalidateVisual();
    }

    /// <summary>Starts the blink timer while a line on screen blinks and stops it (text shown) when none does.</summary>
    private void UpdateBlinkTimer(bool blinking)
    {
        if (blinking)
        {
            if (_blinkTimer is null)
            {
                _blinkTimer = new Avalonia.Threading.DispatcherTimer { Interval = BlinkInterval };
                _blinkTimer.Tick += (_, _) => BlinkTick();
            }
            if (!_blinkTimer.IsEnabled) _blinkTimer.Start();
            return;
        }
        _blinkTimer?.Stop();
        _blinkHidden = false;
    }

    /// <summary>
    /// #FREEZE: the view stays where it is while text keeps arriving (as if scrolled back); requests to jump to the end
    /// (after a command is sent) are ignored until it is unfrozen.
    /// </summary>
    public bool IsFrozen { get; private set; }

    /// <summary>The last right-click (%selline, %selword, %selpos), or null.</summary>
    public OutputClick? LastClick { get; private set; }

    /// <summary>Raised when the output is right-clicked (before the context menu opens).</summary>
    public event EventHandler<OutputClick>? Clicked;

    public bool IsScrolledBack { get => _isScrolledBack; private set => SetAndRaise(IsScrolledBackProperty, ref _isScrolledBack, value); }

    /// <summary>Lines that arrived below the viewport while scrolled back.</summary>
    public int NewLinesBelow { get => _newLinesBelow; private set => SetAndRaise(NewLinesBelowProperty, ref _newLinesBelow, value); }

    public event EventHandler<LinkClickedEventArgs>? LinkClicked
    {
        add => AddHandler(LinkClickedEvent, value);
        remove => RemoveHandler(LinkClickedEvent, value);
    }

    /// <summary>Raised when the scroll position, extent or viewport changed (for an external scroll bar).</summary>
    public event EventHandler? ScrollStateChanged;

    /// <summary>Raised when the mouse selection gesture ends.</summary>
    public event EventHandler? SelectionCompleted;

    public double CharWidth { get { EnsureMetrics(); return _charWidth; } }
    public double RowHeight { get { EnsureMetrics(); return _rowHeight; } }

    /// <summary>Whole character columns that fit at the current width (for NAWS).</summary>
    public int Columns => CharWidth <= 0 ? 0 : (int)Math.Floor(WrapWidth / CharWidth);

    /// <summary>Whole text rows that fit at the current height.</summary>
    public int ViewportRows => RowHeight <= 0 ? 0 : Math.Max(1, (int)Math.Floor((Bounds.Height - Padding.Top - Padding.Bottom) / RowHeight));

    // Scroll bar model, in logical-line units (value = bottom-most visible line, relative to FirstIndex).
    public double ScrollMaximum => Buffer is { } b ? Math.Max(0, LastItemIndex(b) - b.FirstIndex) : 0;
    public double ScrollValue => Buffer is { } b ? Math.Clamp((_follow ? LastItemIndex(b) : _anchor) - b.FirstIndex, 0, ScrollMaximum) : 0;

    public bool HasSelection => _selAnchor is { } a && _selActive is { } b && a != b;

    /// <summary>The lines laid out and kept (only the visible ones and a few more; tests).</summary>
    internal int LayoutCount => _layouts.Count;

    /// <summary>The timestamps laid out (one per line drawn; tests).</summary>
    internal int TimestampLayoutCount => _layouts.Values.Count(l => l.Stamp is not null);

    // ---------------------------------------------------------------- scrolling API

    /// <summary>The view's bottom is at most <paramref name="rows"/> wrapped rows above the end of the output.</summary>
    public bool IsWithinRowsOfEnd(int rows)
    {
        if (_follow || Buffer is not { } buffer) return true;
        var below = _rowsBelow;
        var last = LastItemIndex(buffer);
        for (var i = _anchor + 1; i <= last && below <= rows; i++) below += RowsOf(i);
        return below <= rows;
    }

    /// <summary>Scrolls by wrapped rows; positive = towards older output.</summary>
    public void ScrollRows(int rowsUp)
    {
        if (IsLive || Buffer is not { } buffer || rowsUp == 0) return;
        if (rowsUp > 0)
        {
            if (_follow)
            {
                if (LastItemIndex(buffer) < buffer.FirstIndex) return;
                _anchor = LastItemIndex(buffer);
                _rowsBelow = 0;
                _follow = false;
            }
            _rowsBelow += rowsUp;
            while (true)
            {
                var rows = RowsOf(_anchor);
                if (_rowsBelow < rows) break;
                if (_anchor <= buffer.FirstIndex)
                {
                    _rowsBelow = rows - 1;
                    break;
                }
                _rowsBelow -= rows;
                _anchor--;
            }
            ClampTop();
        }
        else ScrollDownCore(-rowsUp);
        ScrollChanged();
    }

    public void PageUp() => ScrollRows(Math.Max(1, ViewportRows - 1));
    public void PageDown() => ScrollRows(-Math.Max(1, ViewportRows - 1));

    public void ScrollToEnd()
    {
        SetFollow();
        ScrollChanged();
    }

    public void ScrollToHome()
    {
        if (Buffer is not { } b || IsLive) return;
        ScrollToLine(b.FirstIndex);
    }

    /// <summary>Makes <paramref name="line"/> the bottom-most visible line (clamped so the view stays full).</summary>
    public void ScrollToLine(long line)
    {
        if (IsLive || Buffer is not { } buffer) return;
        if (line >= LastItemIndex(buffer)) SetFollow();
        else
        {
            _follow = false;
            _anchor = Math.Max(buffer.FirstIndex, line);
            _rowsBelow = 0;
            ClampTop();
        }
        ScrollChanged();
    }

    // ---------------------------------------------------------------- selection API

    public void ClearSelection()
    {
        _selAnchor = _selActive = null;
        SelectionChanged();
    }

    public void SelectAll()
    {
        if (Buffer is not { } b) return;
        var last = LastItemIndex(b);
        _selAnchor = new OutputPosition(b.FirstIndex, 0);
        _selActive = new OutputPosition(last, GetItem(last)?.Length ?? 0);
        SelectionChanged();
    }

    /// <summary>Freezes (#FREEZE) or unfreezes the view; unfreezing jumps to the end.</summary>
    public void SetFrozen(bool frozen)
    {
        if (IsLive) return;
        IsFrozen = frozen;
        if (!frozen)
        {
            ScrollToEnd();
            return;
        }
        if (_follow && Buffer is { } b && LastItemIndex(b) >= b.FirstIndex)
        {
            _anchor = LastItemIndex(b);
            _rowsBelow = 0;
            _follow = false;
            NewLinesBelow = 0;
        }
        ScrollChanged();
    }

    /// <summary>Scrolls so that <paramref name="line"/> is visible, about a third from the bottom when it was not.</summary>
    public void RevealLine(long line)
    {
        if (IsLive || Buffer is not { } buffer || !buffer.Contains(line) && line != buffer.EndIndex) return;
        foreach (var v in _visible)
            if (v.Index == line && v.Top >= 0 && v.Top + v.Layout.Height <= Bounds.Height) return;
        ScrollToLine(Math.Min(LastItemIndex(buffer), line + Math.Max(0, ViewportRows / 3)));
    }

    /// <summary>The selected text with its colours, one <see cref="StyledLine"/> per line (copy as HTML/ANSI).</summary>
    public IReadOnlyList<StyledLine> GetSelectedLines()
    {
        var result = new List<StyledLine>();
        if (!HasSelection || Buffer is null) return result;
        var (start, end) = OrderedSelection();
        for (var l = start.Line; l <= end.Line; l++)
        {
            if (GetItem(l) is not { } line) continue;
            var s = l == start.Line ? Math.Min(start.Column, line.Length) : 0;
            var e = l == end.Line ? Math.Min(end.Column, line.Length) : line.Length;
            result.Add(Slice(line, s, e));
        }
        return result;
    }

    /// <summary>The lines shown now (wholly or in part), oldest first, as last rendered (File › Print › Screen).</summary>
    public IReadOnlyList<StyledLine> GetVisibleLines()
    {
        var result = new List<StyledLine>();
        foreach (var v in _visible.OrderBy(v => v.Index))
            if (v.Top < Bounds.Height && v.Top + v.Layout.Height > 0 && GetItem(v.Index) is { } line) result.Add(line);
        return result;
    }

    /// <summary>Characters [start, end) of a line, with their styles.</summary>
    internal static StyledLine Slice(StyledLine line, int start, int end)
    {
        var slice = new StyledLine { IsLocal = line.IsLocal, Timestamp = line.Timestamp };
        for (var i = 0; i < line.SpanCount; i++)
        {
            var run = line.SpanAt(i);
            var rs = Math.Max(start, run.Start);
            var re = Math.Min(end, run.Start + run.Length);
            if (re > rs) slice.Runs.Add(new AzMud.Core.Text.TextRun(line.Text.Substring(rs, re - rs), run.Style));
        }
        return slice;
    }

    public string GetSelectedText() => GetSelectedText(timestamps: false);

    /// <summary>The selected text; with <paramref name="timestamps"/> each line starts with its timestamp (Copy with Timestamps).</summary>
    public string GetSelectedText(bool timestamps)
    {
        if (!HasSelection || Buffer is null) return "";
        var (start, end) = OrderedSelection();
        var sb = new StringBuilder();
        for (var l = start.Line; l <= end.Line; l++)
        {
            if (GetItem(l) is not { } line) continue;
            if (timestamps) sb.Append(TimestampOf(line, l)).Append(' ');
            var text = line.Text;
            var s = l == start.Line ? Math.Min(start.Column, text.Length) : 0;
            var e = l == end.Line ? Math.Min(end.Column, text.Length) : text.Length;
            if (e > s) sb.Append(text, s, e - s);
            if (l != end.Line) sb.Append('\n');
        }
        return sb.Replace(InlineImage.Placeholder.ToString(), "").ToString(); // an image is not text
    }

    public async Task<bool> CopySelectionAsync() => await CopySelectionAsync(timestamps: false);

    /// <summary>Copies the selection as text, with each line's timestamp when <paramref name="timestamps"/>.</summary>
    public async Task<bool> CopySelectionAsync(bool timestamps)
    {
        var text = GetSelectedText(timestamps);
        if (text.Length == 0 || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return false;
        await clipboard.SetTextAsync(text);
        // Its colours, for pasting into the command line with the MUD's colour codes (cMUD's colour syntax).
        if (!timestamps) OutputClipboard.Remember(text, GetSelectedLines());
        return true;
    }

    // ---------------------------------------------------------------- property / tree plumbing

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == BufferProperty)
        {
            Subscribe(VisualRoot is not null ? Buffer : null);
            ResetView();
        }
        else if (change.Property == FontFamilyProperty || change.Property == FontSizeProperty || change.Property == LineSpacingProperty)
        {
            _charWidth = 0;
            ClearLayouts();
            ScrollChanged();
        }
        else if (change.Property == ImageSourceProperty)
        {
            SubscribeImages(VisualRoot is not null ? ImageSource : null);
            ClearLayouts();
            ScrollChanged();
        }
        else if (change.Property == WordWrapProperty)
        {
            _hOffset = 0;
            ClearLayouts();
            if (!_follow) ClampTop();
            ScrollChanged();
        }
        else if (change.Property == ForegroundProperty || change.Property == BackgroundProperty ||
                 change.Property == LinkForegroundProperty || change.Property == PaddingProperty ||
                 change.Property == WrapColumnProperty ||
                 change.Property == ShowTimestampsProperty || change.Property == DeltaTimestampsProperty ||
                 change.Property == TimestampFormatProperty || change.Property == TimestampForegroundProperty ||
                 change.Property == DetectUrlsProperty || change.Property == WrapIndentProperty || change.Property == UnderlineLinksProperty)
        {
            _gutter = -1;
            ClearLayouts();
            if (!_follow) ClampTop();
            ScrollChanged();
        }
        else if (change.Property == IsLiveProperty && IsLive)
        {
            SetFollow();
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Subscribe(Buffer);
        SubscribeImages(ImageSource);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        Subscribe(null);
        SubscribeImages(null);
        UpdateBlinkTimer(false);
        ClearLayouts();
    }

    private void SubscribeImages(IInlineImageSource? source)
    {
        if (ReferenceEquals(_imageSubscribed, source)) return;
        if (_imageSubscribed is not null) _imageSubscribed.ImagesChanged -= OnImagesChanged;
        _imageSubscribed = source;
        if (source is not null) source.ImagesChanged += OnImagesChanged;
    }

    /// <summary>An image loaded: the lines with images are laid out again at its size.</summary>
    private void OnImagesChanged(object? sender, EventArgs e)
    {
        foreach (var key in _layouts.Where(kv => kv.Value.HasImages).Select(kv => kv.Key).ToList())
        {
            _layouts[key].Layout.Dispose();
            _layouts[key].Stamp?.Dispose();
            _layouts.Remove(key);
        }
        if (!_follow) ClampTop();
        ScrollChanged();
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        if (!_follow) ClampTop();
        ScrollChanged();
    }

    private void Subscribe(OutputBuffer? buffer)
    {
        if (ReferenceEquals(_subscribed, buffer)) return;
        if (_subscribed is not null) _subscribed.Changed -= OnBufferChanged;
        _subscribed = buffer;
        if (buffer is not null) buffer.Changed += OnBufferChanged;
    }

    private void ResetView()
    {
        ClearLayouts();
        _selAnchor = _selActive = null;
        SetFollow();
        ScrollChanged();
    }

    private void OnBufferChanged(object? sender, OutputBufferChangedEventArgs e)
    {
        if (Buffer is not { } buffer) return;
        switch (e.Change)
        {
            case OutputBufferChange.ScrollToEndRequested:
                if (!IsFrozen) ScrollToEnd();
                return;
            case OutputBufferChange.Replaced:
                InvalidateVisual();
                return;
            case OutputBufferChange.Removed:
                if (ShowTimestamps && DeltaTimestamps) ClearLayouts(); // the lines after a removed one have a new predecessor
                if (!_follow && _anchor >= e.Index)
                {
                    _anchor = Math.Max(e.Index - 1, Math.Min(_anchor - e.Count, LastItemIndex(buffer)));
                    if (_anchor < buffer.FirstIndex) SetFollow();
                    _rowsBelow = 0;
                }
                _selAnchor = _selActive = null;
                break;
            case OutputBufferChange.Cleared:
                ResetView();
                return;
            case OutputBufferChange.Appended when !_follow:
                NewLinesBelow += e.Count;
                break;
        }

        if (!_follow)
        {
            if (_anchor < buffer.FirstIndex)
            {
                _anchor = buffer.FirstIndex;
                _rowsBelow = 0;
                ClampTop();
            }
            else if (_anchor > LastItemIndex(buffer)) SetFollow();
        }
        if (_selAnchor is { } a && _selActive is { } b && Math.Min(a.Line, b.Line) < buffer.FirstIndex)
            _selAnchor = _selActive = null;
        ScrollChanged();
    }

    private void SetFollow()
    {
        _follow = true;
        IsFrozen = false;
        _rowsBelow = 0;
        _wheelAccumulator = 0;
        NewLinesBelow = 0;
    }

    private void ScrollChanged()
    {
        IsScrolledBack = !_follow;
        InvalidateVisual();
        ScrollStateChanged?.Invoke(this, EventArgs.Empty);
    }

    // ---------------------------------------------------------------- layout helpers

    private static long LastItemIndex(OutputBuffer b) => b.Prompt is not null ? b.EndIndex : b.EndIndex - 1;

    private StyledLine? GetItem(long index)
    {
        if (Buffer is not { } b) return null;
        if (index == b.EndIndex) return b.Prompt;
        return b.Contains(index) ? b[index] : null;
    }

    private double WrapWidth
    {
        get
        {
            var w = Math.Max(1, Bounds.Width - Padding.Left - Padding.Right - Gutter);
            if (WrapColumn > 0 && _charWidth > 0) w = Math.Min(w, WrapColumn * _charWidth + 0.5);
            return w;
        }
    }

    /// <summary>The width of the timestamp column (0 without timestamps).</summary>
    public double Gutter
    {
        get
        {
            EnsureMetrics();
            if (_gutter >= 0) return _gutter;
            if (!ShowTimestamps) return _gutter = 0;
            var sample = DeltaTimestamps ? DeltaSample : OutputTimestamps.Format(new DateTime(2026, 12, 28, 23, 59, 58, 999), TimestampFormat);
            return _gutter = (sample.Length + 1) * _charWidth;
        }
    }

    private const string DeltaSample = "+9999.999999";

    /// <summary>Where the text starts: the left padding and the timestamp column.</summary>
    private double TextLeft => Padding.Left + Gutter;

    /// <summary>The timestamp shown for the line at <paramref name="index"/>: its time, or the time since the line before.</summary>
    internal string TimestampOf(StyledLine line, long index) =>
        DeltaTimestamps ? OutputTimestamps.Delta(line, GetItem(index - 1)) : OutputTimestamps.Format(line.Timestamp, TimestampFormat);

    private void EnsureMetrics()
    {
        if (_charWidth > 0) return;
        _gutter = -1;
        var family = FontFamily;
        _typefaces[0] = new Typeface(family, FontStyle.Normal, FontWeight.Normal, FontStretch.Normal);
        _typefaces[1] = new Typeface(family, FontStyle.Normal, FontWeight.Bold, FontStretch.Normal);
        _typefaces[2] = new Typeface(family, FontStyle.Italic, FontWeight.Normal, FontStretch.Normal);
        _typefaces[3] = new Typeface(family, FontStyle.Italic, FontWeight.Bold, FontStretch.Normal);
        using var probe = new TextLayout("MMMMMMMMMM", _typefaces[0], FontSize, Foreground, TextAlignment.Left,
            TextWrapping.NoWrap, TextTrimming.None, null, FlowDirection.LeftToRight, double.PositiveInfinity,
            double.PositiveInfinity, double.NaN, 0, 0, null, null);
        _charWidth = Math.Max(1, probe.WidthIncludingTrailingWhitespace / 10);
        _rowHeight = Math.Max(1, probe.Height + LineSpacing);
        _baseline = probe.Baseline;
    }

    private void ClearLayouts()
    {
        foreach (var l in _layouts.Values)
        {
            l.Layout.Dispose();
            l.Stamp?.Dispose();
        }
        _layouts.Clear();
        _layoutWidth = -1;
    }

    private int RowsOf(long index) => GetItem(index) is { } line ? GetLayout(line).Rows : 1;

    /// <summary>Where the character <paramref name="column"/> of <paramref name="line"/> is drawn, from the line's text origin (tests).</summary>
    internal Rect CharacterBounds(StyledLine line, int column) => GetLayout(line).Layout.HitTestTextRange(column, 1).FirstOrDefault();

    /// <summary>The rows <paramref name="line"/> takes (tests).</summary>
    internal int RowsOfLine(StyledLine line) => GetLayout(line).Rows;

    private LineLayout GetLayout(StyledLine line)
    {
        EnsureMetrics();
        var width = WrapWidth;
        if (Math.Abs(width - _layoutWidth) > 0.01)
        {
            ClearLayouts();
            _layoutWidth = width;
        }
        var signature = Signature(line);
        if (!_layouts.TryGetValue(line, out var layout) || layout.Signature != signature)
        {
            // A line already drawn can change after it was laid out (a prompt that gets the command typed after it, a
            // #COLOR or #SUB on a shown line): its layout is made again.
            if (layout is not null)
            {
                layout.Layout.Dispose();
                layout.Stamp?.Dispose();
            }
            layout = BuildLayout(line, width);
            layout.Signature = signature;
            _layouts[line] = layout;
        }
        layout.LastUsed = _frame;
        return layout;
    }

    /// <summary>Tests: the line has a layout and it was made from the line as it is now (not before a later change).</summary>
    internal bool IsLaidOutAsItIs(StyledLine line) => _layouts.TryGetValue(line, out var l) && l.Signature == Signature(line);

    /// <summary>What a line's layout is made from: the line's <see cref="StyledLine.Version"/>, which changes with its text or styles.</summary>
    internal static int Signature(StyledLine line) => line.Version;

    private LineLayout BuildLayout(StyledLine line, double width)
    {
        var text = Sanitize(line.Text);
        var overrides = new List<ValueSpan<TextRunProperties>>(line.Runs.Count);
        List<(int Start, int Length, IBrush Brush)>? backgrounds = null;
        List<(int Start, int Length, IBrush? Brush)>? blinks = null;
        List<LinkSpan>? links = null;
        Dictionary<int, ImageRun>? images = null;
        Dictionary<int, ImageRun>? maps = null;
        var pos = 0;
        foreach (var (_, len, s) in OutputUrls.SegmentSpans(line, DetectUrls))
        {
            if (len == 0) continue;
            if (s.Attributes != TextAttributes.None || !s.Foreground.IsDefault || !s.Background.IsDefault || s.Link is not null || s.Image is not null)
            {
                var (fg, bg) = ResolveBrushes(s);
                var typeface = _typefaces[(s.Has(TextAttributes.Bold) ? 1 : 0) + (s.Has(TextAttributes.Italic) ? 2 : 0)];
                var props = new GenericTextRunProperties(typeface, FontSize, Decorations(s), fg, null,
                    BaselineAlignment.Baseline, null, null);
                overrides.Add(new ValueSpan<TextRunProperties>(pos, len, props));
                if (bg is not null) (backgrounds ??= []).Add((pos, len, bg));
                if (s.Link is not null) (links ??= []).Add(new LinkSpan(pos, len, s.Link));
                if (s.Has(TextAttributes.Blink)) (blinks ??= []).Add((pos, len, bg));
                if (s.Image is { } image)
                    for (var i = 0; i < len; i++)
                    {
                        var imageRun = (images ??= [])[pos + i] = MakeImageRun(image, props, width);
                        if (image.IsMap && s.Link is not null) (maps ??= [])[pos + i] = imageRun;
                    }
            }
            pos += len;
        }

        var layout = WrappedText.Build(this, text, overrides, width, images);

        List<(Rect, IBrush)>? rects = null;
        if (backgrounds is not null)
        {
            rects = [];
            foreach (var (start, length, brush) in backgrounds)
                foreach (var r in layout.HitTestTextRange(start, length))
                    rects.Add((r, brush));
        }
        // A #STYLE with eolfilled at the end of the line: its background goes on to the right edge.
        if (text.Length > 0 && line.StyleAt(text.Length - 1) is { } last && last.Has(TextAttributes.EolFilled) && ResolveBrushes(last).Bg is { } fill &&
            layout.HitTestTextRange(text.Length - 1, 1).LastOrDefault() is { Width: > 0 } end && width > end.Right)
            (rects ??= []).Add((new Rect(end.Right, end.Y, width - end.Right, end.Height), fill));
        List<(Rect, IBrush?)>? blinkRects = null;
        if (blinks is not null)
        {
            blinkRects = [];
            foreach (var (start, length, brush) in blinks)
                foreach (var r in layout.HitTestTextRange(start, length))
                    blinkRects.Add((r, brush));
        }
        return new LineLayout(layout, rects?.ToArray(), links?.ToArray(), blinkRects?.ToArray(), images is not null) { Maps = maps };
    }

    /// <summary>
    /// An image's run: the loaded image (or a blank of the size MXP asked for, one character without one, while it loads),
    /// at MXP's <c>W</c> and <c>H</c> (one of them keeps the aspect ratio), made smaller to fit a wrapped line.
    /// </summary>
    private ImageRun MakeImageRun(InlineImage image, TextRunProperties props, double maxWidth)
    {
        var bitmap = ImageSource?.Get(image);
        double w = image.Width ?? 0, h = image.Height ?? 0;
        if (bitmap is { Size: { Width: > 0, Height: > 0 } natural })
        {
            if (w <= 0 && h <= 0) (w, h) = (natural.Width, natural.Height);
            else if (w <= 0) w = natural.Width * h / natural.Height;
            else if (h <= 0) h = natural.Height * w / natural.Width;
        }
        else
        {
            if (w <= 0) w = h > 0 ? h : _charWidth;
            if (h <= 0) h = _rowHeight;
        }
        var room = maxWidth - 2 * image.HSpace;
        var scale = 1.0;
        if (WordWrap && w > room && room > 1)
        {
            scale = w / room;
            h *= room / w;
            w = room;
        }
        return new ImageRun(bitmap, new Size(Math.Max(1, w), Math.Max(1, h)), image, props, _baseline) { Scale = scale };
    }

    /// <summary>A TextLayout of <paramref name="text"/> (with the run overrides that fall in it, moved to its start).</summary>
    private TextLayout MakeLayout(string text, int offset, List<ValueSpan<TextRunProperties>> overrides, double width, bool wrap,
        Dictionary<int, ImageRun>? images = null)
    {
        List<ValueSpan<TextRunProperties>>? spans = null;
        if (overrides.Count > 0)
        {
            spans = new List<ValueSpan<TextRunProperties>>(overrides.Count);
            foreach (var o in overrides)
            {
                var start = Math.Max(o.Start, offset);
                var end = Math.Min(o.Start + o.Length, offset + text.Length);
                if (end > start) spans.Add(new ValueSpan<TextRunProperties>(start - offset, end - start, o.Value));
            }
        }
        Dictionary<int, ImageRun>? here = null;
        if (images is not null)
            foreach (var (at, run) in images)
                if (at >= offset && at < offset + text.Length) (here ??= [])[at - offset] = run;
        if (here is not null)
        {
            // Images: a text source with the image runs (a row is as tall as its tallest image).
            var defaults = new GenericTextRunProperties(_typefaces[0], FontSize, null, Foreground);
            var paragraph = new GenericTextParagraphProperties(FlowDirection.LeftToRight, TextAlignment.Left, true, false, defaults,
                wrap ? TextWrapping.Wrap : TextWrapping.NoWrap, double.NaN, 0, 0);
            return new TextLayout(new LineSource(text, spans ?? [], defaults, here), paragraph, TextTrimming.None,
                wrap ? width : double.PositiveInfinity, double.PositiveInfinity, 0);
        }
        var lineHeight = LineSpacing != 0 ? _rowHeight : double.NaN;
        return new TextLayout(text, _typefaces[0], FontSize, Foreground, TextAlignment.Left,
            wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
            TextTrimming.None, null, FlowDirection.LeftToRight, wrap ? width : double.PositiveInfinity, double.PositiveInfinity, lineHeight, 0, 0,
            null, spans is { Count: > 0 } ? spans : null);
    }

    /// <summary>A line's text for a layout with images: its styled runs, and an <see cref="ImageRun"/> for each image.</summary>
    private sealed class LineSource(string text, List<ValueSpan<TextRunProperties>> spans, TextRunProperties defaults,
        Dictionary<int, ImageRun> images) : ITextSource
    {
        public Avalonia.Media.TextFormatting.TextRun? GetTextRun(int textSourceIndex)
        {
            if (textSourceIndex >= text.Length) return new TextEndOfParagraph();
            if (images.TryGetValue(textSourceIndex, out var image)) return image;
            var props = defaults;
            var end = text.Length;
            foreach (var s in spans)
            {
                if (textSourceIndex >= s.Start && textSourceIndex < s.Start + s.Length)
                {
                    props = s.Value;
                    end = Math.Min(end, s.Start + s.Length);
                }
                else if (s.Start > textSourceIndex) end = Math.Min(end, s.Start);
            }
            foreach (var at in images.Keys)
                if (at > textSourceIndex) end = Math.Min(end, at);
            return new TextCharacters(text.AsMemory(textSourceIndex, end - textSourceIndex), props);
        }
    }

    /// <summary>An inline image in a line's layout: one character wide in the text, drawn at its size.</summary>
    private sealed class ImageRun(Bitmap? bitmap, Size size, InlineImage image, TextRunProperties properties, double textBaseline)
        : DrawableTextRun
    {
        private readonly Size _outer = new(size.Width + 2 * image.HSpace, size.Height + 2 * image.VSpace);

        public override TextRunProperties? Properties => properties;

        /// <summary>The MXP image.</summary>
        public InlineImage Image => image;

        /// <summary>The size it is drawn at (without HSpace and VSpace).</summary>
        public Size ImageSize => size;

        /// <summary>The size MXP asked for over the size drawn (above 1 when it was made smaller to fit the line).</summary>
        public double Scale { get; init; } = 1;

        public override Size Size => _outer;

        /// <summary>
        /// Where the text's baseline crosses it: at its bottom (MXP's default and <c>bottom</c>), with its top at the text's
        /// top (<c>top</c>), or through its middle (<c>middle</c>).
        /// </summary>
        public override double Baseline => image.Align switch
        {
            "top" => Math.Min(_outer.Height, textBaseline),
            "middle" or "center" => _outer.Height / 2 + textBaseline * 0.35,
            _ => _outer.Height,
        };

        public override void Draw(DrawingContext drawingContext, Point origin)
        {
            if (bitmap is null) return;
            drawingContext.DrawImage(bitmap, new Rect(origin.X + image.HSpace, origin.Y + image.VSpace, size.Width, size.Height));
        }
    }

    private static string Sanitize(string text)
    {
        // Keep a 1:1 index mapping with StyledLine; control characters would otherwise shape oddly.
        foreach (var c in text)
        {
            if (c >= ' ') continue;
            return string.Create(text.Length, text, static (span, src) =>
            {
                for (var i = 0; i < src.Length; i++) span[i] = src[i] < ' ' ? ' ' : src[i];
            });
        }
        return text;
    }

    private (IBrush Fg, IBrush? Bg) ResolveBrushes(TextStyle s)
    {
        IBrush fg = s.Foreground.IsDefault
            ? (s.Link is not null ? LinkForeground : Foreground) ?? Brushes.Gray
            : BrushFor(s.Foreground);
        IBrush? bg = s.Background.IsDefault ? null : BrushFor(s.Background);
        if (s.Has(TextAttributes.Reverse))
        {
            var newFg = bg ?? Background ?? Brushes.Black;
            bg = fg;
            fg = newFg;
        }
        if (s.Has(TextAttributes.Faint) && fg is ISolidColorBrush solid)
            fg = new ImmutableSolidColorBrush(solid.Color, solid.Opacity * 0.55);
        return (fg, bg);
    }

    private static IBrush BrushFor(RgbColor c)
    {
        var key = (uint)(c.R << 16 | c.G << 8 | c.B);
        if (!BrushCache.TryGetValue(key, out var brush))
            BrushCache[key] = brush = new ImmutableSolidColorBrush(Color.FromRgb(c.R, c.G, c.B));
        return brush;
    }

    private TextDecorationCollection? Decorations(TextStyle s)
    {
        var underline = s.Has(TextAttributes.Underline) || s.Link is not null && UnderlineLinks;
        var strike = s.Has(TextAttributes.Strikethrough);
        if (underline && strike)
            return _underlineStrike ??= new TextDecorationCollection(TextDecorations.Underline.Concat(TextDecorations.Strikethrough));
        return underline ? TextDecorations.Underline : strike ? TextDecorations.Strikethrough : null;
    }

    private void ClampTop()
    {
        if (_follow || Buffer is not { } buffer) return;
        var need = ViewportRows;
        var visible = RowsOf(_anchor) - _rowsBelow;
        var i = _anchor - 1;
        while (visible < need && i >= buffer.FirstIndex) visible += RowsOf(i--);
        if (visible < need) ScrollDownCore(need - visible);
    }

    private void ScrollDownCore(int rows)
    {
        if (_follow || Buffer is not { } buffer) return;
        _rowsBelow -= rows;
        while (_rowsBelow < 0)
        {
            if (_anchor >= LastItemIndex(buffer))
            {
                SetFollow();
                return;
            }
            _anchor++;
            _rowsBelow += RowsOf(_anchor);
        }
        if (_anchor >= LastItemIndex(buffer) && _rowsBelow == 0) SetFollow();
    }

    // ---------------------------------------------------------------- rendering

    public override void Render(DrawingContext context)
    {
        var bounds = new Rect(Bounds.Size);
        context.FillRectangle(Background ?? Brushes.Black, bounds);
        _visible.Clear();
        if (Buffer is not { } buffer) return;

        _frame++;
        var padding = Padding;
        var selection = HasSelection ? OrderedSelection() : default((OutputPosition, OutputPosition)?);
        var index = _follow ? LastItemIndex(buffer) : _anchor;
        var skipRows = _follow ? 0 : _rowsBelow;
        var gutter = Gutter;
        var y = bounds.Height - padding.Bottom;
        var hOffset = HorizontalOffset;
        // Word wrap off: the text scrolls sideways under the timestamp column, clipped to the text area.
        var textArea = new Rect(padding.Left + gutter, 0, Math.Max(0, bounds.Width - padding.Left - gutter), bounds.Height);
        var extent = 0.0;
        var blinking = false;

        while (index >= buffer.FirstIndex && y > 0)
        {
            if (GetItem(index) is not { } line)
            {
                index--;
                continue;
            }
            var layout = GetLayout(line);
            var hidden = 0.0;
            if (skipRows > 0)
            {
                var rows = layout.Layout.RowHeights;
                for (var r = 0; r < skipRows && r < rows.Count; r++) hidden += rows[rows.Count - 1 - r];
                skipRows = 0;
            }
            var top = y - layout.Height + hidden;
            var origin = new Point(padding.Left + gutter - hOffset, top);
            extent = Math.Max(extent, layout.Layout.Width);
            blinking |= layout.Blinks is not null;

            if (gutter > 0) DrawTimestamp(context, line, index, layout, new Point(padding.Left, top));
            using (hOffset > 0 ? context.PushClip(textArea) : default(DrawingContext.PushedState?))
                DrawLine(context, index, line, layout, origin, selection);
            _visible.Add(new VisibleLine(index, layout, top));
            y = top;
            index--;
        }

        if (_layouts.Count > Math.Max(LayoutCacheSize, 4 * _visible.Count)) PruneLayouts();
        UpdateBlinkTimer(blinking);
        if (Math.Abs(extent - _hExtent) > 0.5)
        {
            _hExtent = extent;
            if (!WordWrap)
            {
                if (_hOffset > HorizontalMaximum) _hOffset = HorizontalMaximum;
                Avalonia.Threading.Dispatcher.UIThread.Post(() => ScrollStateChanged?.Invoke(this, EventArgs.Empty));
            }
        }
    }

    /// <summary>One line: its backgrounds, find matches and selection, the text, and (hidden phase) its blinking text covered.</summary>
    private void DrawLine(DrawingContext context, long index, StyledLine line, LineLayout layout, Point origin,
        (OutputPosition, OutputPosition)? selection)
    {
        if (layout.Backgrounds is { } bgs)
            foreach (var (rect, brush) in bgs) context.FillRectangle(brush, rect.Translate(origin));

        if (SearchPattern is { } pattern) DrawMatches(context, pattern, index, line, layout, origin);

        IBrush? selBrush = null;
        var (s, e) = (0, 0);
        if (selection is var (selStart, selEnd) && index >= selStart.Line && index <= selEnd.Line && SelectionBrush is { } brushForSelection)
        {
            s = index == selStart.Line ? selStart.Column : 0;
            e = index == selEnd.Line ? selEnd.Column : line.Length;
            if (e > s)
            {
                selBrush = brushForSelection;
                foreach (var r in layout.Layout.HitTestTextRange(s, e - s))
                    context.FillRectangle(selBrush, r.Translate(origin));
            }
        }

        layout.Layout.Draw(context, origin);

        if (_blinkHidden && layout.Blinks is { } blinks)
        {
            // The hidden phase: the blinking text is covered by what is behind it (its background, else the view's).
            foreach (var (rect, brush) in blinks) context.FillRectangle(brush ?? Background ?? Brushes.Black, rect.Translate(origin));
            if (selBrush is not null)
                foreach (var r in layout.Layout.HitTestTextRange(s, e - s))
                    context.FillRectangle(selBrush, r.Translate(origin));
        }
    }

    /// <summary>The line's timestamp in the column left of its first row (laid out once per line and kept with it).</summary>
    private void DrawTimestamp(DrawingContext context, StyledLine line, long index, LineLayout layout, Point origin)
    {
        if (layout.Stamp is null)
        {
            var brush = TimestampForeground ?? (Foreground is ISolidColorBrush solid ? new ImmutableSolidColorBrush(solid.Color, solid.Opacity * 0.55) : Foreground);
            layout.Stamp = new TextLayout(TimestampOf(line, index), _typefaces[0], FontSize, brush, TextAlignment.Left, TextWrapping.NoWrap,
                TextTrimming.None, null, FlowDirection.LeftToRight, double.PositiveInfinity, double.PositiveInfinity, double.NaN, 0, 0, null, null);
        }
        layout.Stamp.Draw(context, origin);
    }

    private void DrawMatches(DrawingContext context, System.Text.RegularExpressions.Regex pattern, long index, StyledLine line,
        LineLayout layout, Point origin)
    {
        var current = CurrentMatch is { } m && m.Line == index ? m : (OutputMatch?)null;
        if (SearchHighlightBrush is { } brush)
        {
            try
            {
                foreach (System.Text.RegularExpressions.Match match in pattern.Matches(line.Text))
                {
                    if (match.Length == 0 || current is { } c && c.Start == match.Index) continue;
                    foreach (var r in layout.Layout.HitTestTextRange(match.Index, match.Length))
                        context.FillRectangle(brush, r.Translate(origin));
                }
            }
            catch (System.Text.RegularExpressions.RegexMatchTimeoutException) { }
        }
        if (current is { } cur && CurrentMatchBrush is { } currentBrush && cur.Length > 0)
            foreach (var r in layout.Layout.HitTestTextRange(cur.Start, Math.Min(cur.Length, Math.Max(0, line.Length - cur.Start))))
                context.FillRectangle(currentBrush, r.Translate(origin));
    }

    private void PruneLayouts()
    {
        var stale = _layouts.Where(kv => _frame - kv.Value.LastUsed > 2).Select(kv => kv.Key).ToList();
        foreach (var key in stale)
        {
            _layouts[key].Layout.Dispose();
            _layouts[key].Stamp?.Dispose();
            _layouts.Remove(key);
        }
    }

    // ---------------------------------------------------------------- input

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (IsLive) return; // bubble to the host, which scrolls the main view
        if (!WordWrap)
        {
            // Word wrap off: a sideways swipe (or Shift and the wheel) scrolls the long lines.
            var dx = e.KeyModifiers.HasFlag(KeyModifiers.Shift) && e.Delta.X == 0 ? e.Delta.Y : e.Delta.X;
            if (dx != 0) ScrollHorizontally(_hOffset - dx * 3 * CharWidth);
            if (dx != 0 && (e.Delta.Y == 0 || e.KeyModifiers.HasFlag(KeyModifiers.Shift)))
            {
                e.Handled = true;
                return;
            }
        }
        _wheelAccumulator += e.Delta.Y * 3;
        var rows = (int)Math.Truncate(_wheelAccumulator);
        _wheelAccumulator -= rows;
        if (rows != 0) ScrollRows(rows);
        e.Handled = true;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var point = e.GetCurrentPoint(this);
        if (point.Properties.IsRightButtonPressed)
        {
            if (HitTest(point.Position, out var clickedLink) is { } at && GetItem(at.Line) is { } clicked)
            {
                var (ws, we) = WordAt(clicked.Text, at.Column);
                LastClick = new OutputClick(clicked.Text, clicked.Text[ws..we], at.Column + 1, clickedLink);
                Clicked?.Invoke(this, LastClick);
            }
            return;
        }
        if (!point.Properties.IsLeftButtonPressed) return;
        if (HitTest(point.Position, out var link, imageMaps: true) is not { } pos) return;

        if (e.ClickCount == 2) SelectWord(pos);
        else if (e.ClickCount >= 3) SelectLine(pos);
        else
        {
            if (!e.KeyModifiers.HasFlag(KeyModifiers.Shift) || _selAnchor is null) _selAnchor = pos;
            _selActive = pos;
            _pendingLink = link;
            _pressPoint = point.Position;
            _selecting = true;
            e.Pointer.Capture(this);
        }
        SelectionChanged();
        e.Handled = true;
        // A double or triple click selects at once: the selection is finished (a drag finishes on release).
        if (!_selecting && HasSelection) SelectionCompleted?.Invoke(this, EventArgs.Empty);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var p = e.GetPosition(this);
        if (!_selecting)
        {
            var hover = LinkAt(p);
            Cursor = hover is not null ? HandCursor : IBeamCursor;
            if (!string.Equals(hover, _hoverLink, StringComparison.Ordinal))
            {
                // MXP hints (and a web address) as the mouse-over text of a link.
                _hoverLink = hover;
                ToolTip.SetTip(this, hover is null ? null : OutputUrls.LinkToolTip(hover));
            }
            return;
        }

        if (_pendingLink is not null && Math.Abs(p.X - _pressPoint.X) + Math.Abs(p.Y - _pressPoint.Y) > 4) _pendingLink = null;
        // Dragged up out of the live pane: the selection's end is where the mouse is in the scrollback above it.
        var over = this;
        if (IsLive && p.Y < 0 && SelectionPeer is { IsVisible: true } above && this.TranslatePoint(p, above) is { } there)
        {
            over = above;
            p = there;
        }
        if (p.Y < 0) over.ScrollRows(1);
        else if (p.Y > over.Bounds.Height && ReferenceEquals(over, this)) ScrollRows(-1); // (over the splitter: no scrolling)
        var clamped = new Point(p.X, Math.Clamp(p.Y, 0, Math.Max(0, over.Bounds.Height - 1)));
        if (over.HitTest(clamped, out _) is { } pos) _selActive = pos;
        SelectionChanged();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (!_selecting) return;
        _selecting = false;
        e.Pointer.Capture(null);
        if (!HasSelection)
        {
            _selAnchor = _selActive = null;
            if (_pendingLink is { } link) RaiseEvent(new LinkClickedEventArgs(LinkClickedEvent, link));
        }
        _pendingLink = null;
        SelectionChanged();
        SelectionCompleted?.Invoke(this, EventArgs.Empty);
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        _selecting = false;
    }

    private void SelectWord(OutputPosition pos)
    {
        if (GetItem(pos.Line) is not { } line) return;
        var text = line.Text;
        var (s, e) = WordAt(text, pos.Column);
        if (e == s && e < text.Length) e++;
        _selAnchor = pos with { Column = s };
        _selActive = pos with { Column = e };
    }

    /// <summary>The word around <paramref name="column"/>: [start, end) (empty between words).</summary>
    internal static (int Start, int End) WordAt(string text, int column)
    {
        static bool IsWord(char c) => char.IsLetterOrDigit(c) || c is '_' or '\'' or '-';
        var s = Math.Clamp(column, 0, text.Length);
        var e = s;
        while (s > 0 && IsWord(text[s - 1])) s--;
        while (e < text.Length && IsWord(text[e])) e++;
        return (s, e);
    }

    private void SelectLine(OutputPosition pos)
    {
        _selAnchor = pos with { Column = 0 };
        _selActive = pos with { Column = GetItem(pos.Line)?.Length ?? 0 };
    }

    private (OutputPosition Start, OutputPosition End) OrderedSelection()
    {
        var a = _selAnchor!.Value;
        var b = _selActive!.Value;
        return a <= b ? (a, b) : (b, a);
    }

    private OutputPosition? HitTest(Point p, out string? link, bool imageMaps = false)
    {
        link = null;
        if (_visible.Count == 0) return null;
        var bottom = _visible[0];
        if (p.Y >= bottom.Top + bottom.Layout.Height)
            return new OutputPosition(bottom.Index, GetItem(bottom.Index)?.Length ?? 0);
        foreach (var v in _visible)
        {
            if (p.Y < v.Top) continue;
            var hit = v.Layout.Layout.HitTestPoint(new Point(p.X - TextLeft + HorizontalOffset, p.Y - v.Top));
            if (hit.IsInside && v.Layout.Links is { } links)
                foreach (var l in links)
                    if (hit.TextPosition >= l.Start && hit.TextPosition < l.Start + l.Length)
                        link = l.Link;
            if (imageMaps && v.Layout.Maps is { } maps && v.Layout.Links is { } mapLinks
                && ImageMapClick(v.Layout, maps, mapLinks, new Point(p.X - TextLeft + HorizontalOffset, p.Y - v.Top)) is { } mapLink)
                link = mapLink;
            var col = hit.Column;
            return new OutputPosition(v.Index, Math.Clamp(col, 0, GetItem(v.Index)?.Length ?? 0));
        }
        var top = _visible[^1];
        return new OutputPosition(top.Index, 0);
    }

    /// <summary>
    /// A click on an image map (MXP <c>&lt;IMAGE ISMAP&gt;</c> in a link): the link with the click's coordinates on the
    /// image appended (<see cref="AzMud.Client.Mxp.MxpLink.WithImageMapClick"/>), in the image's pixels at the size MXP
    /// asked for; null when <paramref name="local"/> is not on one.
    /// </summary>
    private string? ImageMapClick(LineLayout layout, Dictionary<int, ImageRun> maps, LinkSpan[] links, Point local)
    {
        foreach (var (position, run) in maps)
        {
            if (layout.Layout.HitTestTextRange(position, 1).FirstOrDefault() is not { Width: > 0 } cell) continue;
            var image = run.Image;
            var size = run.ImageSize;
            var left = cell.X + image.HSpace;
            // The run stands on the row's baseline, which is the text's unless the image reaches higher.
            var rowBaseline = Math.Max(_baseline, run.Baseline);
            var top = cell.Y + rowBaseline - run.Baseline + image.VSpace;
            if (local.X < left || local.X >= left + size.Width || local.Y < top || local.Y >= top + size.Height) continue;
            foreach (var l in links)
            {
                if (position < l.Start || position >= l.Start + l.Length) continue;
                var x = (int)Math.Floor((local.X - left) * run.Scale);
                var y = (int)Math.Floor((local.Y - top) * run.Scale);
                return AzMud.Client.Mxp.MxpLink.WithImageMapClick(l.Link, Math.Max(0, x), Math.Max(0, y));
            }
        }
        return null;
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (_hoverLink is null) return;
        _hoverLink = null;
        ToolTip.SetTip(this, null);
    }

    private string? LinkAt(Point p)
    {
        if (p.Y < 0 || p.Y > Bounds.Height) return null;
        HitTest(p, out var link);
        return link;
    }

    private readonly record struct LinkSpan(int Start, int Length, string Link);

    private readonly record struct VisibleLine(long Index, LineLayout Layout, double Top);

    private sealed class LineLayout(WrappedText layout, (Rect Rect, IBrush Brush)[]? backgrounds, LinkSpan[]? links,
        (Rect Rect, IBrush? Brush)[]? blinks = null, bool hasImages = false)
    {
        public WrappedText Layout { get; } = layout;
        public (Rect Rect, IBrush Brush)[]? Backgrounds { get; } = backgrounds;
        public LinkSpan[]? Links { get; } = links;

        /// <summary>Where the blinking text is, and what is behind it (null: the view's background).</summary>
        public (Rect Rect, IBrush? Brush)[]? Blinks { get; } = blinks;

        /// <summary>The line has inline images (laid out again when one loads).</summary>
        public bool HasImages { get; } = hasImages;

        /// <summary>The image maps (MXP <c>ISMAP</c> images in links) by text position.</summary>
        public Dictionary<int, ImageRun>? Maps { get; init; }
        public double Height { get; } = layout.Height;
        public int Rows { get; } = Math.Max(1, layout.RowHeights.Count);
        public int LastUsed { get; set; }

        /// <summary>The line's <see cref="MudTextView.Signature"/> when it was laid out.</summary>
        public int Signature { get; set; }

        /// <summary>The timestamp's layout, made when first drawn.</summary>
        public TextLayout? Stamp { get; set; }
    }

    /// <summary>
    /// One output line laid out: a single TextLayout, or, with a wrap indent (cMUD's <c>WrapIndent</c>), its first row
    /// and the rest of the line wrapped <see cref="Indent"/> pixels further in. Text positions are the whole line's.
    /// </summary>
    private sealed class WrappedText : IDisposable
    {
        private readonly TextLayout _first;
        private readonly TextLayout? _rest;
        private readonly int _split;

        private WrappedText(TextLayout first, TextLayout? rest, int split, double indent)
        {
            _first = first;
            _rest = rest;
            _split = split;
            Indent = indent;
            var rows = first.TextLines.Select(l => l.Height).ToList();
            if (rest is not null) rows.AddRange(rest.TextLines.Select(l => l.Height));
            RowHeights = rows;
            Height = first.Height + (rest?.Height ?? 0);
            Width = Math.Max(first.WidthIncludingTrailingWhitespace, rest is null ? 0 : indent + rest.WidthIncludingTrailingWhitespace);
        }

        /// <summary>The width of its widest row.</summary>
        public double Width { get; }

        /// <summary>How far the wrapped rows are indented (0 without a wrap indent).</summary>
        public double Indent { get; }

        public double Height { get; }

        /// <summary>The height of each row, top to bottom.</summary>
        public IReadOnlyList<double> RowHeights { get; }

        public static WrappedText Build(MudTextView view, string text, List<ValueSpan<TextRunProperties>> overrides, double width,
            Dictionary<int, ImageRun>? images = null)
        {
            var full = view.MakeLayout(text, 0, overrides, width, view.WordWrap, images);
            var indentColumns = view.WrapIndent;
            if (!view.WordWrap || indentColumns <= 0 || full.TextLines.Count < 2) return new WrappedText(full, null, text.Length, 0);
            var indent = Math.Min(indentColumns * view._charWidth, Math.Max(0, width - view._charWidth * 10));
            var split = full.TextLines[0].Length;
            if (split <= 0 || split >= text.Length || indent <= 0) return new WrappedText(full, null, text.Length, 0);
            full.Dispose();
            var first = view.MakeLayout(text[..split], 0, overrides, width, wrap: false, images);
            var rest = view.MakeLayout(text[split..], split, overrides, Math.Max(view._charWidth, width - indent), wrap: true, images);
            return new WrappedText(first, rest, split, indent);
        }

        public IEnumerable<Rect> HitTestTextRange(int start, int length)
        {
            var end = start + length;
            if (start < _split)
                foreach (var r in _first.HitTestTextRange(start, Math.Min(end, _split) - start))
                    yield return r;
            if (_rest is null || end <= _split) yield break;
            var s = Math.Max(start, _split) - _split;
            foreach (var r in _rest.HitTestTextRange(s, end - _split - s))
                yield return r.Translate(new Vector(Indent, _first.Height));
        }

        /// <summary>The text position under <paramref name="point"/>: inside the text or not, the character, the caret column.</summary>
        public (bool IsInside, int TextPosition, int Column) HitTestPoint(Point point)
        {
            if (_rest is null || point.Y < _first.Height)
            {
                var hit = _first.HitTestPoint(point);
                return (hit.IsInside, hit.TextPosition, hit.CharacterHit.FirstCharacterIndex + hit.CharacterHit.TrailingLength);
            }
            var inner = _rest.HitTestPoint(new Point(Math.Max(0, point.X - Indent), point.Y - _first.Height));
            return (inner.IsInside && point.X >= Indent, inner.TextPosition + _split,
                inner.CharacterHit.FirstCharacterIndex + inner.CharacterHit.TrailingLength + _split);
        }

        public void Draw(DrawingContext context, Point origin)
        {
            _first.Draw(context, origin);
            _rest?.Draw(context, origin + new Vector(Indent, _first.Height));
        }

        public void Dispose()
        {
            _first.Dispose();
            _rest?.Dispose();
        }
    }

}
