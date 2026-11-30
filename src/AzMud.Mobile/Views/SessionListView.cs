using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using AzMud.Core.Model;
using Button = Avalonia.Controls.Button;
using AzMud.Mobile.Sessions;

namespace AzMud.Mobile.Views;

/// <summary>
/// The start screen: open sessions, the two built-in test worlds, and a form to connect to any MUD. Saved sessions and
/// cMUD import come later.
/// </summary>
internal sealed class SessionListView : UserControl
{
    private readonly MainView _main;
    private readonly StackPanel _openList = new() { Spacing = 6 };
    private readonly TextBlock _openHeader = Header("Open sessions");
    private readonly TextBox _host = new() { PlaceholderText = "Host, e.g. aardmud.org" };
    private readonly TextBox _port = new() { PlaceholderText = "Port", Text = "23", Width = 100 };
    private readonly CheckBox _tls = new() { Content = "TLS", VerticalAlignment = VerticalAlignment.Center };
    private readonly Profile _demo = MobileSessionFactory.CreateDemoProfile();
    private readonly Profile _loopback = MobileSessionFactory.CreateLoopbackProfile();

    public SessionListView(MainView main)
    {
        _main = main;

        var demo = Wide("Demo World", "A fake MUD built into the app: no network, no scripts.");
        demo.Click += (_, _) => _main.Open(_demo);
        var loopback = Wide("Loopback MUD", "An in-process MUD with GMCP, run by the real engine with zScript and Lua.");
        loopback.Click += (_, _) => _main.Open(_loopback);

        var connect = new Button { Content = "Connect", HorizontalAlignment = HorizontalAlignment.Left };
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
                    Header("Try it"),
                    demo,
                    loopback,
                    Header("Connect to a MUD"),
                    _host,
                    portRow,
                    connect,
                },
            },
        };
        Refresh();
    }

    /// <summary>Lists the open sessions again (called whenever the list is shown).</summary>
    public void Refresh()
    {
        _openList.Children.Clear();
        foreach (var view in _main.OpenSessions)
        {
            var state = view.Session.IsConnected ? "connected" : "not connected";
            var button = Wide(view.Session.Profile.Name, $"{view.Session.Profile.Host}:{view.Session.Profile.Port} · {state}");
            button.Click += (_, _) => _main.Show(view);
            _openList.Children.Add(button);
        }
        _openHeader.IsVisible = _openList.IsVisible = _main.OpenSessions.Count > 0;
    }

    private void ConnectToHost()
    {
        var host = _host.Text?.Trim() ?? "";
        if (host.Length == 0) return;
        if (!int.TryParse(_port.Text, out var port) || port is < 1 or > 65535) port = 23;
        var profile = new Profile { Name = $"{host}:{port}", Host = host, Port = port, UseTls = _tls.IsChecked == true };
        _main.Open(profile);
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
