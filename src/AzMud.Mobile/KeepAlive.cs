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

    private static string ChoiceFile => Path.Combine(MobilePaths.Home, "keep-alive");

    /// <summary>On or off (remembered between launches). Off when the platform has none.</summary>
    public static bool Enabled
    {
        get => Platform?.Enabled == true;
        set
        {
            if (Platform is null) return;
            Platform.Enabled = value;
            try
            {
                if (value)
                {
                    Directory.CreateDirectory(MobilePaths.Home);
                    File.WriteAllText(ChoiceFile, "on");
                }
                else if (File.Exists(ChoiceFile)) File.Delete(ChoiceFile);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>Turns the keep-alive on at start when it was on last time.</summary>
    public static void RestoreChoice()
    {
        if (Platform is not null && File.Exists(ChoiceFile)) Platform.Enabled = true;
    }
}
