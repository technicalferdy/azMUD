using AzMud.App.Services;
using AzMud.Core.Scripting;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace AzMud.App.Views;

/// <summary>
/// The dialogs scripts open (#PROMPT, #PICK, #YESNO), built in code. Each <c>Create…</c> method returns the window; its
/// <c>ShowDialog&lt;T&gt;</c> result is the answer (null = cancelled / Escape). Controls are named (<c>Input</c>,
/// <c>List</c>, <c>Ok</c>, <c>Cancel</c>, <c>Button0</c>...) for tests.
/// </summary>
public static class ScriptDialogs
{
    public static Window CreatePrompt(string caption, string? defaultValue, bool password)
    {
        var input = new TextBox { Name = "Input", Text = defaultValue ?? "", PasswordChar = password ? '•' : '\0', MinWidth = 320 };
        var window = Dialog("azMUD", out var ok, out var cancel);
        ok.Click += (_, _) => window.Close(input.Text ?? "");
        cancel.Click += (_, _) => window.Close(null);
        window.Content = Layout(new TextBlock { Text = caption, TextWrapping = TextWrapping.Wrap }, input, Buttons(ok, cancel));
        window.Opened += (_, _) =>
        {
            input.Focus();
            input.SelectAll();
        };
        return window;
    }

    public static Window CreatePick(string? caption, IReadOnlyList<PickItem> items, bool multiple)
    {
        var list = new ListBox
        {
            Name = "List",
            ItemsSource = items.Select(i => i.Caption).ToList(),
            SelectionMode = multiple ? SelectionMode.Multiple | SelectionMode.Toggle : SelectionMode.Single,
            MaxHeight = 360,
            MinWidth = 320,
        };
        for (var i = 0; i < items.Count; i++)
            if (items[i].Selected) list.Selection.Select(i);
        var window = Dialog(caption is { Length: > 0 } ? caption : "Pick", out var ok, out var cancel);
        ok.Click += (_, _) => window.Close((IReadOnlyList<int>)list.Selection.SelectedIndexes.OrderBy(i => i).ToList());
        cancel.Click += (_, _) => window.Close(null);
        list.DoubleTapped += (_, _) =>
        {
            if (!multiple && list.SelectedIndex >= 0) window.Close((IReadOnlyList<int>)[list.SelectedIndex]);
        };
        // Enter accepts, as the OK button (the default button) does; the list would take the key for itself otherwise.
        // A single pick takes the highlighted item; a multiple pick what is ticked. Esc still cancels.
        list.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (e.Key is not (Key.Enter or Key.Return) || e.KeyModifiers != KeyModifiers.None) return;
            e.Handled = true;
            if (multiple) window.Close((IReadOnlyList<int>)list.Selection.SelectedIndexes.OrderBy(i => i).ToList());
            else if (list.SelectedIndex >= 0) window.Close((IReadOnlyList<int>)[list.SelectedIndex]);
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        // The list has the keyboard from the start (arrows choose, Enter accepts), on the preselected item or the first.
        window.Opened += (_, _) =>
        {
            if (!multiple && list.SelectedIndex < 0 && items.Count > 0) list.SelectedIndex = 0;
            list.Focus();
            if (list.ContainerFromIndex(Math.Max(0, list.SelectedIndex)) is { } item) item.Focus();
        };
        window.Content = Layout(caption is { Length: > 0 } ? new TextBlock { Text = caption, TextWrapping = TextWrapping.Wrap } : null, list, Buttons(ok, cancel));
        return window;
    }

