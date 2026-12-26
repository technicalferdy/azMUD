namespace AzMud.Mobile.Views;

/// <summary>The rooms the travel scripts know for the character's clan (0: not set).</summary>
internal sealed record MapPlaces(int Healer, int Recall, int PortalRoom);

/// <summary>A walk started from the map: where to, how many steps it was, and when the character last moved.</summary>
internal sealed class MapTrip(int target, int steps)
{
    public int Target { get; } = target;

    /// <summary>The most steps the way has been (0: the map can't count them, the scripts find the way).</summary>
    public int Steps { get; set; } = steps;

    public DateTime LastMove { get; set; } = DateTime.UtcNow;
}

/// <summary>
/// What the map page (<see cref="MapPageView"/>) asks of its session: where the character is, going somewhere, recalling
/// and stopping, the clan's places and the saved ones. One per session, so a walk is still known after the page was closed.
/// </summary>
internal sealed class MapPageHost
{
    /// <summary>The room the character is in on the map (or -1).</summary>
    public required Func<int> CurrentRoom { get; init; }

    /// <summary>The session has the travel scripts: they recall and take portals, so any room can be gone to.</summary>
    public required Func<bool> CanTravel { get; init; }

    /// <summary>Goes to a room: by <c>travel</c>, else by the map's own commands (null: it has no way there).</summary>
    public required Action<int, IReadOnlyList<string>?> Go { get; init; }

    public required Action Recall { get; init; }

    public required Action Stop { get; init; }

    /// <summary>Reads the clan's places from the scripts, and hands them back on the UI thread.</summary>
    public required Action<Action<MapPlaces>> ReadPlaces { get; init; }

    public required Func<IReadOnlyList<int>> Saved { get; init; }

    public required Action<IReadOnlyList<int>> SetSaved { get; init; }

    /// <summary>The game's last few lines.</summary>
    public required Func<IReadOnlyList<string>> Lines { get; init; }

    /// <summary>The walk under way, or null.</summary>
    public MapTrip? Trip { get; set; }

    /// <summary>The character is in <paramref name="room"/> now: the walk ends there, or goes on. True when it has just ended.</summary>
    public bool Moved(int room)
    {
        if (Trip is not { } trip) return false;
        if (room == trip.Target)
        {
            Trip = null;
            return true;
        }
        trip.LastMove = DateTime.UtcNow;
        return false;
    }
}
