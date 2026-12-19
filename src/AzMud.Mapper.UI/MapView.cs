using AzMud.Mapper.Model;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.GestureRecognizers;
using Avalonia.Media;

namespace AzMud.Mapper.UI;

/// <summary>Event data for room interactions on a <see cref="MapView"/>.</summary>
public sealed class MapRoomEventArgs(MapRoom room, Point position, KeyModifiers modifiers) : EventArgs
{
    public MapRoom Room { get; } = room;

    /// <summary>Pointer position in view coordinates (for placing a context menu).</summary>
    public Point Position { get; } = position;

    public KeyModifiers Modifiers { get; } = modifiers;
}

/// <summary>Event data for a right-click on the map (room may be null for empty space).</summary>
public sealed class MapContextEventArgs(MapRoom? room, Point position, Point mapPosition) : EventArgs
{
    public MapRoom? Room { get; } = room;
    public Point Position { get; } = position;

    /// <summary>Map coordinates under the pointer (for "add room here").</summary>
    public Point MapPosition { get; } = mapPosition;

    /// <summary>The link under the pointer (when no room is), or null.</summary>
    public MapExit? Exit { get; init; }

    /// <summary>The label under the pointer (when no room is), or null.</summary>
    public MapLabel? Label { get; init; }

    /// <summary>The bend handle under the pointer: its index in <see cref="Exit"/>'s <see cref="MapExit.Bends"/>, or null.</summary>
    public int? BendIndex { get; init; }
}

/// <summary>A label should be edited (double-click in edit mode) or added (the text tool): the App asks for the text.</summary>
public sealed class MapLabelEventArgs(MapLabel? label, Point mapPosition) : EventArgs
{
    /// <summary>The label to edit, or null to add one at <see cref="MapPosition"/>.</summary>
    public MapLabel? Label { get; } = label;

    public Point MapPosition { get; } = mapPosition;
}

/// <summary>
/// An Avalonia control that draws a cMUD map (one zone and level of a <see cref="MapViewModel"/>) the way cMUD does,
/// with pan (drag), zoom (wheel / pinch / trackpad magnify), level switching (PageUp/PageDown), hover tooltips,
/// selection, double-click to walk and right-click for a context menu. In edit mode (<see cref="MapViewModel.EditMode"/>)
/// it edits like cMUD's map mode: drag rooms (snapped to the grid, the whole selection moves), drag from a room edge to
/// another room to link them, drag labels, rubber-band selection on empty space, the Add Room / Text tools, Delete to
/// delete the selection and Cmd+Z / Shift+Cmd+Z (Ctrl+Z / Ctrl+Y) to undo and redo. Selected links show handles: drag
/// a bend to move it, double-click a link to add a bend, drag an end of the link onto another room to reconnect it.
/// </summary>
public sealed class MapView : Control
{
    public static readonly StyledProperty<MapViewModel?> ViewModelProperty =
        AvaloniaProperty.Register<MapView, MapViewModel?>(nameof(ViewModel));

    /// <summary>Allow dragging rooms outside edit mode (needs <see cref="MapViewModel.Editor"/>); edit mode always allows it.</summary>
    public static readonly StyledProperty<bool> AllowRoomDragProperty =
        AvaloniaProperty.Register<MapView, bool>(nameof(AllowRoomDrag));

    private enum Drag
    {
        None,
        Pan,
        MoveRooms,
        MoveLabels,
        Link,
        Select,
        Click,
        MoveBend,
        MoveLinkEnd,
    }

    private readonly MapRenderer _renderer = new();
    private Point? _pressAt;
    private Point _pressMap;
    private Point _lastPointer;
    private bool _dragging;
    private Drag _drag;
    private MapRoom? _pressRoom;
    private MapLabel? _pressLabel;
    private LinkVisual? _pressLink;
    private int _pressBend;
    private bool _pressAtTarget;
    private MapDir _linkDir;
    private Vector _anchorOffset;
    private bool _toggleOnRelease;
    private KeyModifiers _pressModifiers;
    private double _pinchStartScale;

