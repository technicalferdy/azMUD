using AzMud.Core.Model;

namespace AzMud.ZScript.Tests;

/// <summary>Commands that create, change and remove settings.</summary>
public sealed class SettingCommandTests : ScriptTestBase
{
    [Fact]
    public void Alias_DefineUpdateAndClass()
    {
        Run("#AL fs {fill waterskin statue}");
        Run("#AL fs {fill @container statue}");
        var fs = Assert.Single(Profile.All<Alias>());
        Assert.Equal("fill @container statue", fs.Script);
        Run("#alias zt {tell zugg %-1} \"tells\"");
        Assert.Equal("tells", Profile.All<Alias>().Single(a => a.Name == "zt").Parent!.Name);
        Run("#alias dt {tell darker %-1} \"tells|darker\"");
        Assert.Equal("tells/darker", Profile.All<Alias>().Single(a => a.Name == "dt").Parent!.FullPath);
        Input("zt hello there friend");
        Assert.Equal("tell zugg hello there friend", Host.Sent.Last());
    }

    [Fact]
    public void Alias_ListAndShow()
    {
        Run("#alias kk {kill %1}");
        Run("#alias");
        Assert.Contains("kk = kill %1", Host.Echoes);
        Run("#alias kk");
        Assert.Equal("kk = kill %1", Host.Echoes.Last());
    }

    [Fact]
    public void Alias_NamedParameters()
    {
        Run("#ALIAS kk($target) {kill $target;kick $target}");
        Input("kk orc");
        Assert.Equal(["kill orc", "kick orc"], Host.Sent);
    }

    [Fact]
    public void Alias_CreatingAliasesSubstitutesLocals()
    {
        Run("#ALIAS make($spell) {#ALIAS $spell($target) {cast $spell $target}}");
        Input("make heal");
        var heal = Profile.All<Alias>().Single(a => a.Name.StartsWith("heal"));
        Assert.Equal("heal", heal.Name);
        Assert.Equal(["$target"], heal.Parameters);
        Assert.Equal("cast heal $target", heal.Script);
        Input("heal Bob");
        Assert.Equal("cast heal Bob", Host.Sent.Last());
    }

    [Fact]
    public void Alias_LocalsExpandImmediatelyWhenBuildingSettings()
    {
        Run("$spell=\"heal\";#ALIAS $spell {cast $spell}");
        var a = Profile.All<Alias>().Single();
        Assert.Equal("heal", a.Name);
        Assert.Equal("cast heal", a.Script);
    }

    [Fact]
    public void UnAlias()
    {
        Run("#alias kk {x};#UNA kk");
        Assert.Empty(Profile.All<Alias>());
    }

    [Fact]
    public void Trigger_Forms()
    {
        Run("#TRIG {chats} {#COLOR red}");
        Run("#TRIGGER \"InvTrig\" {Inventory} {#say inv}");
        Run("#TRIG {^You get (%d) coins} {split %1} autosplit");
        Run("#TRIG {^~[&hp/&{maxhp}hp~]} {#IF (@hp < @maxhp/10) {cast 'heal'}} \"\" \"prompt\"");
        var triggers = Profile.All<Trigger>().ToList();
        Assert.Equal(4, triggers.Count);
        Assert.Equal("InvTrig", triggers[1].Name);
        Assert.Equal("Inventory", triggers[1].Pattern);
        Assert.Equal("autosplit", triggers[2].Parent!.Name);
        Assert.True(triggers[3].Has(TriggerFlags.OnPrompt));
        Host.ReceiveLine("You get 12 coins");
        Assert.Equal("split 12", Host.Sent.Last());
    }

    [Fact]
    public void Trigger_ReplacesSamePattern()
    {
        Run("#trig {x} {a};#trig {x} {b}");
        Assert.Equal("b", Assert.Single(Profile.All<Trigger>()).Script);
    }

    [Fact]
    public void Trigger_Options()
    {
        Run("#trigger {x} {y} \"\" {nocr|prompt|case|stop|pri=5|disable}");
        var t = Profile.All<Trigger>().Single();
        Assert.False(t.Has(TriggerFlags.OnLine));
        Assert.True(t.Has(TriggerFlags.OnPrompt));
        Assert.True(t.Has(TriggerFlags.CaseSensitive));
        Assert.True(t.Has(TriggerFlags.StopFurther));
        Assert.Equal(5, t.Priority);
        Assert.False(t.Enabled);
        Run("#trigger {Char.Name (%w)} {#var CharName %1} \"\" {telnet|param=200}");
        Assert.Equal(TriggerConditionType.Telnet, Profile.All<Trigger>().Last().TriggerType);
    }

