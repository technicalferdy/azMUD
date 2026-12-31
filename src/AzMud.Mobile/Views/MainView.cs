using Avalonia.Controls;
using AzMud.Core.Model;
using AzMud.Mobile.Sessions;

namespace AzMud.Mobile.Views;

/// <summary>
/// The app's one screen: the session list, or one open session. Sessions stay open (and connected) while the list is
/// shown, so going back to the list and tapping the session again returns to it.
/// </summary>
public sealed class MainView : UserControl
{
    private readonly MobileSessionFactory _factory;
    private readonly SessionListView _list;
    private readonly List<SessionView> _open = [];

    public MainView(MobileSessionFactory factory)
    {
        _factory = factory;
        // The theme the app was left in, before anything is drawn.
        AppTheme.Load(Store.ThemeFile);
        Profiles = Store.LoadAll();
        // The two test worlds are always there; their saved copies (with any settings added to them) when they have one.
        Demo = TakeSaved(MobileSessionFactory.IsDemo) ?? MobileSessionFactory.CreateDemoProfile();
        Loopback = TakeSaved(MobileSessionFactory.IsLoopback) ?? MobileSessionFactory.CreateLoopbackProfile();
        // The session this build ships with: its saved copy, or made from the bundled settings and layout on first run.
        Preset = TakeSaved(PresetSession.Is) ?? PresetSession.Create(Store);
        if (PresetSession.Update(Preset)) Store.Save(Preset);
        _list = new SessionListView(this);
        // The screen shown (the session list or a session), with a layer over it for the update card.
        _screen.Child = _list;
        base.Content = new Panel { Children = { _screen, _pnpLayer, _updateLayer } };
        Updates = new UpdatePrompt(_updateLayer);
        PnpUpdates = new PnpUpdateFlow(new PnpUpdateHost
        {
            Session = () => Preset,
            Folder = Store.FolderOf,
            Save = profile => Store.Save(profile),
            SettingsChanged = profile => _open.FirstOrDefault(v => ReferenceEquals(v.Session.Profile, profile))?.Session.NotifySettingsChanged(),
            Show = view =>
            {
                _pnpLayer.Children.Clear();
                _pnpLayer.Children.Add(view);
                _pnpLayer.IsVisible = true;
            },
            Close = () =>
            {
                _pnpLayer.IsVisible = false;
                _pnpLayer.Children.Clear();
            },
        });
        AppLifecycle.Leaving += SaveOpenSessions;
        // A newer release (Android): offered once the app is up.
        Avalonia.Threading.Dispatcher.UIThread.Post(() => Updates.Check(asked: false), Avalonia.Threading.DispatcherPriority.Background);
        // A newer PNP (every platform): offered on its own screen, under the app's update card if both are due.
        Avalonia.Threading.Dispatcher.UIThread.Post(() => PnpUpdates.Check(asked: false), Avalonia.Threading.DispatcherPriority.Background);
    }

    private readonly Decorator _screen = new();
    private readonly Panel _updateLayer = new() { IsVisible = false, ZIndex = 100 };

    /// <summary>The update card (Android: More › Check for Updates; also checked at start).</summary>
    internal UpdatePrompt Updates { get; }

    private readonly Panel _pnpLayer = new() { IsVisible = false, ZIndex = 90 };

    /// <summary>The PNP update screen (More › Check for PNP Updates; also checked at start and when DSLMUD is opened hours later).</summary>
    internal PnpUpdateFlow PnpUpdates { get; }

    /// <summary>The screen shown: the session list or a session.</summary>
    private new Control? Content
    {
        get => _screen.Child;
        set => _screen.Child = value;
    }

    internal MobileProfileStore Store => _factory.Store;

    /// <summary>Saved sessions other than the two test worlds.</summary>
    internal List<Profile> Profiles { get; }

    internal Profile Demo { get; }

    internal Profile Loopback { get; }

    /// <summary>The DSLMUD session the app ships with (see <see cref="PresetSession"/>).</summary>
    internal Profile Preset { get; private set; }

    internal IReadOnlyList<SessionView> OpenSessions => _open;

    private Profile? TakeSaved(Func<Profile, bool> match)
    {
        var profile = Profiles.FirstOrDefault(match);
        if (profile is not null) Profiles.Remove(profile);
        return profile;
    }

