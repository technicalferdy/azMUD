using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace AzMud.ZScript.Patterns;

/// <summary>What a pattern needs from its environment at compile time.</summary>
public interface IPatternEnvironment
{
    /// <summary>
    /// The items a <c>@var</c> reference in a pattern matches: the items of a string list, the keys of a record, or
    /// the value itself. Null if the variable does not exist (the text is then matched literally).
    /// </summary>
    IReadOnlyList<string>? GetVariableItems(string name);

    /// <summary>Evaluates a <c>%%function(...)</c> call embedded in a pattern.</summary>
    string CallFunction(string call);

    /// <summary>The direction commands matched by <c>%t</c> (e.g. <c>n</c>, <c>north</c>, ...).</summary>
    IEnumerable<string> DirectionCommands { get; }
}

/// <summary>The result of translating a trigger pattern to a .NET regular expression.</summary>
/// <param name="Regex">The .NET regex source.</param>
/// <param name="Variables">Names of <c>@variables</c> the pattern depends on (recompile when they change).</param>
/// <param name="CaptureVariables">Variable paths assigned by <c>&amp;var</c> captures (group names are encoded with <see cref="PatternCompiler.EncodeCaptureVariable"/>).</param>
/// <param name="GroupCount">Number of numbered groups (<c>%1..%n</c>).</param>
public sealed record TranslatedPattern(string Regex, IReadOnlyList<string> Variables, IReadOnlyList<string> CaptureVariables, int GroupCount)
{
    /// <summary>The pattern uses <c>%t</c> (the direction commands), so it changes when the directions change.</summary>
    public bool UsesDirections { get; init; }
}

/// <summary>
/// Translates zMUD/cMUD trigger patterns (docs/reference/zscript-language.md §9.1) and PCRE regex triggers into
/// .NET regular expressions.
/// </summary>
/// <remarks>
/// <para>Every capture group is emitted with an explicit number (<c>(?&lt;1&gt;...)</c>) so that <c>%1..%99</c> follow
/// cMUD's rule of counting opening parentheses from the left, including <c>&amp;var</c> captures and named groups
/// (in .NET, named groups would otherwise be numbered after all unnamed ones).</para>
/// <para><c>&amp;VarName</c> captures become an extra named group <c>azmudvar_...</c> (see
/// <see cref="EncodeCaptureVariable"/>), reported in <see cref="AzMud.Core.Scripting.CompiledPattern.VariableCaptures"/>;
/// the host assigns those groups to variables when the trigger fires.
/// <c>($name:pattern)</c> and regex <c>(?&lt;name&gt;...)</c> groups become named groups that the host passes to the
/// script as <c>$name</c> locals.</para>
/// <para>zMUD <c>*</c> is greedy (<c>.*</c>). <c>%d %n %w %a %s %x %p [range]</c> match one or more characters;
/// <c>%y</c> and <c>%q</c> may match none.</para>
/// </remarks>
public sealed class PatternCompiler
{
    /// <summary>Prefix of the named groups created for <c>&amp;var</c> captures.</summary>
    public const string CaptureVariablePrefix = "azmudvar_";

    /// <summary>Guards against catastrophic backtracking in user patterns.</summary>
    public static TimeSpan MatchTimeout { get; } = TimeSpan.FromSeconds(1);

    private readonly IPatternEnvironment? _env;

    public PatternCompiler(IPatternEnvironment? environment = null) => _env = environment;

    /// <summary>Encodes a variable path (<c>char.Gold</c>) as a .NET group name.</summary>
    public static string EncodeCaptureVariable(string path)
    {
        var sb = new StringBuilder(CaptureVariablePrefix);
        foreach (var c in path)
        {
            if (char.IsAsciiLetterOrDigit(c)) sb.Append(c);
            else sb.Append('_').Append(((int)c).ToString("X4", CultureInfo.InvariantCulture));
        }
        return sb.ToString();
    }

