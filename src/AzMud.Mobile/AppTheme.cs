using Avalonia.Media;

namespace AzMud.Mobile;

/// <summary>
/// The touch app's look: "Tavern". Dark wood browns, a gold accent, warm parchment text; Cinzel for titles and Source
/// Sans 3 for everything else (both SIL Open Font License, in Assets/Fonts). The game text keeps its own monospace font
/// and the MUD's colours; only its background and plain text are warmed. The Fluent theme's palette, the splitters and
/// menus are set to match in MobileStyles.axaml.
/// </summary>
public static class AppTheme
{
    // Surfaces, darkest first.
    public static readonly IBrush OutputBackground = Brush(0x14, 0x10, 0x0C);
    public static readonly IBrush Background = Brush(0x14, 0x10, 0x0C);
    public static readonly IBrush Bar = Brush(0x1F, 0x18, 0x12);
    public static readonly IBrush Panel = Brush(0x26, 0x1D, 0x15);
    public static readonly IBrush Key = Brush(0x21, 0x1A, 0x13);
    public static readonly IBrush KeyMain = Brush(0x2C, 0x21, 0x16);
    public static readonly IBrush InputBackground = Brush(0x0D, 0x0A, 0x07);

    // Lines and borders.
    public static readonly IBrush Line = Brush(0x3A, 0x2C, 0x1E);
    public static readonly IBrush Border = Brush(0x4A, 0x38, 0x26);

    // Text.
    public static readonly IBrush Text = Brush(0xEA, 0xDF, 0xCB);
    public static readonly IBrush OutputText = Brush(0xD9, 0xCD, 0xB5);
    public static readonly IBrush Muted = Brush(0xA8, 0x95, 0x7A);

    // Accents.
    public static readonly IBrush Accent = Brush(0xA8, 0x7A, 0x2C);
    public static readonly IBrush AccentText = Brush(0xE2, 0xB8, 0x66);
    public static readonly IBrush OnAccent = Brush(0xFF, 0xF8, 0xEC);
    public static readonly IBrush Badge = Brush(0xC0, 0x39, 0x2B);
    public static readonly IBrush Danger = Brush(0xB3, 0x26, 0x1E);
    public static readonly IBrush Warning = Brush(0xFF, 0x7A, 0x7A);

    /// <summary>Titles (the session's name, screen headings): Cinzel.</summary>
    public static readonly FontFamily TitleFont = new("avares://AzMud.Mobile/Assets/Fonts#Cinzel");

    private static SolidColorBrush Brush(byte r, byte g, byte b) => new(Color.FromRgb(r, g, b));
}
