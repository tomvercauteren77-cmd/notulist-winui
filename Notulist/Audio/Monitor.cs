using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace Notulist;

/// <summary>
/// Bewaakt één kanaal (microfoon of computergeluid): wanneer kwam er laatst spraak of geluid binnen? Met een
/// aanpassende ruisvloer, zoals bij het knippen: "spraak" = duidelijk boven de ruis.
/// </summary>
public sealed class SignalWatch(double minLevel, double deadLevel = 0.0003)
{
    /// <summary>Ondergrens voor spraak; de microfoontest past ze aan.</summary>
    public double MinLevel { get; set; } = minLevel;
    double _floor = 0.01;
    public DateTime LastActive { get; private set; } = DateTime.Now;
    /// <summary>Laatste keer dat er überhaupt signaal was (een gedempte microfoon geeft nullen of bijna nullen).</summary>
    public DateTime LastAlive { get; private set; } = DateTime.Now;
    public double Level { get; private set; }

    public void Reset(DateTime now)
    {
        LastActive = LastAlive = now;
        _floor = 0.01;
    }

    public bool Feed(double level, DateTime now)
    {
        Level = level;
        _floor = level < _floor ? level : _floor * 1.003 + 1e-6;
        if (level > deadLevel) LastAlive = now;
        var active = level > Math.Max(MinLevel, _floor * 3);
        if (active) LastActive = now;
        return active;
    }

    public double SilentFor(DateTime now) => (now - LastActive).TotalSeconds;
    public double DeadFor(DateTime now) => (now - LastAlive).TotalSeconds;
}

/// <summary>Een stuk opname afspelen (16 kHz mono PCM) op het standaardafspeelapparaat, om een passage na te luisteren.</summary>
public sealed class Player : IDisposable
{
    WasapiOut? _out;
    DateTime _started;
    public double StartSeconds { get; private set; }
    public bool Playing => _out?.PlaybackState == PlaybackState.Playing;
    public double Position => StartSeconds + (Playing ? (DateTime.Now - _started).TotalSeconds : 0);
    public event Action? Stopped;

    public void Play(byte[] pcm, double startSeconds)
    {
        Stop();
        if (pcm.Length < 2) return;
        using var en = new MMDeviceEnumerator();
        var dev = en.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
        var mix = dev.AudioClient.MixFormat;
        ISampleProvider src = new RawSourceWaveStream(new MemoryStream(pcm), new WaveFormat(Util.SR, 16, 1)).ToSampleProvider();
        if (mix.SampleRate != Util.SR) src = new WdlResamplingSampleProvider(src, mix.SampleRate);
        var multi = new MultiplexingSampleProvider(new[] { src }, Math.Max(1, mix.Channels));
        for (int c = 0; c < Math.Max(1, mix.Channels); c++) multi.ConnectInputToOutput(0, c);
        var o = new WasapiOut(dev, AudioClientShareMode.Shared, true, 100);
        o.Init(new SampleToWaveProvider(multi));
        o.PlaybackStopped += (_, _) =>
        {
            if (!ReferenceEquals(_out, o)) return;
            Stopped?.Invoke();
        };
        _out = o;
        StartSeconds = startSeconds;
        _started = DateTime.Now;
        o.Play();
    }

    public void Stop()
    {
        var o = _out;
        _out = null;
        if (o is null) return;
        try { o.Stop(); } catch { }
        try { o.Dispose(); } catch { }
        Stopped?.Invoke();
    }

    public void Dispose() => Stop();
}
