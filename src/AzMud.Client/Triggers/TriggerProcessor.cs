using System.Text.RegularExpressions;
using AzMud.Client.Ansi;
using AzMud.Core.Model;
using AzMud.Core.Scripting;
using AzMud.Core.Text;

namespace AzMud.Client.Triggers;

/// <summary>
/// Matches lines against the profile's triggers and runs their scripts, including cMUD multi-state triggers
/// (<see cref="Trigger.Conditions"/>). Must be used on the script thread.
/// </summary>
/// <remarks>
/// <para>Triggers are evaluated in priority order (<see cref="Profile.Active{T}"/> ordering). Only one state of a
/// trigger is active at a time: state 0 is the trigger's own pattern (of type <see cref="Trigger.TriggerType"/>), state
/// <c>k</c> is <c>Conditions[k-1]</c>. When a state fires its script runs and the trigger advances, wrapping to state 0
/// after the last state (a <see cref="TriggerFlags.Temporary"/> trigger is deleted at that point).</para>
/// <para>State types follow the cMUD help ("Multistate triggers", "Trigger Types"):
/// <b>Pattern</b> waits for a matching line. <b>WithinLines(N)</b> must match within the next N lines, otherwise
/// the trigger resets. <b>NextLine</b> is WithinLines(1). <b>Skip(N)</b> ignores the next N lines, then waits for the
/// pattern (an empty pattern matches any line). <b>Wait(ms)</b> ignores lines for ms, then waits for the pattern;
/// with an empty pattern it fires as soon as the time is up. <b>Duration(ms)</b> fires on every matching line for
/// ms, then (on the next line) moves to the next state without running its script. <b>LoopPattern(N)</b> fires on
/// the next N matching lines, then advances. <b>LoopLines(N)</b> fires on every matching line among the next N lines,
/// then advances. <b>Reparse</b> re-tests the line that fired the previous state and advances whether or not it
/// matched (running its script only on a match). <b>Expression</b> states fire when their expression (evaluated by the
/// state's engine) is true: tested when the state becomes active, on each line and on <see cref="CheckExpressions"/>.
/// A state-0 Expression trigger (<c>#TRIGGER (expr)</c>) fires when its expression becomes true, tested when variables
/// change. <b>LoopExpression(N)</b> fires once per line while its expression is true, up to N times, and advances
/// when it is false. <b>Manual</b> only fires via <see cref="SetCondition"/> / <see cref="Fire"/>. <b>Alarm</b> states
/// fire when their time pattern is next due. <b>CommandInput</b> matches commands being sent, <b>Mxp</b> closed MXP
/// elements (<see cref="ProcessMxp"/>), <b>Gmcp</b> GMCP packages (<see cref="ProcessGmcp(string, string)"/>) and <b>Telnet</b>
/// subnegotiations of option <c>Param</c> (<see cref="ProcessTelnet"/>). When a state resets, the same line is
/// re-tested against state 0.</para>
/// <para>Patterns are compiled with <see cref="IPatternCompiler.CompilePattern"/>. Patterns embedding <c>@var</c> are
/// recompiled when one of their <see cref="CompiledPattern.VariableDependencies"/> changes
/// (<see cref="OnVariableChanged"/>). Groups listed in <see cref="CompiledPattern.VariableCaptures"/> (<c>&amp;var</c>)
/// are assigned to variables whenever the pattern matches, before the script runs, even when the script is empty.</para>
/// </remarks>
public sealed class TriggerProcessor : ITriggerControl
{
    private readonly IClientHost _host;
    private readonly TimeProvider _time;
    private readonly AnsiEncoder _encoder;
    private readonly Dictionary<PatternKey, CompiledPattern?> _patterns = new();
    private readonly Dictionary<string, HashSet<PatternKey>> _dependents = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<Trigger, StateInfo> _states = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<Trigger> _running = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<Trigger> _evaluating = new(ReferenceEqualityComparer.Instance);
    private IPatternCompiler _compiler;
    private List<Trigger>? _triggers;

    /// <summary>The states of the triggers of <see cref="Triggers"/> by position, so that the per-line loop does not look
    /// each one up in <see cref="_states"/> (see <see cref="SlotState"/>).</summary>
    private StateSlots? _slots;

    /// <summary>Changes whenever a state is removed from <see cref="_states"/>, which makes the <see cref="_slots"/> stale.</summary>
    private int _statesVersion;
    private int _gagLevel;
    private int _noTriggerDepth;

    /// <summary>
    /// Changes whenever compiled patterns are dropped from <see cref="_patterns"/>, so that the pattern a trigger state
    /// remembers (<see cref="StateInfo.Pattern"/>) is looked up again.
    /// </summary>
    private int _patternEpoch;

    public TriggerProcessor(IClientHost host, TimeProvider? time = null, AnsiEncoder? encoder = null, IPatternCompiler? compiler = null)
    {
        _host = host;
        _time = time ?? TimeProvider.System;
        _encoder = encoder ?? new AnsiEncoder();
        _compiler = compiler ?? DefaultPatternCompiler.Instance;
    }

    /// <summary>
    /// Raised when a trigger state fires, before its script runs (for a script debugger): the trigger, the state number
    /// (0 = the trigger's own pattern) and the captures (<c>%0</c> is the matched text or line, then <c>%1..%n</c>).
    /// </summary>
    public event Action<Trigger, int, IReadOnlyList<string>>? Fired;

    /// <summary>The compiler for trigger patterns. Setting it clears the compiled-pattern cache.</summary>
    public IPatternCompiler PatternCompiler
    {
        get => _compiler;
        set
        {
            _compiler = value ?? DefaultPatternCompiler.Instance;
            ClearPatterns();
        }
    }

    /// <summary>The encoder used to build the ANSI text that <see cref="TriggerFlags.MatchColor"/> triggers match.</summary>
    public AnsiEncoder Encoder => _encoder;

