using AzMud.Core.Model;
using AzMud.ZScript.Runtime;
using AzMud.ZScript.Syntax;

namespace AzMud.ZScript.Commands;

/// <summary>
/// Creating, changing and removing settings: aliases, triggers, classes, keys, alarms, events, buttons, paths, menus,
/// tab words and directions.
/// </summary>
internal static partial class CommandRegistrations
{
    private static void RegisterSettings()
    {
        Reg("ALIAS", Alias);
        Reg("UNALIAS", c => RemoveSetting<Alias>(c, a => NameIs(a.Name, c.Text(0))));

        foreach (var name in new[] { "TRIGGER", "ACTION", "TEMP", "REGEX", "ONINPUT", "MXPTRIG" })
            Reg(name, DefineTrigger).Shape = TriggerShape;
        CommandTable.Get("REGEX").Shape = TriggerShape;
        Reg("CONDITION", Condition).Shape = TriggerShape;
        Reg("UNTRIGGER", c => RemoveSetting<Trigger>(c, t => string.Equals(t.Name, c.Raw(0), StringComparison.OrdinalIgnoreCase) || t.Pattern == c.Raw(0)));

        Reg("CLASS", Class);
        Reg("T+", c => Toggle(c, true));
        Reg("T-", c => Toggle(c, false));
        Reg("UNCLASS", c =>
        {
            if (c.Profile.FindClassByName(c.Text(0)) is not { Parent: { } parent } cls) return NotFound(c, "class");
            foreach (var child in cls.Children.ToList()) parent.Add(child);
            parent.Remove(cls);
            if (ReferenceEquals(c.Engine.DefaultClass, cls)) c.Engine.DefaultClass = null;
            c.Engine.OnSettingsChanged(null);
            return Flow.Normal;
        });
        Reg("DELCLASS", c =>
        {
            if (c.Profile.FindClassByName(c.Text(0)) is not { Parent: { } parent } cls) return NotFound(c, "class");
            parent.Remove(cls);
            if (ReferenceEquals(c.Engine.DefaultClass, cls)) c.Engine.DefaultClass = null;
            c.Engine.OnSettingsChanged(null);
            return Flow.Normal;
        });

        Reg("KEY", Key);
        Reg("UNKEY", c => RemoveSetting<Macro>(c, m => string.Equals(m.Key, KeyName(c.Text(0)), StringComparison.OrdinalIgnoreCase)));

        Reg("ALARM", Alarm).Shape = (tokens, text) =>
        {
            var hasId = tokens.Count >= 2 && !IsBlockLike(tokens[0]) && !LooksLikeTime(text[tokens[0].Start..tokens[0].End])
                && tokens[1].Form == ArgForm.Brace;
            return tokens.Select((_, i) => (hasId ? i - 1 : i) switch
            {
                -1 => ParamKind.Name,
                0 => ParamKind.Alarm,
                1 => ParamKind.CommandStore,
                _ => ParamKind.ClassName,
            }).ToArray();
        };

        Reg("EVENT", Event);
        Reg("UNEVENT", c => RemoveSetting<EventSetting>(c, e => EventMatches(e, c.Text(0).Trim()), all: true));
        Reg("RAISEEVENT", c =>
        {
            var args = Enumerable.Range(1, Math.Max(0, c.Count - 1)).Select(c.Text).ToArray();
            c.Host.RaiseEvent(c.Text(0), args);
            return Flow.Normal;
        });

        Reg("BUTTON", Button);
        Reg("UNBUTTON", c =>
        {
            var id = c.Text(0);
            var buttons = c.Profile.All<Button>().ToList();
            var target = int.TryParse(id, out var n) && n >= 1 && n <= buttons.Count
                ? buttons[n - 1]
                : buttons.FirstOrDefault(b => string.Equals(b.Name, id, StringComparison.OrdinalIgnoreCase) || b.Caption == id);
            return Remove(c, target, "button");
        });

        Reg("PATH", Path);
        Reg("UNPATH", c => RemoveSetting<PathSetting>(c, p => string.Equals(p.Name, c.Text(0), StringComparison.OrdinalIgnoreCase)));
        Reg("GAUGE", Gauge);
        Reg("STATUS", Status);

        Reg("STATE", State);
        Reg("SET", Set);
        Reg("KILLALL", c =>
        {
            // #KILLALL: the settings of the current module (#MODULE), else of the window (everything but the modules);
            // #KILLALL all: every setting of every package and module.
            var all = c.HasValue(0) && c.Text(0).Trim().Equals("all", StringComparison.OrdinalIgnoreCase);
            ClassFolder scope = !all && c.Engine.DefaultClass is { ObjectType: ClassObjectType.Module } module ? module : c.Profile.Root;
            foreach (var child in scope.Children.ToList())
            {
                if (!all && scope.IsRoot && child is ClassFolder { ObjectType: ClassObjectType.Module }) continue;
                scope.Remove(child);
            }
            if (all || scope.IsRoot) c.Engine.DefaultClass = null;
            c.Engine.OnSettingsChanged(null);
            return Flow.Normal;
        });
        Reg("RENAME", Rename);
        Reg("DIRECTION", Direction);
        Reg("UNDIR", UnDirection);

        Reg("MENU", Menu).Shape = MenuShape;
        Reg("UNMENU", UnMenu);
        Reg("TAB", Tab);
        Reg("UNTAB", c => RemoveSetting<TabWord>(c, t => string.Equals(t.Name, c.Text(0).Trim(), StringComparison.OrdinalIgnoreCase)));
    }

    // ------------------------------------------------------------------ helpers

