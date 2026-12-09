namespace AzMud.Mobile;

/// <summary>
/// Keeps the app running in the background so sessions stay connected (the iOS app plays silent audio; see
/// AzMud.iOS/SilentAudioKeepAlive.cs). Set by the platform's head; null where there is nothing to do (the desktop
/// preview).
/// </summary>
public interface IKeepAlive
{
    bool Enabled { get; set; }
}

/// <summary>The "Keep connection alive in the background" option: the platform's way, and the saved choice.</summary>
public static class KeepAlive
{
    /// <summary>The platform's keep-alive, set by the app's head before the app starts.</summary>
    public static IKeepAlive? Platform { get; set; }

    // On unless turned off: the file records the choice ("on" or "off"); no file (a new install, or one from before it
    // was on by default) means on.
    private static string ChoiceFile => Path.Combine(MobilePaths.Home, "keep-alive");

    /// <summary>On or off (remembered between launches; on unless turned off). Off when the platform has none.</summary>
    public static bool Enabled
    {
        get => Platform?.Enabled == true;
        set
        {
            if (Platform is null) return;
            Platform.Enabled = value;
            try
            {
                Directory.CreateDirectory(MobilePaths.Home);
                File.WriteAllText(ChoiceFile, value ? "on" : "off");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>Turns the keep-alive on at start unless it was turned off.</summary>
    public static void RestoreChoice()
    {
        if (Platform is null) return;
        string? choice = null;
        try
        {
            if (File.Exists(ChoiceFile)) choice = File.ReadAllText(ChoiceFile).Trim();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        if (choice != "off") Platform.Enabled = true;
    }
}
