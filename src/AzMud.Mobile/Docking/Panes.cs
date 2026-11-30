using System.Diagnostics.CodeAnalysis;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Dock.Model.Controls;
using Dock.Model.Core;
using Dock.Model.Mvvm;
using Dock.Model.Mvvm.Controls;

namespace AzMud.Mobile.Docking;

/// <summary>
/// The panes' ids: the desktop app's (AzMud.App.Docking.ToolIds), so a desktop session's <c>layout.json</c> places the
/// iPad's panes too. Ids the iPad has no pane for (the map, the debugger…) are skipped.
/// </summary>
public static class PaneIds
{
    public const string Output = "output";
    public const string Gauges = "buttons";
    public const string StatusStrip = "status";
    public const string Editor = "editor";
    public const string Preferences = "preferences";
    public const string StatusWindow = "statuswindow";
    public const string WindowPrefix = "window:";

    public static string Window(string name) => WindowPrefix + name.Trim().ToLowerInvariant();

    /// <summary>Desktop panes shown by the iPad's gauge pane: the button bars (cMUD gauges are buttons) and the status strip.</summary>
    public static bool IsGauges(string id) =>
        id == StatusStrip || id.StartsWith(Gauges, StringComparison.Ordinal);
}

/// <summary>
/// A pane that can be docked around the output, tabbed with other panes, resized and closed. Each keeps its one view
/// (<see cref="View"/>) for its whole life, so moving it keeps its scrollback and state. There are no floating windows
/// on iOS.
/// </summary>
public abstract class Pane : Tool
{
    protected Pane(string id, string title, Control view)
    {
        Id = id;
        Title = title;
        View = view;
        CanClose = true;
        CanFloat = false;
        CanPin = false;
        CanDrag = true;
        CanDrop = true;
        DockCapabilityOverrides = new DockCapabilityOverrides();
    }

    public Control View { get; }

    /// <summary>The name in the Windows menu.</summary>
    public virtual string MenuTitle => Title ?? Id;
}

public sealed class GaugesPane(Control view) : Pane(PaneIds.Gauges, "Gauges", view);

public sealed class EditorPane(Control view) : Pane(PaneIds.Editor, "Package Editor", view);

/// <summary>The status window (cMUD's #STWIN): lines of status items with their colours.</summary>
public sealed class StatusWindowPane(Control view) : Pane(PaneIds.StatusWindow, "Status Window", view);

/// <summary>Prefs (the iPad's own pane: the desktop has a Preferences window instead).</summary>
public sealed class PreferencesPane(Control view) : Pane(PaneIds.Preferences, "Preferences", view);

/// <summary>A named window (#CAPTURE, #WINDOW, MXP &lt;DEST&gt;).</summary>
public sealed class WindowPane(string name, Control view) : Pane(PaneIds.Window(name), name, view)
{
    /// <summary>The window's name as scripts gave it.</summary>
    public string WindowName { get; } = name;
}

/// <summary>The output and the command line: the centre of the layout, which cannot be closed or moved.</summary>
public sealed class OutputPane : Document
{
    public OutputPane(Control view)
    {
        Id = PaneIds.Output;
        Title = "Output";
        View = view;
        CanClose = false;
        CanFloat = false;
        CanDrag = false;
        CanPin = false;
        CanDockAsDocument = false;
        DockCapabilityOverrides = new DockCapabilityOverrides();
    }

    public Control View { get; }
}

/// <summary>The Dock factory of a session's layout (as the desktop's SessionDockFactory, without floating windows).</summary>
public sealed class PaneDockFactory : Factory
{
    // Dock binds its splitters by name: keep those properties in the trimmed (AOT) app.
    [DynamicDependency(DynamicallyAccessedMemberTypes.PublicProperties, typeof(ProportionalDockSplitter))]
    [DynamicDependency(DynamicallyAccessedMemberTypes.PublicProperties, typeof(GridDockSplitter))]
    public PaneDockFactory()
    {
    }

    public override IRootDock CreateRootDock() => Prepare(base.CreateRootDock());
    public override IProportionalDock CreateProportionalDock() => Prepare(base.CreateProportionalDock());
    public override IProportionalDockSplitter CreateProportionalDockSplitter() => Prepare(base.CreateProportionalDockSplitter());
    public override IToolDock CreateToolDock() => Prepare(base.CreateToolDock());
    public override IDocumentDock CreateDocumentDock() => Prepare(base.CreateDocumentDock());
    public override IDockDock CreateDockDock() => Prepare(base.CreateDockDock());
    public override IStackDock CreateStackDock() => Prepare(base.CreateStackDock());
    public override IGridDock CreateGridDock() => Prepare(base.CreateGridDock());
    public override IWrapDock CreateWrapDock() => Prepare(base.CreateWrapDock());
    public override IUniformGridDock CreateUniformGridDock() => Prepare(base.CreateUniformGridDock());
    public override ISplitViewDock CreateSplitViewDock() => Prepare(base.CreateSplitViewDock());
    public override IGridDockSplitter CreateGridDockSplitter() => Prepare(base.CreateGridDockSplitter());
    public override IDocument CreateDocument() => Prepare(base.CreateDocument());
    public override ITool CreateTool() => Prepare(base.CreateTool());

    /// <summary>No floating windows on iOS.</summary>
    public override IDockWindow? CreateWindowFrom(IDockable dockable) => null;

    // Dock's templates bind to the capability policies; a null one is a binding error.
    private static T Prepare<T>(T dockable) where T : IDockable
    {
        dockable.DockCapabilityOverrides ??= new DockCapabilityOverrides();
        if (dockable is IDock dock) dock.DockCapabilityPolicy ??= new DockCapabilityPolicy();
        return dockable;
    }
}

/// <summary>
/// Shows a pane's own view (registered in the app's data templates). The view moves into a new shell whenever Dock asks
/// for it again (the pane moved to another dock), so it is never rebuilt.
/// </summary>
public sealed class PaneViewLocator : IDataTemplate
{
    public bool Match(object? data) => data is Pane or OutputPane;

    public Control? Build(object? data) => data switch
    {
        Pane pane => Shell(pane.View),
        OutputPane output => Shell(output.View),
        _ => null,
    };

    private static Decorator Shell(Control view)
    {
        if (view.Parent is Decorator old) old.Child = null;
        return new Decorator { Child = view };
    }
}