    /// <inheritdoc />
    public bool IgnoreTriggers
    {
        get => _ignoreTriggers;
        set
        {
            if (_ignoreTriggers == value) return;
            _ignoreTriggers = value;
            IgnoreTriggersChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private bool _ignoreTriggers;

    /// <summary>Triggers were turned off or on (#IGNORE, Options › Enable Triggers, the command line's bolt).</summary>
    public event EventHandler? IgnoreTriggersChanged;

    /// <inheritdoc />
    public int GagLevel
    {
        get => _gagLevel;
        set => _gagLevel = Math.Max(0, value);
    }

    /// <inheritdoc />
    public bool GagBlock { get; set; }

    /// <inheritdoc />
    public int GagNextLines
    {
        get => _gagNextLines;
        set => _gagNextLines = Math.Max(0, value);
    }

    private int _gagNextLines;

    /// <inheritdoc />
    public bool GagBlankLines { get; set; }

    /// <summary>#FIRE: the line runs through the line triggers (multi-state triggers advance); nothing is displayed.</summary>
    bool ITriggerControl.ProcessLine(LineContext line)
    {
        ProcessLine(line);
        return true;
    }

    /// <summary>The attributes of the MXP tag being processed (<see cref="ProcessMxp"/>), passed to scripts as zScript's %mxp.</summary>
    private IReadOnlyDictionary<string, string>? _mxpAttributes;
    private IReadOnlyDictionary<string, string>? _gmcpInfo;
    private GmcpTriggerPhase _gmcpPhase;

    /// <summary>
    /// Drops cached trigger lists (call after the settings tree changes); with no item, also the compiled
    /// patterns. If <paramref name="item"/> is a trigger, its state machine is reset.
    /// </summary>
    public void Invalidate(SettingItem? item = null)
    {
        _triggers = null;
        if (item is null) ClearPatterns();
        if (item is ClassFolder) DropVariablePatterns();
        if (item is Trigger t) Reset(t);
        foreach (var removed in _states.Keys.Where(k => k.Parent is null).ToList()) Reset(removed);
    }

    /// <summary>
    /// A variable changed: recompiles the patterns that embed it (<see cref="CompiledPattern.VariableDependencies"/>)
    /// and re-tests expression triggers.
    /// </summary>
    public void OnVariableChanged(Variable variable)
    {
        if (_dependents.Remove(variable.Name, out var keys))
        {
            foreach (var key in keys) _patterns.Remove(key);
            _patternEpoch++;
        }
        CheckExpressions();
    }

    /// <summary>True if any compiled pattern embeds a variable named <paramref name="name"/>.</summary>
    public bool IsPatternVariable(string name) => _dependents.ContainsKey(name);

    /// <summary>Processes a received line (or prompt, if <see cref="LineContext.IsPrompt"/>).</summary>
    /// <param name="line">The line; triggers may gag or modify it.</param>
    /// <param name="excludePromptTriggers">Skip triggers whose current state fires on prompts (used when a
    /// prompt that was already processed is completed by a newline without new text).</param>
    public void ProcessLine(LineContext line, bool excludePromptTriggers = false) => Process(line, line.Kind, excludePromptTriggers);

    /// <summary>Processes a command about to be sent (OnInput / "command input" triggers). A gag cancels sending.</summary>
    public void ProcessInput(LineContext input) => Process(input, LineKind.Input, false);

    /// <summary>
    /// A closed MXP element (#MXPTRIG). The pattern is matched against the tag: its name followed by its attribute
    /// values (<c>color red</c>). <c>%0</c> is the element's text, <c>%1..</c> the pattern captures.
    /// </summary>
    public void ProcessMxp(string name, IReadOnlyDictionary<string, string> attributes, string text, LineContext? line = null) =>
        ProcessMxpTag(name, attributes, text, line, opening: false);

    /// <summary>
    /// An MXP element being opened: cMUD's MXP triggers with the options "Prompt|NoCr" fire "on the initial use of the
    /// MXP tag", before the client acts on it, and their script may change the tag's arguments through the %mxp record
    /// (<c>%mxp.fore=Blue</c>): <paramref name="attributes"/> is the tag's own dictionary.
    /// </summary>
    public void ProcessMxpOpening(string name, IReadOnlyDictionary<string, string> attributes) =>
        ProcessMxpTag(name, attributes, "", null, opening: true);

    private void ProcessMxpTag(string name, IReadOnlyDictionary<string, string> attributes, string text, LineContext? line, bool opening)
    {
        var tag = attributes.Count == 0 ? name : name + " " + string.Join(' ', attributes.Values);
        var saved = _mxpAttributes;
        var savedOpening = _mxpOpening;
        _mxpAttributes = attributes;
        _mxpOpening = opening;
        try
        {
            ProcessEvent(TriggerConditionType.Mxp, tag, text, line, null);
        }
        finally
        {
            _mxpAttributes = saved;
            _mxpOpening = savedOpening;
        }
    }

    /// <summary>The MXP tag being processed is being opened (<see cref="ProcessMxpOpening"/>), not closed.</summary>
    private bool _mxpOpening;

    /// <summary>An MXP trigger with "Prompt|NoCr" (on prompt, not on newline) fires on the opening tag, the others on the closing one.</summary>
    private static bool FiresOnOpeningTag(TriggerFlags flags) => (flags & TriggerFlags.OnPrompt) != 0 && (flags & TriggerFlags.OnLine) == 0;

    /// <summary>A GMCP message: the pattern is matched against the package name; <c>%0</c> is the JSON. Every GMCP trigger may fire.</summary>
    /// <returns>True when a trigger fired.</returns>
    public bool ProcessGmcp(string package, string json) => ProcessGmcp(package, json, GmcpTriggerPhase.Any, null);

    /// <summary>
    /// A GMCP message in one of cMUD's two phases: <see cref="GmcpTriggerPhase.BeforeClient"/> fires the triggers with
    /// "Trigger on Prompt" (before the client acts on the message: the mapper, the handshake), and
    /// <see cref="GmcpTriggerPhase.AfterClient"/> the others ("Trigger on Newline"). <paramref name="info"/> is what the
    /// script sees as cMUD's trigger variables (zScript <c>%gmcp.module</c>, <c>.package</c>, <c>.message</c>,
    /// <c>.data</c>, <c>.olddata</c>): it is put in <see cref="ScriptContext.Locals"/> under <c>"%gmcp"</c>.
    /// </summary>
    /// <returns>True when a trigger fired.</returns>
    public bool ProcessGmcp(string package, string json, GmcpTriggerPhase phase, IReadOnlyDictionary<string, string>? info)
    {
        var saved = (_gmcpInfo, _gmcpPhase);
        _gmcpInfo = info;
        _gmcpPhase = phase;
        try
        {
            return ProcessEvent(TriggerConditionType.Gmcp, package, json, null, null);
        }
        finally
        {
            (_gmcpInfo, _gmcpPhase) = saved;
        }
    }

    /// <summary>
    /// True when a trigger has a state of <paramref name="type"/> (for example a GMCP trigger), so that the caller can
    /// skip preparing what only such a trigger would use. Tested on each call: conditions can change at any time.
    /// </summary>
    public bool HasTriggersOfType(TriggerConditionType type)
    {
        foreach (var t in Triggers)
            if (t.Parent is not null && HasStateOfType(t, type, type)) return true;
        return false;
    }

    /// <summary>A telnet subnegotiation of option <paramref name="option"/> (Telnet triggers with that Param); <c>%0</c> is the data.</summary>
    public void ProcessTelnet(int option, string data) => ProcessEvent(TriggerConditionType.Telnet, data, data, null, option);

    /// <summary>Re-tests triggers waiting in an Expression state (call when variables change).</summary>
    public void CheckExpressions()
    {
        if (IgnoreTriggers || _noTriggerDepth > 0) return;
        foreach (var t in ExpressionTriggers)
        {
            // _evaluating: an expression whose evaluation changes a variable (a function with #VAR) would otherwise
            // re-test itself from inside its own evaluation, recursing until the stack overflows.
            if (t.Parent is null || !t.IsEffectivelyEnabled || _running.Contains(t) || _evaluating.Contains(t)) continue;
            var st = _states.GetValueOrDefault(t);
            var index = st?.Index ?? 0;
            var (type, _) = StateType(t, index);
            if (type is not (TriggerConditionType.Expression or TriggerConditionType.LoopExpression)) continue;
            CheckExpression(t, st, index, type);
        }
    }

    /// <summary>Re-tests one trigger waiting in an Expression state (a method of its own, so that the closure is only
    /// allocated for those triggers).</summary>
    private void CheckExpression(Trigger t, StateInfo? st, int index, TriggerConditionType type) =>
        Guard(t, () =>
        {
            st ??= GetOrCreateState(t);
            bool value;
            _evaluating.Add(t);
            try
            {
                value = EvaluateExpression(StatePattern(t, index), StateLanguage(t, index), null);
            }
            finally
            {
                _evaluating.Remove(t);
            }
            if (index == 0)
            {
                // #TRIGGER (expr): fires when the expression becomes true.
                var was = st.ExpressionWasTrue;
                st.ExpressionWasTrue = value;
                if (!value || was) return;
            }
            else if (!value || type == TriggerConditionType.LoopExpression) return; // loop expressions are line driven
            FireState(t, st, null, null, advance: true);
        });

    /// <summary>Current state index of <paramref name="trigger"/> (0 = waiting for its own pattern).</summary>
    public int GetState(Trigger trigger) => _states.TryGetValue(trigger, out var s) ? s.Index : 0;

    /// <summary>Makes <paramref name="state"/> the active state of <paramref name="trigger"/> (cMUD #STATE; 0 resets).</summary>
    public void SetState(Trigger trigger, int state)
    {
        var st = GetOrCreateState(trigger);
        state = Math.Clamp(state, 0, trigger.Conditions.Count);
        st.Flags.Remove(state);
        EnterState(trigger, st, state);
    }

    /// <summary>
    /// Sets the condition flag of a state (cMUD #SET, used by Manual states). Setting the active Manual state
    /// to true fires it; a flag set in advance fires the Manual state as soon as it becomes active.
    /// </summary>
    /// <param name="trigger">The trigger.</param>
    /// <param name="state">State index, or -1 for the current state.</param>
    /// <param name="value">True to satisfy the condition.</param>
    public void SetCondition(Trigger trigger, int state, bool value = true)
    {
        var st = GetOrCreateState(trigger);
        if (state < 0) state = st.Index;
        if (!value)
        {
            st.Flags.Remove(state);
            return;
        }
        if (state == st.Index) FireState(trigger, st, null, null, advance: true);
        else st.Flags.Add(state);
    }

    public void Reset(Trigger trigger)
    {
        if (!_states.Remove(trigger, out var s)) return;
        s.Timer?.Dispose();
        _statesVersion++;
    }

    public void ResetAll()
    {
        foreach (var s in _states.Values) s.Timer?.Dispose();
        _states.Clear();
        _statesVersion++;
    }

    /// <summary>Fires the current state of <paramref name="trigger"/> regardless of its type and advances it.</summary>
    public void Fire(Trigger trigger, LineContext? line = null)
    {
        var st = GetOrCreateState(trigger);
        FireState(trigger, st, line, null, advance: true, line is null ? null : new LineText(line, _encoder));
    }

    /// <summary>Pauses the clock of a trigger in a Wait/Duration/Alarm state (cMUD #SUSPEND).</summary>
    public void Suspend(Trigger trigger)
    {
        var st = GetOrCreateState(trigger);
        if (st.SuspendedAt is not null) return;
        st.SuspendedAt = _time.GetTimestamp();
        st.Timer?.Dispose();
        st.Timer = null;
    }

    /// <summary>Resumes a suspended trigger (cMUD #RESUME).</summary>
    public void Resume(Trigger trigger)
    {
        if (!_states.TryGetValue(trigger, out var st) || st.SuspendedAt is not { } at) return;
        st.EnteredAt += _time.GetTimestamp() - at;
        st.SuspendedAt = null;
        ArmTimer(trigger, st);
    }

    /// <summary>Compiles (or fetches from cache) a pattern; returns null and reports an error if it is invalid.</summary>
    public Regex? GetRegex(string pattern, TriggerPatternType type, bool caseSensitive) =>
        GetPattern(pattern, type, caseSensitive, verbatim: false)?.Regex;

    /// <summary>
    /// Compiles (or fetches from cache) a pattern with its dependencies. A <paramref name="verbatim"/> pattern is matched
    /// literally (cMUD "verbatim" option). Returns null and reports an error if the pattern is invalid.
    /// </summary>
    public CompiledPattern? GetPattern(string pattern, TriggerPatternType type, bool caseSensitive, bool verbatim)
    {
        var key = new PatternKey(pattern, type, caseSensitive, verbatim);
        if (_patterns.TryGetValue(key, out var cached)) return cached;
        CompiledPattern? compiled;
        try
        {
            // With the text every match contains, so that most lines are ruled out by a text search (CompiledPattern.MayMatch).
            // The regex is compiled to IL once the trigger has been tested a few times (StatePatternFor).
            compiled = WithRequiredText(TriggerTester.Compile(_compiler, pattern, type, caseSensitive, verbatim));
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or NotSupportedException)
        {
            _host.Error($"Invalid trigger pattern \"{pattern}\": {ex.Message}");
            compiled = null;
        }
        if (_patterns.Count > 10_000) ClearPatterns();
        _patterns[key] = compiled;
        foreach (var dep in compiled?.VariableDependencies ?? [])
        {
            var name = VariableName(dep);
            if (name.Length == 0) continue;
            if (!_dependents.TryGetValue(name, out var set)) _dependents[name] = set = new HashSet<PatternKey>();
            set.Add(key);
        }
        return compiled;
    }

    /// <summary><paramref name="compiled"/> with <see cref="CompiledPattern.RequiredText"/> found in its regex (unless the compiler gave it).</summary>
    private static CompiledPattern WithRequiredText(CompiledPattern compiled)
    {
        if (compiled.RequiredText is not null) return compiled;
        var (text, atStart) = RegexLiterals.Find(compiled.Regex.ToString(), compiled.Regex.Options);
        return text is null ? compiled : compiled with { RequiredText = text, RequiredAtStart = atStart };
    }

    /// <summary>
    /// A class was turned on or off (or added, moved, deleted): what the <c>@variables</c> in patterns refer to may have
    /// changed with it, so the patterns that embed one are compiled again when next tested.
    /// </summary>
    private void DropVariablePatterns()
    {
        if (_dependents.Count == 0) return;
        foreach (var keys in _dependents.Values)
            foreach (var key in keys) _patterns.Remove(key);
        _dependents.Clear();
        _patternEpoch++;
    }

    private void ClearPatterns()
    {
        _patterns.Clear();
        _dependents.Clear();
        _patternEpoch++;
    }

    /// <summary>
    /// <see cref="GetPattern"/> for the active state of a trigger, remembered in its <see cref="StateInfo"/> so that the
    /// per-line test does not hash the pattern text again (valid until the pattern, its options or the cache change).
    /// </summary>
    private CompiledPattern? StatePatternFor(StateInfo st, string pattern, TriggerPatternType type, bool caseSensitive, bool verbatim)
    {
        var options = (int)type | (caseSensitive ? 1 << 16 : 0) | (verbatim ? 1 << 17 : 0);
        if (st.PatternEpoch == _patternEpoch && ReferenceEquals(st.PatternText, pattern) && st.PatternOptions == options) return st.Pattern;
        var compiled = GetPattern(pattern, type, caseSensitive, verbatim);
        st.PatternText = pattern;
        st.PatternOptions = options;
        st.Pattern = compiled;
        st.PatternUses = 0;
        st.PatternEpoch = _patternEpoch; // after GetPattern, which may have cleared a full cache
        return compiled;
    }

    /// <summary>
    /// The regex of the trigger state's pattern (<see cref="StatePatternFor"/>), about to run: once it has run a few times
    /// (it is not ruled out by <see cref="CompiledPattern.MayMatch"/> on most lines, and it is not a temporary trigger
    /// that fires once), it is compiled to IL (<see cref="CompiledRegexCache"/>).
    /// </summary>
    private Regex RegexToRun(StateInfo st, CompiledPattern compiled)
    {
        if (!ReferenceEquals(st.Pattern, compiled) || ++st.PatternUses != UsesBeforeCompiling) return compiled.Regex;
        var upgraded = CompiledRegexCache.Upgrade(compiled, ref _compileBudget);
        if (ReferenceEquals(upgraded, compiled))
        {
            if (CompiledRegexCache.CanUpgrade(compiled)) st.PatternUses--; // no budget left on this line: try again on the next
            return compiled.Regex;
        }
        st.Pattern = upgraded;
        // For the other triggers with the same pattern (they find the compiled regex in the shared cache).
        var key = new PatternKey(st.PatternText!, (TriggerPatternType)(st.PatternOptions & 0xFFFF), (st.PatternOptions & 1 << 16) != 0,
            (st.PatternOptions & 1 << 17) != 0);
        if (_patterns.ContainsKey(key)) _patterns[key] = upgraded;
        return upgraded.Regex;
    }

    /// <summary>How many times a trigger state runs its regex before it is compiled to IL.</summary>
    private const int UsesBeforeCompiling = 8;

    /// <summary>
    /// How many regexes may be compiled to IL while processing one line or event: after a package is loaded, its
    /// hundreds of triggers are compiled a few per line rather than all on the first line (each takes about half a millisecond).
    /// </summary>
    private const int CompilesPerLine = 4;

    private int _compileBudget;

    /// <summary>The variable name of a dependency as written in a pattern (<c>@//Pkg/Class/name</c> → <c>name</c>).</summary>
    private static string VariableName(string dependency)
    {
        var d = dependency.Trim().TrimStart('@');
        var slash = d.LastIndexOf('/');
        if (slash >= 0) d = d[(slash + 1)..];
        var dot = d.IndexOf('.');
        return dot > 0 ? d[..dot] : d;
    }

    // ------------------------------------------------------------------ evaluation

    private List<Trigger> Triggers => _triggers ??= _host.Profile.All<Trigger>()
        .Select((t, i) => (t, i)).OrderBy(x => x.t.Priority).ThenBy(x => x.i).Select(x => x.t).ToList();

    /// <summary>
    /// The triggers of <see cref="Triggers"/> (in order) with an Expression or LoopExpression state, which
    /// <see cref="CheckExpressions"/> re-tests on every variable change. Found afresh each time (about 3 µs per change with
    /// 1,000 triggers): a list kept until the next setting-change notification would miss a trigger made an Expression
    /// trigger by code that does not notify, and the user prefers a stable session to the last microseconds.
    /// </summary>
    private IEnumerable<Trigger> ExpressionTriggers =>
        Triggers.Where(t => HasStateOfType(t, TriggerConditionType.Expression, TriggerConditionType.LoopExpression));

    private void Process(LineContext ctx, LineKind kind, bool excludePrompt)
    {
        if (IgnoreTriggers) return;
        var waitForOnly = _noTriggerDepth > 0; // a notrig script is running or waiting: only #WAITFOR's trigger
        if (waitForOnly && !Triggers.Any(Trigger.IsWaitFor)) return;
        var text = new LineText(ctx, _encoder);
        _compileBudget = CompilesPerLine;
        var triggers = Triggers;
        var slots = _slots is { } current && ReferenceEquals(current.Triggers, triggers) ? current : _slots = new StateSlots(triggers);
        for (var k = 0; k < triggers.Count; k++)
        {
            var trigger = triggers[k];
            if (ctx.StopProcessing) break;
            if (trigger.Parent is null || !trigger.IsEffectivelyEnabled) continue;
            if (waitForOnly && !Trigger.IsWaitFor(trigger)) continue;
            // Not Guard(): a closure per trigger per line adds up (this loop runs for every line received).
            try
            {
                var st = SlotState(slots, k, trigger);
                if (st.Index > trigger.Conditions.Count) EnterState(trigger, st, 0);
                if (kind == LineKind.Line && st.Index > 0) st.Lines++;
                Evaluate(trigger, st, ctx, kind, excludePrompt, text, retry: true);
            }
            catch (Exception ex)
            {
                ReportFailure(trigger, ex);
            }
        }
    }

    /// <summary>Protocol triggers (MXP, GMCP, telnet): the current state must be of <paramref name="type"/>.</summary>
    private bool ProcessEvent(TriggerConditionType type, string subject, string whole, LineContext? line, int? option)
    {
        if (IgnoreTriggers || _noTriggerDepth > 0) return false;
        _compileBudget = CompilesPerLine;
        var fired = false;
        foreach (var trigger in Triggers)
        {
            if (!HasStateOfType(trigger, type, type)) continue; // most triggers are line triggers
            if (trigger.Parent is null || !trigger.IsEffectivelyEnabled) continue;
            try
            {
                ProcessEventTrigger(trigger, type, subject, whole, line, option, ref fired);
            }
            catch (Exception ex)
            {
                ReportFailure(trigger, ex);
            }
        }
        return fired;
    }

    /// <summary>One protocol trigger (see <see cref="ProcessEvent"/>); <paramref name="fired"/> is set before its script runs.</summary>
    private void ProcessEventTrigger(Trigger trigger, TriggerConditionType type, string subject, string whole, LineContext? line, int? option,
        ref bool fired)
    {
        var st = GetOrCreateState(trigger);
        if (st.Index > trigger.Conditions.Count) EnterState(trigger, st, 0);
        var (stateType, param) = StateType(trigger, st.Index);
        if (stateType != type || option is { } o && param != o) return;
        var pattern = StatePattern(trigger, st.Index);
        var cond = st.Index == 0 ? null : trigger.Conditions[st.Index - 1];
        var flags = cond?.Flags ?? trigger.Flags;
        if (type == TriggerConditionType.Gmcp && !InGmcpPhase(flags)) return;
        if (type == TriggerConditionType.Mxp && FiresOnOpeningTag(flags) != _mxpOpening) return;
        Match? match = null;
        CompiledPattern? compiled = null;
        if (pattern.Length > 0)
        {
            compiled = StatePatternFor(st, pattern, cond?.PatternType ?? trigger.PatternType, (flags & TriggerFlags.CaseSensitive) != 0,
                (flags & TriggerFlags.Verbatim) != 0);
            if (compiled is null || !compiled.MayMatch(subject)) return;
            match = RegexToRun(st, compiled).Match(subject);
            if (!match.Success) return;
        }
        fired = true;
        FireState(trigger, st, line, match is null ? null : new MatchSet([match], compiled!), advance: true, null, whole);
    }

    /// <summary>cMUD: a GMCP trigger with "Trigger on Prompt" fires before the client acts, any other one after.</summary>
    private bool InGmcpPhase(TriggerFlags flags) => _gmcpPhase switch
    {
        GmcpTriggerPhase.BeforeClient => (flags & TriggerFlags.OnPrompt) != 0,
        GmcpTriggerPhase.AfterClient => (flags & TriggerFlags.OnPrompt) == 0,
        _ => true,
    };

    private void Guard(Trigger trigger, Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            ReportFailure(trigger, ex);
        }
    }

    private void ReportFailure(Trigger trigger, Exception ex)
    {
        if (ex is RegexMatchTimeoutException) _host.Error($"Trigger \"{Describe(trigger)}\" timed out while matching; check its pattern.");
        else _host.Error($"Trigger \"{Describe(trigger)}\" failed: {ex.Message}");
    }

    /// <summary>True when the trigger's own pattern or one of its conditions is of type <paramref name="a"/> or <paramref name="b"/>.</summary>
    private static bool HasStateOfType(Trigger t, TriggerConditionType a, TriggerConditionType b)
    {
        if (t.TriggerType == a || t.TriggerType == b) return true;
        var conditions = t.Conditions;
        for (var i = 0; i < conditions.Count; i++)
            if (conditions[i].ConditionType == a || conditions[i].ConditionType == b) return true;
        return false;
    }

    private static (TriggerConditionType Type, int Param) StateType(Trigger t, int index) =>
        index == 0 || index > t.Conditions.Count ? (t.TriggerType, t.Param) : (t.Conditions[index - 1].ConditionType, t.Conditions[index - 1].Param);

    private static string StatePattern(Trigger t, int index) =>
        index == 0 || index > t.Conditions.Count ? t.Pattern : t.Conditions[index - 1].Pattern;

    private static ScriptLanguage StateLanguage(Trigger t, int index) =>
        index == 0 || index > t.Conditions.Count ? t.Language : t.Conditions[index - 1].Language;

    private void Evaluate(Trigger t, StateInfo st, LineContext ctx, LineKind kind, bool excludePrompt, LineText text, bool retry)
    {
        var cond = st.Index == 0 ? null : t.Conditions[st.Index - 1];
        var flags = cond?.Flags ?? t.Flags;
        var (type, param) = StateType(t, st.Index);
        if (!Applies(type, flags, kind) || (excludePrompt && (flags & TriggerFlags.OnPrompt) != 0)) return;
        if ((cond?.LineColor ?? t.LineColor) is { Length: > 0 } lineColor && kind != LineKind.Input && !LineStartsIn(ctx.MatchLine, lineColor)) return;

        var isLine = kind == LineKind.Line;
        switch (type)
        {
            case TriggerConditionType.Manual:
                return;
            case TriggerConditionType.Wait:
                if (cond is null || cond.Pattern.Length == 0 || Elapsed(st) < TimeSpan.FromMilliseconds(param)) return; // still waiting
                break;
            case TriggerConditionType.Skip:
                if (!isLine || st.Lines <= Math.Max(0, param)) return; // skipping
                break;
            case TriggerConditionType.Duration when Elapsed(st) > TimeSpan.FromMilliseconds(param):
                // Time is up: move on without running this state's script, and test the line against the next state.
                if (Advance(t, st) && retry) Evaluate(t, st, ctx, kind, excludePrompt, text, retry: false);
                return;
            case TriggerConditionType.Expression:
                // State-0 expression triggers are driven by variable changes (CheckExpressions), not by lines.
                if (cond is not null && EvaluateExpression(cond.Pattern, cond.Language, ctx)) FireState(t, st, ctx, null, advance: true, text);
                return;
            case TriggerConditionType.LoopExpression:
                if (!isLine) return;
                if (EvaluateExpression(StatePattern(t, st.Index), StateLanguage(t, st.Index), ctx))
                    FireState(t, st, ctx, null, advance: ++st.Count >= Math.Max(1, param), text);
                else if (st.Index > 0) Advance(t, st); // false when a line arrives: move on without firing
                return;
            case TriggerConditionType.Reparse:
                // Reached on a later line (e.g. via #STATE): test this line, then advance regardless.
                FireOrAdvance(t, st, ctx, text, Match(t, st, cond, flags, text));
                return;
            case TriggerConditionType.Alarm or TriggerConditionType.Mxp or TriggerConditionType.Gmcp or TriggerConditionType.Telnet:
                return; // fired by timers and protocol events
        }

        var matches = Match(t, st, cond, flags, text);
        if (matches is not null)
        {
            switch (type)
            {
                case TriggerConditionType.Duration:
                    FireState(t, st, ctx, matches, advance: false, text); // fires on every match within the time
                    break;
                case TriggerConditionType.LoopPattern:
                    var done = ++st.Count >= Math.Max(1, param);
                    FireState(t, st, ctx, matches, advance: done, text);
                    break;
                case TriggerConditionType.LoopLines:
                    FireState(t, st, ctx, matches, advance: isLine && st.Lines >= Math.Max(1, param), text);
                    break;
                default:
                    FireState(t, st, ctx, matches, advance: true, text);
                    break;
            }
            return;
        }

        if (!isLine) return;
        if (type == TriggerConditionType.LoopLines && st.Index > 0 && st.Lines >= Math.Max(1, param))
        {
            Advance(t, st); // the window is over
            return;
        }
        var limit = type == TriggerConditionType.NextLine ? 1 : Math.Max(1, param);
        if (type is TriggerConditionType.NextLine or TriggerConditionType.WithinLines && st.Index > 0 && st.Lines >= limit)
        {
            EnterState(t, st, 0); // not matched within the window: reset and re-test this line
            if (retry) Evaluate(t, st, ctx, kind, excludePrompt, text, retry: false);
        }
    }

    private static bool Applies(TriggerConditionType type, TriggerFlags flags, LineKind kind)
    {
        if (type == TriggerConditionType.CommandInput) return kind == LineKind.Input;
        const TriggerFlags kinds = TriggerFlags.OnLine | TriggerFlags.OnPrompt | TriggerFlags.OnInput;
        if ((flags & kinds) == 0) flags |= TriggerFlags.OnLine; // no kind selected: zMUD default
        return kind switch
        {
            LineKind.Line => (flags & TriggerFlags.OnLine) != 0,
            LineKind.Prompt => (flags & TriggerFlags.OnPrompt) != 0,
            _ => (flags & TriggerFlags.OnInput) != 0,
        };
    }

    /// <summary>cMUD "line color": the first character of the line has this foreground colour.</summary>
    private bool LineStartsIn(StyledLine line, string spec)
    {
        if (!CmudColors.TryParse(spec, _encoder.Palette, out var wanted)) return true; // unknown colour: do not filter
        var fg = line.StyleAt(0).Foreground;
        if (fg.IsDefault) fg = _encoder.Palette[7];
        return fg == wanted;
    }

    /// <summary>Returns the matches for the state's pattern (all of them with RepeatMatches), or null if none.</summary>
    private MatchSet? Match(Trigger t, StateInfo st, TriggerCondition? cond, TriggerFlags flags, LineText text)
    {
        var pattern = cond?.Pattern ?? t.Pattern;
        if (pattern.Length == 0)
        {
            // A trigger needs a pattern; an empty condition pattern matches any line.
            return cond is null ? null : new MatchSet([System.Text.RegularExpressions.Match.Empty], null);
        }

        var compiled = StatePatternFor(st, pattern, cond?.PatternType ?? t.PatternType, (flags & TriggerFlags.CaseSensitive) != 0,
            (flags & TriggerFlags.Verbatim) != 0);
        if (compiled is null) return null;

        var colored = (flags & TriggerFlags.MatchColor) != 0;
        var input = colored ? text.Encoded : text.Plain;
        // Most triggers cannot match most lines: a text search for the pattern's literal part is much cheaper than the regex.
        if (!compiled.MayMatch(input, colored ? text.EncodedIsAscii : text.PlainIsAscii)) return null;
        var regex = RegexToRun(st, compiled);
        if ((flags & TriggerFlags.RepeatMatches) == 0)
        {
            var m = regex.Match(input);
            return m.Success ? new MatchSet([m], compiled) : null;
        }
        var all = regex.Matches(input).ToList();
        return all.Count > 0 ? new MatchSet(all, compiled) : null;
    }

    private void FireOrAdvance(Trigger t, StateInfo st, LineContext ctx, LineText text, MatchSet? matches)
    {
        if (matches is not null) FireState(t, st, ctx, matches, advance: true, text);
        else if (Advance(t, st)) OnStateEntered(t, st, ctx, text);
    }

    private void FireState(Trigger t, StateInfo st, LineContext? ctx, MatchSet? matches, bool advance, LineText? text = null,
        string? eventText = null)
    {
        var index = st.Index;
        var cond = index == 0 || index > t.Conditions.Count ? null : t.Conditions[index - 1];
        var flags = cond?.Flags ?? t.Flags;
        var script = cond?.Script ?? t.Script;
        var language = cond?.Language ?? t.Language;
        var captures = st.Captures;

        // Advance before running the script so that a script calling #STATE wins.
        var stillActive = !advance || Advance(t, st);
        var entered = st.Generation;

        var colored = (flags & TriggerFlags.MatchColor) != 0;
        foreach (var match in (IEnumerable<Match?>?)matches?.Matches ?? [null])
        {
            if (ctx is not null && match is not null && text is not null && match.Success)
            {
                // Matched in MatchLine (the line before any #SUB); #SUB, #CW... act on the line as it is now.
                var (start, length) = PlainSpan(match.Index, match.Length, colored, text);
                ctx.MatchStart = ctx.ToLinePosition(start);
                ctx.MatchLength = ctx.ToLinePosition(start + length) - ctx.MatchStart;
                ctx.GroupSpans = GroupSpans(match, colored, text, ctx);
            }
            var (args, named) = Captures(ctx, match, colored, text, matches?.Pattern, eventText);
            AssignVariableCaptures(t, match, colored, text, matches?.Pattern);
            Fired?.Invoke(t, index, args);
            while (captures.Count <= index) captures.Add([]);
            captures[index] = args;
            var context = new ScriptContext
            {
                Args = args, Named = named, Line = ctx, Source = t, StateCaptures = captures.ToArray(),
            };
            // MXP triggers: the tag's attributes (zScript's %mxp.fore...), under a key that is not a valid local name.
            if (_mxpAttributes is { } mxp) context.Locals["%mxp"] = mxp;
            // GMCP triggers: cMUD's %gmcp.module/package/message/data/olddata.
            if (_gmcpInfo is { } gmcp) context.Locals["%gmcp"] = gmcp;
            if (script.Length > 0) Run(t, flags, script, language, context);
            text?.Invalidate(); // the script may have changed the line
        }

        if (ctx is not null && ((flags | t.Flags) & TriggerFlags.StopFurther) != 0) ctx.StopProcessing = true;

        // States that act as soon as they become active (Reparse, Expression, pre-set Manual).
        if (advance && stillActive && st.Generation == entered) OnStateEntered(t, st, ctx, text);
    }

    /// <summary>
    /// Runs a trigger's script. With <c>notrig</c> ("Trigger on Trigger" off) other triggers stay off until the script
    /// ends, through its waits too: cMUD's #WAIT help, "other triggers stay disabled during the wait while MUD text still
    /// arrives". Only #WAITFOR's own trigger still fires then, so that such a script can go on.
    /// </summary>
    private void Run(Trigger t, TriggerFlags flags, string script, ScriptLanguage language, ScriptContext context)
    {
        var noTrig = (flags & TriggerFlags.NoTriggerOnTrigger) != 0;
        if (noTrig) _noTriggerDepth++;
        var added = _running.Add(t);
        var waiting = false;
        try
        {
            var run = _host.RunScriptAsync(script, language, context);
            if (noTrig && !run.IsCompleted)
            {
                waiting = true;
                _ = run.ContinueWith(_ => _noTriggerDepth--, TaskContinuationOptions.ExecuteSynchronously);
            }
        }
        finally
        {
            if (added) _running.Remove(t);
            if (noTrig && !waiting) _noTriggerDepth--;
        }
    }

    /// <summary>Moves to the next state (wrapping to 0). Returns false if the trigger was deleted (temporary).</summary>
    private bool Advance(Trigger t, StateInfo st)
    {
        var wrapped = st.Index >= t.Conditions.Count;
        EnterState(t, st, wrapped ? 0 : st.Index + 1);
        if (!wrapped || !t.Has(TriggerFlags.Temporary)) return true;
        t.Parent?.Remove(t);
        Reset(t);
        _host.NotifySettingsChanged(t);
        return false;
    }

    private void OnStateEntered(Trigger t, StateInfo st, LineContext? ctx, LineText? text)
    {
        if (st.Index == 0) return;
        var cond = t.Conditions[st.Index - 1];
        switch (cond.ConditionType)
        {
            case TriggerConditionType.Reparse when ctx is not null && text is not null:
                FireOrAdvance(t, st, ctx, text, Match(t, st, cond, cond.Flags, text));
                break;
            case TriggerConditionType.Expression when EvaluateExpression(cond.Pattern, cond.Language, ctx):
                FireState(t, st, ctx, null, advance: true, text);
                break;
            case TriggerConditionType.LoopExpression when EvaluateExpression(cond.Pattern, cond.Language, ctx):
                FireState(t, st, ctx, null, advance: ++st.Count >= Math.Max(1, cond.Param), text);
                break;
            case TriggerConditionType.Manual when st.Flags.Remove(st.Index):
                FireState(t, st, ctx, null, advance: true, text);
                break;
        }
    }

    private static (int Start, int Length) PlainSpan(int index, int length, bool colored, LineText text)
    {
        if (!colored) return (index, length);
        var map = text.Map;
        var start = map[Math.Min(index, map.Length - 1)];
        var end = map[Math.Min(index + length, map.Length - 1)];
        return (start, end - start);
    }

    private static IReadOnlyList<MatchSpan> GroupSpans(Match match, bool colored, LineText text, LineContext ctx)
    {
        var spans = new List<MatchSpan>();
        foreach (Group g in match.Groups)
        {
            if (!int.TryParse(g.Name, out var number)) continue;
            while (spans.Count <= number) spans.Add(MatchSpan.None);
            if (!g.Success) continue;
            var (start, length) = PlainSpan(g.Index, g.Length, colored, text);
            var lineStart = ctx.ToLinePosition(start);
            spans[number] = new MatchSpan(lineStart, ctx.ToLinePosition(start + length) - lineStart);
        }
        return spans;
    }

    private static (IReadOnlyList<string> Args, Dictionary<string, string> Named) Captures(LineContext? ctx, Match? match, bool colored,
        LineText? text, CompiledPattern? pattern, string? eventText)
    {
        if (match is null || !match.Success)
            return ([eventText ?? ctx?.MatchLine.Text ?? ""], new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));

        var (args, named) = TriggerTester.Arguments(match, pattern, g => GroupText(g, colored, text));
        if (eventText is not null && args.Count > 0) args[0] = eventText; // protocol triggers: %0 is the message
        return (args, named);
    }

