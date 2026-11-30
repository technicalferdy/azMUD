using AVFoundation;
using AzMud.Mobile;
using Foundation;

namespace AzMud.iOS;

/// <summary>
/// Windows › Keep Connection Alive in Background: plays a second of silence in a loop (mixed with other apps' audio, at
/// volume 0), which keeps iOS from suspending the app, so MUD connections stay open while another app is in front. Needs
/// the <c>audio</c> background mode (Info.plist). App Store review rejects background audio used only for this
/// (guideline 2.5.4): fine for personal and TestFlight builds.
/// </summary>
public sealed class SilentAudioKeepAlive : IKeepAlive
{
    private AVAudioPlayer? _player;

    public bool Enabled
    {
        get => _player is not null;
        set
        {
            if (value) Start();
            else Stop();
        }
    }

    private void Start()
    {
        if (_player is not null) return;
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
        if (_player is null) return;
        _player.Stop();
        _player.Dispose();
        _player = null;
        AVAudioSession.SharedInstance().SetActive(false, out _);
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
