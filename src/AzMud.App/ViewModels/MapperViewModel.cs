using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using AzMud.App.Mapping;
using AzMud.Mapper.Editing;
using AzMud.Mapper.Model;
using AzMud.Mapper.Services;
using AzMud.Mapper.Tracking;
using AzMud.Mapper.UI;
using AzMud.Mapper.Walking;
using Avalonia;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MapWalkMode = AzMud.Mapper.Walking.WalkMode;

namespace AzMud.App.ViewModels;

/// <summary>
/// The mapper panel (docked in the main window and/or in the detached mapper window): wraps the Mapper.UI
/// <see cref="MapViewModel"/> (what is drawn) and the session's <see cref="SessionMapper"/> (the open map, tracking,
/// walking), and exposes the toolbar, search, zone list, breadcrumb, direction queue, status line, edit mode and
/// context-menu actions. Every edit goes through the map's <see cref="AzMud.Mapper.Editing.MapEditor"/> (undoable).
/// </summary>
public sealed partial class MapperViewModel : ViewModelBase
{
    /// <summary><see cref="AzMud.Core.Model.Profile.Options"/> key of the per-profile view state (zone, level, zoom, scroll, follow).</summary>
    public const string ViewStateOptionKey = "azmud.mapper.view";

    private readonly Action<RoomPropertiesViewModel>? _showRoomProperties;
    private RoomPropertiesViewModel? _roomProperties;
    private SessionMapper? _mapper;
    private MapService? _map;
    private IReadOnlyList<MapZone> _zones = [];
    private IReadOnlyList<ZoneListItem> _zoneItems = [];
    private MapTheme _theme = MapTheme.Light;
    private bool _syncingLock;

    public MapperViewModel(Action<RoomPropertiesViewModel>? showRoomProperties = null)
    {
        _showRoomProperties = showRoomProperties;
        View.PropertyChanged += OnViewPropertyChanged;
        View.SelectionChanged += OnSelectionChanged;
        View.RoomsDeleting += OnRoomsDeleting;
        RoomPane = new RoomPaneViewModel
        {
            CenterOnRoom = id =>
            {
                View.PauseFollow();
                View.CenterOnRoom(id);
                View.Select(id);
            },
            ShowProperties = EditRoomAsync,
        };
    }

    /// <summary>The dockable Room Properties pane of this session (it follows the session's current room).</summary>
    public RoomPaneViewModel RoomPane { get; }

    /// <summary>Opens the Room Properties pane (View › Room Properties Pane; the session tab docks it).</summary>
    public Action? ShowRoomPane { get; set; }

    [RelayCommand]
    private void OpenRoomPane() => ShowRoomPane?.Invoke();

    /// <summary>What the map view draws (zone, level, zoom, current room, path highlight).</summary>
    public MapViewModel View { get; } = new();

    /// <summary>The session's mapper, or null.</summary>
    public SessionMapper? Mapper => _mapper;

    /// <summary>The open map, or null.</summary>
    public MapService? Map => _map;

    public bool HasMap => _map is not null;

    public bool HasNoMap => _map is null;

