using System.Collections.ObjectModel;
using AzMud.App.Services;
using AzMud.Core.Model;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AzMud.App.ViewModels;

/// <summary>What the settings editor needs from the app besides the profile (all optional).</summary>
public sealed class SettingsEditorOptions
{
    /// <summary>Recent lines from the MUD, newest last (the Pattern Wizard's Text drop-down).</summary>
    public Func<IReadOnlyList<string>>? RecentLines { get; init; }

    /// <summary>
    /// The session's trigger pattern compiler (the Pattern Wizard's and the Trigger Tester's, so they match as the
    /// session's triggers do, <c>@variables</c> included); null (or none) = a compiler without a session.
    /// </summary>
    public Func<AzMud.Core.Scripting.IPatternCompiler?>? PatternCompiler { get; init; }

    /// <summary>The "Hide wizard by default" preference.</summary>
    public Func<bool>? GetHideWizard { get; init; }

    public Action<bool>? SetHideWizard { get; init; }

    /// <summary>How the tree is sorted when the editor opens (the application's default: by name).</summary>
    public TreeSortOrder SortOrder { get; init; }

    /// <summary>Keeps the order chosen with View › Sort by Name, Sort by Priority.</summary>
    public Action<TreeSortOrder>? SaveSortOrder { get; init; }

    /// <summary>The shared package library folder (default <see cref="AppPaths.PackagesDirectory"/>).</summary>
    public string? PackageLibraryDirectory { get; init; }

    /// <summary>How often changes made outside the editor are shown (at most one refresh per setting per interval).</summary>
    public TimeSpan LiveRefreshInterval { get; init; } = TimeSpan.FromMilliseconds(50);

    /// <summary>Opens the command reference at a topic (F1 in the script editor).</summary>
    public Action<string?>? ShowHelp { get; init; }

    /// <summary>Searches the online cMUD help for a topic (Help › Getting Started, Package Editor).</summary>
    public Action<string?>? ShowOnlineHelp { get; init; }

    /// <summary>Runs a script in the session (Editor › Execute script).</summary>
    public Action<string, ScriptLanguage>? RunScript { get; init; }

    /// <summary>Opens the Syntax and Compatibility Report of the session (File › Compatibility Report).</summary>
    public Action? ShowScriptCheck { get; init; }

    /// <summary>The spell checker for Editor › Check spelling (default <see cref="AzMud.App.Spelling.SpellCheckers.Default"/>).</summary>
    public Func<AzMud.App.Spelling.ISpellChecker>? SpellChecker { get; init; }

    /// <summary>Saves the <c>SpellCheckEditor</c> preference (Editor › Auto spell checking).</summary>
    public Action<bool>? SaveSpellChecking { get; init; }

    /// <summary>How Editor › Reformat script lays scripts out (cMUD's <c>pp…</c> preferences); null: the defaults.</summary>
    public Func<AzMud.App.Scripting.ScriptFormatOptions>? FormatOptions { get; init; }

    /// <summary>cMUD's default packages (the <c>DefPackages</c> preference): hidden unless View › Show default packages.</summary>
    public Func<IReadOnlyList<string>>? DefaultPackages { get; init; }

    /// <summary>The Claude Code CLI (Ask Claude is shown while it is installed); null: never.</summary>
    public AzMud.App.Claude.ClaudeIntegration? Claude { get; init; }

    /// <summary>
    /// Ask Claude…: opens the session's Claude pane (beside the editor when it is closed) with a class path and the selected
    /// setting as context.
    /// </summary>
    public Action<string?, string?>? AskClaude { get; init; }
}