    /// <summary>Assigns <c>&amp;var</c> captures (<see cref="CompiledPattern.VariableCaptures"/>) to their variables.</summary>
    private void AssignVariableCaptures(Trigger t, Match? match, bool colored, LineText? text, CompiledPattern? pattern)
    {
        if (match is null || !match.Success || pattern is null || pattern.VariableCaptures.Count == 0) return;
        foreach (var (group, path) in pattern.VariableCaptures)
        {
            var g = match.Groups[group];
            if (!g.Success) continue;
            if (VariableCaptureAssigner.Assign(_host.Profile, path, GroupText(g, colored, text), t.Parent) is { } variable)
                _host.NotifySettingsChanged(variable);
        }
    }

    /// <summary>Group text; for colour matches, the plain text the group covers (escape codes stripped).</summary>
    private static string GroupText(Group g, bool colored, LineText? text)
    {
        if (!colored || text is null) return g.Value;
        var (start, length) = PlainSpan(g.Index, g.Length, colored: true, text);
        var plain = text.Plain;
        return plain.Substring(Math.Min(start, plain.Length), Math.Min(length, Math.Max(0, plain.Length - start)));
    }

    private bool EvaluateExpression(string expression, ScriptLanguage language, LineContext? ctx)
    {
        var engine = _host.GetEngine(language);
        if (engine is null || expression.Length == 0) return false;
        var result = engine.Evaluate(expression, new ScriptContext { Line = ctx, Args = [ctx?.Line.Text ?? ""] }).Trim();
        return result.Length > 0 && result != "0" && !result.Equals("false", StringComparison.OrdinalIgnoreCase);
    }

