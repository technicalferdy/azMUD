using System.ComponentModel;
using AzMud.App.ViewModels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;

namespace AzMud.App.Views;

/// <summary>
/// The status window (#STWIN; a dock tool). Its colours are the theme's (the <c>statusWindow</c> style), unless the
/// session's <c>StatusColor</c>/<c>StatusBackColor</c> set them (cMUD's scheme's silver window, a scheme saved by the
/// user): only then are they set on the frame, so the azMUD Dark scheme follows the theme. The font (<c>StatusFontName</c>,
/// <c>StatusFontSize</c>) is set the same way.
/// </summary>
public partial class StatusWindowView : UserControl
{
    private StatusWindowViewModel? _subscribed;
    private AzMud.Mobile.Affects.AffectsTracker? _affectsFor;

    public StatusWindowView()
    {
        InitializeComponent();
    }

    /// <summary>The window's frame (tests, screenshots).</summary>
    public Border FrameBorder => Frame;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_subscribed is { } old) old.PropertyChanged -= OnViewModelPropertyChanged;
        _subscribed = DataContext as StatusWindowViewModel;
        if (_subscribed is { } vm) vm.PropertyChanged += OnViewModelPropertyChanged;
        // The Affects look around the lines (one view per window's tracker).
        if (_subscribed is { } affects && _affectsFor != affects.Affects)
        {
            _affectsFor = affects.Affects;
            Host.Content = null;
            Host.Content = new AzMud.Mobile.Affects.AffectsView(affects.Affects, LinesList);
        }
        ApplyColors();
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(StatusWindowViewModel.Foreground) or nameof(StatusWindowViewModel.Background)
            or nameof(StatusWindowViewModel.Font) or nameof(StatusWindowViewModel.FontSize)) ApplyColors();
    }

    private Style? _lineStyle;

    private void ApplyColors()
    {
        Set(Frame, Border.BackgroundProperty, _subscribed?.Background);
        // The lines' text colour and font: a style of the frame's own, closer than the theme's statusWindowLine style,
        // with only what the preferences set (unset values keep the theme's).
        if (_lineStyle is not null) Frame.Styles.Remove(_lineStyle);
        _lineStyle = null;
        var style = new Style(x => x.OfType<TextBlock>().Class("statusWindowLine")); // StyledTextBlock's style key is TextBlock
        if (_subscribed?.Foreground is { } fore) style.Setters.Add(new Setter(TextBlock.ForegroundProperty, fore));
        if (_subscribed?.Font is { } font) style.Setters.Add(new Setter(TextBlock.FontFamilyProperty, font));
        if (_subscribed?.FontSize is { } size and > 0) style.Setters.Add(new Setter(TextBlock.FontSizeProperty, size));
        if (style.Setters.Count == 0) return;
        _lineStyle = style;
        Frame.Styles.Add(style);
    }

    private static void Set(AvaloniaObject target, AvaloniaProperty<IBrush?> property, IBrush? value)
    {
        if (value is null) target.ClearValue(property);
        else target.SetValue(property, value);
    }
}