    private static bool NameIs(string settingName, string name) =>
        string.Equals(VariableStore.BaseName(settingName), VariableStore.BaseName(name), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The name argument of a setting command, with its named-parameter list: <c>kk($target,$n)</c> gives
    /// (<c>kk</c>, [<c>$target</c>, <c>$n</c>]). The parameters are kept as declared while the name part is expanded
    /// (so <c>$spell($target)</c> inside an alias gives <c>heal</c> with the parameter <c>$target</c>).
    /// </summary>
    private static (string Name, List<string> Parameters) Declaration(CommandContext c, int i)
    {
        var raw = c.Raw(i).Trim();
        var paren = raw.IndexOf('(');
        if (paren > 0 && raw.EndsWith(')'))
        {
            var basePart = raw[..paren];
            var expanded = basePart.Contains('$') || basePart.Contains('@') || basePart.Contains('%')
                ? c.RenderText(c.Engine.SubstituteStored(basePart, c.Frame, level: 1))
                : basePart;
            var parameters = raw[(paren + 1)..^1].Split(',').Select(p => p.Trim()).Where(p => p.Length > 0).ToList();
            return (expanded.Trim(), parameters);
        }
        return (c.Engine.SubstituteStored(c.Text(i), c.Frame, level: 1).Trim(), []);
    }

    /// <summary>The <c>($a,$b)</c> suffix for listings.</summary>
    private static string ParameterSuffix(IReadOnlyCollection<string> parameters) =>
        parameters.Count == 0 ? "" : "(" + string.Join(",", parameters) + ")";

    /// <summary>
    /// The class for a new setting: the named class (created if needed), else the running setting's class when it
    /// has the <c>setdef</c> option, else the default class, else the root.
    /// </summary>
    internal static ClassFolder TargetClass(CommandContext c, string? className)
    {
        if (string.IsNullOrWhiteSpace(className)) return c.Engine.ClassForNewSetting(c.Frame);
        return c.Engine.Variables.ResolveClassForCreatePublic(className.Trim(), c.Frame);
    }

    private static Flow NotFound(CommandContext c, string what)
    {
        c.Warn($"{what} \"{c.Text(0)}\" not found");
        return Flow.Normal;
    }

    private static Flow Remove(CommandContext c, SettingItem? item, string what)
    {
        if (item?.Parent is null) return NotFound(c, what);
        item.Parent.Remove(item);
        c.Engine.OnSettingsChanged(item);
        return Flow.Normal;
    }

    private static Flow RemoveSetting<T>(CommandContext c, Func<T, bool> match, bool all = false) where T : SettingItem
    {
        IEnumerable<T> candidates = c.Profile.All<T>();
        if (c.HasValue(1) && c.Profile.FindClassByName(c.Text(1)) is { } cls) candidates = cls.Descendants().OfType<T>();
        var found = candidates.Where(match).ToList();
        if (found.Count == 0) return NotFound(c, KindName(typeof(T)));
        foreach (var item in all ? found : found.Take(1))
        {
            item.Parent?.Remove(item);
            c.Engine.OnSettingsChanged(item);
        }
        return Flow.Normal;
    }

    private static T Upsert<T>(ClassFolder cls, Profile profile, Func<T, bool> match, bool searchAll = true) where T : SettingItem, new()
    {
        var existing = cls.Children.OfType<T>().FirstOrDefault(match) ?? (searchAll ? profile.All<T>().FirstOrDefault(match) : null);
        return existing ?? cls.Add(new T());
    }

    private static void List<T>(CommandContext c, Func<T, string> describe) where T : SettingItem
    {
        var items = c.Profile.All<T>().ToList();
        if (items.Count == 0) c.Echo($"No {KindName(typeof(T))}s defined.");
        foreach (var item in items) c.Echo(describe(item));
    }

    private static string KindName(Type t) => t.Name switch
    {
        nameof(EventSetting) => "event",
        nameof(FunctionSetting) => "function",
        nameof(MenuItem) => "menu item",
        nameof(TabWord) => "tab word",
        nameof(DirectionSetting) => "direction",
        nameof(LocationSetting) => "location",
        nameof(PathSetting) => "path",
        nameof(StatusBarItem) => "status item",
        _ => t.Name.ToLowerInvariant(),
    };

    // ------------------------------------------------------------------ aliases

    private static Flow Alias(CommandContext c)
    {
        if (c.Count == 0)
        {
            List<Alias>(c, a => $"{a.Name}{ParameterSuffix(a.Parameters)} = {a.Script}");
            return Flow.Normal;
        }
        var (name, parameters) = Declaration(c, 0);
        if (c.Count == 1)
        {
            var a = c.Engine.FindAlias(name);
            c.Echo(a is null ? $"Alias \"{name}\" is not defined." : $"{a.Name}{ParameterSuffix(a.Parameters)} = {a.Script}");
            return Flow.Normal;
        }
        var cls = TargetClass(c, c.HasValue(2) ? c.Text(2) : null);
        var alias = Upsert<Alias>(cls, c.Profile, a => NameIs(a.Name, name), searchAll: !c.HasValue(2));
        alias.Name = name;
        alias.Parameters.Clear();
        alias.Parameters.AddRange(parameters);
        alias.Script = c.Stored(1);
        c.Engine.OnSettingsChanged(alias);
        return Flow.Normal;
    }

    // ------------------------------------------------------------------ triggers

    /// <summary>
    /// Argument shape of trigger commands: <c>[id] {pattern} {commands} [class] [options]</c>. The first argument is
    /// an id when it is not braced and is followed by a braced pattern and a braced command block.
    /// </summary>
    private static ParamKind[] TriggerShape(IReadOnlyList<ArgToken> tokens, string text)
    {
        var hasId = HasTriggerId(tokens.Select(t => t.Form).ToList());
        return tokens.Select((_, i) => (hasId ? i - 1 : i) switch
        {
            -1 => ParamKind.Name,
            0 => ParamKind.Pattern,
            1 => ParamKind.CommandStore,
            2 => ParamKind.ClassName,
            _ => ParamKind.String,
        }).ToArray();
    }

    private static bool HasTriggerId(IReadOnlyList<ArgForm> forms) =>
        forms.Count >= 3 && forms[0] is not (ArgForm.Brace or ArgForm.Paren) &&
        forms[1] is ArgForm.Brace or ArgForm.Paren && forms[2] == ArgForm.Brace;

    /// <summary>The state-0 settings of a trigger option list that are not trigger flags.</summary>
    private sealed record TriggerOptions(TriggerConditionType? Type, int Param, string? LineColor);

    /// <summary>
    /// Applies a trigger option string list (<c>nocr|prompt|case|verbatim|notrig|stop|pri=10|regex|line=red|Skip|Param=5...</c>)
    /// to the flags, priority and pattern type of <paramref name="t"/>; returns the type keyword, <c>param=</c> and
    /// <c>line=</c> values.
    /// </summary>
    private static TriggerOptions ApplyTriggerOptions(Trigger t, string options)
    {
        var param = 0;
        string? lineColor = null;
        TriggerConditionType? type = null;
        foreach (var raw in options.Split('|', ',', ' '))
        {
            var word = raw.Trim();
            if (word.Length == 0) continue;
            var eq = word.IndexOf('=');
            var key = (eq > 0 ? word[..eq] : word).ToLowerInvariant();
            var value = eq > 0 ? word[(eq + 1)..] : "";
            switch (key)
            {
                case "nocr": t.Flags &= ~TriggerFlags.OnLine; break;
                case "prompt": t.Flags |= TriggerFlags.OnPrompt; break;
                case "cr" or "newline": t.Flags |= TriggerFlags.OnLine; break;
                case "case": t.Flags |= TriggerFlags.CaseSensitive; break;
                case "color" or "ansi": t.Flags |= TriggerFlags.MatchColor; break;
                case "stop": t.Flags |= TriggerFlags.StopFurther; break;
                case "repeat": t.Flags |= TriggerFlags.RepeatMatches; break;
                case "temp": t.Flags |= TriggerFlags.Temporary; break;
                case "verbatim": t.Flags |= TriggerFlags.Verbatim; break;
                case "notrig": t.Flags |= TriggerFlags.NoTriggerOnTrigger; break;
                case "disable": t.Enabled = false; break;
                case "regex": t.PatternType = TriggerPatternType.Regex; break;
                case "pri" or "priority": if (int.TryParse(value, out var pri)) t.Priority = pri; break;
                case "param": int.TryParse(value, out param); break;
                case "line": if (value.Length > 0) lineColor = value; break;
                default:
                    if (ParseStateType(key) is { } st) type = st;
                    break;
            }
        }
        if (type == TriggerConditionType.CommandInput) t.Flags = (t.Flags & ~TriggerFlags.OnLine) | TriggerFlags.OnInput;
        return new TriggerOptions(type, param, lineColor);
    }

    /// <summary>Maps a trigger/condition type keyword to a state type.</summary>
    private static TriggerConditionType? ParseStateType(string keyword) => keyword.ToLowerInvariant() switch
    {
        "pattern" => TriggerConditionType.Pattern,
        "exp" or "expression" => TriggerConditionType.Expression,
        "alarm" => TriggerConditionType.Alarm,
        "input" or "command input" or "commandinput" or "oninput" => TriggerConditionType.CommandInput,
        "skip" => TriggerConditionType.Skip,
        "wait" => TriggerConditionType.Wait,
        "looppat" or "looppattern" => TriggerConditionType.LoopPattern,
        "looplines" => TriggerConditionType.LoopLines,
        "loopexp" => TriggerConditionType.LoopExpression,
        "dur" or "duration" => TriggerConditionType.Duration,
        "manual" => TriggerConditionType.Manual,
        "loopexpression" => TriggerConditionType.LoopExpression,
        "within" => TriggerConditionType.WithinLines,
        "reparse" => TriggerConditionType.Reparse,
        "mxp" => TriggerConditionType.Mxp,
        "telnet" => TriggerConditionType.Telnet,
        "gmcp" => TriggerConditionType.Gmcp,
        _ => null,
    };

    private static Flow DefineTrigger(CommandContext c)
    {
        var command = c.Statement.Command.Name;
        if (c.Count == 0)
        {
            List<Trigger>(c, t => $"{(t.Name.Length > 0 ? t.Name + ": " : "")}{{{t.Pattern}}} = {t.Script}");
            return Flow.Normal;
        }
        var hasId = HasTriggerId(c.Args.Select(a => a.Form).ToList());
        var offset = hasId ? 1 : 0;
        var id = hasId ? c.Text(0) : "";
        var patternArg = c.Args[offset];
        var isExpression = patternArg.Form == ArgForm.Paren;
        var pattern = isExpression ? c.Engine.SubstituteStored(patternArg.Content, c.Frame) : c.Engine.SubstitutePattern(c.Raw(offset), c.Frame);
        var script = c.Count > offset + 1 ? c.Stored(offset + 1) : "";
        var className = c.HasValue(offset + 2) ? c.Text(offset + 2) : null;
        var options = c.Count > offset + 3 ? string.Join('|', Enumerable.Range(offset + 3, c.Count - offset - 3).Select(c.Text)) : "";
        var cls = TargetClass(c, className);

        // A trigger of type "alarm" is a timed trigger: azMUD keeps those as Alarm settings.
        var scratch = new Trigger();
        if (ApplyTriggerOptions(scratch, options).Type == TriggerConditionType.Alarm && command is "TRIGGER" or "ACTION" or "TEMP")
            return DefineAlarm(c, cls, id, pattern, script, className is null, temporary: command == "TEMP", scratch);

        var trigger = Upsert<Trigger>(cls, c.Profile,
            t => hasId ? string.Equals(t.Name, id, StringComparison.OrdinalIgnoreCase) : t.Name.Length == 0 && t.Pattern == pattern,
            searchAll: className is null);
        trigger.Name = id;
        trigger.Pattern = pattern;
        trigger.Script = script;
        trigger.Conditions.Clear();
        trigger.Flags = TriggerFlags.Default;
        trigger.Param = 0;
        trigger.LineColor = null;
        trigger.PatternType = command == "REGEX" ? TriggerPatternType.Regex : TriggerPatternType.ZMud;
        trigger.TriggerType = isExpression ? TriggerConditionType.Expression : TriggerConditionType.Pattern;
        switch (command)
        {
            case "TEMP":
                trigger.Flags |= TriggerFlags.Temporary;
                break;
            case "ONINPUT":
                trigger.Flags = TriggerFlags.OnInput;
                trigger.TriggerType = TriggerConditionType.CommandInput;
                break;
            case "MXPTRIG":
                trigger.TriggerType = TriggerConditionType.Mxp;
                break;
        }
        var parsed = ApplyTriggerOptions(trigger, options);
        if (parsed.Type is { } type) trigger.TriggerType = type;
        trigger.Param = parsed.Param;
        trigger.LineColor = parsed.LineColor;
        c.Engine.LastTrigger = trigger;
        c.Engine.OnSettingsChanged(trigger);
        return Flow.Normal;
    }

    /// <summary>#TRIGGER/#TEMP with the <c>alarm</c> type: the pattern is a time pattern.</summary>
    private static Flow DefineAlarm(CommandContext c, ClassFolder cls, string id, string spec, string script, bool searchAll, bool temporary, Trigger options)
    {
        spec = spec.Trim();
        var alarm = Upsert<Alarm>(cls, c.Profile,
            a => id.Length > 0 ? string.Equals(a.Name, id, StringComparison.OrdinalIgnoreCase) : a.Name.Length == 0 && a.TimeSpec == spec,
            searchAll);
        alarm.Name = id;
        alarm.TimeSpec = spec;
        alarm.Script = script;
        alarm.Temporary = temporary || spec.StartsWith('+');
        alarm.Enabled = options.Enabled;
        alarm.Priority = options.Priority;
        c.Engine.OnSettingsChanged(alarm);
        return Flow.Normal;
    }

    private static Flow Condition(CommandContext c)
    {
        var hasId = HasTriggerId(c.Args.Select(a => a.Form).ToList());
        var offset = hasId ? 1 : 0;
        Trigger? trigger;
        if (hasId)
        {
            var id = c.Text(0);
            trigger = c.Profile.All<Trigger>().FirstOrDefault(t => string.Equals(t.Name, id, StringComparison.OrdinalIgnoreCase) || t.Pattern == id);
        }
        else trigger = c.Engine.LastTrigger is { Parent: not null } last ? last : null;
        if (trigger is null)
        {
            c.Error("no trigger to add a condition to");
            return Flow.Normal;
        }
        if (c.Count <= offset) return Flow.Normal;
        var patternArg = c.Args[offset];
        var condition = new TriggerCondition
        {
            Pattern = patternArg.Form == ArgForm.Paren ? c.Engine.SubstituteStored(patternArg.Content, c.Frame) : c.Engine.SubstitutePattern(c.Raw(offset), c.Frame),
            Script = c.Count > offset + 1 ? c.Stored(offset + 1) : "",
            ConditionType = patternArg.Form == ArgForm.Paren ? TriggerConditionType.Expression : TriggerConditionType.Pattern,
        };
        var options = c.Count > offset + 2 ? string.Join('|', Enumerable.Range(offset + 2, c.Count - offset - 2).Select(c.Text)) : "";
        var scratch = new Trigger { Pattern = condition.Pattern };
        var parsed = ApplyTriggerOptions(scratch, options);
        condition.Flags = scratch.Flags;
        condition.PatternType = scratch.PatternType;
        condition.Param = parsed.Param;
        condition.LineColor = parsed.LineColor;
        if (parsed.Type is { } type) condition.ConditionType = type;
        trigger.Conditions.Add(condition);
        c.Engine.OnSettingsChanged(trigger);
        return Flow.Normal;
    }

    // ------------------------------------------------------------------ classes

    private static readonly string[] ClassOptions = ["enable", "disable", "remove", "hidden", "menu", "setdef"];

    private static Flow Class(CommandContext c)
    {
        if (c.Count == 0)
        {
            foreach (var cls in c.Profile.All<ClassFolder>())
                c.Echo($"{cls.FullPath}: {(cls.Enabled ? "enabled" : "disabled")}{(cls.Flags == ClassFlags.None ? "" : " {" + ClassOptionText(cls.Flags) + "}")}");
            return Flow.Normal;
        }
        var name = c.Text(0).Trim();
        if (c.Count == 1)
        {
            c.Engine.DefaultClass = name is "" or "0" ? null : c.Engine.Variables.ResolveClassForCreatePublic(name, c.Frame);
            c.Engine.OnSettingsChanged(null);
            return Flow.Normal;
        }
        var target = c.Engine.Variables.ResolveClassForCreatePublic(name, c.Frame);
        var second = c.Text(1).Trim();
        var words = second.Split(['|', ',', ' '], StringSplitOptions.RemoveEmptyEntries);
        if (words.Length > 0 && words.All(w => ClassOptions.Contains(w.ToLowerInvariant())))
        {
            // #CLASS name {options} (the export form) defines the class options.
            var flags = ClassFlags.None;
            foreach (var w in words)
            {
                flags |= w.ToLowerInvariant() switch
                {
                    "enable" => ClassFlags.EnableOnConnect,
                    "disable" => ClassFlags.DisableOnConnect,
                    "remove" => ClassFlags.Remove,
                    "hidden" => ClassFlags.Hidden,
                    "menu" => ClassFlags.SubMenu,
                    "setdef" => ClassFlags.SetDefault,
                    _ => ClassFlags.None,
                };
            }
            target.Flags = flags;
        }
        else if (second.Length == 0 && c.Args[1].Form == ArgForm.Brace) target.Flags = ClassFlags.None;
        else target.Enabled = c.Expr(1).AsBool();
        c.Engine.OnSettingsChanged(target);
        return Flow.Normal;
    }

    private static string ClassOptionText(ClassFlags flags)
    {
        var words = new List<string>();
        for (var i = 0; i < ClassOptions.Length; i++)
            if (((int)flags & (1 << i)) != 0) words.Add(ClassOptions[i]);
        return string.Join('|', words);
    }

    /// <summary>#T+/#T-: enables or disables a class (searched first) or the setting with that id.</summary>
    private static Flow Toggle(CommandContext c, bool enable)
    {
        var name = c.Text(0).Trim();
        var type = c.HasValue(1) ? c.Text(1).Trim().ToLowerInvariant() : "";
        var item = FindSettingById(c, name, type);
        if (item is null) return NotFound(c, "class or setting");
        item.Enabled = enable;
        c.Engine.OnSettingsChanged(item is ClassFolder ? null : item);
        return Flow.Normal;
    }

    /// <summary>Finds a setting by id for #T+, #T-, %class, %trigger...: classes first, then other kinds.</summary>
    internal static SettingItem? FindSettingById(CommandContext c, string name, string type = "") =>
        FindSettingById(c.Profile, name, type);

    internal static SettingItem? FindSettingById(Profile profile, string name, string type = "")
    {
        if (name.Length == 0) return null;
        bool Wants(string t) => type.Length == 0 || type == t;
        if (Wants("class") || Wants("module") || Wants("window"))
        {
            // A module or window is a class of that kind (cMUD: %class "can be used to determine the enabled/disabled
            // state of any named setting including windows and modules").
            ClassObjectType? kind = type switch { "module" => ClassObjectType.Module, "window" => ClassObjectType.Window, _ => null };
            var path = name.StartsWith("//", StringComparison.Ordinal) ? name[2..] : name.StartsWith('/') ? name[1..] : name;
            var cls = name.Contains('/') ? profile.Root.ResolveClass(path)
                : kind is { } k ? profile.All<ClassFolder>().FirstOrDefault(f => f.ObjectType == k && string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase))
                : profile.FindClassByName(name);
            if (cls is not null && (kind is null || cls.ObjectType == kind)) return cls;
        }
        var all = profile.Root.Descendants().ToList();
        if (Wants("trigger"))
            if (all.OfType<Trigger>().FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase) || t.Pattern == name) is { } t) return t;
        if (Wants("alias"))
            if (all.OfType<Alias>().FirstOrDefault(a => NameIs(a.Name, name)) is { } a) return a;
        if (Wants("variable") || Wants("var"))
            if (all.OfType<Variable>().FirstOrDefault(v => NameIs(v.Name, name)) is { } v) return v;
        if (Wants("alarm"))
            if (all.OfType<Alarm>().FirstOrDefault(al => string.Equals(al.Name, name, StringComparison.OrdinalIgnoreCase)) is { } al) return al;
        if (Wants("macro") || Wants("key"))
            if (all.OfType<Macro>().FirstOrDefault(m => string.Equals(m.Key, KeyName(name), StringComparison.OrdinalIgnoreCase)) is { } m) return m;
        if (Wants("button"))
            if (all.OfType<Button>().FirstOrDefault(b => string.Equals(b.Name, name, StringComparison.OrdinalIgnoreCase)) is { } b) return b;
        if (Wants("event"))
            if (all.OfType<EventSetting>().FirstOrDefault(e => EventMatches(e, name)) is { } e) return e;
        if (Wants("function") || Wants("func"))
            if (all.OfType<FunctionSetting>().FirstOrDefault(fn => NameIs(fn.Name, name)) is { } fn) return fn;
        if (Wants("menu"))
            if (all.OfType<MenuItem>().FirstOrDefault(m => string.Equals(m.Name, name, StringComparison.OrdinalIgnoreCase) || m.Caption == name) is { } mi) return mi;
        if (Wants("tab"))
            if (all.OfType<TabWord>().FirstOrDefault(tw => string.Equals(tw.Name, name, StringComparison.OrdinalIgnoreCase)) is { } tw) return tw;
        if (Wants("direction") || Wants("dir"))
            if (all.OfType<DirectionSetting>().FirstOrDefault(d => d.Character == name || string.Equals(d.Name, name, StringComparison.OrdinalIgnoreCase)) is { } d) return d;
        if (Wants("location") || Wants("loc"))
            if (all.OfType<LocationSetting>().FirstOrDefault(l => string.Equals(l.Name, name, StringComparison.OrdinalIgnoreCase)) is { } l) return l;
        if (Wants("path"))
            if (all.OfType<PathSetting>().FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)) is { } p) return p;
        if (Wants("status"))
            if (all.OfType<StatusBarItem>().FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase)) is { } s) return s;
        if (Wants("gauge"))
            if (all.OfType<Gauge>().FirstOrDefault(g => string.Equals(g.Name, name, StringComparison.OrdinalIgnoreCase)) is { } g) return g;
        return null;
    }

    /// <summary>An event handler matches its id (<see cref="SettingItem.Name"/>) or its event name.</summary>
    private static bool EventMatches(EventSetting e, string idOrName) =>
        idOrName.Length > 0 && (string.Equals(e.Name, idOrName, StringComparison.OrdinalIgnoreCase) ||
                                string.Equals(e.EventName, idOrName, StringComparison.OrdinalIgnoreCase));

    // ------------------------------------------------------------------ keys, alarms, events, buttons

    private static string KeyName(string key) => key.Trim().TrimStart('<').TrimEnd('>').ToUpperInvariant();

    /// <summary>#KEY options: <c>append</c>, <c>nosend</c>, <c>chain</c> (anything else is ignored).</summary>
    private static MacroOptions ParseMacroOptions(string options)
    {
        var result = MacroOptions.Default;
        foreach (var raw in options.Split('|', ',', ' '))
        {
            switch (raw.Trim().ToLowerInvariant())
            {
                case "append": result |= MacroOptions.Append; break;
                case "nosend": result &= ~MacroOptions.Send; break;
                case "chain": result |= MacroOptions.DaisyChain; break;
            }
        }
        return result;
    }

    private static Flow Key(CommandContext c)
    {
        if (c.Count == 0)
        {
            List<Macro>(c, m => $"{m.Key} = {m.Script}");
            return Flow.Normal;
        }
        var key = KeyName(c.Text(0));
        var cls = TargetClass(c, c.HasValue(2) ? c.Text(2) : null);
        var macro = Upsert<Macro>(cls, c.Profile, m => string.Equals(m.Key, key, StringComparison.OrdinalIgnoreCase));
        macro.Key = key;
        macro.Script = c.Stored(1);
        macro.Options = ParseMacroOptions(c.HasValue(3) ? c.Text(3) : "");
        c.Engine.OnSettingsChanged(macro);
        return Flow.Normal;
    }

    /// <summary>
    /// An unbraced time pattern (cMUD's <c>#ALARM +4 {...}</c>, <c>#ALARM *10 {...}</c>, <c>#ALARM 12:30 {...}</c>), not an
    /// alarm's id: ids start with a letter.
    /// </summary>
    private static bool LooksLikeTime(string? text) =>
        text?.TrimStart() is { Length: > 0 } t && (t[0] is '+' or '*' or '-' || char.IsDigit(t[0]) || t.Contains(':'));

    private static Flow Alarm(CommandContext c)
    {
        if (c.Count == 0)
        {
            List<Alarm>(c, a => $"{(a.Name.Length > 0 ? a.Name + ": " : "")}{{{a.TimeSpec}}} = {a.Script}");
            return Flow.Normal;
        }
        var hasId = c.Count >= 2 && c.Args[0].Form is not (ArgForm.Brace or ArgForm.Paren) && !LooksLikeTime(c.Args[0].Raw)
            && c.Args[1].Form == ArgForm.Brace;
        var offset = hasId ? 1 : 0;
        var id = hasId ? c.Text(0) : "";
        var spec = c.Raw(offset).Trim();
        if (spec.Contains('@') || spec.Contains('%')) spec = c.RenderText(spec).Trim();
        var profile = c.Profile;
        if (hasId && c.Count == 2)
        {
            // #ALARM id {pattern}: change the pattern of an existing alarm.
            var existing = profile.All<Alarm>().FirstOrDefault(a => string.Equals(a.Name, id, StringComparison.OrdinalIgnoreCase));
            if (existing is null) return NotFound(c, "alarm");
            existing.TimeSpec = spec;
            existing.Temporary = spec.StartsWith('+');
            c.Engine.OnSettingsChanged(existing);
            return Flow.Normal;
        }
        var cls = TargetClass(c, c.HasValue(offset + 2) ? c.Text(offset + 2) : null);
        var alarm = Upsert<Alarm>(cls, profile, a => hasId ? string.Equals(a.Name, id, StringComparison.OrdinalIgnoreCase) : a.Name.Length == 0 && a.TimeSpec == spec);
        alarm.Name = id;
        alarm.TimeSpec = spec;
        alarm.Script = c.Count > offset + 1 ? c.Stored(offset + 1) : "";
        alarm.Temporary = spec.StartsWith('+');
        c.Engine.OnSettingsChanged(alarm);
        return Flow.Normal;
    }

    private static Flow Event(CommandContext c)
    {
        if (c.Count == 0)
        {
            List<EventSetting>(c, e => $"{(e.Name.Length > 0 ? e.Name + ": " : "")}{e.EventName}{ParameterSuffix(e.Parameters)} = {e.Script}");
            return Flow.Normal;
        }
        var (eventName, parameters) = Declaration(c, 0);
        var cls = TargetClass(c, c.HasValue(2) ? c.Text(2) : null);
        // #EVENT updates the class's handler of that event that has no id (handlers with an id are separate).
        var handler = cls.Children.OfType<EventSetting>().FirstOrDefault(e => e.Name.Length == 0 && string.Equals(e.EventName, eventName, StringComparison.OrdinalIgnoreCase))
                      ?? cls.Add(new EventSetting());
        handler.EventName = eventName;
        handler.Parameters.Clear();
        handler.Parameters.AddRange(parameters);
        handler.Script = c.Count > 1 ? c.Stored(1) : "";
        c.Engine.OnSettingsChanged(handler);
        return Flow.Normal;
    }

    /// <summary>
    /// The <c>button.*</c> extension keys of the positional #BUTTON arguments (the full export form, see
    /// docs/reference/zscript-commands.md): index → key. Caption [1], commands [2], on-caption [3], off-command [4],
    /// variable [6], kind [16], class [18], tooltip [20] and id [21] are first-class.
    /// </summary>
    private static readonly (int Index, string Key)[] ButtonExtensions =
    [
        (5, "button.value"), (7, "button.image"), (8, "button.autoSize"), (9, "button.width"), (10, "button.height"),
        (11, "button.autoPos"), (12, "button.top"), (13, "button.left"), (14, "button.offColor"), (15, "button.color"),
        (17, "button.margin"), (19, "button.options"), (22, "button.panel"),
    ];

    private static Flow Button(CommandContext c)
    {
        if (c.Count == 0)
        {
            List<Button>(c, b => $"{b.Name}: {b.Caption} = {b.Script}");
            return Flow.Normal;
        }
        var id = c.Text(0).Trim();
        var buttons = c.Profile.All<Button>().ToList();
        var isNumber = int.TryParse(id, out var n);
        var existing = isNumber && n >= 1 && n <= buttons.Count
            ? buttons[n - 1]
            : buttons.FirstOrDefault(b => string.Equals(b.Name, id, StringComparison.OrdinalIgnoreCase));
        if (c.Count == 1)
        {
            // Click the button: a toggle runs the command of its state and flips.
            if (existing is null) return NotFound(c, "button");
            if (existing.IsToggle) SetToggle(c, existing, !existing.IsOn);
            else RunButtonScript(c, existing, existing.Script);
            return Flow.Normal;
        }
        if (c.Count == 2 && existing is { IsToggle: true } toggle && c.Args[1].Form != ArgForm.Brace && c.Expr(1) is { IsNumeric: true } state)
        {
            // #BUTTON n 0|1 (DB p2): turns a toggle button off (zero) or on (non-zero).
            SetToggle(c, toggle, state.AsBool());
            return Flow.Normal;
        }
        var explicitId = c.HasValue(21) ? c.Text(21).Trim() : null;
        if (explicitId is not null && buttons.FirstOrDefault(b => string.Equals(b.Name, explicitId, StringComparison.OrdinalIgnoreCase)) is { } byId)
            existing = byId;
        var cls = TargetClass(c, c.HasValue(18) ? c.Text(18) : null);
        var button = existing is not null && id != "0" ? existing : cls.Add(new Button { Name = isNumber ? "" : id });
        if (explicitId is not null) button.Name = explicitId;
        if (isNumber && id != "0") button.SetExtension("button.number", id);
        button.Caption = c.Text(1);
        if (c.Count > 2) button.Script = c.Stored(2);
        if (c.HasValue(3)) button.OffCaption = c.Text(3);
        if (c.HasValue(4)) button.OffScript = c.Stored(4);
        button.Type = ButtonKind(c.HasValue(16) ? c.Raw(16).Trim() : "", toggle: c.HasValue(3) || c.HasValue(4), out var kindData);
        button.SetExtension("button.kind", kindData);
        if (c.HasValue(6)) button.Variable = c.Raw(6).Trim().TrimStart('@');
        if (c.HasValue(20)) button.ToolTip = c.Text(20);
        foreach (var (index, key) in ButtonExtensions)
            if (c.HasValue(index)) button.SetExtension(key, c.Raw(index));
        c.Engine.OnSettingsChanged(button);
        return Flow.Normal;
    }

    /// <summary>
    /// Puts a toggle button in state <paramref name="on"/>: when the state changes, the On-command (turned on) or the
    /// Off-command (turned off) runs, and the state goes to the button's variable, as a click on the button does.
    /// </summary>
    private static void SetToggle(CommandContext c, Button button, bool on)
    {
        if (button.IsOn == on) return;
        var script = on ? button.Script : button.OffScript ?? "";
        button.IsOn = on;
        if (button.Variable is { Length: > 0 } variable) c.Engine.SetVariable(variable.TrimStart('@'), ZValue.FromInteger(on ? 1 : 0));
        c.Engine.OnSettingsChanged(button);
        RunButtonScript(c, button, script);
    }

    private static void RunButtonScript(CommandContext c, Button button, string script)
    {
        if (script.Length > 0) c.Host.RunScript(script, button.Language, new Core.Scripting.ScriptContext { Source = button });
    }

    /// <summary>
    /// The button type of the Button-Kind argument: <c>Separ</c>, <c>Menu</c>, <c>Gauge|color|lowcolor|max|low</c>,
    /// a type name or its number (cMUD <c>cButtonType</c>); empty = push, or toggle when an "on" caption or "off"
    /// command is given. <paramref name="data"/> receives the gauge parameters, if any.
    /// </summary>
    private static ButtonType ButtonKind(string kind, bool toggle, out string? data)
    {
        data = null;
        var parts = kind.Split('|');
        var head = parts[0].Trim().ToLowerInvariant();
        if (parts.Length > 1) data = string.Join('|', parts.Skip(1));
        if (int.TryParse(head, out var number) && Enum.IsDefined(typeof(ButtonType), number)) return (ButtonType)number;
        return head switch
        {
            "" => toggle ? ButtonType.Toggle : ButtonType.Push,
            "push" or "button" => ButtonType.Push,
            "toggle" => ButtonType.Toggle,
            "multi" or "multistate" or "multi-state" => ButtonType.MultiState,
            "gauge" => ButtonType.Gauge,
            _ when head.StartsWith("separ", StringComparison.Ordinal) => ButtonType.Separator,
            "menu" => ButtonType.Menu,
            _ => toggle ? ButtonType.Toggle : ButtonType.Push,
        };
    }

    // ------------------------------------------------------------------ paths, gauges, status

    private static Flow Path(CommandContext c)
    {
        var walker = c.Engine.Speedwalk;
        if (c.Count == 0)
        {
            c.Echo(walker.Recording is null ? "No path is being recorded." : $"Current path: .{walker.RecordedPath}");
            return Flow.Normal;
        }
        var name = c.Text(0).Trim();
        var value = c.Count > 1 ? c.Text(1).Trim() : walker.RecordedPath;
        if (value.Length > 0 && value[0] == c.Profile.Syntax.SpeedwalkChar) value = value[1..];
        var path = Upsert<PathSetting>(TargetClass(c, null), c.Profile, p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
        path.Name = name;
        path.Speedwalk = value;
        c.Engine.OnSettingsChanged(path);
        return Flow.Normal;
    }

    /// <summary>#GAUGE id caption [value maxvalue lowvalue class normcolor lowcolor backcolor].</summary>
    private static Flow Gauge(CommandContext c)
    {
        var id = c.Text(0);
        var cls = TargetClass(c, c.HasValue(5) ? c.Text(5) : null);
        var gauge = Upsert<Gauge>(cls, c.Profile, g => string.Equals(g.Name, id, StringComparison.OrdinalIgnoreCase));
        gauge.Name = id;
        if (c.Count > 1) gauge.Caption = c.Text(1);
        if (c.Count > 2) gauge.ValueExpression = c.Raw(2);
        if (c.Count > 3) gauge.MaxExpression = c.Raw(3);
        if (c.Count > 4) gauge.LowExpression = c.HasValue(4) ? c.Raw(4) : null;
        if (c.HasValue(6)) gauge.Color = c.Text(6);
        if (c.HasValue(7)) gauge.SetExtension("gauge.lowColor", c.Text(7));
        if (c.HasValue(8)) gauge.SetExtension("gauge.backColor", c.Text(8));
        c.Engine.OnSettingsChanged(gauge);
        return Flow.Normal;
    }

    private static Flow Status(CommandContext c)
    {
        if (c.Count == 0)
        {
            List<StatusBarItem>(c, s => $"{s.Name}: {s.Expression}");
            return Flow.Normal;
        }
        var definition = c.Raw(0);
        var id = c.HasValue(2) ? c.Text(2) : "";
        var cls = TargetClass(c, c.HasValue(1) ? c.Text(1) : null);
        var item = Upsert<StatusBarItem>(cls, c.Profile, s => string.Equals(s.Name, id, StringComparison.OrdinalIgnoreCase));
        item.Name = id;
        item.Expression = definition;
        c.Engine.OnSettingsChanged(item);
        ShowStatus(c);
        return Flow.Normal;
    }

    /// <summary>Redraws the status bar after an item changed (all items, see <see cref="ZScriptEngine.RefreshStatus"/>).</summary>
    internal static void ShowStatus(CommandContext c) => c.Engine.RefreshStatus();

    // ------------------------------------------------------------------ trigger states

    private static Trigger? FindTrigger(CommandContext c, string id) =>
        c.Profile.All<Trigger>().FirstOrDefault(t => string.Equals(t.Name, id, StringComparison.OrdinalIgnoreCase) || t.Pattern == id);

    private static Flow State(CommandContext c)
    {
        Trigger? trigger;
        int? state = null;
        if (c.Count == 0) trigger = c.Engine.LastTrigger;
        else if (c.Count == 1 && c.Expr(0).IsInteger)
        {
            trigger = c.Engine.LastTrigger;
            state = c.Expr(0).AsInt32();
        }
        else
        {
            trigger = FindTrigger(c, c.Text(0));
            if (c.Count > 1) state = c.Expr(1).AsInt32();
        }
        if (trigger is null) return NotFound(c, "trigger");
        if (c.Host.TriggerControl is not { } control)
        {
            c.Warn("trigger states are not supported by this host");
            return Flow.Normal;
        }
        if (state is { } s and > 0) control.SetState(trigger, s);
        else control.Reset(trigger);
        return Flow.Normal;
    }

    private static Flow Set(CommandContext c)
    {
        Trigger? trigger;
        var index = 0;
        if (c.Count > 0 && !c.Expr(0).IsInteger)
        {
            trigger = FindTrigger(c, c.Text(0));
            index = 1;
        }
        else trigger = c.Engine.LastTrigger;
        if (trigger is null) return NotFound(c, "trigger");
        var state = c.Has(index) ? c.Expr(index).AsInt32() : 0;
        var value = !c.HasValue(index + 1) || c.Expr(index + 1).AsBool();
        if (c.Host.TriggerControl is not { } control)
        {
            c.Warn("trigger states are not supported by this host");
            return Flow.Normal;
        }
        if (state < 0) state = control.GetState(trigger);
        control.SetCondition(trigger, state, value);
        return Flow.Normal;
    }

    private static Flow Rename(CommandContext c)
    {
        var oldName = c.Raw(0).Trim();
        var newName = c.Raw(1).Trim().TrimStart('@', '.');
        SettingItem? item = oldName switch
        {
            ['@', ..] => c.Engine.Variables.Find(oldName[1..], c.Frame),
            ['.', ..] => c.Engine.Speedwalk.FindPath(oldName[1..]),
            _ => c.Profile.All<Alias>().FirstOrDefault(a => NameIs(a.Name, oldName)),
        };
        if (item is null) return NotFound(c, "setting");
        // A name from an old profile may still carry its parameter list: move it to Parameters.
        if (item.Name.Contains('(') && item is Alias { Parameters.Count: 0 } legacy)
            legacy.Parameters.AddRange(VariableStore.DeclaredParameters(item.Name).Select(p => "$" + p));
        else if (item.Name.Contains('(') && item is Variable { Parameters.Count: 0 } legacyVar)
            legacyVar.Parameters.AddRange(VariableStore.DeclaredParameters(item.Name).Select(p => "$" + p));
        var paren = newName.IndexOf('(');
        item.Name = paren > 0 ? newName[..paren].Trim() : newName;
        c.Engine.OnSettingsChanged(item);
        return Flow.Normal;
    }

    // ------------------------------------------------------------------ directions

    /// <summary>
    /// Before the first #DIR/#UNDIR of a profile that has no direction settings (so it uses the stock English
    /// directions), the stock directions are created as settings in <paramref name="cls"/>, so they stay defined.
    /// </summary>
    private static void MaterializeStockDirections(CommandContext c, ClassFolder cls)
    {
        var migrated = DirectionTable.MigrateLegacyOption(c.Profile);
        if (!c.Profile.All<DirectionSetting>().Any())
        {
            foreach (var d in DirectionTable.CreateStockSettings()) cls.Add(d);
            migrated = true;
        }
        if (migrated) c.Engine.OnSettingsChanged(null);
    }

    private static DirectionSetting? FindDirection(IEnumerable<SettingItem> items, string character) =>
        items.OfType<DirectionSetting>().FirstOrDefault(d => string.Equals(d.Character, character, StringComparison.OrdinalIgnoreCase));

    /// <summary>#DIR dirchar[revchar] commands [mapdir] [class]: creates or updates a <see cref="DirectionSetting"/>.</summary>
    private static Flow Direction(CommandContext c)
    {
        var chars = c.Text(0).Trim();
        if (chars.Length == 0)
        {
            foreach (var d in c.Engine.Directions.All)
                c.Echo($"{d.Char}{d.Reverse}: {string.Join('|', d.Commands)}{(d.MapDirection is { } m ? " " + m : "")}");
            return Flow.Normal;
        }
        var commands = c.TextValue(1).AsList().Strings.Where(s => s.Length > 0).ToList();
        // The map direction: the third argument ("none" = not a map direction; unknown names are "other"), else the
        // direction the first command names, if any.
        Core.Mapping.Direction? mapDir = null;
        if (c.HasValue(2))
        {
            if (!DirectionTable.TryParseMapDirection(c.Text(2), out mapDir)) mapDir = Core.Mapping.Direction.Other;
        }
        else if (commands.Count > 0) DirectionTable.TryParseMapDirection(commands[0], out mapDir);
        var className = c.HasValue(3) ? c.Text(3) : null;
        var cls = TargetClass(c, className);
        MaterializeStockDirections(c, cls);
        var character = chars[0].ToString();
        var direction = FindDirection(cls.Children, character)
                        ?? (className is null ? FindDirection(c.Profile.All<DirectionSetting>(), character) : null)
                        ?? cls.Add(new DirectionSetting());
        direction.Character = character;
        direction.ReverseCharacter = chars.Length > 1 ? chars[1].ToString() : null;
        direction.MapDirection = mapDir;
        direction.Commands.Clear();
        direction.Commands.AddRange(commands);
        c.Engine.OnSettingsChanged(direction);
        return Flow.Normal;
    }

    /// <summary>#UNDIR dirchar [class]: removes a direction.</summary>
    private static Flow UnDirection(CommandContext c)
    {
        var text = c.Text(0).Trim();
        if (text.Length == 0) return Flow.Normal;
        var cls = c.HasValue(1) ? c.Profile.FindClassByName(c.Text(1)) : null;
        MaterializeStockDirections(c, cls ?? TargetClass(c, null));
        var items = cls is null ? c.Profile.All<DirectionSetting>().ToList() : cls.Descendants().OfType<DirectionSetting>().ToList();
        var found = items.Where(d => string.Equals(d.Character, text[..1], StringComparison.OrdinalIgnoreCase)).ToList();
        if (found.Count == 0) return NotFound(c, "direction");
        foreach (var d in found)
        {
            d.Parent?.Remove(d);
            c.Engine.OnSettingsChanged(d);
        }
        return Flow.Normal;
    }

    // ------------------------------------------------------------------ speed menus and tab words

    /// <summary>
    /// <c>#MENU [id|number] caption {commands} [class subclass]</c>: the first argument is an id (or position) when
    /// the third argument is the command block.
    /// </summary>
    private static ParamKind[] MenuShape(IReadOnlyList<ArgToken> tokens, string text)
    {
        var hasId = tokens.Count >= 3 && tokens[1].Form != ArgForm.Brace && tokens[2].Form == ArgForm.Brace;
        return tokens.Select((_, i) => (hasId ? i - 1 : i) switch
        {
            -1 => ParamKind.Name,
            0 => ParamKind.StringStore,
            1 => ParamKind.CommandStore,
            2 => ParamKind.ClassName,
            _ => ParamKind.String,
        }).ToArray();
    }

    /// <summary>#MENU command (runs a UI menu command) or #MENU [id|number] caption {commands} [class subclass].</summary>
    private static Flow Menu(CommandContext c)
    {
        if (c.Count == 0)
        {
            List<MenuItem>(c, m => $"{(m.Name.Length > 0 ? m.Name + ": " : "")}{m.Caption} = {m.Script}{(m.SubMenuClass is { } sub ? " [" + sub + "]" : "")}");
            return Flow.Normal;
        }
        if (c.Count == 1)
        {
            RunUiCommand(c, c.Text(0));
            return Flow.Normal;
        }
        var hasId = c.Count >= 3 && c.Args[1].Form != ArgForm.Brace && c.Args[2].Form == ArgForm.Brace;
        var offset = hasId ? 1 : 0;
        var id = hasId ? c.Text(0).Trim() : "";
        var position = int.TryParse(id, out var pos) ? pos : 0;
        if (position > 0) id = "";
        var caption = c.Stored(offset);
        var className = c.HasValue(offset + 2) ? c.Text(offset + 2) : null;
        var cls = TargetClass(c, className);
        var item = Upsert<MenuItem>(cls, c.Profile,
            m => id.Length > 0 ? string.Equals(m.Name, id, StringComparison.OrdinalIgnoreCase) : m.Name.Length == 0 && m.Caption == caption,
            searchAll: className is null);
        item.Name = id;
        item.Caption = caption;
        item.Script = c.Count > offset + 1 ? c.Stored(offset + 1) : "";
        item.SubMenuClass = c.HasValue(offset + 3) ? c.Text(offset + 3).Trim() : null;
        if (position > 0 && item.Parent is { } parent)
        {
            // The menu number puts the item at that position among the class's menu items.
            var others = parent.Children.OfType<MenuItem>().Where(m => !ReferenceEquals(m, item)).ToList();
            parent.Remove(item);
            var anchor = position - 1 < others.Count ? others[position - 1] : null;
            if (anchor is null) parent.Add(item);
            else parent.Insert(parent.Children.ToList().IndexOf(anchor), item);
        }
        c.Engine.OnSettingsChanged(item);
        return Flow.Normal;
    }

    /// <summary>#UNMENU caption|number|id [class].</summary>
    private static Flow UnMenu(CommandContext c)
    {
        var key = c.Text(0).Trim();
        IEnumerable<MenuItem> items = c.Profile.All<MenuItem>();
        if (c.HasValue(1) && c.Profile.FindClassByName(c.Text(1)) is { } cls) items = cls.Descendants().OfType<MenuItem>();
        var list = items.ToList();
        var target = int.TryParse(key, out var n) && n >= 1 && n <= list.Count && !list.Any(m => m.Caption == key)
            ? list[n - 1]
            : list.FirstOrDefault(m => m.Caption == key) ??
              list.FirstOrDefault(m => string.Equals(m.Caption, key, StringComparison.OrdinalIgnoreCase) || string.Equals(m.Name, key, StringComparison.OrdinalIgnoreCase));
        return Remove(c, target, "menu item");
    }

    /// <summary>#TAB [word [value] [class]]: adds a tab-completion word, or lists them.</summary>
    private static Flow Tab(CommandContext c)
    {
        if (c.Count == 0 || !c.HasValue(0))
        {
            List<TabWord>(c, t => t.Value is { Length: > 0 } v ? $"{t.Name} = {v}" : t.Name);
            return Flow.Normal;
        }
        var word = c.Text(0).Trim();
        var className = c.HasValue(2) ? c.Text(2) : null;
        var cls = TargetClass(c, className);
        var tab = Upsert<TabWord>(cls, c.Profile, t => string.Equals(t.Name, word, StringComparison.OrdinalIgnoreCase), searchAll: className is null);
        tab.Name = word;
        tab.Value = c.HasValue(1) ? c.Text(1) : null;
        c.Engine.OnSettingsChanged(tab);
        return Flow.Normal;
    }
}
