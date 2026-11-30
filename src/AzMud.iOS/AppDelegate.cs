using Avalonia;
using Avalonia.iOS;
using AzMud.Mobile;
using Foundation;

namespace AzMud.iOS;

/// <summary>Starts Avalonia with the touch app (<see cref="MobileApp"/>).</summary>
[Register("AppDelegate")]
public partial class AppDelegate : AvaloniaAppDelegate<MobileApp>
{
    protected override AppBuilder CustomizeAppBuilder(AppBuilder builder) =>
        base.CustomizeAppBuilder(builder).WithInterFont();
}
