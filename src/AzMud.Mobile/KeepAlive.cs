namespace AzMud.Mobile;

/// <summary>
/// Keeps the app running in the background so sessions stay connected (the iOS app plays silent audio; see
/// AzMud.iOS/SilentAudioKeepAlive.cs). Set by the platform's head; null where there is nothing to do (the desktop
/// preview).
/// </summary>
public interface IKeepAlive
{
    /// <summary>Running or not (the platform's own: a foreground service, silent audio).</summary>
    bool Enabled { get; set; }

    /// <summary>
    /// Run only while a session is connected (Android: the foreground service and its notification come and go with the
    /// connection); otherwise it runs whenever the option is on.
    /// </summary>
    bool OnlyWhileConnected => false;
}

/// <summary>The "Keep connection alive in the background" option: the platform's way, and the saved choice.</summary>
public static class KeepAlive
{
    /// <summary>The platform's keep-alive, set by the app's head before the app starts.</summary>
    public static IKeepAlive? Platform { get; set; }

    // On unless turned off: the file records the choice ("on" or "off"); no file (a new install, or one from before it
    // was on by default) means on.
    private static string ChoiceFile => Path.Combine(MobilePaths.Home, "keep-alive");

    private static bool _wanted;
    private static bool _running;

    /// <summary>The sessions connected now (UI thread): where the platform runs only while connected, it follows them.</summary>
    private static readonly HashSet<object> Connected = new(ReferenceEqualityComparer.Instance);

    /// <summary>The option, on or off (remembered between launches; on unless turned off). Off when the platform has none.</summary>
    public static bool Enabled
    {
        get => Platform is not null && _wanted;
        set
        {
            if (Platform is null) return;
            _wanted = value;
            try
            {
                Directory.CreateDirectory(MobilePaths.Home);
                File.WriteAllText(ChoiceFile, value ? "on" : "off");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            Update();
        }
    }

    /// <summary>At start: the option as it was left (on unless turned off).</summary>
    public static void RestoreChoice()
    {
        if (Platform is null) return;
        string? choice = null;
        try
        {
            if (File.Exists(ChoiceFile)) choice = File.ReadAllText(ChoiceFile).Trim();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        _wanted = choice != "off";
        Update();
    }

    /// <summary>A session connected or disconnected (or closed: false). UI thread.</summary>
    public static void SetConnected(object session, bool connected)
    {
        if (connected ? !Connected.Add(session) : !Connected.Remove(session)) return;
        Update();
    }

    /// <summary>Starts or stops the platform's keep-alive to match the option (and, where it asks, the connections).</summary>
    private static void Update()
    {
        if (Platform is not { } platform) return;
        var run = _wanted && (!platform.OnlyWhileConnected || Connected.Count > 0);
        if (run == _running) return;
        _running = run;
        platform.Enabled = run;
    }
}
