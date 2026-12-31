using AzMud.App.Services;
using AzMud.Core.Model;
using AzMud.Import;
using AzMud.Import.Xml;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AzMud.App.ViewModels;

/// <summary>How the tree lists a class's settings (View › Sort by Name, Sort by Priority); the settings keep their order.</summary>
public enum TreeSortOrder { None, Name, Priority }

/// <summary>
/// The commands of the package editor's menu bar (<see cref="Views.PackageEditorMenu"/>, laid out as cMUD's Package
/// Editor menus) that the toolbar does not already have: settings as XML (copy, cut, paste, import, export), the
/// Enabled switch, new windows and modules, the package properties, the View menu's toolbars, panels, kinds, sorting
/// and options, and help. Like everything in the editor, nothing here reaches the live settings before Save.
/// </summary>
public sealed partial class SettingsEditorViewModel
{
    private static readonly FileFilter XmlFilter = new("cMUD XML", "*.xml");

    /// <summary>Puts text on the clipboard; set by the view.</summary>
    public Func<string, Task>? SetClipboardText { get; set; }

    /// <summary>Reads the clipboard's text; set by the view.</summary>
    public Func<Task<string?>>? GetClipboardText { get; set; }

    /// <summary>Asks to pick one of several items (question, items); the index, or null when cancelled. Set by the view.</summary>
    public Func<string, IReadOnlyList<string>, Task<int?>>? Pick { get; set; }

    /// <summary>Called as the selection changes: the menu commands that depend on it are enabled or disabled.</summary>
    private void NotifySelectionCommands()
    {
        ToggleEnabledCommand.NotifyCanExecuteChanged();
        ExportSelectionXmlCommand.NotifyCanExecuteChanged();
        CopySettingCommand.NotifyCanExecuteChanged();
        CutSettingCommand.NotifyCanExecuteChanged();
        LoadScriptFromFileCommand.NotifyCanExecuteChanged();
        SaveScriptToFileCommand.NotifyCanExecuteChanged();
        ReformatScriptCommand.NotifyCanExecuteChanged();
        CheckSpellingCommand.NotifyCanExecuteChanged();
        ExecuteScriptCommand.NotifyCanExecuteChanged();
        OpenInNewTabCommand.NotifyCanExecuteChanged();
        ShowOnlyThisClassCommand.NotifyCanExecuteChanged();
    }

    // ------------------------------------------------------------------ File

    /// <summary>File › Export XML (All): the package tab's settings as one cMUD XML file.</summary>
    [RelayCommand]
    private async Task ExportAllXml()
    {
        if (PickSaveFile is null) return;
        var (name, _) = ExportTarget(selectedClass: false);
        var path = await PickSaveFile($"Export {name} as XML", name + ".xml", [XmlFilter]);
        if (path is not null) ExportTo(path, selectedClass: false);
    }

