using System.ComponentModel;
using System.Globalization;
using AzMud.App.Mapping;
using AzMud.App.ViewModels;
using AzMud.Client;
using AzMud.Core.Model;
using AzMud.Core.Scripting;
using AzMud.Mapper.Model;
using AzMud.Mapper.UI;
using AzMud.Mobile.Views;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Threading;
using Button = Avalonia.Controls.Button;
using MenuItem = Avalonia.Controls.MenuItem;

namespace AzMud.App.Views;

/// <summary>
/// The map panel's simple layout (the usual one): one search for areas and rooms, a row of places (Healer, Recall, Portal
/// room, Saved) and Edit map above the map; over the map the level and zoom buttons, and a card for the room clicked (Go,
/// Save) or for the walk under way (how far, Stop). cMUD's menu bar, main toolbar and zone row are kept out of sight in
/// it, as they are: ⋯ › All Toolbars brings them back for good (Profile.Options), Edit map's All Menus for a while.
/// Its colours are the app theme's (the Map*Brush resources; <see cref="AzMud.App.Themes.MapThemes"/>).
/// </summary>
internal sealed class MapSimpleLayout
{
    /// <summary><see cref="Profile.Options"/> key: "off" shows cMUD's toolbars instead.</summary>
    public const string OptionKey = "azmud.mapper.simple";

    /// <summary>The saved rooms, as on phones and tablets (the same option, so an exported session keeps them).</summary>
    public const string SavedOptionKey = "map.saved";

    /// <summary>Under this width the places are icons only (a docked map).</summary>
    private const double NarrowWidth = 700;

    /// <summary>Under this width the search has a row of its own above them (docked beside the output).</summary>
    private const double StackedWidth = 460;

    /// <summary>The toolbar's Edit map icon (Styles/ToolbarIcons.axaml: not to be found yet while the panel is made).</summary>
    private static readonly Geometry Pencil = StreamGeometry.Parse("M3,21 L4.6,15.6 L15.3,4.9 L19.1,8.7 L8.4,19.4 Z M16.4,3.8 L17.9,2.3 A1.4,1.4 0 0 1 19.9,2.3 L21.7,4.1 A1.4,1.4 0 0 1 21.7,6.1 L20.2,7.6 Z");

    /// <summary>With no move for this long, a walk says so and offers to go on (a fight, a closed door, no moves left).</summary>
    private static readonly TimeSpan Stalled = TimeSpan.FromSeconds(10);