    // Touch: the fingers down now (where each is), and the one a drag (pan) follows. Two fingers pinch: the map zooms
    // with the distance between them and pans with their midpoint. Followed here from the fingers themselves (the
    // pinch gesture recogniser does not reach the map on iOS), and a second finger ends any one-finger drag.
    private readonly Dictionary<int, Point> _touches = new();
    private IPointer? _dragPointer;
    private double _pinchDistance, _pinchScale;
    private Point _pinchMid;

    static MapView()
    {
        ClipToBoundsProperty.OverrideDefaultValue<MapView>(true);
        FocusableProperty.OverrideDefaultValue<MapView>(true);
        AffectsRender<MapView>(ViewModelProperty);
    }

    public MapView()
    {
        AddHandler(PointerTouchPadGestureMagnifyEvent, OnMagnify);
    }

    public MapViewModel? ViewModel
    {
        get => GetValue(ViewModelProperty);
        set => SetValue(ViewModelProperty, value);
    }

    public bool AllowRoomDrag
    {
        get => GetValue(AllowRoomDragProperty);
        set => SetValue(AllowRoomDragProperty, value);
    }

    /// <summary>A room was clicked (selected).</summary>
    public event EventHandler<MapRoomEventArgs>? RoomClicked;

    /// <summary>A room was double-clicked outside edit mode: the App should walk there (cMUD's double-click speedwalk).</summary>
    public event EventHandler<MapRoomEventArgs>? WalkToRequested;

    /// <summary>A room was double-clicked in edit mode: the App shows its properties.</summary>
    public event EventHandler<MapRoomEventArgs>? RoomEditRequested;

    /// <summary>A label should be edited or added (edit mode): the App asks for the text and applies it.</summary>
    public event EventHandler<MapLabelEventArgs>? LabelEditRequested;

    /// <summary>Right-click: show a context menu.</summary>
    public event EventHandler<MapContextEventArgs>? MapContextRequested;

    /// <summary>A zone-link stub was double-clicked; the view switched to that zone.</summary>
    public event EventHandler<int>? ZoneLinkActivated;

