using AzMud.App.ViewModels;
using AzMud.Core.Model;
using Avalonia.Headless.XUnit;

namespace AzMud.App.Tests;

/// <summary>
/// Several rows selected in the package editor's tree: Delete, Copy to / Move to and dropping work on all of them, each
/// as one Undo step, and a class selected with settings inside it counts as the class alone.
/// </summary>
public class PackageEditorMultiSelectTests
{
    private sealed class Rig
    {
        public Rig()
        {
            var profile = new Profile { Name = "Multi" };
            var combat = profile.Root.Add(new ClassFolder { Name = "Combat" });
            combat.Add(new Alias { Name = "kk", Script = "kill %1" });
            combat.Add(new Alias { Name = "fl", Script = "flee" });
            profile.Root.Add(new ClassFolder { Name = "Travel" }).Add(new PathSetting { Name = "home", Speedwalk = "3n2e" });
            profile.Root.Add(new Variable { Name = "gold", Value = "120" });
            Editor = new SettingsEditorViewModel(profile, _ => { }, () => { });
        }

        public SettingsEditorViewModel Editor { get; }
        public ClassNodeViewModel Class(string name) => Editor.AllNodes().OfType<ClassNodeViewModel>().Single(c => c.Name == name);
        public SettingNodeViewModel Node(string name) => Editor.AllNodes().Single(n => n.Model.Name == name);
        public List<string> Names(ClassNodeViewModel c) => c.Children.Select(n => n.Model.Name).ToList();

        /// <summary>Selects the rows together, <paramref name="lead"/> being the one clicked last.</summary>
        public void Select(SettingNodeViewModel lead, params SettingNodeViewModel[] others)
        {
            Editor.Selected = lead;
            Editor.SetSelectedNodes(others.Prepend(lead));
        }
    }

    [AvaloniaFact]
    public void EffectiveSelection_IsTheSelectedRows_AndAClassWithItsContentsCountsAsTheClass()
    {
        var r = new Rig();
        var combat = r.Class("Combat");
        r.Select(r.Node("gold"), r.Node("kk"));
        Assert.Equal(["kk", "gold"], r.Editor.EffectiveSelection().Select(n => n.Model.Name)); // tree order

        r.Select(r.Node("kk"), combat, r.Node("fl"));
        Assert.Same(combat, Assert.Single(r.Editor.EffectiveSelection()));

        r.Editor.Selected = r.Node("home"); // the editor's selection moved off the group: it is alone again
        Assert.Same(r.Node("home"), Assert.Single(r.Editor.EffectiveSelection()));
    }

    [AvaloniaFact]
    public async Task Delete_RemovesEverySelectedRow_AsOneUndoStep()
    {
        var r = new Rig();
        var asked = new List<string>();
        r.Editor.Ask = (question, _) =>
        {
            asked.Add(question);
            return Task.FromResult<int?>(0);
        };
        r.Select(r.Node("kk"), r.Node("gold"));

        await r.Editor.DeleteCommand.ExecuteAsync(null);

        Assert.Single(asked);
        Assert.Contains("2 selected", asked[0]);
        Assert.DoesNotContain(r.Editor.AllNodes(), n => n.Model.Name is "kk" or "gold");
        Assert.Contains(r.Editor.AllNodes(), n => n.Model.Name == "fl");
        Assert.Equal(1, r.Editor.UndoCount);

        r.Editor.Undo();
        Assert.Contains(r.Editor.AllNodes(), n => n.Model.Name == "kk");
        Assert.Contains(r.Editor.AllNodes(), n => n.Model.Name == "gold");
    }

    [AvaloniaFact]
    public async Task Delete_CancelledLeavesEverythingInPlace()
    {
        var r = new Rig();
        r.Editor.Ask = (_, _) => Task.FromResult<int?>(1);
        r.Select(r.Node("kk"), r.Node("gold"));

        await r.Editor.DeleteCommand.ExecuteAsync(null);

        Assert.Contains(r.Editor.AllNodes(), n => n.Model.Name == "kk");
        Assert.Equal(0, r.Editor.UndoCount);
    }

    [AvaloniaFact]
    public void MoveTo_SendsEverySelectedRowToTheClass_AsOneUndoStep()
    {
        var r = new Rig();
        var travel = r.Class("Travel");
        r.Select(r.Node("kk"), r.Node("gold"));
        var picker = r.Editor.CreateDestinationPicker(move: true)!;
        Assert.Equal("Move 2 settings to:", picker.Title);

        Assert.True(r.Editor.SendManyTo(r.Editor.EffectiveSelection(), new DestinationViewModel("Travel", DestinationKind.Class, travel), move: true));

        Assert.Equal(["home", "kk", "gold"], r.Names(travel));
        Assert.Equal(1, r.Editor.UndoCount);
        r.Editor.Undo();
        Assert.Equal(["home"], r.Names(r.Class("Travel")));
    }

    [AvaloniaFact]
    public void CopyTo_CopiesEverySelectedRow_AndLeavesTheOriginals()
    {
        var r = new Rig();
        var travel = r.Class("Travel");
        r.Select(r.Node("kk"), r.Node("fl"));

        Assert.True(r.Editor.SendManyTo(r.Editor.EffectiveSelection(), new DestinationViewModel("Travel", DestinationKind.Class, travel), move: false));

        Assert.Equal(3, travel.Children.Count);
        Assert.Equal(2, r.Class("Combat").Children.Count);
        Assert.Equal(1, r.Editor.UndoCount);
    }

    [AvaloniaFact]
    public void DropNodes_OntoARow_PutsThemAfterItInTreeOrder_AsOneUndoStep()
    {
        var r = new Rig();
        var travel = r.Class("Travel");
        r.Editor.DropNodes([r.Node("gold"), r.Node("kk")], r.Node("home"), copy: false);

        Assert.Equal(["home", "kk", "gold"], r.Names(travel));
        Assert.Equal(1, r.Editor.UndoCount);
        r.Editor.Undo();
        Assert.Single(r.Class("Travel").Children);
    }

    [AvaloniaFact]
    public void DropNodes_OntoOneOfTheDraggedRows_DoesNothing()
    {
        var r = new Rig();
        r.Editor.DropNodes([r.Node("kk"), r.Node("gold")], r.Node("gold"), copy: false);
        Assert.Equal(0, r.Editor.UndoCount);
    }
}