    [Fact]
    public void Trigger_ExpressionTrigger()
    {
        Run("#TRIGGER (@a=1) {Hello!}");
        var t = Profile.All<Trigger>().Single();
        Assert.Equal(TriggerConditionType.Expression, t.TriggerType);
        Assert.Equal("@a=1", t.Pattern);
    }

    [Fact]
    public void Trigger_PatternKeepsPercentWildcardsWhenCreatedInAnAlias()
    {
        // cMUD: %N in a pattern is always a wildcard, and %1 in the stored script is the trigger's own capture.
        Run("#alias hunt {#TEMP {^%1 arrives} {kill %1}}");
        Input("hunt orc");
        var t = Profile.All<Trigger>().Single();
        Assert.Equal("^%1 arrives", t.Pattern);
        Assert.Equal("kill %1", t.Script);
        Assert.True(t.Has(TriggerFlags.Temporary));
        Host.ReceiveLine("goblin arrives");
        Assert.Equal("kill goblin", Host.Sent.Single());
        Assert.Empty(Profile.All<Trigger>());
    }

    [Fact]
    public void Trigger_StoredScriptTakesCreatorParametersOneLevelUp()
    {
        // cMUD: %%1 in a stored block is the creating script's %1.
        Run("#alias hunt {#TEMP {^(%w) arrives} {kill %%1 %1}}");
        Input("hunt orc");
        var t = Profile.All<Trigger>().Single();
        Assert.Equal("kill orc %1", t.Script);
        Host.ReceiveLine("goblin arrives");
        Assert.Equal("kill orc goblin", Host.Sent.Single());
    }

    [Fact]
    public void Trigger_KeepsOwnParametersWhenCreatorHasNone()
    {
        Run("#alias setup {#trigger {^(%w) tells you} {reply %1}}");
        Input("setup");
        Assert.Equal("reply %1", Profile.All<Trigger>().Single().Script);
    }

    [Fact]
    public void Regex_And_OnInput()
    {
        Run("#REGEX {(Zugg|Darker)} {#CW high,red}");
        Assert.Equal(TriggerPatternType.Regex, Profile.All<Trigger>().Single().PatternType);
        Run("#ONINPUT {^h$} {cast 'heal'}");
        var input = Profile.All<Trigger>().Last();
        Assert.True(input.Has(TriggerFlags.OnInput));
        Assert.False(input.Has(TriggerFlags.OnLine));
        Assert.Equal(TriggerConditionType.CommandInput, input.TriggerType);
    }

    [Fact]
    public void OnInput_RewritesAndSuppressesCommands()
    {
        Run("#ONINPUT {^target (%w)} {#VAR target %1;#NOINPUT}");
        Input("target orc");
        Assert.Equal("orc", Var("target"));
        Assert.Empty(Host.Sent);
    }

    [Fact]
    public void Condition_AddsStates()
    {
        Run("#TRIGGER {Zugg} {#CW high,red};#COND {Hello} {#CW high,blue};#COND {} {#ADDITEM Inv %line} {LoopLines|Param=5}");
        var t = Profile.All<Trigger>().Single();
        Assert.Equal(2, t.Conditions.Count);
        Assert.Equal("Hello", t.Conditions[0].Pattern);
        Assert.Equal(TriggerConditionType.LoopLines, t.Conditions[1].ConditionType);
        Assert.Equal(5, t.Conditions[1].Param);
        Run("#COND {Skip me} {x} {Skip|Param=5}");
        Assert.Equal(TriggerConditionType.Skip, t.Conditions[2].ConditionType);
        Run("#CONDITION {Zugg} {#ADD NumZugg 1} \"reparse\"");
        Assert.Equal(TriggerConditionType.Reparse, t.Conditions[3].ConditionType);
    }

    [Fact]
    public void UnTrigger()
    {
        Run("#trig {tells you} {x};#trig \"id1\" {pat} {y};#UNT {tells you};#UNTRIGGER id1");
        Assert.Empty(Profile.All<Trigger>());
    }

