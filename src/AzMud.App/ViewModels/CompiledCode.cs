using System.Text;
using System.Text.RegularExpressions;
using AzMud.App.Controls;
using AzMud.Core.Model;
using AzMud.ZScript.Patterns;
using AzMud.ZScript.Syntax;

namespace AzMud.App.ViewModels;

/// <summary>A problem found in a script or pattern, for the Compiled Code tab (1-based line and column).</summary>
public sealed record CodeDiagnostic(bool IsError, int Line, int Column, string Message)
{
    public string Text => $"{(IsError ? "error" : "warning")}  line {Line}, col {Column}: {Message}";
}

/// <summary>What the Compiled Code tab shows for a setting.</summary>
public sealed record CompiledCodeResult(
    string Summary,
    IReadOnlyList<CodeDiagnostic> Diagnostics,
    string Tree,
    string? PatternRegex,
    string? PatternError)
{
    public bool HasDiagnostics => Diagnostics.Count > 0;
    public bool HasErrors => Diagnostics.Any(d => d.IsError) || PatternError is not null;
    public bool HasPattern => PatternRegex is not null || PatternError is not null;
}

/// <summary>
/// Parses scripts with AzMud.ZScript's public parser (<see cref="ScriptParser.Parse"/>) and Lua with the Lua compiler,
/// for the script editor's error underlines and the Compiled Code tab; compiles trigger patterns with the
/// <see cref="PatternCompiler"/>.
/// </summary>
public static class ScriptAnalysis
{
    /// <summary>The syntax errors and warnings of <paramref name="script"/> as editor markers.</summary>
    public static IReadOnlyList<EditorMarker> Markers(string? script, ScriptLanguage language)
    {
        if (string.IsNullOrWhiteSpace(script)) return [];
        if (language == ScriptLanguage.Lua)
        {
            var error = LuaSyntax.Check(script);
            if (error is null) return [];
            var (offset, length) = LineSpan(script, error.Line);
            return [new EditorMarker(offset, length, error.Message, true)];
        }
        var parsed = ScriptParser.Parse(script);
        return parsed.Diagnostics
            .Select(d => new EditorMarker(d.Offset, Math.Max(1, d.Length), d.Message, d.Severity == DiagnosticSeverity.Error))
            .ToList();
    }

    /// <summary>The Compiled Code tab for a setting.</summary>
    public static CompiledCodeResult Analyze(SettingNodeViewModel node)
    {
        string? regex = null, patternError = null;
        if (node is TriggerNodeViewModel t && t.TriggerType is TriggerConditionType.Pattern or TriggerConditionType.CommandInput
                or TriggerConditionType.LoopPattern or TriggerConditionType.WithinLines or TriggerConditionType.NextLine
                or TriggerConditionType.Duration or TriggerConditionType.Gmcp or TriggerConditionType.Mxp)
            (regex, patternError) = CompilePattern(t.Pattern, t.PatternType == TriggerPatternType.Regex, t.Verbatim);

        var source = node.CompiledSource;
        if (source is null)
            return new CompiledCodeResult($"{node.KindName} settings have no script.", [], "", regex, patternError);
        if (source.Trim().Length == 0)
            return new CompiledCodeResult("The script is empty.", [], "", regex, patternError);

        if (node.CompiledLanguage == ScriptLanguage.Lua)
        {
            var error = LuaSyntax.Check(source);
            return error is null
                ? new CompiledCodeResult("Lua: compiles without errors.", [], "(Lua chunk compiled by the Lua 5.4 compiler)", regex, patternError)
                : new CompiledCodeResult("Lua: syntax error.", [new CodeDiagnostic(true, error.Line, 1, error.Message)], "", regex, patternError);
        }

        var parsed = ScriptParser.Parse(source);
        var diagnostics = parsed.Diagnostics
            .Select(d => new CodeDiagnostic(d.Severity == DiagnosticSeverity.Error, d.Line, d.Column, d.Message)).ToList();
        var errors = diagnostics.Count(d => d.IsError);
        var warnings = diagnostics.Count - errors;
        var summary = errors == 0 && warnings == 0
            ? $"zScript: {parsed.Root.Statements.Count} statement{(parsed.Root.Statements.Count == 1 ? "" : "s")}, no errors."
            : $"zScript: {Count(errors, "error")}, {Count(warnings, "warning")}.";
        return new CompiledCodeResult(summary, diagnostics, AstPrinter.Print(parsed.Root), regex, patternError);
    }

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

    private static string Count(int n, string what) => $"{n} {what}{(n == 1 ? "" : "s")}";

