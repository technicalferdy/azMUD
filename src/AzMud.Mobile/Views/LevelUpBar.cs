using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using AzMud.Core.Model;
using AzMud.Mobile.LevelUp;
using Button = Avalonia.Controls.Button;

namespace AzMud.Mobile.Views;

/// <summary>
/// Level Up's buttons over the output while a run is going: play or pause, stop, and the speed (a tap goes to the next).
/// They are there only during a run, on every platform, and are dragged anywhere in the <see cref="Canvas"/> they are in;
/// where they were left is kept in the session.
/// </summary>
internal sealed class LevelUpBar : Border
{
    private const double Slop = 8, Edge = 4;

    private readonly LevelUpEngine _engine;
    private readonly Profile _profile;
    private readonly Action _save;
    private readonly string _place;
    private readonly Button _play, _stop, _speed;
    private readonly PathIcon _playIcon;
    private Control? _area;
    private Point? _from;
    private Point _origin;
    private bool _dragging;

    /// <param name="place">The session option that keeps where the bar was left.</param>
    /// <param name="touch">Buttons sized for a finger, not for a mouse.</param>
    public LevelUpBar(LevelUpEngine engine, Profile profile, Action save, string place, bool touch)
    {
        _engine = engine;
        _profile = profile;
        _save = save;
        _place = place;
        double size = touch ? 44 : 30, icon = touch ? 18 : 14;
        Button Make(Control content, string name, Action act)
        {
            var button = new Button
            {
                Width = size, Height = size, Padding = new Thickness(0), CornerRadius = new CornerRadius(size / 4),
                Background = Brushes.Transparent, BorderThickness = new Thickness(0), Foreground = AppTheme.Text, Content = content,
                Focusable = false, HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
            };
            Name(button, name);
            button.Click += (_, _) => act();
            return button;
        }
        _playIcon = new PathIcon { Width = icon, Height = icon, Data = Icons.Pause };
        _play = Make(_playIcon, "Pause Level Up", () =>
        {
            if (_engine.State == LevelUpState.Paused) _engine.Resume();
            else _engine.Pause();
        });
        _stop = Make(new PathIcon { Width = icon, Height = icon, Data = Icons.Stop }, "Stop Level Up", () => _engine.Stop("stopped by you."));
        _speed = Make(new TextBlock { FontSize = touch ? 15 : 12, FontWeight = FontWeight.Bold }, "Level Up speed", NextSpeed);
        // The dots show that it can be dragged; so can the buttons.
        var grip = new PathIcon
        {
            Data = Icons.Grip, Width = touch ? 12 : 9, Height = touch ? 18 : 14, Foreground = AppTheme.Muted,
            Margin = new Thickness(touch ? 10 : 7, 0, touch ? 4 : 3, 0), VerticalAlignment = VerticalAlignment.Center,
        };
        Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { grip, _play, _stop, _speed } };
        Width = size * 3 + (touch ? 28 : 21);
        Height = size + 4;
        CornerRadius = new CornerRadius(touch ? 14 : 9);
        Background = AppTheme.Floating;
        BorderBrush = AppTheme.Border;
        BorderThickness = new Thickness(1);
        Padding = new Thickness(0, 1);
        Cursor = new Cursor(StandardCursorType.SizeAll);
        foreach (var button in new[] { _play, _stop, _speed }) button.Cursor = new Cursor(StandardCursorType.Hand);
        // Before the buttons, and though they handle it: a press that moves drags the bar instead of clicking.
        AddHandler(PointerPressedEvent, OnDown, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerMovedEvent, OnMove, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerReleasedEvent, OnUp, RoutingStrategies.Tunnel, handledEventsToo: true);
        AttachedToVisualTree += (_, _) =>
        {
            _engine.Changed += Show;
            _area = Parent as Control;
            if (_area is not null) _area.SizeChanged += OnAreaSize;
            Show();
            Place();
        };
        DetachedFromVisualTree += (_, _) =>
        {
            _engine.Changed -= Show;
            if (_area is not null) _area.SizeChanged -= OnAreaSize;
            _area = null;
        };
        Show();
    }

    private static void Name(Button button, string name)
    {
        Avalonia.Automation.AutomationProperties.SetName(button, name);
        ToolTip.SetTip(button, name);
    }

    private void Show()
    {
        IsVisible = _engine.IsActive;
        if (!IsVisible) return;
        var paused = _engine.State == LevelUpState.Paused;
        _playIcon.Data = paused ? Icons.Play : Icons.Pause;
        _play.Foreground = paused ? AppTheme.AccentText : AppTheme.Text;
        Name(_play, paused ? "Resume Level Up" : "Pause Level Up");
        _play.IsEnabled = paused || _engine.State is LevelUpState.Running or LevelUpState.Resting or LevelUpState.Walking;
        ((TextBlock)_speed.Content!).Text = LevelUpSettings.SpeedText(_engine.Speed);
    }

    private void NextSpeed()
    {
        var speeds = LevelUpSettings.Speeds;
        var next = speeds.FirstOrDefault(s => s > _engine.Speed + 0.01);
        if (next <= 0) next = speeds[0];
        _engine.SetSpeed(next);
        var settings = LevelUpSettings.Load(_profile);
        settings.Speed = next;
        settings.Save(_profile);
        _save();
    }

    // ------------------------------------------------------------------ where it is

    private void OnAreaSize(object? sender, SizeChangedEventArgs e) => Place();

    /// <summary>Where it was left (else the top left), kept inside the output.</summary>
    private void Place()
    {
        if (_dragging) return;
        if (_profile.Options.GetValueOrDefault(_place)?.Split(',') is [var xs, var ys]
            && double.TryParse(xs, NumberStyles.Float, CultureInfo.InvariantCulture, out var x)
            && double.TryParse(ys, NumberStyles.Float, CultureInfo.InvariantCulture, out var y)) Move(x, y);
        else Move(8, 8);
    }

    private void Move(double x, double y)
    {
        var area = _area?.Bounds.Size ?? default;
        if (area.Width <= 0 || area.Height <= 0) return;
        Canvas.SetLeft(this, Math.Clamp(x, Edge, Math.Max(Edge, area.Width - Width - Edge)));
        Canvas.SetTop(this, Math.Clamp(y, Edge, Math.Max(Edge, area.Height - Height - Edge)));
    }

    private void OnDown(object? sender, PointerPressedEventArgs e)
    {
        if (_area is null) return;
        _from = e.GetPosition(_area);
        _origin = new Point(Canvas.GetLeft(this), Canvas.GetTop(this));
        _dragging = false;
        // The output behind it does not get the press (a click there would select text); the buttons still do.
        if (ReferenceEquals(e.Source, this)) e.Handled = true;
    }

    private void OnMove(object? sender, PointerEventArgs e)
    {
        if (_from is not { } from || _area is null) return;
        if (e.Pointer.Type == PointerType.Mouse && !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            End();
            return;
        }
        var moved = e.GetPosition(_area) - from;
        if (!_dragging && Math.Abs(moved.X) + Math.Abs(moved.Y) < Slop) return;
        if (!_dragging)
        {
            _dragging = true;
            Opacity = 0.7;
            e.Pointer.Capture(this); // a button that was pressed lets go: it is not clicked
        }
        Move(_origin.X + moved.X, _origin.Y + moved.Y);
        e.Handled = true;
    }

    private void OnUp(object? sender, PointerReleasedEventArgs e)
    {
        if (_dragging)
        {
            e.Pointer.Capture(null);
            e.Handled = true;
        }
        End();
    }

    private void End()
    {
        _from = null;
        if (!_dragging) return;
        _dragging = false;
        Opacity = 1;
        _profile.Options[_place] = FormattableString.Invariant($"{Canvas.GetLeft(this):0},{Canvas.GetTop(this):0}");
        _save();
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        End();
    }
}
