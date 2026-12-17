using System.Text;

namespace Notulist;

/// <summary>Eén antwoord van de assistent.</summary>
/// <param name="Seconds">positie in de opname toen de vraag gesteld werd</param>
/// <param name="Question">eigen vraag van de gebruiker, of "" (automatisch)</param>
public record Suggestion(DateTime At, double Seconds, string Question, string Text);

/// <summary>
/// AI-assistent tijdens de vergadering (met een Anthropic- of OpenAI-sleutel): Claude of ChatGPT leest de live-transcriptie tot nu toe,
/// met agenda, notities en eerdere suggesties, en doet suggesties over het laatste gespreksonderwerp.
/// </summary>
public static class Assistant
{
    public static bool Available => Keys.Anthropic is not null || Keys.OpenAI is not null;

    /// <summary>
    /// Het model dat echt gebruikt wordt: assistant_model, of het standaardmodel van de andere dienst als er voor de
    /// gekozen dienst geen sleutel is (bv. alleen een OpenAI-sleutel en een Claude-model gekozen).
    /// </summary>
    public static string Model
    {
        get
        {
            var m = Config.Str("assistant_model");
            bool gpt = ChatGpt.IsModel(m);
            if (gpt && Keys.OpenAI is null && Keys.Anthropic is not null) return DefaultClaude;
            if (!gpt && Keys.Anthropic is null && Keys.OpenAI is not null) return DefaultOpenAI;
            return m;
        }
    }

    public const string DefaultClaude = "claude-sonnet-5-5", DefaultOpenAI = "gpt-6.2-sol";

    /// <summary>"Claude" of "ChatGPT", naargelang het model.</summary>
    public static string Vendor => ChatGpt.IsModel(Model) ? "ChatGPT" : "Claude";

    /// <summary>Waar de transcriptie naartoe gaat.</summary>
    public static string Company => ChatGpt.IsModel(Model) ? "OpenAI" : "Anthropic";

    /// <summary>Zoveel tekens transcriptie gaan mee (het begin valt weg bij een heel lange vergadering).</summary>
    public const int MaxTranscript = 120_000;

    /// <summary>De live-transcriptie met tijden en agendapunten, of "" als er nog geen tekst is.</summary>
    public static string Transcript(IEnumerable<Chunk> chunks, IEnumerable<AgendaMark> marks, int max = MaxTranscript)
    {
        var lines = new List<string>();
        var ms = marks.OrderBy(m => m.Seconds).ToList();
        int mi = 0;
        foreach (var c in chunks.Where(c => c.Text.Trim() != "").OrderBy(c => c.Start))
        {
            while (mi < ms.Count && ms[mi].Seconds <= c.Start + c.Dur / 2)
                lines.Add($"--- Agendapunt: {ms[mi++].Item} [{Util.FmtT(ms[mi - 1].Seconds)}] ---");
            lines.Add($"[{Util.FmtT(c.Start)}] {c.Text.Trim()}");
        }
        if (!lines.Any(l => l.StartsWith('['))) return "";
        while (mi < ms.Count) lines.Add($"--- Agendapunt: {ms[mi].Item} [{Util.FmtT(ms[mi++].Seconds)}] ---");
        var sb = new StringBuilder();
        for (int i = lines.Count - 1; i >= 0; i--)
        {
            if (sb.Length + lines[i].Length + 1 > max)
            {
                sb.Insert(0, "(… het begin van de vergadering is weggelaten …)\n");
                break;
            }
            sb.Insert(0, lines[i] + "\n");
        }
        return sb.ToString().TrimEnd();
    }

