using System.Text;
using AzMud.Core.Mapping;
using AzMud.Core.Model;
using AzMud.Import.Cmud;
using AzMud.Import.Package;
using AzMud.Import.Tests.Support;
using AzMud.Import.Xml;
using Xunit.Abstractions;


namespace AzMud.Import.Tests;

public sealed class XmlTests
{
    private readonly ITestOutputHelper _out;

    public XmlTests(ITestOutputHelper output) => _out = output;

    // The example from docs/formats/cmud-other-files.md §6.1 (assembled from real forum exports).
    internal const string DocExample = """
        <?xml version="1.0" encoding="ISO-8859-1" ?>
        <cmud>
          <class name="SpellQue" copy="yes">
            <var name="SpellStartedMessages" type="Record" sorted="1" copy="yes">
              <value>Energy crackles through your wand=Lightning bolt|You raise your wand=Lightning bolt</value>
              <json>{"Energy crackles through your wand":"Lightning bolt","You raise your wand":"Lightning bolt"}</json>
            </var>
            <trigger name="Spells" priority="50" copy="yes">
              <pattern>^({@SpellStartedMessages})</pattern>
              <value>alias-spell-started %db(@SpellStartedMessages,%1)</value>
              <trigger>
                <pattern>^({@SpellDoneMessages})</pattern>
                <value>$value = %db(@SpellDoneMessages,%1)
        alias-spell-done $value</value>
              </trigger>
            </trigger>
          </class>
          <trigger type="Command Input" priority="1310" regex="true" copy="yes">
            <pattern>^cityenemies$</pattern>
            <value>city_enemies = %null</value>
            <trigger type="Within Lines" param="5" case="true" regex="true">
              <pattern>^(?:[A-Z][a-z]+, )+(?:[A-Z][a-z]+)(?:,|.) ?$</pattern>
              <value>#t+ parse_city_enemies</value>
            </trigger>
          </trigger>
          <alias name="k" id="31"><value>kill %1</value></alias>
          <alias name="old" autoappend="true"><value>say</value></alias>
          <macro key="CTRL-KEY8" id="43"><value>north</value></macro>
          <event event="onKilled" priority="150" id="15">
            <value>#ADDKEY myKills $killed 1</value>
            <arglist>$killed</arglist>
          </event>
          <event event="onLua" language="Lua"><value>print("hi")</value></event>
          <button type="Gauge" variable="HpVar" autosize="false" width="60" height="23" color="red"
                  gaugelowcol="red" gaugebackcol="#F0F0F0" priority="260" id="723">
            <caption>Health</caption>
          </button>
          <stat name="PromptValue" priority="10" copy="yes"><value>@promptVar</value></stat>
          <var name="usedef" usedef="true">5</var>
          <trigger type="Alarm" name="tick"><pattern>*30</pattern><value>save</value></trigger>
          <trigger type="Telnet" param="200"><pattern>Char.Name</pattern><value>#echo gmcp</value></trigger>
          <module name="WA"><uid>{11111111-2222-3333-4444-555555555555}</uid><alias name="wa"><value>x</value></alias></module>
          <func name="MySum" language="Lua"><value>return a+b</value><arglist>a,b</arglist></func>
        </cmud>
        """;

