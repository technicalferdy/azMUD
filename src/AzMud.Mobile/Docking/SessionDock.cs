using AzMud.App.Docking;
using Dock.Model.Controls;
using Dock.Model.Core;

namespace AzMud.Mobile.Docking;

/// <summary>
/// A session's dock layout on the iPad: the output in the centre, the panes (gauges, named windows, the package editor)
/// docked around it, dragged between docks, tabbed together, resized and closed, as in the desktop app. The layout is
/// saved in the desktop's format (<see cref="LayoutState"/>); a session folder brought over from the desktop starts from
/// its <c>layout.json</c>, with the desktop's floating windows docked on the right and panes the iPad lacks left out.
/// </summary>
/// <remarks>The UI thread only.</remarks>
public sealed class SessionDock
{
    public const string MainId = "main";
    public const string CenterId = "center";
    public const string DocumentsId = "documents";
    public const string RightId = "dock.right";
    public const string BottomId = "dock.bottom";

    private readonly Dictionary<string, Pane> _panes = new(StringComparer.Ordinal);

    public SessionDock(OutputPane output)
    {
        Output = output;
        Root = BuildDefault();
        // After Dock moves a pane (a drag and drop is a remove and an add), the splits it made are tidied once it is done.
        Factory.DockableAdded += (_, _) => QueueTidy();
        Factory.DockableRemoved += (_, _) => QueueTidy();
    }

    private bool _tidyQueued;

