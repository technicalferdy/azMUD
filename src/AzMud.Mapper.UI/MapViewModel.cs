using System.ComponentModel;
using System.Runtime.CompilerServices;
using AzMud.Mapper.Model;
using AzMud.Mapper.Tracking;
using Avalonia;

namespace AzMud.Mapper.UI;

/// <summary>
/// View state of a map view: which zone and level are shown, zoom and scroll position, the current (tracked) room,
/// selection and hover, and (with an <see cref="Editor"/>) the edit mode and its operations (MapViewModel.Editing.cs).
/// Bind the App's map window to it; <see cref="MapView"/> renders it.
/// </summary>
public sealed partial class MapViewModel : INotifyPropertyChanged
{
    /// <summary>Smallest and largest zoom (pixels per map unit).</summary>
    /// <summary>Zoom limits: 5% to 5000% of the 0.1 reference scale (cMUD's zoom list goes from 16% to 4800%).</summary>
    public const double MinScale = 0.005, MaxScale = 5.0;

    private MapDatabase? _database;
    private int _zoneId = -1;
    private int _level;
    private double _scale = 0.1;
    private Point _center;
    private int _currentRoomId = -1;
    private int _hoverRoomId = -1;
    private readonly HashSet<int> _selected = new();
    private IReadOnlyCollection<int> _pathRooms = [];
    private IReadOnlyList<MapLocationMarker> _locations = [];
    private ZoneGeometry? _geometry;
    private MapRenderSettings _settings = new();
    private bool _followCurrentRoom = true;
    private bool _holdFollow;
    private RoomTracker? _tracker;

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Raised when anything that affects rendering changes.</summary>
    public event EventHandler? Invalidated;

    /// <summary>The map shown.</summary>
    public MapDatabase? Database
    {
        get => _database;
        set
        {
            if (ReferenceEquals(_database, value)) return;
            if (_database is not null) _database.Changed -= OnMapChanged;
            _database = value;
            if (_database is not null) _database.Changed += OnMapChanged;
            _geometry = null;
            OnPropertyChanged();
            OnPropertyChanged(nameof(Zones));
            if (_database is not null && Zone is null)
            {
                var first = _database.Zones.OrderBy(z => z.Id).FirstOrDefault(z => _database.RoomsInZone(z.Id).Count > 0);
                if (first is not null) ShowZone(first.Id);
            }
            Invalidate();
        }
    }

    /// <summary>Visual settings (colours, fonts, options).</summary>
    public MapRenderSettings Settings
    {
        get => _settings;
        set
        {
            _settings = value;
            _geometry = null;
            OnPropertyChanged();
            Invalidate();
        }
    }

    /// <summary>Zones of the map, ordered by name (cMUD <c>SortZone</c>).</summary>
    public IReadOnlyList<MapZone> Zones =>
        _database?.Zones.OrderBy(z => z.Name, StringComparer.CurrentCultureIgnoreCase).ToList() ?? [];

    /// <summary>Displayed zone id.</summary>
    public int ZoneId
    {
        get => _zoneId;
        set => ShowZone(value);
    }

    /// <summary>Displayed zone record.</summary>
    public MapZone? Zone => _database?.Zones.Get(_zoneId);

    /// <summary>Displayed zone name.</summary>
    public string ZoneName => Zone?.Name ?? "";

    /// <summary>Displayed level (Z).</summary>
    public int Level
    {
        get => _level;
        set
        {
            if (_level == value) return;
            _level = value;
            OnPropertyChanged();
            Invalidate();
        }
    }

    /// <summary>Levels of the displayed zone that contain rooms.</summary>
    public IReadOnlyList<int> Levels => Geometry?.Levels.Where(l => Geometry.GetLevel(l)!.Rooms.Count > 0).ToList() ?? [];

