using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using AzMud.Mobile;

namespace AzMud.Droid;

/// <summary>
/// Windows › Keep Connection Alive in Background on Android: a foreground service (with its notification, "Keeping your
/// MUD connections open") keeps the app, and its connections, running while another app is in front. It runs only while
/// a session is connected and the option is on (KeepAlive starts and stops it). This is
/// Android's own way to do it, unlike the silent audio iOS needs.
/// </summary>
public sealed class ConnectionKeepAlive(Context context) : IKeepAlive
{
    /// <summary>The service (and its notification) only while a session is connected: nothing to keep open otherwise.</summary>
    public bool OnlyWhileConnected => true;

    public bool Enabled
    {
        get => ConnectionService.Running;
        set
        {
            var intent = new Intent(context, typeof(ConnectionService));
            if (value)
            {
                // The service's notification needs the notification permission on Android 13 and later.
                Notifications.Platform?.RequestPermission();
                context.StartForegroundService(intent);
            }
            else context.StopService(intent);
        }
    }
}

/// <summary>The foreground service behind <see cref="ConnectionKeepAlive"/>; it holds a partial wake lock while it runs.</summary>
[Service(Exported = false, ForegroundServiceType = ForegroundService.TypeSpecialUse)]
public sealed class ConnectionService : Service
{
    private const string Channel = "connection";
    private PowerManager.WakeLock? _wakeLock;

    public static bool Running { get; private set; }

    public override IBinder? OnBind(Intent? intent) => null;

    public override StartCommandResult OnStartCommand(Intent? intent, StartCommandFlags flags, int startId)
    {
        var manager = (NotificationManager)GetSystemService(NotificationService)!;
        manager.CreateNotificationChannel(new NotificationChannel(Channel, "Connection", NotificationImportance.Low)
        {
            Description = "Shown while azMUD keeps your MUD connections open in the background",
        });
        var notification = new Notification.Builder(this, Channel)
            .SetContentTitle("azMUD")
            .SetContentText("Keeping your MUD connections open")
            .SetSmallIcon(Android.Resource.Drawable.StatNotifySync)
            .SetOngoing(true)
            .SetContentIntent(AndroidNotifier.OpenApp(this))
            .Build();
        if (OperatingSystem.IsAndroidVersionAtLeast(34)) StartForeground(1, notification, ForegroundService.TypeSpecialUse);
        else StartForeground(1, notification);

        if (_wakeLock is null && GetSystemService(PowerService) is PowerManager power)
        {
            _wakeLock = power.NewWakeLock(WakeLockFlags.Partial, "azMUD:connections");
            _wakeLock?.Acquire();
        }
        Running = true;
        return StartCommandResult.Sticky;
    }

    public override void OnDestroy()
    {
        Running = false;
        if (_wakeLock is { IsHeld: true }) _wakeLock.Release();
        _wakeLock = null;
        base.OnDestroy();
    }
}