    // ------------------------------------------------------------------ state

    private StateInfo GetOrCreateState(Trigger t)
    {
        if (!_states.TryGetValue(t, out var st))
        {
            st = new StateInfo { EnteredAt = _time.GetTimestamp() };
            _states[t] = st;
        }
        return st;
    }

    /// <summary>
    /// <see cref="GetOrCreateState"/> for the trigger at <paramref name="index"/> of <paramref name="slots"/>: the state is
    /// remembered there until a state is removed (<see cref="Reset"/>), even by a script of an earlier trigger on the same line.
    /// </summary>
    private StateInfo SlotState(StateSlots slots, int index, Trigger t)
    {
        if (slots.Version != _statesVersion)
        {
            Array.Clear(slots.States);
            slots.Version = _statesVersion;
        }
        return slots.States[index] ??= GetOrCreateState(t);
    }

    private TimeSpan Elapsed(StateInfo st) =>
        TimeSpan.FromSeconds((double)((st.SuspendedAt ?? _time.GetTimestamp()) - st.EnteredAt) / _time.TimestampFrequency);

    private void EnterState(Trigger t, StateInfo st, int index)
    {
        st.Timer?.Dispose();
        st.Timer = null;
        st.Index = index;
        st.Lines = 0;
        st.Count = 0;
        st.EnteredAt = _time.GetTimestamp();
        st.SuspendedAt = null;
        st.Generation++;
        if (index == 0) st.Captures = new List<IReadOnlyList<string>>(); // a new cycle
        ArmTimer(t, st);
    }