    private static (int Offset, int Length) LineSpan(string text, int line)
    {
        var offset = 0;
        for (var l = 1; l < line && offset < text.Length; l++)
        {
            var next = text.IndexOf('\n', offset);
            if (next < 0) break;
            offset = next + 1;
        }
        var end = text.IndexOf('\n', offset);
        if (end < 0) end = text.Length;
        return (Math.Min(offset, text.Length), Math.Max(1, end - offset));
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

/// <summary>Prints a zScript syntax tree as an indented outline (the Compiled Code tab).</summary>
public static class AstPrinter
{
    public static string Print(ScriptBlock block)
    {
        var sb = new StringBuilder();
        PrintBlock(sb, block, 0);
        return sb.ToString().TrimEnd();
    }

    private static void PrintBlock(StringBuilder sb, ScriptBlock block, int depth)
    {
        foreach (var statement in block.Statements) PrintStatement(sb, statement, depth);
    }

    private static void Line(StringBuilder sb, int depth, string text) => sb.Append(' ', depth * 2).Append(text).Append('\n');

    private static void PrintStatement(StringBuilder sb, Statement statement, int depth)
    {
        switch (statement)
        {
            case CommandStatement c:
            {
                var typed = string.Equals(c.TypedName, c.Command.Name, StringComparison.OrdinalIgnoreCase) ? "" : $"  (typed #{c.TypedName})";
                Line(sb, depth, $"#{c.Command.Name}{typed}");
                for (var i = 0; i < c.Args.Count; i++) PrintArg(sb, c.Args[i], i + 1, depth + 1);
                foreach (var clause in c.ElseClauses)
                {
                    Line(sb, depth, clause.Condition is null ? "#ELSE" : "#ELSEIF");
                    if (clause.Condition is { } cond) PrintArg(sb, cond, 1, depth + 1);
                    PrintArg(sb, clause.Block, clause.Condition is null ? 1 : 2, depth + 1);
                }
                break;
            }
            case UnknownCommandStatement u:
                Line(sb, depth, $"#{u.Name}  (unknown command) {Short(u.RawArgs)}");
                break;
            case RepeatStatement r:
                Line(sb, depth, $"repeat {r.Count}×");
                PrintBlock(sb, r.Body, depth + 1);
                break;
            case AssignmentStatement a:
                Line(sb, depth, $"assign {a.Target} = {Describe(a.Value)}");
                break;
            case SpeedwalkStatement w:
                Line(sb, depth, $"speedwalk {(w.Reverse ? "reverse " : "")}{w.Path}");
                break;
            case TextStatement t:
                Line(sb, depth, t.FirstWord is { } word
                    ? $"send/alias {word}{(t.Rest.Length > 0 ? " " + Short(t.Rest) : "")}"
                    : $"send {Short(t.Raw)}");
                break;
            default:
                Line(sb, depth, statement.GetType().Name);
                break;
        }
    }

    private static void PrintArg(StringBuilder sb, Arg arg, int index, int depth)
    {
        if (arg.Kind is ParamKind.Command)
        {
            Line(sb, depth, $"arg {index} (script):");
            PrintBlock(sb, arg.Block, depth + 1);
            return;
        }
        Line(sb, depth, $"arg {index} ({arg.Kind.ToString().ToLowerInvariant()}): {Describe(arg)}");
    }

    private static string Describe(Arg arg)
    {
        if (arg.Kind is ParamKind.Expression or ParamKind.Boolean or ParamKind.ExpressionStore or ParamKind.FileNumber
            && arg.Expression is { } e)
            return Expr(e);
        return Short(arg.Raw);
    }

    private static string Expr(Expr e) => e switch
    {
        LiteralExpr l => l.Value.ToString() ?? "",
        WordExpr w => w.Word,
        ConstantWordExpr c => c.Word,
        VariableExpr v => "@" + v.Path + Keys(v.Keys),
        LocalExpr l => "$" + l.Name + Keys(l.Keys),
        ParamExpr p => "%" + p.Index + (p.Rest ? "*" : ""),
        PredefinedExpr p => "%" + p.Name + Keys(p.Keys),
        FunctionCallExpr f => "%" + f.Name + (f.HasParens ? "(" + string.Join(", ", f.Args.Select(a => a.Raw)) + ")" : "") + (f.Function is null ? " [unknown function]" : ""),
        UserFunctionCallExpr u => "@" + u.Path + "(" + string.Join(", ", u.Args.Select(a => a.Raw)) + ")",
        UnaryExpr u => $"({(u.Op == UnaryOp.Not ? "not" : "-")} {Expr(u.Operand)})",
        BinaryExpr b => $"({Op(b.Op)} {Expr(b.Left)} {Expr(b.Right)})",
        ConcatExpr c => "(concat " + string.Join(" ", c.Parts.Select(Expr)) + ")",
        TemplateExpr => "\"…\"",
        _ => e.GetType().Name.Replace("Expr", "", StringComparison.Ordinal).ToLowerInvariant(),
    };

    private static string Keys(IReadOnlyList<KeySegment> keys) =>
        string.Concat(keys.Select(k => "." + (k.Literal ?? (k.Dynamic is { } d ? "(" + Expr(d) + ")" : "?"))));

    private static string Op(BinaryOp op) => op switch
    {
        BinaryOp.Multiply => "*", BinaryOp.Divide => "/", BinaryOp.Modulo => "mod",
        BinaryOp.Add => "+", BinaryOp.Subtract => "-",
        BinaryOp.Equal => "=", BinaryOp.NotEqual => "!=", BinaryOp.Less => "<", BinaryOp.Greater => ">",
        BinaryOp.LessOrEqual => "<=", BinaryOp.GreaterOrEqual => ">=", BinaryOp.Match => "=~", BinaryOp.NotMatch => "!~",
        BinaryOp.And => "and", BinaryOp.Or => "or", BinaryOp.Xor => "xor",
        _ => op.ToString(),
    };

    private static string Short(string text)
    {
        var s = text.ReplaceLineEndings(" ⏎ ");
        return s.Length > 80 ? s[..80] + "…" : s;
    }
}
