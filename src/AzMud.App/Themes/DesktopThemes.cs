using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;

namespace AzMud.App.Themes;

/// <summary>
/// Paints the desktop app in a named theme (<see cref="NamedThemes"/>), live. The app's own colours (Styles/Theme.axaml)
/// are taken from its Dark dictionary and recoloured by role: greys follow the theme's surfaces, lines and text by their
/// brightness; the blue accents become the theme's accent; other colours (errors, warnings) are kept; the map's are the theme's own (<see cref="MapThemes"/>). The new
/// brushes go into the application's resources, ahead of Theme.axaml, and Fluent's control colours get the theme's
/// palette. Dark, Light and Follow the System remove them again.
/// </summary>
public static class DesktopThemes
{
    private static readonly List<object> Overridden = [];

    /// <summary>
    /// Raised after <see cref="Apply"/>: what takes colours from the resources once, not through a DynamicResource (an open
    /// map), reads them again. From one named theme to another the theme variant stays Dark, so that says nothing.
    /// </summary>
    public static event Action? Changed;

    /// <summary>Applies the theme preference: a named theme's id, or Dark, Light or System.</summary>
    public static void Apply(Application app, string? preference)
    {
        Paint(app, preference);
        Changed?.Invoke();
    }

    private static void Paint(Application app, string? preference)
    {
        var theme = NamedThemes.Find(preference);
        var palette = DarkPalette(app);
        foreach (var key in Overridden) app.Resources.Remove(key);
        Overridden.Clear();
        if (theme is null)
        {
            if (palette is not null) Clear(palette);
            app.RequestedThemeVariant = preference switch
            {
                "Light" => ThemeVariant.Light,
                "System" => ThemeVariant.Default,
                _ => ThemeVariant.Dark,
            };
            return;
        }
        app.RequestedThemeVariant = ThemeVariant.Dark;
        if (DarkDictionary(app) is { } dark)
            // Looked up by key: the dictionary holds a colour nothing has used yet as something still to be made, not a brush.
            foreach (var key in dark.Keys.ToList())
            {
                if (!dark.TryGetResource(key, ThemeVariant.Dark, out var value)) continue;
                object? painted = value switch
                {
                    SolidColorBrush brush => new SolidColorBrush(Paint(theme, key as string, brush.Color), brush.Opacity),
                    Color color => Paint(theme, key as string, color),
                    _ => null,
                };
                if (painted is null) continue;
                app.Resources[key] = painted;
                Overridden.Add(key);
            }
        if (palette is not null) theme.Fill(palette);
    }

    /// <summary>A colour of the Dark dictionary in <paramref name="theme"/>.</summary>
    public static Color Paint(NamedTheme theme, string? key, Color source)
    {
        if (MapThemes.Resource(theme, key) is { } map) return map;
        if (key is not null && (key.Contains("AccentForeground", StringComparison.Ordinal) || key.Contains("IconForeground", StringComparison.Ordinal)))
            return NamedThemes.WithAlpha(theme.OnAccent, source.A);
        var hsl = source.ToHsl();
        Color painted;
        if (hsl.S < 0.2 || hsl.L < 0.06 || hsl.L > 0.96)
        {
            // A grey: the theme's surface, line or text at the same brightness.
            painted = Ramp(theme, (0.2126 * source.R + 0.7152 * source.G + 0.0722 * source.B) / 255.0);
        }
        else if (hsl.H is >= 195.0 and <= 255.0)
        {
            // The blue accent: the theme's accent, from its darkest (a tinted surface) to its lightest (accent text).
            painted = hsl.L < 0.32
                ? NamedThemes.Mix(theme.Panel, theme.Accent, hsl.L / 0.32 * 0.6)
                : NamedThemes.Mix(theme.Accent, theme.AccentText, (hsl.L - 0.35) / 0.4);
        }
        else return source;
        return NamedThemes.WithAlpha(painted, source.A);
    }

    /// <summary>The theme's greys, from the input fields' black up to the text.</summary>
    private static Color Ramp(NamedTheme t, double luminance)
    {
        (double At, Color Color)[] stops =
        [
            (0.03, t.Input), (0.08, t.Background), (0.12, t.Bar), (0.16, t.Panel), (0.22, t.Line), (0.29, t.Border),
            (0.5, NamedThemes.Mix(t.Border, t.Muted, 0.5)), (0.66, t.Muted), (0.82, t.OutputText), (0.94, t.Text),
        ];
        if (luminance <= stops[0].At) return stops[0].Color;
        for (var i = 1; i < stops.Length; i++)
            if (luminance <= stops[i].At)
                return NamedThemes.Mix(stops[i - 1].Color, stops[i].Color, (luminance - stops[i - 1].At) / (stops[i].At - stops[i - 1].At));
        return stops[^1].Color;
    }

    /// <summary>Theme.axaml's Dark dictionary.</summary>
    private static IResourceDictionary? DarkDictionary(Application app)
    {
        foreach (var provider in app.Resources.MergedDictionaries)
        {
            var dictionary = provider switch
            {
                ResourceInclude include => include.Loaded as IResourceDictionary,
                IResourceDictionary d => d,
                _ => null,
            };
            if (dictionary is not null && dictionary.ThemeDictionaries.TryGetValue(ThemeVariant.Dark, out var dark) && dark is IResourceDictionary darkDictionary)
                return darkDictionary;
        }
        return null;
    }

    /// <summary>Fluent's palette for the dark variant (made the first time: it changes nothing while empty).</summary>
    private static ColorPaletteResources? DarkPalette(Application app)
    {
        var fluent = app.Styles.OfType<FluentTheme>().FirstOrDefault();
        if (fluent is null) return null;
        if (!fluent.Palettes.TryGetValue(ThemeVariant.Dark, out var palette))
        {
            palette = new ColorPaletteResources();
            fluent.Palettes[ThemeVariant.Dark] = palette;
        }
        return palette;
    }

    /// <summary>Fluent's own colours again (every colour unset: an unset colour is Fluent's).</summary>
    private static void Clear(ColorPaletteResources p)
    {
        p.RegionColor = p.AltHigh = p.AltLow = p.AltMedium = p.AltMediumHigh = p.AltMediumLow = default;
        p.BaseHigh = p.BaseMediumHigh = p.BaseMedium = p.BaseMediumLow = p.BaseLow = default;
        p.ChromeAltLow = p.ChromeBlackHigh = p.ChromeBlackLow = p.ChromeBlackMedium = p.ChromeBlackMediumLow = default;
        p.ChromeDisabledHigh = p.ChromeDisabledLow = p.ChromeGray = p.ChromeHigh = p.ChromeLow = p.ChromeMedium = default;
        p.ChromeMediumLow = p.ChromeWhite = p.ListLow = p.ListMedium = p.ErrorText = default;
        p.Accent = Colors.Gray;
        p.Accent = default;
    }
}
