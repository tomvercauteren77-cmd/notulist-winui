using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Notulist;

/// <summary>Opdrachten voor Gemini, Claude en ChatGPT.</summary>
public static class Prompts
{
    static string Vocab(string participants, string glossary)
    {
        var s = "";
        if (Util.Names(participants).Count > 0)
            s += "\nDeelnemers: " + string.Join(", ", Util.Names(participants)) + ".";
        if (Util.Names(glossary).Count > 0)
            s += "\nWoordenlijst: schrijf deze woorden ALTIJD precies zo (zelfde hoofdletters, geen apostrof of andere " +
                 "spelling), ook als ze klinken als een gewoon woord of een andere schrijfwijze: " +
                 string.Join(", ", Util.Names(glossary)) + ".";
        return s;
    }

    /// <summary>
    /// Tijdlijn van de kanalen (online vergadering) uit één teken per 100 ms: 'm' eigen microfoon, 's' computer,
    /// 'b' beide, '-' stil, '?' onbekend. Korte haperingen (&lt; 0,5 s) worden gladgestreken; vakken van minstens
    /// 0,5 s, aaneengesloten, in mm:ss vanaf het begin van het fragment.
    /// </summary>
    public static string ChannelTimeline(string tags, string own)
    {
        if (string.IsNullOrEmpty(tags)) return "";
        // meerderheid in een venster van 5 frames (0,5 s)
        var sm = new char[tags.Length];
        for (int i = 0; i < tags.Length; i++)
        {
            var win = tags.Substring(Math.Max(0, i - 2), Math.Min(tags.Length, i + 3) - Math.Max(0, i - 2));
            sm[i] = win.GroupBy(ch => ch).OrderByDescending(gr => gr.Count()).ThenBy(gr => gr.Key == tags[i] ? 0 : 1).First().Key;
        }
        var runs = new List<(int Start, int End, char Tag)>();
        for (int i = 0; i < sm.Length;)
        {
            int j = i;
            while (j < sm.Length && sm[j] == sm[i]) j++;
            if (j - i >= 5 && sm[i] is 'm' or 's' or 'b')
            {
                if (runs.Count > 0 && runs[^1].Tag == sm[i] && i - runs[^1].End <= 5) runs[^1] = (runs[^1].Start, j, sm[i]);
                else runs.Add((i, j, sm[i]));
            }
            i = j;
        }
        if (runs.Count == 0) return "";
        string Name(char t) => t switch
        {
            'm' => $"eigen microfoon ({own})",
            's' => "via de computer (online deelnemer)",
            _ => $"beide tegelijk ({own} en een online deelnemer)",
        };
        static string T(int f) => $"{f / 600:00}:{f / 10 % 60:00}";
        return string.Join("\n", runs.Select(r => $"[{T(r.Start)}–{T(r.End)}] {Name(r.Tag)}"));
    }

    /// <summary>Extra bij de tweede poging, als het eerste antwoord uitleg of analyse van het model zelf bevatte.</summary>
    public const string OnlyTranscript = "Geef alleen de uiteindelijke letterlijke transcriptie, één keer. Geen analyse, uitleg, inleiding of tweede weergave.";

