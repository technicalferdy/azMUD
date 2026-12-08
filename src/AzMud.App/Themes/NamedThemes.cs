using Avalonia.Media;
using Avalonia.Themes.Fluent;

namespace AzMud.App.Themes;

/// <summary>
/// One of azMUD's named themes, shared by the desktop and the touch apps: a dark palette (surfaces darkest first, lines,
/// text, an accent) and the vitals' colours. The desktop paints its own colours from it (<see cref="DesktopThemes"/>);
/// the touch app sets its brushes from it (AppTheme). The game's own ANSI colours are never changed.
/// </summary>
/// <param name="TitleSerif">Titles in the touch app's Cinzel (Tavern) rather than the interface font.</param>
/// <param name="ControlFill">
/// What buttons, list rows and other filled controls are drawn in, when it is not <paramref name="Border"/> (High Contrast:
/// its borders are white, and white text on a white button cannot be read).
/// </param>
public sealed record NamedTheme(
    string Id, string Name,
    Color Input, Color Background, Color Bar, Color Panel, Color Key, Color KeyMain,
    Color Line, Color Border,
    Color Text, Color OutputText, Color Muted,
    Color Accent, Color AccentText, Color OnAccent,
    Color Badge, Color Danger, Color Warning,
    Color Hp, Color Mp, Color Mv, Color Track,
    bool TitleSerif = false, Color? ControlFill = null)
{
    /// <summary>The interface's controls (Fluent's colours) in this theme: buttons, text boxes, menus, lists.</summary>
    public void Fill(ColorPaletteResources p)
    {
        p.RegionColor = Background;
        p.AltHigh = p.AltLow = p.AltMedium = p.AltMediumHigh = p.AltMediumLow = Background;
        p.BaseHigh = Text;
        p.BaseMediumHigh = NamedThemes.Mix(Muted, Text, 0.5);
        p.BaseMedium = Muted;
        var fill = ControlFill ?? Border;
        p.BaseMediumLow = ControlFill is { } own ? NamedThemes.Mix(own, Muted, 0.25) : NamedThemes.Mix(Border, Muted, 0.5);
        p.BaseLow = fill;
        p.ChromeAltLow = NamedThemes.Mix(Muted, Text, 0.5);
        p.ChromeBlackHigh = Colors.Black;
        p.ChromeBlackLow = NamedThemes.Mix(Muted, Text, 0.5);
        p.ChromeBlackMedium = Colors.Black;
        p.ChromeBlackMediumLow = Colors.Black;
        p.ChromeDisabledHigh = fill;
        p.ChromeDisabledLow = Muted;
        p.ChromeGray = NamedThemes.Mix(Border, Muted, 0.6);
        p.ChromeHigh = NamedThemes.Mix(Border, Muted, 0.6);
        p.ChromeLow = Bar;
        p.ChromeMedium = KeyMain;
        p.ChromeMediumLow = Line;
        p.ChromeWhite = Colors.White;
        p.ListLow = KeyMain;
        p.ListMedium = fill;
        p.ErrorText = Warning;
        // Set last, and changed, so the controls take the whole palette at once (the accent raises the change).
        p.Accent = default;
        p.Accent = Accent;
    }
}

/// <summary>The named themes, in the order the pickers list them.</summary>
public static class NamedThemes
{
    private static Color C(uint rgb) => Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

    public static readonly NamedTheme Tavern = new("tavern", "Tavern",
        C(0x0D0A07), C(0x14100C), C(0x1F1812), C(0x261D15), C(0x211A13), C(0x2C2116),
        C(0x3A2C1E), C(0x4A3826),
        C(0xEADFCB), C(0xD9CDB5), C(0xA8957A),
        C(0xA87A2C), C(0xE2B866), C(0xFFF8EC),
        C(0xC0392B), C(0xB3261E), C(0xFF7A7A),
        C(0x7FBF5F), C(0x5F9FDF), C(0xC98A3A), C(0x33281C), TitleSerif: true);

    public static readonly NamedTheme Midnight = new("midnight", "Midnight",
        C(0x000000), C(0x0B0B0D), C(0x141417), C(0x18181C), C(0x1A1A1E), C(0x1E2A38),
        C(0x222226), C(0x2E2E33),
        C(0xE6E6E6), C(0xD0D0D4), C(0x9A9AA2),
        C(0x3A6EA5), C(0x7FB3E6), C(0xFFFFFF),
        C(0xFF5C5C), C(0xB3261E), C(0xFF7A7A),
        C(0x3CCF6E), C(0x4FB7E8), C(0xC27BE0), C(0x2A2A2E));