    [Fact]
    public void Class_Commands()
    {
        Run("#CLASS Automapper 1");
        Assert.True(Profile.FindClassByName("Automapper")!.Enabled);
        Assert.Null(Engine.DefaultClass);
        Run("#CLASS Automapper 0");
        Assert.False(Profile.FindClassByName("Automapper")!.Enabled);
        Run("#CLASS MyClass;#ALIAS test {this is a test};#CLASS 0;#ALIAS other {x}");
        Assert.Equal("MyClass", Profile.All<Alias>().Single(a => a.Name == "test").Parent!.Name);
        Assert.True(Profile.All<Alias>().Single(a => a.Name == "other").Parent!.IsRoot);
        Run("#CLASS Startup {enable}");
        Assert.True(Profile.FindClassByName("Startup")!.Flags.HasFlag(ClassFlags.EnableOnConnect));
        Run("#CLASS");
        Assert.Contains(Host.Echoes, e => e.StartsWith("Automapper: disabled"));
    }

    [Fact]
    public void ToggleClassesAndSettings()
    {
        Run("#trig \"nextPage\" {$} {pr} Triggers;#class Unsafe 1");
        Run("#T- nextPage");
        Assert.False(Profile.All<Trigger>().Single().Enabled);
        Run("#t+ {nextPage}");
        Assert.True(Profile.All<Trigger>().Single().Enabled);
        Run("#T- Unsafe");
        Assert.False(Profile.FindClassByName("Unsafe")!.Enabled);
        Profile.Root.ResolveClass("Eventhandler/Triggers/Unsafe", create: true);
        Run("#t- {//Eventhandler/Triggers/Unsafe}");
        Assert.False(Profile.Root.ResolveClass("Eventhandler/Triggers/Unsafe")!.Enabled);
        Run("#T+ NoSuchClass");
        Assert.Null(Profile.FindClassByName("NoSuchClass"));
        Assert.Contains(Host.Errors, e => e.Contains("NoSuchClass"));
    }

    [Fact]
    public void UnClassAndDelClass()
    {
        Run("#alias a {x} Temp;#UNCLASS Temp");
        Assert.Null(Profile.FindClassByName("Temp"));
        Assert.True(Profile.All<Alias>().Single().Parent!.IsRoot);
        Run("#alias b {x} Gone;#DELCLASS Gone");
        Assert.DoesNotContain(Profile.All<Alias>(), a => a.Name == "b");
    }

    [Fact]
    public void Key_DefineAndRemove()
    {
        Run("#KEY F1 {eat bread} {} {append|nosend}");
        Assert.Equal("eat bread", Profile.All<Macro>().Single(m => m.Key == "F1").Script);
        Run("#UNK <F1>");
        Assert.Empty(Profile.All<Macro>());
    }

    [Fact]
    public void Alarm_Forms()
    {
        Run("#ALARM {-30:00} {save}");
        Run("#ALARM example {*5} {#ECHO example}");
        Run("#ALARM example {+3}");
        Run("#ALARM stopPaging {+60} {np} {Mapper|Triggers}");
        var alarms = Profile.All<Alarm>().ToList();
        Assert.Equal(3, alarms.Count);
        Assert.Equal("-30:00", alarms[0].TimeSpec);
        Assert.Equal("+3", alarms[1].TimeSpec);
        Assert.True(alarms[1].Temporary);
        Assert.Equal("Mapper/Triggers", alarms[2].Parent!.FullPath);
    }

    [Fact]
    public void Alarm_UnbracedTimeIsNotAnId()
    {
        // cMUD accepts the time without braces: "+4" is a one-shot in four seconds, not the alarm named "+4".
        Run("#ALARM +4 {#VAR ClassCheck 0}");
        Run("#ALARM 12:30 {lunch}");
        var alarms = Profile.All<Alarm>().ToList();
        Assert.Equal(2, alarms.Count);
        Assert.Equal("+4", alarms[0].TimeSpec);
        Assert.True(alarms[0].Temporary);
        Assert.Equal("", alarms[0].Name);
        Assert.Equal("12:30", alarms[1].TimeSpec);
    }

    [Fact]
    public void Alarm_ExpandsVariablesInTimeOnce()
    {
        Run("#var temp 5;#ALARM {+@temp} {x}");
        Assert.Equal("+5", Profile.All<Alarm>().Single().TimeSpec);
    }

