using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using AzMud.Core.Model;
using AzMud.Core.Text;
using AzMud.Import.Cmud;

namespace AzMud.Import.Xml;

/// <summary>
/// Imports the cMUD XML format (Package Editor File/Export, the per-setting XML tab and clipboard copies; see
/// docs/formats/cmud-other-files.md §6). Accepts a full <c>&lt;cmud&gt;</c> document or a bare fragment of setting elements.
/// Attributes and child elements that azMUD does not model are kept in <see cref="SettingItem.Extensions"/> (<c>xml:@attr</c>, <c>xml:child</c>).
/// </summary>
public static partial class CmudXmlReader
{
    /// <summary>Reads an XML file.</summary>
    public static SettingsImportResult ReadFile(string path) =>
        Read(File.ReadAllText(path), path, Path.GetFileNameWithoutExtension(path));

    /// <summary>Reads XML text.</summary>
    /// <exception cref="SettingsImportException">The text is not well-formed XML.</exception>
    public static SettingsImportResult Read(string xml, string? sourcePath = null, string? profileName = null)
    {
        var w = new ImportWarningList();
        var root = Parse(xml, sourcePath, w);
        var profile = new Profile { Name = profileName ?? "Imported" };
        var data = new CmudProfileData();
        var ctx = new Ctx(data, w);
        if (IsContainer(root)) ctx.ReadChildren(root, profile.Root);
        else ctx.ReadElement(root, profile.Root);
        return new SettingsImportResult(SettingsFormat.CmudXml, sourcePath, profile, data, w);
    }

    /// <summary>True when the text looks like cMUD XML (used for format detection).</summary>
    public static bool LooksLikeCmudXml(string text)
    {
        var t = StripDeclaration(text).TrimStart();
        return t.StartsWith('<') && SettingElementRegex().IsMatch(t[..Math.Min(t.Length, 400)]);
    }

    [GeneratedRegex(@"^<\s*(cmud|class|alias|var|trigger|macro|event|func|button|stat|status|module|window|path|dir|menu|tab|location)\b", RegexOptions.IgnoreCase)]
    private static partial Regex SettingElementRegex();

    [GeneratedRegex(@"^\s*<\?xml[^>]*\?>", RegexOptions.IgnoreCase)]
    private static partial Regex DeclarationRegex();

    private static string StripDeclaration(string text)
    {
        text = text.TrimStart('﻿');
        // Forum copies often mangle the declaration (e.g. a non-breaking space before '?>'); it carries nothing we need.
        return DeclarationRegex().Replace(text, "", 1);
    }

    [GeneratedRegex(@"<(?![A-Za-z_/!?])")]
    private static partial Regex StrayLessThan();

    [GeneratedRegex(@"&(?!(?:amp|lt|gt|quot|apos|#\d+|#x[0-9a-fA-F]+);)")]
    private static partial Regex StrayAmpersand();

    private static XElement Parse(string xml, string? path, ImportWarningList w)
    {
        var body = StripDeclaration(xml).Trim();
        XmlException? first = null;
        foreach (var candidate in new[] { body, "<cmud>" + body + "</cmud>" })
        {
            try { return Load(candidate); }
            catch (XmlException ex) { first ??= ex; }
        }
        // Hand-copied exports (forums, wikis) often contain unescaped '<' and '&' inside scripts; repair and retry.
        var repaired = StrayAmpersand().Replace(StrayLessThan().Replace(body, "&lt;"), "&amp;");
        foreach (var candidate in new[] { repaired, "<cmud>" + repaired + "</cmud>" })
        {
            try
            {
                var e = Load(candidate);
                w.Info(ImportWarningCodes.Syntax, "unescaped '<' or '&' characters in the XML were repaired.");
                return e;
            }
            catch (XmlException) { }
        }
        throw new SettingsImportException($"Not well-formed cMUD XML: {first!.Message}", path, first);
    }

    /// <summary>
    /// Parses XML that may contain control characters (ESC in scripts that colour text), raw or as character references
    /// (&amp;#x1B;, as <see cref="CmudXmlWriter"/> writes them): XML 1.0 allows neither, so the check is off.
    /// </summary>
    private static XElement Load(string text)
    {
        using var reader = XmlReader.Create(new StringReader(text), new XmlReaderSettings { CheckCharacters = false });
        return XElement.Load(reader, LoadOptions.PreserveWhitespace | LoadOptions.SetLineInfo);
    }