    /// <summary>Zoom in pixels per map unit (0.1 = 12-pixel rooms).</summary>
    public double Scale
    {
        get => _scale;
        set
        {
            var v = Math.Clamp(value, MinScale, MaxScale);
            if (Math.Abs(v - _scale) < 1e-9) return;
            _scale = v;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ZoomPercent));
            Invalidate();
        }
    }

    /// <summary>Zoom relative to <see cref="MapRenderSettings.ReferenceScale"/>, in percent.</summary>
    public double ZoomPercent => _scale / _settings.ReferenceScale * 100;

    /// <summary>Map coordinates at the centre of the view.</summary>
    public Point Center
    {
        get => _center;
        set
        {
            if (_center == value) return;
            _center = value;
            OnPropertyChanged();
            Invalidate();
        }
    }

    /// <summary>The tracked location (highlighted with the location marker).</summary>
    public int CurrentRoomId
    {
        get => _currentRoomId;
        set
        {
            if (_currentRoomId == value) return;
            _currentRoomId = value;
            OnPropertyChanged();
            _followPaused = false; // a move ends browsing: the view goes with you again
            if (_followCurrentRoom && !_holdFollow && value >= 0) FollowRoom(value);
            Invalidate();
        }
    }

    private bool _followPaused;

    /// <summary>
    /// Browsing away (another zone, a found room, Center): the view stays where it was put until the current room next
    /// changes, then follows again. <see cref="FollowCurrentRoom"/> off is the lasting choice.
    /// </summary>
    public bool FollowPaused => _followPaused;

    /// <summary>Stops following until the next move (see <see cref="FollowPaused"/>).</summary>
    public void PauseFollow() => _followPaused = true;

    /// <summary>The size of the view showing the map (set by <see cref="MapView"/>; empty when it is not shown).</summary>
    public Size ViewportSize { get; set; }

    /// <summary>
    /// Follow mode: the current room is kept fully in view. A room already wholly visible leaves the view where it is;
    /// one partly or wholly off-screen (or in another zone or level, or before the view has a size) is centred on.
    /// </summary>
    private void FollowRoom(int roomId)
    {
        if (IsFullyVisible(roomId)) return;
        CenterOnRoom(roomId);
    }

    /// <summary>The room is on the displayed zone and level and wholly inside the view.</summary>
    public bool IsFullyVisible(int roomId)
    {
        var viewport = ViewportSize;
        if (viewport.Width <= 0 || viewport.Height <= 0 || _database?.GetRoom(roomId) is not { } room) return false;
        if (room.ZoneId != _zoneId || room.Z != _level || State(viewport) is not { } s || s.Geometry.GetRoom(roomId) is not { } visual) return false;
        var topLeft = MapRenderer.ToScreen(visual.Bounds.TopLeft, s, viewport);
        var bottomRight = MapRenderer.ToScreen(visual.Bounds.BottomRight, s, viewport);
        return new Rect(viewport).Contains(new Rect(topLeft, bottomRight));
    }

    /// <summary>
    /// The view does not scroll to <see cref="CurrentRoomId"/> while this is set, even with <see cref="FollowCurrentRoom"/>
    /// (a walk with cMUD's "Update map on each step" off); clearing it scrolls to the current room.
    /// </summary>
    public bool HoldFollow
    {
        get => _holdFollow;
        set
        {
            if (_holdFollow == value) return;
            _holdFollow = value;
            OnPropertyChanged();
            if (!value && _followCurrentRoom && !_followPaused && _currentRoomId >= 0) FollowRoom(_currentRoomId);
        }
    }

    /// <summary>Switch zone/level and scroll to follow <see cref="CurrentRoomId"/> (cMUD <c>TrackWindow</c>).</summary>
    public bool FollowCurrentRoom
    {
        get => _followCurrentRoom;
        set
        {
            _followCurrentRoom = value;
            OnPropertyChanged();
        }
    }

    /// <summary>Room under the mouse, or -1.</summary>
    public int HoverRoomId
    {
        get => _hoverRoomId;
        set
        {
            if (_hoverRoomId == value) return;
            _hoverRoomId = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HoverRoom));
            Invalidate();
        }
    }

    /// <summary>The hovered room.</summary>
    public MapRoom? HoverRoom => _database?.GetRoom(_hoverRoomId);

    /// <summary>Selected rooms.</summary>
    public IReadOnlyCollection<int> SelectedRoomIds => _selected;

    /// <summary>The single selected room, or -1.</summary>
    public int SelectedRoomId => _selected.Count == 1 ? _selected.First() : -1;

    /// <summary>Rooms of a path to highlight (e.g. the path of the current walk).</summary>
    /// <remarks>A list in the order walked is drawn as a way (<see cref="MapRenderState.PathRoomIds"/>).</remarks>
    public IReadOnlyCollection<int> PathRoomIds
    {
        get => _pathRooms;
        set
        {
            _pathRooms = value;
            OnPropertyChanged();
            Invalidate();
        }
    }

    /// <summary>
    /// The whole way of a trip under way, drawn instead of <see cref="PathRoomIds"/>: the walks it is made of (to a portal,
    /// then on from where it lands) come and go in that. Null: no trip.
    /// </summary>
    public IReadOnlyList<int>? TripRoomIds
    {
        get => _tripRooms;
        set
        {
            if (ReferenceEquals(_tripRooms, value)) return;
            _tripRooms = value;
            OnPropertyChanged();
            Invalidate();
        }
    }

    private IReadOnlyList<int>? _tripRooms;

    /// <summary>
    /// The location markers to draw (cMUD <c>#LOCATION</c> markers, each in its colour). Markers on rooms of other zones
    /// or levels are not drawn. The tracked location is <see cref="CurrentRoomId"/>; a marker on that room is drawn
    /// smaller so both show.
    /// </summary>
    public IReadOnlyList<MapLocationMarker> Locations
    {
        get => _locations;
        set
        {
            _locations = value ?? [];
            OnPropertyChanged();
            Invalidate();
        }
    }

    /// <summary>The location markers on room <paramref name="roomId"/> (for a tooltip), in <see cref="Locations"/> order.</summary>
    public IReadOnlyList<MapLocationMarker> LocationsAt(int roomId) =>
        roomId < 0 ? [] : _locations.Where(l => l.RoomId == roomId).ToList();

    /// <summary>
    /// The precomputed geometry of the displayed zone, rebuilt lazily when something drawn in the zone changes
    /// (<see cref="MapDatabase.ZoneRevision"/>: a move, a description or a note edit, or an edit in another zone keeps it).
    /// Views of the same map showing the same zone share one (<see cref="ZoneGeometryCache"/>).
    /// </summary>
    public ZoneGeometry? Geometry
    {
        get
        {
            if (_database is null || _zoneId < 0) return null;
            if (_geometry is null || _geometry.ZoneId != _zoneId || !ZoneGeometryCache.IsCurrent(_geometry, _database))
                _geometry = ZoneGeometryCache.Get(_database, _zoneId, _settings.ForZone(_database.Zones.Get(_zoneId)));
            return _geometry;
        }
    }

    /// <summary>Follows a tracker's current room (and stops following the previous tracker).</summary>
    public void Attach(RoomTracker? tracker)
    {
        if (_tracker is not null) _tracker.CurrentRoomChanged -= OnTrackerMoved;
        _tracker = tracker;
        if (tracker is null) return;
        tracker.CurrentRoomChanged += OnTrackerMoved;
        if (!ReferenceEquals(Database, tracker.Database)) Database = tracker.Database;
        CurrentRoomId = tracker.CurrentRoomId;
    }

    private void OnTrackerMoved(object? sender, RoomChangedEventArgs e)
    {
        CurrentRoomId = e.CurrentRoomId;
        // cMUD: moving selects the room you are in (a selection of several rooms being edited is kept).
        if (e.CurrentRoomId >= 0 && !(_editMode && _selected.Count > 1) && SelectedRoomId != e.CurrentRoomId) Select(e.CurrentRoomId);
    }

    /// <summary>Shows a zone (centred on its rooms, on the level with the most rooms or level 0).</summary>
    public void ShowZone(int zoneId)
    {
        if (_zoneId == zoneId) return;
        _zoneId = zoneId;
        _geometry = null;
        var g = Geometry;
        if (g is not null)
        {
            var levels = g.Levels.Where(l => g.GetLevel(l)!.Rooms.Count > 0).ToList();
            _level = levels.Contains(0) || levels.Count == 0 ? 0 : levels.OrderByDescending(l => g.GetLevel(l)!.Rooms.Count).First();
            var b = g.GetLevel(_level)?.Bounds ?? g.Bounds;
            _center = b.Center;
        }
        ClearSelection(notify: false);
        OnPropertyChanged(nameof(ZoneId));
        OnPropertyChanged(nameof(Zone));
        OnPropertyChanged(nameof(ZoneName));
        OnPropertyChanged(nameof(ZonePath));
        OnPropertyChanged(nameof(Level));
        OnPropertyChanged(nameof(Levels));
        OnPropertyChanged(nameof(Center));
        Invalidate();
    }

    /// <summary>Shows the zone and level of a room and centres on it.</summary>
    public bool CenterOnRoom(int roomId)
    {
        var room = _database?.GetRoom(roomId);
        if (room is null) return false;
        if (room.ZoneId != _zoneId) ShowZone(room.ZoneId);
        Level = room.Z;
        var visual = Geometry?.GetRoom(roomId);
        Center = visual?.Bounds.Center ?? new Point(room.X, room.Y);
        return true;
    }

    /// <summary>Centres on the current room.</summary>
    public bool CenterOnCurrentRoom() => CenterOnRoom(_currentRoomId);

    /// <summary>Scales the whole level into a viewport.</summary>
    public void ZoomToFit(Size viewport, double padding = 20)
    {
        var b = Geometry?.GetLevel(_level)?.Bounds;
        if (b is null || b.Value.Width <= 0) return;
        Scale = Math.Min((viewport.Width - 2 * padding) / b.Value.Width, (viewport.Height - 2 * padding) / b.Value.Height);
        Center = b.Value.Center;
    }

    /// <summary>
    /// Zone overview: scales the whole zone (every level) into a viewport and centres it, keeping the displayed level.
    /// </summary>
    public void ZoomToZone(Size viewport, double padding = 20)
    {
        var b = Geometry?.Bounds;
        if (b is null || b.Value.Width <= 0) return;
        Scale = Math.Min((viewport.Width - 2 * padding) / b.Value.Width, (viewport.Height - 2 * padding) / Math.Max(1, b.Value.Height));
        Center = b.Value.Center;
    }

    /// <summary>The displayed zone and its parents, outermost first (the breadcrumb).</summary>
    public IReadOnlyList<MapZone> ZonePath
    {
        get
        {
            var list = new List<MapZone>();
            var seen = new HashSet<int>();
            for (var z = Zone; z is not null && seen.Add(z.Id); z = _database?.Zones.Get(z.ParentId)) list.Insert(0, z);
            return list;
        }
    }

    /// <summary>Next level up with rooms (or +1).</summary>
    public void LevelUp() => Level = Levels.Where(l => l > _level).DefaultIfEmpty(_level + 1).Min();

    /// <summary>Next level down with rooms (or -1).</summary>
    public void LevelDown() => Level = Levels.Where(l => l < _level).DefaultIfEmpty(_level - 1).Max();

    /// <summary>Zooms by <paramref name="factor"/>, keeping the map point under <paramref name="anchor"/> (viewport pixels) fixed.</summary>
    public void ZoomAt(double factor, Point anchor, Size viewport)
    {
        var before = MapRenderer.ToMap(anchor, State(viewport)!, viewport);
        Scale = _scale * factor;
        var after = MapRenderer.ToMap(anchor, State(viewport)!, viewport);
        Center = new Point(_center.X + before.X - after.X, _center.Y + before.Y - after.Y);
    }

    /// <summary>Pans by a pixel delta.</summary>
    public void PanBy(Vector pixels) => Center = new Point(_center.X - pixels.X / _scale, _center.Y - pixels.Y / _scale);

    /// <summary>Selects one room (or clears with -1); <paramref name="toggle"/> adds/removes like shift-click.</summary>
    public void Select(int roomId, bool toggle = false)
    {
        if (!toggle)
        {
            _selected.Clear();
            _selectedExits.Clear();
            _selectedLabels.Clear();
        }
        if (roomId >= 0 && (!toggle || !_selected.Remove(roomId))) _selected.Add(roomId);
        OnSelectionChanged();
    }

    /// <summary>Selects several rooms (replacing the selection, or adding to it).</summary>
    public void SelectRooms(IEnumerable<int> roomIds, bool add = false)
    {
        if (!add)
        {
            _selected.Clear();
            _selectedExits.Clear();
            _selectedLabels.Clear();
        }
        foreach (var id in roomIds) _selected.Add(id);
        OnSelectionChanged();
    }

    private void OnSelectionChanged()
    {
        _selectedBend = null;
        OnPropertyChanged(nameof(SelectedRoomIds));
        OnPropertyChanged(nameof(SelectedRoomId));
        OnPropertyChanged(nameof(SelectedExitIds));
        OnPropertyChanged(nameof(SelectedLabelIds));
        SelectionChanged?.Invoke(this, EventArgs.Empty);
        Invalidate();
    }

    /// <summary>Raised when the selected rooms, links or labels change.</summary>
    public event EventHandler? SelectionChanged;

    /// <summary>The room drawn at a viewport point on the displayed level (topmost), or null.</summary>
    public MapRoom? HitTestRoom(Point viewportPoint, Size viewport, double slopPixels = 2)
    {
        var s = State(viewport);
        var level = s?.Geometry.GetLevel(_level);
        if (s is null || level is null) return null;
        var p = MapRenderer.ToMap(viewportPoint, s, viewport);
        var slop = slopPixels / _scale;
        for (var i = level.Rooms.Count - 1; i >= 0; i--)
            if (level.Rooms[i].Bounds.Inflate(slop).Contains(p)) return level.Rooms[i].Room;
        return null;
    }

    /// <summary>The zone-link stub at a viewport point, or null.</summary>
    public LinkVisual? HitTestZoneLink(Point viewportPoint, Size viewport, double radiusPixels = 6)
    {
        var s = State(viewport);
        var level = s?.Geometry.GetLevel(_level);
        if (s is null || level is null) return null;
        var p = MapRenderer.ToMap(viewportPoint, s, viewport);
        var r = radiusPixels / _scale;
        return level.Links.FirstOrDefault(l => l.TargetZoneId is not null && l.Bounds.Inflate(r).Contains(p));
    }

    /// <summary>The render state for a viewport, or null when nothing is shown.</summary>
    public MapRenderState? State(Size viewport)
    {
        var g = Geometry;
        if (g is null) return null;
        return new MapRenderState
        {
            Geometry = g, Level = _level, Scale = _scale, Center = _center, CurrentRoomId = _currentRoomId,
            SelectedRoomIds = _selected, HoverRoomId = _hoverRoomId, PathRoomIds = _tripRooms ?? _pathRooms, Settings = _settings,
            EditMode = _editMode, SelectedExitIds = _selectedExits, SelectedLabelIds = _selectedLabels, Interaction = _interaction,
            HoverExitId = _editMode ? _hoverExitId : -1, SelectedBend = SelectedBend, Locations = _locations,
        };
    }

    private void OnMapChanged(object? sender, MapChangedEventArgs e)
    {
        if (e.Kind == MapChangeKind.Reset || e.Record is MapZone)
        {
            OnPropertyChanged(nameof(Zones));
            OnPropertyChanged(nameof(ZonePath));
            OnPropertyChanged(nameof(ZoneName));
        }
        Invalidate();
    }

    /// <summary>Asks the view to redraw.</summary>
    public void Invalidate() => Invalidated?.Invoke(this, EventArgs.Empty);

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