    [Fact]
    public void Event_AndRaise()
    {
        Run("#EVENT MyEvent {#SHOW MyEvent: %1}");
        Run("#RAISE MyEvent \"test\"");
        Assert.Equal("MyEvent: test", Host.Shown.Last());
        Run("#EVENT OnKill($target) {kill $target}");
        Assert.Equal(["$target"], Profile.All<EventSetting>().Single(e => e.EventName == "OnKill").Parameters);
        Run("#RAISE OnKill lion");
        Assert.Equal("kill lion", Host.Sent.Last());
        Run("#raiseevent onSpellOn {12} {30}");
        Assert.Equal("onSpellOn", Host.Events.Last().Name);
        Assert.Equal(["12", "30"], Host.Events.Last().Args);
        Run("#UNEVENT MyEvent");
        Assert.DoesNotContain(Profile.All<EventSetting>(), e => e.EventName == "MyEvent");
    }

    [Fact]
    public void Button_DefineAndClick()
    {
        Run("#BU test {Test Button} {look}");
        var b = Profile.All<Button>().Single();
        Assert.Equal("test", b.Name);
        Assert.Equal("Test Button", b.Caption);
        Run("#BU test");
        Assert.Equal("look", Host.Sent.Last());
        Run("#BU 1");
        Assert.Equal(2, Host.Sent.Count);
        Run("#UNB test");
        Assert.Empty(Profile.All<Button>());
    }

    [Fact]
    public void Button_ToggleClicksFlipAndNumbersSetTheState()
    {
        // #BUTTON id|number Off-caption On-command On-caption Off-command Value Variable
        Run("#BUTTON 0 {Off} {cmd on} {On} {cmd off} {} {state}");
        var b = Profile.All<Button>().Single();
        Assert.True(b.IsToggle);
        Assert.False(b.IsOn);
        Run("#BU 1"); // a click: the On-command runs and the button is on
        Assert.Equal(["cmd on"], Host.Sent);
        Assert.True(b.IsOn);
        Assert.Equal("1", Var("state"));
        Run("#BU 1"); // again: the Off-command, and off
        Assert.Equal(["cmd on", "cmd off"], Host.Sent);
        Assert.False(b.IsOn);
        Assert.Equal("0", Var("state"));
        // DB p2: "If zero, the button is turned off, if non-zero it is turned on."
        Run("#BU 1 1");
        Assert.True(b.IsOn);
        Assert.Equal("cmd on", Host.Sent.Last());
        Run("#BU 1 1"); // already on: nothing runs
        Assert.Equal(3, Host.Sent.Count);
        Run("#BU 1 0");
        Assert.False(b.IsOn);
        Assert.Equal("cmd off", Host.Sent.Last());
        Assert.Equal("Off", b.Caption); // the state form does not redefine the caption
    }

    [Fact]
    public void Key_AngleBracketForm()
    {
        // #KEY help: "Alternative syntax: <key>=command", <ALT-D>={drink water}.
        Run("<ALT-D>={drink water}");
        var m = Profile.All<Macro>().Single();
        Assert.Equal("ALT-D", m.Key);
        Assert.Equal("drink water", m.Script);
        Input("<F5>={look;score}");
        Assert.Equal("look;score", Profile.All<Macro>().Single(k => k.Key == "F5").Script);
        Assert.Empty(Host.Sent);
        Input("<b>bold</b>"); // not a key definition: sent to the MUD
        Assert.Equal("<b>bold</b>", Host.Sent.Single());
    }

    [Fact]
    public void Update_TypeLimitsTheItems()
    {
        Run("#BUTTON hp {HP @hp} {}");
        Run("#STATUS {HP @hp} \"\" hp");
        var changed = Host.ChangedSettings;
        changed.Clear();
        Run("#UPDATE hp button");
        Assert.IsType<Button>(Assert.Single(changed));
        changed.Clear();
        Run("#UPDATE hp status");
        Assert.IsType<StatusBarItem>(Assert.Single(changed));
        changed.Clear();
        Run("#UPDATE hp");
        Assert.Equal(2, changed.Count);
    }

    [Fact]
    public void Path_DefineRunAndReverse()
    {
        Run("#PATH forest .3n2e");
        Assert.Equal("3n2e", Profile.All<PathSetting>().Single().Speedwalk);
        Input(".forest");
        Assert.Equal(["n", "n", "n", "e", "e"], Host.Sent);
        Host.Sent.Clear();
        Input("..forest");
        Assert.Equal(["w", "w", "s", "s", "s"], Host.Sent);
        Run("#UNPATH forest");
        Assert.Empty(Profile.All<PathSetting>());
    }

