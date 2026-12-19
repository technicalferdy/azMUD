using Android.App;
using Android.Runtime;
using Avalonia;
using Avalonia.Android;
using AzMud.Mobile;

namespace AzMud.Droid;

/// <summary>Starts Avalonia with the touch app (<see cref="MobileApp"/>), and gives it Android's keep-alive, notifications and updates.</summary>
[Application]
public sealed class MainApplication : AvaloniaAndroidApplication<MobileApp>
{
    public MainApplication(IntPtr javaReference, JniHandleOwnership transfer) : base(javaReference, transfer)
    {
    }

    protected override AppBuilder CustomizeAppBuilder(AppBuilder builder)
    {
        KeepAlive.Platform = new ConnectionKeepAlive(this);
        Notifications.Platform = new AndroidNotifier(this);
        AppUpdates.Platform = new AndroidInstaller(this);
        // The Galaxy Watch app (none without Google Play services).
        if (WearLink.Start(this) is { } watch) WatchFeed.Start(watch);
        return base.CustomizeAppBuilder(builder).WithInterFont();
    }
}