    [Fact]
    public void Doc_example_imports()
    {
        var r = CmudXmlReader.Read(DocExample);
        var p = r.Profile;
        var d = r.Data;

        var cls = p.Root.FindClass("SpellQue")!;
        var rec = (Variable)cls.Children[0];
        Assert.Equal(VariableType.Record, rec.Type);
        Assert.True(rec.Sorted);
        Assert.StartsWith("{\"Energy", rec.GetExtension(CmudExtensions.Json));

        var spells = (Trigger)cls.Children[1];
        Assert.Equal("Spells", spells.Name);
        Assert.Equal(50, spells.Priority);
        var state = Assert.Single(spells.Conditions);
        Assert.Equal("^({@SpellDoneMessages})", state.Pattern);
        Assert.Equal("$value = %db(@SpellDoneMessages,%1)\nalias-spell-done $value", state.Script);

        var ci = p.All<Trigger>().Single(t => t.Pattern == "^cityenemies$");
        Assert.True(ci.Has(TriggerFlags.OnInput));
        Assert.Equal(TriggerConditionType.CommandInput, ci.TriggerType);
        Assert.Equal(TriggerPatternType.Regex, ci.PatternType);
        var within = Assert.Single(ci.Conditions);
        Assert.Equal(TriggerConditionType.WithinLines, within.ConditionType);
        Assert.Equal(5, within.Param);
        Assert.True((within.Flags & TriggerFlags.CaseSensitive) != 0);

        Assert.Equal("kill %1", p.All<Alias>().Single(a => a.Name == "k").Script);
        Assert.True(p.All<Alias>().Single(a => a.Name == "old").AutoAppend);
        Assert.Equal("north", p.All<Macro>().Single(m => m.Key == "CTRL-KEY8").Script);
        var ev = p.All<EventSetting>().Single(e => e.EventName == "onKilled");
        Assert.Equal(new[] { "$killed" }, ev.Parameters);
        Assert.Equal(150, ev.Priority);
        Assert.Equal(ScriptLanguage.Lua, p.All<EventSetting>().Single(e => e.EventName == "onLua").Language);

        var g = p.All<Gauge>().Single();
        Assert.Equal("Health", g.Caption);
        Assert.Equal("@HpVar", g.ValueExpression);
        Assert.Equal("red", g.Color);
        Assert.Equal("60", g.GetExtension("button.width"));
        Assert.Equal("#F0F0F0", g.GetExtension("gauge.backColor"));
        Assert.Equal("red", g.GetExtension("gauge.lowColor"));

        Assert.Equal("@promptVar", p.All<StatusBarItem>().Single().Expression);
        var ud = p.All<Variable>().Single(v => v.Name == "usedef");
        Assert.True(ud.UseDefault);
        Assert.Equal("5", ud.Value);
        Assert.Equal("*30", p.All<Alarm>().Single().TimeSpec);
        var telnet = p.All<Trigger>().Single(t => t.Pattern == "Char.Name");
        Assert.Equal(TriggerConditionType.Telnet, telnet.TriggerType);
        Assert.Equal(200, telnet.Param);

        var wa = p.Root.FindClass("WA")!;
        Assert.Equal(ClassObjectType.Module, wa.ObjectType);
        Assert.Equal("{11111111-2222-3333-4444-555555555555}", wa.Guid);
        var fn = p.All<FunctionSetting>().Single();
        Assert.Equal(("MySum", ScriptLanguage.Lua, "return a+b"), (fn.Name, fn.Language, fn.Script));
        Assert.Equal(["a", "b"], fn.Parameters);
        Assert.Empty(r.Unsupported);
        Assert.DoesNotContain(r.Warnings, w => w.Code == ImportWarningCodes.UnknownKind);
    }

    [Fact]
    public void Xml_round_trips_through_the_writer()
    {
        var a = CmudXmlReader.Read(DocExample);
        var xml = CmudXmlWriter.Write(a.Profile);
        var b = CmudXmlReader.Read(xml);
        Assert.Empty(ProfileComparer.Diff(a.Profile, b.Profile, compareRows: false));
        Assert.Contains("<trigger type=\"Within Lines\" param=\"5\" case=\"true\" regex=\"true\">", xml);
        Assert.Contains("<macro key=\"CTRL-KEY8\">", xml);
        Assert.Contains("<module name=\"WA\">", xml);
    }