    [Fact]
    public void Gauge_AndStatus()
    {
        Run("#GAUGE hp \"hp\" @hp @maxhp (@maxhp/10) \"\" \"blue\"");
        var g = Profile.All<Gauge>().Single();
        Assert.Equal("@hp", g.ValueExpression);
        Assert.Equal("@maxhp", g.MaxExpression);
        Run("#var gold 5;#ST {Gold: @gold}");
        Assert.Equal("Gold: @gold", Profile.All<StatusBarItem>().Single().Expression);
        Assert.Equal("Gold: 5", Host.Statuses.Last());
    }

    [Fact]
    public void State_And_Set()
    {
        Run("#TRIGGER \"InvTrig\" {Inventory} {x};#COND {y} {z}");
        Run("#STATE InvTrig 1");
        Assert.Contains("state InvTrig 1", Host.TriggerCalls);
        Run("#STATE InvTrig 0");
        Assert.Contains("reset InvTrig", Host.TriggerCalls);
        Run("#SET InvTrig 1 0");
        Assert.Contains("set InvTrig 1 False", Host.TriggerCalls);
        Run("#SET 0");
        Assert.Contains("set InvTrig 0 True", Host.TriggerCalls);
        Assert.Equal("0", EvalText("%state(InvTrig)"));
    }

    [Fact]
    public void Rename()
    {
        Run("#alias drink {x};#RENAME drink dr");
        Assert.Equal("dr", Profile.All<Alias>().Single().Name);
        Run("#var abc 1;#RENAME @abc a");
        Assert.Equal("1", Var("a"));
        Run("#path magicshop .2n;#RENAME .magicshop magic");
        Assert.Equal("magic", Profile.All<PathSetting>().Single().Name);
    }

    [Fact]
    public void Directions()
    {
        Run("#DIR oi \"out|leave\" out");
        Input(".2o");
        Assert.Equal(["out", "out"], Host.Sent);
        var o = Profile.All<DirectionSetting>().Single(d => d.Character == "o");
        Assert.Equal("i", o.ReverseCharacter);
        Assert.Equal(["out", "leave"], o.Commands);
        Assert.Equal(AzMud.Core.Mapping.Direction.Out, o.MapDirection);
        Assert.DoesNotContain("ZScript.Directions", Profile.Options.Keys);
        Run("#UNDIR o");
        Assert.Null(Engine.Directions.Get('o'));
        Assert.DoesNotContain(Profile.All<DirectionSetting>(), d => d.Character == "o");
    }

    [Fact]
    public void KillAll()
    {
        Run("#alias a {b};#var x 1;#KILLALL");
        Assert.Empty(Profile.Root.Children);
    }

    [Fact]
    public void Priority_Function()
    {
        Run("#TRIGGER \"autosplit\" {You get (%d) coins} {split %1}");
        Assert.Equal("0", EvalText("%priority(\"autosplit\",\"trigger\",10)"));
        Assert.Equal(10, Profile.All<Trigger>().Single().Priority);
        // DB: "If blank, all setting types are searched, starting with triggers": not the class of that name.
        Run("#CLASS autosplit 1");
        Assert.Equal("10", EvalText("%priority(autosplit,,20)"));
        Assert.Equal(20, Profile.All<Trigger>().Single().Priority);
        Assert.Equal(0, Profile.FindClassByName("autosplit")!.Priority);
    }

    [Fact]
    public void ClassFunction_FindsWindowsAndModulesByType()
    {
        Profile.Root.Add(new ClassFolder { Name = "Tells", ObjectType = ClassObjectType.Window, Enabled = false });
        Profile.Root.Add(new ClassFolder { Name = "Lib", ObjectType = ClassObjectType.Module });
        Assert.Equal("0", EvalText("%class(Tells,window)"));
        Assert.Equal("1", EvalText("%class(Lib,module)"));
        Assert.Equal("", EvalText("%class(Lib,window)")); // cMUD 3.34: "" when a type is given
        Assert.Equal("", EvalText("%class(Nothing,window)"));
    }

    [Fact]
    public void ClassAndTriggerFunctions()
    {
        Run("#class Combat 1;#trigger \"t1\" {x} {y}");
        Assert.Equal("1 1 -1", EchoOf("#say %class(Combat) %trigger(t1) %class(Nothing)"));
        Run("#t- t1");
        Assert.Equal("0", EvalText("%trigger(t1)"));
    }
}
