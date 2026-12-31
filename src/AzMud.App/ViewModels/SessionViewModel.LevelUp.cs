using System.Globalization;
using AzMud.App.Session;
using AzMud.Client.Gmcp;
using AzMud.Core.Model;
using AzMud.Core.Scripting;
using AzMud.Mobile.LevelUp;
using AzMud.Mobile.Maps;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AzMud.App.ViewModels;

/// <summary>
/// Level Up on the desktop (shared with the phone app: src/AzMud.Mobile/LevelUp): it walks one of DSL's mapped areas and
/// fights what it finds, resting, fleeing, keeping buffs up and doing laps. The session feeds it the game's lines and
/// GMCP vitals; <see cref="RoomTracker"/> reads which room the character is in, and DSL's world map
/// (<see cref="WorldMap"/>, ~/.azMUD/maps/DSLMud.dbm) finds the way to an area's start. Actions › Level Up… opens it.
/// </summary>
public sealed partial class SessionViewModel
{
    private LevelUpEngine? _levelUp;
    private readonly RoomTracker _room = new();
    private int _mapRoom = -1; // where the character is on the world map, or -1
    private ClientMudSession? _levelUpClient;
    private bool _levelUpWindowOpen;

    /// <summary>The toolbar's Level Up button is lit: its window is open, or a run is going.</summary>
    [ObservableProperty]
    public partial bool IsLevelUpLit { get; set; }

    /// <summary>Level Up's buttons for over the output (play or pause, stop, speed), or null without a session. A new one for each view.</summary>
    internal AzMud.Mobile.Views.LevelUpBar? NewLevelUpBar() =>
        _levelUp is { } engine && _levelUpClient?.Profile is { } profile
            ? new AzMud.Mobile.Views.LevelUpBar(engine, profile, () => Shell.Library.MarkDirty(profile), "levelup.bar", touch: false)
            : null;

    /// <summary>The session got its Level Up, or lost it: the output's view asks for new buttons.</summary>
    internal event Action? LevelUpBarChanged;

    private void UpdateLevelUpLit() => IsLevelUpLit = _levelUpWindowOpen || _levelUp?.IsActive == true;

    private void AttachLevelUp(ClientMudSession client)
    {
        _levelUpClient = client;
        var engine = _levelUp = new LevelUpEngine(new LevelUpHost(
            command => _session?.SubmitInput(command),
            code => _session?.RunScript(code, ScriptLanguage.ZScript),
            (variable, value) => Evaluate(client, "@" + variable, value),
            text => LocalLine(text)));
        engine.Changed += () =>
        {
            StatusStrip.SetItem("levelup", engine.Summary.Length > 0 ? "Level Up: " + engine.Summary : "");
            StatusStrip.Window.Affects.SetLevelUp(engine.IsActive);
            UpdateLevelUpLit();
        };
        client.Client.GmcpUpdated += OnLevelUpGmcp;
        client.Client.GmcpUpdated += OnAffectsGmcp;
        _room.Changed += LocateOnWorldMap;
        WorldMap.Loaded += OnWorldMapLoaded;
        _ = WorldMap.LoadAsync();
        LevelUpBarChanged?.Invoke();
    }

    private void DetachLevelUp()
    {
        if (_levelUp is { IsActive: true } engine) engine.Stop("the session closed.");
        if (_levelUpWindowOpen) ToggleLevelUp(); // its window belongs to this session's run: closed with it
        if (_levelUpClient is { } client)
        {
            client.Client.GmcpUpdated -= OnLevelUpGmcp;
            client.Client.GmcpUpdated -= OnAffectsGmcp;
        }
        _room.Changed -= LocateOnWorldMap;
        WorldMap.Loaded -= OnWorldMapLoaded;
        _levelUp = null;
        _levelUpClient = null;
        _mapRoom = -1;
        UpdateLevelUpLit();
        LevelUpBarChanged?.Invoke();
    }

    /// <summary>A line from the game (not one of azMUD's own): Level Up and the room tracker read it.</summary>
    private void OnLevelUpLine(string text)
    {
        _levelUp?.OnLine(text);
        _room.OnLine(text);
    }

    /// <summary>GMCP (script thread): the Affects window's spells, fighting and language.</summary>
    private void OnAffectsGmcp(object? sender, GmcpUpdate update)
    {
        if (_levelUpClient is { } client) StatusStrip.Window.Affects.OnGmcp(client.Client.Gmcp, update.Package);
    }

