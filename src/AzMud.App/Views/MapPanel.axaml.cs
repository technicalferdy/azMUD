using AzMud.App.ViewModels;
using AzMud.Mapper.Model;
using AzMud.Mapper.UI;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace AzMud.App.Views;

/// <summary>
/// View glue for the mapper panel: double-click walking, the context menus (view and edit mode), label and room editing
/// from the map, the toolbar's drop-downs (the trackers of Set current location, the zoom sizes, ⋯), the hovered control's
/// hint in the status bar, the nearby pane (its width, clicks and menus), the search field's keys, the viewport size and
/// the theme palette.
/// </summary>
public partial class MapPanel : UserControl
{
    public MapPanel()
    {
        InitializeComponent();
        _simple = new MapSimpleLayout(this);
        MapCanvas.WalkToRequested += (_, e) =>
        {
            if (!_simple.GoTo(e.Room.Id)) ViewModel?.WalkTo(e.Room.Id);
        };
        MapCanvas.RoomEditRequested += (_, e) => _ = ViewModel?.EditRoomAsync(e.Room.Id);
        MapCanvas.RoomClicked += (_, e) => ViewModel?.FinishRelink(e.Room.Id);
        MapCanvas.LabelEditRequested += OnLabelEditRequested;
        MapCanvas.MapContextRequested += OnMapContextRequested;
        MapCanvas.SizeChanged += (_, e) =>
        {
            if (ViewModel is { } vm && e.NewSize.Width > 0) vm.ViewportSize = e.NewSize;
        };
        MapCanvas.SizeChanged += (_, e) => SearchResultsPanel.Width = Math.Max(160, Math.Min(300, e.NewSize.Width - 16));
        SearchBox.KeyDown += OnSearchKeyDown;
        TrackerMenuButton.Click += (_, _) => OpenMenu(TrackerMenuButton, ViewModel is { } vm ? TrackerItems(vm) : []);
        ZoomMenuButton.Click += (_, _) => OpenMenu(ZoomMenuButton, ViewModel is { } vm ? ZoomItems(vm) : []);
        MoreButton.Click += (_, _) => OpenMenu(MoreButton, ViewModel is { } vm ? [.. MoreItems(vm), new Separator(), _simple.LayoutItem()] : []);
        TrackerPicker.DropDownOpened += (_, _) =>
        {
            ViewModel?.RefreshTrackers();
            _trackerBeforeDropDown = ViewModel?.SelectedTracker;
        };
        // "Select tracking location": the map shows the tracker chosen from the list.
        TrackerPicker.DropDownClosed += (_, _) =>
        {
            if (ViewModel is { SelectedTracker: { } chosen } vm && chosen != _trackerBeforeDropDown) vm.ShowTracker(chosen);
        };
        NearbyList.Tapped += (_, _) => ViewModel?.ShowNearbyCommand.Execute(NearbyList.SelectedItem as NearbyRoom);
        NearbyList.DoubleTapped += (_, _) => ViewModel?.WalkToNearbyCommand.Execute(NearbyList.SelectedItem as NearbyRoom);
        FavoritesList.Tapped += (_, _) => ViewModel?.ShowFavorite(FavoritesList.SelectedItem as FavoriteItem);
        FavoritesList.DoubleTapped += (_, _) => ViewModel?.WalkToFavorite(FavoritesList.SelectedItem as FavoriteItem);
        FavoritesList.ContextRequested += OnFavoriteContextRequested;
        PaneSplitter.DragCompleted += (_, _) => _paneWidth = MapArea.ColumnDefinitions[0].ActualWidth;
        AddHandler(PointerMovedEvent, OnPanelPointerMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
        PointerExited += (_, _) => SetHint("");
        ActualThemeVariantChanged += (_, _) => ApplyTheme();
        KeyDown += OnPanelKeyDown;
    }

    /// <summary>The simple layout (one search, places, Go and Stop over the map), which hides cMUD's rows while it is on.</summary>
    private readonly MapSimpleLayout _simple;

    /// <summary>The side pane's width while it is shown (the splitter changes it).</summary>
    private double _paneWidth = 200;

    /// <summary>The status bar's tracker as its drop-down opened.</summary>
    private MapTracker? _trackerBeforeDropDown;

    private MapperViewModel? ViewModel => DataContext as MapperViewModel;

    private MapperViewModel? _subscribed;

    /// <summary>
    /// The panel's menu bar (cMUD's AutoMapper window menus). Hidden in a floating window on macOS, whose menu bar at the
    /// top of the screen has a copy of it (<see cref="ToolHostWindow.UpdateMenuBar"/>).
    /// </summary>
    public Menu Menu => MapMenu;

    /// <summary>Edit › Find Room, the toolbar's Search map for room: focuses the search field over the map.</summary>
    private void OnFindRoomRequested(object? sender, EventArgs e)
    {
        if (_simple.FocusFind()) return;
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    // ------------------------------------------------------------------ status bar hint

    /// <summary>
    /// cMUD shows the hint of the control under the pointer in the status bar: the tooltip of the hovered button (or of
    /// its nearest parent with one), nothing over the map itself.
    /// </summary>
    private void OnPanelPointerMoved(object? sender, PointerEventArgs e) => SetHint(HintAt(e.Source as Visual));

    /// <summary>The hint for a control under the pointer: its tooltip, or its nearest parent's; "" over the map.</summary>
    internal string HintAt(Visual? visual)
    {
        for (var v = visual; v is not null && !ReferenceEquals(v, this); v = v.GetVisualParent())
        {
            if (ReferenceEquals(v, MapCanvas)) return "";
            if (v is Control c && ToolTip.GetTip(c) is string { Length: > 0 } tip) return tip;
        }
        return "";
    }

    private void SetHint(string hint)
    {
        if (ViewModel is { } vm && vm.HintText != hint) vm.HintText = hint;
    }

    // ------------------------------------------------------------------ side pane

    /// <summary>Shows or hides the side pane's column (keeping the width the splitter gave it).</summary>
    private void UpdateSidePane()
    {
        var show = ViewModel is { ShowSidePane: true, HasMap: true };
        var column = MapArea.ColumnDefinitions[0];
        if (!show && column.ActualWidth > 0) _paneWidth = column.ActualWidth;
        column.MinWidth = show ? 150 : 0;
        column.MaxWidth = show ? 420 : 0;
        column.Width = new GridLength(show ? _paneWidth : 0);
        SidePane.IsVisible = show;
        PaneSplitter.IsVisible = show;
    }

    private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MapperViewModel.ShowSidePane) or nameof(MapperViewModel.HasMap)) UpdateSidePane();
    }

    private void OnFavoriteContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (ViewModel is not { } vm) return;
        var item = (e.Source as Visual)?.GetSelfAndVisualAncestors().OfType<ListBoxItem>().FirstOrDefault()?.DataContext as FavoriteItem
                   ?? FavoritesList.SelectedItem as FavoriteItem;
        if (item is null) return;
        FavoritesList.SelectedItem = item;
        OpenMenu(FavoritesList, FavoriteMenu(vm, item), PlacementMode.Pointer);
        e.Handled = true;
    }

    /// <summary>A favourite's menu (the Favorites tab): Show on Map, Walk To Room, Rename…, Remove; a folder's Rename, Remove.</summary>
    internal static List<Control> FavoriteMenu(MapperViewModel vm, FavoriteItem item) => item.IsFolder
        ?
        [
            Item("Rename Folder…", () => _ = vm.RenameFavoriteAsync(item)),
            Item("Remove Folder", () => vm.RemoveFavorite(item)),
        ]
        :
        [
            Item("Show on Map", () => vm.ShowFavorite(item)),
            Item("Walk To Room", () => vm.WalkToFavorite(item)),
            new Separator(),
            Item("Rename…", () => _ = vm.RenameFavoriteAsync(item)),
            Item("Remove", () => vm.RemoveFavorite(item)),
        ];

    // ------------------------------------------------------------------ toolbar drop-downs

    private static void OpenMenu(Control owner, List<Control> items, PlacementMode placement = PlacementMode.BottomEdgeAlignedLeft)
    {
        if (items.Count == 0) return;
        var menu = new ContextMenu { ItemsSource = items, Placement = placement };
        menu.Closed += (_, _) => owner.ContextMenu = null;
        owner.ContextMenu = menu;
        menu.Open(owner);
    }

    /// <summary>
    /// Set current location's drop-down: the trackers (this session first, the other sessions on the map, the location
    /// markers), the chosen one checked; choosing one makes it the one the button moves.
    /// </summary>
    internal static List<Control> TrackerItems(MapperViewModel vm)
    {
        vm.RefreshTrackers();
        var items = new List<Control>();
        MapTrackerKind? kind = null;
        foreach (var tracker in vm.Trackers)
        {
            if (kind is not null && kind != tracker.Kind) items.Add(new Separator());
            kind = tracker.Kind;
            var t = tracker;
            var item = Radio(tracker.Text, ReferenceEquals(tracker, vm.SelectedTracker), () => vm.SelectTrackerCommand.Execute(t));
            if (vm.TrackerRoom(tracker) is var room and >= 0 && vm.Map?.Database.GetRoom(room) is { } r) ToolTip.SetTip(item, "In " + RoomTitle(r));
            items.Add(item);
        }
        return items;
    }

    /// <summary>
    /// Zoom Out's drop-down: cMUD's sizes with the current one checked (a size that is none of them is listed in order and
    /// checked), then Zoom to Fit (the level) and Zone Overview (the whole zone).
    /// </summary>
    internal static List<Control> ZoomItems(MapperViewModel vm)
    {
        var items = new List<Control>();
        foreach (var choice in vm.ZoomChoices)
        {
            var percent = choice.Percent;
            items.Add(Radio(choice.Text, choice.IsCurrent, () => vm.SetZoomCommand.Execute(percent)));
        }
        items.Add(new Separator());
        items.Add(Item("Zoom to Fit", () => vm.ZoomToFitCommand.Execute(null)));
        items.Add(Item("Zone Overview", () => vm.ZoneOverviewCommand.Execute(null)));
        return items;
    }

    /// <summary>⋯: azMUD's view options without a cMUD toolbar button.</summary>
    internal static List<Control> MoreItems(MapperViewModel vm) =>
    [
        Item("Find Room… (Ctrl-F)", () => vm.FindRoomCommand.Execute(null)),
        new Separator(),
        Item("Centre on My Location", () => vm.CenterOnMeCommand.Execute(null)),
        Check("Keep My Location Centred", vm.FollowCurrentRoom, () => vm.ToggleFollowCurrentRoomCommand.Execute(null)),
        new Separator(),
        Item("Zone Properties…", () => vm.EditZoneCommand.Execute(null)),
        new Separator(),
        Item("Map Preferences…", () => vm.ShowPreferencesCommand.Execute(null)),
    ];

    private static MenuItem Radio(string header, bool isChecked, Action action)
    {
        var item = Item(header, action);
        item.ToggleType = MenuItemToggleType.Radio;
        item.IsChecked = isChecked;
        return item;
    }

    // ------------------------------------------------------------------ keys

    /// <summary>
    /// cMUD's mapper keys (Ctrl on every platform, as in cMUD, so they do not clash with the Cmd shortcuts on macOS):
    /// Ctrl-F find, Ctrl-G merge, Ctrl-M move, Ctrl-O map properties, Ctrl-P room (or link) properties, Ctrl-Q centre on the
    /// selected room, Ctrl-R relink the selected link, Ctrl-W centre on the current room (Ctrl-Z stays Undo on Windows and Linux, so Move Rooms to Zone has no key);
    /// with Zone › Keyboard Creation on, the keypad's direction keys move and create rooms.
    /// </summary>
    private void OnPanelKeyDown(object? sender, KeyEventArgs e)
    {
        if (ViewModel is not { } vm || e.Handled || e.Source is TextBox) return;
        if (e.KeyModifiers == KeyModifiers.Control)
        {
            System.Windows.Input.ICommand? command = e.Key switch
            {
                Key.F => vm.FindRoomCommand,
                Key.G => vm.MergeSelectionCommand,
                Key.M => vm.MoveSelectionCommand,
                Key.O => vm.ShowMapPropertiesCommand,
                Key.P => vm.RoomPropertiesCommand,
                Key.Q => vm.CenterOnSelectedCommand,
                Key.R => vm.RelinkSelectionCommand,
                Key.W => vm.CenterOnMeCommand,
                _ => null,
            };
            if (command is null || !vm.HasMap) return;
            if (command.CanExecute(null)) command.Execute(null);
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Escape && vm.RelinkExitId >= 0)
        {
            vm.CancelRelink();
            e.Handled = true;
            return;
        }
        if (vm.KeyboardCreation && e.KeyModifiers == KeyModifiers.None && KeypadDirection(e.Key) is { } dir)
        {
            vm.KeyboardMove(dir);
            e.Handled = true;
        }
    }

    /// <summary>The compass direction of a keypad key (8 north, 3 south-east…), or null.</summary>
    internal static MapDir? KeypadDirection(Key key) => key switch
    {
        Key.NumPad8 => MapDir.North,
        Key.NumPad2 => MapDir.South,
        Key.NumPad6 => MapDir.East,
        Key.NumPad4 => MapDir.West,
        Key.NumPad9 => MapDir.NorthEast,
        Key.NumPad7 => MapDir.NorthWest,
        Key.NumPad3 => MapDir.SouthEast,
        Key.NumPad1 => MapDir.SouthWest,
        _ => null,
    };

    /// <summary>The map control (for tests and the screenshot tour).</summary>
    public MapView MapView => MapCanvas;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        AzMud.App.Themes.DesktopThemes.Changed -= ApplyTheme;
        AzMud.App.Themes.DesktopThemes.Changed += ApplyTheme;
        ApplyTheme();
        // macOS: in a floating window the menus are the menu bar's at the top of the screen (ToolHostWindow.UpdateMenuBar
        // copies them from this one), so the panel's own row hides; it stays in the tree, its bindings and #MENU live.
        MapMenu.IsVisible = !(ToolHostWindow.MapMenuInMenuBar && TopLevel.GetTopLevel(this) is ToolHostWindow);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        AzMud.App.Themes.DesktopThemes.Changed -= ApplyTheme;
    }

    /// <summary>Hands the theme's map palette (the <c>Map*Brush</c> resources) to the view model.</summary>
    private void ApplyTheme()
    {
        if (ViewModel is { } vm && TopLevel.GetTopLevel(this) is not null) vm.Theme = MapTheme.FromResources(this);
    }

    private void OnSearchKeyDown(object? sender, KeyEventArgs e)
    {
        if (ViewModel is not { } vm) return;
        switch (e.Key)
        {
            case Key.Enter when vm.SearchResults.Count > 0:
                vm.ShowResultCommand.Execute(vm.SearchResults[0]);
                e.Handled = true;
                break;
            case Key.Escape:
                vm.CloseSearchCommand.Execute(null);
                MapCanvas.Focus();
                e.Handled = true;
                break;
        }
    }

    private void OnLabelEditRequested(object? sender, MapLabelEventArgs e)
    {
        if (ViewModel is not { } vm) return;
        if (e.Label is { } label) _ = vm.EditLabelAsync(label.Id);
        else _ = vm.AddLabelAsync(e.MapPosition);
    }

    // ------------------------------------------------------------------ context menu

    private void OnMapContextRequested(object? sender, MapContextEventArgs e)
    {
        if (ViewModel is not { } vm) return;
        List<Control> items;
        if (e.Room is not null)
        {
            // cMUD's room menu, in its order (the same with the map locked: what changes the map is greyed out).
            items = RoomItems(vm, e, this.TryFindResource("MapIconRoomProperties", out var icon) ? icon as Geometry : null);
        }
        else if (e.Exit is not null)
        {
            items = LinkItems(vm, e);
        }
        else
        {
            items = vm.EditMode ? EditItems(vm, e) : [];
            if (items.Count > 0) items.Add(new Separator());
            items.Add(Item(vm.UndoText, () => vm.UndoCommand.Execute(null), vm.UndoCommand.CanExecute(null)));
            items.Add(Item(vm.RedoText, () => vm.RedoCommand.Execute(null), vm.RedoCommand.CanExecute(null)));
            items.Add(new Separator());
            items.Add(Item("Centre on My Location", () => vm.CenterOnMeCommand.Execute(null)));
            items.Add(Item("Zoom to Fit", () => vm.ZoomToFitCommand.Execute(null)));
            items.Add(Item("Zone Overview", () => vm.ZoneOverviewCommand.Execute(null)));
            items.Add(Check("Edit map", vm.EditMode, () => vm.EditMode = !vm.EditMode));
        }

        var menu = new ContextMenu { ItemsSource = items, Placement = PlacementMode.Pointer };
        menu.Closed += (_, _) => MapCanvas.ContextMenu = null;
        MapCanvas.ContextMenu = menu;
        menu.Open(MapCanvas);
    }

    /// <summary>
    /// cMUD's room menu, in cMUD's order: Set Current Position, Center | Cut, Copy, Paste | Speedwalk to room, Save path to
    /// room, Highlight path | Add to favorites, Set portal, Merge rooms (Ctrl+G), Execute Room Script, Delete Room (Del) |
    /// Label ▸ (None | the eight sides | Middle), azMUD's own editing items in one submenu (No Portal and No Recall among
    /// them), Edit map, and Properties (Ctrl+P) last, as in cMUD. What changes the map (Cut, Paste, Add to favorites, Set portal, Merge rooms, Delete Room, Label) is
    /// disabled while Edit map is off, its tooltip saying so.
    /// </summary>
    internal static List<Control> RoomItems(MapperViewModel vm, MapContextEventArgs e, Geometry? propertiesIcon = null)
    {
        var items = new List<Control>();
        var view = vm.View;
        if (e.Room is not { } room || vm.Map is not { } map) return items;
        var db = map.Database;
        var id = room.Id;
        var linkFrom = view.SelectedRoomId;
        if (!view.SelectedRoomIds.Contains(id)) view.Select(id);
        var targets = vm.TargetRooms(id);
        var edit = vm.CanEditMap;
        var at = e.MapPosition;
        MenuItem Edit(string header, Action action, bool enabled = true, KeyGesture? key = null)
        {
            var item = Item(header, action, enabled && edit);
            if (key is not null) item.InputGesture = key;
            if (!edit)
            {
                ToolTip.SetTip(item, MapperViewModel.LockedHint);
                ToolTip.SetShowOnDisabled(item, true);
            }
            return item;
        }

        items.Add(Item("Set Current Position", () => vm.Teleport(id)));
        items.Add(Item("Center", () => vm.CenterOnRoom(id)));
        items.Add(new Separator());
        items.Add(Edit("Cut", () => vm.CutRooms(id)));
        items.Add(Item("Copy", () => vm.CopyRooms(id)));
        items.Add(Edit("Paste", () => vm.PasteRooms(at), vm.HasRoomClipboard));
        items.Add(new Separator());
        items.Add(Item("Speedwalk to room", () => vm.WalkTo(id)));
        items.Add(Item("Save path to room", () => _ = vm.SavePathToRoomAsync(id)));
        items.Add(Item("Highlight path", () => vm.HighlightPathTo(id)));
        items.Add(new Separator());
        items.Add(Edit("Add to favorites", () => _ = vm.AddToFavoritesAsync(id)));
        items.Add(Edit("Set portal", () => _ = vm.SetPortalAsync(id)));
        items.Add(Edit("Merge rooms", () => vm.MergeRooms(id), vm.CanMergeRooms(id) || !edit, new KeyGesture(Key.G, KeyModifiers.Control)));
        items.Add(Item("Execute Room Script", () => vm.ExecuteRoomScript(id)));
        items.Add(Edit(targets.Count > 1 ? $"Delete {targets.Count} Rooms" : "Delete Room", () => vm.DeleteSelectionCommand.Execute(null),
            key: new KeyGesture(Key.Delete)));
        items.Add(new Separator());
        var labels = new List<Control>();
        foreach (var (text, position) in MapperViewModel.LabelPositions)
        {
            if (position == MapDir.North || position == MapDir.Other) labels.Add(new Separator());
            var pos = position;
            var radio = Radio(text, room.LabelDir == pos || pos == MapDir.None && room.LabelDir is not (>= MapDir.North and <= MapDir.NorthWest or MapDir.Other),
                () => vm.SetLabelPosition(id, pos));
            radio.IsEnabled = edit;
            labels.Add(radio);
        }
        var label = Submenu("Label", labels);
        label.IsEnabled = edit;
        if (!edit)
        {
            ToolTip.SetTip(label, MapperViewModel.LockedHint);
            ToolTip.SetShowOnDisabled(label, true);
        }
        items.Add(label);

        // azMUD's own editing items, after cMUD's.
        var more = new List<Control>
        {
            Submenu("Colour", vm.RoomColors.Select(c => (Control)Swatch(c, () => vm.SetRoomColor(id, c.Color)))),
            Submenu("Kind", vm.RoomKinds.Select(k => (Control)Check(k.Name.Length > 0 ? k.Name : $"Kind {k.Id}", room.KindId == k.Id, () => vm.SetRoomKind(id, k.Id)))),
        };
        if (linkFrom >= 0 && linkFrom != id && db.GetRoom(linkFrom) is { } from)
            more.Add(Item($"Link from {RoomTitle(from)}", () => vm.LinkRoomsBetween(linkFrom, id)));
        var exits = db.ExitsFrom(id).ToList();
        if (exits.Count > 0) more.Add(Submenu("Unlink", exits.Select(x => (Control)Item(ExitTitle(db, x), () => vm.DeleteLink(x.Id)))));
        var zones = vm.Zones.Where(z => z.Id != room.ZoneId).Select(z => (Control)Item(z.Name, () => vm.MoveRoomsToZone(id, z.Id))).ToList();
        zones.Insert(0, Item("New Zone…", () => _ = vm.MoveRoomsToNewZoneAsync(id)));
        if (zones.Count > 1) zones.Insert(1, new Separator());
        more.Add(Submenu("Move to Zone", zones));
        more.Add(Item(targets.Count > 1 ? $"Move {targets.Count} Rooms…" : "Move…", () => _ = vm.MoveRoomsAsync(id)));
        // No Portal / No Recall / Maze: words in the room's flags (%roomflags) the path finder and walks follow.
        more.Add(new Separator());
        foreach (var type in new[] { PortalType.Portal, PortalType.Recall })
        {
            var flag = Check(MapperViewModel.TravelFlagName(type), vm.HasTravelFlag(id, type), () => _ = vm.ToggleTravelFlagAsync(id, type));
            ToolTip.SetTip(flag, !edit ? MapperViewModel.LockedHint
                : type == PortalType.Recall ? "Paths do not recall (recall, home) from this room; stored in its flags (%roomflags) as NoRecall"
                : "Paths do not use portal items (port …) from this room; stored in its flags (%roomflags) as NoPortal");
            ToolTip.SetShowOnDisabled(flag, true);
            more.Add(flag);
        }
        var maze = Check("Maze", vm.HasMaze(id), () => vm.ToggleMaze(id));
        ToolTip.SetTip(maze, !edit ? MapperViewModel.LockedHint
            : "Part of a maze: paths avoid it, and walks stop there for you to find the way through; stored in its flags (%roomflags) as Maze");
        ToolTip.SetShowOnDisabled(maze, true);
        more.Add(maze);
        foreach (var c in more) c.IsEnabled = edit;
        more.Add(new Separator());
        more.Add(Item("Edit Room Script…", () => vm.EditRoomScript(id))); // the session's settings, not the map
        items.Add(new Separator());
        items.Add(Submenu("Edit", more));
        items.Add(Check("Edit map", vm.EditMode, () => vm.EditMode = !vm.EditMode));
        // Properties is the menu's last item, as in cMUD.
        items.Add(new Separator());
        var properties = Item("Properties", () => _ = vm.EditRoomAsync(id));
        properties.InputGesture = new KeyGesture(Key.P, KeyModifiers.Control);
        if (propertiesIcon is not null) properties.Icon = new PathIcon { Data = propertiesIcon, Width = 14, Height = 14 };
        items.Add(properties);
        return items;
    }

    /// <summary>
    /// cMUD's link menu (a link or a stub), in its order: Delete link (Del), Relink Link (Ctrl+R) | One way, Door |
    /// Add bend, Delete bend, then azMUD's own items (the door kind and name, the other half's one way, Straighten) in the
    /// Edit submenu, Edit map, and Properties (Ctrl+P) last. What changes the map is disabled while Edit map is off.
    /// </summary>
    internal static List<Control> LinkItems(MapperViewModel vm, MapContextEventArgs e)
    {
        var items = new List<Control>();
        var view = vm.View;
        if (e.Exit is not { } exit || vm.Map is not { } map) return items;
        var db = map.Database;
        if (e.BendIndex is { } bend) view.SelectBend(exit.Id, bend);
        else view.SelectExit(exit.Id);
        var edit = vm.CanEditMap;
        MenuItem Edit(string header, Action action, bool enabled = true, KeyGesture? key = null)
        {
            var item = Item(header, action, enabled && edit);
            if (key is not null) item.InputGesture = key;
            if (!edit)
            {
                ToolTip.SetTip(item, MapperViewModel.LockedHint);
                ToolTip.SetShowOnDisabled(item, true);
            }
            return item;
        }
        MenuItem EditCheck(string header, bool isChecked, Action action, bool enabled = true)
        {
            var item = Edit(header, action, enabled);
            item.ToggleType = MenuItemToggleType.CheckBox;
            item.IsChecked = isChecked;
            return item;
        }
        var reverse = db.Exits.Get(exit.ReverseId) is { } r && r.FromId == exit.ToId ? r : null;
        var fromName = RoomTitle(db.GetRoom(exit.FromId));
        var toName = exit.IsStub ? "(unexplored)" : RoomTitle(db.GetRoom(exit.ToId));
        var drawn = view.LinkVisualOf(exit.Id) is not null;

        items.Add(Edit("Delete link", () => vm.DeleteLink(exit.Id), key: new KeyGesture(Key.Delete)));
        items.Add(Edit("Relink Link", () => vm.StartRelink(exit.Id), key: new KeyGesture(Key.R, KeyModifiers.Control)));
        items.Add(new Separator());
        items.Add(EditCheck("One way", reverse is null, () =>
        {
            if (reverse is null) vm.SetTwoWay(exit.Id);
            else vm.SetOneWay(exit.Id);
        }, !exit.IsStub));
        var door = exit.Kind is { IsDoor: true } || exit.Kind is { IsLocked: true };
        items.Add(EditCheck("Door", door, () => vm.SetDoor(exit.Id, door ? DoorKind.None : DoorKind.Door)));
        items.Add(new Separator());
        var at = e.MapPosition;
        items.Add(Edit("Add bend", () => vm.AddBendAt(exit.Id, at), drawn));
        items.Add(Edit("Delete bend", () =>
        {
            if (e.BendIndex is { } index) vm.RemoveBend(exit.Id, index);
            else if (exit.Bends.Count > 0) vm.RemoveBend(exit.Id, NearestBend(exit, at));
        }, drawn && exit.Bends.Count > 0));

        // azMUD's own, after cMUD's.
        var kind = exit.Kind is { IsLocked: true } ? DoorKind.Locked : door ? DoorKind.Door : DoorKind.None;
        var more = new List<Control>
        {
            Header($"{fromName} {(reverse is null ? "→" : "↔")} {toName}"),
            new Separator(),
            Check("No Door", kind == DoorKind.None, () => vm.SetDoor(exit.Id, DoorKind.None)),
            Check("Door", kind == DoorKind.Door, () => vm.SetDoor(exit.Id, DoorKind.Door)),
            Check("Locked Door", kind == DoorKind.Locked, () => vm.SetDoor(exit.Id, DoorKind.Locked)),
            Item(exit.DoorName.Length > 0 ? $"Door Name ({exit.DoorName})…" : "Door Name…", () => _ = vm.EditDoorNameAsync(exit.Id)),
        };
        if (reverse is not null)
        {
            more.Add(new Separator());
            more.Add(Item($"One Way: {toName} → {fromName}", () => vm.SetOneWay(reverse.Id)));
        }
        if (drawn) more.Add(Item("Straighten Link", () => vm.StraightenLink(exit.Id), exit.Bends.Count > 0));
        foreach (var c in more.OfType<MenuItem>().Skip(1)) c.IsEnabled = c.IsEnabled && edit;
        items.Add(new Separator());
        items.Add(Submenu("Edit", more));
        items.Add(Check("Edit map", vm.EditMode, () => vm.EditMode = !vm.EditMode));
        // Properties last, as in cMUD's link menu.
        items.Add(new Separator());
        var properties = Item("Properties", () => _ = vm.EditRoomAsync(exit.FromId, exit.Id));
        properties.InputGesture = new KeyGesture(Key.P, KeyModifiers.Control);
        items.Add(properties);
        return items;
    }

    /// <summary>The index of the bend nearest a map point.</summary>
    private static int NearestBend(MapExit exit, Point at)
    {
        var best = 0;
        var bestDistance = double.MaxValue;
        for (var i = 0; i < exit.Bends.Count; i++)
        {
            var b = exit.Bends[i];
            var d = (b.X - at.X) * (b.X - at.X) + (b.Y - at.Y) * (b.Y - at.Y);
            if (d < bestDistance) (best, bestDistance) = (i, d);
        }
        return best;
    }

    /// <summary>The edit-mode menu for a label or empty space.</summary>
    private static List<Control> EditItems(MapperViewModel vm, MapContextEventArgs e)
    {
        var items = new List<Control>();
        var view = vm.View;
        var map = vm.Map;
        if (map is null) return items;
        var db = map.Database;

        if (e.Label is { } label)
        {
            view.SelectLabel(label.Id);
            items.Add(Header($"Label “{label.Text}”"));
            items.Add(new Separator());
            items.Add(Item("Edit Text…", () => _ = vm.EditLabelAsync(label.Id)));
            items.Add(Item("Delete Label", () => vm.DeleteLabel(label.Id)));
            return items;
        }

        var at = e.MapPosition;
        items.Add(Item("Add Room Here", () => vm.CreateRoomAt(at)));
        if (vm.HasRoomClipboard) items.Add(Item("Paste Here", () => vm.PasteRooms(at)));
        items.Add(Item("Add Label Here…", () => _ = vm.AddLabelAsync(at)));
        items.Add(Item("Zone Properties…", () => _ = vm.EditZoneAsync()));
        items.Add(Item("Zone Script…", () => vm.EditZoneScript()));
        if (view.SelectedRoomIds.Count + view.SelectedExitIds.Count + view.SelectedLabelIds.Count > 0)
            items.Add(Item("Delete Selection", () => vm.DeleteSelectionCommand.Execute(null)));
        return items;
    }

    private static string RoomTitle(MapRoom? room) =>
        room is null ? "?" : room.Name.Length > 0 ? room.Name : "Room " + room.Id;

    private static string ExitTitle(MapDatabase db, MapExit exit)
    {
        var dir = exit.Command.Length > 0 ? exit.Command : exit.Direction.LongName();
        return exit.IsStub ? $"{dir} (unexplored)" : $"{dir} → {RoomTitle(db.GetRoom(exit.ToId))}";
    }

    private static MenuItem Header(string text) => new() { Header = text, IsEnabled = false };

    private static MenuItem Item(string header, Action action, bool enabled = true)
    {
        var item = new MenuItem { Header = header, IsEnabled = enabled };
        item.Click += (_, _) => action();
        return item;
    }

    private static MenuItem Check(string header, bool isChecked, Action action)
    {
        var item = Item(header, action);
        item.ToggleType = MenuItemToggleType.CheckBox;
        item.IsChecked = isChecked;
        return item;
    }

    private static MenuItem Submenu(string header, IEnumerable<Control> children) =>
        new() { Header = header, ItemsSource = children.ToList() };

    private static MenuItem Swatch(RoomColorChoice choice, Action action)
    {
        var item = Item(choice.Name, action);
        item.Icon = new Rectangle
        {
            Width = 12, Height = 12, Fill = choice.Brush, Stroke = Brushes.Gray, StrokeThickness = 1,
        };
        return item;
    }

    /// <summary>Menu entries of the last context menu (tests).</summary>
    internal IEnumerable<MenuItem> ContextMenuItems =>
        MapCanvas.ContextMenu?.ItemsSource?.OfType<MenuItem>() ?? [];

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_subscribed is not null)
        {
            _subscribed.FindRoomRequested -= OnFindRoomRequested;
            _subscribed.PropertyChanged -= OnViewModelPropertyChanged;
            if (_subscribed.MenuPathInvoker == InvokeMenuPath) _subscribed.MenuPathInvoker = null;
        }
        _subscribed = ViewModel;
        if (_subscribed is not null)
        {
            _subscribed.FindRoomRequested += OnFindRoomRequested;
            _subscribed.PropertyChanged += OnViewModelPropertyChanged;
            _subscribed.MenuPathInvoker = InvokeMenuPath;
        }
        UpdateSidePane();
        if (ViewModel is { } vm && MapCanvas.Bounds.Width > 0) vm.ViewportSize = MapCanvas.Bounds.Size;
        ApplyTheme();
    }

    /// <summary>
    /// #MENU {mapper|…}: the map menu's item with these captions (case, "…" and access keys ignored) is run as a click
    /// would run it (the menu is searched while it is hidden too, in a floating window on macOS). False when there is no
    /// such item, or it is disabled.
    /// </summary>
    private bool InvokeMenuPath(IReadOnlyList<string> path)
    {
        static string Key(object? header) => new string((header as string ?? "").Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
        IEnumerable<object?> items = MapMenu.Items;
        MenuItem? item = null;
        foreach (var caption in path)
        {
            item = items.OfType<MenuItem>().FirstOrDefault(m => Key(m.Header) == Key(caption));
            if (item is null) return false;
            items = item.Items;
        }
        return item is not null && NativeMenuMirror.Run(item);
    }

    /// <summary>Raises a menu item's click (tests).</summary>
    internal static void Click(MenuItem item) => item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
}
