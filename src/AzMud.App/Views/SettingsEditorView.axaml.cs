using System.Globalization;
using AzMud.App.Controls;
using AzMud.App.Services;
using AzMud.App.ViewModels;
using AzMud.Core.Scripting;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Data.Converters;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;

namespace AzMud.App.Views;

/// <summary>
/// The package editor (<see cref="SettingsEditorViewModel"/>) as a pane: the session's Package Editor tool
/// (<c>Docking/SessionTools</c>' <c>EditorTool</c>), floating in its own window or docked in the session's window, and the
/// content of the standalone <see cref="SettingsEditorWindow"/>. Code-behind is view glue: the menus
/// (<see cref="PackageEditorMenu"/>: a row of the pane's own, or the macOS menu bar's while the pane is in a floating
/// window, <see cref="CreateMenuBarItems"/>) and their actions that need the view (the clipboard, the find bar, the
/// panels, Undo), keyboard shortcuts (⌘Z/⇧⌘Z undo and redo outside a text field, ⌘S save, ⌘F search, Enter/⇧Enter
/// next/previous match, ⌘N new, Delete, ⌘↑/⌘↓ move, ⌘1–⌘5 tabs, Ctrl-K syntax check, Esc clears the search, cMUD's F3–F11
/// kinds, and every other menu item's shortcut: <see cref="HandleKey"/>), the kind filter's ⌘-click, dragging settings
/// between classes (Shift or ⌥ copies), the script editor's caret for the status bar, and the editor's dialogs (owned by
/// the window the pane is in).
/// </summary>
/// <remarks>
/// The keys are the pane's while the keyboard is in it, wherever it is: they are handled as they tunnel down to the
/// focused control inside the pane, so the session's command line and macros never get them
/// (<c>MainWindow.RouteKey</c> leaves them alone), and the pane never takes keys typed elsewhere in its window.
/// </remarks>
public partial class SettingsEditorView : UserControl, IPackageEditorActions
{
    private const double DefaultTreeWidth = 310;

    // Dragging a setting is done here, with the pointer captured on the tree, and not with Avalonia's DragDrop: on
    // macOS that starts an NSDraggingSession, and AppKit raises an Objective-C exception while setting it up (macOS 27)
    // that ends the app before any managed code can catch it.
    private SettingNodeViewModel? _dragNode;
    private List<SettingNodeViewModel>? _dragSet; // the rows selected together when the press was on one of them
    private Point _dragStart;
    private bool _dragging;
    private ListBoxItem? _dropItem;

    static SettingsEditorView()
    {
        ScriptEditor.CaretLineProperty.Changed.AddClassHandler<ScriptEditor>((editor, _) => ReportCaret(editor));
        ScriptEditor.CaretColumnProperty.Changed.AddClassHandler<ScriptEditor>((editor, _) => ReportCaret(editor));
    }

