using AzMud.App.Session;
using AzMud.Client;
using AzMud.Client.Mxp;
using AzMud.Client.Threading;
using AzMud.Core.Model;
using AzMud.Core.Scripting;
using AzMud.Core.Text;

namespace AzMud.Mobile.Sessions;

/// <summary>
/// Adapts a <see cref="ClientSession"/> to <see cref="IMudSession"/>, like the desktop app's ClientMudSession but
/// without the mapper and auto-login for now.
/// </summary>
internal sealed class MobileClientSession : IMudSession
{
    private readonly ClientSession _session;
    private readonly MobileScripting _scripting;
    private bool _loaded;

    /// <summary>What the game has sent over GMCP (DSL's char_data, for one), and its changes as they come.</summary>
    internal AzMud.Client.Gmcp.GmcpStore Gmcp => _session.Gmcp;

    internal MobileClientSession(ClientSession session, MobileScripting scripting)
    {
        _session = session;
        _scripting = scripting;
        // Scripts' windows, status bar and gauges go to the session screen (named-window text included, so
        // WindowLineAdded below only fires if the UI is detached).
        _session.Ui = Ui;
        Ui.Owner = this;
        _session.LineAdded += (_, line) =>
        {
            if (HideLine?.Invoke(line) == true) return;
            LineAdded?.Invoke(this, line);
        };
        _session.PromptUpdated += (_, line) => PromptUpdated?.Invoke(this, line);
        // MXP <DEST> text and named windows: shown in the main output until the touch UI has windows.
        _session.WindowLineAdded += (_, e) => LineAdded?.Invoke(this, e.Line);
        _session.Cleared += (_, _) => OutputCleared?.Invoke(this, EventArgs.Empty);
        _session.SettingsChanged += (_, item) =>
        {
            SettingsChanged?.Invoke();
            if (item is null or ClassFolder) ClassChanged?.Invoke(); // #T+ and #T- of a class tell of no item
        };
        _session.Connected += (_, _) => Connected?.Invoke(this, EventArgs.Empty);
        _session.Disconnected += (_, e) => Disconnected?.Invoke(this, e.Error?.Message ?? e.Reason.ToString());
        _session.EchoModeChanged += (_, password) => EchoModeChanged?.Invoke(this, password);
        _session.StatusChanged += (_, text) => StatusChanged?.Invoke(this, text);
        _session.Bell += (_, _) => Bell?.Invoke();
        _session.BeepRequested += (_, _) => Beep?.Invoke();
        _session.SoundRequested += (_, path) => { if (string.IsNullOrEmpty(path)) Beep?.Invoke(); };
        _session.Triggers.IgnoreTriggersChanged += (_, _) => TriggersChanged?.Invoke();
    }

    /// <summary>Whether the session's triggers run (#IGNORE turns them off; the tablet's bolt beside the command line).</summary>
    public bool TriggersEnabled
    {
        get => !_session.Triggers.IgnoreTriggers;
        set => _session.Post(() => _session.Triggers.IgnoreTriggers = !value);
    }

    /// <summary>Triggers were turned off or on (#IGNORE, the bolt), on any thread.</summary>
    public event Action? TriggersChanged;

    /// <summary>Scripts' windows, status items and gauges (see <see cref="MobileClientUi"/>).</summary>
    public MobileClientUi Ui { get; } = new();

    public Profile Profile => _session.Profile;

    public bool IsConnected => _session.IsConnected;

    public event EventHandler<StyledLine>? LineAdded;

    /// <summary>
    /// Sees each line from the game before the screen does (on the connection's thread); true keeps it off the screen.
    /// The language button uses it to read, and hide, the reply to the <c>speak</c> it sends itself.
    /// </summary>
    public Func<StyledLine, bool>? HideLine { get; set; }
    public event EventHandler<StyledLine?>? PromptUpdated;
    public event EventHandler? OutputCleared;

    /// <summary>The settings changed (an edit, or a script's #T+/#T- or #VAR), on the connection's thread.</summary>
    public event Action? SettingsChanged;

    /// <summary>A class was turned on or off (#T+/#T-, by a script or typed) or edited, on the connection's thread.</summary>
    public event Action? ClassChanged;
    public event EventHandler? Connected;
    public event EventHandler<string?>? Disconnected;
    public event EventHandler<bool>? EchoModeChanged;
    public event EventHandler<string>? StatusChanged;

    /// <summary>The MUD sent a bell (the "chime", BEL), on the script thread.</summary>
    public event Action? Bell;

    /// <summary>A script beeped (#BEEP, or #PLAY without a file).</summary>
    public event Action? Beep;

    public void Connect(string host, int port)
    {
        RaiseLoad();
        _session.Connect(host, port);
    }

    public void OpenOffline() => RaiseLoad();

    private void RaiseLoad()
    {
        if (_loaded) return;
        _loaded = true;
        _session.Post(() => _session.RaiseEvent("onLoad"));
    }

    public void Disconnect() => _session.Disconnect();

    public void SubmitInput(string text) => _session.SubmitInput(text);

    public void SendKeys(string keys, bool localEcho) => _session.SendKeys(keys, localEcho);

    public void RunScript(string code, ScriptLanguage language) =>
        _session.Post(() => _session.RunScript(code, language, new ScriptContext()));

