using System.Text;
using Android.Content;
using Android.Gms.Wearable;
using AzMud.Mobile;

namespace AzMud.Droid;

/// <summary>
/// The link to the Galaxy Watch (Wear OS) app (wear/): Google's Wearable Data Layer. The phone holds the MUD connection;
/// the state goes to the watch as a data item ("/azmud/state", the JSON as UTF-8: the watch gets the newest even if it was
/// not running), and the watch's commands and replies come back as messages on "/azmud/to-phone". The watch app has the
/// same application ID (com.azmud.android) and is signed with the same key: the Data Layer links only such apps.
/// </summary>
internal sealed class WearLink : Java.Lang.Object, IWatchLink, MessageClient.IOnMessageReceivedListener
{
    public const string StatePath = "/azmud/state";
    public const string ToPhonePath = "/azmud/to-phone";

    private readonly DataClient _data;

    private WearLink(Context context)
    {
        _data = WearableClass.GetDataClient(context);
        WearableClass.GetMessageClient(context).AddListener(this);
    }

    /// <summary>The link, or null where Google Play services (and so the Data Layer) are missing.</summary>
    public static WearLink? Start(Context context)
    {
        try
        {
            return new WearLink(context);
        }
        catch (Exception)
        {
            return null;
        }
    }

    public Action<string>? Received { get; set; }

    public void Publish(string json)
    {
        try
        {
            var request = PutDataRequest.Create(StatePath);
            request.SetData(Encoding.UTF8.GetBytes(json));
            request.SetUrgent();
            _data.PutDataItem(request);
        }
        catch (Exception)
        {
            // No watch, or Play services busy: the next state goes out anyway.
        }
    }

    public void OnMessageReceived(IMessageEvent messageEvent)
    {
        if (messageEvent.Path != ToPhonePath || messageEvent.GetData() is not { } data) return;
        Received?.Invoke(Encoding.UTF8.GetString(data));
    }
}
