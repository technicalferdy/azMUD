using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace AzMud.Mobile.Affects;

/// <summary>
/// The Affects window (the phone's shield, the tablet's and desktop's docked status window): the spells as tiles, two to a row, each with a bar of ticks left, the soonest to wear off
/// first (red at 3 or fewer, ∞ for permanent ones), with about how long that is ("~8m"). A spell that wore off stays at
/// the top, dimmed, counting 0, -1, -2, -3, then goes. While the game sends no spells over GMCP, the status window's own
/// lines (<paramref name="fallback"/>) are shown instead.
/// </summary>
public sealed class AffectsView : UserControl
{
    private static readonly IBrush Low = new SolidColorBrush(Color.Parse("#E5534B"));
    private static readonly IBrush White = Brushes.White;

    private readonly AffectsTracker _tracker;
    private readonly Control? _fallback;
    private readonly StackPanel _body = new() { Spacing = 8, Margin = new Thickness(10, 8) };

    public AffectsView(AffectsTracker tracker, Control? fallback)
    {
        _tracker = tracker;
        _fallback = fallback;
        // Never a scroll bar: the tiles shrink to fit (see Rebuild), and if even the densest size is too tall the whole
        // window is scaled down to fit (a Viewbox that only ever shrinks).
        Content = new Viewbox
        {
            Child = _body, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly,
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
        };
        _tracker.Changed += Rebuild;
        AppTheme.Changed += Rebuild;
        Rebuild();
    }

    /// <summary>
    /// The largest text size of the spell rows (the heading follows it). A narrow window makes it smaller, down
    /// to <see cref="MinTextSize"/>, so the rows always fit.
    /// </summary>
    public double TextSize
    {
        get => _baseSize;
        set { _baseSize = value; Fit(Bounds.Width, force: true); }
    }
    private double _baseSize = 13;
    private double _textSize = 13;