    private readonly MapPanel _panel;
    private readonly MapView _canvas;
    private readonly StackPanel _classic = new();
    private readonly Panel _statusGo = new();
    private readonly Border _bar;
    private readonly TextBox _find;
    private readonly Border _resultsBox;
    private readonly StackPanel _results = new() { Spacing = 1 };
    private readonly Button _healer, _recall, _portal, _saved, _more, _allMenus, _levelUp, _levelDown, _go, _save, _goOn, _stop;
    private readonly ToggleButton _edit;
    private readonly List<TextBlock> _labels = [];
    private readonly StackPanel _editGroup, _zoom;
    private readonly Border _card, _track;
    private readonly Border _fill = new() { Height = 5, CornerRadius = new CornerRadius(3), HorizontalAlignment = HorizontalAlignment.Left };
    private readonly TextBlock _title = new() { FontSize = 16, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _where = new() { FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(2) };
    private MapperViewModel? _vm;
    private bool _showMenus, _stacked;
    private (int Target, int Steps, DateTime LastMove)? _trip;

    public MapSimpleLayout(MapPanel panel)
    {
        _panel = panel;
        _canvas = panel.MapView;
        var root = (DockPanel)panel.Content!;
        T Part<T>(string name) where T : Control => panel.FindControl<T>(name)!;

        // cMUD's rows move, as they are, into one stack that shows or hides as a whole (each keeps its own switch).
        foreach (var row in new Control[] { panel.Menu, Part<Border>("MainToolbar"), Part<Border>("ZoneBar") })
        {
            root.Children.Remove(row);
            _classic.Children.Add(row);
        }
        DockPanel.SetDock(_classic, Avalonia.Controls.Dock.Top);
        // The status bar's Go: the card has one here.
        var statusGo = Part<Button>("GoButton");
        var status = (DockPanel)statusGo.Parent!;
        var at = status.Children.IndexOf(statusGo);
        status.Children.Remove(statusGo);
        DockPanel.SetDock(_statusGo, Avalonia.Controls.Dock.Right);
        _statusGo.Children.Add(statusGo);
        status.Children.Insert(at, _statusGo);

        // ---- the bar
        _find = new TextBox
        {
            Name = "SimpleFindBox", PlaceholderText = "Where to? Area or room", MinHeight = 32, FontSize = 13, CornerRadius = new CornerRadius(8),
            VerticalContentAlignment = VerticalAlignment.Center, MinWidth = 60, MaxWidth = 380,
            InnerLeftContent = Tinted(new PathIcon { Data = Icons.Search, Width = 14, Height = 14, Margin = new Thickness(10, 0, 2, 0) }, "SubtleForegroundBrush"),
        };
        _find.TextChanged += (_, _) => Find(_find.Text ?? "");
        _find.KeyDown += OnFindKey;
        _healer = Tool(Icons.Healer, "Healer", "Go to your clan's healer", () => ReadPlace(p => p.Healer, "healer", "sethealer"));
        _recall = Tool(Icons.Recall, "Recall", "Send your clan's recall", Recall);
        _portal = Tool(Icons.Portal, "Portal room", "Go to your clan's portal room", () => ReadPlace(p => p.Portal, "portal room", "setportalroom"));
        _saved = Tool(Icons.Star, "Saved", "The rooms you saved", ShowSaved);
        _more = Tool(Icons.More, null, "More: areas, zoom, map preferences, all toolbars", () => Menu(_more!, MoreItems()));
        _edit = new ToggleButton { Content = Caption(Pencil, "Edit map"), Focusable = false };
        Style(_edit);
        _labels.AddRange(((Panel)_edit.Content).Children.OfType<TextBlock>());
        ToolTip.SetTip(_edit, "Edit map: the drawing tools, and all the menus");
        _edit.Click += (_, _) =>
        {
            if (_vm is not null) _vm.EditMode = _edit.IsChecked == true;
            Refresh();
        };
        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { _edit, _more } };
        var places = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(8, 0), Children = { _healer, _recall, _portal, _saved } };
        DockPanel.SetDock(right, Avalonia.Controls.Dock.Right);
        DockPanel.SetDock(places, Avalonia.Controls.Dock.Right);
        // The search takes what the buttons leave, up to its widest; the buttons stay beside it.
        var row1 = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*,Auto"), RowDefinitions = new RowDefinitions("Auto,Auto") };
        row1.ColumnDefinitions[0] = new ColumnDefinition(new GridLength(1000, GridUnitType.Star)) { MaxWidth = 380 };
        Grid.SetColumn(places, 1);
        Grid.SetColumn(right, 3);
        row1.Children.AddRange([_find, places, right]);
        _bar = new Border { Child = row1, Padding = new Thickness(8, 7), BorderThickness = new Thickness(0, 0, 0, 1) };
        Paint(_bar, Border.BackgroundProperty, "PanelBackgroundBrush");
        Paint(_bar, Border.BorderBrushProperty, "ChromeBorderBrush");
        DockPanel.SetDock(_bar, Avalonia.Controls.Dock.Top);
        root.Children.Insert(0, _bar);
        root.Children.Insert(0, _classic);

