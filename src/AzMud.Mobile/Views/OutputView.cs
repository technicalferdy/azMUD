using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.VisualTree;
using Avalonia.Media;
using Avalonia.Threading;
using AzMud.App.Controls;
using AzMud.Core.Text;

namespace AzMud.Mobile.Views;

/// <summary>
/// A session's output (and each named window's): the scrollback, each line a <see cref="StyledTextBlock"/> (ANSI colours,
/// attributes, tappable MXP links), with the current prompt as the last line.
/// </summary>
/// <remarks>
/// <para><b>Following.</b> New output is followed while the view is at the bottom. Only the user's own scrolling (a drag,
/// a flick, the wheel) stops that: the view's position also moves when old lines are trimmed or wrapped lines are
/// measured, and those must not count. Scrolling back to the bottom follows again.</para>
/// <para><b>Split scrollback</b> (cMUD's split screen). While the user reads back, the bottom part of the view shows the
/// live output, so nothing is missed; it closes when the top part is back at the bottom, or when it is tapped. Its
/// height can be dragged. Only the top part scrolls: the live part stays on the newest output.</para>
/// <para><b>Batching.</b> Lines arriving together (a flood) are added at once, before the next frame is drawn, and the
/// oldest are trimmed in one step: adding them one at a time laid the list out again for each line.</para>
/// <para><b>Selecting and copying.</b> Press and hold on the text: the word held is selected in place, with a handle at
/// each end to drag (across lines; near the top or bottom edge the view scrolls on) and a bar with Copy, Whole lines and
/// ✕. While selecting the view stops following, so new lines do not move the text (they show in the live part).
/// A tap elsewhere ends the selection.</para>
/// </remarks>
internal sealed class OutputView : UserControl
{
    /// <summary>The scrollback kept while following; more is kept (up to <see cref="MaxLinesReading"/>) while reading back.</summary>
    public const int MaxLines = 5000;

    private const int MaxLinesReading = 20000;

    /// <summary>The default monospaced font with its fallbacks (<see cref="MobileFonts"/>).</summary>
    public static readonly FontFamily Mono = MobileFonts.Family(null);

    public const double DefaultTextSize = 14;

    private static readonly IBrush DefaultForeground = AppTheme.OutputText;

    private readonly LineList _lines = [];
    private readonly List<StyledLine> _pending = [];
    private readonly ICommand _linkCommand;
    private readonly ScrollViewer _scroll, _live;
    private readonly ItemsControl _items, _liveItems;
    private readonly Grid _grid;
    private readonly GridSplitter _splitter;
    private readonly Control _splitterGrip;
    private readonly Border _liveFrame;
    private double _textSize = DefaultTextSize;
    private FontFamily _font = Mono;
    private bool _wordWrap = true;
    private int _wrapColumn;
    private StyledLine? _prompt;
    private bool _follow = true, _flushQueued, _scrollQueued, _userScrolling;
    private double _liveShare = 0.35;

