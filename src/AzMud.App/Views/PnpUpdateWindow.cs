using AzMud.App.Services;
using AzMud.App.ViewModels;
using AzMud.Mobile.Views;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;

namespace AzMud.App.Views;

/// <summary>
/// The PNP update's own window (Help › Check for PNP Updates…, and shortly after a start when there is one), apart from
/// azMUD's own updates: the phone app's PNP screen (<see cref="PnpUpdateView"/>) for the DSLMUD session. It does not hold
/// up the game: the main window stays usable behind it.
/// </summary>
public sealed class PnpUpdateWindow : Window
{
    private PnpUpdateWindow()
    {
        Title = "PNP Update";
        Width = 560;
        Height = 620;
        MinWidth = 380;
        MinHeight = 320;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        KeyDown += (_, e) =>
        {
            if (e.Key == Avalonia.Input.Key.Escape) Close();
        };
    }

    internal static PnpUpdateFlow CreateFlow(IClassicDesktopStyleApplicationLifetime desktop, Window main, MainWindowViewModel vm, ProfileLibrary library)
    {
        PnpUpdateWindow? open = null;
        return new PnpUpdateFlow(new PnpUpdateHost
        {
            // DSLMUD only: a session of the player's own for DSL is never touched.
            Session = () => library.Find(DesktopPreset.Name),
            Folder = library.SessionDirectory,
            Save = library.Save,
            SettingsChanged = profile => vm.Sessions.FirstOrDefault(s => ReferenceEquals(s.Session?.Profile, profile))?.Session?.NotifySettingsChanged(null),
            Show = view =>
            {
                if (open is null)
                {
                    open = new PnpUpdateWindow { Content = view };
                    open.Closed += (_, _) => open = null;
                    open.Show(desktop.Windows.FirstOrDefault(w => w.IsActive && w.IsVisible) ?? main);
                }
                else open.Content = view;
            },
            Close = () => open?.Close(),
        });
    }

    /// <summary>Looks for a newer PNP quietly after <paramref name="first"/>, then every <paramref name="interval"/> while azMUD runs.</summary>
    internal static void CheckNowAndEvery(MainWindowViewModel vm, TimeSpan first, TimeSpan interval)
    {
        DispatcherTimer.RunOnce(() => vm.PnpUpdates?.Check(asked: false), first);
        DispatcherTimer.Run(() =>
        {
            vm.PnpUpdates?.Check(asked: false);
            return true;
        }, interval);
    }
}
