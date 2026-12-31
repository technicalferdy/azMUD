using Avalonia.Media;

namespace AzMud.Mobile.Views;

/// <summary>
/// The toolbar's icons: single-colour silhouettes on a 24×24 grid, drawn with the button's foreground. Sessions, Settings,
/// Triggers, Paths, Macros, Buttons, Prefs and the power symbol are the desktop app's (AzMud.App/Styles/ToolbarIcons.axaml); the others are
/// drawn in the same style.
/// </summary>
internal static class Icons
{
    /// <summary>The phone's tab bar: the output (a terminal), the affects (a shield) and chat (a speech bubble).</summary>
    public static readonly Geometry Output = Parse("F0 M3,4 H21 A1,1 0 0 1 22,5 V19 A1,1 0 0 1 21,20 H3 A1,1 0 0 1 2,19 V5 A1,1 0 0 1 3,4 Z M5.5,8.5 L6.9,7.1 L11.8,12 L6.9,16.9 L5.5,15.5 L9,12 Z M12,15 H18 V17 H12 Z");

    public static readonly Geometry Affects = Parse("M12,2 L20,5.5 V11 C20,16 16.6,20 12,22 C7.4,20 4,16 4,11 V5.5 Z");

    public static readonly Geometry Chat = Parse("M3,4 H21 A1,1 0 0 1 22,5 V16 A1,1 0 0 1 21,17 H9 L4,21 V17 H3 A1,1 0 0 1 2,16 V5 A1,1 0 0 1 3,4 Z");

    /// <summary>The phone's movement pad button: a compass (a ring and its needle).</summary>
    public static readonly Geometry Compass = Parse("F0 M12,2 A10,10 0 1 0 12,22 A10,10 0 1 0 12,2 Z M12,4 A8,8 0 1 1 12,20 A8,8 0 1 1 12,4 Z M12,5.5 L14.6,12 L12,18.5 L9.4,12 Z");

    public static readonly Geometry Sessions = Parse("M2,6.5 A2,2 0 0 1 4,4.5 H9 L11,6.5 H20 A2,2 0 0 1 22,8.5 V17.5 A2,2 0 0 1 20,19.5 H4 A2,2 0 0 1 2,17.5 Z");

    public static readonly Geometry Settings = Parse("F0 M19.32,9.97 L21.87,10.39 L21.87,13.61 L19.32,14.03 L18.61,15.75 L20.12,17.84 L17.84,20.12 L15.75,18.61 L14.03,19.32 L13.61,21.87 L10.39,21.87 L9.97,19.32 L8.25,18.61 L6.16,20.12 L3.88,17.84 L5.39,15.75 L4.68,14.03 L2.13,13.61 L2.13,10.39 L4.68,9.97 L5.39,8.25 L3.88,6.16 L6.16,3.88 L8.25,5.39 L9.97,4.68 L10.39,2.13 L13.61,2.13 L14.03,4.68 L15.75,5.39 L17.84,3.88 L20.12,6.16 L18.61,8.25 Z M12,8.6 A3.4,3.4 0 1 0 12,15.4 A3.4,3.4 0 1 0 12,8.6 Z");

    public static readonly Geometry Triggers = Parse("M14,1.5 L4.5,13.5 H11 L9.5,22.5 L19.5,9.5 H13 Z");

    public static readonly Geometry Paths = Parse("M4.9,14.5 A2.6,4 0 1 0 10.1,14.5 A2.6,4 0 1 0 4.9,14.5 Z M5.7,20.6 A1.8,1.5 0 1 0 9.3,20.6 A1.8,1.5 0 1 0 5.7,20.6 Z M13.9,6.5 A2.6,4 0 1 0 19.1,6.5 A2.6,4 0 1 0 13.9,6.5 Z M14.7,12.6 A1.8,1.5 0 1 0 18.3,12.6 A1.8,1.5 0 1 0 14.7,12.6 Z");

    public static readonly Geometry Macros = Parse("F0 M4,4 H20 A3,3 0 0 1 23,7 V17 A3,3 0 0 1 20,20 H4 A3,3 0 0 1 1,17 V7 A3,3 0 0 1 4,4 Z M8.8,16.5 L11.1,7.5 H12.9 L15.2,16.5 H13.5 L13,14.3 H11 L10.5,16.5 Z M11.4,12.8 H12.6 L12,10.2 Z");

    public static readonly Geometry Buttons = Parse("F0 M4,6 H20 A3,3 0 0 1 23,9 V15 A3,3 0 0 1 20,18 H4 A3,3 0 0 1 1,15 V9 A3,3 0 0 1 4,6 Z M6.5,11 H17.5 V13 H6.5 Z");

    public static readonly Geometry Prefs = Parse("M3,5.2 H21 V6.8 H3 Z M3,11.2 H21 V12.8 H3 Z M3,17.2 H21 V18.8 H3 Z M5.6,6 A2.4,2.4 0 1 0 10.4,6 A2.4,2.4 0 1 0 5.6,6 Z M13.6,12 A2.4,2.4 0 1 0 18.4,12 A2.4,2.4 0 1 0 13.6,12 Z M8.6,18 A2.4,2.4 0 1 0 13.4,18 A2.4,2.4 0 1 0 8.6,18 Z");

