using System.Text;
using System.Text.RegularExpressions;
using AzMud.Core.Model;
using AzMud.Core.Text;

namespace AzMud.App.Claude;

/// <summary>A line of the scrollback as Claude sees it: plain, and with its colours marked (<c>[red]text[/]</c>).</summary>
public sealed record ClaudeScrollbackLine(string Text, string Colored);

/// <summary>A variable as Claude sees it.</summary>
/// <param name="Package">The loaded package or module it belongs to ("" for the session's own settings).</param>
public sealed record ClaudeVariableInfo(string Name, string Value, string Type, string ClassPath, string Package = "");

/// <summary>A setting as Claude sees it (<c>list_settings</c>, <c>get_setting</c>): its kind, name, class and fields.</summary>
/// <param name="Id">The setting's own id (<see cref="SettingItem.Id"/>): how an update or delete names it.</param>
/// <param name="Item">A detached copy of the setting as edited (an update starts from it); null for a description only.</param>
/// <param name="Package">The loaded package or module it belongs to ("" for the session's own settings; <see cref="ClaudeContextSnapshot.PackageOf"/>).</param>
public sealed record ClaudeSettingInfo(string Kind, string Name, string ClassPath, bool Enabled, string? Language, string? Script,
    IReadOnlyList<KeyValuePair<string, string>> Fields, string Id = "", SettingItem? Item = null, string Package = "")
{
    /// <summary>The package as Claude reads it: its name, or <c>session</c>.</summary>
    public string PackageName => Package.Length > 0 ? Package : ClaudeContextSnapshot.SessionPackage;
}

/// <summary>The session as Claude sees it (<c>get_session_info</c>).</summary>
public sealed record ClaudeSessionInfo(string SessionName, string Host, int Port, bool Connected, bool GmcpActive,
    IReadOnlyList<KeyValuePair<string, string>> Gmcp, bool MapperOpen, char CommandChar, char SeparatorChar, char VariableChar,
    bool ZMudCompatible, string MapInfo = "")
{
    public static ClaudeSessionInfo Offline(string name) => new(name, "", 0, false, false, [], false, '#', ';', '@', false);
}

/// <summary>
/// What Claude may read during one run, taken on the UI thread when Generate is pressed, so the tools (which answer on a
/// background thread) never touch the live session, and what is sent is what was there then. The scrollback is null when
/// the session's "Let Claude see the scrollback" preference is off.
/// </summary>
public sealed partial class ClaudeContextSnapshot
{
    public required ClaudeSessionInfo Session { get; init; }

    /// <summary>The recent output, oldest first (masked: <see cref="ScrollbackMasker"/>); null when Claude may not see it.</summary>
    public IReadOnlyList<ClaudeScrollbackLine>? Scrollback
    {
        get => _scrollback?.Value;
        init => _scrollback = new Lazy<IReadOnlyList<ClaudeScrollbackLine>?>(value);
    }

    /// <summary>
    /// The scrollback made when Claude first asks for it, off the UI thread (the masking and the colour names): the UI
    /// thread only copies the lines. Null result: Claude may not see it.
    /// </summary>
    public Func<IReadOnlyList<ClaudeScrollbackLine>?> ScrollbackSource
    {
        init => _scrollback = new Lazy<IReadOnlyList<ClaudeScrollbackLine>?>(value, LazyThreadSafetyMode.ExecutionAndPublication);
    }

    private readonly Lazy<IReadOnlyList<ClaudeScrollbackLine>?>? _scrollback;

    public IReadOnlyList<ClaudeVariableInfo> Variables { get; init; } = [];

    /// <summary>Every setting in the package editor as edited (drafts included), in tree order.</summary>
    public IReadOnlyList<ClaudeSettingInfo> Settings { get; init; } = [];

    /// <summary>The class paths that exist (<c>Combat/Healing</c>).</summary>
    public IReadOnlyList<string> Classes { get; init; } = [];

    /// <summary>The loaded packages and modules (top-level classes); everything else is the session's own.</summary>
    public IReadOnlyList<string> Packages { get; init; } = [];

    /// <summary>The package of a class path: its top-level class when that is a package, else "" (the session).</summary>
    public string PackageOfClass(string classPath)
    {
        var top = classPath.Split('/')[0];
        return Packages.FirstOrDefault(p => string.Equals(p, top, StringComparison.OrdinalIgnoreCase)) ?? "";
    }

