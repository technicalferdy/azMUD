using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using AzMud.App.Docking;
using AzMud.App.Input;
using AzMud.App.Mapping;
using AzMud.App.Output;
using AzMud.App.Services;
using AzMud.App.Session;
using AzMud.Client;
using AzMud.Client.Logging;
using AzMud.Core.Model;
using AzMud.Core.Text;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AzMud.App.ViewModels;

/// <summary>
/// One session tab of the main window: its output buffer and command line, the <see cref="IMudSession"/> it shows
/// (marshalling the session's events to the UI thread in order, batching output lines), its named windows, status
/// strip, button bar, mapper, find bar, debugger and script UI state (<see cref="SessionUi"/>).
/// </summary>
/// <remarks>
/// A tab starts empty (the welcome text) and is used for the first session connected in it; the shell
/// (<see cref="MainWindowViewModel"/>) opens further sessions in new tabs. Closing the tab disconnects the session.
/// </remarks>
public sealed partial class SessionViewModel : ViewModelBase, IDisposable
{
    internal static readonly TextStyle DefaultLocalStyle = new(new RgbColor(0x4F, 0x9D, 0xDE), RgbColor.Default);
    private static readonly TextStyle LocalErrorStyle = new(new RgbColor(0xE0, 0x5A, 0x5A), RgbColor.Default);

    private readonly ConcurrentQueue<SessionEvent> _events = new();
    private int _flushScheduled;
    private List<StyledLine>? _flushBatch;
    private readonly Lock _changedVariablesGate = new();
    private List<Variable>? _changedVariables; // guarded by _changedVariablesGate
    private IMudSession? _session;
    private SettingsEditorViewModel? _editor;
    private SessionMapper? _sessionMapper;
    private bool _ownsSessionMapper;
    private CancellationTokenSource? _nawsDebounce;
    private ClientSession? _scriptedClient;
    private bool _statusRefreshQueued;
    private readonly DispatcherTimer _statusTimer;
    private CancellationTokenSource? _messageHide;
    private bool _disposed;

