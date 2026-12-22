using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using AzMud.App.ViewModels;
using AppTheme = AzMud.Mobile.AppTheme;

namespace AzMud.App.Views;

/// <summary>
/// The vitals strip under the toolbar (design B, as the tablet's): one cell per gauge of the session (HP, mana, moves…),
/// each a big number over its maximum, the percentage, and a thin bar in the gauge's colour; a cell under a quarter is
/// tinted red. The tick countdown sits at the end. Hidden while the session has no gauges. A click on a gauge runs its
/// command, as on the status strip.
/// </summary>
public sealed class VitalsStripView : UserControl
{
    private static readonly IBrush Low = new SolidColorBrush(Color.Parse("#E5534B"));
    private static readonly IBrush LowTint = new SolidColorBrush(Color.FromArgb(0x26, 0xE5, 0x53, 0x4B));

    private readonly Grid _cells = new() { Margin = new Thickness(10, 6) };
    private SessionViewModel? _session;
    private readonly List<GaugeViewModel> _watched = [];

    public VitalsStripView()
    {
        Content = new Border
        {
            Child = _cells,
            BorderThickness = new Thickness(0, 0, 0, 1),
            BorderBrush = AppTheme.Line,
        };
        IsVisible = false;
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_session is { } old)
        {
            old.StatusStrip.Gauges.CollectionChanged -= OnGaugesChanged;
            old.PropertyChanged -= OnSessionChanged;
        }
        _session = DataContext as SessionViewModel;
        if (_session is { } now)
        {
            now.StatusStrip.Gauges.CollectionChanged += OnGaugesChanged;
            now.PropertyChanged += OnSessionChanged;
        }
        Rebuild();
    }

    private void OnGaugesChanged(object? sender, NotifyCollectionChangedEventArgs e) => Rebuild();

    private void OnSessionChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SessionViewModel.TickTimerText) or nameof(SessionViewModel.TickSoon)) Rebuild();
    }

    private void OnGaugeChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(GaugeViewModel.Value) or nameof(GaugeViewModel.Maximum) or nameof(GaugeViewModel.Caption) or nameof(GaugeViewModel.Fill))
            Rebuild();
    }

    private void Rebuild()
    {
        foreach (var gauge in _watched) gauge.PropertyChanged -= OnGaugeChanged;
        _watched.Clear();
        _cells.Children.Clear();
        _cells.ColumnDefinitions.Clear();
        var gauges = _session?.StatusStrip.Gauges.ToList() ?? [];
        IsVisible = gauges.Count > 0;
        if (gauges.Count == 0) return;
        var column = 0;
        foreach (var gauge in gauges)
        {
            gauge.PropertyChanged += OnGaugeChanged;
            _watched.Add(gauge);
            _cells.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star));
            var cell = Cell(gauge);
            Grid.SetColumn(cell, column++);
            _cells.Children.Add(cell);
        }
        if (_session is { HasTickTimer: true } session)
        {
            _cells.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
            var tick = new Border
            {
                CornerRadius = new CornerRadius(10), Padding = new Thickness(10, 3), Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center, Background = AppTheme.Line,
                Child = new TextBlock
                {
                    Text = "⏱ " + session.TickTimerText.Replace("Tick ", "") + "s", FontSize = 12, FontWeight = FontWeight.Bold,
                    Foreground = session.TickSoon ? Low : AppTheme.Accent,
                },
            };
            ToolTip.SetTip(tick, "Seconds to the next tick");
            Grid.SetColumn(tick, column);
            _cells.Children.Add(tick);
        }
    }

    private Control Cell(GaugeViewModel gauge)
    {
        var fraction = gauge.Maximum > 0 ? Math.Clamp(gauge.Value / gauge.Maximum, 0, 1) : 0;
        var low = gauge.Maximum > 0 && fraction < 0.25;
        var inv = CultureInfo.InvariantCulture;
        var caption = new TextBlock
        {
            Text = gauge.Caption.Trim().ToUpperInvariant(), FontSize = 10, FontWeight = FontWeight.Bold, LetterSpacing = 1,
            Foreground = AppTheme.Muted, VerticalAlignment = VerticalAlignment.Bottom,
        };
        var numbers = new TextBlock { VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(6, 0, 0, 0) };
        numbers.Inlines!.Add(new Avalonia.Controls.Documents.Run(gauge.Value.ToString("0.##", inv))
        {
            FontSize = 18, FontWeight = FontWeight.Bold, Foreground = low ? Low : AppTheme.Text,
        });
        numbers.Inlines.Add(new Avalonia.Controls.Documents.Run("/" + gauge.Maximum.ToString("0.##", inv)) { FontSize = 11, Foreground = AppTheme.Muted });
        var percent = new TextBlock
        {
            Text = string.Create(inv, $"{fraction * 100:0}%"), FontSize = 11, FontWeight = FontWeight.SemiBold,
            Foreground = low ? Low : AppTheme.Muted, VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Right,
        };
        var top = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*") };
        top.Children.Add(caption);
        Grid.SetColumn(numbers, 1);
        top.Children.Add(numbers);
        Grid.SetColumn(percent, 2);
        top.Children.Add(percent);
        var bar = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions(string.Create(inv, $"{fraction:0.###}*,{1 - fraction:0.###}*")),
            Height = 4, Margin = new Thickness(0, 3, 0, 0),
        };
        var track = new Border { CornerRadius = new CornerRadius(2), Background = AppTheme.Line };
        Grid.SetColumnSpan(track, 2);
        bar.Children.Add(track);
        bar.Children.Add(new Border { CornerRadius = new CornerRadius(2), Background = low ? Low : gauge.Fill });
        var cell = new Border
        {
            Margin = new Thickness(0, 0, 10, 0), Padding = new Thickness(6, 2), CornerRadius = new CornerRadius(4),
            Background = low ? LowTint : Brushes.Transparent,
            Child = new StackPanel { Children = { top, bar } },
        };
        ToolTip.SetTip(cell, gauge.ToolTip);
        if (gauge.HasCommand)
        {
            cell.Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand);
            cell.PointerPressed += (_, _) => gauge.ClickCommand.Execute(null);
        }
        return cell;
    }
}
