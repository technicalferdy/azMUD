using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input.TextInput;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using AzMud.Mapper.UI;
using AzMud.Mobile.Maps;
using Button = Avalonia.Controls.Button;

namespace AzMud.Mobile.Views;

/// <summary>
/// The Map (the mini-map, 🗺️, More › Map…): Shattered Archive's world map, imported into azMUD's own mapper (see
/// <see cref="ShatteredMaps"/>), drawn by azMUD's map view. The map fills the page: the search along the top, the buttons
/// at the bottom within a thumb's reach, and a sheet under it with where the character is and quick places (healer, recall,
/// portal room, saved). A tapped room puts the way there on the map and a Go button on the sheet; while walking, the top
/// shows how far it is and Stop, and the sheet the game's last lines. Before the first download it offers it.
/// </summary>
internal sealed class MapPageView : UserControl
{
    private readonly MapPageHost _host;
    private readonly Action _close;
    private readonly Panel _body = new();
    private bool _doneVisible = true;
    private MapViewModel? _view;
    private MapView? _map;
    private WorldMap? _world;

    // ---- over the map
    private readonly TextBox _find = Field("Where to? Area or room");
    private readonly StackPanel _results = new() { Spacing = 4 };
    private readonly Border _resultsBox;
    private readonly Button _done, _levelUp, _levelDown;
    private readonly DockPanel _searchRow;
    private readonly Border _tripCard;
    private readonly TextBlock _tripTo = Text(17, bold: true), _tripWhere = Text(14, muted: true);
    private readonly Border _tripFill = new() { Height = 6, CornerRadius = new CornerRadius(3), Background = AppTheme.Accent, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly Border _tripTrack;
    private readonly Button _carryOn;

    // ---- the sheet
    private readonly TextBlock _title = Text(18, bold: true), _where = Text(14, muted: true);
    private readonly Grid _places = new() { ColumnDefinitions = new ColumnDefinitions("*,*"), RowDefinitions = new RowDefinitions("Auto,Auto") };
    private readonly TextBlock _healerRoom = Text(13, muted: true, wrap: false), _recallRoom = Text(13, muted: true, wrap: false),
        _portalRoom = Text(13, muted: true, wrap: false), _savedCount = Text(13, muted: true, wrap: false);
    private readonly Button _healer, _portal;
    private readonly DockPanel _picked;
    private readonly Button _go, _save;
    private readonly TextBlock _lines = new() { FontFamily = OutputView.Mono, FontSize = 12.5, LineHeight = 17, Foreground = AppTheme.OutputText, TextWrapping = TextWrapping.Wrap, MaxLines = 6 };
    private readonly StackPanel _game;

    private int _pickedRoom = -1;
    private MapPlaces _known = new(0, 0, 0);
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(2) };

    /// <summary>With no move for this long, a walk says so and offers to carry on (a fight, a closed door, no moves left).</summary>
    private static readonly TimeSpan Stalled = TimeSpan.FromSeconds(10);

