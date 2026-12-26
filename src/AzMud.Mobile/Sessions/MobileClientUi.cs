using AzMud.Core.Scripting;
using AzMud.Core.Text;

namespace AzMud.Mobile.Sessions;

/// <summary>
/// The touch app's side of <see cref="IClientUi"/> (scripts' windows, status bar and gauges): it raises events the
/// session screen shows. Named windows (#CAPTURE, #WINDOW, #C+, MXP &lt;DEST&gt;) become tabs beside the output,
/// <c>#STATUS</c> items go to the status bar, gauges to the gauge row and questions to a card over the session. The rest keep their harmless defaults for now.
/// </summary>
/// <remarks>Called on the session's script thread, which is the UI thread.</remarks>
public sealed class MobileClientUi : IClientUi
{
    private readonly HashSet<string> _windows = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>A line for a named window; null only opens it.</summary>
    public event Action<string, StyledLine?>? WindowLine;

    public event Action<string>? WindowCleared;

    public event Action<string>? WindowClosed;

    /// <summary>A status-bar item's text (id "" is the default item; empty text removes it).</summary>
    public event Action<string, string>? StatusItem;

    /// <summary>A gauge: id, caption, value, max, colour (a name or #rrggbb, or null).</summary>
    public event Action<string, string, double, double, string?>? Gauge;

    public event Action<string>? Message;

    public event Action<string, bool>? CommandLine;

    public event Action<string>? UrlRequested;

    public event Action? SaveRequested;

    /// <summary>The session's logging (#LOG, #WRITELOG): set by <see cref="MobileClientSession"/>.</summary>
    internal MobileClientSession? Owner { get; set; }

    /// <summary>#WRAP: on or off, and the column (0: the window's width).</summary>
    public event Action<bool, int>? WordWrap;

    /// <summary>What scripts ask (#PROMPT, #PICK, #YESNO), shown by the session screen; without one they are cancelled.</summary>
    internal Views.ScriptQuestions? Questions { get; set; }

    public Task<string?> PromptAsync(string caption, string? defaultValue = null, bool password = false) =>
        Questions?.TextAsync(caption, defaultValue, password) ?? Task.FromResult<string?>(null);

    public Task<IReadOnlyList<int>?> PickAsync(string? caption, IReadOnlyList<PickItem> items, bool multiple) =>
        Questions?.PickAsync(caption, items, multiple) ?? Task.FromResult<IReadOnlyList<int>?>(null);

    public Task<int?> YesNoAsync(string question, IReadOnlyList<DialogButton> buttons) =>
        Questions?.ButtonsAsync(question, buttons) ?? Task.FromResult<int?>(null);

    public void WindowText(string window, StyledLine? line)
    {
        _windows.Add(window);
        WindowLine?.Invoke(window, line);
    }

    public void CloseWindow(string window)
    {
        _windows.Remove(window);
        WindowClosed?.Invoke(window);
    }

    public void ClearWindow(string window) => WindowCleared?.Invoke(window);

    public void SetStatusItem(string id, string text) => StatusItem?.Invoke(id, text);

    public void UpdateGauge(string id, string caption, double value, double max, string? color) =>
        Gauge?.Invoke(id, caption, value, max, color);

    public void ShowMessage(string text, TimeSpan duration) => Message?.Invoke(text);

    public void SetCommandLine(string text, bool select) => CommandLine?.Invoke(text, select);

    public void OpenUrl(string url) => UrlRequested?.Invoke(url);

    public void SaveSettings() => SaveRequested?.Invoke();

    public bool IsLogging => Owner?.IsLogging == true;

    public bool StartLog(string? path, bool append = true) => Owner?.StartLog(path) is not null;

    public void StopLog() => Owner?.StopLog();

    public void WriteLog(string text) => Owner?.WriteLog(text);

    public void SetWordWrap(bool enabled, int column) => WordWrap?.Invoke(enabled, column);
}
