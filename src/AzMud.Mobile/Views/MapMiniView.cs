using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using AzMud.Mapper.UI;
using AzMud.Mobile.Maps;

namespace AzMud.Mobile.Views;

/// <summary>
/// The mini-map: the rooms around the character in a small card over the output, always centred on them, with the room and
/// area under it. The session lets it be dragged about and opens the map when it is tapped. The mark in one corner, the
/// one nearest the middle of the output, resizes it: the opposite corner stays where it is.
/// </summary>
internal sealed class MapMiniView : Border
{
    /// <summary>Its size until it is resized, and the smallest it can be made.</summary>
    public const double Wide = 148, High = 168, Narrowest = 116, Lowest = 128;

    private readonly MapView _map = new() { IsHitTestVisible = false, Focusable = false };
    private readonly TextBlock _room = new() { FontSize = 13, FontWeight = FontWeight.SemiBold, Foreground = AppTheme.Text, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _area = new() { FontSize = 12, Foreground = AppTheme.Muted, TextTrimming = TextTrimming.CharacterEllipsis };
    private MapViewModel? _view;
    private WorldMap? _world;
    private int _target;

    private readonly StackPanel _caption;
    private readonly PathIcon _hint;
    private readonly Border _mark = new() { Width = 13, Height = 13, Margin = new Thickness(7), BorderBrush = AppTheme.Accent };
    private readonly Border _handle;

    /// <summary>The finger is on the corner: the session leaves its size and place alone.</summary>
    public bool Resizing { get; private set; }

    /// <summary>It was resized (and with it moved), and the finger is off again.</summary>
    public event Action? Resized;

    public MapMiniView()
    {
        Width = Wide;
        Height = High;
        CornerRadius = new CornerRadius(14);
        ClipToBounds = true;
        Background = AppTheme.Floating;
        BorderBrush = AppTheme.Border;
        BorderThickness = new Thickness(1);
        _caption = new StackPanel { Children = { _room, _area } };
        _hint = new PathIcon
        {
            Data = Icons.Expand, Width = 13, Height = 13, Foreground = AppTheme.Text, Margin = new Thickness(7),
            VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false,
        };
        // A corner big enough for a finger, with a small mark in it.
        _handle = new Border { Width = 40, Height = 40, Background = Brushes.Transparent, Child = _mark };
        Avalonia.Automation.AutomationProperties.SetName(_handle, "Resize the mini-map");
        Resize();
        var layout = new Grid { RowDefinitions = new RowDefinitions("*,Auto") };
        Grid.SetRow(_caption, 1);
        Grid.SetRowSpan(_handle, 2);
        layout.Children.Add(_map);
        layout.Children.Add(_hint);
        layout.Children.Add(_caption);
        layout.Children.Add(_handle);
        Child = layout;
        PlaceHandle();
        // Its character stays in the middle at any size.
        _map.SizeChanged += (_, _) =>
        {
            if (_view is { CurrentRoomId: { } room }) _view.CenterOnRoom(room);
        };
        AppTheme.Changed += () =>
        {
            if (_view is not null && _world is not null) _view.Settings = MapPageView.ThemedSettings(_world);
        };
        Avalonia.Automation.AutomationProperties.SetName(this, "Mini-map: opens the map");
    }

    /// <summary>
    /// The largest it gets: some of the output always shows (the map itself fills the screen), and its corner stays clear of
    /// the script buttons that float at the bottom right.
    /// </summary>
    private static Size Largest(Size area) => new(Math.Max(Narrowest, area.Width * 0.9), Math.Max(Lowest, area.Height * 0.7));

    /// <summary>The size asked for, as far as the output has room for it.</summary>
    public void SetSize(double width, double height, Size area)
    {
        Width = Math.Clamp(width, Narrowest, Largest(area).Width);
        Height = Math.Clamp(height, Lowest, Largest(area).Height);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == Canvas.LeftProperty || change.Property == Canvas.TopProperty) PlaceHandle();
    }

