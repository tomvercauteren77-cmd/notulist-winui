using System.Collections.Concurrent;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Notulist;

public record AgendaMark(double Seconds, string Item);

public class Chunk
{
    public int Seq;
    public double Start, Dur;
    public bool Silent;
    public double Speech = -1;                // seconden aanhoudende klank (spraak) volgens de Chunker; -1 = niet gemeten
    public string Status = "wachtrij";       // stil | wachtrij | bezig | klaar | fout | opgenomen (zonder live-transcriptie)
    public bool Replaced;                     // geen live-tekst nodig: de eindtranscriptie heeft dit stuk
    public string Text = "";
    public string? Error;
    public string? Tags;                      // kanaal per 100 ms (m/s/b/-), alleen bij online vergaderingen
    public int Tries;                         // pogingen bij netwerkfouten
    public int Deferred;                      // hoe vaak live het stuk uitstelde voor nieuwere (alleen in het geheugen)
    public DateTime Added;                     // wanneer het stuk binnenkwam (alleen in het geheugen; voor de live-achterstand)
    public Chunk Copy() => (Chunk)MemberwiseClone();
}

public record FinalState(string Status, string Progress, string? Error);   // idle | bezig | klaar | fout

/// <param name="NetDown">sinds wanneer Gemini onbereikbaar is (stukken wachten), of null</param>
/// <param name="Quota">Gemini weigert omdat het tegoed of quotum op is (in plaats van geen verbinding)</param>
/// <param name="DiskError">waarom opgenomen audio niet op schijf raakt (die wacht in het geheugen), of null</param>
/// <param name="Unsaved">aantal stukken audio dat nog niet op schijf staat</param>
public record Snapshot(int Version, List<Chunk> Chunks, FinalState Final, int Pending, DateTime? NetDown, int ActionsVersion,
                       string? DiskError = null, int Unsaved = 0, bool Quota = false, string? NetCause = null);

/// <summary>
/// Eén vergadering: live stukken, eindtranscriptie, samenvatting/verslag, acties. Alles in één map, en alles wat nodig
/// is om na een crash verder te gaan staat op schijf (stukken\*.wav + *.json, info.json met status "opname").
/// </summary>
public class Meeting
{
    public string Title { get; private set; } = "";
    public DateTime Created { get; private set; }
    public string Dir { get; private set; } = "";
    public string Participants { get; set; } = "";
    public string Glossary { get; set; } = "";
    public Dictionary<string, string> Docs { get; } = new();
    public bool UseVoices { get; set; }
    /// <summary>Wie via de eigen microfoon spreekt (online vergadering); leeg = niet opgegeven.</summary>
    public string OwnName { get; set; } = "";
    /// <summary>Vergaderreeks, of "".</summary>
    public string Series { get; set; } = "";
    /// <summary>Wanneer de audio verwijderd werd (bewaartermijn), of null. Dan kan niet meer opnieuw getranscribeerd of nageluisterd worden.</summary>
    public string? AudioDeleted { get; private set; }
    public List<string> Absent { get; private set; } = new();
    public string Notes { get; private set; } = "";
    // soort -> .docx-pad; wordt op de achtergrond aangevuld terwijl het scherm het leest: daarom thread-safe
    public System.Collections.Concurrent.ConcurrentDictionary<string, string> Outputs { get; } = new();
    public Dictionary<string, string> Writers { get; } = new();   // soort -> model
    /// <summary>"opname" zolang er opgenomen wordt (of na een crash), daarna "gestopt".</summary>
    public string State { get; private set; } = "opname";

    /// <summary>
    /// Live-transcriptie tijdens de opname. Uit: de audio blijft lokaal tot het stoppen en gaat dan één keer naar Gemini
    /// (eindtranscriptie); geen live-tekst en geen assistent. Zetten vóór het eerste stuk.
    /// </summary>
    public bool Live { get; set; } = true;

    // verbruik per fase (deze sessie): aantal aanvragen en seconden audio
    int _liveCalls, _finalCalls;
    double _liveAudio, _finalAudio;

    /// <summary>Wachttijd tussen pogingen als Gemini, Claude of ChatGPT onbereikbaar is (tests zetten dit korter).</summary>
    public static TimeSpan NetRetryDelay = TimeSpan.FromSeconds(30);

    readonly List<AgendaMark> _marks = new();
    readonly SortedDictionary<int, Chunk> _chunks = new();
    readonly BlockingCollection<int> _queue = new();
    readonly object _lock = new();
    List<ActionItem> _actions = new();
    int _version, _actionsVersion;
    DateTime? _netDown;
    string? _netCause;        // waarom de AI niet antwoordt (AiException.Cause), voor de melding
    bool _quota;           // de laatste fout was een leeg tegoed of opgebruikt quotum
    FinalState _final = new("idle", "", null);
    // stukken audio die (nog) niet op schijf konden: blijven in het geheugen tot het wel lukt
    readonly object _diskLock = new();
    readonly List<(int Seq, double Start, byte[] Pcm, bool Silent, string? Tags, double Speech)> _unsaved = new();
    string? _diskError;
    int _unsavedN;            // = _unsaved.Count, maar leesbaar onder _lock

    /// <summary>Aantal stukken audio dat nog niet op schijf staat (0 = alles bewaard).</summary>
    public int UnsavedCount { get { lock (_lock) return _unsavedN; } }

    // Alle vergaderingen in het geheugen, ook een gesloten die op de achtergrond nog een verslag afwerkt: een reeks hernoemen
    // moet ook hun reeksnaam aanpassen, anders schrijft hun volgende SaveInfo de oude naam terug.
    static readonly List<WeakReference<Meeting>> Instances = new();

    static void Track(Meeting m)
    {
        lock (Instances)
        {
            Instances.RemoveAll(w => !w.TryGetTarget(out _));
            Instances.Add(new WeakReference<Meeting>(m));
        }
    }

    /// <summary>Reeksnaam aanpassen in alle vergaderingen die nu in het geheugen zijn (zie <see cref="Archive.RenameSeries"/>).</summary>
    public static void RenameSeriesInMemory(string old, string name)
    {
        lock (Instances)
            foreach (var w in Instances)
                if (w.TryGetTarget(out var m))
                    lock (m._infoLock)             // wacht op een SaveInfo die al bezig is (die schreef anders na ons de oude naam)
                        if (m.Series == old) m.Series = name;
    }

    Meeting() { Track(this); }

    public Meeting(string title, string participants, string glossary, IDictionary<string, string>? docs, bool useVoices,
                   string series = "", List<ActionItem>? carried = null)
    {
        Track(this);
        Created = DateTime.Now;
        Title = string.IsNullOrWhiteSpace(title) ? $"Vergadering {Created:dd-MM-yyyy HH:mm}" : title.Trim();
        var slug = Util.Slug(Title) is { Length: > 0 } s ? s : "vergadering";
        var baseDir = Path.Combine(Config.DataDir, $"{Created:yyyy-MM-dd HHmm} {slug}");
        Dir = baseDir;
        for (int n = 2; Directory.Exists(Dir); n++) Dir = $"{baseDir} ({n})";
        Directory.CreateDirectory(Path.Combine(Dir, "stukken"));
        Participants = participants;
        Glossary = glossary;
        UseVoices = useVoices;
        Series = series;
        if (docs != null)
            foreach (var (k, v) in docs)
            {
                Docs[k] = v;
                Util.WriteAtomic(Path.Combine(Dir, k + ".md"), v);
            }
        if (carried is { Count: > 0 })
        {
            _actions = carried.Select(x => x.Copy()).ToList();
            Actions.Save(Dir, _actions, Title);
        }
        StartWorkers();
        SaveInfo();
    }

    // ------------------------------------------------------------------ levenscyclus
    // Elke vergadering heeft eigen live-workers. Wie een andere vergadering opent of een nieuwe begint, roept Close():
    // de workers stoppen, geplande nieuwe pogingen vervallen en lopende aanvragen worden afgebroken. Een eindverwerking
    // die de gebruiker bewust laat doorlopen (Toch openen?) wordt niet afgebroken, maar stuurt na afloop niets meer.
    readonly CancellationTokenSource _life = new();
    static int _liveThreads;

    /// <summary>Aantal live-workers dat nu loopt, over alle vergaderingen (voor tests en het logboek).</summary>
    public static int LiveThreads => Volatile.Read(ref _liveThreads);

    public bool Closed => _life.IsCancellationRequested;

    void StartWorkers()
    {
        for (int i = 0; i < Math.Max(1, Config.Int("live_workers")); i++)
            new Thread(() =>
            {
                Interlocked.Increment(ref _liveThreads);
                try { LiveWorker(); }
                finally { Interlocked.Decrement(ref _liveThreads); }
            }) { IsBackground = true, Name = "live" }.Start();
    }

    /// <summary>
    /// De vergadering verlaten: live-verwerking stoppen. Audio die nog niet op schijf staat, moet de aanroeper eerst
    /// veiligstellen (<see cref="SaveUnsaved"/>, <see cref="RescueUnsaved"/>); Close gooit ze niet weg.
    /// </summary>
    public void Close()
    {
        if (Closed) return;
        _life.Cancel();
        try { _queue.CompleteAdding(); } catch (ObjectDisposedException) { }
        lock (_lock)
            foreach (var c in _chunks.Values.Where(c => c.Status == "bezig"))
            {
                Unfinished(c);
                SaveChunk(c);
            }
        Log.Write($"vergadering gesloten: {Path.GetFileName(Dir)}");
    }

