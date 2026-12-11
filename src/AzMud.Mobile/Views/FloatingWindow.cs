using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace AzMud.Mobile.Views;

/// <summary>
/// A window floating over a tablet's session (the package editor): moved by dragging its title bar, resized by the
/// handle in its bottom-right corner, made to fill the screen (and back) with ⤢, closed with ✕. It always stays wholly
/// on screen. Where it was left (position, size, filled) is handed to <c>remember</c> as "x,y,w,h,max" and comes back
/// through <c>saved</c>.
/// </summary>
internal sealed class FloatingWindow : Border
{
    private const double SmallestWidth = 360, SmallestHeight = 420, Edge = 8;

    private readonly Action<string> _remember;
    private readonly Button _maximize;
    private readonly Size _firstSize;
    private Rect _frame;
    private bool _max, _placed;

    /// <param name="firstSize">Its size the first time (then as it was left); 900 × 720 if not given.</param>
    /// <param name="extra">More buttons for the title bar, before Fill the screen (the assistant's Dock).</param>
    public FloatingWindow(string title, Control content, string? saved, Action<string> remember, Action close, Size? firstSize = null,
        IReadOnlyList<(string Glyph, string Name, Action Act)>? extra = null)
    {
        _remember = remember;
        _firstSize = firstSize ?? new Size(900, 720);
        HorizontalAlignment = HorizontalAlignment.Left;
        VerticalAlignment = VerticalAlignment.Top;
        CornerRadius = new CornerRadius(16);
        ClipToBounds = true;
        Background = AppTheme.Background;
        BorderBrush = AppTheme.Border;
        BorderThickness = new Thickness(1);
        BoxShadow = BoxShadows.Parse("0 24 60 0 #B0000000");

        var heading = new TextBlock
        {
            Text = title.ToUpperInvariant(), FontSize = 12, FontWeight = FontWeight.Bold, LetterSpacing = 1, Foreground = AppTheme.Muted,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 0, 0), IsHitTestVisible = false,
        };
        var grip = new Border
        {
            Width = 40, Height = 5, CornerRadius = new CornerRadius(3), Background = AppTheme.Border,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false,
        };
        _maximize = BarButton("⤢", "Fill the screen", ToggleMaximize);
        var closeButton = BarButton("✕", "Close", close);
        var extras = extra?.Select(e => BarButton(e.Glyph, e.Name, e.Act)).ToList() ?? [];
        var bar = new Grid
        {
            Height = 40, Background = AppTheme.KeyMain,
            ColumnDefinitions = new ColumnDefinitions("*" + string.Concat(Enumerable.Repeat(",Auto", extras.Count + 2))),
            Children = { heading, grip },
        };
        Grid.SetColumnSpan(grip, extras.Count + 3);
        for (var i = 0; i < extras.Count; i++)
        {
            Grid.SetColumn(extras[i], 1 + i);
            bar.Children.Add(extras[i]);
        }
        Grid.SetColumn(_maximize, extras.Count + 1);
        Grid.SetColumn(closeButton, extras.Count + 2);
        bar.Children.Add(_maximize);
        bar.Children.Add(closeButton);
        Drag(bar, (frame, delta) => frame.Translate(delta));
        bar.DoubleTapped += (_, _) => ToggleMaximize();

        var resize = new Border
        {
            Width = 32, Height = 32, Background = Brushes.Transparent, HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom, ZIndex = 20,
            Child = new Border
            {
                Width = 14, Height = 14, Margin = new Thickness(0, 0, 5, 5), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
                BorderBrush = AppTheme.Border, BorderThickness = new Thickness(0, 0, 3, 3), CornerRadius = new CornerRadius(0, 0, 6, 0),
            },
        };
        Avalonia.Automation.AutomationProperties.SetName(resize, "Resize");
        Drag(resize, (frame, delta) => new Rect(frame.X, frame.Y, Math.Max(SmallestWidth, frame.Width + delta.X), Math.Max(SmallestHeight, frame.Height + delta.Y)));

        var body = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        Grid.SetRow(content, 1);
        body.Children.Add(bar);
        body.Children.Add(content);
        Child = new Panel { Children = { body, resize } };

