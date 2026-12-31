using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Input.TextInput;
using Avalonia.Layout;
using Avalonia.Media;
using AzMud.App.Services;
using AzMud.Core.Model;
using AzMud.ZScript.Runtime;
using Button = Avalonia.Controls.Button;

namespace AzMud.Mobile.Views;

/// <summary>
/// Fast Walk (More › Fast Walk…, Ctrl+S on a keyboard), the desktop's dialog for a finger: the session's own paths and the
/// shipped directions with a search over them; the one tapped shows its steps below, to change, turn round (Reverse) and
/// walk.
/// </summary>
internal sealed class FastWalkView : UserControl
{
    private readonly DirectionTable _table;
    private readonly List<WalkPath> _paths;
    private readonly Action<string> _go;
    private readonly TextBox _search, _directions;
    private readonly ListBox _list;
    private readonly TextBlock _start, _none;
    private readonly CheckBox _reverse;
    private readonly Button _walk, _done;
    private WalkPath? _picked;
    /// <summary>The directions before and after the last turn: turning them again gives exactly what was there.</summary>
    private string? _before, _after;

    /// <param name="go">Walks the directions (as they were typed or picked).</param>
    /// <param name="close">Done.</param>
    public FastWalkView(Profile profile, Action<string> go, Action close)
    {
        _go = go;
        _table = DirectionTable.For(profile);
        _paths = FastWalkDirections.Paths(profile);

        _search = Field("Search areas and paths");
        _search.TextChanged += (_, _) => Filter();
        _search.KeyDown += (_, e) =>
        {
            if (e.Key is not (Key.Enter or Key.Return)) return;
            e.Handled = true;
            if (_list!.ItemCount > 0) _list.SelectedIndex = 0;
            _list.Focus();
        };
        _list = new ListBox
        {
            Background = Brushes.Transparent, Margin = new Thickness(6, 0),
            ItemTemplate = new FuncDataTemplate<WalkPath>((path, _) => path is null ? new TextBlock() : Row(path)),
        };
        _list.SelectionChanged += (_, _) =>
        {
            if (_list.SelectedItem is WalkPath path) Pick(path);
        };
        _none = new TextBlock
        {
            Text = _paths.Count > 0 ? "Nothing matches." : "No saved paths yet. Type directions below, or make a path in the package editor.",
            Foreground = AppTheme.Muted, FontSize = 15, Margin = new Thickness(16, 20), TextWrapping = TextWrapping.Wrap, IsVisible = false,
        };

        _start = new TextBlock { FontSize = 13, Foreground = AppTheme.Muted, TextWrapping = TextWrapping.Wrap, IsVisible = false };
        _directions = Field("Directions: 3n2e, or n;n;open door;e");
        _directions.TextWrapping = TextWrapping.Wrap;
        _directions.MaxHeight = 92;
        _directions.TextChanged += (_, _) => ShowWalk();
        _directions.KeyDown += (_, e) =>
        {
            if (e.Key is not (Key.Enter or Key.Return)) return;
            e.Handled = true;
            Walk();
        };
        _reverse = new CheckBox { Content = "Reverse", FontSize = 16, MinHeight = 44, VerticalContentAlignment = VerticalAlignment.Center };
        _reverse.IsCheckedChanged += (_, _) =>
        {
            Turn();
            ShowStart();
        };
        _walk = new Button
        {
            Content = "Walk", Height = 48, MinWidth = 140, CornerRadius = new CornerRadius(12), FontSize = 16, FontWeight = FontWeight.Bold,
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
            Background = AppTheme.Accent, Foreground = AppTheme.OnAccent, BorderThickness = new Thickness(0), IsEnabled = false,
        };
        _walk.Click += (_, _) => Walk();

        var buttons = new DockPanel();
        DockPanel.SetDock(_walk, Avalonia.Controls.Dock.Right);
        buttons.Children.Add(_walk);
        buttons.Children.Add(_reverse);
        var bottom = new Border
        {
            Background = AppTheme.Bar, BorderBrush = AppTheme.Line, BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(12, 8),
            Child = new StackPanel { Spacing = 6, Children = { _start, _directions, buttons } },
        };
        _done = PhoneSettingsEditorView.TextButton("Done", close);
        var bar = PhoneSettingsEditorView.Bar(new Border { Width = 8 }, PhoneSettingsEditorView.Title("Fast Walk"), _done);
        _search.Margin = new Thickness(12, 4, 12, 8);

        var grid = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*,Auto") };
        var middle = new Panel { Children = { _list, _none } };
        Grid.SetRow(bar, 0);
        Grid.SetRow(_search, 1);
        Grid.SetRow(middle, 2);
        Grid.SetRow(bottom, 3);
        grid.Children.Add(bar);
        grid.Children.Add(_search);
        grid.Children.Add(middle);
        grid.Children.Add(bottom);
        Content = new Panel { Background = AppTheme.Background, Children = { grid } };
        Filter();
    }

    /// <summary>Done is hidden in a floating window (it has its own close button).</summary>
    public void SetDoneVisible(bool visible) => _done.IsVisible = visible;

    private void Filter()
    {
        var shown = FastWalkDirections.Search(_paths, _search.Text);
        _list.ItemsSource = shown;
        _none.IsVisible = shown.Count == 0;
        if (_picked is { } picked && shown.Contains(picked)) _list.SelectedItem = picked;
    }

    private void Pick(WalkPath path)
    {
        // The one picked already, listed again by the search: what was changed in its steps stays.
        if (ReferenceEquals(path, _picked)) return;
        _picked = path;
        _before = path.Directions;
        _after = _reverse.IsChecked == true ? _table.Reverse(path.Directions) : null;
        _directions.Text = _after ?? path.Directions;
        ShowStart();
    }

    private void Turn()
    {
        var now = _directions.Text ?? "";
        var turned = now == _after && _before is not null ? _before : _table.Reverse(now);
        (_before, _after) = (now, turned);
        _directions.Text = turned;
    }

    private void ShowStart()
    {
        _start.IsVisible = _picked?.From is not null;
        if (_picked is { From: { } from } picked) _start.Text = FastWalkDirections.StartText(picked, from, _reverse.IsChecked == true);
    }

    private void ShowWalk() => _walk.IsEnabled = !string.IsNullOrWhiteSpace(_directions.Text);

    private void Walk()
    {
        if (_directions.Text is { } directions && !string.IsNullOrWhiteSpace(directions)) _go(directions);
    }

    private static Control Row(WalkPath path) => new StackPanel
    {
        Spacing = 2, Margin = new Thickness(4, 6),
        Children =
        {
            new TextBlock { Text = path.Name, FontSize = 16, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis },
            new TextBlock
            {
                Text = path.From is { } from ? "from " + from : path.Directions, FontSize = 13, Opacity = 0.7,
                TextTrimming = TextTrimming.CharacterEllipsis,
            },
        },
    };

    private static TextBox Field(string placeholder)
    {
        var box = new TextBox
        {
            PlaceholderText = placeholder, MinHeight = 44, CornerRadius = new CornerRadius(10), Background = AppTheme.InputBackground,
            BorderBrush = AppTheme.Border, VerticalContentAlignment = VerticalAlignment.Center, FontSize = 15,
        };
        TextInputOptions.SetAutoCapitalization(box, false);
        TextInputOptions.SetShowSuggestions(box, false);
        TextInputOptions.SetReturnKeyType(box, TextInputReturnKeyType.Done);
        return box;
    }
}