    private static bool IsContainer(XElement e) =>
        e.Name.LocalName.ToLowerInvariant() is "cmud" or "zmud" or "settings" or "package";

    private sealed class Ctx
    {
        private readonly CmudProfileData _data;
        private readonly ImportWarningList _w;

        public Ctx(CmudProfileData data, ImportWarningList w)
        {
            _data = data;
            _w = w;
        }

        public void ReadChildren(XElement parent, ClassFolder target)
        {
            var isSetting = !IsContainer(parent);
            foreach (var e in parent.Elements())
            {
                // Non-setting children of a class/module (uid, notes, ...) are properties of the folder, handled by Common.
                if (isSetting && !SettingChildren.Contains(e.Name.LocalName)) continue;
                ReadElement(e, target);
            }
        }

        private static string Where(XElement e)
        {
            var li = (IXmlLineInfo)e;
            var name = Attr(e, "name") ?? Attr(e, "key") ?? Attr(e, "event");
            return $"<{e.Name.LocalName}{(name is null ? "" : $" name=\"{name}\"")}>" + (li.HasLineInfo() ? $" line {li.LineNumber}" : "");
        }

        public void ReadElement(XElement e, ClassFolder target)
        {
            switch (e.Name.LocalName.ToLowerInvariant())
            {
                case "class": ReadClass(e, target); break;
                case "module": ReadObject(e, target, ClassObjectType.Module); break;
                case "window": ReadObject(e, target, ClassObjectType.Window); break;
                case "map": ReadObject(e, target, ClassObjectType.Map); break;
                case "alias": ReadAlias(e, target); break;
                case "var": case "variable": ReadVar(e, target); break;
                case "trigger": ReadTrigger(e, target); break;
                case "macro": case "key": ReadMacro(e, target); break;
                case "event": ReadEvent(e, target); break;
                case "button": ReadButton(e, target); break;
                case "stat": case "status": ReadStatus(e, target); break;
                case "path": ReadPath(e, target); break;
                case "dir": case "direction": ReadDirection(e, target); break;
                case "func": case "function": ReadFunction(e, target); break;
                case "menu": ReadMenu(e, target); break;
                case "tab": ReadTab(e, target); break;
                case "location": ReadLocation(e, target); break;
                case "cmud": ReadChildren(e, target); break;
                default:
                    Preserve(e, target, (CmudKind)(-1));
                    _w.Warn(ImportWarningCodes.UnknownKind, $"unknown element <{e.Name.LocalName}>; preserved for XML export.", Where(e));
                    break;
            }
        }

        // ---------------------------------------------------------------- helpers

        private static string? Attr(XElement e, string name) =>
            e.Attributes().FirstOrDefault(a => string.Equals(a.Name.LocalName, name, StringComparison.OrdinalIgnoreCase))?.Value;

        private static XElement? Child(XElement e, string name) =>
            e.Elements().FirstOrDefault(c => string.Equals(c.Name.LocalName, name, StringComparison.OrdinalIgnoreCase));

        private static string? ChildText(XElement e, string name) => Child(e, name)?.Value;

        internal static bool? Bool(string? v) => v?.Trim().ToLowerInvariant() switch
        {
            null => null,
            "true" or "1" or "yes" or "-1" or "on" => true,
            "false" or "0" or "no" or "off" => false,
            _ => null,
        };

        private static int? Int(string? v) =>
            int.TryParse(v?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var i) ? i : null;

        /// <summary>Applies the common attributes and stores everything not handled as extensions.</summary>
        private void Common(XElement e, SettingItem item, HashSet<string> handledAttrs, HashSet<string> handledChildren,
            Func<string, string?>? attributeKey = null)
        {
            item.Enabled = Bool(Attr(e, "enabled")) ?? true;
            if (Int(Attr(e, "priority")) is { } p) item.Priority = p;
            if ((ChildText(e, "notes") ?? ChildText(e, "comment") ?? Attr(e, "notes")) is { } notes) item.Comment = notes;
            if (Bool(Attr(e, "saved")) == false) item.Transient = true;
            if (item is ScriptedSetting s)
            {
                s.Language = CmudCodec.LanguageFromName(Attr(e, "language"));
                if (Attr(e, "language") is { } lang && s.Language == ScriptLanguage.ZScript && !lang.Equals("zscript", StringComparison.OrdinalIgnoreCase))
                    _w.Warn(ImportWarningCodes.UnknownLanguage, $"script language '{lang}' is not supported; treated as zScript.", Where(e));
            }
            KeepUnknown(e, item.Extensions, handledAttrs, handledChildren, attributeKey);
        }

        private static readonly HashSet<string> Ignored = new(StringComparer.OrdinalIgnoreCase)
        {
            "id", "copy", "enabled", "priority", "language", "notes", "comment", "saved",
        };

        private static void KeepUnknown(XElement e, Dictionary<string, string> extensions, HashSet<string> handledAttrs,
            HashSet<string> handledChildren, Func<string, string?>? attributeKey = null)
        {
            foreach (var a in e.Attributes())
                if (!Ignored.Contains(a.Name.LocalName) && !handledAttrs.Contains(a.Name.LocalName))
                    extensions[attributeKey?.Invoke(a.Name.LocalName) ?? CmudExtensions.XmlPrefix + "@" + a.Name.LocalName] = a.Value;
            foreach (var c in e.Elements())
                if (!Ignored.Contains(c.Name.LocalName) && !handledChildren.Contains(c.Name.LocalName))
                    extensions[CmudExtensions.XmlPrefix + c.Name.LocalName] = c.HasElements ? string.Concat(c.Nodes().Select(n => n.ToString())) : c.Value;
        }

        private static HashSet<string> Set(params string[] names) => new(names, StringComparer.OrdinalIgnoreCase);

        private static string Value(XElement e)
        {
            if (Child(e, "value") is { } v) return v.Value;
            // Some exports put the value as direct text content.
            return e.HasElements ? string.Concat(e.Nodes().OfType<XText>().Select(t => t.Value)).Trim() : e.Value;
        }

        private static string? ArgList(XElement e) => ChildText(e, "arglist") ?? Attr(e, "arglist");

        // ---------------------------------------------------------------- elements

        private static ClassFlags ClassOptions(XElement e)
        {
            var flags = ClassFlags.None;
            foreach (var (flag, keyword) in CmudCodec.ClassOptionKeywords)
                if (Bool(Attr(e, keyword)) == true) flags |= flag;
            return flags;
        }

        private static readonly HashSet<string> ClassAttrs = Set("name", "enable", "disable", "remove", "hidden", "menu", "setdef");

        private void ReadClass(XElement e, ClassFolder target)
        {
            var f = target.Add(new ClassFolder { Name = Attr(e, "name") ?? "", Flags = ClassOptions(e) });
            ReadClassScripts(e, f);
            Common(e, f, ClassAttrs, new HashSet<string>(SettingChildren.Concat(ClassScriptChildren), StringComparer.OrdinalIgnoreCase));
            ReadChildren(e, f);
        }

        private static readonly string[] ClassScriptChildren = ["onenable", "ondisable", "enablescript", "disablescript"];

        private static void ReadClassScripts(XElement e, ClassFolder f)
        {
            f.OnEnableScript = ChildText(e, "onenable") ?? ChildText(e, "enablescript") ?? "";
            f.OnDisableScript = ChildText(e, "ondisable") ?? ChildText(e, "disablescript") ?? "";
            f.ScriptLanguage = CmudCodec.LanguageFromName(Attr(e, "language"));
        }

        private static readonly HashSet<string> SettingChildren = Set(
            "class", "module", "window", "map", "alias", "var", "variable", "trigger", "macro", "key", "event", "button", "stat", "status",
            "path", "dir", "direction", "func", "function", "menu", "tab", "location");

        private void ReadObject(XElement e, ClassFolder target, ClassObjectType type)
        {
            var f = target.Add(new ClassFolder
            {
                Name = Attr(e, "name") ?? "", ObjectType = type, Guid = ChildText(e, "uid")?.Trim(), Flags = ClassOptions(e),
            });
            ReadClassScripts(e, f);
            Common(e, f, ClassAttrs, new HashSet<string>(SettingChildren.Append("uid").Concat(ClassScriptChildren), StringComparer.OrdinalIgnoreCase));
            if (!target.IsRoot) _w.Info(ImportWarningCodes.OrphanRow, "module/window nested inside another setting.", Where(e));
            ReadChildren(e, f);
        }

        private void ReadAlias(XElement e, ClassFolder target)
        {
            var a = target.Add(new Alias
            {
                Name = Attr(e, "name") ?? "", Script = Value(e), AutoAppend = Bool(Attr(e, "autoappend")) ?? false,
                IsRegex = Bool(Attr(e, "regex")) ?? false, ParseArguments = Bool(Attr(e, "parsearg")) ?? true,
            });
            a.Parameters.AddRange(CmudCodec.ParseArgList(ArgList(e)));
            Common(e, a, Set("name", "autoappend", "regex", "parsearg", "arglist"), Set("value", "arglist"));
        }

        private void ReadVar(XElement e, ClassFolder target)
        {
            var v = target.Add(new Variable { Name = Attr(e, "name") ?? "", Value = Value(e) });
            Common(e, v, Set("name", "type", "sorted", "usedef", "default", "arglist"), Set("value", "json", "default", "arglist"));
            var typeName = Attr(e, "type");
            var vt = CmudCodec.ParseVariableType(typeName);
            if (vt is null)
            {
                _w.Warn(ImportWarningCodes.UnknownSubkind, $"variable type '{typeName}' is unknown; imported as Auto.", Where(e));
                v.Extensions[CmudExtensions.XmlPrefix + "@type"] = typeName!;
                vt = CmudVariableType.Auto;
            }
            v.Type = CmudCodec.ToCoreVariableType(vt.Value);
            if (Attr(e, "sorted") is { } sorted) v.Sorted = Bool(sorted) ?? sorted != "0";
            if (ChildText(e, "json") is { } json) v.SetExtension(CmudExtensions.Json, json);
            v.Parameters.AddRange(CmudCodec.ParseArgList(ArgList(e)));
            v.UseDefault = Bool(Attr(e, "usedef")) ?? false;
            v.DefaultValue = ChildText(e, "default") ?? Attr(e, "default");
            if (v.UseDefault && v.DefaultValue is null) v.DefaultValue = v.Value;
        }

        private static readonly HashSet<string> TriggerAttrs = Set(
            "name", "type", "param", "case", "repeat", "regex", "newline", "prompt", "temp", "stop", "color", "ansi",
            "verbatim", "trigontrig", "notrig", "linecolor", "trigcolor", "pattern");

        private void ReadTrigger(XElement e, ClassFolder target)
        {
            var typeName = Attr(e, "type");
            var type = CmudCodec.ParseTriggerType(typeName, out var regexType);
            if (type == TriggerConditionType.Alarm)
            {
                var spec = ChildText(e, "pattern") ?? Attr(e, "pattern") ?? "";
                var al = target.Add(new Alarm { Name = Attr(e, "name") ?? "", TimeSpec = spec, Script = ChildText(e, "value") ?? "" });
                Common(e, al, TriggerAttrs, Set("pattern", "value", "trigger"));
                al.Temporary = Bool(Attr(e, "temp")) == true || spec.TrimStart().StartsWith('+');
                if (e.Elements().Any(c => c.Name.LocalName.Equals("trigger", StringComparison.OrdinalIgnoreCase)))
                    _w.Warn(ImportWarningCodes.NotRepresentable, "additional states of an alarm are not supported; dropped.", Where(e));
                return;
            }

            var t = target.Add(new Trigger
            {
                Name = Attr(e, "name") ?? "", Pattern = ChildText(e, "pattern") ?? Attr(e, "pattern") ?? "",
                Script = ChildText(e, "value") ?? "", TriggerType = type ?? TriggerConditionType.Pattern,
                Param = Int(Attr(e, "param")) ?? 0,
            });
            Common(e, t, TriggerAttrs, Set("pattern", "value", "trigger"));
            (t.Flags, t.PatternType, t.LineColor) = TriggerOptions(e, t.TriggerType, regexType);
            UnknownType(e, typeName, type, t.Extensions);

            foreach (var s in e.Elements().Where(c => c.Name.LocalName.Equals("trigger", StringComparison.OrdinalIgnoreCase)))
            {
                t.Conditions.Add(ReadState(s, e));
                if (s.Elements().Any(c => c.Name.LocalName.Equals("trigger", StringComparison.OrdinalIgnoreCase)))
                    _w.Warn(ImportWarningCodes.Syntax, "trigger states nested inside a state are flattened.", Where(s));
            }
            // Grand-children states (malformed nesting) are appended in document order.
            foreach (var deep in e.Elements().Where(c => c.Name.LocalName.Equals("trigger", StringComparison.OrdinalIgnoreCase))
                         .SelectMany(c => c.Descendants().Where(d => d.Name.LocalName.Equals("trigger", StringComparison.OrdinalIgnoreCase))))
                t.Conditions.Add(ReadState(deep, e));
        }

        private TriggerCondition ReadState(XElement s, XElement trigger)
        {
            var typeName = Attr(s, "type");
            var type = CmudCodec.ParseTriggerType(typeName, out var regexType);
            var cond = new TriggerCondition
            {
                Name = Attr(s, "name") ?? "",
                Pattern = ChildText(s, "pattern") ?? Attr(s, "pattern") ?? "",
                Script = ChildText(s, "value") ?? "",
                Param = Int(Attr(s, "param")) ?? 0,
                Language = CmudCodec.LanguageFromName(Attr(s, "language") ?? Attr(trigger, "language")),
                ConditionType = type ?? TriggerConditionType.Pattern,
            };
            (cond.Flags, cond.PatternType, cond.LineColor) = TriggerOptions(s, cond.ConditionType, regexType);
            UnknownType(s, typeName, type, cond.Extensions);
            KeepUnknown(s, cond.Extensions, new HashSet<string>(TriggerAttrs.Concat(["enabled", "language"]), StringComparer.OrdinalIgnoreCase),
                Set("pattern", "value", "trigger"));
            return cond;
        }

        private void UnknownType(XElement e, string? typeName, TriggerConditionType? type, Dictionary<string, string> extensions)
        {
            if (string.IsNullOrWhiteSpace(typeName) || type is not null) return;
            extensions[CmudExtensions.StateType] = typeName;
            if (CmudCodec.IsKnownUncodedStateType(typeName))
                _w.Info(ImportWarningCodes.UnknownSubkind, $"trigger type '{typeName}' is not supported by azMUD; kept by name.", Where(e));
            else
                _w.Warn(ImportWarningCodes.UnknownSubkind, $"unknown trigger type '{typeName}'; kept by name.", Where(e));
        }

        private static (TriggerFlags, TriggerPatternType, string?) TriggerOptions(XElement e, TriggerConditionType type, bool regexType)
        {
            var f = TriggerFlags.OnLine;
            if (Bool(Attr(e, "newline")) == false) f &= ~TriggerFlags.OnLine;
            if (Bool(Attr(e, "prompt")) == true) f |= TriggerFlags.OnPrompt;
            if (Bool(Attr(e, "case")) == true) f |= TriggerFlags.CaseSensitive;
            if (Bool(Attr(e, "repeat")) == true) f |= TriggerFlags.RepeatMatches;
            if (Bool(Attr(e, "stop")) == true) f |= TriggerFlags.StopFurther;
            if (Bool(Attr(e, "temp")) == true) f |= TriggerFlags.Temporary;
            if (Bool(Attr(e, "color") ?? Attr(e, "ansi")) == true) f |= TriggerFlags.MatchColor;
            if (Bool(Attr(e, "verbatim")) == true) f |= TriggerFlags.Verbatim;
            if (Bool(Attr(e, "trigontrig")) == false || Bool(Attr(e, "notrig")) == true) f |= TriggerFlags.NoTriggerOnTrigger;
            if (type == TriggerConditionType.CommandInput) f |= TriggerFlags.OnInput;
            var pt = Bool(Attr(e, "regex")) == true || regexType ? TriggerPatternType.Regex : TriggerPatternType.ZMud;
            var lineColor = (Attr(e, "linecolor") ?? Attr(e, "trigcolor")) is { Length: > 0 } lc ? lc : null;
            return (f, pt, lineColor);
        }

        private void ReadMacro(XElement e, ClassFolder target)
        {
            var o = MacroOptions.Send;
            if (Bool(Attr(e, "nosend")) == true || Bool(Attr(e, "send")) == false) o &= ~MacroOptions.Send;
            if (Bool(Attr(e, "append")) == true) o |= MacroOptions.Append;
            if (Bool(Attr(e, "chain") ?? Attr(e, "daisy")) == true) o |= MacroOptions.DaisyChain;
            var m = target.Add(new Macro { Key = Attr(e, "key") ?? Attr(e, "name") ?? "", Script = Value(e), Options = o });
            Common(e, m, Set("key", "name", "append", "nosend", "chain", "send", "daisy"), Set("value"));
            if (KeyNames.ToShortcut(m.Key) is null)
                _w.Info(ImportWarningCodes.UnknownSubkind, $"key name '{m.Key}' is not recognised.", Where(e));
        }

        private void ReadEvent(XElement e, ClassFolder target)
        {
            var eventName = Attr(e, "event");
            var ev = target.Add(new EventSetting
            {
                EventName = eventName ?? Attr(e, "name") ?? "", Name = eventName is null ? "" : Attr(e, "name") ?? "", Script = Value(e),
            });
            ev.Parameters.AddRange(CmudCodec.ParseArgList(ArgList(e)));
            Common(e, ev, Set("event", "name", "arglist"), Set("value", "arglist"));
        }

        /// <summary>Known button/gauge attributes are kept as <c>button.*</c>/<c>gauge.*</c> extensions.</summary>
        private static readonly HashSet<string> ButtonAttributes = Set(
            "autosize", "width", "height", "toolbar", "margin", "inset", "toolstyle", "gaugelowcol", "gaugebackcol", "autopos", "top",
            "left", "offcolor", "oncolor", "image", "number", "panel", "transparent", "color", "value", "options");

        private static string? ButtonAttributeKey(string attr) => ButtonAttributes.Contains(attr) ? CmudExtensions.ButtonKey(attr) : null;

        private void ReadButton(XElement e, ClassFolder target)
        {
            var typeName = Attr(e, "type");
            var bt = CmudCodec.ParseButtonType(typeName);
            if (bt is null)
            {
                _w.Warn(ImportWarningCodes.UnknownSubkind, $"button type '{typeName}' is unknown; imported as a push button.", Where(e));
                bt = ButtonType.Push;
            }
            if (bt == ButtonType.Gauge)
            {
                // cMUD writes a button's Value expression as <expr> and its script as <value>: for a gauge <expr> is the
                // gauge's value and <value> the command a click runs (azMUD's own exports use <value> for the value).
                var expr = ChildText(e, "expr");
                var value = ChildText(e, "value");
                var g = target.Add(new Gauge
                {
                    Name = Attr(e, "name") ?? "", Caption = ChildText(e, "caption") ?? "",
                    ValueExpression = expr ?? value ?? ChildText(e, "gaugevalue") ?? "",
                    MaxExpression = Attr(e, "gaugemax") ?? ChildText(e, "gaugemax") ?? "",
                    LowExpression = Attr(e, "gaugelow") ?? ChildText(e, "gaugelow"),
                    Color = Attr(e, "color"),
                });
                Common(e, g, Set("name", "type", "color", "gaugemax", "gaugelow"), Set("caption", "value", "expr", "gaugemax", "gaugelow"), ButtonAttributeKey);
                if (expr is not null)
                {
                    g.SetExtension(CmudExtensions.GaugeXmlExpr, "1");
                    if (value is { Length: > 0 }) g.SetExtension(CmudExtensions.GaugeCommand, value);
                }
                if (g.ValueExpression.Length == 0 && g.GetExtension(CmudExtensions.XmlPrefix + "@variable") is { } gv) g.ValueExpression = "@" + gv;
                return;
            }
            var b = target.Add(new Button
            {
                Name = Attr(e, "name") ?? "", Caption = ChildText(e, "caption") ?? "", Script = ChildText(e, "value") ?? "", Type = bt.Value,
                OffCaption = ChildText(e, "offcaption") ?? ChildText(e, "caption2"), OffScript = ChildText(e, "offvalue") ?? ChildText(e, "value2"),
                Variable = Attr(e, "variable"), ToolTip = Attr(e, "hint") ?? ChildText(e, "hint"),
            });
            Common(e, b, Set("name", "type", "variable", "hint"), Set("caption", "value", "offcaption", "caption2", "offvalue", "value2", "hint"),
                ButtonAttributeKey);
        }

        private void ReadStatus(XElement e, ClassFolder target)
        {
            var s = target.Add(new StatusBarItem { Name = Attr(e, "name") ?? "", Expression = Value(e) });
            Common(e, s, Set("name"), Set("value"));
        }

        private void ReadPath(XElement e, ClassFolder target)
        {
            var p = target.Add(new PathSetting { Name = Attr(e, "name") ?? "", Speedwalk = Value(e) });
            Common(e, p, Set("name"), Set("value"));
        }

        // No forum sample contains a <dir> element; this reads the attribute names azMUD's exporter writes.
        private void ReadDirection(XElement e, ClassFolder target)
        {
            var name = Attr(e, "name") ?? "";
            var rev = Attr(e, "reverse");
            if (rev is null && name.Length == 2) { rev = name[1..]; name = name[..1]; }
            var d = target.Add(new DirectionSetting
            {
                Character = name, ReverseCharacter = string.IsNullOrEmpty(rev) ? null : rev,
                MapDirection = CmudCodec.ToCoreDirection(CmudCodec.ParseMapDirection(Attr(e, "mapdir") ?? Attr(e, "dir")) ?? MapDirection.None),
            });
            d.Commands.AddRange(StringList.Parse(Value(e)));
            Common(e, d, Set("name", "reverse", "mapdir", "dir"), Set("value"));
            _w.Info(ImportWarningCodes.UnverifiedBits, "the XML form of directions is unverified (no sample).", Where(e));
        }

        private void ReadFunction(XElement e, ClassFolder target)
        {
            var f = target.Add(new FunctionSetting { Name = Attr(e, "name") ?? "", Script = Value(e) });
            f.Parameters.AddRange(CmudCodec.ParseArgList(ArgList(e)));
            Common(e, f, Set("name", "arglist"), Set("value", "arglist"));
        }

        private void ReadMenu(XElement e, ClassFolder target)
        {
            var m = target.Add(new MenuItem
            {
                Name = Attr(e, "id") is { } id && ChildText(e, "caption") is not null ? id : "",
                Caption = ChildText(e, "caption") ?? Attr(e, "name") ?? "", Script = Value(e),
                SubMenuClass = Attr(e, "submenu") ?? Attr(e, "subclass"),
            });
            Common(e, m, Set("name", "submenu", "subclass"), Set("value", "caption"));
            _w.Info(ImportWarningCodes.UnverifiedBits, "the XML form of menu items is unverified (no sample).", Where(e));
        }

        private void ReadTab(XElement e, ClassFolder target)
        {
            var value = ChildText(e, "value");
            var t = target.Add(new TabWord { Name = Attr(e, "name") ?? (value is null ? e.Value.Trim() : ""), Value = value });
            Common(e, t, Set("name"), Set("value"));
        }

        private void ReadLocation(XElement e, ClassFolder target)
        {
            var l = target.Add(new LocationSetting
            {
                Name = Attr(e, "name") ?? "", RoomId = Int(Attr(e, "room") ?? Value(e)), MapGuid = Attr(e, "map"),
            });
            if (Attr(e, "color") is { } c && MxpColor(c) is { } rgb) l.Color = rgb;
            Common(e, l, Set("name", "room", "map", "color"), Set("value"));
        }

        private static RgbColor? MxpColor(string s)
        {
            try { return RgbColor.FromHex(s); }
            catch (FormatException) { return null; }
            catch (ArgumentException) { return null; }
        }

        private void Preserve(XElement e, ClassFolder target, CmudKind kind)
        {
            var row = new CmudRow
            {
                Kind = CmudInt.Of((int)kind), Subkind = CmudInt.Of(0), Valkind = CmudInt.Of(CmudCodec.ValkindFromLanguage(CmudCodec.LanguageFromName(Attr(e, "language")))),
                Enabled = CmudInt.Of(Bool(Attr(e, "enabled")) == false ? 0 : -1), Priority = CmudInt.Of(Int(Attr(e, "priority")) ?? 0),
                Flag = CmudInt.Of(0), Opt = CmudInt.Of(0), State = CmudInt.Of(0), UserInt = CmudInt.Of(0),
                Name = Attr(e, "name") ?? "", Val = ChildText(e, "value") ?? "", UserVal = "", Comment = "",
            };
            row.IdName = row.Name;
            var arg = ChildText(e, "arglist");
            row.Options = arg is null ? "" : "<opt>" + new XElement("arglist", arg).ToString(SaveOptions.DisableFormatting) + "</opt>";
            _data.Unsupported.Add(new PreservedSetting
            {
                Kind = kind, Row = row, ParentId = target.IsRoot ? null : target.Id,
                SourceXml = e.ToString(SaveOptions.DisableFormatting),
            });
        }
    }
}