    /// <summary>Where new settings go unless a proposal names a class ("" = the top level).</summary>
    public string TargetClass { get; init; } = "";

    /// <summary>The language new settings are written in unless the proposal says otherwise (the <c>ClaudeLanguage</c> preference).</summary>
    public ScriptLanguage DefaultLanguage { get; init; } = ScriptLanguage.ZScript;

    /// <summary>Settings are checked with zMUD's operators (the session's zMUD compatibility).</summary>
    public bool ZMudCompatible => Session.ZMudCompatible;

    private Dictionary<ClaudeSettingInfo, string>? _shortIds;

    /// <summary>
    /// The id Claude sees for a setting: the start of its id, as long as it takes to be unique (8 characters or more), so
    /// list_settings stays short; <see cref="FindById"/> takes it or the whole id.
    /// </summary>
    public string ShortId(ClaudeSettingInfo setting)
    {
        if (_shortIds is null)
        {
            var map = new Dictionary<ClaudeSettingInfo, string>(ReferenceEqualityComparer.Instance);
            var all = Settings.Where(x => x.Id.Length > 0).ToList();
            foreach (var x in all)
            {
                var length = Math.Min(8, x.Id.Length);
                while (length < x.Id.Length && all.Any(y => !ReferenceEquals(x, y) && y.Id.StartsWith(x.Id[..length], StringComparison.Ordinal))) length++;
                map[x] = x.Id[..length];
            }
            _shortIds = map;
        }
        return _shortIds.TryGetValue(setting, out var id) ? id : setting.Id;
    }

    /// <summary>The setting with this id (the whole id, or the start <see cref="ShortId"/> gives when it is unique); null when none.</summary>
    public ClaudeSettingInfo? FindById(string id)
    {
        id = id.Trim();
        if (id.Length == 0) return null;
        var exact = Settings.FirstOrDefault(x => x.Id == id);
        if (exact is not null) return exact;
        var matches = Settings.Where(x => x.Id.Length > 0 && x.Id.StartsWith(id, StringComparison.OrdinalIgnoreCase)).Take(2).ToList();
        return matches.Count == 1 && id.Length >= 6 ? matches[0] : null;
    }

    /// <summary>What Claude reads as the package of the session's own settings (not in a loaded package or module).</summary>
    public const string SessionPackage = "session";

    /// <summary>
    /// The package a setting belongs to: the top-level class that holds it, when that is a loaded package
    /// (<see cref="AzMud.App.Services.PackageLoader.PackageExtension"/>) or a cMUD module; "" for the session's own settings.
    /// </summary>
    public static string PackageOf(SettingItem item)
    {
        SettingItem top = item;
        while (top.Parent is { IsRoot: false } parent) top = parent;
        return top is ClassFolder folder && top.Parent is not null && IsPackage(folder) ? folder.Name : "";
    }

    /// <summary>A top-level class that is a package: loaded from a package file, or a cMUD module.</summary>
    public static bool IsPackage(ClassFolder folder) =>
        folder.GetExtension(AzMud.App.Services.PackageLoader.PackageExtension) is not null || folder.ObjectType == ClassObjectType.Module;