    private void QueueTidy()
    {
        if (_tidyQueued) return;
        _tidyQueued = true;
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            _tidyQueued = false;
            Tidy();
        }, Avalonia.Threading.DispatcherPriority.Background);
    }

    /// <summary>
    /// Makes every split resizable: each part gets a share of it (a part without one, the output's typically, leaves the
    /// splitters beside it with nothing to change, so they cannot be dragged), the shares add up to the whole, and
    /// there is exactly one splitter between neighbours and none at the ends.
    /// </summary>
    public void Tidy() => Tidy(Root);

    private void Tidy(IDock dock)
    {
        if (dock is IProportionalDock split && split.VisibleDockables is { } list)
        {
            // Splitters: none at the ends, none doubled, one between any two parts.
            for (var i = list.Count - 1; i >= 0; i--)
            {
                var isSplitter = list[i] is IProportionalDockSplitter;
                var atEnd = i == 0 || i == list.Count - 1;
                if (isSplitter && (atEnd || list[i - 1] is IProportionalDockSplitter)) list.RemoveAt(i);
            }
            for (var i = list.Count - 1; i > 0; i--)
                if (list[i] is not IProportionalDockSplitter && list[i - 1] is not IProportionalDockSplitter)
                    Factory.InsertDockable(split, Factory.CreateProportionalDockSplitter(), i);

            var parts = list.Where(d => d is not IProportionalDockSplitter).ToList();
            static bool HasShare(IDockable d) => double.IsFinite(d.Proportion) && d.Proportion > 0;
            var given = parts.Where(HasShare).Sum(d => d.Proportion);
            var open = parts.Where(d => !HasShare(d)).ToList();
            if (open.Count > 0)
            {
                var share = Math.Max(0.15, (1 - given) / open.Count);
                foreach (var part in open) part.Proportion = share;
            }
            var total = parts.Sum(d => d.Proportion);
            if (total > 0 && Math.Abs(total - 1) > 0.001)
                foreach (var part in parts) part.Proportion /= total;
        }
        foreach (var child in dock.VisibleDockables?.ToList() ?? [])
            if (child is IDock sub) Tidy(sub);
    }

    public PaneDockFactory Factory { get; } = new();

    public OutputPane Output { get; }

    /// <summary>The layout shown by the session's DockControl; replaced by <see cref="Restore"/>.</summary>
    public IRootDock Root { get; private set; }

    /// <summary>Raised after <see cref="Root"/> is replaced.</summary>
    public event Action? RootChanged;

    /// <summary>Every pane the session has (shown or closed), in the order they were made.</summary>
    public IEnumerable<Pane> Panes => _panes.Values;

    /// <summary>Makes a pane known (it is shown with <see cref="Show"/>, or placed by a restored layout).</summary>
    public void Register(Pane pane) => _panes[pane.Id] = pane;

    public Pane? Find(string id) => _panes.GetValueOrDefault(id);

    public bool IsShown(Pane pane) => Dockables(Root).Contains(pane);

    /// <summary>
    /// The panes in the layout, in its order (tabs included), each with whether its dock runs along the top: the phone
    /// shows those pinned above its pages (PhoneDeck) and the rest as pages.
    /// </summary>
    public IEnumerable<(Pane Pane, bool Top)> ShownPanes() =>
        Dockables(Root).OfType<Pane>().Select(pane => (pane, pane.Owner is IToolDock { Alignment: Alignment.Top }));

    /// <summary>Shows a pane (in its home dock when it is not in the layout) and selects its tab.</summary>
    public void Show(Pane pane, string home = RightId)
    {
        if (!IsShown(pane))
        {
            var dock = FindDock(home) as IDock ?? CreateHomeDock(home);
            Factory.AddDockable(dock, pane);
            Tidy();
        }
        Factory.SetActiveDockable(pane);
        if (pane.Owner is IDock owner) Factory.SetFocusedDockable(owner, pane);
    }

    /// <summary>Takes a pane out of the layout (its view and contents are kept; the Windows menu shows it again).</summary>
    public void Hide(Pane pane)
    {
        if (IsShown(pane)) Factory.RemoveDockable(pane, true);
    }

    // ------------------------------------------------------------------ building

    private IRootDock NewRoot()
    {
        var root = Factory.CreateRootDock();
        root.Id = "root";
        root.Title = "root";
        root.IsCollapsable = false;
        root.VisibleDockables = Factory.CreateList<IDockable>();
        root.Windows = Factory.CreateList<IDockWindow>();
        return root;
    }

    private IDocumentDock NewDocuments()
    {
        var documents = Factory.CreateDocumentDock();
        documents.Id = DocumentsId;
        documents.Title = "Documents";
        documents.IsCollapsable = false;
        documents.CanCreateDocument = false;
        documents.CanCloseLastDockable = false;
        documents.VisibleDockables = Factory.CreateList<IDockable>();
        documents.VisibleDockables.Add(Output);
        documents.ActiveDockable = Output;
        documents.Factory = Factory;
        return documents;
    }

    private IProportionalDock NewSplit(string id, Orientation orientation)
    {
        var split = Factory.CreateProportionalDock();
        split.Id = id;
        split.Title = id;
        split.Orientation = orientation;
        split.VisibleDockables = Factory.CreateList<IDockable>();
        split.Factory = Factory;
        return split;
    }

    private IToolDock NewToolDock(string? id, Alignment alignment)
    {
        var dock = Factory.CreateToolDock();
        dock.Id = id ?? "";
        dock.Title = id ?? "";
        dock.Alignment = alignment;
        dock.VisibleDockables = Factory.CreateList<IDockable>();
        dock.IsCollapsable = true;
        dock.Factory = Factory;
        switch (id)
        {
            case RightId:
                dock.Proportion = 0.34;
                break;
            case BottomId:
                dock.Proportion = 0.18;
                break;
        }
        return dock;
    }

    /// <summary>Output alone; the panes are added to their home docks as they appear.</summary>
    private IRootDock BuildDefault()
    {
        var root = NewRoot();
        var main = NewSplit(MainId, Orientation.Horizontal);
        main.VisibleDockables!.Add(NewDocuments());
        root.VisibleDockables!.Add(main);
        root.ActiveDockable = main;
        root.DefaultDockable = main;
        Factory.InitLayout(root);
        return root;
    }

    /// <summary>
    /// Replaces the layout with a saved one. Panes it names are placed if they are registered already; the floating
    /// windows of a desktop layout go to the right-hand dock. False when nothing usable was in it.
    /// </summary>
    public bool Restore(LayoutState state)
    {
        if (state.Root is null) return false;
        var used = new HashSet<Pane>();
        var content = BuildNode(state.Root, used);
        if (content is null) return false;
        var root = NewRoot();
        root.VisibleDockables!.Add(content);
        root.ActiveDockable = content;
        root.DefaultDockable = content;
        Root = root;
        if (FindDock(DocumentsId) is null)
        {
            // A layout without the output (should not happen): put the output beside everything.
            var documents = NewDocuments();
            var wrapper = NewSplit(MainId, Orientation.Horizontal);
            wrapper.VisibleDockables!.Add(documents);
            wrapper.VisibleDockables.Add(Factory.CreateProportionalDockSplitter());
            wrapper.VisibleDockables.Add(content);
            root.VisibleDockables[0] = wrapper;
            root.ActiveDockable = root.DefaultDockable = wrapper;
        }
        Factory.InitLayout(root);
        Tidy(root);
        // The desktop's floating windows: docked on the right.
        foreach (var window in state.Windows)
            foreach (var item in Items(window.Root))
                if (PaneFor(item) is { } pane && used.Add(pane))
                    Show(pane);
        RootChanged?.Invoke();
        return true;
    }

    private static IEnumerable<LayoutItem> Items(LayoutNode? node)
    {
        if (node is null) yield break;
        foreach (var item in node.Items ?? []) yield return item;
        foreach (var child in node.Children ?? [])
            foreach (var item in Items(child)) yield return item;
    }

    /// <summary>
    /// Makes the pane for a saved item that is not registered yet (a named window that has had no text yet this time), or
    /// null for a pane the iPad does not have.
    /// </summary>
    public Func<LayoutItem, Pane?>? Resolve { get; set; }

    /// <summary>The pane for a saved item: one of this session's, by id (the gauges answer for any desktop bar or strip).</summary>
    private Pane? PaneFor(LayoutItem item)
    {
        if (Find(item.Id) is { } pane) return pane;
        if (PaneIds.IsGauges(item.Id)) return Find(PaneIds.Gauges);
        if (Resolve?.Invoke(item) is not { } made) return null;
        Register(made);
        return made;
    }

    private IDock? BuildNode(LayoutNode node, HashSet<Pane> used)
    {
        switch (node.Type)
        {
            case LayoutNode.SplitType:
            {
                var children = (node.Children ?? []).Select(c => BuildNode(c, used)).OfType<IDock>().ToList();
                if (children.Count == 0) return null;
                if (children.Count == 1)
                {
                    children[0].Proportion = node.Proportion ?? double.NaN;
                    return children[0];
                }
                var split = NewSplit(node.Id ?? "", node.Orientation == "vertical" ? Orientation.Vertical : Orientation.Horizontal);
                split.Proportion = node.Proportion ?? double.NaN;
                for (var i = 0; i < children.Count; i++)
                {
                    if (i > 0) split.VisibleDockables!.Add(Factory.CreateProportionalDockSplitter());
                    split.VisibleDockables!.Add(children[i]);
                }
                split.ActiveDockable = children[0];
                return split;
            }
            case LayoutNode.DocumentsType:
            {
                var documents = NewDocuments();
                documents.Proportion = node.Proportion ?? double.NaN;
                foreach (var item in node.Items ?? [])
                    if (PaneFor(item) is { } pane && used.Add(pane)) documents.VisibleDockables!.Add(pane);
                documents.ActiveDockable = documents.VisibleDockables!.FirstOrDefault(d => d.Id == node.Active) ?? Output;
                return documents;
            }
            default:
            {
                var dock = NewToolDock(node.Id, ParseAlignment(node.Alignment));
                if (node.Proportion is { } proportion) dock.Proportion = proportion;
                foreach (var item in node.Items ?? [])
                    if (PaneFor(item) is { } pane && used.Add(pane)) dock.VisibleDockables!.Add(pane);
                if (dock.VisibleDockables!.Count == 0) return null;
                dock.ActiveDockable = dock.VisibleDockables.FirstOrDefault(d => d.Id == node.Active) ?? dock.VisibleDockables[0];
                return dock;
            }
        }
    }

    private static Alignment ParseAlignment(string? value) => value?.ToLowerInvariant() switch
    {
        "left" => Alignment.Left,
        "right" => Alignment.Right,
        "top" => Alignment.Top,
        _ => Alignment.Bottom,
    };

    // ------------------------------------------------------------------ home docks

    private IDock CreateHomeDock(string id)
    {
        var dock = NewToolDock(id, id == BottomId ? Alignment.Bottom : Alignment.Right);
        if (id == BottomId) InsertBelowOutput(dock);
        else InsertBesideMain(dock);
        return dock;
    }

    /// <summary>Right of everything: the top split becomes (or already is) side by side.</summary>
    private void InsertBesideMain(IToolDock dock)
    {
        var rootList = Root.VisibleDockables ??= Factory.CreateList<IDockable>();
        var top = rootList.OfType<IDock>().FirstOrDefault();
        if (top is IProportionalDock { Orientation: Orientation.Horizontal } main)
        {
            InsertChild(main, dock, main.VisibleDockables?.Count ?? 0);
            return;
        }
        var wrapper = NewSplit(MainId, Orientation.Horizontal);
        ReplaceChild(Root, top, wrapper);
        if (top is not null) Factory.AddDockable(wrapper, top);
        InsertChild(wrapper, dock, wrapper.VisibleDockables!.Count);
    }

    /// <summary>Below the output, in the column the output is in.</summary>
    private void InsertBelowOutput(IToolDock dock)
    {
        if (FindDock(DocumentsId) is not IDocumentDock documents)
        {
            InsertBesideMain(dock);
            return;
        }
        if (documents.Owner is not IProportionalDock { Orientation: Orientation.Vertical } column)
        {
            column = NewSplit(CenterId, Orientation.Vertical);
            column.Proportion = documents.Proportion;
            documents.Proportion = double.NaN;
            ReplaceChild(documents.Owner as IDock ?? Root, documents, column);
            Factory.AddDockable(column, documents);
        }
        InsertChild(column, dock, column.VisibleDockables!.IndexOf(documents) + 1);
    }

    private void InsertChild(IProportionalDock split, IDock dock, int index)
    {
        var list = split.VisibleDockables ??= Factory.CreateList<IDockable>();
        index = Math.Clamp(index, 0, list.Count);
        if (double.IsFinite(dock.Proportion) && dock.Proportion is > 0 and < 1)
            foreach (var sibling in list)
                if (sibling is not IProportionalDockSplitter && double.IsFinite(sibling.Proportion))
                    sibling.Proportion *= 1 - dock.Proportion;
        if (list.Count == 0)
        {
            Factory.AddDockable(split, dock);
            return;
        }
        if (index >= list.Count)
        {
            Factory.InsertDockable(split, Factory.CreateProportionalDockSplitter(), list.Count);
            Factory.InsertDockable(split, dock, list.Count);
        }
        else if (index == 0 || list[index - 1] is IProportionalDockSplitter)
        {
            Factory.InsertDockable(split, dock, index);
            Factory.InsertDockable(split, Factory.CreateProportionalDockSplitter(), index + 1);
        }
        else
        {
            Factory.InsertDockable(split, Factory.CreateProportionalDockSplitter(), index);
            Factory.InsertDockable(split, dock, index + 1);
        }
    }

    private void ReplaceChild(IDock parent, IDockable? old, IDock replacement)
    {
        var list = parent.VisibleDockables ??= Factory.CreateList<IDockable>();
        var index = old is null ? -1 : list.IndexOf(old);
        if (index >= 0) list[index] = replacement;
        else list.Add(replacement);
        replacement.Owner = parent;
        replacement.Factory = Factory;
        if (ReferenceEquals(parent.ActiveDockable, old) || parent.ActiveDockable is null) parent.ActiveDockable = replacement;
        if (ReferenceEquals(parent.DefaultDockable, old)) parent.DefaultDockable = replacement;
    }

    private IDockable? FindDock(string id) => Dockables(Root).FirstOrDefault(d => d is IDock && d.Id == id);

    private static IEnumerable<IDockable> Dockables(IDock dock)
    {
        foreach (var child in dock.VisibleDockables ?? [])
        {
            yield return child;
            if (child is IDock sub)
                foreach (var d in Dockables(sub)) yield return d;
        }
    }

    // ------------------------------------------------------------------ saving

    /// <summary>The layout in the desktop's format (no floating windows; closed panes are simply absent).</summary>
    public LayoutState Capture() => new() { Root = Root.VisibleDockables?.FirstOrDefault() is { } top ? CaptureNode(top) : null };

    private static LayoutNode? CaptureNode(IDockable dockable)
    {
        double? Share(IDockable d) => double.IsFinite(d.Proportion) ? Math.Round(d.Proportion, 4) : null;
        switch (dockable)
        {
            case IProportionalDock split:
            {
                var children = (split.VisibleDockables ?? []).Where(d => d is not IProportionalDockSplitter)
                    .Select(CaptureNode).OfType<LayoutNode>().ToList();
                if (children.Count == 0) return null;
                return new LayoutNode
                {
                    Type = LayoutNode.SplitType,
                    Id = string.IsNullOrEmpty(split.Id) ? null : split.Id,
                    Orientation = split.Orientation == Orientation.Vertical ? "vertical" : "horizontal",
                    Proportion = Share(split),
                    Children = children,
                };
            }
            case IDocumentDock documents:
                return new LayoutNode
                {
                    Type = LayoutNode.DocumentsType,
                    Id = DocumentsId,
                    Proportion = Share(documents),
                    Items = (documents.VisibleDockables ?? []).Where(d => d is OutputPane or Pane).Select(Item).ToList(),
                    Active = documents.ActiveDockable?.Id,
                };
            case IToolDock tools:
            {
                var items = (tools.VisibleDockables ?? []).OfType<Pane>().Select(Item).ToList();
                if (items.Count == 0) return null;
                return new LayoutNode
                {
                    Type = LayoutNode.ToolsType,
                    Id = string.IsNullOrEmpty(tools.Id) ? null : tools.Id,
                    Alignment = tools.Alignment.ToString().ToLowerInvariant(),
                    Proportion = Share(tools),
                    Items = items,
                    Active = tools.ActiveDockable?.Id,
                };
            }
            default:
                return null;
        }
    }

    private static LayoutItem Item(IDockable dockable) =>
        new() { Id = dockable.Id ?? "", Name = dockable is WindowPane window ? window.WindowName : null };
}
