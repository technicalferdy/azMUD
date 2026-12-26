using AzMud.Mapper.UI;
using Avalonia.Media;

namespace AzMud.App.Themes;

/// <summary>
/// The map's colours in each named theme, the same on the desktop, tablets and phones: rooms, links and names in the
/// theme's greys, the way somewhere in its accent, and the room you are in in its mana colour (each theme's blue).
/// </summary>
public static class MapThemes
{
    /// <summary>The map drawn in <paramref name="t"/>.</summary>
    public static MapTheme For(NamedTheme t) => new(
        Background: t.Background, Grid: t.Panel, Text: t.OutputText, Line: t.Muted, RoomBorder: t.Input,
        RoomFill: NamedThemes.Mix(t.Border, t.Muted, 0.68), Shadow: t.Border, Path: t.AccentText)
    {
        Here = t.Mp,
        Select = t.Text,
    };

    /// <summary>The colour of one of the desktop's map resources (Styles/Theme.axaml) in a theme; null when it is not one of these.</summary>
    public static Color? Resource(NamedTheme t, string? key) => key switch
    {
        MapTheme.BackgroundKey => t.Background,
        MapTheme.GridKey => t.Panel,
        MapTheme.TextKey => t.OutputText,
        MapTheme.LineKey => t.Muted,
        MapTheme.RoomBorderKey => t.Input,
        MapTheme.RoomFillKey => NamedThemes.Mix(t.Border, t.Muted, 0.68),
        MapTheme.ShadowKey => t.Border,
        MapTheme.PathKey => t.AccentText,
        MapTheme.HereKey => t.Mp,
        MapTheme.SelectKey => t.Text,
        "MapGoBrush" => t.Accent,
        "MapGoForegroundBrush" => t.OnAccent,
        "MapStopBrush" => t.Danger,
        "MapTrackBrush" => t.Track,
        "MapIconAccentBrush" => t.AccentText,
        _ => null,
    };
}
