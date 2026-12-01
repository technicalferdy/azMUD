using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AzMud.Mobile.Docking;
using Button = Avalonia.Controls.Button;

namespace AzMud.Mobile.Views;

/// <summary>
/// The phone's arrangement of a session: one page at a time, swiped left and right, with a row of tabs above to jump to
/// any page. The output (with the command line) is the first page; every other pane the layout shows (the status
/// window, the capture windows, the package editor…) is a page after it, in the layout's order. Panes the layout docks
/// along the top (the Vitals bar, say) stay pinned above the pages instead, so they are always in view.
/// </summary>
/// <remarks>
/// It shows the same <see cref="SessionDock"/> the tablet's DockControl does, so the Windows menu, saved layouts and
/// new windows work the same; only the drawing differs. The phone's layout is saved in its own file
/// (<c>layout.phone.json</c>), so it never changes the tablet's.
/// </remarks>
internal sealed class PhoneDeck : UserControl
{
    private const double SwipeDistance = 70;
    private const double PinnedMaxHeight = 96;

    private static readonly IBrush CurrentTab = new SolidColorBrush(Color.FromRgb(0x3A, 0x6E, 0xA5));
    private static readonly IBrush UnreadDot = new SolidColorBrush(Color.FromRgb(0x5F, 0xD7, 0xFF));

    private readonly SessionDock _dock;
    private readonly StackPanel _tabs = new() { Orientation = Orientation.Horizontal, Spacing = 4, Margin = new Thickness(6, 4) };
    private readonly ScrollViewer _tabStrip;
    private readonly StackPanel _pinned = new();
    private readonly Grid _pages = new() { ClipToBounds = true };
    private readonly Dictionary<object, PaneHost> _hosts = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<object> _onPages = new(ReferenceEqualityComparer.Instance);
    private readonly List<object> _pinnedKeys = [];
    private readonly List<object> _order = [];
    private readonly HashSet<object> _unread = new(ReferenceEqualityComparer.Instance);
    private object? _current;
    private Point? _swipeStart;
    private bool _rebuildQueued;