    /// <summary>Shows the session for <paramref name="profile"/>, opening and connecting it if it is not open yet.</summary>
    internal void Open(Profile profile)
    {
        var view = _open.FirstOrDefault(v => ReferenceEquals(v.Session.Profile, profile));
        if (view is null)
        {
            view = new SessionView(this, _factory.Create(profile), IsPhone);
            _open.Add(view);
            view.Connect();
            // The app can stay in memory for days: opening DSLMUD looks again.
            if (PresetSession.Is(profile) && DateTime.UtcNow - PnpUpdates.LastCheck > TimeSpan.FromHours(6)) PnpUpdates.Check(asked: false);
        }
        Content = view;
    }

    /// <summary>A new session from the Connect form: saved at once, so it is in the list next time.</summary>
    internal void OpenNew(Profile profile)
    {
        profile.Name = Store.UniqueName(profile.Name);
        Save(profile);
        Profiles.Add(profile);
        Open(profile);
    }

    internal void Show(SessionView view) => Content = view;

    /// <summary>
    /// Whether to lay a session out for a phone (swipe pages) rather than a tablet (docked panes): a screen whose shorter
    /// side is under 600 points, so turning the phone sideways keeps the same layout. AZMUD_PHONE=1 or 0 forces it (the
    /// Mac preview).
    /// </summary>
    internal bool IsPhone
    {
        get
        {
            switch (Environment.GetEnvironmentVariable("AZMUD_PHONE"))
            {
                case "1": return true;
                case "0": return false;
            }
            var size = TopLevel.GetTopLevel(this)?.ClientSize ?? Bounds.Size;
            var shorter = Math.Min(size.Width, size.Height);
            return shorter is > 0 and < 600;
        }
    }

    internal void ShowList()
    {
        if (Content is SessionView current) current.SaveLayout();
        _list.Refresh();
        Content = _list;
    }

    /// <summary>Saves the session's profile and settings; a failure is shown in the session rather than thrown.</summary>
    internal bool Save(Profile profile)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                Store.Save(profile);
                return true;
            }
            // A script (or the screen) changed the settings while they were being written: once more.
            catch (Exception ex) when (attempt < 5 && ex is InvalidOperationException or ArgumentException or NullReferenceException)
            {
                System.Threading.Thread.Sleep(20);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                System.Diagnostics.Trace.WriteLine($"azMUD: could not save {profile.Name}: {ex.Message}");
                return false;
            }
        }
    }

    /// <summary>
    /// The app is leaving the screen: every open session's settings and window layout are saved, so an update (or the
    /// system ending the app) never brings an older layout back.
    /// </summary>
    private void SaveOpenSessions()
    {
        foreach (var view in _open)
        {
            // Apart: a layout that can't be saved does not keep the settings from being saved.
            foreach (var save in new Action[] { () => Save(view.Session.Profile), () => view.SaveLayout() })
                try
                {
                    save();
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    System.Diagnostics.Trace.WriteLine($"azMUD: could not save {view.Session.Profile.Name} on leaving: {ex.Message}");
                }
        }
    }

    /// <summary>Saves, disconnects and closes a session.</summary>
    internal void Close(SessionView view)
    {
        Save(view.Session.Profile);
        view.SaveLayout();
        _open.Remove(view);
        KeepAlive.SetConnected(view.Session, false);
        view.Session.Dispose();
        ShowList();
    }

    /// <summary>Closes a session and removes it from the list (its folder's scripts, data and logs stay).</summary>
    internal void Delete(SessionView view) => DeleteProfile(view.Session.Profile);

    /// <summary>
    /// Deletes a saved session (press and hold in the list): closed first if it is open, then its saved profile goes; its
    /// folder's logs, scripts and data stay.
    /// </summary>
    internal void DeleteProfile(Profile profile)
    {
        if (ReferenceEquals(profile, Preset))
        {
            ResetPreset();
            return;
        }
        if (_open.FirstOrDefault(v => ReferenceEquals(v.Session.Profile, profile)) is { } view)
        {
            _open.Remove(view);
            KeepAlive.SetConnected(view.Session, false);
            view.Session.Dispose();
        }
        try
        {
            Store.Delete(profile);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.WriteLine($"azMUD: could not delete {profile.Name}: {ex.Message}");
        }
        Profiles.Remove(profile);
        ShowList();
    }

    /// <summary>
    /// Press and hold DSLMUD › Reset: closes it, drops its saved settings and layout, and makes it again from the bundled
    /// files. Its logs and Lua scripts stay.
    /// </summary>
    internal void ResetPreset()
    {
        if (_open.FirstOrDefault(v => ReferenceEquals(v.Session.Profile, Preset)) is { } view)
        {
            _open.Remove(view);
            KeepAlive.SetConnected(view.Session, false);
            view.Session.Dispose();
        }
        PresetSession.Remove(Store, Preset);
        Preset = PresetSession.Create(Store);
        ShowList();
    }
}