        // ---- the drawing tools' row gets the room's properties and all the menus
        _allMenus = Tool(null, "All menus", "Show the map's menus and toolbars", () =>
        {
            _showMenus = !_showMenus;
            Refresh();
        });
        var properties = Tool(null, "Room properties", "The selected room's properties, else your room's (Ctrl-P)", () => _vm?.RoomPropertiesCommand.Execute(null));
        foreach (var b in new[] { properties, _allMenus }) (b.MinHeight, b.FontSize, b.Padding) = (24, 12, new Thickness(9, 0));
        _editGroup = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(8, 0, 0, 0), Children = { properties, _allMenus } };
        ((WrapPanel)Part<Border>("DrawBar").Child!).Children.Add(_editGroup);

        // ---- over the map
        _resultsBox = Floating(new ScrollViewer { Content = _results, MaxHeight = 360, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled }, 5);
        (_resultsBox.HorizontalAlignment, _resultsBox.VerticalAlignment, _resultsBox.Margin, _resultsBox.Width) =
            (HorizontalAlignment.Left, VerticalAlignment.Top, new Thickness(8, 6), 340);
        _resultsBox.IsVisible = false;
        _levelUp = Over(Icons.ChevronUp, "Level up", () => _vm?.LevelUpCommand.Execute(null));
        _levelDown = Over(Icons.ChevronDown, "Level down", () => _vm?.LevelDownCommand.Execute(null));
        var me = Over(Icons.Me, "Show me", ShowMe);
        Paint(me, TemplatedControl.BackgroundProperty, "MapGoBrush");
        Paint(me, TemplatedControl.ForegroundProperty, "MapGoForegroundBrush");
        _zoom = new StackPanel
        {
            Spacing = 6, Margin = new Thickness(12), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
            Children =
            {
                _levelUp, _levelDown, Over(Icons.Plus, "Zoom in", () => _vm?.ZoomInCommand.Execute(null)),
                Over(Icons.Minus, "Zoom out", () => _vm?.ZoomOutCommand.Execute(null)), me,
            },
        };
        _go = Big(Icons.Go, "Go", GoToPicked, "MapGoBrush", "MapGoForegroundBrush");
        _go.HorizontalAlignment = HorizontalAlignment.Stretch;
        _save = Big(Icons.Star, "Save", ToggleSaved, "PanelBackgroundBrush", "TitleBarForegroundBrush");
        _goOn = Big(Icons.Go, "Go on", GoOn, "PanelBackgroundBrush", "TitleBarForegroundBrush");
        _stop = Big(Icons.Stop, "Stop", Stop, "MapStopBrush", null);
        _stop.Foreground = Brushes.White;
        _stop.HorizontalAlignment = HorizontalAlignment.Stretch;
        foreach (var quiet in new[] { _save, _goOn })
        {
            quiet.BorderThickness = new Thickness(1);
            Paint(quiet, TemplatedControl.BorderBrushProperty, "ChromeBorderBrush");
            quiet.Margin = new Thickness(8, 0, 0, 0);
            Grid.SetColumn(quiet, 1);
        }
        Tinted(_title, "TitleBarForegroundBrush");
        Tinted(_where, "SubtleForegroundBrush");
        Paint(_fill, Border.BackgroundProperty, "MapGoBrush");
        _track = new Border { Height = 5, CornerRadius = new CornerRadius(3), Child = _fill };
        Paint(_track, Border.BackgroundProperty, "MapTrackBrush");
        _track.SizeChanged += (_, _) => ShowCard();
        var buttons = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { _go, _stop, _save, _goOn } };
        _card = Floating(new StackPanel { Spacing = 10, Children = { new StackPanel { Children = { _title, _where } }, _track, buttons } }, 13);
        (_card.HorizontalAlignment, _card.VerticalAlignment, _card.Margin) = (HorizontalAlignment.Left, VerticalAlignment.Bottom, new Thickness(12));
        var over = (Grid)_canvas.Parent!;
        over.Children.AddRange([_zoom, _card, _resultsBox]);

        _canvas.SizeChanged += (_, e) =>
        {
            // The card leaves the buttons on the right their place.
            _card.Width = Math.Clamp(e.NewSize.Width - 24 - 46, 150, 350);
            _resultsBox.Width = Math.Clamp(e.NewSize.Width - 16, 120, 380);
        };
        _bar.SizeChanged += (_, e) =>
        {
            var narrow = e.NewSize.Width < NarrowWidth;
            foreach (var label in _labels) label.IsVisible = !narrow;
            var stacked = e.NewSize.Width < StackedWidth;
            if (_stacked == stacked) return;
            _stacked = stacked;
            Grid.SetColumnSpan(_find, stacked ? 4 : 1);
            _find.MaxWidth = stacked ? double.PositiveInfinity : 380;
            row1.ColumnDefinitions[0] = stacked ? new ColumnDefinition(GridLength.Auto) : new ColumnDefinition(new GridLength(1000, GridUnitType.Star)) { MaxWidth = 380 };
            Grid.SetRow(places, stacked ? 1 : 0);
            Grid.SetRow(right, stacked ? 1 : 0);
            places.Margin = stacked ? new Thickness(0, 6, 6, 0) : new Thickness(8, 0);
            right.Margin = stacked ? new Thickness(0, 6, 0, 0) : default;
        };
        _bar.PointerEntered += (_, _) => RefreshPlaces();
        _timer.Tick += (_, _) => ShowCard();
        panel.AttachedToVisualTree += (_, _) => _timer.Start();
        panel.DetachedFromVisualTree += (_, _) => _timer.Stop();
        panel.DataContextChanged += (_, _) => Attach();
        Attach();
    }

    /// <summary>The simple layout shows (else cMUD's toolbars do).</summary>
    public bool IsOn => Options?.GetValueOrDefault(OptionKey) != "off";

    private Profile? Profile => _vm?.Mapper?.Profile;

    private Dictionary<string, string>? Options => Profile?.Options;

    private ClientSession? Client => _vm?.Mapper?.Client is { IsConnected: true } client ? client : null;

    /// <summary>The session has the travel scripts: they recall and take portals, so any room can be gone to.</summary>
    private bool CanTravel => Profile?.FindAlias("travel") is not null;

    private void Attach()
    {
        if (ReferenceEquals(_vm, _panel.DataContext)) return;
        if (_vm is not null)
        {
            _vm.PropertyChanged -= OnChanged;
            _vm.View.TripRoomIds = null;
        }
        _vm = _panel.DataContext as MapperViewModel;
        _trip = null;
        if (_vm is not null) _vm.PropertyChanged += OnChanged;
        Refresh();
    }

    private void OnChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(MapperViewModel.Mapper) or nameof(MapperViewModel.HasMap) or nameof(MapperViewModel.EditMode):
                Refresh();
                break;
            case nameof(MapperViewModel.CurrentRoom):
                Moved();
                break;
            case nameof(MapperViewModel.CanGoToSelected):
                Picked();
                break;
            case nameof(MapperViewModel.LevelCaption) or nameof(MapperViewModel.SelectedZone):
                ShowLevels();
                break;
        }
    }

    /// <summary>What shows: the simple layout or cMUD's rows, and the parts Edit map brings.</summary>
    private void Refresh()
    {
        var on = IsOn;
        var map = _vm?.HasMap == true;
        var editing = _vm?.EditMode == true;
        if (!editing) _showMenus = false;
        // Without a map, the menus are how one is opened or made.
        _classic.IsVisible = !on || editing && _showMenus || !map;
        _bar.IsVisible = on && map;
        _zoom.IsVisible = on && map;
        _statusGo.IsVisible = !on;
        _editGroup.IsVisible = on;
        _edit.IsChecked = editing;
        Caption(_edit, editing ? "Done editing" : "Edit map");
        if (!on || !map) CloseFind();
        RefreshPlaces();
        ShowLevels();
        ShowCard();
    }

    private void RefreshPlaces() => _healer.IsVisible = _portal.IsVisible = CanTravel;

    private void ShowLevels()
    {
        if (_vm is null) return;
        var levels = _vm.View.Levels;
        _levelUp.IsVisible = _levelDown.IsVisible = levels.Count > 1;
        _levelUp.IsEnabled = levels.Any(l => l > _vm.View.Level);
        _levelDown.IsEnabled = levels.Any(l => l < _vm.View.Level);
    }

    /// <summary>⋯ here, and cMUD's ⋯ when its toolbars show: switches between the two layouts.</summary>
    public MenuItem LayoutItem()
    {
        var item = Item("All Toolbars and Menus", () => SetOn(!IsOn));
        item.ToggleType = MenuItemToggleType.CheckBox;
        item.IsChecked = !IsOn;
        return item;
    }

    public void SetOn(bool on)
    {
        if (Options is not { } options) return;
        if (on) options.Remove(OptionKey);
        else options[OptionKey] = "off";
        _vm?.SaveProfile?.Invoke();
        Refresh();
    }

    private List<Control> MoreItems()
    {
        if (_vm is not { } vm) return [];
        var follow = Item("Keep My Location Centred", () => vm.ToggleFollowCurrentRoomCommand.Execute(null));
        follow.ToggleType = MenuItemToggleType.CheckBox;
        follow.IsChecked = vm.FollowCurrentRoom;
        return
        [
            Item(vm.ShowSidePane ? "Hide Areas and Nearby Rooms" : "Areas and Nearby Rooms", () => vm.ToggleSidePaneCommand.Execute(null)),
            new Separator(),
            follow,
            Item("Zoom to Fit", () => vm.ZoomToFitCommand.Execute(null)),
            Item("Whole Area", () => vm.ZoneOverviewCommand.Execute(null)),
            new Separator(),
            Item("Map Preferences…", () => vm.ShowPreferencesCommand.Execute(null)),
            Item("Open Map…", () => vm.OpenMapCommand?.Execute(null)),
            new Separator(),
            LayoutItem(),
        ];
    }

    // ------------------------------------------------------------------ finding

    /// <summary>Edit › Find Room, Ctrl-F: the search here (false: the simple layout is off, cMUD's search field is used).</summary>
    public bool FocusFind()
    {
        if (!IsOn || _vm is null) return false;
        _vm.CloseSearchCommand.Execute(null);
        _find.Focus();
        _find.SelectAll();
        return true;
    }

    private void OnFindKey(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            CloseFind();
            _canvas.Focus();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && _results.Children.OfType<Button>().FirstOrDefault() is { } first)
        {
            first.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            e.Handled = true;
        }
    }

    private void Find(string text)
    {
        text = text.Trim();
        _results.Children.Clear();
        if (_vm?.Map?.Database is not { } db || text.Length < 2)
        {
            _resultsBox.IsVisible = false;
            return;
        }
        foreach (var zone in db.Zones.Where(z => z.Name.Contains(text, StringComparison.OrdinalIgnoreCase) && db.RoomsInZone(z.Id).Count > 0)
                     .OrderBy(z => !z.Name.StartsWith(text, StringComparison.OrdinalIgnoreCase)).ThenBy(z => z.Name, StringComparer.OrdinalIgnoreCase).Take(12))
        {
            var id = zone.Id;
            AddResult(zone.Name, $"Area · {db.RoomsInZone(id).Count} rooms", () => _vm.ShowZoneCommand.Execute(id));
        }
        foreach (var room in db.Rooms.Where(r => !r.IsDeleted && r.Name.Contains(text, StringComparison.OrdinalIgnoreCase)).Take(30)) AddRoom(room);
        if (_results.Children.Count == 0) AddNote("Nothing by that name.");
        _resultsBox.IsVisible = true;
    }

    private void ShowSaved()
    {
        if (_vm?.Map?.Database is not { } db) return;
        if (_resultsBox.IsVisible)
        {
            CloseFind();
            return;
        }
        _results.Children.Clear();
        foreach (var id in Saved())
            if (db.GetRoom(id) is { } room) AddRoom(room);
        if (_results.Children.Count == 0) AddNote("Click a room on the map, then Save, to keep it here.");
        _resultsBox.IsVisible = true;
    }

    private void AddRoom(MapRoom room) => AddResult(NameOf(room), room.Zone?.Name ?? "", () =>
    {
        _vm!.View.PauseFollow();
        _vm.View.CenterOnRoom(room.Id);
        _vm.View.Select(room.Id);
    });

    private void AddResult(string title, string detail, Action act)
    {
        var button = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left, Background = Brushes.Transparent,
            BorderThickness = new Thickness(0), Padding = new Thickness(8, 4), Focusable = false,
            Content = new StackPanel
            {
                Children =
                {
                    Tinted(new TextBlock { Text = title, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis }, "TitleBarForegroundBrush"),
                    Tinted(new TextBlock { Text = detail, FontSize = 11.5, TextTrimming = TextTrimming.CharacterEllipsis }, "SubtleForegroundBrush"),
                },
            },
        };
        button.Click += (_, _) =>
        {
            CloseFind();
            act();
        };
        _results.Children.Add(button);
    }

    private void AddNote(string text) =>
        _results.Children.Add(Tinted(new TextBlock { Text = text, FontSize = 13, Margin = new Thickness(8, 6), TextWrapping = TextWrapping.Wrap }, "SubtleForegroundBrush"));

    private void CloseFind()
    {
        _find.Text = "";
        _results.Children.Clear();
        _resultsBox.IsVisible = false;
    }

    // ------------------------------------------------------------------ the card: a room clicked, or the walk

    private void Picked()
    {
        if (_trip is null && IsOn && _vm is { EditMode: false } vm)
            vm.View.PathRoomIds = vm.SelectedOtherRoom is { } room ? Way(room.Id) ?? [] : [];
        ShowCard();
    }

    private void Moved()
    {
        if (_trip is { } trip && _vm is { } vm)
        {
            if (vm.View.CurrentRoomId == trip.Target)
            {
                _trip = null;
                vm.View.TripRoomIds = null;
                vm.View.PathRoomIds = [];
            }
            else
            {
                _trip = trip with { LastMove = DateTime.UtcNow };
                // Still on the way drawn: it stays, the part walked dimmed. Else (a recall, a portal) the way from here.
                if (vm.View.TripRoomIds?.Contains(vm.View.CurrentRoomId) != true) vm.View.TripRoomIds = Way(trip.Target);
            }
        }
        ShowCard();
    }

    /// <summary>The rooms from here to a room, in order, or null when the map has no way.</summary>
    private IReadOnlyList<int>? Way(int roomId) =>
        _vm?.Map is { } map && _vm.View.CurrentRoomId is >= 0 and var here && here != roomId && map.Way(here, roomId)?.Rooms is { Count: > 1 } rooms
            ? rooms : null;

    private int StepsTo(int roomId) => Way(roomId) is { } way ? way.Count - 1 : 0;

    private void ShowCard()
    {
        if (_vm is not { HasMap: true, EditMode: false } vm || !IsOn)
        {
            _card.IsVisible = false;
            return;
        }
        var walking = _trip is not null;
        var room = walking ? vm.Map!.Database.GetRoom(_trip!.Value.Target) : vm.SelectedOtherRoom;
        _card.IsVisible = room is not null;
        if (room is null) return;
        _title.Text = NameOf(room);
        ToolTip.SetTip(_title, NameOf(room));
        _go.IsVisible = _save.IsVisible = !walking;
        _stop.IsVisible = _track.IsVisible = walking;
        _goOn.IsVisible = false;
        var steps = StepsTo(room.Id);
        if (_trip is { } trip)
        {
            if (steps > trip.Steps) _trip = trip = trip with { Steps = steps };
            var still = DateTime.UtcNow - trip.LastMove > Stalled;
            var left = steps == 0 ? "On the way" : steps == 1 ? "1 step to go" : $"{steps} steps to go";
            _where.Text = still ? left + " · not moving" : left;
            _goOn.IsVisible = still;
            _fill.Width = steps == 0 || trip.Steps == 0 ? 0 : _track.Bounds.Width * Math.Clamp(1 - steps / (double)trip.Steps, 0, 1);
            return;
        }
        var way = vm.View.CurrentRoomId < 0 ? "where you are isn't known: type look"
            : steps == 1 ? "1 step from you" : steps > 1 ? $"{steps} steps from you"
            : CanTravel ? "travel finds the way" : "no way there on the map";
        _where.Text = $"{room.Zone?.Name} · {way}";
        _go.IsEnabled = vm.View.CurrentRoomId >= 0 && (steps > 0 || CanTravel);
        Caption(_save, Saved().Contains(room.Id) ? "Saved" : "Save");
    }

    private void ShowMe()
    {
        if (_vm is null) return;
        if (_trip is null) _vm.View.Select(_vm.View.CurrentRoomId);
        _vm.CenterOnMeCommand.Execute(null);
    }

    // ------------------------------------------------------------------ going

    private void GoToPicked()
    {
        if (_vm?.SelectedOtherRoom is { } room) GoTo(room.Id);
    }

    private void GoOn()
    {
        if (_trip is { } trip) GoTo(trip.Target);
    }

    /// <summary>
    /// Goes to a room (Go, a double-click on it, a place): by the travel scripts when the session has them, else the map's
    /// own walk. False: the simple layout is off, and the caller walks as cMUD does.
    /// </summary>
    public bool GoTo(int roomId)
    {
        if (!IsOn || _vm is not { } vm || vm.Map is null) return false;
        if (vm.View.CurrentRoomId == roomId) return true;
        if (Client is null)
        {
            vm.ActionText = "Not connected.";
            return true;
        }
        _trip = (roomId, StepsTo(roomId), DateTime.UtcNow);
        vm.View.TripRoomIds = Way(roomId);
        if (CanTravel) Client.SubmitInput("travel " + roomId.ToString(CultureInfo.InvariantCulture));
        else
        {
            var result = vm.WalkTo(roomId);
            if (result is not (WalkResult.Started or WalkResult.Confirming))
            {
                _trip = null;
                vm.View.TripRoomIds = null;
            }
        }
        vm.CenterOnMeCommand.Execute(null);
        ShowCard();
        return true;
    }

    /// <summary>
    /// Stops the walk. With the travel scripts (DSL): "~" makes the game drop the commands it has not carried out yet, and
    /// the scripts forget the walk, so nothing starts it again (a portal still to enter, a door just opened, a recall landing).
    /// </summary>
    private void Stop()
    {
        _trip = null;
        _vm?.ClearQueueCommand.Execute(null);
        if (_vm is not null) (_vm.View.TripRoomIds, _vm.View.PathRoomIds) = (null, []);
        if (CanTravel && Client is { } client && Profile is { } profile)
        {
            client.SendKeys("~\r\n");
            client.RunScript("#STOP;#NODIR 1;#var TravelEnter \"\";#var TravelLandRoom \"\";#var WalkDest \"\";#var DoorGuard \"\";#var PortalPending \"\"",
                ScriptLanguage.ZScript, new ScriptContext());
            client.Post(() =>
            {
                foreach (var waiting in profile.All<Trigger>()
                             .Where(t => t.Has(TriggerFlags.Temporary) && t.Script.Contains("travelgo", StringComparison.OrdinalIgnoreCase)).ToList())
                    waiting.Parent?.Remove(waiting);
                client.NotifySettingsChanged(null);
            });
        }
        ShowCard();
    }

    // ------------------------------------------------------------------ the clan's places (the travel scripts' records)

    /// <summary>zScript expressions' values, worked out on the script thread and handed back on the UI thread (null: it can't be).</summary>
    private static void Evaluate(ClientSession client, string expression, Action<string?> result) => client.Post(() =>
    {
        string? value;
        try
        {
            value = client.GetEngine(ScriptLanguage.ZScript)?.Evaluate(expression, new ScriptContext());
        }
        catch (Exception)
        {
            value = null;
        }
        Dispatcher.UIThread.Post(() => result(value));
    });

    /// <summary>The character's affiliation in the travel scripts ("justice"), or null.</summary>
    private void AskClan(Action<ClientSession, string?> then)
    {
        if (Client is not { } client)
        {
            if (_vm is not null) _vm.ActionText = "Not connected.";
            return;
        }
        if (!CanTravel) then(client, null);
        else Evaluate(client, "@travelclan()", clan => then(client, clan is { Length: > 0 } && clan.All(c => char.IsLetterOrDigit(c) || c == '_') ? clan : null));
    }

    private void ReadPlace(Func<(string Healer, string Portal), string> place, string name, string command) => AskClan((client, clan) =>
    {
        if (clan is null)
        {
            if (_vm is not null) _vm.ActionText = "No affiliation set: type travelhelp.";
            return;
        }
        Evaluate(client, place(($"%db(@HealerRooms, {clan})", $"@PortalRoom_{clan}")), value =>
        {
            if (int.TryParse(value, out var room) && room > 0) GoTo(room);
            else if (_vm is not null) _vm.ActionText = $"No {name} recorded for {clan}: stand in it and type {command}.";
        });
    });

    private void Recall() => AskClan((client, clan) =>
    {
        if (clan is null) client.SubmitInput("recall");
        else Evaluate(client, $"%db(@RecallCmds, {clan})", command => client.SubmitInput(command is { Length: > 0 } ? command : "recall"));
    });

    private List<int> Saved() => (Options?.GetValueOrDefault(SavedOptionKey) ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries)
        .Select(id => int.TryParse(id, out var room) ? room : 0).Where(room => room > 0).ToList();

    private void ToggleSaved()
    {
        if (_vm?.SelectedOtherRoom is not { } room || Options is not { } options) return;
        var saved = Saved();
        if (!saved.Remove(room.Id)) saved.Insert(0, room.Id);
        options[SavedOptionKey] = string.Join('|', saved);
        _vm.SaveProfile?.Invoke();
        ShowCard();
    }

    // ------------------------------------------------------------------ building blocks

    private static string NameOf(MapRoom room) => room.Name.Length > 0 ? room.Name : "(unnamed room)";

    private static void Paint(Control control, AvaloniaProperty property, string brush) => control[!property] = new DynamicResourceExtension(brush);

    private static T Tinted<T>(T control, string brush) where T : Control
    {
        Paint(control, control is TextBlock ? TextBlock.ForegroundProperty : IconElement.ForegroundProperty, brush);
        return control;
    }

    private static void Style(Button button)
    {
        (button.MinHeight, button.Padding, button.CornerRadius, button.FontSize) = (32, new Thickness(10, 0), new CornerRadius(8), 13);
        button.VerticalContentAlignment = VerticalAlignment.Center;
        button.HorizontalContentAlignment = HorizontalAlignment.Center;
    }

    private static StackPanel Caption(Geometry? icon, string? text)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Center };
        if (icon is not null) row.Children.Add(new PathIcon { Data = icon, Width = 14, Height = 14 });
        if (text is not null) row.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
        return row;
    }

    private static void Caption(ContentControl button, string text)
    {
        if (button.Content is not Panel row || row.Children.OfType<TextBlock>().FirstOrDefault() is not { } label || label.Text == text) return;
        label.Text = text;
        // The button takes the new words' width (its template keeps the old one otherwise).
        for (Avalonia.Layout.Layoutable? c = label; c is not null && !ReferenceEquals(c, button.Parent); c = Avalonia.VisualTree.VisualExtensions.GetVisualParent(c) as Avalonia.Layout.Layoutable)
            c.InvalidateMeasure();
    }

    /// <summary>A button of the bar: its label goes when the map is narrow.</summary>
    private Button Tool(Geometry? icon, string? text, string tip, Action act)
    {
        var button = new Button { Content = Caption(icon, text), Focusable = false };
        Style(button);
        if (icon is not null && button.Content is StackPanel row)
        {
            Tinted((PathIcon)row.Children[0], "MapIconAccentBrush");
            _labels.AddRange(row.Children.OfType<TextBlock>());
        }
        Paint(button, TemplatedControl.BackgroundProperty, "MapChipBrush");
        Paint(button, TemplatedControl.ForegroundProperty, "TitleBarForegroundBrush");
        ToolTip.SetTip(button, tip);
        Avalonia.Automation.AutomationProperties.SetName(button, text ?? "More");
        button.Click += (_, _) => act();
        return button;
    }

    /// <summary>A button over the map.</summary>
    private static Button Over(Geometry icon, string name, Action act)
    {
        var button = new Button
        {
            Content = new PathIcon { Data = icon, Width = 14, Height = 14 }, Width = 34, Height = 34, Padding = new Thickness(0), CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1), Focusable = false, HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
        };
        Paint(button, TemplatedControl.BackgroundProperty, "PanelBackgroundBrush");
        Paint(button, TemplatedControl.ForegroundProperty, "TitleBarForegroundBrush");
        Paint(button, TemplatedControl.BorderBrushProperty, "ChromeBorderBrush");
        ToolTip.SetTip(button, name);
        Avalonia.Automation.AutomationProperties.SetName(button, name);
        button.Click += (_, _) => act();
        return button;
    }

    /// <summary>A button of the card.</summary>
    private static Button Big(Geometry icon, string text, Action act, string background, string? foreground)
    {
        var button = new Button { Content = Caption(icon, text), Focusable = false, FontWeight = FontWeight.SemiBold, BorderThickness = new Thickness(0) };
        Style(button);
        button.MinHeight = 36;
        Paint(button, TemplatedControl.BackgroundProperty, background);
        if (foreground is not null) Paint(button, TemplatedControl.ForegroundProperty, foreground);
        button.Click += (_, _) => act();
        return button;
    }

    private static Border Floating(Control child, double padding)
    {
        var card = new Border
        {
            Child = child, Padding = new Thickness(padding), CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1),
            BoxShadow = BoxShadows.Parse("0 3 12 0 #60000000"),
        };
        Paint(card, Border.BackgroundProperty, "PanelBackgroundBrush");
        Paint(card, Border.BorderBrushProperty, "ChromeBorderBrush");
        return card;
    }

    private static MenuItem Item(string header, Action act)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) => act();
        return item;
    }

    private static void Menu(Control owner, List<Control> items)
    {
        if (items.Count == 0) return;
        var menu = new ContextMenu { ItemsSource = items, Placement = PlacementMode.BottomEdgeAlignedLeft };
        menu.Closed += (_, _) => owner.ContextMenu = null;
        owner.ContextMenu = menu;
        menu.Open(owner);
    }
}