    /// <summary>
    /// A zScript expression's value ("@asylum"), worked out on the script thread and handed back on the UI thread (null
    /// when it can't be: no zScript engine, or an error).
    /// </summary>
    /// <summary>
    /// The map the session's scripts use (#WALK, #TELEPORT, %roomname, %pathfind…), as the desktop's mapper gives its
    /// sessions: set and moved on the script thread.
    /// </summary>
    internal void SetScriptMap(AzMud.Core.Mapping.IMapService? map) => _session.Post(() => _session.Map = map);

    /// <summary>Runs <paramref name="action"/> on the script thread (where the scripts' map is used).</summary>
    internal void OnScriptThread(Action action) => _session.Post(action);

    public void Evaluate(string expression, Action<string?> result) => _session.Post(() =>
    {
        string? value;
        try
        {
            value = _session.GetEngine(ScriptLanguage.ZScript)?.Evaluate(expression, new ScriptContext());
        }
        catch (Exception)
        {
            value = null;
        }
        Avalonia.Threading.Dispatcher.UIThread.Post(() => result(value));
    });

    public void SetWindowSize(int columns, int rows) => _session.Post(() => _session.SetWindowSize(columns, rows));

    public void NotifySettingsChanged(SettingItem? item = null) => _session.Post(() => _session.NotifySettingsChanged(item));

    public void AbortScripts() => _session.AbortScripts();

    // ------------------------------------------------------------------ logging

    /// <summary>Where logs go: <c>logs/</c> in the session folder (shown in the Files app, under azMUD).</summary>
    public string LogsFolder => Path.Combine(_scripting.Folder, "logs");

    /// <summary>The file being logged to, or null.</summary>
    public string? LogPath { get; private set; }

    /// <summary>The last file logged to (this one, or the one before it was stopped), for Save Log As….</summary>
    public string? LastLogPath { get; private set; }

    public bool IsLogging => _session.Log is not null && LogPath is not null;

    /// <summary>How new logs are written (Prefs › Logging); set by the session screen.</summary>
    public AzMud.Client.Logging.LogFormat LogFormat { get; set; } = AzMud.Client.Logging.LogFormat.PlainText;

    public bool LogTimestamps { get; set; }

    /// <summary>Raised when logging starts or stops.</summary>
    public event Action? LoggingChanged;

    /// <summary>
    /// Starts a log (#LOG, More › Start Log): <paramref name="path"/> when given (a name without a folder goes to
    /// <see cref="LogsFolder"/>), else <c>&lt;session&gt; yyyy-MM-dd HHmmss</c> there. Returns the file, or null when it
    /// could not be opened (the reason is shown in the output).
    /// </summary>
    public string? StartLog(string? path = null)
    {
        var extension = LogFormat switch
        {
            AzMud.Client.Logging.LogFormat.Html => ".html",
            AzMud.Client.Logging.LogFormat.Ansi => ".ans.txt",
            _ => ".txt",
        };
        string file;
        if (string.IsNullOrWhiteSpace(path))
            file = Path.Combine(LogsFolder, $"{MobileProfileStore.SafeName(Profile.Name)} {DateTime.Now:yyyy-MM-dd HHmmss}{extension}");
        else if (Path.IsPathRooted(path)) file = path;
        else file = Path.Combine(LogsFolder, Path.HasExtension(path) ? path : path + extension);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            _session.StartLog(file, LogFormat, LogTimestamps);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _session.Error($"The log {file} could not be opened: {ex.Message}");
            return null;
        }
        LogPath = LastLogPath = file;
        LoggingChanged?.Invoke();
        return file;
    }

    public void StopLog()
    {
        if (LogPath is null) return;
        _session.StopLog();
        LogPath = null;
        LoggingChanged?.Invoke();
    }

    /// <summary>Writes what the log has buffered to its file (before it is copied).</summary>
    public void FlushLog() => _session.Log?.Flush();

    /// <summary>#WRITELOG: text into the log without showing it.</summary>
    public void WriteLog(string text)
    {
        if (_session.Log is not { } log) return;
        try { log.WriteLine(new StyledLine(text) { IsLocal = true }); }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException) { _session.Error($"Logging failed: {ex.Message}"); }
    }

    /// <summary>cMUD's anti-spam (Prefs): <see cref="AzMud.Client.ClientSessionOptions.SpamLimit"/> and the rest.</summary>
    public void SetAntiSpam(int limit, int minLength, string command)
    {
        _session.Options.SpamLimit = limit;
        _session.Options.SpamMinLength = minLength;
        _session.Options.SpamCommand = command;
    }

    /// <summary>
    /// A tapped output link: MXP send links run their first command, other text is sent as a command. Returns the URL to
    /// open instead, for MXP &lt;A&gt; links (as ClientMudSession.ActivateLink).
    /// </summary>
    public string? ActivateLink(string link)
    {
        if (!link.StartsWith("mxp:", StringComparison.OrdinalIgnoreCase))
        {
            SubmitInput(link);
            return null;
        }
        var mxp = MxpLink.Parse(link);
        if (mxp.Kind == MxpLinkKind.Url) return mxp.Url;
        if (mxp.Commands.Count > 0) SubmitInput(mxp.Commands[0]);
        return null;
    }

    // Fire-and-forget: disposal disconnects and drains the script thread, which must not block the UI thread.
    public void Dispose()
    {
        _session.Dispatcher.Run(() =>
        {
            if (_loaded) _session.RaiseEvent("onExit");
            StopLog();
            _scripting.Dispose();
            _session.Ui = null;
        });
        _ = _session.DisposeAsync();
    }
}
