using Avalonia;
using AzMud.Mobile;

namespace AzMud.Mobile.Desktop;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args) => AppBuilder.Configure<MobileApp>()
        .UsePlatformDetect()
        .WithInterFont()
        .LogToTrace()
        .StartWithClassicDesktopLifetime(args);
}
