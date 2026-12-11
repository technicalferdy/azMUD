using Avalonia;
using Avalonia.Controls;

namespace AzMud.Mobile;

/// <summary>
/// Keeps menus inside the screen: the tallest a menu may be (the <c>AzMenuMaxHeight</c> resource that MobileStyles gives
/// every MenuFlyoutPresenter) is the screen's height less the system bars, so a long menu (the phone's More) scrolls
/// instead of running off the bottom, where its last items (Check for Updates…) could not be reached.
/// </summary>
public static class MenuSizing
{
    public const string MaxHeightKey = "AzMenuMaxHeight";

    /// <summary>Sets the cap from <paramref name="visual"/>'s window: call before a menu opens and when the size changes.</summary>
    public static void Fit(Visual visual)
    {
        if (TopLevel.GetTopLevel(visual) is not { } top || Application.Current is not { } app) return;
        var height = top.Bounds.Height;
        if (height <= 0) return;
        var safe = top.InsetsManager?.SafeAreaPadding ?? default;
        var room = Math.Max(160, height - safe.Top - safe.Bottom - 24);
        if (app.Resources.TryGetValue(MaxHeightKey, out var old) && old is double d && Math.Abs(d - room) < 1) return;
        app.Resources[MaxHeightKey] = room;
    }
}
