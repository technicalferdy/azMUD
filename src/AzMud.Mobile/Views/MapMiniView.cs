using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using AzMud.Mapper.UI;
using AzMud.Mobile.Maps;

namespace AzMud.Mobile.Views;

/// <summary>
/// The mini-map: the rooms around the character in a small card over the output, always centred on them, with the room and
/// area under it. The session lets it be dragged about and opens the map when it is tapped.
/// </summary>
internal sealed class MapMiniView : Border
{
    public const double Wide = 148, High = 168;

    private readonly MapView _map = new() { IsHitTestVisible = false, Focusable = false };
    private readonly TextBlock _room = new() { FontSize = 13, FontWeight = FontWeight.SemiBold, Foreground = AppTheme.Text, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _area = new() { FontSize = 12, Foreground = AppTheme.Muted, TextTrimming = TextTrimming.CharacterEllipsis };
    private MapViewModel? _view;
    private WorldMap? _world;

    public MapMiniView()
    {
        Width = Wide;
        Height = High;
        CornerRadius = new CornerRadius(14);
        ClipToBounds = true;
        Background = AppTheme.Floating;
        BorderBrush = AppTheme.Border;
        BorderThickness = new Thickness(1);
        var caption = new StackPanel { Margin = new Thickness(9, 4, 9, 6), Children = { _room, _area } };
        var hint = new PathIcon
        {
            Data = Icons.Expand, Width = 13, Height = 13, Foreground = AppTheme.Text, Margin = new Thickness(7),
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false,
        };
        var layout = new Grid { RowDefinitions = new RowDefinitions("*,Auto") };
        Grid.SetRow(caption, 1);
        layout.Children.Add(_map);
        layout.Children.Add(hint);
        layout.Children.Add(caption);
        Child = layout;
        AppTheme.Changed += () =>
        {
            if (_view is not null && _world is not null) _view.Settings = MapPageView.ThemedSettings(_world);
        };
        Avalonia.Automation.AutomationProperties.SetName(this, "Mini-map: opens the map");
    }

    /// <summary>Shows the rooms around <paramref name="room"/>.</summary>
    public void Show(WorldMap world, int room)
    {
        if (!ReferenceEquals(_world, world) || _view is null)
        {
            _world = world;
            _view = new MapViewModel
            {
                Database = world.Database,
                Settings = MapPageView.ThemedSettings(world),
                FollowCurrentRoom = false,
            };
            _view.Scale = _view.Settings.ReferenceScale * 0.85;
            _map.ViewModel = _view;
        }
        _view.CurrentRoomId = room;
        _view.CenterOnRoom(room);
        _room.Text = world.Database.GetRoom(room)?.Name ?? "";
        _area.Text = world.ZoneOf(room);
    }
}