    /// <summary>Live-aanvraag afgebroken (sluiten): terug in de wachtrij, of naar de eindtranscriptie als die er al is.</summary>
    void Unfinished(Chunk c)
    {
        if (State != "opname" && File.Exists(TranscriptPath)) ToFinal(c);
        else c.Status = Live ? "wachtrij" : "opgenomen";
    }

    /// <summary>Stuk in de live-wachtrij zetten, behalve als de vergadering gesloten is.</summary>
    /// <summary>Geen live-tekst meer nodig: de eindtranscriptie heeft dit stuk (zonder live-tekst: "vervangen").</summary>
    static void ToFinal(Chunk c)
    {
        c.Status = "klaar";
        c.Error = null;
        if (c.Text == "") c.Replaced = true;
    }

    void Enqueue(int seq)
    {
        if (Closed) return;
        try { _queue.Add(seq); }
        catch (InvalidOperationException) { }      // net gesloten
    }

    public List<AgendaMark> AgendaMarks
    {
        get { lock (_lock) return _marks.OrderBy(m => m.Seconds).ToList(); }
    }

    string ChunkPath(int seq) => Path.Combine(Dir, "stukken", $"{seq:00000}.wav");

    // ------------------------------------------------------------------ opslag
    public void SaveInfo()
    {
        // samenstellen en schrijven onder één slot: een reeks hernoemen (RenameSeriesInMemory) valt dan ervoor of erna
        lock (_infoLock) SaveInfoLocked();
    }

    readonly object _infoLock = new();

    void SaveInfoLocked()
    {
        JsonArray marks, times;
        lock (_lock)
        {
            marks = new JsonArray(_marks.Select(m => (JsonNode)new JsonArray(Util.FmtT(m.Seconds), m.Item)).ToArray());
            times = new JsonArray(_marks.Select(m => (JsonNode)new JsonArray(Math.Round(m.Seconds, 1), m.Item)).ToArray());
        }
        var info = new JsonObject
        {
            ["titel"] = Title,
            ["aangemaakt"] = Created.ToString("s"),
            ["status"] = State,
            ["reeks"] = Series,
            ["aanwezig"] = Arr(Util.Names(Participants)),
            ["afwezig"] = Arr(Absent),
            ["agendapunten_aangeduid"] = marks,
            ["agenda_tijden"] = times,
            ["woordenlijst"] = Arr(Util.Names(Glossary)),
            ["documenten"] = Arr(Docs.Keys.OrderBy(x => x)),
            ["stemvoorbeelden"] = Arr(Voices().Keys.OrderBy(x => x)),
            ["eigen_microfoon"] = OwnName,
            ["live_transcriptie"] = Live,
            ["verbruik"] = UsageJson(),
            ["modellen"] = Config.Models(),
            ["geschreven_door"] = new JsonObject(Writers.Select(kv => KeyValuePair.Create(kv.Key, (JsonNode?)kv.Value))),
            ["app"] = "Notulist (WinUI) " + typeof(Meeting).Assembly.GetName().Version?.ToString(3),
        };
        if (AudioDeleted != null) info["audio_verwijderd"] = AudioDeleted;
        lock (_lock) Util.WriteAtomic(Path.Combine(Dir, "info.json"), Util.Json(info));
    }

    static JsonArray Arr(IEnumerable<string> xs) => new(xs.Select(x => (JsonNode)JsonValue.Create(x)!).ToArray());

    /// <summary>Document bewaren (of wissen bij null). Lukt een stap niet, dan blijft het geheugen zoals het was en gooit het.</summary>
    /// Onder _infoLock: een SaveInfo op de achtergrond (verwerking) overloopt Docs, en mag dat niet tijdens een wijziging.
    public void SetDoc(string kind, string? text)
    {
        lock (_infoLock)
        {
            var had = Docs.TryGetValue(kind, out var old);
            if (text != null) Util.WriteAtomic(Path.Combine(Dir, kind + ".md"), text);
            if (text != null) Docs[kind] = text; else Docs.Remove(kind);
            try { SaveInfoLocked(); }
            catch
            {
                if (had) Docs[kind] = old!; else Docs.Remove(kind);
                throw;
            }
        }
    }

    /// <summary>Een document lezen vanaf een andere thread dan de UI (prompts, assistent).</summary>
    public string Doc(string kind) { lock (_infoLock) return Docs.GetValueOrDefault(kind, ""); }

    public void SetAttendance(IEnumerable<string> present, IEnumerable<string> absent)
    {
        Participants = string.Join("\n", present);
        Absent = absent.ToList();
        SaveInfo();
    }

    public void MarkAgenda(double seconds, string item)
    {
        lock (_lock)
        {
            _marks.Add(new AgendaMark(seconds, item));
            _version++;
        }
        SaveInfo();
    }

    string _notesWritten = "";

    /// <summary>Notities: altijd meteen in het geheugen (verslag, samenvatting en assistent gebruiken zo de laatste versie,
    /// ook als schrijven mislukt); het bestand wordt opnieuw geschreven tot dat lukt.</summary>
    public void SetNotes(string text)
    {
        Notes = text;
        if (text == _notesWritten) return;
        Util.WriteAtomic(Path.Combine(Dir, "notities.md"), text);
        _notesWritten = text;
    }

    /// <summary>De opname is gestopt: na een herstart niet meer voorstellen om verder te gaan.</summary>
    public void MarkStopped()
    {
        State = "gestopt";
        SaveInfo();
    }

    public Dictionary<string, byte[]> Voices() => UseVoices ? Notulist.Voices.Known(Participants) : new();

    // ------------------------------------------------------------------ acties en beslissingen
    public List<ActionItem> GetActions()
    {
        lock (_lock) return _actions.Select(x => x.Copy()).ToList();
    }

    public void SetActions(List<ActionItem> items)
    {
        lock (_lock)
        {
            _actions = items.Select(x => x.Copy()).ToList();
            _actionsVersion++;
            _version++;
        }
        Actions.Save(Dir, items, Title);
    }

    // ------------------------------------------------------------------ live
    void SaveChunk(Chunk c, bool required = false)
    {
        var j = new JsonObject
        {
            ["start"] = Math.Round(c.Start, 2), ["duur"] = Math.Round(c.Dur, 2), ["stil"] = c.Silent,
            ["status"] = c.Status, ["tekst"] = c.Text, ["fout"] = c.Error,
        };
        if (c.Speech >= 0) j["spraak"] = Math.Round(c.Speech, 1);
        if (c.Replaced) j["vervangen"] = true;
        try { Util.WriteAtomic(Path.ChangeExtension(ChunkPath(c.Seq), ".json"), Util.Json(j)); }
        catch (Exception e)
        {
            Log.Write($"stuk #{c.Seq} bewaren: {e.Message}");
            if (required) throw;    // een nieuw stuk is pas bewaard met zijn gegevens: dan blijft het in het geheugen
        }
    }

    /// <summary>
    /// Nieuw stuk audio van de Chunker. Lukt het wegschrijven niet (schijf vol, map onbereikbaar, bestand vergrendeld),
    /// dan blijft het stuk in het geheugen en wordt het bij het volgende stuk, bij het afsluiten en voor de
    /// eindverwerking opnieuw geprobeerd. De fout staat intussen in <see cref="Snapshot"/>.DiskError.
    /// </summary>
    public void AddChunk(int seq, double start, byte[] pcm, bool silent, string? tags = null, double speech = -1)
    {
        lock (_diskLock)
        {
            _unsaved.Add((seq, start, pcm, silent, tags, speech));
            SaveUnsaved();
        }
    }

    /// <summary>Stukken die nog in het geheugen wachten op schijf zetten. Geeft terug hoeveel er nog wachten.</summary>
    public int SaveUnsaved()
    {
        lock (_diskLock)
        {
            while (_unsaved.Count > 0)
            {
                var u = _unsaved[0];
                try { StoreChunk(u.Seq, u.Start, u.Pcm, u.Silent, u.Tags, u.Speech); }
                catch (Exception e)
                {
                    lock (_lock)
                    {
                        if (_diskError != e.Message) Log.Write($"FOUT stuk #{u.Seq} niet bewaard ({_unsaved.Count} in het geheugen): {e.Message}");
                        _diskError = e.Message;
                        _unsavedN = _unsaved.Count;
                        _version++;
                    }
                    return _unsaved.Count;
                }
                _unsaved.RemoveAt(0);
            }
            lock (_lock)
            {
                _unsavedN = 0;
                if (_diskError != null)
                {
                    Log.Write("alle audio staat weer op schijf");
                    _diskError = null;
                    _version++;
                }
            }
            return 0;
        }
    }