    public static JsonArray TranscribeParts(byte[] wav, string participants, string glossary,
                                            IReadOnlyDictionary<string, byte[]> voices, string context = "", bool labels = true,
                                            string? channels = null, string ownName = "", bool onlyTranscript = false)
    {
        string task;
        var own = ownName.Trim() != "" ? ownName.Trim() : "de gebruiker";
        var timeline = labels && channels != null ? ChannelTimeline(channels, own) : "";
        if (labels)
        {
            task = Language.TranscribeIntro() +
                   "Zet bij elke sprekerwissel de naam van de spreker gevolgd door een dubbelpunt (\"Naam: ...\"). ";
            if (channels != null)
                task += $"Dit is een online vergadering. {own} spreekt via de eigen microfoon; alle anderen komen binnen via " +
                        $"de computer. Wat via de eigen microfoon komt, is ALTIJD {own}. Wat via de computer komt, is NOOIT {own}, " +
                        "maar een van de andere deelnemers. " +
                        (timeline != "" ? "De tijdlijn hieronder zegt per tijdsvak (vanaf het begin van het fragment) welk kanaal " +
                                          "geluid gaf; volg ze voor elke sprekerwissel. "
                                        : $"In dit fragment sprak niemand via de eigen microfoon: {own} komt er dus niet in voor. ") +
                        (ownName.Trim() == "" ? "Herken aan het stemvoorbeeld of de context welke deelnemer de gebruiker is. " : "");
            task += voices.Count > 0
                ? "Gebruik de stemvoorbeelden hierboven om te bepalen wie spreekt: vergelijk toonhoogte, klank en " +
                  "spreektempo. Gebruik daarnaast de context (wie wordt aangesproken, wie antwoordt). "
                : "Leid de naam af uit de context (wie wordt aangesproken, wie antwoordt, wie wat zegt te zullen doen). ";
            task += "Weet je niet wie spreekt, schrijf dan \"Onbekend:\". " +
                    "Begin elke spreekbeurt op een nieuwe regel, in de vorm Naam: tekst. Geen vet, geen opsommingstekens, geen kopjes. ";
        }
        else
        {
            task = Language.TranscribeIntro() +
                   "Geen sprekerlabels. Begin een nieuwe regel bij elke nieuwe spreker. ";
        }
        task += "Geen tijdstempels, geen commentaar; niets toevoegen, samenvatten of verbeteren. Spreken twee mensen " +
                "tegelijk, schrijf beide uit. Schrijf alleen woorden die je in het fragment echt hoort uitspreken: verzin niets, vul niets " +
                "aan vanuit de voorafgaande tekst of de woordenlijst, en herhaal geen zinnen die maar één keer gezegd worden. Stilte, " +
                "ruis, geklik, ademhaling, muziek of achtergrondgeluid zijn geen spraak. Bevat het fragment geen verstaanbare spraak, " +
                "antwoord dan met precies: [stilte]";
        if (!Language.Meeting.Code.StartsWith("nl"))
            task += "\nDe markeringen \"Onbekend:\" en \"[stilte]\" schrijf je altijd precies zo, in het Nederlands, ook in een anderstalige vergadering.";
        task += Vocab(participants, glossary);
        if (timeline != "")
            task += "\n\nTijdlijn van de kanalen in dit fragment:\n" + timeline;
        if (context != "")
            task += "\n\nVoorafgaande tekst (alleen context, NIET herhalen):\n\"…" + context + "\"";
        var parts = new JsonArray();
        if (voices.Count > 0)
        {
            parts.Add(Gemini.Text("Hieronder eerst korte stemvoorbeelden van de deelnemers, daarna het fragment."));
            foreach (var (name, v) in voices)
            {
                parts.Add(Gemini.Text($"Stemvoorbeeld van {name}:"));
                parts.Add(Gemini.Audio(v));
            }
        }
        parts.Add(Gemini.Text(onlyTranscript ? task + "\n\n" + OnlyTranscript : task));
        parts.Add(Gemini.Text("FRAGMENT:"));
        parts.Add(Gemini.Audio(wav));
        return parts;
    }

    /// <summary>Wat een actiepunt is (verslag, samenvatting en het uithalen van de acties gebruiken dezelfde regel).</summary>
    public const string ActionRule =
        "Een actiepunt is alleen een concrete opdracht of toezegging die in de vergadering echt uitgesproken werd: iemand " +
        "neemt iets op zich of krijgt iets toegewezen (\"ik stuur het document door\", \"Jan vraagt een offerte tegen vrijdag\"). " +
        "Maak geen actiepunt van een idee, wens, vraag, algemene vaststelling, uitleg, \"we zouden eens moeten\", of van " +
        "wat in een voorgelezen tekst, presentatie of afgespeeld fragment staat. Twijfel je, dan is het geen actiepunt. " +
        "Werd er niets concreets afgesproken, schrijf dan \"Geen actiepunten afgesproken.\" en verzin er geen.";

    /// <summary>Instelling "actiepunten alleen bij een concrete afspraak" (standaard uit).</summary>
    public static bool StrictActions => Config.Bool("actions_strict");
    static string SummaryActionRule => StrictActions
        ? "Neem alle concrete toezeggingen op, ook kleine. " + ActionRule
        : "Neem ALLE toezeggingen op, ook kleine.";
    static string ReportActionRule => StrictActions
        ? "\n- " + ActionRule + " Zijn er geen, laat dan de tabel weg en schrijf onder \"### Actielijst\" alleen die zin."
        : "";

    static string CommonRules => $"""
        Regels:
        - Gebruik alleen informatie uit de transcriptie, de notities en de bijgevoegde documenten; verzin niets. Twijfel je, zet er "(?)" achter.
        - Sprekerlabels in de transcriptie kunnen fout zijn. Leid af wie een taak krijgt uit wat er gezegd wordt ("Sofie, kun jij…",
          de samenvatting door de voorzitter) en uit de notities.
        - De eigen notities van de gebruiker zijn betrouwbaar: neem elk punt eruit op en gebruik ze om namen, beslissingen en
          actiepunten te controleren. Staat een notitie in tegenspraak met de transcriptie, vermeld dan beide.
        - Wees volledig in de details: getallen, bedragen, data, tijdstippen, plaatsen/zalen, inzet, voorwaarden.
        - Gebruik de juiste schrijfwijze van namen en vakjargon. {Language.WriteRule()}
        """;

