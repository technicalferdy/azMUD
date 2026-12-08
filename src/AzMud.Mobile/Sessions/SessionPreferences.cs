using System.Globalization;
using AzMud.Core.Model;

namespace AzMud.Mobile.Sessions;

/// <summary>
/// The session preferences the iPad has (Prefs): the output's font and size, word wrap and cMUD's anti-spam. They are
/// kept in <see cref="Profile.Options"/> under the desktop app's keys (<c>pref.OutputFontName</c>, <c>pref.WordWrap</c>,
/// <c>pref.SpamLimit</c>…, the same values), so a session brought over from the desktop keeps them and takes them back.
/// </summary>
public sealed class SessionPreferences(Profile profile)
{
    /// <summary>Courier New on the iPad, the system's monospace on Android (<see cref="MobileFonts.Default"/>).</summary>
    public static string DefaultFont => MobileFonts.Default;
    public const double DefaultFontSize = 14;

    private string? Get(string id) => profile.Options.TryGetValue("pref." + id, out var v) ? v : null;

    private void Set(string id, string? value)
    {
        if (value is null) profile.Options.Remove("pref." + id);
        else profile.Options["pref." + id] = value;
    }

    private int GetInt(string id, int fallback) =>
        int.TryParse(Get(id), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : fallback;

    private void SetInt(string id, int value) => Set(id, value.ToString(CultureInfo.InvariantCulture));

    /// <summary>The session's theme (one of azMUD's named themes, by id): the whole app takes it while the session is open.</summary>
    public string Theme
    {
        get => Get("TouchTheme") is { Length: > 0 } id && AzMud.App.Themes.NamedThemes.Find(id) is not null ? id : AzMud.App.Themes.NamedThemes.Tavern.Id;
        set => Set("TouchTheme", value);
    }

    /// <summary>The output's and the command line's font (a monospaced one keeps MUD maps and tables aligned).</summary>
    public string FontName
    {
        get => Get("OutputFontName") is { Length: > 0 } name ? name : DefaultFont;
        set => Set("OutputFontName", value);
    }

    public double FontSize
    {
        get => double.TryParse(Get("OutputFontSize"), NumberStyles.Float, CultureInfo.InvariantCulture, out var size) && size is >= 6 and <= 72
            ? size
            : DefaultFontSize;
        set => Set("OutputFontSize", Math.Round(value).ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>
    /// cMUD's Auto-clear command line (<c>pref.AutoClear</c>): on, the command line empties after Enter; off (the
    /// default), the command stays there selected, so typing replaces it and Enter sends it again.
    /// </summary>
    public bool AutoClear
    {
        get => Get("AutoClear") == "1";
        set => Set("AutoClear", value ? "1" : "0");
    }

    /// <summary>Logs: plain text (the default), text with ANSI colour codes, or an HTML page with the colours.</summary>
    public AzMud.Client.Logging.LogFormat LogFormat
    {
        get => Get("LogFormat") switch
        {
            "ansi" => AzMud.Client.Logging.LogFormat.Ansi,
            "html" => AzMud.Client.Logging.LogFormat.Html,
            _ => Get("LogANSI") == "1" ? AzMud.Client.Logging.LogFormat.Ansi : AzMud.Client.Logging.LogFormat.PlainText,
        };
        set => Set("LogFormat", value switch
        {
            AzMud.Client.Logging.LogFormat.Ansi => "ansi",
            AzMud.Client.Logging.LogFormat.Html => "html",
            _ => "text",
        });
    }

    /// <summary>Each logged line starts with its time (the desktop's <c>pref.LogTimestamps</c>).</summary>
    public bool LogTimestamps
    {
        get => Get("LogTimestamps") == "1";
        set => Set("LogTimestamps", value ? "1" : "0");
    }

    /// <summary>A log starts by itself whenever the session connects.</summary>
    public bool LogOnConnect
    {
        get => Get("LogOnConnect") == "1";
        set => Set("LogOnConnect", value ? "1" : "0");
    }

    /// <summary>Notify of tells (and other matching lines) while azMUD is in the background. On by default.</summary>
    public bool NotifyTells
    {
        get => Get("NotifyTells") != "0";
        set => Set("NotifyTells", value ? "1" : "0");
    }

    /// <summary>Play the MUD's bell (and #BEEP) while azMUD is in front, as the desktop does. On by default.</summary>
    public bool PlayBell
    {
        get => Get("PlayBell") != "0";
        set => Set("PlayBell", value ? "1" : "0");
    }

    /// <summary>Only when the MUD sends its chime (a bell) with the line: tells ring, channel chatter does not.</summary>
    public bool NotifyNeedsChime
    {
        get => Get("NotifyNeedsChime") != "0";
        set => Set("NotifyNeedsChime", value ? "1" : "0");
    }

    /// <summary>What to notify of: one regular expression per line (case ignored); empty: <see cref="Notifications.DefaultPatterns"/>.</summary>
    public string NotifyPatterns
    {
        get => Get("NotifyPatterns") is { Length: > 0 } patterns ? patterns : Notifications.DefaultPatterns;
        set => Set("NotifyPatterns", value.Trim() == Notifications.DefaultPatterns || value.Trim().Length == 0 ? null : value.Replace("\r\n", "\n").Trim());
    }

    /// <summary>Off: long lines run past the right edge (the output scrolls sideways).</summary>
    public bool WordWrap
    {
        get => Get("WordWrap") != "0";
        set => Set("WordWrap", value ? "1" : "0");
    }

    /// <summary>Wrap at the window's width; off: at <see cref="WrapColumn"/>.</summary>
    public bool AutoWrap
    {
        get => Get("AutoWrap") != "0";
        set => Set("AutoWrap", value ? "1" : "0");
    }

    public int WrapColumn
    {
        get => Math.Clamp(GetInt("WrapCol", 80), 20, 1000);
        set => SetInt("WrapCol", Math.Clamp(value, 20, 1000));
    }

    /// <summary>The most times the same command is sent in a row before <see cref="SpamCommand"/> goes in between; 0 is off.</summary>
    public int SpamLimit
    {
        get => Math.Max(0, GetInt("SpamLimit", 0));
        set => SetInt("SpamLimit", Math.Max(0, value));
    }

    /// <summary>Commands shorter than this are not counted.</summary>
    public int SpamMinLength
    {
        get => Math.Max(0, GetInt("SpamLen", 0));
        set => SetInt("SpamLen", Math.Max(0, value));
    }

    /// <summary>The command sent in between (typically <c>look</c>).</summary>
    public string SpamCommand
    {
        get => Get("SpamCommand") ?? "";
        set => Set("SpamCommand", value.Trim());
    }
}
