using AVFoundation;
using AzMud.Mobile;
using CallKit;
using Foundation;
using UIKit;

namespace AzMud.iOS;

/// <summary>
/// Windows › Keep Connection Alive in Background: plays a second of silence in a loop (mixed with other apps' audio, at
/// volume 0), which keeps iOS from suspending the app, so MUD connections stay open while another app is in front. Needs
/// the <c>audio</c> background mode (Info.plist). App Store review rejects background audio used only for this
/// (guideline 2.5.4): fine for personal and TestFlight builds.
/// <para>iOS stops the loop now and then: an interruption (Siri, a call, an alarm, a sound from a notification, some
/// music apps starting), a reset of its audio services, headphones or Bluetooth coming and going. It is started again
/// each time (and checked whenever the app goes to the background), or iOS would suspend the app at the next locked
/// screen and the MUD connection would drop with the keep-alive still ticked.</para>
/// </summary>
public sealed class SilentAudioKeepAlive : IKeepAlive
{
    /// <summary>The silent audio only while a session is connected: nothing to keep open otherwise.</summary>
    public bool OnlyWhileConnected => true;

    private AVAudioPlayer? _player;
    private bool _wanted;
    // While another app's audio interrupts (a Discord or phone call): tries to play again, on background time.
    private NSTimer? _retry;
    private nint _backgroundTask = UIApplication.BackgroundTaskInvalid;
    private int _tries;
    private const int MaxTries = 12; // every 2 seconds: about 25 seconds, within the background time iOS gives
    // Not a call (Siri, an alarm, a media player): left alone this long, so the other app keeps the audio and its
    // play, pause and next controls. Then tried after all, for voice chats that iOS does not list as a call.
    private const int QuietTries = 5; // 10 seconds
    private readonly CXCallObserver _calls = new();

    /// <summary>A call is ringing or going on, in any app that tells iOS about its calls (Phone, FaceTime, Discord's calls).</summary>
    private bool InCall => _calls.Calls.Any(call => !call.HasEnded);
    private readonly List<NSObject> _observers = [];

    public bool Enabled
    {
        get => _wanted;
        set
        {
            if (value) Start();
            else Stop();
        }
    }

    private void Start()
    {
        _wanted = true;
        Watch();
        Play();
    }

    /// <summary>Starts the loop again when iOS stopped it, from the events that can.</summary>
    private void Watch()
    {
        if (_observers.Count > 0) return;
        // An interruption beginning: in a call (Discord's too), try to play again at once, mixed with it, while iOS still
        // lets the app run; anything else is left alone first (see QuietTries). When it is over, play again.
        _observers.Add(AVAudioSession.Notifications.ObserveInterruption((_, args) =>
        {
            if (args.InterruptionType == AVAudioSessionInterruptionType.Began) RetryDuringInterruption();
            else
            {
                StopRetrying();
                Resume();
            }
        }));
        // iOS restarted its audio services: the old player is gone.
        _observers.Add(AVAudioSession.Notifications.ObserveMediaServicesWereReset((_, _) =>
        {
            Drop();
            Resume();
        }));
        // Headphones, a speaker or Bluetooth came or went: iOS may have paused the player.
        _observers.Add(AVAudioSession.Notifications.ObserveRouteChange((_, _) => Resume()));
        // Going to the background (and coming back): the last chance to make sure it plays.
        _observers.Add(UIApplication.Notifications.ObserveDidEnterBackground((_, _) => Resume()));
        _observers.Add(UIApplication.Notifications.ObserveWillEnterForeground((_, _) => Resume()));
    }

    /// <summary>Plays the loop again if it is wanted and not playing.</summary>
    private void Resume()
    {
        if (!_wanted) return;
        NSRunLoop.Main.BeginInvokeOnMainThread(() =>
        {
            if (!_wanted || _player is { Playing: true }) return;
            Play();
        });
    }

