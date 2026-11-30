using AzMud.App.Scripting;
using AzMud.Client;
using AzMud.Lua;
using AzMud.ZScript;

namespace AzMud.Mobile.Sessions;

/// <summary>
/// The script engines of one session, as the desktop app's SessionScripting sets them up: zScript (the command
/// processor and trigger patterns) and Lua, whose <c>zs</c> object reaches zScript through a <see cref="ZScriptBridge"/>.
/// Files go to <c>&lt;data&gt;/sessions/&lt;name&gt;/</c> (<c>scripts/</c> for Lua modules, <c>data/</c> for zScript).
/// </summary>
public sealed class MobileScripting : IDisposable
{
    private bool _disposed;

    /// <summary>
    /// Whether Lua can run here. The iOS app turns it off in the simulator: KeraLua's iOS library is built for devices only,
    /// so the simulator build leaves it out (see AzMud.iOS.csproj). zScript works everywhere.
    /// </summary>
    public static bool LuaAvailable { get; set; } = true;

    public MobileScripting(ClientSession session, string dataRoot)
    {
        Session = session;
        Folder = Path.Combine(dataRoot, "sessions", SafeName(session.Profile.Name));
        var scripts = Directory.CreateDirectory(Path.Combine(Folder, "scripts")).FullName;
        var data = Directory.CreateDirectory(Path.Combine(Folder, "data")).FullName;
        ZScript = new ZScriptEngine(new ZScriptOptions { DataDirectory = data, GlobalsFile = Path.Combine(dataRoot, "globals.ini") });
        // zScript first: it becomes the command processor and the pattern compiler.
        session.RegisterEngine(ZScript);
        if (LuaAvailable)
        {
            Lua = new LuaScriptEngine(new LuaEngineOptions { ScriptsDirectory = scripts }) { Bridge = new ZScriptBridge(ZScript) };
            session.RegisterEngine(Lua);
        }
        else session.Post(() => session.Echo("Lua is not available in the iOS simulator (zScript is); it works on a real iPhone or iPad."));
    }

    public ClientSession Session { get; }

    /// <summary>The session folder.</summary>
    public string Folder { get; }

    public ZScriptEngine ZScript { get; }

    /// <summary>The Lua engine, or null where Lua cannot run (<see cref="LuaAvailable"/>).</summary>
    public LuaScriptEngine? Lua { get; }

    private static string SafeName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var safe = new string(name.Select(c => invalid.Contains(c) || c == ':' ? '_' : c).ToArray()).Trim();
        return safe.Length == 0 ? "Session" : safe;
    }

    /// <summary>Stops the scripts and closes the Lua state. Script thread only.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Session.AbortScripts();
        Lua?.Dispose();
    }
}
