using AzMud.App.Tests.Support;
using AzMud.App.Themes;
using AzMud.App.Views;
using AzMud.Mapper.UI;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;

namespace AzMud.App.Tests;

/// <summary>The map panel's simple layout: what it hides and brings back, its card, and the map's colours in a named theme.</summary>
public class MapSimpleLayoutTests
{
    private static TextBlock? Text(MapHostWindow window, string text) =>
        window.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(t => t.IsEffectivelyVisible && t.Text == text);

    [AvaloniaFact]
    public async Task Hides_cMUDs_rows_and_offers_Go_for_the_room_clicked()
    {
        await using var h = await LoopbackHarness.StartAsync(configure: p => p.Options[MapSimpleLayout.OptionKey] = "on");
        var window = new MapHostWindow { DataContext = h.MapperView, Width = 1000, Height = 640 };
        window.Show();
        Ui.Drain();
        Assert.False(window.Panel.FindControl<Border>("MainToolbar")!.IsEffectivelyVisible);
        Assert.False(window.Panel.Menu.IsEffectivelyVisible);
        Assert.NotNull(Text(window, "Recall"));
        Assert.Null(Text(window, "Healer")); // no travel scripts in this session
        Assert.Null(Text(window, "Go"));

        h.MapperView.View.Select(h.Key(1004));
        Ui.Drain();
        Assert.NotNull(Text(window, "Go"));
        Assert.NotEmpty(h.MapperView.View.PathRoomIds);

        h.MapperView.EditMode = true;
        Ui.Drain();
        Assert.NotNull(Text(window, "Done editing"));
        Assert.True(window.Panel.FindControl<Border>("DrawBar")!.IsEffectivelyVisible);
        window.Close();
    }

    [Fact]
    public void Every_named_theme_draws_the_map_in_its_own_colours()
    {
        foreach (var theme in NamedThemes.All)
        {
            var map = MapThemes.For(theme);
            Assert.Equal(map.Background, MapThemes.Resource(theme, MapTheme.BackgroundKey));
            Assert.Equal(map.RoomFill, MapThemes.Resource(theme, MapTheme.RoomFillKey));
            Assert.Equal(map.Path, MapThemes.Resource(theme, MapTheme.PathKey));
            Assert.NotEqual(map.Path, map.Here);
            Assert.NotEqual(map.RoomFill, map.Here);
        }
    }
}
