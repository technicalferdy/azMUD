using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using AzMud.Core.Model;
using AzMud.Import.Cmud;

namespace AzMud.Import.Xml;

/// <summary>
/// Exports settings in the cMUD XML format (<c>&lt;cmud&gt;...&lt;/cmud&gt;</c>), which cMUD's Package Editor can import
/// (File/Import) or paste. Attributes follow the order and conventions of real cMUD exports: booleans only when they differ
/// from the default, <c>language</c> only for Lua. Properties preserved from an XML import are written back.
/// </summary>
public static class CmudXmlWriter
{
    /// <summary>Exports a whole profile.</summary>
    public static string Write(Profile profile, ImportWarningList? warnings = null) =>
        Write(profile, profile.Root.Children, warnings);

    /// <summary>Exports selected settings (e.g. a class folder) of <paramref name="profile"/>.</summary>
    public static string Write(Profile profile, IEnumerable<SettingItem> items, ImportWarningList? warnings = null)
    {
        var w = warnings ?? new ImportWarningList();
        var data = profile.TryGetCmudData() ?? new CmudProfileData();
        var ctx = new Ctx(data, w);
        var list = items.ToList();
        var root = new XElement("cmud");
        foreach (var item in list) ctx.WriteItem(root, item);
        if (list.Count > 0 && list.All(i => i.Parent == profile.Root)) ctx.WriteExtras(root, null, profile.Root.Id);
        return Serialize(root);
    }

    /// <summary>Writes a whole profile to a file.</summary>
    public static void WriteFile(Profile profile, string path, ImportWarningList? warnings = null) =>
        Native.ProfileStore.WriteAtomic(path, Write(profile, warnings));