        if (Parse(saved) is { } last)
        {
            _frame = last.Frame;
            _max = last.Max;
            _placed = true;
        }
        AttachedToVisualTree += (_, _) =>
        {
            if (Parent is Control area) area.SizeChanged += (_, _) => Apply(save: false);
            Dispatcher.UIThread.Post(() => Apply(save: false), DispatcherPriority.Loaded);
        };
    }

    private static Button BarButton(string glyph, string name, Action act)
    {
        var button = new Button
        {
            Content = glyph, Width = 40, Height = 40, Padding = new Thickness(0), FontSize = 16, Background = Brushes.Transparent,
            BorderThickness = new Thickness(0), Foreground = AppTheme.Muted, CornerRadius = new CornerRadius(20),
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
        };
        Avalonia.Automation.AutomationProperties.SetName(button, name);
        button.Click += (_, _) => act();
        return button;
    }

    /// <summary>Dragging <paramref name="handle"/> changes the frame (move or resize); saved when the finger lifts.</summary>
    private void Drag(Control handle, Func<Rect, Vector, Rect> change)
    {
        Point? start = null;
        var startFrame = new Rect();
        handle.PointerPressed += (_, e) =>
        {
            if (_max || Parent is not Visual area || e.Source is Button) return;
            start = e.GetPosition(area);
            startFrame = _frame;
            e.Pointer.Capture(handle);
            e.Handled = true;
        };
        handle.PointerMoved += (_, e) =>
        {
            if (start is not { } from || Parent is not Visual area) return;
            _frame = change(startFrame, e.GetPosition(area) - from);
            Apply(save: false);
            e.Handled = true;
        };
        void End()
        {
            if (start is null) return;
            start = null;
            Apply(save: true);
        }
        handle.PointerReleased += (_, e) =>
        {
            End();
            e.Pointer.Capture(null);
        };
        handle.PointerCaptureLost += (_, _) => End();
    }

    private void ToggleMaximize()
    {
        _max = !_max;
        Apply(save: true);
    }

    /// <summary>Puts the window where its frame says, kept on screen (or filling it).</summary>
    private void Apply(bool save)
    {
        if (Parent is not Control area || area.Bounds.Width <= 0) return;
        var room = area.Bounds.Size;
        _maximize.Content = _max ? "⤡" : "⤢";
        Avalonia.Automation.AutomationProperties.SetName(_maximize, _max ? "Make smaller" : "Fill the screen");
        if (_max)
        {
            Margin = new Thickness(0);
            Width = room.Width;
            Height = room.Height;
            CornerRadius = new CornerRadius(0);
        }
        else
        {
            if (!_placed)
            {
                // First time: wide enough for the list and the setting side by side, in the middle.
                var w = Math.Min(_firstSize.Width, room.Width - 2 * Edge);
                var h = Math.Min(_firstSize.Height, room.Height - 2 * Edge);
                _frame = new Rect((room.Width - w) / 2, (room.Height - h) / 2, w, h);
                _placed = true;
            }
            var width = Math.Clamp(_frame.Width, Math.Min(SmallestWidth, room.Width), room.Width);
            var height = Math.Clamp(_frame.Height, Math.Min(SmallestHeight, room.Height), room.Height);
            var x = Math.Clamp(_frame.X, 0, Math.Max(0, room.Width - width));
            var y = Math.Clamp(_frame.Y, 0, Math.Max(0, room.Height - height));
            _frame = new Rect(x, y, width, height);
            Margin = new Thickness(x, y, 0, 0);
            Width = width;
            Height = height;
            CornerRadius = new CornerRadius(16);
        }
        if (save)
            _remember(string.Join(",", new[] { _frame.X, _frame.Y, _frame.Width, _frame.Height }.Select(v => v.ToString("0", CultureInfo.InvariantCulture)))
                      + (_max ? ",max" : ""));
    }

    private static (Rect Frame, bool Max)? Parse(string? saved)
    {
        var parts = saved?.Split(',');
        if (parts is not { Length: >= 4 }) return null;
        var numbers = new double[4];
        for (var i = 0; i < 4; i++)
            if (!double.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out numbers[i])) return null;
        if (numbers[2] <= 0 || numbers[3] <= 0) return null;
        return (new Rect(numbers[0], numbers[1], numbers[2], numbers[3]), parts.Length > 4 && parts[4] == "max");
    }
}
