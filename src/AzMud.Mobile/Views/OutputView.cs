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
/// height can be dragged.</para>
/// <para><b>Batching.</b> Lines arriving together (a flood) are added at once, before the next frame is drawn, and the
/// oldest are trimmed in one step: adding them one at a time laid the list out again for each line.</para>
/// <para><b>Copying.</b> Press and hold on the text: the lines around the one held open in a card as selectable text
/// (drag the handles to choose), with Copy and Copy All. The held line starts selected.</para>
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
        _live = new ScrollViewer { Content = _liveItems, Background = AppTheme.OutputBackground, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden };
        _liveFrame = new Border
        {
            Child = _live,
            BorderBrush = AppTheme.Accent,
            BorderThickness = new Thickness(0, 2, 0, 0),
            IsVisible = false,
        };
        _grid = new Grid { RowDefinitions = new RowDefinitions("*,Auto,0") };
        Grid.SetRow(_scroll, 0);
        Grid.SetRow(_liveFrame, 2);
        _grid.Children.Add(_scroll);
        // The split's divider: a bar with a grip, easy to find and to drag (TouchSplitter).
        _splitter = TouchSplitter.AddRows(_grid, 1, out _splitterGrip);
        _splitter.IsVisible = _splitterGrip.IsVisible = false;
        _grid.Children.Add(_liveFrame);
        Content = new Panel { Children = { _grid, _copyLayer } };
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

    // ------------------------------------------------------------------ copying (press and hold)

    /// <summary>Lines either side of the held one put in the copy card.</summary>
    private const int CopyContext = 60;

    private readonly Panel _copyLayer = new() { IsVisible = false, ZIndex = 30 };

    /// <summary>Press and hold on the text (not a scroll: moving cancels it) opens the copy card.</summary>
    private void AttachHold()
    {
        DispatcherTimer? timer = null;
        var start = new Point();
        StyledLine? held = null;
        void Cancel()
        {
            timer?.Stop();
            timer = null;
        }
        _scroll.AddHandler(PointerPressedEvent, (_, e) =>
        {
            Cancel();
            if (!e.GetCurrentPoint(_scroll).Properties.IsLeftButtonPressed) return;
            start = e.GetPosition(_scroll);
            held = (e.Source as Visual)?.FindAncestorOfType<StyledTextBlock>(includeSelf: true)?.Line;
            timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            timer.Tick += (_, _) =>
            {
                Cancel();
                ShowCopy(held);
            };
            timer.Start();
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
        _scroll.AddHandler(PointerMovedEvent, (_, e) =>
        {
            if (timer is null) return;
            var moved = e.GetPosition(_scroll) - start;
            if (Math.Abs(moved.X) > 10 || Math.Abs(moved.Y) > 10) Cancel();
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
        _scroll.AddHandler(PointerReleasedEvent, (_, _) => Cancel(), Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    /// <summary>
    /// The copy card: the lines around <paramref name="held"/> (or the last ones) as read-only text that can be selected
    /// with the system's handles, the held line selected to start with.
    /// </summary>
    private void ShowCopy(StyledLine? held)
    {
        if (_lines.Count == 0) return;
        var index = held is null ? -1 : _lines.IndexOf(held);
        var first = index < 0 ? Math.Max(0, _lines.Count - 2 * CopyContext) : Math.Max(0, index - CopyContext);
        var last = index < 0 ? _lines.Count - 1 : Math.Min(_lines.Count - 1, index + CopyContext);
        var text = new System.Text.StringBuilder();
        int selStart = 0, selEnd = 0;
        for (var i = first; i <= last; i++)
        {
            if (i == index) selStart = text.Length;
            text.Append(_lines[i].Text);
            if (i == index) selEnd = text.Length;
            if (i < last) text.Append('\n');
        }

        var box = new TextBox
        {
            Text = text.ToString(), IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
            FontFamily = _font, FontSize = Math.Min(_textSize, 15), Background = AppTheme.InputBackground, Foreground = AppTheme.OutputText,
            BorderBrush = AppTheme.Border, CornerRadius = new CornerRadius(10), Padding = new Thickness(10, 8),
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(box, ScrollBarVisibility.Disabled);
        var status = new TextBlock { Foreground = AppTheme.Muted, FontSize = 13, VerticalAlignment = VerticalAlignment.Center };

        async void Copy(bool all)
        {
            var chosen = all ? box.Text ?? "" : box.SelectedText;
            if (string.IsNullOrEmpty(chosen)) chosen = index >= 0 ? _lines[index].Text : "";
            if (chosen.Length == 0 || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;
            await clipboard.SetTextAsync(chosen);
            var count = chosen.Split('\n').Length;
            status.Text = count == 1 ? "Copied." : $"Copied {count} lines.";
        }
        Button MakeButton(string label, bool main, Action act)
        {
            var button = new Button
            {
                Content = label, Height = 40, Padding = new Thickness(16, 0), CornerRadius = new CornerRadius(8), FontWeight = main ? FontWeight.Bold : FontWeight.Normal,
                Background = main ? AppTheme.Accent : AppTheme.Key, Foreground = main ? AppTheme.OnAccent : AppTheme.Text,
                BorderBrush = AppTheme.Border, BorderThickness = new Thickness(main ? 0 : 1), VerticalContentAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 0, 0), Focusable = false,
            };
            button.Click += (_, _) => act();
            return button;
        }
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Children = { MakeButton("Close", false, CloseCopy), MakeButton("Copy All", false, () => Copy(true)), MakeButton("Copy", true, () => Copy(false)) },
        };
        var foot = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
        DockPanel.SetDock(buttons, Avalonia.Controls.Dock.Right);
        foot.Children.Add(buttons);
        foot.Children.Add(status);
        var head = new TextBlock
        {
            Text = "Drag the handles to choose, then Copy. Copy with nothing chosen takes the line you held.",
            Foreground = AppTheme.Muted, FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8),
        };
        var layout = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto") };
        Grid.SetRow(box, 1);
        Grid.SetRow(foot, 2);
        layout.Children.Add(head);
        layout.Children.Add(box);
        layout.Children.Add(foot);
        var card = new Border
        {
            Child = layout, MaxWidth = 720, Margin = new Thickness(12, 24), Padding = new Thickness(14),
            CornerRadius = new CornerRadius(16), Background = AppTheme.Bar, BorderBrush = AppTheme.Border, BorderThickness = new Thickness(1),
            BoxShadow = BoxShadows.Parse("0 16 40 0 #B0000000"),
        };
        var shade = new Border { Background = new SolidColorBrush(Color.FromArgb(0x99, 0x08, 0x06, 0x04)) };
        // Closes on a tap outside the card (pressed and lifted there: the lift ending the hold is not that).
        var pressed = false;
        shade.PointerPressed += (_, e) => { pressed = true; e.Handled = true; };
        shade.PointerReleased += (_, e) =>
        {
            if (!pressed) return;
            e.Handled = true;
            CloseCopy();
        };
        _copyLayer.Children.Clear();
        _copyLayer.Children.Add(shade);
        _copyLayer.Children.Add(card);
        _copyLayer.IsVisible = true;
        Dispatcher.UIThread.Post(() =>
        {
            box.Focus();
            box.SelectionStart = selStart;
            box.SelectionEnd = selEnd;
        }, DispatcherPriority.Loaded);
    }

    private void CloseCopy()
    {
        _copyLayer.IsVisible = false;
        _copyLayer.Children.Clear();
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
