using AudioToolbox;
using AzMud.Mobile;
using Foundation;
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

    private const string TellCategory = "tell";
    private const string ReplyAction = "reply";

    public LocalNotifier()
    {
        // A tell's Reply: typed on the phone, or dictated or scribbled on the Apple Watch showing the notification.
        var reply = UNTextInputNotificationAction.FromIdentifier(ReplyAction, "Reply", UNNotificationActionOptions.None, "Send", "Tell back…");
        var category = UNNotificationCategory.FromIdentifier(TellCategory, [reply], [], UNNotificationCategoryOptions.None);
        UNUserNotificationCenter.Current.SetNotificationCategories(new NSSet<UNNotificationCategory>(category));
        UNUserNotificationCenter.Current.Delegate = _delegate;
    }

    // The notification centre keeps its delegate weakly: held here for as long as the app runs.
    private readonly ReplyDelegate _delegate = new();

    public void NotifyTell(string title, string body, string thread, string replyTo)
    {
        var content = new UNMutableNotificationContent
        {
            Title = title,
            Body = body,
            Sound = UNNotificationSound.Default,
            ThreadIdentifier = thread,
            CategoryIdentifier = TellCategory,
            UserInfo = NSDictionary.FromObjectsAndKeys(new NSObject[] { new NSString(replyTo), new NSString(thread) }, new NSObject[] { new NSString("to"), new NSString("thread") }),
        };
        var request = UNNotificationRequest.FromIdentifier(Guid.NewGuid().ToString("N"), content, null);
        UNUserNotificationCenter.Current.AddNotificationRequest(request, _ => { });
    }

    /// <summary>A tell notification's Reply, answered on the phone or the watch: told back in the game.</summary>
    private sealed class ReplyDelegate : UNUserNotificationCenterDelegate
    {
        public override void DidReceiveNotificationResponse(UNUserNotificationCenter center, UNNotificationResponse response, Action completionHandler)
        {
            if (response is UNTextInputNotificationResponse text && response.ActionIdentifier == ReplyAction)
            {
                var info = response.Notification.Request.Content.UserInfo;
                var to = info?[new NSString("to")]?.ToString() ?? "";
                var thread = info?[new NSString("thread")]?.ToString() ?? "";
                Notifications.Replied(thread, to, text.UserText ?? "");
            }
            completionHandler();
        }

        // While azMUD is in front no notification is posted, so there is nothing to show here.
        public override void WillPresentNotification(UNUserNotificationCenter center, UNNotification notification, Action<UNNotificationPresentationOptions> completionHandler) =>
            completionHandler(UNNotificationPresentationOptions.Banner | UNNotificationPresentationOptions.Sound);
    }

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