    static string Header(Meeting m)
    {
        var s = $"Titel: {m.Title}\nDatum: {m.Created:dd-MM-yyyy}\n" +
                $"Aanwezig: {(Util.Names(m.Participants) is { Count: > 0 } p ? string.Join(", ", p) : "(niet opgegeven)")}\n";
        if (m.Absent.Count > 0)
            s += $"Verontschuldigd / afwezig: {string.Join(", ", m.Absent)}\n";
        if (Util.Names(m.Glossary).Count > 0)
            s += $"Woordenlijst: {string.Join(", ", Util.Names(m.Glossary))}\n";
        var marks = m.AgendaMarks;
        if (marks.Count > 0)
            s += "Tijdlijn van de agendapunten (door de gebruiker aangeduid tijdens de vergadering; tijd = positie in de " +
                 "opname):\n" + string.Join("\n", marks.Select(x => $"  [{Util.FmtT(x.Seconds)}] {x.Item}")) + "\n";
        return s;
    }

    static string Notes(Meeting m) => m.Notes.Trim() is { Length: > 0 } n ? n : "(geen)";

    /// <summary>Open acties uit de vorige vergadering van de reeks, of "".</summary>
    public static string Carried(Meeting m)
    {
        var open = m.GetActions().Where(x => x.Overgenomen && x.Soort == "actie").ToList();
        if (open.Count == 0) return "";
        return "=== OPENSTAANDE ACTIES VAN VORIGE KEER ===\n" + string.Join("\n", open.Select(a =>
            $"- {(a.Wie != "" ? a.Wie : "(niemand)")}: {a.Wat}{(a.Tegen != "" ? " (tegen " + a.Tegen + ")" : "")}" +
            $"{(a.Sinds != "" ? " [sinds " + a.Sinds + "]" : "")} [{a.Status}]")) + "\n\n";
    }

    public static string Summary(Meeting m, string transcript) => $"""
        Hieronder staan de transcriptie van een vergadering en de eigen notities van de gebruiker.
        Schrijf een SAMENVATTING in markdown met precies deze onderdelen:

        ### Kernpunten
        3 tot 6 bullets.
        ### Besproken onderwerpen
        Per onderwerp een vet kopje met de feiten in bullets.
        ### Beslissingen
        ### Actiepunten
        Eén regel per actiepunt: "- **Naam**: wat, tegen wanneer". {SummaryActionRule}
        Werd een openstaande actie van vorige keer besproken, vermeld dan kort de stand van zaken.
        ### Open vragen
        Alleen als er iets openstaat.

        {CommonRules}

        {Header(m)}
        {Carried(m)}=== EIGEN NOTITIES ===
        {Notes(m)}

        === TRANSCRIPTIE ===
        {transcript}

        """;

    /// <summary>Agenda voor de AI: het document, en als de notulist punten anders ingedeeld heeft die indeling erboven.</summary>
    public static string AgendaText(Meeting m)
    {
        var agenda = m.Doc("agenda").Trim();
        if (agenda == "" || Parse.OutlineFor(agenda, m.Doc("agenda_niveaus")) is not { } own) return agenda;
        return "Indeling van de agendapunten door de notulist (volg deze; een ingesprongen punt is een onderdeel van het " +
               "hoofdpunt erboven):\n" + Parse.AgendaOutline(own) + "\n\nAgendadocument:\n" + agenda;
    }

