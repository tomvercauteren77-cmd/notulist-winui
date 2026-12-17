using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Notulist;

public record ArchiveMeeting(string Dir, string Title, DateTime Created, string Series, string? AudioDeleted);

/// <summary>Een treffer: een regel uit de transcriptie (met geschat tijdstip) of uit een document van de vergadering.</summary>
public record ArchiveHit(ArchiveMeeting Meeting, string Where, double? Seconds, string Speaker, string Text, int Score);

public record SpeakTime(string Name, double Seconds, int Words, double Share);

public record ExpiredAudio(string Dir, string Title, DateTime Created, long Bytes);

/// <summary>
/// Het archief: alle vergaderingen in de gegevensmap. Zoeken (zonder AI), een vraag over meerdere vergaderingen
/// (met de gekozen schrijver), spreektijd per persoon en de bewaartermijn van de opnames.
/// </summary>
public static class Archive
{
    // ------------------------------------------------------------------ vergaderingen
    /// <summary>Alle vergaderingen (nieuwste eerst); <paramref name="series"/> null = alle, "" = zonder reeks.</summary>
    public static List<ArchiveMeeting> Meetings(string? series = null)
    {
        var res = new List<ArchiveMeeting>();
        if (!Directory.Exists(Config.DataDir)) return res;
        foreach (var d in Directory.GetDirectories(Config.DataDir))
        {
            if (Read(d) is not { } m) continue;
            if (series != null && m.Series != series) continue;
            res.Add(m);
        }
        return res.OrderByDescending(m => m.Created).ToList();
    }

    public static ArchiveMeeting? Read(string dir)
    {
        var p = Path.Combine(dir, "info.json");
        if (!File.Exists(p)) return null;
        try
        {
            var info = JsonNode.Parse(File.ReadAllText(p)) as JsonObject ?? new JsonObject();
            string S(string k) => info[k] is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";
            return new ArchiveMeeting(dir, S("titel") is { Length: > 0 } t ? t : Path.GetFileName(dir),
                                      DateTime.TryParse(S("aangemaakt"), out var c) ? c : Directory.GetCreationTime(dir),
                                      S("reeks"), S("audio_verwijderd") is { Length: > 0 } a ? a : null);
        }
        catch { return null; }
    }

    /// <summary>De live-stukken uit de metagegevens (ook als de audio al verwijderd is): voor de tijdstippen.</summary>
    public static List<Chunk> LoadChunks(string dir)
    {
        var res = new List<Chunk>();
        var sd = Path.Combine(dir, "stukken");
        if (!Directory.Exists(sd)) return res;
        foreach (var f in Directory.GetFiles(sd, "*.json"))
        {
            if (!int.TryParse(Path.GetFileNameWithoutExtension(f), out var seq)) continue;
            try
            {
                var j = JsonNode.Parse(File.ReadAllText(f))!;
                res.Add(new Chunk
                {
                    Seq = seq, Start = j["start"]?.GetValue<double>() ?? 0, Dur = j["duur"]?.GetValue<double>() ?? 0,
                    Silent = j["stil"]?.GetValue<bool>() ?? false, Text = j["tekst"]?.ToString() ?? "", Status = "klaar",
                });
            }
            catch { /* stuk overslaan */ }
        }
        return res.OrderBy(c => c.Start).ToList();
    }