    void StoreChunk(int seq, double start, byte[] pcm, bool silent, string? tags, double speech = -1)
    {
        // kanaalinfo eerst: bestaat de wav, dan is alles van dit stuk er
        if (tags is { Length: > 0 }) Util.WriteAtomic(Path.ChangeExtension(ChunkPath(seq), ".kanaal.txt"), tags);
        Util.WriteAtomic(ChunkPath(seq), Util.WavBytes(pcm));
        if (tags is { Length: > 0 })
        {
            string P(char ch) => $"{100.0 * tags.Count(x => x == ch) / tags.Length:0}%";
            Log.Write($"stuk #{seq} kanalen: microfoon {P('m')}, computer {P('s')}, beide {P('b')}, stil {P('-')}");
        }
        var c = new Chunk
        {
            Seq = seq, Start = start, Dur = pcm.Length / 2.0 / Util.SR, Silent = silent,
            Status = silent ? "stil" : Live ? "wachtrij" : "opgenomen", Tags = tags, Speech = speech, Added = DateTime.Now,
        };
        SaveChunk(c, required: true);     // eerst de gegevens op schijf; lukt dat niet, dan blijft het stuk in het geheugen
        lock (_lock)
        {
            _chunks[seq] = c;
            _version++;
        }
        if (!silent && Live) Enqueue(seq);
    }

    /// <summary>
    /// Audio die niet in de map van de vergadering raakt, elders veiligstellen (map "gered" naast de instellingen),
    /// zodat de gebruiker de vergadering kan verlaten zonder ze te verliezen. Geeft de map terug, of null als er niets
    /// wachtte. Lukt ook dat niet, dan een uitzondering en blijft alles in het geheugen.
    /// </summary>
    public string? RescueUnsaved()
    {
        lock (_diskLock)
        {
            if (_unsaved.Count == 0) return null;
            var dir = Path.Combine(Path.GetDirectoryName(Config.Path)!, "gered", Path.GetFileName(Dir), "stukken");
            Directory.CreateDirectory(dir);
            foreach (var u in _unsaved)
            {
                Util.WriteAtomic(Path.Combine(dir, $"{u.Seq:00000}.wav"), Util.WavBytes(u.Pcm));
                Util.WriteAtomic(Path.Combine(dir, $"{u.Seq:00000}.json"), Util.Json(new JsonObject
                {
                    ["start"] = Math.Round(u.Start, 2), ["duur"] = Math.Round(u.Pcm.Length / 2.0 / Util.SR, 2), ["stil"] = u.Silent,
                    ["status"] = u.Silent ? "stil" : Live ? "wachtrij" : "opgenomen", ["tekst"] = "", ["spraak"] = Math.Round(u.Speech, 1),
                }));
                if (u.Tags is { Length: > 0 }) Util.WriteAtomic(Path.Combine(dir, $"{u.Seq:00000}.kanaal.txt"), u.Tags);
            }
            File.WriteAllText(Path.Combine(Path.GetDirectoryName(dir)!, "LEESMIJ.txt"),
                $"Deze stukken audio van \"{Title}\" konden niet in {Dir} bewaard worden ({_diskError}).\r\n" +
                "Kopieer de map 'stukken' naar de map van de vergadering (bestaande bestanden niet overschrijven) en open de\r\n" +
                "vergadering opnieuw in Notulist; daarna kan de transcriptie opnieuw gemaakt worden.\r\n");
            Log.Write($"{_unsaved.Count} stuk(ken) audio veiliggesteld in {dir}");
            _unsaved.Clear();
            lock (_lock)
            {
                _unsavedN = 0;
                _diskError = null;
                _version++;
            }
            return Path.GetDirectoryName(dir);
        }
    }

    /// <summary>Volgend volgnummer en de opgenomen tijd (in monsters), om na een herstel verder te knippen.</summary>
    public (int NextSeq, int Samples) Position()
    {
        lock (_lock)
        {
            if (_chunks.Count == 0) return (0, 0);
            var last = _chunks.Values.Last();
            return (last.Seq + 1, (int)Math.Round((last.Start + last.Dur) * Util.SR));
        }
    }

    public void Retry(int seq)
    {
        lock (_lock)
        {
            if (!Live) return;                     // zonder live-transcriptie: de eindtranscriptie doet het
            if (!_chunks.TryGetValue(seq, out var c) || c.Status != "fout") return;
            c.Status = "wachtrij";
            c.Error = null;
            c.Tries = 0;
            _version++;
        }
        Enqueue(seq);
    }

    string Context(int seq)
    {
        lock (_lock)
        {
            var s = string.Join(" ", _chunks.Where(kv => kv.Key < seq && kv.Value.Text != "").Select(kv => kv.Value.Text));
            return s.Length > 400 ? s[^400..] : s;
        }
    }

    int _behindLogged;
    double _liveTimeout = LiveTimeoutMin;      // seconden; past zich aan aan hoe snel Gemini nu antwoordt
    public double LiveTimeout => _liveTimeout;
    public const double LiveTimeoutMin = 45, LiveTimeoutMax = 120;

    /// <summary>
    /// Volgende time-out voor een live-aanvraag. Antwoordt Gemini traag, dan wacht Notulist langer, zodat een aanvraag
    /// die bijna klaar was niet afgebroken en opnieuw verstuurd wordt (dubbele belasting, geen tekst). Na een time-out
    /// 30 % langer; na een antwoord minstens 1,5 x de duur ervan; daarna zakt hij langzaam terug naar 45 s.
    /// </summary>
    public static double NextLiveTimeout(double current, double? answeredIn, bool timedOut)
    {
        double next = current;
        if (timedOut) next = current * 1.3;
        else if (answeredIn is double s) next = Math.Max(s * 1.5, current * 0.9);
        return Math.Clamp(next, LiveTimeoutMin, LiveTimeoutMax);
    }

    void AdaptLiveTimeout(double? answeredIn, bool timedOut)
    {
        double old, now;
        lock (_lock)
        {
            old = _liveTimeout;
            _liveTimeout = now = NextLiveTimeout(old, answeredIn, timedOut);
        }
        if (Math.Abs(now - old) >= 10) Log.Write($"live: time-out nu {now:0} s (was {old:0} s)");
    }

    void LiveWorker()
    {
        try { LiveLoop(); }
        catch (OperationCanceledException) { }        // vergadering gesloten
    }

