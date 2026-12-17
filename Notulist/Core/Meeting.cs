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
    public string Status = "wachtrij";       // stil | wachtrij | bezig | klaar | fout
    public string Text = "";
    public string? Error;
    public string? Tags;                      // kanaal per 100 ms (m/s/b/-), alleen bij online vergaderingen
    public int Tries;                         // pogingen bij netwerkfouten
    public Chunk Copy() => (Chunk)MemberwiseClone();
}

public record FinalState(string Status, string Progress, string? Error);   // idle | bezig | klaar | fout

/// <param name="NetDown">sinds wanneer Gemini onbereikbaar is (stukken wachten), of null</param>
/// <param name="Quota">Gemini weigert omdat het tegoed of quotum op is (in plaats van geen verbinding)</param>
/// <param name="DiskError">waarom opgenomen audio niet op schijf raakt (die wacht in het geheugen), of null</param>
/// <param name="Unsaved">aantal stukken audio dat nog niet op schijf staat</param>
public record Snapshot(int Version, List<Chunk> Chunks, FinalState Final, int Pending, DateTime? NetDown, int ActionsVersion,
                       string? DiskError = null, int Unsaved = 0, bool Quota = false);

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
    public List<string> Absent { get; private set; } = new();
    public string Notes { get; private set; } = "";
    public Dictionary<string, string> Outputs { get; } = new();   // soort -> .docx-pad
    public Dictionary<string, string> Writers { get; } = new();   // soort -> model
    /// <summary>"opname" zolang er opgenomen wordt (of na een crash), daarna "gestopt".</summary>
    public string State { get; private set; } = "opname";

    /// <summary>Wachttijd tussen pogingen als Gemini, Claude of ChatGPT onbereikbaar is (tests zetten dit korter).</summary>
    public static TimeSpan NetRetryDelay = TimeSpan.FromSeconds(30);

    readonly List<AgendaMark> _marks = new();
    readonly SortedDictionary<int, Chunk> _chunks = new();
    readonly BlockingCollection<int> _queue = new();
    readonly object _lock = new();
    List<ActionItem> _actions = new();
    int _version, _actionsVersion;
    DateTime? _netDown;
    bool _quota;           // de laatste fout was een leeg tegoed of opgebruikt quotum
    FinalState _final = new("idle", "", null);
    // stukken audio die (nog) niet op schijf konden: blijven in het geheugen tot het wel lukt
    readonly object _diskLock = new();
    readonly List<(int Seq, double Start, byte[] Pcm, bool Silent, string? Tags)> _unsaved = new();
    string? _diskError;
    int _unsavedN;            // = _unsaved.Count, maar leesbaar onder _lock

    Meeting() { }

    public Meeting(string title, string participants, string glossary, IDictionary<string, string>? docs, bool useVoices,
                   string series = "", List<ActionItem>? carried = null)
    {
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
                File.WriteAllText(Path.Combine(Dir, k + ".md"), v);
            }
        if (carried is { Count: > 0 })
        {
            _actions = carried.Select(x => x.Copy()).ToList();
            Actions.Save(Dir, _actions, Title);
        }
        StartWorkers();
        SaveInfo();
    }

    void StartWorkers()
    {
        for (int i = 0; i < Math.Max(1, Config.Int("live_workers")); i++)
            new Thread(LiveWorker) { IsBackground = true, Name = "live" }.Start();
    }

    public List<AgendaMark> AgendaMarks
    {
        get { lock (_lock) return _marks.OrderBy(m => m.Seconds).ToList(); }
    }

    string ChunkPath(int seq) => Path.Combine(Dir, "stukken", $"{seq:00000}.wav");

    // ------------------------------------------------------------------ opslag
    public void SaveInfo()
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
            ["modellen"] = Config.Models(),
            ["geschreven_door"] = new JsonObject(Writers.Select(kv => KeyValuePair.Create(kv.Key, (JsonNode?)kv.Value))),
            ["app"] = "Notulist (WinUI) " + typeof(Meeting).Assembly.GetName().Version?.ToString(3),
        };
        lock (_lock) Util.WriteAtomic(Path.Combine(Dir, "info.json"), Util.Json(info));
    }

    static JsonArray Arr(IEnumerable<string> xs) => new(xs.Select(x => (JsonNode)JsonValue.Create(x)!).ToArray());

    public void SetDoc(string kind, string? text)
    {
        if (text != null)
        {
            Docs[kind] = text;
            File.WriteAllText(Path.Combine(Dir, kind + ".md"), text);
        }
        else Docs.Remove(kind);
        SaveInfo();
    }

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

    public void SetNotes(string text)
    {
        if (text == Notes) return;
        Notes = text;
        Util.WriteAtomic(Path.Combine(Dir, "notities.md"), text);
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
    void SaveChunk(Chunk c)
    {
        var j = new JsonObject
        {
            ["start"] = Math.Round(c.Start, 2), ["duur"] = Math.Round(c.Dur, 2), ["stil"] = c.Silent,
            ["status"] = c.Status, ["tekst"] = c.Text, ["fout"] = c.Error,
        };
        try { Util.WriteAtomic(Path.ChangeExtension(ChunkPath(c.Seq), ".json"), Util.Json(j)); }
        catch (Exception e) { Log.Write($"stuk #{c.Seq} bewaren: {e.Message}"); }
    }

    /// <summary>
    /// Nieuw stuk audio van de Chunker. Lukt het wegschrijven niet (schijf vol, map onbereikbaar, bestand vergrendeld),
    /// dan blijft het stuk in het geheugen en wordt het bij het volgende stuk, bij het afsluiten en voor de
    /// eindverwerking opnieuw geprobeerd. De fout staat intussen in <see cref="Snapshot"/>.DiskError.
    /// </summary>
    public void AddChunk(int seq, double start, byte[] pcm, bool silent, string? tags = null)
    {
        lock (_diskLock)
        {
            _unsaved.Add((seq, start, pcm, silent, tags));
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
                try { StoreChunk(u.Seq, u.Start, u.Pcm, u.Silent, u.Tags); }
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

    void StoreChunk(int seq, double start, byte[] pcm, bool silent, string? tags)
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
            Status = silent ? "stil" : "wachtrij", Tags = tags,
        };
        lock (_lock)
        {
            _chunks[seq] = c;
            _version++;
            SaveChunk(c);
        }
        if (!silent) _queue.Add(seq);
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
            if (!_chunks.TryGetValue(seq, out var c) || c.Status != "fout") return;
            c.Status = "wachtrij";
            c.Error = null;
            c.Tries = 0;
            _version++;
        }
        _queue.Add(seq);
    }

    string Context(int seq)
    {
        lock (_lock)
        {
            var s = string.Join(" ", _chunks.Where(kv => kv.Key < seq && kv.Value.Text != "").Select(kv => kv.Value.Text));
            return s.Length > 400 ? s[^400..] : s;
        }
    }

    void LiveWorker()
    {
        foreach (var seq in _queue.GetConsumingEnumerable())
        {
            Chunk? c;
            lock (_lock)
            {
                if (!_chunks.TryGetValue(seq, out c) || c.Status is "klaar" or "bezig" or "stil") continue;
                c.Status = "bezig";
                _version++;
            }
            try
            {
                var wav = Util.WavBytes(Util.Normalize(Util.ReadPcmFile(ChunkPath(seq))));
                var voices = Voices();
                var t0 = DateTime.Now;
                var tags = TagsOf(new[] { c });
                var text = Gemini.Generate(Config.Str("live_model"),
                    Prompts.TranscribeParts(wav, Participants, Glossary, voices, Context(seq),
                                            labels: voices.Count > 0 || tags != null, channels: tags, ownName: OwnName),
                    thinking: 0, timeoutSec: 45, maxTokens: 1024, attempts: 2).GetAwaiter().GetResult();
                lock (_lock)
                {
                    c.Text = Util.ApplyGlossary(Util.CleanTranscript(text, SpeakerNames()), Glossary);
                    c.Status = "klaar";
                    c.Error = null;
                    _netDown = null;
                    _quota = false;
                    _version++;
                    SaveChunk(c);
                }
                Log.Write($"live #{seq} ({c.Dur:0} s, {voices.Count} stemmen, {Config.Str("live_model")}) in {(DateTime.Now - t0).TotalSeconds:0.0} s");
                WriteLive();
            }
            catch (Exception e) when (AiException.IsTransient(e))
            {
                // netwerk weg of Gemini overbelast: het stuk blijft in de wachtrij en wordt later opnieuw geprobeerd
                // tegoed of quotum op: trager opnieuw proberen (anders honderden aanvragen per minuut die toch falen)
                bool quota = AiException.IsQuota(e);
                int tries;
                lock (_lock)
                {
                    c.Status = "wachtrij";
                    c.Error = quota ? "wacht op Gemini-tegoed" : "wacht op netwerk";
                    tries = ++c.Tries;
                    _netDown ??= DateTime.Now;
                    _quota = quota;
                    _version++;
                    SaveChunk(c);
                }
                var wait = quota
                    ? TimeSpan.FromTicks(NetRetryDelay.Ticks * Math.Min(2 + tries, 6))
                    : TimeSpan.FromTicks(Math.Min(NetRetryDelay.Ticks * 2, NetRetryDelay.Ticks / 6 * Math.Min(tries, 12)));
                Log.Write($"live #{seq}: {e.Message} - nieuwe poging over {wait.TotalSeconds:0} s");
                Task.Delay(wait).ContinueWith(_ => { try { _queue.Add(seq); } catch { } });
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
                    _quota = quota;
                    _version++;
                }
                if ((DateTime.Now - first.Value).TotalSeconds > Config.Int("network_wait_seconds")) throw;
                Log.Write($"{what}: {e.Message} - wachten op netwerk");
                if (report) Progress("bezig", quota
                    ? $"{what}: Gemini-tegoed of -quotum op; vul aan op aistudio.google.com. Nieuwe poging over {NetRetryDelay.TotalSeconds:0} s…"
                    : $"{what}: geen verbinding met de AI; nieuwe poging over {NetRetryDelay.TotalSeconds:0} s…");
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
                // zonder alle audio op schijf zou de eindtranscriptie stukken missen
                if (SaveUnsaved() is > 0 and var n)
                    throw new IOException($"{n} stuk(ken) audio staan nog niet op schijf ({_diskError}). " +
                                          "Maak ruimte vrij of controleer de map en probeer opnieuw; de audio blijft tot dan in het geheugen.");
                if (!File.Exists(Path.Combine(Dir, "transcriptie.md"))) await FinalTranscript();
                if (then != null) await Document(then);
                Progress("klaar", "Klaar");
            }
            catch (Exception e)
            {
                Log.Write("eind FOUT: " + e);
                Progress("fout", "", e.Message.Length > 400 ? e.Message[..400] : e.Message);
            }
        });
    }

    public void MakeDocument(string kind) => Finalize(kind);

    async Task FinalTranscript()
    {
        List<Chunk> items;
        lock (_lock) items = _chunks.Values.Select(c => c.Copy()).ToList();
        if (items.Count == 0) throw new InvalidOperationException("Er is geen audio opgenomen.");
        using (var all = new MemoryStream())
        {
            foreach (var c in items) all.Write(Util.ReadPcmFile(ChunkPath(c.Seq)));
            File.WriteAllBytes(Path.Combine(Dir, "opname.wav"), Util.WavBytes(all.ToArray()));
        }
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
        int done = 0;
        Progress("bezig", $"Transcriptie met sprekernamen: 0/{groups.Count} delen");
        using var gate = new SemaphoreSlim(Math.Max(1, Config.Int("final_workers")));
        Exception? setupError = null;     // sleutel/model fout: alle delen zouden zo mislukken
        string? firstError = null;

        async Task<(double Start, string Text, bool Live)> Run(List<Chunk> g)
        {
            await gate.WaitAsync();
            try
            {
                if (Volatile.Read(ref setupError) != null) return (g[0].Start, "", true);   // wordt toch niet gebruikt
                using var ms = new MemoryStream();
                foreach (var c in g) ms.Write(Util.ReadPcmFile(ChunkPath(c.Seq)));
                var wav = Util.WavBytes(Util.Normalize(ms.ToArray()));
                string txt;
                bool live = false;
                try
                {
                    var tags = TagsOf(g);
                    txt = await WithNetRetry(() => Gemini.Generate(Config.Str("final_model"),
                        Prompts.TranscribeParts(wav, Participants, Glossary, voices, channels: tags, ownName: OwnName),
                        thinking: 1024, timeoutSec: 300, maxTokens: 32000), "Transcriptie");
                    txt = Util.ApplyGlossary(Util.CleanTranscript(txt, SpeakerNames()), Glossary);
                }
                catch (Exception e) when (AiException.IsSetup(e))
                {
                    // geen live-tekst als noodoplossing: eerst de instellingen herstellen, dan opnieuw
                    Log.Write("eindtranscriptie: instellingen fout, gestopt: " + e.Message);
                    Interlocked.CompareExchange(ref setupError, e, null);
                    return (g[0].Start, "", true);
                }
                catch (Exception e)
                {
                    // één deel dat niet lukt (blijvend netwerk weg, geweigerd antwoord): live-tekst voor dat deel
                    Log.Write("eindtranscriptie: deel mislukt, live-tekst gebruikt: " + e.Message);
                    Interlocked.CompareExchange(ref firstError, e.Message, null);
                    txt = string.Join("\n", g.Where(c => c.Text != "").Select(c => c.Text));
                    live = true;
                }
                Progress("bezig", $"Transcriptie met sprekernamen: {Interlocked.Increment(ref done)}/{groups.Count} delen");
                return (g[0].Start, txt, live);
            }
            finally { gate.Release(); }
        }

        var parts = await Task.WhenAll(groups.Select(Run));
        // Geen transcriptie.md bij een fout in de instellingen of als geen enkel deel lukte: dan zou een samenvatting
        // op (soms lege) live-tekst gebouwd worden, en een bestaande transcriptie.md wordt nooit opnieuw gemaakt.
        // Zonder bestand maakt "Maak samenvatting/verslag" de transcriptie later gewoon opnieuw.
        if (setupError is { } se)
            throw new AiException("Eindtranscriptie niet gemaakt: " + se.Message, setup: true);
        if (parts.Length > 0 && parts.All(x => x.Live))
            throw new AiException($"Eindtranscriptie niet gemaakt: geen enkel deel lukte ({firstError}). " +
                                  "De opname is bewaard; probeer later opnieuw.");
        var md = new StringBuilder($"# {Title}: transcriptie\n\n");
        md.Append($"*{Created:dd-MM-yyyy HH:mm} · deelnemers: {(Util.Names(Participants) is { Count: > 0 } p ? string.Join(", ", p) : "-")}" +
                  (voices.Count > 0 ? " · stemvoorbeelden: " + string.Join(", ", voices.Keys) : "") + "*\n\n");
        var fb = parts.Count(x => x.Live);
        if (fb > 0) md.Append($"> {fb} van {parts.Length} delen konden niet opnieuw verwerkt worden; daar staat de live-tekst.\n\n");
        foreach (var (start, txt, live) in parts)
        {
            md.Append($"**[{Util.FmtT(start)}]**{(live ? "  *(live-tekst)*" : "")}\n\n");
            md.Append(string.Join("\n\n", txt.Split('\n').Where(l => l.Trim() != "")) + "\n\n");
        }
        // atomair: een half geschreven transcriptie.md (crash, schijf vol) zou anders nooit opnieuw gemaakt worden
        Util.WriteAtomic(TranscriptPath, md.ToString());
        Outputs["transcriptie"] = TranscriptPath;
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
    public void RedoTranscript()
    {
        if (Busy) return;
        if (File.Exists(TranscriptPath)) File.Move(TranscriptPath, Path.Combine(Dir, "transcriptie.vorige.md"), true);
        Outputs.Remove("transcriptie");
        Finalize(null);
    }

    async Task Document(string kind)
    {
        var label = kind == "verslag" ? "Verslag" : "Samenvatting";
        var tr = TranscriptText();
        var prompt = kind == "verslag" ? Prompts.Report(this, tr) : Prompts.Summary(this, tr);
        string text;
        if (Writer.IsClaude)
        {
            Progress("bezig", $"{label} schrijven met Claude…");
            text = await WithNetRetry(() => Claude.Write(prompt), label);
        }
        else if (Writer.IsOpenAI)
        {
            Progress("bezig", $"{label} schrijven met ChatGPT…");
            text = await WithNetRetry(() => ChatGpt.Write(prompt), label);
        }
        else
        {
            Progress("bezig", $"{label} schrijven…");
            text = await WithNetRetry(() => Gemini.Generate(Config.Str("summary_model"), new JsonArray(Gemini.Text(prompt)),
                                                           temperature: 0.2, thinking: 4096, timeoutSec: 300, maxTokens: 32000), label);
        }
        Writers[kind] = Writer.Label;
        text = Regex.Replace(text.Trim(), @"^(oké|ok|hier is|zeker)[^\n]*\n+", "", RegexOptions.IgnoreCase);
        text = Util.ApplyGlossary(text, Glossary);
        if (kind != "verslag")
            text = $"# {Title}\n\n*{Created:dd-MM-yyyy HH:mm} · deelnemers: " +
                   $"{(Util.Names(Participants) is { Count: > 0 } p ? string.Join(", ", p) : "-")}*\n\n" + text;
        File.WriteAllText(Path.Combine(Dir, kind + ".md"), text + "\n");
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
        await ExtractActions(text);
    }

    /// <summary>Acties en beslissingen uit het document halen; mislukt dat, dan blijft het document gewoon staan.</summary>
    public async Task ExtractActions(string? document = null)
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
        try
        {
            Progress("bezig", "Acties en beslissingen ophalen…");
            var list = await WithNetRetry(() => Actions.Extract(this, document, GetActions()), "Acties", report: false);
            SetActions(list);
            Log.Write($"acties: {list.Count(x => x.Soort == "actie")} acties, {list.Count(x => x.Soort == "beslissing")} beslissingen");
        }
        catch (Exception e) { Log.Write("acties ophalen mislukt: " + e.Message); }
        finally
        {
            if (standalone) Progress("klaar", "Klaar");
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
                                _diskError, _unsavedN, _quota);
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
            OwnName = S("eigen_microfoon"),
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
        if (File.Exists(notes)) m.Notes = File.ReadAllText(notes);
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
        foreach (var wav in Directory.GetFiles(Path.Combine(dir, "stukken"), "*.wav").OrderBy(x => x, StringComparer.Ordinal))
        {
            if (!int.TryParse(Path.GetFileNameWithoutExtension(wav), out var seq)) continue;
            var c = new Chunk { Seq = seq, Start = pos, Dur = Math.Max(0, new FileInfo(wav).Length - 44) / 2.0 / Util.SR, Status = "klaar" };
            var meta = Path.ChangeExtension(wav, ".json");
            if (File.Exists(meta))
            {
                try
                {
                    var j = JsonNode.Parse(File.ReadAllText(meta))!;
                    c.Start = j["start"]?.GetValue<double>() ?? pos;
                    c.Dur = j["duur"]?.GetValue<double>() ?? c.Dur;
                    c.Silent = j["stil"]?.GetValue<bool>() ?? false;
                    c.Status = j["status"]?.ToString() ?? "klaar";
                    c.Text = j["tekst"]?.ToString() ?? "";
                    c.Error = j["fout"]?.ToString();
                }
                catch (Exception e) { Log.Write($"stuk #{seq}: metagegevens onleesbaar: {e.Message}"); }
            }
            var tags = Path.ChangeExtension(wav, ".kanaal.txt");
            if (File.Exists(tags)) c.Tags = File.ReadAllText(tags).Trim();
            if (c.Status == "bezig") c.Status = "wachtrij";
            if (!resume && c.Status == "wachtrij") c.Status = "fout";
            if (c.Status == "fout" && c.Error is null) c.Error = "niet verwerkt";
            m._chunks[seq] = c;
            pos = c.Start + c.Dur;
        }
        m._actions = Actions.Load(dir);
        m.StartWorkers();
        if (resume)
            foreach (var c in m._chunks.Values.Where(c => c.Status is "wachtrij" or "fout" && !c.Silent))
            {
                c.Status = "wachtrij";
                c.Error = null;
                m._queue.Add(c.Seq);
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