    /// <summary>Plays the loop (the same player, or a new one). True when it plays.</summary>
    private bool Play()
    {
        if (_player is { } existing)
        {
            AVAudioSession.SharedInstance().SetActive(true, out _);
            if (existing.Play()) return true;
            // A player that will not start again is made anew.
            Drop();
        }
        var session = AVAudioSession.SharedInstance();
        session.SetCategory(AVAudioSessionCategory.Playback, AVAudioSessionCategoryOptions.MixWithOthers, out _);
        session.SetActive(true, out var activeError);
        if (activeError is not null) return false; // another app's audio holds it (a call): not now
        var player = AVAudioPlayer.FromData(NSData.FromArray(SilentWave()), out var error);
        if (player is null)
        {
            System.Diagnostics.Trace.WriteLine($"azMUD: the keep-alive audio could not start: {error?.LocalizedDescription}");
            return false;
        }
        player.NumberOfLoops = -1;
        player.Volume = 0;
        player.PrepareToPlay();
        var playing = player.Play();
        _player = player;
        return playing;
    }

    /// <summary>
    /// Another app's audio interrupted the loop: with the background time iOS gives, tries every 2 seconds to play again,
    /// mixed with it; at once in a call (Discord, the phone), after <see cref="QuietTries"/> otherwise. Some voice apps allow that and the connection stays open; a call that
    /// does not lets azMUD be suspended, and a notification says why (it plays again when the call is over).
    /// </summary>
    private void RetryDuringInterruption()
    {
        if (!_wanted) return;
        NSRunLoop.Main.BeginInvokeOnMainThread(() =>
        {
            StopRetrying();
            if (!_wanted) return;
            var app = UIApplication.SharedApplication;
            if (app.ApplicationState != UIApplicationState.Active)
                _backgroundTask = app.BeginBackgroundTask("azMUD keep-alive", StopRetrying);
            _tries = 0;
            _retry = NSTimer.CreateRepeatingScheduledTimer(TimeSpan.FromSeconds(2), _ =>
            {
                _tries++;
                if (_wanted && _tries <= QuietTries && !InCall) return;
                if (!_wanted || Play())
                {
                    StopRetrying();
                    return;
                }
                if (_tries < MaxTries) return;
                StopRetrying();
                if (Notifications.Platform is { IsInBackground: true } notifier)
                    notifier.Notify("azMUD paused", "Another app is using the audio (a call): iOS won't let azMUD stay connected until it's over.", "azMUD");
            });
        });
    }

    private void StopRetrying()
    {
        _retry?.Invalidate();
        _retry?.Dispose();
        _retry = null;
        if (_backgroundTask != UIApplication.BackgroundTaskInvalid)
        {
            UIApplication.SharedApplication.EndBackgroundTask(_backgroundTask);
            _backgroundTask = UIApplication.BackgroundTaskInvalid;
        }
    }

    private void Stop()
    {
        _wanted = false;
        StopRetrying();
        foreach (var observer in _observers) observer.Dispose();
        _observers.Clear();
        if (_player is null) return;
        Drop();
        AVAudioSession.SharedInstance().SetActive(false, out _);
    }

    private void Drop()
    {
        _player?.Stop();
        _player?.Dispose();
        _player = null;
    }

    /// <summary>One second of silence: 8 kHz, 16-bit mono PCM in a WAV file.</summary>
    private static byte[] SilentWave()
    {
        const int rate = 8000, bytesPerSample = 2, samples = rate;
        const int dataSize = samples * bytesPerSample;
        var wave = new byte[44 + dataSize];
        using var writer = new BinaryWriter(new MemoryStream(wave));
        writer.Write("RIFF"u8);
        writer.Write(36 + dataSize);
        writer.Write("WAVE"u8);
        writer.Write("fmt "u8);
        writer.Write(16);                       // fmt chunk size
        writer.Write((short)1);                 // PCM
        writer.Write((short)1);                 // mono
        writer.Write(rate);
        writer.Write(rate * bytesPerSample);    // bytes per second
        writer.Write((short)bytesPerSample);    // block align
        writer.Write((short)16);                // bits per sample
        writer.Write("data"u8);
        writer.Write(dataSize);
        return wave;
    }
}