    public static readonly Geometry Power = Parse("M16.25,5.64 A8.5,8.5 0 1 1 7.75,5.64 L8.75,7.37 A6.5,6.5 0 1 0 15.25,7.37 Z M11,2 H13 V12 H11 Z");

    /// <summary>Windows: a window split into panes.</summary>
    public static readonly Geometry Windows = Parse("F0 M3,4 H21 A1,1 0 0 1 22,5 V19 A1,1 0 0 1 21,20 H3 A1,1 0 0 1 2,19 V5 A1,1 0 0 1 3,4 Z M4,6 V18 H13 V6 Z M15,6 V11 H20 V6 Z M15,13 V18 H20 V13 Z");

    /// <summary>More: three dots.</summary>
    /// <summary>Map: a folded map (the desktop toolbar's).</summary>
    public static readonly Geometry Map = Parse("F0 M1.5,5 L8,3 L16,5 L22.5,3 V19 L16,21 L8,19 L1.5,21 Z M7.4,3.9 L8.6,3.7 V18.2 L7.4,18.4 Z M15.4,5.8 L16.6,5.6 V20.1 L15.4,20.3 Z");

    /// <summary>Fast Walk: a runner (the desktop toolbar's).</summary>
    public static readonly Geometry FastWalk = Parse("F1 M12.9,3.9 A2.3,2.3 0 1 1 17.5,3.9 A2.3,2.3 0 1 1 12.9,3.9 Z M10.85,8.06 A1.9,1.9 0 0 1 14.35,9.54 L12.15,14.74 A1.9,1.9 0 0 1 8.65,13.26 Z M12.21,9.07 A1.1,1.1 0 0 1 13.79,7.53 L16.99,10.83 A1.1,1.1 0 0 1 15.41,12.37 Z M16.49,12.66 A1.1,1.1 0 0 1 15.91,10.54 L19.51,9.54 A1.1,1.1 0 0 1 20.09,11.66 Z M12.18,6.8 A1.1,1.1 0 0 1 12.22,9 L7.42,9.1 A1.1,1.1 0 0 1 7.38,6.9 Z M6.44,7.47 A1.1,1.1 0 0 1 8.36,8.53 L6.36,12.13 A1.1,1.1 0 0 1 4.44,11.07 Z M10.17,15.38 A1.3,1.3 0 0 1 11.63,13.22 L15.33,15.72 A1.3,1.3 0 0 1 13.87,17.88 Z M13.34,16.48 A1.3,1.3 0 0 1 15.86,17.12 L14.66,21.92 A1.3,1.3 0 0 1 12.14,21.28 Z M8.84,13.71 A1.3,1.3 0 0 1 11.16,14.89 L9.16,18.79 A1.3,1.3 0 0 1 6.84,17.61 Z M8,16.9 A1.3,1.3 0 0 1 8,19.5 L3.2,19.5 A1.3,1.3 0 0 1 3.2,16.9 Z");

    /// <summary>Level Up: two chevrons pointing up (the desktop toolbar's).</summary>
    public static readonly Geometry LevelUp = Parse("M12,2.5 L21,11.5 L18.6,13.9 L12,7.3 L5.4,13.9 L3,11.5 Z M12,10 L21,19 L18.6,21.4 L12,14.8 L5.4,21.4 L3,19 Z");

    /// <summary>Level Up's buttons over the output: play, pause, and the dots it is dragged by.</summary>
    public static readonly Geometry Play = Parse("M6,3 L21,12 L6,21 Z");
    public static readonly Geometry Pause = Parse("M5,3 H10 V21 H5 Z M14,3 H19 V21 H14 Z");
    public static readonly Geometry Grip = Parse("M7,2 H10.6 V5.6 H7 Z M13.4,2 H17 V5.6 H13.4 Z M7,10.2 H10.6 V13.8 H7 Z M13.4,10.2 H17 V13.8 H13.4 Z M7,18.4 H10.6 V22 H7 Z M13.4,18.4 H17 V22 H13.4 Z");

    /// <summary>The vitals strip's icons: a heart (HP), a star (mana), a boot (moves).</summary>
    public static readonly Geometry Heart = Parse("M12,21 C12,21 4.5,16.4 2.7,11.6 C1.4,8.1 3.6,4.5 7.2,4.5 C9.2,4.5 10.8,5.6 12,7.3 C13.2,5.6 14.8,4.5 16.8,4.5 C20.4,4.5 22.6,8.1 21.3,11.6 C19.5,16.4 12,21 12,21 Z");
    public static readonly Geometry Star = Parse("M12,2.5 L14.6,8.7 L21.3,9.3 L16.2,13.7 L17.8,20.3 L12,16.8 L6.2,20.3 L7.8,13.7 L2.7,9.3 L9.4,8.7 Z");
    public static readonly Geometry Boot = Parse("M7,3 H12 L13,11 L19,13.2 C20.3,13.7 21,14.9 21,16.2 V20 H4 V16.5 C4,15.5 4.6,14.6 5.5,14.2 L7,13.5 Z");