/// <summary>
/// The Package Editor (cMUD's settings editor) for a profile's settings tree: package tabs, a kind filter, search, the
/// tree and a panel per kind. Edits are drafts: nothing reaches the live settings until <see cref="Save"/> (⌘S), which
/// copies the drafts into the live settings, applies added, deleted and moved settings, calls
/// <paramref name="changed"/> (→ <c>IMudSession.NotifySettingsChanged</c>), persists the profile with
/// <paramref name="save"/> and writes edited loaded packages back to their files. <see cref="Revert"/> throws the drafts
/// away. Changes made outside the editor (scripts, the command line) are followed live (<see cref="QueueExternalChange"/>)
/// without touching unsaved edits.
/// </summary>
public sealed partial class SettingsEditorViewModel : ViewModelBase
{
    private readonly Action<SettingItem?> _changed;
    private readonly Action _save;
    private readonly Dictionary<SettingItem, SettingNodeViewModel> _map = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<SettingNodeViewModel> _modified = [];
    private readonly HashSet<SettingItem> _deleted = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<ClassFolder> _orderEdited = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<ClassFolder> _touchedPackages = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<SettingItem> _pending = new(ReferenceEqualityComparer.Instance);
    private readonly DispatcherTimer _refreshTimer;
    private bool _pendingFull;
    private bool _structureDirty;
    private bool _closing;

