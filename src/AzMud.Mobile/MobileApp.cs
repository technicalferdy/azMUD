using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Styling;
using Avalonia.Threading;
using AzMud.App.Session;
using AzMud.Mobile.Docking;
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
        // Dragging across a menu (to scroll it) chooses nothing and leaves it open; a tap outside closes it.
        AzMud.Mobile.Views.TouchMenus.Install();
        Styles.Add(new MobileStyles());
        DataTemplates.Add(new PaneViewLocator());
        RequestedThemeVariant = ThemeVariant.Dark;
    }

    public override void OnFrameworkInitializationCompleted()
    {
        // Sessions run their scripts on the UI thread, as in the desktop app (see AvaloniaScriptDispatcher).
        AvaloniaScriptDispatcher.UiDispatcher = Dispatcher.UIThread;
        CrashLog.Install();
        // iOS has no separate windows: Dock's drag preview and drop targets are drawn inside the app (its "managed
        // window" layer) instead of in a window of their own, which iOS cannot create (NotSupportedException).
        Dock.Settings.DockSettings.UseManagedWindows = true;
        Dock.Settings.DockSettings.UseFloatingDockAdorner = false;
        // The drag preview is the pane's title only: a picture of its content would need the content itself, which is on
        // screen in its place (see PaneHost).
        Dock.Settings.DockSettings.ShowDockablePreviewOnDrag = false;
        AvaloniaScriptDispatcher.Shared.UnhandledException += (_, ex) => CrashLog.Write("Unhandled exception in a script-thread action", ex);
        KeepAlive.RestoreChoice();
        var main = new MainView(new MobileSessionFactory(new MobileProfileStore(MobilePaths.Home)));
        switch (ApplicationLifetime)
        {
            case ISingleViewApplicationLifetime single:
                single.MainView = main;
                break;
            case IClassicDesktopStyleApplicationLifetime desktop:
                var phone = Environment.GetEnvironmentVariable("AZMUD_PHONE") == "1";
                desktop.MainWindow = new Window
                {
                    Title = phone ? "azMUD (phone preview)" : "azMUD (iPad preview)",
                    Width = phone ? 400 : 820, Height = phone ? 860 : 900, Content = main,
                };
                break;
        }
        base.OnFrameworkInitializationCompleted();
    }
}
