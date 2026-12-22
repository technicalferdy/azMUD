using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using AzMud.App.ViewModels;

namespace AzMud.App.Views;

/// <summary>
/// The font picker of a window (▾ › Font…): a filter box, the fonts each shown in itself, the size, a preview of game text
/// in the choice, and Use Output Font / Cancel / Save.
/// </summary>
public sealed class WindowFontWindow : Window
{
    private const string Sample = "You are hungry.\nInu'Yasha|1798/1798 739/739 406/406  ESW  Room of Repose>\nThe quick brown fox jumps over the lazy dog 0123456789";

    public WindowFontWindow(WindowFontViewModel font)
    {
        DataContext = font;
        Title = font.Title;
        Width = 480;
        Height = 560;
        MinWidth = 380;
        MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        // Wired by hand rather than bound: the release builds are trimmed, and reflection bindings would not survive it.
        var filter = new TextBox { Watermark = "Filter fonts (\"mono\", \"cour\")…" };
        var list = new ListBox
        {
            ItemsSource = font.Fonts,
            SelectedItem = font.Font,
            ItemTemplate = new FuncDataTemplate<string>((name, _) => new TextBlock
            {
                Text = name, FontSize = 14,
                // A recycled row is built with no item (null): the default font, never FontFamily("") (it throws).
                FontFamily = string.IsNullOrWhiteSpace(name) || name == WindowOptionsViewModel.SameFont ? FontFamily.Default : new FontFamily(name),
                FontStyle = name == WindowOptionsViewModel.SameFont ? FontStyle.Italic : FontStyle.Normal,
            }),
        };
        var size = new NumericUpDown { Minimum = 6, Maximum = 72, Increment = 0.5m, FormatString = "0.#", Width = 130, Value = (decimal)font.FontSize };
        var preview = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(0x12, 0x12, 0x12)), CornerRadius = new CornerRadius(6), Padding = new Thickness(10, 8),
        };
        var sample = new TextBlock
        {
            Text = Sample, Foreground = new SolidColorBrush(Color.FromRgb(0xD6, 0xD6, 0xD6)), TextWrapping = TextWrapping.Wrap,
            FontFamily = font.PreviewFont, FontSize = font.FontSize,
        };
        preview.Child = sample;

        filter.TextChanged += (_, _) => font.Filter = filter.Text ?? "";
        list.SelectionChanged += (_, _) => { if (list.SelectedItem is string picked) font.Font = picked; };
        size.ValueChanged += (_, e) => { if (e.NewValue is { } v && v > 0) font.FontSize = (double)v; };
        font.PropertyChanged += (_, e) =>
        {
            switch (e.PropertyName)
            {
                case nameof(WindowFontViewModel.Fonts):
                    list.ItemsSource = font.Fonts;
                    list.SelectedItem = font.Font;
                    break;
                case nameof(WindowFontViewModel.Font):
                    if (!Equals(list.SelectedItem, font.Font)) list.SelectedItem = font.Font;
                    sample.FontFamily = font.PreviewFont;
                    break;
                case nameof(WindowFontViewModel.FontSize):
                    sample.FontSize = font.FontSize;
                    if (size.Value != (decimal)font.FontSize) size.Value = (decimal)font.FontSize;
                    break;
                case nameof(WindowFontViewModel.Filter):
                    if (filter.Text != font.Filter) filter.Text = font.Filter;
                    break;
            }
        };
        var sizeRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        sizeRow.Children.Add(new TextBlock { Text = "Size", VerticalAlignment = VerticalAlignment.Center });
        sizeRow.Children.Add(size);
        sizeRow.Children.Add(new TextBlock { Text = $"(the output's: {font.SessionFont}, {font.SessionFontSize:0.#} pt)", Opacity = 0.65, VerticalAlignment = VerticalAlignment.Center });

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var reset = new Button { Content = "Use Output Font", Command = font.UseOutputFontCommand };
        var cancel = new Button { Content = "Cancel", Command = font.CancelCommand, IsCancel = true };
        var save = new Button { Content = "Save", Command = font.SaveCommand, IsDefault = true };
        save.Classes.Add("accent");
        var bottom = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        bottom.Children.Add(reset);
        buttons.Children.Add(cancel);
        buttons.Children.Add(save);
        Grid.SetColumn(buttons, 2);
        bottom.Children.Add(buttons);

        var root = new DockPanel { Margin = new Thickness(16), LastChildFill = true };
        DockPanel.SetDock(filter, Avalonia.Controls.Dock.Top);
        DockPanel.SetDock(bottom, Avalonia.Controls.Dock.Bottom);
        DockPanel.SetDock(preview, Avalonia.Controls.Dock.Bottom);
        DockPanel.SetDock(sizeRow, Avalonia.Controls.Dock.Bottom);
        filter.Margin = new Thickness(0, 0, 0, 8);
        sizeRow.Margin = new Thickness(0, 10, 0, 10);
        bottom.Margin = new Thickness(0, 12, 0, 0);
        root.Children.Add(filter);
        root.Children.Add(bottom);
        root.Children.Add(preview);
        root.Children.Add(sizeRow);
        root.Children.Add(list);
        Content = root;
        Opened += (_, _) => { if (list.SelectedItem is { } item) list.ScrollIntoView(item); filter.Focus(); };
    }
}
