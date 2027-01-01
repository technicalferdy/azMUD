using System.Collections.ObjectModel;
using System.ComponentModel;
using AzMud.App.Docking;
using AzMud.App.Input;
using AzMud.App.Mapping;
using AzMud.App.Output;
using AzMud.App.Preferences;
using AzMud.App.Scripting;
using AzMud.App.Services;
using AzMud.App.Session;
using AzMud.App.Sound;
using AzMud.Core.Model;
using AzMud.Core.Text;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AzMud.App.ViewModels;

/// <summary>
/// The main window: the session tabs (<see cref="Sessions"/>, each a <see cref="SessionViewModel"/> with its own output,
/// command line, named windows, status strip and mapper), the preferences and the menu commands, which act on the
/// active tab (<see cref="Active"/>).
/// </summary>
/// <remarks>
/// Connecting opens the session in a new tab (the first one reuses the empty welcome tab); closing a tab disconnects its
/// session. There is always at least one tab. The members that describe "the" session (<see cref="Output"/>,
/// <see cref="Input"/>, <see cref="Mapper"/>...) are the active tab's, and the shell raises their change notifications
/// when the active tab changes.
/// </remarks>
public sealed partial class MainWindowViewModel : ViewModelBase, IDisposable
{
    private readonly IPreferencesStore _preferencesStore;
    private int _nextNumber = 1;
    private SessionViewModel _active;
    private HelpViewModel? _help;
    private readonly Avalonia.Threading.DispatcherTimer _clockTimer;
    private bool _disposed;

    public MainWindowViewModel(ProfileLibrary library, ISessionFactory sessionFactory, IWindowService windows,
        IImportService importer, IPreferencesStore preferencesStore, IScriptDialogService? dialogs = null)
    {
        Library = library;
        SessionFactory = sessionFactory;
        Windows = windows;
        Importer = importer;
        _preferencesStore = preferencesStore;
        Dialogs = dialogs ?? windows as IScriptDialogService;
        Preferences = preferencesStore.Load();
        PreferenceSecrets.Store ??= library.Credentials; // the proxy passwords, in the credential store as session passwords are
        Prefs = new PreferenceService(Preferences) { SaveApp = SavePreferences, SaveProfile = library.MarkDirty };
        Prefs.Changed += OnPreferencesChanged;
        Display.PropertyChanged += OnDisplayChanged;
        ApplyDisplayPreferences();
        _clockTimer = new Avalonia.Threading.DispatcherTimer(TimeSpan.FromSeconds(1), Avalonia.Threading.DispatcherPriority.Background,
            (_, _) => Clock.Update(Time.GetLocalNow()));
        ApplyClockPreferences();
        ApplyKeychainPreference();
        _active = NewTab();
        Sessions.Add(_active);
        MainTabs.Add(_active);
        _mainTab = _active;
        _active.IsActive = true;
        _active.IsShown = true;
        _active.PropertyChanged += OnActivePropertyChanged;
        _active.Mapper.PropertyChanged += OnActiveMapperPropertyChanged;
        _active.Layout.Changed += OnActiveLayoutChanged;
        Sessions.CollectionChanged += (_, _) =>
        {
            SyncMainTabs(); // MainWindowViewModel.SessionWindows.cs
            OnPropertyChanged(nameof(HasSeveralSessions));
        };
    }

    // ------------------------------------------------------------------ services

    public ProfileLibrary Library { get; }

    public ISessionFactory SessionFactory { get; }

    public IWindowService Windows { get; }

    public IImportService Importer { get; }

    /// <summary>Dialogs for scripts (#PROMPT, #PICK, #YESNO); null when there is no UI to show them.</summary>
    public IScriptDialogService? Dialogs { get; }

    /// <summary>Plays the sessions' sounds (the platform's player by default; tests use a fake).</summary>
    public ISoundPlayer SoundPlayer { get; set; } = App.SoundPlayer;

    /// <summary>Keeps macOS from napping the app while a session is connected (tests pass a fake).</summary>
    public BackgroundActivity Activity { get; set; } = BackgroundActivity.Shared;

    /// <summary>The clock of the timers the tabs run themselves (auto-reconnect); tests pass a manual one.</summary>
    public TimeProvider Time { get; set; } = TimeProvider.System;

    /// <summary>The clipboard for %clip (set by the main window).</summary>
    public IClipboardService? Clipboard { get; set; }

    /// <summary>The application-wide preference values (the preferences file); edit them through <see cref="Prefs"/>.</summary>
    public AppPreferences Preferences { get; }

    /// <summary>The preferences registry's values: application-wide and per session, with change notification.</summary>
    public PreferenceService Prefs { get; }

    /// <summary>The display settings every tab shows (fonts, split scrollback, the wrap column).</summary>
    public DisplaySettings Display { get; } = new();

    /// <summary>The command line's clock and the status bar's column number (cMUD's Clock, TwentyFourhr, ColumnNum).</summary>
    public CommandLineClock Clock { get; } = new();

    /// <summary>Where each session's dock layout is saved (its <c>layout.json</c>; tests keep them in memory).</summary>
    public ILayoutStore Layouts { get; set; } = new FileLayoutStore();

    private AzMud.App.Claude.ClaudeIntegration _claude = AzMud.App.Claude.ClaudeIntegration.Disabled;

