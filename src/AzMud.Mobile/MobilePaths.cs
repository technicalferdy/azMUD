namespace AzMud.Mobile;

/// <summary>Where the touch app keeps its data (session folders: Lua scripts, zScript data, logs).</summary>
public static class MobilePaths
{
    /// <summary>
    /// iOS: <c>Documents/azMUD</c> in the app's container (shown in the Files app). Elsewhere (the Mac preview):
    /// <c>~/.azMUD-mobile-preview</c>, so trying the touch UI never touches the desktop app's <c>~/.azMUD</c>.
    /// <c>AZMUD_HOME</c> overrides both, as in the desktop app.
    /// </summary>
    public static string Home { get; } = Resolve();

    private static string Resolve()
    {
        if (Environment.GetEnvironmentVariable("AZMUD_HOME") is { Length: > 0 } home) return home;
        if (OperatingSystem.IsIOS())
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "azMUD");
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".azMUD-mobile-preview");
    }
}
