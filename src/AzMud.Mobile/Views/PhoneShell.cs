using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AzMud.Core.Text;
using AzMud.Mobile.Docking;
using Button = Avalonia.Controls.Button;
using MenuItem = Avalonia.Controls.MenuItem;

namespace AzMud.Mobile.Views;

/// <summary>
/// A session on a phone: a header, one page at a time, and a tab bar along the bottom (Output, Chat, Scripts, More).
/// Output is the game with the command line, under the panes the layout pins along the top (the Vitals bar, the
/// gauges); the shield button in the header opens and closes the affects (the status window) over its top. Scripts is the package editor. More opens the session's menu. Chat holds every
/// captured window (#CAPTURE, #WINDOW): All, which interleaves them with each line tagged by its window, and a filter
/// for each window, each with a count of what is new; the tab shows the total.
/// </summary>
internal sealed class PhoneShell : UserControl
{
    public enum Tab { Output, Scripts, Chat }

    private static readonly IBrush Accent = AppTheme.AccentText;
    private static readonly IBrush Muted = AppTheme.Muted;
    private static readonly IBrush ChipOn = AppTheme.Accent;
    private static readonly IBrush ChipBorder = AppTheme.Border;
    private static readonly IBrush BadgeBrush = AppTheme.Badge;
    private static readonly IBrush BarBrush = AppTheme.Bar;
    private static readonly IBrush LineBrush = AppTheme.Line;
    private static readonly TextStyle TagStyle = new(new RgbColor(0xA8, 0x95, 0x7A), RgbColor.Default);

    private readonly SessionDock _dock;
    private readonly GaugesPane _gauges;
    private readonly Grid _pages = new();
    private readonly StackPanel _pinned = new();
    private readonly List<object> _pinnedKeys = [];
    private readonly Dictionary<object, PaneHost> _hosts = new(ReferenceEqualityComparer.Instance);
    private readonly Decorator _affectsSlot = new(), _scriptsSlot = new(), _extraSlot = new();
    private readonly Control _outputPage, _scriptsPage, _chatPage, _extraPage;
    private readonly TextBlock _affectsHint;
    private readonly Border _affectsPanel;
    private readonly Button _affectsButton;
    private readonly Action<bool> _rememberAffects;
    private readonly Border _tabBar;
    private readonly Action _openScripts;
    private readonly HashSet<string> _hidden;
    private readonly LayoutTransformControl _pinnedScale;
    private readonly Button _vitalsShow;
    private readonly Action<string> _rememberVitals;
    private string _vitalsSize;
    private readonly Action<IReadOnlyCollection<string>> _rememberHidden;
    private readonly Dictionary<Tab, (Button Button, TextBlock Badge)> _tabs = new();
    private Tab? _tab = Tab.Output;