    // ------------------------------------------------------------------ zoeken
    /// <summary>Kleine letters en zonder accenten, zodat "een" ook "één" vindt.</summary>
    public static string Fold(string s)
    {
        var d = s.ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(d.Length);
        foreach (var ch in d)
            if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark) sb.Append(ch);
        return sb.ToString().Normalize(NormalizationForm.FormC);
    }

    /// <summary>Zoektermen: woorden, en "zinnen tussen aanhalingstekens" als één term.</summary>
    public static List<string> Terms(string query)
    {
        var res = new List<string>();
        foreach (Match m in Regex.Matches(query, "\"([^\"]+)\"|(\\S+)"))
        {
            var t = Fold((m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value).Trim()).Trim('.', ',', '?', '!', ';', ':');
            if (t != "" && !res.Contains(t)) res.Add(t);
        }
        return res;
    }

    static readonly Regex Head = new(@"^\*\*\[((?:\d+:)?\d{1,3}:\d{2})\]\*\*");
    static readonly Regex SpeakerRx = new(@"^([^\s:*#>\[|][^:\n]{0,40}):\s+(.*)$");

    static (string Speaker, string Text) SplitSpeaker(string line) =>
        SpeakerRx.Match(line.Trim()) is { Success: true } m ? (m.Groups[1].Value.Trim(), m.Groups[2].Value.Trim()) : ("", line.Trim());

    /// <summary>
    /// Zoeken in transcriptie, verslag, samenvatting en notities van alle vergaderingen (of één reeks). Een regel is een
    /// treffer als alle termen erin staan. Resultaat: nieuwste vergadering eerst, binnen een vergadering in volgorde.
    /// </summary>
    public static List<ArchiveHit> Search(string query, string? series = null, int max = 300)
    {
        var terms = Terms(query);
        var res = new List<ArchiveHit>();
        if (terms.Count == 0) return res;
        foreach (var m in Meetings(series))
        {
            foreach (var (where, file) in new[] { ("verslag", "verslag.md"), ("samenvatting", "samenvatting.md"), ("notities", "notities.md") })
            {
                var p = Path.Combine(m.Dir, file);
                if (!File.Exists(p)) continue;
                foreach (var line in File.ReadAllLines(p))
                    if (Score(line, terms) is > 0 and var sc)
                        res.Add(new ArchiveHit(m, where, null, "", Clean(line), sc));
            }
            var tp = Path.Combine(m.Dir, "transcriptie.md");
            if (!File.Exists(tp)) continue;
            var md = File.ReadAllText(tp);
            var lines = md.Replace("\r\n", "\n").Split('\n');
            double?[]? times = null;
            for (int i = 0; i < lines.Length; i++)
            {
                if (!Timing.IsSpeech(lines[i]) || Score(lines[i], terms) is not (> 0 and var sc)) continue;
                times ??= Timing.Estimate(md, LoadChunks(m.Dir));
                var (sp, text) = SplitSpeaker(lines[i]);
                res.Add(new ArchiveHit(m, "transcriptie", times[i], sp, text, sc));
            }
        }
        return res.Take(max).ToList();
    }

    /// <summary>0 als niet alle termen in de regel staan, anders het aantal keer dat ze voorkomen.</summary>
    public static int Score(string line, IReadOnlyList<string> terms, bool all = true)
    {
        var f = Fold(line);
        int score = 0, found = 0;
        foreach (var t in terms)
        {
            int n = 0;
            for (int i = f.IndexOf(t, StringComparison.Ordinal); i >= 0; i = f.IndexOf(t, i + t.Length, StringComparison.Ordinal)) n++;
            if (n > 0) found++;
            else if (all) return 0;
            score += n;
        }
        return found == 0 ? 0 : score;
    }

    static string Clean(string line) => Regex.Replace(line.Trim(), @"^(#+|[-*]|\d+\.)\s+|\*\*", "").Trim();

    // ------------------------------------------------------------------ vraag over meerdere vergaderingen
    static readonly HashSet<string> Stop = new(
        ("de het een en van in op te dat die is was zijn er aan met voor niet ook als maar om dan bij nog wat wie hoe " +
         "waar wanneer welke welk waarom we wij ik je jij u hij zij ze ons onze mijn hebben heeft had hadden werd worden " +
         "wordt over tot uit door naar zo al of dit deze daar hier vorig vorige laatste keer vergadering vergaderingen " +
         "besproken gezegd the and what who when how did does about").Split(' '));

    public record Answer(string Text, Dictionary<string, ArchiveMeeting> Labels, int Meetings, string Writer);

    /// <summary>Opdracht voor de AI: vraag, regels en per vergadering het verslag (of de samenvatting) en de relevante regels.</summary>
    public static (string Prompt, Dictionary<string, ArchiveMeeting> Labels) AskPrompt(string question, string? series, int budget) =>
        Build(question, series, budget, out _, out _);

    static (string Prompt, Dictionary<string, ArchiveMeeting> Labels) Build(string question, string? series, int budget, out int docs, out int passages)
    {
        docs = passages = 0;
        var words = Terms(question).Where(t => t.Length >= 3 && !Stop.Contains(t)).ToList();
        var scored = new List<(ArchiveMeeting M, string Doc, string DocName, List<(int Score, string Line)> Lines, int Score)>();
        foreach (var m in Meetings(series))
        {
            string doc = "", docName = "";
            foreach (var k in new[] { "verslag", "samenvatting" })
            {
                var p = Path.Combine(m.Dir, k + ".md");
                if (!File.Exists(p)) continue;
                doc = File.ReadAllText(p).Trim();
                docName = k;
                break;
            }
            var lines = new List<(int, string)>();
            var tp = Path.Combine(m.Dir, "transcriptie.md");
            if (words.Count > 0 && File.Exists(tp))
            {
                var md = File.ReadAllText(tp);
                var ls = md.Replace("\r\n", "\n").Split('\n');
                double?[]? times = null;
                for (int i = 0; i < ls.Length; i++)
                {
                    if (!Timing.IsSpeech(ls[i]) || Score(ls[i], words, all: false) is not (> 0 and var sc)) continue;
                    times ??= Timing.Estimate(md, LoadChunks(m.Dir));
                    lines.Add((sc, (times[i] is double t ? $"[{Util.FmtT(t)}] " : "") + ls[i].Trim()));
                }
            }
            if (doc == "" && lines.Count == 0) continue;
            var score = (words.Count > 0 ? Score(doc, words, all: false) * 3 : 0) + lines.Sum(l => l.Item1);
            scored.Add((m, doc, docName, lines, score));
        }
        // eerst de vergaderingen waar de vraag over gaat, daarna de recentste
        var order = scored.OrderByDescending(x => x.Score > 0).ThenByDescending(x => x.Score > 0 ? x.Score : 0)
                          .ThenByDescending(x => x.M.Created).ToList();
        var labels = new Dictionary<string, ArchiveMeeting>();
        var src = new StringBuilder();
        foreach (var x in order)
        {
            var label = "M" + (labels.Count + 1);
            var part = new StringBuilder($"=== [{label}] {x.M.Title} ({x.M.Created:dd-MM-yyyy}){(x.M.Series != "" ? ", reeks " + x.M.Series : "")} ===\n");
            if (x.Doc != "") part.Append($"--- {x.DocName} ---\n{x.Doc}\n");
            if (x.Lines.Count > 0)
            {
                part.Append("--- regels uit de transcriptie waarin de vraag aan bod komt ---\n");
                foreach (var l in x.Lines.OrderByDescending(l => l.Score).Take(30).OrderBy(l => l.Line, StringComparer.Ordinal))
                    part.Append(l.Line).Append('\n');
            }
            if (src.Length + part.Length > budget)
            {
                if (labels.Count > 0) break;
                part.Length = Math.Max(0, budget - 200);
            }
            labels[label] = x.M;
            src.Append(part).Append('\n');
            if (x.Doc != "") docs++;
            passages += Math.Min(30, x.Lines.Count);
        }
        var scope = series is null ? "alle vergaderingen" : series == "" ? "de vergaderingen zonder reeks" : $"de vergaderreeks \"{series}\"";
        var prompt = $"""
            Je beantwoordt een vraag over eerdere vergaderingen, uitsluitend op basis van de bronnen hieronder ({scope}; per
            vergadering het verslag of de samenvatting, en de regels uit de automatische transcriptie waarin de vraag aan bod komt,
            met hun tijdstip in de opname).

            Vraag: {question.Trim()}

            Regels:
            - Antwoord kort en concreet (hoogstens 10 bullets of 2 alinea's). Geen inleiding.
            - Vermeld bij elke bewering de bron tussen vierkante haken: [M3] voor een vergadering, of [M3 12:34] voor een
              moment in de transcriptie. Gebruik alleen de labels die hieronder staan.
            - Noem bij beslissingen en afspraken de datum van de vergadering. Is iets later gewijzigd, zeg dat dan.
            - Staat het antwoord niet in de bronnen, zeg dat dan eerlijk; verzin niets. Sprekernamen en woorden in de
              transcriptie kunnen fout zijn.
            - {Language.WriteRule()}

            {src.ToString().TrimEnd()}
            """;
        return (prompt, labels);
    }

    /// <summary>Wat er verstuurd zou worden, en naar wie: om eerst aan de gebruiker te tonen (vertrouwelijke vergaderingen).</summary>
    public record AskPlan(string Question, string Prompt, Dictionary<string, ArchiveMeeting> Labels, string Writer, string WriterLabel,
                          int Docs, int Passages)
    {
        public int Chars => Prompt.Length;
    }

    public static string WriterLabel(string writer) => writer switch
    {
        "claude" => $"Claude ({Config.Str("claude_model")})",
        "openai" => $"ChatGPT ({Config.Str("openai_model")})",
        _ => $"Gemini ({Config.Str("summary_model")})",
    };

    /// <summary>
    /// De vraag voorbereiden voor <paramref name="writer"/> (gemini, claude of openai), zonder iets te versturen. Is die dienst
    /// niet beschikbaar (geen sleutel), dan een fout: er wordt nooit stilzwijgend naar een andere dienst gestuurd.
    /// </summary>
    public static AskPlan Plan(string question, string? series, string writer)
    {
        if (writer is not ("claude" or "openai")) writer = "gemini";
        if (Writer.Unavailable(writer) is string why) throw new AiException(why, setup: true);
        // Gemini kan veel meer tekst tegelijk lezen; Claude en ChatGPT krijgen minder vergaderingen mee
        var (prompt, labels) = Build(question, series, writer == "gemini" ? 1_200_000 : 500_000, out var docs, out var passages);
        return new AskPlan(question, prompt, labels, writer, WriterLabel(writer), docs, passages);
    }

    /// <summary>Vraag met de gekozen schrijver (zonder bevestiging; de app toont eerst <see cref="Plan"/>).</summary>
    public static Task<Answer> Ask(string question, string? series, CancellationToken ct = default) =>
        Ask(Plan(question, series, Config.Str("writer")), ct);

    public static async Task<Answer> Ask(AskPlan plan, CancellationToken ct = default)
    {
        var (question, prompt, labels, writer) = (plan.Question, plan.Prompt, plan.Labels, plan.Writer);
        if (labels.Count == 0) return new Answer("Er zijn nog geen vergaderingen met een transcriptie of verslag in dit bereik.", labels, 0, "");
        var fake = $"(testmodus) Antwoord op: {question.Trim()} [M1]" + (labels.Count > 1 ? " en [M2 00:05]" : "");
        string text, name = plan.WriterLabel;
        if (writer == "claude")
            text = await Claude.Write(prompt, ct, effort: "low", maxTokens: 4000, fake: fake);
        else if (writer == "openai")
            text = await ChatGpt.Write(prompt, ct, effort: "low", maxTokens: 4000, fake: fake);
        else
        {
            var (t, finish) = await Gemini.GenerateFull(Config.Str("summary_model"), new JsonArray(Gemini.Text(prompt)), temperature: 0.2,
                                                        thinking: 2048, timeoutSec: 240, maxTokens: 8000, ct: ct, fake: fake);
            text = finish == "MAX_TOKENS" ? t + Claude.Truncated : t;
        }
        if (text.Trim() == "") throw new AiException("De AI gaf een leeg antwoord. Probeer opnieuw.");
        Log.Write($"archief: vraag beantwoord door {name} met {labels.Count} vergadering(en)");
        return new Answer(text.Trim(), labels, labels.Count, name);
    }

    /// <summary>De bronnen in een antwoord ([M3], [M3 12:34], [M1, M4]), in volgorde, zonder dubbels.</summary>
    public static List<(string Label, ArchiveMeeting Meeting, double? Seconds)> Citations(string answer, IReadOnlyDictionary<string, ArchiveMeeting> labels)
    {
        var res = new List<(string, ArchiveMeeting, double?)>();
        foreach (Match b in Regex.Matches(answer, @"\[([^\[\]]{1,80})\]"))
            foreach (Match c in Regex.Matches(b.Groups[1].Value, @"\b(M\d+)(?:[ ,:@]+((?:\d+:)?\d{1,3}:\d{2}))?"))
            {
                if (!labels.TryGetValue(c.Groups[1].Value, out var m)) continue;
                double? t = c.Groups[2].Success ? Util.ParseT(c.Groups[2].Value) : null;
                if (!res.Any(r => r.Item1 == c.Groups[1].Value && r.Item3 == t)) res.Add((c.Groups[1].Value, m, t));
            }
        return res;
    }

    // ------------------------------------------------------------------ spreektijd
    /// <summary>
    /// Spreektijd per persoon, geschat: de transcriptie heeft per deel (± 3 min) een tijd; binnen een deel wordt de duur
    /// verdeeld naar het aantal woorden van elke spreker. Zonder tijden (of zonder opname) is alleen het aandeel bekend.
    /// </summary>
    public static List<SpeakTime> SpeakingTime(string md, IReadOnlyList<Chunk> chunks)
    {
        var lines = md.Replace("\r\n", "\n").Split('\n');
        double? end = chunks.Count > 0 ? chunks.Max(c => c.Start + c.Dur) : null;
        var parts = new List<(double? T, Dictionary<string, int> Words)>();
        var cur = (T: (double?)null, Words: new Dictionary<string, int>());
        parts.Add(cur);
        foreach (var line in lines)
        {
            if (Head.Match(line.Trim()) is { Success: true } h)
            {
                cur = (Util.ParseT(h.Groups[1].Value), new Dictionary<string, int>());
                parts.Add(cur);
                continue;
            }
            if (!Timing.IsSpeech(line)) continue;
            var (sp, text) = SplitSpeaker(line);
            if (sp == "") continue;
            var n = Regex.Matches(Regex.Replace(text, @"\[[^\]]*\]", ""), @"[\p{L}\p{N}]+").Count;
            if (n == 0) continue;
            cur.Words[sp] = cur.Words.GetValueOrDefault(sp) + n;
        }
        var secs = new Dictionary<string, double>();
        var words = new Dictionary<string, int>();
        bool timed = parts.Any(p => p.T != null) && (end != null || parts.Count(p => p.T != null) > 1);
        for (int i = 0; i < parts.Count; i++)
        {
            var (t, w) = parts[i];
            int total = w.Values.Sum();
            if (total == 0) continue;
            double dur = 0;
            if (timed && t is double t0)
            {
                var next = parts.Skip(i + 1).Select(p => p.T).FirstOrDefault(x => x != null) ?? end;
                dur = next is double t1 && t1 > t0 ? t1 - t0 : total / 2.5;   // laatste deel zonder opname: ± 150 woorden per minuut
            }
            foreach (var (sp, n) in w)
            {
                words[sp] = words.GetValueOrDefault(sp) + n;
                secs[sp] = secs.GetValueOrDefault(sp) + dur * n / total;
            }
        }
        double all = words.Values.Sum();
        return words.Select(kv => new SpeakTime(kv.Key, Math.Round(secs.GetValueOrDefault(kv.Key)), kv.Value, all > 0 ? kv.Value / all : 0))
                    .OrderByDescending(x => x.Words).ToList();
    }

    // ------------------------------------------------------------------ bewaartermijn van de opnames
    /// <summary>Na hoeveel dagen de audio van een afgewerkte vergadering weg mag (0 = altijd bewaren): per reeks, of globaal.</summary>
    public static int RetentionDays(string series)
    {
        if (series != "" && Series.Exists(series))
            return Series.Get(series)["audio_dagen"] is JsonValue v && v.TryGetValue<int>(out var d) ? Math.Max(0, d) : 0;
        // een verwijderde (of onbekende) reeks: nooit de algemene termijn toepassen, de opnames blijven
        if (series != "") return 0;
        return Math.Max(0, Config.Int("audio_days"));
    }

    /// <summary>De reeksnaam in info.json van alle vergaderingen van die reeks aanpassen. Geeft het aantal.</summary>
    /// <returns>aantal aangepaste vergaderingen, en de mappen die niet aangepast konden worden (opnieuw proberen kan: idempotent)</returns>
    public static (int Done, List<string> Failed) RenameSeries(string old, string name)
    {
        // eerst de vergaderingen in het geheugen (ook een die op de achtergrond nog een verslag schrijft), dan de bestanden
        Meeting.RenameSeriesInMemory(old, name);
        int n = 0;
        var failed = new List<string>();
        if (!Directory.Exists(Config.DataDir)) return (0, failed);
        foreach (var d in Directory.GetDirectories(Config.DataDir))
        {
            var p = Path.Combine(d, "info.json");
            try
            {
                if (!File.Exists(p) || JsonNode.Parse(File.ReadAllText(p)) is not JsonObject info || info["reeks"]?.ToString() != old) continue;
                info["reeks"] = name;
                Util.WriteAtomic(p, Util.Json(info));
                n++;
            }
            catch (Exception e) { Log.Write($"reeks hernoemen: {Path.GetFileName(d)} niet aangepast: {e.Message}"); failed.Add(d); }
        }
        Log.Write($"reeks \"{old}\" hernoemd naar \"{name}\" in {n} vergadering(en)" + (failed.Count > 0 ? $", {failed.Count} niet aangepast" : ""));
        return (n, failed);
    }

    /// <summary>Geeft false als de termijn niet bewaard kon worden (dan niets verwijderen).</summary>
    public static bool SetRetentionDays(string series, int days) =>
        series != "" ? Series.Set(series, "audio_dagen", JsonValue.Create(Math.Max(0, days))) : Config.Set("audio_days", Math.Max(0, days));

    static IEnumerable<string> AudioFiles(string dir)
    {
        var w = Path.Combine(dir, "opname.wav");
        if (File.Exists(w)) yield return w;
        var sd = Path.Combine(dir, "stukken");
        if (Directory.Exists(sd))
            foreach (var f in Directory.GetFiles(sd).Where(f => f.EndsWith(".wav", StringComparison.OrdinalIgnoreCase) ||
                                                                f.EndsWith(".wav.tmp", StringComparison.OrdinalIgnoreCase)))
                yield return f;
    }

    /// <summary>
    /// Opnames die volgens de bewaartermijn weg mogen: alleen van afgewerkte vergaderingen (transcriptie én verslag of
    /// samenvatting), nooit van een vergadering die nog loopt of open is (<paramref name="skipDir"/>).
    /// </summary>
    public static List<ExpiredAudio> Expired(DateTime now, string? skipDir = null)
    {
        var res = new List<ExpiredAudio>();
        if (!Directory.Exists(Config.DataDir)) return res;
        foreach (var d in Directory.GetDirectories(Config.DataDir))
        {
            try
            {
                if (skipDir != null && Path.GetFullPath(d).TrimEnd('\\') == Path.GetFullPath(skipDir).TrimEnd('\\')) continue;
                if (Read(d) is not { } m) continue;
                var days = RetentionDays(m.Series);
                if (days <= 0 || m.Created > now.AddDays(-days)) continue;
                var info = JsonNode.Parse(File.ReadAllText(Path.Combine(d, "info.json")));
                if (info?["status"]?.ToString() == "opname") continue;
                if (!File.Exists(Path.Combine(d, "transcriptie.md"))) continue;
                // onvolledige transcriptie (afgekapt, mislukt of alleen live-tekst): de audio is nog nodig om opnieuw te transcriberen
                if (IsIncomplete(File.ReadAllText(Path.Combine(d, "transcriptie.md")))) continue;
                if (!File.Exists(Path.Combine(d, "verslag.md")) && !File.Exists(Path.Combine(d, "samenvatting.md"))) continue;
                var files = AudioFiles(d).ToList();
                if (files.Count == 0) continue;
                res.Add(new ExpiredAudio(d, m.Title, m.Created, files.Sum(f => new FileInfo(f).Length)));
            }
            catch { /* map overslaan */ }
        }
        return res.OrderBy(x => x.Created).ToList();
    }

    /// <summary>Staat er in de transcriptie dat ze onvolledig is (zie Meeting.FinalTranscript)?</summary>
    public static bool IsIncomplete(string md) =>
        md.Contains(Meeting.IncompleteMark) || md.Contains("[ontbreekt:") || md.Contains("*(afgekapt)*") || md.Contains("*(live-tekst)*") ||
        Regex.IsMatch(md, @"(?m)^>.*live-tekst");

    /// <summary>
    /// De audio van <see cref="Expired"/> verwijderen (naar de prullenbak); transcriptie, verslag, notities, acties en de
    /// metagegevens van de stukken blijven. info.json krijgt "audio_verwijderd".
    /// </summary>
    public static (int Meetings, long Bytes) DeleteExpired(DateTime now, string? skipDir = null)
    {
        int n = 0;
        long bytes = 0;
        foreach (var x in Expired(now, skipDir))
        {
            try
            {
                foreach (var f in AudioFiles(x.Dir).ToList()) DeleteFile(f);
                var p = Path.Combine(x.Dir, "info.json");
                var info = JsonNode.Parse(File.ReadAllText(p)) as JsonObject ?? new JsonObject();
                info["audio_verwijderd"] = now.ToString("s");
                Util.WriteAtomic(p, Util.Json(info));
                n++;
                bytes += x.Bytes;
                Log.Write($"bewaartermijn: opname verwijderd van {Path.GetFileName(x.Dir)} ({x.Bytes / 1_000_000.0:0.0} MB)");
            }
            catch (Exception e) { Log.Write($"bewaartermijn: {Path.GetFileName(x.Dir)} niet gelukt: {e.Message}"); }
        }
        return (n, bytes);
    }

    static void DeleteFile(string f)
    {
        // naar de prullenbak, zodat een te korte termijn nog terug te draaien is; in tests gewoon weg
        if (Keys.ProcessOnly || !OperatingSystem.IsWindows()) File.Delete(f);
        else Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(f, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                                                                 Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
    }
}
