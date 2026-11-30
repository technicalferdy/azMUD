using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using AzMud.App.Session;
using AzMud.Mobile.Sessions;
using AzMud.Mobile.Views;

namespace AzMud.Mobile;

/// <summary>
/// The touch app. On iOS it fills the screen (a single-view lifetime); on the Mac (AzMud.Mobile.Desktop) it runs in an
/// iPad-sized window so the UI can be tried without a simulator.
/// </summary>
public sealed class MobileApp : Application
{
    public override void Initialize()
    {
        Styles.Add(new FluentTheme());
        RequestedThemeVariant = ThemeVariant.Dark;
    }

    public override void OnFrameworkInitializationCompleted()
    {
        // Sessions run their scripts on the UI thread, as in the desktop app (see AvaloniaScriptDispatcher).
        AvaloniaScriptDispatcher.UiDispatcher = Dispatcher.UIThread;
        var main = new MainView(new MobileSessionFactory(new MobileProfileStore(MobilePaths.Home)));
        switch (ApplicationLifetime)
        {
            case ISingleViewApplicationLifetime single:
                single.MainView = main;
                break;
            case IClassicDesktopStyleApplicationLifetime desktop:
                desktop.MainWindow = new Window { Title = "azMUD (iPad preview)", Width = 820, Height = 900, Content = main };
                break;
        }
        base.OnFrameworkInitializationCompleted();
    }
}
