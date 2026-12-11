using System.Text.RegularExpressions;
using AzMud.ZScript.Patterns;

namespace AzMud.App.ViewModels;

// The checks that need no editor: a trigger pattern compiled as the trigger processor does, and Lua's syntax. Kept apart
// from CompiledCode.cs so the touch app (AzMud.Mobile) can share them with the settings assistant.

public static partial class ScriptAnalysis
{
    /// <summary>The .NET regex for a trigger pattern (as the trigger processor compiles it), or the error.</summary>
    public static (string? Regex, string? Error) CompilePattern(string pattern, bool isRegex, bool verbatim = false)
    {
        try
        {
            var compiler = new PatternCompiler();
            var source = verbatim ? Regex.Escape(pattern) : isRegex ? compiler.TranslateRegex(pattern).Regex : compiler.Translate(pattern).Regex;
            _ = new Regex(source, RegexOptions.CultureInvariant, PatternCompiler.MatchTimeout); // validates
            return (source, null);
        }
        catch (ArgumentException ex)
        {
            return (null, ex.Message);
        }
    }
}

/// <summary>Checks Lua syntax by loading (not running) the chunk in a bare Lua state.</summary>
public static partial class LuaSyntax
{
    public sealed record LuaError(int Line, string Message);

    public static LuaError? Check(string script)
    {
        try
        {
            using var lua = new KeraLua.Lua(openLibs: false);
            var status = lua.LoadString(script, "script");
            if (status == KeraLua.LuaStatus.OK) return null;
            var message = lua.ToString(-1) ?? "syntax error";
            var m = LineRegex().Match(message);
            var line = m.Success && int.TryParse(m.Groups[1].Value, out var l) ? l : 1;
            return new LuaError(line, m.Success ? message[(m.Index + m.Length)..].Trim() : message);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            return null; // no Lua runtime: nothing to report
        }
    }

    [GeneratedRegex(@"^\[string ""script""\]:(\d+):")]
    private static partial Regex LineRegex();
}
