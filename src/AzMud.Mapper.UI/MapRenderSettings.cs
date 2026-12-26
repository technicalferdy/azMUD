using AzMud.Mapper.Model;
using Avalonia.Media;

namespace AzMud.Mapper.UI;

/// <summary>
/// Visual settings for the map, mirroring cMUD's map preferences (<c>*.ini</c> <c>[Colors]</c> and display options).
/// Build them from a map's ini with <see cref="FromPreferences(MapPreferences, MapTheme?, bool)"/> so a user's cMUD colours carry over.
/// </summary>
public sealed class MapRenderSettings
{
    /// <summary>Map background when the zone has no colour (cMUD default: window colour, white).</summary>
    public Color Background { get; set; } = Colors.White;

    /// <summary>Default room fill (cMUD <c>RoomCol</c>: silver).</summary>
    public Color RoomColor { get; set; } = Color.FromRgb(192, 192, 192);

    /// <summary>Room border.</summary>
    public Color RoomBorderColor { get; set; } = Colors.Black;

    /// <summary>Link colour (cMUD <c>LineCol</c>: black).</summary>
    public Color LineColor { get; set; } = Colors.Black;

    /// <summary>Selection colour (cMUD <c>SelectCol</c>: red).</summary>
    public Color SelectColor { get; set; } = Colors.Red;

    /// <summary>Location marker colour (cMUD's default location marker is blue).</summary>
    public Color CurrentRoomColor { get; set; } = Color.FromRgb(0, 0, 255);

    /// <summary>Shading for rooms on the level below (cMUD <c>BelowCol</c>).</summary>
    public Color BelowColor { get; set; } = Color.FromRgb(192, 192, 192);

    /// <summary>Shading for rooms on the level above (cMUD <c>AboveCol</c>).</summary>
    public Color AboveColor { get; set; } = Color.FromRgb(192, 192, 192);

    /// <summary>Background grid colour (cMUD <c>GridCol</c>).</summary>
    public Color GridColor { get; set; } = Color.FromRgb(192, 192, 192);

    /// <summary>Speedwalk path highlight.</summary>
    public Color PathColor { get; set; } = Color.FromRgb(255, 128, 0);

    /// <summary>Default label/room-label text colour (cMUD <c>FontCol</c>).</summary>
    public Color TextColor { get; set; } = Colors.Black;

    /// <summary>Font for room labels and styles without a font (cMUD <c>FontName</c>).</summary>
    public string FontFamily { get; set; } = "Segoe UI, Arial, Helvetica, sans-serif";

    /// <summary>Label size in points at <see cref="ReferenceScale"/> (cMUD <c>FontSize</c>).</summary>
    public double FontSize { get; set; } = 9;

    /// <summary>The map font is bold (cMUD <c>FontStyle</c> bit 1).</summary>
    public bool FontBold { get; set; }

    /// <summary>The map font is italic (cMUD <c>FontStyle</c> bit 2).</summary>
    public bool FontItalic { get; set; }

    /// <summary>Colour rooms the MUD has not given a number yet (cMUD <c>ColorvNum</c>: room flag 1024 unset) in <see cref="RealVnumColor"/>.</summary>
    public bool ColorRoomsWithoutRealVnum { get; set; }

    /// <summary>The fill of <see cref="ColorRoomsWithoutRealVnum"/> (cMUD <c>RealCol</c>, grey).</summary>
    public Color RealVnumColor { get; set; } = Color.FromRgb(128, 128, 128);

    /// <summary>Draw the background grid (cMUD <c>ShowGrid</c>).</summary>
    public bool ShowGrid { get; set; }

    /// <summary>Shade the rooms of the level below (cMUD <c>FillBelow</c>, on by default).</summary>
    public bool FillBelow { get; set; } = true;

    /// <summary>Shade the rooms of the level above (cMUD <c>FillAbove</c>).</summary>
    public bool FillAbove { get; set; }

    /// <summary>Mark Do-Not-Enter rooms (cMUD <c>DrawDoNotEnter</c>).</summary>
    public bool DrawDoNotEnter { get; set; } = true;

    /// <summary>Draw untested links dashed (cMUD <c>ShowTested</c>).</summary>
    public bool ShowTested { get; set; }

    /// <summary>Show vnums inside rooms (cMUD <c>ShowRoomNum</c>).</summary>
    public bool ShowRoomNumbers { get; set; }

    /// <summary>Label rooms with their name instead of the short name (cMUD <c>UseRoomName</c>).</summary>
    public bool UseRoomName { get; set; }

    /// <summary>Show the destination zone name next to zone-link stubs (cMUD default: on).</summary>
    public bool ShowZoneLinkLabels { get; set; } = true;

    /// <summary>
    /// Pixels per map unit at which label font sizes equal their point size (cMUD's 100% zoom). Rooms are 120 units,
    /// so 0.1 draws 12-pixel rooms on a 24-pixel grid.
    /// </summary>
    public double ReferenceScale { get; set; } = 0.1;