    /// <summary>
    /// The fast walk window (Actions › Speedwalk to Path, Ctrl+S): the saved paths and the shipped directions with a search
    /// box over them (the keyboard starts there: ↑ and ↓ go through the list), the directions to walk (the picked path's, or
    /// typed), and Reverse, which turns them into the way back (Ctrl+R or ⌘R too). Enter walks and the window stays; Escape closes it.
    /// </summary>
    /// <param name="load">The paths to offer, asked for again when the window is come back to.</param>
    /// <param name="go">Walks the directions.</param>
    public static Window CreateWalk(Func<IReadOnlyList<WalkPath>> load, Func<string, string> reverse, Action<string> go)
    {
        var paths = load();
        var window = Dialog("Fast Walk", out var walk, out var cancel);
        cancel.Content = "Close";
        window.Width = 520;
        walk.Content = "Walk";
        walk.IsEnabled = false;
        var list = new ListBox
        {
            Name = "List",
            SelectionMode = SelectionMode.Single,
            Height = 260,
            IsVisible = paths.Count > 0,
        };
        var search = new TextBox { Name = "Search", PlaceholderText = "Search", IsVisible = paths.Count > 0 };
        var start = new TextBlock { Name = "Start", TextWrapping = TextWrapping.Wrap, IsVisible = false };
        IReadOnlyList<WalkPath> shown = [];
        WalkPath? picked = null;
        var directions = new TextBox { Name = "Directions", TextWrapping = TextWrapping.Wrap, MaxHeight = 140 };
        var back = new CheckBox { Name = "Reverse", Content = "Reverse: walk it back the other way" };

        // The directions before and after the last turn: turning them again gives exactly what was there.
        string? before = null, after = null;
        void Show(string path)
        {
            before = path;
            after = back.IsChecked == true ? reverse(path) : null;
            directions.Text = after ?? path;
        }
        void Turn()
        {
            var now = directions.Text ?? "";
            var turned = now == after && before is not null ? before : reverse(now);
            (before, after) = (now, turned);
            directions.Text = turned;
        }

        directions.TextChanged += (_, _) => walk.IsEnabled = !string.IsNullOrWhiteSpace(directions.Text);
        back.IsCheckedChanged += (_, _) =>
        {
            Turn();
            ShowStart();
        };
        list.SelectionChanged += (_, _) =>
        {
            if (list.SelectedIndex < 0 || list.SelectedIndex >= shown.Count) return;
            var path = shown[list.SelectedIndex];
            Show(path.Directions);
            picked = path;
            ShowStart();
        };
        void ShowStart()
        {
            start.IsVisible = picked?.From is not null;
            if (picked is { From: { } from }) start.Text = FastWalkDirections.StartText(picked, from, back.IsChecked == true);
        }
        void Filter()
        {
            shown = FastWalkDirections.Search(paths, search.Text);
            list.ItemsSource = shown.Select(p => p.From is null ? p.Name : $"{p.Name}   (from {p.From})").ToList();
            list.SelectedIndex = shown.Count > 0 ? 0 : -1;
            if (shown.Count > 0) return;
            directions.Text = ""; // nothing found: Enter must not walk the path picked before
            picked = null;
            ShowStart();
        }
        search.TextChanged += (_, _) => Filter();

        void Accept()
        {
            if (!string.IsNullOrWhiteSpace(directions.Text)) go(directions.Text);
        }
        walk.Click += (_, _) => Accept();
        cancel.Click += (_, _) => window.Close();
        list.DoubleTapped += (_, _) => Accept();
        window.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.R && e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta)
            {
                back.IsChecked = back.IsChecked != true;
                e.Handled = true;
            }
            else if (e.Key == Key.S && e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta)
            {
                e.Handled = true;
                window.Close(); // the key that opened it
            }
            else if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None)
            {
                e.Handled = true; // not the game's Escape, which stops its scripts
                window.Close();
            }
            else if (e.Key is Key.Enter or Key.Return && e.KeyModifiers == KeyModifiers.None && !cancel.IsFocused)
            {
                Accept();
                e.Handled = true;
            }
            else if (e.Key is Key.Up or Key.Down && search.IsFocused && shown.Count > 0)
            {
                list.SelectedIndex = Math.Clamp(list.SelectedIndex + (e.Key == Key.Down ? 1 : -1), 0, shown.Count - 1);
                list.ScrollIntoView(list.SelectedIndex);
                e.Handled = true;
            }
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);

        window.Opened += (_, _) =>
        {
            if (paths.Count == 0)
            {
                directions.Focus();
                return;
            }
            Filter();
            search.Focus();
        };
        // A path recorded or changed while the window was open.
        window.Activated += (_, _) =>
        {
            var now = load();
            if (now.SequenceEqual(paths)) return;
            paths = now;
            list.IsVisible = search.IsVisible = paths.Count > 0;
            Filter();
        };

        var body = new StackPanel { Spacing = 8 };
        body.Children.Add(search);
        body.Children.Add(list);
        body.Children.Add(start);
        body.Children.Add(new TextBlock { Text = "Directions (3n2e, or n;n;open door;e):" });
        body.Children.Add(directions);
        body.Children.Add(back);
        window.Content = Layout(new TextBlock
        {
            Text = paths.Count > 0 ? "Pick a path, or type directions." : "No saved paths yet. Type directions, or save a path with Actions › Record Path.",
            TextWrapping = TextWrapping.Wrap,
        }, body, Buttons(walk, cancel));
        return window;
    }

    public static Window CreateYesNo(string question, IReadOnlyList<DialogButton> buttons)
    {
        if (buttons.Count == 0) buttons = [new DialogButton("Yes", true), new DialogButton("No")];
        var window = new Window { Title = "azMUD" };
        Configure(window);
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        var anyDefault = buttons.Any(b => b.IsDefault);
        for (var i = 0; i < buttons.Count; i++)
        {
            var index = i;
            var b = new Button
            {
                Name = "Button" + i,
                Content = buttons[i].Caption,
                IsDefault = buttons[i].IsDefault || (!anyDefault && i == 0),
                MinWidth = 72,
                HorizontalContentAlignment = HorizontalAlignment.Center,
            };
            b.Click += (_, _) => window.Close((int?)index);
            row.Children.Add(b);
        }
        window.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) window.Close(null);
        };
        window.Content = Layout(new TextBlock { Text = question, TextWrapping = TextWrapping.Wrap }, null, row);
        return window;
    }

    private static Window Dialog(string title, out Button ok, out Button cancel)
    {
        var window = new Window { Title = title };
        Configure(window);
        ok = new Button { Name = "Ok", Content = "OK", IsDefault = true, MinWidth = 72, HorizontalContentAlignment = HorizontalAlignment.Center };
        cancel = new Button { Name = "Cancel", Content = "Cancel", IsCancel = true, MinWidth = 72, HorizontalContentAlignment = HorizontalAlignment.Center };
        return window;
    }

    private static void Configure(Window window)
    {
        window.Width = 440;
        window.SizeToContent = SizeToContent.Height;
        window.CanResize = false;
        window.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        window.ShowInTaskbar = false;
    }

    private static StackPanel Buttons(Button ok, Button cancel) =>
        new() { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { ok, cancel } };

    private static StackPanel Layout(Control? header, Control? body, Control buttons)
    {
        var panel = new StackPanel { Margin = new Thickness(20), Spacing = 14 };
        if (header is not null) panel.Children.Add(header);
        if (body is not null) panel.Children.Add(body);
        panel.Children.Add(buttons);
        return panel;
    }
}
