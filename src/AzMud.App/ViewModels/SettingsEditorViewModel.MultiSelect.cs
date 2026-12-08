namespace AzMud.App.ViewModels;

/// <summary>
/// Several rows selected in the tree at once (⌘/Ctrl-click toggles a row, Shift-click selects a range). The form on the
/// right keeps showing <see cref="Selected"/>, the row last clicked; Delete, Copy to / Move to and dragging work on all
/// the selected rows, and a class selected together with settings inside it counts as the class alone. Each of them is
/// one Undo step.
/// </summary>
public sealed partial class SettingsEditorViewModel
{
    private List<SettingNodeViewModel> _selectedNodes = [];

    /// <summary>The tree's selected rows (the view reports them); <see cref="Selected"/> is one of them when there are several.</summary>
    public void SetSelectedNodes(IEnumerable<SettingNodeViewModel> nodes) => _selectedNodes = nodes.ToList();

    /// <summary>
    /// What the multi-row commands work on: the selected rows when there are several (the settings of a selected class
    /// are not listed again; tree order), else just <see cref="Selected"/>.
    /// </summary>
    public IReadOnlyList<SettingNodeViewModel> EffectiveSelection()
    {
        if (Selected is not { } lead) return [];
        if (_selectedNodes.Count < 2 || !_selectedNodes.Contains(lead)) return [lead];
        var top = TopMost(_selectedNodes);
        return top.Count > 0 ? top : [lead];
    }

    /// <summary>
    /// <paramref name="picked"/> that are still in the tree and are not inside another one of them, in tree order.
    /// </summary>
    private List<SettingNodeViewModel> TopMost(IEnumerable<SettingNodeViewModel> picked)
    {
        var chosen = new HashSet<SettingNodeViewModel>(ReferenceEqualityComparer.Instance);
        foreach (var node in picked)
            if (ReferenceEquals(NodeOf(node.Model), node)) chosen.Add(node);
        var result = new List<SettingNodeViewModel>();
        foreach (var node in Walk(Nodes))
        {
            if (!chosen.Contains(node)) continue;
            var inside = false;
            for (var p = node.Parent; p is not null && !inside; p = p.Parent) inside = chosen.Contains(p);
            if (!inside) result.Add(node);
        }
        return result;
    }

    /// <summary>Delete with several rows selected: asked once, removed together (one Undo step) when you save.</summary>
    private async Task DeleteMany(IReadOnlyList<SettingNodeViewModel> nodes)
    {
        if (Ask is not null)
        {
            var inside = nodes.Sum(n => n.Children is { Count: > 0 } c ? Walk(c).Count() : 0);
            var more = inside > 0 ? $" and the {inside} settings inside them" : "";
            var answer = await Ask($"Delete the {nodes.Count} selected settings{more}? They are removed when you save.", ["Delete", "Cancel"]);
            if (answer != 0) return;
        }
        using (UndoGroup("Delete"))
            foreach (var node in nodes)
                if (ReferenceEquals(NodeOf(node.Model), node)) DeleteNode(node);
        _selectedNodes = [];
        StatusText = $"Deleted {nodes.Count} settings: removed when you save.";
    }

    /// <summary>
    /// Copy to / Move to for several settings: each goes to the end of <paramref name="destination"/>, in tree order, as
    /// one Undo step. Settings already there, or a class that cannot go into itself, are left out. False when nothing changed.
    /// </summary>
    public bool SendManyTo(IReadOnlyList<SettingNodeViewModel> nodes, DestinationViewModel destination, bool move)
    {
        var target = destination.Target;
        var todo = TopMost(nodes);
        if (move) todo.RemoveAll(n => ReferenceEquals(n.Parent, target) || !CanMoveInto(n, target));
        if (todo.Count == 0)
        {
            StatusText = move ? $"Nothing to move: they are in {destination.Label} already, or cannot go there." : "Nothing to copy.";
            return false;
        }
        SettingNodeViewModel last = todo[^1];
        using (UndoGroup(move ? "Move" : "Copy"))
            foreach (var node in todo)
                last = move ? MoveAndReturn(node, target) : CopyTo(node, target);
        if (target is null) RefreshPackages();
        SelectItem(last.Model);
        NotifySelectionCommands();
        StatusText = $"{(move ? "Moved" : "Copied")} {todo.Count} settings to {destination.Label}: not saved yet.";
        return true;
    }

    private SettingNodeViewModel MoveAndReturn(SettingNodeViewModel node, ClassNodeViewModel? target)
    {
        MoveTo(node, target);
        return node;
    }

    /// <summary>A class cannot be moved into itself or into a class inside it.</summary>
    private static bool CanMoveInto(SettingNodeViewModel node, ClassNodeViewModel? target)
    {
        for (var t = target; t is not null; t = t.Parent)
            if (ReferenceEquals(t, node)) return false;
        return true;
    }

    /// <summary>
    /// A drop in the tree: <paramref name="dragged"/> moved (or, with <paramref name="copy"/>, copied) onto
    /// <paramref name="target"/>. Onto a class they go to its end; onto another setting, after it, in the order they have
    /// in the tree; onto nothing, to the top level. Several rows are one Undo step.
    /// </summary>
    public void DropNodes(IReadOnlyList<SettingNodeViewModel> dragged, SettingNodeViewModel? target, bool copy)
    {
        var nodes = TopMost(dragged);
        if (nodes.Count == 0 || (target is not null && nodes.Any(n => ReferenceEquals(n, target)))) return;
        var into = target as ClassNodeViewModel ?? target?.Parent;
        var after = target is not null && target is not ClassNodeViewModel ? target : null;
        if (nodes.Count == 1)
        {
            Place(nodes[0], into, after, copy);
            return;
        }
        using (UndoGroup(copy ? "Copy" : "Move"))
            foreach (var node in nodes)
                after = Place(node, into, after, copy);
        StatusText = $"{(copy ? "Copied" : "Moved")} {nodes.Count} settings: not saved yet.";
    }

    /// <summary>Puts one dropped node at the end of <paramref name="into"/>, or after <paramref name="after"/>; the node now at that place.</summary>
    private SettingNodeViewModel? Place(SettingNodeViewModel node, ClassNodeViewModel? into, SettingNodeViewModel? after, bool copy)
    {
        var list = into?.Children ?? Nodes;
        int? index = null;
        if (after is not null)
        {
            var at = list.IndexOf(after) + 1;
            // Taking the node out of this list first shifts the places after it up by one.
            var from = list.IndexOf(node);
            if (!copy && ReferenceEquals(node.Parent, into) && from >= 0 && from < at) at--;
            index = at;
        }
        if (copy) return CopyTo(node, into, index);
        return MoveTo(node, into, index) ? node : after;
    }
}
