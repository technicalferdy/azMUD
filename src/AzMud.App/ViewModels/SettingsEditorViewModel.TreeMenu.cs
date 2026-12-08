using AzMud.Core.Model;
using AzMud.Import.Xml;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AzMud.App.ViewModels;

/// <summary>
/// The commands of the tree's right-click menu (<see cref="Views.PackageEditorTreeMenu"/>, cMUD's: Enabled, Open in new
/// tab, Show only this Class, Cut, Copy, Paste, Delete Setting, Copy to, Move to, Export Selection to XML, Execute
/// script) that the menu bar does not already have. Each works on the selected setting (a right-click selects the row);
/// the edits are unsaved, and undoable, like any other.
/// </summary>
/// <remarks>
/// cMUD's help does not say what its Open in new tab opens. azMUD opens the setting's class (a class itself) in a package
/// tab of its own, rooted at the class, closed with its ✕; a setting directly in a package goes to that package's tab and
/// one at the session's top level to the session's tab.
/// </remarks>
public sealed partial class SettingsEditorViewModel
{
    private readonly List<ClassNodeViewModel> _openedClasses = [];

    /// <summary>
    /// The clipboard holds settings (cMUD XML): the tree menu's Paste is enabled. Read when the menu opens
    /// (<see cref="RefreshClipboardStateAsync"/>), and set by Copy and Cut.
    /// </summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PasteHereCommand))]
    public partial bool ClipboardHasSettings { get; private set; }

    /// <summary>Reads the clipboard to see whether it holds settings (the tree menu opening).</summary>
    public async Task RefreshClipboardStateAsync()
    {
        var text = GetClipboardText is null ? null : await GetClipboardText();
        ClipboardHasSettings = text is not null && CmudXmlReader.LooksLikeCmudXml(text);
    }

    /// <summary>The tree menu's Paste: the clipboard's settings added after the selection (enabled when it holds some).</summary>
    [RelayCommand(CanExecute = nameof(ClipboardHasSettings))]
    private Task PasteHere() => PasteSetting();

    // ------------------------------------------------------------------ Open in new tab

    /// <summary>
    /// Open in new tab: the selected class (a setting's class) in a package tab of its own, which shows only it; a
    /// setting directly in a package (or a package) goes to the package's tab, one at the session's top level to the
    /// session's tab. The setting stays selected.
    /// </summary>
    [RelayCommand(CanExecute = nameof(HasSelection))]
    public void OpenInNewTab()
    {
        if (Selected is not { } node) return;
        var target = node as ClassNodeViewModel ?? node.Parent;
        PackageTabViewModel? tab;
        if (target is null) tab = Packages.FirstOrDefault(p => p.Kind == PackageTabKind.Session);
        else if (target.Parent is null && IsPackageNode(target)) tab = Packages.FirstOrDefault(p => p.Kind == PackageTabKind.Package && ReferenceEquals(p.Node, target));
        else
        {
            if (!_openedClasses.Contains(target)) _openedClasses.Add(target);
            RefreshPackages();
            tab = Packages.FirstOrDefault(p => p.Kind == PackageTabKind.Class && ReferenceEquals(p.Node, target));
        }
        if (tab is null) return;
        CurrentClass = null;
        SelectedPackage = tab;
        if (InScope(node)) Selected = node;
        StatusText = tab.Kind == PackageTabKind.Class ? $"{target!.Label} opened in a tab of its own." : $"{node.Label} is in the {tab.Name} tab.";
    }

    /// <summary>A class tab's ✕: the tab goes (All is shown if it was the selected one); the selection stays.</summary>
    public void CloseTab(PackageTabViewModel tab)
    {
        if (tab.Node is not { } node || !_openedClasses.Remove(node)) return;
        var keep = Selected;
        var wasSelected = ReferenceEquals(SelectedPackage, tab);
        RefreshPackages();
        if (wasSelected) SelectedPackage = Packages[0];
        if (keep is not null && ReferenceEquals(NodeOf(keep.Model), keep) && InScope(keep)) Selected = keep;
    }

    // ------------------------------------------------------------------ Show only this Class

    private bool HasClassOfSelection() => (Selected as ClassNodeViewModel ?? Selected?.Parent) is not null;