    /// <summary>A room was dragged to a new position (map units, snapped to the zone grid) and moved through the editor.</summary>
    public event EventHandler<(MapRoom Room, int X, int Y)>? RoomDragged;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == BoundsProperty && ViewModel is { } shown) shown.ViewportSize = Bounds.Size;
        if (change.Property != ViewModelProperty) return;
        if (change.OldValue is MapViewModel old) old.Invalidated -= OnInvalidated;
        if (change.NewValue is MapViewModel vm)
        {
            vm.Invalidated += OnInvalidated;
            vm.ViewportSize = Bounds.Size;
        }
    }

    private void OnInvalidated(object? sender, EventArgs e) => InvalidateVisual();

    public override void Render(DrawingContext context)
    {
        var size = Bounds.Size;
        var state = ViewModel?.State(size);
        if (state is null)
        {
            context.FillRectangle(new SolidColorBrush(ViewModel?.Settings.Background ?? Colors.White), new Rect(size));
            return;
        }
        _renderer.Render(context, state, size);
    }

    private bool Editing => ViewModel is { EditMode: true, CanEdit: true };

    private Point ToMap(Point p) => ViewModel?.State(Bounds.Size) is { } s ? MapRenderer.ToMap(p, s, Bounds.Size) : default;

    // ------------------------------------------------------------------ pointer

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
        var vm = ViewModel;
        if (vm is null) return;
        if (e.Pointer.Type == PointerType.Touch)
        {
            _touches[e.Pointer.Id] = e.GetPosition(this);
            if (_touches.Count > 1)
            {
                // A pinch: the one-finger drag stops, and both fingers are followed from here.
                if (_pressAt is not null) ResetDrag();
                _dragPointer = null;
                e.Pointer.Capture(this);
                StartPinch(vm);
                e.Handled = true;
                return;
            }
        }
        _dragPointer = e.Pointer;
        var p = e.GetPosition(this);
        var point = e.GetCurrentPoint(this);
        var size = Bounds.Size;
        var room = vm.HitTestRoom(p, size);
        var shift = (e.KeyModifiers & KeyModifiers.Shift) != 0;

        if (point.Properties.IsRightButtonPressed)
        {
            var bend = room is null && Editing ? vm.HitTestBend(p, size) : null;
            var exit = bend?.Link.Exit ?? (room is null ? vm.HitTestLink(p, size)?.Exit : null);
            var label = room is null && exit is null ? vm.HitTestLabel(p, size) : null;
            MapContextRequested?.Invoke(this, new MapContextEventArgs(room, p, ToMap(p)) { Exit = exit, Label = label, BendIndex = bend?.Index });
            e.Handled = true;
            return;
        }
        if (!point.Properties.IsLeftButtonPressed && !point.Properties.IsMiddleButtonPressed) return;
        var left = point.Properties.IsLeftButtonPressed;

        if (e.ClickCount >= 2 && left)
        {
            if (Editing)
            {
                var label = room is null ? vm.HitTestLabel(p, size) : null;
                var link = room is null && label is null ? vm.HitTestLink(p, size) : null;
                // A room walks in Map mode too (cMUD's "Allow speedwalking in Map mode", on by default); the room you
                // are in, or with Speedwalk when double-click off, opens its properties.
                if (room is not null && vm.WalkOnDoubleClick && room.Id != vm.CurrentRoomId)
                    WalkToRequested?.Invoke(this, new MapRoomEventArgs(room, p, e.KeyModifiers));
                else if (room is not null) RoomEditRequested?.Invoke(this, new MapRoomEventArgs(room, p, e.KeyModifiers));
                else if (label is not null) LabelEditRequested?.Invoke(this, new MapLabelEventArgs(label, ToMap(p)));
                else if (link is { IsStub: false } && vm.HitTestBend(p, size) is null) vm.AddBendAt(link.Exit.Id, ToMap(p)); // cMUD: Add Bend
                else if (vm.Tool != MapEditTool.AddLabel && link is null) vm.CreateRoomAt(ToMap(p));
            }
            else if (room is not null)
            {
                if (vm.WalkOnDoubleClick) WalkToRequested?.Invoke(this, new MapRoomEventArgs(room, p, e.KeyModifiers));
            }
            else if (vm.HitTestZoneLink(p, size) is { TargetZoneId: { } zone })
            {
                vm.ShowZone(zone);
                ZoneLinkActivated?.Invoke(this, zone);
            }
            ResetDrag();
            e.Handled = true;
            return;
        }

        _pressAt = p;
        _pressMap = ToMap(p);
        _lastPointer = p;
        _dragging = false;
        _pressRoom = null;
        _pressLabel = null;
        _pressLink = null;
        _toggleOnRelease = false;
        _pressModifiers = e.KeyModifiers;
        _drag = Drag.Pan;

        if (left && Editing)
        {
            if (vm.HitTestBend(p, size) is { } bend)
            {
                _drag = Drag.MoveBend;
                _pressLink = bend.Link;
                _pressBend = bend.Index;
                vm.SelectBend(bend.Link.Exit.Id, bend.Index);
            }
            // cMUD: dragging a stub links it to the room it is dropped on; dragging a room always moves it. (azMUD's own:
            // Alt-drag from a room's edge links in that direction, where there is no stub to drag.)
            else if (room is null && vm.HitTestLink(p, size) is { IsStub: true } stub &&
                     vm.Database?.GetRoom(stub.Exit.FromId) is { } stubRoom)
            {
                _drag = Drag.Link;
                _pressRoom = stubRoom;
                _linkDir = stub.Exit.Direction;
            }
            else if (vm.HitTestLinkEnd(p, size) is { } end)
            {
                _drag = Drag.MoveLinkEnd;
                _pressLink = end.Link;
                _pressAtTarget = end.AtTarget;
            }
            else if ((e.KeyModifiers & KeyModifiers.Alt) != 0 && vm.HitTestRoomEdge(p, size) is { } edge)
            {
                _drag = Drag.Link;
                _pressRoom = edge.Room;
                _linkDir = edge.Direction;
            }
            else if (room is not null)
            {
                _drag = Drag.MoveRooms;
                _pressRoom = room;
                if (shift) _toggleOnRelease = true;
                else if (!vm.SelectedRoomIds.Contains(room.Id)) vm.Select(room.Id);
                _anchorOffset = new Vector(room.X - _pressMap.X, room.Y - _pressMap.Y);
            }
            else if (vm.HitTestLabel(p, size) is { } label)
            {
                _drag = Drag.MoveLabels;
                _pressLabel = label;
                if (shift) vm.SelectLabel(label.Id, toggle: true);
                else if (!vm.SelectedLabelIds.Contains(label.Id)) vm.SelectLabel(label.Id);
            }
            else if (vm.HitTestLink(p, size) is { } link)
            {
                vm.SelectExit(link.Exit.Id, toggle: shift);
                _drag = Drag.Click;
            }
            // Empty space: a selection box, or (Drag to Select rooms off, cMUD's DragSelect) the map scrolls.
            else _drag = vm.Tool != MapEditTool.Select ? Drag.Click : vm.DragSelect ? Drag.Select : Drag.Pan;
        }
        else if (left && AllowRoomDrag && vm.Editor is not null && room is not null)
        {
            _drag = Drag.MoveRooms;
            _pressRoom = room;
            _anchorOffset = new Vector(room.X - _pressMap.X, room.Y - _pressMap.Y);
        }
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var vm = ViewModel;
        if (vm is null) return;
        var p = e.GetPosition(this);
        if (e.Pointer.Type == PointerType.Touch && _touches.ContainsKey(e.Pointer.Id))
        {
            _touches[e.Pointer.Id] = p;
            if (_touches.Count > 1)
            {
                PinchZoom(vm);
                e.Handled = true;
                return;
            }
        }
        if (_touches.Count > 1 || _pressAt is not null && !ReferenceEquals(e.Pointer, _dragPointer)) return;
        if (_pressAt is { } start)
        {
            if (!_dragging && Math.Abs(p.X - start.X) + Math.Abs(p.Y - start.Y) > 4) _dragging = true;
            if (_dragging) DragTo(vm, p);
            _lastPointer = p;
            return;
        }
        var room = vm.HitTestRoom(p, Bounds.Size);
        var id = room?.Id ?? -1;
        if (id != vm.HoverRoomId)
        {
            vm.HoverRoomId = id;
            ToolTip.SetTip(this, room is null ? null : vm.RoomHint?.Invoke(room) ?? Describe(room, vm.Database));
        }
        vm.HoverExitId = Editing && room is null ? vm.HitTestLink(p, Bounds.Size)?.Exit.Id ?? -1 : -1;
    }

    private void DragTo(MapViewModel vm, Point p)
    {
        var map = ToMap(p);
        switch (_drag)
        {
            case Drag.Pan:
                vm.PanBy(new Vector(p.X - _lastPointer.X, p.Y - _lastPointer.Y));
                break;
            case Drag.MoveRooms when _pressRoom is { } anchor:
            {
                var offset = vm.SnappedOffset(anchor, map + _anchorOffset);
                var (rooms, labels) = vm.DragSet(anchor.Id);
                vm.Interaction = new MapInteraction { DragOffset = offset, DraggedRoomIds = rooms, DraggedLabelIds = labels };
                break;
            }
            case Drag.MoveLabels:
            {
                var offset = new Vector(Math.Round(map.X - _pressMap.X), Math.Round(map.Y - _pressMap.Y));
                vm.Interaction = new MapInteraction { DragOffset = offset, DraggedLabelIds = vm.SelectedLabelIds.ToList() };
                break;
            }
            case Drag.Link when _pressRoom is { } from && vm.Geometry?.GetRoom(from.Id) is { } fromVisual:
            {
                var start = ZoneGeometry.Edge(fromVisual.Bounds, _linkDir);
                vm.Interaction = new MapInteraction { LinkPreview = (start, map) };
                vm.HoverRoomId = vm.HitTestRoom(p, Bounds.Size)?.Id ?? -1;
                break;
            }
            case Drag.Select:
                vm.Interaction = new MapInteraction { SelectionBox = new Rect(_pressMap, map).Normalize() };
                break;
            case Drag.MoveBend when _pressLink is { } link && _pressBend + 1 < link.Points.Length - 1:
            {
                var (x, y) = vm.SnapBend(map);
                var path = link.Points.ToArray();
                path[_pressBend + 1] = new Point(x, y);
                vm.Interaction = new MapInteraction { LinkPath = path };
                break;
            }
            case Drag.MoveLinkEnd when _pressLink is { } link:
            {
                var path = link.Points.ToArray();
                path[_pressAtTarget ? ^1 : 0] = map;
                vm.Interaction = new MapInteraction { LinkPath = path };
                vm.HoverRoomId = vm.HitTestRoom(p, Bounds.Size)?.Id ?? -1;
                break;
            }
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (e.Pointer.Type == PointerType.Touch)
        {
            _touches.Remove(e.Pointer.Id);
            // Two fingers left of three: go on pinching with them.
            if (_touches.Count > 1 && ViewModel is { } pinching) StartPinch(pinching);
        }
        if (!ReferenceEquals(e.Pointer, _dragPointer))
        {
            // A finger of a pinch lifting: nothing to click or drop.
            e.Pointer.Capture(null);
            return;
        }
        _dragPointer = null;
        var vm = ViewModel;
        var p = e.GetPosition(this);
        if (vm is not null && _pressAt is not null)
        {
            if (!_dragging && e.InitialPressMouseButton == MouseButton.Left) Click(vm, p, e.KeyModifiers);
            else if (_dragging) Drop(vm, p);
        }
        ResetDrag();
        e.Pointer.Capture(null);
    }

    private void Click(MapViewModel vm, Point p, KeyModifiers modifiers)
    {
        var shift = (modifiers & KeyModifiers.Shift) != 0;
        if (!Editing)
        {
            var room = vm.HitTestRoom(p, Bounds.Size);
            vm.Select(room?.Id ?? -1, toggle: shift);
            if (room is not null) RoomClicked?.Invoke(this, new MapRoomEventArgs(room, p, modifiers));
            return;
        }
        switch (_drag)
        {
            case Drag.MoveRooms or Drag.Link when _pressRoom is { } room:
                if (_toggleOnRelease) vm.Select(room.Id, toggle: true);
                else if (vm.SelectedRoomIds.Count > 1 || vm.SelectedExitIds.Count + vm.SelectedLabelIds.Count > 0) vm.Select(room.Id);
                else if (!vm.SelectedRoomIds.Contains(room.Id)) vm.Select(room.Id);
                RoomClicked?.Invoke(this, new MapRoomEventArgs(room, p, modifiers));
                break;
            case Drag.Select or Drag.Click when vm.Tool == MapEditTool.AddRoom && vm.HitTestLink(p, Bounds.Size) is null:
                vm.CreateRoomAt(ToMap(p));
                break;
            case Drag.Click when vm.Tool == MapEditTool.AddLabel:
                LabelEditRequested?.Invoke(this, new MapLabelEventArgs(null, ToMap(p)));
                break;
            case Drag.Select or Drag.Pan:
                if (!shift) vm.ClearSelection();
                break;
        }
    }

    private void Drop(MapViewModel vm, Point p)
    {
        var map = ToMap(p);
        switch (_drag)
        {
            case Drag.MoveRooms when _pressRoom is { } anchor:
            {
                var offset = vm.DragRoom(anchor.Id, map + _anchorOffset);
                if (offset != default) RoomDragged?.Invoke(this, (anchor, anchor.X, anchor.Y));
                break;
            }
            case Drag.MoveLabels:
                vm.MoveBy([], vm.SelectedLabelIds.ToList(), (int)Math.Round(map.X - _pressMap.X), (int)Math.Round(map.Y - _pressMap.Y));
                break;
            case Drag.Link when _pressRoom is { } from:
                if (vm.HitTestRoom(p, Bounds.Size) is { } to && to.Id != from.Id &&
                    vm.Geometry is { } g && g.GetRoom(to.Id) is { } toVisual && g.GetRoom(from.Id) is { } fromVisual)
                {
                    // The far end: the edge the drag ended on, or the side facing the start of the link.
                    var start = ZoneGeometry.Edge(fromVisual.Bounds, _linkDir);
                    var arrival = vm.HitTestRoomEdge(p, Bounds.Size) is { } edge && edge.Room.Id == to.Id
                        ? edge.Direction
                        : MapViewModel.DirectionFromVector(start.X - toVisual.Bounds.Center.X, start.Y - toVisual.Bounds.Center.Y);
                    vm.LinkRooms(from.Id, _linkDir, to.Id, arrival);
                }
                break;
            case Drag.Select:
                vm.SelectInRect(new Rect(_pressMap, map).Normalize(), add: (_pressModifiers & KeyModifiers.Shift) != 0);
                break;
            case Drag.MoveBend when _pressLink is { } link:
                vm.MoveBend(link.Exit.Id, _pressBend, map);
                break;
            case Drag.MoveLinkEnd when _pressLink is { } link:
                // Dropped on a room: that end of the link moves there. Dropped on empty space: nothing changes.
                if (vm.HitTestRoom(p, Bounds.Size) is { } target) vm.MoveLinkEndTo(link.Exit.Id, _pressAtTarget, target.Id, map);
                break;
        }
    }

    private void ResetDrag()
    {
        _pressAt = null;
        _dragging = false;
        _drag = Drag.None;
        _pressRoom = null;
        _pressLabel = null;
        _pressLink = null;
        if (ViewModel is { Interaction: not null } vm) vm.Interaction = null;
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        if (e.Pointer.Type == PointerType.Touch) _touches.Remove(e.Pointer.Id);
        if (ReferenceEquals(e.Pointer, _dragPointer)) _dragPointer = null;
        if (_pressAt is not null) ResetDrag();
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (ViewModel is { } vm && _pressAt is null)
        {
            vm.HoverRoomId = -1;
            vm.HoverExitId = -1;
        }
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        var vm = ViewModel;
        if (vm is null) return;
        if ((e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0 || Math.Abs(e.Delta.X) < 0.01)
            vm.ZoomAt(Math.Pow(1.15, e.Delta.Y), e.GetPosition(this), Bounds.Size);
        else
            vm.PanBy(new Vector(e.Delta.X * 40, e.Delta.Y * 40));
        e.Handled = true;
    }

    /// <summary>Two fingers down: the distance and midpoint the pinch is measured from.</summary>
    private void StartPinch(MapViewModel vm)
    {
        var (a, b) = TwoFingers();
        _pinchDistance = Distance(a, b);
        _pinchScale = vm.Scale;
        _pinchMid = new Point((a.X + b.X) / 2, (a.Y + b.Y) / 2);
    }

    /// <summary>The fingers moved: zoom by how far apart they are now (about their midpoint), and pan with the midpoint.</summary>
    private void PinchZoom(MapViewModel vm)
    {
        if (Bounds.Width <= 0 || Bounds.Height <= 0) return;
        var (a, b) = TwoFingers();
        var mid = new Point((a.X + b.X) / 2, (a.Y + b.Y) / 2);
        var distance = Distance(a, b);
        if (_pinchDistance > 10 && distance > 10)
        {
            var target = Math.Clamp(_pinchScale * distance / _pinchDistance, MapViewModel.MinScale, MapViewModel.MaxScale);
            vm.ZoomAt(target / vm.Scale, mid, Bounds.Size);
        }
        vm.PanBy(new Vector(mid.X - _pinchMid.X, mid.Y - _pinchMid.Y));
        _pinchMid = mid;
    }

    private (Point A, Point B) TwoFingers()
    {
        var fingers = _touches.Values.Take(2).ToArray();
        return (fingers[0], fingers[1]);
    }

    private static double Distance(Point a, Point b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    private void OnPinch(object? sender, PinchEventArgs e)
    {
        var vm = ViewModel;
        if (vm is null) return;
        // A scale of 0 (or not a number) at the start of a pinch would shrink the map to nothing.
        if (!double.IsFinite(e.Scale) || e.Scale <= 0.01 || Bounds.Width <= 0 || Bounds.Height <= 0) return;
        if (_pinchStartScale <= 0) _pinchStartScale = vm.Scale;
        // The origin comes as a fraction of the control (0–1); taken as pixels if it is clearly larger.
        var origin = e.ScaleOrigin;
        var anchor = origin.X is >= 0 and <= 1.5 && origin.Y is >= 0 and <= 1.5
            ? new Point(origin.X * Bounds.Width, origin.Y * Bounds.Height)
            : origin;
        anchor = new Point(Math.Clamp(anchor.X, 0, Bounds.Width), Math.Clamp(anchor.Y, 0, Bounds.Height));
        var target = Math.Clamp(_pinchStartScale * e.Scale, MapViewModel.MinScale, MapViewModel.MaxScale);
        vm.ZoomAt(target / vm.Scale, anchor, Bounds.Size);
        e.Handled = true;
    }

    private void OnMagnify(object? sender, PointerDeltaEventArgs e)
    {
        if (ViewModel is not { } vm) return;
        vm.ZoomAt(1 + e.Delta.X, e.GetPosition(this), Bounds.Size);
        e.Handled = true;
    }

    // ------------------------------------------------------------------ keyboard

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        var vm = ViewModel;
        if (vm is null) return;
        var command = (e.KeyModifiers & (KeyModifiers.Meta | KeyModifiers.Control)) != 0;
        var shift = (e.KeyModifiers & KeyModifiers.Shift) != 0;
        if (command && e.Key == Key.Z)
        {
            if (shift) vm.Redo();
            else vm.Undo();
            e.Handled = true;
            return;
        }
        if (command && e.Key == Key.Y)
        {
            vm.Redo();
            e.Handled = true;
            return;
        }
        if (command) return;

        var center = new Point(Bounds.Width / 2, Bounds.Height / 2);
        switch (e.Key)
        {
            case Key.Delete or Key.Back when Editing:
                vm.DeleteSelection();
                break;
            case Key.Escape when _pressAt is not null:
                ResetDrag();
                break;
            case Key.Escape when vm.SelectedRoomIds.Count + vm.SelectedExitIds.Count + vm.SelectedLabelIds.Count > 0:
                vm.ClearSelection();
                break;
            case Key.PageUp: vm.LevelUp(); break;
            case Key.PageDown: vm.LevelDown(); break;
            case Key.Add or Key.OemPlus: vm.ZoomAt(1.25, center, Bounds.Size); break;
            case Key.Subtract or Key.OemMinus: vm.ZoomAt(0.8, center, Bounds.Size); break;
            case Key.Home: vm.CenterOnCurrentRoom(); break;
            case Key.Left: vm.PanBy(new Vector(60, 0)); break;
            case Key.Right: vm.PanBy(new Vector(-60, 0)); break;
            case Key.Up: vm.PanBy(new Vector(0, 60)); break;
            case Key.Down: vm.PanBy(new Vector(0, -60)); break;
            default: return;
        }
        e.Handled = true;
    }

    /// <summary>Tooltip text for a room: name, key and vnum (and short name / zone).</summary>
    public static string Describe(MapRoom room, MapDatabase? db)
    {
        var zone = db?.Zones.Get(room.ZoneId)?.Name;
        var name = room.Name.Length > 0 ? room.Name : "(unnamed room)";
        var id = room.ShortName.Length > 0 ? $" [{room.ShortName}]" : "";
        return $"{name}{id}\nKey {room.Id}, vnum {room.Vnum}" + (zone is null ? "" : $"\n{zone}");
    }
}
