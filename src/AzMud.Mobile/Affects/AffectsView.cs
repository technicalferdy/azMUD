using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace AzMud.Mobile.Affects;

/// <summary>
/// The Affects window (the phone's shield, the tablet's and desktop's docked status window): a row of chips for what is
/// going on (⚔ Fighting, the language, ⌃ Level Up), then the spells with a bar of ticks left, the soonest to wear off
/// first (red at 3 or fewer, ∞ for permanent ones), with about how long that is ("~8m"). A spell that wore off stays at
/// the top, dimmed, counting 0, -1, -2, -3, then goes. While the game sends no spells over GMCP, the status window's own
/// lines (<paramref name="fallback"/>) are shown under the chips instead.
/// </summary>
public sealed class AffectsView : UserControl
{
    private static readonly IBrush Low = new SolidColorBrush(Color.Parse("#E5534B"));
    private static readonly IBrush White = Brushes.White;

    private readonly AffectsTracker _tracker;
    private readonly Control? _fallback;
    private readonly StackPanel _body = new() { Spacing = 8, Margin = new Thickness(12, 10) };

    public AffectsView(AffectsTracker tracker, Control? fallback)
    {
        _tracker = tracker;
        _fallback = fallback;
        Content = new ScrollViewer { Content = _body, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        _tracker.Changed += Rebuild;
        AppTheme.Changed += Rebuild;
        Rebuild();
    }

    /// <summary>The text size of the spell rows (the chips and headings follow it).</summary>
    public double TextSize
    {
        get => _textSize;
        set { _textSize = value; Rebuild(); }
    }
    private double _textSize = 13;

    private void Rebuild()
    {
        _body.Children.Clear();
        var chips = new WrapPanel { Orientation = Orientation.Horizontal };
        if (_tracker.Fighting) chips.Children.Add(Chip("⚔ Fighting", Low, filled: true));
        if (_tracker.Language is { Length: > 0 } language) chips.Children.Add(Chip(Title(language), AppTheme.Muted, filled: false, text: AppTheme.Text));
        if (_tracker.LevelUp) chips.Children.Add(Chip("⌃ Level Up", AppTheme.Accent, filled: false, text: AppTheme.Accent));
        if (chips.Children.Count > 0) _body.Children.Add(chips);

        if (!_tracker.FromGmcp)
        {
            if (_fallback is not null) _body.Children.Add(_fallback);
            return;
        }
        _body.Children.Add(Heading("AFFECTS", "ticks left"));
        var spells = _tracker.Spells;
        if (spells.Count == 0)
            _body.Children.Add(new TextBlock { Text = "Nothing on you", FontSize = _textSize, Foreground = AppTheme.Muted });
        foreach (var spell in spells) _body.Children.Add(Row(spell));
    }

    private Control Row(AffectsTracker.Spell spell)
    {
        var colour = spell.WornOff ? Low : spell.Permanent ? AppTheme.Muted : spell.Ticks <= 3 ? Low : AppTheme.Accent;
        var fraction = spell.WornOff ? 0 : spell.Permanent ? 1 : spell.Longest > 0 ? Math.Clamp(spell.Ticks / (double)spell.Longest, 0, 1) : 0;
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions(string.Create(inv, $"*,{_textSize * 6.2 + 8:0},{_textSize * 2.4:0},{_textSize * 3.6:0}")) };
        grid.Children.Add(new TextBlock
        {
            Margin = new Thickness(0, 0, 8, 0), Text = spell.Name, FontSize = _textSize, Opacity = spell.WornOff ? 0.6 : 1,
            Foreground = AppTheme.Text, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
        });
        var bar = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions(string.Create(inv, $"{fraction:0.###}*,{1 - fraction:0.###}*")),
            Height = 6, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center,
        };
        var track = new Border { CornerRadius = new CornerRadius(3), Background = AppTheme.Line };
        Grid.SetColumnSpan(track, 2);
        bar.Children.Add(track);
        bar.Children.Add(new Border { CornerRadius = new CornerRadius(3), Background = colour });
        Grid.SetColumn(bar, 1);
        grid.Children.Add(bar);
        var ticks = new TextBlock
        {
            Text = spell.WornOff ? (spell.Off == 0 ? "0" : "-" + spell.Off) : spell.Permanent ? "∞" : spell.Ticks.ToString(inv),
            FontSize = _textSize, FontWeight = FontWeight.Bold, Foreground = colour,
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(ticks, 2);
        grid.Children.Add(ticks);
        var time = new TextBlock
        {
            Text = spell.WornOff ? "off" : spell.Permanent ? "" : AffectsTracker.Duration(spell.Ticks),
            FontSize = _textSize - 2, Foreground = spell.WornOff ? Low : AppTheme.Muted,
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(time, 3);
        grid.Children.Add(time);
        return grid;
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

    private Control Chip(string label, IBrush colour, bool filled, IBrush? text = null) => new Border
    {
        CornerRadius = new CornerRadius(11), Padding = new Thickness(8, 2), Margin = new Thickness(0, 0, 6, 6),
        Background = filled ? colour : Brushes.Transparent, BorderBrush = colour, BorderThickness = new Thickness(1.5),
        Child = new TextBlock { Text = label, FontSize = _textSize - 2, FontWeight = FontWeight.Bold, Foreground = filled ? White : text ?? colour },
    };

    private static string Title(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];
}