    /// <summary>
    /// Show only this Class: the tree is rooted at the selected class (a setting's class), as the class selector does;
    /// the selector's (root), or View › Show › Show only this class again, shows the whole tab.
    /// </summary>
    [RelayCommand(CanExecute = nameof(HasClassOfSelection))]
    public void ShowOnlyThisClass()
    {
        if ((Selected as ClassNodeViewModel ?? Selected?.Parent) is not { } target) return;
        var keep = Selected;
        if (!InTab(target)) SelectedPackage = Packages[0];
        CurrentClass = target;
        Selected = keep;
        StatusText = $"Showing only {target.Label}: the class selector's (root) shows the whole tab again.";
    }

    // ------------------------------------------------------------------ Copy to, Move to

    /// <summary>
    /// The picker of the tree menu's Copy to (<paramref name="move"/> false) or Move to for the selected setting: the
    /// session's top level with its classes, then each window, module and package with theirs. Null with nothing selected.
    /// </summary>
    public DestinationPickerViewModel? CreateDestinationPicker(bool move)
    {
        if (Selected is not { } node) return null;
        var several = EffectiveSelection();
        if (several.Count > 1)
            return new DestinationPickerViewModel(node, move, Destinations(move ? several.OfType<ClassNodeViewModel>().FirstOrDefault() : null),
                d => SendManyTo(several, d, move), several.Count);
        return new DestinationPickerViewModel(node, move, Destinations(move ? node : null), d => SendTo(node, d, move));
    }

    /// <summary>
    /// Where a setting can be copied or moved: the session (its top level) with its classes, then each window, module and
    /// package (not the hidden default packages) with theirs. <paramref name="moving"/> and what is inside it are left out
    /// (a class cannot go into itself); hidden classes only while Show hidden is on.
    /// </summary>
    internal IReadOnlyList<DestinationViewModel> Destinations(SettingNodeViewModel? moving = null)
    {
        DestinationViewModel Class(ClassNodeViewModel c, DestinationKind kind, string? label = null)
        {
            var place = new DestinationViewModel(label ?? c.Label, kind, c);
            foreach (var child in c.Children.OfType<ClassNodeViewModel>())
                if (!ReferenceEquals(child, moving) && IsShown(child)) place.Children.Add(Class(child, DestinationKind.Class));
            return place;
        }
        var session = new DestinationViewModel(Packages.FirstOrDefault(p => p.Kind == PackageTabKind.Session)?.Name ?? "Session", DestinationKind.Session, null)
        {
            IsExpanded = true,
        };
        var roots = new List<DestinationViewModel> { session };
        foreach (var top in Nodes.OfType<ClassNodeViewModel>())
        {
            if (ReferenceEquals(top, moving) || !IsShown(top) || IsHiddenDefault(top)) continue;
            if (!IsPackageNode(top))
            {
                session.Children.Add(Class(top, DestinationKind.Class));
                continue;
            }
            var kind = top.IsLoadedPackage ? DestinationKind.Package : top.Folder.ObjectType switch
            {
                ClassObjectType.Window => DestinationKind.Window,
                ClassObjectType.Map => DestinationKind.Map,
                _ => DestinationKind.Module,
            };
            var package = Class(top, kind, PackageTabName(top));
            package.IsExpanded = true;
            roots.Add(package);
        }
        return roots;
    }

    /// <summary>
    /// Copy to / Move to's OK: <paramref name="node"/> copied (as edited, a class with its contents) or moved to the end
    /// of <paramref name="destination"/>, one Undo step, unsaved until Save; the copy, or the moved setting, is selected
    /// (the tab changes to All when it is not in this one). False when nothing changed (moved to where it is already).
    /// </summary>
    public bool SendTo(SettingNodeViewModel node, DestinationViewModel destination, bool move)
    {
        if (!ReferenceEquals(NodeOf(node.Model), node)) return false;
        var target = destination.Target;
        SettingNodeViewModel result;
        if (move)
        {
            if (ReferenceEquals(node.Parent, target))
            {
                StatusText = $"{node.Label} is in {destination.Label} already.";
                return false;
            }
            if (!MoveTo(node, target))
            {
                StatusText = "A class cannot be moved into itself.";
                return false;
            }
            result = node;
        }
        else result = CopyTo(node, target);
        if (target is null) RefreshPackages();
        SelectItem(result.Model);
        NotifySelectionCommands();
        StatusText = $"{(move ? "Moved" : "Copied")} {node.Label} to {destination.Label}: not saved yet.";
        return true;
    }
}
