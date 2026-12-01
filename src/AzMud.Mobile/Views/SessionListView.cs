using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using AzMud.Core.Model;
using AzMud.Mobile.Sessions;
using Button = Avalonia.Controls.Button;
using MenuItem = Avalonia.Controls.MenuItem;

namespace AzMud.Mobile.Views;

/// <summary>
/// The start screen: open sessions, then saved sessions. Normally the DSLMUD preset alone (<see cref="PresetSession.Only"/>);
/// otherwise the preset, the two test worlds and the other saved sessions, and a form for a new session.
/// </summary>
internal sealed class SessionListView : UserControl
{
    private readonly MainView _main;
    private readonly StackPanel _openList = new() { Spacing = 6 };
    private readonly StackPanel _savedList = new() { Spacing = 6 };
    private readonly TextBlock _openHeader = Header("Open sessions");
    private readonly Panel _overlay = new();
    private readonly TextBox _name = new() { PlaceholderText = "Name (optional)" };
    private readonly TextBox _host = new() { PlaceholderText = "Host, e.g. aardmud.org" };
    private readonly TextBox _port = new() { PlaceholderText = "Port", Text = "23", Width = 100 };
    private readonly CheckBox _tls = new() { Content = "TLS", VerticalAlignment = VerticalAlignment.Center };

    public SessionListView(MainView main)
    {
        _main = main;
        var connect = new Button { Content = "Save and Connect", HorizontalAlignment = HorizontalAlignment.Left };
        connect.Click += (_, _) => ConnectToHost();
        var portRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = { _port, _tls } };

        var column = new StackPanel
        {
            Margin = new Thickness(20),
            Spacing = 10,
            MaxWidth = 640,
            Children = { new TextBlock { Text = "azMUD", FontSize = 32, FontWeight = FontWeight.Bold }, _openHeader, _openList, Header("Sessions"), _savedList },
        };
        // With the preset as the only session there is nothing to add, so no New Session form.
        if (!PresetSession.Only)
        {
            column.Children.Add(Header("New session"));
            column.Children.Add(_name);
            column.Children.Add(_host);
            column.Children.Add(portRow);
            column.Children.Add(connect);
        }
        column.Children.Add(new TextBlock
        {
            Text = PresetSession.Only
                ? $"Press and hold {PresetSession.Name} to reset it to its original settings and layout."
                : "Press and hold a session to delete it.",
            FontSize = 12, Opacity = 0.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 16, 0, 0),
        });
        var list = new ScrollViewer { Content = column };
        Content = new Panel { Children = { list, _overlay } };
        Refresh();
    }

    /// <summary>Lists the sessions again (called whenever the list is shown).</summary>
    public void Refresh()
    {
        _openList.Children.Clear();
        foreach (var view in _main.OpenSessions)
        {
            var state = view.Session.IsConnected ? "connected" : "not connected";
            var button = Wide(view.Session.Profile.Name, $"{Address(view.Session.Profile)} · {state}");
            button.Click += (_, _) => _main.Show(view);
            _openList.Children.Add(button);
        }
        _openHeader.IsVisible = _openList.IsVisible = _main.OpenSessions.Count > 0;

        _savedList.Children.Clear();
        AddSaved(_main.Preset, Address(_main.Preset));
        if (PresetSession.Only) return;
        AddSaved(_main.Demo, "A fake MUD built into the app: no network, no scripts.");
        AddSaved(_main.Loopback, "An in-process MUD with GMCP, run by the real engine with zScript and Lua.");
        foreach (var profile in _main.Profiles.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase))
            AddSaved(profile, Address(profile) + (profile.UseTls ? " · TLS" : ""));
    }

    private void AddSaved(Profile profile, string detail)
    {
        var settings = profile.Root.Descendants().Count(s => s is not ClassFolder);
        if (settings > 0) detail += $" · {settings} setting{(settings == 1 ? "" : "s")}";
        var button = Wide(profile.Name, detail);
        button.Click += (_, _) => _main.Open(profile);
        // Press and hold (or right-click): delete. The two test worlds are always there, so they are not offered.
        if (!ReferenceEquals(profile, _main.Demo) && !ReferenceEquals(profile, _main.Loopback))
        {
            var delete = new MenuItem { Header = ReferenceEquals(profile, _main.Preset) ? "Reset Session…" : "Delete Session…" };
            delete.Click += (_, _) => ConfirmDelete(profile);
            button.ContextFlyout = new MenuFlyout { Items = { delete } };
        }
        _savedList.Children.Add(button);
    }

    /// <summary>Asks, then deletes the session (closing it first if it is open).</summary>
    private void ConfirmDelete(Profile profile)
    {
        var preset = ReferenceEquals(profile, _main.Preset);
        var remove = new Button { Content = preset ? "Reset" : "Delete", Margin = new Thickness(0, 0, 8, 0), Background = new SolidColorBrush(Color.FromRgb(0xB3, 0x26, 0x1E)) };
        var cancel = new Button { Content = "Cancel", IsCancel = true, IsDefault = true };
        var panel = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(0x2E, 0x2E, 0x32)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(16),
            Margin = new Thickness(0, 60, 0, 0),
            MaxWidth = 460,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            BoxShadow = BoxShadows.Parse("0 8 24 0 #80000000"),
            Child = new StackPanel
            {
                Spacing = 10,
                Children =
                {
                    new TextBlock { Text = $"{(preset ? "Reset" : "Delete")} {profile.Name}?", FontSize = 16, FontWeight = FontWeight.SemiBold },
                    new TextBlock
                    {
                        Text = preset
                            ? "Its settings and window layout go back to the ones the app came with, and any changes made since are lost " +
                              "(it is closed first if it is open). Its logs and Lua scripts stay. This cannot be undone: export its " +
                              "settings first to keep them."
                            : "The session and its settings are removed from the list (it is closed first if it is open). " +
                              "Its logs and Lua scripts stay in its folder. This cannot be undone: export its settings first to keep them.",
                        TextWrapping = TextWrapping.Wrap, Opacity = 0.85,
                    },
                    new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Children = { remove, cancel } },
                },
            },
        };
        remove.Click += (_, _) =>
        {
            _overlay.Children.Remove(panel);
            _main.DeleteProfile(profile);
        };
        cancel.Click += (_, _) => _overlay.Children.Remove(panel);
        _overlay.Children.Add(panel);
    }

    private static string Address(Profile profile) => $"{profile.Host}:{profile.Port}";

    private void ConnectToHost()
    {
        var host = _host.Text?.Trim() ?? "";
        if (host.Length == 0) return;
        if (!int.TryParse(_port.Text, out var port) || port is < 1 or > 65535) port = 23;
        var name = _name.Text?.Trim() is { Length: > 0 } given ? given : host;
        _main.OpenNew(new Profile { Name = name, Host = host, Port = port, UseTls = _tls.IsChecked == true });
        _name.Text = _host.Text = "";
    }

    private static TextBlock Header(string text) =>
        new() { Text = text, FontSize = 13, Opacity = 0.6, Margin = new Thickness(0, 12, 0, 0) };

    private static Button Wide(string title, string detail) => new()
    {
        HorizontalAlignment = HorizontalAlignment.Stretch,
        HorizontalContentAlignment = HorizontalAlignment.Left,
        Padding = new Thickness(14, 10),
        Content = new StackPanel
        {
            Children =
            {
                new TextBlock { Text = title, FontSize = 17, FontWeight = FontWeight.SemiBold },
                new TextBlock { Text = detail, FontSize = 13, Opacity = 0.7, TextWrapping = TextWrapping.Wrap },
            },
        },
    };
}
