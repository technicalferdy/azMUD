using System.Diagnostics.CodeAnalysis;
using Dock.Model.Controls;
using Dock.Model.Core;
using Dock.Model.Mvvm;

namespace AzMud.App.Docking;

/// <summary>
/// The Dock factory of one session tab. Floating windows get their host window from <see cref="HostWindowFactory"/>
/// (set by the view; without a view, floating windows exist only in the layout model) and a title such as
/// "Map — Aardwolf" from <see cref="WindowTitle"/>.
/// </summary>
public sealed class SessionDockFactory : Factory
{
    // Dock binds its splitters by name (Dock.Avalonia's DockDataTemplateHelper: new Binding("CanResize")...): keep
    // those properties in the trimmed app.
    [DynamicDependency(DynamicallyAccessedMemberTypes.PublicProperties, typeof(Dock.Model.Mvvm.Controls.ProportionalDockSplitter))]
    [DynamicDependency(DynamicallyAccessedMemberTypes.PublicProperties, typeof(Dock.Model.Mvvm.Controls.GridDockSplitter))]
    public SessionDockFactory()
    {
        DefaultHostWindowLocator = CreateHostWindow;
        HostWindowLocator = new Dictionary<string, Func<IHostWindow?>> { [nameof(IDockWindow)] = CreateHostWindow };
    }

    /// <summary>Creates the platform window of a floating window (the view layer's <c>ToolHostWindow</c>).</summary>
    public Func<IHostWindow?>? HostWindowFactory { get; set; }

    /// <summary>The title of a floating window that shows <c>dockable</c>.</summary>
    public Func<IDockable, string>? WindowTitle { get; set; }

    /// <summary>Tool header menu (▾) commands, bound by <c>Styles/Dock.axaml</c>; set by <see cref="SessionLayout"/>.</summary>
    public System.Windows.Input.ICommand? FloatToolCommand { get; set; }

    /// <inheritdoc cref="FloatToolCommand"/>
    public System.Windows.Input.ICommand? DockToolCommand { get; set; }

    /// <summary>The ▾ menu's Font…: a window's own font (named windows; disabled for the other tools).</summary>
    public System.Windows.Input.ICommand? FontCommand { get; set; }

    /// <summary>The ▾ menu's Dock At › Top (above the output), Right and Bottom.</summary>
    public System.Windows.Input.ICommand? DockToolTopCommand { get; set; }

    /// <inheritdoc cref="DockToolTopCommand"/>
    public System.Windows.Input.ICommand? DockToolRightCommand { get; set; }

    /// <inheritdoc cref="DockToolTopCommand"/>
    public System.Windows.Input.ICommand? DockToolBottomCommand { get; set; }

    /// <summary>Turns a floating window's Stay on Top on or off the layout's way (its header's pin button); set by <see cref="SessionLayout"/>.</summary>
    public Action<IDockWindow, bool>? SetStayOnTop { get; set; }

    /// <summary>Closes a session tool the layout's way (see <see cref="SessionLayout"/>); true when it did.</summary>
    public Func<IDockable, bool>? CloseTool { get; set; }

    /// <summary>The floating window whose tools are being closed (it is closing), or null.</summary>
    public IDockWindow? ClosingWindow { get; private set; }

    private IHostWindow? CreateHostWindow() => HostWindowFactory?.Invoke();

    /// <summary>A tool's ×, its menu's Close: the layout closes it (so an emptied dock goes before its header).</summary>
    public override void CloseDockable(IDockable? dockable)
    {
        if (ClosingWindow is null && dockable is not null && CloseTool?.Invoke(dockable) == true) return;
        base.CloseDockable(dockable);
    }

    /// <summary>
    /// A floating window closes: its tools are closed (the closing and closed events) but left in the window's layout,
    /// which goes with the window; taking them out one by one would leave its docks' headers without a tool meanwhile.
    /// </summary>
    public override void CloseWindow(IDockWindow window)
    {
        if (window.Layout is not { } layout) return;
        var previous = ClosingWindow;
        ClosingWindow = window;
        try
        {
            foreach (var dockable in Tools(layout).ToList())
                if (OnDockableClosing(dockable)) OnDockableClosed(dockable);
        }
        finally { ClosingWindow = previous; }
    }

