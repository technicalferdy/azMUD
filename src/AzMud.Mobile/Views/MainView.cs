using Avalonia.Controls;
using AzMud.App.Session;
using AzMud.Core.Model;

namespace AzMud.Mobile.Views;

/// <summary>
/// The app's one screen: the session list, or one open session. Sessions stay open (and connected) while the list is
/// shown, so going back to the list and tapping the session again returns to it.
/// </summary>
public sealed class MainView : UserControl
{
    private readonly ISessionFactory _factory;
    private readonly SessionListView _list;
    private readonly List<SessionView> _open = [];

    public MainView(ISessionFactory factory)
    {
        _factory = factory;
        _list = new SessionListView(this);
        Content = _list;
    }

    internal IReadOnlyList<SessionView> OpenSessions => _open;

    /// <summary>Shows the session for <paramref name="profile"/>, opening and connecting it if it is not open yet.</summary>
    internal void Open(Profile profile)
    {
        var view = _open.FirstOrDefault(v => ReferenceEquals(v.Session.Profile, profile));
        if (view is null)
        {
            view = new SessionView(this, _factory.Create(profile));
            _open.Add(view);
            view.Connect();
        }
        Content = view;
    }

    internal void Show(SessionView view) => Content = view;

    internal void ShowList()
    {
        _list.Refresh();
        Content = _list;
    }

    /// <summary>Disconnects and closes a session.</summary>
    internal void Close(SessionView view)
    {
        _open.Remove(view);
        view.Session.Dispose();
        ShowList();
    }
}