    [Fact]
    public void Package_exports_to_xml_and_back()
    {
        var pkg = CmudPackageReader.Read(SyntheticPackage.BuildEverything());
        var xml = CmudXmlWriter.Write(pkg.Profile);
        var back = CmudXmlReader.Read(xml, profileName: pkg.Profile.Name);
        var p = back.Profile;
        Assert.Equal(pkg.Profile.All<Alias>().Count(), p.All<Alias>().Count());
        Assert.Equal(pkg.Profile.All<Trigger>().Count(), p.All<Trigger>().Count());
        Assert.Equal(pkg.Profile.All<Variable>().Count(), p.All<Variable>().Count());
        Assert.Equal(pkg.Profile.All<Alarm>().Count(), p.All<Alarm>().Count());
        Assert.Equal(pkg.Profile.All<EventSetting>().Count(), p.All<EventSetting>().Count());
        Assert.Equal(3, back.Directions.Count);
        Assert.Equal(Direction.Other, back.Directions.Single(d => d.Character == "x").MapDirection);
        var multi = p.All<Trigger>().Single(t => t.Name == "multi");
        Assert.Equal(3, multi.Conditions.Count);
        Assert.Equal(TriggerConditionType.LoopLines, multi.Conditions[2].ConditionType);
        Assert.Equal(VariableType.Array, p.All<Variable>().Single(v => v.Name == "var6").Type);
        Assert.Equal(["$target", "$amount"], p.All<Alias>().Single(v => v.Name == "kk").Parameters);
        Assert.Contains("<func name=\"MySum\"", xml);
        Assert.Single(p.All<FunctionSetting>());
        Assert.Single(p.All<MenuItem>());
        Assert.Single(p.All<TabWord>());
        Assert.Equal(11916, Assert.Single(back.Locations).RoomId);
        // Every setting survives the XML round trip; only the map object becomes a module (XML has no map element).
        var diff = ProfileComparer.Diff(pkg.Profile, back.Profile, compareRows: false).Where(x => x.StartsWith("root/")).ToList();
        Assert.Equal(["root/EverMap Map[23].ObjectType: 'Map' != 'Module'"], diff);
    }

    [Fact]
    public void Fragments_and_cdata_are_accepted()
    {
        var r = CmudXmlReader.Read("<alias name=\"a\"><value><![CDATA[#if (@x < 5) {say <b>}]]></value></alias><alias name=\"b\"><value>y</value></alias>");
        Assert.Equal(new[] { "a", "b" }, r.Profile.All<Alias>().Select(a => a.Name));
        Assert.Equal("#if (@x < 5) {say <b>}", r.Profile.All<Alias>().First().Script);
    }

    [Fact]
    public void Unescaped_less_than_is_repaired()
    {
        var r = CmudXmlReader.Read("<trigger><pattern>x</pattern><value>#if (@hp < 10) {flee} & run</value></trigger>");
        Assert.Equal("#if (@hp < 10) {flee} & run", r.Profile.All<Trigger>().Single().Script);
        Assert.Contains(r.Warnings, w => w.Code == ImportWarningCodes.Syntax);
    }

    [Fact]
    public void Malformed_xml_throws()
    {
        Assert.Throws<SettingsImportException>(() => CmudXmlReader.Read("<alias name=\"x><value>y</alias>"));
    }

    // Pseudo-XML used to explain class scoping in a forum discussion; not a cMUD export.
    private static readonly HashSet<string> KnownNotExports = new() { "t_5409e62d3e.html" };