    /// <summary>A Wait state with an empty pattern fires by itself when its time is up; an Alarm state when it is due.</summary>
    private void ArmTimer(Trigger t, StateInfo st)
    {
        if (st.Index == 0 || st.Index > t.Conditions.Count) return;
        var cond = t.Conditions[st.Index - 1];
        TimeSpan remaining;
        switch (cond)
        {
            case { ConditionType: TriggerConditionType.Wait, Pattern.Length: 0 }:
                remaining = TimeSpan.FromMilliseconds(Math.Max(0, cond.Param)) - Elapsed(st);
                break;
            case { ConditionType: TriggerConditionType.Alarm }:
                if (!Alarms.AlarmSchedule.TryParse(cond.Pattern, out var schedule, out _)) return;
                var now = _time.GetLocalNow();
                var entered = now - Elapsed(st);
                if (schedule.Next(entered) is not { } due) return;
                remaining = due - now;
                break;
            default:
                return;
        }
        var generation = st.Generation;
        st.Timer = _host.Schedule(remaining < TimeSpan.Zero ? TimeSpan.Zero : remaining, () =>
        {
            if (st.Generation != generation || st.SuspendedAt is not null || t.Parent is null || !t.IsEffectivelyEnabled || IgnoreTriggers) return;
            Guard(t, () => FireState(t, st, null, null, advance: true));
        });
    }