    public static string Report(Meeting m, string transcript)
    {
        var agenda = Prompts.AgendaText(m);
        var prev = m.Doc("vorig_verslag").Trim();
        var template = m.Doc("sjabloon").Trim();
        var carried = Carried(m);
        var outlined = agenda.StartsWith("Indeling van de agendapunten door de notulist");
        var structure = agenda != ""
            ? "Volg de AGENDA: elk " + (outlined ? "hoofdpunt van de indeling door de notulist" : "agendapunt") +
              " wordt een kop \"### <nummer>. <titel>\" in dezelfde volgorde en met dezelfde titels" +
              (outlined ? "; een ingesprongen punt is een onderdeel daarvan en krijgt een vetgedrukte tussentitel onder dat hoofdpunt, geen eigen kop. " : ". ") +
              "Per punt: wat besproken werd, eventuele **Beslissing:** en **Actie:** (wie, wat, tegen wanneer). " +
              "Werd een agendapunt niet besproken, schrijf dan \"Niet besproken.\" Wat buiten de agenda besproken werd, " +
              "komt onder een punt \"Varia\"."
            : "Er is geen agenda: maak zelf een logische indeling in genummerde punten (\"### 1. …\") volgens de volgorde " +
              "van de vergadering.";
        var style = prev != ""
            ? "Gebruik het VORIG VERSLAG als voorbeeld voor opbouw, vaste onderdelen, toon en schrijfstijl (bv. derde " +
              "persoon, verleden tijd). Neem een onderdeel \"Opvolging vorig verslag\" op (als eerste punt, of onder het " +
              "agendapunt dat daarover gaat): geef voor ELK actiepunt uit het vorige verslag de status volgens deze " +
              "vergadering: afgerond / lopend / niet besproken, met een korte toelichting."
            : "Er is geen vorig verslag: gebruik een zakelijke notulenstijl (derde persoon, verleden tijd).";
        if (template != "")
            style = "Volg het SJABLOON voor de opbouw, de vaste onderdelen, de koppen en de toon; het sjabloon gaat voor op " +
                    "het vorig verslag." + (prev != "" ? " Gebruik het VORIG VERSLAG voor een onderdeel \"Opvolging vorig " +
                    "verslag\": geef voor ELK actiepunt uit het vorige verslag de status volgens deze vergadering: afgerond / " +
                    "lopend / niet besproken, met een korte toelichting." : "");
        if (carried != "")
            style += " Neem in de opvolging ook ELKE actie uit OPENSTAANDE ACTIES VAN VORIGE KEER op, met haar status " +
                     "(afgerond / lopend / niet besproken) en een korte toelichting.";
        return $"""
            Je schrijft het VERSLAG (de notulen) van deze vergadering, klaar om rond te sturen. Markdown.

            Opbouw:
            - Begin met "# Verslag: <titel>", de datum, "**Aanwezig:**" en (als er zijn) "**Verontschuldigd:**".
            - Is er een tijdlijn van de agendapunten, gebruik die om de transcriptie aan de juiste agendapunten toe te wijzen.
            - {structure}
            - {style}
            - Eindig met "### Actielijst" als tabel met kolommen | Wie | Wat | Tegen wanneer |, met ALLE actiepunten, en indien
              besproken de datum van de volgende vergadering.{ReportActionRule}

            {CommonRules}

            {Header(m)}
            === AGENDA ===
            {(agenda != "" ? agenda : "(geen agenda opgeladen)")}

            === VORIG VERSLAG ===
            {(prev != "" ? prev : "(geen vorig verslag opgeladen)")}

            {(template != "" ? "=== SJABLOON ===\n" + template + "\n\n" : "")}{carried}=== EIGEN NOTITIES ===
            {Notes(m)}

            === TRANSCRIPTIE ===
            {transcript}

            """;
    }
}

/// <summary>Deelnemers en agendapunten uit de opgeladen documenten halen.</summary>
public static class Parse
{
    static readonly Regex NameSplit = new(@"\s*(?:,|;|/|\ben\b|&|\n)\s*", RegexOptions.IgnoreCase);

    static string CleanName(string s)
    {
        s = Regex.Replace(s, @"\([^)]*\)", "");
        s = Regex.Replace(s, "[*_`]", "").Trim(' ', '.', ':', '-', '–', '\t');
        return s.Length is > 1 and <= 40 && !Regex.IsMatch(s, @"\d") ? s : "";
    }

    public static (List<string> Present, List<string> Absent) Attendees(string text)
    {
        List<string> present = [], absent = [];
        foreach (var line in text.Split('\n'))
        {
            var m = Regex.Match(line, @"\b(aanwezig(?:en)?|present|deelnemers)\b\s*[:：]\s*(.+)", RegexOptions.IgnoreCase);
            var target = present;
            if (!m.Success || Regex.IsMatch(line[..Math.Min(line.Length, m.Index + 1)], @"\b(afwezig|niet aanwezig)", RegexOptions.IgnoreCase))
            {
                m = Regex.Match(line, @"\b(verontschuldigd|afwezig(?:en)?|niet aanwezig|excused)\b\s*[:：]\s*(.+)", RegexOptions.IgnoreCase);
                target = absent;
            }
            if (!m.Success) continue;
            foreach (var raw in NameSplit.Split(m.Groups[2].Value))
            {
                var n = CleanName(raw);
                if (n != "" && !present.Contains(n) && !absent.Contains(n)) target.Add(n);
            }
        }
        return (present, absent);
    }

    /// <summary>Terugval met Gemini Flash als er geen 'Aanwezig:'-regel is.</summary>
    public static async Task<(List<string>, List<string>)> AttendeesAi(string text)
    {
        var outp = await Gemini.Generate(Config.Str("live_model"), new JsonArray(Gemini.Text(
            "Geef uit dit vergaderverslag de namen van de aanwezigen en van de verontschuldigden/afwezigen, als JSON " +
            "{\"aanwezig\": [...], \"afwezig\": [...]}. Alleen voornaam + eventuele familienaam, geen functies. Niets anders.\n\n" +
            (text.Length > 20000 ? text[..20000] : text))), thinking: 0, timeoutSec: 60, maxTokens: 1024);
        var m = Regex.Match(outp, @"\{.*\}", RegexOptions.Singleline);
        if (!m.Success) return ([], []);
        try
        {
            var d = JsonNode.Parse(m.Value)!;
            List<string> Clean(JsonNode? a) => (a as JsonArray ?? [])
                .Select(x => CleanName(x?.ToString() ?? "")).Where(x => x != "").ToList();
            return (Clean(d["aanwezig"]), Clean(d["afwezig"]));
        }
        catch { return ([], []); }
    }

