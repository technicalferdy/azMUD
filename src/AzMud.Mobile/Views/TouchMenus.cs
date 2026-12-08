using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace AzMud.Mobile.Views;

/// <summary>
/// Menus a finger can scroll: Avalonia chooses a menu item when the finger lifts over it, so a drag across a menu (to
/// scroll a long one, or a change of mind) chose whatever item it ended on and closed the menu. Here a lift that has moved
/// more than a few points since the finger came down does nothing: only a tap chooses an item. A menu still closes when
/// the screen is touched outside it.
/// <para>Menus opened by pressing and holding (a saved session's Reset Session…, the Vitals' sizes…) stay open once the
/// finger lets go or moves: until it lifts, what it does goes to nothing (not a scroll of the list behind, not a tap on
/// the thing held, which would open it and close the menu).</para>
/// </summary>
internal static class TouchMenus
{
    private const double Slop = 10;
    private static readonly Dictionary<int, Point> Pressed = [];

    /// <summary>Fingers down now, and the one that opened a menu by holding (its moves and lift go to nothing).</summary>
    private static readonly HashSet<int> Down = [];
    private static int? _holder;

    /// <summary>Applies to every menu (menus, context menus and menu flyouts) in the app, once.</summary>
    public static void Install()
    {
        InputElement.PointerPressedEvent.AddClassHandler<TopLevel>((_, e) =>
        {
            // The first finger down: none are left over from before.
            if (e.Pointer.IsPrimary) Down.Clear();
            Down.Add(e.Pointer.Id);
            _holder = null;
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        // A context menu opened while a finger is down (on something that has one): it was opened by holding.
        Control.ContextRequestedEvent.AddClassHandler<Control>((control, _) =>
        {
            if (Down.Count == 1 && (control.ContextFlyout is not null || control.ContextMenu is not null)) _holder = Down.First();
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        InputElement.PointerMovedEvent.AddClassHandler<TopLevel>((_, e) =>
        {
            if (_holder == e.Pointer.Id) e.Handled = true;
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        InputElement.PointerReleasedEvent.AddClassHandler<TopLevel>((_, e) =>
        {
            Down.Remove(e.Pointer.Id);
            if (_holder != e.Pointer.Id) return;
            // The lift that ends a hold: not a click on what was held, and the menu stays open. What the finger held lets it
            // go once this lift has gone by (so it does not stay drawn as pressed).
            _holder = null;
            e.Handled = true;
            var pointer = e.Pointer;
            Avalonia.Threading.Dispatcher.UIThread.Post(() => { if (pointer.Captured is not null) pointer.Capture(null); });
        }, RoutingStrategies.Tunnel, handledEventsToo: true);

        InputElement.PointerPressedEvent.AddClassHandler<MenuBase>((menu, e) => Pressed[e.Pointer.Id] = e.GetPosition(menu),
            RoutingStrategies.Tunnel, handledEventsToo: true);
        InputElement.PointerReleasedEvent.AddClassHandler<MenuBase>((menu, e) =>
        {
            if (!Pressed.Remove(e.Pointer.Id, out var start)) return;
            var at = e.GetPosition(menu);
            // A drag, not a tap: no item is chosen, and the menu stays open.
            if (Math.Abs(at.X - start.X) > Slop || Math.Abs(at.Y - start.Y) > Slop) e.Handled = true;
        }, RoutingStrategies.Tunnel);
    }
}