    public SettingsEditorView()
    {
        InitializeComponent();
        EditorTitleBar.PropertyChanged += (_, e) =>
        {
            if (e.Property == BoundsProperty) Dispatcher.UIThread.Post(UpdateCompactToolbar, DispatcherPriority.Render);
        };
        ToolbarLeft.PropertyChanged += (_, e) =>
        {
            if (e.Property == BoundsProperty) Dispatcher.UIThread.Post(UpdateCompactToolbar, DispatcherPriority.Render);
        };
        AddHandler(KeyDownEvent, (_, e) => HandleKey(e), RoutingStrategies.Tunnel);
        AddHandler(TextInputEvent, OnPaneTextInput, RoutingStrategies.Tunnel);
        // The variable editor's table: the row typed in is the one its buttons work on.
        AddHandler(GotFocusEvent, (_, e) =>
        {
            if (e.Source is Control { DataContext: VariableRowViewModel row }) row.Owner.SelectedRow = row;
        }, RoutingStrategies.Bubble);
        // Leaving a text field ends its typing: typing into it again is an Undo step of its own.
        AddHandler(LostFocusEvent, (_, _) => ViewModel?.EndTyping(), RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(PointerPressedEvent, (_, e) => LastModifiers = e.KeyModifiers, RoutingStrategies.Tunnel, handledEventsToo: true);
        Tree.AddHandler(KeyDownEvent, OnTreeKeyDown, RoutingStrategies.Tunnel);
        Tree.SelectionChanged += OnTreeSelectionChanged;
        Tree.DoubleTapped += OnTreeDoubleTapped;
        Tree.AddHandler(PointerPressedEvent, OnTreePointerPressed, RoutingStrategies.Tunnel);
        Tree.AddHandler(PointerMovedEvent, OnTreePointerMoved, RoutingStrategies.Tunnel);
        Tree.AddHandler(PointerReleasedEvent, OnTreePointerReleased, RoutingStrategies.Tunnel);
        Tree.AddHandler(PointerCaptureLostEvent, (_, _) => ResetDrag(), RoutingStrategies.Direct);
        Tree.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Escape || !_dragging) return;
            ResetDrag();
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
        Tree.Styles.Add(new Style(x => x.OfType<ListBoxItem>().Class("dropTarget").Template().OfType<ContentPresenter>())
        {
            Setters = { new Setter(ContentPresenter.BackgroundProperty, new SolidColorBrush(Color.FromArgb(80, 90, 150, 255))) },
        });
        SearchBox.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (DataContext is not SettingsEditorViewModel vm) return;
            if (e.Key == Key.Escape && vm.SearchText.Length > 0)
            {
                vm.SearchText = "";
                e.Handled = true;
            }
            else if (e.Key == Key.Enter && e.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift)
            {
                // Enter: the next match (the search box keeps the focus, so Enter again goes on); ⇧Enter: the previous one.
                if (e.KeyModifiers == KeyModifiers.Shift) vm.FindPrevious();
                else vm.FindNext();
                e.Handled = true;
            }
        }, RoutingStrategies.Tunnel);
    }

    private SettingsEditorViewModel? ViewModel => DataContext as SettingsEditorViewModel;

    /// <summary>
    /// The toolbar's buttons lose their labels when the row is too narrow for them beside the search and package boxes
    /// (they would be covered). The width they need is their own measure, which the labels' visibility doesn't change.
    /// Narrower still (the pane docked in a side dock, or beside the Claude pane), the search and package boxes go to a row
    /// of their own under the buttons.
    /// </summary>
    private void UpdateCompactToolbar()
    {
        var bar = EditorTitleBar;
        var compact = bar.Classes.Contains("compact");
        if (!compact) _labelledToolbarWidth = VisibleWidth(ToolbarLeft);
        var room = bar.Bounds.Width - bar.Padding.Left - bar.Padding.Right - ToolbarRight.DesiredSize.Width - 8;
        bar.Classes.Set("compact", _labelledToolbarWidth > room);
        // (Measured while compact: the buttons without their labels.)
        var twoRows = compact && _labelledToolbarWidth > room && VisibleWidth(ToolbarLeft) > room;
        if (DockPanel.GetDock(ToolbarRight) != (twoRows ? Avalonia.Controls.Dock.Bottom : Avalonia.Controls.Dock.Right))
        {
            DockPanel.SetDock(ToolbarRight, twoRows ? Avalonia.Controls.Dock.Bottom : Avalonia.Controls.Dock.Right);
            ToolbarRight.HorizontalAlignment = twoRows ? Avalonia.Layout.HorizontalAlignment.Left : Avalonia.Layout.HorizontalAlignment.Stretch;
            ToolbarRight.Margin = twoRows ? new Thickness(0, 4, 0, 0) : default;
        }

        // A horizontal StackPanel measures its children at their full width (its own desired size is cut to the room).
        static double VisibleWidth(StackPanel panel) =>
            panel.Children.Where(c => c.IsVisible).Sum(c => c.DesiredSize.Width + c.Margin.Left + c.Margin.Right)
            + panel.Spacing * Math.Max(0, panel.Children.Count(c => c.IsVisible) - 1);
    }

    private double _labelledToolbarWidth;

    private static KeyModifiers CommandModifier => PlatformInfo.IsMacOS ? KeyModifiers.Meta : KeyModifiers.Control;

    private static void ReportCaret(ScriptEditor editor)
    {
        if (editor.FindAncestorOfType<SettingsEditorView>() is { DataContext: SettingsEditorViewModel vm })
        {
            vm.CaretLine = editor.CaretLine;
            vm.CaretColumn = editor.CaretColumn;
        }
    }

    /// <summary>
    /// A key pressed while the keyboard is in the pane (in the standalone window: anywhere in it): the editor's shortcuts,
    /// then any other menu item's (<see cref="RunMenuShortcut"/>).
    /// </summary>
    internal void HandleKey(KeyEventArgs e)
    {
        LastModifiers = e.KeyModifiers;
        if (e.Handled || ViewModel is not { } vm) return;
        var command = e.KeyModifiers == CommandModifier;
        if (e.Key is Key.Z or Key.Y && !HasTextFocus && IsUndoKey(e) is { } redo)
        {
            // A text box or script keeps its own Ctrl/⌘-Z (their typing); elsewhere the editor's Undo and Redo.
            if (redo) Redo();
            else Undo();
            e.Handled = true;
        }
        else if (command && e.Key == Key.S)
        {
            if (vm.SaveCommand.CanExecute(null)) vm.SaveCommand.Execute(null);
            e.Handled = true;
        }
        else if (command && e.Key == Key.F)
        {
            FocusSearch();
            e.Handled = true;
        }
        else if (command && e.Key == Key.N)
        {
            OpenNewMenu();
            e.Handled = true;
        }
        else if (command && e.Key is Key.Up or Key.Down && FocusedVisual is not TextBox)
        {
            var cmd = e.Key == Key.Up ? vm.MoveUpCommand : vm.MoveDownCommand;
            if (cmd.CanExecute(null)) cmd.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.K && (command || e.KeyModifiers == KeyModifiers.Control))
        {
            // cMUD's Ctrl-K: check the syntax of the selected setting; the caret goes to the first problem.
            vm.RunSyntaxCheck();
            e.Handled = true;
        }
        else if (command && e.Key is >= Key.D1 and <= Key.D6)
        {
            var index = e.Key - Key.D1;
            if (index < vm.AvailableTabs.Count) vm.ActiveTab = vm.AvailableTabs[index];
            e.Handled = true;
        }
        else if (e.KeyModifiers == KeyModifiers.None && e.Key is >= Key.F3 and <= Key.F11 && TakesFunctionKey(e.Key))
        {
            // cMUD's F3–F11: show one kind (View › Show). A macro's key box captures F-keys, and F3 in a script is its Find Next.
            e.Handled = vm.ShowKindForFunctionKey(e.Key - Key.F1 + 1);
        }
        else if (vm.Selected is PathNodeViewModel path && FocusedVisual is TextBox { Name: "SpeedwalkBox" } box
                 && (e.KeyModifiers & ~KeyModifiers.Shift) == KeyModifiers.None && path.HandleKeypad(e.Key, box.CaretIndex))
        {
            // The path editor's Enable Keypad: the key's direction goes in at the caret, and its digit is not typed.
            _swallowKeypadText = true;
            e.Handled = true;
        }
        else RunMenuShortcut(e);
    }

    /// <summary>
    /// A menu item's shortcut (⌘O, ⌘W, ⌘[ and ⌘], ⌘G, ⇧⌘F, ⌘L, ⌘X/⌘C/⌘V outside a text field…) runs its command, as the
    /// menu's key equivalent would: the pane's menus are a window's menu bar only while it floats on macOS (docked, and on
    /// Windows and Linux, they are the pane's own row, whose items only show their shortcuts), so the pane runs them while
    /// it has the keyboard. A text box or script keeps its own Cut, Copy, Paste, Select All, Undo and Redo.
    /// </summary>
    private void RunMenuShortcut(KeyEventArgs e)
    {
        if (_menu is not { } menu || (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) == 0) return;
        if (HasTextFocus && e.Key is Key.X or Key.C or Key.V or Key.A or Key.Z or Key.Y) return;
        if (FindShortcut(menu, e) is not { } item) return;
        if (item.Command?.CanExecute(item.CommandParameter) == true) item.Command.Execute(item.CommandParameter);
        e.Handled = true; // a disabled item's shortcut does nothing (it does not reach the window either)

        static NativeMenuItem? FindShortcut(NativeMenu menu, KeyEventArgs e)
        {
            foreach (var item in menu.Items.OfType<NativeMenuItem>())
            {
                if (!item.IsVisible) continue;
                if (item.Menu is { } sub && FindShortcut(sub, e) is { } found) return found;
                if (item.Gesture is { } gesture && gesture.Matches(e)) return item;
            }
            return null;
        }
    }

    private bool _swallowKeypadText;

    /// <summary>The text of a keypad key that added a direction to the path is not typed into the speedwalk box.</summary>
    private void OnPaneTextInput(object? sender, TextInputEventArgs e)
    {
        if (!_swallowKeypadText) return;
        _swallowKeypadText = false;
        if (e.Text is { Length: 1 } t && (char.IsAsciiDigit(t[0]) || t[0] is '+' or '-')) e.Handled = true;
    }

    /// <summary>⌘Z / Ctrl+Z: false (undo); ⇧⌘Z / Ctrl+Shift+Z, and Ctrl+Y on Windows and Linux (cMUD's): true (redo); else null.</summary>
    private static bool? IsUndoKey(KeyEventArgs e)
    {
        if (e.Key == Key.Z && e.KeyModifiers == CommandModifier) return false;
        if (e.Key == Key.Z && e.KeyModifiers == (CommandModifier | KeyModifiers.Shift)) return true;
        if (e.Key == Key.Y && e.KeyModifiers == KeyModifiers.Control && !PlatformInfo.IsMacOS) return true;
        return null;
    }

    /// <summary>A text box (a macro's key box too) or a script editor has the focus: its own undo, keys and clipboard.</summary>
    private bool HasTextFocus => FocusedVisual is TextBox || FocusedTextEditor is not null;

    private bool TakesFunctionKey(Key key) =>
        FocusedVisual?.FindAncestorOfType<KeyCaptureBox>(includeSelf: true) is null && !(key == Key.F3 && FocusedTextEditor is not null);

    private void OnTreeKeyDown(object? sender, KeyEventArgs e)
    {
        if (ViewModel is not { } vm || e.Source is TextBox) return;
        // Keys in the right-click menu (its Copy to / Move to picker has a tree of its own) route through the tree too.
        if ((e.Source as Visual)?.FindAncestorOfType<ListBox>(includeSelf: true) != Tree) return;
        var delete = e.Key == Key.Delete || (e.Key == Key.Back && (e.KeyModifiers == CommandModifier || e.KeyModifiers == KeyModifiers.None));
        if (delete && vm.DeleteCommand.CanExecute(null))
        {
            vm.DeleteCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.KeyModifiers == KeyModifiers.None && vm.Selected is { } node)
            e.Handled = TreeKey(vm, node, e.Key);
    }

    /// <summary>
    /// A tree's keys on the selected row (Up, Down, Home, End and the page keys are the list's own): → expands a class, or
    /// goes to its first row; ← collapses it, or goes to the class the row is in; Enter expands or collapses; + and −
    /// expand and collapse; * expands everything inside.
    /// </summary>
    private bool TreeKey(SettingsEditorViewModel vm, SettingNodeViewModel node, Key key)
    {
        var rows = vm.TreeRows.Rows;
        switch (key)
        {
            case Key.Right when node.HasTreeChildren && !node.IsExpanded:
            case Key.Add when node.HasTreeChildren:
                node.IsExpanded = true;
                return true;
            case Key.Right when node.HasTreeChildren:
                vm.TreeRows.Refresh();
                var at = rows.IndexOf(node);
                if (at >= 0 && at + 1 < rows.Count) SelectRow(rows[at + 1]);
                return true;
            case Key.Left when node.HasTreeChildren && node.IsExpanded:
            case Key.Subtract when node.HasTreeChildren:
                node.IsExpanded = false;
                return true;
            case Key.Left when node.Parent is { } parent && rows.Contains(parent):
                SelectRow(parent);
                return true;
            case Key.Enter when node.HasTreeChildren:
                node.IsExpanded = !node.IsExpanded;
                return true;
            case Key.Multiply when node.HasTreeChildren:
                ExpandAll(node);
                return true;
            default:
                return false;
        }

        static void ExpandAll(SettingNodeViewModel n)
        {
            n.IsExpanded = true;
            foreach (var child in n.TreeChildren ?? []) ExpandAll(child);
        }
    }

    /// <summary>Selects <paramref name="node"/>'s row from the keyboard: the focus goes with it, so the arrow keys go on from there.</summary>
    private void SelectRow(SettingNodeViewModel node)
    {
        if (ViewModel is not { } vm) return;
        vm.Selected = node;
        if (Tree.ContainerFromItem(node) is { } row) row.Focus(NavigationMethod.Directional);
        else Dispatcher.UIThread.Post(() => Tree.ContainerFromItem(node)?.Focus(NavigationMethod.Directional), DispatcherPriority.Loaded);
    }

    /// <summary>A double-click on a class's row expands or collapses it (not on its check box or expander).</summary>
    private void OnTreeDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is not Visual source || source.FindAncestorOfType<ToggleButton>(includeSelf: true) is not null) return;
        if (source.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext is not SettingNodeViewModel { HasTreeChildren: true } node) return;
        node.IsExpanded = !node.IsExpanded;
        e.Handled = true;
    }

    // ------------------------------------------------------------------ the tree's selection

    private bool _syncingTreeSelection;

    /// <summary>
    /// A row clicked or reached with the keys selects its setting. A row that goes (its class collapsed, a filter) leaves
    /// the list with nothing selected: the editor keeps its selection, as a tree keeps a collapsed item selected.
    /// </summary>
    private void OnTreeSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_syncingTreeSelection || ViewModel is not { } vm) return;
        var picked = Tree.SelectedItems?.OfType<SettingNodeViewModel>().ToList() ?? new List<SettingNodeViewModel>();
        if (picked.Count == 0)
        {
            vm.SetSelectedNodes(Array.Empty<SettingNodeViewModel>()); // the last selected row was ⌘-clicked off: the editor keeps its selection, the commands act on it alone
            return;
        }
        // The form follows the row clicked last (the one just added), as long as it is still in the selection.
        if (vm.Selected is null || !picked.Contains(vm.Selected))
            vm.Selected = e.AddedItems.OfType<SettingNodeViewModel>().LastOrDefault() ?? picked[0];
        vm.SetSelectedNodes(picked);
    }

    /// <summary>
    /// The list selects the editor's selection when it has a row (after the rows are brought up to date: the selection may
    /// have just been revealed by expanding its classes), and with <paramref name="scroll"/> scrolls it into view.
    /// </summary>
    private void SyncTreeSelection(bool scroll)
    {
        if (ViewModel is not { } vm) return;
        var syncing = _syncingTreeSelection;
        _syncingTreeSelection = true;
        try
        {
            vm.TreeRows.Refresh();
            var selected = vm.Selected is { } s && vm.TreeRows.Rows.Contains(s) ? s : null;
            // Several rows selected together stay selected while the editor's selection is one of them.
            var keepsSeveral = selected is not null && Tree.SelectedItems is { Count: > 1 } items && items.Contains(selected);
            if (!keepsSeveral && !ReferenceEquals(Tree.SelectedItem, selected)) Tree.SelectedItem = selected;
            if (scroll && selected is not null) Tree.ScrollIntoView(selected);
        }
        finally
        {
            _syncingTreeSelection = syncing;
        }
    }

    /// <summary>⌘F: focus the search box.</summary>
    public void FocusSearch()
    {
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    /// <summary>⌘N: open the New ▾ menu.</summary>
    public void OpenNewMenu() => NewButton.Flyout?.ShowAt(NewButton);

    private void OnKindFilterClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not ToggleButton { Tag: KindFilterViewModel filter } button) return;
        var additive = (LastModifiers & (KeyModifiers.Meta | KeyModifiers.Control)) != 0;
        filter.Toggle(additive);
        button.SetCurrentValue(ToggleButton.IsCheckedProperty, filter.IsChecked);
    }

    private KeyModifiers LastModifiers { get; set; }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        LastModifiers = e.KeyModifiers;
        base.OnKeyDown(e);
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        LastModifiers = e.KeyModifiers;
        base.OnKeyUp(e);
    }

    private SettingsEditorViewModel? _subscribed;
    private NativeMenu? _menu;
    private IDisposable? _menuSubscription;
    private IDisposable? _treeMenuSubscription;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        Detach();
        if (ViewModel is not { } vm) return;
        _subscribed = vm;
        vm.CaretRequested += OnCaretRequested;
        vm.FocusRequested += OnFocusRequested;
        vm.PropertyChanged += OnViewModelPropertyChanged;
        vm.TreeRows.Refreshed += OnTreeRowsRefreshed;
        vm.LayoutRestored += OnLayoutRestored;
        vm.SetClipboardText = text => TopLevel.GetTopLevel(this)?.Clipboard?.SetTextAsync(text) ?? Task.CompletedTask;
        vm.GetClipboardText = () => TopLevel.GetTopLevel(this)?.Clipboard?.TryGetTextAsync() ?? Task.FromResult<string?>(null);
        if (ProvidesDialogs) AttachDialogs(vm);
        SyncTreeSelection(scroll: true);
        _menu = PackageEditorMenu.Build(vm, this, out _menuSubscription);
        PaneMenuItems.Fill(PaneMenu, _menu);
        TreeHost.ContextMenu = PackageEditorTreeMenu.Build(vm, out _treeMenuSubscription);
        LayoutPanels();
    }

    /// <summary>Stops following the view model it showed (its tab's editor was replaced: another profile).</summary>
    private void Detach()
    {
        if (_subscribed is not { } vm) return;
        vm.CaretRequested -= OnCaretRequested;
        vm.FocusRequested -= OnFocusRequested;
        vm.PropertyChanged -= OnViewModelPropertyChanged;
        vm.TreeRows.Refreshed -= OnTreeRowsRefreshed;
        vm.LayoutRestored -= OnLayoutRestored;
        _menuSubscription?.Dispose();
        _menuSubscription = null;
        _treeMenuSubscription?.Dispose();
        _treeMenuSubscription = null;
        TreeHost.ContextMenu = null;
        _menu = null;
        PaneMenu.Items.Clear();
        _subscribed = null;
    }

    private void OnCaretRequested(object? sender, EditorCaretRequest request) =>
        Dispatcher.UIThread.Post(() => FocusScriptAt(request), DispatcherPriority.Loaded);

    private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(SettingsEditorViewModel.ShowTreePanel) or nameof(SettingsEditorViewModel.ShowEditorPanel)) LayoutPanels();
        else if (args.PropertyName == nameof(SettingsEditorViewModel.Selected)) SyncTreeSelection(scroll: true);
    }

    private void OnTreeRowsRefreshed(object? sender, EventArgs e) => SyncTreeSelection(scroll: false);

    private void OnLayoutRestored(object? sender, EventArgs e)
    {
        _treeWidth = DefaultTreeWidth;
        LayoutPanels();
    }

    /// <summary>
    /// The editor was opened (or brought to the front): the keyboard goes to the tree once the pane is shown (the request
    /// waits in the view model while the pane is not made or shown yet).
    /// </summary>
    private void OnFocusRequested(object? sender, EventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is not null) Dispatcher.UIThread.Post(() => TakeKeyboard(), DispatcherPriority.Loaded);
    }

    /// <summary>
    /// The tree's selected row (or the tree) gets the keyboard, unless something in the pane has it already; only on the
    /// editor's request (<see cref="SettingsEditorViewModel.RequestFocus"/>) unless <paramref name="always"/>.
    /// </summary>
    internal void TakeKeyboard(bool always = false)
    {
        if (TopLevel.GetTopLevel(this) is null || ViewModel is not { } vm) return;
        if (!vm.TakeFocusRequest() && !always) return;
        if (FocusedVisual is { } focused && focused.FindAncestorOfType<SettingsEditorView>(includeSelf: true) == this) return;
        // A row (the list itself does not take the keyboard): the selected one, else the first; with no rows, the search box.
        var row = (Tree.SelectedItem is { } item ? Tree.ContainerFromItem(item) : null) ?? Tree.ContainerFromIndex(0);
        if (row?.Focus(NavigationMethod.Directional) != true) SearchBox.Focus();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        // macOS: in a floating window (and the standalone one) the menus are the menu bar's at the top of the screen
        // (ToolHostWindow.UpdateMenuBar), so the pane's own row hides; docked in a session's window it shows.
        PaneMenu.IsVisible = !IsMenuInMenuBar;
        if (ViewModel is { IsFocusRequested: true }) Dispatcher.UIThread.Post(() => TakeKeyboard(), DispatcherPriority.Loaded);
    }

    /// <summary>The pane's menus are its window's menu bar (macOS, in a floating window or the standalone one).</summary>
    internal bool IsMenuInMenuBar => ToolHostWindow.MenusInMenuBar && TopLevel.GetTopLevel(this) is ToolHostWindow or SettingsEditorWindow;

    /// <summary>The pane's own menu row (shown unless the menus are the menu bar's).</summary>
    internal Menu MenuRow => PaneMenu;

    /// <summary>The menus as the pane runs their shortcuts (<see cref="RunMenuShortcut"/>) and shows them in its row.</summary>
    internal NativeMenu? MenuModel => _menu;

    /// <summary>
    /// A copy of the editor's menus (File, Edit, View, Editor, Help) for a window's menu bar (macOS: a floating window
    /// showing the pane, <see cref="ToolHostWindow.UpdateMenuBar"/>), and what stops it following the editor; null
    /// without an editor.
    /// </summary>
    internal (IReadOnlyList<NativeMenuItemBase> Items, IDisposable Subscription)? CreateMenuBarItems()
    {
        if (ViewModel is not { } vm) return null;
        var menu = PackageEditorMenu.Build(vm, this, out var subscription);
        var items = menu.Items.ToList();
        menu.Items.Clear(); // the items move to the window's one menu bar
        return (items, subscription);
    }

    // ------------------------------------------------------------------ dialogs

    /// <summary>The window the pane is in (a floating one, the session's, the standalone one), which owns its dialogs.</summary>
    private Window? OwnerWindow =>
        TopLevel.GetTopLevel(this) as Window
        ?? (Avalonia.Application.Current?.ApplicationLifetime as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)?.MainWindow;

    /// <summary>
    /// The pane gives its editor its dialogs (the session's Package Editor tool does; a standalone window's editor has its
    /// own, from whoever made it). Set before the editor is.
    /// </summary>
    internal bool ProvidesDialogs { get; init; }

    /// <summary>
    /// The editor's questions, prompts, pickers and Package Properties, over the window the pane is in when they open
    /// (those the editor was given already are kept).
    /// </summary>
    private void AttachDialogs(SettingsEditorViewModel editor)
    {
        editor.Ask ??= (question, buttons) => OwnerWindow is { } owner
            ? ScriptDialogs.CreateYesNo(question, buttons.Select((b, i) => new DialogButton(b, IsDefault: i == 0)).ToList()).ShowDialog<int?>(owner)
            : Task.FromResult<int?>(null);
        editor.Prompt ??= (caption, initial) => OwnerWindow is { } owner
            ? ScriptDialogs.CreatePrompt(caption, initial, password: false).ShowDialog<string?>(owner)
            : Task.FromResult<string?>(null);
        editor.ShowPackagePropertiesWindow ??= properties => OwnerWindow is { } owner
            ? new PackagePropertiesWindow { DataContext = properties }.ShowDialog(owner)
            : Task.CompletedTask;
        editor.Pick ??= async (caption, items) =>
            OwnerWindow is { } owner
            && await ScriptDialogs.CreatePick(caption, items.Select(i => new PickItem(i, i)).ToList(), multiple: false).ShowDialog<IReadOnlyList<int>?>(owner) is [var index]
                ? index
                : null;
        editor.PickFile ??= async (title, filters) =>
        {
            if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return null;
            var files = await storage.OpenFilePickerAsync(new Avalonia.Platform.Storage.FilePickerOpenOptions
            {
                Title = title,
                AllowMultiple = false,
                FileTypeFilter = filters.Select(f => new Avalonia.Platform.Storage.FilePickerFileType(f.Name) { Patterns = f.Patterns }).ToList(),
            });
            return files.Count > 0 ? files[0].TryGetLocalPath() : null;
        };
        editor.PickSaveFile ??= async (title, suggested, filters) =>
        {
            if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return null;
            var file = await storage.SaveFilePickerAsync(new Avalonia.Platform.Storage.FilePickerSaveOptions
            {
                Title = title,
                SuggestedFileName = suggested,
                ShowOverwritePrompt = true,
                FileTypeChoices = filters.Select(f => new Avalonia.Platform.Storage.FilePickerFileType(f.Name) { Patterns = f.Patterns }).ToList(),
            });
            return file?.TryGetLocalPath();
        };
    }

    // ------------------------------------------------------------------ the menu's actions

    private double _treeWidth = DefaultTreeWidth;

    /// <summary>View › Panels: the tree and editor columns (the tree keeps its width while hidden).</summary>
    private void LayoutPanels()
    {
        if (ViewModel is not { } vm) return;
        var columns = PanelsGrid.ColumnDefinitions;
        if (columns[1].Width is { IsAbsolute: true, Value: > 0 } width) _treeWidth = width.Value;
        columns[1].Width = !vm.ShowTreePanel ? new GridLength(0)
            : vm.ShowEditorPanel ? new GridLength(_treeWidth) : new GridLength(1, GridUnitType.Star);
        columns[2].Width = vm.ShowTreePanel && vm.ShowEditorPanel ? new GridLength(5) : new GridLength(0);
        columns[3].Width = vm.ShowEditorPanel ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        PanelsSplitter.IsVisible = vm.ShowTreePanel && vm.ShowEditorPanel;
    }

    /// <summary>The tree's right-click menu (<see cref="PackageEditorTreeMenu"/>).</summary>
    internal ContextMenu? TreeMenu => TreeHost.ContextMenu;

    /// <summary>The width of the tree panel (tests).</summary>
    internal GridLength TreeColumnWidth => PanelsGrid.ColumnDefinitions[1].Width;

    private Visual? FocusedVisual => TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Visual;

    /// <summary>The script editor (AvaloniaEdit) that has the focus, or null.</summary>
    private TextEditor? FocusedTextEditor => FocusedVisual?.FindAncestorOfType<TextEditor>(includeSelf: true);

    public void Undo()
    {
        if (FocusedVisual is TextBox box) box.Undo();
        else if (FocusedTextEditor is { } editor) editor.Undo();
        else if (ViewModel is { } vm && vm.UndoCommand.CanExecute(null)) vm.UndoCommand.Execute(null);
    }

    public void Redo()
    {
        if (FocusedVisual is TextBox box) box.Redo();
        else if (FocusedTextEditor is { } editor) editor.Redo();
        else if (ViewModel is { } vm && vm.RedoCommand.CanExecute(null)) vm.RedoCommand.Execute(null);
    }

    public async Task CutAsync()
    {
        if (FocusedVisual is TextBox box) box.Cut();
        else if (FocusedTextEditor is { } editor) editor.Cut();
        else if (ViewModel is { } vm && vm.CutSettingCommand.CanExecute(null)) await vm.CutSettingCommand.ExecuteAsync(null);
    }

    public async Task CopyAsync()
    {
        if (FocusedVisual is TextBox box) box.Copy();
        else if (FocusedVisual is SelectableTextBlock text) text.Copy(); // the Claude chat's messages
        else if (FocusedTextEditor is { } editor) editor.Copy();
        else if (ViewModel is { } vm && vm.CopySettingCommand.CanExecute(null)) await vm.CopySettingCommand.ExecuteAsync(null);
    }

    public async Task PasteAsync()
    {
        if (FocusedVisual is TextBox box) box.Paste();
        else if (FocusedTextEditor is { } editor) editor.Paste();
        else if (ViewModel is { } vm) await vm.PasteSettingCommand.ExecuteAsync(null);
    }

    /// <summary>
    /// Edit › Insert Colour…: the colour picker over the editor, and its colour's name or <c>$RRGGBB</c> typed at the caret
    /// of the text box or script that had the focus (else the script shown first). The word at the caret is the colour
    /// first shown.
    /// </summary>
    public async Task InsertColorAsync()
    {
        var box = FocusedVisual as TextBox;
        var script = box is null ? CurrentScriptEditor : null;
        if (box is null && script is null)
        {
            if (ViewModel is { } vm) vm.StatusText = "Click in a script or a field to insert a colour there.";
            return;
        }
        var text = box?.Text ?? script!.Text ?? "";
        var caret = Math.Clamp(box?.CaretIndex ?? script!.CaretOffset, 0, text.Length);
        var start = caret;
        while (start > 0 && (char.IsLetterOrDigit(text[start - 1]) || text[start - 1] is '$' or '#')) start--;
        if (OwnerWindow is not { } owner) return;
        var picked = await WindowService.PickColorAsync(new ColorPickerViewModel(text[start..caret]), owner);
        if (string.IsNullOrEmpty(picked)) return;
        if (box is not null)
        {
            box.Focus();
            box.CaretIndex = caret;
            box.SelectedText = picked;
        }
        else script!.InsertAt(caret, picked);
    }

    /// <summary>The script editor Find, Find Again and Replace work in: the focused one, else the first one shown.</summary>
    internal ScriptEditor? CurrentScriptEditor =>
        FocusedVisual?.FindAncestorOfType<ScriptEditor>(includeSelf: true)
        ?? this.GetVisualDescendants().OfType<ScriptEditor>().FirstOrDefault(ed => ed.IsEffectivelyVisible);

    public void FindInScript(bool replace)
    {
        if (CurrentScriptEditor is { } editor) editor.OpenFind(replace);
        else if (ViewModel is { } vm) vm.StatusText = "Select a setting with a script to find in it.";
    }

    public void FindAgainInScript()
    {
        if (CurrentScriptEditor is { } editor) editor.FindNext();
    }

    /// <summary>
    /// Puts the caret of the script editor that shows <paramref name="request"/>'s script at its offset: the Script Text
    /// tab's editor (a class's second editor for OnDisable; the options panel's last one for a button's off script).
    /// </summary>
    internal bool FocusScriptAt(EditorCaretRequest request)
    {
        var editors = this.GetVisualDescendants().OfType<ScriptEditor>().Where(ed => ed.IsEffectivelyVisible && !ed.IsReadOnly).ToList();
        if (editors.Count == 0) return false;
        var editor = request.Field switch
        {
            "OnDisable" when editors.Count > 1 => editors[1],
            "off script" => editors[^1],
            _ => editors[0],
        };
        editor.FocusAt(Math.Clamp(request.Offset, 0, editor.Text?.Length ?? 0));
        return true;
    }

    // ------------------------------------------------------------------ drag and drop

    private void OnTreePointerPressed(object? sender, PointerPressedEventArgs e)
    {
        LastModifiers = e.KeyModifiers;
        ResetDrag();
        if (!e.GetCurrentPoint(Tree).Properties.IsLeftButtonPressed || e.Source is not Visual source) return;
        // Not from a row's check box or expander (both toggle buttons).
        if (source.FindAncestorOfType<ToggleButton>(includeSelf: true) is not null) return;
        if (source.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext is not SettingNodeViewModel node) return;
        _dragNode = node;
        _dragStart = e.GetPosition(Tree);
        // A press on one of several selected rows drags them all; the list itself narrows the selection to the pressed row, so take it now.
        var plain = (e.KeyModifiers & (KeyModifiers.Shift | KeyModifiers.Control | KeyModifiers.Meta)) == 0;
        _dragSet = plain && Tree.SelectedItems is { Count: > 1 } selected && selected.Contains(node)
            ? selected.OfType<SettingNodeViewModel>().ToList()
            : null;
    }

    private void OnTreePointerMoved(object? sender, PointerEventArgs e)
    {
        if (_dragNode is null) return;
        if (!e.GetCurrentPoint(Tree).Properties.IsLeftButtonPressed) { ResetDrag(); return; }
        if (!_dragging)
        {
            var delta = e.GetPosition(Tree) - _dragStart;
            if (Math.Abs(delta.X) < 6 && Math.Abs(delta.Y) < 6) return;
            _dragging = true;
            e.Pointer.Capture(Tree);
        }
        var copy = IsCopyDrop(e.KeyModifiers);
        var item = ItemAt(e);
        var valid = item?.DataContext is SettingNodeViewModel target && !ReferenceEquals(target, _dragNode);
        if (!ReferenceEquals(item, _dropItem))
        {
            _dropItem?.Classes.Set("dropTarget", false);
            _dropItem = valid ? item : null;
            _dropItem?.Classes.Set("dropTarget", true);
        }
        Tree.Cursor = new Cursor(!valid ? StandardCursorType.No : copy ? StandardCursorType.DragCopy : StandardCursorType.DragMove);
        e.Handled = true;
    }

    private void OnTreePointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        var dragged = _dragNode;
        var set = _dragSet;
        var drop = _dragging && dragged is not null && e.InitialPressMouseButton == MouseButton.Left;
        var target = ItemAt(e)?.DataContext as SettingNodeViewModel;
        var copy = IsCopyDrop(e.KeyModifiers);
        ResetDrag();
        if (!drop || dragged is null || ReferenceEquals(dragged, target)) return;
        e.Handled = true;
        try { ViewModel?.DropNodes(set ?? new List<SettingNodeViewModel> { dragged }, target, copy); }
        catch (Exception ex) { CrashReporter.Current?.ReportNonFatal("Dropping a setting in the package editor", ex); }
    }

    private void ResetDrag()
    {
        var wasDragging = _dragging;
        _dragNode = null;
        _dragSet = null;
        _dragging = false;
        _dropItem?.Classes.Set("dropTarget", false);
        _dropItem = null;
        if (wasDragging) Tree.Cursor = null;
    }

    private ListBoxItem? ItemAt(PointerEventArgs e) =>
        (Tree.InputHitTest(e.GetPosition(Tree)) as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true);

    /// <summary>Shift (or ⌥/Alt) held while dropping: copy the setting rather than move it.</summary>
    private static bool IsCopyDrop(KeyModifiers modifiers) => (modifiers & (KeyModifiers.Shift | KeyModifiers.Alt)) != 0;
}

/// <summary>A tree row's indent: 16 for each level, as a TreeView's.</summary>
public sealed class TreeIndentConverter : IValueConverter
{
    public static TreeIndentConverter Instance { get; } = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        new Thickness(value is int depth ? depth * 16 : 0, 0, 0, 0);

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>Disabled settings (and the contents of disabled classes) are drawn at half opacity.</summary>
public sealed class GreyedOpacityConverter : IValueConverter
{
    public static GreyedOpacityConverter Instance { get; } = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value is true ? 0.45 : 1.0;

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}
