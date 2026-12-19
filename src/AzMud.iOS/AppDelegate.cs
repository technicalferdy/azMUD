using Avalonia;
using Avalonia.iOS;
using AzMud.Mobile;
using AzMud.Mobile.Sessions;
using Foundation;
using ObjCRuntime;

namespace AzMud.iOS;

/// <summary>Starts Avalonia with the touch app (<see cref="MobileApp"/>).</summary>
[Register("AppDelegate")]
public partial class AppDelegate : AvaloniaAppDelegate<MobileApp>
{
    protected override AppBuilder CustomizeAppBuilder(AppBuilder builder)
    {
        // The simulator build has no Lua library (see AzMud.iOS.csproj).
        MobileScripting.LuaAvailable = Runtime.Arch != Arch.SIMULATOR;
        KeepAlive.Platform = new SilentAudioKeepAlive();
        Notifications.Platform = new LocalNotifier();
        // The Apple Watch app (none on an iPad).
        if (WatchLink.Start() is { } watch) WatchFeed.Start(watch);
        return base.CustomizeAppBuilder(builder).WithInterFont();
    }
}