    public static readonly Geometry More = Parse("M3.5,12 A2,2 0 1 0 7.5,12 A2,2 0 1 0 3.5,12 Z M10,12 A2,2 0 1 0 14,12 A2,2 0 1 0 10,12 Z M16.5,12 A2,2 0 1 0 20.5,12 A2,2 0 1 0 16.5,12 Z");

    /// <summary>Chevrons for the toolbar's show/hide pill.</summary>
    public static readonly Geometry ChevronUp = Parse("M12,7.6 L19.4,15 L17.6,16.8 L12,11.2 L6.4,16.8 L4.6,15 Z");

    public static readonly Geometry ChevronDown = Parse("M12,16.4 L4.6,9 L6.4,7.2 L12,12.8 L17.6,7.2 L19.4,9 Z");

    /// <summary>The phone's package editor: back, a folder's chevron, and New.</summary>
    public static readonly Geometry ChevronLeft = Parse("M7.6,12 L15,4.6 L16.8,6.4 L11.2,12 L16.8,17.6 L15,19.4 Z");

    public static readonly Geometry ChevronRight = Parse("M16.4,12 L9,19.4 L7.2,17.6 L12.8,12 L7.2,6.4 L9,4.6 Z");

    public static readonly Geometry Plus = Parse("M11,4 H13 V11 H20 V13 H13 V20 H11 V13 H4 V11 H11 Z");

    /// <summary>The map page: search, close, me, healer, recall, portal, go, stop, minus, and the mini-map's expand mark.</summary>
    public static readonly Geometry Search = Parse("F0 M10,3 A7,7 0 1 0 10,17 A7,7 0 1 0 10,3 Z M10,5 A5,5 0 1 1 10,15 A5,5 0 1 1 10,5 Z M14.8,16.2 L16.2,14.8 L21.4,20 L20,21.4 Z");
    public static readonly Geometry Close = Parse("M5.4,4 L12,10.6 L18.6,4 L20,5.4 L13.4,12 L20,18.6 L18.6,20 L12,13.4 L5.4,20 L4,18.6 L10.6,12 L4,5.4 Z");
    public static readonly Geometry Me = Parse("F0 M11,1.5 H13 V4.1 A8,8 0 0 1 19.9,11 H22.5 V13 H19.9 A8,8 0 0 1 13,19.9 V22.5 H11 V19.9 A8,8 0 0 1 4.1,13 H1.5 V11 H4.1 A8,8 0 0 1 11,4.1 Z M12,6 A6,6 0 1 1 12,18 A6,6 0 1 1 12,6 Z M12,9 A3,3 0 1 0 12,15 A3,3 0 1 0 12,9 Z");
    public static readonly Geometry Healer = Parse("M9.5,3 H14.5 V9.5 H21 V14.5 H14.5 V21 H9.5 V14.5 H3 V9.5 H9.5 Z");
    public static readonly Geometry Recall = Parse("M12,3 L22,11.5 L20.7,13 L19,11.6 V20.5 H14 V14.5 H10 V20.5 H5 V11.6 L3.3,13 L2,11.5 Z");
    public static readonly Geometry Portal = Parse("F0 M12,2 A7,10 0 1 0 12,22 A7,10 0 1 0 12,2 Z M12,4 A5,8 0 1 1 12,20 A5,8 0 1 1 12,4 Z M12,8 A2.2,4 0 1 0 12,16 A2.2,4 0 1 0 12,8 Z");
    public static readonly Geometry Go = Parse("M4,11 H16.2 L11.6,6.4 L13,5 L20,12 L13,19 L11.6,17.6 L16.2,13 H4 Z");
    public static readonly Geometry Stop = Parse("M6,6 H18 V18 H6 Z");
    public static readonly Geometry Minus = Parse("M4,11 H20 V13 H4 Z");
    public static readonly Geometry Expand = Parse("M14,3 H21 V10 H19 V6.4 L14.4,11 L13,9.6 L17.6,5 H14 Z M10,21 H3 V14 H5 V17.6 L9.6,13 L11,14.4 L6.4,19 H10 Z");

    /// <summary>The PNP update screen: a scroll.</summary>
    public static readonly Geometry Scroll = Parse("F0 M6,3 H18 A3,3 0 0 1 21,6 V8 H17 V18 A3,3 0 0 1 14,21 H5 A3,3 0 0 1 2,18 V16 H5 V4 A1,1 0 0 1 6,3 Z M8,7 H14 V8.6 H8 Z M8,10.5 H14 V12.1 H8 Z M8,14 H12 V15.6 H8 Z");

    private static Geometry Parse(string data) => StreamGeometry.Parse(data);
}