    /// <summary>
    /// Kopje voor een agendapunt onderaan de notities: "## punt", of voor een subpunt "### subpunt" onder "## hoofdpunt".
    /// Staat het kopje er al (een subpunt: in het laatste stuk van zijn hoofdpunt), dan null. Hetzelfde subpunt onder een
    /// ander hoofdpunt krijgt wel een eigen kopje.
    /// </summary>
    public static string? NotesWithAgendaHeading(string notes, AgendaItem a)
    {
        var lines = notes.Split('\n').Select(l => l.Trim()).ToList();
        string add;
        if (a.Level == 0)
        {
            if (lines.Contains("## " + a.Text)) return null;
            add = "## " + a.Text;
        }
        else
        {
            var p = lines.LastIndexOf("## " + a.Parent);
            var end = p < 0 ? -1 : lines.FindIndex(p + 1, l => l.StartsWith("## "));
            if (p >= 0 && lines.Skip(p + 1).Take((end < 0 ? lines.Count : end) - p - 1).Contains("### " + a.Text)) return null;
            // het hoofdpunt is het laatste kopje: subpunt eronder; anders eerst het hoofdpunt opnieuw (notities in tijdsvolgorde)
            add = p >= 0 && end < 0 ? "### " + a.Text : "## " + a.Parent + "\n\n### " + a.Text;
        }
        var sep = notes.Trim() == "" ? "" : notes.EndsWith('\n') ? "\n" : "\n\n";
        return (notes.Trim() == "" ? "" : notes) + sep + add + "\n";
    }

    /// <summary>Alleen de hoofdpunten van de agenda.</summary>
    public static List<string> Agenda(string text) => AgendaItems(text).Where(i => i.Level == 0).Select(i => i.Text).ToList();