    /// <summary>
    /// The Claude Code CLI, when it is installed (the Claude assistant: the chat pane, Ask Claude, #CLAUDE, Preferences ›
    /// Agents). Never available until the app sets the real one; tests set one with a fake runner.
    /// </summary>
    public AzMud.App.Claude.ClaudeIntegration Claude
    {
        get => _claude;
        set
        {
            if (ReferenceEquals(_claude, value)) return;
            _claude.PropertyChanged -= OnClaudeChanged;
            _claude = value;
            value.PropertyChanged += OnClaudeChanged;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsClaudeAvailable));
        }
    }

    /// <summary>Claude Code is installed: the menus show the Claude assistant.</summary>
    public bool IsClaudeAvailable => _claude.IsAvailable;

    private void OnClaudeChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AzMud.App.Claude.ClaudeIntegration.IsAvailable)) OnPropertyChanged(nameof(IsClaudeAvailable));
    }

    // ------------------------------------------------------------------ tabs

    /// <summary>The session tabs, in order.</summary>
    public ObservableCollection<SessionViewModel> Sessions { get; } = [];

    public bool HasSeveralSessions => Sessions.Count > 1;

    /// <summary>The tab shown (never null).</summary>
    public SessionViewModel Active
    {
        get => _active;
        set => Activate(value);
    }

    /// <summary>Raised after <see cref="Active"/> changed.</summary>
    public event EventHandler? ActiveSessionChanged;

    /// <summary>Raised when a script asks for the keyboard focus to return to the command line (<c>::command</c>).</summary>
    public event EventHandler? InputFocusRequested;

    /// <summary>Raised when a tab's %iconstate changed (the window icon follows the active tab).</summary>
    public event EventHandler? IconStateChanged;

    /// <summary>Shows <paramref name="session"/>'s tab.</summary>
    public void Activate(SessionViewModel session)
    {
        if (ReferenceEquals(session, _active) || !Sessions.Contains(session)) return;
        var old = _active;
        old.PropertyChanged -= OnActivePropertyChanged;
        old.Mapper.PropertyChanged -= OnActiveMapperPropertyChanged;
        old.Layout.Changed -= OnActiveLayoutChanged;
        old.IsActive = false;
        _active = session;
        session.IsActive = true;
        if (!session.IsDetached) SetMainTab(session); // the main window shows it (a torn-off session has its own window)
        session.PropertyChanged += OnActivePropertyChanged;
        session.Mapper.PropertyChanged += OnActiveMapperPropertyChanged;
        session.Layout.Changed += OnActiveLayoutChanged;
        OnPropertyChanged(nameof(Active));
        OnPropertyChanged(nameof(IsActiveDetached));
        foreach (var name in ForwardedProperties) OnPropertyChanged(name);
        NotifyCommands();
        ActiveSessionChanged?.Invoke(this, EventArgs.Empty);
        IconStateChanged?.Invoke(this, EventArgs.Empty);
        PanelsChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Raised when the active tab's tools changed (opened, closed, floated, docked, a named window came or went).</summary>
    public event EventHandler? PanelsChanged;

    private void OnActiveLayoutChanged(object? sender, EventArgs e) => PanelsChanged?.Invoke(this, EventArgs.Empty);

    [RelayCommand]
    private void SelectSession(SessionViewModel? session)
    {
        if (session is not null) Activate(session);
    }

    [RelayCommand]
    private void NextSession() => Step(+1);

    [RelayCommand]
    private void PreviousSession() => Step(-1);

    private void Step(int delta)
    {
        if (Sessions.Count < 2) return;
        var index = (Sessions.IndexOf(_active) + delta + Sessions.Count) % Sessions.Count;
        Activate(Sessions[index]);
    }

    /// <summary>
    /// Closes a tab (the active one when null), disconnecting its session. Unsaved package-editor edits are asked about
    /// first (Save / Discard / Cancel; Cancel keeps the tab). When no session is left open, the sessions list opens (as at
    /// startup, unless the preferences turn that off). A session the MUD disconnected keeps its tab, so it still counts as
    /// open.
    /// </summary>
    [RelayCommand]
    private async Task CloseSession(SessionViewModel? session)
    {
        session ??= _active;
        if (!Sessions.Contains(session)) return;
        if (session.HasUnsavedEdits && !await session.ResolveUnsavedEditsAsync()) return;
        if (!Sessions.Contains(session)) return;
        session.SaveAndFreezeLayout(); // before its view (and its floating windows) go
        var index = MainTabs.IndexOf(session); // -1: it is in a window of its own
        if (index >= 0 && MainTabs.Count == 1)
        {
            // The main window's last tab: close its session and leave an empty tab.
            var fresh = NewTab();
            Sessions.Add(fresh);
            if (ReferenceEquals(session, _active)) Activate(fresh);
            else SetMainTab(fresh);
        }
        else if (index >= 0)
        {
            // Its neighbour in the main window takes its place there.
            var next = MainTabs[index + 1 < MainTabs.Count ? index + 1 : index - 1];
            if (ReferenceEquals(session, _active)) Activate(next);
            else if (ReferenceEquals(session, _mainTab)) SetMainTab(next);
        }
        else if (ReferenceEquals(session, _active)) Activate(_mainTab); // its window closes: the main window's tab
        Sessions.Remove(session);
        session.Dispose();
        if (!_disposed && Preferences.ShowSessionsOnStartup && !Sessions.Any(s => s.HasSession)) _ = ShowSessionsAsync();
    }

    /// <summary>The session tab whose window name (or profile name) is <paramref name="name"/>, or null.</summary>
    public SessionViewModel? FindSession(string name)
    {
        var n = name.Trim();
        return Sessions.FirstOrDefault(s => s.HasSession && string.Equals(s.WindowName, n, StringComparison.OrdinalIgnoreCase))
               ?? Sessions.FirstOrDefault(s => s.HasSession && string.Equals(s.SessionName, n, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Asks the view to focus the active tab's command line.</summary>
    public void RequestInputFocus() => InputFocusRequested?.Invoke(this, EventArgs.Empty);

    internal void OnIconStateChanged() => IconStateChanged?.Invoke(this, EventArgs.Empty);

    private SessionViewModel NewTab()
    {
        var tab = new SessionViewModel(this, _nextNumber++);
        tab.Layout.IsLocked = Prefs.GetBool("LockLayout", null);
        return tab;
    }

    // ------------------------------------------------------------------ the active tab's state (forwarded)

    private static readonly string[] ForwardedProperties =
    [
        nameof(Output), nameof(Input), nameof(MacroHandler), nameof(Session), nameof(NamedWindows), nameof(HasNamedWindows),
        nameof(SelectedNamedWindow), nameof(StatusStrip), nameof(HasStatusStrip), nameof(MessageText), nameof(IsMessageVisible),
        nameof(IsLogging), nameof(LogPath), nameof(Mapper), nameof(SessionMapper), nameof(Buttons), nameof(HasButtons),
        nameof(Title), nameof(SessionName), nameof(StatusText), nameof(IsConnected), nameof(TerminalColumns), nameof(TerminalRows),
        nameof(TerminalSizeText), nameof(ConnectionText), nameof(IsFrozen), nameof(IsLuaMode), nameof(SoundsOn), nameof(Find),
        nameof(IsMapperVisible), nameof(ShowTimestamps), nameof(IsReconnectPending), nameof(IsParsing), nameof(IsVerbatim),
        nameof(IsLevelUpLit), nameof(IsFastWalkOpen),
    ];

    private void OnActivePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        OnPropertyChanged(e.PropertyName);
        if (e.PropertyName is nameof(SessionViewModel.IsConnected) or nameof(SessionViewModel.Session) or nameof(SessionViewModel.IsReconnectPending))
            NotifyCommands();
    }

    private void OnActiveMapperPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MapperViewModel.EditMode)) OnPropertyChanged(nameof(MapEditMode));
    }

    private void NotifyCommands()
    {
        ReconnectCommand.NotifyCanExecuteChanged();
        DisconnectCommand.NotifyCanExecuteChanged();
        SaveMapCommand.NotifyCanExecuteChanged();
    }

    public OutputBuffer Output => _active.Output;
    public CommandInputViewModel Input => _active.Input;
    public ProfileKeyMacroHandler MacroHandler => _active.MacroHandler;
    public IMudSession? Session => _active.Session;
    public ObservableCollection<NamedWindowViewModel> NamedWindows => _active.NamedWindows;
    public bool HasNamedWindows => _active.HasNamedWindows;

    public NamedWindowViewModel? SelectedNamedWindow
    {
        get => _active.SelectedNamedWindow;
        set => _active.SelectedNamedWindow = value;
    }

    public StatusStripViewModel StatusStrip => _active.StatusStrip;
    public bool HasStatusStrip => _active.HasStatusStrip;
    public string MessageText => _active.MessageText;
    public bool IsMessageVisible => _active.IsMessageVisible;
    public bool IsLogging => _active.IsLogging;
    public string? LogPath => _active.LogPath;
    public MapperViewModel Mapper => _active.Mapper;
    public SessionMapper? SessionMapper => _active.SessionMapper;
    public ObservableCollection<ButtonBarItemViewModel> Buttons => _active.Buttons;
    public bool HasButtons => _active.HasButtons;
    public string Title => _active.Title;
    public string SessionName => _active.SessionName;
    public FindViewModel Find => _active.Find;
    public bool IsFrozen => _active.IsFrozen;
    public bool IsLuaMode => _active.IsLuaMode;
    public bool IsParsing => _active.IsParsing;
    public bool IsVerbatim => _active.IsVerbatim;
    public bool SoundsOn => _active.SoundsOn;
    public bool MapEditMode => _active.Mapper.EditMode;
    public bool ShowTimestamps => _active.ShowTimestamps;
    public bool IsReconnectPending => _active.IsReconnectPending;

    public string StatusText
    {
        get => _active.StatusText;
        set => _active.StatusText = value;
    }

    public bool IsConnected => _active.IsConnected;

    public int TerminalColumns
    {
        get => _active.TerminalColumns;
        set => _active.TerminalColumns = value;
    }

    public int TerminalRows
    {
        get => _active.TerminalRows;
        set => _active.TerminalRows = value;
    }

    public string TerminalSizeText => _active.TerminalSizeText;
    public string ConnectionText => _active.ConnectionText;

    /// <summary>
    /// Tools › AutoMapper (⇧⌘M, the title bar's Map): the active tab's map panel is open. The last choice is also what a
    /// session without a saved layout starts with (<see cref="AppPreferences.MapperDocked"/>).
    /// </summary>
    /// <summary>The toolbar's Level Up button is lit (the active session's Level Up window is open, or a run is going).</summary>
    public bool IsLevelUpLit => _active.IsLevelUpLit;

    /// <summary>The toolbar's Fast Walk button is lit (the active session's Fast Walk window is open).</summary>
    public bool IsFastWalkOpen => _active.IsFastWalkOpen;

    public bool IsMapperVisible
    {
        get => _active.IsMapperVisible;
        set
        {
            if (value == _active.IsMapperVisible) return;
            _active.IsMapperVisible = value;
            if (Preferences.MapperDocked != value)
            {
                Preferences.MapperDocked = value;
                SavePreferences();
            }
            OnPropertyChanged();
        }
    }

    // Display settings (app-wide).

    public FontFamily OutputFont => Display.OutputFont;
    public double OutputFontSize => Display.OutputFontSize;
    public bool SplitScrollback => Display.SplitScrollback;
    public int WrapColumn => Display.WrapColumn;

    private void OnDisplayChanged(object? sender, PropertyChangedEventArgs e) => OnPropertyChanged(e.PropertyName);

    // ------------------------------------------------------------------ startup

    /// <summary>Called once the window is shown. Supports <c>--demo</c> and <c>--connect "Profile name"</c>.</summary>
    public async Task StartupAsync(IReadOnlyList<string> args)
    {
        // cMUD's StartupSound preference.
        if (SoundManager.FindFile(Prefs.Get("StartupSound", null), Prefs.Get("SoundDir", null)) is { } startup) SoundPlayer.Play(startup, 100);
        var connectIndex = args.ToList().FindIndex(a => a is "--connect" or "-c");
        if (args.Contains("--loopback"))
        {
            // The loopback world's session folder, with its map: ~/.azMUD/sessions/Loopback Town/.
            var loopback = LoopbackMud.CreateProfile();
            ConnectTo(LoopbackMud.CreateProfileWithMap(SessionScripting.ProfileDirectoryFor(
                (SessionFactory as ClientSessionFactory)?.DataDirectory ?? AppPaths.Home, loopback)));
            return;
        }
        if (args.Contains("--demo"))
        {
            ConnectTo(Library.Profiles.FirstOrDefault(SampleProfiles.IsDemo) ?? Library.Add(SampleProfiles.CreateDemo()));
            return;
        }
        if (connectIndex >= 0 && connectIndex + 1 < args.Count && Library.Find(args[connectIndex + 1]) is { } profile)
        {
            if (await ConfirmSessionAccessAsync(profile, SessionAccess.Open)) ConnectTo(profile);
            return;
        }
        if (await RestoreOpenSessionsAsync()) return; // RestoreSessions: the tabs open when azMUD last quit
        if (Preferences.ShowSessionsOnStartup) await ShowSessionsAsync();
    }

    // ------------------------------------------------------------------ sessions

    /// <summary>
    /// Opens <paramref name="profile"/>: in the active tab while it has never had a session (the welcome tab), otherwise in
    /// a new tab, which becomes the active one. Returns the tab.
    /// </summary>
    public SessionViewModel ConnectTo(Profile profile, bool connect = true)
    {
        Library.EnsurePassword(profile); // #PW, %pass, AutoLog and MXP <PASSWORD> need it; read only now, not at startup
        var tab = _active.HasSession ? NewTab() : _active;
        if (!ReferenceEquals(tab, _active))
        {
            Sessions.Insert(Sessions.IndexOf(_active) + 1, tab);
            Activate(tab);
        }
        tab.ConnectTo(profile, connect);
        NotifyCommands();
        foreach (var name in ForwardedProperties) OnPropertyChanged(name);
        return tab;
    }

    /// <summary>
    /// #SESSION: opens a saved session by name (or character name) when <paramref name="port"/> is null, else a new
    /// session to that host and port. False if no saved session has the name.
    /// </summary>
    public bool OpenSession(string hostOrSession, int? port)
    {
        var target = hostOrSession.Trim();
        if (target.Length == 0) return false;
        Profile? profile;
        if (port is null)
        {
            profile = Library.Find(target)
                      ?? Library.Profiles.FirstOrDefault(p => string.Equals(p.Character, target, StringComparison.OrdinalIgnoreCase));
            if (profile is null) return false;
            // "Prompt for password": a protected session opens once the user has authenticated.
            if (SessionProtection.IsProtected(profile, Library.EnsurePassword(profile)))
            {
                _ = OpenSessionAsync(new SessionChoice(profile));
                return true;
            }
        }
        else profile = new Profile { Name = $"{target}:{port}", Host = target, Port = port.Value };
        ConnectTo(profile);
        return true;
    }

    /// <summary>The sessions list is open.</summary>
    public bool IsSessionsListOpen { get; private set; }

    /// <summary>Shows the sessions list (once: it is not opened a second time); connecting from it closes it.</summary>
    public async Task ShowSessionsAsync()
    {
        if (IsSessionsListOpen) return;
        IsSessionsListOpen = true;
        SessionChoice? choice;
        try { choice = await Windows.ChooseSessionAsync(); }
        finally { IsSessionsListOpen = false; }
        // The list asked for the chosen session's password already; a composite's protected members are asked now.
        if (choice is not null && !_disposed) await OpenSessionAsync(choice, unlocked: choice.Profile);
    }

    /// <summary>Options › Set Up Auto-Login: detects the active session's login now (see <see cref="AutoLog"/>).</summary>
    [RelayCommand]
    private void DetectLogin() => _active.DetectLoginNow();

    [RelayCommand]
    private Task NewSession() => ShowSessionsAsync();

    [RelayCommand]
    private Task Connect() => ShowSessionsAsync();

    [RelayCommand(CanExecute = nameof(CanReconnect))]
    private void Reconnect() => _active.ReconnectCommand.Execute(null);

    private bool CanReconnect() => _active.ReconnectCommand.CanExecute(null);

    [RelayCommand(CanExecute = nameof(CanDisconnect))]
    private void Disconnect() => _active.DisconnectCommand.Execute(null);

    private bool CanDisconnect() => _active.DisconnectCommand.CanExecute(null);

    [RelayCommand]
    private async Task ImportSettings()
    {
        var path = await Windows.PickFileAsync("Import cMUD settings",
        [
            new FileFilter("cMUD packages, exports and sessions, zMUD settings", "*.pkg", "*.xml", "*.txt", "*.ini", "*.json", "*.mud"),
            new FileFilter("All files", "*"),
        ]);
        if (path is null) return;
        await ImportSettingsFileAsync(path);
    }

    /// <summary>
    /// File › Import from zMUD or cMUD… for <paramref name="path"/>: a zScript text export is offered the zMUD-source
    /// conversion (the default when it looks like zMUD's, <see cref="IImportService.DetectZMudSource"/>), and a
    /// conversion's Compatibility Report is shown when it has entries, to copy or save. Returns the outcome (null when
    /// cancelled).
    /// </summary>
    public async Task<SettingsImportOutcome?> ImportSettingsFileAsync(string path)
    {
        var zmudSource = false;
        if (Importer.DetectZMudSource(path) is { } detection)
        {
            if (await AskZMudSourceAsync(path, detection) is not { } convert) return null;
            zmudSource = convert;
        }
        var profile = _active.Session?.Profile;
        if (profile is null)
        {
            profile = Library.Add(new Profile { Name = Path.GetFileNameWithoutExtension(path) });
        }
        var outcome = await Importer.ImportSettingsAsync(path, profile, zmudSource);
        StatusText = outcome.Summary;
        Library.Save(profile);
        _active.Session?.NotifySettingsChanged(null);
        // cMUD keeps the window layout next to the package (<mud>.xly): bring it along.
        if (FindCmudLayout(path) is { } xly) ApplyCmudLayout(xly, profile);
        // cMUD runs the Compatibility Report after converting zMUD settings (KB 2843).
        if (outcome.Report is { IsEmpty: false } report)
            await Windows.ShowReportAsync(new ReportViewModel($"Compatibility Report — {Path.GetFileName(path)}", report.ToText(),
                Path.GetFileNameWithoutExtension(path) + "-compatibility.txt"));
        return outcome;
    }

    /// <summary>
    /// File › Export Settings…: the active session's settings and/or its loaded packages as a cMUD package (.pkg) or cMUD
    /// XML (<see cref="ExportSettingsViewModel"/>), so they can be taken back to cMUD.
    /// </summary>
    [RelayCommand]
    private async Task ExportSettings()
    {
        if (CreateExportSettingsViewModel() is not { } export)
        {
            StatusText = "Open a session to export its settings.";
            return;
        }
        await Windows.ShowExportSettingsAsync(export);
        if (export.ExportedPath is not null) StatusText = export.StatusText;
    }

    /// <summary>The Export Settings dialog's view model for the active session; null without one.</summary>
    public ExportSettingsViewModel? CreateExportSettingsViewModel() =>
        _active.Session?.Profile is { } profile ? new ExportSettingsViewModel(profile) : null;

    /// <summary>Converts from zMUD (true), imports as cMUD text (false) or cancels (null); the detected kind is the default.</summary>
    private async Task<bool?> AskZMudSourceAsync(string path, AzMud.Import.Text.ZMudSourceDetection detection)
    {
        if (Dialogs is not { } dialogs) return detection.IsLikely;
        var name = Path.GetFileName(path);
        var question = detection.IsLikely
            ? $"{name} looks like a zMUD settings export ({string.Join("; ", detection.Evidence.Take(3))}). Convert its zMUD syntax to cMUD's, " +
              "as cMUD does when it imports zMUD settings? A Compatibility Report lists what was converted and what to check."
            : $"{name} is a script export. If it was written for zMUD, azMUD can convert its zMUD syntax to cMUD's, as cMUD does when it " +
              "imports zMUD settings, and list what to check in a Compatibility Report.";
        var answer = await dialogs.YesNoAsync(question,
        [
            new AzMud.Core.Scripting.DialogButton("Convert from zMUD", IsDefault: detection.IsLikely),
            new AzMud.Core.Scripting.DialogButton("Import as cMUD", IsDefault: !detection.IsLikely),
            new AzMud.Core.Scripting.DialogButton("Cancel"),
        ]);
        return answer switch
        {
            0 => true,
            1 => false,
            2 => null,
            _ => null, // closed
        };
    }

    /// <summary>File › Import cMUD Layout…: a cMUD session's docking layout (.xly) for the active tab.</summary>
    [RelayCommand]
    private async Task ImportCmudLayout()
    {
        var path = await Windows.PickFileAsync("Import cMUD layout", [new FileFilter("cMUD layouts", "*.xly"), new FileFilter("All files", "*")]);
        if (path is not null) ApplyCmudLayout(path, _active.Session?.Profile);
    }

    /// <summary>
    /// Applies a cMUD .xly layout: to the active tab when it shows <paramref name="profile"/>'s session (or has none),
    /// else saved as that session's layout for its next connect. False when the file is not a layout.
    /// </summary>
    public bool ApplyCmudLayout(string path, Profile? profile)
    {
        var state = CmudLayoutImport.Read(path, profile?.Name ?? _active.SessionName);
        if (state is null)
        {
            StatusText = $"{Path.GetFileName(path)} is not a cMUD layout azMUD can read.";
            return false;
        }
        if (profile is null || ReferenceEquals(_active.Session?.Profile, profile))
        {
            _active.Layout.Restore(state, mapOpen: _active.IsMapperVisible);
            _active.SaveLayout(force: true);
        }
        else Layouts.Save(profile, state);
        StatusText = $"Window layout imported from {Path.GetFileName(path)}.";
        return true;
    }

    /// <summary>The .xly next to an imported cMUD file: the same name, else the only one in the folder.</summary>
    internal static string? FindCmudLayout(string importedPath)
    {
        try
        {
            var folder = Directory.Exists(importedPath) ? importedPath : Path.GetDirectoryName(importedPath);
            if (folder is null || !Directory.Exists(folder)) return null;
            var same = Path.ChangeExtension(importedPath, ".xly");
            if (!Directory.Exists(importedPath) && File.Exists(same)) return same;
            var all = Directory.GetFiles(folder, "*.xly");
            return all.Length == 1 ? all[0] : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    [RelayCommand]
    private Task ImportMap() => _active.ImportMapCommand.ExecuteAsync(null);

    [RelayCommand]
    private Task OpenMap() => _active.OpenMapCommand.ExecuteAsync(null);

    /// <summary>Opens a map file for the active session (or standalone without one) and makes it the profile's map.</summary>
    public Task<bool> OpenMapFileAsync(string path) => _active.OpenMapFileAsync(path);

    [RelayCommand]
    private Task NewMap() => _active.NewMapCommand.ExecuteAsync(null);

    [RelayCommand(CanExecute = nameof(CanSaveMap))]
    private void SaveMap() => _active.SaveMapCommand.Execute(null);

    private bool CanSaveMap() => _active.SaveMapCommand.CanExecute(null);

    /// <summary>Tools › Map › Export Map Image…: the active tab's shown zone and level as a PNG image.</summary>
    [RelayCommand]
    private Task ExportMapImage() => _active.Mapper.ExportImageCommand.ExecuteAsync(null);

    [RelayCommand]
    private void ToggleMapperPanel() => IsMapperVisible = !IsMapperVisible;

    /// <summary>Tools › Map › Mapper Window (⌥⌘M): the active tab's map in its own window.</summary>
    [RelayCommand]
    private void FloatMapper() => _active.FloatMapperCommand.Execute(null);

    /// <summary>The active tab's map floats in a window that stays on top (Tools › Map › Stay on Top).</summary>
    public bool IsMapStayOnTop => _active.Layout.IsStayOnTop(_active.Layout.Map);

    /// <summary>Tools › Map › Stay on Top: the active tab's map window stays above azMUD's other windows (a docked map floats first).</summary>
    [RelayCommand]
    private void ToggleMapStayOnTop() => _active.ToggleMapStayOnTopCommand.Execute(null);

    /// <summary>Tools › Map › Dock at Top: the active tab's map docked above the output.</summary>
    [RelayCommand]
    private void DockMapAtTop() => _active.DockMapAtTopCommand.Execute(null);

    /// <summary>Layout › Panels: opens or closes one of the active tab's tools (by <see cref="ToolIds"/> id).</summary>
    [RelayCommand]
    private void TogglePanel(string? id)
    {
        if (id is not null && _active.Layout.FindTool(id) is { } tool) _active.Layout.Toggle(tool);
        if (id == ToolIds.Map && Preferences.MapperDocked != _active.IsMapperVisible)
        {
            Preferences.MapperDocked = _active.IsMapperVisible;
            SavePreferences();
        }
    }

    /// <summary>Floats a tool of the active tab, or docks it again when it floats (Layout › Panels › Float/Dock).</summary>
    [RelayCommand]
    private void ToggleFloatPanel(string? id)
    {
        if (id is null || _active.Layout.FindTool(id) is not { } tool) return;
        if (_active.Layout.IsFloating(tool)) _active.Layout.DockBack(tool);
        else _active.Layout.Float(tool);
    }

    /// <summary>Layout › Dock Floating Panels.</summary>
    [RelayCommand]
    private void DockAllPanels() => _active.Layout.DockAll();

    /// <summary>Layout › Reset Layout: the active tab's default layout.</summary>
    [RelayCommand]
    private void ResetLayout() => _active.ResetLayoutCommand.Execute(null);

    /// <summary>Actions › Make Trigger…: a trigger from the output's selection (the pattern wizard, filled in).</summary>
    [RelayCommand]
    private void MakeTrigger() => _active.MakeTriggerCommand.Execute(null);

    /// <summary>Actions › Make Alias…: an alias from the command line's text or the selection.</summary>
    [RelayCommand]
    private void MakeAlias() => _active.MakeAliasCommand.Execute(null);

    /// <summary>Actions › Define Macro Key…: press a key, type its command.</summary>
    [RelayCommand]
    private Task DefineMacro() => _active.DefineMacro();

    /// <summary>Actions › Record Path: starts recording the directions walked, or saves them as a path.</summary>
    [RelayCommand]
    private Task RecordPath() => _active.RecordPath();

    /// <summary>Layout › Save Layout As…: the active tab's layout under a name, for its session.</summary>
    [RelayCommand]
    private Task SaveLayoutAs() => _active.SaveLayoutAs();

    /// <summary>Layout › Load Layout…: one of the active session's layouts, the default one or azMUD's.</summary>
    [RelayCommand]
    private Task LoadLayout() => _active.LoadLayout();

    /// <summary>Layout › Save Layout as Default: the active tab's layout for sessions without one of their own.</summary>
    [RelayCommand]
    private void SaveDefaultLayout() => _active.SaveDefaultLayout();

    /// <summary>The main window is closing: every tab saves its layout before the floating windows close.</summary>
    public void PrepareForShutdown()
    {
        RecordOpenSessions();
        foreach (var session in Sessions) session.SaveAndFreezeLayout();
    }

    [RelayCommand]
    private void ToggleMapEditMode() => _active.Mapper.ToggleEditModeCommand.Execute(null);

    /// <summary>Options › Map Preferences…: the active session's Map Preferences (its map's and its own mapper preferences).</summary>
    [RelayCommand]
    private Task ShowMapperPreferences() => _active.Mapper.ShowMapPreferencesAsync(null);

    /// <summary>Quit: unsaved package-editor edits are asked about first (Cancel keeps azMUD running).</summary>
    [RelayCommand]
    private async Task Quit()
    {
        if (!await ResolveUnsavedEditsAsync()) return;
        QuitConfirmed = true;
        Windows.Quit();
    }

    /// <summary>Some tab's package editor has unsaved edits.</summary>
    public bool HasUnsavedEdits => Sessions.Any(s => s.HasUnsavedEdits);

    /// <summary>The unsaved edits were resolved for quitting: closing the window no longer asks.</summary>
    public bool QuitConfirmed { get; set; }

    /// <summary>
    /// Before quitting: every tab whose package editor has unsaved edits is shown and asks Save / Discard / Cancel. False
    /// when one was cancelled (azMUD keeps running).
    /// </summary>
    public async Task<bool> ResolveUnsavedEditsAsync()
    {
        foreach (var session in Sessions.ToList())
        {
            if (!session.HasUnsavedEdits) continue;
            Activate(session);
            if (!await session.ResolveUnsavedEditsAsync(quitting: true)) return false;
        }
        return true;
    }

    [RelayCommand]
    private void ShowMapper() => _active.ShowMapperCommand.Execute(null);

    [RelayCommand]
    private Task ShowSettingsEditor() => _active.ShowSettingsEditor();

    [RelayCommand]
    private Task ShowPreferences() => ShowPreferencesAsync(null, sessionScope: false);

    /// <summary>
    /// The Preferences window, at <paramref name="page"/> (a category, or "Category/Page") when given, editing the active
    /// session's values when <paramref name="sessionScope"/> and a session is open (else "All sessions"). Values change
    /// only on OK or Apply.
    /// </summary>
    public async Task<PreferencesViewModel> ShowPreferencesAsync(string? page, bool sessionScope, SessionViewModel? tab = null)
    {
        var vm = CreatePreferencesViewModel(page, sessionScope, tab);
        await Windows.ShowPreferencesAsync(vm);
        return vm;
    }

    /// <summary>
    /// The Preferences window's view model for a tab's session (the active tab by default; see
    /// <see cref="ShowPreferencesAsync"/>).
    /// </summary>
    public PreferencesViewModel CreatePreferencesViewModel(string? page = null, bool sessionScope = false, SessionViewModel? tab = null)
    {
        var context = CreatePreferencesContext(tab ?? _active);
        return new PreferencesViewModel(context, page, sessionScope && context.Session is not null);
    }

    /// <summary>
    /// What the Preferences window and Map Preferences edit for a tab: the registry, and the tab's session (if one is
    /// open), with its suggestions; the Preferences window's Mapper page opens the tab's Map Preferences.
    /// </summary>
    public PreferencesContext CreatePreferencesContext(SessionViewModel tab)
    {
        var profile = tab.Session?.Profile;
        return new PreferencesContext(Prefs, profile, profile is null ? null : tab.WindowName is { Length: > 0 } w ? w : profile.Name)
        {
            Suggestions = tab.PreferenceSuggestions(),
            FontFamilies = () => FontManager.Current.SystemFonts.Select(f => f.Name).Distinct().Order(StringComparer.OrdinalIgnoreCase).ToList(),
            OpenUri = Windows.OpenUri,
            OpenMapPreferences = page => tab.Mapper.ShowMapPreferencesAsync(page),
            FeatureAvailable = feature => feature == AzMud.App.Preferences.PreferenceCatalog.ClaudeFeature && Claude.IsAvailable,
            PickAppIcon = Windows.PickAppIconAsync,
        };
    }

    [RelayCommand]
    private void ClearOutput() => _active.ClearOutputCommand.Execute(null);

    [RelayCommand]
    private void IncreaseFontSize() => ChangeFontSize(+1);

    [RelayCommand]
    private void DecreaseFontSize() => ChangeFontSize(-1);

    [RelayCommand]
    private void ResetFontSize() => ChangeFontSize(0);

    [RelayCommand]
    private void ToggleSplitScrollback() => Prefs.Set("SplitScroll", null, PreferenceValues.Bool(!Preferences.SplitScrollback));

    [RelayCommand]
    private void OpenLink(string? link) => _active.OpenLinkCommand.Execute(link);

    [RelayCommand]
    private void DismissMessage() => _active.DismissMessageCommand.Execute(null);

    [RelayCommand]
    private Task ToggleLog() => _active.ToggleLogCommand.ExecuteAsync(null);

    [RelayCommand]
    private Task SaveScrollback() => _active.SaveScrollbackCommand.ExecuteAsync(null);

    [RelayCommand]
    private void OpenFind() => _active.Find.Open();

    [RelayCommand]
    private void FindNext() => _active.Find.Next();

    [RelayCommand]
    private void FindPrevious() => _active.Find.Previous();

    [RelayCommand]
    private void ToggleFreeze() => _active.ToggleFreezeCommand.Execute(null);

    [RelayCommand]
    private void ToggleLuaMode() => _active.ToggleLuaModeCommand.Execute(null);

    [RelayCommand]
    private void ToggleSounds() => _active.ToggleSoundsCommand.Execute(null);

    /// <summary>View › Timestamps: the active session's timestamp column.</summary>
    [RelayCommand]
    private void ToggleTimestamps() => _active.ToggleTimestampsCommand.Execute(null);

    [RelayCommand]
    private void ShowDebugger() => _active.ShowDebugger(true);

    /// <summary>The updater (set by the app at start-up; null in tests and automated runs).</summary>
    public AzMud.App.Updates.AppUpdater? Updater { get; set; }

    /// <summary>Help › Check for Updates…: checks now; a newer release is shown with what's new, else it says what it found.</summary>
    [RelayCommand]
    private async Task CheckForUpdates()
    {
        if (Updater is not { } updater)
        {
            await Windows.ShowMessageAsync("Check for Updates", "This copy of azMUD does not update itself.");
            return;
        }
        await updater.CheckAsync(manual: true);
        // A newer release shows its own window (what's new, Update Now or Later): nothing more to say here.
        if (updater.State == AzMud.App.Updates.UpdateState.Available) return;
        await Windows.ShowMessageAsync("Check for Updates", updater.StatusText);
    }

    /// <summary>The PNP updates (set by the app at start-up; null in tests and automated runs).</summary>
    internal AzMud.Mobile.Views.PnpUpdateFlow? PnpUpdates { get; set; }

    /// <summary>Help › Check for PNP Updates…: a newer PNP for DSLMUD is shown in its own window, else it says what it found.</summary>
    [RelayCommand]
    private void CheckForPnpUpdates() => PnpUpdates?.Check(asked: true);

    [RelayCommand]
    private Task About() => Windows.ShowMessageAsync("About azMUD",
        $"azMUD {AppInfo.DisplayVersion}\n\nA modern, cross-platform successor to zMUD and cMUD.\n\n"
        + $"Preview build. Built with .NET {Environment.Version.ToString(3)} and Avalonia.");

    /// <summary>Help › Commands and Functions (F1): the in-app zScript reference, at the command line's word as cMUD's F1 is.</summary>
    [RelayCommand]
    private void OpenHelp() => _active.ShowHelpForCommandLine();

    /// <summary>
    /// Tools › Check Scripts: the Syntax and Compatibility Report of the active session's settings and packages (every
    /// setting with a syntax error or zMUD-only syntax; click one to open it in the package editor).
    /// </summary>
    [RelayCommand]
    private void CheckScripts()
    {
        if (_active.CreateScriptCheck() is not { } report)
        {
            StatusText = "Open a session to check its scripts.";
            return;
        }
        Windows.ShowScriptCheck(report);
        StatusText = report.Summary;
    }

    /// <summary>Options › Parse (Ctrl+R): the active session's command line parsed as script or sent as typed.</summary>
    [RelayCommand]
    private void ToggleParsing() => _active.ToggleParsing();

    /// <summary>#HELP [topic]: the command reference on a topic (the online knowledge base when it has none).</summary>
    public bool ShowHelp(string? topic)
    {
        _help ??= new HelpViewModel(HelpLibrary.Default, Windows.OpenUri);
        if (HelpLibrary.Default.Topics.Count == 0)
        {
            Windows.OpenUri(HelpLibrary.OnlineUri(topic));
            return true;
        }
        _help.Show(topic);
        Windows.ShowHelp(_help);
        return true;
    }

    /// <summary>The help window's view model, once shown.</summary>
    public HelpViewModel? Help => _help;

    // ------------------------------------------------------------------ the forwarded session API (tests, the tour)

    /// <summary>ESC: stops every running script of the active session.</summary>
    public void AbortScripts() => _active.AbortScripts();

    public void WindowText(string window, StyledLine? line) => _active.WindowText(window, line);

    public NamedWindowViewModel? FindNamedWindow(string name) => _active.FindNamedWindow(name);

    public void CloseNamedWindow(string name) => _active.CloseNamedWindow(name);

    public void ShowMessage(string text, TimeSpan duration) => _active.ShowMessage(text, duration);

    public void OpenUrl(string url) => _active.OpenUrl(url);

    public bool ExecuteUiCommand(string command) => _active.ExecuteUiCommand(command);

    public void SaveProfile() => _active.SaveProfile();

    public bool StartLog(string? path, bool append = true) => _active.StartLog(path, append);

    public void StopLog() => _active.StopLog();

    public void RefreshStatusStrip() => _active.RefreshStatusStrip();

    // ------------------------------------------------------------------ flush diagnostics

    /// <summary>How long one flush may run before yielding the UI thread (input and rendering go first).</summary>
    internal static TimeSpan FlushTimeSlice { get; set; } = TimeSpan.FromMilliseconds(8);

    /// <summary>Longest flush so far, in milliseconds (diagnostics for the flood measurements).</summary>
    internal static double LongestFlushMs { get; set; }

    // ------------------------------------------------------------------ preferences

    /// <summary>View › Bigger/Smaller/Actual Size Text: the application-wide output font size.</summary>
    private void ChangeFontSize(int delta)
    {
        var size = delta == 0 ? PlatformInfo.DefaultFontSize : Math.Clamp(Prefs.GetDouble("OutputFontSize", null) + delta, 6, 48);
        Prefs.Set("OutputFontSize", null, PreferenceValues.Number(size));
    }

    /// <summary>The application-wide display preferences: the theme and the shared display settings (named windows, sessions without their own).</summary>
    private void ApplyDisplayPreferences()
    {
        // Dark, Light, Follow the System, or one of the named themes (Tavern, Midnight…), applied live.
        if (Avalonia.Application.Current is { } app) AzMud.App.Themes.DesktopThemes.Apply(app, Prefs.Get("ThemeName", null));
        Display.OutputFont = new FontFamily(Prefs.Get("OutputFontName", null));
        Display.OutputFontSize = Prefs.GetDouble("OutputFontSize", null);
        Display.SplitScrollback = Prefs.GetBool("SplitScroll", null);
        Display.WrapColumn = Prefs.GetBool("AutoWrap", null) ? 0 : Prefs.GetInt("WrapCol", null);
        Display.LineSpacing = Prefs.GetInt("VerticalAdjust", null);
        Display.WrapIndent = Prefs.GetInt("WrapIndent", null);
        Display.UnderlineLinks = Prefs.GetBool("MXPUnderline", null);
        Display.AutoCopySelection = Prefs.GetBool("AutoCopySelection", null);
        // The package editor's colours (cMUD's stx IDs).
        AzMud.App.Controls.ScriptHighlighting.Apply(AzMud.App.Controls.ScriptHighlighting.PreferenceIds.ToDictionary(id => id, id => Prefs.Get(id, null)));
        // cMUD's editor font (the Text Editor style): every script editor's.
        AzMud.App.Controls.ScriptEditorFont.Apply(Prefs.Get("EditorFontName", null), Prefs.GetInt("EditorFontSize", null));
    }

    /// <summary>Preferences changed (the Preferences window, %pref, a menu): every consumer applies them.</summary>
    private void OnPreferencesChanged(object? sender, PreferencesChangedEventArgs e)
    {
        if (e.Profile is null) ApplyDisplayPreferences();
        if (e.Profile is null) ApplyLayoutPreferences();
        if (e.Profile is null) MacrosChangedForPreferences();
        if (e.Profile is null) ApplyKeychainPreference();
        if (e.Profile is null && (e.Targets & PreferenceTarget.CommandLine) != 0) ApplyClockPreferences();
        foreach (var session in Sessions) session.OnPreferencesChanged(e);
        if (e.Profile is null && (e.Targets & PreferenceTarget.App) != 0) OnActivityChanged(); // Activity: the icon and the Dock badge
    }

    /// <summary>The clock and column number follow their preferences; the clock's timer runs only while it is shown.</summary>
    private void ApplyClockPreferences()
    {
        Clock.IsVisible = Prefs.GetBool("Clock", null);
        Clock.TwentyFourHour = Prefs.GetBool("TwentyFourhr", null);
        Clock.ShowColumn = Prefs.GetBool("ColumnNum", null);
        Clock.Update(Time.GetLocalNow());
        if (Clock.IsVisible && !_disposed) _clockTimer.Start();
        else _clockTimer.Stop();
    }

    internal void SavePreferences()
    {
        try { _preferencesStore.Save(Preferences); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { StatusText = $"Could not save preferences: {ex.Message}"; }
    }

    public void Dispose()
    {
        if (_disposed) return;
        RecordOpenSessions();
        _disposed = true;
        _clockTimer.Stop();
        foreach (var session in Sessions.ToList()) session.Dispose();
        Library.Flush(); // what scripts changed since the last background save
    }
}
