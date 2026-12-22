using System.Collections.Specialized;
using System.ComponentModel;
using AzMud.App.ViewModels;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dock.Model.Controls;
using Dock.Model.Core;
using Orientation = Dock.Model.Core.Orientation;

namespace AzMud.App.Docking;

/// <summary>
/// The dock layout of one session tab: the output document in the middle and the tools around it (the map, the named
/// windows, the status strip, the button bar, the debugger, the Claude pane, the package editor), each of which can be
/// docked at an edge, tabbed, floated, pinned or closed. Keeps the tools in step with the session (a #WIN creates a
/// docked tool, #CLOSE removes it, the strips show while they have content, %autohide hides a window's tool), remembers
/// where closed floating tools were, and converts the layout to and from <see cref="LayoutState"/> for the session's layout file.
/// </summary>
/// <remarks>
/// The model is Dock's (<see cref="SessionDockFactory"/>); the view (<c>SessionView</c>) shows <see cref="Root"/> in a
/// <c>DockControl</c> and supplies the floating windows' host windows. Without a view, floating windows exist only in
/// the model (tests).
/// </remarks>
public sealed class SessionLayout : ObservableObject
{
    private readonly SessionViewModel _session;
    private readonly Dictionary<string, NamedWindowTool> _windowTools = new(StringComparer.Ordinal);
    private readonly HashSet<string> _userClosed = new(StringComparer.Ordinal);
    private readonly Dictionary<string, WindowBounds> _floatingWhenClosed = new(StringComparer.Ordinal);
    private readonly Dictionary<string, WindowBounds> _lastFloatBounds = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _dockedBeforeFloat = new(StringComparer.Ordinal);
    /// <summary>Tools taken out while there is nothing to show (strips) or hidden by %autohide, with the dock they were in.</summary>
    private readonly Dictionary<SessionTool, (string DockId, int Index)> _hidden = [];
    private IRootDock _root;
    private int _suppress;
    private bool _frozen;
    private bool _defaultMapOpen;

