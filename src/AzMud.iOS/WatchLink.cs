using AzMud.Mobile;
using Foundation;
using WatchConnectivity;

namespace AzMud.iOS;

/// <summary>
/// The link to the Apple Watch app (watch/AzmudWatch): WatchConnectivity. The iPhone holds the MUD connection; the watch
/// gets the state as JSON (one string under "json") and sends commands and replies back the same way.
/// <para>The state goes as the application context (the watch gets the newest one even if it was not running) and, while
/// the watch app is open, as a message too, which arrives at once.</para>
/// </summary>
public sealed class WatchLink : WCSessionDelegate, IWatchLink
{
    private static readonly NSString JsonKey = new("json");

    private readonly WCSession _session;
    private readonly object _gate = new();
    private bool _active;
    private string? _pending;

    private WatchLink(WCSession session) => _session = session;

    /// <summary>The link, or null on an iPad or a phone that cannot pair a watch.</summary>
    public static WatchLink? Start()
    {
        if (!WCSession.IsSupported) return null;
        var link = new WatchLink(WCSession.DefaultSession);
        link._session.Delegate = link;
        link._session.ActivateSession();
        return link;
    }

    public Action<string>? Received { get; set; }

    public void Publish(string json)
    {
        lock (_gate)
        {
            if (!_active)
            {
                _pending = json;
                return;
            }
        }
        Send(json);
    }

    private void Send(string json)
    {
        if (!_session.Paired || !_session.WatchAppInstalled) return;
        var message = new NSDictionary<NSString, NSObject>(JsonKey, new NSString(json));
        _session.UpdateApplicationContext(message, out _);
        if (_session.Reachable) _session.SendMessage(message, null, _ => { });
    }

    public override void ActivationDidComplete(WCSession session, WCSessionActivationState activationState, NSError? error)
    {
        string? pending;
        lock (_gate)
        {
            _active = activationState == WCSessionActivationState.Activated;
            pending = _active ? _pending : null;
            _pending = null;
        }
        if (pending is not null) Send(pending);
    }

    // Switching to another watch: the session goes inactive, then is deactivated and must be activated again.
    public override void DidBecomeInactive(WCSession session)
    {
        lock (_gate) _active = false;
    }

    public override void DidDeactivate(WCSession session) => _session.ActivateSession();

    // The watch sends without asking for an answer, so only this one of the two is called.
    public override void DidReceiveMessage(WCSession session, NSDictionary<NSString, NSObject> message) => Receive(message);

    private void Receive(NSDictionary<NSString, NSObject> message)
    {
        if (message.ObjectForKey(JsonKey) is NSString json) Received?.Invoke(json.ToString());
    }
}