    public MapPageView(MapPageHost host, Action close)
    {
        _host = host;
        _close = close;

        // ---- the top: search and close; while walking, the walk instead
        _done = Round(Icons.Close, "Close the map", close, 46);
        _done.Margin = new Thickness(8, 0, 0, 0);
        _searchRow = new DockPanel { Children = { Dock(_done, Avalonia.Controls.Dock.Right), _find } };
        _resultsBox = Card(new ScrollViewer { Content = _results, MaxHeight = 280, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled }, new Thickness(6));
        _resultsBox.IsVisible = false;
        _find.TextChanged += (_, _) => Find(_find.Text ?? "");

        var stop = Wide("Stop", Icons.Stop, StopWalk, AppTheme.Danger, Brushes.White);
        _carryOn = Wide("Go on", Icons.Go, CarryOn, AppTheme.Key, AppTheme.Text);
        _carryOn.IsVisible = false;
        _tripTrack = new Border { Height = 6, CornerRadius = new CornerRadius(3), Background = AppTheme.Track, Child = _tripFill };
        _tripTrack.SizeChanged += (_, _) => ShowTrip();
        _tripCard = Card(new StackPanel
        {
            Spacing = 10,
            Children =
            {
                new DockPanel
                {
                    Children =
                    {
                        Dock(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(8, 0, 0, 0), Children = { _carryOn, stop } }, Avalonia.Controls.Dock.Right),
                        new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { _tripTo, _tripWhere } },
                    },
                },
                _tripTrack,
            },
        }, new Thickness(12));
        _tripCard.IsVisible = false;

        _levelUp = Round(Icons.ChevronUp, "Level up", () => ChangeLevel(+1));
        _levelDown = Round(Icons.ChevronDown, "Level down", () => ChangeLevel(-1));

        // ---- the sheet: places
        _healer = Place(Icons.Healer, "Healer", _healerRoom, () => GoTo(_known.Healer));
        var recall = Place(Icons.Recall, "Recall", _recallRoom, _host.Recall);
        _portal = Place(Icons.Portal, "Portal room", _portalRoom, () => GoTo(_known.PortalRoom));
        var saved = Place(Icons.Star, "Saved", _savedCount, ShowSaved);
        foreach (var (button, index) in new[] { _healer, recall, _portal, saved }.Select((b, i) => (b, i)))
        {
            button.Margin = new Thickness(index % 2 == 0 ? 0 : 4, index < 2 ? 0 : 8, index % 2 == 0 ? 4 : 0, 0);
            Grid.SetColumn(button, index % 2);
            Grid.SetRow(button, index / 2);
            _places.Children.Add(button);
        }
        // ---- the sheet: a tapped room
        _go = Wide("Go", Icons.Go, () => GoTo(_pickedRoom), AppTheme.Accent, AppTheme.OnAccent);
        _go.HorizontalAlignment = HorizontalAlignment.Stretch;
        _save = Wide("Save", Icons.Star, ToggleSaved, AppTheme.Key, AppTheme.Text);
        _save.Margin = new Thickness(8, 0, 0, 0);
        _picked = new DockPanel { IsVisible = false, Children = { Dock(_save, Avalonia.Controls.Dock.Right), _go } };
        _game = new StackPanel { IsVisible = false, Spacing = 4, Children = { Text("From the game", 13, muted: true), _lines } };

        Content = new Panel { Background = AppTheme.Background, Children = { _body } };
        _timer.Tick += (_, _) => ShowTrip();
        _ = Open();
        WorldMap.Loaded += OnLoaded;
        AppTheme.Changed += OnThemeChanged;
        AttachedToVisualTree += (_, _) => _timer.Start();
        DetachedFromVisualTree += (_, _) =>
        {
            _timer.Stop();
            WorldMap.Loaded -= OnLoaded;
            AppTheme.Changed -= OnThemeChanged;
        };
    }

    /// <summary>Whether the page has its own Close button (a tablet's window has one already).</summary>
    public void SetDoneVisible(bool visible) => _done.IsVisible = _doneVisible = visible;

    /// <summary>The character moved: the map follows, and the walk's steps count down.</summary>
    public void SetCurrentRoom(int roomId, bool arrived)
    {
        if (_view is null || roomId < 0) return;
        _view.CurrentRoomId = roomId;
        if (arrived)
        {
            _pickedRoom = -1;
            _view.PathRoomIds = [];
        }
        // Still on the way drawn: it stays, the part walked dimmed. Else (a recall, a portal) the way from here.
        else if (_host.Trip is { } trip && !_view.PathRoomIds.Contains(roomId)) ShowWay(trip.Target);
        ShowSheet();
        ShowTrip();
    }

    /// <summary>The game showed another line.</summary>
    public void ShowLines()
    {
        if (_game.IsVisible) _lines.Text = string.Join('\n', _host.Lines());
    }

    /// <summary>How the map is drawn: its own settings, in the app theme's colours.</summary>
    internal static MapRenderSettings ThemedSettings(WorldMap world) =>
        MapRenderSettings.FromPreferences(world.Service.Preferences, AzMud.App.Themes.MapThemes.For(AppTheme.Current));

    private void OnThemeChanged()
    {
        if (_view is not null && _world is not null) _view.Settings = ThemedSettings(_world);
    }

    private void OnLoaded() => Dispatcher.UIThread.Post(() => _ = Open());

    private async Task Open()
    {
        _body.Children.Clear();
        _body.Children.Add(Centered(Text("Opening the map…", 15, muted: true)));
        _world = await WorldMap.LoadAsync();
        if (_world is null)
        {
            ShowDownload();
            return;
        }
        _view = new MapViewModel
        {
            Database = _world.Database,
            Settings = ThemedSettings(_world),
            FollowCurrentRoom = true,
        };
        _map = new MapView { ViewModel = _view };
        _map.RoomClicked += (_, e) => Pick(e.Room.Id);
        _map.WalkToRequested += (_, e) =>
        {
            Pick(e.Room.Id);
            GoTo(e.Room.Id);
        };
        _view.Scale = _view.Settings.ReferenceScale * 1.1;
        var here = _host.CurrentRoom();
        if (here > 0)
        {
            _view.CurrentRoomId = here;
            _view.CenterOnRoom(here);
        }
        else if (_view.Zones.FirstOrDefault(z => _world.Database.RoomsInZone(z.Id).Count > 0) is { } first) _view.ShowZone(first.Id);

        // The parts are made once and go into the new layout (a map downloaded again opens the page anew).
        foreach (var part in new Control[] { _searchRow, _resultsBox, _tripCard, _levelUp, _levelDown, _title, _where, _places, _picked, _game })
            (part.Parent as Panel)?.Children.Remove(part);

        var me = Round(Icons.Me, "Show me", ShowMe);
        me.Background = AppTheme.Accent;
        me.Foreground = AppTheme.OnAccent;
        // The sheet's round shoulders lie over the map's foot.
        const double round = 18;
        var levels = new StackPanel
        {
            Spacing = 10, Margin = new Thickness(12, 12, 12, 12 + round), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom,
            Children = { _levelUp, _levelDown },
        };
        var thumb = new StackPanel
        {
            Spacing = 10, Margin = new Thickness(12, 12, 12, 12 + round), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
            Children = { Round(Icons.Plus, "Zoom in", () => Zoom(1.4)), Round(Icons.Minus, "Zoom out", () => Zoom(1 / 1.4)), me },
        };
        var top = new StackPanel
        {
            Spacing = 8, Margin = new Thickness(10, 10, 10, 0), VerticalAlignment = VerticalAlignment.Top,
            Children = { _searchRow, _tripCard, _resultsBox },
        };
        var sheet = new Border
        {
            Background = AppTheme.Bar, BorderBrush = AppTheme.Border, BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(14, 14, 14, 14),
            CornerRadius = new CornerRadius(round, round, 0, 0), Margin = new Thickness(0, -round, 0, 0),
            Child = new StackPanel { Spacing = 10, Children = { new StackPanel { Children = { _title, _where } }, _places, _picked, _game } },
        };
        var layout = new Grid { RowDefinitions = new RowDefinitions("*,Auto") };
        var over = new Panel { ClipToBounds = true, Children = { _map, levels, thumb, top } };
        Grid.SetRow(sheet, 1);
        layout.Children.Add(over);
        layout.Children.Add(sheet);
        _body.Children.Clear();
        _body.Children.Add(layout);
        _view.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(MapViewModel.ZoneId) or nameof(MapViewModel.Level)) ShowLevels();
        };
        _host.ReadPlaces(places =>
        {
            _known = places;
            ShowPlaces();
        });
        if (_host.Trip is { } trip) ShowWay(trip.Target);
        ShowPlaces();
        ShowLevels();
        ShowSheet();
        ShowTrip();
    }

    // ------------------------------------------------------------------ the map

    /// <summary>The level buttons, only for an area that has levels.</summary>
    private void ShowLevels()
    {
        if (_view is null) return;
        var levels = _view.Levels;
        _levelUp.IsVisible = _levelDown.IsVisible = levels.Count > 1;
        _levelUp.IsEnabled = levels.Any(l => l > _view.Level);
        _levelDown.IsEnabled = levels.Any(l => l < _view.Level);
        if (_pickedRoom < 0 && _host.Trip is null) ShowSheet();
    }

    private void ChangeLevel(int step)
    {
        if (_view is null) return;
        var levels = _view.Levels.OrderBy(l => l).ToList();
        _view.Level = step > 0 ? levels.FirstOrDefault(l => l > _view.Level, _view.Level) : levels.LastOrDefault(l => l < _view.Level, _view.Level);
    }

    /// <summary>Zooms about the middle of the map.</summary>
    private void Zoom(double factor)
    {
        if (_view is null || _map is null || _map.Bounds.Width <= 0) return;
        var size = _map.Bounds.Size;
        _view.ZoomAt(factor, new Point(size.Width / 2, size.Height / 2), size);
    }

    /// <summary>Back to the character; a tapped room is let go.</summary>
    private void ShowMe()
    {
        if (_view is null) return;
        if (_host.Trip is null)
        {
            _pickedRoom = -1;
            _view.Select(-1);
            _view.PathRoomIds = [];
        }
        if (_host.CurrentRoom() is > 0 and var here) _view.CenterOnRoom(here);
        ShowSheet();
    }

    // ------------------------------------------------------------------ the sheet

    /// <summary>What the sheet shows: the walk's game lines, a tapped room, or where the character is with the places.</summary>
    private void ShowSheet()
    {
        if (_view is null || _world is null) return;
        var here = _host.CurrentRoom();
        var walking = _host.Trip is not null;
        var picked = !walking && _pickedRoom > 0 ? _world.Database.GetRoom(_pickedRoom) : null;
        _game.IsVisible = walking;
        _picked.IsVisible = picked is not null;
        _places.IsVisible = !walking && picked is null;
        if (walking) ShowLines();
        if (picked is not null)
        {
            _title.Text = picked.Name.Length > 0 ? picked.Name : "(no name)";
            var way = here > 0 ? _world.PathBetween(here, _pickedRoom) : null;
            var known = here <= 0 ? "where you are isn't known yet"
                : here == _pickedRoom ? "you are here"
                : way is { Steps.Count: var n } ? n == 1 ? "1 step from you" : $"{n} steps from you"
                : _host.CanTravel() ? "travel finds the way" : "no way there on the map";
            _where.Text = $"{_world.ZoneOf(_pickedRoom)} · {known}";
            _go.IsEnabled = here > 0 && here != _pickedRoom && (way is not null || _host.CanTravel());
            SetLabel(_save, _host.Saved().Contains(_pickedRoom) ? "Saved" : "Save");
            return;
        }
        if (here > 0 && _world.Database.GetRoom(here) is { } room)
        {
            _title.Text = room.Name.Length > 0 ? room.Name : "(no name)";
            var elsewhere = room.ZoneId != _view.ZoneId ? $" · showing {_view.ZoneName}" : _view.Levels.Count > 1 ? $" · level {_view.Level}" : "";
            _where.Text = $"You are here · {_world.ZoneOf(here)}{elsewhere}";
        }
        else
        {
            _title.Text = _view.ZoneName;
            _where.Text = "Where you are isn't known yet: type look";
        }
    }

    private void ShowPlaces()
    {
        if (_world is null) return;
        string Name(int room, string none) => room > 0 && _world.Database.GetRoom(room)?.Name is { Length: > 0 } name ? name : none;
        var scripts = _host.CanTravel();
        _healer.IsEnabled = scripts && _known.Healer > 0;
        _portal.IsEnabled = scripts && _known.PortalRoom > 0;
        _healerRoom.Text = Name(_known.Healer, scripts ? "Not set: sethealer" : "Needs travel");
        _portalRoom.Text = Name(_known.PortalRoom, scripts ? "Not set: setportalroom" : "Needs travel");
        _recallRoom.Text = Name(_known.Recall, "Back to recall");
        var saved = _host.Saved().Count;
        _savedCount.Text = saved == 0 ? "None yet" : saved == 1 ? "1 place" : $"{saved} places";
    }

    // ------------------------------------------------------------------ finding

    private void Find(string text)
    {
        _results.Children.Clear();
        text = text.Trim();
        if (_world is null || _view is null || text.Length < 2)
        {
            _resultsBox.IsVisible = false;
            return;
        }
        var zones = _world.Database.Zones.Where(z => z.Name.Contains(text, StringComparison.OrdinalIgnoreCase) && _world.Database.RoomsInZone(z.Id).Count > 0)
            .OrderBy(z => z.Name, StringComparer.OrdinalIgnoreCase).Take(15).ToList();
        foreach (var zone in zones)
        {
            var id = zone.Id;
            _results.Children.Add(Result(zone.Name, "Area", () => { CloseFind(); _view.PauseFollow(); _view.ShowZone(id); ShowSheet(); }));
        }
        var rooms = _world.Database.Rooms.Where(r => !r.IsDeleted && r.Name.Contains(text, StringComparison.OrdinalIgnoreCase)).Take(25).ToList();
        foreach (var room in rooms) AddRoomResult(room.Id, room.Name);
        if (_results.Children.Count == 0) _results.Children.Add(Text("Nothing by that name.", 14, muted: true));
        _resultsBox.IsVisible = true;
    }

    private void AddRoomResult(int id, string name) => _results.Children.Add(Result(name, _world!.ZoneOf(id), () =>
    {
        CloseFind();
        _view!.PauseFollow();
        _view.CenterOnRoom(id);
        Pick(id);
    }));

    private void ShowSaved()
    {
        if (_world is null) return;
        if (_resultsBox.IsVisible)
        {
            CloseFind();
            return;
        }
        _results.Children.Clear();
        foreach (var id in _host.Saved())
            if (_world.Database.GetRoom(id) is { } room) AddRoomResult(id, room.Name.Length > 0 ? room.Name : "(no name)");
        if (_results.Children.Count == 0) _results.Children.Add(Text("Tap a room on the map, then Save, to keep it here.", 14, muted: true));
        _resultsBox.IsVisible = true;
    }

    private void CloseFind()
    {
        _find.Text = "";
        _results.Children.Clear();
        _resultsBox.IsVisible = false;
    }

    // ------------------------------------------------------------------ a room, and going there

    private void Pick(int roomId)
    {
        if (_world?.Database.GetRoom(roomId) is null || _host.Trip is not null) return;
        if (_resultsBox.IsVisible) CloseFind();
        // Your own room: back to you and the places.
        if (roomId == _host.CurrentRoom())
        {
            ShowMe();
            return;
        }
        _pickedRoom = roomId;
        _view?.Select(roomId);
        ShowWay(roomId);
        ShowSheet();
    }

    /// <summary>The way to a room, on the map.</summary>
    private void ShowWay(int roomId)
    {
        if (_view is null || _world is null) return;
        var here = _host.CurrentRoom();
        _view.PathRoomIds = here > 0 && _world.PathBetween(here, roomId) is { } way ? way.Rooms : [];
    }

    private void GoTo(int roomId)
    {
        var here = _host.CurrentRoom();
        if (_world is null || _view is null || roomId <= 0 || here <= 0 || here == roomId) return;
        var way = _world.PathBetween(here, roomId);
        if (way is null && !_host.CanTravel()) return;
        _pickedRoom = roomId;
        _host.Trip = new MapTrip(roomId, way?.Steps.Count ?? 0);
        _view.PathRoomIds = way?.Rooms ?? [];
        _view.CenterOnRoom(here);
        _host.Go(roomId, way?.Commands);
        ShowSheet();
        ShowTrip();
    }

    private void CarryOn()
    {
        if (_host.Trip is { } trip) GoTo(trip.Target);
    }

    private void StopWalk()
    {
        _host.Stop();
        _host.Trip = null;
        ShowSheet();
        ShowTrip();
    }

    /// <summary>The walk along the top: where to, the steps left (counted anew from each room, so a recall or a portal is no trouble), and Stop.</summary>
    private void ShowTrip()
    {
        var trip = _host.Trip;
        _tripCard.IsVisible = trip is not null;
        _searchRow.IsVisible = trip is null;
        if (trip is null || _world is null) return;
        if (_resultsBox.IsVisible) CloseFind();
        _tripTo.Text = _world.Database.GetRoom(trip.Target)?.Name is { Length: > 0 } name ? name : "Walking";
        var left = _host.CurrentRoom() is > 0 and var here ? _world.PathBetween(here, trip.Target)?.Steps.Count ?? 0 : 0;
        if (left > trip.Steps) trip.Steps = left;
        var still = DateTime.UtcNow - trip.LastMove > Stalled;
        var steps = left == 0 ? "On the way" : left == 1 ? "1 step to go" : $"{left} steps to go";
        _tripWhere.Text = still ? steps + " · not moving" : steps;
        _carryOn.IsVisible = still;
        _tripFill.Width = left == 0 || trip.Steps == 0 ? 0 : _tripTrack.Bounds.Width * Math.Clamp(1 - left / (double)trip.Steps, 0, 1);
    }

    private void ToggleSaved()
    {
        if (_pickedRoom <= 0) return;
        var saved = _host.Saved().ToList();
        if (!saved.Remove(_pickedRoom)) saved.Insert(0, _pickedRoom);
        _host.SetSaved(saved);
        ShowPlaces();
        ShowSheet();
    }

    // ------------------------------------------------------------------ no map yet

    private void ShowDownload()
    {
        var status = Text("", 13, muted: true);
        Button? get = null;
        get = Wide("Download the map", null, async () =>
        {
            get!.IsEnabled = false;
            try
            {
                var (areas, rooms) = await WorldMap.DownloadAsync(new Progress<string>(text => status.Text = text));
                status.Text = $"{areas} areas, {rooms:N0} rooms.";
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or UnauthorizedAccessException
                                       or InvalidDataException or System.Text.Json.JsonException)
            {
                status.Text = "The map could not be downloaded: " + ex.Message;
                get.IsEnabled = true;
            }
        }, AppTheme.Accent, AppTheme.OnAccent);
        var close = Wide("Close", null, _close, AppTheme.Key, AppTheme.Text);
        close.IsVisible = _doneVisible;
        _body.Children.Clear();
        _body.Children.Add(new ScrollViewer
        {
            Content = new StackPanel
            {
                Margin = new Thickness(20), Spacing = 12, MaxWidth = 520,
                Children =
                {
                    Text("No map yet", 20, bold: true),
                    Text("azMUD can download a map of DSL (every area, room and exit) into its own mapper. " +
                         "Then this page shows where you are, finds areas and rooms, and walks you to a room you tap; Level Up can also walk to an area's start with it. " +
                         "The download takes a few minutes and is kept on this device.", 15),
                    get, status, close,
                },
            },
        });
    }

    // ------------------------------------------------------------------ building blocks

    private static TextBlock Text(double size, bool bold = false, bool muted = false, bool wrap = true) => new()
    {
        FontSize = size, FontWeight = bold ? FontWeight.Bold : FontWeight.Normal, Foreground = muted ? AppTheme.Muted : AppTheme.Text,
        TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = wrap ? int.MaxValue : 1,
    };

    private static TextBlock Text(string text, double size, bool bold = false, bool muted = false)
    {
        var block = Text(size, bold, muted);
        block.Text = text;
        return block;
    }

    private static TextBox Field(string placeholder)
    {
        var box = new TextBox
        {
            PlaceholderText = placeholder, MinHeight = 46, CornerRadius = new CornerRadius(23), Background = AppTheme.Floating, Foreground = AppTheme.Text,
            BorderBrush = AppTheme.Border, Padding = new Thickness(6, 0, 14, 0), VerticalContentAlignment = VerticalAlignment.Center, FontSize = 16,
            InnerLeftContent = new PathIcon { Data = Icons.Search, Width = 17, Height = 17, Foreground = AppTheme.Muted, Margin = new Thickness(14, 0, 4, 0) },
        };
        TextInputOptions.SetAutoCapitalization(box, false);
        TextInputOptions.SetShowSuggestions(box, false);
        return box;
    }

    private static Border Card(Control child, Thickness padding) => new()
    {
        Child = child, Padding = padding, Background = AppTheme.Floating, BorderBrush = AppTheme.Border, BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(14), BoxShadow = BoxShadows.Parse("0 4 14 0 #80000000"),
    };

    /// <summary>A round button over the map.</summary>
    private static Button Round(Geometry icon, string name, Action act, double size = 50)
    {
        var button = new Button
        {
            Content = new PathIcon { Data = icon, Width = 20, Height = 20 }, Width = size, Height = size, Padding = new Thickness(0),
            CornerRadius = new CornerRadius(size / 2), Background = AppTheme.Floating, Foreground = AppTheme.Text,
            BorderBrush = AppTheme.Border, BorderThickness = new Thickness(1),
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
        };
        Avalonia.Automation.AutomationProperties.SetName(button, name);
        ToolTip.SetTip(button, name);
        button.Click += (_, _) => act();
        return button;
    }

    /// <summary>A tall button with words (and an icon before them).</summary>
    private static Button Wide(string text, Geometry? icon, Action act, IBrush background, IBrush foreground)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center };
        if (icon is not null) row.Children.Add(new PathIcon { Data = icon, Width = 17, Height = 17, Foreground = foreground });
        row.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center, Foreground = foreground });
        var button = new Button
        {
            Content = row, MinHeight = 48, Padding = new Thickness(16, 0), CornerRadius = new CornerRadius(12), FontSize = 16, FontWeight = FontWeight.Bold,
            Background = background, Foreground = foreground, BorderThickness = new Thickness(0),
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
        };
        button.Click += (_, _) => act();
        return button;
    }

    private static void SetLabel(Button button, string text)
    {
        if (button.Content is Panel row && row.Children.OfType<TextBlock>().FirstOrDefault() is { } label) label.Text = text;
    }

    /// <summary>A quick place: its icon, name and room.</summary>
    private static Button Place(Geometry icon, string name, TextBlock room, Action act)
    {
        var mark = new PathIcon { Data = icon, Width = 20, Height = 20, Foreground = AppTheme.AccentText, Margin = new Thickness(0, 0, 10, 0) };
        var button = new Button
        {
            Content = new DockPanel
            {
                Children =
                {
                    Dock(mark, Avalonia.Controls.Dock.Left),
                    new StackPanel { Children = { new TextBlock { Text = name, FontSize = 16, FontWeight = FontWeight.SemiBold, Foreground = AppTheme.Text }, room } },
                },
            },
            MinHeight = 60, Padding = new Thickness(12, 6), CornerRadius = new CornerRadius(12), Background = AppTheme.Key,
            BorderBrush = AppTheme.Border, BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Center,
        };
        button.Click += (_, _) => act();
        return button;
    }

    private static Button Result(string title, string detail, Action act)
    {
        var button = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left, MinHeight = 48,
            Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(8, 6), CornerRadius = new CornerRadius(8),
            Content = new StackPanel { Children = { Text(title, 16), Text(detail, 13, muted: true) } },
        };
        button.Click += (_, _) => act();
        return button;
    }

    private static Control Dock(Control control, Avalonia.Controls.Dock side)
    {
        DockPanel.SetDock(control, side);
        return control;
    }

    private static Control Centered(Control control)
    {
        control.HorizontalAlignment = HorizontalAlignment.Center;
        control.VerticalAlignment = VerticalAlignment.Center;
        return control;
    }
}