    /// <summary>GMCP (script thread): DSL's char_data gives the vitals Level Up rests and flees by; remove_affect a buff to cast again.</summary>
    private void OnLevelUpGmcp(object? sender, GmcpUpdate update)
    {
        if (_levelUp is not { } engine || _levelUpClient is not { } client) return;
        var gmcp = client.Client.Gmcp;
        var package = update.Package.ToLowerInvariant();
        if (package.StartsWith("char_data", StringComparison.Ordinal))
        {
            static int Percent(string? value, string? max) =>
                double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) &&
                double.TryParse(max, NumberStyles.Float, CultureInfo.InvariantCulture, out var m) && m > 0
                    ? (int)Math.Round(v * 100 / m) : 100;
            var hp = Percent(gmcp.GetText("char_data.hp"), gmcp.GetText("char_data.max_hp"));
            var mana = Percent(gmcp.GetText("char_data.mana"), gmcp.GetText("char_data.max_mana"));
            var fighting = gmcp.GetText("char_data.is_fighting") is { } f && f.Trim() is not ("0" or "" or "false");
            Dispatcher.UIThread.Post(() => engine.OnVitals(hp, mana, fighting));
        }
        else if (package == "remove_affect" && gmcp.GetText("remove_affect.n") is { Length: > 0 } spell)
            Dispatcher.UIThread.Post(() => engine.OnSpellDropped(spell));
        else if (package == "add_affect" && gmcp.GetText("add_affect.n") is { Length: > 0 } added)
            Dispatcher.UIThread.Post(() => engine.OnSpellAdded(added));
    }

    /// <summary>A zScript expression's value ("@asylum"), worked out on the script thread and handed back on the UI thread.</summary>
    private static void Evaluate(ClientMudSession client, string expression, Action<string?> result) => client.Client.Post(() =>
    {
        string? value;
        try
        {
            value = client.Client.GetEngine(ScriptLanguage.ZScript)?.Evaluate(expression, new ScriptContext());
        }
        catch (Exception)
        {
            value = null;
        }
        Dispatcher.UIThread.Post(() => result(value));
    });

    private void OnWorldMapLoaded() => Dispatcher.UIThread.Post(LocateOnWorldMap);

    // Rooms by name in the map the session's panel shows (whatever file it is), made again when the map changes or grows.
    private WorldMap? _panelIndex;
    private object? _panelDatabase;

    /// <summary>
    /// Places the character from the room name the game just showed (a look, or arriving in a room): on the world map
    /// (Level Up's walks), and on the map the session's panel shows, whichever file that is, found there by name. DSL
    /// sends no room data, so the mapper would not know otherwise. Not during a walk the mapper is making (it follows its
    /// own steps), and only when the room is sure, or the marker is nowhere yet.
    /// </summary>
    private void LocateOnWorldMap()
    {
        if (_room.Room is not { } name) return;
        if (WorldMap.Current is { } world && world.Locate(name, _mapRoom) is { } onWorld) _mapRoom = onWorld.RoomId;
        if (SessionMapper is not { Map: { } map } mapper || mapper.ActiveWalk is not null) return;
        if (!ReferenceEquals(_panelDatabase, map.Database) || _panelIndex is null || _panelIndex.RoomCount != map.Database.Rooms.Count(r => !r.IsDeleted))
        {
            _panelIndex = WorldMap.Index(map.Database);
            _panelDatabase = map.Database;
        }
        if (_panelIndex.Locate(name, map.CurrentRoomId) is not { } found) return;
        if (map.CurrentRoomId == found.RoomId || !found.Sure && map.CurrentRoomId >= 0) return;
        mapper.Teleport(found.RoomId);
    }

    /// <summary>
    /// Level Up: the way from here to an area's start room (null when the map can't tell): with the travel scripts, which
    /// also recall and take portals, when the session's own map has that room, else the world map's steps.
    /// </summary>
    private LevelUpWalk? MapPathToStart(LevelUpArea area)
    {
        if (WorldMap.Current is not { } world || _mapRoom <= 0 || LevelUpStarts.Find(world, area) is not { } start) return null;
        var name = world.Database.GetRoom(start)?.Name ?? "";
        var travel = _levelUpClient?.Profile.FindAlias("travel") is not null
                     && SessionMapper?.Map?.Database.GetRoom(start)?.Name is { } own && RoomTracker.Same(own, name);
        bool There() => LevelUpStarts.Standing(world, start, _mapRoom, _room);
        var commands = There() ? [] : world.PathCommands(_mapRoom, start);
        if (commands is null && !travel) return null;
        return new LevelUpWalk
        {
            Steps = commands?.Count,
            To = name,
            Go = () =>
            {
                if (travel) _session?.SubmitInput("travel " + start.ToString(CultureInfo.InvariantCulture));
                else foreach (var command in commands ?? []) _session?.SubmitInput(command);
            },
            Halt = StopLevelUpWalk,
            Arrived = There,
            Alike = () => RoomTracker.Same(_room.Room, name),
        };
    }

    /// <summary>
    /// "~" makes DSL drop the commands it has not carried out yet, and the travel scripts forget the walk (a portal still to
    /// enter, a door just opened), as the map's Stop does.
    /// </summary>
    private void StopLevelUpWalk()
    {
        _session?.SendKeys("~\r\n", localEcho: false);
        if (_levelUpClient is not { Profile: { } profile } client || profile.FindAlias("travel") is null) return;
        _session?.RunScript("#STOP;#NODIR 1;#var TravelEnter \"\";#var TravelLandRoom \"\";#var WalkDest \"\";#var DoorGuard \"\";#var PortalPending \"\"",
            ScriptLanguage.ZScript);
        client.Client.Post(() =>
        {
            foreach (var waiting in profile.All<Trigger>()
                         .Where(t => t.Has(TriggerFlags.Temporary) && t.Script.Contains("travelgo", StringComparison.OrdinalIgnoreCase)).ToList())
                waiting.Parent?.Remove(waiting);
            client.Client.NotifySettingsChanged(null);
        });
    }

    /// <summary>How much smaller than on a phone the desktop draws Level Up's window.</summary>
    private const double LevelUpScale = 0.8;

    /// <summary>Actions › Level Up…: opens its window, or closes it when it is open.</summary>
    [RelayCommand]
    private void ToggleLevelUp()
    {
        if (_levelUp is not { } engine || _levelUpClient?.Profile is not { } profile)
        {
            LocalLine("Level Up needs a session with scripts: open your DSL session first.", error: true);
            return;
        }
        var key = (nameof(ToggleLevelUp), this);
        var title = $"Level Up: {profile.Name}";
        var open = Shell.Windows.ToggleToolWindow(key, title, () =>
        {
            var view = new AzMud.Mobile.Views.LevelUpView(engine, _room, MapPathToStart, profile,
                () => Shell.Library.MarkDirty(profile),
                () => Shell.Windows.ToggleToolWindow(key, title, () => new Avalonia.Controls.Panel()));
            view.SetDoneVisible(false);
            // The page is sized for a phone's touch: on the desktop it is drawn smaller (text, fields and buttons alike).
            return new Avalonia.Controls.LayoutTransformControl
            {
                LayoutTransform = new Avalonia.Media.ScaleTransform(LevelUpScale, LevelUpScale),
                Child = view,
            };
        }, closed: () =>
        {
            _levelUpWindowOpen = false;
            UpdateLevelUpLit();
        });
        if (open) _levelUpWindowOpen = true;
        UpdateLevelUpLit();
    }

    /// <summary>
    /// Tools › Map › Update Mapped Areas: downloads DSL's world map again (the Level Up areas are updated from Level Up's
    /// window). A session showing that map closes it while it is replaced, and opens it again after.
    /// </summary>
    [RelayCommand]
    private async Task UpdateMappedAreas()
    {
        var mapper = SessionMapper;
        var usesWorldMap = mapper?.Profile.MapFile is { Length: > 0 } file && SamePath(file, WorldMap.FilePath);
        if (usesWorldMap) mapper!.Close(save: false);
        try
        {
            var (areas, rooms) = await WorldMap.DownloadAsync(new Progress<string>(text => StatusText = text));
            StatusText = $"Map updated: {areas:N0} areas, {rooms:N0} rooms.";
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            StatusText = "The map could not be updated: " + ex.Message;
            LocalLine(StatusText, error: true);
        }
        finally
        {
            if (usesWorldMap) await mapper!.OpenProfileMapAsync();
        }
    }

    private static bool SamePath(string a, string b)
    {
        try
        {
            return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return false; }
    }
}