    public static readonly NamedTheme Phosphor = new("phosphor", "Phosphor Terminal",
        C(0x020402), C(0x050805), C(0x0A120A), C(0x0B150B), C(0x0B170B), C(0x103010),
        C(0x1C3A1C), C(0x1F4F1F),
        C(0x8DFF8D), C(0x7FE87F), C(0x4F9A4F),
        C(0x2F8F2F), C(0xB6FFB6), C(0x020402),
        C(0xFFB000), C(0xB34A1E), C(0xFFB000),
        C(0x8DFF8D), C(0x5FFFD7), C(0xD7FF5F), C(0x123012));

    public static readonly NamedTheme Nightshade = new("nightshade", "Nightshade",
        C(0x100C17), C(0x16121F), C(0x1E1829), C(0x221B2F), C(0x211A2E), C(0x2C2140),
        C(0x2E2540), C(0x3D3058),
        C(0xECE6F7), C(0xD8D0E8), C(0xA197B8),
        C(0x7A4FC9), C(0xC3A6FF), C(0xFFFFFF),
        C(0xFF5C8A), C(0xB3264A), C(0xFF8FA8),
        C(0x6EE7A8), C(0x7AB8FF), C(0xFFB86B), C(0x2E2540));

    public static readonly NamedTheme DeepSea = new("deepsea", "Deep Sea",
        C(0x040E13), C(0x07151C), C(0x0C1F28), C(0x0E2530), C(0x0E222C), C(0x11313D),
        C(0x16323E), C(0x1D4250),
        C(0xDCF1F5), C(0xC4E0E6), C(0x7FA6B2),
        C(0x16809A), C(0x5FD3E8), C(0xFFFFFF),
        C(0xFF6B6B), C(0xB3261E), C(0xFF8A8A),
        C(0x4FD8A0), C(0x5FB8FF), C(0xFFCF6B), C(0x16323E));

    public static readonly NamedTheme Forge = new("forge", "Forge",
        C(0x0A0504), C(0x120A08), C(0x1C100C), C(0x22140E), C(0x1F120D), C(0x2E1710),
        C(0x3A1D14), C(0x4A2517),
        C(0xF2E2D8), C(0xE0CEC2), C(0xB08A78),
        C(0xC2410C), C(0xFF8A4C), C(0xFFF4EC),
        C(0xEF4444), C(0xB3261E), C(0xFF8A7A),
        C(0x8FD16A), C(0x6AA8FF), C(0xFFB347), C(0x3A1D14));

    public static readonly NamedTheme Moss = new("moss", "Moss and Stone",
        C(0x0A0D09), C(0x0F130E), C(0x171D15), C(0x1B2219), C(0x1A2118), C(0x232E1F),
        C(0x2A3326), C(0x354131),
        C(0xE3E8DC), C(0xD0D7C6), C(0x97A38D),
        C(0x5A7D3A), C(0xA8CF7A), C(0xFFFFFF),
        C(0xD9534F), C(0xB3261E), C(0xFF8A7A),
        C(0xA8CF7A), C(0x7AB0D8), C(0xD8B56A), C(0x2A3326));

    public static readonly NamedTheme HighContrast = new("contrast", "High Contrast",
        C(0x000000), C(0x000000), C(0x000000), C(0x0A0A0A), C(0x000000), C(0x1A1A00),
        C(0x8A8A8A), C(0xFFFFFF),
        C(0xFFFFFF), C(0xFFFFFF), C(0xE0E0E0),
        C(0xFFD400), C(0xFFD400), C(0x000000),
        C(0xFF3B30), C(0xFF3B30), C(0xFF6B60),
        C(0x00FF6A), C(0x00C8FF), C(0xFFD400), C(0x404040), ControlFill: C(0x2A2A2A));

    /// <summary>The themes, in the pickers' order.</summary>
    public static readonly IReadOnlyList<NamedTheme> All = [Tavern, Midnight, Phosphor, Nightshade, DeepSea, Forge, Moss, HighContrast];

    /// <summary>A theme by its id (or name), or null.</summary>
    public static NamedTheme? Find(string? id) =>
        All.FirstOrDefault(t => string.Equals(t.Id, id, StringComparison.OrdinalIgnoreCase) || string.Equals(t.Name, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>Between two colours (0: <paramref name="a"/>, 1: <paramref name="b"/>), alpha included.</summary>
    public static Color Mix(Color a, Color b, double t)
    {
        t = Math.Clamp(t, 0, 1);
        byte L(byte x, byte y) => (byte)Math.Round(x + (y - x) * t);
        return Color.FromArgb(L(a.A, b.A), L(a.R, b.R), L(a.G, b.G), L(a.B, b.B));
    }

    /// <summary>A colour with another alpha.</summary>
    public static Color WithAlpha(Color c, byte alpha) => Color.FromArgb(alpha, c.R, c.G, c.B);
}