    public static string Prompt(Meeting m, string transcript, IReadOnlyList<Suggestion> previous, string question)
    {
        var agenda = m.Docs.GetValueOrDefault("agenda", "").Trim();
        var people = Util.Names(m.Participants);
        var glossary = Util.Names(m.Glossary);
        var notes = m.Notes.Trim();
        var carried = Prompts.Carried(m);
        var prev = previous.TakeLast(4).Select(s =>
            $"[{Util.FmtT(s.Seconds)}]{(s.Question != "" ? " (vraag: " + s.Question + ")" : "")}\n{s.Text.Trim()}").ToList();
        var task = question.Trim() != ""
            ? $"""
               De gebruiker vraagt je nu: "{question.Trim()}"
               Beantwoord die vraag kort en concreet, vanuit wat er tot nu toe gezegd is (vooral het laatste onderwerp). Begin met
               "**Onderwerp:** <het laatste gespreksonderwerp in een paar woorden>" en geef dan je antwoord in hoogstens 6 bullets.
               """
            : """
              Bepaal wat het LAATSTE gespreksonderwerp is (waar het gesprek nu over gaat, meestal de laatste minuten) en help de
              gebruiker, die deelneemt aan de vergadering, om er nu iets mee te doen. Geef in hoogstens 5 korte bullets wat het
              meest helpt, bijvoorbeeld:
              - een vraag die nog niet gesteld is maar wel gesteld zou moeten worden;
              - een punt, risico, voorwaarde of alternatief dat over het hoofd gezien wordt;
              - iets wat onduidelijk blijft en best nu afgesproken wordt (wie, wat, tegen wanneer, budget);
              - een tegenspraak met iets wat eerder gezegd werd, met de agenda, de notities of een openstaande actie;
              - een korte samenvatting om het punt af te ronden, als het gesprek rond de pot draait.
              Antwoord in deze vorm:
              **Onderwerp:** <het laatste gespreksonderwerp in een paar woorden>
              - <suggestie>
              Herhaal geen suggesties die je al eerder gaf, tenzij ze nog altijd niet opgevolgd zijn (zeg dat dan). Heb je niets
              nuttigs toe te voegen, schrijf dan alleen de regel met het onderwerp en "- Geen nieuwe suggesties."
              """;
        return $"""
            Je bent een discrete assistent die live meeleest tijdens een vergadering. Hieronder staat de transcriptie tot nu toe
            (automatisch, per fragment van 15 à 30 seconden; sprekernamen en woorden kunnen fout zijn), met de agenda, de eigen
            notities van de gebruiker en je eerdere suggesties.

            {task}

            Regels:
            - Kort en direct bruikbaar: de gebruiker leest dit tijdens het gesprek. Geen inleiding, geen afsluiting.
            - Baseer je op wat er gezegd is en op de documenten; verzin geen feiten. Algemene kennis mag je gebruiken om een vraag
              of risico aan te reiken, maar zeg dan niet dat het besproken werd.
            - {Language.WriteRule()}

            Titel: {m.Title}
            Datum: {m.Created:dd-MM-yyyy}
            Aanwezig: {(people.Count > 0 ? string.Join(", ", people) : "(niet opgegeven)")}
            {(m.OwnName != "" ? $"De gebruiker is {m.OwnName}.\n" : "")}{(glossary.Count > 0 ? "Woordenlijst: " + string.Join(", ", glossary) + "\n" : "")}
            === AGENDA ===
            {(agenda != "" ? agenda : "(geen agenda)")}

            {carried}=== EIGEN NOTITIES ===
            {(notes != "" ? notes : "(geen)")}

            === JE EERDERE SUGGESTIES ===
            {(prev.Count > 0 ? string.Join("\n\n", prev) : "(nog geen)")}

            === TRANSCRIPTIE TOT NU TOE ===
            {transcript}
            """;
    }

    public static Task<string> Ask(Meeting m, string transcript, IReadOnlyList<Suggestion> previous, string question,
                                   Action<string>? onText, CancellationToken ct) =>
        Write(Prompt(m, transcript, previous, question), ct, onText,
                     fake: question.Trim() != ""
                         ? $"**Onderwerp:** (testmodus)\n- Antwoord op: {question.Trim()}"
                         : "**Onderwerp:** (testmodus)\n- Suggestie van de assistent (testmodus, " + Vendor + ")\n- Nog een suggestie");

    static Task<string> Write(string prompt, CancellationToken ct, Action<string>? onText, string fake) =>
        ChatGpt.IsModel(Model)
            ? ChatGpt.Write(prompt, ct, Model, "low", 4000, onText, fake)
            : Claude.Write(prompt, ct, Model, "low", 4000, onText, fake);

    /// <summary>Bewaart elk antwoord in assistent.md in de map van de vergadering.</summary>
    public static void Save(Meeting m, Suggestion s)
    {
        try
        {
            var path = Path.Combine(m.Dir, "assistent.md");
            var head = File.Exists(path) ? "" : $"# {m.Title}: suggesties van de assistent\n\n";
            File.AppendAllText(path, head + $"## {s.At:HH:mm} (opname {Util.FmtT(s.Seconds)})" +
                                     (s.Question != "" ? $": {s.Question}" : "") + "\n\n" + s.Text.Trim() + "\n\n");
        }
        catch (Exception e) { Log.Write("assistent bewaren: " + e.Message); }
    }
}
