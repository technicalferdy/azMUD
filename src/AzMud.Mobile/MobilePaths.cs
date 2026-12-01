namespace AzMud.Mobile;

/// <summary>Where the touch app keeps its data (session folders: Lua scripts, zScript data, logs).</summary>
public static class MobilePaths
{
    /// <summary>
    /// iOS: <c>Documents/azMUD</c> in the app's container (shown in the Files app). Android: <c>azMUD</c> in the app's
    /// own files. Elsewhere (the Mac preview):
    /// <c>~/.azMUD-mobile-preview</c>, so trying the touch UI never touches the desktop app's <c>~/.azMUD</c>.
    /// <c>AZMUD_HOME</c> overrides both, as in the desktop app.
    /// </summary>
    public static string Home { get; } = Resolve();

    private static string Resolve()
    {
        if (Environment.GetEnvironmentVariable("AZMUD_HOME") is { Length: > 0 } home) return home;
        if (OperatingSystem.IsIOS())
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "azMUD");
        // Android: the app's own files (other apps and file managers cannot see them; Save Log As… and Export copy out).
        if (OperatingSystem.IsAndroid())
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "azMUD");
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".azMUD-mobile-preview");
    }
}