    public SessionViewModel(MainWindowViewModel shell, int number)
    {
        Shell = shell;
        Number = number;
        var preferences = shell.Preferences;
        Output = new OutputBuffer(preferences.ScrollbackLines);
        Input = new CommandInputViewModel(SubmitInput, preferences.HistorySize) { ProfileSource = () => _session?.Profile };
        Input.ShowEditor = text => _ = OpenCommandEditorAsync(text); // Ctrl+Shift+Enter
        MacroHandler = new ProfileKeyMacroHandler(() => _session, () => Shell.Preferences.KeypadNavigation, Input);
        NamedWindows.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasNamedWindows));
        StatusStrip.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(StatusStripViewModel.HasContent)) OnPropertyChanged(nameof(HasStatusStrip));
        };
        InitStatusBar();
        // Fallback refresh of the gauges and status items (variables normally trigger a refresh themselves).
        _statusTimer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => RefreshStatusStrip());
        Mapper = new MapperViewModel(shell.Windows.ShowRoomProperties)
        {
            OpenMapCommand = OpenMapCommand,
            NewMapCommand = NewMapCommand,
            Dialogs = shell.Windows as IMapperDialogs,
        };
        Mapper.SessionPreferences = () => Shell.CreatePreferencesContext(this); // Map Preferences edits this session's mapper options
        Mapper.EditSetting = EditSetting; // Edit Room Script, Zone Script
        Mapper.PickSaveFile = shell.Windows.PickSaveFileAsync;
        Mapper.PrintHtml = shell.Windows.PrintHtmlAsync; // File › Print in the map panel
        // The map panel's menu bar (File › Exit, Help, Config's files and clipboard, Save config).
        Mapper.PickFile = shell.Windows.PickFileAsync;
        Mapper.CloseWindow = () => IsMapperVisible = false;
        Mapper.ShowHelp = topic => Shell.ShowHelp(topic);
        Mapper.Clipboard = () => Shell.Clipboard;
        Mapper.SaveProfile = () =>
        {
            if (_sessionMapper is { } mapper) SaveMapperProfile(mapper);
        };
        Mapper.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MapperViewModel.ActionText) && Mapper.ActionText.Length > 0) StatusText = Mapper.ActionText;
        };
        Find = new FindViewModel(Output);
        Debugger = new DebuggerViewModel(this);
        Layout = new SessionLayout(this);
        Layout.Changed += (_, _) =>
        {
            OnPropertyChanged(nameof(IsMapperVisible));
            Mapper.IsStayOnTop = Layout.IsStayOnTop(Layout.Map);
        };
        Mapper.StayOnTopToggled = ToggleMapStayOnTop;
        Mapper.ShowRoomPane = ShowRoomPane;
        // The trackers of Set current location / Select tracking location: the other sessions on the same map.
        Mapper.SessionMappers = () => Shell.Sessions.Select(s => s.SessionMapper).OfType<SessionMapper>();
        // Map Preferences › Track session window changes: the map follows the active session on a shared map.
        Mapper.ActiveSessionMapper = () => Shell.Active.SessionMapper;
        Shell.ActiveSessionChanged += OnShellActiveSessionChanged;
        LocalStyle = DefaultLocalStyle;
        SubscribeDisplay();
        Input.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(CommandInputViewModel.Watermark)) OnPropertyChanged(nameof(InputWatermark));
        };
        ApplyPreferences();
        WriteWelcome();
    }

    /// <summary>The main window (sessions list, preferences, services).</summary>
    public MainWindowViewModel Shell { get; }

    /// <summary>This tab's unique number (<c>%sessionnum</c>, <c>%windowid</c>): 1 for the first tab opened, then 2...</summary>
    public int Number { get; }

    /// <summary>App-wide display settings (fonts, split scrollback, the docked mapper), for bindings.</summary>
    public DisplaySettings Display => Shell.Display;

    public OutputBuffer Output { get; }

    public CommandInputViewModel Input { get; }

    public ProfileKeyMacroHandler MacroHandler { get; }

    public IMudSession? Session => _session;

    /// <summary>The session's client (null for the demo session and an empty tab).</summary>
    public ClientMudSession? Client => _session as ClientMudSession;

    /// <summary>Find in scrollback (⌘F).</summary>
    public FindViewModel Find { get; }

    /// <summary>The script debugger's messages (#DEBUG, #WATCH, errors, trigger traces).</summary>
    public DebuggerViewModel Debugger { get; }

    /// <summary>Dialogs for scripts (#PROMPT, #PICK, #YESNO); null when there is no UI to show them.</summary>
    public IScriptDialogService? Dialogs => Shell.Dialogs;

    /// <summary>
    /// The tab's dock layout: the output in the middle and the map, named windows, status strip, button bar and debugger
    /// around it (docked, tabbed, floating or pinned). Saved per session and restored on connect.
    /// </summary>
    public SessionLayout Layout { get; }

    /// <summary>Tools › AutoMapper: the map panel is open (docked, floating or pinned).</summary>
    public bool IsMapperVisible
    {
        get => Layout.IsOpen(Layout.Map);
        set
        {
            if (value == IsMapperVisible) return;
            if (value) Layout.Show(Layout.Map);
            else Layout.Close(Layout.Map);
        }
    }

    /// <summary>Named output windows (#WIN, #CAPTURE, MXP &lt;DEST&gt;), each a tool of <see cref="Layout"/>.</summary>
    public ObservableCollection<NamedWindowViewModel> NamedWindows { get; } = [];

    /// <summary>Some named window is shown (not auto-hidden).</summary>
    public bool HasNamedWindows => NamedWindows.Any(w => !w.IsHidden);

    [ObservableProperty] public partial NamedWindowViewModel? SelectedNamedWindow { get; set; }

    /// <summary>Gauges and status-bar items (#GAUGE, #STATUS) under the output.</summary>
    public StatusStripViewModel StatusStrip { get; } = new();

    public bool HasStatusStrip => StatusStrip.HasContent;

    /// <summary>The #MESSAGE popup text (shown while <see cref="IsMessageVisible"/>).</summary>
    [ObservableProperty] public partial string MessageText { get; set; } = "";

    [ObservableProperty] public partial bool IsMessageVisible { get; set; }

    /// <summary>The session is being logged (File › Log, #LOG).</summary>
    [ObservableProperty] public partial bool IsLogging { get; set; }

    /// <summary>The file being logged to.</summary>
    public string? LogPath { get; private set; }

    /// <summary>This session's mapper panel (the Map tool of <see cref="Layout"/>, docked or floating).</summary>
    public MapperViewModel Mapper { get; }

    /// <summary>The session's mapper (or a standalone one for a map opened without a client session).</summary>
    public SessionMapper? SessionMapper => _sessionMapper;

    public ObservableCollection<ButtonBarItemViewModel> Buttons { get; } = [];

    /// <summary>Some button bar has buttons (or gauges).</summary>
    public bool HasButtons => ButtonBars.Any(b => b.HasButtons);

    /// <summary>The tab is the one shown (set by the shell).</summary>
    [ObservableProperty] public partial bool IsActive { get; set; }

    [ObservableProperty] public partial string Title { get; set; } = "azMUD";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TabCaption))]
    public partial string SessionName { get; set; } = "No session";

    /// <summary>
    /// The window name scripts use (<c>name:command</c>, <c>#EXECWIN</c>, <c>%window</c>): the profile name, or the name
    /// set by <c>#NAME</c>.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TabCaption))]
    public partial string WindowName { get; set; } = "";

    /// <summary>The tab header: the window name (with the profile name when #NAME renamed it).</summary>
    public string TabCaption => WindowName.Length == 0 ? SessionName
        : string.Equals(WindowName, SessionName, StringComparison.OrdinalIgnoreCase) ? WindowName : $"{WindowName} ({SessionName})";

    [ObservableProperty] public partial string StatusText { get; set; } = "Not connected";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ConnectionText))]
    [NotifyCanExecuteChangedFor(nameof(DisconnectCommand), nameof(ReconnectCommand))]
    public partial bool IsConnected { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TerminalSizeText))]
    public partial int TerminalColumns { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TerminalSizeText))]
    public partial int TerminalRows { get; set; }

    public string TerminalSizeText => TerminalColumns > 0 ? $"{TerminalColumns}×{TerminalRows}" : "";

    public string ConnectionText => IsConnected
        ? $"Connected — {_session?.Profile.Host}:{_session?.Profile.Port}"
        : _session is null ? "No session" : "Disconnected";

    /// <summary>#MAKEWINDOW name redirect: MUD output goes to this named window instead of the main output (null: main).</summary>
    public string? RedirectWindow { get; set; }

    /// <summary>A session was opened in this tab (an empty tab can still be reused).</summary>
    public bool HasSession => _session is not null;

    // ------------------------------------------------------------------ commands

    /// <summary>Reconnect: while connected too (the connection is dropped and made again), as in cMUD.</summary>
    private bool CanReconnect() => _session is not null;

    [RelayCommand(CanExecute = nameof(CanReconnect))]
    private void Reconnect()
    {
        if (_session is null) return;
        _reconnect?.Cancel(); // a countdown in progress: this is its try, now
        LocalLine(IsConnected
            ? $"Dropping the connection and reconnecting to {_session.Profile.Host}:{_session.Profile.Port}…"
            : $"Reconnecting to {_session.Profile.Host}:{_session.Profile.Port}…");
        BeginConnecting();
        _session.Connect(_session.Profile.Host, _session.Profile.Port);
    }

    /// <summary>Disconnect: also stops an automatic reconnect that is counting down.</summary>
    private bool CanDisconnect() => IsConnected || IsReconnectPending;

    [RelayCommand(CanExecute = nameof(CanDisconnect))]
    private void Disconnect()
    {
        _reconnect?.Cancel();
        if (IsConnected) _session?.Disconnect();
    }

    private static readonly FileFilter[] MapFilters =
    [
        new FileFilter("cMUD maps", "*.dbm"),
        new FileFilter("All files", "*"),
    ];

    /// <summary>
    /// Tools › Map › Import Map: asks whether to copy the map into the session folder (the default, so the original cMUD map is
    /// never written) or to use the original file in place, then opens it for the session.
    /// </summary>
    [RelayCommand]
    private async Task ImportMap()
    {
        var path = await Shell.Windows.PickFileAsync("Import cMUD map", MapFilters);
        if (path is null) return;
        if (_session?.Profile is not { } profile)
        {
            StatusText = "Open a session before importing a map.";
            return;
        }
        if (await AskMapPlacementAsync(path) is not { } inPlace) return;
        if (_sessionMapper is { } mapper && ReferenceEquals(mapper.Profile, profile))
        {
            if (await mapper.ImportAsync(path, inPlace) is null) return;
            SaveMapperProfile(mapper);
            if (!IsMapperVisible) ShowMapper();
            return;
        }
        StatusText = await Shell.Importer.ImportMapAsync(path, profile, inPlace);
        Shell.Library.Save(profile);
    }

    /// <summary>Import Map's question: false = copy into the session folder (the default), true = in place, null = cancel.</summary>
    internal async Task<bool?> AskMapPlacementAsync(string path)
    {
        if (Dialogs is not { } dialogs) return false;
        var answer = await dialogs.YesNoAsync(
            $"Copy {Path.GetFileName(path)} into this session's folder? azMUD then saves its changes to the copy, and the original " +
            "(for example cMUD's own map) is not changed. Use the original file only if you want azMUD to write to it, for " +
            "example to share one map between sessions.",
            [new AzMud.Core.Scripting.DialogButton("Copy into Session", IsDefault: true), new AzMud.Core.Scripting.DialogButton("Use Original File"), new AzMud.Core.Scripting.DialogButton("Cancel")]);
        return answer switch
        {
            1 => true,
            2 => null,
            _ => false, // the default, also when the dialog is dismissed
        };
    }

    [RelayCommand]
    private async Task OpenMap()
    {
        var path = await Shell.Windows.PickFileAsync("Open map", MapFilters);
        if (path is not null) await OpenMapFileAsync(path);
    }

    /// <summary>Opens a map file for this session (or standalone without one) and makes it the profile's map.</summary>
    public async Task<bool> OpenMapFileAsync(string path)
    {
        var mapper = EnsureSessionMapper();
        if (!await mapper.OpenAsync(path)) return false;
        SaveMapperProfile(mapper);
        if (!IsMapperVisible) ShowMapper();
        return true;
    }

    /// <summary>Tools › Map › New Map: a new map in the session folder (<c>map.dbm</c>); without a session, asks where to save it.</summary>
    [RelayCommand]
    private async Task NewMap()
    {
        var mapper = EnsureSessionMapper();
        if (mapper.SessionDirectory is not null)
        {
            if (mapper.CreateNewInSession() is null) return;
            SaveMapperProfile(mapper);
            if (!IsMapperVisible) ShowMapper();
            return;
        }
        var name = string.Join("_", mapper.Profile.Name.Split(Path.GetInvalidFileNameChars(), StringSplitOptions.RemoveEmptyEntries));
        var path = await Shell.Windows.PickSaveFileAsync("New map", (name.Length > 0 ? name : "map") + ".dbm", MapFilters);
        if (path is null) return;
        if (!path.EndsWith(".dbm", StringComparison.OrdinalIgnoreCase)) path += ".dbm";
        if (!mapper.CreateNew(path)) return;
        SaveMapperProfile(mapper);
        if (!IsMapperVisible) ShowMapper();
    }

    private bool CanSaveMap() => _sessionMapper?.Map is not null;

    [RelayCommand(CanExecute = nameof(CanSaveMap))]
    private void SaveMap()
    {
        if (_sessionMapper?.Map is null)
        {
            StatusText = "No map is open.";
            return;
        }
        if (_sessionMapper.Save()) StatusText = $"Map saved ({Path.GetFileName(_sessionMapper.Map.Database.FilePath)}).";
    }

    /// <summary>Opens the map panel (where it was, or docked at the right) and selects it.</summary>
    [RelayCommand]
    private void ShowMapper() => Layout.Show(Layout.Map);

    /// <summary>Tools › Map › Mapper Window: the map in its own window (it can be docked again).</summary>
    [RelayCommand]
    private void FloatMapper() => Layout.Float(Layout.Map);

    /// <summary>
    /// Tools › Map › Stay on Top, the map's View › Stay on Top: the map's window stays above azMUD's other windows (a docked map
    /// floats first), or stops.
    /// </summary>
    [RelayCommand]
    private void ToggleMapStayOnTop() => Layout.ToggleStayOnTop(Layout.Map);

    /// <summary>Tools › Map › Dock at Top: the map docked above the output.</summary>
    [RelayCommand]
    private void DockMapAtTop() => Layout.DockAt(Layout.Map, DockIds.Top);

    /// <summary>Layout › Reset Layout.</summary>
    [RelayCommand]
    private void ResetLayout() => Layout.Reset();

    /// <summary>Opens the settings editor on this session's profile (the sessions list first when there is none).</summary>
    [RelayCommand]
    public async Task ShowSettingsEditor()
    {
        if (OpenSettingsEditor() is null && _session is null) await Shell.ShowSessionsAsync();
    }

    /// <summary>
    /// The settings editor of this session's profile, shown and in front (its Package Editor tool: floating in its own
    /// window the first time, else where it was) with the keyboard in it; null without a session.
    /// </summary>
    private SettingsEditorViewModel? OpenSettingsEditor()
    {
        if (_session?.Profile is null) return null;
        // Open already: brought up to date. Closed: the layout prepares it as it opens it (PrepareSettingsEditor).
        if (Layout.IsOpen(Layout.Editor)) PrepareSettingsEditor();
        Layout.Present(Layout.Editor);
        if ((_editor is { } shown && ReferenceEquals(shown.Profile, _session.Profile) ? shown : PrepareSettingsEditor()) is not { } editor) return null;
        editor.RequestFocus();
        Shell.Windows.ShowSettingsEditor(editor);
        return editor;
    }

    /// <summary>
    /// The tab's settings editor, ready to be shown (the layout asks before it opens the Package Editor tool, a saved
    /// layout's too): made for the session's profile the first time (or after the profile changed), else kept, and brought
    /// up to date with the settings (<see cref="SettingsEditorViewModel.Sync"/>) when it opens again. Null without a
    /// session.
    /// </summary>
    internal SettingsEditorViewModel? PrepareSettingsEditor()
    {
        if (_session?.Profile is not { } profile) return null;
        var opening = !Layout.IsOpen(Layout.Editor);
        if (_editor?.Profile != profile)
        {
            _editor = new SettingsEditorViewModel(profile, OnSettingsChanged, () => Shell.Library.Save(profile), EditorOptions());
            // File › Close, and the Save / Discard / Cancel answer when the tool's × was pressed with unsaved edits.
            _editor.CloseRequested += (sender, _) =>
            {
                if (ReferenceEquals(sender, _editor)) Layout.Close(Layout.Editor);
            };
        }
        else _editor.Sync();
        if (opening)
        {
            _editor.OnOpened();
            _editor.RefreshLibrary();
        }
        Layout.Editor.Editor = _editor;
        _ = Shell.Claude.Refresh(); // is Claude Code (still) installed? In the background; Ask Claude follows.
        return _editor;
    }

    /// <summary>The package editor of this tab has edits that were not saved.</summary>
    public bool HasUnsavedEdits => _editor is { IsDirty: true };

    /// <summary>The tab's package editor, once opened.</summary>
    internal SettingsEditorViewModel? Editor => _editor;

    /// <summary>
    /// The tab closes (or azMUD quits) with unsaved package-editor edits: Save / Discard / Cancel, asked over the editor's
    /// window when it is open, else over the main window. True when the tab may close (saved, discarded or nothing to
    /// ask); the editor then closes with the tab's layout (saved with it where it was).
    /// </summary>
    public async Task<bool> ResolveUnsavedEditsAsync(bool quitting = false)
    {
        if (_editor is not { } editor) return true;
        if (editor.IsDirty)
        {
            var question = $"The package editor has unsaved changes to the settings of {SessionName}. Save them before " +
                           (quitting ? "quitting?" : "closing the session?");
            int? answer;
            if (editor.Ask is { } ask) answer = await ask(question, ["Save", "Discard", "Cancel"]);
            else if (Dialogs is { } dialogs)
                answer = await dialogs.YesNoAsync(question,
                    [new AzMud.Core.Scripting.DialogButton("Save", IsDefault: true), new AzMud.Core.Scripting.DialogButton("Discard"), new AzMud.Core.Scripting.DialogButton("Cancel")]);
            else answer = 0; // nobody to ask: keep the edits
            switch (answer)
            {
                case 0:
                    editor.Save();
                    break;
                case 1:
                    editor.Revert();
                    break;
                default:
                    return false;
            }
        }
        return true;
    }

    /// <summary>#EDITOR: shows the settings editor with <paramref name="item"/> selected.</summary>
    public bool EditSetting(SettingItem item)
    {
        if (OpenSettingsEditor() is not { } editor) return false;
        return editor.SelectItem(item);
    }

    /// <summary>The tab was clicked: show it.</summary>
    [RelayCommand]
    private void SelectTab() => Shell.Activate(this);

    /// <summary>The tab's ×: close it (disconnecting the session).</summary>
    [RelayCommand]
    private void CloseTab() => Shell.CloseSessionCommand.Execute(this);

    [RelayCommand]
    private void ClearOutput() => Output.Clear();

    /// <summary>A link in the output was clicked: URLs open in the browser, anything else is sent as a command (MXP &lt;send&gt;).</summary>
    [RelayCommand]
    private void OpenLink(string? link)
    {
        if (string.IsNullOrWhiteSpace(link)) return;
        if (link == AutoLog.DetectNowLink)
        {
            DetectLoginNow();
            return;
        }
        if (HandleReconnectLink(link)) return;
        if (Uri.TryCreate(link, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" or "mailto")
            Shell.Windows.OpenUri(uri);
        else if (link.StartsWith("mxp:", StringComparison.OrdinalIgnoreCase) && AzMud.Client.Mxp.MxpLink.Parse(link) is { Kind: AzMud.Client.Mxp.MxpLinkKind.Send } send)
        {
            // A click runs the first command (the others are on the right-click menu); prompt=1 puts it on the command line.
            if (send.Commands.Count > 0) RunLinkCommand(send.MenuItems[0].Label, send.Commands[0], send.Prompt);
        }
        else if (_session is ClientMudSession client)
        {
            MenuCaption = link;
            if (client.ActivateLink(link) is { } url && Uri.TryCreate(url, UriKind.Absolute, out var target))
                Shell.Windows.OpenUri(target);
        }
        else
            SubmitInput(link);
    }

    [RelayCommand]
    private void DismissMessage()
    {
        _messageHide?.Cancel();
        IsMessageVisible = false;
    }

    // ------------------------------------------------------------------ session plumbing

    /// <summary>
    /// Opens <paramref name="profile"/> in this tab (closing the session it showed) and connects, or with
    /// <paramref name="connect"/> false opens it offline (cMUD's "Open session offline": settings, map and scripts
    /// without a connection; File › Reconnect connects it).
    /// </summary>
    public void ConnectTo(Profile profile, bool connect = true)
    {
        SaveLayout();
        CloseSession();
        _session = null;
        IsConnected = false;
        IsConnecting = false;
        HasUnread = false;
        Input.IsPasswordMode = false;

        if (AzMud.App.Preferences.PreferenceService.MigrateProfile(profile)) Shell.Library.MarkDirty(profile);
        if (CmudConfigColors.Apply(profile)) Shell.Library.MarkDirty(profile); // an imported package's window colours
        var session = Shell.SessionFactory.Create(profile);
        _session = session;
        Attach(session);
        AttachMapper(session);
        AttachScripting(session);
        ApplyPreferences(); // the session's preferences (and the app's where it has none), before it connects
        MacroHandler.Invalidate();
        RebuildButtons();
        SessionName = profile.Name;
        WindowName = profile.Name;
        Title = $"{profile.Name} — azMUD";
        Mapper.ProfileName = profile.Name;
        RestoreLayout(profile);
        OnPropertyChanged(nameof(ConnectionText));
        OnPropertyChanged(nameof(Session));
        OnPropertyChanged(nameof(Client));
        OnPropertyChanged(nameof(HasSession));
        ReconnectCommand.NotifyCanExecuteChanged();

        IsOffline = !connect;
        if (!connect)
        {
            session.OpenOffline();
            LocalLine(profile.Host.Length > 0
                ? $"{profile.Name} is open offline: its settings, map and scripts are loaded. File › Reconnect connects to {profile.Host}:{profile.Port}."
                : $"{profile.Name} is open offline: its settings, map and scripts are loaded.");
            StatusText = "Offline";
            return;
        }
        LocalLine($"Connecting to {profile.Name} ({profile.Host}:{profile.Port})…");
        BeginConnecting();
        session.Connect(profile.Host, profile.Port);
        if (TerminalColumns > 0) session.SetWindowSize(TerminalColumns, TerminalRows);
    }

    /// <summary>Closes the current session: detaches the mapper (saving the view state and the map) and saves the profile.</summary>
    private void CloseSession()
    {
        DetachScripting();
        Mapper.Attach(null);
        var mapper = _sessionMapper;
        if (mapper is not null)
        {
            mapper.StatusChanged -= OnMapperStatus;
            mapper.LocationChanged -= OnMapperLocationChanged;
        }
        if (_ownsSessionMapper) mapper?.Dispose();
        _sessionMapper = null;
        _ownsSessionMapper = false;
        StopPlayTime(); // the connection's time goes into the profile saved below
        if (_session is { } old)
        {
            old.Dispose(); // a client session saves and closes its map here
            if (old.IsConnected) LocalLine("--- Session closed ---");
            if (Shell.Library.Profiles.Contains(old.Profile)) Shell.Library.Save(old.Profile);
        }
        else if (mapper is not null) SaveMapperProfile(mapper);
        SaveMapCommand.NotifyCanExecuteChanged();
    }

    private void AttachMapper(IMudSession session)
    {
        var mapper = (session as ClientMudSession)?.Mapper;
        _ownsSessionMapper = mapper is null;
        mapper ??= new SessionMapper(session.Profile) { SessionDirectory = ProfileDirectory };
        SetSessionMapper(mapper);
        if (mapper.Profile.MapFile is { Length: > 0 }) _ = OpenProfileMapAsync(mapper);
    }

    private void SetSessionMapper(SessionMapper mapper)
    {
        _sessionMapper = mapper;
        mapper.StatusChanged += OnMapperStatus;
        mapper.LocationChanged += OnMapperLocationChanged;
        mapper.MapChanged += (_, _) => SaveMapCommand.NotifyCanExecuteChanged();
        Mapper.Attach(mapper);
        SaveMapCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(SessionMapper));
    }

    private async Task OpenProfileMapAsync(SessionMapper mapper)
    {
        await mapper.OpenProfileMapAsync();
        SaveMapCommand.NotifyCanExecuteChanged();
    }

    /// <summary>The session mapper, creating a standalone one (no tracking) when no session is open.</summary>
    private SessionMapper EnsureSessionMapper()
    {
        if (_sessionMapper is { } existing) return existing;
        _ownsSessionMapper = true;
        var mapper = new SessionMapper(new Profile { Name = "Map" });
        SetSessionMapper(mapper);
        return mapper;
    }

    private void SaveMapperProfile(SessionMapper mapper)
    {
        if (Shell.Library.Profiles.Contains(mapper.Profile)) Shell.Library.Save(mapper.Profile);
    }

    private void OnMapperStatus(object? sender, string message) => StatusText = message;

    /// <summary>The session's location marker moved: save the profile in the background (debounced by the library).</summary>
    private void OnMapperLocationChanged(object? sender, EventArgs e)
    {
        if (sender is SessionMapper mapper) Shell.Library.MarkDirty(mapper.Profile);
    }

    private void Attach(IMudSession s)
    {
        s.LineAdded += (_, line) => Enqueue(new SessionEvent(s, line, null));
        s.PromptUpdated += (_, prompt) => Enqueue(s, () => Output.SetPrompt(prompt));
        s.OutputCleared += (_, _) => Enqueue(s, Output.Clear);
        s.Connected += (_, _) => Enqueue(s, () =>
        {
            IsConnected = true;
            EndConnecting();
            if (TerminalColumns > 0) s.SetWindowSize(TerminalColumns, TerminalRows);
            PlayPreferenceSound("ConnectSound");
        });
        s.Disconnected += (_, reason) => Enqueue(s, () =>
        {
            if (IsConnected) PlayPreferenceSound("DisconnectSound");
            IsConnected = false;
            EndConnecting();
            Input.IsPasswordMode = false;
            _levelUp?.OnDisconnected();
            LocalLine($"--- Disconnected{(string.IsNullOrEmpty(reason) ? "" : ": " + reason)} ---");
            ReconnectCommand.NotifyCanExecuteChanged();
        });
        s.EchoModeChanged += (_, password) => Enqueue(s, () => Input.IsPasswordMode = password);
        // The status line may carry %ansi colours and MXP (#STATUS): the window's status bar shows its plain text.
        s.StatusChanged += (_, text) => Enqueue(s, () => StatusText = AzMud.ZScript.Runtime.DisplayText.ToLine(text).Text);
    }

    private readonly record struct SessionEvent(IMudSession Source, StyledLine? Line, Action? Apply);

    private void Enqueue(IMudSession source, Action apply) => Enqueue(new SessionEvent(source, null, apply));

    private void Enqueue(SessionEvent e)
    {
        _events.Enqueue(e);
        if (Interlocked.Exchange(ref _flushScheduled, 1) == 0)
            Dispatcher.UIThread.Post(Flush, DispatcherPriority.Background);
    }

    /// <summary>
    /// Runs <paramref name="apply"/> after the session's output queued so far has been applied (lines already raised by
    /// the session are in <see cref="Output"/> by then). Used for edits of lines already shown (#PSUB, #GAG -n).
    /// </summary>
    internal void EnqueueAfterOutput(Action apply)
    {
        if (_session is { } s) Enqueue(s, apply);
        else apply();
    }

    /// <summary>
    /// Applies queued session events in order; consecutive lines are appended as one batch. A flush stops after
    /// <see cref="MainWindowViewModel.FlushTimeSlice"/> and re-posts itself for the rest, so a flood never blocks the UI
    /// thread for long.
    /// </summary>
    private void Flush()
    {
        Volatile.Write(ref _flushScheduled, 0);
        var slice = MainWindowViewModel.FlushTimeSlice;
        var deadline = System.Diagnostics.Stopwatch.GetTimestamp() + (long)(slice.TotalSeconds * System.Diagnostics.Stopwatch.Frequency);
        // The batch list is kept for the next flush (one taken by a nested flush is replaced).
        var batch = _flushBatch ?? [];
        _flushBatch = null;
        var count = 0;
        while (_events.TryDequeue(out var e))
        {
            if (!ReferenceEquals(e.Source, _session)) continue; // event from a session we already closed
            if (e.Line is { } line)
            {
                if (!line.IsLocal)
                {
                    Input.Words.AddText(line.Text);
                    OnLevelUpLine(line.Text); // SessionViewModel.LevelUp.cs
                }
                if (RedirectWindow is { } redirect && !line.IsLocal)
                {
                    WindowText(redirect, line); // #MAKEWINDOW name redirect
                    continue;
                }
                batch.Add(line);
            }
            else
            {
                if (batch.Count > 0)
                {
                    AppendOutput(batch);
                    batch.Clear();
                }
                e.Apply!();
            }
            if ((++count & 31) == 0 && System.Diagnostics.Stopwatch.GetTimestamp() > deadline) break;
        }
        if (batch.Count > 0) AppendOutput(batch);
        batch.Clear();
        _flushBatch = batch;
        var ms = (System.Diagnostics.Stopwatch.GetTimestamp() - deadline) * 1000.0 / System.Diagnostics.Stopwatch.Frequency + slice.TotalMilliseconds;
        if (ms > MainWindowViewModel.LongestFlushMs) MainWindowViewModel.LongestFlushMs = ms;
        if (!_events.IsEmpty && Interlocked.Exchange(ref _flushScheduled, 1) == 0)
            Dispatcher.UIThread.Post(Flush, DispatcherPriority.Background);
    }

    /// <summary>Every session event queued so far has been applied (tests and the flood benchmark).</summary>
    internal bool HasNoPendingOutput => _events.IsEmpty && Volatile.Read(ref _flushScheduled) == 0;

    private void AppendOutput(List<StyledLine> batch)
    {
        MarkPasswordLines(batch); // SessionViewModel.Claude.cs: masked for Claude
        Output.AppendRange(batch);
        NoteActivity(batch); // SessionViewModel.Activity.cs
        if (Debugger.IsEnabled && Debugger.ShowSessionText)
            foreach (var line in batch)
                if (!line.IsLocal) Debugger.Add(DebugKind.Text, line.Text);
    }

    private void SubmitInput(string text)
    {
        if (Shell.Preferences.ScrollToEndOnInput) Output.RequestScrollToEnd();
        if (Debugger.IsEnabled) Debugger.AddSeparator();
        if (IsLuaMode)
        {
            SubmitLua(text);
            return;
        }
        if (_session is null)
        {
            LocalLine(text);
            LocalLine("Not connected — use File › Open Session… to open a session.", error: true);
            return;
        }
        if (TryExpandMxp(text)) return; // cMUD's ExpandMXP
        _session.SubmitInput(text);
    }

    /// <summary>Runs commands in this session as though typed (#ALL, #EXECWIN from another session, name:command).</summary>
    public void ExecuteCommands(string commands)
    {
        if (_session is null) return;
        _session.SubmitInput(commands);
    }

    private void RunScript(string code, ScriptLanguage language)
    {
        if (_session is null) return;
        if (Shell.Preferences.ScrollToEndOnInput) Output.RequestScrollToEnd();
        _session.RunScript(code, language);
    }

    private void OnSettingsChanged(SettingItem? item)
    {
        _session?.NotifySettingsChanged(item);
        MacroHandler.Invalidate();
        if (item is null or Macro or ClassFolder) Shell.OnMacrosChanged(this);
        if (item is null or Button or ClassFolder or MenuItem or Variable) RebuildButtons();
        if (item is null or Gauge or StatusBarItem or ClassFolder) ScheduleStatusRefresh();
    }

    /// <summary>
    /// Rebuilds the button bars from the profile's buttons (and the gauges placed on a bar): see <see cref="BuildButtonBars"/>;
    /// and the menu bar's Scripts menu.
    /// </summary>
    private void RebuildButtons()
    {
        BuildButtonBars();
        Shell.OnScriptMenusChanged(this); // the menu bar's Scripts menu follows the same settings
    }

    /// <summary>Expands a caption (buttons, menus, gauges: <c>HP @hp</c>) with zScript; unchanged without scripting.</summary>
    internal string ExpandCaption(string caption)
    {
        if (caption.IndexOfAny(['@', '%', '$']) < 0) return caption;
        return (_session as ClientMudSession)?.Scripting?.TryExpand(caption) ?? caption;
    }

    /// <summary>Stores a button's state in its variable (a toggle's 0/1, a multi-state button's state number).</summary>
    private void SetButtonVariable(string name, string value)
    {
        if (_session is not ClientMudSession { Scripting: { } scripting }) return;
        scripting.ZScript.SetVariable(name, value);
    }

    // ------------------------------------------------------------------ scripting (IClientUi)

    private void AttachScripting(IMudSession session)
    {
        NamedWindows.Clear();
        StatusStrip.Clear();
        if (session is not ClientMudSession client) return;
        client.Client.Ui = new SessionUi(this, client);
        AttachFeatures(client);
        AttachStatusBar(client);
        AttachLevelUp(client);
        AttachReconnect(client);
        AttachAutoLog(client);
        if (client.Scripting is null) return;
        _scriptedClient = client.Client;
        _scriptedClient.SettingsChanged += OnClientSettingsChanged;
        _scriptedClient.Disconnected += OnClientDisconnected;
        RefreshStatusStrip();
        _statusTimer.Start();
    }

    /// <summary>Keeps an open settings editor in step with changes made by scripts (coalesced by the editor).</summary>
    private void ScheduleEditorSync(SettingItem? item) => _editor?.QueueExternalChange(item);

    /// <summary>
    /// What the settings editor gets from the session: recent MUD lines (cMUD's tester lists the past 30), the session's
    /// trigger pattern compiler and the wizard preference.
    /// </summary>
    private SettingsEditorOptions EditorOptions() => new()
    {
        RecentLines = () =>
        {
            var lines = new List<string>();
            for (var i = Math.Max(Output.FirstIndex, Output.EndIndex - 60); i < Output.EndIndex; i++)
                if (Output[i].Text is { Length: > 0 } text && text.Trim().Length > 0) lines.Add(text);
            lines.Reverse();
            return lines.Distinct().Take(30).ToList();
        },
        PatternCompiler = () => Client?.Client.Triggers.PatternCompiler,
        GetHideWizard = () => Shell.Preferences.HideScriptWizard,
        SetHideWizard = hide =>
        {
            Shell.Preferences.HideScriptWizard = hide;
            Shell.SavePreferences();
        },
        SortOrder = Enum.TryParse<TreeSortOrder>(Shell.Preferences.PackageEditorSort, ignoreCase: true, out var sort) ? sort : TreeSortOrder.Name,
        SaveSortOrder = order =>
        {
            Shell.Preferences.PackageEditorSort = order.ToString();
            Shell.SavePreferences();
        },
        ShowHelp = topic => Shell.ShowHelp(topic),
        ShowOnlineHelp = topic => Shell.Windows.OpenUri(HelpLibrary.OnlineUri(topic)),
        RunScript = RunScript,
        ShowScriptCheck = () =>
        {
            if (CreateScriptCheck() is { } report) Shell.Windows.ShowScriptCheck(report);
        },
        SaveSpellChecking = on => Shell.Prefs.Set("SpellCheckEditor", null, AzMud.App.Preferences.PreferenceValues.Bool(on)),
        DefaultPackages = () => Shell.Prefs.Get("DefPackages", null).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
        FormatOptions = () => AzMud.App.Scripting.ScriptFormatOptions.From(Shell.Prefs),
        Claude = Shell.Claude,
        AskClaude = (classPath, setting) => AskClaude(null, classPath, setting, besideEditor: true),
    };

    private void DetachScripting()
    {
        _statusTimer.Stop();
        DetachFeatures();
        DetachStatusBar();
        CloseFastWalk();
        DetachLevelUp();
        DetachReconnect();
        DetachAutoLog();
        if (_scriptedClient is { } client)
        {
            client.SettingsChanged -= OnClientSettingsChanged;
            client.Disconnected -= OnClientDisconnected;
        }
        _scriptedClient = null;
        if (IsLogging) StopLog();
    }

    private void OnClientSettingsChanged(object? sender, SettingItem? item)
    {
        // Scripts change the profile (variables, #ALIAS...): save it in the background, a few seconds later.
        if (sender is AzMud.Client.ClientSession { Profile: var changed }) Shell.Library.MarkDirty(changed);
        ScheduleStatusRefresh();
        ScheduleEditorSync(item);
        if (item is null or LocationSetting) Dispatcher.UIThread.Post(Mapper.RefreshLocations, DispatcherPriority.Background); // #LOC markers
        if (item is null or Button or ClassFolder or MenuItem)
            Dispatcher.UIThread.Post(() =>
            {
                MacroHandler.Invalidate();
                RebuildButtons();
            }, DispatcherPriority.Background);
        else if (item is Macro) MacroHandler.Invalidate();
        else if (item is Variable v) QueueButtonVariable(v);
    }

    /// <summary>
    /// The buttons bound to a variable take its value: queued, one post for every variable changed until it runs (a
    /// trigger's #VAR or #ADD on every line of a flood would otherwise post a job per line). The buttons read the
    /// variables' values when it runs, as they did with a post each.
    /// </summary>
    private void QueueButtonVariable(Variable variable)
    {
        lock (_changedVariablesGate)
        {
            if (_changedVariables is { } queued)
            {
                if (!queued.Contains(variable)) queued.Add(variable);
                return;
            }
            _changedVariables = [variable];
        }
        Dispatcher.UIThread.Post(() =>
        {
            List<Variable> changed;
            lock (_changedVariablesGate)
            {
                changed = _changedVariables ?? [];
                _changedVariables = null;
            }
            foreach (var v in changed)
                foreach (var b in Buttons) b.OnVariableChanged(v);
        }, DispatcherPriority.Background);
    }

    private void OnClientDisconnected(object? sender, AzMud.Client.Net.DisconnectedEventArgs e) =>
        Dispatcher.UIThread.Post(() =>
        {
            IsLogging = _scriptedClient?.Log is not null;
            Shell.Library.SaveDirty(); // what scripts changed, and the location marker
        });

    /// <summary>Coalesces refreshes: a flood of variable changes costs one evaluation per UI cycle.</summary>
    private void ScheduleStatusRefresh()
    {
        if (_statusRefreshQueued) return;
        _statusRefreshQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _statusRefreshQueued = false;
            RefreshStatusStrip();
        }, DispatcherPriority.Background);
    }

    /// <summary>Re-evaluates the gauges and status items of the session's profile (script thread = UI thread).</summary>
    public void RefreshStatusStrip()
    {
        UpdateTimers();
        if ((_session as ClientMudSession)?.Scripting is not { } scripting) return;
        StatusStrip.Refresh(_session!.Profile, scripting.TryExpand, scripting.TryEvaluate);
        foreach (var b in Buttons)
        {
            b.RefreshCaption();
            b.RefreshValue(); // cMUD's Value expression
        }
    }

    /// <summary>A button's Value expression, evaluated by the session's scripting (null: no session or an error).</summary>
    private string? EvaluateButtonValue(string expression) =>
        (_session as ClientMudSession)?.Scripting is { } scripting ? scripting.TryEvaluate(expression) : null;

    /// <summary>ESC: stops every running script of the session.</summary>
    public void AbortScripts()
    {
        _session?.AbortScripts();
        _sessionMapper?.EndWalk();
    }

    /// <summary>Creates the named window <paramref name="name"/> (empty) unless it exists (a restored layout's windows).</summary>
    internal void EnsureNamedWindow(string name) => WindowText(name, null);

    /// <summary>Shows a line in a named window, creating it (a docked tool of the layout) on first use.</summary>
    public void WindowText(string window, StyledLine? line)
    {
        var name = window.Trim();
        if (name.Length == 0) name = "main";
        var named = FindNamedWindow(name);
        if (named is null)
        {
            named = new NamedWindowViewModel(name, Shell.Prefs.GetInt("MemChild", _session?.Profile), CloseNamedWindow, Display, OpenLinkCommand);
            ApplyWindowDisplay(named);
            ConfigureNamedWindow(named);
            NamedWindows.Add(named);
            SelectedNamedWindow ??= named;
        }
        if (line is null) return;
        named.Output.Append(line);
        // cMUD's "Automatically bring to front window with activity": the window comes to the front, the keyboard stays.
        if (!named.IsHidden && Shell.Prefs.GetBool("AutoFront", null) && Layout.WindowTool(named) is { } tool) Layout.BringToFront(tool);
    }

    /// <summary>The named window called <paramref name="name"/> (case-insensitive), or null.</summary>
    public NamedWindowViewModel? FindNamedWindow(string name) =>
        NamedWindows.FirstOrDefault(w => string.Equals(w.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>Closes a named window by name (#CLOSE); unknown names are ignored.</summary>
    public void CloseNamedWindow(string name)
    {
        if (FindNamedWindow(name) is { } window) CloseNamedWindow(window);
    }

    private void CloseNamedWindow(NamedWindowViewModel window)
    {
        var index = NamedWindows.IndexOf(window);
        NamedWindows.Remove(window);
        if (ReferenceEquals(SelectedNamedWindow, window) || SelectedNamedWindow is null)
            SelectedNamedWindow = NamedWindows.Count == 0 ? null : NamedWindows[Math.Clamp(index, 0, NamedWindows.Count - 1)];
    }

    /// <summary>#MESSAGE: a popup over the output that hides itself after <paramref name="duration"/> (or a click).</summary>
    public async void ShowMessage(string text, TimeSpan duration)
    {
        // async void: an exception here would end the app, so nothing may escape.
        try
        {
            _messageHide?.Cancel();
            var cts = _messageHide = new CancellationTokenSource();
            MessageText = text;
            IsMessageVisible = true;
            if (duration <= TimeSpan.Zero) duration = TimeSpan.FromSeconds(5);
            try { await Task.Delay(duration, cts.Token); }
            catch (TaskCanceledException) { return; }
            IsMessageVisible = false;
        }
        catch (Exception ex)
        {
            CrashReporter.Report("#MESSAGE popup", ex);
        }
    }

    /// <summary>#URL: opens a web or mail link in the browser.</summary>
    public void OpenUrl(string url)
    {
        url = url.Trim();
        if (url.Length == 0) return;
        if (!url.Contains("://", StringComparison.Ordinal) && !url.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase)) url = "http://" + url;
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" or "mailto") Shell.Windows.OpenUri(uri);
        else StatusText = $"Not a web address: {url}";
    }

    /// <summary>
    /// #CMD / the execute form of #MENU: runs one of cMUD's internal commands (names from the cMUD help, case and
    /// spaces ignored). Returns false for names azMUD does not know.
    /// </summary>
    public bool ExecuteUiCommand(string command)
    {
        // A menu path (cMUD's #MENU {File|Exit}): the mapper window's menus (Mapper|...), else the window's menu bar,
        // else the last item's caption as a #CMD name (File|Exit is Exit, Actions|Make Button is MakeButton).
        if (command.Contains('|'))
        {
            var path = command.Split('|', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            if (path.Length < 2) return false;
            if (path[0].ToLowerInvariant() is "mapper" or "automapper" or "map") return Mapper.ExecuteMenuPath(path[1..]);
            return Shell.ExecuteMenuPath(path) || ExecuteUiCommand(path[^1]);
        }
        var name = new string(command.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
        // cMUD's New... commands: a new setting of that kind in the package editor.
        SettingKind? newKind = name switch
        {
            "newclass" => SettingKind.Class,
            "newalias" => SettingKind.Alias,
            "newvar" or "newvariable" => SettingKind.Variable,
            "newpath" => SettingKind.Path,
            "newtrigger" => SettingKind.Trigger,
            "newmacro" => SettingKind.Macro,
            "newbutton" => SettingKind.Button,
            "newdir" or "newdirection" => SettingKind.Direction,
            "newmenu" => SettingKind.Menu,
            "newstatus" => SettingKind.StatusBar,
            _ => null,
        };
        if (newKind is { } kind) return NewSetting(kind);
        Action? action = name switch
        {
            "reconnect" => () => ReconnectCommand.Execute(null),
            "disconnect" or "close" => () => DisconnectCommand.Execute(null),
            "open" or "newsession" or "connect" or "sessions" => () => _ = Shell.ShowSessionsAsync(),
            "closewindow" or "closesession" => () => Shell.CloseSessionCommand.Execute(this),
            "log" => () => _ = ToggleLogAsync(),
            "newlog" => () => StartLog(null, append: false),
            "appendlog" => () => StartLog(null, append: true),
            "closelog" => StopLog,
            "clear" or "emptyscrollback" => Output.Clear,
            "clearwindow" => ClearWindow,
            "find" or "search" => () => Find.Open(),
            "freeze" or "splitscreen" => () => SetFrozen(!IsFrozen),
            "debugger" or "scriptdebugger" => () => ShowDebugger(null),
            "settings" or "allsettings" => () => _ = ShowSettingsEditor(),
            "classes" => () => ShowSettingsOf(SettingKind.Class),
            "aliases" => () => ShowSettingsOf(SettingKind.Alias),
            "variables" => () => ShowSettingsOf(SettingKind.Variable),
            "paths" => () => ShowSettingsOf(SettingKind.Path),
            "triggers" => () => ShowSettingsOf(SettingKind.Trigger),
            "macros" or "macrokeys" => () => ShowSettingsOf(SettingKind.Macro),
            "buttons" => () => ShowSettingsOf(SettingKind.Button),
            "menus" => () => ShowSettingsOf(SettingKind.Menu),
            "statusbars" => () => ShowSettingsOf(SettingKind.StatusBar),
            "tabcompletion" => () => ShowSettingsOf(SettingKind.TabWord),
            "directions" => () => ShowSettingsOf(SettingKind.Direction),
            "locations" => () => ShowSettingsOf(SettingKind.Location),
            "automapper" or "mapper" => ShowMapper,
            "roomproperties" => () => _ = Mapper.EditSelectedOrCurrentRoomAsync(),
            "history" or "commandhistory" => () => _ = ShowCommandHistory(),
            "statuswindow" => ShowStatusWindow,
            "statistics" => () => _ = ShowStatistics(),
            "spellcheck" => () => _ = SpellCheckCommandLine(),
            "recordalias" => () => _ = RecordAlias(),
            "makealias" => () => MakeAliasCommand.Execute(null),
            "triggerwizard" => () => Shell.NewTriggerWizardCommand.Execute(null),
            "maketrigger" => () => Shell.MakeTriggerCommand.Execute(null),
            "definemacro" => () => Shell.DefineMacroCommand.Execute(null),
            "makebutton" => () => Shell.MakeButtonCommand.Execute(null),
            "definestatusbar" => () => Shell.DefineStatusBarCommand.Execute(null),
            "colorpicker" or "pickcolor" or "pickcolour" => () => Shell.PickColorCommand.Execute(null),
            "ticktimer" => () => Shell.ShowTickTimerCommand.Execute(null),
            "sessionproperties" => () => Shell.ShowSessionPropertiesCommand.Execute(null),
            "parse" => () => Shell.ToggleParsingCommand.Execute(null),
            "enabletriggers" => () => Shell.ToggleTriggersCommand.Execute(null),
            "split" => () => Shell.ToggleSplitScrollbackCommand.Execute(null),
            "loadlayout" => () => Shell.LoadLayoutCommand.Execute(null),
            "savelayout" => SaveSessionLayout,
            "locklayout" => () => Shell.ToggleLockLayoutCommand.Execute(null),
            "resetwindows" => () => Shell.ResetLayoutCommand.Execute(null),
            "nextwindow" => () => Shell.NextSessionCommand.Execute(null),
            "gettingstarted" => () => ShowHelp("Getting started"),
            "reference" => () => ShowHelp(null),
            "recordpath" => () => _ = RecordPath(),
            "speedwalktopath" => () => _ = SpeedwalkToPath(),
            "addtabword" => () => _ = AddTabWord(),
            "synctimer" => () => _ = SyncTickTimer(),
            "sendfiletoserver" or "sendfile" => () => _ = SendFileToServer(),
            "executescript" => () => _ = ExecuteScriptFile(),
            "savesessionlayout" => SaveSessionLayout,
            "savebuffer" => () => SaveScrollbackCommand.Execute(null),
            // cMUD's Print commands (PrintBuffer is taken as the scrollback; PrintSetup is in the print dialog).
            "print" or "printscreen" => () => _ = PrintAsync(PrintScope.Screen, Shell.PrintInColour),
            "printselected" => () => _ = PrintAsync(PrintScope.Selection, Shell.PrintInColour),
            "printbuffer" or "printscrollback" => () => _ = PrintAsync(PrintScope.Scrollback, Shell.PrintInColour),
            "printcolor" => () => Shell.TogglePrintColourCommand.Execute(null),
            "closeall" => () => Shell.CloseAllCommand.Execute(null),
            "savesession" or "save" => SaveProfile,
            "about" => () => Shell.AboutCommand.Execute(null),
            "help" or "helpsearch" or "helpreference" or "helpcontents" => () => ShowHelp(null),
            "exit" => () => Shell.QuitCommand.Execute(null),
            _ when name.StartsWith("pref", StringComparison.Ordinal) => () => Shell.ShowPreferencesCommand.Execute(null),
            _ => null,
        };
        if (action is null) return false;
        action();
        return true;
    }

    /// <summary>#SAVE: saves the session's profile now.</summary>
    public void SaveProfile()
    {
        if (_session?.Profile is not { } profile) return;
        if (!Shell.Library.Profiles.Contains(profile)) Shell.Library.Profiles.Add(profile);
        Shell.Library.Save(profile);
        StatusText = $"Settings of {profile.Name} saved.";
    }

    // ------------------------------------------------------------------ logging

    /// <summary>File › Log: stops the log, or asks for a file and starts logging to it.</summary>
    [RelayCommand]
    private async Task ToggleLog()
    {
        if (IsLogging)
        {
            StopLog();
            return;
        }
        if (_session is not ClientMudSession)
        {
            StatusText = "Open a session before logging.";
            return;
        }
        var suggested = DefaultLogName();
        var path = await Shell.Windows.PickSaveFileAsync("Log session to", suggested,
            [new FileFilter("Text log", "*.txt"), new FileFilter("HTML log", "*.html"), new FileFilter("ANSI log", "*.ans")]);
        if (path is not null) StartLog(path, append: true);
    }

    private Task ToggleLogAsync() => ToggleLogCommand.ExecuteAsync(null);

    /// <summary>The name a new log of this session gets (the session's name and today's date).</summary>
    internal string SuggestedLogName() => DefaultLogName();

    private string DefaultLogName(string extension = ".txt")
    {
        var name = string.Join("_", (_session?.Profile.Name ?? "session").Split(Path.GetInvalidFileNameChars(), StringSplitOptions.RemoveEmptyEntries));
        return $"{(name.Length > 0 ? name : "session")}-{DateTime.Now:yyyy-MM-dd}{extension}";
    }

    /// <summary>
    /// Starts logging the session (#LOG file [new], File › Log). A relative path or null (a dated file) goes into the
    /// profile's log folder. The format follows the extension: <c>.htm(l)</c> HTML, <c>.ans</c>/<c>.ansi</c> ANSI, else
    /// plain text. Returns false (and reports why) if the file cannot be opened.
    /// </summary>
    public bool StartLog(string? path, bool append = true)
    {
        if (_session is not ClientMudSession client) return false;
        var folder = client.Scripting?.LogDirectory ?? new SessionPaths(ProfileDirectory).Logs;
        path = string.IsNullOrWhiteSpace(path) ? Path.Combine(folder, DefaultLogName()) : path.Trim();
        if (!Path.IsPathRooted(path)) path = Path.Combine(folder, path);
        var profile = client.Profile;
        var format = Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".htm" or ".html" => LogFormat.Html,
            ".ans" or ".ansi" => LogFormat.Ansi,
            _ => Shell.Prefs.GetBool("LogANSI", profile) ? LogFormat.Ansi : LogFormat.PlainText, // cMUD's Log ANSI color
        };
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            if (!append && File.Exists(path)) File.Delete(path);
            client.Client.StartLog(path, format, Shell.Prefs.GetBool("LogTimestamps", profile));
            // cMUD: the log's timestamps use the window's time format.
            var timeFormat = Shell.Prefs.Get(AzMud.App.Preferences.PreferenceCatalog.TimestampFormatId, profile);
            if (client.Client.Log is { } writer) writer.TimestampFormatter = t => AzMud.ZScript.ZTime.Format(t, timeFormat);
            // cMUD's "Save scrollback buffer to log when log opened".
            if (Shell.Prefs.GetBool("SaveScrollback", profile) && client.Client.Log is { } log)
                for (var i = Output.FirstIndex; i < Output.EndIndex; i++) log.WriteLine(Output[i]);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            StatusText = $"Could not start the log: {ex.Message}";
            return false;
        }
        LogPath = path;
        IsLogging = true;
        StatusText = $"Logging to {path}";
        return true;
    }

    /// <summary>Stops logging (#LOG without arguments while logging, File › Log).</summary>
    public void StopLog()
    {
        if (_session is ClientMudSession client) client.Client.StopLog();
        else if (_scriptedClient is { } c) c.StopLog();
        if (IsLogging && LogPath is not null) StatusText = $"Log closed: {LogPath}";
        IsLogging = false;
    }

    /// <summary>File › Save Buffer…: writes the whole scrollback to a text, HTML or ANSI file.</summary>
    [RelayCommand]
    private async Task SaveScrollback()
    {
        var path = await Shell.Windows.PickSaveFileAsync("Save scrollback", DefaultLogName("-scrollback.txt"),
            [new FileFilter("Text", "*.txt"), new FileFilter("HTML", "*.html"), new FileFilter("ANSI", "*.ans")]);
        if (path is null) return;
        await SaveScrollbackAsync(path);
    }

    /// <summary>Writes the scrollback (and the prompt) to <paramref name="path"/> in the format its extension implies.</summary>
    public async Task<bool> SaveScrollbackAsync(string path)
    {
        var lines = new List<StyledLine>(Output.Count + 1);
        for (var i = Output.FirstIndex; i < Output.EndIndex; i++) lines.Add(Output[i]);
        if (Output.Prompt is { } prompt) lines.Add(prompt);
        try
        {
            await OutputFormatter.SaveAsync(path, lines, $"{SessionName} — azMUD");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusText = $"Could not save the scrollback: {ex.Message}";
            return false;
        }
        StatusText = $"Scrollback saved to {path} ({lines.Count:N0} lines).";
        return true;
    }

    partial void OnIsConnectedChanged(bool value)
    {
        Shell.Activity.SetConnected(this, value);
        RaiseActivity(); // SessionViewModel.Activity.cs
    }

    partial void OnTerminalColumnsChanged(int value) => ScheduleNaws();
    partial void OnTerminalRowsChanged(int value) => ScheduleNaws();

    private async void ScheduleNaws()
    {
        // async void: an exception here would end the app, so nothing may escape.
        try
        {
            _nawsDebounce?.Cancel();
            var cts = _nawsDebounce = new CancellationTokenSource();
            try { await Task.Delay(250, cts.Token); }
            catch (TaskCanceledException) { return; }
            if (!_disposed && TerminalColumns > 0 && TerminalRows > 0) _session?.SetWindowSize(TerminalColumns, TerminalRows);
        }
        catch (Exception ex)
        {
            CrashReporter.Report("window size (NAWS)", ex);
        }
    }

    // ------------------------------------------------------------------ local output

    /// <summary>The style of azMUD's own information messages (#STYLE 1).</summary>
    internal TextStyle LocalStyle { get; set; }

    internal void LocalLine(string text, bool error = false) =>
        Output.Append(new StyledLine(text, error ? LocalErrorStyle : LocalStyle) { IsLocal = true });

    private void WriteWelcome()
    {
        LocalLine("Welcome to azMUD.");
        LocalLine($"Open a session with File › Open Session… ({PlatformInfo.CommandKeyLabel}O).");
    }

    // ------------------------------------------------------------------ layout

    /// <summary>
    /// The session's saved layout, else the application-wide default layout (Layout › Save Layout as Default), else azMUD's
    /// (the map at the right when the profile has a map or the map was last shown with Tools › AutoMapper).
    /// </summary>
    private void RestoreLayout(Profile profile)
    {
        var saved = StartingLayout(profile);
        Layout.Restore(saved, mapOpen: profile.MapFile is { Length: > 0 } || Shell.Preferences.MapperDocked);
        RestoreOwnWindow(saved); // SessionViewModel.SessionWindow.cs
    }

    /// <summary>Saves the layout to the session's layout file (saved sessions only).</summary>
    /// <param name="force">Save even while Layout › Auto-save Layout is off (an explicit save, a layout just loaded).</param>
    public void SaveLayout(bool force = false)
    {
        if (!force && !Shell.Prefs.GetBool("AutoSaveLayout", null)) return;
        if (Layout.IsFrozen || _session?.Profile is not { } profile || !Shell.Library.Profiles.Contains(profile)) return;
        try { Shell.Layouts.Save(profile, Layout.Capture()); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { StatusText = $"Could not save the layout: {ex.Message}"; }
    }

    /// <summary>The window is closing (or the tab): save the layout, then stop following the floating windows as they close.</summary>
    public void SaveAndFreezeLayout()
    {
        SaveLayout();
        Layout.Freeze();
    }

    public void Dispose()
    {
        if (_disposed) return;
        SaveAndFreezeLayout();
        _disposed = true;
        _statusTimer.Stop();
        _reconnect?.Dispose();
        Shell.Activity.SetConnected(this, false);
        _claudeChat?.SessionClosing(); // a probe's watchers go before the session does
        CloseSession();
        _session = null;
        if (_editor is { IsDirty: true }) Shell.Library.Save(_editor.Profile);
        Display.PropertyChanged -= OnDisplayChanged;
        Shell.ActiveSessionChanged -= OnShellActiveSessionChanged;
        Mapper.Attach(null);
        Debugger.Dispose();
    }

    private void OnShellActiveSessionChanged(object? sender, EventArgs e) => Mapper.OnActiveSessionChanged();
}