    void LiveLoop()
    {
        foreach (var seq in _queue.GetConsumingEnumerable(_life.Token))
        {
            Chunk? c;
            bool defer = false, skip = false, behind = false;
            int lag = Math.Max(1, Config.Int("live_max_lag"));
            lock (_lock)
            {
                if (!Live || !_chunks.TryGetValue(seq, out c) || c.Status is "klaar" or "bezig" or "stil" or "opgenomen") continue;
                // na de opname verwerkt de eindtranscriptie alle audio: geen extra live-aanvragen meer (minder belasting
                // en kosten). Loopt ze nog, dan wacht het stuk; mislukt ze, dan wordt het daarna alsnog verwerkt (noodtekst).
                if (_final.Status == "bezig" || _redo) { defer = true; c.Error = "wacht tot de eindtranscriptie klaar is"; }
                else if (State != "opname" && File.Exists(TranscriptPath)) { skip = true; ToFinal(c); SaveChunk(c); }
                // live loopt achter (Gemini traag of overbelast): eerst het nieuwste stuk, zodat de live-tekst en de assistent
                // bij blijven. Oudere stukken wachten; de eindtranscriptie verwerkt ze toch, en ze komen later nog aan de beurt.
                else if (State == "opname" && c.Added != default && (DateTime.Now - c.Added).TotalSeconds > lag &&
                         _chunks.Values.Any(x => x.Seq > c.Seq && x.Status == "wachtrij" && !x.Silent) && c.Deferred < 3)
                { behind = true; c.Deferred++; c.Error = "wacht: live verwerkt eerst de nieuwste stukken"; }
                else c.Status = "bezig";   // na 3 keer uitstellen toch aan de beurt: oude stukken blijven niet eeuwig liggen
                _version++;
            }
            if (skip) { Log.Write($"live #{seq}: overgeslagen, de eindtranscriptie is er al"); continue; }
            if (defer)
            {
                Task.Delay(TimeSpan.FromSeconds(20), _life.Token).ContinueWith(t => { if (!t.IsCanceled) Enqueue(seq); });
                continue;
            }
            if (behind)
            {
                if (Interlocked.Increment(ref _behindLogged) % 20 == 1) Log.Write($"live #{seq}: achterstand, eerst nieuwere stukken");
                Task.Delay(TimeSpan.FromSeconds(Math.Clamp(lag / 2.0, 1, 60)), _life.Token).ContinueWith(t => { if (!t.IsCanceled) Enqueue(seq); });
                continue;
            }
            try
            {
                var wav = Util.WavBytes(Util.Normalize(Util.ReadPcmFile(ChunkPath(seq))));
                var voices = Voices();
                var t0 = DateTime.Now;
                var tags = TagsOf(new[] { c });
                string Ask(bool onlyTranscript) => Gemini.Generate(Config.Str("live_model"),
                    Prompts.TranscribeParts(wav, Participants, Glossary, voices, Context(seq),
                                            labels: voices.Count > 0 || tags != null, channels: tags, ownName: OwnName,
                                            onlyTranscript: onlyTranscript),
                    thinking: 0, timeoutSec: (int)Math.Round(_liveTimeout), maxTokens: 1024, attempts: 2, ct: _life.Token,
                    onRequest: () => { lock (_lock) { _liveCalls++; _liveAudio += c.Dur; } UsageChanged(); }).GetAwaiter().GetResult();
                // tegen de gemeten spraak nakijken: leeg bij spraak = mislukt; leeg of veel tekst bij bijna geen spraak = stilte
                var (chk, kind, why, _) = Util.CheckTranscript(Ask(false), c.Speech);
                if (kind == "analyse")      // uitleg van het model zelf in de tekst: nog één keer vragen
                {
                    Log.Write($"live #{seq}: {why} - nog één keer gevraagd");
                    (chk, kind, why, _) = Util.CheckTranscript(Ask(true), c.Speech);
                }
                if (kind == "leeg") throw new AiException(why!);
                if (why != null) Log.Write($"live #{seq}: {kind} ({why})");
                bool late;
                lock (_lock)
                {
                    // kwam pas na de eindtranscriptie terug: die gaat voor, dit antwoord wordt niet meer gebruikt
                    late = State != "opname" && File.Exists(TranscriptPath);
                    if (late) { ToFinal(c); _version++; SaveChunk(c); }
                }
                if (late) { Log.Write($"live #{seq}: antwoord genegeerd, de eindtranscriptie is er al"); continue; }
                lock (_lock)
                {
                    c.Text = kind is "stil" or "weggelaten" || chk == "[stilte]" ? "" : Util.ApplyGlossary(Util.CleanTranscript(chk, SpeakerNames()), Glossary);
                    c.Status = "klaar";
                    c.Error = null;
                    _netDown = null;
                    _quota = false;
                    _version++;
                    SaveChunk(c);
                }
                AdaptLiveTimeout((DateTime.Now - t0).TotalSeconds, false);
                Log.Write($"live #{seq} ({c.Dur:0} s, {voices.Count} stemmen, {Config.Str("live_model")}) in {(DateTime.Now - t0).TotalSeconds:0.0} s");
                WriteLive();
            }
            catch (Exception) when (Closed)
            {
                // vergadering gesloten tijdens de aanvraag: het stuk blijft in de wachtrij voor wie ze later heropent
                lock (_lock)
                {
                    Unfinished(c);
                    SaveChunk(c);
                }
                return;
            }
            catch (Exception e) when (State != "opname" && File.Exists(TranscriptPath))
            {
                // mislukt, maar de eindtranscriptie is er intussen: dit live-stuk is niet meer nodig (geen "fout")
                lock (_lock)
                {
                    ToFinal(c);
                    _version++;
                    SaveChunk(c);
                }
                Log.Write($"live #{seq}: {e.Message} - niet meer nodig, de eindtranscriptie is er al");
            }
            catch (Exception e) when (AiException.IsTransient(e))
            {
                // netwerk weg of Gemini overbelast: het stuk blijft in de wachtrij en wordt later opnieuw geprobeerd
                // tegoed of quotum op: de gedeelde pauze (Breaker) houdt alle aanvragen tegen; dit stuk wacht minstens
                // tot die voorbij is, zodat er geen stroom van nutteloze pogingen ontstaat
                bool quota = AiException.IsQuota(e);
                int tries;
                lock (_lock)
                {
                    c.Status = "wachtrij";
                    c.Error = quota ? "wacht op Gemini-tegoed" : "wacht op netwerk";
                    tries = ++c.Tries;
                    _netDown ??= DateTime.Now;
                    _netCause = AiException.Cause(e);
                    _quota = quota;
                    _version++;
                    SaveChunk(c);
                }
                if (AiException.Cause(e) == "time-out") AdaptLiveTimeout(null, true);
                var wait = quota
                    ? TimeSpan.FromTicks(NetRetryDelay.Ticks * Math.Min(2 + tries, 6))
                    : TimeSpan.FromTicks(Math.Min(NetRetryDelay.Ticks * 2, NetRetryDelay.Ticks / 6 * Math.Min(tries, 12)));
                if (quota && Breaker.PausedUntil("Gemini") is DateTime until && until - DateTime.Now > wait)
                    wait = until - DateTime.Now + TimeSpan.FromMilliseconds(Random.Shared.Next(50, 500));
                if (tries <= 3 || tries % 10 == 0)      // bij een lange pauze niet elk stuk elke keer in het logboek
                    Log.Write($"live #{seq}: {e.Message} - nieuwe poging over {wait.TotalSeconds:0} s");
                Task.Delay(wait, _life.Token).ContinueWith(t => { if (!t.IsCanceled) Enqueue(seq); });
            }
            catch (Exception e)
            {
                lock (_lock)
                {
                    c.Status = "fout";
                    c.Error = e.Message.Length > 200 ? e.Message[..200] : e.Message;
                    _version++;
                    SaveChunk(c);
                }
                Log.Write($"live #{seq} FOUT: {e.Message}");
            }
        }
    }

    List<string> SpeakerNames() => Util.Names(Participants).Append(OwnName).Where(n => n.Trim() != "").Distinct().ToList();

    /// <summary>Kanaal per 100 ms over de opeenvolgende stukken (zelfde volgorde als de geplakte audio), of null.</summary>
    static string? TagsOf(IEnumerable<Chunk> chunks)
    {
        var list = chunks.ToList();
        if (list.All(c => c.Tags == null)) return null;
        var sb = new StringBuilder();
        foreach (var c in list)
        {
            int n = (int)Math.Round(c.Dur * 10);
            var t = c.Tags ?? "";
            sb.Append(t.Length >= n ? t[..n] : t + new string('?', n - t.Length));
        }
        return sb.ToString();
    }

    void WriteLive()
    {
        List<Chunk> items;
        lock (_lock) items = _chunks.Values.Select(c => c.Copy()).ToList();
        var sb = new StringBuilder($"# {Title}: live transcriptie\n\n");
        foreach (var c in items.Where(c => c.Text != ""))
            sb.Append($"**[{Util.FmtT(c.Start)}]**\n\n{c.Text}\n\n");
        lock (_lock) File.WriteAllText(Path.Combine(Dir, "live.md"), sb.ToString());
    }

    // ------------------------------------------------------------------ audio terugluisteren
    /// <summary>PCM (16 kHz mono) vanaf <paramref name="t"/> seconden in de opname, hoogstens <paramref name="seconds"/> lang.</summary>
    public byte[] AudioAt(double t, double seconds)
    {
        List<Chunk> items;
        lock (_lock) items = _chunks.Values.Select(c => c.Copy()).ToList();
        using var ms = new MemoryStream();
        foreach (var c in items.OrderBy(c => c.Start))
        {
            if (c.Start + c.Dur <= t) continue;
            if (c.Start >= t + seconds) break;
            byte[] pcm;
            try { pcm = Util.ReadPcmFile(ChunkPath(c.Seq)); }
            catch { continue; }
            int from = Math.Max(0, (int)((t - c.Start) * Util.SR)) * 2;
            int to = Math.Min(pcm.Length, (int)((t + seconds - c.Start) * Util.SR) * 2);
            if (to > from) ms.Write(pcm, from, to - from);
        }
        return ms.ToArray();
    }

    // ------------------------------------------------------------------ eindtranscriptie en document
    void Progress(string status, string msg = "", string? error = null)
    {
        lock (_lock)
        {
            _final = new FinalState(status, msg, error);
            _version++;
        }
        if (msg != "") Log.Write("eind: " + msg);
    }

    /// <summary>Verbruik per fase in het logboek en in info.json (om live aan en uit te kunnen vergelijken).</summary>
    public (int LiveCalls, double LiveAudio, int FinalCalls, double FinalAudio) Usage()
    {
        lock (_lock) return (_liveCalls, _liveAudio, _finalCalls, _finalAudio);
    }

    JsonObject UsageJson()
    {
        var u = Usage();
        return new JsonObject
        {
            ["live_aanvragen"] = u.LiveCalls, ["live_audio_min"] = Math.Round(u.LiveAudio / 60, 1),
            ["eind_aanvragen"] = u.FinalCalls, ["eind_audio_min"] = Math.Round(u.FinalAudio / 60, 1),
        };
    }

    DateTime _usageSaved = DateTime.MinValue;
    int _usageSavedCalls;

    /// <summary>Verbruik tussendoor bewaren (om de 5 aanvragen of 30 s), zodat het een crash overleeft.</summary>
    void UsageChanged()
    {
        lock (_lock)
        {
            var calls = _liveCalls + _finalCalls;
            if (calls < _usageSavedCalls + 5 && (DateTime.Now - _usageSaved).TotalSeconds < 30) return;
            _usageSavedCalls = calls;
            _usageSaved = DateTime.Now;
        }
        Task.Run(() => { try { if (!Closed) SaveInfo(); } catch (Exception e) { Log.Write("info.json: " + e.Message); } });
    }

    void LogUsage()
    {
        var u = Usage();
        Log.Write($"verbruik: live {u.LiveCalls} aanvragen, {u.LiveAudio / 60:0.0} min audio; eind {u.FinalCalls} aanvragen, {u.FinalAudio / 60:0.0} min audio" +
                  (Live ? "" : " (zonder live-transcriptie)"));
        try { lock (_infoLock) SaveInfoLocked(); } catch (Exception e) { Log.Write("info.json: " + e.Message); }
    }

    public bool Busy
    {
        get { lock (_lock) return _final.Status == "bezig"; }
    }