    [SamplesFact("extracted/forum-xml")]
    public void Forum_xml_exports_import_and_round_trip()
    {
        var blocks = ForumCorpus.Blocks().Where(ForumCorpus.IsXml).ToList();
        Assert.NotEmpty(blocks);
        var failures = new List<string>();
        var sb = new StringBuilder();
        int ok = 0, settings = 0;
        foreach (var b in blocks)
        {
            SettingsImportResult r;
            try
            {
                r = CmudXmlReader.Read(b.Text, profileName: b.Name);
            }
            catch (SettingsImportException ex)
            {
                if (!KnownNotExports.Contains(b.File)) failures.Add($"{b.Name}: {ex.Message}");
                sb.AppendLine($"{b.Name}: not importable ({ex.Message})");
                continue;
            }
            ok++;
            var count = r.Profile.Root.Descendants().Count() + r.Directions.Count + r.Unsupported.Count;
            settings += count;
            if (r.Warnings.Any(w => w.Code == ImportWarningCodes.UnknownKind))
                failures.Add($"{b.Name}: unknown elements: {string.Join("; ", r.Warnings.Where(w => w.Code == ImportWarningCodes.UnknownKind))}");
            var again = CmudXmlReader.Read(CmudXmlWriter.Write(r.Profile), profileName: b.Name);
            var diff = ProfileComparer.Diff(r.Profile, again.Profile, compareRows: false);
            if (diff.Count > 0) failures.Add($"{b.Name}: XML round trip differs: {string.Join("; ", diff.Take(5))}");
            sb.AppendLine(SamplePackageTests.Summarize(b.Name, r));
        }
        sb.Insert(0, $"forum XML blocks: {blocks.Count}, imported: {ok}, settings: {settings}\n");
        _out.WriteLine(sb.ToString());
        Assert.True(failures.Count == 0, string.Join("\n", failures));
    }

    [Fact]
    public void Gauge_buttons_in_cMUDs_form_keep_the_value_expression_and_the_click_command()
    {
        // A cMUD export (forum thread t_a2739a3ec7): the gauge's value is <expr>; a button's <value> is what a click runs.
        const string xml = """
            <cmud>
              <button name="shell" type="Gauge" autosize="false" width="144" height="15" toolbar="3" color="lime" gaugelowcol="maroon">
                <caption>Shell (@shell)</caption>
                <expr>@shell</expr>
                <value>cast shell</value>
                <gaugemax>1350</gaugemax>
                <gaugelow>100</gaugelow>
              </button>
            </cmud>
            """;
        var g = Assert.Single(CmudXmlReader.Read(xml).Profile.All<Gauge>());
        Assert.Equal("@shell", g.ValueExpression);
        Assert.Equal("cast shell", g.GetExtension(CmudExtensions.GaugeCommand));
        Assert.Equal("3", g.GetExtension("button.toolbar"));
        Assert.Null(g.GetExtension("xml:expr")); // read, not kept as an unknown element

        // Written back in the same form.
        var written = CmudXmlWriter.Write(CmudXmlReader.Read(xml).Profile);
        Assert.Contains("<expr>@shell</expr>", written);
        Assert.Contains("<value>cast shell</value>", written);
        var again = Assert.Single(CmudXmlReader.Read(written).Profile.All<Gauge>());
        Assert.Equal("@shell", again.ValueExpression);
        Assert.Equal("cast shell", again.GetExtension(CmudExtensions.GaugeCommand));

        // azMUD's own form (the value as <value>) still reads as before.
        var doc = Assert.Single(CmudXmlReader.Read(DocExample).Profile.All<Gauge>());
        Assert.Null(doc.GetExtension(CmudExtensions.GaugeCommand));
    }

    [Fact]
    public void ControlCharactersInScriptsAndValuesRoundTrip()
    {
        // ESC (ANSI colours) is not allowed in XML 1.0: the writer used to throw "hexadecimal value 0x1B, is an invalid character".
        var profile = new Profile { Name = "Colours" };
        profile.Root.Add(new Alias { Name = "red", Script = "#SHOW \u001b[1;31mRed\u001b[0m" });
        profile.Root.Add(new Variable { Name = "bell", Value = "ding\u0007" });

        var xml = CmudXmlWriter.Write(profile);
        Assert.Contains("&#x1B;", xml);
        var read = CmudXmlReader.Read(xml).Profile;

        Assert.Equal("#SHOW \u001b[1;31mRed\u001b[0m", read.All<Alias>().Single().Script);
        Assert.Equal("ding\u0007", read.All<Variable>().Single().Value);
    }

    [Fact]
    public void RawControlCharactersAreRead()
    {
        var read = CmudXmlReader.Read("<cmud><alias name=\"red\"><value>#SHOW \u001b[31mRed</value></alias></cmud>").Profile;
        Assert.Equal("#SHOW \u001b[31mRed", read.All<Alias>().Single().Script);
    }
}