    /// <summary>Dialogs (label text, zone properties, moving rooms), supplied by the view layer.</summary>
    public IMapperDialogs? Dialogs { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EmptyText))]
    public partial string? ProfileName { get; set; }

    /// <summary>Last viewport size of the map view (for Zoom to Fit).</summary>
    public Size ViewportSize { get; set; } = new(600, 400);

    /// <summary>Opens the Tools › Map › Open Map dialog (supplied by the main window).</summary>
    public IAsyncRelayCommand? OpenMapCommand { get; set; }

    /// <summary>Opens the Tools › Map › New Map dialog (supplied by the main window).</summary>
    public IAsyncRelayCommand? NewMapCommand { get; set; }

    public string EmptyText => _mapper?.MapFileMissing == true
        ? $"The map file for {ProfileName} was not found:\n{_mapper.Profile.MapFile}"
        : ProfileName is null ? "No map loaded." : $"No map loaded for {ProfileName}.";

    // ------------------------------------------------------------------ theme

    /// <summary>
    /// The app theme's map palette (set by the view from its resources when the theme changes). The map follows it unless
    /// the profile uses cMUD's colours or the map's .ini/zone defines its own (see <see cref="MapRenderSettings"/>).
    /// </summary>
    public MapTheme Theme
    {
        get => _theme;
        set
        {
            if (_theme == value) return;
            _theme = value;
            RefreshRenderSettings();
            OnPropertyChanged();
        }
    }

    /// <summary>The "use cMUD colours" preference (per profile): draw the map in cMUD's own colours whatever the theme.</summary>
    public bool UseCmudColors
    {
        get => _mapper?.Settings.UseCmudColors ?? false;
        set
        {
            if (_mapper is null || _mapper.Settings.UseCmudColors == value) return;
            var s = _mapper.Settings.Clone();
            s.UseCmudColors = value;
            _mapper.Settings = s; // raises SettingsChanged → RefreshRenderSettings
        }
    }

    private void RefreshRenderSettings()
    {
        var prefs = _map?.Preferences ?? new MapPreferences();
        View.Settings = MapRenderSettings.FromPreferences(prefs, _theme, UseCmudColors);
        View.SnapToGrid = prefs.Snap;
        View.DragSelect = prefs.DragSelect;
        View.WalkOnDoubleClick = prefs.DoubleSpeed;
        // Map Preferences › Interface › Hint (RoomHint): the room tooltip, its @vars and %functions expanded by the session.
        var hint = prefs.RoomHint;
        View.RoomHint = hint.Trim().Length == 0 ? null : room => RoomHintTemplate.Format(hint, room, ExpandHint);
    }

    private string? ExpandHint(string text) =>
        _mapper?.Client is { } client && AzMud.App.Scripting.SessionScripting.For(client) is { } scripting ? scripting.TryExpand(text) : null;

    // ------------------------------------------------------------------ toolbar

    public IReadOnlyList<MapZone> Zones => _zones;

    /// <summary>The zone picker's filter: only zones whose name has this text are listed (the zone shown always stays).</summary>
    [ObservableProperty] public partial string ZoneFilter { get; set; } = "";

    /// <summary>The zones the picker lists: <see cref="Zones"/>, narrowed by <see cref="ZoneFilter"/>.</summary>
    public IReadOnlyList<MapZone> FilteredZones
    {
        get
        {
            var text = ZoneFilter.Trim();
            if (text.Length == 0) return _zones;
            var shown = View.Zone;
            return _zones.Where(z => ReferenceEquals(z, shown) || z.Name.Contains(text, StringComparison.OrdinalIgnoreCase)).ToList();
        }
    }

    partial void OnZoneFilterChanged(string value) => OnPropertyChanged(nameof(FilteredZones));

    /// <summary>Enter in the zone filter: shows the first zone that matches it (other than the one shown).</summary>
    [RelayCommand]
    private void PickFilteredZone()
    {
        var text = ZoneFilter.Trim();
        if (text.Length == 0) return;
        var match = _zones.FirstOrDefault(z => z.Name.Equals(text, StringComparison.OrdinalIgnoreCase))
            ?? _zones.FirstOrDefault(z => z.Id != View.ZoneId && z.Name.Contains(text, StringComparison.OrdinalIgnoreCase));
        if (match is not null) ShowZone(match.Id);
    }

    public MapZone? SelectedZone
    {
        get => View.Zone;
        set
        {
            if (value is not null && value.Id != View.ZoneId) ShowZone(value.Id);
        }
    }

    public string LevelText => View.Level.ToString("+0;-0;0", CultureInfo.InvariantCulture);

    public string ZoomText => $"{View.ZoomPercent:0}%";

    public bool FollowCurrentRoom
    {
        get => View.FollowCurrentRoom;
        set
        {
            if (View.FollowCurrentRoom == value) return;
            View.FollowCurrentRoom = value;
            if (value) View.CenterOnCurrentRoom();
            OnPropertyChanged();
        }
    }

    public static IReadOnlyList<MapperMode> Modes { get; } = [MapperMode.Follow, MapperMode.Map, MapperMode.Off];

    public MapperMode Mode
    {
        get => _mapper?.Mode ?? MapperMode.Follow;
        set
        {
            if (_mapper is null || _mapper.Mode == value) return;
            _mapper.Mode = value;
            OnPropertyChanged();
            if (value == MapperMode.Map) OfferConfigWizard();
        }
    }

    // ------------------------------------------------------------------ zones: list, breadcrumb, overview

    /// <summary>
    /// Show the side pane beside the map (cMUD's nearby pane: the Nearby, Zones and Favorites tabs; View › Show Panels,
    /// the status bar's ◀ / ▶).
    /// </summary>
    [ObservableProperty] public partial bool ShowSidePane { get; set; }

    /// <summary>The zones with their room counts, by name.</summary>
    public IReadOnlyList<ZoneListItem> ZoneItems => _zoneItems;

    /// <summary>The zone list entry of the displayed zone.</summary>
    public ZoneListItem? SelectedZoneItem
    {
        get => _zoneItems.FirstOrDefault(z => z.Zone.Id == View.ZoneId);
        set
        {
            if (value is not null && value.Zone.Id != View.ZoneId) ShowZone(value.Zone.Id);
        }
    }

    /// <summary>The breadcrumb: the displayed zone's parents, then the zone.</summary>
    public IReadOnlyList<MapZone> ZonePath => View.ZonePath;

    /// <summary>The breadcrumb's trailing text: level and room count of the displayed zone.</summary>
    public string ZoneDetail => View.Zone is { } z && _map is not null
        ? $"level {LevelText} · {_map.Database.RoomsInZone(z.Id).Count} rooms"
        : "";

    /// <summary>Shows a zone (stops following the location so the view stays there).</summary>
    [RelayCommand]
    private void ShowZone(int zoneId)
    {
        if (_map?.Database.Zones.Get(zoneId) is null) return;
        if (View.CurrentRoom()?.ZoneId != zoneId) View.PauseFollow();
        View.ShowZone(zoneId);
    }

    [RelayCommand]
    private void ShowZoneOf(MapZone? zone)
    {
        if (zone is not null) ShowZone(zone.Id);
    }

    /// <summary>Zone overview: zooms out so the whole zone (every level) fits the view.</summary>
    [RelayCommand]
    private void ZoneOverview()
    {
        View.PauseFollow();
        View.ZoomToZone(ViewportSize);
    }

    // ------------------------------------------------------------------ status line

    public MapRoom? CurrentRoom => _map?.Database.GetRoom(View.CurrentRoomId);

    /// <summary>The one selected room, when it is not the current room (the status bar shows it, as cMUD's does).</summary>
    public MapRoom? SelectedOtherRoom => View.SelectedRoomId is var id and >= 0 && id != View.CurrentRoomId ? _map?.Database.GetRoom(id) : null;

    /// <summary>The status bar's Go button shows: a room other than yours is selected.</summary>
    public bool CanGoToSelected => SelectedOtherRoom is not null;

    /// <summary>Go's tooltip: where it walks to.</summary>
    public string GoTip => SelectedOtherRoom is { } room ? $"Walk to {(room.Name.Length > 0 ? room.Name : "the selected room")}" : "";

    /// <summary>The status bar's Go: walks to the selected room (as double-clicking it does), the way the map knows.</summary>
    [RelayCommand]
    private void GoToSelected()
    {
        if (SelectedOtherRoom is { } room) WalkTo(room.Id);
    }

    public string RoomName => CurrentRoom is { } r ? (r.Name.Length > 0 ? r.Name : "(unnamed room)") : _map is null ? "" : "Location unknown";

    public string RoomVnum => CurrentRoom is { } r ? r.Vnum.ToString(CultureInfo.InvariantCulture) : "";

    public string RoomZone => CurrentRoom?.Zone?.Name ?? "";

    public string StatusText
    {
        get
        {
            if (_map is null) return EmptyText.Split('\n')[0];
            // Following another session on the shared map: its name first.
            var who = _viewed is { } viewed ? TrackerName(viewed) + ": " : "";
            // cMUD: a selected room other than yours shows its details; moving selects your room again.
            if (SelectedOtherRoom is { } selected)
                return $"{(selected.Name.Length > 0 ? selected.Name : "(unnamed room)")} · vnum {selected.Vnum} · {selected.Zone?.Name ?? ""}";
            if (CurrentRoom is not { } r) return who + "Location unknown";
            return $"{who}{RoomName} · vnum {r.Vnum} · {RoomZone}";
        }
    }

    public string UndoText => _map?.Editor.UndoDescription is { } u ? $"Undo {u}" : "Undo";

    public string RedoText => _map?.Editor.RedoDescription is { } r ? $"Redo {r}" : "Redo";

    // ------------------------------------------------------------------ direction queue and walking

    /// <summary>
    /// The direction queue (cMUD shows it at the lower right of the map window): the moves sent and waiting for the MUD,
    /// then the steps of a Slow walk that are not sent yet (in parentheses).
    /// </summary>
    public IReadOnlyList<string> QueueItems
    {
        get
        {
            if (_map is null) return [];
            var items = _map.Tracker.Queue.Select(m => m.Command).ToList();
            if (_mapper?.Walker is { IsWalking: true, Mode: MapWalkMode.Slow } walker)
                items.AddRange(walker.UnsentSteps.Select(s => $"({s.MoveText})"));
            return items;
        }
    }

    public bool HasQueue => QueueItems.Count > 0 || IsWalking || PausedInRoom;

    public string QueueText => string.Join(" ", QueueItems);

    public bool IsWalking => _mapper?.Walker?.IsWalking == true;

    /// <summary>The walk is paused: by #PAUSE or a failed step, or waiting in a Pause room ("Pause when speedwalking").</summary>
    public bool IsWalkPaused => _mapper?.Walker?.IsPaused == true || PausedInRoom;

    private bool PausedInRoom => _mapper?.Walker?.IsWalking != true && _map?.WalkPausedInRoom == true;

    /// <summary>"Walking to X · slow · 2/5", with the pause reason, or "waiting for the prompt" (Wait for prompt in SAFE/SLOW speedwalking).</summary>
    public string WalkText
    {
        get
        {
            if (PausedInRoom && _map is { } m)
                return $"→ {m.Database.GetRoom(m.MazeWaitDestination)?.Name ?? "room " + m.MazeWaitDestination} · paused (Pause room)";
            if (_mapper?.Walker is not { Path: { } path } walker) return "";
            var target = _map?.Database.GetRoom(path.Rooms[^1]);
            var text = $"→ {target?.Name ?? "room " + path.Rooms[^1]} · {walker.Mode.ToString().ToLowerInvariant()} · {walker.StepsConfirmed}/{path.Steps.Count}";
            return walker.IsPaused ? text + $" · paused ({walker.PauseReason ?? "paused"})"
                : walker.IsWaitingForPrompt ? text + " · waiting for the prompt" : text;
        }
    }

    public static IReadOnlyList<MapWalkMode> WalkModes { get; } = [MapWalkMode.Fast, MapWalkMode.Safe, MapWalkMode.Slow];

    /// <summary>The walk mode of map walks (<c>%walkmode</c>).</summary>
    public MapWalkMode WalkMode
    {
        get => _mapper?.WalkMode ?? MapWalkMode.Safe;
        set
        {
            if (_mapper is null || _mapper.WalkMode == value && _mapper.Settings.WalkMode == value) return;
            _mapper.WalkMode = value;
            OnPropertyChanged();
        }
    }

    /// <summary>Clears the direction queue and stops the walk (cMUD: double-click the queue).</summary>
    [RelayCommand]
    private void ClearQueue() => _mapper?.ClearQueue();

    [RelayCommand]
    private void PauseWalk() => _mapper?.PauseWalk();

    [RelayCommand]
    private void ResumeWalk() => _mapper?.ResumeWalk();

    private void RefreshQueue()
    {
        OnPropertyChanged(nameof(QueueItems));
        OnPropertyChanged(nameof(QueueText));
        OnPropertyChanged(nameof(HasQueue));
        OnPropertyChanged(nameof(HasNoQueue));
        OnPropertyChanged(nameof(IsWalking));
        OnPropertyChanged(nameof(IsWalkPaused));
        OnPropertyChanged(nameof(WalkText));
    }

    // ------------------------------------------------------------------ search

    /// <summary>The map search: rooms by name, vnum, key or short name (results in <see cref="SearchResults"/>).</summary>
    [ObservableProperty] public partial string SearchText { get; set; } = "";

    public ObservableCollection<RoomSearchResult> SearchResults { get; } = new();

    public bool HasSearchResults => SearchResults.Count > 0;

    /// <summary>"3 rooms" / "No rooms match".</summary>
    [ObservableProperty] public partial string SearchSummary { get; set; } = "";

    [ObservableProperty] public partial bool ShowSearch { get; set; }

    partial void OnSearchTextChanged(string value)
    {
        if (value.Trim().Length > 0) IsSearchOpen = true;
        Search(value);
    }

    /// <summary>Finds rooms (numbers match the room key, then the vnum; text matches short names and names).</summary>
    public void Search(string text)
    {
        SearchResults.Clear();
        var q = text.Trim();
        if (_map is not null && q.Length > 0)
        {
            foreach (var r in _map.FindRoomRecords(q, 100))
            {
                var zone = r.Zone?.Name ?? "";
                var detail = $"vnum {r.Vnum}" + (r.ShortName.Length > 0 ? $" · {r.ShortName}" : "") + (zone.Length > 0 ? $" · {zone}" : "");
                SearchResults.Add(new RoomSearchResult(r, r.Name.Length > 0 ? r.Name : $"(room {r.Id})", detail));
            }
        }
        SearchSummary = q.Length == 0 ? "" : SearchResults.Count switch
        {
            0 => "No rooms match",
            1 => "1 room",
            100 => "100+ rooms",
            var n => $"{n} rooms",
        };
        ShowSearch = q.Length > 0;
        OnPropertyChanged(nameof(HasSearchResults));
    }

    /// <summary>Shows a found room: switches zone and level, centres and selects it (and stops following).</summary>
    [RelayCommand]
    private void ShowResult(RoomSearchResult? result)
    {
        if (result is null) return;
        View.PauseFollow();
        View.CenterOnRoom(result.Room.Id);
        View.Select(result.Room.Id);
    }

    /// <summary>Walks to a found room.</summary>
    [RelayCommand]
    private void WalkToResult(RoomSearchResult? result)
    {
        if (result is not null) WalkTo(result.Room.Id);
    }

    [RelayCommand]
    private void CloseSearch()
    {
        SearchText = "";
        ShowSearch = false;
        IsSearchOpen = false;
    }

    // ------------------------------------------------------------------ attach

    /// <summary>Shows <paramref name="mapper"/>'s map (and follows it as maps are opened or closed); null detaches.</summary>
    public void Attach(SessionMapper? mapper)
    {
        if (ReferenceEquals(mapper, _mapper)) return;
        if (_mapper is not null)
        {
            SaveViewState();
            _mapper.MapChanged -= OnMapChanged;
            _mapper.WalkChanged -= OnWalkChanged;
            _mapper.ModeChanged -= OnModeChanged;
            _mapper.SettingsChanged -= OnSettingsChanged;
            if (_mapper.ConfirmLongWalk == _confirmLongWalk) _mapper.ConfirmLongWalk = null;
        }
        _mapper = mapper;
        WatchRegistry(mapper);
        RoomPane.Attach(mapper);
        if (mapper is not null)
        {
            mapper.ConfirmLongWalk = _confirmLongWalk ??= ConfirmLongWalkAsync;
            mapper.MapChanged += OnMapChanged;
            mapper.WalkChanged += OnWalkChanged;
            mapper.ModeChanged += OnModeChanged;
            mapper.SettingsChanged += OnSettingsChanged;
            ProfileName = mapper.Profile.Name;
        }
        LoadToolbars();
        SetMap(mapper?.Map);
        OnPropertyChanged(nameof(Mapper));
        OnPropertyChanged(nameof(Mode));
        OnPropertyChanged(nameof(UseCmudColors));
        OnPropertyChanged(nameof(WalkMode));
        RefreshMenuState();
    }

    private void OnMapChanged(object? sender, EventArgs e)
    {
        if (!ReferenceEquals(_mapper?.Map, _map)) SetMap(_mapper?.Map);
        OnPropertyChanged(nameof(EmptyText));
        OnPropertyChanged(nameof(StatusText));
    }

    private void OnModeChanged(object? sender, EventArgs e)
    {
        OnPropertyChanged(nameof(Mode));
        RefreshMenuState();
        RefreshSpreadsheets();
    }

    private void OnSettingsChanged(object? sender, EventArgs e)
    {
        RefreshRenderSettings();
        OnPropertyChanged(nameof(UseCmudColors));
        OnPropertyChanged(nameof(WalkMode));
        RefreshMenuState();
    }

    private void OnWalkChanged(object? sender, EventArgs e)
    {
        RefreshPath();
        RefreshQueue();
        // Map Preferences › Speedwalking › Update map on each step (WalkRefresh) off: the view waits for the walk's end.
        View.HoldFollow = _mapper?.Walker is { IsWalking: true, Mode: not MapWalkMode.Fast } && _map?.Preferences.WalkRefresh == false;
    }

    /// <summary>
    /// The walk path while walking (with Map Preferences › Speedwalking › Highlight speedwalk path, <c>ShowPath</c>), else the
    /// rooms highlighted by <c>#PATHHIGH</c>.
    /// </summary>
    private void RefreshPath() =>
        View.PathRoomIds = _mapper?.ActiveWalk is { } walk && _map?.Preferences.ShowPath != false ? walk.Rooms.ToHashSet()
            : _map?.HighlightedRooms is { Count: > 0 } high ? high.ToHashSet() : [];

    private Func<string, Task<bool>>? _confirmLongWalk;

    /// <summary>Warn about long speedwalks: asks before a long walk (no dialogs: it walks).</summary>
    private Task<bool> ConfirmLongWalkAsync(string question) =>
        Dialogs is { } dialogs ? dialogs.ConfirmAsync("Long speedwalk", question, "Walk") : Task.FromResult(true);

    private void SetMap(MapService? map)
    {
        if (_roomProperties is { } open && open.Map != map) open.RequestClose(); // its map is no longer shown
        if (_map is not null)
        {
            SaveViewState();
            _map.Database.Changed -= OnDatabaseChanged;
            _map.Editor.UndoStateChanged -= OnUndoStateChanged;
            _map.Tracker.QueueChanged -= OnQueueChanged;
            _map.PathHighlighted -= OnPathHighlighted;
            _map.LockedChanged -= OnLockedChanged;
            _map.PreferencesChanged -= OnMapPreferencesChanged;
        }
        _map = map;
        DropViewedSession(); // another session's location is followed on this map only
        View.Attach(null);
        View.PathRoomIds = [];
        View.EditMode = false;
        View.Editor = map?.Editor;
        if (map is not null)
        {
            RefreshRenderSettings();
            View.Database = map.Database;
            View.Attach(map.Tracker);
            map.Database.Changed += OnDatabaseChanged;
            map.Editor.UndoStateChanged += OnUndoStateChanged;
            map.Tracker.QueueChanged += OnQueueChanged;
            map.PathHighlighted += OnPathHighlighted;
            map.LockedChanged += OnLockedChanged;
            map.PreferencesChanged += OnMapPreferencesChanged;
            View.EditMode = !map.Locked;
            RestoreViewState();
        }
        else
        {
            View.Database = null;
            View.CurrentRoomId = -1;
        }
        RefreshZones();
        OnPropertyChanged(nameof(Map));
        OnPropertyChanged(nameof(HasMap));
        OnPropertyChanged(nameof(HasNoMap));
        OnPropertyChanged(nameof(EmptyText));
        OnPropertyChanged(nameof(EditMode));
        RefreshEditState();
        OnPropertyChanged(nameof(RoomKinds));
        RefreshStatus();
        RefreshQueue();
        OnUndoStateChanged(null, EventArgs.Empty);
        if (SearchText.Length > 0) Search(SearchText);
        RefreshLocations();
        RefreshFavorites();
        RefreshTrackers();
        RefreshNearby();
        if (map is null) KeyboardCreation = false;
        RefreshMenuState();
    }

    private void OnPathHighlighted(object? sender, EventArgs e) => RefreshPath();

    /// <summary>The map's .ini changed (Map Preferences, #CONFIG): its colours, font and walking switches apply at once.</summary>
    private void OnMapPreferencesChanged(object? sender, EventArgs e)
    {
        RefreshRenderSettings();
        RefreshPath();
    }

    private void OnLockedChanged(object? sender, EventArgs e)
    {
        if (_map is null || _syncingLock) return;
        View.EditMode = !_map.Locked;
        OnPropertyChanged(nameof(EditMode));
    }

    private void OnDatabaseChanged(object? sender, MapChangedEventArgs e)
    {
        if (e.Kind == MapChangeKind.Reset || e.Record is MapZone) RefreshZones();
        else if (e.Record is MapRoom && (e.Kind != MapChangeKind.Modified || e.Property == nameof(MapRoom.ZoneId))) _zoneCountsDirty = true;
        if (e.Record is null or MapRoom or MapZone or MapNote) RefreshStatus();
        if (e.Record is MapRoomKind) OnPropertyChanged(nameof(RoomKinds));
        if (e.Kind == MapChangeKind.Reset || e.Record is MapFavorite || e.Record is MapRoom && e.Kind != MapChangeKind.Modified) RefreshFavorites();
    }

    private bool _zoneCountsDirty;

    private void OnQueueChanged(object? sender, EventArgs e) => RefreshQueue();

    private void OnUndoStateChanged(object? sender, EventArgs e)
    {
        UndoCommand.NotifyCanExecuteChanged();
        RedoCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(UndoText));
        OnPropertyChanged(nameof(RedoText));
        if (_zoneCountsDirty) RefreshZones();
    }

    private void OnViewPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(MapViewModel.CurrentRoomId):
                RefreshStatus();
                RefreshLocations(); // a #TRACKed marker changes with the current room
                RefreshNearby();
                break;
            case nameof(MapViewModel.ZoneId) or nameof(MapViewModel.Zone):
                // The zone shown always stays in the filtered list. Only a filtered list needs making again, and after the
                // picker has finished the selection that may have changed the zone: a new list in the middle of its
                // selection change throws (Avalonia's SelectedItems reads past the end of the old one).
                if (ZoneFilter.Trim().Length > 0)
                    Avalonia.Threading.Dispatcher.UIThread.Post(() => OnPropertyChanged(nameof(FilteredZones)));
                OnPropertyChanged(nameof(SelectedZone));
                OnPropertyChanged(nameof(SelectedZoneItem));
                OnPropertyChanged(nameof(ZoneDetail));
                OnPropertyChanged(nameof(ZoneTip));
                OnPropertyChanged(nameof(HasParentZone));
                break;
            case nameof(MapViewModel.ZonePath):
                OnPropertyChanged(nameof(ZonePath));
                OnPropertyChanged(nameof(ZoneTip));
                OnPropertyChanged(nameof(HasParentZone));
                break;
            case nameof(MapViewModel.Zones):
                RefreshZones();
                break;
            case nameof(MapViewModel.Level):
                OnPropertyChanged(nameof(LevelText));
                OnPropertyChanged(nameof(LevelCaption));
                OnPropertyChanged(nameof(ZoneDetail));
                OnPropertyChanged(nameof(ZoneTip));
                OnPropertyChanged(nameof(HasParentZone));
                break;
            case nameof(MapViewModel.Scale):
                OnPropertyChanged(nameof(ZoomText));
                OnPropertyChanged(nameof(ZoomChoices));
                break;
            case nameof(MapViewModel.FollowCurrentRoom):
                OnPropertyChanged(nameof(FollowCurrentRoom));
                break;
            case nameof(MapViewModel.EditMode):
                OnPropertyChanged(nameof(EditMode));
                RefreshEditState();
                RefreshSpreadsheets();
                break;
            case nameof(MapViewModel.Tool):
                OnPropertyChanged(nameof(Tool));
                OnPropertyChanged(nameof(IsSelectTool));
                OnPropertyChanged(nameof(IsAddRoomTool));
                OnPropertyChanged(nameof(IsAddLabelTool));
                break;
            case nameof(MapViewModel.SelectedRoomIds) or nameof(MapViewModel.SelectedExitIds) or nameof(MapViewModel.SelectedLabelIds):
                DeleteSelectionCommand.NotifyCanExecuteChanged();
                OnPropertyChanged(nameof(HasTargetRoom));
                OnPropertyChanged(nameof(StatusText));
                OnPropertyChanged(nameof(StatusLine));
                OnPropertyChanged(nameof(CanGoToSelected));
                OnPropertyChanged(nameof(GoTip));
                break;
        }
    }

    private void RefreshZones()
    {
        _zoneCountsDirty = false;
        _zones = View.Zones;
        var db = _map?.Database;
        _zoneItems = db is null ? [] : _zones.Select(z => new ZoneListItem(z, db.RoomsInZone(z.Id).Count)).ToList();
        OnPropertyChanged(nameof(Zones));
        OnPropertyChanged(nameof(FilteredZones));
        OnPropertyChanged(nameof(ZoneItems));
        OnPropertyChanged(nameof(SelectedZone));
        OnPropertyChanged(nameof(SelectedZoneItem));
        OnPropertyChanged(nameof(ZonePath));
        OnPropertyChanged(nameof(ZoneDetail));
        OnPropertyChanged(nameof(ZoneTip));
        OnPropertyChanged(nameof(HasParentZone));
    }

    private void RefreshStatus()
    {
        OnPropertyChanged(nameof(CurrentRoom));
        OnPropertyChanged(nameof(RoomName));
        OnPropertyChanged(nameof(RoomVnum));
        OnPropertyChanged(nameof(RoomZone));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(StatusLine));
        OnPropertyChanged(nameof(HasTargetRoom));
        OnPropertyChanged(nameof(CanGoToSelected));
        OnPropertyChanged(nameof(GoTip));
    }

    // ------------------------------------------------------------------ view state (per profile)

    /// <summary>Stores zone, level, zoom, scroll position and follow mode in the profile's options.</summary>
    public void SaveViewState()
    {
        if (_mapper is null || _map is null || View.ZoneId < 0) return;
        var c = View.Center;
        _mapper.Profile.Options[ViewStateOptionKey] = string.Create(CultureInfo.InvariantCulture,
            $"zone={View.ZoneId};level={View.Level};scale={View.Scale:R};x={c.X:R};y={c.Y:R}");
    }

    private void RestoreViewState()
    {
        if (_mapper?.Profile.Options.GetValueOrDefault(ViewStateOptionKey) is not { Length: > 0 } text) return;
        var values = text.Split(';', StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.Split('=', 2)).Where(p => p.Length == 2)
            .ToDictionary(p => p[0].Trim(), p => p[1].Trim(), StringComparer.OrdinalIgnoreCase);
        double D(string k, double d) => values.TryGetValue(k, out var v) && double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var r) ? r : d;
        int I(string k, int d) => values.TryGetValue(k, out var v) && int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out var r) ? r : d;

        // A session always starts following you (older versions saved follow=0 after browsing; it is ignored).
        View.FollowCurrentRoom = true;
        if (View.FollowCurrentRoom && View.CurrentRoomId >= 0)
        {
            View.Scale = D("scale", View.Scale);
            View.CenterOnCurrentRoom();
        }
        else
        {
            var zone = I("zone", -1);
            if (_map?.Database.Zones.Get(zone) is not null) View.ShowZone(zone);
            View.Level = I("level", View.Level);
            View.Scale = D("scale", View.Scale);
            View.Center = new Point(D("x", View.Center.X), D("y", View.Center.Y));
        }
        OnPropertyChanged(nameof(FollowCurrentRoom));
    }

    // ------------------------------------------------------------------ view commands

    [RelayCommand]
    private void LevelUp() => View.LevelUp();

    [RelayCommand]
    private void LevelDown() => View.LevelDown();

    [RelayCommand]
    private void ZoomToFit()
    {
        View.PauseFollow();
        View.ZoomToFit(ViewportSize);
    }

    [RelayCommand]
    private void CenterOnMe()
    {
        if (!View.CenterOnCurrentRoom()) return;
        if (!FollowCurrentRoom) OnPropertyChanged(nameof(FollowCurrentRoom));
    }

    private bool CanUndo() => CanEditMap && _map!.Editor.CanUndo;

    private bool CanRedo() => CanEditMap && _map!.Editor.CanRedo;

    [RelayCommand(CanExecute = nameof(CanUndo))]
    private void Undo() => _map?.Editor.Undo();

    [RelayCommand(CanExecute = nameof(CanRedo))]
    private void Redo() => _map?.Editor.Redo();

    /// <summary>Double-click / "Walk here": walks to the room; the result is reported through the mapper's status.</summary>
    public WalkResult WalkTo(int roomId) => _mapper?.WalkTo(roomId) ?? WalkResult.NoMap;

    /// <summary>"Set as current room" (#TELEPORT).</summary>
    public bool Teleport(int roomId)
    {
        var ok = _mapper?.Teleport(roomId) ?? false;
        if (ok) RefreshStatus();
        return ok;
    }

    /// <summary>Deletes a room (undoable).</summary>
    public void DeleteRoom(int roomId)
    {
        if (_map?.Database.GetRoom(roomId) is null || !CanEditMap) return;
        if (_map.CurrentRoomId == roomId) _mapper?.Teleport(-1);
        View.Select(-1);
        _map.Editor.DeleteRoom(roomId);
    }

    /// <summary>
    /// Opens Room Properties for a room: a window that is not modal, one per mapper. Already open, it comes to the front
    /// and shows the room. Its changes are written to the map as they are made (each one undo step); while it is open, the
    /// room selected on the map is shown in it (<see cref="OnSelectionChanged"/>), and the room it moves to (its compass,
    /// Go To Room) is selected on the map. Its Edit Scripts button closes it and opens the room's folder in the settings
    /// editor. True when the window shows the room (a task for its callers, which used to wait for a modal dialog).
    /// </summary>
    public Task<bool> EditRoomAsync(int roomId) => EditRoomAsync(roomId, -1);

    /// <summary>A room's properties; with <paramref name="exitId"/>, on its Exits page with that link selected.</summary>
    public Task<bool> EditRoomAsync(int roomId, int exitId)
    {
        if (_map?.Database.GetRoom(roomId) is not { } room || _showRoomProperties is null) return Task.FromResult(false);
        if (_roomProperties is { } open)
        {
            open.Show(room.Id, exitId);
            open.Activate();
            return Task.FromResult(true);
        }
        var vm = new RoomPropertiesViewModel(_map, room, _mapper);
        if (Dialogs is { } dialogs) vm.ConfirmClearFlag = (title, question) => dialogs.ConfirmAsync(title, question, "Clear");
        vm.Show(room.Id, exitId);
        vm.RoomShown += id => View.Select(id);
        vm.Closed += () => OnRoomPropertiesClosed(vm);
        _roomProperties = vm;
        _showRoomProperties(vm);
        return Task.FromResult(true);
    }

    /// <summary>The open Room Properties window's view model, or null.</summary>
    public RoomPropertiesViewModel? RoomProperties => _roomProperties;

    private void OnRoomPropertiesClosed(RoomPropertiesViewModel vm)
    {
        if (_roomProperties == vm) _roomProperties = null;
        RefreshStatus();
        if (vm.OpenScriptEditor) EditRoomScript(vm.Room.Id);
    }

    /// <summary>
    /// The map's selection changed: an open Room Properties window shows the one room selected (or the room of the one link
    /// selected, on that link), as cMUD's follows the map. The room it shows itself is selected already, so nothing loops.
    /// </summary>
    private void OnSelectionChanged(object? sender, EventArgs e)
    {
        if (_roomProperties is not { } open || _map is null) return;
        if (View.SelectedRoomIds.Count == 1) open.Show(View.SelectedRoomIds.First());
        else if (View.SelectedRoomIds.Count == 0 && View.SelectedExitIds.Count == 1 && _map.Database.Exits.Get(View.SelectedExitIds.First()) is { } exit)
            open.Show(exit.FromId, exit.Id);
    }

    /// <summary>
    /// Tools › Room Properties: the selected room's properties (the current room's when none or several are selected);
    /// false without a room to show.
    /// </summary>
    public Task<bool> EditSelectedOrCurrentRoomAsync() =>
        EditRoomAsync(View.SelectedRoomId >= 0 ? View.SelectedRoomId : View.CurrentRoomId);

    /// <summary>
    /// The ⋯ menu's (and Options ›) Map Preferences: the map's and this session's mapper preferences, at their first page
    /// (<see cref="ShowMapPreferencesAsync"/>).
    /// </summary>
    [RelayCommand]
    private Task ShowPreferencesAsync() => ShowMapPreferencesAsync(null);

    // ------------------------------------------------------------------ edit mode

    /// <summary>
    /// Edit mode (cMUD: the map unlocked, with its drawing tools): drag rooms and labels, draw links from room edges, add
    /// rooms and labels. It is the inverse of <c>%maplocked</c>, which follows the mapper mode (Map mode unlocks).
    /// </summary>
    public bool EditMode
    {
        get => View.EditMode;
        set
        {
            if (_map is null || View.EditMode == value) return;
            View.EditMode = value;
            _syncingLock = true;
            try
            {
                _map.Locked = !value;
            }
            finally
            {
                _syncingLock = false;
            }
            if (!value) View.Tool = MapEditTool.Select;
            OnPropertyChanged();
            if (value) OfferConfigWizard();
        }
    }

    [RelayCommand]
    private void ToggleEditMode() => EditMode = !EditMode;

    /// <summary>What a command that changes the map says while the map is locked.</summary>
    public const string LockedHint = "Turn on Edit map to change the map";

    /// <summary>
    /// The map may be changed: a map is open and Edit map is on (the map unlocked, <c>%maplocked</c> off). The master switch
    /// for every change, whatever makes it: the menus, the toolbars, the context menus, the keys, dragging, Room Properties,
    /// the spreadsheet, Map mode's automapping and scripts (<see cref="AzMud.Mapper.Services.MapService.EnforceLock"/>).
    /// </summary>
    public bool CanEditMap => _map is not null && EditMode;

    /// <summary>The tooltip of a command that changes the map: null while it can, else <see cref="LockedHint"/>.</summary>
    public string? EditLockTip => CanEditMap ? null : LockedHint;

    /// <summary>The commands that change the map read <see cref="CanEditMap"/> again.</summary>
    private void RefreshEditState()
    {
        OnPropertyChanged(nameof(CanEditMap));
        OnPropertyChanged(nameof(EditLockTip));
        OnPropertyChanged(nameof(CanEditSpreadsheet));
        UndoCommand.NotifyCanExecuteChanged();
        RedoCommand.NotifyCanExecuteChanged();
        DeleteSelectionCommand.NotifyCanExecuteChanged();
        RoomPane.RefreshEditState();
    }

    public static IReadOnlyList<MapEditTool> Tools { get; } = [MapEditTool.Select, MapEditTool.AddRoom, MapEditTool.AddLabel];

    public MapEditTool Tool
    {
        get => View.Tool;
        set => View.Tool = value; // notifies through OnViewPropertyChanged
    }

    public bool IsSelectTool
    {
        get => Tool == MapEditTool.Select;
        set { if (value) Tool = MapEditTool.Select; }
    }

    public bool IsAddRoomTool
    {
        get => Tool == MapEditTool.AddRoom;
        set { if (value) Tool = MapEditTool.AddRoom; }
    }

    public bool IsAddLabelTool
    {
        get => Tool == MapEditTool.AddLabel;
        set { if (value) Tool = MapEditTool.AddLabel; }
    }

    /// <summary>The room kinds of the map (for the kind picker).</summary>
    public IReadOnlyList<MapRoomKind> RoomKinds => _map?.Database.RoomKinds.OrderBy(k => k.Id).ToList() ?? [];

    /// <summary>The standard room colours (for the colour picker).</summary>
    public IReadOnlyList<RoomColorChoice> RoomColors => RoomColorChoice.Standard;

    private bool HasSelection() => CanEditMap && View.SelectedRoomIds.Count + View.SelectedExitIds.Count + View.SelectedLabelIds.Count > 0;

    /// <summary>Deletes the selected rooms, links and labels (one undo step).</summary>
    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void DeleteSelection() => View.DeleteSelection();

    private void OnRoomsDeleting(object? sender, IReadOnlyCollection<int> rooms)
    {
        if (_map is not null && rooms.Contains(_map.CurrentRoomId)) _mapper?.Teleport(-1);
    }

    /// <summary>Adds a room at a map position (snapped to the grid) on the displayed level.</summary>
    public MapRoom? CreateRoomAt(Point map) => View.CreateRoomAt(map);

    /// <summary>The rooms an action applies to: the selection when it contains <paramref name="roomId"/>, else that room.</summary>
    public IReadOnlyList<int> TargetRooms(int roomId) =>
        View.SelectedRoomIds.Contains(roomId) ? View.SelectedRoomIds.ToList() : [roomId];

    public void SetRoomColor(int roomId, CmudColor color) => View.SetRoomColor(TargetRooms(roomId), color);

    public void SetRoomKind(int roomId, int kindId) => View.SetRoomKind(TargetRooms(roomId), kindId);

    /// <summary>Links the single selected room to <paramref name="roomId"/> (context menu), in the directions between them.</summary>
    public MapExit? LinkSelectedRoomTo(int roomId) =>
        View.SelectedRoomId is >= 0 and var fromId ? LinkRoomsBetween(fromId, roomId) : null;

    /// <summary>Links two rooms two-way, leaving each towards the other (the compass direction between them on the map).</summary>
    public MapExit? LinkRoomsBetween(int fromId, int toId)
    {
        if (_map is null || fromId == toId) return null;
        var from = _map.Database.GetRoom(fromId);
        var to = _map.Database.GetRoom(toId);
        if (from is null || to is null) return null;
        var dir = MapViewModel.DirectionBetween(from, to);
        return View.LinkRooms(fromId, dir, toId, dir.Reverse());
    }

    public void DeleteLink(int exitId) => View.DeleteLink(exitId);

    public void SetOneWay(int exitId) => View.SetOneWay(exitId);

    public void SetTwoWay(int exitId) => View.SetTwoWay(exitId);

    public void SetDoor(int exitId, DoorKind kind) => View.SetDoor(exitId, kind);

    /// <summary>"Add Bend Here" (link menu, or double-click a link): a bend at the map position, snapped.</summary>
    public int AddBendAt(int exitId, Point map) => View.AddBendAt(exitId, map);

    /// <summary>"Remove Bend" (bend handle menu, or Delete with the bend selected).</summary>
    public bool RemoveBend(int exitId, int index) => View.RemoveBend(exitId, index);

    /// <summary>"Straighten Link": removes every bend of the link.</summary>
    public bool StraightenLink(int exitId) => View.StraightenLink(exitId);

    /// <summary>
    /// "Move…" (room menu, Ctrl+M): cMUD's Move Selection dialog for the room, or the selection with its labels; each
    /// move is one undo step, and the view shows the room's new level with the rooms still selected.
    /// </summary>
    public async Task<bool> MoveRoomsAsync(int roomId)
    {
        if (_map is null || Dialogs is null || !CanEditMap) return false;
        var rooms = TargetRooms(roomId);
        IReadOnlyList<int> labels = View.SelectedRoomIds.Contains(roomId) ? View.SelectedLabelIds.ToList() : [];
        var vm = new MoveRoomsViewModel(_map, rooms, labels, View.ZoneId, View.Level);
        await Dialogs.ShowMoveRoomsAsync(vm);
        if (!vm.Accepted) return false;
        if (_map.Database.GetRoom(roomId) is { } moved) View.Level = moved.Z; // the view follows the room to its level
        return true;
    }

    /// <summary>Asks for the door name of a link and sets it on both halves.</summary>
    public async Task EditDoorNameAsync(int exitId)
    {
        if (_map?.Database.Exits.Get(exitId) is not { } exit || Dialogs is null || !CanEditMap) return;
        var name = await Dialogs.PromptTextAsync("Door Name", "Name of the door (used as %2 in the open-door command):", exit.DoorName);
        if (name is not null) View.SetDoorName(exitId, name);
    }

    /// <summary>Asks for the text of a new label at a map position.</summary>
    public async Task<MapLabel?> AddLabelAsync(Point map)
    {
        if (Dialogs is null || !CanEditMap) return null;
        var text = await Dialogs.PromptTextAsync("Add Label", "Label text:", "");
        return text is { Length: > 0 } ? View.AddLabel(map, text) : null;
    }

    /// <summary>Asks for a label's new text (empty deletes it).</summary>
    public async Task EditLabelAsync(int labelId)
    {
        if (_map?.Database.Labels.Get(labelId) is not { } label || Dialogs is null || !CanEditMap) return;
        var text = await Dialogs.PromptTextAsync("Edit Label", "Label text (empty deletes the label):", label.Text);
        if (text is not null) View.SetLabelText(labelId, text);
    }

    public void DeleteLabel(int labelId) => View.SetLabelText(labelId, "");

    /// <summary>"Move Rooms to Zone": the rooms (the selection, or <paramref name="roomId"/>) move to an existing zone.</summary>
    public void MoveRoomsToZone(int roomId, int zoneId) => View.MoveRoomsToZone(TargetRooms(roomId), zoneId);

    /// <summary>"Move Rooms to Zone › New Zone…": asks for a name, creates the zone and moves the rooms (one undo step).</summary>
    public async Task<MapZone?> MoveRoomsToNewZoneAsync(int roomId)
    {
        if (_map is null || Dialogs is null || !CanEditMap) return null;
        var rooms = TargetRooms(roomId);
        var name = await Dialogs.PromptTextAsync("New Zone", "Name of the new zone:", "");
        if (name is not { Length: > 0 } || name.Trim().Length == 0) return null;
        MapZone zone;
        using (_map.Editor.Group("Move rooms to new zone"))
        {
            zone = _map.Editor.AddZone(name.Trim(), View.Zone?.ParentId ?? -1);
            _map.Editor.MoveRoomsToZone(rooms, zone.Id);
        }
        View.ClearSelection();
        return zone;
    }

    /// <summary>Opens Zone Properties for the displayed zone (or <paramref name="zoneId"/>).</summary>
    public async Task<bool> EditZoneAsync(int? zoneId = null)
    {
        if (_map?.Database.Zones.Get(zoneId ?? View.ZoneId) is not { } zone || Dialogs is null) return false;
        if (!CanEditMap)
        {
            ActionText = MapLockedException.DefaultMessage;
            return false;
        }
        var vm = new ZonePropertiesViewModel(_map, zone);
        if (!await Dialogs.ShowZonePropertiesAsync(vm)) return false;
        RefreshZones();
        View.Invalidate();
        return true;
    }

    [RelayCommand]
    private Task EditZone() => EditZoneAsync();
}

internal static class MapViewModelExtensions
{
    /// <summary>The tracked room record, or null.</summary>
    public static MapRoom? CurrentRoom(this MapViewModel view) => view.Database?.GetRoom(view.CurrentRoomId);
}