    // Chat: the All view, one filter per captured window, what is new in each.
    private readonly OutputView _allChat;
    // One row of filters that slides sideways under a finger (more than fit on screen scroll into view).
    private readonly StackPanel _chips = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(10, 8, 4, 2) };
    // The row slides by a finger of our own (not a ScrollViewer, whose scrolling would take the finger from a chip being
    // dragged): _chipStrip clips it, _chipOffset moves it.
    private readonly TranslateTransform _chipOffset = new();
    private readonly Border _chipStrip = new() { ClipToBounds = true, Background = Brushes.Transparent };
    private readonly Dictionary<Button, (FlyoutBase Menu, string? Window)> _chipInfo = new();
    private readonly Decorator _chatSlot = new();
    private readonly TextBlock _chatEmpty;
    private readonly Dictionary<WindowPane, int> _unread = new();
    private readonly HashSet<Pane> _everPinned = [];
    private WindowPane? _channel;
    private bool _rebuildQueued;

    /// <param name="header">The bar along the top (connection, session name, log indicator).</param>
    /// <param name="outputColumn">The output with the movement buttons and the command line.</param>
    /// <param name="allChat">The view Chat › All shows (its font follows the preferences like the others).</param>
    /// <param name="more">The session menu the More tab opens.</param>
    /// <param name="affectsShown">Whether the affects start open (as they were left).</param>
    /// <param name="rememberAffects">Called with the new state when the shield button opens or closes them.</param>
    /// <param name="openScripts">Opens the package editor (the Scripts tab), making it the first time.</param>
    /// <param name="hidden">Windows left out of Chat (press and hold a filter › Hide from Chat).</param>
    /// <param name="rememberHidden">Called with the hidden windows whenever they change.</param>
    /// <param name="vitalsSize">The pinned Vitals' size as it was left: small (the default), medium, large or hidden.</param>
    /// <param name="rememberVitals">Called with the new size when it is changed (press and hold the Vitals).</param>
    public PhoneShell(SessionDock dock, GaugesPane gauges, Control header, Control outputColumn, OutputView allChat, MenuFlyout more,
        bool affectsShown, Action<bool> rememberAffects, Action openScripts,
        IEnumerable<string> hidden, Action<IReadOnlyCollection<string>> rememberHidden,
        string? vitalsSize, Action<string> rememberVitals)
    {
        // Small unless chosen otherwise: the most room for the game.
        _vitalsSize = vitalsSize is "medium" or "large" or "hidden" ? vitalsSize : "small";
        _rememberVitals = rememberVitals;
        _openScripts = openScripts;
        _hidden = new HashSet<string>(hidden, StringComparer.OrdinalIgnoreCase);
        _rememberHidden = rememberHidden;
        _dock = dock;
        _gauges = gauges;
        _allChat = allChat;
        _rememberAffects = rememberAffects;

        // The affects: a panel along the top of the output, opened and closed by the shield button in the header.
        _affectsHint = Hint("No affects yet. They appear here when your scripts fill the status window (#STWIN).");
        _affectsHint.Margin = new Thickness(16, 10);
        // It floats over the top of the output rather than taking room from it, so opening it never moves the game text.
        _affectsPanel = new Border
        {
            Child = new Panel { Children = { _affectsSlot, _affectsHint } },
            MaxHeight = 240, VerticalAlignment = VerticalAlignment.Top, ZIndex = 5,
            BorderBrush = AppTheme.Border, BorderThickness = new Thickness(0, 0, 0, 1),
            Background = AppTheme.Overlay,
            BoxShadow = BoxShadows.Parse("0 8 20 0 #B0000000"),
            IsVisible = affectsShown,
        };
        // The pinned panes (the Vitals): press and hold them for Small, Medium, Large or Hide. The size scales the whole
        // strip, so at Small the Vitals text also gets more width and a line that wrapped fits on one. Hidden, a thin
        // "Vitals" bar is left in its place: tap it to bring them back.
        _pinnedScale = new LayoutTransformControl { Child = _pinned, ContextFlyout = VitalsMenu() };
        _vitalsShow = new Button
        {
            Content = "Vitals  ▾", FontSize = 11, Height = 22, Padding = new Thickness(0), Background = BarBrush,
            Foreground = Muted, BorderThickness = new Thickness(0, 0, 0, 1), BorderBrush = LineBrush, CornerRadius = new CornerRadius(0),
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center, Focusable = false, IsVisible = false,
        };
        _vitalsShow.Click += (_, _) => SetVitalsSize("small");
        var pinnedArea = new StackPanel { Children = { _pinnedScale, _vitalsShow } };
        var output = new DockPanel();
        DockPanel.SetDock(pinnedArea, Avalonia.Controls.Dock.Top);
        output.Children.Add(pinnedArea);
        output.Children.Add(new Panel { Children = { new PaneHost(outputColumn), _affectsPanel } });
        _outputPage = output;
        _scriptsPage = _scriptsSlot;
        _extraPage = _extraSlot;

        _chatEmpty = Hint("Nothing captured yet. Lines your triggers send to a window (#CAPTURE) show up here.");
        // The filters: one row, dragged sideways to reach the ones off screen (the chosen one is scrolled into view).
        _chips.RenderTransform = _chipOffset;
        _chips.HorizontalAlignment = HorizontalAlignment.Left;
        _chipStrip.Child = _chips;
        AttachChipGestures();
        var chips = new Border
        {
            Child = _chipStrip, BorderBrush = LineBrush, BorderThickness = new Thickness(0, 0, 0, 1),
        };
        var chat = new DockPanel();
        DockPanel.SetDock(chips, Avalonia.Controls.Dock.Top);
        chat.Children.Add(chips);
        DockPanel.SetDock(_replySlot, Avalonia.Controls.Dock.Bottom);
        chat.Children.Add(_replySlot);
        chat.Children.Add(new Panel { Children = { _chatSlot, _chatEmpty } });
        _chatPage = chat;

        foreach (var page in new[] { _outputPage, _scriptsPage, _chatPage, _extraPage })
        {
            page.IsVisible = false;
            _pages.Children.Add(page);
        }

        // The tab bar: Output, Chat, Scripts, More.
        var bar = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*,*,*"), Background = BarBrush, Margin = new Thickness(0) };
        AddTab(bar, 0, Tab.Output, Icons.Output, "Output");
        AddTab(bar, 1, Tab.Chat, Icons.Chat, "Chat");
        AddTab(bar, 2, Tab.Scripts, Icons.Settings, "Scripts", _openScripts);
        var moreButton = TabButton(Icons.More, "More", out _);
        moreButton.Flyout = more;
        Grid.SetColumn(moreButton, 3);
        bar.Children.Add(moreButton);
        var barBorder = _tabBar = new Border
        {
            Child = bar, Background = BarBrush, BorderBrush = LineBrush, BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(4, 4, 4, 6),
        };

        // The header, with the shield button that shows or hides the affects on the right.
        _affectsButton = new Button
        {
            Content = new PathIcon { Data = Icons.Affects, Width = 20, Height = 20 },
            Width = 44, Height = 44, Padding = new Thickness(0), CornerRadius = new CornerRadius(22),
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center, BorderThickness = new Thickness(0), Margin = new Thickness(0, 0, 8, 0),
        };
        Avalonia.Automation.AutomationProperties.SetName(_affectsButton, "Show or hide affects");
        ToolTip.SetTip(_affectsButton, "Affects");
        _affectsButton.Click += (_, _) => ToggleAffects();
        var top = _top = new DockPanel { Background = BarBrush };
        DockPanel.SetDock(_affectsButton, Avalonia.Controls.Dock.Right);
        top.Children.Add(_affectsButton);
        top.Children.Add(header);
        UpdateAffectsButton();

        var root = new DockPanel();
        DockPanel.SetDock(top, Avalonia.Controls.Dock.Top);
        DockPanel.SetDock(barBorder, Avalonia.Controls.Dock.Bottom);
        root.Children.Add(top);
        root.Children.Add(barBorder);
        root.Children.Add(_pages);
        // A layer over the whole screen for a Chat chip being dragged, drawn above the finger so it can be seen.
        Content = new Panel { Children = { root, _dragLayer } };

        _dock.Factory.DockableAdded += (_, _) => QueueRebuild();
        _dock.Factory.DockableRemoved += (_, _) => QueueRebuild();
        _dock.RootChanged += QueueRebuild;
        Rebuild();
        Select(Tab.Output);
    }

    // ------------------------------------------------------------------ pages

    /// <summary>
    /// The on-screen keyboard covers <paramref name="covered"/> points of the bottom of the screen. The tab bar never
    /// moves: it stays where it is (under the keyboard while it is open). Only the pages above it lift, by what the
    /// keyboard covers beyond the tab bar, so the command line sits right on top of the keyboard.
    /// </summary>
    public void SetKeyboardInset(double covered) =>
        _pages.Margin = new Thickness(0, 0, 0, Math.Max(0, covered - _tabBar.Bounds.Height));

    private readonly DockPanel _top;

    /// <summary>A round button in the header, to the left of the shield (Level Up's 💪).</summary>
    public Button AddHeaderButton(string emoji, string name, Action act)
    {
        var button = new Button
        {
            Content = new TextBlock { Text = emoji, FontSize = 20, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
            Width = 44, Height = 44, Padding = new Thickness(0), CornerRadius = new CornerRadius(22),
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center, BorderThickness = new Thickness(0), Margin = new Thickness(0, 0, 2, 0),
            Background = Brushes.Transparent,
        };
        Avalonia.Automation.AutomationProperties.SetName(button, name);
        ToolTip.SetTip(button, name);
        button.Click += (_, _) => act();
        DockPanel.SetDock(button, Avalonia.Controls.Dock.Right);
        // Docked right, just before the header (the last child): each new one sits left of the ones before it.
        _top.Children.Insert(_top.Children.Count - 1, button);
        return button;
    }

    /// <summary>A header button lit (the accent behind it) or not: Level Up running.</summary>
    public static void LightHeaderButton(Button button, bool on) => button.Background = on ? ChipOn : Brushes.Transparent;

    /// <summary>The header's shield button: opens or closes the affects above the output (and goes to the output).</summary>
    public void ToggleAffects()
    {
        _affectsPanel.IsVisible = !_affectsPanel.IsVisible;
        if (_affectsPanel.IsVisible && _tab != Tab.Output) Select(Tab.Output);
        UpdateAffectsButton();
        _rememberAffects(_affectsPanel.IsVisible);
    }

    private void UpdateAffectsButton()
    {
        _affectsButton.Background = _affectsPanel.IsVisible ? ChipOn : Brushes.Transparent;
        _affectsButton.Foreground = _affectsPanel.IsVisible ? AppTheme.OnAccent : Muted;
    }

    /// <summary>The status window's view, once the session has one: shown in the affects panel.</summary>
    public void SetAffects(Control view)
    {
        SetSlot(_affectsSlot, view);
        _affectsHint.IsVisible = false;
    }

    /// <summary>The package editor's view: the Scripts tab.</summary>
    public void SetScripts(Control view) => SetSlot(_scriptsSlot, view);

    /// <summary>A page without a tab of its own (Preferences): shown until a tab is tapped.</summary>
    /// <summary>Whether a page shown with <see cref="ShowExtra"/> is the one on screen now.</summary>
    public bool IsShowing(Control view) =>
        _extraPage.IsVisible && _hosts.TryGetValue(view, out var host) && ReferenceEquals(_extraSlot.Child, host);

    public void ShowExtra(Control view)
    {
        SetSlot(_extraSlot, view);
        Show(_extraPage, null);
    }

    public void Select(Tab tab) => Show(tab switch
    {
        Tab.Scripts => _scriptsPage,
        Tab.Chat => _chatPage,
        _ => _outputPage,
    }, tab);

    private void Show(Control page, Tab? tab)
    {
        _tab = tab;
        foreach (var child in _pages.Children) child.IsVisible = ReferenceEquals(child, page);
        foreach (var (key, (button, _)) in _tabs) button.Foreground = key == tab ? Accent : Muted;
        if (tab == Tab.Chat)
        {
            RebuildChips();
            ShowChannel(_channel);
        }
        UpdateBadge();
    }

    private void SetSlot(Decorator slot, Control view)
    {
        if (_hosts.TryGetValue(view, out var host) && ReferenceEquals(slot.Child, host)) return;
        slot.Child = HostFor(view);
    }

    private PaneHost HostFor(object key)
    {
        if (_hosts.TryGetValue(key, out var host)) return host;
        host = new PaneHost(key switch { Pane pane => pane.View, Control control => control, _ => throw new ArgumentException(null, nameof(key)) });
        _hosts[key] = host;
        return host;
    }

    // ------------------------------------------------------------------ pinned panes (above the output)

    private void QueueRebuild()
    {
        if (_rebuildQueued) return;
        _rebuildQueued = true;
        Dispatcher.UIThread.Post(Rebuild, DispatcherPriority.Background);
    }

    /// <summary>The panes pinned above the output: those the layout docks along the top, and the gauges when shown.</summary>
    private void Rebuild()
    {
        _rebuildQueued = false;
        var pinned = _dock.ShownPanes().Where(s => s.Top).Select(s => s.Pane).ToList();
        foreach (var pane in pinned) _everPinned.Add(pane);
        // The gauges, once there are any, are the phone's vitals row: they take the place of windows docked along the top
        // (a script's Vitals text window), which would show the same numbers again and wrap on a narrow screen.
        if (_dock.IsShown(_gauges))
        {
            pinned.RemoveAll(p => p is WindowPane);
            if (!pinned.Contains(_gauges)) pinned.Insert(0, _gauges);
        }
        if (!_pinnedKeys.SequenceEqual(pinned, ReferenceEqualityComparer.Instance))
        {
            _pinned.Children.Clear();
            _pinnedKeys.Clear();
            foreach (var pane in pinned)
            {
                var host = HostFor(pane);
                host.MaxHeight = 110;
                _pinned.Children.Add(host);
                _pinnedKeys.Add(pane);
            }
        }
        ApplyVitals();
        if (_tab == Tab.Chat) RebuildChips();
    }

    private MenuFlyout VitalsMenu()
    {
        var menu = new MenuFlyout();
        var sizes = new List<(MenuItem Item, string Size)>();
        foreach (var (label, size) in new[] { ("Small", "small"), ("Medium", "medium"), ("Large", "large") })
        {
            var item = new MenuItem { Header = label, ToggleType = MenuItemToggleType.CheckBox };
            item.Click += (_, _) => SetVitalsSize(size);
            menu.Items.Add(item);
            sizes.Add((item, size));
        }
        menu.Items.Add(new Separator());
        var hide = new MenuItem { Header = "Hide Vitals" };
        hide.Click += (_, _) => SetVitalsSize("hidden");
        menu.Items.Add(hide);
        menu.Opening += (_, _) =>
        {
            foreach (var (item, size) in sizes) item.IsChecked = size == _vitalsSize;
        };
        return menu;
    }

    private void SetVitalsSize(string size)
    {
        _vitalsSize = size;
        ApplyVitals();
        _rememberVitals(size);
    }

    /// <summary>
    /// Draws the gauges at a size itself (text and bars laid out at that size, so they stay sharp on every screen)
    /// rather than having the pinned area scale a finished picture of them.
    /// </summary>
    public void SetGaugeScaler(Action<double> scaleGauges)
    {
        _scaleGauges = scaleGauges;
        ApplyVitals();
    }

    private Action<double>? _scaleGauges;

    private void ApplyVitals()
    {
        var hidden = _vitalsSize == "hidden";
        _pinnedScale.IsVisible = !hidden;
        _vitalsShow.IsVisible = hidden && _pinnedKeys.Count > 0;
        var scale = _vitalsSize switch { "small" => 0.72, "large" => 1.35, _ => 1.0 };
        // Only the gauges pinned (the usual case): they size themselves. Scaling the picture blurs it on Android,
        // whose screens aren't a whole multiple of points the way an iPhone's are.
        if (_scaleGauges is not null && _pinnedKeys.All(k => ReferenceEquals(k, _gauges)))
        {
            _pinnedScale.LayoutTransform = null;
            _scaleGauges(scale);
        }
        else
        {
            _scaleGauges?.Invoke(1);
            _pinnedScale.LayoutTransform = new ScaleTransform(scale, scale);
        }
    }

    // ------------------------------------------------------------------ chat

    /// <summary>The captured windows Chat lists: every named window except those pinned above the output.</summary>
    private List<WindowPane> Channels()
    {
        var panes = _dock.Panes.OfType<WindowPane>().Where(p => !_everPinned.Contains(p) && !_hidden.Contains(p.WindowName)).ToList();
        // In the order the user dragged them into (any not placed yet after those, as they came).
        int Place(WindowPane p)
        {
            var at = _chatOrder.FindIndex(n => string.Equals(n, p.WindowName, StringComparison.OrdinalIgnoreCase));
            return at < 0 ? int.MaxValue : at;
        }
        return panes.Select((p, i) => (p, i)).OrderBy(x => Place(x.p)).ThenBy(x => x.i).Select(x => x.p).ToList();
    }

    /// <summary>Whether Chat lists a window: not pinned above the output (the Vitals) and not hidden from Chat.</summary>
    public bool ShowsInChat(string windowName) =>
        !_hidden.Contains(windowName) &&
        !_everPinned.OfType<WindowPane>().Any(p => string.Equals(p.WindowName, windowName, StringComparison.OrdinalIgnoreCase));

    /// <summary>The windows Chat lists now, in its order (those with nothing captured yet too).</summary>
    public IReadOnlyList<string> ChatWindowNames() => Channels().Select(p => p.WindowName).ToList();

    private List<string> _chatOrder = [];
    private Action<IReadOnlyList<string>>? _rememberChatOrder;

    /// <summary>The order of Chat's filters as last arranged (window names), and where a new order is kept.</summary>
    public void SetChatOrder(IEnumerable<string> order, Action<IReadOnlyList<string>> remember)
    {
        _chatOrder = order.ToList();
        _rememberChatOrder = remember;
        if (_tab == Tab.Chat) RebuildChips();
    }

    /// <summary>A line for a named window: added to Chat › All (tagged with the window's name) and counted as new.</summary>
    public void ChatLine(WindowPane pane, StyledLine line)
    {
        if (_everPinned.Contains(pane) || _hidden.Contains(pane.WindowName)) return;
        _composer?.Line(pane.WindowName, line.Text);
        var tagged = new StyledLine($"[{ChatLabel(pane.WindowName)}] ", TagStyle) { IsLocal = line.IsLocal };
        for (var i = 0; i < line.SpanCount; i++)
        {
            var span = line.SpanAt(i);
            tagged.Append(line.Text.Substring(span.Start, span.Length), span.Style);
        }
        _allChat.AddLine(tagged);
        var seen = _tab == Tab.Chat && (_channel is null || ReferenceEquals(_channel, pane));
        if (!seen) _unread[pane] = _unread.GetValueOrDefault(pane) + 1;
        if (_tab == Tab.Chat) RebuildChips();
        UpdateBadge();
    }

    /// <summary>
    /// The reply box along the bottom of Chat (see <see cref="ChatComposer"/>): set once the session can send.
    /// </summary>
    public void SetChatReply(ChatComposer composer)
    {
        _composer = composer;
        _replySlot.Child = composer;
        composer.SetWindow(_channel?.WindowName);
    }

    private readonly Decorator _replySlot = new();
    private ChatComposer? _composer;

    private void ShowChannel(WindowPane? channel)
    {
        _channel = channel;
        _composer?.SetWindow(channel?.WindowName);
        if (channel is null) _unread.Clear();
        else _unread.Remove(channel);
        _chatSlot.Child = HostFor(channel is null ? (object)_allChat : channel);
        var any = Channels().Count > 0;
        _chatSlot.IsVisible = any;
        _chatEmpty.IsVisible = !any;
        RebuildChips();
        UpdateBadge();
    }

    private void RebuildChips()
    {
        // Not under a finger: done when it lets go.
        if (_chipGesture != ChipGesture.None)
        {
            _chipsPending = true;
            return;
        }
        // The chosen filter stays in view after the row is rebuilt.
        Dispatcher.UIThread.Post(() =>
        {
            if (_chips.Children.OfType<Button>().FirstOrDefault(b => Equals(b.Tag, "on")) is { } on) ShowChip(on);
        }, DispatcherPriority.Loaded);
        _chips.Children.Clear();
        _chipInfo.Clear();
        // Press and hold All: the hidden windows, to bring back. Press and hold a window: hide it from Chat.
        var restore = new MenuFlyout();
        foreach (var name in _hidden.Order(StringComparer.OrdinalIgnoreCase))
        {
            var item = new MenuItem { Header = $"Show {ChatLabel(name)} in Chat" };
            item.Click += (_, _) => SetHidden(name, false);
            restore.Items.Add(item);
        }
        if (restore.Items.Count == 0) restore.Items.Add(new MenuItem { Header = "No hidden windows", IsEnabled = false });
        _chips.Children.Add(Chip("All", _channel is null, 0, () => ShowChannel(null), restore, window: null));
        foreach (var pane in Channels())
        {
            var target = pane;
            var hide = new MenuItem { Header = "Hide from Chat" };
            hide.Click += (_, _) => SetHidden(target.WindowName, true);
            var reply = new MenuItem { Header = "Set reply command…" };
            reply.Click += (_, _) =>
            {
                ShowChannel(target);
                _composer?.EditCommand(target.WindowName, ChatLabel(target.WindowName));
            };
            _chips.Children.Add(Chip(ChatLabel(pane.WindowName), ReferenceEquals(pane, _channel), _unread.GetValueOrDefault(pane), () => ShowChannel(target),
                new MenuFlyout { Items = { reply, hide } }, pane.WindowName));
        }
    }

    /// <summary>
    /// A window's name as Chat shows it: <c>cap</c> (where the scripts capture tells) is "Tells", <c>askanswer</c> is "Ask/Answer"; the rest start with a
    /// capital (gains → Gains; OCLAN and OOC stay as they are). Only the label: the window keeps its name.
    /// </summary>
    private static string ChatLabel(string window) =>
        string.Equals(window, "cap", StringComparison.OrdinalIgnoreCase) ? "Tells"
        : string.Equals(window, "askanswer", StringComparison.OrdinalIgnoreCase) ? "Ask/Answer"
        : string.Equals(window, "gtell", StringComparison.OrdinalIgnoreCase) ? "Group"
        : window.Length == 0 ? window : char.ToUpperInvariant(window[0]) + window[1..];

    private void SetHidden(string name, bool hide)
    {
        if (hide ? !_hidden.Add(name) : !_hidden.Remove(name)) return;
        foreach (var pane in _unread.Keys.Where(p => string.Equals(p.WindowName, name, StringComparison.OrdinalIgnoreCase)).ToList())
            _unread.Remove(pane);
        _rememberHidden(_hidden.ToList());
        ShowChannel(_channel is not null && _hidden.Contains(_channel.WindowName) ? null : _channel);
    }

    /// <param name="window">The window the filter shows (null: All, which stays first and does not move).</param>
    private Button Chip(string title, bool on, int unread, Action pick, FlyoutBase menu, string? window)
    {
        var button = new Button
        {
            Content = unread > 0 ? $"{title} · {unread}" : title,
            Height = 34, Padding = new Thickness(14, 0), CornerRadius = new CornerRadius(17), FontSize = 13,
            Margin = new Thickness(0, 0, 6, 6), Focusable = false,
            VerticalContentAlignment = VerticalAlignment.Center,
            Background = on ? ChipOn : Brushes.Transparent,
            BorderBrush = ChipBorder, BorderThickness = new Thickness(on ? 0 : 1),
            Foreground = on ? AppTheme.OnAccent : unread > 0 ? AppTheme.Text : Muted,
        };
        button.Click += (_, _) => pick();
        if (on) button.Tag = "on";
        _chipInfo[button] = (menu, window);
        return button;
    }

    private enum ChipGesture { None, Pressed, Pan, Lifted }

    private ChipGesture _chipGesture;
    private readonly Canvas _dragLayer = new() { IsHitTestVisible = false };
    private Border? _ghost;
    private bool _chipsPending;

    /// <summary>
    /// The row's finger: a drag slides the row sideways; press and hold a filter and it lifts: drag it along the row to
    /// move it (the row slides on near its ends) and let go to put it there, or let go without moving for its menu (Set
    /// reply command…, Hide from Chat; All's: the hidden windows). All stays first; the order is kept per session. A tap
    /// is a tap (the filter's own click).
    /// </summary>
    private void AttachChipGestures()
    {
        DispatcherTimer? timer = null;
        Point start = default;
        double startOffset = 0;
        Button? chip = null;
        var dragged = false;
        void Cancel()
        {
            timer?.Stop();
            timer = null;
        }
        void End()
        {
            Cancel();
            if (chip is not null)
            {
                chip.RenderTransform = null;
                chip.ZIndex = 0;
                chip.Opacity = 1;
            }
            foreach (var other in _chips.Children.OfType<Button>()) other.RenderTransform = null;
            _dragLayer.Children.Clear();
            _ghost = null;
            chip = null;
            _dragShift = 0;
            _chipGesture = ChipGesture.None;
            if (_chipsPending)
            {
                _chipsPending = false;
                RebuildChips();
            }
        }
        _chipStrip.AddHandler(PointerPressedEvent, (_, e) =>
        {
            End();
            if (!e.GetCurrentPoint(_chipStrip).Properties.IsLeftButtonPressed) return;
            start = e.GetPosition(_chipStrip);
            startOffset = _chipOffset.X;
            dragged = false;
            chip = (e.Source as Visual)?.FindAncestorOfType<Button>(includeSelf: true);
            if (chip is not null && !_chipInfo.ContainsKey(chip)) chip = null;
            _chipGesture = ChipGesture.Pressed;
            var pointer = e.Pointer;
            if (chip is null) return;
            timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
            timer.Tick += (_, _) =>
            {
                Cancel();
                if (chip is null || _chipGesture != ChipGesture.Pressed) return;
                _chipGesture = ChipGesture.Lifted;
                chip.ZIndex = 10;
                if (_chipInfo[chip].Window is null)
                {
                    // All does not move: it only lifts a little, for its menu.
                    chip.RenderTransform = new ScaleTransform(1.1, 1.1);
                }
                else
                {
                    // The chip itself stays in the row, faint, marking the gap; a copy rides above the finger.
                    chip.Opacity = 0.3;
                    ShowGhost(chip, _chipStrip.TranslatePoint(start, _dragLayer) ?? start);
                }
                // From here the finger is the strip's: the chip does not take it as a click.
                pointer.Capture(_chipStrip);
            };
            timer.Start();
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        _chipStrip.AddHandler(PointerMovedEvent, (_, e) =>
        {
            if (_chipGesture == ChipGesture.None) return;
            var at = e.GetPosition(_chipStrip);
            var dx = at.X - start.X;
            switch (_chipGesture)
            {
                case ChipGesture.Pressed:
                    if (Math.Abs(dx) <= 8 && Math.Abs(at.Y - start.Y) <= 8) return;
                    // Moving before the hold: the row slides.
                    Cancel();
                    _chipGesture = ChipGesture.Pan;
                    e.Pointer.Capture(_chipStrip);
                    goto case ChipGesture.Pan;
                case ChipGesture.Pan:
                    SetChipOffset(startOffset + dx);
                    e.Handled = true;
                    return;
                case ChipGesture.Lifted:
                    e.Handled = true;
                    if (chip is null || _chipInfo[chip].Window is null) return; // All stays put
                    dragged = true;
                    // Near the ends of the strip, the row slides on under the chip.
                    if (at.X < 30) SetChipOffset(_chipOffset.X + 10);
                    else if (at.X > _chipStrip.Bounds.Width - 30) SetChipOffset(_chipOffset.X - 10);
                    var slid = _chipOffset.X - startOffset;
                    _dragShift = dx - slid;
                    chip.RenderTransform = new TranslateTransform(_dragShift, 0);
                    MoveGhost(e.GetPosition(_dragLayer));
                    // The others step aside to show where it will land.
                    PreviewChipMove(chip);
                    return;
            }
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        _chipStrip.AddHandler(PointerReleasedEvent, (_, e) =>
        {
            var gesture = _chipGesture;
            var target = chip;
            var shift = _dragShift;
            if (gesture is ChipGesture.Pan or ChipGesture.Lifted)
            {
                e.Pointer.Capture(null);
                e.Handled = true;
            }
            End();
            if (gesture != ChipGesture.Lifted || target is null) return;
            var (menu, window) = _chipInfo[target];
            if (dragged && window is not null) MoveChip(window, target.Bounds.X + target.Bounds.Width / 2 + shift);
            else menu.ShowAt(target);
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        _chipStrip.PointerCaptureLost += (_, _) =>
        {
            if (_chipGesture is ChipGesture.Pan or ChipGesture.Lifted) End();
        };
        _chipStrip.SizeChanged += (_, _) => SetChipOffset(_chipOffset.X);
    }

    /// <summary>A copy of the chip being dragged, floating a little above the finger (which would hide the chip itself).</summary>
    private void ShowGhost(Button chip, Point finger)
    {
        _ghost = new Border
        {
            Child = new TextBlock { Text = chip.Content as string ?? "", FontSize = 14, FontWeight = FontWeight.SemiBold, Foreground = AppTheme.OnAccent, VerticalAlignment = VerticalAlignment.Center },
            Height = 38, Padding = new Thickness(16, 0), CornerRadius = new CornerRadius(19), Background = ChipOn,
            BoxShadow = BoxShadows.Parse("0 8 20 0 #B0000000"),
        };
        _dragLayer.Children.Clear();
        _dragLayer.Children.Add(_ghost);
        MoveGhost(finger);
    }

    private void MoveGhost(Point finger)
    {
        if (_ghost is null) return;
        _ghost.Measure(Size.Infinity);
        var width = _ghost.DesiredSize.Width;
        Canvas.SetLeft(_ghost, Math.Clamp(finger.X - width / 2, 4, Math.Max(4, _dragLayer.Bounds.Width - width - 4)));
        // Above the finger's tip (over the header if need be), where the finger does not hide it.
        Canvas.SetTop(_ghost, Math.Max(2, finger.Y - 66));
    }

    /// <summary>Slides the row, kept within its ends.</summary>
    private void SetChipOffset(double x)
    {
        // The row's full length: its last chip's far edge (the panel itself is only as wide as the screen; the chips past it
        // are laid out beyond its edge, and slid into view).
        var content = _chips.Children.Count == 0 ? 0 : _chips.Children.Max(c => c.Bounds.Right + c.Margin.Right);
        var overflow = Math.Max(0, content + _chips.Margin.Left + _chips.Margin.Right - _chipStrip.Bounds.Width);
        _chipOffset.X = Math.Clamp(x, -overflow, 0);
    }

    /// <summary>Slides the row so a filter is on screen.</summary>
    private void ShowChip(Button chip)
    {
        var left = chip.Bounds.X + _chipOffset.X;
        var right = chip.Bounds.Right + _chipOffset.X;
        var width = _chipStrip.Bounds.Width;
        if (left < 0) SetChipOffset(_chipOffset.X - left + 10);
        else if (right > width) SetChipOffset(_chipOffset.X - (right - width) - 16);
    }

    private double _dragShift;

    /// <summary>
    /// Where a filter dragged to <paramref name="x"/> (its centre along the row) would land among the windows' filters,
    /// and where it is now (indexes in the row after All).
    /// </summary>
    private (int From, int To) DropPlace(Button dragged, double x)
    {
        var chips = _chips.Children.OfType<Button>().Skip(1).ToList();
        var from = chips.IndexOf(dragged);
        var to = chips.Count;
        for (var i = 0; i < chips.Count; i++)
            if (x < chips[i].Bounds.X + chips[i].Bounds.Width / 2)
            {
                to = i;
                break;
            }
        if (to > from) to--; // the dragged one leaves its place first
        return (from, Math.Clamp(to, 0, Math.Max(0, chips.Count - 1)));
    }

    /// <summary>While a filter is dragged, the ones between its place and where it would land move over by its width.</summary>
    private void PreviewChipMove(Button dragged)
    {
        var chips = _chips.Children.OfType<Button>().Skip(1).ToList();
        var (from, to) = DropPlace(dragged, dragged.Bounds.X + dragged.Bounds.Width / 2 + _dragShift);
        if (from < 0) return;
        var step = dragged.Bounds.Width + dragged.Margin.Right;
        for (var i = 0; i < chips.Count; i++)
        {
            if (i == from) continue;
            var shift = from < to && i > from && i <= to ? -step : to < from && i >= to && i < from ? step : 0;
            chips[i].RenderTransform = shift == 0 ? null : new TranslateTransform(shift, 0);
        }
    }

    /// <summary>Puts a window's filter where it was dropped (its centre at <paramref name="x"/> along the row), and keeps the order.</summary>
    private void MoveChip(string window, double x)
    {
        var order = Channels().Select(p => p.WindowName).ToList();
        var dragged = _chips.Children.OfType<Button>().FirstOrDefault(b => _chipInfo.TryGetValue(b, out var info)
            && string.Equals(info.Window, window, StringComparison.OrdinalIgnoreCase));
        if (dragged is null) return;
        var (from, to) = DropPlace(dragged, x);
        if (from < 0 || to == from) return;
        order.RemoveAt(from);
        order.Insert(Math.Clamp(to, 0, order.Count), window);
        _chatOrder = order;
        _rememberChatOrder?.Invoke(order);
        RebuildChips();
    }

    private void UpdateBadge()
    {
        if (!_tabs.TryGetValue(Tab.Chat, out var chat)) return;
        var total = _unread.Values.Sum();
        chat.Badge.Text = total > 99 ? "99+" : total.ToString();
        chat.Badge.IsVisible = total > 0;
    }

    // ------------------------------------------------------------------ building

    private void AddTab(Grid bar, int column, Tab tab, Geometry icon, string label, Action? open = null)
    {
        var button = TabButton(icon, label, out var badge);
        button.Click += (_, _) =>
        {
            if (open is not null) open();
            else Select(tab);
        };
        Grid.SetColumn(button, column);
        bar.Children.Add(button);
        _tabs[tab] = (button, badge);
    }

    private static Button TabButton(Geometry icon, string label, out TextBlock badge)
    {
        badge = new TextBlock
        {
            FontSize = 11, FontWeight = FontWeight.Bold, Foreground = Brushes.White, Background = BadgeBrush,
            Padding = new Thickness(5, 1), Margin = new Thickness(24, 0, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, IsVisible = false,
        };
        var content = new Panel
        {
            Children =
            {
                new StackPanel
                {
                    Spacing = 3, HorizontalAlignment = HorizontalAlignment.Center,
                    Children =
                    {
                        new PathIcon { Data = icon, Width = 22, Height = 22, HorizontalAlignment = HorizontalAlignment.Center },
                        new TextBlock { Text = label, FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center },
                    },
                },
                badge,
            },
        };
        return new Button
        {
            Content = content, MinHeight = 48, Background = Brushes.Transparent, BorderThickness = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center,
            Foreground = Muted, Padding = new Thickness(0, 4),
        };
    }

    private static TextBlock Hint(string text) => new()
    {
        Text = text, TextWrapping = TextWrapping.Wrap, Opacity = 0.6, Margin = new Thickness(24),
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Center,
    };
}