    public SettingsEditorViewModel(Profile profile, Action<SettingItem?> changed, Action save, SettingsEditorOptions? options = null)
    {
        Profile = profile;
        _changed = changed;
        _save = save;
        Packages.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasClassTabs));
        Options = options ?? new SettingsEditorOptions();
        Assistance = new AzMud.App.Scripting.ScriptAssistance(() => Profile, showHelp: Options.ShowHelp) { OpenSetting = OpenLink };
        EditorSettings = new AzMud.App.Controls.ScriptEditorSettings { SaveSpellChecking = Options.SaveSpellChecking };
        _refreshTimer = new DispatcherTimer(Options.LiveRefreshInterval, DispatcherPriority.Background, (_, _) => FlushExternalChanges());
        _refreshTimer.Stop();
        KindFilters = Enum.GetValues<SettingKind>().Select(k => new KindFilterViewModel(k, this)).ToList();
        Nodes = [];
        InitTreeRows();
        BuildTree();
        foreach (var n in Nodes.OfType<ClassNodeViewModel>()) n.IsExpanded = true;
        SortOrder = Options.SortOrder; // before the packages: the class selector lists its classes in this order
        RefreshPackages();
        SelectedPackage = Packages[0];
        Selected = FirstVisible();
        InitClaude();
    }

    public Profile Profile { get; }

    public SettingsEditorOptions Options { get; }

    /// <summary>
    /// The script editors' help (cMUD's code completion, code hints and F1): the commands, functions, the profile's
    /// variables and the script's locals; and the links from a script to the settings it names (<see cref="OpenLink"/>).
    /// </summary>
    public AzMud.App.Scripting.ScriptAssistance Assistance { get; }

    /// <summary>The Editor menu's switches for the window's script editors (highlighting, line numbers, word wrap...).</summary>
    public AzMud.App.Controls.ScriptEditorSettings EditorSettings { get; }

    /// <summary>The top level of the settings tree (the whole profile).</summary>
    public ObservableCollection<SettingNodeViewModel> Nodes { get; }

    public string Title => $"Package Editor — {Profile.Name}{(IsDirty ? " (unsaved)" : "")}";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(DeleteCommand), nameof(MoveUpCommand), nameof(MoveDownCommand))]
    public partial SettingNodeViewModel? Selected { get; set; }

    /// <summary>There are unsaved edits (drafts, or added, deleted or moved settings).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title), nameof(Summary))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand), nameof(RevertCommand))]
    public partial bool IsDirty { get; private set; }

    /// <summary>A message for the status bar (saved, errors).</summary>
    [ObservableProperty] public partial string StatusText { get; set; } = "";

    public string Summary
    {
        get
        {
            var all = Profile.Root.Descendants().ToList();
            var text = $"{all.Count(i => i.Kind != SettingKind.Class)} settings in {all.Count(i => i.Kind == SettingKind.Class)} classes";
            var changes = UnsavedCount;
            return changes > 0 ? text + $" · {changes} unsaved change{(changes == 1 ? "" : "s")}" : text;
        }
    }

    /// <summary>Settings with unsaved edits plus added, deleted and moved ones.</summary>
    public int UnsavedCount => _modified.Count + _deleted.Count + AllNodes().Count(n => (n.IsNew || n.IsMoved) && !n.IsModified)
                               + (_xmlEdited && Selected is { IsModified: false } ? 1 : 0);

    // ------------------------------------------------------------------ tree

    internal SettingNodeViewModel CreateNode(SettingItem item)
    {
        var node = SettingNodeViewModel.Create(item, this);
        _map[item] = node;
        return node;
    }

    private void BuildTree()
    {
        _map.Clear();
        _modified.Clear();
        Nodes.Clear();
        foreach (var child in Profile.Root.Children) Nodes.Add(CreateNode(child));
    }

    /// <summary>The node of a setting (live or added in the editor), or null.</summary>
    public SettingNodeViewModel? NodeOf(SettingItem item) => _map.GetValueOrDefault(item);

    /// <summary>Every node, depth first.</summary>
    public IEnumerable<SettingNodeViewModel> AllNodes() => Walk(Nodes);

    private static IEnumerable<SettingNodeViewModel> Walk(IEnumerable<SettingNodeViewModel> nodes)
    {
        foreach (var n in nodes)
        {
            yield return n;
            if (n.Children is { } c)
                foreach (var d in Walk(c)) yield return d;
        }
    }

    private ObservableCollection<SettingNodeViewModel> SiblingsOf(SettingNodeViewModel node) => node.Parent?.Children ?? Nodes;

    private ClassFolder FolderOf(ClassNodeViewModel? parent) => parent?.Folder ?? Profile.Root;

    /// <summary>
    /// Brings the tree up to date with the profile after changes made outside the editor (#ALIAS, #TRIGGER, #VAR, Lua,
    /// imports, #LOAD): adds, removes and reorders nodes, keeping existing nodes (and so selection, expansion and
    /// drafts). Settings added, deleted or moved in the editor stay as they are until Save or Revert.
    /// </summary>
    public void Sync()
    {
        SyncCount++;
        var seen = new HashSet<SettingItem>(ReferenceEqualityComparer.Instance);
        ReconcileFolder(Profile.Root, Nodes, null, seen);
        foreach (var (item, node) in _map.ToList())
            if (!seen.Contains(item))
            {
                _map.Remove(item);
                _modified.Remove(node);
            }
        RefreshPackages();
        ApplyFilter();
        UpdateDirty();
        OnPropertyChanged(nameof(Summary));
        if (Selected is { } selected && !seen.Contains(selected.Model)) Selected = FirstVisible();
        RefreshPanels();
    }

    private void ReconcileFolder(ClassFolder folder, ObservableCollection<SettingNodeViewModel> nodes, ClassNodeViewModel? parent, HashSet<SettingItem> seen)
    {
        var live = folder.Children;
        var edited = _orderEdited.Contains(folder);

        // Nodes whose setting left this class (deleted or moved outside the editor).
        for (var i = nodes.Count - 1; i >= 0; i--)
        {
            var n = nodes[i];
            if (n.IsNew || n.IsMoved || ReferenceEquals(n.Model.Parent, folder)) continue;
            if (n.Model.Parent is null && n.IsModified)
            {
                // Deleted outside while being edited: keep it; Save adds it again.
                n.MarkDeletedOutside();
                MarkStructure(folder);
                continue;
            }
            nodes.RemoveAt(i);
        }

        // Settings missing from the tree (added or moved outside the editor).
        var present = new HashSet<SettingNodeViewModel>(nodes);
        for (var i = 0; i < live.Count; i++)
        {
            var item = live[i];
            if (_deleted.Contains(item)) continue;
            if (_map.TryGetValue(item, out var node))
            {
                if (present.Contains(node) || node.IsMoved) continue;
                (node.Parent?.Children ?? Nodes).Remove(node);
            }
            else node = CreateNode(item);
            node.Parent = parent;
            var index = Math.Min(i, nodes.Count);
            if (edited && i > 0 && _map.TryGetValue(live[i - 1], out var previous) && nodes.IndexOf(previous) is var p && p >= 0) index = p + 1;
            nodes.Insert(index, node);
            present.Add(node);
        }

        // Order: follow the live order unless the editor reordered this class.
        if (!edited)
            for (var i = 0; i < live.Count && i < nodes.Count; i++)
            {
                if (!_map.TryGetValue(live[i], out var node)) continue;
                var at = nodes.IndexOf(node);
                if (at >= 0 && at != i) nodes.Move(at, i);
            }

        foreach (var n in nodes)
        {
            seen.Add(n.Model);
            n.RefreshFromModel();
            if (n is ClassNodeViewModel c) ReconcileFolder(c.Folder, c.Children, c, seen);
        }
        parent?.ChildrenChanged();
    }

    // ------------------------------------------------------------------ live changes

    /// <summary>Full reconciles since the editor opened (tests).</summary>
    internal int SyncCount { get; private set; }

    /// <summary>Single-setting refreshes since the editor opened (tests).</summary>
    internal int RefreshCount { get; private set; }

    /// <summary>
    /// A setting changed outside the editor (<c>ClientSession.SettingsChanged</c>): null = anything. Changes are
    /// coalesced and applied at most once per <see cref="SettingsEditorOptions.LiveRefreshInterval"/>: a changed setting
    /// refreshes only its node (a variable set by every prompt stays cheap); a new, deleted or moved setting, or null,
    /// reconciles the tree. With View › Auto Update off they wait for View › Refresh (or Save).
    /// </summary>
    public void QueueExternalChange(SettingItem? item)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => QueueExternalChange(item), DispatcherPriority.Background);
            return;
        }
        if (item is null) _pendingFull = true;
        else _pending.Add(item);
        if (AutoUpdate && !_refreshTimer.IsEnabled) _refreshTimer.Start();
    }

    /// <summary>Applies the queued outside changes now (the timer does this).</summary>
    internal void FlushExternalChanges()
    {
        _refreshTimer.Stop();
        var items = _pending.ToList();
        _pending.Clear();
        var full = _pendingFull;
        _pendingFull = false;
        if (!full)
            foreach (var item in items)
            {
                if (!_map.TryGetValue(item, out var node)) { full = true; break; }
                if (!node.IsNew && !node.IsMoved && !ReferenceEquals(item.Parent, FolderOf(node.Parent))) { full = true; break; }
            }
        if (full)
        {
            Sync();
            return;
        }
        var refilter = false;
        foreach (var item in items)
        {
            var node = _map[item];
            node.RefreshFromModel();
            RefreshCount++;
            if (IsFiltering) refilter = true;
            if (ReferenceEquals(node, Selected)) RefreshPanels();
        }
        if (refilter) ApplyFilter();
    }

    // ------------------------------------------------------------------ edits

    internal void OnItemEdited(SettingNodeViewModel node)
    {
        TouchPackage(node);
        if (IsFiltering) ApplyFilter();
        if (ReferenceEquals(node, Selected)) RefreshPanels();
    }

    internal void OnNodeModifiedChanged(SettingNodeViewModel node)
    {
        if (node.IsModified) _modified.Add(node);
        else _modified.Remove(node);
        UpdateDirty();
    }

    private void UpdateDirty()
    {
        IsDirty = _structureDirty || _modified.Count > 0 || _xmlEdited || _packageDrafts.Count > 0;
        OnPropertyChanged(nameof(Summary));
    }

    private void MarkStructure(ClassFolder folder)
    {
        _orderEdited.Add(folder);
        _structureDirty = true;
        UpdateDirty();
    }

    private void TouchPackage(SettingNodeViewModel node)
    {
        var top = node;
        while (top.Parent is not null) top = top.Parent;
        if (top is ClassNodeViewModel { IsLoadedPackage: true } c) _touchedPackages.Add(c.Folder);
    }

    [RelayCommand]
    public void Add(SettingKind kind)
    {
        var node = InsertNew(SettingFactory.New(kind));
        if (node is TriggerNodeViewModel && !HideWizard) SelectTab(EditorTab.Pattern);
        StatusText = $"New {node.KindName.ToLowerInvariant()}: not saved yet.";
    }

    /// <summary>
    /// Adds <paramref name="item"/> (not in the profile yet) to the tree as a new setting that joins the live settings on
    /// Save: after the selected setting, else at the end of the selected class (the class selector's, the package tab's),
    /// or at the top level with <paramref name="topLevel"/>. The new node is selected.
    /// </summary>
    internal SettingNodeViewModel InsertNew(SettingItem item, bool topLevel = false)
    {
        RecordStructure("New " + (item is ClassFolder { ObjectType: not ClassObjectType.Class } o ? o.ObjectType.ToString() : SettingNodeViewModel.KindNameFor(item.Kind)));
        var parentNode = topLevel ? null : Selected as ClassNodeViewModel ?? Selected?.Parent ?? CurrentClass ?? SelectedPackage?.Node;
        var siblings = parentNode?.Children ?? Nodes;
        // Insert after the selected leaf, else append to the class.
        var index = Selected is not null && Selected is not ClassNodeViewModel && Selected.Parent == parentNode
            ? siblings.IndexOf(Selected) + 1
            : siblings.Count;
        var node = CreateNode(item);
        node.IsNew = true;
        node.Parent = parentNode;
        siblings.Insert(index, node);
        MarkStructure(FolderOf(parentNode));
        TouchPackage(node);
        if (parentNode is not null)
        {
            parentNode.IsExpanded = true;
            parentNode.ChildrenChanged();
        }
        if (IsFiltering) ClearFilters();
        else ApplyFilter();
        Selected = node;
        return node;
    }

    private bool HasSelection() => Selected is not null;

    /// <summary>Deletes the selected setting (after asking); the live setting goes on Save.</summary>
    [RelayCommand(CanExecute = nameof(HasSelection))]
    private async Task Delete()
    {
        if (Selected is not { } node) return;
        if (EffectiveSelection() is { Count: > 1 } several)
        {
            await DeleteMany(several);
            return;
        }
        if (Ask is not null)
        {
            var inside = node.Children is { Count: > 0 } c ? $" and the {Walk(c).Count()} settings in it" : "";
            var answer = await Ask($"Delete the {node.KindName.ToLowerInvariant()} “{node.Label}”{inside}? It is removed when you save.", ["Delete", "Cancel"]);
            if (answer != 0) return;
        }
        DeleteNode(node);
    }

    /// <summary>Deletes a node without asking (the Delete command asks first).</summary>
    public void DeleteNode(SettingNodeViewModel node)
    {
        RecordStructure("Delete");
        var siblings = SiblingsOf(node);
        var index = siblings.IndexOf(node);
        TouchPackage(node);
        siblings.Remove(node);
        foreach (var n in Walk([node]))
        {
            _map.Remove(n.Model);
            _modified.Remove(n);
        }
        if (!node.IsNew) _deleted.Add(node.Model);
        MarkStructure(FolderOf(node.Parent));
        node.Parent?.ChildrenChanged();
        // A class opened in a tab of its own (the tree menu's Open in new tab) loses its tab.
        var gone = Walk([node]).ToHashSet();
        if (_openedClasses.RemoveAll(gone.Contains) > 0) RefreshPackages();
        Selected = siblings.Count > 0 ? siblings[Math.Min(index, siblings.Count - 1)] : node.Parent;
        ApplyFilter();
    }

    private bool CanMoveUp() => Selected is { } n && SiblingsOf(n).IndexOf(n) > 0;
    private bool CanMoveDown() => Selected is { } n && SiblingsOf(n) is var s && s.IndexOf(n) < s.Count - 1;

    [RelayCommand(CanExecute = nameof(CanMoveUp))]
    private void MoveUp() => Move(-1);

    [RelayCommand(CanExecute = nameof(CanMoveDown))]
    private void MoveDown() => Move(+1);

    private void Move(int delta)
    {
        if (Selected is not { } node) return;
        var siblings = SiblingsOf(node);
        var index = siblings.IndexOf(node);
        var target = index + delta;
        if (target < 0 || target >= siblings.Count) return;
        RecordStructure("Move");
        siblings.Move(index, target);
        MarkStructure(FolderOf(node.Parent));
        TouchPackage(node);
        Selected = node;
        MoveUpCommand.NotifyCanExecuteChanged();
        MoveDownCommand.NotifyCanExecuteChanged();
    }

    /// <summary>
    /// Moves <paramref name="node"/> into <paramref name="target"/> (null = the top level) at <paramref name="index"/>
    /// (null = the end): drag and drop. False when that is not possible (a class into itself).
    /// </summary>
    public bool MoveTo(SettingNodeViewModel node, ClassNodeViewModel? target, int? index = null)
    {
        for (var t = target; t is not null; t = t.Parent)
            if (ReferenceEquals(t, node)) return false;
        RecordStructure("Move");
        var from = SiblingsOf(node);
        var to = target?.Children ?? Nodes;
        var oldParent = node.Parent;
        TouchPackage(node);
        from.Remove(node);
        var at = Math.Clamp(index ?? to.Count, 0, to.Count);
        to.Insert(at, node);
        node.Parent = target;
        if (!ReferenceEquals(oldParent, target) && !node.IsNew) node.IsMoved = true;
        MarkStructure(FolderOf(oldParent));
        MarkStructure(FolderOf(target));
        TouchPackage(node);
        oldParent?.ChildrenChanged();
        target?.ChildrenChanged();
        if (target is not null) target.IsExpanded = true;
        foreach (var n in Walk([node]))
        {
            n.RefreshGreyed();
            n.NotifyClassPath();
        }
        Selected = node;
        ApplyFilter();
        return true;
    }

    /// <summary>
    /// Copies <paramref name="node"/> into <paramref name="target"/> (null = the top level) at <paramref name="index"/>
    /// (null = the end): drag and drop with Shift (or ⌥) held. The copy is a new setting, as edited (a class with its
    /// contents), selected; it joins the live settings on Save.
    /// </summary>
    public SettingNodeViewModel CopyTo(SettingNodeViewModel node, ClassNodeViewModel? target, int? index = null)
    {
        RecordStructure("Copy");
        var item = CopyOf(node);
        if (target is null && item is ClassFolder module && PackageExport.IsLoadedPackage(module))
        {
            // A copy of a loaded package is the session's own module, not a second copy of the package file.
            module.SetExtension(PackageLoader.PackageExtension, null);
            module.SetExtension(PackageLoader.OwnModuleExtension, null);
            module.Transient = false;
        }
        var to = target?.Children ?? Nodes;
        var copy = CreateNode(item);
        copy.IsNew = true;
        copy.Parent = target;
        to.Insert(Math.Clamp(index ?? to.Count, 0, to.Count), copy);
        MarkStructure(FolderOf(target));
        TouchPackage(copy);
        if (target is not null)
        {
            target.IsExpanded = true;
            target.ChildrenChanged();
        }
        if (target is null) RefreshPackages();
        ApplyFilter();
        Selected = copy;
        StatusText = $"Copied {node.Label}: not saved yet.";
        return copy;
    }

    /// <summary>A new setting like <paramref name="node"/> as edited: its draft, and for a class its contents in the tree.</summary>
    private static SettingItem CopyOf(SettingNodeViewModel node)
    {
        if (node is not ClassNodeViewModel c) return node.Current.Clone();
        var folder = new ClassFolder();
        folder.CopyFrom(c.Current); // the class's own properties; the contents come from the tree (drafts, added, deleted)
        foreach (var child in c.Children) folder.Add(CopyOf(child));
        return folder;
    }

    // ------------------------------------------------------------------ save / revert

    private bool CanSave() => IsDirty;

    /// <summary>Applies every unsaved edit to the live settings, notifies the session and persists the profile.</summary>
    [RelayCommand(CanExecute = nameof(CanSave))]
    public void Save() => TrySave();

    /// <summary>
    /// <see cref="Save"/>. False when nothing was saved: the XML tab's edits are not a setting of the selected one's kind
    /// (the status bar says why; everything stays unsaved).
    /// </summary>
    public bool TrySave()
    {
        if (!ApplyPendingXml()) return false;
        if (!IsDirty)
        {
            _save();
            ClearUndo();
            return true;
        }
        Sync(); // merge anything the scripts changed meanwhile first
        var committed = new List<SettingItem>();
        foreach (var node in _modified.ToList())
            if (node.Commit()) committed.Add(node.Model);
        var structure = _structureDirty;
        if (structure) ApplyStructure();

        foreach (var n in AllNodes())
        {
            n.IsNew = false;
            n.IsMoved = false;
        }
        _modified.Clear();
        _deleted.Clear();
        _orderEdited.Clear();
        _structureDirty = false;

        if (structure) _changed(null);
        else foreach (var item in committed) _changed(item);
        CommitPackageMetadata(); // the package properties: the session's are saved with it, a package's with its file
        _save();

        // Edited packages go back to their files, each backed up before its first overwrite (PackageExport.BackUp).
        var failures = new List<string>();
        var backups = new List<string>();
        foreach (var module in _touchedPackages)
        {
            if (module.Parent is null || module.GetExtension(PackageLoader.PackageExtension) is null) continue;
            try
            {
                if (PackageExport.SaveModule(module, Library, Profile).Backup is { } backup) backups.Add(Path.GetFileName(backup));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or Microsoft.Data.Sqlite.SqliteException)
            {
                failures.Add($"{module.Name}: {ex.Message}");
            }
        }
        var packages = _touchedPackages.Count(m => m.Parent is not null && m.GetExtension(PackageLoader.PackageExtension) is not null);
        _touchedPackages.Clear();
        UpdateDirty();
        foreach (var n in AllNodes()) n.RefreshFromModel();
        ClearUndo(); // Undo works on unsaved edits: what was saved stays saved
        StatusText = failures.Count > 0
            ? "Saved, but a package could not be written: " + string.Join("; ", failures)
            : "Saved." + (packages > 0 ? $" {packages} shared package{(packages == 1 ? "" : "s")} written back to {(packages == 1 ? "its file" : "their files")}" : "")
              + (backups.Count > 0 ? $" (the original kept as {string.Join(", ", backups)})." : packages > 0 ? "." : "");
        RefreshPanels();
        return true;
    }

    private void ApplyStructure()
    {
        foreach (var item in _deleted) item.Parent?.Remove(item);
        ApplyFolder(Profile.Root, Nodes);
        CleanFolder(Profile.Root, Nodes);
    }

    private static void ApplyFolder(ClassFolder folder, IList<SettingNodeViewModel> nodes)
    {
        for (var i = 0; i < nodes.Count; i++)
        {
            var model = nodes[i].Model;
            if (i >= folder.Children.Count || !ReferenceEquals(folder.Children[i], model)) folder.Insert(i, model);
            if (nodes[i] is ClassNodeViewModel c) ApplyFolder(c.Folder, c.Children);
        }
    }

    private static void CleanFolder(ClassFolder folder, IList<SettingNodeViewModel> nodes)
    {
        var wanted = new HashSet<SettingItem>(nodes.Select(n => n.Model), ReferenceEqualityComparer.Instance);
        foreach (var extra in folder.Children.Where(c => !wanted.Contains(c)).ToList()) folder.Remove(extra);
        foreach (var c in nodes.OfType<ClassNodeViewModel>()) CleanFolder(c.Folder, c.Children);
    }

    private bool CanRevert() => IsDirty;

    /// <summary>Throws every unsaved edit away and shows the live settings again.</summary>
    [RelayCommand(CanExecute = nameof(CanRevert))]
    public void Revert()
    {
        var selected = Selected?.Model;
        var expanded = AllNodes().Where(n => n.IsExpanded).Select(n => n.Model).ToHashSet(ReferenceEqualityComparer.Instance);
        SetXmlEdited(false);
        _deleted.Clear();
        _orderEdited.Clear();
        _touchedPackages.Clear();
        _packageDrafts.Clear();
        _structureDirty = false;
        BuildTree();
        foreach (var n in AllNodes()) n.IsExpanded = expanded.Contains(n.Model);
        UpdateDirty();
        RefreshPackages();
        ApplyFilter();
        Selected = selected is not null && _map.TryGetValue(selected, out var node) ? node : FirstVisible();
        ClearUndo();
        StatusText = "Unsaved changes discarded.";
    }

    /// <summary>The selected setting's "changed outside the editor" notice: Reload takes the live setting.</summary>
    [RelayCommand]
    private void ReloadSelected()
    {
        Selected?.BeforeEdit("reload");
        Selected?.DiscardDraft();
    }

    /// <summary>The notice's "Keep mine": Save will overwrite the outside change.</summary>
    [RelayCommand]
    private void KeepMine() => Selected?.AcceptExternalChange();

    // ------------------------------------------------------------------ closing

    /// <summary>Asks a question with buttons; returns the index pressed (null: closed). Set by the view.</summary>
    public Func<string, IReadOnlyList<string>, Task<int?>>? Ask { get; set; }

    /// <summary>The editor may close: nothing unsaved (or the question was answered).</summary>
    public bool CanCloseNow => _closing || !IsDirty;

    /// <summary>Raised when the editor should close (its tool, or the standalone window).</summary>
    public event EventHandler? CloseRequested;

    /// <summary>Raised when the editor was opened or brought to the front: its view gives the keyboard to the tree.</summary>
    public event EventHandler? FocusRequested;

    /// <summary>The keyboard to the editor (its tree) once it is shown (its view may be made only then).</summary>
    public void RequestFocus()
    {
        IsFocusRequested = true;
        FocusRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>A <see cref="RequestFocus"/> its view has not acted on yet.</summary>
    public bool IsFocusRequested { get; private set; }

    /// <summary>The view acts on the focus request: true when there was one.</summary>
    public bool TakeFocusRequest()
    {
        var requested = IsFocusRequested;
        IsFocusRequested = false;
        return requested;
    }

    /// <summary>With unsaved edits: Save / Discard / Cancel. True when the editor can go on (saved or discarded).</summary>
    public async Task<bool> ResolveUnsavedAsync(string question = "Save the changes to the settings?")
    {
        if (!IsDirty) return true;
        var answer = Ask is null ? 0 : await Ask(question, ["Save", "Discard", "Cancel"]);
        switch (answer)
        {
            case 0:
                return TrySave();
            case 1:
                Revert();
                return true;
            default:
                return false;
        }
    }

    [RelayCommand]
    public async Task Close()
    {
        if (!await ResolveUnsavedAsync()) return;
        _closing = true;
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }


    /// <summary>The editor was (re)opened (its tool, or the standalone window).</summary>
    public void OnOpened() => _closing = false;

    // ------------------------------------------------------------------ selection helpers

    /// <summary>Show classes with the cMUD <c>hidden</c> option (and their contents) in the tree.</summary>
    [ObservableProperty] public partial bool ShowHidden { get; set; }

    partial void OnShowHiddenChanged(bool value)
    {
        foreach (var node in Nodes) node.RefreshShown();
        ApplyFilter();
        if (!value && Selected is { } selected && !IsShown(selected)) Selected = FirstVisible();
    }

    /// <summary>
    /// Selects the node of <paramref name="item"/> (#EDITOR), expanding its classes and showing hidden classes if it is
    /// in one. False when the item is not in the tree.
    /// </summary>
    public bool SelectItem(SettingItem item)
    {
        if (!_map.TryGetValue(item, out var node))
        {
            Sync();
            if (!_map.TryGetValue(item, out node)) return false;
        }
        if (!IsShown(node)) ShowHidden = true;
        var top = node;
        while (top.Parent is not null) top = top.Parent;
        if (IsHiddenDefault(top)) ShowDefaultPackages = true;
        if (!node.IsFilteredIn) ClearFilters();
        if (!InTab(node)) SelectedPackage = Packages[0];
        if (CurrentClass is { } scope && !IsInside(node, scope)) CurrentClass = null;
        for (var p = node.Parent; p is not null; p = p.Parent) p.IsExpanded = true;
        Selected = node;
        return true;
    }

    private static bool IsInside(SettingNodeViewModel node, ClassNodeViewModel scope)
    {
        for (var p = node.Parent; p is not null; p = p.Parent)
            if (ReferenceEquals(p, scope)) return true;
        return false;
    }

    /// <summary>The node and all its parents are shown in the tree.</summary>
    public static bool IsShown(SettingNodeViewModel node)
    {
        for (SettingNodeViewModel? n = node; n is not null; n = n.Parent)
            if (!n.IsShownInTree) return false;
        return true;
    }

    private SettingNodeViewModel? FirstVisible() => TreeRoots.FirstOrDefault(n => n.IsVisibleInTree);
}
