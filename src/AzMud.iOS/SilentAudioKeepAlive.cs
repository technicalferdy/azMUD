using AVFoundation;
using AzMud.Mobile;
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
        // An interruption over (or a new one beginning, after which iOS may not say it ended): play again.
        _observers.Add(AVAudioSession.Notifications.ObserveInterruption((_, args) =>
        {
            if (args.InterruptionType == AVAudioSessionInterruptionType.Ended) Resume();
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

    private void Play()
    {
        if (_player is { } existing)
        {
            AVAudioSession.SharedInstance().SetActive(true, out _);
            if (existing.Play()) return;
            // A player that will not start again is made anew.
            Drop();
        }
        var session = AVAudioSession.SharedInstance();
        session.SetCategory(AVAudioSessionCategory.Playback, AVAudioSessionCategoryOptions.MixWithOthers, out _);
        session.SetActive(true, out _);
        var player = AVAudioPlayer.FromData(NSData.FromArray(SilentWave()), out var error);
        if (player is null)
        {
            System.Diagnostics.Trace.WriteLine($"azMUD: the keep-alive audio could not start: {error?.LocalizedDescription}");
            return;
        }
        player.NumberOfLoops = -1;
        player.Volume = 0;
        player.PrepareToPlay();
        player.Play();
        _player = player;
    }

    private void Stop()
    {
        _wanted = false;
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
