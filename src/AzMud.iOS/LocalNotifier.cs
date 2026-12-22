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

    private const string TellPrefix = "tell:";
    private readonly Dictionary<string, UNNotificationCategory> _categories = new(StringComparer.Ordinal);

    public LocalNotifier()
    {
        Category(null, []);
        UNUserNotificationCenter.Current.Delegate = _delegate;
    }

    /// <summary>
    /// The tell notification's buttons: Reply (to the sender), and "Tell <name>" for others told lately, each typed on
    /// the phone or dictated or scribbled on the Apple Watch showing it. A category for each set of names.
    /// </summary>
    private string Category(string? replyTo, IReadOnlyList<string> others)
    {
        var id = others.Count == 0 ? TellCategory : TellCategory + ":" + string.Join(",", others);
        if (_categories.ContainsKey(id)) return id;
        var actions = new List<UNNotificationAction>
        {
            UNTextInputNotificationAction.FromIdentifier(ReplyAction, "Reply", UNNotificationActionOptions.None, "Send", "Tell back…"),
        };
        foreach (var name in others)
            actions.Add(UNTextInputNotificationAction.FromIdentifier(TellPrefix + name, $"Tell {name}", UNNotificationActionOptions.None, "Send", $"Tell {name}…"));
        _categories[id] = UNNotificationCategory.FromIdentifier(id, actions.ToArray(), [], UNNotificationCategoryOptions.None);
        UNUserNotificationCenter.Current.SetNotificationCategories(new NSSet<UNNotificationCategory>(_categories.Values.ToArray()));
        return id;
    }

    // The notification centre keeps its delegate weakly: held here for as long as the app runs.
    private readonly ReplyDelegate _delegate = new();

    public void NotifyTell(string title, string body, string thread, string replyTo, IReadOnlyList<string> others)
    {
        var category = Category(replyTo, others);
        var content = new UNMutableNotificationContent
        {
            Title = title,
            Body = body,
            Sound = UNNotificationSound.Default,
            ThreadIdentifier = thread,
            CategoryIdentifier = category,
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
            var action = response.ActionIdentifier?.ToString() ?? ""; // an NSString: as a .NET string
            if (response is UNTextInputNotificationResponse text && (action == ReplyAction || action.StartsWith(TellPrefix, StringComparison.Ordinal)))
            {
                var info = response.Notification.Request.Content.UserInfo;
                // Reply goes to the sender; "Tell <name>" to that name.
                var to = action.StartsWith(TellPrefix, StringComparison.Ordinal)
                    ? action[TellPrefix.Length..]
                    : info?[new NSString("to")]?.ToString() ?? "";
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