    private const double MinTextSize = 9;

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        if (e.WidthChanged) Fit(e.NewSize.Width, force: false);
        else if (e.HeightChanged) Rebuild(); // a taller or shorter window: the tiles' size is picked again
    }

    /// <summary>The text size for this width: full size from about 300 pixels, smaller below (each column is half of it).</summary>
    private void Fit(double width, bool force)
    {
        var size = width > 0 ? Math.Clamp(Math.Floor(width / 300 * _baseSize * 2) / 2, MinTextSize, _baseSize) : _baseSize;
        if (!force && Math.Abs(size - _textSize) < 0.25) return;
        _textSize = size;
        Rebuild();
    }

    /// <summary>
    /// How the spells are laid out, biggest first: the window takes the biggest that fits its height, so the tiles shrink
    /// as the list grows and every spell stays in view without scrolling.
    /// </summary>
    private enum TileSize
    {
        /// <summary>Two across: the name over a big tick count and its time, the bar along the bottom.</summary>
        Tall,
        /// <summary>Two across: the name over the ticks and time in normal size.</summary>
        Medium,
        /// <summary>Two across, one line: the name, the ticks and the time side by side.</summary>
        Slim,
        /// <summary>Three across (in a window wide enough), one line, slightly smaller text.</summary>
        Dense,
    }

    private void Rebuild()
    {
        var height = Bounds.Height;
        var width = Bounds.Width;
        // The Viewbox gives its child all the room it wants: the body is held to the window's width so the tiles share it.
        // (less its own margin, or the Viewbox would shrink it a little every time).
        _body.Width = width > 0 ? Math.Max(0, width - _body.Margin.Left - _body.Margin.Right) : double.NaN;
        foreach (var size in Enum.GetValues<TileSize>())
        {
            Build(size);
            // The last size stays whatever it takes (then the Viewbox scales it down to fit); before the first layout, the biggest.
            if (size == TileSize.Dense || height <= 0 || width <= 0) return;
            _body.Measure(new Avalonia.Size(width, double.PositiveInfinity));
            if (_body.DesiredSize.Height <= height) return;
        }
    }

    private void Build(TileSize size)
    {
        _body.Children.Clear();
        var text = size == TileSize.Dense ? Math.Max(MinTextSize, _textSize - 1.5) : _textSize;

        if (!_tracker.FromGmcp)
        {
            if (_fallback is not null) _body.Children.Add(_fallback);
            return;
        }
        _body.Children.Add(Heading("AFFECTS", "ticks left"));
        var spells = _tracker.Spells;
        if (spells.Count == 0)
            _body.Children.Add(new TextBlock { Text = "Nothing on you", FontSize = _textSize, Foreground = AppTheme.Muted });
        // Tiles two a row (three when dense and the window is wide enough for them).
        var across = size == TileSize.Dense && Bounds.Width >= 260 ? 3 : 2;
        var gap = size >= TileSize.Slim ? 4 : 6;
        var grid = new Grid();
        for (var c = 0; c < across; c++) grid.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star));
        for (var i = 0; i < spells.Count; i++)
        {
            if (i % across == 0) grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var column = i % across;
            var cell = Cell(spells[i], size, text);
            cell.Margin = new Thickness(column == 0 ? 0 : gap / 2.0, 0, column == across - 1 ? 0 : gap / 2.0, gap);
            Grid.SetRow(cell, i / across);
            Grid.SetColumn(cell, column);
            grid.Children.Add(cell);
        }
        _body.Children.Add(grid);
    }

    /// <summary>A tile's background: a shade darker than the window's, whatever the theme.</summary>
    private static readonly IBrush TileBack = new SolidColorBrush(Color.FromArgb(0x30, 0, 0, 0));

    /// <summary>
    /// A spell's tile (design 6), in one of the sizes: the name, the ticks with the time beside them, and the bar along
    /// the tile's bottom edge. One that wore off has a red border. The full name is its tooltip.
    /// </summary>
    private Control Cell(AffectsTracker.Spell spell, TileSize size, double text)
    {
        var colour = spell.WornOff ? Low : spell.Permanent ? AppTheme.Muted : spell.Ticks <= 3 ? Low : AppTheme.Accent;
        var fraction = spell.WornOff ? 0 : spell.Permanent ? 1 : spell.Longest > 0 ? Math.Clamp(spell.Ticks / (double)spell.Longest, 0, 1) : 0;
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        var pad = Math.Round(text * (size >= TileSize.Slim ? 0.45 : 0.55));
        var count = spell.WornOff ? (spell.Off == 0 ? "0" : "-" + spell.Off) : spell.Permanent ? "∞" : spell.Ticks.ToString(inv);
        var when = spell.WornOff ? "off" : spell.Permanent ? "" : AffectsTracker.Duration(spell.Ticks);
        var ticks = new TextBlock
        {
            Text = count, FontWeight = FontWeight.Bold, Foreground = colour, VerticalAlignment = VerticalAlignment.Bottom,
            FontSize = size switch { TileSize.Tall => text * 1.45, TileSize.Medium => text * 1.1, _ => text },
        };
        var time = new TextBlock
        {
            Text = when, FontSize = text - 2.5, Foreground = spell.WornOff ? Low : AppTheme.Muted, VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(4, 0, 0, size == TileSize.Tall ? text * 0.18 : 1), IsVisible = when.Length > 0,
        };
        var name = new TextBlock
        {
            Text = spell.Name, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Bottom,
            FontSize = size >= TileSize.Slim ? text - 0.5 : text - 1.5, Foreground = size >= TileSize.Slim ? AppTheme.Text : AppTheme.Muted,
        };
        Control content;
        if (size >= TileSize.Slim)
        {
            // One line: the name takes what is left beside the ticks and time.
            var line = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), Margin = new Thickness(pad, pad * 0.55, pad, pad * 0.35) };
            name.Margin = new Thickness(0, 0, 4, 0);
            line.Children.Add(name);
            Grid.SetColumn(ticks, 1);
            line.Children.Add(ticks);
            Grid.SetColumn(time, 2);
            line.Children.Add(time);
            content = line;
        }
        else
        {
            name.Margin = new Thickness(pad, pad * 0.7, pad, 0);
            var numbers = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(pad, 0, pad, size == TileSize.Medium ? pad * 0.3 : 0) };
            numbers.Children.Add(ticks);
            numbers.Children.Add(time);
            content = new StackPanel { Children = { name, numbers } };
        }
        var bar = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions(string.Create(inv, $"{fraction:0.###}*,{1 - fraction:0.###}*")),
            Height = size >= TileSize.Slim ? 2 : 3, Margin = new Thickness(0, size == TileSize.Tall ? pad * 0.5 : 0, 0, 0),
        };
        bar.Children.Add(new Border { Background = colour });
        var tile = new Border
        {
            CornerRadius = new CornerRadius(size >= TileSize.Slim ? 5 : 7), ClipToBounds = true, Background = TileBack,
            BorderThickness = new Thickness(1), BorderBrush = spell.WornOff ? Low : AppTheme.Line,
            Child = new DockPanel { LastChildFill = true, Children = { bar, content } },
        };
        DockPanel.SetDock(bar, Avalonia.Controls.Dock.Bottom);
        ToolTip.SetTip(tile, when.Length > 0 ? $"{spell.Name}: {count} ticks, {when}" : spell.Name);
        return tile;
    }

    private Control Heading(string title, string right)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(0, 2, 0, 0) };
        grid.Children.Add(new TextBlock { Text = title, FontSize = _textSize - 2, FontWeight = FontWeight.Bold, LetterSpacing = 1, Foreground = AppTheme.Muted });
        var note = new TextBlock { Text = right, FontSize = _textSize - 2, FontWeight = FontWeight.SemiBold, Foreground = AppTheme.Muted };
        Grid.SetColumn(note, 1);
        grid.Children.Add(note);
        return grid;
    }

}