    /// <summary>
    /// Agendapunten op twee niveaus. Hoofdpunt: "## kop", "- punt", "1. punt". Subpunt: "### kop", een ingesprongen
    /// "  - punt", "3.1 punt", of een opsommingsteken (•, ◦, o) onder genummerde punten (zoals in een Word-agenda met
    /// "3. Project" en daaronder "• Stand van zaken"). Regels met "&gt;" (achtergrond uit een presentatie) tellen niet.
    /// </summary>
    public static List<AgendaItem> AgendaItems(string text)
    {
        var all = text.Replace("\r", "").Split('\n').Select(l => l.Replace("\t", "    ")).ToList();
        // Staat er een regel "Agenda" (of Dagorde, Agendapunten, Programma; ook als kop), dan begint de agenda daarna;
        // wat erboven staat (inleiding, vorige lijstjes) telt niet, tenzij er na die regel niets gevonden wordt.
        var start = all.FindIndex(IsAgendaContainer);
        var scope = start >= 0 ? all.Skip(start + 1).ToList() : new();
        // is die titel een kop ("## Agenda"), dan stopt de agenda bij de volgende kop van hetzelfde of een hoger niveau
        static int HeadLevel(string l) => Regex.Match(l.Trim(), @"^(#{1,4})\s") is { Success: true } m ? m.Groups[1].Length : 0;
        if (start >= 0 && HeadLevel(all[start]) is int h and > 0)
        {
            // volgt meteen een kop van hetzelfde niveau ("## Agenda", "## Opening"), dan zijn dat de punten en stopt de
            // agenda pas bij een hoger niveau
            var firstText = scope.FindIndex(l => l.Trim() != "");
            var sameLevelItems = firstText >= 0 && HeadLevel(scope[firstText]) == h;
            var end = scope.FindIndex(l => HeadLevel(l) is int lv and > 0 && (sameLevelItems ? lv < h : lv <= h));
            if (end >= 0) scope = scope.Take(end).ToList();
        }
        if (start >= 0)
        {
            // de eerste kop na de titel bepaalt het hoofdniveau; een kop van een hoger niveau ("## Bijlagen") sluit de agenda af
            var heads = scope.Select(HeadLevel).Where(lv => lv > 0).ToList();
            if (heads.Count > 0 && scope.FindIndex(l => HeadLevel(l) is int lv and > 0 && lv < heads[0]) is int cut and >= 0)
                scope = scope.Take(cut).ToList();
        }
        // losse regels (zonder nummer of opsommingsteken); "Aanwezig:" e.d. en de regels eronder tot een lege regel tellen niet
        IEnumerable<(int, string)> Loose(IEnumerable<string> ls)
        {
            bool skip = false;
            foreach (var raw in ls)
            {
                var l = raw.Trim();
                if (l == "") { skip = false; continue; }
                if (NamesLabel.IsMatch(l)) { skip = NamesHeader.IsMatch(l); continue; }
                if (skip || l.StartsWith('>') || IsAgendaContainer(l) || Regex.IsMatch(l, @"^(Dia \d+\b|Agendapunten:)")   // achtergrond van een presentatie
                    || Regex.IsMatch(l, @"\d{1,2}[-/.]\d{1,2}[-/.]\d{2,4}") || l.Length >= 120) continue;
                yield return (0, l);
            }
        }
        static bool Structured(string l) =>
            AgendaHead.IsMatch(l) || l.StartsWith('|') || l.StartsWith('>') || NamesLabel.IsMatch(l)
            || Regex.IsMatch(l, @"^(\d+(?:\.\d+)*[.)]?\s|[-*•◦▪‣·o]\s)");
        var found = new List<(int Level, string Text)>();
        if (start >= 0)
        {
            // staan er direct na "Agenda" losse regels (Opening, Budget, Varia), dan is dat blok de agenda, ook als er
            // verderop nog koppen of lijsten volgen (bijlagen, aanwezigen)
            // (alleen als daarna een nieuw onderdeel begint, een kop of "Bijlagen:"; volgt er een lijst, dan waren die regels
            // een inleiding zoals "Vergadering van 4 december" en is de lijst de agenda)
            var from = scope.FindIndex(l => l.Trim() != "");
            if (from >= 0)
            {
                var lead = scope.Skip(from).TakeWhile(l => l.Trim() != "" && !Structured(l.Trim())).ToList();
                var next = scope.Skip(from + lead.Count).Select(l => l.Trim()).FirstOrDefault(l => l != "");
                var leadItems = Loose(lead).ToList();
                // één kop van dat niveau ("## Bijlagen") is een nieuw onderdeel; meerdere ("## Opening", "## Budget") zijn de agenda
                var nextHead = next is null ? 0 : HeadLevel(next);
                var oneSection = nextHead > 0 && scope.Count(l => HeadLevel(l) == nextHead) == 1;
                if (leadItems.Count >= 2 && (next is null || oneSection || NamesLabel.IsMatch(next))) found = leadItems;
            }
        }
        // na een duidelijke regel "Agenda" winnen de losse regels daarna van een lijstje elders in het document
        if (found.Count == 0 && start >= 0) found = ScanAgenda(scope);
        if (found.Count == 0 && start >= 0) found = Loose(scope).ToList();
        if (found.Count == 0) found = ScanAgenda(all);
        if (found.Count == 0) found = Loose(all.Where(l => l.Trim() != "").Skip(1)).ToList();
        var items = new List<AgendaItem>();
        string? parent = null;
        foreach (var (level, t) in found)
        {
            if (level == 0 || parent is null) { items.Add(new AgendaItem(t, 0, "")); parent = t; }
            else items.Add(new AgendaItem(t, 1, parent));
        }
        return items;
    }

    /// <summary>
    /// Agendapunt hoofdpunt (0) of subpunt (1) maken; null als dat niet kan (het eerste punt kan geen subpunt zijn).
    /// Een hoofdpunt dat subpunt wordt, neemt zijn subpunten mee onder het hoofdpunt erboven; een subpunt dat hoofdpunt
    /// wordt, krijgt de subpunten die erna komen.
    /// </summary>
    public static List<AgendaItem>? SetAgendaLevel(IReadOnlyList<AgendaItem> all, int index, int level)
    {
        if (index < 0 || index >= all.Count || level is not (0 or 1) || all[index].Level == level || level == 1 && index == 0) return null;
        var res = new List<AgendaItem>();
        string parent = "";
        for (int i = 0; i < all.Count; i++)
        {
            var lv = i == index ? level : i == 0 ? 0 : all[i].Level;
            if (lv == 0) { res.Add(new AgendaItem(all[i].Text, 0, "")); parent = all[i].Text; }
            else res.Add(new AgendaItem(all[i].Text, 1, parent));
        }
        return res;
    }

    /// <summary>Indeling door de notulist, bewaard als document "agenda_niveaus": "- punt" en "  - subpunt".</summary>
    public static string AgendaOutline(IEnumerable<AgendaItem> items) =>
        string.Join("\n", items.Select(a => (a.Level == 0 ? "- " : "  - ") + a.Text.Replace("\n", " ")));

