namespace AzMud.Mobile;

/// <summary>
/// The app leaving the screen, told by each platform (Android's OnPause, iOS's DidEnterBackground; on the UI thread).
/// The system may end the app any time after that without another word (an update, a swipe away, low memory), so this
/// is when open sessions are saved.
/// </summary>
public static class AppLifecycle
{
    /// <summary>The app is going to the background.</summary>
    public static event Action? Leaving;

    public static void OnLeaving() => Leaving?.Invoke();
}