    /// <summary>Opnieuw proberen zolang de AI onbereikbaar is, tot network_wait_seconds (standaard 15 min).</summary>
    async Task<T> WithNetRetry<T>(Func<Task<T>> f, string what, bool report = true)
    {
        DateTime? first = null;
        while (true)
        {
            try
            {
                var r = await f();
                lock (_lock) { _netDown = null; _quota = false; }
                return r;
            }
            catch (Exception e) when (AiException.IsTransient(e))
            {
                first ??= DateTime.Now;
                bool quota = AiException.IsQuota(e);
                lock (_lock)
                {
                    _netDown ??= DateTime.Now;
                    _netCause = AiException.Cause(e);
                    _quota = quota;
                    _version++;
                }
                if ((DateTime.Now - first.Value).TotalSeconds > Config.Int("network_wait_seconds")) throw;
                Log.Write($"{what}: {e.Message} - wachten op netwerk");
                if (report) Progress("bezig", quota
                    ? $"{what}: Gemini-tegoed of -quotum op; vul aan op aistudio.google.com. Nieuwe poging over {NetRetryDelay.TotalSeconds:0} s…"
                    : $"{what}: {AiException.CauseText(AiException.Cause(e), "de AI")}; nieuwe poging over {NetRetryDelay.TotalSeconds:0} s…");
                await Task.Delay(NetRetryDelay);
            }
        }
    }

    /// <summary>Eindtranscriptie maken (als die er nog niet is) en daarna optioneel 'samenvatting' of 'verslag'.</summary>
    public void Finalize(string? then = null)
    {
        lock (_lock)
        {
            if (_final.Status == "bezig") return;
            _final = new FinalState("bezig", "Voorbereiden…", null);
            _version++;
        }
        if (State == "opname") MarkStopped();
        Log.Write($"eind: transcriptie met {Config.Str("final_model")}" +
                  (then != null ? $", {then} door {Writer.Label}" : ""));
        Task.Run(async () =>
        {
            try
            {
                lock (_lock) _warnings.Clear();
                // zonder alle audio op schijf zou de eindtranscriptie stukken missen
                if (SaveUnsaved() is > 0 and var n)
                    throw new IOException($"{n} stuk(ken) audio staan nog niet op schijf ({_diskError}). " +
                                          "Maak ruimte vrij of controleer de map en probeer opnieuw; de audio blijft tot dan in het geheugen.");
                if (!File.Exists(Path.Combine(Dir, "transcriptie.md"))) await FinalTranscript();
                if (TranscriptWarning() is string tw) Warn(tw);
                if (then != null) await Document(then);
                List<string> w;
                lock (_lock) w = _warnings.ToList();
                // onvolledig is niet hetzelfde als klaar: de gebruiker ziet wat er ontbreekt en kan opnieuw proberen
                Progress("klaar", w.Count == 0 ? "Klaar" : "⚠ Klaar, maar onvolledig: " + string.Join(" ", w));
                LogUsage();
            }
            catch (Exception e)
            {
                Log.Write("eind FOUT: " + e);
                Progress("fout", "", e.Message.Length > 400 ? e.Message[..400] : e.Message);
                LogUsage();                          // ook mislukt: wat al naar Gemini ging, telt mee
            }
        });
    }

    public void MakeDocument(string kind) => Finalize(kind);

    readonly List<string> _warnings = new();     // wat bij de laatste verwerking onvolledig bleef

    void Warn(string w)
    {
        lock (_lock) if (!_warnings.Contains(w)) _warnings.Add(w);
        Log.Write("eind: waarschuwing: " + w);
    }

    /// <summary>Begin van de regel die in transcriptie.md aangeeft dat ze onvolledig is (en die mee naar het verslag gaat).</summary>
    public const string IncompleteMark = "**Let op:**";

    /// <summary>De waarschuwing uit transcriptie.md als ze onvolledig is, anders null.</summary>
    public string? TranscriptWarning()
    {
        if (!File.Exists(TranscriptPath)) return null;
        var l = File.ReadLines(TranscriptPath).FirstOrDefault(x => x.StartsWith(IncompleteMark));
        return l?[IncompleteMark.Length..].Trim();
    }

