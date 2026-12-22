using Android;
using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Media;
using Android.OS;
using AzMud.Mobile;

namespace AzMud.Droid;

/// <summary>
/// Tells as Android notifications (with the notification sound) while azMUD is not on screen, and the MUD's bell while
/// it is. They are posted by the app itself, so the app has to keep running: Keep Connection Alive.
/// </summary>
public sealed class AndroidNotifier(Context context) : INotifier
{
    private const string Channel = "tells";
    private int _next = 100;
    private bool _channelMade;

    public bool IsInBackground => !MainActivity.IsInForeground;

    /// <summary>Android 13 and later ask the user once whether the app may post notifications.</summary>
    public void RequestPermission()
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(33) || MainActivity.Current is not { } activity) return;
        if (activity.CheckSelfPermission(Manifest.Permission.PostNotifications) != Permission.Granted)
            activity.RequestPermissions([Manifest.Permission.PostNotifications], 1);
    }

    public void NotifyTell(string title, string body, string thread, string replyTo, IReadOnlyList<string> others)
    {
        EnsureChannel();
        var id = _next++;
        // Reply (to the sender) and "Tell <name>" (others told lately): typed on the phone, or dictated on a Galaxy
        // Watch showing the notification (Wear OS bridges the actions).
        Notification.Action TellAction(string label, string to, int index)
        {
            var input = new RemoteInput.Builder(TellReplyReceiver.ReplyKey).SetLabel($"{label}…").Build();
            var intent = new Intent(context, typeof(TellReplyReceiver))
                .PutExtra(TellReplyReceiver.ToKey, to).PutExtra(TellReplyReceiver.ThreadKey, thread).PutExtra(TellReplyReceiver.IdKey, id);
            var pending = PendingIntent.GetBroadcast(context, id * 4 + index, intent, PendingIntentFlags.Mutable | PendingIntentFlags.UpdateCurrent)!;
            return new Notification.Action.Builder(Android.Graphics.Drawables.Icon.CreateWithResource(context, Android.Resource.Drawable.SymActionChat), label, pending)
                .AddRemoteInput(input)
                .SetAllowGeneratedReplies(index == 0)
                .Build();
        }
        var builder = new Notification.Builder(context, Channel)
            .SetContentTitle(title)
            .SetContentText(body)
            .SetStyle(new Notification.BigTextStyle().BigText(body))
            .SetSmallIcon(Android.Resource.Drawable.SymActionChat)
            .SetAutoCancel(true)
            .SetGroup(thread)
            .SetContentIntent(OpenApp(context))
            .AddAction(TellAction("Reply", replyTo, 0));
        for (var i = 0; i < Math.Min(2, others.Count); i++) builder.AddAction(TellAction($"Tell {others[i]}", others[i], i + 1));
        Manager.Notify(id, builder.Build());
    }

    private void EnsureChannel()
    {
        if (_channelMade) return;
        var channel = new NotificationChannel(Channel, "Tells", NotificationImportance.High)
        {
            Description = "Tells and other lines chosen in Prefs, while azMUD is in the background",
        };
        Manager.CreateNotificationChannel(channel);
        _channelMade = true;
    }

    public void Notify(string title, string body, string thread)
    {
        if (!_channelMade)
        {
            var channel = new NotificationChannel(Channel, "Tells", NotificationImportance.High)
            {
                Description = "Tells and other lines chosen in Prefs, while azMUD is in the background",
            };
            Manager.CreateNotificationChannel(channel);
            _channelMade = true;
        }
        var notification = new Notification.Builder(context, Channel)
            .SetContentTitle(title)
            .SetContentText(body)
            .SetStyle(new Notification.BigTextStyle().BigText(body))
            .SetSmallIcon(Android.Resource.Drawable.SymActionChat)
            .SetAutoCancel(true)
            .SetGroup(thread)
            .SetContentIntent(OpenApp(context))
            .Build();
        Manager.Notify(_next++, notification);
    }

    /// <summary>The MUD's bell while azMUD is on screen: the notification sound.</summary>
    public void Chime()
    {
        try
        {
            var uri = RingtoneManager.GetDefaultUri(RingtoneType.Notification);
            if (uri is not null) RingtoneManager.GetRingtone(context, uri)?.Play();
        }
        catch (Java.Lang.Exception)
        {
            // No sound available: nothing to play.
        }
    }

    private NotificationManager Manager => (NotificationManager)context.GetSystemService(Context.NotificationService)!;

    /// <summary>Tapping a notification brings azMUD back (the running screen, not a new one).</summary>
    internal static PendingIntent OpenApp(Context context)
    {
        var intent = new Intent(context, typeof(MainActivity)).SetFlags(ActivityFlags.SingleTop | ActivityFlags.ReorderToFront);
        return PendingIntent.GetActivity(context, 0, intent, PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent)!;
    }
}