    /// <summary>File › Import XML: the settings of a cMUD XML file are added after the selection, as new settings (then Save).</summary>
    [RelayCommand]
    private async Task ImportXml()
    {
        if (PickFile is null) return;
        var path = await PickFile("Import XML", [XmlFilter, new FileFilter("All files", "*")]);
        if (path is null) return;
        string xml;
        try { xml = await File.ReadAllTextAsync(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusText = $"Could not read {Path.GetFileName(path)}: {ex.Message}";
            return;
        }
        AddXml(xml, Path.GetFileName(path));
    }

    /// <summary>
    /// Adds the settings of cMUD XML <paramref name="xml"/> to the tree as new settings (paste, Import XML): after the
    /// selected setting, in its class; windows and modules at the top level. Returns how many were added (0: not XML).
    /// </summary>
    public int AddXml(string xml, string source = "the clipboard")
    {
        IReadOnlyList<SettingItem> items;
        try
        {
            if (!CmudXmlReader.LooksLikeCmudXml(xml)) throw new SettingsImportException("it is not cMUD XML");
            var read = CmudXmlReader.Read(xml);
            items = read.Profile.Root.Children.ToList();
        }
        catch (SettingsImportException ex)
        {
            StatusText = $"No settings in {source}: {ex.Message}";
            return 0;
        }
        if (items.Count == 0)
        {
            StatusText = $"No settings in {source}.";
            return 0;
        }
        using (UndoGroup(source == "the clipboard" ? "Paste" : "Import XML"))
            foreach (var item in items)
            {
                item.Parent?.Remove(item);
                InsertNew(item, topLevel: item is ClassFolder { ObjectType: not ClassObjectType.Class });
            }
        RefreshPackages();
        StatusText = $"{items.Count} setting{(items.Count == 1 ? "" : "s")} added from {source}: not saved yet.";
        return items.Count;
    }

    /// <summary>File › Compatibility Report: the Syntax and Compatibility Report of the session's settings.</summary>
    [RelayCommand]
    private void ShowCompatibilityReport()
    {
        if (Options.ShowScriptCheck is { } show) show();
        else StatusText = "The report needs an open session.";
    }

    // ------------------------------------------------------------------ Edit

    /// <summary>Edit › Enabled: switches the selected setting on or off (a draft, as the checkbox).</summary>
    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void ToggleEnabled()
    {
        if (Selected is { } node) node.Enabled = !node.Enabled;
    }

    /// <summary>Edit › Export Selection to XML: the selected setting (a class with its contents) as a cMUD XML file.</summary>
    [RelayCommand(CanExecute = nameof(HasSelection))]
    private async Task ExportSelectionXml()
    {
        if (PickSaveFile is null || Selected is not { } node) return;
        var path = await PickSaveFile($"Export {node.Label} as XML", AppPaths.SafeName(node.Label) + ".xml", [XmlFilter]);
        if (path is not null) ExportSelectionTo(path);
    }

    /// <summary>Writes the selected setting's XML (<see cref="XmlFor"/>: a setting as edited, a class as saved) to <paramref name="path"/>.</summary>
    public bool ExportSelectionTo(string path)
    {
        if (Selected is not { } node) return false;
        try
        {
            File.WriteAllText(path, XmlFor(node));
            StatusText = $"Exported {node.Label} to {path}" + (node is ClassNodeViewModel && IsDirty ? " (unsaved changes are not included)." : ".");
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusText = "Export failed: " + ex.Message;
            return false;
        }
    }

    /// <summary>Edit › Copy with the tree focused: the selected setting goes to the clipboard as cMUD XML.</summary>
    [RelayCommand(CanExecute = nameof(HasSelection))]
    private async Task CopySetting()
    {
        if (Selected is not { } node || SetClipboardText is null) return;
        await SetClipboardText(XmlFor(node));
        ClipboardHasSettings = true;
        StatusText = $"Copied {node.Label} as XML.";
    }

    /// <summary>Edit › Cut with the tree focused: copied as XML, then deleted (removed from the live settings on Save).</summary>
    [RelayCommand(CanExecute = nameof(HasSelection))]
    private async Task CutSetting()
    {
        if (Selected is not { } node || SetClipboardText is null) return;
        await SetClipboardText(XmlFor(node));
        ClipboardHasSettings = true;
        using (UndoGroup("Cut")) DeleteNode(node);
        StatusText = $"Cut {node.Label}: removed when you save.";
    }

    /// <summary>Edit › Paste with the tree focused: the clipboard's cMUD XML becomes new settings after the selection.</summary>
    [RelayCommand]
    private async Task PasteSetting()
    {
        if (GetClipboardText is null) return;
        var text = await GetClipboardText();
        if (string.IsNullOrWhiteSpace(text)) StatusText = "The clipboard is empty.";
        else AddXml(text);
    }

    /// <summary>
    /// Edit › New › New Window, New Module, New Map Module: a new top-level class of that type (cMUD's windows, modules
    /// and map objects are the top level of a package), shown in a package tab of its own.
    /// </summary>
    [RelayCommand]
    private void AddObject(ClassObjectType type)
    {
        var node = InsertNew(new ClassFolder { ObjectType = type, Name = "New " + type.ToString().ToLowerInvariant() }, topLevel: true);
        RefreshPackages();
        if (Packages.FirstOrDefault(p => ReferenceEquals(p.Node, node)) is { } tab) SelectedPackage = tab;
        Selected = node;
        StatusText = $"New {node.KindName.ToLowerInvariant()}: not saved yet.";
    }

    // ------------------------------------------------------------------ View: toolbars and panels

    /// <summary>View › Toolbars › Filter: the kind filter bar on the left.</summary>
    [ObservableProperty] public partial bool ShowFilterToolbar { get; set; } = true;

    /// <summary>View › Toolbars › Main Toolbar: New, Delete, the moves and Check Syntax.</summary>
    [ObservableProperty] public partial bool ShowMainToolbar { get; set; } = true;

    /// <summary>View › Toolbars › Search: the search box and Show hidden.</summary>
    [ObservableProperty] public partial bool ShowSearchToolbar { get; set; } = true;

    /// <summary>View › Toolbars › Packages: the package selector and the package buttons beside the tabs.</summary>
    [ObservableProperty] public partial bool ShowPackagesToolbar { get; set; } = true;

    /// <summary>View › Toolbars › Save Change: Save changes and Revert (⌘S saves either way).</summary>
    [ObservableProperty] public partial bool ShowSaveToolbar { get; set; } = true;

    /// <summary>View › Panels › Tree panel.</summary>
    [ObservableProperty] public partial bool ShowTreePanel { get; set; } = true;

    /// <summary>View › Panels › Editor panel.</summary>
    [ObservableProperty] public partial bool ShowEditorPanel { get; set; } = true;

    [RelayCommand] private void ToggleFilterToolbar() => ShowFilterToolbar = !ShowFilterToolbar;

    [RelayCommand] private void ToggleMainToolbar() => ShowMainToolbar = !ShowMainToolbar;

    [RelayCommand] private void ToggleSearchToolbar() => ShowSearchToolbar = !ShowSearchToolbar;

    [RelayCommand] private void TogglePackagesToolbar() => ShowPackagesToolbar = !ShowPackagesToolbar;

    [RelayCommand] private void ToggleSaveToolbar() => ShowSaveToolbar = !ShowSaveToolbar;

    [RelayCommand] private void ToggleTreePanel() => ShowTreePanel = !ShowTreePanel;

    [RelayCommand] private void ToggleEditorPanel() => ShowEditorPanel = !ShowEditorPanel;

    /// <summary>Raised by View › Restore default layout (the view puts the panels' sizes back).</summary>
    public event EventHandler? LayoutRestored;

    /// <summary>View › Restore default layout: every toolbar and panel shown, the options panel open.</summary>
    [RelayCommand]
    public void RestoreDefaultLayout()
    {
        ShowFilterToolbar = ShowMainToolbar = ShowSearchToolbar = ShowPackagesToolbar = ShowSaveToolbar = true;
        ShowTreePanel = ShowEditorPanel = true;
        ShowMoreOptions = true;
        LayoutRestored?.Invoke(this, EventArgs.Empty);
    }

    // ------------------------------------------------------------------ View: what the tree shows

    [RelayCommand]
    private void ToggleHidden() => ShowHidden = !ShowHidden;

    [RelayCommand]
    private void ToggleOptionsPanel() => ToggleMore();

    /// <summary>
    /// View › Show › All, Classes, Aliases...: only that kind (the parameter is a <see cref="SettingKind"/> name, or
    /// "All"). The check marks follow the filter bar.
    /// </summary>
    [RelayCommand]
    private void ShowKind(string? kind) => ShowOnly(Enum.TryParse<SettingKind>(kind, out var k) ? k : null);

    /// <summary>The kind filter shows exactly <paramref name="kind"/> (every kind when null): the Show menu's check mark.</summary>
    public bool IsShowingOnly(SettingKind? kind) => kind is { } k
        ? KindFilters.Count(f => f.IsChecked) == 1 && KindFilters.Single(f => f.Kind == k).IsChecked
        : !IsKindFiltered;

    /// <summary>
    /// View › Show › Show only this class: the tree is rooted at the selected class (the selected setting's class), as the
    /// class selector does; again shows the whole package.
    /// </summary>
    [RelayCommand]
    private void ToggleShowOnlyThisClass()
    {
        if (CurrentClass is not null)
        {
            CurrentClass = null;
            return;
        }
        var target = Selected as ClassNodeViewModel ?? Selected?.Parent;
        if (target is null)
        {
            StatusText = "Select a class (or a setting in one) to show only that class.";
            return;
        }
        var keep = Selected;
        CurrentClass = target;
        Selected = keep;
    }

    /// <summary>View › Sort by Name, Sort by Priority (again: the settings' own order).</summary>
    [ObservableProperty] public partial TreeSortOrder SortOrder { get; set; }

    partial void OnSortOrderChanged(TreeSortOrder value)
    {
        var keep = Selected;
        foreach (var n in Nodes) n.RefreshTreeChildren();
        ApplyFilter();
        Selected = keep;
    }

    [RelayCommand]
    private void SortBy(TreeSortOrder order)
    {
        SortOrder = SortOrder == order ? TreeSortOrder.None : order;
        Options.SaveSortOrder?.Invoke(SortOrder);
    }

    /// <summary>
    /// <paramref name="nodes"/> in the order the tree lists them: as they are, or with View › Sort by Name (classes first,
    /// then by name) or Sort by Priority (lowest first; equal priorities keep their order).
    /// </summary>
    internal IEnumerable<SettingNodeViewModel> Sorted(IEnumerable<SettingNodeViewModel> nodes) => SortOrder switch
    {
        TreeSortOrder.Name => nodes.OrderBy(n => n.IsClass ? 0 : 1).ThenBy(n => n.Label, StringComparer.CurrentCultureIgnoreCase).ToList(),
        TreeSortOrder.Priority => nodes.OrderBy(n => n.Current.Priority).ToList(),
        _ => nodes,
    };

    /// <summary>A sorted tree takes in added, deleted and moved settings (its lists are copies).</summary>
    private void ResortTree()
    {
        foreach (var n in Nodes) n.RefreshTreeChildren();
    }

    /// <summary>View › Use script wizard: new triggers open on the Pattern wizard (the "Hide wizard by default" preference, reversed).</summary>
    public bool UseScriptWizard => !HideWizard;

    [RelayCommand]
    private void ToggleScriptWizard()
    {
        Options.SetHideWizard?.Invoke(UseScriptWizard);
        OnPropertyChanged(nameof(UseScriptWizard));
    }

    /// <summary>
    /// View › Show default packages: the default packages (<see cref="SettingsEditorOptions.DefaultPackages"/>) get their
    /// tabs and are in the All tab's tree. Off (cMUD's default) they are hidden, as editing them changes every session.
    /// </summary>
    [ObservableProperty] public partial bool ShowDefaultPackages { get; set; }

    partial void OnShowDefaultPackagesChanged(bool value)
    {
        RefreshPackages();
        RefreshClassChoices();
        ApplyFilter();
        if (Selected is { } s && !InScope(s)) Selected = FirstVisible();
    }

    [RelayCommand]
    private void ToggleDefaultPackages() => ShowDefaultPackages = !ShowDefaultPackages;

    /// <summary>View › Show advanced tabs: the Compiled Code and XML tabs (azMUD shows them unless this is switched off).</summary>
    [ObservableProperty] public partial bool ShowAdvancedTabs { get; set; } = true;

    partial void OnShowAdvancedTabsChanged(bool value) => RebuildTabs();

    [RelayCommand]
    private void ToggleAdvancedTabs() => ShowAdvancedTabs = !ShowAdvancedTabs;

    /// <summary>
    /// View › Auto Update: the editor follows changes made outside it as they happen (on by default). Off, they wait until
    /// View › Refresh, Save, or Auto Update is switched on again.
    /// </summary>
    [ObservableProperty] public partial bool AutoUpdate { get; set; } = true;

    partial void OnAutoUpdateChanged(bool value)
    {
        if (value && (_pendingFull || _pending.Count > 0)) FlushExternalChanges();
    }

    [RelayCommand]
    private void ToggleAutoUpdate() => AutoUpdate = !AutoUpdate;

    /// <summary>View › Refresh: takes in every change made outside the editor now (unsaved edits stay) and reads the library again.</summary>
    [RelayCommand]
    public void Refresh()
    {
        _pending.Clear();
        _pendingFull = false;
        _refreshTimer.Stop();
        Sync();
        RefreshLibrary();
        StatusText = "Refreshed.";
    }

    // ------------------------------------------------------------------ Help

    /// <summary>Help › Contents: the command reference.</summary>
    [RelayCommand]
    private void ShowHelpContents() => Options.ShowHelp?.Invoke(null);

    /// <summary>Help › Getting Started, Package Editor: cMUD's help on the topic (online; azMUD's reference covers the language).</summary>
    [RelayCommand]
    private void ShowOnlineHelp(string topic) => Options.ShowOnlineHelp?.Invoke(topic);
}
