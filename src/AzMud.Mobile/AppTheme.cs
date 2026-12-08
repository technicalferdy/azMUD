using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Themes.Fluent;
using Avalonia.Styling;
using AzMud.App.Themes;

namespace AzMud.Mobile;

/// <summary>
/// The touch app's look, in one of azMUD's named themes (<see cref="NamedThemes"/>; Tavern to start with). The brushes
/// here are the same objects for the app's whole life: <see cref="Apply"/> changes their colours, so everything drawn
/// with them takes the new theme at once, as do Fluent's controls (their palette) and the titles (the AzTitleFont
/// resource). The game text keeps its own monospace font and the MUD's colours; only its background and plain text follow
/// the theme. Fonts: Source Sans 3 for the interface, Cinzel for Tavern's titles (both SIL Open Font License, in
/// Assets/Fonts).
/// </summary>
public static class AppTheme
{
    // Surfaces, darkest first.
    public static readonly IBrush OutputBackground = new SolidColorBrush();
    public static readonly IBrush Background = new SolidColorBrush();
    public static readonly IBrush Bar = new SolidColorBrush();
    public static readonly IBrush Panel = new SolidColorBrush();
    public static readonly IBrush Key = new SolidColorBrush();
    public static readonly IBrush KeyMain = new SolidColorBrush();
    public static readonly IBrush InputBackground = new SolidColorBrush();

    // Lines and borders.
    public static readonly IBrush Line = new SolidColorBrush();
    public static readonly IBrush Border = new SolidColorBrush();

    // Text.
    public static readonly IBrush Text = new SolidColorBrush();
    public static readonly IBrush OutputText = new SolidColorBrush();
    public static readonly IBrush Muted = new SolidColorBrush();

    // Accents.
    public static readonly IBrush Accent = new SolidColorBrush();
    public static readonly IBrush AccentText = new SolidColorBrush();
    public static readonly IBrush OnAccent = new SolidColorBrush();
    public static readonly IBrush Badge = new SolidColorBrush();
    public static readonly IBrush Danger = new SolidColorBrush();
    public static readonly IBrush Warning = new SolidColorBrush();

    // Panels floating over the game (the affects, notes, the toolbar pill), the selection, and the vitals.
    public static readonly IBrush Overlay = new SolidColorBrush();
    public static readonly IBrush Floating = new SolidColorBrush();
    public static readonly IBrush Pill = new SolidColorBrush();
    public static readonly IBrush Selection = new SolidColorBrush();
    public static readonly IBrush Track = new SolidColorBrush();
    public static readonly IBrush Hp = new SolidColorBrush();
    public static readonly IBrush Mp = new SolidColorBrush();
    public static readonly IBrush Mv = new SolidColorBrush();

    /// <summary>The resource titles take their font from (TextBlock.title, <see cref="UseTitleFont"/>).</summary>
    public const string TitleFontKey = "AzTitleFont";

    private static readonly FontFamily Cinzel = new("avares://AzMud.Mobile/Assets/Fonts#Cinzel");
    private static readonly FontFamily Interface = new("avares://AzMud.Mobile/Assets/Fonts#Source Sans 3");

    /// <summary>The theme shown now.</summary>
    public static NamedTheme Current { get; private set; } = NamedThemes.Tavern;

    /// <summary>Raised after <see cref="Apply"/> changed the theme.</summary>
    public static event Action? Changed;

    static AppTheme() => SetBrushes(NamedThemes.Tavern);

    private static string? _file;

    /// <summary>
    /// Where the chosen theme is kept (one line, its id): the theme there is shown now, and every later change is written
    /// to it, so the app opens in the theme it was left in.
    /// </summary>
    public static void Load(string file)
    {
        _file = file;
        string? id = null;
        try
        {
            if (File.Exists(file)) id = File.ReadAllText(file).Trim();
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        Show(id);
    }

    /// <summary>Shows the app in a theme (by id; an unknown id is Tavern), at once, and keeps it for next time.</summary>
    public static void Apply(string? id)
    {
        Show(id);
        if (_file is null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            File.WriteAllText(_file, Current.Id);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static void Show(string? id)
    {
        var theme = NamedThemes.Find(id) ?? NamedThemes.Tavern;
        Current = theme;
        SetBrushes(theme);
        if (Application.Current is { } app)
        {
            app.Resources[TitleFontKey] = theme.TitleSerif ? Cinzel : Interface;
            if (FluentPalette(app) is { } palette) theme.Fill(palette);
        }
        Changed?.Invoke();
    }

    /// <summary>A title in the theme's title face (Cinzel in Tavern), following theme changes.</summary>
    public static void UseTitleFont(TextBlock title) => title.Classes.Add("title");

    private static void SetBrushes(NamedTheme t)
    {
        Set(OutputBackground, t.Background);
        Set(Background, t.Background);
        Set(Bar, t.Bar);
        Set(Panel, t.Panel);
        Set(Key, t.Key);
        Set(KeyMain, t.KeyMain);
        Set(InputBackground, t.Input);
        Set(Line, t.Line);
        Set(Border, t.Border);
        Set(Text, t.Text);
        Set(OutputText, t.OutputText);
        Set(Muted, t.Muted);
        Set(Accent, t.Accent);
        Set(AccentText, t.AccentText);
        Set(OnAccent, t.OnAccent);
        Set(Badge, t.Badge);
        Set(Danger, t.Danger);
        Set(Warning, t.Warning);
        Set(Overlay, NamedThemes.WithAlpha(t.Bar, 0xF2));
        Set(Floating, NamedThemes.WithAlpha(t.Bar, 0xF7));
        Set(Pill, NamedThemes.WithAlpha(t.Line, 0xCC));
        Set(Selection, NamedThemes.WithAlpha(t.AccentText, 0x66));
        Set(Track, t.Track);
        Set(Hp, t.Hp);
        Set(Mp, t.Mp);
        Set(Mv, t.Mv);
    }

    private static void Set(IBrush brush, Color color) => ((SolidColorBrush)brush).Color = color;

    private static ColorPaletteResources? FluentPalette(Application app)
    {
        foreach (var styles in app.Styles)
        {
            var fluent = styles as FluentTheme ?? (styles as Styles)?.OfType<FluentTheme>().FirstOrDefault();
            if (fluent is not null && fluent.Palettes.TryGetValue(ThemeVariant.Dark, out var palette)) return palette;
        }
        return null;
    }
}
