using AzMud.App.Docking;
using AzMud.App.Services;
using AzMud.App.Session;
using AzMud.App.Sound;
using AzMud.App.ViewModels;
using AzMud.App.Views;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Threading;

namespace AzMud.App;

public partial class App : Application
{
    /// <summary>
    /// Creates sessions for profiles: real <see cref="ClientSessionFactory"/> sessions (the demo profile stays fake).
    /// </summary>
    public static ISessionFactory SessionFactory { get; set; } = new ClientSessionFactory();

    /// <summary>Settings and map importer (AzMud.Import).</summary>
    public static IImportService ImportService { get; set; } = new CmudImportService();

    /// <summary>Plays sounds: the platform's player in the desktop app, nothing elsewhere (tests, headless).</summary>
    public static ISoundPlayer SoundPlayer { get; set; } = NullSoundPlayer.Instance;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        AzMud.App.Session.AvaloniaScriptDispatcher.UiDispatcher = Dispatcher.UIThread; // on the UI thread: see UiDispatcher
    }

    public override void OnFrameworkInitializationCompleted()
    {
        Resources["MonospaceFontFamily"] = new FontFamily(PlatformInfo.DefaultMonospaceFont);
        AzMud.App.Controls.ScriptEditorFont.Apply(null, 0); // the editors' font until the preferences give theirs
        DockSetup.Configure();

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // Exceptions nothing handled on the UI thread would end the app: log them and keep running.
            CrashReporter.Current?.AttachDispatcher(Dispatcher.UIThread);
            SoundPlayer = SoundPlayers.CreateDefault();
            // Passwords go to the Keychain / Credential Manager / Secret Service, never into the profile files.
            var credentials = CredentialStores.CreateDefault();
            // ~/.azMUD (or $AZMUD_HOME), and on first run the data of older versions moved into it (see AppDataMigration).
            AppPaths.EnsureHome();
            AppDataMigration.RunDefault(credentials);
            var library = new ProfileLibrary(new CredentialProfileStore(new NativeProfileStore(), credentials));
            // The DSLMUD session this build ships with (settings, layout and map), once per computer (installs and upgrades; deleting it sticks).
            DesktopPreset.Ensure(library);
            var window = new MainWindow();
            var windows = new WindowService(window, library);
            var vm = new MainWindowViewModel(library, SessionFactory, windows, ImportService, new JsonPreferencesStore());
            // The Claude assistant, when Claude Code is installed: looked for in the background (PATH, the login shell, the
            // usual install folders).
            vm.Claude = AzMud.App.Claude.ClaudeIntegration.CreateDefault();
            window.DataContext = vm;
            // The picked app icon (AppIcon): every window's and the Dock's, before the window shows; live when it changes.
            AppIcons.Apply(vm.Prefs.Get(Preferences.PreferenceCatalog.AppIconId, null), force: true);
            vm.Prefs.Changed += (_, e) =>
            {
                if (e.Profile is null) AppIcons.Apply(vm.Prefs.Get(Preferences.PreferenceCatalog.AppIconId, null));
            };
            // "Prompt for password" asks Touch ID or the Mac's password (LocalAuthentication) where there is one.
            vm.SystemAuthenticator = MacLocalAuthentication.TryCreate();
            NativeMenu.SetMenu(this, MainMenu.BuildApplicationMenu(vm));
            // The Dock icon's menu: the recent sessions (azMUD's stand-in for cMUD's desktop session icons).
            if (PlatformInfo.IsMacOS) NativeDock.SetMenu(this, MainMenu.BuildDockMenu(vm));
            // cMUD's WindowLeft/Top/Width/Height: the window opens where it was (RestoreWindow).
            WindowPlacement.Restore(window, vm.Prefs);
            window.Closing += (_, e) =>
            {
                if (!e.Cancel) WindowPlacement.Save(window, vm.Prefs);
            };

            desktop.MainWindow = window;
            desktop.ShutdownRequested += (_, e) =>
            {
                // ⌘Q with unsaved package-editor edits: ask first (Save / Discard / Cancel), then quit.
                if (!vm.QuitConfirmed && vm.HasUnsavedEdits)
                {
                    e.Cancel = true;
                    _ = QuitAfterAskingAsync(vm, desktop);
                    return;
                }
                vm.Dispose();
            };
            // Updates (AutoUpdate): checked and downloaded inside azMUD while it runs; a ready release goes in as it exits.
            var updater = Updates.AppUpdater.CreateDefault(() =>
                Preferences.PreferenceCatalog.UpdateModeOf(vm.Prefs.Get(Preferences.PreferenceCatalog.AutoUpdateId, null)));
            vm.Updater = updater;
            _updater = updater;
            updater.ReadyToInstall += (_, _) => Dispatcher.UIThread.Post(() => _ = OnUpdateReadyAsync(desktop, window, vm, updater));
            updater.UpdateAvailable += (_, release) => Dispatcher.UIThread.Post(() => _ = OnUpdateAvailableAsync(desktop, window, vm, updater, release));
            desktop.Exit += (_, _) =>
            {
                vm.Dispose();
                updater.InstallOnExit();
                updater.Dispose();
            };
            // The PNP (DSLMUD's scripts) updates apart from the app, in its own window.
            vm.PnpUpdates = PnpUpdateWindow.CreateFlow(desktop, window, vm, library);
            var args = desktop.Args ?? [];
            if (CrashReporter.Current is { } crashes)
                crashes.NonFatalError += (message, log) => Dispatcher.UIThread.Post(() => ShowInternalError(vm, message, log));
            window.Opened += async (_, _) =>
            {
                // async void: nothing may escape (it would end the app).
                try
                {
                    var tour = Environment.GetEnvironmentVariable(DevScreenshotTour.EnvironmentVariable);
                    var control = Environment.GetEnvironmentVariable(DevControl.EnvironmentVariable);
                    if (tour is { Length: > 0 }) _ = DevScreenshotTour.RunAsync(desktop, window, vm, tour);
                    if (control is { Length: > 0 }) _ = DevControl.RunAsync(desktop, window, vm, control);
                    // The splash screen, for SplashSeconds (a hidden preference; 0: none). Not over automated runs.
                    if (string.IsNullOrEmpty(tour) && string.IsNullOrEmpty(control))
                    {
                        // The first check a while after start-up, so it never competes with it; then every 12 hours.
                        updater.Start(TimeSpan.FromSeconds(30), TimeSpan.FromHours(12));
                        PnpUpdateWindow.CheckNowAndEvery(vm, TimeSpan.FromSeconds(6), TimeSpan.FromHours(12));
                        var splash = SplashWindow.ShowFor(window, vm.Prefs.GetInt(Preferences.PreferenceCatalog.SplashSecondsId, null));
                        // The first launch asks which app icon to use (once; Preferences changes it later), after the splash.
                        if (splash is null) AppIconPickerWindow.ShowIfNotAnswered(window, vm.Prefs);
                        else splash.Closed += (_, _) => AppIconPickerWindow.ShowIfNotAnswered(window, vm.Prefs);
                    }
                    // Before startup: it may wait for the sessions list, and the notice should not wait for that.
                    if (CrashReporter.Current?.PreviousRunNotice is { } notice) ShowPreviousRunNotice(vm, notice);
                    await vm.StartupAsync(args);
                }
                catch (Exception ex)
                {
                    CrashReporter.Report("startup", ex);
                }
            };
        }

        base.OnFrameworkInitializationCompleted();
    }

    private static async Task QuitAfterAskingAsync(MainWindowViewModel vm, IClassicDesktopStyleApplicationLifetime desktop)
    {
        try
        {
            if (!await vm.ResolveUnsavedEditsAsync())
            {
                if (_updater is { } updater) updater.RelaunchAfterInstall = false; // a cancelled quit is no update restart
                return;
            }
            vm.QuitConfirmed = true;
            desktop.Shutdown();
        }
        catch (Exception ex)
        {
            CrashReporter.Report("quitting", ex);
        }
    }

    private static Updates.AppUpdater? _updater;

    /// <summary>
    /// A newer release is downloaded and unpacked. "Tell me" asks (Restart Now, or When I Quit); "straight away" restarts
    /// now; otherwise a note says it installs when azMUD quits. A restart quits the normal way (unsaved package editor
    /// edits are asked about first) and azMUD starts again once the new version is in place.
    /// </summary>
    private static async Task OnUpdateReadyAsync(IClassicDesktopStyleApplicationLifetime desktop, Window main, MainWindowViewModel vm,
        Updates.AppUpdater updater)
    {
        try
        {
            var version = updater.ReadyVersion?.ToString() ?? "";
            var mode = Preferences.PreferenceCatalog.UpdateModeOf(vm.Prefs.Get(Preferences.PreferenceCatalog.AutoUpdateId, null));
            var restart = mode switch
            {
                Updates.UpdateMode.Now => true,
                Updates.UpdateMode.Notify => await UpdateReadyWindow.AskAsync(
                    desktop.Windows.FirstOrDefault(w => w.IsActive && w.IsVisible) ?? main, version, updater.ReadyPage),
                _ => false,
            };
            if (!restart)
            {
                vm.Active.ShowMessage($"azMUD {version} has downloaded. It installs when you quit azMUD.", TimeSpan.FromSeconds(12));
                return;
            }
            updater.RelaunchAfterInstall = true;
            desktop.TryShutdown(); // with unsaved edits it waits for the answer (QuitAfterAskingAsync)
        }
        catch (Exception ex)
        {
            CrashReporter.Report("installing an update", ex);
        }
    }

    /// <summary>
    /// A newer release was found (AutoUpdate "ask", or Help › Check for Updates…): what's new, then Update Now downloads it
    /// and restarts azMUD to install it, or Later leaves it until the next start.
    /// </summary>
    private static async Task OnUpdateAvailableAsync(IClassicDesktopStyleApplicationLifetime desktop, Window main, MainWindowViewModel vm,
        Updates.AppUpdater updater, Updates.GitHubRelease release)
    {
        try
        {
            var owner = desktop.Windows.FirstOrDefault(w => w.IsActive && w.IsVisible) ?? main;
            var title = release.Title.Length > 0 ? $"{release.Version} ({release.Title})" : release.Version.ToString();
            if (!await UpdateAvailableWindow.AskAsync(owner, title, release.Notes, release.Page)) return;
            vm.Active.ShowMessage($"Downloading azMUD {release.Version}…", TimeSpan.FromSeconds(30));
            if (!await updater.InstallAsync(release))
            {
                await vm.Windows.ShowMessageAsync("Update", updater.StatusText);
                return;
            }
            updater.RelaunchAfterInstall = true;
            desktop.TryShutdown(); // with unsaved edits it waits for the answer (QuitAfterAskingAsync)
        }
        catch (Exception ex)
        {
            CrashReporter.Report("installing an update", ex);
        }
    }

    /// <summary>The previous run ended abnormally (<see cref="CrashReporter.PreviousRunNotice"/>): say so in the active tab.</summary>
    internal static void ShowPreviousRunNotice(MainWindowViewModel vm, string notice)
    {
        vm.Active.LocalLine(notice, error: true);
        vm.Active.ShowMessage("azMUD did not shut down normally last time; the details are in the output.", TimeSpan.FromSeconds(15));
    }

    /// <summary>An exception nothing handled was logged (<see cref="CrashReporter.NonFatalError"/>); azMUD keeps running.</summary>
    private static void ShowInternalError(MainWindowViewModel vm, string message, string log)
    {
        var line = $"azMUD internal error: {message}. It was logged to {log}";
        vm.Active.LocalLine(line, error: true);
        vm.Active.StatusText = "Internal error (see the log)";
    }
}
