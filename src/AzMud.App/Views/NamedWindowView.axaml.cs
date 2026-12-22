using System.ComponentModel;
using AzMud.App.Controls;
using AzMud.App.ViewModels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace AzMud.App.Views;

/// <summary>A named window's output (a dock tool), in the window's own colours when it has them.</summary>
public partial class NamedWindowView : UserControl
{
    private NamedWindowViewModel? _subscribed;

    public NamedWindowView()
    {
        InitializeComponent();
        // The Vitals window: the strip, while it has gauges, instead of the window's text.
        VitalsBar.PropertyChanged += (_, e) =>
        {
            if (e.Property == IsVisibleProperty) OutputView.IsVisible = !VitalsBar.IsVisible;
        };
    }

    public MudOutputView Output => OutputView;

    /// <summary>The window's own command line (shown with Window Options › Show Command Line).</summary>
    public CommandTextBox CommandInput => CommandLine;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_subscribed is { } old) old.PropertyChanged -= OnViewModelPropertyChanged;
        _subscribed = DataContext as NamedWindowViewModel;
        if (_subscribed is { } vm) vm.PropertyChanged += OnViewModelPropertyChanged;
        ApplyColors();
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(NamedWindowViewModel.WindowForeground) or nameof(NamedWindowViewModel.WindowBackground)) ApplyColors();
    }

    private void ApplyColors()
    {
        var vm = _subscribed;
        foreach (var view in new[] { OutputView.Main, OutputView.Live }) Set(view, MudTextView.ForegroundProperty, vm?.WindowForeground);
        Set(OutputView.Main, MudTextView.BackgroundProperty, vm?.WindowBackground);
        Set(OutputView, BackgroundProperty, vm?.WindowBackground);
    }

    private static void Set(AvaloniaObject target, StyledProperty<IBrush?> property, IBrush? value)
    {
        if (value is null) target.ClearValue(property);
        else target.SetValue(property, value);
    }
}
