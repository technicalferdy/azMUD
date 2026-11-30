using AzMud.App.Session;
using AzMud.Client;
using AzMud.Client.Net;
using AzMud.Core.Model;

namespace AzMud.Mobile.Sessions;

/// <summary>
/// Creates the touch app's sessions: the fake <see cref="DemoSession"/> for <see cref="DemoHost"/>, and real
/// <see cref="ClientSession"/>s (telnet, triggers, zScript and Lua) for everything else. Profiles for
/// <see cref="LoopbackMud.Host"/> connect to the in-process test MUD instead of the network.
/// </summary>
public sealed class MobileSessionFactory(MobileProfileStore store) : ISessionFactory
{
    /// <summary>The desktop app's Demo World host (SampleProfiles.DemoHost).</summary>
    public const string DemoHost = "demo.azmud.invalid";

    /// <summary>The in-process test MUD (GMCP, a small world) used by loopback profiles.</summary>
    public LoopbackMud Loopback { get; } = new();

    public MobileProfileStore Store => store;

    public static bool IsDemo(Profile profile) => string.Equals(profile.Host, DemoHost, StringComparison.OrdinalIgnoreCase);

    public static bool IsLoopback(Profile profile) => string.Equals(profile.Host, LoopbackMud.Host, StringComparison.OrdinalIgnoreCase);

    public static Profile CreateDemoProfile() => new() { Name = "Demo World", Host = DemoHost, Port = 4000 };

    public static Profile CreateLoopbackProfile()
    {
        var profile = LoopbackMud.CreateProfile();
        profile.Name = "Loopback MUD";
        return profile;
    }

    public IMudSession Create(Profile profile)
    {
        if (IsDemo(profile)) return new DemoSession(profile);
        Func<ITransport>? transport = IsLoopback(profile) ? Loopback.CreateTransport : null;
        var session = new ClientSession(profile, dispatcher: AvaloniaScriptDispatcher.Shared, transportFactory: transport);
        var scripting = new MobileScripting(session, store.DataRoot, store.FolderOf(profile));
        return new MobileClientSession(session, scripting);
    }
}