    public OutputView(ICommand linkCommand)
    {
        _linkCommand = linkCommand;
        _items = NewItems(new Thickness(8, 4));
        _scroll = new ScrollViewer { Content = _items, Background = AppTheme.OutputBackground };
        _liveItems = NewItems(new Thickness(8, 2, 8, 4));
        // The live part only ever shows the newest output: it takes no scrolling of its own (no drag, flick or wheel; only
        // the part above the split scrolls). Its frame still takes a tap, which goes back to the end.
        _live = new ScrollViewer
        {
            Content = _liveItems, Background = AppTheme.OutputBackground, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
            IsHitTestVisible = false,
        };
        _liveFrame = new Border
        {
            Child = _live,
            Background = AppTheme.OutputBackground,
            BorderBrush = AppTheme.Accent,
            BorderThickness = new Thickness(0, 2, 0, 0),
            IsVisible = false,
        };
        // Kept at the newest line when its height changes too (the split dragged, the phone turned, the keyboard).
        _liveFrame.SizeChanged += (_, _) => QueueLiveScroll();
        _grid = new Grid { RowDefinitions = new RowDefinitions("*,Auto,0") };
        Grid.SetRow(_scroll, 0);
        Grid.SetRow(_liveFrame, 2);
        _grid.Children.Add(_scroll);
        // The split's divider: a bar with a grip, easy to find and to drag (TouchSplitter).
        _splitter = TouchSplitter.AddRows(_grid, 1, out _splitterGrip);
        _splitter.IsVisible = _splitterGrip.IsVisible = false;
        _grid.Children.Add(_liveFrame);
        // The selection layer covers the scrollback's part of the view (not the live part).
        (_startHandle, _endHandle, _selBar) = BuildSelectionLayer();
        Grid.SetRow(_selLayer, 0);
        _grid.Children.Add(_selLayer);
        Content = _grid;
        AttachHold();

        // The user's own scrolling: touch and mouse drags (and their flick) and the wheel. Only these stop following.
        _scroll.AddHandler(PointerPressedEvent, (_, _) => _userScrolling = true, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
        _scroll.AddHandler(PointerReleasedEvent, (_, _) => DispatcherTimer.RunOnce(() => _userScrolling = false, TimeSpan.FromSeconds(1.5)),
            Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
        _scroll.AddHandler(PointerWheelChangedEvent, (_, _) =>
        {
            _userScrolling = true;
            DispatcherTimer.RunOnce(() => _userScrolling = false, TimeSpan.FromSeconds(0.5));
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
        // Following is decided here, from the user's own scrolling only. Nothing here scrolls: the list re-estimates its
        // length whenever it measures lines it had not drawn, and scrolling in answer to that started a loop that kept
        // the app busy until iOS killed it. Scrolling to the end is done when lines arrive (Updated), a few times at most.
        _scroll.ScrollChanged += (_, e) =>
        {
            if (IsAtBottom(_scroll))
            {
                if (!_follow && e.OffsetDelta.Y > 0) SetFollow(true);
            }
            else if (_userScrolling && e.OffsetDelta.Y < 0 && _follow) SetFollow(false);
        };
        // Tapping the live part goes back to the end.
        _liveFrame.AddHandler(PointerReleasedEvent, (_, _) => ScrollToEnd(), Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
        _splitter.DragCompleted += (_, _) =>
        {
            var total = _grid.Bounds.Height;
            if (total > 0) _liveShare = Math.Clamp(_liveFrame.Bounds.Height / total, 0.15, 0.7);
        };
    }

    private ItemsControl NewItems(Thickness padding) => new()
    {
        ItemsSource = _lines,
        ItemsPanel = new FuncTemplate<Panel?>(() => new VirtualizingStackPanel()),
        ItemTemplate = new FuncDataTemplate<StyledLine>((line, _) => new StyledTextBlock
        {
            Line = line,
            LinkCommand = _linkCommand,
            FontFamily = _font,
            FontSize = _textSize,
            Foreground = DefaultForeground,
            TextWrapping = _wordWrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
            // A wrap column: lines wrap at that many characters (about 0.6 em each in a monospaced font).
            MaxWidth = _wordWrap && _wrapColumn > 0 ? _wrapColumn * _textSize * 0.6 + 2 : double.PositiveInfinity,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left,
            // An empty line still takes a line's height.
            MinHeight = _textSize * 1.2,
        }),
        Padding = padding,
    };

    // ------------------------------------------------------------------ settings

    /// <summary>The output's text size (Prefs, Larger/Smaller Text).</summary>
    public double TextSize
    {
        get => _textSize;
        set
        {
            value = Math.Clamp(value, 8, 32);
            if (value == _textSize) return;
            _textSize = value;
            Relayout();
        }
    }

    /// <summary>The output's font (Prefs).</summary>
    public FontFamily Font
    {
        get => _font;
        set
        {
            if (value.Equals(_font)) return;
            _font = value;
            Relayout();
        }
    }

    /// <summary>
    /// Word wrap (Prefs, #WRAP): on, lines wrap at the window's width, or at <paramref name="column"/> characters when it
    /// is above 0; off, long lines run on and the output scrolls sideways.
    /// </summary>
    public void SetWordWrap(bool enabled, int column)
    {
        if (enabled == _wordWrap && column == _wrapColumn) return;
        _wordWrap = enabled;
        _wrapColumn = Math.Max(0, column);
        _scroll.HorizontalScrollBarVisibility = _live.HorizontalScrollBarVisibility =
            enabled ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
        Relayout();
    }

    // The lines are laid out again with the new settings.
    private void Relayout()
    {
        _items.ItemsSource = null;
        _items.ItemsSource = _lines;
        _liveItems.ItemsSource = null;
        _liveItems.ItemsSource = _lines;
        ScrollToEnd();
    }

    // ------------------------------------------------------------------ lines

    /// <summary>A completed line: shown before the next frame, with any others that arrive meanwhile.</summary>
    public void AddLine(StyledLine line)
    {
        _pending.Add(line);
        if (_flushQueued) return;
        _flushQueued = true;
        Dispatcher.UIThread.Post(Flush, DispatcherPriority.Render);
    }

    /// <summary>Shows <paramref name="prompt"/> as the current partial line, or removes it (null).</summary>
    public void SetPrompt(StyledLine? prompt)
    {
        Flush();
        RemovePrompt();
        if (prompt is null) return;
        _prompt = prompt;
        _lines.Add(prompt);
        Updated();
    }

    public void Clear()
    {
        _pending.Clear();
        _lines.Clear();
        _prompt = null;
    }

    private void Flush()
    {
        _flushQueued = false;
        if (_pending.Count == 0) return;
        RemovePrompt();
        _lines.AddRange(_pending);
        _pending.Clear();
        // Trimmed in one step, and only while following: someone reading back keeps their place (up to a limit).
        var limit = _follow ? MaxLines : MaxLinesReading;
        if (_lines.Count > limit + 250) _lines.RemoveFirst(_lines.Count - limit);
        Updated();
    }

    private void RemovePrompt()
    {
        if (_prompt is null) return;
        if (_lines.Count > 0 && ReferenceEquals(_lines[^1], _prompt)) _lines.RemoveAt(_lines.Count - 1);
        else _lines.Remove(_prompt);
        _prompt = null;
    }

    private void Updated()
    {
        QueueScroll();
        QueueLiveScroll();
    }

    // ------------------------------------------------------------------ following and the split

    /// <summary>Shows the newest output and follows it again (sending a command does this).</summary>
    public void ScrollToEnd()
    {
        SetFollow(true);
        QueueScroll();
    }

    private void SetFollow(bool follow)
    {
        _follow = follow;
        // The split: the live output below while reading back.
        _liveFrame.IsVisible = _splitter.IsVisible = _splitterGrip.IsVisible = !follow;
        _grid.RowDefinitions[0].Height = new GridLength(follow ? 1 : 1 - _liveShare, GridUnitType.Star);
        _grid.RowDefinitions[2].Height = follow ? new GridLength(0) : new GridLength(_liveShare, GridUnitType.Star);
        if (!follow) QueueLiveScroll();
    }

    private static bool IsAtBottom(ScrollViewer scroll) => scroll.Offset.Y >= scroll.Extent.Height - scroll.Viewport.Height - 6;

    // One scroll per batch, after layout has measured the new lines; again if measuring changed the length (the
    // virtualizing panel estimates lines it has not measured), so the view really ends at the last line.
    private void QueueScroll(int attempt = 0)
    {
        if (!_follow || (_scrollQueued && attempt == 0)) return;
        _scrollQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _scrollQueued = false;
            if (!_follow) return;
            _scroll.ScrollToEnd();
            if (attempt < 3)
                Dispatcher.UIThread.Post(() =>
                {
                    if (_follow && !IsAtBottom(_scroll)) QueueScroll(attempt + 1);
                }, DispatcherPriority.Background);
        }, DispatcherPriority.Background);
    }

    // The live part of the split, likewise: a few tries at most after lines arrive.
    private bool _liveQueued;

    private void QueueLiveScroll(int attempt = 0)
    {
        if (!_liveFrame.IsVisible || (_liveQueued && attempt == 0)) return;
        _liveQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _liveQueued = false;
            if (!_liveFrame.IsVisible) return;
            _live.ScrollToEnd();
            if (attempt < 2)
                Dispatcher.UIThread.Post(() =>
                {
                    if (_liveFrame.IsVisible && !IsAtBottom(_live)) QueueLiveScroll(attempt + 1);
                }, DispatcherPriority.Background);
        }, DispatcherPriority.Background);
    }

    // ------------------------------------------------------------------ selecting and copying (press and hold)

    private readonly Canvas _selLayer = new() { ClipToBounds = true };
    private readonly SelectionHighlight _highlight = new() { IsHitTestVisible = false };
    private readonly Border _startHandle, _endHandle, _selBar;
    private readonly TextBlock _selStatus = new() { VerticalAlignment = VerticalAlignment.Center, FontSize = 13, Margin = new Thickness(4, 0, 8, 0) };
    private (StyledLine Line, int Char) _anchor, _focus;
    private bool _selecting;

    /// <summary>A place in the scrollback: a line and a character in it.</summary>
    private int Order((StyledLine Line, int Char) a, (StyledLine Line, int Char) b)
    {
        var byLine = _lines.IndexOf(a.Line).CompareTo(_lines.IndexOf(b.Line));
        return byLine != 0 ? byLine : a.Char.CompareTo(b.Char);
    }

    private ((StyledLine Line, int Char) From, (StyledLine Line, int Char) To) Range() =>
        Order(_anchor, _focus) <= 0 ? (_anchor, _focus) : (_focus, _anchor);

    /// <summary>The layer over the scrollback: the highlight, the two handles and the Copy bar (built once).</summary>
    private (Border Start, Border End, Border Bar) BuildSelectionLayer()
    {
        Border Handle(bool start)
        {
            // A drop shape: a dot with a short stem to the text (above the start, below the end).
            var dot = new Border { Width = 22, Height = 22, CornerRadius = new CornerRadius(11), Background = AppTheme.AccentText };
            var stem = new Border { Width = 2, Height = 10, Background = AppTheme.AccentText, HorizontalAlignment = HorizontalAlignment.Center };
            var shape = new StackPanel { Children = { start ? dot : stem, start ? stem : dot } };
            // A bigger touch area than the dot.
            var handle = new Border { Child = shape, Padding = new Thickness(11, start ? 6 : 0, 11, start ? 0 : 6), Background = Brushes.Transparent, IsVisible = false };
            Avalonia.Automation.AutomationProperties.SetName(handle, start ? "Start of selection" : "End of selection");
            var dragging = false;
            handle.PointerPressed += (_, e) =>
            {
                dragging = true;
                e.Pointer.Capture(handle);
                e.Handled = true;
            };
            handle.PointerMoved += (_, e) =>
            {
                if (!dragging) return;
                var at = e.GetPosition(_scroll);
                // Near the top or bottom edge: scroll on, to select past what is on screen.
                if (at.Y < 28) _scroll.Offset = _scroll.Offset.WithY(Math.Max(0, _scroll.Offset.Y - 14));
                else if (at.Y > _scroll.Bounds.Height - 28) _scroll.Offset = _scroll.Offset.WithY(_scroll.Offset.Y + 14);
                // The finger is on the dot; the text is the stem's length further in.
                if (PlaceAt(new Point(at.X, at.Y + (start ? 16 : -16))) is { } place)
                {
                    var (from, to) = Range();
                    var other = start ? to : from;
                    _anchor = other;
                    _focus = place;
                    UpdateSelection();
                }
                e.Handled = true;
            };
            handle.PointerReleased += (_, e) =>
            {
                dragging = false;
                e.Pointer.Capture(null);
                e.Handled = true;
            };
            handle.PointerCaptureLost += (_, _) => dragging = false;
            return handle;
        }
        Button BarButton(string label, bool main, Action act)
        {
            var button = new Button
            {
                Content = label, Height = 36, Padding = new Thickness(14, 0), CornerRadius = new CornerRadius(18), Focusable = false,
                FontWeight = main ? FontWeight.Bold : FontWeight.Normal, VerticalContentAlignment = VerticalAlignment.Center,
                Background = main ? AppTheme.Accent : Brushes.Transparent, Foreground = main ? AppTheme.OnAccent : AppTheme.Text,
                BorderThickness = new Thickness(0), Margin = new Thickness(2, 0),
            };
            button.Click += (_, _) => act();
            return button;
        }
        var bar = new Border
        {
            IsVisible = false, CornerRadius = new CornerRadius(22), Padding = new Thickness(4), Background = AppTheme.Bar,
            BorderBrush = AppTheme.Border, BorderThickness = new Thickness(1), BoxShadow = BoxShadows.Parse("0 8 24 0 #A0000000"),
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Children =
                {
                    _selStatus,
                    BarButton("Whole lines", false, WholeLines),
                    BarButton("✕", false, ClearSelection),
                    BarButton("Copy", true, CopySelection),
                },
            },
        };
        return (Handle(true), Handle(false), bar);
    }

