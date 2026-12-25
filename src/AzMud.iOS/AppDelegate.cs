using Avalonia;
using Avalonia.iOS;
using AzMud.Mobile;
using AzMud.Mobile.Sessions;
using Foundation;
using ObjCRuntime;
using UIKit;

namespace AzMud.iOS;

/// <summary>Starts Avalonia with the touch app (<see cref="MobileApp"/>).</summary>
[Register("AppDelegate")]
public partial class AppDelegate : AvaloniaAppDelegate<MobileApp>
{
    /// <summary>Kept so the observer lives as long as the app.</summary>
    private NSObject? _leaving;

    protected override AppBuilder CustomizeAppBuilder(AppBuilder builder)
    {
        // Open sessions' layouts and settings are saved as the app leaves the screen, before iOS can end it (an update).
        _leaving = UIApplication.Notifications.ObserveDidEnterBackground((_, _) => AppLifecycle.OnLeaving());
        // The simulator build has no Lua library (see AzMud.iOS.csproj).
        MobileScripting.LuaAvailable = Runtime.Arch != Arch.SIMULATOR;
        KeepAlive.Platform = new SilentAudioKeepAlive();
        Notifications.Platform = new LocalNotifier();
        // The Apple Watch app (none on an iPad).
        if (WatchLink.Start() is { } watch) WatchFeed.Start(watch);
        return base.CustomizeAppBuilder(builder).WithInterFont();
    }
}