    public SessionLayout(SessionViewModel session)
    {
        _session = session;
        Factory = new SessionDockFactory { WindowTitle = WindowTitleFor };
        Factory.FloatToolCommand = new RelayCommand<IDockable?>(d => { if (d is SessionTool t) Float(t); });
        Factory.DockToolCommand = new RelayCommand<IDockable?>(d => { if (d is SessionTool t) DockBack(t); });
        Factory.FontCommand = new RelayCommand<IDockable?>(d => { if (d is NamedWindowTool w) _ = w.Window.OpenFont(); }, d => d is NamedWindowTool);
        Factory.DockToolTopCommand = new RelayCommand<IDockable?>(d => { if (d is SessionTool t) DockAt(t, DockIds.Top); });
        Factory.DockToolRightCommand = new RelayCommand<IDockable?>(d => { if (d is SessionTool t) DockAt(t, DockIds.Right); });
        Factory.DockToolBottomCommand = new RelayCommand<IDockable?>(d => { if (d is SessionTool t) DockAt(t, DockIds.Bottom); });
        Factory.SetStayOnTop = SetStayOnTop;
        Factory.Transparency = new TransparencyCommands((d, percent) => { if (d is SessionTool t) SetTransparency(t, percent); });
        Factory.CloseTool = d => d is SessionTool t && CloseTool(t);
        Output = new OutputDocument(session);
        Map = new MapTool(session.Mapper);
        StatusStrip = new StatusStripTool(session.StatusStrip);
        StatusWindow = new StatusWindowTool(session.StatusStrip.Window);
        ButtonBars = session.ButtonBars.Select(b => new ButtonBarTool(b)).ToList();
        ButtonBar = ButtonBars[0];
        Debugger = new DebuggerTool(session.Debugger);
        RoomPane = new RoomPaneTool(session.Mapper.RoomPane);
        Claude = new ClaudeTool(session.ClaudeChat);
        Editor = new EditorTool { ConfirmClose = ConfirmEditorClose };

        Factory.DockableClosing += OnDockableClosing;
        Factory.DockableClosed += OnDockableClosed;
        Factory.DockableAdded += (_, _) => RaiseChanged();
        Factory.DockableRemoved += (_, _) => RaiseChanged();
        Factory.WindowAdded += (_, _) => RaiseChanged();
        Factory.WindowRemoved += (_, _) => RaiseChanged();
        Factory.DockablePinned += (_, _) => RaiseChanged();
        Factory.DockableUnpinned += (_, _) => RaiseChanged();

        session.NamedWindows.CollectionChanged += OnNamedWindowsChanged;
        session.PropertyChanged += OnSessionPropertyChanged;
        session.StatusStrip.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(StatusStripViewModel.HasContent)) SyncStrips();
        };
        session.StatusStrip.Window.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(StatusWindowViewModel.HasContent)) SyncStrips();
        };
        foreach (var tool in ButtonBars)
            tool.Bar.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(ButtonBarViewModel.Edge)) Rehome(tool);
                else if (e.PropertyName is nameof(ButtonBarViewModel.IsShownDocked)) SyncStrips();
            };
        foreach (var window in session.NamedWindows) AddWindowTool(window);

        _root = Build(DefaultState(false));
        SyncStrips();
    }

    public SessionDockFactory Factory { get; }

    /// <summary>The layout shown by the tab's <c>DockControl</c>; replaced by <see cref="Restore"/> and <see cref="Reset"/>.</summary>
    public IRootDock Root
    {
        get => _root;
        private set => SetProperty(ref _root, value);
    }

    public OutputDocument Output { get; }
    public MapTool Map { get; }
    public StatusStripTool StatusStrip { get; }

    /// <summary>The status window (#STWIN).</summary>
    public StatusWindowTool StatusWindow { get; }

    /// <summary>Button bar 1 (<see cref="ButtonBars"/>[0]).</summary>
    public ButtonBarTool ButtonBar { get; }

    /// <summary>The four button bars (cMUD's Toolbar1…Toolbar4).</summary>
    public IReadOnlyList<ButtonBarTool> ButtonBars { get; }

    public DebuggerTool Debugger { get; }

    /// <summary>The Room Properties pane.</summary>
    public RoomPaneTool RoomPane { get; }

    /// <summary>The Claude assistant's chat.</summary>
    public ClaudeTool Claude { get; }

    /// <summary>The package editor (its view model is the session's, made when it is first opened).</summary>
    public EditorTool Editor { get; }

    /// <summary>
    /// Every tool of the tab: the fixed ones (button bars 2 to 4 only while they have buttons or are open), then the
    /// named windows in the order they were created.
    /// </summary>
    public IEnumerable<SessionTool> Tools =>
        new SessionTool[] { Map, StatusStrip, StatusWindow }
            .Concat(ButtonBars.Where(b => b.Bar.Number == 1 || b.Bar.HasButtons || Locate(b) is not null))
            .Append(Debugger)
            .Append(RoomPane)
            .Append(Claude)
            .Append(Editor)
            .Concat(_session.NamedWindows.Select(WindowTool).OfType<SessionTool>());

    /// <summary>Tools shown whenever they have something to show (the strips and the status window), unless closed.</summary>
    private static bool IsAutoTool(SessionTool tool) => tool is StatusStripTool or ButtonBarTool or StatusWindowTool;

    /// <summary>Raised when a tool was opened, closed, moved, floated or docked (menus follow it).</summary>
    public event EventHandler? Changed;

    /// <summary>Raised when a named window's tool is removed for good (the view drops its cached view).</summary>
    public event Action<SessionTool>? ToolRemoved;

    /// <summary>The tool of a named window, or null.</summary>
    public NamedWindowTool? WindowTool(NamedWindowViewModel window) =>
        _windowTools.TryGetValue(ToolIds.Window(window.Name), out var tool) && ReferenceEquals(tool.Window, window) ? tool : null;

    /// <summary>The tool with <paramref name="id"/> (<see cref="ToolIds"/>), or null.</summary>
    public SessionTool? FindTool(string id) => id switch
    {
        ToolIds.Map => Map,
        ToolIds.StatusStrip => StatusStrip,
        ToolIds.StatusWindow => StatusWindow,
        ToolIds.Debugger => Debugger,
        ToolIds.RoomPane => RoomPane,
        ToolIds.Claude => Claude,
        ToolIds.Editor => Editor,
        _ when ButtonBars.FirstOrDefault(b => b.Id == id) is { } bar => bar,
        _ => _windowTools.GetValueOrDefault(id),
    };

    // ------------------------------------------------------------------ lock

    private bool _locked;

    /// <summary>
    /// Layout › Lock Layout: the tools stay where they are (no dragging, docking elsewhere, floating or pinning); they
    /// can still be opened and closed from the menus.
    /// </summary>
    public bool IsLocked
    {
        get => _locked;
        set
        {
            if (_locked == value) return;
            _locked = value;
            foreach (var tool in new SessionTool[] { Map, StatusStrip, StatusWindow, Debugger, RoomPane, Claude, Editor }.Concat(ButtonBars).Concat(_windowTools.Values)) tool.SetLocked(value);
            OnPropertyChanged();
        }
    }

    // ------------------------------------------------------------------ state

    /// <summary>The tool is in the layout (docked, tabbed, pinned or floating), not closed or hidden.</summary>
    public bool IsOpen(SessionTool tool) => Locate(tool) is { Hidden: false };

    /// <summary>The tool is hidden for now (a strip with nothing to show, a window hidden by %autohide).</summary>
    public bool IsHidden(SessionTool tool) => _hidden.ContainsKey(tool);

    /// <summary>The tool is in a floating window.</summary>
    public bool IsFloating(SessionTool tool) => Locate(tool) is { Window: not null, Hidden: false };

    /// <summary>The floating window showing <paramref name="tool"/>, or null.</summary>
    public IDockWindow? WindowOf(SessionTool tool) => Locate(tool)?.Window;

    /// <summary>The id of the dock a tool is docked in (a home dock's id, or "" for another dock), or null when it is not docked.</summary>
    internal string? DockIdOf(SessionTool tool) => Locate(tool) is { Window: null, Hidden: false, Dock: { } dock } ? dock.Id ?? "" : null;

    /// <summary>The floating windows.</summary>
    public IReadOnlyList<IDockWindow> Windows => Root.Windows?.ToList() ?? [];

    /// <summary>The strip is on (it shows whenever it has content) or, for other tools, open.</summary>
    public bool IsEnabled(SessionTool tool) =>
        IsAutoTool(tool) ? !_userClosed.Contains(tool.Id) : IsOpen(tool);

    // ------------------------------------------------------------------ commands

    /// <summary>Shows a tool: opens it where it was (or at its home) when closed, restores it when hidden, activates it.</summary>
    public void Show(SessionTool tool, bool activate = true)
    {
        if (_frozen) return;
        // The package editor is made (or brought up to date) as it opens; without a session it does not open.
        if (tool is EditorTool && Locate(tool) is null && _session.PrepareSettingsEditor() is null) return;
        _userClosed.Remove(tool.Id);
        if (tool is NamedWindowTool { Window.IsHidden: true } named) named.Window.IsHidden = false; // unhides it
        if (_hidden.ContainsKey(tool)) Unhide(tool);
        else if (Locate(tool) is null) Open(tool);
        if (activate) Activate(tool);
        if (IsAutoTool(tool)) SyncStrips();
        RaiseChanged();
    }

    /// <summary>Closes a tool (the View menu, the tool's × or its window's close button do the same).</summary>
    public void Close(SessionTool tool)
    {
        if (_frozen) return;
        var location = Locate(tool);
        if (IsAutoTool(tool)) _userClosed.Add(tool.Id);
        if (_hidden.Remove(tool) && location is null && tool is NamedWindowTool) ClosedTool(tool);
        if (location is not null) CloseTool(tool);
        RaiseChanged();
    }

    /// <summary>
    /// Closes a tool as Dock would (the closing and closed events, which remember a floating tool's place), but takes an
    /// emptied dock out before the tool, so its header never shows without a tool.
    /// </summary>
    private bool CloseTool(SessionTool tool)
    {
        if (_frozen || Locate(tool) is not { } location) return false;
        if (!Factory.OnDockableClosing(tool)) return true;
        RemoveFromLayout(tool, location);
        Factory.OnDockableClosed(tool);
        return true;
    }

    /// <summary>Opens a closed tool, closes an open one (View menu check items).</summary>
    public void Toggle(SessionTool tool)
    {
        if (IsEnabled(tool)) Close(tool);
        else Show(tool);
    }

    /// <summary>Moves a tool into its own floating window (or activates the window it is already in).</summary>
    public void Float(SessionTool tool)
    {
        if (_frozen) return;
        var location = Locate(tool);
        if (location is { Window: { } window, Hidden: false })
        {
            window.SetActive();
            return;
        }
        if (location is { Dock: { } dock } && location.Window is null && dock.Id is { Length: > 0 } dockId) _dockedBeforeFloat[tool.Id] = dockId;
        var bounds = _floatingWhenClosed.Remove(tool.Id, out var closed) ? closed : _lastFloatBounds.GetValueOrDefault(tool.Id) ?? DefaultFloatBounds(tool);
        OpenFloating(tool, bounds);
        RaiseChanged();
    }

    /// <summary>Docks a floating tool back where it was before it floated (or at its home).</summary>
    public void DockBack(SessionTool tool)
    {
        if (_frozen) return;
        var location = Locate(tool);
        if (location is null)
        {
            _floatingWhenClosed.Remove(tool.Id);
            PlaceDocked(tool, DockedHome(tool));
            Activate(tool);
            RaiseChanged();
            return;
        }
        if (location.Window is not { } window) return;
        window.Save();
        _lastFloatBounds[tool.Id] = BoundsOf(window);
        RemoveFromLayout(tool, location);
        var target = _dockedBeforeFloat.Remove(tool.Id, out var id) && FindMainDock(id) is IToolDock ? id : DockedHome(tool);
        PlaceDocked(tool, target);
        Activate(tool);
        RaiseChanged();
    }

    /// <summary>Docks a tool at the right, the map's side (or at the bottom), where it is shown (MXP &lt;FRAME Internal Align&gt;).</summary>
    public void DockAt(SessionTool tool, bool right) => DockAt(tool, right ? DockIds.Right : DockIds.Bottom);

    /// <summary>
    /// Docks a tool in the main window's home dock <paramref name="dockId"/> (<see cref="DockIds.Top"/> above the output,
    /// <see cref="DockIds.Right"/>, <see cref="DockIds.Bottom"/>: the tool header's ▾ › Dock At, Tools › Map › Dock at
    /// Top), from wherever it is; a floating tool's window bounds are kept for when it floats again.
    /// </summary>
    public void DockAt(SessionTool tool, string dockId)
    {
        if (_frozen) return;
        if (Locate(tool) is { Window: { } window, Hidden: false })
        {
            window.Save();
            _lastFloatBounds[tool.Id] = BoundsOf(window);
        }
        _floatingWhenClosed.Remove(tool.Id);
        _hidden.Remove(tool);
        PlaceDocked(tool, dockId);
        Activate(tool);
        RaiseChanged();
    }

    // ------------------------------------------------------------------ stay on top

    /// <summary>The tool is floating in a window that stays on top of azMUD's other windows (cMUD's Stay on Top).</summary>
    public bool IsStayOnTop(SessionTool tool) => Locate(tool) is { Window: { Topmost: true }, Hidden: false };

    /// <summary>
    /// Stay on Top (the map's View › Stay on Top, Tools › Map › Stay on Top): keeps the tool's floating window above azMUD's
    /// other windows while azMUD is in front (the view makes it topmost only then), or stops. A tool that is not floating is floated first (on top); the setting goes with the window's bounds,
    /// so the tool floats on top again after it was docked, closed or the layout was saved.
    /// </summary>
    public void SetStayOnTop(SessionTool tool, bool value)
    {
        if (_frozen) return;
        if (!IsFloating(tool))
        {
            if (!value) return;
            Float(tool);
        }
        if (WindowOf(tool) is { } window) SetStayOnTop(window, value);
    }

    /// <summary>Turns a floating window's Stay on Top on or off (its header's pin button).</summary>
    public void SetStayOnTop(IDockWindow window, bool value)
    {
        if (_frozen || window.Topmost == value) return;
        window.Topmost = value;
        RaiseChanged();
    }

    /// <summary>Toggles <see cref="IsStayOnTop"/> (menu check items).</summary>
    public void ToggleStayOnTop(SessionTool tool) => SetStayOnTop(tool, !IsStayOnTop(tool));

    // ------------------------------------------------------------------ transparency

    /// <summary>How opaque the tool's floating window is (cMUD's Transparency), 1 when it is opaque or not floating.</summary>
    public double OpacityOf(SessionTool tool) => Locate(tool) is { Window: SessionDockWindow window, Hidden: false } ? window.Opacity : 1;

    /// <summary>
    /// cMUD's Transparency (the tool header's ▾ › Transparency): makes the tool's floating window <paramref name="percent"/>
    /// percent transparent (0: opaque). A docked tool is floated first, as Stay on Top does; the value goes with the
    /// window's bounds, so it floats as transparent again.
    /// </summary>
    public void SetTransparency(SessionTool tool, int percent)
    {
        if (_frozen) return;
        var opacity = 1 - Math.Clamp(percent, 0, 80) / 100.0;
        if (!IsFloating(tool))
        {
            if (opacity >= 1) return;
            Float(tool);
        }
        if (WindowOf(tool) is not SessionDockWindow window || Math.Abs(window.Opacity - opacity) < 0.0001) return;
        window.Opacity = opacity;
        RaiseChanged();
    }

    /// <summary>Docks every floating tool (Layout › Dock Floating Panels).</summary>
    public void DockAll()
    {
        foreach (var tool in Tools.Where(IsFloating).ToList()) DockBack(tool);
    }

    /// <summary>Selects a tool's tab and brings its floating window to the front.</summary>
    public void Activate(SessionTool tool)
    {
        var location = Locate(tool);
        if (location is null || location.Hidden) return;
        if (location.Dock is { } dock && !location.Pinned)
        {
            dock.ActiveDockable = tool;
            if (location.Root is { } root && root.IsFocusableRoot) Factory.SetFocusedDockable(dock, tool);
        }
        location.Window?.SetActive();
    }

    /// <summary>
    /// Shows a tool and gives it the user's attention: opened if closed, restored if hidden, its tab selected, an Auto
    /// Hide tool flown out, a floating window made the key window (the Claude pane: Ask Claude, #CLAUDE).
    /// </summary>
    public void Present(SessionTool tool)
    {
        Show(tool);
        if (Locate(tool) is { Pinned: true, Hidden: false } location && location.Root.PinnedDock?.VisibleDockables?.Contains(tool) != true)
            Factory.PreviewPinnedDockable(tool);
    }

    /// <summary>
    /// Presents <paramref name="tool"/> (<see cref="Present"/>); when it is closed it opens beside
    /// <paramref name="anchor"/> rather than at its home: in the anchor's floating window, or beside the anchor where the
    /// anchor is docked in the tool's home dock (it would be a tab behind it there), split off to the right. The package
    /// editor's Ask Claude: the Claude pane opens beside the editor, and stays there (it can be dragged out, or another
    /// tool into the editor's window, as in any floating window).
    /// </summary>
    public void PresentBeside(SessionTool tool, SessionTool anchor)
    {
        if (_frozen) return;
        if (Locate(tool) is null && !_hidden.ContainsKey(tool)
            && Locate(anchor) is { Hidden: false, Pinned: false, Dock: IDock dock } at && dock.Owner is IDock
            && (at.Window is not null || dock.Id == DockedHome(tool)))
        {
            _userClosed.Remove(tool.Id);
            _floatingWhenClosed.Remove(tool.Id);
            _suppress++;
            try { SplitBeside(tool, dock); }
            finally { _suppress--; }
            Activate(tool);
            RaiseChanged();
            return;
        }
        Present(tool);
    }

    /// <summary>Puts <paramref name="tool"/> in a dock of its own at the right of <paramref name="beside"/> (a split of its window).</summary>
    private void SplitBeside(SessionTool tool, IDock beside)
    {
        if (tool.OriginalOwner is not null) tool.OriginalOwner = null;
        var dock = NewToolDock(null, "right");
        dock.VisibleDockables!.Add(tool);
        tool.Owner = dock;
        tool.Factory = Factory;
        dock.ActiveDockable = tool;
        var share = beside.Proportion;
        Factory.SplitToDock(beside, dock, DockOperation.Right);
        // The anchor (the editor) keeps most of the width: 64 % of what it had, the tool the rest.
        if (beside.Owner is IProportionalDock split && ReferenceEquals(dock.Owner, split))
        {
            var room = double.IsFinite(share) && split.VisibleDockables?.Count(d => d is not IProportionalDockSplitter) > 2 ? share : 1;
            beside.Proportion = room * 0.64;
            dock.Proportion = room * 0.36;
        }
    }

    /// <summary>
    /// cMUD's "Automatically bring to front window with activity" (<c>AutoFront</c>): the tool comes to the front without
    /// taking the keyboard. A tab behind another in its dock is selected, an Auto Hide tool flies out (cMUD: "Autohide
    /// windows are also made visible"), a floating window is raised above azMUD's other windows but not made the key
    /// window. A closed tool, or one hidden by %autohide, stays so.
    /// </summary>
    public void BringToFront(SessionTool tool)
    {
        if (_frozen || Locate(tool) is not { Hidden: false } location) return;
        if (location.Pinned)
        {
            if (location.Root.PinnedDock?.VisibleDockables?.Contains(tool) != true) Factory.PreviewPinnedDockable(tool);
            return;
        }
        if (location.Dock is { } dock && !ReferenceEquals(dock.ActiveDockable, tool)) dock.ActiveDockable = tool;
        if (location.Window?.Host is IRaisableWindow host) host.RaiseWithoutFocus();
    }

    /// <summary>Layout › Reset Layout: the default layout (the open tools go to their homes; floating windows close).</summary>
    public void Reset()
    {
        if (_frozen) return;
        var open = Tools.Where(t => !IsAutoTool(t) && IsOpen(t)).ToList();
        _userClosed.Clear();
        _floatingWhenClosed.Clear();
        _lastFloatBounds.Clear();
        _dockedBeforeFloat.Clear();
        ApplyRoot(() => Build(DefaultState(open.Contains(Map))));
        _suppress++;
        try
        {
            foreach (var tool in open)
                if (Locate(tool) is null) Open(tool);
        }
        finally { _suppress--; }
        SyncStrips();
        RaiseChanged();
    }

    // ------------------------------------------------------------------ #MAKEWINDOW

    /// <summary>
    /// The screen's working area for #MAKEWINDOW's coordinates: its top-left corner in screen pixels (where floating
    /// windows are placed), its size in device-independent units (window sizes) and the scaling between them. Set by
    /// the view; tests and a missing screen use 1440×900 at the origin.
    /// </summary>
    public Func<(double X, double Y, double Width, double Height, double Scaling)?>? ScreenArea { get; set; }

    /// <summary>
    /// The named window has a place of its own: it is in the layout (a saved layout put it there) or was floating
    /// when it was closed. A persistant #MAKEWINDOW window keeps that place.
    /// </summary>
    public bool HasRememberedPlace(string windowName)
    {
        var id = ToolIds.Window(windowName);
        return _floatingWhenClosed.ContainsKey(id) || (_windowTools.TryGetValue(id, out var tool) && Locate(tool) is not null);
    }

    /// <summary>
    /// Places a named window as #MAKEWINDOW's options say: <c>internal</c> docks it at the edge <c>align</c> names (left
    /// is right, as in cMUD); a position or size (or <c>floating</c>) floats it in its own window there; <c>title</c>
    /// names its tab and window. With <paramref name="keepPlace"/> (a persistant window with a remembered place) only
    /// the title is applied.
    /// </summary>
    public void ApplyWindowOptions(NamedWindowViewModel window, MakeWindowOptions options, bool keepPlace, double charWidth, double charHeight)
    {
        if (_frozen || WindowTool(window) is not { } tool) return;
        if (options.Title is { Length: > 0 } title && tool.Title != title)
        {
            tool.Title = title;
            if (WindowOf(tool) is { } floating)
            {
                floating.Title = WindowTitleFor(tool);
                floating.Host?.SetTitle(floating.Title);
            }
        }
        if (!keepPlace && !options.IsEmpty)
        {
            if (options.Internal)
            {
                var dockId = options.Align switch
                {
                    WindowAlign.Top => DockIds.Top,
                    WindowAlign.Right => DockIds.Right,
                    _ => DockIds.Bottom,
                };
                if (Locate(tool) is not { Window: null, Hidden: false, Dock: { } dock } || dock.Id != dockId)
                {
                    _hidden.Remove(tool);
                    PlaceDocked(tool, dockId);
                }
            }
            else
            {
                var (x, y, w, h, scaling) = ScreenArea?.Invoke() ?? (0, 0, 1440, 900, 1);
                var bounds = options.Bounds(0, 0, w, h, charWidth, charHeight);
                bounds.StayOnTop = options.Floating; // cMUD: "floating sets the window to be stay on top"
                if (bounds.HasPosition)
                {
                    bounds.X = x + bounds.X * scaling;
                    bounds.Y = y + bounds.Y * scaling;
                }
                _floatingWhenClosed.Remove(tool.Id);
                OpenFloating(tool, bounds);
            }
        }
        Activate(tool);
        RaiseChanged();
    }

    /// <summary>
    /// The size of the tab's dock area in device-independent units (an internal MXP frame's size is a share of it). Set
    /// by the view; tests and a tab not shown yet use 1000×700.
    /// </summary>
    public Func<(double Width, double Height)?>? MainArea { get; set; }

    /// <summary>
    /// MXP &lt;FRAME Internal Width Height&gt;: the docked tool's dock takes the frame's size from its split (the width beside
    /// the output, the height above or below it; pixels, a percentage of the tab or characters), and its neighbours share
    /// the rest as before. The dock's other tabs, if any, get the same size.
    /// </summary>
    public void SizeDocked(SessionTool tool, WindowCoordinate? width, WindowCoordinate? height, double charWidth, double charHeight)
    {
        if (_frozen || Locate(tool) is not { Window: null, Hidden: false, Dock: IDock dock } || dock.Owner is not IProportionalDock split) return;
        var horizontal = split.Orientation == Orientation.Horizontal;
        if ((horizontal ? width : height) is not { } size) return;
        var (areaWidth, areaHeight) = MainArea?.Invoke() is { Width: > 0, Height: > 0 } area ? area : (1000, 700);
        var extent = horizontal ? areaWidth : areaHeight;
        var share = Math.Clamp(size.Resolve(extent, horizontal ? charWidth : charHeight) / extent, 0.05, 0.9);
        var siblings = (split.VisibleDockables ?? []).Where(d => d is not IProportionalDockSplitter && !ReferenceEquals(d, dock)).ToList();
        var others = siblings.Sum(d => double.IsFinite(d.Proportion) ? d.Proportion : 0);
        foreach (var sibling in siblings)
            if (double.IsFinite(sibling.Proportion) && others > 0) sibling.Proportion = sibling.Proportion / others * (1 - share);
        dock.Proportion = share;
        RaiseChanged();
    }

    /// <summary>The share of its split the docked tool's dock has (NaN when not docked; tests).</summary>
    internal double DockProportionOf(SessionTool tool) =>
        Locate(tool) is { Window: null, Hidden: false, Dock: IDock dock } ? dock.Proportion : double.NaN;

    // ------------------------------------------------------------------ save / restore

    /// <summary>
    /// Applies a saved layout (null: the default one, with the map shown when <paramref name="mapOpen"/>). Named windows
    /// in it are created (empty) so they are in their places before the MUD writes to them.
    /// </summary>
    public void Restore(LayoutState? state, bool mapOpen)
    {
        if (_frozen) return;
        _defaultMapOpen = mapOpen;
        _userClosed.Clear();
        _floatingWhenClosed.Clear();
        _lastFloatBounds.Clear();
        _dockedBeforeFloat.Clear();
        if (state?.Root is null || !Contains(state.Root, ToolIds.Output))
        {
            ApplyRoot(() => Build(DefaultState(mapOpen)));
        }
        else
        {
            _suppress++;
            try
            {
                foreach (var item in AllItems(state))
                    if (ToolIds.WindowName(item.Id) is { } name && FindTool(item.Id) is null)
                        _session.EnsureNamedWindow(item.Name is { Length: > 0 } saved && ToolIds.Window(saved) == item.Id ? saved : name);
            }
            finally { _suppress--; }
            foreach (var id in state.Closed) _userClosed.Add(id);
            foreach (var (id, bounds) in state.FloatingWhenClosed) _floatingWhenClosed[id] = bounds;
            ApplyRoot(() => Build(state));
            // Named windows that already existed but are not in the saved layout go to their homes.
            _suppress++;
            try
            {
                foreach (var tool in _windowTools.Values.ToList())
                    if (Locate(tool) is null) PlaceDocked(tool, DockedHome(tool));
            }
            finally { _suppress--; }
        }
        SyncStrips();
        RaiseChanged();
    }

    /// <summary>The layout as saved in the session's layout file.</summary>
    public LayoutState Capture()
    {
        var extras = ExtrasByDock(Root);
        var state = new LayoutState
        {
            Root = Root.VisibleDockables?.FirstOrDefault(d => d is IDock) is { } top ? CaptureNode(top, extras) : null,
            Closed = _userClosed.Order(StringComparer.Ordinal).ToList(),
            FloatingWhenClosed = new Dictionary<string, WindowBounds>(_floatingWhenClosed),
            SessionWindow = _session.CaptureOwnWindow(),
        };
        foreach (var window in Root.Windows ?? [])
        {
            window.Save();
            if (window.Layout is not { } layout || layout.VisibleDockables?.FirstOrDefault(d => d is IDock) is not { } content) continue;
            var node = CaptureNode(content, ExtrasByDock(layout));
            if (node is null) continue;
            state.Windows.Add(new FloatingWindowState
            {
                Bounds = BoundsOf(window),
                State = window.WindowState == DockWindowState.Maximized ? "maximized" : null,
                Root = node,
            });
        }
        return state;
    }

    /// <summary>
    /// Stops following the session and the windows: the tab is closing or the app is quitting, so floating windows that
    /// close now must not count as closed by the user (the layout was saved just before).
    /// </summary>
    public void Freeze() => _frozen = true;

    public bool IsFrozen => _frozen;

    // ------------------------------------------------------------------ the session

    private void OnSessionPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(SessionViewModel.HasButtons):
                SyncStrips();
                break;
            case nameof(SessionViewModel.SelectedNamedWindow) when _session.SelectedNamedWindow is { } selected && WindowTool(selected) is { } tool:
                Activate(tool);
                break;
            case nameof(SessionViewModel.WindowName) or nameof(SessionViewModel.SessionName):
                foreach (var window in Root.Windows ?? [])
                    if (FirstTool(window.Layout) is { } first)
                    {
                        window.Title = WindowTitleFor(first);
                        window.Host?.SetTitle(window.Title);
                    }
                break;
        }
    }

    private void OnNamedWindowsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Reset)
        {
            foreach (var tool in _windowTools.Values.ToList())
                if (!_session.NamedWindows.Contains(tool.Window)) RemoveWindowTool(tool);
            foreach (var window in _session.NamedWindows) AddWindowTool(window);
            return;
        }
        foreach (NamedWindowViewModel old in e.OldItems ?? Array.Empty<NamedWindowViewModel>())
            if (WindowTool(old) is { } tool) RemoveWindowTool(tool);
        foreach (NamedWindowViewModel added in e.NewItems ?? Array.Empty<NamedWindowViewModel>()) AddWindowTool(added);
    }

    private void AddWindowTool(NamedWindowViewModel window)
    {
        var id = ToolIds.Window(window.Name);
        if (_windowTools.TryGetValue(id, out var existing))
        {
            if (ReferenceEquals(existing.Window, window)) return;
            RemoveWindowTool(existing);
        }
        var tool = new NamedWindowTool(window);
        tool.SetLocked(_locked);
        _windowTools[id] = tool;
        window.PropertyChanged += OnNamedWindowPropertyChanged;
        if (_suppress > 0 || _frozen) return;
        // A new window (#WIN, #CAPTURE, MXP <DEST>): docked at its home, or floating where it was when it was closed.
        if (_floatingWhenClosed.Remove(id, out var bounds)) OpenFloating(tool, bounds);
        else PlaceDocked(tool, DockedHome(tool), activateIfFirst: true);
        if (window.IsHidden) HideTool(tool);
        RaiseChanged();
    }

    private void RemoveWindowTool(NamedWindowTool tool)
    {
        tool.Window.PropertyChanged -= OnNamedWindowPropertyChanged;
        _windowTools.Remove(tool.Id);
        if (!_frozen && Locate(tool) is { } location)
        {
            // Closed by a script (#CLOSE, #MAKEWINDOW close): a floating window opens again where it was.
            if (location is { Window: { } floating, Hidden: false })
            {
                floating.Save();
                _floatingWhenClosed[tool.Id] = BoundsOf(floating);
            }
            RemoveFromLayout(tool, location);
        }
        _hidden.Remove(tool);
        ToolRemoved?.Invoke(tool);
        RaiseChanged();
    }

    private void OnNamedWindowPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(NamedWindowViewModel.IsHidden) || sender is not NamedWindowViewModel window || WindowTool(window) is not { } tool) return;
        if (window.IsHidden) HideTool(tool);
        else if (_hidden.ContainsKey(tool)) Unhide(tool);
        RaiseChanged();
    }

    /// <summary>
    /// The status strip, the status window and the button bars show while they have something to show (unless closed);
    /// a bar on no edge, or fixed on the output's edge, is not a strip.
    /// </summary>
    private void SyncStrips()
    {
        SyncStrip(StatusStrip, _session.StatusStrip.HasContent);
        SyncStrip(StatusWindow, _session.StatusStrip.Window.HasContent);
        foreach (var bar in ButtonBars) SyncStrip(bar, bar.Bar.IsShownDocked);
    }

    /// <summary>
    /// A bar's edge changed (its <c>ToolbarN</c> preference): a bar docked in its home dock moves to the new edge; one the
    /// user moved elsewhere stays there.
    /// </summary>
    private void Rehome(ButtonBarTool tool)
    {
        if (_frozen) return;
        var home = DockedHome(tool);
        _suppress++;
        try
        {
            if (Locate(tool) is { Window: null, Pinned: false, Hidden: false, Dock: { } dock } location && dock.Id == home)
            {
                RemoveFromLayout(tool, location);
                if (FindMainDock(home) is IDock stale) stale.Id = ""; // shared with another tool: it stays where it is
                PlaceDocked(tool, home);
            }
            else if (_hidden.TryGetValue(tool, out var place) && place.DockId == home && FindMainDock(home) is IDock old)
                old.Id = ""; // the bar comes back at its new edge
        }
        finally { _suppress--; }
        SyncStrips();
        RaiseChanged();
    }

    private void SyncStrip(SessionTool tool, bool hasContent)
    {
        if (_frozen) return;
        if (hasContent)
        {
            if (_hidden.ContainsKey(tool)) Unhide(tool);
            else if (Locate(tool) is null && !_userClosed.Contains(tool.Id)) Open(tool);
        }
        else if (!_hidden.ContainsKey(tool)) HideTool(tool);
    }

    /// <summary>
    /// Takes a docked tool out of the layout for now (its dock closes when that leaves it empty) and remembers where it
    /// was. Floating and pinned tools stay: hiding one would leave an empty window or edge.
    /// </summary>
    private void HideTool(SessionTool tool)
    {
        if (Locate(tool) is not { Hidden: false, Pinned: false, Window: null, Dock: { } dock } location) return;
        _hidden[tool] = (dock.Id, dock.VisibleDockables?.IndexOf(tool) ?? 0);
        RemoveFromLayout(tool, location);
    }

    /// <summary>Puts a hidden tool back in the dock it was in (at its home when that dock is gone).</summary>
    private void Unhide(SessionTool tool)
    {
        if (!_hidden.Remove(tool, out var place)) return;
        if (Locate(tool) is not null) return;
        _suppress++;
        try
        {
            if (place.DockId is { Length: > 0 } && FindMainDock(place.DockId) is IToolDock dock)
            {
                tool.OriginalOwner = null;
                Factory.InsertDockable(dock, tool, Math.Clamp(place.Index, 0, dock.VisibleDockables?.Count ?? 0));
                dock.ActiveDockable ??= tool;
            }
            else PlaceDocked(tool, place.DockId is { Length: > 0 } id && IsHomeDock(id) ? id : DockedHome(tool));
        }
        finally { _suppress--; }
    }

    private static bool IsHomeDock(string id) => id is DockIds.Right or DockIds.Bottom or DockIds.Top or DockIds.StatusStrip or DockIds.StatusWindow || DockIds.IsButtonBar(id);

    // ------------------------------------------------------------------ Dock events

    private void OnDockableClosing(object? sender, Dock.Model.Core.Events.DockableClosingEventArgs e)
    {
        if (_frozen || _suppress > 0 || e.Dockable is not SessionTool tool) return;
        // Only a tool of the current layout (a replaced layout's windows close late on some platforms).
        var location = Locate(tool);
        if (location is null || !ReferenceEquals(Factory.FindRoot(tool, _ => true), location.Root)) return;
        // Remember where a floating tool was, so opening it again floats it there.
        if (location is { Window: { } window })
        {
            // A closing window saved its bounds already (its OS window is gone now).
            if (!ReferenceEquals(window, Factory.ClosingWindow)) window.Save();
            _floatingWhenClosed[tool.Id] = BoundsOf(window);
        }
        else _floatingWhenClosed.Remove(tool.Id);
    }

    private void OnDockableClosed(object? sender, Dock.Model.Core.Events.DockableClosedEventArgs e)
    {
        if (_frozen || _suppress > 0 || e.Dockable is not SessionTool tool) return;
        // Still in the layout: moved rather than closed (unless it is in the floating window that is closing).
        if (Locate(tool) is { Hidden: false } location && (location.Window is null || !ReferenceEquals(location.Window, Factory.ClosingWindow))) return;
        ClosedTool(tool);
        RaiseChanged();
    }

    /// <summary>The user closed a tool: a named window goes away (a later #WIN makes it again), the debugger stops.</summary>
    private void ClosedTool(SessionTool tool)
    {
        switch (tool)
        {
            case NamedWindowTool window:
                _session.CloseNamedWindow(window.Window.Name);
                break;
            case StatusStripTool or ButtonBarTool or StatusWindowTool:
                _userClosed.Add(tool.Id);
                break;
            case DebuggerTool debugger:
                debugger.Debugger.IsVisible = false;
                break;
        }
    }

    private void RaiseChanged()
    {
        if (_suppress > 0) return;
        Debugger.Debugger.IsVisible = IsOpen(Debugger);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    // ------------------------------------------------------------------ placing tools

    private void Open(SessionTool tool)
    {
        if (_floatingWhenClosed.Remove(tool.Id, out var bounds)) OpenFloating(tool, bounds);
        else if (tool.Home == ToolHome.Float) OpenFloating(tool, _lastFloatBounds.GetValueOrDefault(tool.Id) ?? DefaultFloatBounds(tool));
        else PlaceDocked(tool, DockedHome(tool));
    }

    /// <summary>The home dock of a tool when it is docked (the debugger, which opens floating, docks at the bottom).</summary>
    private static string DockedHome(SessionTool tool) => tool.Home switch
    {
        ToolHome.Right => DockIds.Right,
        ToolHome.StatusStrip => DockIds.StatusStrip,
        ToolHome.StatusWindow => DockIds.StatusWindow,
        ToolHome.ButtonBar => DockIds.ButtonBarOf(tool is ButtonBarTool bar ? bar.Bar.Number : 1),
        _ => DockIds.Bottom,
    };

    /// <summary>The edge of the button bar whose home dock is <paramref name="dockId"/> (top for other ids).</summary>
    private ButtonBarEdge EdgeOf(string dockId) =>
        ButtonBars.FirstOrDefault(b => DockIds.ButtonBarOf(b.Bar.Number) == dockId)?.Bar.Edge ?? ButtonBarEdge.Top;

    private void PlaceDocked(SessionTool tool, string dockId, bool activateIfFirst = false)
    {
        if (!HasContent(tool)) return;
        if (Locate(tool) is { } location) RemoveFromLayout(tool, location);
        if (tool.OriginalOwner is not null) tool.OriginalOwner = null;
        var dock = FindMainDock(dockId) as IDock ?? CreateHomeDock(dockId);
        Factory.AddDockable(dock, tool);
        if (!activateIfFirst || dock.ActiveDockable is null) dock.ActiveDockable = tool;
    }

    private void OpenFloating(SessionTool tool, WindowBounds bounds)
    {
        if (!HasContent(tool)) return;
        if (Locate(tool) is { } location) RemoveFromLayout(tool, location);
        if (tool.OriginalOwner is not null) tool.OriginalOwner = null;
        var window = Factory.CreateWindowFrom(tool);
        if (window is null) return;
        // Dock copies the old dock's id and header mode to the window's dock: it is a plain tool dock.
        if (window.Layout?.VisibleDockables?.FirstOrDefault() is IToolDock floatingDock)
        {
            floatingDock.Id = "";
            floatingDock.GripMode = GripMode.Visible;
        }
        var size = bounds.HasSize ? bounds : DefaultFloatBounds(tool);
        window.X = bounds.HasPosition ? bounds.X : double.NaN;
        window.Y = bounds.HasPosition ? bounds.Y : double.NaN;
        window.Width = size.Width;
        window.Height = size.Height;
        window.Topmost = bounds.StayOnTop;
        if (window is SessionDockWindow sessionWindow) sessionWindow.Opacity = bounds.Opacity ?? 1;
        Factory.AddWindow(Root, window);
        window.Present(false);
        if (window.Layout is { } layout) Factory.SetFocusedDockable(layout, tool);
    }

    /// <summary>The tool has something to show: the package editor needs the session's editor (made now if need be).</summary>
    private bool HasContent(SessionTool tool) => tool is not EditorTool { Editor: null } || _session.PrepareSettingsEditor() is not null;

    /// <summary>
    /// The package editor's ×, its menu's Close and its window's close button: with unsaved edits, Save / Discard / Cancel
    /// first (the editor's Close; the answer closes it, or Cancel keeps it open). Not while the layout is being replaced or
    /// the tab is closing (the tab asked already).
    /// </summary>
    private bool ConfirmEditorClose()
    {
        if (_frozen || _suppress > 0 || Editor.Editor is not { } editor || editor.CanCloseNow) return true;
        _ = editor.CloseCommand.ExecuteAsync(null);
        return false;
    }

    /// <summary>Takes a tool out of wherever it is, closing its floating window when that leaves it empty.</summary>
    private void RemoveFromLayout(SessionTool tool, Location location)
    {
        _suppress++;
        try
        {
            if (location.Hidden)
            {
                location.Root.HiddenDockables?.Remove(tool);
                tool.OriginalOwner = null;
                return;
            }
            // The last tool of a tool dock: take the dock out first, so its view goes before it is empty (an empty tool
            // dock's header binds to a missing tool).
            if (location.Dock is IToolDock { IsCollapsable: true, VisibleDockables.Count: 1 } dock && !location.Pinned
                && dock.Owner is IDock)
            {
                // The dock is discarded as it is (a closing window may still show it for a moment).
                Factory.RemoveDockable(dock, true);
            }
            else Factory.RemoveDockable(tool, true);
            if (location.Window is { } window && Root.Windows?.Contains(window) == true && FirstTool(window.Layout) is null)
                Factory.RemoveWindow(window);
        }
        finally { _suppress--; }
    }

    /// <summary>Creates a home dock (<see cref="DockIds"/>) and puts it at its edge of the main layout.</summary>
    private IToolDock CreateHomeDock(string id)
    {
        var dock = NewToolDock(id, null);
        switch (id)
        {
            case DockIds.Right or DockIds.StatusWindow:
                InsertBesideMain(dock);
                break;
            case var bar when DockIds.IsButtonBar(bar):
                switch (EdgeOf(bar))
                {
                    case ButtonBarEdge.Bottom: InsertInCenter(dock, CenterPosition.AfterDocuments); break;
                    case ButtonBarEdge.Left: InsertBesideCenter(dock, before: true); break;
                    case ButtonBarEdge.Right: InsertBesideCenter(dock, before: false); break;
                    default: InsertInCenter(dock, CenterPosition.BeforeDocuments); break;
                }
                break;
            case DockIds.StatusStrip:
                InsertInCenter(dock, CenterPosition.AfterDocuments);
                break;
            case DockIds.Top:
                InsertInCenter(dock, CenterPosition.BeforeDocuments);
                break;
            default:
                InsertInCenter(dock, CenterPosition.End);
                break;
        }
        return dock;
    }

    private enum CenterPosition { BeforeDocuments, AfterDocuments, End }

    /// <summary>Right of everything: the main split becomes (or already is) side by side.</summary>
    private void InsertBesideMain(IToolDock dock)
    {
        var rootList = Root.VisibleDockables ??= Factory.CreateList<IDockable>();
        var top = rootList.OfType<IDock>().FirstOrDefault();
        if (top is IProportionalDock { Orientation: Orientation.Horizontal } main)
        {
            InsertChild(main, dock, main.VisibleDockables?.Count ?? 0);
            return;
        }
        var wrapper = NewSplit(DockIds.Main, Orientation.Horizontal);
        ReplaceChild(Root, top, wrapper);
        if (top is not null) Factory.AddDockable(wrapper, top);
        InsertChild(wrapper, dock, wrapper.VisibleDockables!.Count);
    }

    /// <summary>Above or below the output (the column the document dock is in).</summary>
    private void InsertInCenter(IToolDock dock, CenterPosition position)
    {
        if (FindMainDock(DockIds.Documents) is not IDocumentDock documents)
        {
            InsertBesideMain(dock);
            return;
        }
        if (documents.Owner is not IProportionalDock { Orientation: Orientation.Vertical } column)
        {
            column = NewSplit(DockIds.Center, Orientation.Vertical);
            column.Proportion = documents.Proportion;
            documents.Proportion = double.NaN;
            ReplaceChild(documents.Owner as IDock ?? Root, documents, column);
            Factory.AddDockable(column, documents);
        }
        var list = column.VisibleDockables!;
        var index = list.IndexOf(documents);
        InsertChild(column, dock, position switch
        {
            CenterPosition.BeforeDocuments => index,
            CenterPosition.AfterDocuments => index + 1,
            _ => list.Count,
        });
    }

    /// <summary>Left or right of the output's column (a vertical button bar), inside the main split.</summary>
    private void InsertBesideCenter(IToolDock dock, bool before)
    {
        if (FindMainDock(DockIds.Documents) is not IDocumentDock documents)
        {
            InsertBesideMain(dock);
            return;
        }
        IDock column = documents.Owner is IProportionalDock { Orientation: Orientation.Vertical } c ? c : documents;
        if (column.Owner is IProportionalDock { Orientation: Orientation.Horizontal } row)
        {
            var index = row.VisibleDockables!.IndexOf(column);
            InsertChild(row, dock, before ? index : index + 1);
            return;
        }
        var wrapper = NewSplit(DockIds.Main, Orientation.Horizontal);
        wrapper.Proportion = column.Proportion;
        column.Proportion = double.NaN;
        ReplaceChild(column.Owner as IDock ?? Root, column, wrapper);
        Factory.AddDockable(wrapper, column);
        InsertChild(wrapper, dock, before ? 0 : wrapper.VisibleDockables!.Count);
    }

    /// <summary>Inserts a dock into a split at <paramref name="index"/>, with a splitter between it and its neighbour.</summary>
    private void InsertChild(IProportionalDock split, IDock dock, int index)
    {
        var list = split.VisibleDockables ??= Factory.CreateList<IDockable>();
        index = Math.Clamp(index, 0, list.Count);
        ScaleSiblings(split, dock.Proportion);
        if (list.Count == 0)
        {
            Factory.AddDockable(split, dock);
            return;
        }
        if (index >= list.Count)
        {
            Factory.InsertDockable(split, Factory.CreateProportionalDockSplitter(), list.Count);
            Factory.InsertDockable(split, dock, list.Count);
        }
        else if (index == 0 || list[index - 1] is IProportionalDockSplitter)
        {
            Factory.InsertDockable(split, dock, index);
            Factory.InsertDockable(split, Factory.CreateProportionalDockSplitter(), index + 1);
        }
        else
        {
            Factory.InsertDockable(split, Factory.CreateProportionalDockSplitter(), index);
            Factory.InsertDockable(split, dock, index + 1);
        }
    }

    /// <summary>Makes room for a new dock taking <paramref name="share"/> of a split.</summary>
    private static void ScaleSiblings(IProportionalDock split, double share)
    {
        if (!double.IsFinite(share) || share <= 0 || share >= 1) return;
        foreach (var sibling in split.VisibleDockables ?? [])
            if (sibling is not IProportionalDockSplitter && double.IsFinite(sibling.Proportion))
                sibling.Proportion *= 1 - share;
    }

    private void ReplaceChild(IDock parent, IDockable? old, IDock replacement)
    {
        var list = parent.VisibleDockables ??= Factory.CreateList<IDockable>();
        var index = old is null ? -1 : list.IndexOf(old);
        if (index >= 0) list[index] = replacement;
        else list.Add(replacement);
        replacement.Owner = parent;
        replacement.Factory = Factory;
        if (ReferenceEquals(parent.ActiveDockable, old) || parent.ActiveDockable is null) parent.ActiveDockable = replacement;
        if (ReferenceEquals(parent.DefaultDockable, old)) parent.DefaultDockable = replacement;
    }

    private IProportionalDock NewSplit(string id, Orientation orientation)
    {
        var split = Factory.CreateProportionalDock();
        split.Id = id;
        split.Title = id;
        split.Orientation = orientation;
        split.VisibleDockables = Factory.CreateList<IDockable>();
        split.Factory = Factory;
        return split;
    }

    /// <summary>A tool dock; the home docks (<see cref="DockIds"/>) get their edge, share and, for the strips, size limits.</summary>
    private IToolDock NewToolDock(string? id, string? alignment)
    {
        var dock = Factory.CreateToolDock();
        dock.Id = id ?? "";
        dock.Title = id ?? "";
        dock.VisibleDockables = Factory.CreateList<IDockable>();
        dock.IsCollapsable = true;
        dock.Factory = Factory;
        switch (id)
        {
            case DockIds.Right:
                dock.Alignment = Alignment.Right;
                dock.Proportion = 0.32;
                break;
            case DockIds.Bottom:
                dock.Alignment = Alignment.Bottom;
                dock.Proportion = 0.28;
                break;
            case DockIds.Top:
                dock.Alignment = Alignment.Top;
                dock.Proportion = 0.4;
                break;
            case DockIds.StatusStrip:
                dock.Alignment = Alignment.Bottom;
                dock.Proportion = 0.05;
                dock.MinHeight = 28;
                dock.MaxHeight = 120;
                dock.GripMode = GripMode.AutoHide;
                break;
            case DockIds.StatusWindow:
                dock.Alignment = Alignment.Right;
                dock.Proportion = 0.2;
                dock.MinWidth = 120;
                break;
            case var bar when DockIds.IsButtonBar(bar):
                var edge = EdgeOf(bar!);
                dock.GripMode = GripMode.AutoHide;
                if (edge is ButtonBarEdge.Left or ButtonBarEdge.Right)
                {
                    dock.Alignment = edge == ButtonBarEdge.Left ? Alignment.Left : Alignment.Right;
                    dock.Proportion = 0.08;
                    dock.MinWidth = 44;
                    dock.MaxWidth = 280;
                }
                else
                {
                    dock.Alignment = edge == ButtonBarEdge.Bottom ? Alignment.Bottom : Alignment.Top;
                    dock.Proportion = 0.06;
                    dock.MinHeight = 36;
                    dock.MaxHeight = 160;
                }
                break;
            default:
                dock.Alignment = Alignment.Bottom;
                break;
        }
        if (alignment is not null) dock.Alignment = ParseAlignment(alignment);
        return dock;
    }

    private static WindowBounds DefaultFloatBounds(SessionTool tool) => tool.Kind switch
    {
        ToolKind.Map => new WindowBounds { Width = 640, Height = 520 },
        ToolKind.Debugger => new WindowBounds { Width = 760, Height = 460 },
        ToolKind.RoomPane => new WindowBounds { Width = 440, Height = 360 },
        ToolKind.Claude => new WindowBounds { Width = 460, Height = 640 },
        ToolKind.Editor => new WindowBounds { Width = 1180, Height = 780 }, // cMUD's editor window
        ToolKind.StatusStrip or ToolKind.ButtonBar => new WindowBounds { Width = 520, Height = 90 },
        ToolKind.StatusWindow => new WindowBounds { Width = 260, Height = 300 },
        _ => new WindowBounds { Width = 520, Height = 320 },
    };

    private static WindowBounds BoundsOf(IDockWindow window) =>
        new()
        {
            X = window.X, Y = window.Y, Width = window.Width, Height = window.Height, StayOnTop = window.Topmost,
            Opacity = window is SessionDockWindow { Opacity: < 1 } transparent ? transparent.Opacity : null,
        };

    private string WindowTitleFor(IDockable dockable)
    {
        var name = dockable is SessionTool tool ? tool.MenuTitle : dockable.Title;
        var session = _session.WindowName.Length > 0 ? _session.WindowName : _session.SessionName;
        return $"{name} — {session}";
    }

    // ------------------------------------------------------------------ building from a LayoutState

    private LayoutState DefaultState(bool mapOpen)
    {
        var barOnTop = ButtonBar.Bar.Edge == ButtonBarEdge.Top;
        var center = new LayoutNode
        {
            Type = LayoutNode.SplitType,
            Id = DockIds.Center,
            Orientation = "vertical",
            Proportion = mapOpen ? 0.68 : null,
            Children =
            [
                new LayoutNode { Type = LayoutNode.DocumentsType, Id = DockIds.Documents, Items = [new LayoutItem { Id = ToolIds.Output }] },
                new LayoutNode { Id = DockIds.StatusStrip, Items = [new LayoutItem { Id = ToolIds.StatusStrip }] },
            ],
        };
        // Bar 1 above the output by default; on another edge it is placed when it first has buttons.
        if (barOnTop) center.Children!.Insert(0, new LayoutNode { Id = DockIds.ButtonBar, Items = [new LayoutItem { Id = ToolIds.ButtonBar }] });
        var main = new LayoutNode { Type = LayoutNode.SplitType, Id = DockIds.Main, Orientation = "horizontal", Children = [center] };
        if (mapOpen) main.Children.Add(new LayoutNode { Id = DockIds.Right, Proportion = 0.32, Items = [new LayoutItem { Id = ToolIds.Map }] });
        return new LayoutState { Root = main };
    }

    /// <summary>Builds a root dock from a saved layout; tools it does not name stay closed.</summary>
    private IRootDock Build(LayoutState state)
    {
        var used = new HashSet<IDockable>();
        var pins = new List<SessionTool>();
        var root = NewRoot();
        if (state.Root is { } node && BuildNode(node, used, pins) is { } top)
        {
            root.VisibleDockables!.Add(top);
            root.ActiveDockable = top;
            root.DefaultDockable = top;
        }
        // Without its document dock the layout is unusable: fall back to the default one.
        if (!Contains(root, Output))
        {
            used.Clear();
            pins.Clear();
            root = NewRoot();
            var fallback = BuildNode(DefaultState(_defaultMapOpen).Root!, used, pins)!;
            root.VisibleDockables!.Add(fallback);
            root.ActiveDockable = fallback;
            root.DefaultDockable = fallback;
        }
        foreach (var saved in state.Windows)
        {
            if (saved.Root is null || BuildNode(saved.Root, used, pins) is not { } content) continue;
            var windowRoot = NewRoot();
            windowRoot.VisibleDockables!.Add(content);
            windowRoot.ActiveDockable = content;
            windowRoot.DefaultDockable = content;
            var window = Factory.CreateDockWindow();
            window.Id = nameof(IDockWindow);
            window.Title = FirstTool(windowRoot) is { } first ? WindowTitleFor(first) : "azMUD";
            var size = saved.Bounds.HasSize ? saved.Bounds : new WindowBounds { Width = 520, Height = 360 };
            window.X = saved.Bounds.HasPosition ? saved.Bounds.X : double.NaN;
            window.Y = saved.Bounds.HasPosition ? saved.Bounds.Y : double.NaN;
            window.Width = size.Width;
            window.Height = size.Height;
            window.WindowState = saved.State == "maximized" ? DockWindowState.Maximized : DockWindowState.Normal;
            window.Topmost = saved.Bounds.StayOnTop;
            if (window is SessionDockWindow sessionWindow) sessionWindow.Opacity = saved.Bounds.Opacity ?? 1;
            window.Layout = windowRoot;
            windowRoot.Window = window;
            root.Windows!.Add(window);
        }
        _suppress++;
        try
        {
            Factory.InitLayout(root);
            foreach (var tool in pins) Factory.PinDockable(tool);
        }
        finally { _suppress--; }
        return root;
    }

    private IRootDock NewRoot()
    {
        var root = Factory.CreateRootDock();
        root.Id = "root";
        root.Title = "root";
        root.IsCollapsable = false;
        root.VisibleDockables = Factory.CreateList<IDockable>();
        root.Windows = Factory.CreateList<IDockWindow>();
        return root;
    }

    private IDock? BuildNode(LayoutNode node, HashSet<IDockable> used, List<SessionTool> pins)
    {
        switch (node.Type)
        {
            case LayoutNode.SplitType:
            {
                var children = (node.Children ?? []).Select(c => BuildNode(c, used, pins)).OfType<IDock>().ToList();
                if (children.Count == 0) return null;
                var split = NewSplit(node.Id ?? "", node.Orientation == "vertical" ? Orientation.Vertical : Orientation.Horizontal);
                split.Proportion = node.Proportion ?? double.NaN;
                for (var i = 0; i < children.Count; i++)
                {
                    if (i > 0) split.VisibleDockables!.Add(Factory.CreateProportionalDockSplitter());
                    split.VisibleDockables!.Add(children[i]);
                }
                split.ActiveDockable = children[0];
                return split;
            }
            case LayoutNode.DocumentsType:
            {
                var documents = Factory.CreateDocumentDock();
                documents.Id = DockIds.Documents;
                documents.Title = "Documents";
                documents.IsCollapsable = false;
                documents.CanCreateDocument = false;
                documents.CanCloseLastDockable = false;
                documents.Proportion = node.Proportion ?? double.NaN;
                documents.VisibleDockables = Factory.CreateList<IDockable>();
                if (used.Add(Output)) documents.VisibleDockables.Add(Output);
                foreach (var item in node.Items ?? [])
                    if (FindTool(item.Id) is { } tool && HasContent(tool) && used.Add(tool)) documents.VisibleDockables.Add(tool);
                documents.ActiveDockable = documents.VisibleDockables.FirstOrDefault(d => d.Id == node.Active) ?? Output;
                return documents;
            }
            default:
            {
                var dock = NewToolDock(node.Id, node.Alignment);
                if (node.Proportion is { } proportion) dock.Proportion = proportion;
                foreach (var item in node.Items ?? [])
                {
                    if (FindTool(item.Id) is not { } tool || !HasContent(tool) || !used.Add(tool)) continue;
                    dock.VisibleDockables!.Add(tool);
                    if (item.Pinned is not null) pins.Add(tool);
                }
                if (dock.VisibleDockables!.Count == 0) return null;
                dock.ActiveDockable = dock.VisibleDockables.FirstOrDefault(d => d.Id == node.Active && !pins.Contains(d as SessionTool ?? Map))
                                      ?? dock.VisibleDockables.FirstOrDefault(d => d is not SessionTool t || !pins.Contains(t))
                                      ?? dock.VisibleDockables[0];
                return dock;
            }
        }
    }

    /// <summary>Replaces the layout: the old floating windows close first (their tools move to the new layout).</summary>
    private void ApplyRoot(Func<IRootDock> build)
    {
        _hidden.Clear();
        _suppress++;
        try
        {
            foreach (var window in Root.Windows?.ToList() ?? []) Factory.RemoveWindow(window);
        }
        finally { _suppress--; }
        Root = build();
    }

    // ------------------------------------------------------------------ capturing a LayoutState

    /// <summary>Tools not in their dock's list that belong to it: pinned ones (auto-hidden at an edge) and hidden ones.</summary>
    private static Dictionary<IDockable, List<LayoutItem>> ExtrasByDock(IRootDock root)
    {
        var extras = new Dictionary<IDockable, List<LayoutItem>>();
        void Add(IEnumerable<IDockable>? list, string? side)
        {
            foreach (var d in list ?? [])
                if (d is SessionTool tool && (tool.OriginalOwner ?? tool.Owner) is { } owner)
                {
                    if (!extras.TryGetValue(owner, out var items)) extras[owner] = items = [];
                    var item = Item(tool);
                    item.Pinned = side;
                    items.Add(item);
                }
        }
        Add(root.LeftPinnedDockables, "left");
        Add(root.RightPinnedDockables, "right");
        Add(root.TopPinnedDockables, "top");
        Add(root.BottomPinnedDockables, "bottom");
        Add(root.HiddenDockables, null);
        return extras;
    }

    private static LayoutNode? CaptureNode(IDockable dockable, Dictionary<IDockable, List<LayoutItem>> extras)
    {
        double? Share(IDockable d) => double.IsFinite(d.Proportion) ? Math.Round(d.Proportion, 4) : null;
        switch (dockable)
        {
            case IProportionalDock split:
            {
                var children = (split.VisibleDockables ?? []).Where(d => d is not IProportionalDockSplitter)
                    .Select(d => CaptureNode(d, extras)).OfType<LayoutNode>().ToList();
                if (children.Count == 0) return null;
                return new LayoutNode
                {
                    Type = LayoutNode.SplitType,
                    Id = NullIfEmpty(split.Id),
                    Orientation = split.Orientation == Orientation.Vertical ? "vertical" : "horizontal",
                    Proportion = Share(split),
                    Children = children,
                };
            }
            case IDocumentDock documents:
            {
                var items = (documents.VisibleDockables ?? []).Where(d => d is OutputDocument or SessionTool)
                    .Select(d => d is SessionTool t ? Item(t) : new LayoutItem { Id = d.Id }).ToList();
                return new LayoutNode
                {
                    Type = LayoutNode.DocumentsType,
                    Id = DockIds.Documents,
                    Proportion = Share(documents),
                    Items = items,
                    Active = documents.ActiveDockable?.Id,
                };
            }
            case IToolDock tools:
            {
                var items = (tools.VisibleDockables ?? []).OfType<SessionTool>().Select(Item).ToList();
                if (extras.TryGetValue(tools, out var more)) items.AddRange(more.Where(m => items.All(i => i.Id != m.Id)));
                if (items.Count == 0) return null;
                return new LayoutNode
                {
                    Type = LayoutNode.ToolsType,
                    Id = NullIfEmpty(tools.Id),
                    Alignment = tools.Alignment.ToString().ToLowerInvariant(),
                    Proportion = Share(tools),
                    Items = items,
                    Active = tools.ActiveDockable?.Id,
                };
            }
            default:
                return null;
        }
    }

    private static LayoutItem Item(SessionTool tool) =>
        new() { Id = tool.Id, Name = tool is NamedWindowTool window ? window.Window.Name : null };

    private static string? NullIfEmpty(string? s) => string.IsNullOrEmpty(s) ? null : s;

    private static Alignment ParseAlignment(string value) => value.ToLowerInvariant() switch
    {
        "left" => Alignment.Left,
        "right" => Alignment.Right,
        "top" => Alignment.Top,
        _ => Alignment.Bottom,
    };

    private static IEnumerable<LayoutItem> AllItems(LayoutState state)
    {
        IEnumerable<LayoutItem> Walk(LayoutNode? node) => node is null ? []
            : (node.Items ?? []).Concat((node.Children ?? []).SelectMany(Walk));
        return Walk(state.Root).Concat(state.Windows.SelectMany(w => Walk(w.Root)));
    }

    private static bool Contains(LayoutNode node, string id) =>
        (node.Items?.Any(i => i.Id == id) ?? false) || (node.Children?.Any(c => Contains(c, id)) ?? false);

    // ------------------------------------------------------------------ finding things

    /// <summary>Where a dockable is: its dock, its floating window (null in the main window), pinned or hidden.</summary>
    private sealed record Location(IRootDock Root, IDock? Dock, IDockWindow? Window, bool Pinned, bool Hidden);

    private Location? Locate(IDockable target)
    {
        if (Locate(Root, null, target) is { } main) return main;
        foreach (var window in Root.Windows ?? [])
            if (window.Layout is { } layout && Locate(layout, window, target) is { } found)
                return found;
        return null;
    }

    private static Location? Locate(IRootDock root, IDockWindow? window, IDockable target)
    {
        if (root.HiddenDockables?.Contains(target) == true) return new Location(root, target.OriginalOwner as IDock, window, false, true);
        foreach (var pinned in new[] { root.LeftPinnedDockables, root.RightPinnedDockables, root.TopPinnedDockables, root.BottomPinnedDockables })
            if (pinned?.Contains(target) == true)
                return new Location(root, (target.OriginalOwner ?? target.Owner) as IDock, window, true, false);
        var dock = FindOwner(root, target);
        return dock is null ? null : new Location(root, dock, window, false, false);
    }

    private static IDock? FindOwner(IDock dock, IDockable target)
    {
        foreach (var child in dock.VisibleDockables ?? [])
        {
            if (ReferenceEquals(child, target)) return dock;
            if (child is IDock sub && FindOwner(sub, target) is { } found) return found;
        }
        return null;
    }

    private static bool Contains(IDock dock, IDockable target) => ReferenceEquals(dock, target) || FindOwner(dock, target) is not null;

    /// <summary>A dock of the main window (not a floating one) by id.</summary>
    private IDockable? FindMainDock(string id)
    {
        IDockable? Find(IDock dock)
        {
            foreach (var child in dock.VisibleDockables ?? [])
            {
                if (child is IDock sub)
                {
                    if (sub.Id == id) return sub;
                    if (Find(sub) is { } found) return found;
                }
            }
            return null;
        }
        return Find(Root);
    }

    private static SessionTool? FirstTool(IDock? dock)
    {
        foreach (var child in dock?.VisibleDockables ?? [])
        {
            if (child is SessionTool tool) return tool;
            if (child is IDock sub && FirstTool(sub) is { } found) return found;
        }
        return null;
    }
}