    private static string Describe(Trigger t) => t.Name.Length > 0 ? t.Name : t.Pattern;

    private readonly record struct PatternKey(string Pattern, TriggerPatternType Type, bool CaseSensitive, bool Verbatim);

    private sealed record MatchSet(List<Match> Matches, CompiledPattern? Pattern);

    /// <summary>The states of a trigger list by position (see <see cref="SlotState"/>).</summary>
    private sealed class StateSlots(List<Trigger> triggers)
    {
        public List<Trigger> Triggers { get; } = triggers;
        public StateInfo?[] States { get; } = new StateInfo?[triggers.Count];
        public int Version { get; set; }
    }

    private sealed class StateInfo
    {
        public int Index;
        /// <summary>Lines received since the state became active.</summary>
        public int Lines;
        /// <summary>Matches so far (LoopPattern, LoopExpression).</summary>
        public int Count;
        public long EnteredAt;
        public long? SuspendedAt;
        public int Generation;
        public IDisposable? Timer;
        /// <summary>Manual-state condition flags set in advance with <see cref="SetCondition"/>.</summary>
        public readonly HashSet<int> Flags = new();
        /// <summary>Captures of each state fired in the current cycle (index = state).</summary>
        public List<IReadOnlyList<string>> Captures = new();
        /// <summary>Last value of a state-0 expression trigger (they fire when it becomes true).</summary>
        public bool ExpressionWasTrue;
        /// <summary>The compiled pattern last used by this trigger (<see cref="StatePatternFor"/>): its text, options and cache epoch.</summary>
        public string? PatternText;
        public int PatternOptions;
        public int PatternEpoch = -1;
        /// <summary>Tests of <see cref="Pattern"/> so far (it is compiled to IL after a few).</summary>
        public int PatternUses;
        public CompiledPattern? Pattern;
    }

