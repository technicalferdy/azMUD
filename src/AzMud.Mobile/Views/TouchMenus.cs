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
/// </summary>
internal static class TouchMenus
{
    private const double Slop = 10;
    private static readonly Dictionary<int, Point> Pressed = [];

    /// <summary>Applies to every menu (menus, context menus and menu flyouts) in the app, once.</summary>
    public static void Install()
    {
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
