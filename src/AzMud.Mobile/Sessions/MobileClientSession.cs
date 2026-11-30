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

    internal MobileClientSession(ClientSession session, MobileScripting scripting)
    {
        _session = session;
        _scripting = scripting;
        // Scripts' windows, status bar and gauges go to the session screen (named-window text included, so
        // WindowLineAdded below only fires if the UI is detached).
        _session.Ui = Ui;
        _session.LineAdded += (_, line) => LineAdded?.Invoke(this, line);
        _session.PromptUpdated += (_, line) => PromptUpdated?.Invoke(this, line);
        // MXP <DEST> text and named windows: shown in the main output until the touch UI has windows.
        _session.WindowLineAdded += (_, e) => LineAdded?.Invoke(this, e.Line);
        _session.Cleared += (_, _) => OutputCleared?.Invoke(this, EventArgs.Empty);
        _session.Connected += (_, _) => Connected?.Invoke(this, EventArgs.Empty);
        _session.Disconnected += (_, e) => Disconnected?.Invoke(this, e.Error?.Message ?? e.Reason.ToString());
        _session.EchoModeChanged += (_, password) => EchoModeChanged?.Invoke(this, password);
        _session.StatusChanged += (_, text) => StatusChanged?.Invoke(this, text);
    }

    /// <summary>Scripts' windows, status items and gauges (see <see cref="MobileClientUi"/>).</summary>
    public MobileClientUi Ui { get; } = new();

    public Profile Profile => _session.Profile;

    public bool IsConnected => _session.IsConnected;

    public event EventHandler<StyledLine>? LineAdded;
    public event EventHandler<StyledLine?>? PromptUpdated;
    public event EventHandler? OutputCleared;
    public event EventHandler? Connected;
    public event EventHandler<string?>? Disconnected;
    public event EventHandler<bool>? EchoModeChanged;
    public event EventHandler<string>? StatusChanged;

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

    public void SetWindowSize(int columns, int rows) => _session.Post(() => _session.SetWindowSize(columns, rows));

    public void NotifySettingsChanged(SettingItem? item = null) => _session.Post(() => _session.NotifySettingsChanged(item));

    public void AbortScripts() => _session.AbortScripts();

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
            _scripting.Dispose();
            _session.Ui = null;
        });
        _ = _session.DisposeAsync();
    }
}