    /// <summary>Terug uit <see cref="AgendaOutline"/>; letterlijk (geen nummers of opsommingstekens herkennen).</summary>
    public static List<AgendaItem> AgendaFromOutline(string outline)
    {
        var res = new List<AgendaItem>();
        string parent = "";
        foreach (var line in outline.Replace("\r", "").Split('\n'))
        {
            if (line.StartsWith("  - ") && res.Count > 0) res.Add(new AgendaItem(line[4..].Trim(), 1, parent));
            else if (line.StartsWith("- ") || line.StartsWith("  - ")) { parent = line[(line.IndexOf("- ") + 2)..].Trim(); res.Add(new AgendaItem(parent, 0, "")); }
        }
        return res.Where(a => a.Text != "").ToList();
    }

    /// <summary>
    /// Eigen indeling (document agenda_niveaus) bij deze agenda, of null als er geen is of als ze niet (meer) bij de agenda
    /// past: dezelfde punten in dezelfde volgorde, alleen de niveaus mogen verschillen.
    /// </summary>
    public static List<AgendaItem>? OutlineFor(string agendaText, string? outline)
    {
        if (string.IsNullOrWhiteSpace(outline) || string.IsNullOrWhiteSpace(agendaText)) return null;
        var own = AgendaFromOutline(outline);
        var parsed = AgendaItems(agendaText);
        return own.Count > 0 && own.Select(a => a.Text).SequenceEqual(parsed.Select(a => a.Text)) ? own : null;
    }

    static readonly Regex AgendaWord = new(@"^(agenda|dagorde|agendapunten|programma)\b|^overzicht:?$", RegexOptions.IgnoreCase);
    // alleen het label ("Aanwezig:", "Bijlagen"), zonder namen erachter: daaronder volgt een lijst die geen agenda is
    static readonly Regex NamesHeader = new(@"^(aanwezig|afwezig|verontschuldigd|deelnemers|genodigden|bijlagen?)\b[^:]{0,30}:?\s*$", RegexOptions.IgnoreCase);
    static readonly Regex NamesLabel = new(@"^(aanwezig|afwezig|verontschuldigd|deelnemers|genodigden|bijlagen?)\b", RegexOptions.IgnoreCase);
    static readonly Regex AgendaHead = new(@"^(#{1,4})\s*(\d+(?:\.\d+)*[.)]?\s+.+)$|^(#{2,4})\s+(.+)$");

    /// <summary>Titelregel boven de agendapunten: "Agenda", "## Dagorde", "Agendapunten:" (geen opsomming of nummer).</summary>
    static bool IsAgendaContainer(string line)
    {
        var t = Regex.Replace(line.Trim(), @"^#{1,4}\s*", "");
        return t.Length <= 80 && AgendaWord.IsMatch(t) && !Regex.IsMatch(line.Trim(), @"^([-*•◦▪‣·]|\d)");
    }