    /// <summary>
    /// True when the chrome colours come from the app theme (<see cref="MapTheme"/>) rather than cMUD's colours. Zones
    /// with their own background colour still use cMUD's colours (<see cref="ForZone"/>).
    /// </summary>
    public bool UsesTheme { get; private set; }

    /// <summary>The cMUD-coloured settings used for zones that define their own background colour (theme mode only).</summary>
    public MapRenderSettings? ZoneColorSettings { get; private set; }

    /// <summary>
    /// The settings to draw <paramref name="zone"/> with: a zone with its own background colour (<c>ZoneTbl.Color</c>)
    /// is drawn in cMUD's colours, so labels and links stay legible on it.
    /// </summary>
    public MapRenderSettings ForZone(MapZone? zone) =>
        zone is not null && !zone.Color.IsNone && ZoneColorSettings is { } z ? z : this;

    /// <summary>Settings from cMUD map preferences, in cMUD's colours.</summary>
    public static MapRenderSettings FromPreferences(MapPreferences p) => FromPreferences(p, null);

    /// <summary>
    /// Settings from cMUD map preferences. With a <paramref name="theme"/>, the background, grid, labels, links, room
    /// borders, default room fill and level shadows follow the app theme, except that:
    /// <list type="bullet">
    /// <item>a map whose <c>.ini</c> sets a background colour (<c>[Colors] Color</c>) is drawn entirely in its cMUD colours;</item>
    /// <item>any other <c>.ini</c> colour that differs from cMUD's default (<c>RoomCol</c>, <c>LineCol</c>, <c>GridCol</c>...) is kept;</item>
    /// <item>zones with their own background colour are drawn in cMUD's colours (<see cref="ForZone"/>).</item>
    /// </list>
    /// <paramref name="useCmudColors"/> (the "use cMUD colours" preference) ignores the theme.
    /// </summary>
    public static MapRenderSettings FromPreferences(MapPreferences p, MapTheme? theme, bool useCmudColors = false)
    {
        var cmud = Create(p, MapTheme.Cmud, keepAll: true);
        if (theme is null || useCmudColors || !p.Background.IsNone) return cmud;
        var themed = Create(p, theme, keepAll: false);
        themed.UsesTheme = true;
        themed.ZoneColorSettings = cmud;
        return themed;
    }

    private static MapRenderSettings Create(MapPreferences p, MapTheme palette, bool keepAll)
    {
        var s = new MapRenderSettings
        {
            ShowGrid = p.ShowGrid,
            FillBelow = p.FillBelow,
            FillAbove = p.FillAbove,
            DrawDoNotEnter = p.DrawDoNotEnter,
            ShowTested = p.ShowTested,
            ShowRoomNumbers = p.ShowRoomNum,
            UseRoomName = p.UseRoomName,
            FontSize = p.FontSize > 0 ? p.FontSize : 9,
            FontBold = (p.FontStyle & MapPreferences.FontBold) != 0,
            FontItalic = (p.FontStyle & MapPreferences.FontItalic) != 0,
            ColorRoomsWithoutRealVnum = p.ColorRoomsWithoutRealVnum,
            RealVnumColor = p.RealVnumColor.IsNone ? Color.FromRgb(128, 128, 128) : ToColor(p.RealVnumColor),
            Background = palette.Background,
            GridColor = palette.Grid,
            TextColor = palette.Text,
            LineColor = palette.Line,
            RoomBorderColor = palette.RoomBorder,
            RoomColor = palette.RoomFill,
            BelowColor = palette.Shadow,
            AboveColor = palette.Shadow,
            PathColor = palette.Path,
        };
        if (palette.Here is { } here) s.CurrentRoomColor = here;
        if (palette.Select is { } select) s.SelectColor = select;
        if (!string.IsNullOrWhiteSpace(p.FontName)) s.FontFamily = p.FontName + ", Arial, Helvetica, sans-serif";
        var defaults = new MapPreferences();
        // cMUD colours: every ini colour. Theme: only the ones the user changed from cMUD's defaults.
        bool Use(CmudColor value, CmudColor cmudDefault) => !value.IsNone && (keepAll || value.Value != cmudDefault.Value);
        if (Use(p.Background, defaults.Background)) s.Background = ToColor(p.Background);
        if (Use(p.RoomColor, defaults.RoomColor)) s.RoomColor = ToColor(p.RoomColor);
        if (Use(p.LineColor, defaults.LineColor)) s.LineColor = ToColor(p.LineColor);
        if (Use(p.SelectColor, defaults.SelectColor)) s.SelectColor = ToColor(p.SelectColor);
        if (Use(p.BelowColor, defaults.BelowColor)) s.BelowColor = ToColor(p.BelowColor);
        if (Use(p.AboveColor, defaults.AboveColor)) s.AboveColor = ToColor(p.AboveColor);
        if (Use(p.GridColor, defaults.GridColor)) s.GridColor = ToColor(p.GridColor);
        if (Use(p.FontColor, defaults.FontColor)) s.TextColor = ToColor(p.FontColor);
        return s;
    }

    /// <summary>Converts a cMUD TColor (BGR) to an Avalonia colour.</summary>
    public static Color ToColor(CmudColor c) => Color.FromRgb(c.R, c.G, c.B);
}
