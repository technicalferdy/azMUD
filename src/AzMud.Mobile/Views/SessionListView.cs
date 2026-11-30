using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using AzMud.Core.Model;
using Button = Avalonia.Controls.Button;

namespace AzMud.Mobile.Views;

/// <summary>
/// The start screen: open sessions, saved sessions (the two test worlds first), and a form for a new session.
/// </summary>
internal sealed class SessionListView : UserControl
{
    private readonly MainView _main;
    private readonly StackPanel _openList = new() { Spacing = 6 };
    private readonly StackPanel _savedList = new() { Spacing = 6 };
    private readonly TextBlock _openHeader = Header("Open sessions");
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

        Content = new ScrollViewer
        {
            Content = new StackPanel
            {
                Margin = new Thickness(20),
                Spacing = 10,
                MaxWidth = 640,
                Children =
                {
                    new TextBlock { Text = "azMUD", FontSize = 32, FontWeight = FontWeight.Bold },
                    _openHeader,
                    _openList,
                    Header("Sessions"),
                    _savedList,
                    Header("New session"),
                    _name,
                    _host,
                    portRow,
                    connect,
                },
            },
        };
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
        _savedList.Children.Add(button);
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
