using AzMud.App.Services;
using AzMud.App.ViewModels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;

namespace AzMud.App.Views;

public partial class SessionsWindow : Window
{
    /// <summary>The drag's data format: the dragged session's name.</summary>
    internal static readonly DataFormat<string> SessionFormat = DataFormat.CreateInProcessFormat<string>("azmud-session");

    // The drag that starts here is done with the pointer captured on the list, not Avalonia's DragDrop: on macOS that
    // starts an NSDraggingSession, and AppKit raises an Objective-C exception setting it up (macOS 27) that ends the app.
    // The drop handlers below stay for drops that arrive as drag-and-drop events.
    private ProfileItemViewModel? _dragItem, _dragged;
    private Point _dragStart;
    private bool _dragging;
    private ListBoxItem? _dropItem;

    public SessionsWindow()
    {
        InitializeComponent();
        ProfileList.DoubleTapped += OnProfileDoubleTapped;
        // cMUD: a double-click on the notes panel opens the Notes to edit them.
        NotesPanel.DoubleTapped += (_, _) => (DataContext as SessionsViewModel)?.EditNotesCommand.Execute(null);
        // cMUD: "click on a session icon and drag it over the folder and release the mouse button to drop the icon into the folder".
        ProfileList.AddHandler(PointerPressedEvent, OnListPointerPressed, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        ProfileList.AddHandler(PointerMovedEvent, OnListPointerMoved, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        ProfileList.AddHandler(PointerReleasedEvent, OnListPointerReleased, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        ProfileList.AddHandler(PointerCaptureLostEvent, (_, _) => ResetListDrag(), Avalonia.Interactivity.RoutingStrategies.Direct);
        ProfileList.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Escape || !_dragging) return;
            ResetListDrag();
            e.Handled = true;
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        ProfileList.Styles.Add(new Style(x => x.OfType<ListBoxItem>().Class("dropTarget").Template().OfType<ContentPresenter>())
        {
            Setters = { new Setter(ContentPresenter.BackgroundProperty, new SolidColorBrush(Color.FromArgb(80, 90, 150, 255))) },
        });
        ProfileList.AddHandler(DragDrop.DragOverEvent, OnListDragOver);
        ProfileList.AddHandler(DragDrop.DropEvent, OnListDrop);
        ProfileList.ContextRequested += OnListContextRequested;
    }

    private SessionsViewModel? _subscribed;

    private SessionsViewModel? ViewModel => DataContext as SessionsViewModel;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        KeyBindings.Clear();
        if (_subscribed is not null) _subscribed.PropertyChanged -= OnViewModelChanged;
        _subscribed = DataContext as SessionsViewModel;
        if (_subscribed is not { } vm) return;
        vm.PropertyChanged += OnViewModelChanged;
        vm.EditNotesRequested += () => NotesBox.Focus();
        vm.Prompt ??= (caption, initial) => ScriptDialogs.CreatePrompt(caption, initial, password: false).ShowDialog<string?>(this);
        KeyBindings.Add(new KeyBinding
        {
            Gesture = new KeyGesture(Key.S, PlatformInfo.IsMacOS ? KeyModifiers.Meta : KeyModifiers.Control),
            Command = vm.SaveCommand,
        });
    }

    /// <summary>
    /// The view model kept the edited session selected (a click on another one asks about the unsaved edits first):
    /// put the list's selection back, which the binding alone does not do for a value it just wrote.
    /// </summary>
    private void OnViewModelChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SessionsViewModel.SelectedProfile) or nameof(SessionsViewModel.SelectedEntry) && sender is SessionsViewModel vm
            && !ReferenceEquals(ProfileList.SelectedItem, vm.SelectedEntry))
            ProfileList.SelectedItem = vm.SelectedEntry;
    }

    private void OnProfileDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (ViewModel is not { } vm) return;
        // cMUD: "Double-click the folder to open it".
        if (EntryAt(e.Source) is SessionFolderItemViewModel folder)
        {
            vm.OpenFolder(folder);
            return;
        }
        if (vm.ConnectCommand.CanExecute(null)) vm.ConnectCommand.Execute(null);
    }

    private static object? EntryAt(object? source) => (source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext;

    // ------------------------------------------------------------------ right-click menus

    private void OnListContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (ViewModel is not { } vm) return;
        var menu = new ContextMenu();
        MenuItem Item(string header, Action action)
        {
            var item = new MenuItem { Header = header };
            item.Click += (_, _) => action();
            return item;
        }
        switch (EntryAt(e.Source))
        {
            case SessionFolderItemViewModel { IsParent: false } folder:
                menu.Items.Add(Item("Open", () => vm.OpenFolder(folder)));
                menu.Items.Add(Item("Rename…", () => vm.RenameFolderCommand.Execute(folder)));
                menu.Items.Add(Item("Delete Folder", () => vm.DeleteFolderCommand.Execute(folder)));
                break;
            case ProfileItemViewModel session:
                var move = new MenuItem { Header = "Move to Folder" };
                foreach (var target in vm.MoveTargets)
                    move.Items.Add(Item(target.Length == 0 ? "(top of the list)" : target.Replace("/", " › "), () => vm.MoveToFolder(session, target)));
                menu.Items.Add(move);
                menu.Items.Add(new Separator());
                menu.Items.Add(Item("New Folder…", () => vm.NewFolderCommand.Execute(null)));
                break;
            default:
                menu.Items.Add(Item("New Folder…", () => vm.NewFolderCommand.Execute(null)));
                break;
        }
        e.Handled = true;
        menu.Open(ProfileList);
    }

    // ------------------------------------------------------------------ drag a session onto a folder

    private void OnListPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        ResetListDrag();
        if (!e.GetCurrentPoint(ProfileList).Properties.IsLeftButtonPressed || EntryAt(e.Source) is not ProfileItemViewModel item) return;
        _dragItem = item;
        _dragStart = e.GetPosition(ProfileList);
    }

    private void OnListPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_dragItem is null) return;
        if (!e.GetCurrentPoint(ProfileList).Properties.IsLeftButtonPressed) { ResetListDrag(); return; }
        if (!_dragging)
        {
            var delta = e.GetPosition(ProfileList) - _dragStart;
            if (Math.Abs(delta.X) < 6 && Math.Abs(delta.Y) < 6) return;
            _dragging = true;
            _dragged = _dragItem;
            e.Pointer.Capture(ProfileList);
        }
        var item = ItemAt(e);
        var valid = item?.DataContext is SessionFolderItemViewModel;
        if (!ReferenceEquals(item, _dropItem))
        {
            _dropItem?.Classes.Set("dropTarget", false);
            _dropItem = valid ? item : null;
            _dropItem?.Classes.Set("dropTarget", true);
        }
        ProfileList.Cursor = new Cursor(valid ? StandardCursorType.DragMove : StandardCursorType.No);
        e.Handled = true;
    }

    private void OnListPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        var session = _dragging ? _dragged : null;
        var folder = ItemAt(e)?.DataContext as SessionFolderItemViewModel;
        ResetListDrag();
        if (session is null || folder is null || ViewModel is not { } vm) return;
        e.Handled = true;
        try { vm.MoveToFolder(session, folder.Path); }
        catch (Exception ex) { CrashReporter.Current?.ReportNonFatal("Dropping a session on a folder", ex); }
    }

    private void ResetListDrag()
    {
        var wasDragging = _dragging;
        _dragItem = null;
        _dragged = null;
        _dragging = false;
        _dropItem?.Classes.Set("dropTarget", false);
        _dropItem = null;
        if (wasDragging) ProfileList.Cursor = null;
    }

    private ListBoxItem? ItemAt(PointerEventArgs e) =>
        (ProfileList.InputHitTest(e.GetPosition(ProfileList)) as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true);

    /// <summary>The session dragged and the folder under the mouse, or null when it is not a session over a folder.</summary>
    private (ProfileItemViewModel Session, SessionFolderItemViewModel Folder)? DropInfo(DragEventArgs e)
    {
        if (ViewModel is not { } vm || e.DataTransfer.TryGetValue(SessionFormat) is not { } name) return null;
        var session = _dragged ?? vm.Profiles.FirstOrDefault(p => p.Name == name);
        return session is not null && EntryAt(e.Source) is SessionFolderItemViewModel folder ? (session, folder) : null;
    }

    private void OnListDragOver(object? sender, DragEventArgs e) =>
        e.DragEffects = DropInfo(e) is not null ? DragDropEffects.Move : DragDropEffects.None;

    private void OnListDrop(object? sender, DragEventArgs e)
    {
        if (ViewModel is not { } vm || DropInfo(e) is not { } info) return;
        vm.MoveToFolder(info.Session, info.Folder.Path);
        e.Handled = true;
    }
}
