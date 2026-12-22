using System.Text.RegularExpressions;

namespace AzMud.Mobile;

/// <summary>Posts a notification with the system's sound (the iOS app: a local notification; see AzMud.iOS/LocalNotifier.cs).</summary>
public interface INotifier
{
    /// <summary>The app is not in front (only then is a notification posted).</summary>
    bool IsInBackground { get; }

    /// <summary>Asks the user once whether azMUD may show notifications.</summary>
    void RequestPermission();

    /// <param name="thread">Notifications of one session are grouped by this.</param>
    void Notify(string title, string body, string thread);

    /// <summary>The bell (the MUD's chime, #BEEP) while azMUD is in front: the system's alert sound.</summary>
    void Chime();

    /// <summary>
    /// A tell, with a Reply that answers it from the notification (on the phone, or on a watch showing it), and a "Tell
    /// <name>" for each of <paramref name="others"/> (others you told or who told you lately): the answer comes back
    /// through <see cref="Notifications.TellReplied"/>. Platforms without them post a plain notification.
    /// </summary>
    void NotifyTell(string title, string body, string thread, string replyTo, IReadOnlyList<string> others) => Notify(title, body, thread);
}

/// <summary>
/// Notifications for lines that matter while azMUD is in the background (tells, by default): the platform's way, set by
/// the app's head (null in the Mac preview), and the matching. They come only while the app still runs in the
/// background, so with Keep Connection Alive on: iOS suspends an app (and its connection) soon after it leaves the screen.
/// </summary>
public static class Notifications
{
    public static INotifier? Platform { get; set; }

    /// <summary>A tell notification was answered (its session's thread, whom to tell, the text), on the UI thread.</summary>
    public static event Action<string, string, string>? TellReplied;

    /// <summary>Called by the platform when a tell notification's Reply is sent (any thread).</summary>
    public static void Replied(string thread, string to, string text)
    {
        if (to.Trim().Length == 0 || text.Trim().Length == 0) return;
        Avalonia.Threading.Dispatcher.UIThread.Post(() => TellReplied?.Invoke(thread, to.Trim(), text.Trim()));
    }

    /// <summary>Who sent a tell ("Kael tells you '…'", "[Tells] Kael tells you …"), or null.</summary>
    public static string? TellSender(string line) =>
        Regex.Match(line, @"^\s*(?:\[[^\]]*\]\s*)?([A-Z][A-Za-z']+) tells you") is { Success: true } m ? m.Groups[1].Value : null;

    /// <summary>What counts as a tell when the session has no patterns of its own (one regular expression per line).</summary>
    public const string DefaultPatterns = "^\\S+ tells you";

    /// <summary>The patterns (one regular expression per line, case ignored); lines that are not valid are skipped.</summary>
    public static IReadOnlyList<Regex> Compile(string patterns, out IReadOnlyList<string> invalid)
    {
        var list = new List<Regex>();
        var bad = new List<string>();
        foreach (var line in patterns.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0))
        {
            try { list.Add(new Regex(line, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50))); }
            catch (ArgumentException) { bad.Add(line); }
        }
        invalid = bad;
        return list;
    }
}