    /// <summary>
    /// Punten en subpunten in een stuk tekst. Alles gebeurt per lijst: een lege regel, gewone tekst of een kop begint een
    /// nieuwe lijst. Hoofdniveau = de inspringing van de eerste regel van de lijst en het kleinste aantal # van de koppen.
    /// "3.1" is een subpunt als het huidige hoofdpunt nummer 3 heeft. Na "Aanwezig:" e.d. volgt een namenlijst, geen agenda.
    /// </summary>
    static List<(int Level, string Text)> ScanAgenda(List<string> lines)
    {
        static int Indent(string s) => s.Length - s.TrimStart().Length;
        static (int Hashes, string Text) Head(Match m) =>
            m.Groups[1].Success ? (m.Groups[1].Length, m.Groups[2].Value) : (m.Groups[3].Length, m.Groups[4].Value);
        var found = new List<(int Level, string Text)>();
        var headLevels = lines.Select(l => AgendaHead.Match(l.Trim())).Where(m => m.Success).Select(Head)
            .Where(h => !AgendaWord.IsMatch(h.Text)).Select(h => h.Hashes).ToList();
        var baseHead = headLevels.Count > 0 ? headLevels.Min() : 0;
        int? blockBase = null;     // inspringing van de eerste regel van de huidige lijst
        string? curNum = null;     // nummer van het huidige hoofdpunt ("3" bij "3. Project")
        bool top = false;          // net een hoofdpunt dat geen opsommingsteken is: een opsommingsteken is dan een subpunt
        bool names = false;        // lijst na "Aanwezig:" e.d.
        int namesSkipped = 0;      // al overgeslagen namen
        bool namesGap = false;     // lege regel na het label, nog vóór de eerste naam
        bool namesPeople = false;  // label voor personen (Aanwezig, ...), niet voor bijlagen
        bool SubNumber(string item) => Regex.Match(item, @"^(\d+)\.\d+") is { Success: true } n && curNum == n.Groups[1].Value;
        foreach (var line in lines)
        {
            var l = line.Trim();
            // een namenlijst loopt door over een lege regel vóór de namen, en stopt bij een lege regel erna
            if (l == "") { top = false; blockBase = null; curNum = null; if (namesSkipped > 0) names = false; else if (names) namesGap = true; continue; }
            // een leeg "Aanwezig:" met daarna een lege regel en een genummerde lijst: dat is de agenda, geen namenlijst
            if (names && namesPeople && namesGap && namesSkipped == 0 && Regex.IsMatch(l, @"^\d+(?:\.\d+)*[.)]?\s")) names = false;
            if (l.StartsWith('>')) continue;
            var indent = Indent(line);
            if (IsAgendaContainer(line)) { top = false; blockBase = null; curNum = null; names = false; continue; }
            int level;
            string item;
            bool glyph = false;
            Match m;
            if ((m = AgendaHead.Match(l)).Success)
            {
                (var hashes, item) = Head(m);
                level = hashes > baseHead || SubNumber(item) ? 1 : 0;
                blockBase = null; names = false;
            }
            else if (names && l.StartsWith('|')) { namesSkipped++; continue; }
            else if ((m = Regex.Match(l, @"^\|\s*(\d{1,2})[.)]?\s*\|(.+)\|$")).Success)   // Word-tabel "| 01 | Status |"
            {
                var rest = string.Join(" – ", m.Groups[2].Value.Split('|').Select(c => c.Trim()).Where(c => c != ""));
                if (rest == "") continue;
                item = m.Groups[1].Value + " " + rest;
                level = 0; blockBase = null; names = false;
            }
            else if (names && Regex.IsMatch(l, @"^(\||\d+(?:\.\d+)*[.)]?\s)")) { namesSkipped++; continue; }   // genummerde bijlagen e.d.
            else if ((m = Regex.Match(l, @"^(\d+(?:\.\d+)*)[.)]?\s+.+$")).Success)
            {
                item = l;
                blockBase ??= indent;
                level = indent >= blockBase + 2 || SubNumber(item) ? 1 : 0;
                names = false;
            }
            else if ((m = Regex.Match(l, @"^(?:[-*]|([•◦▪‣·o]))\s+(.+)$")).Success)
            {
                if (names) { namesSkipped++; continue; }
                glyph = m.Groups[1].Success;
                item = m.Groups[2].Value;
                blockBase ??= indent;
                level = indent >= blockBase + 2 || (glyph ? top : SubNumber(item)) ? 1 : 0;
            }
            else
            {
                // gewone tekst beëindigt de lijst; na "Aanwezig:" e.d. volgen namen
                top = false; blockBase = null; curNum = null;
                names = NamesHeader.IsMatch(l); namesSkipped = 0; namesGap = false;
                namesPeople = !Regex.IsMatch(l, @"^bijlage", RegexOptions.IgnoreCase);
                continue;
            }
            item = Regex.Replace(item, "[*_`]", "").Trim();
            if (item == "" || Regex.IsMatch(item, @"^\d{1,2}[-/.]\d{1,2}[-/.]\d{2,4}$")) continue;
            if (level == 0)
            {
                curNum = Regex.Match(item, @"^(\d+)(?:[.)]?\s|[.)]$)") is { Success: true } tn ? tn.Groups[1].Value : null;
                top = !glyph;
            }
            found.Add((level, item));
        }
        return found;
    }
}

/// <summary>Een agendapunt (niveau 0) of subpunt (niveau 1, met zijn hoofdpunt).</summary>
public record AgendaItem(string Text, int Level, string Parent)
{
    /// <summary>Naam in de tijdlijn en de notities: een subpunt met zijn hoofdpunt erbij.</summary>
    public string Label => Level == 0 ? Text : $"{Parent} › {Text}";
}

/// <summary>Stemvoorbeelden (experimenteel) in &lt;data&gt;\stemmen\&lt;naam&gt;.wav.</summary>
public static class Voices
{
    static string Dir()
    {
        var d = Path.Combine(Config.DataDir, "stemmen");
        Directory.CreateDirectory(d);
        return d;
    }

    static string FileFor(string name) => Path.Combine(Dir(), Regex.Replace(name, @"[^\w\- ]+", "_").Trim() + ".wav");

    public static void Save(string name, byte[] pcm) => File.WriteAllBytes(FileFor(name), Util.WavBytes(Util.Normalize(pcm)));

    public static void Delete(string name) => File.Delete(FileFor(name));

    public static Dictionary<string, byte[]> Known(string participants)
    {
        var d = new Dictionary<string, byte[]>();
        foreach (var n in Util.Names(participants))
            if (File.Exists(FileFor(n))) d[n] = File.ReadAllBytes(FileFor(n));
        return d;
    }
}
