using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AzMud.App.ViewModels;

/// <summary>What a place in the Copy to / Move to picker is (its icon).</summary>
public enum DestinationKind { Session, Window, Module, Package, Map, Class }

/// <summary>
/// A place the tree menu's Copy to / Move to can send a setting: the session's top level, a window, module, map object
/// or loaded package, or a class in one.
/// </summary>
public sealed partial class DestinationViewModel(string label, DestinationKind kind, ClassNodeViewModel? target) : ViewModelBase
{
    public string Label { get; } = label;

    public DestinationKind Kind { get; } = kind;

    /// <summary>The class the setting goes into (at its end); null: the session's top level.</summary>
    public ClassNodeViewModel? Target { get; } = target;

    public List<DestinationViewModel> Children { get; } = [];

    [ObservableProperty] public partial bool IsExpanded { get; set; }

    /// <summary>The icon's resource (Styles/EditorIcons.axaml, ToolbarIcons.axaml).</summary>
    public string IconKey => Kind switch
    {
        DestinationKind.Session or DestinationKind.Window => "EditorIconWindow",
        DestinationKind.Module => "EditorIconModule",
        DestinationKind.Package => "EditorIconPackage",
        DestinationKind.Map => "ToolbarIconMap",
        _ => "ToolbarIconSessions",
    };

    public override string ToString() => Label;
}

/// <summary>
/// The tree menu's Copy to / Move to picker (cMUD's): the session's and the packages' modules and classes as a tree, a
/// place to pick, and ✓ OK or ✕ Cancel. OK copies or moves the setting there (an unsaved, undoable edit).
/// </summary>
public sealed partial class DestinationPickerViewModel : ViewModelBase
{
    private readonly Func<DestinationViewModel, bool> _apply;

    public DestinationPickerViewModel(SettingNodeViewModel node, bool move, IReadOnlyList<DestinationViewModel> roots, Func<DestinationViewModel, bool> apply, int count = 1)
    {
        Count = count;
        Node = node;
        IsMove = move;
        Roots = roots;
        _apply = apply;
    }

    /// <summary>The setting to copy or move.</summary>
    public SettingNodeViewModel Node { get; }

    public bool IsMove { get; }

    /// <summary>How many settings are sent (several with a multiple selection).</summary>
    public int Count { get; }

    public string Title => Count > 1 ? $"{(IsMove ? "Move" : "Copy")} {Count} settings to:" : $"{(IsMove ? "Move" : "Copy")} {Node.Label} to:";

    public IReadOnlyList<DestinationViewModel> Roots { get; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(OkCommand))]
    public partial DestinationViewModel? Selected { get; set; }

    /// <summary>OK or Cancel was chosen (true: the setting was copied or moved): the menu closes.</summary>
    public event EventHandler<bool>? Finished;

    /// <summary>Every place, depth first.</summary>
    public IEnumerable<DestinationViewModel> All()
    {
        IEnumerable<DestinationViewModel> Walk(IEnumerable<DestinationViewModel> places) =>
            places.SelectMany(p => Walk(p.Children).Prepend(p));
        return Walk(Roots);
    }

    private bool CanOk() => Selected is not null;

    [RelayCommand(CanExecute = nameof(CanOk))]
    public void Ok()
    {
        if (Selected is not { } place) return;
        Finished?.Invoke(this, _apply(place));
    }

    [RelayCommand]
    public void Cancel() => Finished?.Invoke(this, false);
}