    /// <summary>
    /// Whether <paramref name="package"/> (a name Claude gave: a package's name, or <c>session</c>) names
    /// <paramref name="actual"/> ("" for the session).
    /// </summary>
    public static bool IsInPackage(string actual, string? package)
    {
        if (package is not { Length: > 0 }) return true;
        var p = package.Trim();
        return actual.Length == 0
            ? string.Equals(p, SessionPackage, StringComparison.OrdinalIgnoreCase)
            : string.Equals(actual, p, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The name a kind has for Claude (<c>alias</c>, <c>statusbar</c>…).</summary>
    public static string KindName(SettingKind kind) => kind switch
    {
        SettingKind.StatusBar => "statusbar",
        SettingKind.TabWord => "tabword",
        var k => k.ToString().ToLowerInvariant(),
    };

    /// <summary>The settings of <paramref name="kind"/> (any when null) in <paramref name="classPath"/> and its sub-classes (any when null).</summary>
    public IEnumerable<ClaudeSettingInfo> SettingsOf(string? kind, string? classPath, string? package = null) =>
        Settings.Where(s => (kind is null || string.Equals(s.Kind, kind, StringComparison.OrdinalIgnoreCase))
                            && (classPath is null || IsIn(s.ClassPath, classPath)) && IsInPackage(s.Package, package));

    /// <summary><paramref name="path"/> is <paramref name="classPath"/> or inside it.</summary>
    public static bool IsIn(string path, string classPath)
    {
        var c = classPath.Trim('/');
        return c.Length == 0 || string.Equals(path, c, StringComparison.OrdinalIgnoreCase)
               || path.StartsWith(c + "/", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// A setting as Claude sees it. Variables whose name looks like a password (<c>pass</c>, <c>pwd</c>, <c>secret</c>,
    /// <c>token</c>) show their value as hidden.
    /// </summary>
    public static ClaudeSettingInfo Describe(SettingItem item, string classPath, string package = "")
    {
        var fields = new List<KeyValuePair<string, string>>();
        void F(string key, string? value)
        {
            if (!string.IsNullOrEmpty(value)) fields.Add(new(key, value));
        }
        string? script = null;
        string? language = null;
        if (item is ScriptedSetting s)
        {
            script = s.Script;
            language = s.Language == ScriptLanguage.Lua ? "lua" : "zscript";
        }
        switch (item)
        {
            case Alias a:
                if (a.IsRegex) F("regex", "true");
                if (a.Parameters.Count > 0) F("parameters", string.Join(",", a.Parameters));
                break;
            case Trigger t:
                F("pattern", t.Pattern);
                if (t.PatternType == TriggerPatternType.Regex) F("regex", "true");
                if (t.TriggerType != TriggerConditionType.Pattern) F("type", t.TriggerType.ToString());
                if (t.Flags != TriggerFlags.Default) F("flags", t.Flags.ToString());
                if (t.Conditions.Count > 0) F("states", (t.Conditions.Count + 1).ToString(System.Globalization.CultureInfo.InvariantCulture));
                break;
            case Variable v:
                F("value", IsSecretName(v.Name) ? "(hidden)" : v.Value);
                if (v.Type != VariableType.Auto) F("type", v.Type.ToString());
                break;
            case Macro m:
                F("key", m.Key);
                break;
            case Button b:
                F("caption", b.Caption);
                if (b.Type != ButtonType.Push) F("type", b.Type.ToString());
                break;
            case EventSetting e:
                F("event", e.EventName);
                if (e.Parameters.Count > 0) F("parameters", string.Join(",", e.Parameters));
                break;
            case FunctionSetting f:
                if (f.Parameters.Count > 0) F("parameters", string.Join(",", f.Parameters));
                break;
            case Alarm al:
                F("time", al.TimeSpec);
                break;
            case PathSetting p:
                F("speedwalk", p.Speedwalk);
                break;
            case Gauge g:
                F("caption", g.Caption);
                F("value", g.ValueExpression);
                F("max", g.MaxExpression);
                break;
            case StatusBarItem st:
                F("expression", st.Expression);
                break;
            case AzMud.Core.Model.MenuItem mi:
                F("caption", mi.Caption);
                break;
        }
        F("comment", item.Comment);
        var kind = KindName(item.Kind);
        var name = item switch
        {
            Trigger t when t.Name.Length == 0 => t.Pattern,
            Button b when b.Name.Length == 0 => b.Caption,
            EventSetting e when e.Name.Length == 0 => e.EventName,
            _ => item.Name,
        };
        return new ClaudeSettingInfo(kind, name, classPath, item.Enabled, language, script, fields, item.Id, Package: package);
    }

    /// <summary><see cref="Describe"/> with the setting itself kept (a detached copy: updates start from it).</summary>
    public static ClaudeSettingInfo DescribeWithItem(SettingItem detached, string classPath, string package = "") =>
        Describe(detached, classPath, package) with { Item = detached };

    /// <summary>A variable name that probably holds a secret.</summary>
    public static bool IsSecretName(string name) => SecretName().IsMatch(name);

    [GeneratedRegex(@"pass|pwd|secret|token|apikey|api_key", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SecretName();
}

/// <summary>
/// Prepares the scrollback for Claude: the newest lines (at most <see cref="MaxLines"/>), plain text and with colour names,
/// with what could be a password masked:
/// <list type="bullet">
/// <item>lines shown while the MUD had input hidden (telnet echo off: the session's password mode);</item>
/// <item>the text after a password prompt on the same line (<c>Password: hunter2</c>, a MUD without echo off with local echo
/// on), and a line of the user's own input right after such a prompt;</item>
/// <item>the session's saved password wherever it appears.</item>
/// </list>
/// </summary>
public static partial class ScrollbackMasker
{
    /// <summary>The most lines ever taken.</summary>
    public const int MaxLines = 1000;

    public const string Mask = "••••••••";

    /// <summary>A masked line's text.</summary>
    public const string HiddenLine = "[line hidden: shown while the MUD asked for a password]";

    /// <summary>
    /// The masked lines. <paramref name="lines"/> are oldest first, each with whether it was shown in password mode;
    /// <paramref name="secrets"/> are texts never to show (the saved password); <paramref name="colorName"/> names a
    /// foreground colour (null: the default colour, left unmarked); at most <paramref name="maxLines"/> (the newest) are
    /// kept.
    /// </summary>
    public static List<ClaudeScrollbackLine> Prepare(IEnumerable<(StyledLine Line, bool PasswordMode)> lines, IEnumerable<string?> secrets,
        Func<RgbColor, string?> colorName, int maxLines = MaxLines)
    {
        var hidden = secrets.Where(s => s is { Length: >= 3 }).Select(s => s!).Distinct().OrderByDescending(s => s.Length).ToList();
        var result = new List<ClaudeScrollbackLine>();
        var afterPrompt = false;
        foreach (var (line, passwordMode) in lines)
        {
            var text = line.Text;
            if (passwordMode || afterPrompt && line.IsLocal)
            {
                result.Add(new ClaudeScrollbackLine(HiddenLine, HiddenLine));
                afterPrompt = false;
                continue;
            }
            afterPrompt = PasswordPromptAtEnd().IsMatch(text);
            if (PasswordWithAnswer().Match(text) is { Success: true } m)
            {
                // The whole line plain: its colours could split the password.
                var masked = Hide(text[..m.Groups["answer"].Index] + Mask, hidden);
                result.Add(new ClaudeScrollbackLine(masked, masked));
                continue;
            }
            result.Add(new ClaudeScrollbackLine(Hide(text, hidden), Hide(Colored(line, colorName), hidden)));
        }
        return result.Count > maxLines ? result[^maxLines..] : result;
    }

    private static string Hide(string text, List<string> secrets)
    {
        foreach (var s in secrets)
            if (text.Contains(s, StringComparison.Ordinal)) text = text.Replace(s, Mask, StringComparison.Ordinal);
        return text;
    }

    /// <summary>The line with each run in a non-default colour as <c>[name]text[/]</c>.</summary>
    public static string Colored(StyledLine line, Func<RgbColor, string?> colorName)
    {
        var sb = new StringBuilder();
        foreach (var run in line.Runs)
        {
            var name = run.Style.Foreground.IsDefault ? null : colorName(run.Style.Foreground);
            if (name is null) sb.Append(run.Text);
            else sb.Append('[').Append(name).Append(']').Append(run.Text).Append("[/]");
        }
        return sb.ToString();
    }

    /// <summary>The ANSI name of <paramref name="color"/> in <paramref name="palette"/> (16 colours, ANSI order), else its hex.</summary>
    public static string ColorName(RgbColor color, IReadOnlyList<RgbColor>? palette)
    {
        if (palette is { Count: 16 })
            for (var i = 0; i < 16; i++)
                if (palette[i].R == color.R && palette[i].G == color.G && palette[i].B == color.B)
                    return (i >= 8 ? "bold " : "") + AnsiNames[i % 8];
        return color.ToHex();
    }

    private static readonly string[] AnsiNames = ["black", "red", "green", "yellow", "blue", "magenta", "cyan", "white"];

    [GeneratedRegex(@"\b(pass(word|phrase|wd)?|pwd|pin)\b[^:?]{0,20}[:?]\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PasswordPromptAtEnd();

    [GeneratedRegex(@"\b(pass(word|phrase|wd)?|pwd)\b[^:?]{0,20}[:?]\s*(?<answer>\S.*)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PasswordWithAnswer();
}
