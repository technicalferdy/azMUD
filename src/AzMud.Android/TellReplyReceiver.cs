using Android.App;
using Android.Content;
using AzMud.Mobile;

namespace AzMud.Droid;

/// <summary>
/// A tell notification's Reply (on the phone, or on a Galaxy Watch showing it): tells it back in the game, then takes
/// the notification away (Android keeps a spinner on it otherwise).
/// </summary>
[BroadcastReceiver(Enabled = true, Exported = false)]
public sealed class TellReplyReceiver : BroadcastReceiver
{
    public const string ReplyKey = "azmud.reply";
    public const string ToKey = "azmud.to";
    public const string ThreadKey = "azmud.thread";
    public const string IdKey = "azmud.id";

    public override void OnReceive(Context? context, Intent? intent)
    {
        if (context is null || intent is null) return;
        var text = RemoteInput.GetResultsFromIntent(intent)?.GetCharSequence(ReplyKey)?.ToString();
        Notifications.Replied(intent.GetStringExtra(ThreadKey) ?? "", intent.GetStringExtra(ToKey) ?? "", text ?? "");
        var manager = (NotificationManager?)context.GetSystemService(Context.NotificationService);
        manager?.Cancel(intent.GetIntExtra(IdKey, 0));
    }
}