    private static string Serialize(XElement root)
    {
        var sb = new StringBuilder();
        var settings = new XmlWriterSettings
        {
            Indent = true, IndentChars = "  ", Encoding = new UTF8Encoding(false),
            NewLineHandling = NewLineHandling.None,
            // The declaration is written here, and the writer writes the element alone: a document-level writer failed on
            // Android ("cannot start a document on a fragment-level writer"), a fragment-level one writes the same text.
            OmitXmlDeclaration = true, ConformanceLevel = ConformanceLevel.Fragment,
            // Scripts and values often hold control characters, ESC above all (ANSI colours: #SHOW %char(27)[1;31m...),
            // which XML 1.0 does not allow. Without the check they are written as character references (&#x1B;), which
            // CmudXmlReader reads back.
            CheckCharacters = false,
        };
        sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\"?>").Append(settings.NewLineChars);
        using (var xw = XmlWriter.Create(new StringWriter(sb, CultureInfo.InvariantCulture), settings))
            root.WriteTo(xw);
        return sb + "\n";
    }

    private sealed class Ctx
    {
        private readonly CmudProfileData _data;
        private readonly ImportWarningList _w;

        public Ctx(CmudProfileData data, ImportWarningList w)
        {
            _data = data;
            _w = w;
        }

        private static string B(bool v) => v ? "true" : "false";

        private static void Put(XElement e, string name, string? value)
        {
            if (value is not null) e.SetAttributeValue(name, value);
        }

        private static void Text(XElement e, string name, string? value)
        {
            if (value is null) return;
            e.Add(new XElement(name, value));
        }

        private static void CommonAttrs(XElement e, SettingItem item, bool writePriority = true)
        {
            if (writePriority && item.Priority != 0) Put(e, "priority", item.Priority.ToString(CultureInfo.InvariantCulture));
            if (!item.Enabled) Put(e, "enabled", "false");
            if (item is ScriptedSetting { Language: ScriptLanguage.Lua }) Put(e, "language", "Lua");
        }

        /// <summary>Writes back extensions that came from XML (<c>xml:@attr</c>, <c>xml:child</c>) and button/gauge extensions.</summary>
        private static void Restore(XElement e, IReadOnlyDictionary<string, string> extensions, bool buttonAttributes = false)
        {
            foreach (var (k, v) in extensions.OrderBy(kv => kv.Key, StringComparer.Ordinal))
            {
                if (k.StartsWith(CmudExtensions.XmlPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    var name = k[CmudExtensions.XmlPrefix.Length..];
                    if (name.StartsWith('@'))
                    {
                        if (e.Attribute(name[1..]) is null && XmlName(name[1..])) e.SetAttributeValue(name[1..], v);
                    }
                    else if (XmlName(name) && e.Element(name) is null) e.Add(new XElement(name, v));
                }
                else if (buttonAttributes && CmudExtensions.ButtonTag(k) is { } tag && XmlName(tag) && e.Attribute(tag) is null)
                    e.SetAttributeValue(tag, v);
            }
        }

        private static bool XmlName(string n)
        {
            try { XmlConvert.VerifyName(n); return true; }
            catch (XmlException) { return false; }
        }

        private static void Notes(XElement e, SettingItem item)
        {
            if (!string.IsNullOrEmpty(item.Comment)) e.Add(new XElement("notes", item.Comment));
        }

        private static void ClassOptions(XElement e, ClassFolder f)
        {
            foreach (var (flag, keyword) in CmudCodec.ClassOptionKeywords)
                if (f.Has(flag) && flag != ClassFlags.None) Put(e, keyword, "true");
        }

        private static void ClassScripts(XElement e, ClassFolder f)
        {
            if (f.ScriptLanguage == ScriptLanguage.Lua && (f.OnEnableScript.Length > 0 || f.OnDisableScript.Length > 0)) Put(e, "language", "Lua");
            if (f.OnEnableScript.Length > 0) e.Add(new XElement("onenable", f.OnEnableScript));
            if (f.OnDisableScript.Length > 0) e.Add(new XElement("ondisable", f.OnDisableScript));
        }

        private static void Saved(XElement e, SettingItem item)
        {
            if (item.Transient) Put(e, "saved", "false");
        }

        public void WriteItem(XElement parent, SettingItem item)
        {
            switch (item)
            {
                case ClassFolder f:
                {
                    var isObject = f.Parent?.IsRoot == true && f.IsObject;
                    var e = new XElement(!isObject ? "class" : f.ObjectType switch
                    {
                        ClassObjectType.Window => "window",
                        _ => "module",
                    });
                    Put(e, "name", f.Name);
                    if (!f.Enabled) Put(e, "enabled", "false");
                    ClassOptions(e, f);
                    Saved(e, f);
                    if (isObject && f.Guid is { } g) e.Add(new XElement("uid", g));
                    if (isObject && f.ObjectType == ClassObjectType.Map)
                        _w.Info(ImportWarningCodes.NotRepresentable, $"map object '{f.Name}' exported as a module.");
                    ClassScripts(e, f);
                    Notes(e, f);
                    Restore(e, f.Extensions);
                    foreach (var c in f.Children) WriteItem(e, c);
                    WriteExtras(e, f, f.Id);
                    parent.Add(e);
                    return;
                }
                case Alias a:
                {
                    var e = new XElement("alias");
                    Put(e, "name", a.Name);
                    if (a.AutoAppend) Put(e, "autoappend", "true");
                    if (a.IsRegex) Put(e, "regex", "true");
                    if (!a.ParseArguments) Put(e, "parsearg", "false");
                    CommonAttrs(e, a);
                    Saved(e, a);
                    Text(e, "value", a.Script);
                    Text(e, "arglist", ArgList(a.Parameters));
                    Notes(e, a);
                    Restore(e, a.Extensions);
                    parent.Add(e);
                    return;
                }
                case Variable v:
                {
                    var e = new XElement("var");
                    Put(e, "name", v.Name);
                    var vt = CmudCodec.FromCoreVariableType(v.Type, out var exact);
                    if (!exact) _w.Info(ImportWarningCodes.NotRepresentable, $"variable '{v.Name}': type {v.Type} exported as {vt}.");
                    Put(e, "type", CmudCodec.VariableTypeName(vt));
                    if (v.Sorted) Put(e, "sorted", "1");
                    if (v.UseDefault) Put(e, "usedef", "true");
                    CommonAttrs(e, v);
                    Saved(e, v);
                    Text(e, "value", v.Value);
                    Text(e, "json", v.GetExtension(CmudExtensions.Json));
                    if (v.DefaultValue is not null && !(v.UseDefault && v.DefaultValue == v.Value)) Text(e, "default", v.DefaultValue);
                    Text(e, "arglist", ArgList(v.Parameters));
                    Notes(e, v);
                    Restore(e, v.Extensions);
                    parent.Add(e);
                    return;
                }
                case Trigger t:
                {
                    var e = new XElement("trigger");
                    Put(e, "name", NullIfEmpty(t.Name));
                    TriggerType(e, t.TriggerType, t.Flags, t.Extensions);
                    if (t.Param != 0) Put(e, "param", t.Param.ToString(CultureInfo.InvariantCulture));
                    if (t.Priority != 0) Put(e, "priority", t.Priority.ToString(CultureInfo.InvariantCulture));
                    TriggerAttrs(e, t.Flags, t.PatternType, t.LineColor);
                    if (!t.Enabled) Put(e, "enabled", "false");
                    if ((t.Flags & TriggerFlags.Temporary) != 0) Put(e, "temp", "true");
                    Saved(e, t);
                    if (t.Language == ScriptLanguage.Lua) Put(e, "language", "Lua");
                    Text(e, "pattern", t.Pattern);
                    Text(e, "value", t.Script);
                    Notes(e, t);
                    foreach (var c in t.Conditions)
                    {
                        var s = new XElement("trigger");
                        Put(s, "name", NullIfEmpty(c.Name));
                        TriggerType(s, c.ConditionType, c.Flags, c.Extensions);
                        if (c.Param != 0) Put(s, "param", c.Param.ToString(CultureInfo.InvariantCulture));
                        TriggerAttrs(s, c.Flags, c.PatternType, c.LineColor);
                        if ((c.Flags & TriggerFlags.Temporary) != 0) Put(s, "temp", "true");
                        if (c.Language == ScriptLanguage.Lua) Put(s, "language", "Lua");
                        Text(s, "pattern", c.Pattern);
                        Text(s, "value", c.Script);
                        Restore(s, c.Extensions);
                        e.Add(s);
                    }
                    Restore(e, t.Extensions);
                    parent.Add(e);
                    return;
                }
                case Alarm al:
                {
                    var e = new XElement("trigger");
                    Put(e, "name", NullIfEmpty(al.Name));
                    Put(e, "type", "Alarm");
                    CommonAttrs(e, al);
                    if (al.Temporary && !al.TimeSpec.TrimStart().StartsWith('+')) Put(e, "temp", "true");
                    Saved(e, al);
                    Text(e, "pattern", al.TimeSpec);
                    Text(e, "value", al.Script);
                    Notes(e, al);
                    Restore(e, al.Extensions);
                    parent.Add(e);
                    return;
                }
                case Macro m:
                {
                    var e = new XElement("macro");
                    Put(e, "key", m.Key);
                    if (!m.Has(MacroOptions.Send)) Put(e, "nosend", "true");
                    if (m.Has(MacroOptions.Append)) Put(e, "append", "true");
                    if (m.Has(MacroOptions.DaisyChain)) Put(e, "chain", "true");
                    CommonAttrs(e, m);
                    Saved(e, m);
                    Text(e, "value", m.Script);
                    Notes(e, m);
                    Restore(e, m.Extensions);
                    parent.Add(e);
                    return;
                }
                case EventSetting ev:
                {
                    var e = new XElement("event");
                    Put(e, "event", ev.EventName);
                    Put(e, "name", NullIfEmpty(ev.Name));
                    CommonAttrs(e, ev);
                    Saved(e, ev);
                    Text(e, "value", ev.Script);
                    Text(e, "arglist", ArgList(ev.Parameters));
                    Notes(e, ev);
                    Restore(e, ev.Extensions);
                    parent.Add(e);
                    return;
                }
                case Button b:
                {
                    var e = new XElement("button");
                    Put(e, "name", NullIfEmpty(b.Name));
                    Put(e, "type", CmudCodec.ButtonTypeName(b.Type));
                    Put(e, "variable", b.Variable);
                    Put(e, "hint", b.ToolTip);
                    CommonAttrs(e, b);
                    Saved(e, b);
                    Text(e, "caption", b.Caption);
                    Text(e, "value", b.Script);
                    Text(e, "offcaption", b.OffCaption);
                    Text(e, "offvalue", b.OffScript);
                    Notes(e, b);
                    Restore(e, b.Extensions, buttonAttributes: true);
                    parent.Add(e);
                    return;
                }
                case Gauge g:
                {
                    var e = new XElement("button");
                    Put(e, "name", NullIfEmpty(g.Name));
                    Put(e, "type", "Gauge");
                    Put(e, "color", g.Color);
                    Put(e, "gaugemax", NullIfEmpty(g.MaxExpression));
                    Put(e, "gaugelow", g.LowExpression);
                    CommonAttrs(e, g);
                    Saved(e, g);
                    Text(e, "caption", g.Caption);
                    if (g.GetExtension(CmudExtensions.GaugeXmlExpr) is not null || g.GetExtension(CmudExtensions.GaugeCommand) is not null)
                    {
                        // cMUD's form: the value as <expr>, the click command as <value>.
                        Text(e, "expr", g.ValueExpression);
                        Text(e, "value", g.GetExtension(CmudExtensions.GaugeCommand));
                    }
                    else Text(e, "value", g.ValueExpression);
                    Notes(e, g);
                    Restore(e, g.Extensions, buttonAttributes: true);
                    parent.Add(e);
                    return;
                }
                case StatusBarItem s:
                    Simple(parent, "stat", s, s.Name, s.Expression);
                    return;
                case PathSetting ps:
                    Simple(parent, "path", ps, ps.Name, ps.Speedwalk);
                    return;
                case FunctionSetting fn:
                {
                    var e = new XElement("func");
                    Put(e, "name", fn.Name);
                    CommonAttrs(e, fn);
                    Saved(e, fn);
                    Text(e, "value", fn.Script);
                    Text(e, "arglist", ArgList(fn.Parameters));
                    Notes(e, fn);
                    Restore(e, fn.Extensions);
                    parent.Add(e);
                    return;
                }
                case MenuItem mi:
                {
                    var e = new XElement("menu");
                    if (mi.Name.Length > 0) Put(e, "id", mi.Name);
                    Put(e, "submenu", mi.SubMenuClass);
                    CommonAttrs(e, mi);
                    Saved(e, mi);
                    Text(e, "caption", mi.Caption);
                    Text(e, "value", mi.Script);
                    Notes(e, mi);
                    Restore(e, mi.Extensions);
                    parent.Add(e);
                    _w.Info(ImportWarningCodes.NotRepresentable, $"menu item '{mi.Caption}' is exported with an unverified <menu> element layout.");
                    return;
                }
                case TabWord tw:
                {
                    var e = new XElement("tab");
                    Put(e, "name", tw.Name);
                    CommonAttrs(e, tw);
                    Saved(e, tw);
                    Text(e, "value", tw.Value);
                    Notes(e, tw);
                    Restore(e, tw.Extensions);
                    parent.Add(e);
                    return;
                }
                case DirectionSetting d:
                {
                    var e = new XElement("dir");
                    Put(e, "name", d.Character);
                    Put(e, "reverse", d.ReverseCharacter);
                    Put(e, "mapdir", CmudCodec.MapDirectionKeyword(CmudCodec.FromCoreDirection(d.MapDirection)));
                    CommonAttrs(e, d);
                    Saved(e, d);
                    Text(e, "value", StringList.Format(d.Commands));
                    Notes(e, d);
                    Restore(e, d.Extensions);
                    parent.Add(e);
                    _w.Info(ImportWarningCodes.NotRepresentable, "directions are exported with an unverified <dir> element layout.");
                    return;
                }
                case LocationSetting l:
                {
                    var e = new XElement("location");
                    Put(e, "name", l.Name);
                    Put(e, "room", l.RoomId?.ToString(CultureInfo.InvariantCulture));
                    Put(e, "map", l.MapGuid);
                    if (l.Color != new LocationSetting().Color) Put(e, "color", l.Color.ToHex());
                    CommonAttrs(e, l);
                    Saved(e, l);
                    Notes(e, l);
                    Restore(e, l.Extensions);
                    parent.Add(e);
                    _w.Info(ImportWarningCodes.NotRepresentable, $"map location '{l.Name}' is exported with an azMUD-specific <location> element.");
                    return;
                }
                default:
                    _w.Warn(ImportWarningCodes.NotRepresentable, $"{item.GetType().Name} '{item.Name}' has no XML form; skipped.");
                    return;
            }
        }

        private static void Simple(XElement parent, string element, SettingItem item, string name, string value)
        {
            var e = new XElement(element);
            Put(e, "name", name);
            CommonAttrs(e, item);
            Saved(e, item);
            Text(e, "value", value);
            Notes(e, item);
            Restore(e, item.Extensions);
            parent.Add(e);
        }

        private static string? ArgList(IReadOnlyList<string> parameters) => parameters.Count == 0 ? null : CmudCodec.FormatArgList(parameters);

        private static void TriggerType(XElement e, TriggerConditionType type, TriggerFlags flags, IReadOnlyDictionary<string, string> extensions)
        {
            if (extensions.TryGetValue(CmudExtensions.StateType, out var name)) Put(e, "type", name);
            else if (type == TriggerConditionType.Pattern && (flags & TriggerFlags.OnInput) != 0) Put(e, "type", "Command Input");
            else Put(e, "type", CmudCodec.TriggerTypeName(type));
        }

        private static void TriggerAttrs(XElement e, TriggerFlags f, TriggerPatternType pt, string? lineColor)
        {
            if ((f & TriggerFlags.CaseSensitive) != 0) Put(e, "case", "true");
            if ((f & TriggerFlags.RepeatMatches) != 0) Put(e, "repeat", "true");
            if (pt == TriggerPatternType.Regex) Put(e, "regex", "true");
            if ((f & TriggerFlags.OnLine) == 0) Put(e, "newline", "false");
            if ((f & TriggerFlags.OnPrompt) != 0) Put(e, "prompt", "true");
            if ((f & TriggerFlags.StopFurther) != 0) Put(e, "stop", "true");
            if ((f & TriggerFlags.MatchColor) != 0) Put(e, "color", "true");
            if ((f & TriggerFlags.Verbatim) != 0) Put(e, "verbatim", "true");
            if ((f & TriggerFlags.NoTriggerOnTrigger) != 0) Put(e, "trigontrig", "false");
            if (lineColor is { Length: > 0 } lc) Put(e, "linecolor", lc);
        }

        /// <summary>Preserved settings of unknown kinds whose parent is <paramref name="folderId"/>.</summary>
        public void WriteExtras(XElement parent, ClassFolder? folder, string folderId)
        {
            bool Mine(string? pid) => folder is null ? pid is null || pid == folderId : pid == folderId;
            foreach (var u in _data.Unsupported.Where(u => Mine(u.ParentId)))
            {
                if (u.SourceXml is not null)
                {
                    try { parent.Add(XElement.Parse(u.SourceXml)); continue; }
                    catch (XmlException) { /* fall through */ }
                }
                _w.Info(ImportWarningCodes.NotRepresentable, $"{u.Kind} '{u.Row.Name}' has no known XML form; skipped.");
            }
        }
    }

    private static string? NullIfEmpty(string? s) => string.IsNullOrEmpty(s) ? null : s;
}
