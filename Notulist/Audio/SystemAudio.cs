using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace Notulist;

/// <summary>
/// Vangt op wat de computer afspeelt (de andere deelnemers in Teams, Zoom, Meet ...) via WASAPI-loopback,
/// op álle actieve afspeelapparaten tegelijk: een vergaderapp speelt vaak af op een ander apparaat dan het
/// Windows-standaardapparaat (bv. het Bluetooth-"Hands-Free"-apparaat van een headset). Het geluid wordt
/// omgezet naar 16 kHz mono en met <see cref="MixInto"/> bij de microfoon gemengd; de microfoon is de klok.
/// </summary>
public sealed class SystemAudio : IDisposable
{
    const int Cap = Util.SR * 6 / 10;      // meer dan 0,6 s achterstand: oudste weggooien (klokverschil)
    const int Keep = Util.SR * 3 / 10;

    sealed class Source
    {
        public required WasapiLoopbackCapture Capture;
        public required string Id;
        public required string Name;
        public required WaveFormat Format;
        public required SampleKind Kind;
        public readonly List<float> Input = new();   // mono, nog op de bronfrequentie
        public double Pos;
        public readonly Queue<float> Ring = new();   // 16 kHz mono, klaar om te mengen
        public double Level;
    }

    readonly List<Source> _sources = new();
    readonly object _lock = new();

    public IReadOnlyList<string> Devices { get { lock (_lock) return _sources.Select(s => s.Name).ToList(); } }

    /// <summary>Hoogste niveau (RMS) van het computergeluid in het laatste pakket.</summary>
    public double Level { get { lock (_lock) return _sources.Count == 0 ? 0 : _sources.Max(s => s.Level); } }

    Timer? _rescan;
    volatile bool _stopped;
    int _scanning;                          // 1 = AddNew loopt (een trage Bluetooth-headset kan langer dan 3 s duren)

    public enum SampleKind { Unsupported, Pcm, Float }

    static readonly Guid SubtypePcm = new("00000001-0000-0010-8000-00aa00389b71");     // KSDATAFORMAT_SUBTYPE_PCM
    static readonly Guid SubtypeFloat = new("00000003-0000-0010-8000-00aa00389b71");   // KSDATAFORMAT_SUBTYPE_IEEE_FLOAT

    /// <summary>Hoe de monsters gecodeerd zijn. Bij WAVE_FORMAT_EXTENSIBLE beslist het subformaat, niet het aantal bits:
    /// 32 bit kan zowel float als geheel getal zijn.</summary>
    public static SampleKind KindOf(WaveFormat f)
    {
        var kind = f.Encoding switch
        {
            WaveFormatEncoding.IeeeFloat => SampleKind.Float,
            WaveFormatEncoding.Pcm => SampleKind.Pcm,
            WaveFormatEncoding.Extensible when f is WaveFormatExtensible x =>
                x.SubFormat == SubtypeFloat ? SampleKind.Float : x.SubFormat == SubtypePcm ? SampleKind.Pcm : SampleKind.Unsupported,
            _ => SampleKind.Unsupported,
        };
        return kind switch
        {
            SampleKind.Float when f.BitsPerSample == 32 => SampleKind.Float,
            SampleKind.Pcm when f.BitsPerSample is 16 or 24 or 32 => SampleKind.Pcm,
            _ => SampleKind.Unsupported,
        };
    }

    /// <summary>Start de opvang op elk actief afspeelapparaat; geeft het aantal gelukte apparaten terug.
    /// Daarna wordt elke 3 s gekeken naar nieuwe apparaten (bv. een headset die pas bij het gesprek
    /// overschakelt naar "Hands-Free", of opnieuw verbonden wordt).</summary>
    public int Start()
    {
        AddNew();
        _rescan = new Timer(_ => { try { AddNew(); } catch (Exception ex) { Log.Write("computergeluid zoeken: " + ex.Message); } },
                            null, 3000, 3000);
        lock (_lock) return _sources.Count;
    }

    void AddNew()
    {
        if (_stopped) return;
        // System.Threading.Timer kan zichzelf overlappen: dan zouden twee rondes hetzelfde apparaat toevoegen
        // (computergeluid dubbel gemengd).
        if (Interlocked.Exchange(ref _scanning, 1) == 1) return;
        try { AddNewOnce(); }
        finally { Volatile.Write(ref _scanning, 0); }
    }