    /// <summary>opname.wav stap voor stap uit de stukken schrijven: nooit de hele opname tegelijk in het geheugen.</summary>
    void WriteRecording(List<Chunk> items)
    {
        var path = Path.Combine(Dir, "opname.wav");
        var tmp = path + ".tmp";
        long n = 0;
        using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16))
        {
            fs.Write(Util.WavBytes([]));                    // kop; lengtes worden achteraf ingevuld
            foreach (var c in items)
            {
                var pcm = Util.ReadPcmFile(ChunkPath(c.Seq));
                fs.Write(pcm);
                n += pcm.Length;
            }
            if (n > int.MaxValue - 36) throw new IOException("Opname te lang voor één WAV-bestand (meer dan 18 uur).");
            fs.Position = 4;
            fs.Write(BitConverter.GetBytes((int)(36 + n)));
            fs.Position = 40;
            fs.Write(BitConverter.GetBytes((int)n));
        }
        File.Move(tmp, path, true);
    }

    async Task FinalTranscript()
    {
        List<Chunk> items;
        lock (_lock) items = _chunks.Values.Select(c => c.Copy()).ToList();
        if (items.Count == 0) throw new InvalidOperationException("Er is geen audio opgenomen.");
        WriteRecording(items);
        var groups = new List<List<Chunk>>();
        var cur = new List<Chunk>();
        double dur = 0;
        foreach (var c in items.Where(c => !c.Silent))
        {
            cur.Add(c);
            dur += c.Dur;
            if (dur >= Config.Int("final_group_seconds"))
            {
                groups.Add(cur);
                cur = new();
                dur = 0;
            }
        }
        if (cur.Count > 0) groups.Add(cur);
        var voices = Voices();
        int done = 0, failed = 0;
        string FinalStep() => $"Eindtranscriptie: {Volatile.Read(ref done)}/{groups.Count} delen klaar" +
            (Volatile.Read(ref failed) is > 0 and var nf ? $", {nf} mislukt (daar komt de live-tekst)" : "");
        Progress("bezig", FinalStep());
        using var gate = new SemaphoreSlim(Math.Max(1, Config.Int("final_workers")));
        Exception? setupError = null;     // sleutel/model fout: alle delen zouden zo mislukken
        string? firstError = null;

        // Eén deel (of één stuk) uitschrijven met het eindmodel; nagekeken tegen de gemeten spraak.
        async Task<(string Txt, string Kind)> Transcribe(List<Chunk> g)
        {
            using var ms = new MemoryStream();
            foreach (var c in g) ms.Write(Util.ReadPcmFile(ChunkPath(c.Seq)));
            var wav = Util.WavBytes(Util.Normalize(ms.ToArray()));
            string txt, kind = "ok";
            var tags = TagsOf(g);
            Task<(string Text, string Finish)> Ask(bool onlyTranscript) => WithNetRetry(() => Gemini.GenerateFull(Config.Str("final_model"),
                Prompts.TranscribeParts(wav, Participants, Glossary, voices, channels: tags, ownName: OwnName, onlyTranscript: onlyTranscript),
                thinking: 1024, timeoutSec: 300, maxTokens: 32000,
                onRequest: () => { lock (_lock) { _finalCalls++; _finalAudio += g.Sum(c => c.Dur); } UsageChanged(); }), "Transcriptie");
            // tegen de gemeten spraak nakijken: een leeg antwoord bij spraak is een mislukking; leeg of veel tekst bij
            // bijna geen spraak is stilte (een lange stilte na de laatste spreker is geen ontbrekend stuk)
            var speech = g.All(c => c.Speech >= 0) ? g.Sum(c => c.Speech) : -1;
            var (t, finish) = await Ask(false);
            var (chk, ck, why, gone) = Util.CheckTranscript(t, speech);
            if (ck == "analyse")
            {
                // uitleg of analyse van het model zelf, vaak met het gesprek nog eens erachter: één keer opnieuw vragen. Blijft
                // het zo, dan gaat er niets weg: het deel wordt als onzeker gemarkeerd.
                Log.Write($"eindtranscriptie {Util.FmtT(g[0].Start)}: {why} - nog één keer gevraagd");
                (t, finish) = await Ask(true);
                (chk, ck, why, gone) = Util.CheckTranscript(t, speech);
                if (ck == "analyse") ck = "verdacht";
            }
            if (ck == "leeg") throw new AiException("leeg antwoord voor een deel met spraak");
            if (why != null) Log.Write($"eindtranscriptie {Util.FmtT(g[0].Start)}: {ck} ({why})");
            // weggelaten tekst blijft zichtbaar als citaat (regels met ">" gaan niet mee naar het verslag)
            txt = ck == "weggelaten" ? chk + "\n> *Weggelaten, vermoedelijk verzonnen (bijna geen spraak gemeten):* " + gone!.Replace("\n", " / ")
                : ck == "stil" || chk == "[stilte]" ? chk : Util.ApplyGlossary(Util.CleanTranscript(chk, SpeakerNames()), Glossary);
            if (ck != "ok") kind = ck;
            if (finish == "MAX_TOKENS") kind = "afgekapt";
            return (txt, kind);
        }

        // Kind per deel: "ok", "afgekapt" (Gemini stopte op de maximale lengte), "live" (eindverwerking mislukt, live-tekst
        // gebruikt), "geweigerd" (de veiligheidsfilter weigerde een of meer stukken: daar de live-tekst) of "ontbreekt"
        // (mislukt en ook geen live-tekst). Alles behalve "ok" komt zichtbaar in transcriptie.md.
        async Task<(double Start, double End, string Text, string Kind)> Run(List<Chunk> g)
        {
            await gate.WaitAsync();
            var end = g[^1].Start + g[^1].Dur;
            try
            {
                if (Volatile.Read(ref setupError) != null) return (g[0].Start, end, "", "live");   // wordt toch niet gebruikt
                string txt, kind = "ok";
                try
                {
                    try
                    {
                        (txt, kind) = await Transcribe(g);
                    }
                    catch (Exception e) when (AiException.IsBlocked(e) && g.Count > 1)
                    {
                        // de veiligheidsfilter weigerde het hele deel: stuk per stuk opnieuw, zodat alleen het stuk dat de
                        // filter raakt de live-tekst krijgt (of zichtbaar ontbreekt)
                        Log.Write($"eindtranscriptie {Util.FmtT(g[0].Start)}: {e.Message} - stuk per stuk opnieuw");
                        var pieces = new List<string>();
                        int refused = 0;
                        foreach (var c in g)
                        {
                            try
                            {
                                var (pt, pk) = await Transcribe(new List<Chunk> { c });
                                if (pt != "[stilte]") pieces.Add(pt);
                                if (pk is "afgekapt" or "verdacht" && kind == "ok") kind = pk;
                            }
                            catch (Exception pe) when (AiException.IsBlocked(pe))
                            {
                                refused++;
                                Log.Write($"eindtranscriptie {Util.FmtT(c.Start)}: stuk geweigerd, " + (c.Text != "" ? "live-tekst gebruikt" : "geen live-tekst"));
                                pieces.Add(c.Text != "" ? c.Text : $"[geweigerd door de veiligheidsfilter van Gemini: {Util.FmtT(c.Start)}–{Util.FmtT(c.Start + c.Dur)}]");
                            }
                        }
                        if (refused == g.Count) throw;     // niets gelukt: zoals elk mislukt deel (live-tekst voor het hele deel)
                        txt = pieces.Count > 0 ? string.Join("\n", pieces) : "[stilte]";
                        if (refused > 0) kind = "geweigerd";
                    }
                }
                catch (Exception e) when (AiException.IsSetup(e))
                {
                    // geen live-tekst als noodoplossing: eerst de instellingen herstellen, dan opnieuw
                    Log.Write("eindtranscriptie: instellingen fout, gestopt: " + e.Message);
                    Interlocked.CompareExchange(ref setupError, e, null);
                    return (g[0].Start, end, "", "live");
                }
                catch (Exception e)
                {
                    // één deel dat niet lukt (blijvend netwerk weg, geweigerd of leeg antwoord): live-tekst voor dat deel
                    Log.Write("eindtranscriptie: deel mislukt, live-tekst gebruikt: " + e.Message);
                    Interlocked.CompareExchange(ref firstError, e.Message, null);
                    txt = string.Join("\n", g.Where(c => c.Text != "").Select(c => c.Text));
                    kind = txt.Trim() == "" ? "ontbreekt" : "live";
                    Interlocked.Increment(ref failed);
                }
                Interlocked.Increment(ref done);
                Progress("bezig", FinalStep());
                return (g[0].Start, end, txt, kind);
            }
            finally { gate.Release(); }
        }

        var parts = await Task.WhenAll(groups.Select(Run));
        // Geen transcriptie.md bij een fout in de instellingen of als geen enkel deel lukte: dan zou een samenvatting
        // op (soms lege) live-tekst gebouwd worden, en een bestaande transcriptie.md wordt nooit opnieuw gemaakt.
        // Zonder bestand maakt "Maak samenvatting/verslag" de transcriptie later gewoon opnieuw.
        if (setupError is { } se)
            throw new AiException("Eindtranscriptie niet gemaakt: " + se.Message, setup: true);
        if (parts.Length > 0 && parts.All(x => x.Kind is "live" or "ontbreekt"))
            throw new AiException($"Eindtranscriptie niet gemaakt: geen enkel deel lukte ({firstError}). " +
                                  "De opname is bewaard; probeer later opnieuw.");
        var md = new StringBuilder($"# {Title}: transcriptie\n\n");
        md.Append($"*{Created:dd-MM-yyyy HH:mm} · deelnemers: {(Util.Names(Participants) is { Count: > 0 } p ? string.Join(", ", p) : "-")}" +
                  (voices.Count > 0 ? " · stemvoorbeelden: " + string.Join(", ", voices.Keys) : "") + "*\n\n");
        // Deze regel blijft in TranscriptText (dus ook in de opdracht voor het verslag) en wordt bij het openen herkend.
        var issues = new List<string>();
        void Count(string kind, string what)
        {
            var list = parts.Where(x => x.Kind == kind).ToList();
            if (list.Count > 0)
                issues.Add($"{list.Count} van {parts.Length} delen {what} ({string.Join(", ", list.Select(x => $"{Util.FmtT(x.Start)}–{Util.FmtT(x.End)}"))})");
        }
        Count("live", "alleen als live-tekst (eindverwerking mislukt)");
        Count("ontbreekt", "zonder tekst (verwerking mislukt)");
        Count("afgekapt", "afgekapt");
        Count("geweigerd", "deels geweigerd door de veiligheidsfilter van Gemini (daar staat de live-tekst)");
        Count("verdacht", "onzeker (meer tekst dan bij de gemeten spraak past, herhaalde zinnen of eigen uitleg van de AI; controleer de opname)");
        if (issues.Count > 0)
            md.Append($"{IncompleteMark} de transcriptie is onvolledig of onzeker: {string.Join("; ", issues)}. Kies Opnieuw transcriberen om het nog eens te proberen.\n\n");
        // tekst die de AI bij bijna-stilte gaf, is weggelaten: zichtbaar voor de lezer, maar niet in de opdracht voor het verslag
        if (parts.Where(x => x.Kind == "weggelaten").ToList() is { Count: > 0 } gone)
            md.Append($"*Stilte: tekst van de AI weggelaten bij {string.Join(", ", gone.Select(x => $"{Util.FmtT(x.Start)}–{Util.FmtT(x.End)}"))} " +
                      "(er werd bijna geen spraak gemeten; de tekst staat als citaat bij dat deel). Beluister die stukken bij twijfel.*\n\n");
        foreach (var (start, end, txt, kind) in parts)
        {
            md.Append($"**[{Util.FmtT(start)}]**{kind switch { "live" => "  *(live-tekst)*", "geweigerd" => "  *(deels live-tekst: Gemini weigerde een stuk)*", "afgekapt" => "  *(afgekapt)*", "verdacht" => "  *(onzeker)*", "ruis" => "  *(geen spraak herkend, wel geluid)*", _ => "" }}\n\n");
            if (kind == "ontbreekt")
                md.Append($"[ontbreekt: {Util.FmtT(start)}–{Util.FmtT(end)} kon niet getranscribeerd worden]\n\n");
            else
                md.Append(string.Join("\n\n", txt.Split('\n').Where(l => l.Trim() != "")) + "\n\n");
        }
        // atomair: een half geschreven transcriptie.md (crash, schijf vol) zou anders nooit opnieuw gemaakt worden
        Util.WriteAtomic(TranscriptPath, md.ToString());
        Outputs["transcriptie"] = TranscriptPath;
        // live-stukken die nog wachtten of mislukten, zijn niet meer nodig: de eindtranscriptie heeft ze. Een live-poging zou
        // transcriptie.md toch niet aanvullen; een deel dat ontbreekt, staat met "Let op" bovenaan, met de raad om
        // "Opnieuw transcriberen" te kiezen.
        lock (_lock)
            foreach (var w in _chunks.Values.Where(x => !x.Silent && (x.Status is "wachtrij" or "fout" or "opgenomen" || x.Status == "klaar" && x.Text == "" && !x.Replaced)))
            {
                ToFinal(w);
                SaveChunk(w);
                _version++;
            }
    }

    public string TranscriptPath => Path.Combine(Dir, "transcriptie.md");

    public string TranscriptMarkdown() => File.Exists(TranscriptPath) ? File.ReadAllText(TranscriptPath) : "";

    public string TranscriptText()
    {
        if (!File.Exists(TranscriptPath)) return "";
        return string.Join("\n", File.ReadAllLines(TranscriptPath).Where(l => !Regex.IsMatch(l, @"^\s*(#|\*[^*]|>)")));
    }

    /// <summary>Handmatig verbeterde transcriptie bewaren (de vorige versie blijft als transcriptie.vorige.md).</summary>
    public void SaveTranscript(string md)
    {
        md = md.Replace("\r\n", "\n").Replace('\r', '\n');
        if (File.Exists(TranscriptPath)) File.Copy(TranscriptPath, Path.Combine(Dir, "transcriptie.vorige.md"), true);
        Util.WriteAtomic(TranscriptPath, md);
        Outputs["transcriptie"] = TranscriptPath;
        Log.Write("transcriptie handmatig aangepast");
    }

    static readonly Regex SpeakerLine = new(@"^(?!\*\*\[)([^\s:*#>\[|-][^:\n]{0,40}):[ \t]", RegexOptions.Multiline);

    /// <summary>Sprekernamen in de transcriptie, met het aantal spreekbeurten.</summary>
    public static Dictionary<string, int> Speakers(string md) =>
        SpeakerLine.Matches(md).GroupBy(m => m.Groups[1].Value.Trim())
            .OrderByDescending(g => g.Count()).ToDictionary(g => g.Key, g => g.Count());

    /// <summary>Spreekbeurten van <paramref name="from"/> op naam van <paramref name="to"/> zetten.</summary>
    public static string RenameSpeaker(string md, string from, string to) =>
        Regex.Replace(md, $@"^{Regex.Escape(from)}:(?=[ \t])", to.Trim() + ":", RegexOptions.Multiline);

    /// <summary>De eindtranscriptie opnieuw laten maken (bv. na het aanpassen van de deelnemers of de woordenlijst).</summary>
    volatile bool _redo;      // opnieuw transcriberen begint: live-stukken wachten (de oude transcriptie is al weg)

    public void RedoTranscript()
    {
        if (Busy || AudioDeleted != null) return;
        _redo = true;
        try
        {
            if (File.Exists(TranscriptPath)) File.Move(TranscriptPath, Path.Combine(Dir, "transcriptie.vorige.md"), true);
            Outputs.TryRemove("transcriptie", out _);
            Finalize(null);           // zet de eindverwerking meteen op "bezig"
        }
        finally { _redo = false; }
    }

    async Task Document(string kind)
    {
        var label = kind == "verslag" ? "Verslag" : "Samenvatting";
        var tr = TranscriptText();
        var prompt = kind == "verslag" ? Prompts.Report(this, tr) : Prompts.Summary(this, tr);
        var gap = TranscriptWarning();
        if (gap != null)
            prompt += "\n\nBELANGRIJK: de transcriptie is onvolledig (" + gap + "). Delen met [ontbreekt: ...] of *(afgekapt)* " +
                      "missen tekst. Verzin niets voor die delen en schrijf niet alsof de vergadering volledig is weergegeven.";
        // de schrijver één keer vastleggen: wijzigt de gebruiker de keuze terwijl dit loopt, dan gaan de acties toch naar
        // dezelfde dienst als het verslag
        var writer = Config.Str("writer");
        var writerLabel = Archive.WriterLabel(writer);
        string text;
        if (writer == "claude")
        {
            Progress("bezig", $"{label} schrijven met Claude…");
            text = await WithNetRetry(() => Claude.Write(prompt), label);
        }
        else if (writer == "openai")
        {
            Progress("bezig", $"{label} schrijven met ChatGPT…");
            text = await WithNetRetry(() => ChatGpt.Write(prompt), label);
        }
        else
        {
            Progress("bezig", $"{label} schrijven…");
            (string t, string finish) = ("", "");
            try
            {
                (t, finish) = await WithNetRetry(() => Gemini.GenerateFull(Config.Str("summary_model"), new JsonArray(Gemini.Text(prompt)),
                                                           temperature: 0.2, thinking: 4096, timeoutSec: 300, maxTokens: 32000), label);
            }
            catch (Exception e) when (AiException.IsBlocked(e))
            {
                // nooit stilzwijgend naar een andere dienst: de gebruiker kiest zelf een andere schrijver
                throw new AiException($"{label}: {e.Message}. Kies bij Instellingen Claude of ChatGPT als schrijver " +
                                      "en probeer opnieuw; die beoordelen gevoelige onderwerpen anders.", blocked: true);
            }
            text = finish == "MAX_TOKENS" ? t + Claude.Truncated : t;
        }
        if (text.Trim() == "") throw new AiException($"{label}: de AI gaf een leeg antwoord; er is niets bewaard. Probeer opnieuw.");
        if (text.Contains(Claude.Truncated.Trim())) Warn($"{label} afgekapt (maximale lengte bereikt).");
        lock (_infoLock) Writers[kind] = writerLabel;   // SaveInfo leest Writers onder dezelfde vergrendeling
        text = Regex.Replace(text.Trim(), @"^(oké|ok|hier is|zeker)[^\n]*\n+", "", RegexOptions.IgnoreCase);
        text = Util.ApplyGlossary(text, Glossary);
        // een onvolledige transcriptie staat altijd zichtbaar bovenaan het document, ook als de AI het niet vermeldt
        var note = gap != null ? $"> {IncompleteMark} gemaakt op basis van een onvolledige transcriptie: {gap}\n\n" : "";
        if (kind != "verslag")
            text = $"# {Title}\n\n*{Created:dd-MM-yyyy HH:mm} · deelnemers: " +
                   $"{(Util.Names(Participants) is { Count: > 0 } p ? string.Join(", ", p) : "-")}*\n\n" + note + text;
        else if (note != "")
            text = Regex.IsMatch(text, @"^# ") ? Regex.Replace(text, @"^(# [^\n]*\n)\n?", "$1\n" + note.Replace("$", "$$")) : note + text;
        Util.WriteAtomic(Path.Combine(Dir, kind + ".md"), text + "\n");   // nooit een half overschreven verslag
        // geen : / \ * ? " < > | in de bestandsnaam (de standaardtitel bevat een uur, bv. 14:30)
        var safe = Regex.Replace(Title, @"[<>:""/\\|?*\x00-\x1F]", "-").Trim(' ', '.');
        if (safe.Length > 60) safe = safe[..60].Trim(' ', '.');
        var docx = DocxIO.MarkdownToDocx(text, Path.Combine(Dir, $"{kind} - {safe}.docx"), $"{label} {Title}");
        Outputs[kind] = docx;
        SaveInfo();
        Log.Write($"{label} klaar: {docx}");
        if (Series != "")
        {
            Notulist.Series.Set(Series, "laatste_vergadering", Dir);
            Log.Write($"reeks {Series}: laatste vergadering = {Dir}");
        }
        await ExtractActions(text, writer);
    }

    /// <summary>Acties en beslissingen uit het document halen; mislukt dat, dan blijft het document gewoon staan.</summary>
    /// <param name="writer">dienst (gemini, claude, openai); null = de huidige keuze</param>
    public async Task ExtractActions(string? document = null, string? writer = null)
    {
        var standalone = document is null;
        document ??= new[] { "verslag", "samenvatting" }.Select(DocumentText).FirstOrDefault(t => t != "") ?? "";
        if (document == "") return;
        if (standalone)
            lock (_lock)
            {
                if (_final.Status == "bezig") return;
                _final = new FinalState("bezig", "", null);
            }
        string? failed = null;
        try
        {
            Progress("bezig", "Acties en beslissingen ophalen…");
            var list = await WithNetRetry(() => Actions.Extract(this, document, GetActions(), writer), "Acties", report: false);
            SetActions(list);
            Log.Write($"acties: {list.Count(x => x.Soort == "actie")} acties, {list.Count(x => x.Soort == "beslissing")} beslissingen");
        }
        catch (Exception e)
        {
            // de vorige lijst blijft staan; de gebruiker moet wel weten dat ze niet bijgewerkt is
            failed = "Acties en beslissingen niet bijgewerkt (" + (e.Message.Length > 160 ? e.Message[..160] + "…" : e.Message) +
                     "); de vorige lijst is behouden. Probeer opnieuw via Acties ophalen.";
            Log.Write("acties ophalen mislukt: " + e.Message);
        }
        finally
        {
            if (standalone) Progress(failed is null ? "klaar" : "fout", failed is null ? "Klaar" : "", failed);
            else if (failed != null) Warn(failed);
        }
    }

    public string DocumentText(string kind)
    {
        var p = Path.Combine(Dir, kind + ".md");
        return File.Exists(p) ? File.ReadAllText(p) : "";
    }

    public Snapshot Snapshot()
    {
        lock (_lock)
            return new Snapshot(_version, _chunks.Values.Select(c => c.Copy()).ToList(), _final,
                                _chunks.Values.Count(c => c.Status is "wachtrij" or "bezig"), _netDown, _actionsVersion,
                                _diskError, _unsavedN, _quota, _netCause);
    }

    // ------------------------------------------------------------------ bestaande vergadering openen
    /// <summary>
    /// Een vergadering uit haar map laden. <paramref name="resume"/>: na een crash verder gaan; stukken zonder
    /// live-tekst gaan terug in de wachtrij.
    /// </summary>
    public static Meeting Open(string dir, bool resume = false)
    {
        var infoPath = Path.Combine(dir, "info.json");
        if (!File.Exists(infoPath)) throw new InvalidOperationException("Geen Notulist-vergadering (info.json ontbreekt): " + dir);
        var info = JsonNode.Parse(File.ReadAllText(infoPath)) as JsonObject ?? new JsonObject();
        string S(string k) => info[k] is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";
        List<string> L(string k) => (info[k] as JsonArray ?? new JsonArray()).Select(x => x?.ToString() ?? "").Where(x => x != "").ToList();
        var m = new Meeting
        {
            Dir = dir,
            Title = S("titel") is { Length: > 0 } t ? t : Path.GetFileName(dir),
            Created = DateTime.TryParse(S("aangemaakt"), out var cr) ? cr : Directory.GetCreationTime(dir),
            State = S("status") is { Length: > 0 } st ? st : "gestopt",
            Series = S("reeks"),
            AudioDeleted = S("audio_verwijderd") is { Length: > 0 } ad ? ad : null,
            OwnName = S("eigen_microfoon"),
            Live = info["live_transcriptie"] is JsonValue lv && lv.TryGetValue<bool>(out var lb) ? lb : true,
            _liveCalls = info["verbruik"]?["live_aanvragen"]?.GetValue<int>() ?? 0,
            _liveAudio = (info["verbruik"]?["live_audio_min"]?.GetValue<double>() ?? 0) * 60,
            _finalCalls = info["verbruik"]?["eind_aanvragen"]?.GetValue<int>() ?? 0,
            _finalAudio = (info["verbruik"]?["eind_audio_min"]?.GetValue<double>() ?? 0) * 60,
            Glossary = string.Join("\n", L("woordenlijst")),
            Participants = string.Join("\n", L("aanwezig")),
            Absent = L("afwezig"),
            UseVoices = Config.Bool("use_voices"),
        };
        Directory.CreateDirectory(Path.Combine(dir, "stukken"));
        foreach (var k in L("documenten"))
            if (File.Exists(Path.Combine(dir, k + ".md"))) m.Docs[k] = File.ReadAllText(Path.Combine(dir, k + ".md"));
        if (info["agenda_tijden"] is JsonArray times)
        {
            foreach (var x in times.OfType<JsonArray>())
                if (x.Count == 2) m._marks.Add(new AgendaMark(x[0]!.GetValue<double>(), x[1]!.ToString()));
        }
        else
            foreach (var x in (info["agendapunten_aangeduid"] as JsonArray ?? new JsonArray()).OfType<JsonArray>())
                if (x.Count == 2 && Util.ParseT(x[0]!.ToString()) is double sec) m._marks.Add(new AgendaMark(sec, x[1]!.ToString()));
        var notes = Path.Combine(dir, "notities.md");
        if (File.Exists(notes)) m.Notes = m._notesWritten = File.ReadAllText(notes);
        if (info["geschreven_door"] is JsonObject wr)
            foreach (var (k, v) in wr) if (v != null) m.Writers[k] = v.ToString();
        foreach (var k in new[] { "samenvatting", "verslag" })
        {
            if (!File.Exists(Path.Combine(dir, k + ".md"))) continue;
            var docx = Directory.GetFiles(dir, k + " - *.docx").OrderByDescending(File.GetLastWriteTime).FirstOrDefault();
            if (docx != null) m.Outputs[k] = docx;
        }
        if (File.Exists(m.TranscriptPath)) m.Outputs["transcriptie"] = m.TranscriptPath;

        // stukken: metagegevens uit <nr>.json; oudere vergaderingen hebben alleen de wav-bestanden
        double pos = 0;
        // Ontbrekende of onleesbare metagegevens (crash tussen wav en json, schijffout): de lengte komt uit de wav, en het
        // stuk geldt als niet verwerkt, zodat het opnieuw in de wachtrij kan. Alleen als de eindtranscriptie er al is
        // (oudere vergaderingen hadden geen json per stuk), maakt dat niet meer uit.
        bool hasFinal = File.Exists(m.TranscriptPath);
        int repaired = 0;
        foreach (var wav in Directory.GetFiles(Path.Combine(dir, "stukken"), "*.wav").OrderBy(x => x, StringComparer.Ordinal))
        {
            if (!int.TryParse(Path.GetFileNameWithoutExtension(wav), out var seq)) continue;
            var c = new Chunk { Seq = seq, Start = pos, Dur = Math.Max(0, new FileInfo(wav).Length - 44) / 2.0 / Util.SR, Status = "klaar" };
            var meta = Path.ChangeExtension(wav, ".json");
            bool metaOk = false;
            if (File.Exists(meta))
            {
                try
                {
                    var j = JsonNode.Parse(File.ReadAllText(meta))!;
                    c.Start = j["start"]?.GetValue<double>() ?? pos;
                    c.Dur = j["duur"]?.GetValue<double>() ?? c.Dur;
                    c.Silent = j["stil"]?.GetValue<bool>() ?? false;
                    c.Speech = j["spraak"]?.GetValue<double>() ?? -1;
                    c.Replaced = j["vervangen"]?.GetValue<bool>() ?? false;
                    c.Status = j["status"]?.ToString() ?? "klaar";
                    c.Text = j["tekst"]?.ToString() ?? "";
                    c.Error = j["fout"]?.ToString();
                    metaOk = true;
                }
                catch (Exception e) { Log.Write($"stuk #{seq}: metagegevens onleesbaar: {e.Message}"); }
            }
            if (!metaOk && !hasFinal)
            {
                c.Start = pos;
                c.Silent = false;
                c.Text = "";
                c.Status = m.Live ? "wachtrij" : "opgenomen";
                c.Error = "metagegevens ontbraken; opnieuw te verwerken";
                repaired++;
            }
            var tags = Path.ChangeExtension(wav, ".kanaal.txt");
            if (File.Exists(tags)) c.Tags = File.ReadAllText(tags).Trim();
            // voor de live-achterstand: ongeveer wanneer het stuk binnenkwam (anders telt het nooit als achterstand)
            c.Added = m.Created.AddSeconds(c.Start + c.Dur);
            var before = (c.Status, c.Error, c.Replaced);
            if (c.Status == "bezig") c.Status = "wachtrij";
            if (!resume && hasFinal && !c.Silent && (c.Status is "wachtrij" or "bezig" or "fout" or "opgenomen" || c.Status == "klaar" && c.Text == ""))
                ToFinal(c);   // de eindtranscriptie heeft ze (ook oude stukken zonder gegevens of zonder "vervangen")
            else if (!hasFinal && !m.Live && !c.Silent && c.Status is "wachtrij" or "fout") { c.Status = "opgenomen"; c.Error = null; }
            else if (!resume && c.Status == "wachtrij") c.Status = "fout";
            if (c.Status == "fout" && c.Error is null) c.Error = "niet verwerkt";
            m._chunks[seq] = c;
            if ((metaOk || hasFinal) && before != (c.Status, c.Error, c.Replaced)) m.SaveChunk(c);   // hersteld: ook op schijf
            if (!metaOk && !hasFinal) m.SaveChunk(c);         // hersteld: volgende keer gewoon leesbaar
            pos = c.Start + c.Dur;
        }
        if (repaired > 0) Log.Write($"{repaired} stuk(ken) zonder geldige metagegevens: opnieuw te verwerken");
        m._actions = Actions.Load(dir);
        m.StartWorkers();
        if (resume && m.Live)
            foreach (var c in m._chunks.Values.Where(c => c.Status is "wachtrij" or "fout" && !c.Silent).ToList())
            {
                lock (m._lock)
                {
                    var changed = c.Status != "wachtrij" || c.Error != null;
                    c.Status = "wachtrij";
                    c.Error = null;
                    if (changed) m.SaveChunk(c);     // herstel ook op schijf (tweede crash)
                }
                m.Enqueue(c.Seq);
            }
        if (!resume && m.State == "opname") m.MarkStopped();
        Log.Write($"vergadering geopend{(resume ? " (herstel)" : "")}: {dir}, {m._chunks.Count} stukken");
        return m;
    }

    /// <summary>Vergaderingen die nog op "opname" staan (crash, stroom weg, afgesloten tijdens de opname).</summary>
    public static List<(string Dir, string Title, DateTime Created, double Seconds)> FindUnfinished(int days = 7)
    {
        var res = new List<(string, string, DateTime, double)>();
        if (!Directory.Exists(Config.DataDir)) return res;
        foreach (var d in Directory.GetDirectories(Config.DataDir))
        {
            try
            {
                var p = Path.Combine(d, "info.json");
                if (!File.Exists(p) || (DateTime.Now - File.GetLastWriteTime(p)).TotalDays > days) continue;
                var info = JsonNode.Parse(File.ReadAllText(p))!;
                if (info["status"]?.ToString() != "opname") continue;
                var wavs = Directory.GetFiles(Path.Combine(d, "stukken"), "*.wav");
                if (wavs.Length == 0) continue;
                var secs = wavs.Sum(w => Math.Max(0, new FileInfo(w).Length - 44)) / 2.0 / Util.SR;
                res.Add((d, info["titel"]?.ToString() ?? Path.GetFileName(d),
                         DateTime.TryParse(info["aangemaakt"]?.ToString(), out var c) ? c : File.GetCreationTime(p), secs));
            }
            catch { /* map overslaan */ }
        }
        return res.OrderByDescending(x => x.Item3).ToList();
    }

    /// <summary>Recentste vergaderingen in de gegevensmap (nieuwste eerst).</summary>
    public static List<(string Dir, string Title)> Recent(int n = 15)
    {
        if (!Directory.Exists(Config.DataDir)) return new();
        return Directory.GetDirectories(Config.DataDir)
            .Where(d => File.Exists(Path.Combine(d, "info.json")))
            .OrderByDescending(d => Path.GetFileName(d), StringComparer.Ordinal)
            .Take(n)
            .Select(d =>
            {
                string t;
                try { t = JsonNode.Parse(File.ReadAllText(Path.Combine(d, "info.json")))?["titel"]?.ToString() ?? ""; }
                catch { t = ""; }
                return (d, t != "" ? t : Path.GetFileName(d));
            }).ToList();
    }
}
