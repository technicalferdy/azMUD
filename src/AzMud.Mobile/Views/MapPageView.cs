using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input.TextInput;
using Avalonia.Layout;
using Avalonia.Media;
using AzMud.Mapper.UI;
using AzMud.Mobile.Maps;
using Button = Avalonia.Controls.Button;

namespace AzMud.Mobile.Views;

/// <summary>
/// The Map (More › Map…): Shattered Archive's world map, imported into azMUD's own mapper (see <see cref="ShatteredMaps"/>),
/// drawn by azMUD's map view. It shows where the character is (found from the room names the game shows), finds an area or
/// a room by name, and walks to a tapped room (Walk here, or a double tap). Before the first download it offers it.
/// </summary>
internal sealed class MapPageView : UserControl
{
    private readonly Func<int> _currentRoom;
    private readonly Action<IReadOnlyList<string>> _walk;
    private readonly Grid _body = new();
    private readonly Button _done;
    private MapViewModel? _view;
    private MapView? _map;
    private WorldMap? _world;

    // ---- the parts over the map
    private readonly TextBox _find = Field("Find an area or a room");
    private readonly StackPanel _results = new() { Spacing = 4 };
    private readonly Border _resultsBox;
    private readonly TextBlock _place = new() { FontSize = 13, Foreground = AppTheme.Muted, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _picked = new() { FontSize = 15, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _pickedWhere = new() { FontSize = 13, Foreground = AppTheme.Muted, TextWrapping = TextWrapping.Wrap };
    private readonly Border _roomPanel;
    private readonly Button _walkHere, _levelUp, _levelDown;
    private int _pickedRoom = -1;

    /// <param name="currentRoom">The room the character is in on the map (or -1).</param>
    /// <param name="walk">Sends a walk's commands to the game.</param>
    public MapPageView(Func<int> currentRoom, Action<IReadOnlyList<string>> walk, Action close)
    {
        _currentRoom = currentRoom;
        _walk = walk;
        _done = PhoneSettingsEditorView.TextButton("Done", close);
        var bar = PhoneSettingsEditorView.Bar(new Border { Width = 8 }, PhoneSettingsEditorView.Title("Map"), _done);

        _resultsBox = new Border
        {
            Child = new ScrollViewer { Content = _results, MaxHeight = 280, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled },
            Background = AppTheme.Floating, BorderBrush = AppTheme.Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12),
            Padding = new Thickness(6), Margin = new Thickness(10, 0, 10, 0), IsVisible = false, VerticalAlignment = VerticalAlignment.Top,
        };
        _find.TextChanged += (_, _) => Find(_find.Text ?? "");

        _walkHere = Small("Walk here", WalkToPicked, main: true);
        _roomPanel = new Border
        {
            Background = AppTheme.Floating, BorderBrush = AppTheme.Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(14),
            Padding = new Thickness(14, 10), Margin = new Thickness(10), VerticalAlignment = VerticalAlignment.Bottom, IsVisible = false,
            Child = new DockPanel
            {
                Children = { Dock(_walkHere, Avalonia.Controls.Dock.Right), new StackPanel { Spacing = 2, Children = { _picked, _pickedWhere } } },
            },
        };
        _levelUp = Small("▲", () => ChangeLevel(+1));
        _levelDown = Small("▼", () => ChangeLevel(-1));

        var grid = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        Grid.SetRow(bar, 0);
        Grid.SetRow(_body, 1);
        grid.Children.Add(bar);
        grid.Children.Add(_body);
        Content = new Panel { Background = AppTheme.Background, Children = { grid } };
        _ = Open();
        WorldMap.Loaded += OnLoaded;
        DetachedFromVisualTree += (_, _) => WorldMap.Loaded -= OnLoaded;
    }

    public void SetDoneVisible(bool visible) => _done.IsVisible = visible;

    /// <summary>The character moved: the map follows.</summary>
    public void SetCurrentRoom(int roomId)
    {
        if (_view is null || roomId < 0) return;
        _view.CurrentRoomId = roomId;
        ShowPlace();
    }

    private void OnLoaded() => Avalonia.Threading.Dispatcher.UIThread.Post(() => _ = Open());

    private async Task Open()
    {
        _body.Children.Clear();
        _body.Children.Add(Centered(new TextBlock { Text = "Opening the map…", Foreground = AppTheme.Muted }));
        _world = await WorldMap.LoadAsync();
        if (_world is null)
        {
            ShowDownload();
            return;
        }
        _view = new MapViewModel
        {
            Database = _world.Database,
            Settings = MapRenderSettings.FromPreferences(_world.Service.Preferences, MapTheme.Dark),
            FollowCurrentRoom = true,
        };
        _map = new MapView { ViewModel = _view };
        _map.RoomClicked += (_, e) => Pick(e.Room.Id);
        _map.WalkToRequested += (_, e) =>
        {
            Pick(e.Room.Id);
            WalkToPicked();
        };
        var here = _currentRoom();
        if (here > 0)
        {
            _view.CurrentRoomId = here;
            _view.CenterOnRoom(here);
        }
        else if (_view.Zones.FirstOrDefault(z => _world.Database.RoomsInZone(z.Id).Count > 0) is { } first) _view.ShowZone(first.Id);
        _view.Scale = _view.Settings.ReferenceScale * 0.8;

        var me = Small("Me", () =>
        {
            if (_currentRoom() is > 0 and var id) _view.CenterOnRoom(id);
        });
        var tools = new DockPanel { Margin = new Thickness(10, 8, 10, 6) };
        tools.Children.Add(Dock(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { _levelDown, _levelUp, me } }, Avalonia.Controls.Dock.Right));
        // Zoom: buttons over the map's corner (pinching works too).
        var zoom = new StackPanel
        {
            Spacing = 6, Margin = new Thickness(10), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
            Children = { Small("+", () => Zoom(1.5)), Small("−", () => Zoom(1 / 1.5)), Small("Fit", FitZone) },
        };
        foreach (var button in zoom.Children.OfType<Button>())
        {
            button.Width = 48;
            button.Height = 44;
            button.FontSize = 18;
        }
        _find.Margin = new Thickness(0, 0, 8, 0);
        tools.Children.Add(_find);
        var placeRow = new Border { Child = _place, Padding = new Thickness(14, 0, 14, 6) };
        var top = new StackPanel { Background = AppTheme.Bar, Children = { tools, placeRow } };
        var mapArea = new Panel { Children = { _map, zoom, _resultsBox, _roomPanel } };
        var layout = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        Grid.SetRow(top, 0);
        Grid.SetRow(mapArea, 1);
        layout.Children.Add(top);
        layout.Children.Add(mapArea);
        _body.Children.Clear();
        _body.Children.Add(layout);
        _view.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(MapViewModel.ZoneId) or nameof(MapViewModel.Level)) ShowPlace();
        };
        ShowPlace();
    }

    /// <summary>The zone and level shown, and where the character is.</summary>
    private void ShowPlace()
    {
        if (_view is null || _world is null) return;
        var levels = _view.Levels;
        var level = levels.Count > 1 ? $" · level {_view.Level}" : "";
        var here = _currentRoom();
        var you = here > 0 && _world.Database.GetRoom(here) is { } room ? $" · you: {room.Name}" : " · you: not found on the map yet";
        _place.Text = _view.ZoneName + level + you;
        _levelUp.IsEnabled = levels.Any(l => l > _view.Level);
        _levelDown.IsEnabled = levels.Any(l => l < _view.Level);
    }

    /// <summary>Zooms about the middle of the map.</summary>
    private void Zoom(double factor)
    {
        if (_view is null || _map is null || _map.Bounds.Width <= 0) return;
        var size = _map.Bounds.Size;
        _view.ZoomAt(factor, new Point(size.Width / 2, size.Height / 2), size);
    }

    /// <summary>The whole area (its level) on the screen.</summary>
    private void FitZone()
    {
        if (_view is null || _map is null || _map.Bounds.Width <= 0) return;
        _view.ZoomToFit(_map.Bounds.Size);
    }

    private void ChangeLevel(int step)
    {
        if (_view is null) return;
        var levels = _view.Levels.OrderBy(l => l).ToList();
        var next = step > 0 ? levels.FirstOrDefault(l => l > _view.Level, _view.Level) : levels.LastOrDefault(l => l < _view.Level, _view.Level);
        _view.Level = next;
        ShowPlace();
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
            _results.Children.Add(Result(zone.Name, "Area", () => { _view.ShowZone(id); CloseFind(); }));
        }
        var rooms = _world.Database.Rooms.Where(r => !r.IsDeleted && r.Name.Contains(text, StringComparison.OrdinalIgnoreCase)).Take(25).ToList();
        foreach (var room in rooms)
        {
            var id = room.Id;
            _results.Children.Add(Result(room.Name, _world.ZoneOf(id), () => { _view.CenterOnRoom(id); Pick(id); CloseFind(); }));
        }
        if (_results.Children.Count == 0) _results.Children.Add(new TextBlock { Text = "Nothing by that name.", Foreground = AppTheme.Muted, Margin = new Thickness(8) });
        _resultsBox.IsVisible = true;
    }

    private void CloseFind()
    {
        _find.Text = "";
        _resultsBox.IsVisible = false;
    }

    // ------------------------------------------------------------------ a room

    private void Pick(int roomId)
    {
        if (_world?.Database.GetRoom(roomId) is not { } room) return;
        _pickedRoom = roomId;
        _view?.Select(roomId);
        _picked.Text = room.Name.Length > 0 ? room.Name : "(no name)";
        var here = _currentRoom();
        var path = here > 0 ? _world.PathCommands(here, roomId) : null;
        _pickedWhere.Text = _world.ZoneOf(roomId) + (here <= 0 ? " · where you are isn't known yet" : path is null ? " · no way there on the map" : path.Count == 0 ? " · you are here" : $" · {path.Count} steps away");
        _walkHere.IsEnabled = path is { Count: > 0 };
        _roomPanel.IsVisible = true;
    }

    private void WalkToPicked()
    {
        var here = _currentRoom();
        if (_world is null || _pickedRoom < 0 || here <= 0) return;
        if (_world.PathCommands(here, _pickedRoom) is { Count: > 0 } path)
        {
            _walk(path);
            _pickedWhere.Text = $"Walking: {path.Count} steps…";
        }
    }

    // ------------------------------------------------------------------ no map yet

    private void ShowDownload()
    {
        var status = new TextBlock { FontSize = 13, Foreground = AppTheme.Muted, TextWrapping = TextWrapping.Wrap };
        Button? get = null;
        get = Small("Download the map", async () =>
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
        }, main: true);
        _body.Children.Clear();
        _body.Children.Add(new ScrollViewer
        {
            Content = new StackPanel
            {
                Margin = new Thickness(20), Spacing = 12, MaxWidth = 520,
                Children =
                {
                    new TextBlock { Text = "No map yet", FontSize = 20, FontWeight = FontWeight.Bold },
                    new TextBlock
                    {
                        Text = "azMUD can download a map of DSL (every area, room and exit) into its own mapper. " +
                               "Then this page shows where you are, finds areas and rooms, and walks you to a room you tap; Level Up can also walk to an area's start with it. " +
                               "The download takes a few minutes and is kept on this device.",
                        TextWrapping = TextWrapping.Wrap, FontSize = 15,
                    },
                    get, status,
                },
            },
        });
    }

    // ------------------------------------------------------------------ building blocks

    private static TextBox Field(string placeholder)
    {
        var box = new TextBox
        {
            PlaceholderText = placeholder, MinHeight = 40, CornerRadius = new CornerRadius(10), Background = AppTheme.InputBackground,
            BorderBrush = AppTheme.Border, VerticalContentAlignment = VerticalAlignment.Center, FontSize = 15,
        };
        TextInputOptions.SetAutoCapitalization(box, false);
        TextInputOptions.SetShowSuggestions(box, false);
        return box;
    }

    private static Button Small(string text, Action act, bool main = false)
    {
        var button = new Button
        {
            Content = text, MinHeight = 40, MinWidth = 44, Padding = new Thickness(12, 0), CornerRadius = new CornerRadius(10), FontWeight = FontWeight.SemiBold,
            Background = main ? AppTheme.Accent : AppTheme.Key, Foreground = main ? AppTheme.OnAccent : AppTheme.Text,
            BorderBrush = AppTheme.Border, BorderThickness = new Thickness(main ? 0 : 1),
            VerticalContentAlignment = VerticalAlignment.Center, HorizontalContentAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };
        button.Click += (_, _) => act();
        return button;
    }

    private static Button Result(string title, string detail, Action act)
    {
        var button = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left,
            Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(8, 6), CornerRadius = new CornerRadius(8),
            Content = new StackPanel
            {
                Children =
                {
                    new TextBlock { Text = title, FontSize = 15 },
                    new TextBlock { Text = detail, FontSize = 12, Foreground = AppTheme.Muted },
                },
            },
        };
        button.Click += (_, _) => act();
        return button;
    }

    private static Control Dock(Control control, Avalonia.Controls.Dock side)
    {
        DockPanel.SetDock(control, side);
        if (side == Avalonia.Controls.Dock.Right) control.Margin = new Thickness(8, 0, 0, 0);
        return control;
    }

    private static Control Centered(Control control)
    {
        control.HorizontalAlignment = HorizontalAlignment.Center;
        control.VerticalAlignment = VerticalAlignment.Center;
        return control;
    }
}
