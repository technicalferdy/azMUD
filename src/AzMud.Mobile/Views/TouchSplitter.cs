using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace AzMud.Mobile.Views;

/// <summary>
/// A divider a finger can find and drag: a 14-point bar (styled <c>GridSplitter.touch</c> in MobileStyles.axaml) with a
/// grip handle drawn in its middle. Both go straight into the grid whose rows the divider resizes (a GridSplitter
/// resizes its parent grid, so it cannot be wrapped); the grip does not take touches, the bar does.
/// </summary>
internal static class TouchSplitter
{
    public const double Size = 14;

    /// <summary>Adds a divider between rows to <paramref name="grid"/>, in <paramref name="row"/> (an Auto row).</summary>
    public static GridSplitter AddRows(Grid grid, int row, out Control grip)
    {
        var splitter = new GridSplitter { ResizeDirection = GridResizeDirection.Rows, Classes = { "touch" }, Height = Size };
        grip = new Border
        {
            Width = 44,
            Height = 4,
            CornerRadius = new CornerRadius(2),
            Background = new SolidColorBrush(Color.FromArgb(0xB0, 0xFF, 0xFF, 0xFF)),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
        };
        Grid.SetRow(splitter, row);
        Grid.SetRow(grip, row);
        grid.Children.Add(splitter);
        grid.Children.Add(grip);
        return splitter;
    }
}
