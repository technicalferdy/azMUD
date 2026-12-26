using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;

namespace AzMud.Mapper.UI;

/// <summary>
/// The colours of the map chrome that follow the application theme: background, grid, labels, links, room borders,
/// the default room fill and the shadows of the neighbouring levels. Rooms, kinds and styles with their own colours
/// keep them. See <see cref="MapRenderSettings.FromPreferences(AzMud.Mapper.Model.MapPreferences, MapTheme?, bool)"/> for
/// when the theme applies and when cMUD's own colours win.
/// </summary>
public sealed record MapTheme(
    Color Background,
    Color Grid,
    Color Text,
    Color Line,
    Color RoomBorder,
    Color RoomFill,
    Color Shadow,
    Color Path)
{
    /// <summary>The room you are in (null: cMUD's blue).</summary>
    public Color? Here { get; init; }

    /// <summary>The outline of a selected room (null: cMUD's red).</summary>
    public Color? Select { get; init; }

    /// <summary>Resource keys read by <see cref="FromResources"/> (defined per theme variant in the App's Theme.axaml).</summary>
    public const string BackgroundKey = "MapBackgroundBrush", GridKey = "MapGridBrush", TextKey = "MapLabelBrush",
        LineKey = "MapLineBrush", RoomBorderKey = "MapRoomBorderBrush", RoomFillKey = "MapRoomFillBrush",
        ShadowKey = "MapShadowBrush", PathKey = "MapPathBrush",
        HereKey = "MapHereBrush", SelectKey = "MapSelectBrush";

    /// <summary>cMUD's own colours (white window, silver grid and rooms, black ink).</summary>
    public static MapTheme Cmud { get; } = new(
        Colors.White, Color.FromRgb(192, 192, 192), Colors.Black, Colors.Black, Colors.Black,
        Color.FromRgb(192, 192, 192), Color.FromRgb(192, 192, 192), Color.FromRgb(255, 128, 0));

    /// <summary>Light app theme.</summary>
    public static MapTheme Light { get; } = new(
        Color.FromRgb(0xFA, 0xFA, 0xF7), Color.FromRgb(0xE3, 0xE3, 0xDE), Color.FromRgb(0x2A, 0x2A, 0x2A),
        Color.FromRgb(0x3C, 0x3C, 0x3C), Color.FromRgb(0x4A, 0x4A, 0x4A), Color.FromRgb(0xC8, 0xC8, 0xC4),
        Color.FromRgb(0xC9, 0xC9, 0xC4), Color.FromRgb(0xE0, 0x7A, 0x10));

    /// <summary>Dark app theme.</summary>
    public static MapTheme Dark { get; } = new(
        Color.FromRgb(0x16, 0x16, 0x16), Color.FromRgb(0x2A, 0x2A, 0x2A), Color.FromRgb(0xD0, 0xD0, 0xD0),
        Color.FromRgb(0xA8, 0xA8, 0xA8), Color.FromRgb(0x0C, 0x0C, 0x0C), Color.FromRgb(0x8E, 0x8E, 0x8A),
        Color.FromRgb(0x44, 0x44, 0x44), Color.FromRgb(0xFF, 0x9A, 0x30));

    /// <summary>The built-in palette for a theme variant (Dark or Light).</summary>
    public static MapTheme ForVariant(ThemeVariant? variant) => variant == ThemeVariant.Dark ? Dark : Light;

    /// <summary>
    /// The palette from a control's resources for its current theme variant (the App defines <c>Map*Brush</c> keys per
    /// variant); keys that are missing fall back to <see cref="ForVariant"/>.
    /// </summary>
    public static MapTheme FromResources(Control control)
    {
        var variant = control.ActualThemeVariant;
        var fallback = ForVariant(variant);
        Color Get(string key, Color def) =>
            control.TryFindResource(key, variant, out var value) && value is ISolidColorBrush brush ? brush.Color
            : value is Color c ? c : def;
        Color? Own(string key) => control.TryFindResource(key, variant, out var value) && value is ISolidColorBrush brush ? brush.Color : null;
        return new MapTheme(
            Get(BackgroundKey, fallback.Background), Get(GridKey, fallback.Grid), Get(TextKey, fallback.Text),
            Get(LineKey, fallback.Line), Get(RoomBorderKey, fallback.RoomBorder), Get(RoomFillKey, fallback.RoomFill),
            Get(ShadowKey, fallback.Shadow), Get(PathKey, fallback.Path))
        {
            Here = Own(HereKey),
            Select = Own(SelectKey),
        };
    }
}
