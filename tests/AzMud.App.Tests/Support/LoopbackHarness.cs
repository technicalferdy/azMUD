using AzMud.App.Mapping;
using AzMud.App.Session;
using AzMud.App.ViewModels;
using AzMud.Client;
using AzMud.Core.Model;

namespace AzMud.App.Tests.Support;

/// <summary>
/// A real <see cref="ClientSession"/> (UI-thread dispatcher) connected to the in-process <see cref="LoopbackMud"/>
/// through the App's <see cref="MainWindowViewModel"/>, with the loopback world's map.
/// </summary>
public sealed class LoopbackHarness : IAsyncDisposable
{
    private LoopbackHarness(TempDir dir, LoopbackMud mud, MainWindowViewModel vm, FakeWindowService windows, Profile profile)
    {
        Dir = dir;
        Mud = mud;
        ViewModel = vm;
        Windows = windows;
        Profile = profile;
    }

    public TempDir Dir { get; }
    public LoopbackMud Mud { get; }

    /// <summary>The session's script engines (null without scripting).</summary>
    public AzMud.App.Scripting.SessionScripting? Scripting => Session.Scripting;
    public MainWindowViewModel ViewModel { get; }
    public FakeWindowService Windows { get; }
    public Profile Profile { get; }

    public ClientMudSession Session => (ClientMudSession)ViewModel.Session!;
    public ClientSession Client => Session.Client;
    public SessionMapper Mapper => Session.Mapper!;
    public MapperViewModel MapperView => ViewModel.Mapper;

    /// <summary>Connects and waits until the mapper has located the player (from the first GMCP Room.Info).</summary>
    /// <param name="scripting">Attach the zScript and Lua engines (the app's default); false tests the engine-less paths.</param>
    /// <param name="createMap">Writes the map to the given path (default: the loopback world's, <see cref="LoopbackMud.CreateMap"/>).</param>
    public static async Task<LoopbackHarness> StartAsync(bool withMap = true, LoopbackMud? mud = null, Action<Profile>? configure = null,
        bool scripting = true, Profile? profile = null, FakeWindowService? windows = null, Action<string>? createMap = null)
    {
        var dir = new TempDir();
        mud ??= new LoopbackMud();
        var map = dir.File("loopback.dbm");
        if (withMap)
        {
            if (createMap is not null) createMap(map);
            else LoopbackMud.CreateMap(map);
        }
        profile ??= LoopbackMud.CreateProfile(withMap ? map : null);
        if (withMap) profile.MapFile = map;
        // The mapper tests are of cMUD's toolbars and menus; MapSimpleLayoutTests turns the simple layout on.
        profile.Options.TryAdd(AzMud.App.Views.MapSimpleLayout.OptionKey, "off");
        configure?.Invoke(profile);
        var factory = new ClientSessionFactory(scripting) { Loopback = mud, DataDirectory = dir.Path };
        windows ??= new FakeWindowService();
        var vm = Ui.CreateMainViewModel(factory, windows);
        var h = new LoopbackHarness(dir, mud, vm, windows, profile);
        vm.ConnectTo(profile);
        await Ui.WaitUntil(() => h.Client.IsConnected, what: "connection");
        if (withMap)
            await Ui.WaitUntil(() => h.Mapper.Map is { CurrentRoomId: >= 0 }, what: "map opened and player located");
        return h;
    }

    /// <summary>The map room key of a loopback vnum.</summary>
    public int Key(int vnum) => Mapper.Map!.Database.RoomsByVnum(vnum).Single().Id;

    public int CurrentVnum => Mapper.Map!.Database.GetRoom(Mapper.Map.CurrentRoomId)?.Vnum ?? -1;

    public async ValueTask DisposeAsync()
    {
        ViewModel.Dispose();
        await Task.Delay(20);
        Ui.Drain();
        Dir.Dispose();
    }
}
