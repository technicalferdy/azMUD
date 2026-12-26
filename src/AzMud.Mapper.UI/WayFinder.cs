using AzMud.Mapper.Pathing;
using AzMud.Mapper.Services;

namespace AzMud.Mapper.UI;

/// <summary>The way to a room as the map shows it (and counts its steps).</summary>
public static class WayFinder
{
    /// <summary>
    /// A recall has to save more steps than this, as with the travel scripts' <c>RecallSaveSteps</c>: else they walk, and the
    /// way drawn would not be the one taken.
    /// </summary>
    public const int RecallSavesSteps = 20;

    /// <summary>The cheapest way, but on foot rather than by a recall that hardly shortens it; null when there is none.</summary>
    public static MapPath? Way(this MapService map, int from, int to)
    {
        if (map.PathFinder.FindPath(from, to, map.PathOptions) is not { } best) return null;
        if (best.Steps.All(s => s.Portal is null)) return best;
        var walk = map.PathFinder.FindPath(from, to, map.PathOptions with { UsePortals = false });
        return walk is { Cost: < PathFinder.MazeCost } && walk.Steps.Count <= best.Steps.Count + RecallSavesSteps ? walk : best;
    }
}