    /// <summary>
    /// A floating window's close button: a tool in it may refuse to close (the package editor with unsaved edits asks
    /// Save / Discard / Cancel first: <see cref="EditorTool.ConfirmClose"/>), and the window stays open then.
    /// </summary>
    public override bool OnWindowClosing(IDockWindow? window)
    {
        if (ClosingWindow is null && window?.Layout is { } layout)
            foreach (var tool in Tools(layout).ToList())
                if (!tool.OnClose()) return false;
        return base.OnWindowClosing(window);
    }

    private static IEnumerable<IDockable> Tools(IDock dock)
    {
        foreach (var child in dock.VisibleDockables ?? [])
        {
            if (child is IDock sub)
                foreach (var tool in Tools(sub)) yield return tool;
            else if (child is not ISplitter) yield return child;
        }
        if (dock is IRootDock root)
            foreach (var pinned in new[] { root.LeftPinnedDockables, root.RightPinnedDockables, root.TopPinnedDockables, root.BottomPinnedDockables })
                foreach (var tool in pinned ?? []) yield return tool;
    }

    // Every dock and dockable gets (empty) capability policies: Dock's templates bind to them, and a null one is a
    // binding error in the log.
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

    internal static T Prepare<T>(T dockable) where T : IDockable
    {
        dockable.DockCapabilityOverrides ??= new DockCapabilityOverrides();
        if (dockable is IDock dock) dock.DockCapabilityPolicy ??= new DockCapabilityPolicy();
        return dockable;
    }

    /// <summary>Floating windows are <see cref="SessionDockWindow"/>s (they carry cMUD's per-window Transparency).</summary>
    public override IDockWindow CreateDockWindow() => new SessionDockWindow();

    /// <summary>The ▾ menu's Transparency › 0 %…50 % (the parameter is the tool); set by <see cref="SessionLayout"/>.</summary>
    public TransparencyCommands? Transparency { get; set; }

    public override IDockWindow? CreateWindowFrom(IDockable dockable)
    {
        var window = base.CreateWindowFrom(dockable);
        if (window is not null) window.Title = WindowTitle?.Invoke(dockable) ?? dockable.Title;
        return window;
    }
}

/// <summary>
/// A floating window of a session's layout: Dock's window with cMUD's Transparency (each window's system menu), kept
/// with its bounds in the saved layout (<see cref="WindowBounds.Opacity"/>) and applied by its host window.
/// </summary>
public sealed class SessionDockWindow : Dock.Model.Mvvm.Core.DockWindow
{
    private double _opacity = 1;

    /// <summary>How opaque the window is, 0.2–1 (1: opaque).</summary>
    public double Opacity
    {
        get => _opacity;
        set
        {
            value = double.IsFinite(value) ? Math.Clamp(value, 0.2, 1) : 1;
            if (Math.Abs(_opacity - value) < 0.0001) return;
            _opacity = value;
            OnPropertyChanged(nameof(Opacity));
        }
    }
}

/// <summary>
/// The tool header ▾ menu's Transparency submenu: one command per step (how transparent, in percent), each taking the
/// tool as its parameter (bound by <c>Styles/Dock.axaml</c>).
/// </summary>
public sealed class TransparencyCommands(Action<IDockable, int> set)
{
    private System.Windows.Input.ICommand Step(int percent) =>
        new CommunityToolkit.Mvvm.Input.RelayCommand<IDockable?>(d =>
        {
            if (d is not null) set(d, percent);
        });

    public System.Windows.Input.ICommand Opaque => _opaque ??= Step(0);
    public System.Windows.Input.ICommand Ten => _ten ??= Step(10);
    public System.Windows.Input.ICommand Twenty => _twenty ??= Step(20);
    public System.Windows.Input.ICommand Thirty => _thirty ??= Step(30);
    public System.Windows.Input.ICommand Forty => _forty ??= Step(40);
    public System.Windows.Input.ICommand Fifty => _fifty ??= Step(50);

    private System.Windows.Input.ICommand? _opaque, _ten, _twenty, _thirty, _forty, _fifty;
}

/// <summary>A floating window's host that can come to the front without taking the keyboard (AutoFront).</summary>
public interface IRaisableWindow
{
    void RaiseWithoutFocus();
}
