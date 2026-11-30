using AudioToolbox;
using AzMud.Mobile;
using UIKit;
using UserNotifications;

namespace AzMud.iOS;

/// <summary>
/// Tells and other matching lines as iOS notifications, with the system's chime, while azMUD is in the background. They
/// are local notifications posted by the app itself (no server), so they need the app to keep running in the background:
/// Keep Connection Alive.
/// </summary>
public sealed class LocalNotifier : INotifier
{
    private bool _asked;

    public bool IsInBackground => UIApplication.SharedApplication.ApplicationState != UIApplicationState.Active;

    public void RequestPermission()
    {
        if (_asked) return;
        _asked = true;
        UNUserNotificationCenter.Current.RequestAuthorization(
            UNAuthorizationOptions.Alert | UNAuthorizationOptions.Sound | UNAuthorizationOptions.Badge, (_, _) => { });
    }

    // The tri-tone alert (system sound 1007), as Messages plays it; it follows the ring/silent switch.
    private static readonly SystemSound Alert = new(1007);

    public void Chime() => Alert.PlayAlertSound();

    public void Notify(string title, string body, string thread)
    {
        var content = new UNMutableNotificationContent
        {
            Title = title,
            Body = body,
            Sound = UNNotificationSound.Default,
            ThreadIdentifier = thread,
        };
        var request = UNNotificationRequest.FromIdentifier(Guid.NewGuid().ToString("N"), content, null);
        UNUserNotificationCenter.Current.AddNotificationRequest(request, _ => { });
    }
}
