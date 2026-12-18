using System.Runtime.InteropServices;
using System.Text;

namespace Notulist;

/// <summary>Microfoon opnemen via winmm waveIn: 16 kHz, mono, 16-bit, buffers van 100 ms. Eenmalig: één Start per object.</summary>
public sealed class Recorder
{
    public const uint WaveMapper = 0xFFFFFFFF;          // Windows-standaardapparaat
    const int Frame = 1600;                             // 100 ms
    const uint WhdrDone = 0x1;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct WaveInCaps
    {
        public ushort wMid, wPid;
        public uint vDriverVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szPname;
        public uint dwFormats;
        public ushort wChannels, wReserved1;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct WaveFormatEx
    {
        public ushort wFormatTag, nChannels;
        public uint nSamplesPerSec, nAvgBytesPerSec;
        public ushort nBlockAlign, wBitsPerSample, cbSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct WaveHdr
    {
        public IntPtr lpData;
        public uint dwBufferLength, dwBytesRecorded;
        public IntPtr dwUser;
        public uint dwFlags, dwLoops;
        public IntPtr lpNext, reserved;
    }

    [DllImport("winmm.dll")] static extern uint waveInGetNumDevs();
    [DllImport("winmm.dll", CharSet = CharSet.Unicode)] static extern int waveInGetDevCapsW(UIntPtr id, ref WaveInCaps caps, uint size);
    [DllImport("winmm.dll")] static extern int waveInOpen(out IntPtr h, uint id, ref WaveFormatEx fmt, IntPtr cb, IntPtr inst, uint flags);
    [DllImport("winmm.dll")] static extern int waveInPrepareHeader(IntPtr h, IntPtr hdr, uint size);
    [DllImport("winmm.dll")] static extern int waveInUnprepareHeader(IntPtr h, IntPtr hdr, uint size);
    [DllImport("winmm.dll")] static extern int waveInAddBuffer(IntPtr h, IntPtr hdr, uint size);
    [DllImport("winmm.dll")] static extern int waveInStart(IntPtr h);
    [DllImport("winmm.dll")] static extern int waveInReset(IntPtr h);
    [DllImport("winmm.dll")] static extern int waveInClose(IntPtr h);
    [DllImport("winmm.dll", CharSet = CharSet.Unicode)] static extern int waveInGetErrorTextW(int err, StringBuilder text, uint size);

    /// <summary>[(apparaat-id, naam)], met als eerste het Windows-standaardapparaat.</summary>
    public static List<(uint Id, string Name)> ListDevices()
    {
        var outl = new List<(uint, string)> { (WaveMapper, "Standaardmicrofoon (Windows)") };
        var n = waveInGetNumDevs();
        for (uint i = 0; i < n; i++)
        {
            var caps = new WaveInCaps();
            if (waveInGetDevCapsW((UIntPtr)i, ref caps, (uint)Marshal.SizeOf<WaveInCaps>()) == 0)
                outl.Add((i, caps.szPname));
        }
        return outl;
    }

    static string ErrorText(int res)
    {
        var sb = new StringBuilder(256);
        waveInGetErrorTextW(res, sb, 256);
        return sb.Length > 0 ? sb.ToString() : "fout " + res;
    }

    static void Check(int res, string what)
    {
        if (res == 0) return;
        throw new InvalidOperationException($"{what}: {ErrorText(res)}");
    }

    /// <summary>Gezet als de opname onderweg stopte door een fout van het apparaat (anders null).</summary>
    public string? Failure { get; private set; }

    readonly uint _device;
    readonly Action<byte[]> _onData;
    readonly int _nBuffers;
    volatile bool _run;
    Thread? _thread;
    string? _error;
    readonly ManualResetEventSlim _opened = new();

    public Recorder(uint deviceId, Action<byte[]> onData, int nBuffers = 12)
    {
        _device = deviceId;
        _onData = onData;
        _nBuffers = nBuffers;
    }

    int _started;

    /// <summary>
    /// Opname starten. Een Recorder is eenmalig: na Stop (of een fout) maak je een nieuwe. Zo kan een tweede start
    /// nooit een oude toestand (_opened, _error, Failure) of een nog lopende opnamethread erven.
    /// </summary>
    public void Start()
    {
        if (Interlocked.Exchange(ref _started, 1) == 1)
            throw new InvalidOperationException("Deze Recorder is al gestart; maak voor een nieuwe opname een nieuwe Recorder.");
        _run = true;
        _thread = new Thread(Loop) { IsBackground = true, Name = "opname" };
        _thread.Start();
        // Een Bluetooth- of USB-microfoon kan traag openen. Lukt het niet binnen de tijd, dan een duidelijke fout
        // in plaats van te doen alsof de opname loopt (de opnamethread ruimt zelf op zodra _run onwaar is).
        if (!_opened.Wait(TimeSpan.FromSeconds(10)))
        {
            _run = false;
            // nog even de opnamethread laten opruimen, zodat een nieuwe poging het apparaat niet tegelijk opent
            if (!_thread.Join(TimeSpan.FromSeconds(2)))
                Log.Write("microfoon: opnamethread hangt nog na de time-out (stuurprogramma reageert niet)");
            throw new TimeoutException("De microfoon reageerde niet binnen 10 seconden.");
        }
        if (_error != null) throw new InvalidOperationException(_error);
    }

    public void Stop()
    {
        _run = false;
        _thread?.Join(3000);
    }

    void Loop()
    {
        var hdrSize = (uint)Marshal.SizeOf<WaveHdr>();
        var fmt = new WaveFormatEx
        {
            wFormatTag = 1, nChannels = 1, nSamplesPerSec = Util.SR, nAvgBytesPerSec = Util.SR * 2,
            nBlockAlign = 2, wBitsPerSample = 16, cbSize = 0,
        };
        IntPtr h = IntPtr.Zero;
        var hdrs = new List<IntPtr>();
        var bufs = new List<IntPtr>();
        var prepared = new List<IntPtr>();
        try
        {
            Check(waveInOpen(out h, _device, ref fmt, IntPtr.Zero, IntPtr.Zero, 0), "Microfoon openen");
            for (int i = 0; i < _nBuffers; i++)
            {
                var buf = Marshal.AllocHGlobal(Frame * 2);
                var hdr = Marshal.AllocHGlobal((int)hdrSize);
                Marshal.StructureToPtr(new WaveHdr { lpData = buf, dwBufferLength = Frame * 2 }, hdr, false);
                bufs.Add(buf);
                hdrs.Add(hdr);
                Check(waveInPrepareHeader(h, hdr, hdrSize), "Buffer voorbereiden");
                prepared.Add(hdr);
                Check(waveInAddBuffer(h, hdr, hdrSize), "Buffer toevoegen");
            }
            Check(waveInStart(h), "Opname starten");
        }
        catch (Exception e)
        {
            _error = e.Message;
            Cleanup(h, prepared, hdrs, bufs, hdrSize);
            _opened.Set();
            return;
        }
        _opened.Set();
        int idx = 0;
        try
        {
            while (_run)
            {
                var hdr = hdrs[idx];
                var w = Marshal.PtrToStructure<WaveHdr>(hdr);
                if ((w.dwFlags & WhdrDone) != 0)
                {
                    var data = new byte[w.dwBytesRecorded];
                    Marshal.Copy(w.lpData, data, 0, data.Length);
                    var res = waveInAddBuffer(h, hdr, hdrSize);
                    if (res != 0)
                    {
                        // Buffer niet terug in de wachtrij (bv. microfoon losgekoppeld). Zonder deze controle blijft
                        // hij als "klaar" gemarkeerd en zou dezelfde audio telkens opnieuw doorgegeven worden.
                        // Stoppen: de bewaking ziet dan geen audio meer en start de opname opnieuw.
                        Failure = $"Buffer terugzetten mislukt: {ErrorText(res)}";
                        Log.Write("microfoon: " + Failure + "; opname gestopt");
                        if (data.Length > 0)
                        {
                            try { _onData(data); }
                            catch (Exception e) { Log.Write("opname: " + e.Message); }
                        }
                        break;
                    }
                    idx = (idx + 1) % _nBuffers;
                    if (data.Length > 0)
                    {
                        try { _onData(data); }
                        catch (Exception e) { Log.Write("opname: " + e.Message); }
                    }
                }
                else Thread.Sleep(15);
            }
        }
        finally
        {
            Cleanup(h, prepared, hdrs, bufs, hdrSize);
        }
    }

    /// <summary>
    /// Apparaat stoppen en sluiten, en pas dan het geheugen vrijgeven. waveInReset geeft alle buffers in de wachtrij
    /// terug; een buffer die Windows na het unprepare nog vasthoudt (of een apparaat dat niet sluit), wordt bewust
    /// niet vrijgegeven: een klein lek is beter dan geheugen dat het stuurprogramma nog kan beschrijven.
    /// </summary>
    static void Cleanup(IntPtr h, List<IntPtr> prepared, List<IntPtr> hdrs, List<IntPtr> bufs, uint hdrSize)
    {
        if (h == IntPtr.Zero)
        {
            Free(hdrs, bufs);
            return;
        }
        waveInReset(h);
        var held = new HashSet<IntPtr>();
        foreach (var hdr in prepared)
        {
            var res = waveInUnprepareHeader(h, hdr, hdrSize);
            if (res != 0) { held.Add(hdr); Log.Write($"microfoon: buffer niet vrijgegeven (fout {res})"); }
        }
        var closed = waveInClose(h);
        if (closed != 0)
        {
            Log.Write($"microfoon: sluiten mislukt (fout {closed}); buffers blijven gereserveerd");
            return;
        }
        for (int i = 0; i < hdrs.Count; i++)
        {
            if (held.Contains(hdrs[i])) continue;
            Marshal.FreeHGlobal(hdrs[i]);
            if (i < bufs.Count) Marshal.FreeHGlobal(bufs[i]);
        }
        for (int i = hdrs.Count; i < bufs.Count; i++) Marshal.FreeHGlobal(bufs[i]);
    }

    static void Free(List<IntPtr> hdrs, List<IntPtr> bufs)
    {
        foreach (var p in hdrs.Concat(bufs)) Marshal.FreeHGlobal(p);
    }
}

/// <summary>Knipt de audiostroom op een stilte na minSec, uiterlijk na maxSec.</summary>
public sealed class Chunker
{
    const int Frame = 1600;
    readonly Action<int, double, byte[], bool, string?, double> _onChunk;
    readonly int _min, _max;
    readonly List<byte> _buf = new();
    readonly MemoryStream _parts = new();
    readonly List<(int Bytes, char Tag)> _tagQ = new();      // kanaal per binnengekomen stuk
    readonly StringBuilder _tags = new();                    // kanaal per 100 ms van het huidige stuk
    bool _anyTag;
    readonly Queue<byte[]> _recent = new();       // laatste 3 s, voor stemvoorbeelden
    readonly object _lock = new();
    int _len, _total, _seq, _silentRun, _speech;
    int _run, _voiced;          // opeenvolgende luide frames; frames in reeksen van minstens 3 (0,3 s): echte spraak
    int _short;                 // korte klanken van 0,2 s (een kort "ja"); een klik is 0,1 s
    double _floor = 0.01;
    readonly double[] _lvl = new double[100];  // niveau van de laatste 10 s, om gelijkmatige ruis te herkennen
    int _lvlN;

    public double Level { get; private set; }

    /// <summary>Ondergrens voor "spraak" bij het knippen (na de microfoontest: tussen ruis en spraak in).</summary>
    public double MinLevel { get; set; } = 0.006;

    /// <param name="startSeq">eerste volgnummer (na een herstel: verder nummeren)</param>
    /// <param name="startSamples">al opgenomen tijd in monsters (na een herstel)</param>
    public Chunker(Action<int, double, byte[], bool, string?, double> onChunk, double minSec = 15, double maxSec = 30,
                   int startSeq = 0, int startSamples = 0)
    {
        _onChunk = onChunk;
        _seq = startSeq;
        _total = startSamples;
        _min = (int)(minSec * Util.SR);
        _max = (int)(maxSec * Util.SR);
    }

    /// <param name="tag">kanaal van dit stuk ('m', 's', 'b', '-'), of null als dat niet gekend is</param>
    public void Push(byte[] pcm, char? tag = null)
    {
        lock (_lock)
        {
            _buf.AddRange(pcm);
            _tagQ.Add((pcm.Length, tag ?? '?'));
            if (tag != null) _anyTag = true;
            while (_buf.Count >= Frame * 2)
            {
                var f = _buf.GetRange(0, Frame * 2).ToArray();
                _buf.RemoveRange(0, Frame * 2);
                OnFrame(f, TakeTag(Frame * 2));
            }
        }
    }

    /// <summary>Kanaal van het volgende frame: het kanaal van het binnengekomen stuk waar het frame begint.</summary>
    char TakeTag(int bytes)
    {
        char t = _tagQ.Count > 0 ? _tagQ[0].Tag : '?';
        while (bytes > 0 && _tagQ.Count > 0)
        {
            var (b, tg) = _tagQ[0];
            if (b > bytes) { _tagQ[0] = (b - bytes, tg); bytes = 0; }
            else { _tagQ.RemoveAt(0); bytes -= b; }
        }
        return t;
    }

    /// <summary>
    /// De laatste 10 s zijn gelijkmatig (weinig verschil tussen stil en luid): ruis, geen spraak. Spraak heeft, ook
    /// gecomprimeerd of eentonig, altijd stillere momenten tussen woorden en lettergrepen.
    /// </summary>
    bool SteadyNoise()
    {
        if (_lvlN < _lvl.Length) return false;
        var a = (double[])_lvl.Clone();
        Array.Sort(a);
        double p10 = a[10], p90 = a[89];
        return p90 < p10 * 1.4 + 0.002;
    }

    void OnFrame(byte[] f, char tag)
    {
        _tags.Append(tag);
        var r = Util.Rms(f);
        _lvl[_lvlN++ % _lvl.Length] = r;
        // ruisvloer: zakt meteen, stijgt alleen bij stilte of gelijkmatig geluid (ventilator, ruis van een speakerphone).
        // Tijdens spraak (wisselend luid) blijft hij staan; anders zou een lange monoloog zonder pauze na een tijd als
        // stilte gelden.
        bool wasSilent = r < Math.Max(MinLevel, _floor * 3);
        if (r < _floor) _floor = r;
        else if (wasSilent || SteadyNoise()) _floor = _floor * 1.003 + 1e-6;
        var silent = r < Math.Max(MinLevel, _floor * 3);
        _silentRun = silent ? _silentRun + 1 : 0;
        if (!silent) _speech++;
        // een klik, klop of tik op het toetsenbord is één of twee frames luid; spraak houdt langer aan
        if (silent) { if (_run == 2) _short++; _run = 0; }
        else if (++_run == 3) _voiced += 3;
        else if (_run > 3) _voiced++;
        Level = r;
        _parts.Write(f);
        _recent.Enqueue(f);
        while (_recent.Count > 30) _recent.Dequeue();
        _len += Frame;
        if ((_len >= _min && _silentRun >= 4) || _len >= _max) Cut();
    }

    void Cut()
    {
        if (_len == 0) return;
        var pcm = _parts.ToArray();
        int seq = _seq++;
        double start = _total / (double)Util.SR;
        // stil = geen enkele aanhoudende klank van 0,3 s (losse geluiden tellen niet); spraak = seconden aanhoudende klank
        // (twee korte klanken van 0,2 s, zoals "ja" en "goed", gaan ook mee: de controle van de tekst vangt fouten op)
        if (_run == 2) _short++;                    // een kort geluid vlak voor de knip telt ook mee
        bool silent = _voiced < 3 && _short < 2;
        double speech = _voiced / 10.0;
        string? tags = _anyTag ? _tags.ToString() : null;
        _total += _len;
        _parts.SetLength(0);
        _tags.Clear();
        _len = 0;
        _speech = 0;
        _voiced = 0;
        _short = 0;
        _run = 0;
        _onChunk(seq, start, pcm, silent, tags, speech);
    }

    public void Flush()
    {
        lock (_lock)
        {
            if (_buf.Count > 0)
            {
                var n = _buf.Count / 2 * 2;
                _parts.Write(_buf.GetRange(0, n).ToArray());
                _len += n / 2;
                if (n >= Frame) _tags.Append(TakeTag(n));
                _buf.Clear();
            }
            _tagQ.Clear();
            Cut();
        }
    }

    public byte[] RecentAudio(double seconds)
    {
        lock (_lock)
            return _recent.Skip(Math.Max(0, _recent.Count - (int)(seconds * 10))).SelectMany(x => x).ToArray();
    }

    public double Seconds
    {
        get { lock (_lock) return (_total + _len) / (double)Util.SR; }
    }
}