    public PhoneDeck(SessionDock dock)
    {
        _dock = dock;
        _tabStrip = new ScrollViewer
        {
            Content = _tabs, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Hidden,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            Background = new SolidColorBrush(Color.FromRgb(0x1E, 0x1E, 0x21)),
        };
        var layout = new DockPanel();
        DockPanel.SetDock(_tabStrip, Avalonia.Controls.Dock.Top);
        DockPanel.SetDock(_pinned, Avalonia.Controls.Dock.Top);
        layout.Children.Add(_tabStrip);
        layout.Children.Add(_pinned);
        layout.Children.Add(_pages);
        Content = layout;

        // Swipes: watched on the way down (tunnel) and even when a control inside handled the touch, without capturing
        // it, so scrolling, tapping links and typing still work as before.
        _pages.AddHandler(PointerPressedEvent, OnPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        _pages.AddHandler(PointerReleasedEvent, OnReleased, RoutingStrategies.Tunnel, handledEventsToo: true);

        _dock.Factory.DockableAdded += (_, _) => QueueRebuild();
        _dock.Factory.DockableRemoved += (_, _) => QueueRebuild();
        _dock.RootChanged += QueueRebuild;
        Rebuild();
    }

    /// <summary>Turns to <paramref name="pane"/>'s page (after the layout has caught up, when it was just shown).</summary>
    public void Show(Pane pane)
    {
        Rebuild();
        if (_onPages.Contains(pane)) Select(pane, Direction(pane));
    }

    /// <summary>New text in a pane's window: its tab gets a dot until its page is looked at.</summary>
    public void MarkUnread(Pane pane)
    {
        if (ReferenceEquals(pane, _current) || !_onPages.Contains(pane) || !_unread.Add(pane)) return;
        UpdateTabs();
    }

    // ------------------------------------------------------------------ pages

    private void QueueRebuild()
    {
        if (_rebuildQueued) return;
        _rebuildQueued = true;
        // After SessionDock's own tidying (also posted at Background priority), so the layout is settled.
        Dispatcher.UIThread.Post(Rebuild, DispatcherPriority.Background);
    }

    private void Rebuild()
    {
        _rebuildQueued = false;
        var shown = _dock.ShownPanes().ToList();
        var pinned = shown.Where(s => s.Top).Select(s => (object)s.Pane).ToList();
        var pages = new List<object> { _dock.Output };
        pages.AddRange(shown.Where(s => !s.Top).Select(s => (object)s.Pane));

        // Take out what goes first, so a pane moving between the pinned strip and the pages is never in two places.
        foreach (var key in _onPages.Where(k => !pages.Contains(k, ReferenceEqualityComparer.Instance)).ToList())
        {
            _pages.Children.Remove(_hosts[key]);
            _onPages.Remove(key);
            _unread.Remove(key);
        }
        if (!_pinnedKeys.SequenceEqual(pinned, ReferenceEqualityComparer.Instance))
        {
            _pinned.Children.Clear();
            _pinnedKeys.Clear();
            foreach (var key in pinned)
            {
                var host = HostFor(key);
                host.MaxHeight = PinnedMaxHeight;
                host.IsVisible = true;
                host.RenderTransform = null;
                _pinned.Children.Add(host);
                _pinnedKeys.Add(key);
            }
        }
        foreach (var key in pages)
        {
            if (!_onPages.Add(key)) continue;
            var host = HostFor(key);
            host.MaxHeight = double.PositiveInfinity;
            host.IsVisible = false;
            _pages.Children.Add(host);
        }

        _order.Clear();
        _order.AddRange(pages);
        var keep = _current is not null && _onPages.Contains(_current) ? _current : _dock.Output;
        Select(keep, 0);
    }

    private PaneHost HostFor(object key)
    {
        if (_hosts.TryGetValue(key, out var host)) return host;
        host = new PaneHost(key is Pane pane ? pane.View : _dock.Output.View);
        _hosts[key] = host;
        return host;
    }

    /// <summary>Shows one page; <paramref name="direction"/> (1 from the right, -1 from the left, 0 at once) slides it in.</summary>
    private void Select(object key, int direction)
    {
        _current = key;
        _unread.Remove(key);
        foreach (var page in _onPages)
        {
            var host = _hosts[page];
            host.IsVisible = ReferenceEquals(page, key);
        }
        if (direction != 0 && _hosts[key] is var shown && Bounds.Width > 0)
        {
            var slide = new TranslateTransform(direction * Bounds.Width, 0)
            {
                Transitions = new Transitions
                {
                    new DoubleTransition { Property = TranslateTransform.XProperty, Duration = TimeSpan.FromMilliseconds(180), Easing = new CubicEaseOut() },
                },
            };
            shown.RenderTransform = slide;
            Dispatcher.UIThread.Post(() => slide.X = 0, DispatcherPriority.Render);
        }
        else _hosts[key].RenderTransform = null;
        UpdateTabs();
    }

    private int Direction(object key)
    {
        var from = _current is null ? 0 : _order.IndexOf(_current);
        var to = _order.IndexOf(key);
        return to > from ? 1 : to < from ? -1 : 0;
    }

    private void Step(int delta)
    {
        var index = _current is null ? 0 : _order.IndexOf(_current);
        var next = index + delta;
        if (next < 0 || next >= _order.Count) return;
        Select(_order[next], delta);
    }

    // ------------------------------------------------------------------ tabs

    private void UpdateTabs()
    {
        _tabs.Children.Clear();
        Button? currentTab = null;
        foreach (var key in _order)
        {
            var title = key is Pane pane ? pane.Title ?? pane.Id : "Output";
            var label = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, Children = { new TextBlock { Text = title, FontSize = 13 } } };
            if (_unread.Contains(key))
                label.Children.Add(new Avalonia.Controls.Shapes.Ellipse { Width = 7, Height = 7, Fill = UnreadDot, VerticalAlignment = VerticalAlignment.Center });
            var current = ReferenceEquals(key, _current);
            var tab = new Button
            {
                Content = label, Padding = new Thickness(12, 5), CornerRadius = new CornerRadius(14), MinHeight = 30,
                Background = current ? CurrentTab : Brushes.Transparent,
                BorderThickness = new Thickness(0),
            };
            var target = key;
            tab.Click += (_, _) => Select(target, Direction(target));
            _tabs.Children.Add(tab);
            if (current) currentTab = tab;
        }
        if (currentTab is not null) Dispatcher.UIThread.Post(() => currentTab.BringIntoView(), DispatcherPriority.Background);
    }

    // ------------------------------------------------------------------ swiping

    private void OnPressed(object? sender, PointerPressedEventArgs e) =>
        _swipeStart = StartsInScrollableRow(e.Source) ? null : e.GetPosition(this);

    private void OnReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_swipeStart is not { } start) return;
        _swipeStart = null;
        var moved = e.GetPosition(this) - start;
        // Mostly sideways and far enough: a swipe. Left goes to the next page, right to the one before.
        if (Math.Abs(moved.X) >= SwipeDistance && Math.Abs(moved.X) > 1.6 * Math.Abs(moved.Y))
            Step(moved.X < 0 ? 1 : -1);
    }

    /// <summary>
    /// A touch in the command line (selecting text) or in a row that scrolls sideways itself (the movement buttons, a
    /// wide table) is that control's, not a page swipe.
    /// </summary>
    private bool StartsInScrollableRow(object? source)
    {
        for (var node = source as Visual; node is not null && !ReferenceEquals(node, _pages); node = node.GetVisualParent())
        {
            if (node is TextBox) return true;
            if (node is ScrollViewer viewer && viewer.Extent.Width > viewer.Viewport.Width + 1) return true;
        }
        return false;
    }
}
