using Android.App;
using Android.Content.PM;
using Android.Views;
using Avalonia.Android;

namespace AzMud.Droid;

/// <summary>
/// The app's one screen. It stays alive through rotation and resizing (the configuration changes are handled by
/// Avalonia, not by restarting the activity), and the window shrinks for the on-screen keyboard.
/// </summary>
[Activity(
    Label = "azMUD",
    Theme = "@style/AzMudTheme",
    Icon = "@drawable/icon",
    MainLauncher = true,
    LaunchMode = LaunchMode.SingleTask,
    WindowSoftInputMode = SoftInput.AdjustResize,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.UiMode | ConfigChanges.ScreenLayout
                           | ConfigChanges.SmallestScreenSize | ConfigChanges.Density | ConfigChanges.Keyboard | ConfigChanges.KeyboardHidden)]
public sealed class MainActivity : AvaloniaMainActivity
{
    /// <summary>The activity is on screen (notifications are only posted while it is not).</summary>
    public static bool IsInForeground { get; private set; }

    /// <summary>The running activity (asking for permissions needs one).</summary>
    public static MainActivity? Current { get; private set; }

    protected override void OnCreate(Android.OS.Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        Current = this;
    }

    protected override void OnResume()
    {
        base.OnResume();
        IsInForeground = true;
    }

    protected override void OnPause()
    {
        IsInForeground = false;
        AzMud.Mobile.AppLifecycle.OnLeaving(); // open sessions' layouts and settings, before the app can be ended
        base.OnPause();
    }

    protected override void OnDestroy()
    {
        if (ReferenceEquals(Current, this)) Current = null;
        base.OnDestroy();
    }
}