    /// <summary>Lazily computed plain and ANSI-encoded text of a line (its <see cref="LineContext.MatchLine"/>), invalidated when a script runs.</summary>
    private sealed class LineText(LineContext ctx, AnsiEncoder encoder)
    {
        private string? _plain;
        private string? _encoded;
        private int[]? _map;
        private bool? _plainIsAscii;
        private bool? _encodedIsAscii;

        public string Plain => _plain ??= ctx.MatchLine.Text;

        /// <summary><see cref="Plain"/> is all ASCII (for <see cref="CompiledPattern.MayMatch"/>; tested once per line).</summary>
        public bool PlainIsAscii => _plainIsAscii ??= System.Text.Ascii.IsValid(Plain);

        /// <summary><see cref="Encoded"/> is all ASCII.</summary>
        public bool EncodedIsAscii => _encodedIsAscii ??= System.Text.Ascii.IsValid(Encoded);

        public string Encoded
        {
            get
            {
                if (_encoded is null) _encoded = encoder.Encode(ctx.MatchLine, out _map);
                return _encoded;
            }
        }

        public int[] Map
        {
            get
            {
                _ = Encoded;
                return _map!;
            }
        }

        public void Invalidate()
        {
            _plain = null;
            _encoded = null;
            _map = null;
            _plainIsAscii = null;
            _encodedIsAscii = null;
        }
    }
}