    /// <summary>The corner that has room to grow into: the one nearest the middle of the output.</summary>
    private void PlaceHandle()
    {
        if (Resizing || _handle is null) return;
        var area = (Parent as Control)?.Bounds.Size ?? default;
        double x = Canvas.GetLeft(this), y = Canvas.GetTop(this);
        var left = double.IsNaN(x) || x + Width / 2 > area.Width / 2;
        var top = !double.IsNaN(y) && y + Height / 2 > area.Height / 2;
        _handle.HorizontalAlignment = _mark.HorizontalAlignment = left ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        _handle.VerticalAlignment = _mark.VerticalAlignment = top ? VerticalAlignment.Top : VerticalAlignment.Bottom;
        _mark.BorderThickness = new Thickness(left ? 3 : 0, top ? 3 : 0, left ? 0 : 3, top ? 0 : 3);
        _mark.CornerRadius = new CornerRadius(left && top ? 6 : 0, !left && top ? 6 : 0, !left && !top ? 6 : 0, left && !top ? 6 : 0);
        // The room's name and the "opens the map" mark keep clear of it.
        _caption.Margin = new Thickness(left && !top ? 25 : 9, 4, !left && !top ? 25 : 9, 6);
        _hint.HorizontalAlignment = top && !left ? HorizontalAlignment.Left : HorizontalAlignment.Right;
    }

    private void Resize()
    {
        Point? start = null;
        var from = new Rect();
        _handle.PointerPressed += (_, e) =>
        {
            if (Parent is not Visual area) return;
            start = e.GetPosition(area);
            from = new Rect(Canvas.GetLeft(this), Canvas.GetTop(this), Width, Height);
            Resizing = true;
            e.Pointer.Capture(_handle);
            e.Handled = true;
        };
        _handle.PointerMoved += (_, e) =>
        {
            if (start is not { } at || Parent is not Control area) return;
            var moved = e.GetPosition(area) - at;
            var most = Largest(area.Bounds.Size);
            // The side the handle is on follows the finger, as far as the output's edge; the other side stays.
            if (_handle.HorizontalAlignment == HorizontalAlignment.Left)
            {
                Width = Math.Clamp(from.Width - moved.X, Narrowest, Math.Max(Narrowest, Math.Min(most.Width, from.Right - 4)));
                Canvas.SetLeft(this, from.Right - Width);
            }
            else Width = Math.Clamp(from.Width + moved.X, Narrowest, Math.Max(Narrowest, Math.Min(most.Width, area.Bounds.Width - 4 - from.X)));
            if (_handle.VerticalAlignment == VerticalAlignment.Top)
            {
                Height = Math.Clamp(from.Height - moved.Y, Lowest, Math.Max(Lowest, Math.Min(most.Height, from.Bottom - 4)));
                Canvas.SetTop(this, from.Bottom - Height);
            }
            else Height = Math.Clamp(from.Height + moved.Y, Lowest, Math.Max(Lowest, Math.Min(most.Height, area.Bounds.Height - 4 - from.Y)));
            e.Handled = true;
        };
        void End()
        {
            if (start is null) return;
            start = null;
            Resizing = false;
            PlaceHandle();
            Resized?.Invoke();
        }
        _handle.PointerReleased += (_, e) =>
        {
            End();
            e.Pointer.Capture(null);
            e.Handled = true;
        };
        _handle.PointerCaptureLost += (_, _) => End();
    }

    /// <summary>Shows the rooms around <paramref name="room"/>, and the way to <paramref name="target"/> while walking there (else 0).</summary>
    public void Show(WorldMap world, int room, int target = 0)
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
        if (target != _target || target > 0 && !_view.PathRoomIds.Contains(room))
            _view.PathRoomIds = target > 0 ? world.PathBetween(room, target)?.Rooms ?? [] : [];
        _target = target;
        _view.CurrentRoomId = room;
        _view.CenterOnRoom(room);
        _room.Text = world.Database.GetRoom(room)?.Name ?? "";
        _area.Text = world.ZoneOf(room);
    }
}