    /// <summary>Press and hold on the text (not a scroll: moving cancels it) selects the word held, with handles.</summary>
    private void AttachHold()
    {
        _selLayer.Children.Add(_highlight);
        _selLayer.SizeChanged += (_, e) =>
        {
            _highlight.Width = e.NewSize.Width;
            _highlight.Height = e.NewSize.Height;
        };
        _selLayer.Children.Add(_startHandle);
        _selLayer.Children.Add(_endHandle);
        _selLayer.Children.Add(_selBar);
        DispatcherTimer? timer = null;
        var start = new Point();
        var tapped = false;
        void Cancel()
        {
            timer?.Stop();
            timer = null;
        }
        _scroll.AddHandler(PointerPressedEvent, (_, e) =>
        {
            Cancel();
            tapped = true;
            if (!e.GetCurrentPoint(_scroll).Properties.IsLeftButtonPressed) return;
            start = e.GetPosition(_scroll);
            timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            timer.Tick += (_, _) =>
            {
                Cancel();
                tapped = false;
                StartSelection(start);
            };
            timer.Start();
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
        _scroll.AddHandler(PointerMovedEvent, (_, e) =>
        {
            var moved = e.GetPosition(_scroll) - start;
            if (Math.Abs(moved.X) <= 10 && Math.Abs(moved.Y) <= 10) return;
            Cancel();
            tapped = false;
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
        _scroll.AddHandler(PointerReleasedEvent, (_, _) =>
        {
            Cancel();
            // A tap (not a hold, not a scroll) elsewhere ends the selection.
            if (tapped && _selecting) ClearSelection();
            tapped = false;
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
        // Keep the highlight and handles on the text as it scrolls and as lines are laid out.
        _scroll.ScrollChanged += (_, _) => { if (_selecting) UpdateSelection(); };
        _items.LayoutUpdated += (_, _) => { if (_selecting) UpdateSelection(); };
    }

    /// <summary>Holding: the word under the finger is selected, the output stops following, the handles and bar show.</summary>
    private void StartSelection(Point at)
    {
        if (PlaceAt(at) is not { } place) return;
        var text = place.Line.Text;
        var (from, to) = (place.Char, place.Char);
        static bool Word(char c) => char.IsLetterOrDigit(c) || c is '\'' or '-' or '_';
        if (text.Length == 0 || from >= text.Length || !Word(text[Math.Min(from, text.Length - 1)]))
            (from, to) = (0, text.Length); // not on a word: the whole line
        else
        {
            while (from > 0 && Word(text[from - 1])) from--;
            while (to < text.Length && Word(text[to])) to++;
        }
        _anchor = (place.Line, from);
        _focus = (place.Line, to);
        _selecting = true;
        // Stop following, so new lines do not move the text being selected (they show in the live part below).
        if (_follow) SetFollow(false);
        _selStatus.Text = "";
        UpdateSelection();
    }

    private void ClearSelection()
    {
        _selecting = false;
        _highlight.Rects = [];
        _startHandle.IsVisible = _endHandle.IsVisible = _selBar.IsVisible = false;
    }

    /// <summary>The line drawn at a point in the scrollback's view, and the character there (only lines on screen).</summary>
    private (StyledLine Line, int Char)? PlaceAt(Point at)
    {
        StyledTextBlock? best = null;
        var bestDistance = double.MaxValue;
        foreach (var block in _items.GetVisualDescendants().OfType<StyledTextBlock>())
        {
            if (block.Line is null || !block.IsEffectivelyVisible || block.TranslatePoint(new Point(0, 0), _scroll) is not { } top) continue;
            var bottom = top.Y + block.Bounds.Height;
            var distance = at.Y < top.Y ? top.Y - at.Y : at.Y > bottom ? at.Y - bottom : 0;
            if (distance < bestDistance)
            {
                best = block;
                bestDistance = distance;
            }
        }
        if (best?.Line is not { } line || _scroll.TranslatePoint(at, best) is not { } local) return null;
        var hit = best.TextLayout.HitTestPoint(local);
        return (line, Math.Clamp(hit.TextPosition, 0, line.Text.Length));
    }

    /// <summary>Draws the highlight over the selected text on screen and puts the handles at its two ends.</summary>
    private void UpdateSelection()
    {
        if (!_selecting) return;
        var (from, to) = Range();
        int fromIndex = _lines.IndexOf(from.Line), toIndex = _lines.IndexOf(to.Line);
        if (fromIndex < 0 || toIndex < 0)
        {
            ClearSelection(); // trimmed away
            return;
        }
        var rects = new List<Rect>();
        Rect? first = null, last = null;
        foreach (var block in _items.GetVisualDescendants().OfType<StyledTextBlock>())
        {
            if (block.Line is not { } line || block.TranslatePoint(new Point(0, 0), _selLayer) is not { } origin) continue;
            var index = _lines.IndexOf(line);
            if (index < fromIndex || index > toIndex) continue;
            var startChar = index == fromIndex ? from.Char : 0;
            var endChar = index == toIndex ? to.Char : line.Text.Length;
            List<Rect> parts;
            if (endChar > startChar) parts = block.TextLayout.HitTestTextRange(startChar, endChar - startChar).Select(r => r.Translate(origin)).ToList();
            else if (fromIndex != toIndex) parts = [new Rect(origin.X, origin.Y, 6, block.Bounds.Height)]; // an empty line inside the selection
            else parts = [];
            rects.AddRange(parts);
            if (index == fromIndex) first = parts.Count > 0 ? parts[0] : block.TextLayout.HitTestTextPosition(startChar).Translate(origin);
            if (index == toIndex) last = parts.Count > 0 ? parts[^1] : block.TextLayout.HitTestTextPosition(endChar).Translate(origin);
        }
        if (!SameRects(_highlight.Rects, rects)) _highlight.Rects = rects;
        Place(_startHandle, first, start: true);
        Place(_endHandle, last, start: false);

        // The bar at the top of the view (or the bottom, when the selection starts near the top).
        _selBar.IsVisible = true;
        _selBar.Measure(Size.Infinity);
        var barTop = first is { } f && f.Y < 70 ? Math.Max(8, _selLayer.Bounds.Height - _selBar.DesiredSize.Height - 12) : 10;
        SetPosition(_selBar, Math.Max(8, (_selLayer.Bounds.Width - _selBar.DesiredSize.Width) / 2), barTop);
    }

    private static void Place(Border handle, Rect? at, bool start)
    {
        handle.IsVisible = at is not null;
        if (at is not { } r) return;
        // The stem touches the text: above the start's first character, below the end's last.
        SetPosition(handle, (start ? r.Left : r.Right) - 22, start ? r.Top - 38 : r.Bottom);
    }

    /// <summary>
    /// Moves a control on the selection layer only when it really moves: this runs after every layout pass, and moving
    /// it to the same place again would ask for another pass, and so on.
    /// </summary>
    private static void SetPosition(Control control, double left, double top)
    {
        if (Math.Abs(Canvas.GetLeft(control) - left) > 0.5 || double.IsNaN(Canvas.GetLeft(control))) Canvas.SetLeft(control, left);
        if (Math.Abs(Canvas.GetTop(control) - top) > 0.5 || double.IsNaN(Canvas.GetTop(control))) Canvas.SetTop(control, top);
    }

    private void WholeLines()
    {
        var (from, to) = Range();
        _anchor = (from.Line, 0);
        _focus = (to.Line, to.Line.Text.Length);
        UpdateSelection();
    }

    /// <summary>Copies the selected text (lines joined with line breaks), then ends the selection.</summary>
    private async void CopySelection()
    {
        var (from, to) = Range();
        int fromIndex = _lines.IndexOf(from.Line), toIndex = _lines.IndexOf(to.Line);
        if (fromIndex < 0 || toIndex < 0) return;
        var text = new System.Text.StringBuilder();
        for (var i = fromIndex; i <= toIndex; i++)
        {
            var line = _lines[i].Text;
            var a = i == fromIndex ? Math.Min(from.Char, line.Length) : 0;
            var b = i == toIndex ? Math.Min(to.Char, line.Length) : line.Length;
            text.Append(line, a, Math.Max(0, b - a));
            if (i < toIndex) text.Append('\n');
        }
        if (text.Length == 0 || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;
        await clipboard.SetTextAsync(text.ToString());
        var count = toIndex - fromIndex + 1;
        ClearSelection();
        CopiedNote(count == 1 ? "Copied" : $"Copied {count} lines");
    }

    /// <summary>A short note over the output that fades by itself.</summary>
    private void CopiedNote(string text)
    {
        var note = new Border
        {
            CornerRadius = new CornerRadius(16), Padding = new Thickness(14, 6), Background = AppTheme.Bar, BorderBrush = AppTheme.Border,
            BorderThickness = new Thickness(1), Child = new TextBlock { Text = text, FontSize = 14 }, IsHitTestVisible = false,
        };
        note.Measure(Size.Infinity);
        Canvas.SetLeft(note, Math.Max(8, (_selLayer.Bounds.Width - note.DesiredSize.Width) / 2));
        Canvas.SetTop(note, 12);
        _selLayer.Children.Add(note);
        DispatcherTimer.RunOnce(() => _selLayer.Children.Remove(note), TimeSpan.FromSeconds(1.5));
    }

    private static bool SameRects(IReadOnlyList<Rect> a, List<Rect> b) =>
        a.Count == b.Count && a.Zip(b).All(p => Math.Abs(p.First.X - p.Second.X) < 0.5 && Math.Abs(p.First.Y - p.Second.Y) < 0.5
                                                && Math.Abs(p.First.Width - p.Second.Width) < 0.5 && Math.Abs(p.First.Height - p.Second.Height) < 0.5);

    /// <summary>The selection's highlight: translucent gold boxes over the selected text.</summary>
    private sealed class SelectionHighlight : Control
    {
        private static readonly IBrush Fill = AppTheme.Selection;
        private IReadOnlyList<Rect> _rects = [];

        public IReadOnlyList<Rect> Rects
        {
            get => _rects;
            set
            {
                _rects = value;
                InvalidateVisual();
            }
        }

        public override void Render(DrawingContext context)
        {
            foreach (var rect in _rects) context.FillRectangle(Fill, rect);
        }
    }

    /// <summary>The scrollback: an observable list that can add many lines and drop many old ones in one change each.</summary>
    private sealed class LineList : ObservableCollection<StyledLine>
    {
        public void AddRange(IReadOnlyList<StyledLine> lines)
        {
            if (lines.Count == 1)
            {
                Add(lines[0]);
                return;
            }
            var start = Count;
            foreach (var line in lines) Items.Add(line);
            OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs(nameof(Count)));
            OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs("Item[]"));
            OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Add, lines.ToList(), start));
        }

        public void RemoveFirst(int count)
        {
            count = Math.Min(count, Count);
            if (count <= 0) return;
            var removed = Items.Take(count).ToList();
            for (var i = 0; i < count; i++) Items.RemoveAt(0);
            OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs(nameof(Count)));
            OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs("Item[]"));
            OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Remove, removed, 0));
        }
    }
}