    void AddNewOnce()
    {
        using var en = new MMDeviceEnumerator();
        foreach (var dev in en.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
        {
            string id = dev.ID, name = dev.FriendlyName;
            lock (_lock) if (_stopped || _sources.Any(s => s.Id == id)) continue;
            WasapiLoopbackCapture? cap = null;
            bool added = false;
            try
            {
                cap = new WasapiLoopbackCapture(dev);
                var kind = KindOf(cap.WaveFormat);
                if (kind == SampleKind.Unsupported)
                {
                    Log.Write($"computergeluid: {name} overgeslagen: formaat niet ondersteund ({cap.WaveFormat})");
                    continue;                                   // finally geeft cap vrij
                }
                var c = cap;
                var src = new Source { Capture = c, Id = id, Name = name, Format = c.WaveFormat, Kind = kind };
                c.DataAvailable += (_, e) => OnData(src, e.Buffer, e.BytesRecorded);
                c.RecordingStopped += (_, e) =>
                {
                    // apparaat weg (bv. headset uit): loslaten, zodat het bij een nieuwe verbinding terugkomt
                    if (e.Exception == null || _stopped) return;
                    Log.Write($"computergeluid {src.Name} gestopt: {e.Exception.Message}");
                    lock (_lock) _sources.Remove(src);
                    ThreadPool.QueueUserWorkItem(_ => { try { c.Dispose(); } catch { } });
                };
                c.StartRecording();
                bool stopped;
                lock (_lock)
                {
                    // Vrijgeven gebeurt buiten het slot (finally): Dispose wacht op de opnamethread, en die heeft in
                    // OnData hetzelfde slot nodig.
                    stopped = _stopped;
                    if (!stopped && !_sources.Any(s => s.Id == id)) { _sources.Add(src); added = true; }
                }
                if (stopped) return;
                if (!added) continue;                       // intussen al toegevoegd
                Log.Write($"computergeluid: {name} ({src.Format.SampleRate} Hz, {src.Format.Channels} kan., " +
                          $"{src.Format.BitsPerSample} bit, {src.Format.Encoding})");
            }
            catch (Exception ex)
            {
                Log.Write($"computergeluid: {name} overgeslagen: {ex.Message}");
            }
            finally
            {
                // niet toegevoegd (fout bij starten, formaat niet ondersteund, dubbel of gestopt): vrijgeven
                if (!added && cap is not null)
                    try { cap.Dispose(); } catch (Exception ex) { Log.Write($"computergeluid: {name} vrijgeven: {ex.Message}"); }
            }
        }
    }

    /// <summary>Eén monster omzetten naar -1..1.</summary>
    public static float Sample(byte[] buf, int o, int bps, SampleKind kind) =>
        kind == SampleKind.Float ? BitConverter.ToSingle(buf, o)
        : bps == 2 ? BitConverter.ToInt16(buf, o) / 32768f
        : bps == 3 ? ((buf[o] << 8 | buf[o + 1] << 16 | buf[o + 2] << 24) >> 8) / 8388608f
        : bps == 4 ? BitConverter.ToInt32(buf, o) / 2147483648f : 0;

    /// <summary>Pakket omzetten naar mono (-1..1). Alleen volledige frames; de rest wordt genegeerd.</summary>
    public static float[] ToMono(byte[] buf, int n, int channels, int bitsPerSample, SampleKind kind)
    {
        int ch = Math.Max(1, channels);
        int bps = bitsPerSample / 8;
        if (bps <= 0 || kind == SampleKind.Unsupported) return [];
        int frames = Math.Min(n, buf.Length) / (bps * ch);
        var mono = new float[frames];
        for (int i = 0; i < frames; i++)
        {
            float sum = 0;
            for (int c = 0; c < ch; c++) sum += Sample(buf, (i * ch + c) * bps, bps, kind);
            mono[i] = sum / ch;
        }
        return mono;
    }

    void OnData(Source s, byte[] buf, int n)
    {
        var f = s.Format;
        var mono = ToMono(buf, n, f.Channels, f.BitsPerSample, s.Kind);
        int frames = mono.Length;
        double sq = 0;
        lock (_lock)
        {
            foreach (var m in mono)
            {
                s.Input.Add(m);
                sq += m * m;
            }
            s.Level = frames > 0 ? Math.Sqrt(sq / frames) : 0;
            // naar 16 kHz: gemiddelde over elk venster van (bron/16000) monsters (meteen ook een laagdoorlaatfilter)
            double ratio = f.SampleRate / (double)Util.SR;
            while (s.Pos + ratio <= s.Input.Count)
            {
                int a = (int)s.Pos, b = Math.Max(a + 1, (int)(s.Pos + ratio));
                float acc = 0;
                for (int k = a; k < b; k++) acc += s.Input[k];
                s.Ring.Enqueue(acc / (b - a));
                s.Pos += ratio;
            }
            int used = Math.Min((int)s.Pos, s.Input.Count);
            s.Input.RemoveRange(0, used);
            s.Pos -= used;
            if (s.Ring.Count > Cap)
                while (s.Ring.Count > Keep) s.Ring.Dequeue();
        }
    }

    double _micFloor = 0.01, _sysFloor = 0.01;

    /// <summary>Ondergrens voor spraak op de microfoon (na versterking); de microfoontest past ze aan.</summary>
    public double MicMin { get; set; } = 0.004;

    /// <summary>Is de microfoon zachter dan deze fractie van het computergeluid, dan is het lek (headset).</summary>
    public double LeakRatio { get; set; } = 0.25;

    /// <summary>Kanaal van het laatst gemengde stuk: 'm' = eigen microfoon, 's' = computer (online deelnemers),
    /// 'b' = beide tegelijk, '-' = stil. Zo weet de transcriptie wie er via welk kanaal spreekt.</summary>
    public char LastTag { get; private set; } = '-';

    /// <summary>Niveau (RMS) van het computergeluid in het laatst gemengde stuk.</summary>
    public double LastSysLevel { get; private set; }

    /// <summary>Mengt het opgevangen computergeluid bij een stuk microfoon-PCM (16 kHz, mono, 16-bit).</summary>
    public byte[] MixInto(byte[] mic)
    {
        int n = mic.Length / 2;
        var outb = new byte[n * 2];
        double sqM = 0, sqS = 0;
        lock (_lock)
        {
            for (int i = 0; i < n; i++)
            {
                float m = BitConverter.ToInt16(mic, i * 2) / 32768f, s = 0;
                foreach (var src in _sources)
                    if (src.Ring.Count > 0) s += src.Ring.Dequeue();
                sqM += m * m;
                sqS += s * s;
                var x = (int)Math.Round(Math.Clamp(m + s, -1f, 1f) * 32767);
                outb[i * 2] = (byte)x;
                outb[i * 2 + 1] = (byte)(x >> 8);
            }
        }
        if (n > 0)
        {
            LastSysLevel = Math.Sqrt(sqS / n);
            LastTag = Classify(Math.Sqrt(sqM / n), LastSysLevel);
        }
        return outb;
    }

    /// <summary>Welk kanaal geeft spraak? Met een aanpassende ruisvloer per kanaal; is de microfoon veel zachter dan
    /// het computergeluid, dan is dat lek van de headset naar de microfoon en telt het als 's'.</summary>
    public char Classify(double mic, double sys)
    {
        _micFloor = mic < _micFloor ? mic : _micFloor * 1.003 + 1e-6;
        _sysFloor = sys < _sysFloor ? sys : _sysFloor * 1.003 + 1e-6;
        bool m = mic > Math.Max(MicMin, _micFloor * 3), s = sys > Math.Max(0.002, _sysFloor * 3);
        if (m && s && mic < sys * LeakRatio) m = false;
        return m && s ? 'b' : m ? 'm' : s ? 's' : '-';
    }

    public void Stop()
    {
        _stopped = true;
        _rescan?.Dispose();
        _rescan = null;
        List<Source> all;
        lock (_lock) { all = _sources.ToList(); _sources.Clear(); }
        foreach (var s in all)
        {
            try { s.Capture.StopRecording(); } catch { }
            try { s.Capture.Dispose(); } catch { }
        }
    }

    public void Dispose() => Stop();
}