    /// <summary>Decodes a group name made by <see cref="EncodeCaptureVariable"/>, or returns null.</summary>
    public static string? DecodeCaptureVariable(string groupName)
    {
        if (!groupName.StartsWith(CaptureVariablePrefix, StringComparison.Ordinal)) return null;
        var sb = new StringBuilder();
        for (var i = CaptureVariablePrefix.Length; i < groupName.Length; i++)
        {
            if (groupName[i] == '_' && i + 4 < groupName.Length &&
                int.TryParse(groupName.AsSpan(i + 1, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var code))
            {
                sb.Append((char)code);
                i += 4;
                continue;
            }
            sb.Append(groupName[i]);
        }
        return sb.ToString();
    }

    public Regex Compile(string pattern, bool regexMode, bool caseSensitive)
    {
        var t = regexMode ? TranslateRegex(pattern) : Translate(pattern);
        var options = RegexOptions.CultureInvariant | (caseSensitive ? RegexOptions.None : RegexOptions.IgnoreCase);
        return new Regex(t.Regex, options, MatchTimeout);
    }

    // ================================================================== zMUD patterns

    /// <summary>Translates a zMUD/cMUD pattern.</summary>
    public TranslatedPattern Translate(string pattern)
    {
        var state = new State();
        var sb = new StringBuilder();
        if (pattern == "$") return new TranslatedPattern("^$", [], [], 0);
        var i = 0;
        if (pattern.StartsWith('^'))
        {
            sb.Append('^');
            i = 1;
        }
        TranslateZMud(pattern, i, pattern.Length, sb, state);
        while (state.Closers.Count > 0) sb.Append(state.Closers.Pop());
        return new TranslatedPattern(sb.ToString(), state.Variables, state.CaptureVariables, state.Groups) { UsesDirections = state.UsesDirections };
    }

    private sealed class State
    {
        public bool UsesDirections;
        public int Groups;
        public readonly Stack<string> Closers = new();
        public readonly List<string> Variables = new();
        public readonly List<string> CaptureVariables = new();

        /// <summary>The output length right after the last <c>*</c>: a <c>*</c> right after it adds nothing (<c>***</c> is <c>.*</c>).</summary>
        public int StarEnd = -1;
    }

    private void TranslateZMud(string p, int i, int end, StringBuilder sb, State st)
    {
        while (i < end)
        {
            var c = p[i];
            switch (c)
            {
                case '~':
                    if (i + 1 < end)
                    {
                        sb.Append(Regex.Escape(p[i + 1].ToString()));
                        i += 2;
                    }
                    else
                    {
                        sb.Append('~');
                        i++;
                    }
                    continue;
                case '*':
                    // .*.* matches what .* matches (there is no group between them), with far less backtracking.
                    if (sb.Length != st.StarEnd) sb.Append(".*");
                    st.StarEnd = sb.Length;
                    i++;
                    continue;
                case '?':
                    sb.Append('.');
                    i++;
                    continue;
                case '%':
                    i = TranslatePercent(p, i, end, sb, st);
                    continue;
                case '[':
                {
                    var close = FindClassClose(p, i, end);
                    if (close < 0) break;
                    sb.Append(CharClass(p[(i + 1)..close])).Append('+');
                    i = close + 1;
                    continue;
                }
                case '{':
                {
                    var close = FindClose(p, i, end, '{', '}');
                    if (close < 0) break;
                    sb.Append(Alternatives(p[(i + 1)..close], st));
                    i = close + 1;
                    continue;
                }
                case '(':
                {
                    st.Groups++;
                    var n = st.Groups;
                    // ($name:pattern) → capture into local $name
                    if (i + 1 < end && p[i + 1] == '$')
                    {
                        var j = i + 2;
                        while (j < end && (char.IsLetterOrDigit(p[j]) || p[j] == '_')) j++;
                        if (j < end && p[j] == ':' && j > i + 2)
                        {
                            sb.Append($"(?<{n}>(?<{p[(i + 2)..j]}>");
                            st.Closers.Push("))");
                            i = j + 1;
                            continue;
                        }
                    }
                    sb.Append($"(?<{n}>");
                    st.Closers.Push(")");
                    i++;
                    continue;
                }
                case ')':
                    if (st.Closers.Count > 0) sb.Append(st.Closers.Pop());
                    else sb.Append(@"\)");
                    i++;
                    continue;
                case '&':
                    i = TranslateAmpersand(p, i, end, sb, st);
                    continue;
                case '@':
                {
                    var j = i + 1;
                    while (j < end && (char.IsLetterOrDigit(p[j]) || p[j] is '_' or '/' or '.')) j++;
                    while (j > i + 1 && p[j - 1] is '.' or '/') j--;
                    // Noted as a dependency even when there is no such variable (yet): it may be created, or its class turned on.
                    if (j > i + 1 && _env is not null) st.Variables.Add(p[(i + 1)..j]);
                    if (j > i + 1 && _env?.GetVariableItems(p[(i + 1)..j]) is { } items)
                    {
                        sb.Append(Alternation(items));
                        i = j;
                        continue;
                    }
                    break;
                }
                case '$':
                    sb.Append(i == end - 1 ? "$" : @"(?:\r?\n|$)");
                    i++;
                    continue;
                case '^':
                    sb.Append(@"\^");
                    i++;
                    continue;
            }
            sb.Append(Regex.Escape(c.ToString()));
            i++;
        }
    }

    private int TranslatePercent(string p, int i, int end, StringBuilder sb, State st)
    {
        if (i + 1 >= end)
        {
            sb.Append('%');
            return i + 1;
        }
        var k = p[i + 1];
        if (char.IsAsciiDigit(k))
        {
            // TinTin-style %N: a greedy capture that lands at group N, padding with empty groups (cMUD's ConvertRegEx).
            var j = i + 1;
            while (j < end && char.IsAsciiDigit(p[j])) j++;
            var n = int.Parse(p.AsSpan(i + 1, j - i - 1));
            while (st.Groups + 1 < n)
            {
                st.Groups++;
                sb.Append($"(?<{st.Groups}>)");
            }
            st.Groups++;
            sb.Append($"(?<{st.Groups}>.+)");
            return j;
        }
        switch (char.ToLowerInvariant(k))
        {
            case 'd': sb.Append(@"\d+"); return i + 2;
            case 'n': sb.Append(@"[+-]?\d+"); return i + 2;
            case 'w': sb.Append("[a-zA-Z]+"); return i + 2;
            case 'a': sb.Append("[a-zA-Z0-9]+"); return i + 2;
            case 's': sb.Append(@"\s+"); return i + 2;
            case 'x': sb.Append(@"\S+"); return i + 2;
            case 'y': sb.Append(@"\S*"); return i + 2;
            case 'p': sb.Append(@"[\p{P}\p{S}]+"); return i + 2;
            case 'q': sb.Append(@"[\p{P}\p{S}]*"); return i + 2;
            case 'e': sb.Append(@"\x1B"); return i + 2;
            case 't':
                st.UsesDirections = true;
                sb.Append(DirectionAlternation());
                return i + 2;
            case '*': sb.Append(".*"); return i + 2;
        }
        if (k == '/')
        {
            // %/regex/% embedded regular expression
            var close = p.IndexOf("/%", i + 2, StringComparison.Ordinal);
            if (close > 0 && close < end)
            {
                sb.Append(TranslateRegexInto(p[(i + 2)..close], st));
                return close + 2;
            }
        }
        if (k == '%' && i + 2 < end && char.IsLetter(p[i + 2]))
        {
            // %%function(args) → match the function result literally
            var j = i + 2;
            while (j < end && char.IsLetterOrDigit(p[j])) j++;
            if (j < end && p[j] == '(')
            {
                var close = FindClose(p, j, end, '(', ')');
                if (close > 0)
                {
                    var result = _env?.CallFunction(p[(i + 1)..(close + 1)]) ?? "";
                    sb.Append(Regex.Escape(result));
                    return close + 1;
                }
            }
        }
        sb.Append('%');
        return i + 1;
    }

    private int TranslateAmpersand(string p, int i, int end, StringBuilder sb, State st)
    {
        var j = i + 1;
        // &nn: exactly nn characters
        if (j < end && char.IsAsciiDigit(p[j]))
        {
            var ds = j;
            while (j < end && char.IsAsciiDigit(p[j])) j++;
            if (j >= end || p[j] != '.')
            {
                sb.Append('.').Append('{').Append(p[ds..j]).Append('}');
                return j;
            }
            j = ds; // &7.Gold: database record target
        }
        // optional wildcard: %x, [range] or *
        var wildcard = ".*";
        if (j + 1 < end && p[j] == '%' && char.IsLetter(p[j + 1]))
        {
            var sub = new StringBuilder();
            TranslatePercent(p, j, j + 2, sub, st);
            wildcard = sub.ToString();
            j += 2;
        }
        else if (j < end && p[j] == '[')
        {
            var close = FindClassClose(p, j, end);
            if (close > 0)
            {
                wildcard = CharClass(p[(j + 1)..close]) + "+";
                j = close + 1;
            }
        }
        else if (j < end && p[j] == '*') j++;

        string? name = null;
        if (j < end && p[j] == '{')
        {
            var close = p.IndexOf('}', j);
            if (close > j + 1 && close < end)
            {
                name = p[(j + 1)..close];
                j = close + 1;
            }
        }
        else
        {
            var ns = j;
            while (j < end && (char.IsLetterOrDigit(p[j]) || p[j] is '_' or '.')) j++;
            while (j > ns && p[j - 1] == '.') j--;
            if (j > ns) name = p[ns..j];
        }
        if (name is null)
        {
            sb.Append('&');
            return i + 1;
        }
        st.Groups++;
        st.CaptureVariables.Add(name);
        sb.Append($"(?<{st.Groups}>(?<{EncodeCaptureVariable(name)}>{wildcard}))");
        return j;
    }

    private string Alternatives(string content, State st)
    {
        if (content.StartsWith('^'))
        {
            var neg = Alternatives(content[1..], st);
            return "(?!" + neg + ")";
        }
        var items = new List<string>();
        foreach (var part in SplitAlternatives(content))
        {
            if (part.Length > 1 && part[0] == '@' && _env is not null) st.Variables.Add(part[1..]); // also when missing: see '@' above
            if (part.StartsWith('@') && _env?.GetVariableItems(part[1..]) is { } list)
            {
                items.AddRange(list);
                continue;
            }
            items.Add(Unescape(part));
        }
        return Alternation(items);
    }

    private static IEnumerable<string> SplitAlternatives(string s)
    {
        var start = 0;
        for (var i = 0; i < s.Length; i++)
        {
            if (s[i] == '~')
            {
                i++;
                continue;
            }
            if (s[i] != '|') continue;
            yield return s[start..i];
            start = i + 1;
        }
        yield return s[start..];
    }

    private static string Unescape(string s)
    {
        if (!s.Contains('~')) return s;
        var sb = new StringBuilder();
        for (var i = 0; i < s.Length; i++)
        {
            if (s[i] == '~' && i + 1 < s.Length) i++;
            sb.Append(s[i]);
        }
        return sb.ToString();
    }

    /// <summary>A non-capturing alternation of literal strings, longest first so that prefixes do not shadow longer items.</summary>
    private static string Alternation(IEnumerable<string> items)
    {
        var list = items.Where(s => s.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(s => s.Length).Select(Regex.Escape).ToList();
        return list.Count == 0 ? "(?!)" : "(?:" + string.Join('|', list) + ")";
    }

    private string DirectionAlternation()
    {
        var dirs = _env?.DirectionCommands ?? ["n", "s", "e", "w", "ne", "nw", "se", "sw", "u", "d", "north", "south", "east", "west",
            "northeast", "northwest", "southeast", "southwest", "up", "down"];
        return @"\b" + Alternation(dirs) + @"\b";
    }

    private static string CharClass(string content)
    {
        var sb = new StringBuilder("[");
        var i = 0;
        if (content.StartsWith('^'))
        {
            sb.Append('^');
            i = 1;
        }
        for (; i < content.Length; i++)
        {
            var c = content[i];
            if (c == '~' && i + 1 < content.Length)
            {
                c = content[++i];
                sb.Append('\\').Append(c);
                continue;
            }
            // Wildcard classes inside a range (cMUD 3.34: [%w ] matches "ab cd").
            if (c == '%' && i + 1 < content.Length && PercentClass(content[i + 1]) is { } cls)
            {
                sb.Append(cls);
                i++;
                continue;
            }
            if (c is '\\' or '[' or ']' or '^') sb.Append('\\');
            sb.Append(c);
        }
        return sb.Append(']').ToString();
    }

    private static string? PercentClass(char k) => char.ToLowerInvariant(k) switch
    {
        'd' => @"\d",
        'w' => "a-zA-Z",
        'a' => "a-zA-Z0-9",
        's' => @"\s",
        'x' => @"\S",
        'p' => @"\p{P}\p{S}",
        _ => null,
    };

    private static int FindClassClose(string p, int open, int end)
    {
        for (var i = open + 1; i < end; i++)
        {
            if (p[i] == '~') { i++; continue; }
            if (p[i] == ']') return i > open + 1 ? i : -1;
        }
        return -1;
    }

    private static int FindClose(string p, int open, int end, char o, char c)
    {
        var depth = 0;
        for (var i = open; i < end; i++)
        {
            if (p[i] == '~') { i++; continue; }
            if (p[i] == o) depth++;
            else if (p[i] == c && --depth == 0) return i;
        }
        return -1;
    }

    // ================================================================== regex patterns

    /// <summary>
    /// Adapts a PCRE regex trigger pattern for .NET: explicit group numbering (PCRE numbering), cMUD
    /// <c>(?Var:...)</c> variable captures, <c>@var</c> expansion, <c>%e</c> for ESC, and PCRE-only syntax
    /// (<c>\Q..\E</c>, <c>(?P&lt;n&gt;)</c>, <c>\g{n}</c>, <c>\x{hh}</c>, <c>\H</c>, POSIX classes, possessive quantifiers),
    /// and the escapes cMUD's #REGEX help defines: <c>\a</c> a letter, <c>\h</c> a hex digit, <c>\p</c> the pipe.
    /// </summary>
    public TranslatedPattern TranslateRegex(string pattern)
    {
        var st = new State();
        var body = TranslateRegexInto(pattern, st);
        // Unbalanced groups are left unbalanced so that the regex engine reports the error.
        return new TranslatedPattern(body, st.Variables, st.CaptureVariables, st.Groups) { UsesDirections = st.UsesDirections };
    }

    private string TranslateRegexInto(string p, State st)
    {
        var sb = new StringBuilder();
        var depthAtStart = st.Closers.Count;
        var i = 0;
        var inClass = false;
        while (i < p.Length)
        {
            var c = p[i];
            if (c == '\\' && i + 1 < p.Length)
            {
                var n = p[i + 1];
                if (!inClass && n == 'Q')
                {
                    var e = p.IndexOf(@"\E", i + 2, StringComparison.Ordinal);
                    var lit = e < 0 ? p[(i + 2)..] : p[(i + 2)..e];
                    sb.Append(Regex.Escape(lit));
                    i = e < 0 ? p.Length : e + 2;
                    continue;
                }
                // cMUD's #REGEX escapes that .NET reads differently: \a "a letter (matches a-zA-Z)", \h "a hex
                // character (0-9A-F)" and \p "the | pipe character" (\p{...} is still a Unicode property).
                if (n == 'a')
                {
                    sb.Append(inClass ? "a-zA-Z" : "[a-zA-Z]");
                    i += 2;
                    continue;
                }
                if (n == 'h')
                {
                    sb.Append(inClass ? "0-9A-F" : "[0-9A-F]");
                    i += 2;
                    continue;
                }
                if (n == 'p' && (i + 2 >= p.Length || p[i + 2] != '{'))
                {
                    sb.Append(@"\|");
                    i += 2;
                    continue;
                }
                if (n == 'H' && !inClass)
                {
                    sb.Append(@"[^ \t]");
                    i += 2;
                    continue;
                }
                if (n == 'x' && i + 2 < p.Length && p[i + 2] == '{')
                {
                    var close = p.IndexOf('}', i + 3);
                    if (close > 0 && int.TryParse(p.AsSpan(i + 3, close - i - 3), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var code))
                    {
                        sb.Append($@"\u{code:X4}");
                        i = close + 1;
                        continue;
                    }
                }
                if (n == 'g' && !inClass && i + 2 < p.Length)
                {
                    var j = i + 2;
                    var braced = p[j] == '{';
                    if (braced) j++;
                    var ds = j;
                    while (j < p.Length && char.IsAsciiDigit(p[j])) j++;
                    if (j > ds && (!braced || j < p.Length && p[j] == '}'))
                    {
                        sb.Append('\\').Append(p[ds..j]);
                        i = braced ? j + 1 : j;
                        continue;
                    }
                }
                sb.Append(c).Append(n);
                i += 2;
                continue;
            }
            if (inClass)
            {
                if (c == '[' && i + 1 < p.Length && p[i + 1] == ':')
                {
                    var close = p.IndexOf(":]", i + 2, StringComparison.Ordinal);
                    if (close > 0)
                    {
                        sb.Append(PosixClass(p[(i + 2)..close]));
                        i = close + 2;
                        continue;
                    }
                }
                if (c == ']') inClass = false;
                sb.Append(c);
                i++;
                continue;
            }
            switch (c)
            {
                case '[':
                    inClass = true;
                    sb.Append(c);
                    i++;
                    if (i < p.Length && p[i] == '^') { sb.Append('^'); i++; }
                    if (i < p.Length && p[i] == ']') { sb.Append(@"\]"); i++; }
                    continue;
                case '(':
                    i = RegexGroup(p, i, sb, st);
                    continue;
                case ')':
                    sb.Append(st.Closers.Count > depthAtStart ? st.Closers.Pop() : ")");
                    i++;
                    continue;
                case '*' or '+' or '?' or '}':
                    sb.Append(c);
                    i++;
                    if (i < p.Length && p[i] == '+') i++; // possessive quantifier → greedy
                    continue;
                case '~' when i + 1 < p.Length && p[i + 1] == '@':
                    sb.Append('@');
                    i += 2;
                    continue;
                case '%' when i + 1 < p.Length && p[i + 1] is 'e' or 'E':
                    sb.Append(@"\x1B");
                    i += 2;
                    continue;
                case '@':
                {
                    var j = i + 1;
                    while (j < p.Length && (char.IsLetterOrDigit(p[j]) || p[j] is '_' or '/')) j++;
                    if (j > i + 1 && _env is not null) st.Variables.Add(p[(i + 1)..j]);
                    if (j > i + 1 && _env?.GetVariableItems(p[(i + 1)..j]) is { } items)
                    {
                        sb.Append("(?:").Append(string.Join('|', items)).Append(')');
                        i = j;
                        continue;
                    }
                    break;
                }
            }
            sb.Append(c);
            i++;
        }
        return sb.ToString();
    }

    private static int RegexGroup(string p, int i, StringBuilder sb, State st)
    {
        if (i + 1 < p.Length && p[i + 1] == '?')
        {
            var rest = p.AsSpan(i + 2);
            // Named groups: (?<name>...) (?'name'...) (?P<name>...)
            string? name = null;
            var consumed = 0;
            if (rest.StartsWith("P<") || rest.Length > 1 && rest[0] == '<' && rest[1] is not ('=' or '!') || rest.StartsWith("'"))
            {
                var start = rest[0] == 'P' ? 2 : 1;
                var closeChar = rest[start - 1] == '\'' ? '\'' : '>';
                var close = rest[start..].IndexOf(closeChar);
                if (close > 0)
                {
                    name = rest.Slice(start, close).ToString();
                    consumed = 2 + start + close + 1;
                }
            }
            else if (rest.StartsWith("P="))
            {
                var close = rest.IndexOf(')');
                if (close > 2)
                {
                    sb.Append(@"\k<").Append(rest[2..close]).Append('>');
                    return i + 2 + close + 1;
                }
            }
            else if (rest.Length > 0 && (char.IsLetter(rest[0]) || rest[0] == '_'))
            {
                // cMUD (?Varname:exp) capture into a variable; (?i) (?i:...) (?-i) flag groups stay as they are.
                var j = 0;
                while (j < rest.Length && (char.IsLetterOrDigit(rest[j]) || rest[j] is '_' or '.')) j++;
                var word = rest[..j].ToString();
                var isFlags = word.All(ch => ch is 'i' or 'm' or 's' or 'x' or 'n');
                if (j < rest.Length && rest[j] == ':' && !isFlags)
                {
                    st.Groups++;
                    st.CaptureVariables.Add(word);
                    sb.Append($"(?<{st.Groups}>(?<{EncodeCaptureVariable(word)}>");
                    st.Closers.Push("))");
                    return i + 2 + j + 1;
                }
            }
            if (name is not null)
            {
                st.Groups++;
                if (int.TryParse(name, out _)) sb.Append($"(?<{st.Groups}>");
                else sb.Append($"(?<{st.Groups}>(?<{name}>");
                st.Closers.Push(int.TryParse(name, out _) ? ")" : "))");
                return i + consumed;
            }
            // Non-capturing or special group: keep as is.
            sb.Append("(?");
            st.Closers.Push(")");
            return i + 2;
        }
        st.Groups++;
        sb.Append($"(?<{st.Groups}>");
        st.Closers.Push(")");
        return i + 1;
    }

    private static string PosixClass(string name) => name switch
    {
        "alpha" => "a-zA-Z",
        "digit" => "0-9",
        "alnum" => "a-zA-Z0-9",
        "upper" => "A-Z",
        "lower" => "a-z",
        "space" => @"\s",
        "blank" => @" \t",
        "punct" => @"\p{P}",
        "xdigit" => "0-9A-Fa-f",
        "word" => @"\w",
        "cntrl" => @"\x00-\x1F",
        "print" => @"\x20-\x7E",
        "graph" => @"\x21-\x7E",
        _ => "",
    };
}
