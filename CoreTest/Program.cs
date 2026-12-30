using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Notulist;

// Gebruik: CoreTest <testmap> [docx-agenda] [docx-vorig-verslag]
// Draait in testmodus (NOTULIST_FAKE=1): geen echte AI-aanroepen, behalve de Claude-aanvraag naar een lokale nepserver.
// Proefdraai woordenlijst: CoreTest --woordenlijst <tekstbestand> "TERM1;TERM2"  -> toont wat er zou veranderen
if (args.Length == 3 && args[0] == "--woordenlijst")
{
    var src = File.ReadAllText(args[1]);
    var dst = Util.ApplyGlossary(src, args[2]);
    var wa = System.Text.RegularExpressions.Regex.Matches(src, @"[\p{L}\p{N}'’\-]+");
    var wb = System.Text.RegularExpressions.Regex.Matches(dst, @"[\p{L}\p{N}'’\-]+");
    foreach (var gch in Enumerable.Range(0, Math.Min(wa.Count, wb.Count)).Where(i => wa[i].Value != wb[i].Value)
                 .GroupBy(i => $"{wa[i].Value} -> {wb[i].Value}").OrderByDescending(gr => gr.Count()))
        Console.WriteLine($"{gch.Count(),3}x  {gch.Key}");
    return 0;
}
// Echte controle bij opstart (met de sleutels uit de omgeving): CoreTest --controle <map met Assets/proefzin.wav>
if (args.Length >= 1 && args[0] == "--controle")
{
    if (args.Length > 1) AppContext.SetData("APP_CONTEXT_BASE_DIRECTORY", args[1]);
    var rep = await Health.Run();
    Console.WriteLine(rep.Offline ? "OFFLINE" : rep.Problems.Count == 0 ? "IN ORDE" : "PROBLEMEN");
    foreach (var g in rep.Passed) Console.WriteLine("goed: " + g);
    foreach (var p in rep.Problems) Console.WriteLine("probleem: " + p.Text + (p.ConfigKey != null ? $" [herstelbaar: {p.ConfigKey}]" : ""));
    return rep.Problems.Count == 0 && !rep.Offline ? 0 : 1;
}
// Nooit op de echte instellingen en vergaderingen draaien: de tests wissen reeksen en overschrijven deelnemers.
if (Environment.GetEnvironmentVariable("NOTULIST_FAKE") != "1" ||
    string.IsNullOrEmpty(Environment.GetEnvironmentVariable("NOTULIST_CONFIG")) ||
    string.IsNullOrEmpty(Environment.GetEnvironmentVariable("NOTULIST_DATA")))
{
    Console.WriteLine("GESTOPT: zet eerst NOTULIST_FAKE=1, NOTULIST_CONFIG en NOTULIST_DATA (zie README, Bouwen). Zonder die drie " +
                      "zouden de tests jouw eigen instellingen en vergaderingen wijzigen en echte AI-aanvragen sturen.");
    return 2;
}
var dir = args[0];
int fails = 0;
void Check(bool ok, string what)
{
    Console.WriteLine((ok ? "OK   " : "FOUT ") + what);
    if (!ok) fails++;
}
// NOTULIST_NO_HARDWARE=1 (CI, server zonder geluidskaart): tests met een echte microfoon of afspeelapparaten overslaan
bool hardware = Environment.GetEnvironmentVariable("NOTULIST_NO_HARDWARE") != "1";
bool Hardware(string what)
{
    if (!hardware) Console.WriteLine("OVER " + what + " (geen geluidsapparaten: NOTULIST_NO_HARDWARE=1)");
    return hardware;
}

// 1. tekstfuncties
Check(Util.FmtT(75) == "01:15" && Util.FmtT(3725) == "1:02:05", "FmtT");
Check(Util.Dedupe("An: ja ja ja ja ja ja\n[stilte]\nBen: ok") == "An: ja ja\nBen: ok", "Dedupe");
var (pr, ab) = Parse.Attendees("Aanwezig: An Peeters, Ben (voorzitter) en Carla\nVerontschuldigd: Dirk");
Check(pr.SequenceEqual(["An Peeters", "Ben", "Carla"]) && ab.SequenceEqual(["Dirk"]), "Parse.Attendees: " + string.Join("|", pr) + " / " + string.Join("|", ab));
var ag = Parse.Agenda("Agenda teamoverleg\n12-11-2026\n1. Opening\n2. Budget 2027\n- Varia");
Check(ag.SequenceEqual(["1. Opening", "2. Budget 2027", "Varia"]), "Parse.Agenda: " + string.Join("|", ag));

// 1b. opmaak van transcripties en kanaaltijdlijn (online vergadering)
var names = new[] { "Tom", "Bert", "Christof", "Yvan" };
var messy = "Batched fast-forward transcript:\n\n00:00 [Christof]: eh dat thema\n00:05 [Christof]: nog de kar op.\n---\n" +
            "**Yvan:** Ja ja. **Tom:** Maar ik zeg: dat klopt.\n**Bert**: Goed. Tom: Oké.\nals ge bijvoorbeeld zegt, Bert: kom erbij";
var clean = Util.CleanTranscript(messy, names);
Check(clean == "Christof: eh dat thema nog de kar op.\nYvan: Ja ja.\nTom: Maar ik zeg: dat klopt.\nBert: Goed.\nTom: Oké. als ge bijvoorbeeld zegt, Bert: kom erbij",
      "CleanTranscript:\n" + clean);
var tl = Prompts.ChannelTimeline(new string('s', 32) + "m" + new string('s', 10) + new string('-', 20) + new string('m', 40) + "bb", "Tom");
Check(tl == "[00:00–00:04] via de computer (online deelnemer)\n[00:06–00:10] eigen microfoon (Tom)", "ChannelTimeline:\n" + tl);
var parts1 = Prompts.TranscribeParts(new byte[10], "Tom\nBert", "", new Dictionary<string, byte[]>(), channels: new string('m', 30), ownName: "Tom");
var ptxt = string.Join("\n", parts1.Select(p => p?["text"]?.GetValue<string>() ?? ""));
Check(ptxt.Contains("ALTIJD Tom") && ptxt.Contains("[00:00–00:03] eigen microfoon (Tom)") && ptxt.Contains("Naam: ..."), "Prompt met kanalen");
var cls = new SystemAudio();
var seqTags = string.Concat(Enumerable.Range(0, 20).Select(_ => cls.Classify(0.001, 0)))   // stilte: vloer leren
            + cls.Classify(0.05, 0) + cls.Classify(0.001, 0.08) + cls.Classify(0.01, 0.08) + cls.Classify(0.06, 0.08);
Check(seqTags.EndsWith("mssb") && seqTags.StartsWith("----"), "Kanaal herkennen (stil/mic/computer/lek/beide): " + seqTags[^4..]);
string? gotTags = null;
var tch = new Chunker((_, _, _, _, t, _) => gotTags = t, 5, 10);
for (int i = 0; i < 12; i++) tch.Push(new byte[3200], i < 6 ? 'm' : 's');
tch.Flush();
Check(gotTags == "mmmmmmssssss", "Chunker geeft het kanaal per 100 ms door: " + gotTags);

// 1c. woordenlijst
Check(Util.Names("KLIKT\rLPG\rVredeslicht").Count == 3, "Woordenlijst met \\r (WinUI-tekstvak) wordt gesplitst");
var gl = Util.ApplyGlossary("Over KLIQ'T Verbindt en KLIQT Opent, KLIkt en Kliq't. Het klikt goed, dat klinkt mooi. " +
                            "Het vredes licht en het vredeslicht. LPG en lpg.", "KLIKT\rLPG\rVredeslicht\rPark Ter Beuken");
Check(gl == "Over KLIKT Verbindt en KLIKT Opent, KLIKT en KLIKT. Het klikt goed, dat klinkt mooi. " +
            "Het vredes licht en het Vredeslicht. LPG en lpg.", "Woordenlijst toegepast:\n" + gl);
var gl2 = Util.ApplyGlossary("We gaan naar park ter beuken.", "Park Ter Beuken");
Check(gl2 == "We gaan naar Park Ter Beuken.", "Woordenlijst met meerdere woorden: " + gl2);

// 1c. controle bij opstart: verdwenen modellen en beoordeling van de proeftranscriptie
{
    var avail = new HashSet<string> { "gemini-3.5-flash", "gemini-2.5-pro" };
    var cfg = new Dictionary<string, string> { ["live_model"] = "gemini-3.5-flash", ["final_model"] = "gemini-3-pro-preview", ["summary_model"] = "weg-model" };
    var miss = Health.MissingModels(avail, k => cfg.GetValueOrDefault(k, ""));
    Check(miss.Count == 2 && miss[0].ConfigKey == "final_model" && miss[0].Text.Contains("gemini-3-pro-preview") && miss[1].ConfigKey == "summary_model",
          "Health.MissingModels: " + string.Join(" | ", miss.Select(m => m.ConfigKey + ": " + m.Text)));
    Check(Health.MissingModels(new HashSet<string> { "x" }, k => cfg.GetValueOrDefault(k, "")).All(m => m.ConfigKey is null),
          "Health.MissingModels: geen herstel als het standaardmodel ook weg is");
    Check(Health.TranscriptOk("Dit is een korte proef van de transcriptie in Notulist. Het weer is vandaag zonnig en droog.") &&
          Health.TranscriptOk("dit is een korte proef van de transcriptie in notulist het weer is zonnig") &&
          !Health.TranscriptOk("Onbekend: (testmodus) tekst."), "Health.TranscriptOk");
    // foutantwoorden zoals ze in het logboek van 16/12/2026 stonden
    var q429 = "{\n  \"error\": {\n    \"code\": 429,\n    \"message\": \"You exceeded your current quota, please check your plan and billing details.\",\n    \"status\": \"RESOURCE_EXHAUSTED\"\n  }\n}\n";
    var q402 = "{\"error\":{\"code\":402,\"message\":\"Your prepayment credits are depleted. Please go to AI Studio.\",\"status\":\"RESOURCE_EXHAUSTED\"}}";
    var gone = "{\"error\":{\"code\":404,\"message\":\"This model models/gemini-2.5-flash is no longer available to new users.\",\"status\":\"NOT_FOUND\"}}";
    var d429 = AiException.Describe(429, q429);
    Check(d429 == "HTTP 429 RESOURCE_EXHAUSTED: You exceeded your current quota, please check your plan and billing details." &&
          !d429.Contains('\n') && AiException.Describe(500, "<html>fout</html>") == "HTTP 500: <html>fout</html>", "AiException.Describe: één regel");
    Check(AiException.QuotaBody(429, q429) && AiException.QuotaBody(402, q402) && !AiException.QuotaBody(429, "{\"error\":{\"message\":\"overloaded\"}}") &&
          !AiException.QuotaBody(404, gone), "AiException.QuotaBody");
    Check(AiException.ModelGone(new AiException(AiException.Describe(404, gone), setup: true)) &&
          !AiException.ModelGone(new AiException(d429, true, quota: true)), "AiException.ModelGone");
    Check(AiException.IsQuota(new AggregateException(new AiException(d429, true, quota: true))) &&
          AiException.IsTransient(new AiException(d429, true, quota: true)), "AiException.IsQuota: ook tijdelijk, ook ingepakt");
}
// 2. Word heen en terug
var docx = Path.Combine(dir, "test.docx");
DocxIO.MarkdownToDocx("# Titel\n\nTekst met **vet** & <tekens>.\n- punt een\n  - sub\n\n| Wie | Wat |\n|---|---|\n| An | iets |", docx, "Test");
var back = DocxIO.ReadDocument(docx);
Check(back.Contains("# Titel") && back.Contains("Tekst met vet & <tekens>.") && back.Contains("| An | iets |"), "Docx heen en terug:\n" + back);
// 2b. PowerPoint als agenda (echte presentaties, gemaakt met PowerPoint)
{
    var fx = Path.Combine(AppContext.BaseDirectory, "fixtures");
    var t1 = DocxIO.ReadDocument(Path.Combine(fx, "agenda-dia.pptx"));
    var a1 = Parse.Agenda(t1);
    Check(string.Join(" | ", a1) == "Opening | Verslag vorige vergadering | Budget 2027 | Rondvraag"
          && t1.Contains("  - Investeringen") && t1.Contains("Voorstel: 5000 euro") && !t1.Contains("Verborgen dia"),
          "PowerPoint met agendadia: hoofdpunten zijn de agendapunten, verborgen dia valt weg: " + string.Join(" | ", a1));
    var t2 = DocxIO.ReadDocument(Path.Combine(fx, "titels.pptx"));
    var a2 = Parse.Agenda(t2);
    Check(string.Join(" | ", a2) == "Welkom | Stand van zaken project | Planning" && t2.Contains("Fase 2 – maart"),
          "PowerPoint zonder agendadia: diatitels (zonder titeldia) zijn de agendapunten, tabellen leesbaar: " + string.Join(" | ", a2));
    // twee niveaus: subpunten in Word, in een PowerPoint-sectie ("Status: werkgroep"), en met opsommingstekens in tekst
    static string Tree(List<AgendaItem> l) => string.Join(" | ", l.Select(a => a.Level == 0 ? a.Text : "> " + a.Text));
    Check(Tree(Parse.AgendaItems(t1)) == "Opening | Verslag vorige vergadering | Budget 2027 | > Investeringen | Rondvraag",
          "PowerPoint: punt op een lager niveau van de agendadia is een subpunt");
    var wt = Tree(Parse.AgendaItems(DocxIO.ReadDocument(Path.Combine(fx, "agenda-subpunten.docx"))));
    Check(wt == "Gebed | Goedkeuring en opvolging verslag vorige vergadering | Project A | > Algemene stand van zaken | > Opvolging van de vorige actie | " +
               "Pastoraal plan | > Reacties op de bekendmaking | > Gesprek met de partner | > Opstart lokale trajecten | Planning voorjaar | " +
               "Opvolging situatie in de regio | > Beknopt verslag van het gesprek | > Vraag om een gesprek | Varia",
          "Word: opsomming onder genummerde punten wordt subpunt: " + wt);
    var st = Parse.AgendaItems(DocxIO.ReadDocument(Path.Combine(fx, "status-secties.pptx")));
    Check(Tree(st) == "01 Status | > werkgroep A | > werkgroep B | > communicatie | 02 Beslissingen | 03 Varia"
          && st[1].Label == "01 Status › werkgroep A",
          "PowerPoint: weinig agendapunten, subpunten uit de dia's \"Status: werkgroep\" (zonder datum): " + Tree(st));
    var tt = Tree(Parse.AgendaItems("Agenda\n1. Gebed\n2. Project\n•\tStand van zaken\n•\tOpvolging\n3. Varia\n3.1 Datum volgende vergadering"));
    Check(tt == "1. Gebed | 2. Project | > Stand van zaken | > Opvolging | 3. Varia | > 3.1 Datum volgende vergadering",
          "Tekst: opsommingstekens onder genummerde punten en 3.1 zijn subpunten: " + tt);
    Check(Tree(Parse.AgendaItems("• Opening\n• Budget\n• Varia")) == "Opening | Budget | Varia", "Tekst: alleen opsommingstekens = hoofdpunten");
    // codereview 2.13.0: geen valse subpunten
    foreach (var (txt, want, what) in new[] {
        ("Agenda\n  - Opening\n  - Budget\n  - Varia", "Opening | Budget | Varia", "allemaal even ver ingesprongen = hoofdpunten"),
        ("Agenda\n1.1 Opening\n1.2 Budget\n1.3 Varia", "1.1 Opening | 1.2 Budget | 1.3 Varia", "1.1 zonder punt 1 = hoofdpunt"),
        ("## Agenda\n### Opening\n### Budget\n### Varia", "Opening | Budget | Varia", "kop Agenda is de titel, ### eronder hoofdpunten"),
        ("Agendapunten:\n\nDia 1\n> tekst\n\nDia 2\n> tekst", "", "presentatie zonder titels geeft geen punten Dia 1, Dia 2"),
        ("## 1 Opening\n## 2 Budget\n### 2.1 Investeringen\n## 3 Varia", "1 Opening | 2 Budget | > 2.1 Investeringen | 3 Varia", "koppen met nummers"),
        // tweede codereview: per lijst, en alleen na de regel Agenda
        ("Agenda\n1. Opening\n2. Budget\n\n• Praktisch\n• Bijlage\n3. Varia", "1. Opening | 2. Budget | Praktisch | Bijlage | 3. Varia", "lege regel beëindigt de lijst"),
        ("Inleiding\n- geen agendapunt\n\nAgenda\n  - Opening\n  - Budget\n  - Varia", "Opening | Budget | Varia", "lijstje boven de regel Agenda telt niet"),
        ("## Notities\nInleiding\n\n## Agenda\n### Opening\n### Budget\n### Varia", "Opening | Budget | Varia", "kop boven de agenda bepaalt het kopniveau niet"),
        ("Inleiding\n1. Intro\n\nAgenda\n1.1 Opening\n1.2 Budget\n1.3 Varia", "1.1 Opening | 1.2 Budget | 1.3 Varia", "punt 1 boven de agenda maakt 1.1 geen subpunt"),
        ("Agenda\n1. Opening\n2. Budget\n1.1 Opvolging opening\n3. Varia", "1. Opening | 2. Budget | 1.1 Opvolging opening | 3. Varia", "1.1 na punt 2 is geen subpunt van 2"),
        ("Agenda\n• Project\n  ◦ Status\n  ◦ Opvolging\n• Varia", "Project | > Status | > Opvolging | Varia", "ingesprongen opsommingsteken is een subpunt"),
        ("Agenda\n1. Opening\n2. Budget\n\nAanwezig:\n• Alice\n• Bob\n\n3. Varia", "1. Opening | 2. Budget | 3. Varia", "namen na Aanwezig: zijn geen agendapunten"),
        ("Agenda stuurgroep\n| 01 | Status |\n| 02 | Beslissingen |\n| 03 | Varia |", "01 Status | 02 Beslissingen | 03 Varia", "Word-agendatabel met nummers"),
        ("Teamoverleg\n1. Opening\n2. Budget 2027\n3. Varia", "1. Opening | 2. Budget 2027 | 3. Varia", "zonder regel Agenda"),
        // derde codereview
        ("Agenda\n3. Project\n\n3.1 Los onderwerp\n4. Varia", "3. Project | 3.1 Los onderwerp | 4. Varia", "3.1 na een lege regel is geen subpunt"),
        ("Agenda\n3. Project\nUitleg bij het project\n3.1 Los onderwerp", "3. Project | 3.1 Los onderwerp", "3.1 na gewone tekst is geen subpunt"),
        ("## Agenda\n### Opening\n### Budget\n### Varia\n\n## Bijlagen\n### Link naar documenten", "Opening | Budget | Varia", "agenda stopt bij de volgende kop ##"),
        ("Inleiding\nDit is geen agenda.\n\nAgenda\nOpening\nBudget\nVaria", "Opening | Budget | Varia", "losse regels: alleen na de regel Agenda"),
        ("## Overzicht\n### Opening\n### Budget\n### Varia", "Opening | Budget | Varia", "kop Overzicht is de titel"),
        ("Agenda\n1. Opening\n2. Budget\n\nAanwezig:\n\n• Alice\n• Bob\n\n3. Varia", "1. Opening | 2. Budget | 3. Varia", "namenlijst na een lege regel"),
        ("Overzicht van de werkgroepen\n1. Opening\n2. Varia", "1. Opening | 2. Varia", "regel die met Overzicht begint is geen agendatitel"),
        // vierde codereview
        ("Inleiding\n- geen agendapunt\n\nAgenda\nOpening\nBudget\nVaria", "Opening | Budget | Varia", "losse regels na Agenda winnen van een lijstje erboven"),
        ("Agenda\n### Opening\n### Budget\n### Varia\n\n## Bijlagen\n### Link naar documenten", "Opening | Budget | Varia", "kop van een hoger niveau sluit de agenda af"),
        ("# Notities\n\n## Agenda\n## Opening\n## Budget\n## Varia", "Opening | Budget | Varia", "punten als kop van hetzelfde niveau als Agenda"),
        ("Agenda\nAanwezig:\n\n• Alice\n• Bob\n\n• Opening\n• Budget\n• Varia", "Opening | Budget | Varia", "namenlijst stopt bij de lege regel na de namen"),
        // vijfde codereview
        ("Agenda\nOpening\nBudget\nVaria\n\n## Bijlagen\n### Link naar documenten", "Opening | Budget | Varia", "losse regels na Agenda, daarna een kop Bijlagen"),
        ("Agenda\nOpening\nBudget\nVaria\n\nBijlagen:\n1. Financieel verslag\n2. Presentatie", "Opening | Budget | Varia", "losse regels na Agenda, daarna genummerde bijlagen"),
        ("Agenda\n1. Opening\n2. Budget\n\nBijlagen:\n1. Financieel verslag\n2. Presentatie", "1. Opening | 2. Budget", "genummerde bijlagen tellen niet"),
        ("Agenda\nOpening\nBudget\n\nAanwezig:\nAlice\nBob", "Opening | Budget", "namen onder Aanwezig: tellen niet"),
        ("Vergadering van 4 december\nTeamoverleg\n\nAgenda\nVergadering van 4 december\nIn de grote zaal\n1. Opening\n2. Varia", "1. Opening | 2. Varia", "inleidende regels na Agenda vóór een lijst"),
        ("Agenda\nAanwezig: Alice, Bob\n1. Opening\n2. Varia", "1. Opening | 2. Varia", "Aanwezig met namen op dezelfde regel"),
    })
    {
        var got = Tree(Parse.AgendaItems(txt));
        Check(got == want, "Tekst: " + what + ": " + got);
    }
    foreach (var (f, want) in new[] {
        ("agenda-niveau2.pptx", "Status | > werkgroep A | > werkgroep B | Beslissingen | Varia"),   // alles op niveau 2; sectie Beslissingen; "- datum"
        ("genummerde-titels.pptx", "01 Status | 02 Status | 03 Varia"),
        ("zonder-titels.pptx", ""),
        ("lijst-onderbroken.docx", "Opening | Budget | Praktisch | Bijlage"),                            // opsomming na een lege regel
        ("agenda-datumvak.pptx", "Status | > communicatie | Beslissingen | Varia"),   // datumvak naast punten op niveau 2; één dia in de sectie
        ("genummerde-secties.pptx", "01 Status | 02 Status: werkgroep B | 03 Varia"), // ander nummer = geen subpunt
        ("dubbele-status.pptx", "01 Status | 02 Status | 03 Varia"),            // "Status: ..." zonder sectie en zonder nummer: niet toe te wijzen
        ("losse-subpunten.pptx", "Status | > werkgroep A | Beslissingen | Varia"),  // tekstvak met één regel op niveau 2 blijft subpunt
        ("losse-vakken-niveau2.pptx", "Opening | Budget | Varia"),               // losse tekstvakken met één regel, allemaal op niveau 2
    })
    {
        var got = Tree(Parse.AgendaItems(DocxIO.ReadDocument(Path.Combine(fx, f))));
        Check(got == want, "Bestand " + f + ": " + got);
    }
    var nh = Parse.NotesWithAgendaHeading("", new AgendaItem("Planning", 1, "Project A"))!;
    nh = Parse.NotesWithAgendaHeading(nh, new AgendaItem("Project B", 0, ""))!;
    nh = Parse.NotesWithAgendaHeading(nh, new AgendaItem("Planning", 1, "Project B"))!;
    Check(nh == "## Project A\n\n### Planning\n\n## Project B\n\n### Planning\n"
          && Parse.NotesWithAgendaHeading(nh, new AgendaItem("Planning", 1, "Project B")) is null
          && Parse.NotesWithAgendaHeading(nh, new AgendaItem("Project A", 0, "")) is null,
          "Notities: subpunt met dezelfde naam onder een ander hoofdpunt krijgt een eigen kopje: " + nh.Replace("\n", "/"));
    // rechtsklik: hoofdpunt / subpunt maken
    {
        var agl = Parse.AgendaItems("Agenda\n1. Opening\n2. Status\n•\tWerkgroep A\n•\tWerkgroep B\n3. Beslissingen\n4. Varia");
        var up = Parse.SetAgendaLevel(agl, 2, 0)!;     // Werkgroep A wordt hoofdpunt; Werkgroep B komt eronder
        Check(Tree(up) == "1. Opening | 2. Status | Werkgroep A | > Werkgroep B | 3. Beslissingen | 4. Varia" && up[3].Parent == "Werkgroep A",
              "Subpunt hoofdpunt maken: volgende subpunten gaan mee: " + Tree(up));
        var down = Parse.SetAgendaLevel(agl, 4, 1)!;   // Beslissingen wordt subpunt van Status
        Check(Tree(down) == "1. Opening | 2. Status | > Werkgroep A | > Werkgroep B | > 3. Beslissingen | 4. Varia" && down[4].Label == "2. Status › 3. Beslissingen",
              "Hoofdpunt subpunt maken: onder het vorige hoofdpunt: " + Tree(down));
        var down2 = Parse.SetAgendaLevel(agl, 1, 1)!;  // Status (met subpunten) wordt subpunt van Opening: subpunten gaan mee
        Check(Tree(down2) == "1. Opening | > 2. Status | > Werkgroep A | > Werkgroep B | 3. Beslissingen | 4. Varia" && down2[3].Parent == "1. Opening",
              "Hoofdpunt met subpunten subpunt maken: " + Tree(down2));
        Check(Parse.SetAgendaLevel(agl, 0, 1) is null && Parse.SetAgendaLevel(agl, 1, 0) is null && Parse.SetAgendaLevel(agl, 99, 0) is null,
              "Eerste punt kan geen subpunt worden; zelfde niveau of ongeldig = null");
        var weird = new List<AgendaItem> { new("1.1 Opening", 0, ""), new("- streepje", 1, "1.1 Opening"), new("• Varia", 0, "") };
        var terug = Parse.AgendaFromOutline(Parse.AgendaOutline(weird));
        Check(terug.SequenceEqual(weird), "Eigen indeling letterlijk terug (nummers en tekens niet opnieuw geïnterpreteerd): " + Tree(terug));
        var mo = new Meeting("Indeling", "An", "", new Dictionary<string, string> { ["agenda"] = "1. Opening\n2. Budget", ["agenda_niveaus"] = "- 1. Opening\n  - 2. Budget" }, false);
        var po = Prompts.Report(mo, "An: hallo");
        Check(po.Contains("Indeling van de agendapunten door de notulist") && po.Contains("- 1. Opening\n  - 2. Budget") && po.Contains("Agendadocument:\n1. Opening"),
              "Verslagprompt bevat de eigen indeling van de agenda");
        Check(Prompts.AgendaText(new Meeting("Zonder", "An", "", new Dictionary<string, string> { ["agenda"] = "1. Opening" }, false)) == "1. Opening",
              "Zonder eigen indeling blijft de agenda het document");
        Check(Parse.OutlineFor("1. Nieuw\n2. Ander", "- Oud\n  - Sub") is null && Parse.OutlineFor("1. Opening\n2. Budget", "- 1. Opening\n  - 2. Budget") is { Count: 2 },
              "Eigen indeling die niet bij de agenda past wordt genegeerd");
        var mo2 = new Meeting("Indeling oud", "An", "", new Dictionary<string, string> { ["agenda"] = "1. Nieuw\n2. Ander", ["agenda_niveaus"] = "- Oud\n  - Sub" }, false);
        Check(Prompts.AgendaText(mo2) == "1. Nieuw\n2. Ander", "Verslagprompt negeert een indeling die niet bij de agenda past");
        Check(po.Contains("ingesprongen punt is een onderdeel daarvan en krijgt een vetgedrukte tussentitel"), "Verslagprompt: subpunten van de eigen indeling geen eigen kop");
    }
    string? oud = null;
    var ppt = Path.Combine(dir, "oud.ppt");
    File.WriteAllBytes(ppt, [1, 2, 3]);
    try { DocxIO.ReadDocument(ppt); } catch (InvalidDataException e) { oud = e.Message; }
    Check(oud?.Contains(".pptx") == true, "Oud .ppt-bestand: duidelijke melding");
}
foreach (var f in args.Skip(1))
{
    var t = DocxIO.ReadDocument(f);
    Check(t.Length > 50, $"Leest {Path.GetFileName(f)}: {t.Length} tekens, {Parse.Agenda(t).Count} agendapunten, {Parse.Attendees(t).Present.Count} aanwezigen");
}

// 3. WAV en audio
var pcm = new byte[Util.SR * 2];
for (int i = 0; i < Util.SR; i++) BitConverter.TryWriteBytes(pcm.AsSpan(i * 2), (short)(Math.Sin(i / 10.0) * 2000));
var wav = Util.WavBytes(pcm);
Check(Util.ReadWavPcm(wav).SequenceEqual(pcm), "WAV heen en terug");
Check(Util.Rms(Util.Normalize(pcm)) > Util.Rms(pcm) * 3, "Normalize versterkt stille opname");
Check(Recorder.ListDevices().Count >= 1, "Microfoons: " + string.Join(", ", Recorder.ListDevices().Select(d => d.Name)));
// 3a. echte microfoon: twee keer kort starten en stoppen (opruimen moet het apparaat vrijgeven)
for (int round = 1; round <= 2 && Hardware($"Microfoon opnemen, ronde {round}"); round++)
{
    long got = 0;
    var rec = new Recorder(Recorder.WaveMapper, d => Interlocked.Add(ref got, d.Length));
    try
    {
        rec.Start();
        Thread.Sleep(2000);
        rec.Stop();
        // 2 s opnemen, minstens 1 s audio verwacht (de eerste keer openen kost wat opstarttijd)
        Check(got >= 32000, $"Microfoon opnemen, ronde {round}: {got} bytes in 2 s");
    }
    catch (Exception e) { Check(false, $"Microfoon opnemen, ronde {round}: " + e.Message); }
}
{
    var sw = System.Diagnostics.Stopwatch.StartNew();
    string? err = null;
    var once = new Recorder(9999, _ => { });
    try { once.Start(); } catch (Exception e) { err = e.GetType().Name + ": " + e.Message; }
    Check(err != null && sw.Elapsed < TimeSpan.FromSeconds(5), $"Onbestaande microfoon geeft meteen een fout ({sw.Elapsed.TotalSeconds:0.0} s): {err}");
    // eenmalig: een tweede Start op hetzelfde object wordt geweigerd (geen oude toestand erven)
    string? again = null;
    try { once.Start(); } catch (InvalidOperationException e) { again = e.Message; }
    Check(again?.Contains("al gestart") == true, "Recorder is eenmalig: tweede Start geweigerd");
}

// 3b. Computergeluid: een toon van 440 Hz afspelen en terugvinden in de mix (microfoon = stilte)
if (Hardware("Computergeluid opvangen en mengen"))
using (var sys = new SystemAudio())
{
    var n = sys.Start();
    Check(n >= 1, $"Computergeluid op {n} apparaten: " + string.Join(", ", sys.Devices));
    var tone = new NAudio.Wave.SampleProviders.SignalGenerator(48000, 2)
        { Frequency = 440, Gain = 0.05, Type = NAudio.Wave.SampleProviders.SignalGeneratorType.Sin };
    using var player = new NAudio.Wave.WasapiOut();
    player.Init(new NAudio.Wave.SampleProviders.SampleToWaveProvider(tone));
    player.Play();
    var mixed = new MemoryStream();
    var silence = new byte[3200];
    for (int i = 0; i < 25; i++) { Thread.Sleep(100); mixed.Write(sys.MixInto(silence)); }
    player.Stop();
    var mx = mixed.ToArray()[(Util.SR * 2)..];                    // eerste seconde overslaan (opstarten)
    double Goertzel(double hz)
    {
        double w = 2 * Math.PI * hz / Util.SR, c = 2 * Math.Cos(w), s1 = 0, s2 = 0;
        for (int i = 0; i < mx.Length / 2; i++) { var s0 = BitConverter.ToInt16(mx, i * 2) + c * s1 - s2; s2 = s1; s1 = s0; }
        return Math.Sqrt(s1 * s1 + s2 * s2 - c * s1 * s2);
    }
    double p440 = Goertzel(440), p1000 = Goertzel(1000);
    Check(Util.Rms(mx) > 0.005 && p440 > 20 * p1000,
          $"Toon teruggevonden in de mix: niveau {Util.Rms(mx):0.000}, 440 Hz/1000 Hz = {p440 / Math.Max(1, p1000):0}");
    var both = sys.MixInto(pcm[..3200]);
    Check(both.Length == 3200, "Mengen behoudt de lengte van het microfoonstuk");
}

// 4. Volledige vergadering in testmodus: stukken -> eindtranscriptie -> verslag (Gemini en Claude)
foreach (var writer in new[] { "gemini", "claude" })
{
    Config.Set("writer", writer);
    var m = new Meeting("Test " + writer, "An\nBen", "Notulist", new Dictionary<string, string> { ["agenda"] = "1. Opening\n2. Budget" }, false);
    var ch = new Chunker(m.AddChunk);
    var speech = new byte[Util.SR * 2 * 40];                     // 40 s "spraak"
    var rnd = new Random(1);
    for (int i = 0; i < speech.Length / 2; i++) BitConverter.TryWriteBytes(speech.AsSpan(i * 2), (short)rnd.Next(-6000, 6000));
    for (int i = 0; i < speech.Length; i += 3200) ch.Push(speech[i..(i + 3200)]);
    m.MarkAgenda(10, "2. Budget");
    ch.Flush();
    for (int i = 0; i < 100 && m.Snapshot().Pending > 0; i++) await Task.Delay(100);
    var snap = m.Snapshot();
    Check(snap.Chunks.Count >= 2 && snap.Chunks.All(c => c.Status is "klaar" or "stil") && snap.Chunks.Any(c => c.Status == "klaar"),
          $"{writer}: {snap.Chunks.Count} live-stukken: " + string.Join(", ", snap.Chunks.Select(c => $"{c.Dur:0}s {c.Status}")));
    m.SetNotes("## 2. Budget\n- An maakt offerte");
    m.Finalize("verslag");
    var t0 = DateTime.Now;
    for (int i = 0; i < 600 && (m.Busy || m.Snapshot().Final.Status == "idle"); i++) await Task.Delay(100);
    var f = m.Snapshot().Final;
    Check(f.Status == "klaar", $"{writer}: eindverwerking {f.Status} {f.Progress} {f.Error} na {(DateTime.Now - t0).TotalSeconds:0.0} s");
    Check(m.Outputs.ContainsKey("verslag") && File.Exists(m.Outputs["verslag"]), $"{writer}: verslag.docx bestaat");
    var info = JsonNode.Parse(File.ReadAllText(Path.Combine(m.Dir, "info.json")))!;
    Check(info["geschreven_door"]?["verslag"]?.ToString().StartsWith(writer == "claude" ? "Claude" : "Gemini") == true,
          $"{writer}: info.json geschreven_door = {info["geschreven_door"]?["verslag"]}");
    Check(File.Exists(Path.Combine(m.Dir, "opname.wav")) && File.Exists(Path.Combine(m.Dir, "transcriptie.md")), $"{writer}: opname.wav en transcriptie.md");
}

// 5. Prompt bevat agenda, notities en tijdlijn
{
    var m = new Meeting("Prompttest", "An", "", new Dictionary<string, string> { ["agenda"] = "1. Opening", ["vorig_verslag"] = "Aanwezig: An" }, false);
    m.MarkAgenda(65, "1. Opening");
    m.SetNotes("mijn notitie");
    var p = Prompts.Report(m, "An: hallo");
    Check(p.Contains("=== AGENDA ===\n1. Opening") && p.Contains("[01:05] 1. Opening") && p.Contains("mijn notitie")
          && p.Contains("Opvolging vorig verslag") && p.Contains("An: hallo"), "Verslagprompt compleet");
}

// 5a. Notities die niet geschreven kunnen worden: toch in het verslag, en een volgende poging schrijft ze alsnog
{
    var m = new Meeting("Notitieblokkade", "An", "", new Dictionary<string, string>(), false);
    var blok = Path.Combine(m.Dir, "notities.md.tmp");
    Directory.CreateDirectory(blok);
    bool gefaald = false;
    try { m.SetNotes("laatste notitie"); } catch { gefaald = true; }
    Check(gefaald && Prompts.Report(m, "An: hallo").Contains("laatste notitie"), "Niet-bewaarde notities komen toch in het verslag");
    Directory.Delete(blok);
    m.SetNotes("laatste notitie");
    var f = Path.Combine(m.Dir, "notities.md");
    Check(File.Exists(f) && File.ReadAllText(f) == "laatste notitie", "Volgende poging schrijft de notities alsnog");
    m.Close();
}

// 5a2. Document dat niet bewaard kan worden: de vergadering blijft zoals ze was
{
    var m = new Meeting("Documentblokkade", "An", "", new Dictionary<string, string> { ["agenda"] = "1. Oud" }, false);
    var blok1 = Path.Combine(m.Dir, "agenda.md.tmp");
    Directory.CreateDirectory(blok1);
    bool f1 = false;
    try { m.SetDoc("agenda", "1. Nieuw"); } catch { f1 = true; }
    Directory.Delete(blok1);
    var blok2 = Path.Combine(m.Dir, "info.json.tmp");
    Directory.CreateDirectory(blok2);
    bool f2 = false, f3 = false;
    try { m.SetDoc("vorig_verslag", "Aanwezig: An"); } catch { f2 = true; }
    try { m.SetDoc("agenda", null); } catch { f3 = true; }
    Directory.Delete(blok2);
    Check(f1 && f2 && f3 && m.Docs.GetValueOrDefault("agenda") == "1. Oud" && !m.Docs.ContainsKey("vorig_verslag"),
          "Mislukt document bewaren of wissen laat de vergadering ongewijzigd");
    m.Close();
}

// 5a3. Document wijzigen terwijl de verwerking info.json bewaart: geen "collection was modified"
{
    var m = new Meeting("Documentrace", "An", "", new Dictionary<string, string>(), false);
    Exception? fout = null;
    var stop = false;
    var t = new Thread(() => { try { while (!Volatile.Read(ref stop)) { m.SaveInfo(); _ = Prompts.Report(m, "x"); } } catch (Exception e) { fout = e; } });
    t.Start();
    try { for (int i = 0; i < 300; i++) m.SetDoc("d" + (i % 7), i % 2 == 0 ? "tekst " + i : null); } catch (Exception e) { fout ??= e; }
    Volatile.Write(ref stop, true);
    t.Join();
    Check(fout is null, "Document wijzigen tijdens bewaren op de achtergrond" + (fout is null ? "" : ": " + fout.Message));
    m.Close();
}

// 5b. Bewaking: stil kanaal, dood kanaal
{
    var w = new SignalWatch(0.004);
    var t = new DateTime(2026, 1, 1, 10, 0, 0);
    w.Reset(t);
    for (int i = 0; i < 50; i++) w.Feed(0.002, t.AddSeconds(i * 0.1));          // ruis, geen spraak
    w.Feed(0.05, t.AddSeconds(5));                                              // spraak
    for (int i = 0; i < 400; i++) w.Feed(0, t.AddSeconds(5 + i * 0.1));        // gedempt: nullen
    var end = t.AddSeconds(45);
    Check(w.SilentFor(end) is > 39 and < 41 && w.DeadFor(end) is > 39 and < 41, $"Bewaking: stil {w.SilentFor(end):0} s, dood {w.DeadFor(end):0} s");
}

// 5c. Herstel na een crash, wachtrij bij netwerkfouten, terugluisteren
Meeting.NetRetryDelay = TimeSpan.FromMilliseconds(300);
Breaker.BaseDelay = TimeSpan.FromMilliseconds(300);         // gedeelde pauze bij quotum: kort in de tests
Breaker.MaxDelay = TimeSpan.FromSeconds(2);
Config.Set("network_wait_seconds", 20);
{
    var m = new Meeting("Hersteltest", "An\nBen", "", null, false);
    var ch = new Chunker(m.AddChunk, 5, 10);
    var rnd = new Random(2);
    byte[] Noise(int sec)
    {
        var b = new byte[Util.SR * 2 * sec];
        for (int i = 0; i < b.Length / 2; i++) BitConverter.TryWriteBytes(b.AsSpan(i * 2), (short)rnd.Next(-6000, 6000));
        return b;
    }
    var sp = Noise(12);
    for (int i = 0; i < sp.Length; i += 3200) ch.Push(sp[i..(i + 3200)]);
    for (int i = 0; i < 100 && m.Snapshot().Pending > 0; i++) await Task.Delay(100);
    // netwerk weg: het volgende stuk wacht en komt vanzelf terug
    Gemini.FakeOffline = true;
    var sp2 = Noise(8);
    for (int i = 0; i < sp2.Length; i += 3200) ch.Push(sp2[i..(i + 3200)]);
    ch.Flush();
    for (int i = 0; i < 50 && m.Snapshot().NetDown is null; i++) await Task.Delay(100);
    var s1 = m.Snapshot();
    Check(s1.NetDown != null && s1.Chunks.Any(c => c.Status is "wachtrij" or "bezig") && s1.Chunks.All(c => c.Status != "fout"),
          "Netwerk weg: stukken wachten (" + string.Join(", ", s1.Chunks.Select(c => c.Status)) + ")");
    Gemini.FakeOffline = false;
    for (int i = 0; i < 100 && m.Snapshot().Pending > 0; i++) await Task.Delay(100);
    var s2 = m.Snapshot();
    Check(s2.NetDown is null && s2.Chunks.All(c => c.Status is "klaar" or "stil"), "Netwerk terug: alle stukken verwerkt (" + string.Join(", ", s2.Chunks.Select(c => c.Status)) + ")");
    m.MarkAgenda(3, "1. Opening");
    m.SetNotes("notitie voor de crash");
    // "crash": de vergadering staat nog op opname
    var unfinished = Meeting.FindUnfinished();
    Check(unfinished.Any(u => u.Dir == m.Dir && Math.Abs(u.Seconds - 20) < 0.5), $"Onafgeronde vergadering gevonden ({unfinished.FirstOrDefault(u => u.Dir == m.Dir).Seconds:0.0} s)");
    var r = Meeting.Open(m.Dir, resume: true);
    var rs = r.Snapshot();
    var (nseq, nsamp) = r.Position();
    Check(rs.Chunks.Count == s2.Chunks.Count && rs.Chunks.All(c => c.Status is "klaar" or "stil") && rs.Chunks.Any(c => c.Text != "")
          && r.Notes == "notitie voor de crash" && r.AgendaMarks.Count == 1 && r.AgendaMarks[0].Seconds == 3
          && Util.Names(r.Participants).Count == 2 && nseq == s2.Chunks.Count && Math.Abs(nsamp / (double)Util.SR - 20) < 0.01,
          $"Hersteld: {rs.Chunks.Count} stukken, verder vanaf #{nseq} op {Util.FmtT(nsamp / (double)Util.SR)}");
    var ch2 = new Chunker(r.AddChunk, 5, 10, nseq, nsamp);
    var sp3 = Noise(6);
    for (int i = 0; i < sp3.Length; i += 3200) ch2.Push(sp3[i..(i + 3200)]);
    ch2.Flush();
    var last = r.Snapshot().Chunks[^1];
    Check(last.Seq == nseq && Math.Abs(last.Start - 20) < 0.01, $"Verder opnemen na herstel: stuk #{last.Seq} begint op {Util.FmtT(last.Start)}");
    var pcm20 = r.AudioAt(19, 2);
    Check(pcm20.Length == Util.SR * 2 * 2, $"Terugluisteren: 2 s audio rond de overgang ({pcm20.Length} bytes)");
    // tegoed op (HTTP 402, zoals op 16/12/2026): stukken wachten (niet "fout"), de melding zegt "tegoed", daarna alles verwerkt
    Gemini.FakeQuota = true;
    var spq = Noise(6);
    for (int i = 0; i < spq.Length; i += 3200) ch2.Push(spq[i..(i + 3200)]);
    ch2.Flush();
    for (int i = 0; i < 50 && !r.Snapshot().Quota; i++) await Task.Delay(100);
    var sq = r.Snapshot();
    Check(sq.Quota && sq.NetDown != null && sq.Chunks.Any(c => c.Error == "wacht op Gemini-tegoed") && sq.Chunks.All(c => c.Status != "fout"),
          "Tegoed op: stukken wachten op tegoed (" + string.Join(", ", sq.Chunks.Select(c => c.Status)) + ")");
    Gemini.FakeQuota = false;
    for (int i = 0; i < 150 && r.Snapshot().Pending > 0; i++) await Task.Delay(100);
    var sq2 = r.Snapshot();
    Check(!sq2.Quota && sq2.NetDown is null && sq2.Chunks.All(c => c.Status is "klaar" or "stil"),
          "Tegoed terug: alle stukken verwerkt (" + string.Join(", ", sq2.Chunks.Select(c => c.Status)) + ")");
    // eindverwerking terwijl het netwerk even weg is: wacht en gaat verder, zonder live-tekst als noodoplossing
    for (int i = 0; i < 100 && r.Snapshot().Pending > 0; i++) await Task.Delay(100);
    Gemini.FakeOffline = true;
    r.Finalize("samenvatting");
    await Task.Delay(1200);
    Check(r.Busy && r.Snapshot().NetDown != null, "Eindverwerking wacht op het netwerk: " + r.Snapshot().Final.Progress);
    Gemini.FakeOffline = false;
    for (int i = 0; i < 600 && r.Busy; i++) await Task.Delay(100);     // tot 60 s (trage CI-machine)
    var tr = r.TranscriptMarkdown();
    Check(r.Snapshot().Final.Status == "klaar" && !tr.Contains("live-tekst") && r.Outputs.ContainsKey("samenvatting"),
          $"Eindverwerking na netwerkherstel: {r.Snapshot().Final.Status}");
    Check(!Meeting.FindUnfinished().Any(u => u.Dir == m.Dir), "Na het verwerken niet meer als onafgerond gemeld");
    // player: kort afspelen en stoppen
    if (Hardware("Afspelen en stoppen"))
    try
    {
        using var pl = new Player();
        pl.Play(pcm20, 19);
        await Task.Delay(300);
        var playing = pl.Playing;
        pl.Stop();
        Check(playing && !pl.Playing, "Afspelen en stoppen");
    }
    catch (Exception e) { Check(false, "Afspelen: " + e.Message); }

    // 5d. bestaande vergadering openen, sprekers hernoemen
    var o = Meeting.Open(r.Dir);
    Check(o.State == "gestopt" && o.Outputs.ContainsKey("samenvatting") && o.Outputs.ContainsKey("transcriptie"), "Vergadering openen: uitvoer gevonden");
    var md = "# T\n\n**[00:00]**\n\nOnbekend: hallo allemaal\n\nAn: dag\n\nOnbekend: tweede keer\n\nAnneke: niet raken\n";
    var spk = Meeting.Speakers(md);
    Check(spk.Count == 3 && spk["Onbekend"] == 2, "Sprekers tellen: " + string.Join(", ", spk.Select(kv => $"{kv.Key}={kv.Value}")));
    var md2 = Meeting.RenameSpeaker(Meeting.RenameSpeaker(md, "Onbekend", "Ben"), "An", "Carla");
    Check(md2.Contains("Ben: hallo") && md2.Contains("Ben: tweede") && md2.Contains("Carla: dag") && md2.Contains("Anneke: niet"), "Sprekers hernoemen");
    o.SaveTranscript(md2);
    Check(o.TranscriptMarkdown() == md2 && File.Exists(Path.Combine(o.Dir, "transcriptie.vorige.md")), "Verbeterde transcriptie bewaard (vorige versie apart)");
}

// 5d2. Schijf weigert een stuk: audio blijft in het geheugen, eindverwerking wacht tot alles op schijf staat
{
    var m = new Meeting("Schijftest", "An", "", null, false);
    var ch = new Chunker(m.AddChunk, 5, 10);
    var rnd = new Random(3);
    var sp = new byte[Util.SR * 2 * 12];
    for (int i = 0; i < sp.Length / 2; i++) BitConverter.TryWriteBytes(sp.AsSpan(i * 2), (short)rnd.Next(-6000, 6000));
    // een map met de naam van het tijdelijke bestand laat het wegschrijven van stuk #0 mislukken
    var block = Path.Combine(m.Dir, "stukken", "00000.wav.tmp");
    Directory.CreateDirectory(block);
    for (int i = 0; i < sp.Length; i += 3200) ch.Push(sp[i..(i + 3200)]);
    ch.Flush();
    var s = m.Snapshot();
    Check(s.DiskError != null && s.Unsaved == 2 && s.Chunks.Count == 0 && !File.Exists(Path.Combine(m.Dir, "stukken", "00000.wav")),
          $"Schijf weigert: {s.Unsaved} stukken in het geheugen, fout gemeld");
    m.Finalize("samenvatting");
    for (int i = 0; i < 50 && m.Busy; i++) await Task.Delay(100);
    Check(m.Snapshot().Final.Status == "fout" && m.Snapshot().Final.Error!.Contains("nog niet op schijf")
          && !File.Exists(m.TranscriptPath), "Geen eindverwerking zolang audio niet op schijf staat");
    Directory.Delete(block);
    var left = m.SaveUnsaved();
    var s2 = m.Snapshot();
    Check(left == 0 && s2.DiskError is null && s2.Unsaved == 0 && s2.Chunks.Count == 2 && s2.Chunks[1].Seq == 1
          && File.Exists(Path.Combine(m.Dir, "stukken", "00001.wav")), "Schijf terug: alle stukken bewaard, in volgorde");

    // 5d3. eindtranscriptie: ongeldige sleutel of geen enkel deel gelukt -> geen transcriptie.md met live-tekst
    for (int i = 0; i < 100 && m.Snapshot().Pending > 0; i++) await Task.Delay(100);
    Gemini.FakeBadKey = true;
    m.Finalize("samenvatting");
    for (int i = 0; i < 100 && m.Busy; i++) await Task.Delay(100);
    Gemini.FakeBadKey = false;
    Check(m.Snapshot().Final.Status == "fout" && m.Snapshot().Final.Error!.Contains("API key") && !File.Exists(m.TranscriptPath),
          "Ongeldige sleutel: eindverwerking stopt zonder live-tekst als transcriptie");
    var wait = Config.Int("network_wait_seconds");
    Config.Set("network_wait_seconds", 0);
    Gemini.FakeOffline = true;
    m.Finalize("samenvatting");
    for (int i = 0; i < 300 && m.Busy; i++) await Task.Delay(100);
    Gemini.FakeOffline = false;
    Config.Set("network_wait_seconds", wait);
    Check(m.Snapshot().Final.Status == "fout" && m.Snapshot().Final.Error!.Contains("geen enkel deel") && !File.Exists(m.TranscriptPath),
          "Geen enkel deel gelukt: geen transcriptie.md");
    m.Finalize("samenvatting");
    for (int i = 0; i < 300 && m.Busy; i++) await Task.Delay(100);
    Check(m.Snapshot().Final.Status == "klaar" && File.Exists(m.TranscriptPath) && !m.TranscriptMarkdown().Contains("live-tekst")
          && !File.Exists(m.TranscriptPath + ".tmp"), "Daarna opnieuw: transcriptie wel gemaakt");
}

// 5e. Tijd per regel van de transcriptie (naluisteren)
{
    var chunks = new List<Chunk>
    {
        new() { Seq = 0, Start = 0, Dur = 20, Text = "An: welkom iedereen op het overleg over het budget", Status = "klaar" },
        new() { Seq = 1, Start = 20, Dur = 20, Text = "Ben: de offerte van de schilder komt volgende week binnen", Status = "klaar" },
        new() { Seq = 2, Start = 40, Dur = 10, Silent = true, Status = "stil" },
        new() { Seq = 3, Start = 50, Dur = 20, Text = "An: dan sluiten we af met de varia", Status = "klaar" },
    };
    var md = "# T\n\n**[00:00]**\n\nAn: Welkom iedereen op het overleg over het budget.\n\nBen: De offerte van de schilder komt volgende week binnen.\n\nAn: Dan sluiten we af met de varia.\n";
    var times = Timing.Estimate(md, chunks);
    var lines = md.Split('\n');
    double? T(string start) => times[Array.FindIndex(lines, l => l.StartsWith(start))];
    Check(T("**[") == 0 && T("An: Welkom") is >= 0 and < 5 && T("Ben:") is >= 20 and < 25 && T("An: Dan") is >= 50 and < 55,
          $"Tijd per regel: {T("An: Welkom")}, {T("Ben:")}, {T("An: Dan")}");
}

// 5f. Acties en beslissingen, vergaderreeksen
{
    foreach (var n in Series.Names()) Series.Delete(n);
    Config.Set("people", new[] { "An", "Ben" });
    Config.Set("glossary", "KLIKT");
    Series.Create("Teamoverleg", "");
    Series.Current = "Teamoverleg";
    Check(Series.List("people").SequenceEqual(["An", "Ben"]) && Series.Str("glossary") == "KLIKT", "Reeks begint met de huidige deelnemers en woordenlijst");
    Series.SetScoped("people", new[] { "An", "Ben", "Carla" });
    Series.SetScoped("glossary", "Vredeslicht");
    Check(Series.List("people").Count == 3 && Config.List("people").Count == 2 && Series.Str("glossary") == "Vredeslicht" && Config.Str("glossary") == "KLIKT",
          "Instellingen per reeks, los van de algemene");
    Series.Set("Teamoverleg", "sjabloon", "### 1. Opening\n### 2. Varia");

    var m1 = new Meeting("Teamoverleg 1", "An\nBen", "", new Dictionary<string, string> { ["agenda"] = "1. Opening" }, false, "Teamoverleg");
    var ch = new Chunker(m1.AddChunk);
    var rnd = new Random(3);
    var sp = new byte[Util.SR * 2 * 20];
    for (int i = 0; i < sp.Length / 2; i++) BitConverter.TryWriteBytes(sp.AsSpan(i * 2), (short)rnd.Next(-6000, 6000));
    for (int i = 0; i < sp.Length; i += 3200) ch.Push(sp[i..(i + 3200)]);
    ch.Flush();
    m1.Finalize("verslag");
    for (int i = 0; i < 300 && (m1.Busy || m1.Snapshot().Final.Status == "idle"); i++) await Task.Delay(100);
    var a1 = m1.GetActions();
    Check(a1.Count(a => a.Soort == "actie") == 1 && a1.Count(a => a.Soort == "beslissing") == 1 && a1[0].Wie == "An" && a1[0].Sinds != ""
          && File.Exists(Path.Combine(m1.Dir, "acties.json")) && File.ReadAllText(Path.Combine(m1.Dir, "acties.md")).Contains("| An |"),
          "Acties uit het verslag gehaald: " + string.Join("; ", a1.Select(a => $"{a.Soort} {a.Wie} {a.Wat}")));
    Check(Series.LastMeetingDir("Teamoverleg") == m1.Dir && Series.LastReport("Teamoverleg") is { } lr && lr.Text.Length > 0,
          "Reeks onthoudt de laatste vergadering en haar verslag");

    var carried = Actions.CarryOver(Series.LastMeetingDir("Teamoverleg"));
    Check(carried.Count == 1 && carried[0].Overgenomen, "Open acties gaan mee naar de volgende vergadering");
    var m2 = new Meeting("Teamoverleg 2", "An", "", new Dictionary<string, string>
        { ["vorig_verslag"] = Series.LastReport("Teamoverleg")!.Value.Text, ["sjabloon"] = Series.Template("Teamoverleg")!.Value.Text },
        false, "Teamoverleg", carried);
    var p = Prompts.Report(m2, "An: de offerte is binnen");
    Check(p.Contains("=== OPENSTAANDE ACTIES VAN VORIGE KEER ===") && p.Contains("offerte maken") && p.Contains("=== SJABLOON ===")
          && p.Contains("Volg het SJABLOON"), "Verslagprompt met open acties en sjabloon");
    var merged = Actions.Merge(m2, m2.GetActions(),
        $"{{\"nieuw\": [{{\"soort\": \"actie\", \"wat\": \"Zaal boeken\", \"wie\": \"Ben\", \"tegen\": \"1 maart\"}}], \"opvolging\": [{{\"id\": \"{carried[0].Id}\", \"status\": \"afgerond\", \"opmerking\": \"offerte ontvangen\"}}]}}");
    Check(merged.Count == 2 && merged[0].Status == "afgerond" && merged[0].Opmerking == "offerte ontvangen" && merged[1].Wie == "Ben" && merged[1].Bron == "Teamoverleg 2",
          "Opvolging bijgewerkt en nieuwe actie toegevoegd");
    var edited = merged.Select(x => x.Copy()).ToList();
    edited[1].Wat = "Grote zaal boeken";
    edited[1].Bewerkt = true;
    var again = Actions.Merge(m2, edited, "{\"nieuw\": [{\"soort\": \"actie\", \"wat\": \"Grote zaal boeken\", \"wie\": \"Ben\"}], \"opvolging\": []}");
    Check(again.Count(x => x.Wat == "Grote zaal boeken") == 1 && again.Single(x => x.Wat == "Grote zaal boeken").Bewerkt,
          "Opnieuw ophalen laat eigen aanpassingen staan, zonder dubbels");
    Series.Rename("Teamoverleg", "Teamoverleg A");
    Check(Series.Current == "Teamoverleg A" && Series.List("people").Count == 3, "Reeks hernoemen");
    Series.Delete("Teamoverleg A");
    Check(Series.Current == "" && Series.Names().Count == 0 && Series.List("people").Count == 2, "Reeks verwijderen: terug naar de algemene instellingen");
}

// 5g. Microfoontest en kalibratie
{
    var rnd = new Random(4);
    byte[] Sig(double sec, Func<int, double> f)
    {
        int n = (int)(sec * Util.SR);
        var b = new byte[n * 2];
        for (int i = 0; i < n; i++) BitConverter.TryWriteBytes(b.AsSpan(i * 2), (short)Math.Clamp(f(i) * 32767, -32768, 32767));
        return b;
    }
    double Noise(double a) => (rnd.NextDouble() * 2 - 1) * a * 1.73;            // RMS ≈ a
    // stem: 300 Hz met pauzes (afwisselend 0,6 s spraak, 0,3 s stilte)
    double Voice(int i, double a) => (i / (0.9 * Util.SR) % 1) < 0.66 ? Math.Sin(2 * Math.PI * 300 * i / Util.SR) * a * 1.414 : 0;
    var sil = Sig(3, _ => Noise(0.002));
    var good = MicProfile.Load("x") is null ? Calibration.Analyze(sil, Sig(7, i => Voice(i, 0.06) + Noise(0.002))) : null;
    Check(good != null && Math.Abs(good.Noise - 0.002) < 0.0005 && good.Speech is > 0.05 and < 0.07 && good.Assess().Verdict == "Goed"
          && good.Gain is > 1.1 and < 1.7 && good.Threshold > good.Noise * 2.5 && good.Threshold < good.Speech * 0.5,
          $"Kalibratie normale microfoon: ruis {good?.Noise:0.0000}, spraak {good?.Speech:0.000}, {good?.SnrDb:0} dB, versterking {good?.Gain:0.0}x, drempel {good?.Threshold:0.0000}: {good?.Assess().Verdict}");
    var quiet = Calibration.Analyze(Sig(3, _ => Noise(0.0004)), Sig(7, i => Voice(i, 0.008) + Noise(0.0004)));
    Check(quiet.Assess() is { Ok: true, Verdict: "Bruikbaar, maar stil" } && quiet.Gain == 4 && quiet.Threshold < 0.004,
          $"Stille microfoon: {quiet.Assess().Verdict}, versterking {quiet.Gain:0.0}x, drempel {quiet.Threshold:0.0000} (standaard 0,004)");
    var loud = Calibration.Analyze(sil, Sig(7, i => Voice(i, 0.9)));
    Check(loud.Assess() is { Ok: false, Verdict: "Te luid: het geluid wordt afgekapt" }, "Te luide microfoon: " + loud.Assess().Verdict);
    var dead = Calibration.Analyze(sil, Sig(7, _ => Noise(0.002)));
    Check(dead.Assess() is { Ok: false, Verdict: "Geen spraak gehoord" }, "Geen spraak: " + dead.Assess().Verdict);
    var noisy = Calibration.Analyze(Sig(3, _ => Noise(0.02)), Sig(7, i => Voice(i, 0.05) + Noise(0.02)));
    Check(noisy.Assess() is { Ok: false, Verdict: "Veel achtergrondgeluid" }, $"Lawaaierige ruimte: {noisy.SnrDb:0} dB, {noisy.Assess().Verdict}");
    var muted = Calibration.Analyze(new byte[Util.SR * 6], new byte[Util.SR * 14]);
    Check(muted.Assess().Verdict.StartsWith("Geen signaal") && !muted.Usable && good!.Usable && !dead.Usable, "Gedempte microfoon herkend en niet bewaard: " + muted.Assess().Verdict);
    MicProfile.Save("Testmicrofoon", good! with { Leak = 0.08 });
    var mp = MicProfile.Load("Testmicrofoon");
    Check(mp != null && Math.Abs(mp.Speech - good.Speech) < 1e-4 && Math.Abs(mp.LeakRatio - 0.2) < 1e-6, "Kalibratie bewaard per microfoon");
    MicProfile.Forget("Testmicrofoon");
    Check(MicProfile.Load("Testmicrofoon") is null, "Kalibratie wissen");
    var amp = Calibration.ApplyGain(Sig(0.1, _ => 0.6), 4);
    Check(BitConverter.ToInt16(amp, 100) == short.MaxValue, "Versterking begrenst zonder overloop");
    Check(Math.Abs(Calibration.Leak(0.012, 0.002, 0.1) - 0.1) < 1e-9 && Calibration.Leak(0.01, 0.002, 0.001) == 0, "Lek headset berekenen");
    var tone = Calibration.Tone(440, 1, 0.15);
    Check(Math.Abs(Util.Rms(tone) - 0.15 / Math.Sqrt(2)) < 0.005, $"Testtoon: {Util.Rms(tone):0.000}");
    // drempels doorgegeven aan knippen en kanaalherkenning
    var chq = new Chunker((_, _, _, _, _, _) => { }) { MinLevel = quiet.Threshold * quiet.Gain };
    var sa = new SystemAudio { MicMin = 0.001, LeakRatio = 0.5 };
    var tags = string.Concat(Enumerable.Range(0, 20).Select(_ => sa.Classify(0.0002, 0))) + sa.Classify(0.003, 0) + sa.Classify(0.03, 0.08);
    Check(chq.MinLevel < quiet.Speech * quiet.Gain * 0.5 && tags.EndsWith("ms"), $"Gekalibreerde drempels in knippen en kanaalherkenning: {tags[^2..]}");
}

// 5g2. Logboek maskeert sleutels
{
    var fake = "AIza" + new string('x', 30);
    Log.Write("test fout ?key=" + fake + " en sk-ant-" + new string('y', 20));
    var tail = LogLines().Last();
    Check(!tail.Contains("xxxxxxxx") && !tail.Contains("yyyyyyyy") && tail.Contains("[sleutel verborgen]"), "Logboek: sleutelachtige tekst verborgen");
}

// 5h. Bevindingen uit de technische review (17/12): levenscyclus, gegevensbehoud, volledigheid, quotum, acties
Console.WriteLine("\n5h. Review: levenscyclus, gegevensbehoud, volledigheid, quotum, acties");
{
    byte[] Speech(int seconds, int seed)
    {
        var r = new Random(seed);
        var b = new byte[Util.SR * 2 * seconds];
        for (int i = 0; i < b.Length / 2; i++) BitConverter.TryWriteBytes(b.AsSpan(i * 2), (short)r.Next(-6000, 6000));
        return b;
    }
    Meeting Recorded(string title, int seconds, int seed)
    {
        var m = new Meeting(title, "An\nBen", "", null, false);
        var ch = new Chunker(m.AddChunk, 5, 10);
        var sp = Speech(seconds, seed);
        for (int i = 0; i < sp.Length; i += 3200) ch.Push(sp[i..(i + 3200)]);
        ch.Flush();
        return m;
    }
    async Task Idle(Meeting m, int max = 300) { for (int i = 0; i < max && (m.Snapshot().Pending > 0 || m.Busy); i++) await Task.Delay(100); }

    // NT01 levenscyclus: 30 keer openen en verlaten, ook tijdens een quotumfout; workers ruimen op, niets loopt door
    var lm = Recorded("Levenscyclus", 12, 7);
    await Idle(lm);
    lm.MarkStopped();
    lm.Close();
    await Task.Delay(300);
    int baseline = Meeting.LiveThreads;
    for (int i = 0; i < 30; i++)
    {
        var o = Meeting.Open(lm.Dir);
        o.Close();
    }
    for (int i = 0; i < 50 && Meeting.LiveThreads > baseline; i++) await Task.Delay(100);
    Check(Meeting.LiveThreads <= baseline, $"Levenscyclus: 30 keer openen en verlaten, workers opgeruimd ({Meeting.LiveThreads} lopen nog, was {baseline})");
    Gemini.FakeQuota = true;
    var qm = Recorded("Verlaten tijdens quotum", 12, 8);
    await Task.Delay(800);
    qm.Close();
    await Task.Delay(500);
    int before = Gemini.Requests;
    Gemini.FakeQuota = false;
    Breaker.Reset();
    await Task.Delay(1500);
    Check(Gemini.Requests == before && qm.Snapshot().Chunks.All(c => c.Status != "klaar"),
          $"Verlaten vergadering stuurt na Close geen aanvragen meer ({Gemini.Requests - before} na het sluiten)");
    var reopened = Meeting.Open(qm.Dir, resume: true);
    await Idle(reopened);
    Check(reopened.Snapshot().Chunks.Where(c => !c.Silent).All(c => c.Status == "klaar"), "Heropend met herstel: de wachtende stukken worden alsnog verwerkt");
    reopened.Close();

    // NT02 gegevensbehoud: audio die niet op schijf kan, wordt bij het verlaten elders veiliggesteld
    var dm = new Meeting("Redding", "An", "", null, false);
    var block = Path.Combine(dm.Dir, "stukken", "00000.wav.tmp");
    Directory.CreateDirectory(block);
    var dch = new Chunker(dm.AddChunk, 5, 10);
    var dsp = Speech(12, 9);
    for (int i = 0; i < dsp.Length; i += 3200) dch.Push(dsp[i..(i + 3200)]);
    dch.Flush();
    Check(dm.Snapshot().Unsaved == 2, "Redding: 2 stukken alleen in het geheugen");
    var rescued = dm.RescueUnsaved();
    Check(rescued != null && Directory.GetFiles(Path.Combine(rescued, "stukken"), "*.wav").Length == 2
          && File.Exists(Path.Combine(rescued, "LEESMIJ.txt")) && dm.Snapshot().Unsaved == 0 && dm.RescueUnsaved() is null,
          "Redding: audio veiliggesteld naast de instellingen, met uitleg: " + rescued);
    Check(Util.ReadPcmFile(Path.Combine(rescued!, "stukken", "00001.wav")).Length > 0, "Redding: veiliggestelde audio is leesbaar");
    Directory.Delete(block);
    dm.Close();

    // R01: ook de reddingslocatie is onbeschikbaar: veiligstellen faalt, de audio blijft in het geheugen (de vergadering
    // blijft dan open en de reeks ongewijzigd), en zodra de map weer schrijfbaar is, komt alles alsnog op schijf
    var rm = new Meeting("Redding geblokkeerd", "An", "", null, false);
    var rblock = Path.Combine(rm.Dir, "stukken", "00000.wav.tmp");
    Directory.CreateDirectory(rblock);
    var gered = Path.Combine(Path.GetDirectoryName(Config.Path)!, "gered", Path.GetFileName(rm.Dir));
    Directory.CreateDirectory(Path.GetDirectoryName(gered)!);
    File.WriteAllText(gered, "geen map: de reddingslocatie is niet beschikbaar");
    var rch = new Chunker(rm.AddChunk, 5, 10);
    var rsp = Speech(12, 9);
    for (int i = 0; i < rsp.Length; i += 3200) rch.Push(rsp[i..(i + 3200)]);
    rch.Flush();
    bool rThrew = false;
    try { rm.RescueUnsaved(); } catch { rThrew = true; }
    Check(rThrew && rm.Snapshot().Unsaved == 2 && rm.SaveUnsaved() == 2,
          "R01 Reddingslocatie onbeschikbaar: veiligstellen faalt, beide stukken blijven in het geheugen");
    Directory.Delete(rblock);
    File.Delete(gered);
    Check(rm.SaveUnsaved() == 0 && Util.ReadPcmFile(Path.Combine(rm.Dir, "stukken", "00000.wav")).Length > 0
          && Util.ReadPcmFile(Path.Combine(rm.Dir, "stukken", "00001.wav")).Length > 0,
          "R01 Na herstel: de audio staat alsnog volledig in de map van de vergadering");
    rm.Close();

    // NT02b metagegevens: wav zonder (geldige) json is na het openen niet "klaar" maar opnieuw te verwerken
    var mm = Recorded("Metagegevens", 12, 10);
    await Idle(mm);
    mm.Close();
    File.Delete(Path.Combine(mm.Dir, "stukken", "00000.json"));
    File.WriteAllText(Path.Combine(mm.Dir, "stukken", "00001.json"), "{ kapot");
    var mo = Meeting.Open(mm.Dir);
    var mc = mo.Snapshot().Chunks;
    Check(mc.Count == 2 && mc.All(c => c.Status == "fout" && c.Error!.Contains("metagegevens")) && Math.Abs(mc[1].Start - mc[0].Dur) < 0.01,
          "Ontbrekende of kapotte metagegevens: stuk opnieuw te verwerken, lengte uit de wav: " + string.Join(", ", mc.Select(c => c.Status)));
    mo.Close();
    var mr = Meeting.Open(mm.Dir, resume: true);
    await Idle(mr);
    Check(mr.Snapshot().Chunks.All(c => c.Status == "klaar" && c.Text != ""), "Met herstel: die stukken worden opnieuw getranscribeerd");
    mr.Close();

    // NT03 volledigheid: één deel afgekapt, één deel mislukt zonder live-tekst -> geen stilzwijgend volledig verslag
    Config.Set("final_group_seconds", 5);
    var am = Recorded("Volledigheid", 18, 11);
    await Idle(am);
    am.Close();
    foreach (var j in Directory.GetFiles(Path.Combine(am.Dir, "stukken"), "*.json"))        // geen live-tekst als vangnet
    {
        var o = JsonNode.Parse(File.ReadAllText(j))!.AsObject();
        o["tekst"] = "";
        File.WriteAllText(j, o.ToJsonString());
    }
    var ao = Meeting.Open(am.Dir);
    int call = 0;
    Gemini.FakeResponse = (model, parts) => parts.Any(p => p is JsonObject o && o.ContainsKey("inlineData"))
        ? Interlocked.Increment(ref call) switch
          {
              1 => ("An: begin van een lang deel", "MAX_TOKENS"),
              2 => ("", "MALFORMED_RESPONSE"),
              _ => ("Ben: gewoon deel.", "STOP"),
          }
        : null;
    Config.Set("final_workers", 1);
    ao.Finalize("samenvatting");
    await Idle(ao);
    Gemini.FakeResponse = null;
    Config.Set("final_workers", 4);
    var af = ao.Snapshot().Final;
    var amd = ao.TranscriptMarkdown();
    Check(af.Status == "klaar" && af.Progress.StartsWith("⚠ Klaar, maar onvolledig"), "Onvolledig is geen gewoon 'Klaar': " + af.Progress);
    Check(amd.Contains(Meeting.IncompleteMark) && amd.Contains("*(afgekapt)*") && amd.Contains("[ontbreekt:") && ao.TranscriptWarning() is string tw && tw.Contains("afgekapt"),
          "Transcriptie toont afgekapte en ontbrekende delen");
    Check(ao.TranscriptText().Contains("Let op:") && ao.TranscriptText().Contains("[ontbreekt:"), "De waarschuwing gaat mee naar het verslag (TranscriptText)");
    Check(ao.DocumentText("samenvatting").Contains("onvolledige transcriptie"), "Samenvatting meldt bovenaan dat de transcriptie onvolledig was");
    ao.Close();
    Config.Set("final_group_seconds", Config.Default("final_group_seconds")!);

    string? se = null;
    Gemini.FakeResponse = (_, _) => ("", "PROHIBITED_CONTENT");
    try { await Gemini.Generate("m", new JsonArray(Gemini.Text("x"))); } catch (AiException e) { se = e.Message; }
    Gemini.FakeResponse = (_, _) => ("", "STOP");
    var emptyStop = await Gemini.Generate("m", new JsonArray(Gemini.Text("x")));
    Gemini.FakeResponse = null;
    Check(se?.Contains("PROHIBITED_CONTENT") == true && emptyStop == "", "Gemini: geweigerd antwoord is een fout, leeg met STOP mag (stilte)");

    // Uitleg of analyse van het model zelf (soms met het gesprek nog eens erachter): één keer opnieuw vragen
    var meta = "The user wants a literal transcription of the audio.\nAudio segment analysis:\nAn: We beginnen eraan.\nAn: We beginnen eraan.";
    Check(Util.CheckTranscript(meta, 20).Kind == "analyse" && Util.CheckTranscript("An: Hallo.\r\n\r\nFinal transcript:\r\nAn: Hallo.", 20).Kind == "analyse" &&
          new[] { "An: The user wants a literal transcription.", "An: Het final transcript volgt morgen.", "The user wants a bigger button, zei hij." }
              .All(x => Util.CheckTranscript(x, 20).Kind == "ok"),
          "CheckTranscript: uitleg van het model herkend, een gesproken zin niet");
    foreach (var stays in new[] { false, true })
    {
        int asks = 0, again = 0;
        Gemini.FakeResponse = (_, parts) =>
        {
            if (!parts.Any(p => p is JsonObject o && o.ContainsKey("inlineData"))) return null;
            Interlocked.Increment(ref asks);
            var second = parts.Any(p => p?["text"]?.GetValue<string>().Contains(Prompts.OnlyTranscript) == true);
            if (second) Interlocked.Increment(ref again);
            return (second && !stays ? "An: We beginnen eraan." : meta, "STOP");
        };
        var an = Recorded("Analyse " + (stays ? "blijft" : "weg"), 12, 12);
        await Idle(an);
        var liveOk = stays || an.Snapshot().Chunks.All(c => c.Status == "klaar" && !c.Text.Contains("user wants"));
        int liveAsks = asks;
        an.Finalize("samenvatting");
        await Idle(an);
        Gemini.FakeResponse = null;
        var anMd = an.TranscriptMarkdown();
        Check(liveOk && liveAsks > 0 && asks > liveAsks && again * 2 == asks &&
              (stays ? anMd.Contains("*(onzeker)*") && anMd.Contains("eigen uitleg van de AI") && anMd.Contains("We beginnen eraan")
                     : !anMd.Contains("user wants") && !anMd.Contains(Meeting.IncompleteMark) && anMd.Contains("We beginnen eraan")),
              $"Analysetekst ({(stays ? "blijft: bewaard en als onzeker gemarkeerd" : "tweede antwoord goed: alleen de transcriptie")}): {asks} aanvragen, {again} opnieuw");
        an.Close();
    }

    // SAFETY: instelbare filters uit, andere modellen, stuk per stuk bij een geweigerd deel
    var sbody = JsonNode.Parse(Gemini.Body(new JsonArray(Gemini.Text("x")), 0, null, 100, false))!["safetySettings"]!.AsArray();
    Check(sbody.Count == 5 && sbody.All(s => s!["threshold"]!.GetValue<string>() == "OFF") &&
          sbody.Any(s => s!["category"]!.GetValue<string>() == "HARM_CATEGORY_SEXUALLY_EXPLICIT") &&
          !Gemini.Body(new JsonArray(Gemini.Text("x")), 0, null, 100, false, safety: false).Contains("safetySettings"),
          "Gemini: alle instelbare veiligheidsfilters uit in elke aanvraag");
    async Task<(string Out, string Models, bool Blocked)> Refusing(string model, Func<string, (string, string)> answer)
    {
        var asked = new List<string>();
        Gemini.FakeResponse = (md, _) => { asked.Add(md); return answer(md); };
        try { return (await Gemini.Generate(model, new JsonArray(Gemini.Text("x"))), string.Join(",", asked), false); }
        catch (AiException e) { return (e.Message, string.Join(",", asked), e.Blocked && !e.Transient && !e.Setup); }
        finally { Gemini.FakeResponse = null; }
    }
    var f1 = await Refusing("gemini-3.8-flash", md => md == "gemini-3.8-flash" ? ("", "SAFETY") : ("An: gelukt.", "STOP"));
    var f2 = await Refusing("gemini-3.8-flash", md => md == "gemini-3.5-flash-lite" ? ("An: gelukt.", "STOP") : ("", "OTHER"));
    var f3 = await Refusing("gemini-3.8-flash", _ => ("", "SAFETY"));
    var f4 = await Refusing("gemini-3.6-flash", _ => ("", "SAFETY"));
    var f5 = await Refusing("gemini-3.8-flash", _ => ("An: ok.", "STOP"));
    Check(f1 is ("An: gelukt.", "gemini-3.8-flash,gemini-3.6-flash", false) &&
          f2 is ("An: gelukt.", "gemini-3.8-flash,gemini-3.6-flash,gemini-3.5-flash-lite", false) &&
          f3 is (_, "gemini-3.8-flash,gemini-3.6-flash,gemini-3.5-flash-lite", true) && f3.Out.Contains("veiligheidsfilter") &&
          f4 is (_, "gemini-3.6-flash,gemini-3.5-flash-lite", true) && f5.Models == "gemini-3.8-flash",
          $"Gemini weigert: zelfde opdracht naar de andere modellen, pas daarna een fout ({f1.Models} | {f2.Models} | {f3.Models} | {f4.Models})");

    Config.Set("final_group_seconds", 60);
    var sm = Recorded("Veiligheidsfilter", 18, 12);
    await Idle(sm);
    sm.Close();
    var so = Meeting.Open(sm.Dir);
    var nchunks = so.Snapshot().Chunks.Count(c => !c.Silent);
    var seen = new List<string>();
    Gemini.FakeResponse = (_, parts) =>
    {
        var d = parts.OfType<JsonObject>().LastOrDefault(o => o.ContainsKey("inlineData"))?["inlineData"]?["data"]?.GetValue<string>();
        if (d == null) return null;
        int idx;
        lock (seen) { idx = seen.IndexOf(d); if (idx < 0) { seen.Add(d); idx = seen.Count - 1; } }
        return idx <= 1 ? ("", "SAFETY") : ("Ben: stuk in orde.", "STOP");    // 0 = hele deel, 1 = eerste stuk
    };
    so.Finalize(null);
    await Idle(so);
    var smd = so.TranscriptMarkdown();
    var swriter = Config.Str("writer");
    Config.Set("writer", "gemini");
    Gemini.FakeResponse = (_, parts) => parts.Any(p => p is JsonObject o && o.ContainsKey("inlineData")) ? null : ("", "SAFETY");
    so.Finalize("samenvatting");
    await Idle(so);
    var sfin = so.Snapshot().Final;
    Config.Set("writer", swriter);
    Gemini.FakeResponse = null;
    Config.Set("final_group_seconds", Config.Default("final_group_seconds")!);
    Check(nchunks >= 2 && smd.Contains("*(deels live-tekst: Gemini weigerde een stuk)*") && smd.Contains("Ben: stuk in orde.") &&
          smd.Contains("(testmodus)") && smd.Contains("deels geweigerd door de veiligheidsfilter") && !smd.Contains("[ontbreekt:"),
          $"Eindtranscriptie: geweigerd deel stuk per stuk opnieuw, alleen het geweigerde stuk krijgt de live-tekst ({nchunks} stukken)");
    Check(sfin.Status == "fout" && sfin.Error?.Contains("Claude of ChatGPT") == true && !File.Exists(Path.Combine(so.Dir, "samenvatting.md")),
          "Samenvatting door Gemini geweigerd: melding raadt Claude of ChatGPT aan, er wordt niets bewaard: " + sfin.Error);
    so.Close();

    // NT04 quotum: 100 wachtende stukken, gedeelde pauze, beperkt aantal aanvragen, daarna alles verwerkt
    Breaker.Reset();
    Breaker.BaseDelay = TimeSpan.FromMilliseconds(400);
    Breaker.MaxDelay = TimeSpan.FromSeconds(2);
    Gemini.FakeQuota = true;
    var big = new Meeting("Quotum 100", "An", "", null, false);
    var bsp = Speech(1, 12);
    for (int i = 0; i < 100; i++) big.AddChunk(i, i, bsp, false);
    int r0 = Gemini.Requests;
    await Task.Delay(4000);
    int during = Gemini.Requests - r0;
    Check(during <= 15, $"Quotum op: {during} aanvragen in 4 s voor 100 wachtende stukken (gedeelde pauze, één verkenner)");
    Check(big.Snapshot().Quota && Breaker.PausedUntil("Gemini") != null, "Quotum op: gemeld en gepauzeerd");
    Gemini.FakeQuota = false;
    for (int i = 0; i < 300 && big.Snapshot().Pending > 0; i++) await Task.Delay(100);
    Check(big.Snapshot().Chunks.All(c => c.Status == "klaar") && Breaker.PausedUntil("Gemini") is null,
          $"Na herstel: alle 100 stukken verwerkt ({Gemini.Requests - r0} aanvragen in totaal)");
    big.Close();
    Breaker.Reset();

    // R02: quotum, proefaanvraag mislukt zonder uitsluitsel, dienst weer beschikbaar: vanzelf herstel
    Breaker.Reset();
    Breaker.BaseDelay = TimeSpan.FromMilliseconds(300);
    Breaker.Quota("Proef");
    bool blocked = false, probe2 = false;
    await Task.Delay(350);
    var probe1 = Breaker.Enter("Proef");                                  // proefaanvraag; die mislukt door een netwerkfout (geen Success/Quota)
    try { Breaker.Enter("Proef"); } catch (AiException) { blocked = true; }
    await Task.Delay(350);
    long t2 = 0;
    try { t2 = Breaker.Enter("Proef"); probe2 = true; } catch (AiException) { }
    Breaker.Success("Proef", t2);
    Check(blocked && probe2 && Breaker.PausedUntil("Proef") is null, "R02 Quotum: na een mislukte proefaanvraag volgt vanzelf een nieuwe, daarna herstel");
    Breaker.Reset();

    // 2.11.2 (review ChatGPT): een aanvraag die vertrok vóór de quotumfout, heft de pauze bij succes niet op
    Breaker.Reset();
    var early = Breaker.Enter("Race");
    Breaker.Quota("Race");
    Breaker.Success("Race", early);
    var stillPaused = Breaker.PausedUntil("Race") != null;
    await Task.Delay(350);
    var probeA = Breaker.Enter("Race");
    await Task.Delay(350);
    Breaker.Enter("Race");                                   // trage proef A; na de termijn vertrekt proef B
    Breaker.Quota("Race");                                   // B: quotum nog altijd op
    Breaker.Success("Race", probeA);                         // A komt laat terug: mag B's nieuwe pauze niet wissen
    Check(stillPaused && Breaker.PausedUntil("Race") != null, "Quotum: een succes van vóór de quotumfout heft de pauze niet op");
    Breaker.Reset();

    // 2.11.2: een leeg live-antwoord voor een stuk met spraak is geen "klaar"
    Gemini.FakeResponse = (_, parts) => parts.Any(p => p is JsonObject o && o.ContainsKey("inlineData")) ? ("", "STOP") : null;
    var lv = Recorded("Leeg live", 12, 23);
    await Idle(lv);
    Gemini.FakeResponse = null;
    var lvs = lv.Snapshot().Chunks.Where(c => c.Status != "stil").ToList();
    Check(lvs.Count > 0 && lvs.All(c => c.Status == "fout"), "Live: leeg antwoord voor een stuk met spraak telt niet als klaar: " +
          string.Join(",", lvs.Select(c => c.Status)));
    lv.Close();

    // 2.11.2: acties met de gekozen schrijver, niet stilzwijgend via Gemini
    Config.Set("writer", "openai");
    var aw = new Meeting("Acties ChatGPT", "An", "", null, false);
    int gBefore = Gemini.Requests;
    await aw.ExtractActions("# Verslag\n- An maakt een offerte");
    Check(Gemini.Requests == gBefore && aw.GetActions().Count == 2, "Acties: met ChatGPT als schrijver gaat het verslag niet naar Gemini");
    Config.Set("writer", "gemini");
    aw.Close();

    // R05: leeg antwoord voor een deel met spraak is geen stilte; leeg zonder afsluitreden is een fout
    Config.Set("final_group_seconds", 5);
    var em = Recorded("Leeg deel", 12, 21);
    await Idle(em);
    em.Close();
    foreach (var j in Directory.GetFiles(Path.Combine(em.Dir, "stukken"), "*.json"))
    {
        var o = JsonNode.Parse(File.ReadAllText(j))!.AsObject();
        o["tekst"] = "";
        File.WriteAllText(j, o.ToJsonString());
    }
    var eo = Meeting.Open(em.Dir);
    Gemini.FakeResponse = (_, parts) => parts.Any(p => p is JsonObject o && o.ContainsKey("inlineData")) ? ("", "STOP") : null;
    eo.Finalize();
    await Idle(eo);
    Gemini.FakeResponse = null;
    Config.Set("final_group_seconds", Config.Default("final_group_seconds")!);
    Check(eo.Snapshot().Final.Status == "fout" && !File.Exists(eo.TranscriptPath),
          "R05 Lege antwoorden voor alle delen met spraak: geen transcriptie die als volledig geldt: " + eo.Snapshot().Final.Error);
    eo.Close();
    string? noFinish = null;
    Gemini.FakeResponse = (_, _) => ("", "");
    try { await Gemini.Generate("m", new JsonArray(Gemini.Text("x")), attempts: 1); } catch (AiException e) { noFinish = e.Message; }
    Gemini.FakeResponse = null;
    Check(noFinish?.Contains("zonder afsluitreden") == true, "R05 Gemini: leeg antwoord zonder afsluitreden is een fout");
    // R05: ook een niet-leeg antwoord zonder geldige afsluitreden is niet volledig (Core/Ai.cs, Finish)
    var r05 = new List<string>();
    foreach (var fin in new[] { "", "FINISH_REASON_UNSPECIFIED", "SAFETY", "STOP" })
    {
        Gemini.FakeResponse = (_, _) => ("Een stuk tekst dat zomaar stopt", fin);
        try { var (t, f) = await Gemini.GenerateFull("m", new JsonArray(Gemini.Text("x")), attempts: 1); r05.Add($"{fin}=ok:{f}"); }
        catch (AiException e) { r05.Add($"{fin}=fout:{e.Transient}"); }
    }
    Gemini.FakeResponse = null;
    Check(string.Join(" ", r05) == "=fout:True FINISH_REASON_UNSPECIFIED=fout:True SAFETY=fout:False STOP=ok:STOP",
          "R05 Gemini: niet-leeg antwoord zonder geldige afsluitreden is niet volledig: " + string.Join(" ", r05));
    // R05: afgekapt of onvolledig actie-antwoord laat de lijst staan
    var ac5 = new Meeting("Acties onvolledig", "An", "", null, false,
                          carried: [new ActionItem { Wat = "overgenomen actie", Overgenomen = true, Id = "c1" }]);
    File.WriteAllText(Path.Combine(ac5.Dir, "samenvatting.md"), "# x\n- An doet iets");
    Gemini.FakeResponse = (_, p) => p.ToJsonString().Contains("actiepunten") ? ("{\"nieuw\": [{\"wat\": \"half\"}]", "MAX_TOKENS") : null;
    await ac5.ExtractActions();
    var cut1 = ac5.GetActions().Count == 1 && ac5.Snapshot().Final.Error?.Contains("afgekapt") == true;
    Gemini.FakeResponse = (_, p) => p.ToJsonString().Contains("actiepunten") ? ("{\"nieuw\": []}", "STOP") : null;
    await ac5.ExtractActions();
    Gemini.FakeResponse = null;
    Check(cut1 && ac5.GetActions().Count == 1 && ac5.Snapshot().Final.Error?.Contains("opvolging") == true,
          "R05 Acties: afgekapt antwoord of ontbrekende opvolging laat de lijst staan");
    ac5.Close();

    // NT07 acties: ongeldige JSON laat de lijst staan; dubbele id's en vreemde items breken niets
    var acm = new Meeting("Actietest", "An", "", null, false);
    var cur = new List<ActionItem> { new() { Wat = "oude actie", Wie = "An" }, new() { Wat = "overgenomen", Overgenomen = true, Id = "a1" } };
    string? ae = null;
    try { Actions.Merge(acm, cur, "Sorry, ik kan dat niet."); } catch (AiException e) { ae = e.Message; }
    string? ae2 = null;
    try { Actions.Merge(acm, cur, "{\"iets\": 1}"); } catch (AiException e) { ae2 = e.Message; }
    Check(ae != null && ae2 != null, "Acties: antwoord zonder (bruikbare) JSON is een fout, geen lege lijst");
    var merged = Actions.Merge(acm, cur, "{\"nieuw\": [\"tekst\", {\"soort\": \"actie\", \"wat\": \"nieuw\"}], " +
                                         "\"opvolging\": [{\"id\": \"a1\", \"status\": \"afgerond\"}, {\"id\": \"a1\", \"status\": \"open\"}]}");
    Check(merged.Count == 2 && merged.First(x => x.Id == "a1").Status == "afgerond" && merged.Any(x => x.Wat == "nieuw"),
          "Acties: dubbele id's en vreemde items: " + string.Join(", ", merged.Select(x => x.Wat + "/" + x.Status)));
    acm.SetActions(cur);
    File.WriteAllText(Path.Combine(acm.Dir, "samenvatting.md"), "# x\n- An doet iets");
    Gemini.FakeResponse = (_, p) => p.ToJsonString().Contains("actiepunten") ? ("geen json", "STOP") : null;
    await acm.ExtractActions();
    Gemini.FakeResponse = null;
    var asnap = acm.Snapshot();
    Check(asnap.Final.Status == "fout" && asnap.Final.Error!.Contains("vorige lijst is behouden") && acm.GetActions().Count == 2,
          "Acties ophalen mislukt: melding en de vorige lijst blijft");
    acm.Close();

    // NT10 opname.wav wordt stap voor stap geschreven en klopt
    var wm = Recorded("Opnamebestand", 12, 13);
    await Idle(wm);
    wm.Finalize();
    await Idle(wm);
    var owav = File.ReadAllBytes(Path.Combine(wm.Dir, "opname.wav"));
    var total = wm.Snapshot().Chunks.Sum(c => Util.ReadPcmFile(Path.Combine(wm.Dir, "stukken", $"{c.Seq:00000}.wav")).Length);
    Check(BitConverter.ToInt32(owav, 40) == total && BitConverter.ToInt32(owav, 4) == 36 + total && owav.Length == 44 + total
          && Util.ReadWavPcm(owav).Length == total, $"opname.wav: kop en lengte kloppen ({total} bytes audio)");
    wm.Close();
}

// 5i. Archief: zoeken, vraag over meerdere vergaderingen, spreektijd, bewaartermijn
Console.WriteLine("\n5i. Archief");
{
    Series.Create("ArchiefTest", "");
    Meeting Make(string title, string series, string transcript, string report, double seconds)
    {
        var m = new Meeting(title, "An\nBen", "", null, false, series);
        m.MarkStopped();
        m.Close();
        File.WriteAllText(m.TranscriptPath, transcript);
        File.WriteAllText(Path.Combine(m.Dir, "verslag.md"), report);
        for (int i = 0; i * 180 < seconds; i++)
        {
            File.WriteAllText(Path.Combine(m.Dir, "stukken", $"{i:00000}.json"),
                              new JsonObject { ["start"] = i * 180.0, ["duur"] = 180.0, ["stil"] = false, ["status"] = "klaar", ["tekst"] = "" }.ToJsonString());
            File.WriteAllBytes(Path.Combine(m.Dir, "stukken", $"{i:00000}.wav"), Util.WavBytes(new byte[3200]));
        }
        File.WriteAllBytes(Path.Combine(m.Dir, "opname.wav"), Util.WavBytes(new byte[3200]));
        return m;
    }
    var ta = "# Kerstmarkt: transcriptie\n\n*17-12-2026 · deelnemers: An, Ben*\n\n**[00:00]**\n\n" +
             "An: Het budget voor de kerstmarkt is vijfhonderd euro, één keer.\n\nBen: Akkoord, dat is goed.\n\n**[03:00]**\n\n" +
             "Ben: We bespreken nu de verlichting en het podium van de markt.\n\nAn: Ja.\n";
    var a = Make("Kerstmarkt", "ArchiefTest", ta, "# Verslag\n\n- Beslissing: budget kerstmarkt 500 euro.\n", 360);
    var b = Make("Parking", "", "# Parking: transcriptie\n\n**[00:00]**\n\nBen: De parking blijft gratis.\n", "# Verslag\n\n- De parking blijft gratis.\n", 180);

    var hits = Archive.Search("budget kerstmarkt", "ArchiefTest");
    var th = hits.FirstOrDefault(h => h.Where == "transcriptie");
    Check(hits.Count == 2 && hits.Any(h => h.Where == "verslag") && th is { Speaker: "An", Seconds: >= 0 and < 180 } && th.Meeting.Dir == a.Dir,
          $"Archief zoeken: verslag en transcriptieregel met spreker en tijd ({hits.Count} treffers, {th?.Seconds:0} s)");
    Check(Archive.Search("een keer").Any(h => h.Meeting.Dir == a.Dir) && Archive.Search("\"vijfhonderd euro\"").Count == 1
          && Archive.Search("vijfhonderd parking").Count == 0, "Archief zoeken: zonder accenten, exacte zin, alle woorden");
    Check(Archive.Search("budget", "").All(h => h.Meeting.Series == "") && Archive.Search("parking", "ArchiefTest").Count == 0,
          "Archief zoeken: beperkt tot een reeks of tot vergaderingen zonder reeks");

    var (prompt, labels) = Archive.AskPrompt("Wat besloten we over het budget van de kerstmarkt?", null, 500_000);
    Check(labels["M1"].Dir == a.Dir && prompt.Contains("[M1] Kerstmarkt") && prompt.Contains("[00:00] An: Het budget") && prompt.Contains("[M2]"),
          "Archief vraag: relevantste vergadering eerst (M1), met verslag en tijdgestempelde regels");
    var (small, sl) = Archive.AskPrompt("budget kerstmarkt", null, 300);
    Check(sl.Count == 1 && sl["M1"].Dir == a.Dir, "Archief vraag: past niet alles, dan de relevantste vergadering");
    Config.Set("writer", "gemini");
    var ans = await Archive.Ask("Wat besloten we over het budget van de kerstmarkt?", null);
    var cites = Archive.Citations(ans.Text + " [M1, M2 03:00] [M999] [onzin]", ans.Labels);
    Check(ans.Text.Contains("[M1]") && ans.Meetings >= 2 && cites.Count == 3 && cites[0].Meeting.Dir == a.Dir && cites[0].Seconds is null
          && cites.Any(c => c.Label == "M2" && c.Seconds == 180), "Archief vraag: antwoord met bronnen, verwijzingen herkend: " + ans.Text + " | " + string.Join("; ", cites.Select(c => $"{c.Label} {Path.GetFileName(c.Meeting.Dir)} {c.Seconds}")));

    var st = Archive.SpeakingTime(ta, Archive.LoadChunks(a.Dir));
    var an = st.First(x => x.Name == "An");
    var ben = st.First(x => x.Name == "Ben");
    Check(Math.Abs(an.Seconds - 144) <= 2 && Math.Abs(ben.Seconds - 216) <= 2 && Math.Abs(an.Share + ben.Share - 1) < 0.001,
          $"Spreektijd: An {Util.FmtT(an.Seconds)}, Ben {Util.FmtT(ben.Seconds)} (per deel naar woorden)");
    Check(Archive.SpeakingTime(ta, []).All(x => x.Seconds > 0) || Archive.SpeakingTime("An: hallo daar\nBen: ja\n", []).All(x => x.Seconds == 0),
          "Spreektijd zonder opname: alleen het aandeel");

    var now = DateTime.Now;
    Check(Archive.RetentionDays("ArchiefTest") == 0 && Archive.Expired(now.AddYears(5)).Count == 0, "Bewaartermijn: standaard altijd bewaren");
    Archive.SetRetentionDays("ArchiefTest", 7);
    Check(Archive.Expired(now).Count == 0 && Archive.Expired(now.AddDays(8)).Select(x => x.Dir).SequenceEqual([a.Dir])
          && Archive.Expired(now.AddDays(8), a.Dir).Count == 0, "Bewaartermijn: alleen na de termijn, alleen die reeks, niet de open vergadering");
    var (n, bytes) = Archive.DeleteExpired(now.AddDays(8));
    var ao = Meeting.Open(a.Dir);
    Check(n == 1 && bytes > 0 && !File.Exists(Path.Combine(a.Dir, "opname.wav")) && Directory.GetFiles(Path.Combine(a.Dir, "stukken"), "*.wav").Length == 0
          && File.Exists(a.TranscriptPath) && File.Exists(Path.Combine(a.Dir, "verslag.md")) && ao.AudioDeleted != null,
          "Bewaartermijn: audio weg, transcriptie en verslag blijven, vergadering weet het");
    ao.RedoTranscript();
    ao.SaveInfo();
    Check(File.Exists(ao.TranscriptPath) && !ao.Busy && Archive.Read(a.Dir)?.AudioDeleted != null
          && Archive.Search("kerstmarkt budget", "ArchiefTest").Any(h => h.Seconds is >= 0),
          "Zonder audio: niet opnieuw transcriberen, markering blijft, zoeken met tijd werkt nog");
    Check(File.Exists(Path.Combine(b.Dir, "opname.wav")) && Archive.DeleteExpired(now.AddDays(8)).Meetings == 0, "Bewaartermijn: niets dubbel, andere vergaderingen onaangeroerd");
    ao.Close();
    // R03: bewaartermijn verstreken, maar de transcriptie is onvolledig: de audio blijft
    var inc = Make("Onvolledig", "ArchiefTest", ta.Replace("**[03:00]**", "**[03:00]**  *(afgekapt)*"), "# Verslag\n\n- x\n", 180);
    Check(!Archive.Expired(now.AddDays(8)).Any(x => x.Dir == inc.Dir) && Archive.IsIncomplete(File.ReadAllText(inc.TranscriptPath))
          && Archive.DeleteExpired(now.AddDays(8)).Meetings == 0 && File.Exists(Path.Combine(inc.Dir, "opname.wav")),
          "R03 Bewaartermijn: audio van een onvolledige transcriptie blijft");
    // R04: reeks hernoemen past de vergaderingen aan; een verwijderde reeks valt niet terug op de algemene termijn
    var keep = Make("Behouden", "ArchiefTest", ta, "# Verslag\n\n- y\n", 180);
    Series.Rename("ArchiefTest", "ArchiefNieuw");
    Check(Archive.Read(a.Dir)?.Series == "ArchiefNieuw" && Archive.Read(keep.Dir)?.Series == "ArchiefNieuw" && Archive.Read(b.Dir)?.Series == ""
          && Archive.RetentionDays("ArchiefNieuw") == 7 && Archive.Search("kerstmarkt budget", "ArchiefNieuw").Count > 0
          && Archive.Search("kerstmarkt budget", "ArchiefTest").Count == 0, "R04 Reeks hernoemen: vergaderingen, archief en bewaartermijn volgen");
    Series.Set("ArchiefNieuw", "audio_dagen", JsonValue.Create(0));
    Series.Delete("ArchiefNieuw");
    Config.Set("audio_days", 1);
    var exp = Archive.Expired(now.AddDays(8));
    Check(Archive.RetentionDays("ArchiefNieuw") == 0 && !exp.Any(x => x.Dir == keep.Dir) && exp.Any(x => x.Dir == b.Dir),
          "R04 Verwijderde reeks: haar opnames blijven, ook met een kortere algemene termijn");
    Config.Set("audio_days", 0);
    Series.Create("ArchiefTest", "");
    // 2.11.2: bewaren van instellingen, een verslag en een reeks mislukt zichtbaar en laat het oude staan
    var cfgTmp = Config.Path + ".tmp";
    Directory.CreateDirectory(cfgTmp);                       // het tijdelijke bestand kan niet geschreven worden
    var before = Config.Int("audio_days");
    var okSet = Config.Set("audio_days", 30);
    Check(!okSet && Config.Int("audio_days") == before && Config.LastError != null && !Archive.SetRetentionDays("", 30),
          "Instellingen: bewaren mislukt = false, waarde in het geheugen ongewijzigd: " + Config.LastError);
    string? reported = null;
    Action<string> onFail = why => reported = why;
    Config.SaveFailed += onFail;
    var crFail = !Series.Create("NieuwMislukt", "") && !Series.Exists("NieuwMislukt") && !Series.Delete("ArchiefTest") && Series.Exists("ArchiefTest");
    Config.SaveFailed -= onFail;
    Check(crFail && reported != null, "Reeks maken of verwijderen: mislukt bewaren = false, gemeld, niets gewijzigd");
    var curBefore = Series.Current;
    Check(!Series.SetCurrent("ArchiefTest") && Series.Current == curBefore, "Reeks kiezen: mislukt bewaren = false, huidige reeks ongewijzigd");
    Directory.Delete(cfgTmp);
    Check(Config.Set("audio_days", 0) && Config.LastError is null, "Instellingen: daarna weer bewaard");
    Check(!Series.Set("BestaatNiet", "audio_dagen", JsonValue.Create(7)) && !Series.Exists("BestaatNiet"),
          "Reeks: instelling van een onbekende reeks maakt die niet opnieuw aan");
    var dx = Path.Combine(a.Dir, "test.docx");
    DocxIO.MarkdownToDocx("# Oud\n\nversie 1", dx, "oud");
    var oldBytes = File.ReadAllBytes(dx);
    Directory.CreateDirectory(dx + ".tmp");
    bool dxFailed = false;
    try { DocxIO.MarkdownToDocx("# Nieuw", dx, "nieuw"); } catch (Exception) { dxFailed = true; }
    Directory.Delete(dx + ".tmp");
    Check(dxFailed && File.ReadAllBytes(dx).SequenceEqual(oldBytes), "Verslag (.docx): mislukte schrijfbeurt laat het vorige bestand staan");
    // gedeeltelijk hernoemen wordt gemeld en kan opnieuw
    var ro = Make("Alleen-lezen", "ArchiefTest", ta, "# Verslag\n\n- z\n", 180);
    var roInfo = Path.Combine(ro.Dir, "info.json");
    File.SetAttributes(roInfo, FileAttributes.ReadOnly);
    var failedRen = Series.Rename("ArchiefTest", "ArchiefTest2");
    File.SetAttributes(roInfo, FileAttributes.Normal);
    var retry = Archive.RenameSeries("ArchiefTest", "ArchiefTest2");
    Check(failedRen is { Count: 1 } && failedRen[0] == ro.Dir && retry.Failed.Count == 0 && retry.Done == 1
          && Archive.Read(ro.Dir)?.Series == "ArchiefTest2", "Reeks hernoemen: niet aangepaste vergadering gemeld, opnieuw proberen lukt");
    Series.Rename("ArchiefTest2", "ArchiefTest");

    // vergaderingen in het geheugen (ook een gesloten die nog een verslag afwerkt) volgen een hernoemde reeks
    var mem = new Meeting("In geheugen", "An", "", null, false, series: "ArchiefTest");
    mem.SaveInfo();
    mem.Close();
    Series.Rename("ArchiefTest", "ArchiefTest3");
    mem.SaveInfo();                                         // zoals een achtergrondtaak die later haar info bewaart
    Check(mem.Series == "ArchiefTest3" && Archive.Read(mem.Dir)?.Series == "ArchiefTest3",
          "Reeks hernoemen: een vergadering in het geheugen schrijft de oude naam niet terug");
    Series.Rename("ArchiefTest3", "ArchiefTest");
    // een SaveInfo die al bezig is tijdens het hernoemen, schrijft de oude naam niet meer na de hernoeming terug
    var race = new Meeting("Race hernoemen", "An", "", null, false, series: "ArchiefTest");
    var stopSaving = false;
    var saver = Task.Run(() => { while (!Volatile.Read(ref stopSaving)) race.SaveInfo(); });
    await Task.Delay(50);
    Series.Rename("ArchiefTest", "ArchiefTest4");
    await Task.Delay(50);
    Volatile.Write(ref stopSaving, true);
    await saver;
    Check(race.Series == "ArchiefTest4" && Archive.Read(race.Dir)?.Series == "ArchiefTest4",
          "Reeks hernoemen tijdens een lopende SaveInfo: de nieuwe naam blijft staan");
    Series.Rename("ArchiefTest4", "ArchiefTest");
    // bewaren terwijl een andere draad het bestand even open heeft (archief leest, virusscanner): kort opnieuw proberen
    var busyFile = Path.Combine(race.Dir, "info.json");
    var holder = new FileStream(busyFile, FileMode.Open, FileAccess.Read, FileShare.Read);
    var release = Task.Run(async () => { await Task.Delay(60); holder.Dispose(); });
    Exception? busyErr = null;
    try { race.SaveInfo(); } catch (Exception ex) { busyErr = ex; }
    await release;
    Check(busyErr is null && !File.Exists(busyFile + ".tmp") && Archive.Read(race.Dir) is not null,
          "Bewaren terwijl info.json even door een ander gelezen wordt: lukt na kort wachten");
    race.Close();

    // acties met de schrijver die het verslag schreef, ook als de keuze intussen wijzigde
    Config.Set("writer", "openai");
    int gb = Gemini.Requests;
    await mem.ExtractActions("# Verslag\n- An maakt een offerte", "gemini");
    Check(Gemini.Requests == gb + 1, "Acties: gaan naar de dienst die het verslag schreef, niet naar de intussen gekozen");
    Config.Set("writer", "gemini");

    // R07: gekozen schrijver niet beschikbaar: geen stille omschakeling naar een andere dienst
    var oldKey = Environment.GetEnvironmentVariable("OPENAI_API_KEY");
    Environment.SetEnvironmentVariable("OPENAI_API_KEY", null);
    Config.Set("writer", "openai");
    int before7 = Gemini.Requests;
    string? e7 = null;
    try { await Archive.Ask("Wat besloten we over het budget van de kerstmarkt?", null); } catch (AiException e) { e7 = e.Message; }
    var plan = Archive.Plan("budget kerstmarkt", null, "gemini");
    Check(e7 != null && Gemini.Requests == before7 && plan.Writer == "gemini" && plan.Labels.Count >= 2 && plan.Docs >= 2 && plan.Passages >= 1
          && plan.Chars == plan.Prompt.Length, $"R07 Archiefvraag: niet beschikbaar = fout, niets verstuurd ({e7}); plan toont {plan.Labels.Count} vergaderingen, {plan.Docs} verslagen, {plan.Passages} passages");
    Environment.SetEnvironmentVariable("OPENAI_API_KEY", oldKey);
    Config.Set("writer", "gemini");
    Series.Delete("ArchiefTest");
}

// 6. Claude-aanvraag zoals ze echt verstuurd wordt (naar een lokale nepserver)
Environment.SetEnvironmentVariable("NOTULIST_FAKE", null);
var listener = new HttpListener();
var port = 18000 + Random.Shared.Next(1000);
listener.Prefixes.Add($"http://127.0.0.1:{port}/");
listener.Start();
string? seenBody = null, seenBeta = null, seenPath = null;
_ = Task.Run(async () =>
{
  for (int req = 0; req < 2; req++)          // 1: verslag (deel 6), 2: assistent (deel 10)
  {
    var ctx = await listener.GetContextAsync();
    seenPath = ctx.Request.Url!.AbsolutePath;
    seenBeta = ctx.Request.Headers["anthropic-beta"];
    seenBody = await new StreamReader(ctx.Request.InputStream).ReadToEndAsync();
    ctx.Response.ContentType = "text/event-stream";
    var sse = string.Join("\n", [
        "event: message_start", """data: {"type":"message_start","message":{"id":"m1","type":"message","role":"assistant","model":"claude-opus-5-5","content":[],"stop_reason":null,"stop_sequence":null,"usage":{"input_tokens":123,"output_tokens":1}}}""", "",
        "event: content_block_start", """data: {"type":"content_block_start","index":0,"content_block":{"type":"text","text":""}}""", "",
        "event: content_block_delta", """data: {"type":"content_block_delta","index":0,"delta":{"type":"text_delta","text":"### 1. Opening\n"}}""", "",
        "event: content_block_delta", """data: {"type":"content_block_delta","index":0,"delta":{"type":"text_delta","text":"Niet besproken."}}""", "",
        "event: content_block_stop", """data: {"type":"content_block_stop","index":0}""", "",
        "event: message_delta", """data: {"type":"message_delta","delta":{"stop_reason":"end_turn","stop_sequence":null},"usage":{"output_tokens":9}}""", "",
        "event: message_stop", """data: {"type":"message_stop"}""", "", ""]);
    var b = Encoding.UTF8.GetBytes(sse);
    await ctx.Response.OutputStream.WriteAsync(b);
    ctx.Response.Close();
  }
});
Environment.SetEnvironmentVariable("ANTHROPIC_BASE_URL", $"http://127.0.0.1:{port}");
Environment.SetEnvironmentVariable("ANTHROPIC_API_KEY", "test-nepsleutel");
try
{
    var text = await Claude.Write("Schrijf het verslag.");
    Check(text == "### 1. Opening\nNiet besproken.", "Claude: gestreamde tekst samengevoegd");
}
catch (Exception e) { Check(false, "Claude-aanroep: " + e.Message); }
Console.WriteLine($"     pad: {seenPath}  beta: {seenBeta}\n     body: {seenBody}");
var body = JsonNode.Parse(seenBody ?? "{}")!;
Check(seenPath == "/v1/messages" && seenBeta == "server-side-fallback-2026-07-01" && body["model"]?.ToString() == "claude-opus-5-5"
      && body["fallbacks"]?.ToString() == "default" && body["output_config"]?["effort"]?.ToString() == "high"
      && body["stream"]?.GetValue<bool>() == true && body["max_tokens"]?.GetValue<int>() == 64000, "Claude: aanvraag heeft de juiste vorm");

// R05: onderbroken stream (geen stop_reason, geen response.completed) is geen volledig antwoord
{
    var cport = 19500 + Random.Shared.Next(400);
    var cl = new HttpListener();
    cl.Prefixes.Add($"http://127.0.0.1:{cport}/");
    cl.Start();
    _ = Task.Run(async () =>
    {
        while (cl.IsListening)
        {
            HttpListenerContext c;
            try { c = await cl.GetContextAsync(); } catch { break; }
            await new StreamReader(c.Request.InputStream).ReadToEndAsync();
            c.Response.ContentType = "text/event-stream";
            var sse = string.Join("\n", [
                "event: message_start", """data: {"type":"message_start","message":{"id":"m1","type":"message","role":"assistant","model":"claude-opus-5-5","content":[],"stop_reason":null,"stop_sequence":null,"usage":{"input_tokens":3,"output_tokens":1}}}""", "",
                "event: content_block_start", """data: {"type":"content_block_start","index":0,"content_block":{"type":"text","text":""}}""", "",
                "event: content_block_delta", """data: {"type":"content_block_delta","index":0,"delta":{"type":"text_delta","text":"Half verslag"}}""", "", ""]);
            await c.Response.OutputStream.WriteAsync(Encoding.UTF8.GetBytes(sse));
            c.Response.Close();
        }
    });
    var oldUrl = Environment.GetEnvironmentVariable("ANTHROPIC_BASE_URL");
    Environment.SetEnvironmentVariable("ANTHROPIC_BASE_URL", $"http://127.0.0.1:{cport}");
    string? cutErr = null;
    try { await Claude.Write("x"); } catch (AiException e) { cutErr = e.Message; }
    catch (Exception e) { cutErr = "ander: " + e.Message; }
    Check(cutErr?.Contains("onderbroken") == true, "R05 Claude: onderbroken stream niet als volledig aanvaard: " + cutErr);
    Environment.SetEnvironmentVariable("ANTHROPIC_BASE_URL", oldUrl);
    cl.Stop();
    Breaker.Reset();
}

// 9. Instellingen: taal en API-sleutels
Console.WriteLine("\n9. Instellingen: taal en sleutels");
string TaskText() => string.Concat(Prompts.TranscribeParts(new byte[44], "An", "", new Dictionary<string, byte[]>())
    .Select(p => p?["text"]?.ToString() ?? ""));
Check(Language.Meeting.Code == "nl-BE" && TaskText().Contains("Nederlandstalige (Vlaamse)") && !TaskText().Contains("vertaal niets"),
      "Taal: standaard Vlaams, zonder vertaalregel");
Check(Language.WriteRule() == "Schrijf in het Nederlands.", "Taal: standaard schrijftaal Nederlands");
Config.Set("language", "en");
Check(TaskText().Contains("Engelstalige") && TaskText().Contains("in het Engels; vertaal niets") && TaskText().Contains("\"Onbekend:\" en \"[stilte]\""),
      "Taal: Engelse vergadering, niet vertalen, vaste markeringen");
Check(Language.Output == "Engels" && Language.WriteRule().Contains("Schrijf in het Engels, ook de koppen"), "Taal: schrijftaal volgt de vergadering");
Config.Set("output_language", "nl");
Check(Language.Output == "Nederlands" && Language.WriteRule() == "Schrijf in het Nederlands.", "Taal: Engelse vergadering, Nederlands verslag");
Config.Set("language", "multi");
Config.Set("output_language", "");
Check(TaskText().Contains("telkens in de taal waarin gesproken wordt") && Language.Output == "Nederlands", "Taal: meertalig");
Config.Set("language", "nl-BE");
Check(Keys.ProcessOnly, "Sleutels: testmodus schrijft alleen in dit proces");
var userBefore = Environment.GetEnvironmentVariable("NOTULIST_TEST_KEY", EnvironmentVariableTarget.User);
Keys.Set("NOTULIST_TEST_KEY", "  abc123  ");
Check(Keys.Env("NOTULIST_TEST_KEY") == "abc123" && Keys.Describe(Keys.Env("NOTULIST_TEST_KEY")) == "ingesteld", "Sleutels: bewaren (bijgesneden)");
Keys.Set("NOTULIST_TEST_KEY", null);
Check(Keys.Env("NOTULIST_TEST_KEY") is null && Keys.Describe(null) == "niet ingesteld", "Sleutels: verwijderen");
Check(Environment.GetEnvironmentVariable("NOTULIST_TEST_KEY", EnvironmentVariableTarget.User) == userBefore, "Sleutels: Windows-omgeving niet aangeraakt");
var fakeWas = Environment.GetEnvironmentVariable("NOTULIST_FAKE");
Environment.SetEnvironmentVariable("NOTULIST_FAKE", "1");               // de Claude-test hierboven zet de testmodus uit
Check(await Gemini.CheckKey("x") is null && await Claude.CheckKey("x") is null, "Sleutels: testen in testmodus");
Environment.SetEnvironmentVariable("NOTULIST_FAKE", fakeWas);
Check(Config.Default("language")?.ToString() == "nl-BE" && Config.Default("bestaat_niet") is null, "Config: standaardwaarden");

// 10. AI-assistent: transcriptie tot nu toe, opdracht, aanvraag
Console.WriteLine("\n10. Assistent");
{
    var am = new Meeting("Assistenttest", "An\nBen", "Notulist", new Dictionary<string, string> { ["agenda"] = "1. Opening\n2. Budget 2027" }, false);
    am.OwnName = "Tom";
    am.SetNotes("Budget: max 5000 euro");
    var chunks = new List<Chunk>
    {
        new() { Seq = 2, Start = 40, Dur = 20, Status = "klaar", Text = "Ben: Het budget is 6000 euro." },
        new() { Seq = 0, Start = 0, Dur = 20, Status = "klaar", Text = "An: Welkom." },
        new() { Seq = 1, Start = 20, Dur = 20, Status = "stil", Text = "" },
    };
    var marks = new List<AgendaMark> { new(0, "1. Opening"), new(35, "2. Budget 2027") };
    var tr = Assistant.Transcript(chunks, marks);
    Check(tr == "--- Agendapunt: 1. Opening [00:00] ---\n[00:00] An: Welkom.\n--- Agendapunt: 2. Budget 2027 [00:35] ---\n[00:40] Ben: Het budget is 6000 euro.",
          "Assistent: transcriptie in volgorde, met tijden en agendapunten:\n" + tr);
    Check(Assistant.Transcript(chunks.Where(c => c.Text == ""), marks) == "", "Assistent: zonder tekst leeg");
    var cut = Assistant.Transcript(chunks, marks, 80);
    Check(cut.StartsWith("(… het begin") && cut.EndsWith("6000 euro.") && !cut.Contains("Welkom"), "Assistent: lange vergadering, begin valt weg");
    var prev = new List<Suggestion> { new(DateTime.Now, 30, "", "**Onderwerp:** Opening\n- Vraag naar de notulen") };
    var pa = Assistant.Prompt(am, tr, prev, "");
    Check(pa.Contains("LAATSTE gespreksonderwerp") && pa.Contains("6000 euro") && pa.Contains("max 5000 euro") && pa.Contains("2. Budget 2027")
          && pa.Contains("Vraag naar de notulen") && pa.Contains("De gebruiker is Tom.") && pa.Contains("Schrijf in het Nederlands."),
          "Assistent: opdracht met transcriptie, notities, agenda, eerdere suggesties en schrijftaal");
    var pq = Assistant.Prompt(am, tr, prev, "Klopt het budget?");
    Check(pq.Contains("\"Klopt het budget?\"") && !pq.Contains("LAATSTE gespreksonderwerp"), "Assistent: eigen vraag");
    Check(Assistant.Available, "Assistent: beschikbaar met Anthropic-sleutel");
    var streamed = new StringBuilder();
    try
    {
        var at = await Assistant.Ask(am, tr, prev, "", t => streamed.Append(t), CancellationToken.None);
        Check(at == "### 1. Opening\nNiet besproken." && streamed.ToString() == at, "Assistent: tekst komt gestreamd binnen");
    }
    catch (Exception e) { Check(false, "Assistent-aanroep: " + e.Message); }
    var ab2 = JsonNode.Parse(seenBody ?? "{}")!;
    Check(ab2["model"]?.ToString() == "claude-sonnet-5-5" && ab2["output_config"]?["effort"]?.ToString() == "low"
          && ab2["max_tokens"]?.GetValue<int>() == 4000 && ab2["stream"]?.GetValue<bool>() == true, "Assistent: snel model, laag denkniveau, kort antwoord");
    Assistant.Save(am, new Suggestion(DateTime.Now, 45, "Klopt het budget?", "**Onderwerp:** Budget\n- Notitie zegt 5000"));
    var saved = File.ReadAllText(Path.Combine(am.Dir, "assistent.md"));
    Check(saved.StartsWith("# Assistenttest: suggesties") && saved.Contains("(opname 00:45): Klopt het budget?") && saved.Contains("Notitie zegt 5000"),
          "Assistent: bewaard in assistent.md");
    Environment.SetEnvironmentVariable("ANTHROPIC_API_KEY", null);
    Check(!Assistant.Available, "Assistent: niet beschikbaar zonder Anthropic-sleutel");
}

// 10b. ChatGPT (OpenAI Responses API) als alternatief voor Claude: verslag en assistent (lokale nepserver)
Console.WriteLine("\n10b. ChatGPT");
{
    var ol = new HttpListener();
    var oport = 20000 + Random.Shared.Next(1000);
    ol.Prefixes.Add($"http://127.0.0.1:{oport}/");
    ol.Start();
    var bodies = new List<string>();
    string? auth = null, opath = null;
    var mode = "ok";
    _ = Task.Run(async () =>
    {
        while (ol.IsListening)
        {
            HttpListenerContext c;
            try { c = await ol.GetContextAsync(); } catch { break; }
            opath = c.Request.Url!.AbsolutePath;
            auth = c.Request.Headers["Authorization"];
            var rb = await new StreamReader(c.Request.InputStream).ReadToEndAsync();
            lock (bodies) bodies.Add(rb);
            string sse;
            if (opath == "/v1/models")
            {
                c.Response.ContentType = "application/json";
                sse = """{"object":"list","data":[{"id":"gpt-6.3-astra"},{"id":"gpt-6.2-sol"}]}""";
            }
            else if (mode == "quota")
            {
                c.Response.StatusCode = 429;
                sse = """{"error":{"message":"You exceeded your current quota, please check your plan and billing details.","type":"insufficient_quota"}}""";
            }
            else if (mode == "cut")
            {
                c.Response.ContentType = "text/event-stream";
                sse = string.Join("\n", [
                    """data: {"type":"response.output_text.delta","delta":"Half verslag"}""", "", ""]);
            }
            else if (mode == "refusal")
            {
                c.Response.ContentType = "text/event-stream";
                sse = string.Join("\n", [
                    """data: {"type":"response.refusal.delta","delta":"Daar kan ik niet bij helpen."}""", "",
                    """data: {"type":"response.completed","response":{"status":"completed","usage":{"input_tokens":5,"output_tokens":3}}}""", "", ""]);
            }
            else
            {
                c.Response.ContentType = "text/event-stream";
                sse = string.Join("\n", [
                    "event: response.created", """data: {"type":"response.created","response":{"id":"r1","status":"in_progress"}}""", "",
                    "event: response.output_text.delta", """data: {"type":"response.output_text.delta","delta":"### 1. Opening\n"}""", "",
                    "event: response.output_text.delta", """data: {"type":"response.output_text.delta","delta":"Niet besproken."}""", "",
                    "event: response.completed", """data: {"type":"response.completed","response":{"id":"r1","status":"completed","usage":{"input_tokens":321,"output_tokens":12}}}""", "", ""]);
            }
            var b = Encoding.UTF8.GetBytes(sse);
            await c.Response.OutputStream.WriteAsync(b);
            c.Response.Close();
        }
    });
    Environment.SetEnvironmentVariable("NOTULIST_OPENAI_URL", $"http://127.0.0.1:{oport}/v1");
    Environment.SetEnvironmentVariable("OPENAI_API_KEY", "test-nepsleutel");
    Check(ChatGpt.IsModel("gpt-6.3-astra") && ChatGpt.IsModel("o5-mini") && !ChatGpt.IsModel("claude-sonnet-5-5"), "ChatGPT: modellen herkennen");
    Config.Set("writer", "openai");
    Check(Writer.IsOpenAI && Writer.Name == "ChatGPT" && Writer.Label == "ChatGPT (gpt-6.3-astra)" && Writer.Unavailable("openai") is null,
          "ChatGPT: gekozen als schrijver: " + Writer.Label);
    try
    {
        var streamed = new StringBuilder();
        var text = await ChatGpt.Write("Schrijf het verslag.", onText: t => streamed.Append(t));
        Check(text == "### 1. Opening\nNiet besproken." && streamed.ToString() == text, "ChatGPT: gestreamde tekst samengevoegd");
    }
    catch (Exception e) { Check(false, "ChatGPT-aanroep: " + e.Message); }
    var ob = JsonNode.Parse(bodies.LastOrDefault() ?? "{}")!;
    Check(opath == "/v1/responses" && auth == "Bearer test-nepsleutel" && ob["model"]?.ToString() == "gpt-6.3-astra"
          && ob["input"]?.ToString() == "Schrijf het verslag." && ob["reasoning"]?["effort"]?.ToString() == "high"
          && ob["stream"]?.GetValue<bool>() == true && ob["store"]?.GetValue<bool>() == false && ob["max_output_tokens"]?.GetValue<int>() == 64000,
          "ChatGPT: aanvraag heeft de juiste vorm: " + bodies.LastOrDefault());
    Check(await ChatGpt.CheckKey("test-nepsleutel") is null && opath == "/v1/models", "ChatGPT: sleutel testen");
    var om = await ChatGpt.Models("test-nepsleutel");
    Check(om.Contains("gpt-6.3-astra") && om.Count == 2, "ChatGPT: lijst van modellen");
    mode = "quota";
    string? qerr = null; bool isQuota = false;
    try { await ChatGpt.Write("x"); } catch (Exception e) { qerr = e.Message; isQuota = AiException.IsQuota(e); }
    Check(isQuota && qerr!.Contains("quota"), "ChatGPT: tegoed op wordt herkend: " + qerr);
    string? paused = null;
    try { await ChatGpt.Write("x"); } catch (Exception e) { paused = e.Message; }
    Check(paused?.Contains("pauzeert") == true, "ChatGPT: na tegoed op gaat er even geen aanvraag meer weg (gedeelde pauze)");
    Breaker.Reset();
    mode = "refusal";
    string? rerr = null;
    try { await ChatGpt.Write("x"); } catch (Exception e) { rerr = e.Message; }
    Check(rerr?.Contains("weigerde") == true, "ChatGPT: weigering gemeld: " + rerr);
    mode = "cut";
    string? cerr = null;
    try { await ChatGpt.Write("x"); } catch (Exception e) { cerr = e.Message; }
    Check(cerr?.Contains("onderbroken") == true, "R05 ChatGPT: onderbroken stream niet als volledig aanvaard: " + cerr);
    mode = "ok";
    // assistent met alleen een OpenAI-sleutel: valt terug op ChatGPT, ook als er een Claude-model gekozen is
    Environment.SetEnvironmentVariable("ANTHROPIC_API_KEY", null);
    Config.Set("assistant_model", "claude-sonnet-5-5");
    Check(Assistant.Available && Assistant.Model == Assistant.DefaultOpenAI && Assistant.Vendor == "ChatGPT" && Assistant.Company == "OpenAI",
          "Assistent: alleen OpenAI-sleutel -> " + Assistant.Model);
    var gm = new Meeting("GPT-assistent", "An", "", new Dictionary<string, string>(), false);
    var ga = await Assistant.Ask(gm, "[00:00] An: Welkom.", [], "", null, CancellationToken.None);
    var gb = JsonNode.Parse(bodies.LastOrDefault() ?? "{}")!;
    Check(ga == "### 1. Opening\nNiet besproken." && gb["model"]?.ToString() == "gpt-6.2-sol" && gb["reasoning"]?["effort"]?.ToString() == "low"
          && gb["max_output_tokens"]?.GetValue<int>() == 4000, "Assistent via ChatGPT: snel model, laag denkniveau, kort antwoord");
    Config.Set("assistant_model", "gpt-6.3-astra");
    Environment.SetEnvironmentVariable("ANTHROPIC_API_KEY", "x");
    Check(Assistant.Model == "gpt-6.3-astra" && Assistant.Vendor == "ChatGPT", "Assistent: gekozen ChatGPT-model blijft");
    Environment.SetEnvironmentVariable("OPENAI_API_KEY", null);
    Check(Assistant.Model == Assistant.DefaultClaude, "Assistent: ChatGPT-model zonder OpenAI-sleutel -> Claude");
    Check(Writer.Unavailable("openai")?.Contains("OPENAI_API_KEY") == true, "ChatGPT: zonder sleutel niet beschikbaar");
    Environment.SetEnvironmentVariable("ANTHROPIC_API_KEY", null);
    Config.Set("assistant_model", Config.Default("assistant_model")!);
    Config.Set("writer", "gemini");
    Environment.SetEnvironmentVariable("NOTULIST_OPENAI_URL", null);
    ol.Stop();
}

// --------------------------------------------------------------------------------------------------- 11
Console.WriteLine("\n11. Audioformaten computergeluid");
{
    var pcmGuid = new Guid("00000001-0000-0010-8000-00aa00389b71");
    var fltGuid = new Guid("00000003-0000-0010-8000-00aa00389b71");
    var K = SystemAudio.KindOf;
    // NAudio 2.2.1 kiest het subformaat zelf (32 bit = float); voor de test het veld rechtstreeks zetten
    static NAudio.Wave.WaveFormatExtensible Ext(int rate, int bits, int ch, Guid sub)
    {
        var x = new NAudio.Wave.WaveFormatExtensible(rate, bits, ch);
        var fld = typeof(NAudio.Wave.WaveFormatExtensible).GetField("subFormat", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                  ?? throw new InvalidOperationException("veld subFormat niet gevonden");
        fld.SetValue(x, sub);
        return x;
    }
    Check(K(NAudio.Wave.WaveFormat.CreateIeeeFloatWaveFormat(48000, 2)) == SystemAudio.SampleKind.Float, "Formaat: IEEE float");
    Check(K(new NAudio.Wave.WaveFormat(48000, 16, 2)) == SystemAudio.SampleKind.Pcm, "Formaat: 16-bit PCM");
    Check(K(Ext(48000, 32, 2, fltGuid)) == SystemAudio.SampleKind.Float, "Formaat: extensible 32-bit float");
    Check(K(Ext(48000, 32, 2, pcmGuid)) == SystemAudio.SampleKind.Pcm, "Formaat: extensible 32-bit geheel getal is PCM, geen float");
    Check(K(Ext(48000, 24, 2, pcmGuid)) == SystemAudio.SampleKind.Pcm, "Formaat: extensible 24-bit PCM");
    Check(K(Ext(48000, 32, 2, Guid.NewGuid())) == SystemAudio.SampleKind.Unsupported, "Formaat: onbekend subformaat geweigerd");
    Check(K(new NAudio.Wave.WaveFormat(48000, 8, 1)) == SystemAudio.SampleKind.Unsupported, "Formaat: 8-bit geweigerd");

    static bool Near(float a, float b) => Math.Abs(a - b) < 1e-4;
    // stereo, links 0,5 en rechts -0,25 -> mono 0,125
    var f32 = new byte[8]; BitConverter.GetBytes(0.5f).CopyTo(f32, 0); BitConverter.GetBytes(-0.25f).CopyTo(f32, 4);
    var m1 = SystemAudio.ToMono(f32, 8, 2, 32, SystemAudio.SampleKind.Float);
    Check(m1.Length == 1 && Near(m1[0], 0.125f), "Omzetten: 32-bit float stereo naar mono");
    var i32 = new byte[8]; BitConverter.GetBytes(int.MaxValue / 2).CopyTo(i32, 0); BitConverter.GetBytes(int.MinValue / 4).CopyTo(i32, 4);
    var m2 = SystemAudio.ToMono(i32, 8, 2, 32, SystemAudio.SampleKind.Pcm);
    Check(m2.Length == 1 && Near(m2[0], 0.125f), "Omzetten: 32-bit geheel getal (niet als float gelezen)");
    var one = BitConverter.GetBytes(1065353216);   // zelfde bits als 1.0f
    Check(Near(SystemAudio.ToMono(one, 4, 1, 32, SystemAudio.SampleKind.Pcm)[0], 1065353216 / 2147483648f), "Omzetten: bitpatroon van 1.0f als geheel getal blijft ~0,496");
    var i16 = new byte[4]; BitConverter.GetBytes((short)16384).CopyTo(i16, 0); BitConverter.GetBytes((short)-8192).CopyTo(i16, 2);
    Check(Near(SystemAudio.ToMono(i16, 4, 2, 16, SystemAudio.SampleKind.Pcm)[0], 0.125f), "Omzetten: 16-bit PCM");
    var i24 = new byte[] { 0x00, 0x00, 0x40, 0x00, 0x00, 0xE0 };   // 0,5 en -0,25
    Check(Near(SystemAudio.ToMono(i24, 6, 2, 24, SystemAudio.SampleKind.Pcm)[0], 0.125f), "Omzetten: 24-bit PCM");
    Check(SystemAudio.ToMono(f32, 7, 2, 32, SystemAudio.SampleKind.Float).Length == 0, "Omzetten: onvolledig frame genegeerd");
    Check(SystemAudio.ToMono(f32, 8, 2, 32, SystemAudio.SampleKind.Unsupported).Length == 0, "Omzetten: niet-ondersteund formaat geeft niets");
}

// 12. Updates: release lezen, versies vergelijken, download met controle (lokale nepserver)
Console.WriteLine("\n12. Updates");
{
    Check(Updater.ParseTag("v2.10.0") > Updater.ParseTag("v2.9.1")! && Updater.ParseTag("2.9") == new Version(2, 9, 0) &&
          Updater.ParseTag("nieuw") is null, "Updater.ParseTag");
    // een kleine zip zoals een echte release: Notulist-x\install.ps1
    var zdir = Path.Combine(dir, "upd-src", "Notulist-9.9.9");
    Directory.CreateDirectory(zdir);
    File.WriteAllText(Path.Combine(zdir, "install.ps1"), "# test");
    Directory.CreateDirectory(Path.Combine(zdir, "app"));
    File.WriteAllText(Path.Combine(zdir, "app", "Notulist.exe"), "test");
    var zpath = Path.Combine(dir, "upd.zip");
    File.Delete(zpath);
    System.IO.Compression.ZipFile.CreateFromDirectory(Path.Combine(dir, "upd-src"), zpath);
    var zbytes = File.ReadAllBytes(zpath);
    var zsha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(zbytes)).ToLowerInvariant();
    var ul = new HttpListener();
    var uport = 19000 + Random.Shared.Next(1000);
    ul.Prefixes.Add($"http://127.0.0.1:{uport}/");
    ul.Start();
    _ = Task.Run(async () =>
    {
        while (ul.IsListening)
        {
            HttpListenerContext c;
            try { c = await ul.GetContextAsync(); } catch { break; }
            var b = c.Request.Url!.AbsolutePath == "/zip" ? zbytes : Encoding.UTF8.GetBytes("niet gevonden");
            c.Response.StatusCode = c.Request.Url.AbsolutePath == "/zip" ? 200 : 404;
            await c.Response.OutputStream.WriteAsync(b);
            c.Response.Close();
        }
    });
    JsonNode Rel(string tag, string sha, bool pre = false) => JsonNode.Parse($$"""
        {"tag_name":"{{tag}}","prerelease":{{(pre ? "true" : "false")}},"body":"## Notulist\n- nieuw",
         "assets":[{"name":"Notulist-{{tag.TrimStart('v')}}-src.txt","size":1,"browser_download_url":"x"},
                   {"name":"Notulist-{{tag.TrimStart('v')}}-win-x64.zip","size":{{zbytes.Length}},"digest":"sha256:{{sha}}",
                    "browser_download_url":"http://127.0.0.1:{{uport}}/zip"}]}
        """)!;
    var rel = Updater.Parse(Rel("v9.9.9", zsha));
    Check(rel is { Version: { Major: 9 }, Size: > 0 } && rel.ZipUrl.EndsWith("/zip") && rel.Sha256 == zsha, "Updater.Parse: Windows-zip en SHA-256 gekozen");
    Check(Updater.Parse(Rel("v9.9.9", zsha, pre: true)) is null, "Updater.Parse: voorlopige release genegeerd");
    var script = await Updater.DownloadAsync(rel!);
    Check(script.EndsWith(Path.Combine("Notulist-9.9.9", "install.ps1")) && File.Exists(script), "Updater.DownloadAsync: nagekeken en uitgepakt");
    string? err = null;
    try { await Updater.DownloadAsync(Updater.Parse(Rel("v9.9.9", new string('0', 64)))!); }
    catch (Exception e) { err = e.Message; }
    Check(err?.Contains("SHA-256") == true, "Updater.DownloadAsync: verkeerde SHA-256 geweigerd");
    err = null;
    try { await Updater.DownloadAsync(Updater.Parse(Rel("v9.9.9", ""))!); }
    catch (Exception e) { err = e.Message; }
    Check(err?.Contains("geen SHA-256") == true, "Updater.DownloadAsync: release zonder SHA-256 niet automatisch geïnstalleerd");
    err = null;
    try { await Updater.DownloadAsync(rel! with { ZipUrl = "https://example.com/x.zip" }); }
    catch (Exception e) { err = e.Message; }
    Check(err?.Contains("downloadadres") == true, "Updater.DownloadAsync: vreemd downloadadres geweigerd");
    ul.Stop();
}

// 5i. Praktijktest 18/12: stilte, achtergrondgeluid, verzonnen tekst, actiepunten, modellen, meldingen, mp4
var fakeWas5i = Environment.GetEnvironmentVariable("NOTULIST_FAKE");
Environment.SetEnvironmentVariable("NOTULIST_FAKE", "1");        // testmodus: geen echte aanvragen (een test hierboven zet ze uit)
Console.WriteLine("\n5i. Praktijktest: stilte, achtergrondgeluid, verzonnen tekst, modellen, meldingen, mp4");
{
    var prnd = new Random(42);
    byte[] Pcm(double seconds, Func<int, short> sample)
    {
        var b = new byte[(int)(Util.SR * seconds) * 2];
        for (int i = 0; i < b.Length / 2; i++) BitConverter.TryWriteBytes(b.AsSpan(i * 2), sample(i));
        return b;
    }
    byte[] Talk(double s) => Pcm(s, _ => (short)prnd.Next(-6000, 6000));
    byte[] Hush(double s) => Pcm(s, _ => (short)prnd.Next(-30, 30));
    // stilte met af en toe een klik (100 ms) of klop (200 ms): achtergrondgeluid, geen spraak
    byte[] HushWithClicks(double s) => Pcm(s, i =>
    {
        var t = i % (Util.SR * 7);                       // elke 7 s
        var loud = t < Util.SR / 10 || (i / (Util.SR * 7)) % 3 == 1 && t < Util.SR / 5;
        return (short)(loud ? prnd.Next(-9000, 9000) : prnd.Next(-30, 30));
    });
    async Task IdleP(Meeting m, int max = 300) { for (int i = 0; i < max && (m.Snapshot().Pending > 0 || m.Busy); i++) await Task.Delay(100); }

    // PT03 regressie: gesproken tekst, gevolgd door een lange stilte met af en toe achtergrondgeluid
    var got = new List<(double Start, double Dur, bool Silent, double Speech)>();
    var sch = new Chunker((_, st, p, sil, _, sp) => got.Add((st, p.Length / 2.0 / Util.SR, sil, sp)));
    var audio = Talk(8).Concat(Hush(2)).Concat(HushWithClicks(150)).ToArray();
    for (int i = 0; i < audio.Length; i += 3200) sch.Push(audio[i..Math.Min(audio.Length, i + 3200)]);
    sch.Flush();
    Check(got.Count >= 5 && !got[0].Silent && got[0].Speech >= 7 && got.Skip(1).All(c => c.Silent && c.Speech < 0.5),
          "Spraak + lange stilte met klikken: alleen het eerste stuk is spraak (" +
          string.Join(", ", got.Select(c => $"{c.Start:0}s {(c.Silent ? "stil" : "spraak")} {c.Speech:0.0}")) + ")");

    // CheckTranscript: leeg, stilte, verzonnen tekst, herhaling
    var lots = "Dit is een zin die niemand heeft uitgesproken, want het budget voor volgend jaar werd goedgekeurd en de werkgroep " +
               "start in januari met een nieuwe nieuwsbrief voor alle vrijwilligers en het secretariaat.";
    Check(Util.CheckTranscript("", 0.3).Kind == "stil" && Util.CheckTranscript("[stilte]", 1.5).Kind == "stil" && Util.CheckTranscript("[stilte]", 5).Kind == "ruis" && Util.CheckTranscript("[stilte]", -1).Kind == "stil" &&
          Util.CheckTranscript("", 6).Kind == "leeg" && Util.CheckTranscript("", -1).Kind == "leeg",
          "CheckTranscript: leeg bij stilte = stil, leeg bij spraak (of niet gemeten) = mislukt");
    var hall = Util.CheckTranscript("An: " + lots, 0.4);
    Check(hall.Kind == "weggelaten" && !hall.Text.Contains("niemand") && hall.Dropped?.Contains("niemand") == true, "CheckTranscript: veel tekst bij bijna geen spraak wordt weggelaten: " + hall.Text);
    Check(Util.CheckTranscript("An: " + lots, 3).Kind == "verdacht" && Util.CheckTranscript("An: " + lots, 20).Kind == "ok" &&
          Util.CheckTranscript("An: " + lots, -1).Kind == "ok", "CheckTranscript: te veel woorden voor de gemeten spraak = onzeker; genoeg spraak = in orde");
    var loop = Util.CheckTranscript("An: we gaan nu verder met het volgende punt\nAn: we gaan nu verder met het volgende punt\n" +
                                    "An: we gaan nu verder met het volgende punt\nAn: we gaan nu verder met het volgende punt\nBen: ja.", 20);
    Check(loop.Kind == "verdacht" && loop.Text.Split('\n').Length == 3 && loop.Text.EndsWith("Ben: ja."), "CheckTranscript: een zin in een lus wordt ingekort: " + loop.Why);
    // tweede codereview 2.15.0: stille maar echte spraak niet weggooien; een lus op één regel; korte antwoorden
    var quietTalk = Util.CheckTranscript("Ben: " + string.Join(" ", Enumerable.Repeat("we bespreken het budget voor volgend jaar", 4)), 0.8);
    Check(quietTalk.Kind == "verdacht" && quietTalk.Text.Contains("budget"), "CheckTranscript: stille spreker (0,8 s gemeten, veel tekst) blijft staan, als onzeker: " + quietTalk.Kind);
    var oneLine = Util.CheckTranscript("An: We gaan nu verder met het volgende punt. We gaan nu verder met het volgende punt. " +
                                       "We gaan nu verder met het volgende punt. We gaan nu verder met het volgende punt. Goed.", 20);
    Check(oneLine.Kind == "verdacht" && System.Text.RegularExpressions.Regex.Matches(oneLine.Text, "volgende punt").Count == 2 && oneLine.Text.EndsWith("Goed."),
          "CheckTranscript: een zin in een lus op één regel wordt ingekort: " + oneLine.Text);
    Check(Util.CheckTranscript("An: Ja.", 0.0).Kind == "ok" && Util.CheckTranscript("An: [onverstaanbaar]", 0.4).Kind == "ok",
          "CheckTranscript: een kort antwoord of [onverstaanbaar] bij weinig spraak is in orde");
    var shortGot = new List<bool>();
    var shortCh = new Chunker((_, _, _, sil, _, _) => shortGot.Add(sil), 5, 10);
    byte[] Blip(int frames) => Talk(frames / 10.0);
    foreach (var part in new[] { Hush(2), Blip(2), Hush(2), Blip(2), Hush(4),           // stuk 1: twee keer "ja" (0,2 s)
                                 Hush(2), Blip(1), Hush(3), Blip(2), Hush(3) })       // stuk 2: een klik en een klop
        for (int i = 0; i < part.Length; i += 3200) shortCh.Push(part[i..Math.Min(part.Length, i + 3200)]);
    shortCh.Flush();
    Check(shortGot.Count >= 2 && !shortGot[0] && shortGot[1], "Chunker: twee korte antwoorden gaan mee, een klik en een klop niet (" + string.Join(", ", shortGot) + ")");
    // codereview 2.15.0 ronde 2: kort geluid vlak voor de knip, afkortingen, import alles-of-niets
    var endGot = new List<bool>();
    var endCh = new Chunker((_, _, _, sil, _, _) => endGot.Add(sil), 5, 10);
    foreach (var part in new[] { Hush(2), Blip(2), Hush(2), Blip(2) })
        for (int i = 0; i < part.Length; i += 3200) endCh.Push(part[i..Math.Min(part.Length, i + 3200)]);
    endCh.Flush();
    Check(endGot.Count == 1 && !endGot[0], "Chunker: een kort antwoord vlak voor het einde telt mee (" + string.Join(", ", endGot) + ")");
    var abbr = Util.CheckTranscript("An: De vergadering start om 17.30 u. vandaag.\nAn: De vergadering start om 17.30 u. vandaag.\n" +
                                    "An: De vergadering start om 17.30 u. vandaag.\nBen: Dat is bv. de zaal van o.a. de werkgroep.", 20);
    Check(abbr.Kind == "verdacht" && abbr.Text.Split('\n').Length == 3 && !abbr.Text.Contains("\nvandaag") &&
          abbr.Text.EndsWith("Ben: Dat is bv. de zaal van o.a. de werkgroep."), "CheckTranscript: afkortingen en uren breken een zin niet: " + abbr.Text);
    var junk = Path.Combine(dir, "kapot.mp3");
    File.WriteAllBytes(junk, Enumerable.Range(0, 50000).Select(i => (byte)(i * 7919 % 251)).ToArray());
    int junkBlocks = 0;
    string? junkErr = null;
    try { Util.StreamAudioFile(junk, _ => junkBlocks++); } catch (Exception ex) { junkErr = ex.Message; }
    Check(junkErr != null && junkBlocks == 0, "Import: een kapot bestand geeft een fout en levert niets half af (" + junkErr + ")");
    var wav48 = Path.Combine(dir, "stereo48.wav");
    using (var w = new NAudio.Wave.WaveFileWriter(wav48, new NAudio.Wave.WaveFormat(48000, 16, 2)))
        for (int i = 0; i < 48000 * 3; i++) { short v = (short)(8000 * Math.Sin(i * 2 * Math.PI * 440 / 48000)); w.WriteSample(v / 32768f); w.WriteSample(v / 32768f); }
    long wavBytes = 0;
    Util.StreamAudioFile(wav48, b => wavBytes += b.Length);
    Check(Math.Abs(wavBytes / 32000.0 - 3) < 0.1, $"Import: wav 48 kHz stereo per seconde ingelezen ({wavBytes / 32000.0:0.00} s)");
    // codereview ronde 6: de ruisvloer volgt geen spraak (monoloog zonder pauze), wel gelijkmatig geluid (ventilator)
    List<bool> ChunkSilence(byte[] audio)
    {
        var got = new List<bool>();
        var c6 = new Chunker((_, _, _, sil, _, _) => got.Add(sil), 5, 10);
        for (int i = 0; i < audio.Length; i += 3200) c6.Push(audio[i..Math.Min(audio.Length, i + 3200)]);
        c6.Flush();
        return got;
    }
    // spraakachtig: luidheid wisselt drie keer per seconde tussen 25 en 100 %, zonder echte pauze
    var mono = Pcm(180, i => (short)(prnd.Next(-6000, 6000) * (0.625 + 0.375 * Math.Sin(i * 2 * Math.PI * 3 / Util.SR))));
    var monoGot = ChunkSilence(Hush(1).Concat(mono).ToArray());
    Check(monoGot.Count > 10 && monoGot.All(s => !s), $"Chunker: 3 minuten spraak zonder pauze blijft spraak ({monoGot.Count(s => s)} van {monoGot.Count} stukken stil)");
    var fan = Pcm(180, _ => (short)prnd.Next(-1500, 1500));
    var fanGot = ChunkSilence(Hush(2).Concat(Talk(5)).Concat(fan).ToArray());
    Check(fanGot.Count > 10 && !fanGot[0] && fanGot.TakeLast(5).All(s => s), $"Chunker: gelijkmatig geluid (ventilator) wordt na een tijd stilte ({string.Join("", fanGot.Select(s => s ? "s" : "+"))})");
    // ronde 7: echte spraak (proefzin zonder stilte ervoor en erna, 40 keer na elkaar, ook sterk gecomprimeerd zoals bij
    // een speakerphone) blijft spraak; de ruisdetectie mag die niet als gelijkmatig geluid zien
    var assetDir = new DirectoryInfo(AppContext.BaseDirectory);
    while (assetDir != null && !File.Exists(Path.Combine(assetDir.FullName, "Notulist", "Assets", "proefzin.wav"))) assetDir = assetDir.Parent;
    if (assetDir == null) Check(false, "proefzin.wav niet gevonden");
    else
    {
        var zin = Util.ReadPcmFile(Path.Combine(assetDir.FullName, "Notulist", "Assets", "proefzin.wav"));
        int fz = -1, lz = -1;
        for (int i = 0; i + 3200 <= zin.Length; i += 3200)
            if (Util.Rms(zin[i..(i + 3200)]) > 0.02) { if (fz < 0) fz = i; lz = i + 3200; }
        var core = zin[fz..lz];
        var talk40 = Enumerable.Repeat(core, 40).SelectMany(x => x).ToArray();
        var squeezed = new byte[talk40.Length];
        for (int i = 0; i < talk40.Length / 2; i++)
        {
            double v = BitConverter.ToInt16(talk40, i * 2) / 32768.0;
            BitConverter.GetBytes((short)(Math.Sign(v) * Math.Pow(Math.Abs(v), 0.35) * 16000)).CopyTo(squeezed, i * 2);
        }
        var realGot = ChunkSilence(talk40);
        var sqGot = ChunkSilence(squeezed);
        Check(realGot.All(s => !s) && sqGot.All(s => !s),
              $"Chunker: {talk40.Length / 32000.0 / 60:0.0} min echte spraak zonder pauze blijft spraak, ook gecomprimeerd ({realGot.Count(s => s)}+{sqGot.Count(s => s)} stil)");
    }
    // ronde 3: wav-terugval controleert het formaat
    var sw = typeof(Util).GetMethod("StreamWav", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
    string? WavErr(byte[] bytes)
    {
        var p = Path.Combine(dir, "vreemd.wav");
        File.WriteAllBytes(p, bytes);
        try { sw.Invoke(null, new object[] { p, (Action<byte[]>)(_ => { }) }); return null; }
        catch (System.Reflection.TargetInvocationException ex) { return ex.InnerException!.Message; }
    }
    byte[] Riff(params (string Id, byte[] Body)[] chunks)
    {
        var ms = new MemoryStream();
        var bw = new BinaryWriter(ms);
        bw.Write("RIFF"u8); bw.Write(0); bw.Write("WAVE"u8);
        foreach (var (id, body) in chunks) { bw.Write(System.Text.Encoding.ASCII.GetBytes(id)); bw.Write(body.Length); bw.Write(body); }
        return ms.ToArray();
    }
    byte[] Fmt(ushort tag, short chs, int hz, short bitsPer) { var b = new byte[16]; BitConverter.GetBytes(tag).CopyTo(b, 0); BitConverter.GetBytes(chs).CopyTo(b, 2);
        BitConverter.GetBytes(hz).CopyTo(b, 4); BitConverter.GetBytes(bitsPer).CopyTo(b, 14); return b; }
    var someData = new byte[32000];
    Check(WavErr(Riff(("data", someData), ("fmt ", Fmt(1, 2, 48000, 16)))) is string e1 && e1.Contains("formaat") &&
          WavErr(Riff(("fmt ", Fmt(3, 1, 16000, 16)), ("data", someData))) is string e2 && e2.Contains("PCM") &&
          WavErr(Riff(("fmt ", Fmt(1, 1, 16000, 16)), ("data", someData))) == null,
          "Wav-terugval: geluidsgegevens vóór het formaat of geen PCM geeft een fout, gewone wav lukt");
    Check(WavErr(Riff(("fmt ", new byte[] { 1, 0 }), ("data", someData))) is string e3 && e3.Contains("formaat") &&
          WavErr(Riff(("fmt ", Fmt(1, 1, 999999999, 16)), ("data", someData))) is string e4 && e4.Contains("geldig") && WavErr(new byte[] { 1, 2, 3 }) != null,
          "Wav-terugval: te kort formaat, onmogelijke waarden of een te kort bestand geven een fout");

    // eindtranscriptie: een deel met bijna alleen stilte geeft geen 'onvolledig'; verzonnen tekst in stilte wordt weggelaten
    Config.Set("final_group_seconds", 1);
    Config.Set("final_workers", 1);
    static double AudioSeconds(JsonArray parts) =>
        parts.OfType<JsonObject>().Where(o => o.ContainsKey("inlineData"))
             .Select(o => (Convert.FromBase64String(o["inlineData"]!["data"]!.GetValue<string>()).Length - 44) / 2.0 / Util.SR).LastOrDefault();
    Gemini.FakeResponse = (_, parts) => AudioSeconds(parts) switch
    {
        0 => null,
        < 6.5 => ("An: we beginnen met het budget.", "STOP"),     // 6 s spraak
        < 7.5 => ("", "STOP"),                                    // 7 s bijna stilte: leeg antwoord
        _ => ("Ben: " + lots, "STOP"),                            // 8 s stilte: verzonnen tekst
    };
    var sm = new Meeting("Stilte na spraak", "An\nBen", "", null, false);
    sm.AddChunk(0, 0, Talk(6), false, null, 6.0);
    sm.AddChunk(1, 6, Hush(7), false, null, 0.4);
    sm.AddChunk(2, 13, Hush(8), false, null, 0.3);
    await IdleP(sm);
    var live = sm.Snapshot().Chunks;
    Check(live.All(c => c.Status == "klaar") && live[1].Text == "" && live[2].Text == "" && live[0].Text.Contains("budget"),
          "Live: stilte zonder fout, verzonnen tekst niet overgenomen (" + string.Join(" | ", live.Select(c => c.Status + ":" + c.Text)) + ")");
    sm.Finalize(null);
    await IdleP(sm);
    var smd = sm.TranscriptMarkdown();
    Check(sm.Snapshot().Final.Progress == "Klaar" && !smd.Contains(Meeting.IncompleteMark) && sm.TranscriptWarning() is null,
          "Eindtranscriptie: lange stilte na de laatste spreker is geen ontbrekend stuk (" + sm.Snapshot().Final.Progress + ")");
    Check(smd.Contains("[stilte]") && smd.Contains("*Stilte: tekst van de AI weggelaten bij 00:13") && smd.Contains("> *Weggelaten, vermoedelijk verzonnen") &&
          smd.Contains("niemand") && !sm.TranscriptText().Contains("niemand") && !sm.TranscriptText().Contains("weggelaten"), "Eindtranscriptie: verzonnen tekst in stilte weggelaten en gemeld, niet in de opdracht voor het verslag");

    // PT04: onvolledige transcriptie, dan geslaagd opnieuw transcriberen: de waarschuwing verdwijnt ook uit het nieuwe verslag
    bool failSecond = true;
    Gemini.FakeResponse = (_, parts) => AudioSeconds(parts) switch
    {
        0 => null,
        < 6.5 => ("An: eerste deel over het budget.", "STOP"),
        _ => failSecond ? ("", "SAFETY") : ("Ben: tweede deel over de planning.", "STOP"),
    };
    var rm = new Meeting("Opnieuw transcriberen", "An\nBen", "", null, false);
    rm.AddChunk(0, 0, Talk(6), false, null, 6.0);
    rm.AddChunk(1, 6, Talk(7), false, null, 7.0);
    await IdleP(rm);
    rm.Finalize("verslag");
    await IdleP(rm);
    bool warnedFirst = rm.TranscriptWarning() != null && rm.DocumentText("verslag").Contains("onvolledige transcriptie");
    failSecond = false;
    rm.RedoTranscript();
    await IdleP(rm);
    rm.MakeDocument("verslag");
    await IdleP(rm);
    Check(warnedFirst && rm.TranscriptWarning() is null && !rm.DocumentText("verslag").Contains("onvolledige transcriptie") &&
          File.Exists(Path.Combine(rm.Dir, "transcriptie.vorige.md")),
          "Opnieuw transcriberen na een onvolledige transcriptie: nieuw verslag zonder de oude waarschuwing");
    Gemini.FakeResponse = null;
    rm.Close();
    sm.Close();

    // PT05: na het stoppen geen live-aanvragen meer zolang de eindtranscriptie loopt (en daarna niet meer nodig)
    var calls = new System.Collections.Concurrent.ConcurrentQueue<string>();
    Gemini.FakeResponse = (model, _) => { calls.Enqueue(model); return null; };
    Config.Set("live_model", "live-test");
    Config.Set("final_model", "eind-test");
    Gemini.FakeOffline = true;
    var lm2 = new Meeting("Live na stoppen", "An", "", null, false);
    for (int i = 0; i < 4; i++) lm2.AddChunk(i, i * 6, Talk(6), false, null, 6.0);
    for (int i = 0; i < 50 && lm2.Snapshot().NetDown is null; i++) await Task.Delay(100);
    lm2.Finalize(null);                                  // wacht op het netwerk; de live-stukken ook
    await Task.Delay(400);
    while (calls.TryDequeue(out _)) { }
    Gemini.FakeOffline = false;
    await IdleP(lm2);
    for (int i = 0; i < 30 && lm2.Snapshot().Pending > 0; i++) await Task.Delay(100);
    var models = calls.ToList();
    Check(lm2.Snapshot().Final.Status == "klaar" && models.Contains("eind-test") && !models.Contains("live-test") && lm2.Snapshot().Pending == 0,
          $"Na het stoppen: alleen de eindtranscriptie stuurt aanvragen ({string.Join(", ", models.GroupBy(x => x).Select(g => g.Key + "×" + g.Count()))})");
    Gemini.FakeResponse = null;
    lm2.Close();
    var lm2o = Meeting.Open(lm2.Dir);
    Check(lm2o.Snapshot().Chunks.All(c => c.Status == "klaar"), "Heropenen na de eindtranscriptie: geen live-stukken als fout (" + string.Join(", ", lm2o.Snapshot().Chunks.Select(c => c.Status)) + ")");
    lm2o.Close();
    Config.Set("live_model", Config.Default("live_model")!);
    Config.Set("final_model", Config.Default("final_model")!);
    Config.Set("final_group_seconds", Config.Default("final_group_seconds")!);

    // praktijklog 18/12: Gemini traag (40-90 s per stuk), live liep steeds verder achter
    Config.Set("live_model", "live-achter");
    Config.Set("live_workers", 1);
    Config.Set("live_max_lag", 1);
    Gemini.FakeResponse = (model, _) => { if (model == "live-achter") Thread.Sleep(1500); return ("An: tekst.", "STOP"); };
    var bm = new Meeting("Live achter", "An", "", null, false);
    for (int i = 0; i < 6; i++) bm.AddChunk(i, i * 6, Talk(6), false, null, 6.0);
    for (int i = 0; i < 200 && bm.Snapshot().Chunks.Any(c => c.Status != "klaar"); i++) await Task.Delay(100);
    await Task.Delay(500);                                 // de logregel komt net na de status "klaar"
    var order = LogLines().Select(l => System.Text.RegularExpressions.Regex.Match(l, @"live #(\d+) \(.*live-achter\)"))
        .Where(x => x.Success).Select(x => int.Parse(x.Groups[1].Value)).ToList();
    Check(order.Count == 6 && order[0] == 0 && order[1] == 5 && bm.Snapshot().Chunks.All(c => c.Status == "klaar"),
          "Live achter: eerst het nieuwste stuk, de oudere daarna (volgorde " + string.Join(",", order) + ")");
    var bmInfo = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(bm.Dir, "info.json")))!;
    Check(bmInfo["verbruik"]?["live_aanvragen"]?.GetValue<int>() >= 5,
          "Verbruik wordt tijdens de opname tussendoor bewaard (overleeft een crash): " + bmInfo["verbruik"]?.ToJsonString());
    bm.Close();
    Gemini.FakeResponse = null;
    foreach (var k in new[] { "live_model", "live_workers", "live_max_lag" }) Config.Set(k, Config.Default(k)!);
    Check(Meeting.NextLiveTimeout(45, 70, false) == 105 && Meeting.NextLiveTimeout(105, 10, false) == 94.5 &&
          Meeting.NextLiveTimeout(45, 10, false) == 45 && Meeting.NextLiveTimeout(45, null, true) == 58.5 &&
          Meeting.NextLiveTimeout(110, null, true) == 120 && Meeting.NextLiveTimeout(45, 200, false) == 120,
          "Live-time-out: langer na een traag antwoord of een time-out, zakt daarna terug, tussen 45 en 120 s");
    Check(AiException.Cause(new AiException("Netwerkfout of time-out: time-out na 45 s", true)) == "time-out",
          "Oorzaak: een verlopen live-aanvraag heet time-out, niet geen verbinding");
    Check(!Util.MicSilenceWarns(true, 3) && Util.MicSilenceWarns(true, 30) && Util.MicSilenceWarns(false, 0),
          "Microfoonwaarschuwing: niet terwijl de anderen online praten, wel als iedereen zwijgt of zonder online vergadering");

    // PT09: opname zonder live-transcriptie (instelling, per reeks aan te passen)
    Check(Config.Bool("live_transcription") && Config.Bool("assistant_on") && Series.Current == "" && Series.Bool("live_transcription"),
          "Live-transcriptie en assistent staan standaard aan; losse vergaderingen volgen de instelling");
    Config.Set("live_transcription", false);
    Check(!Series.Bool("live_transcription"), "Losse vergadering: instelling live-transcriptie uit wordt gevolgd");
    Series.Create("Reeks live", "");
    Check(!Series.Bool("live_transcription", "Reeks live"), "Nieuwe reeks neemt de huidige instelling over");
    Series.Set("Reeks live", "live_transcription", true);
    Check(Series.Bool("live_transcription", "Reeks live") && !Series.Bool("live_transcription"), "Per reeks aan te passen, los van de instelling");
    Series.Delete("Reeks live");
    Config.Set("live_transcription", true);
    var nlCalls = new System.Collections.Concurrent.ConcurrentQueue<string>();
    Config.Set("live_model", "live-nl");
    Config.Set("final_model", "eind-nl");
    Gemini.FakeResponse = (model, _) => { nlCalls.Enqueue(model); return model == "eind-nl" ? ("An: alles in één keer.", "STOP") : null; };
    var nl = new Meeting("Zonder live", "An", "", null, false) { Live = false };
    for (int i = 0; i < 3; i++) nl.AddChunk(i, i * 6, Talk(6), false, null, 6.0);
    await Task.Delay(800);
    bool quiet = nlCalls.IsEmpty && nl.Snapshot().Chunks.All(c => c.Status == "opgenomen") && nl.Snapshot().Pending == 0;
    nl.Finalize(null);
    await IdleP(nl);
    var nls = nl.Snapshot();
    var usage = nl.Usage();
    Check(quiet && nls.Final.Status == "klaar" && !nlCalls.Contains("live-nl") && nlCalls.Contains("eind-nl") &&
          nls.Chunks.All(c => c.Status == "klaar" && c.Replaced) && usage.LiveCalls == 0 && usage.FinalCalls > 0 && Math.Abs(usage.FinalAudio - 18) < 0.5 &&
          File.ReadAllText(nl.TranscriptPath).Contains("alles in één keer"),
          $"Zonder live-transcriptie: geen live-aanvragen, na het stoppen één eindtranscriptie (live {usage.LiveCalls}, eind {usage.FinalCalls}, {usage.FinalAudio:0} s)");
    Check(LogLines().Any(l => l.Contains("eind: Eindtranscriptie: 1/1 delen klaar")) &&
          LogLines().Any(l => l.Contains("verbruik: live 0 aanvragen") && l.Contains("zonder live-transcriptie")),
          "Eindvoortgang in delen, verbruik per fase in het logboek");
    nl.Close();
    var nlo = Meeting.Open(nl.Dir);
    var info = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(nl.Dir, "info.json")))!;
    Check(!nlo.Live && nlo.Snapshot().Chunks.All(c => c.Status == "klaar" && c.Replaced) && info["verbruik"]?["eind_aanvragen"]?.GetValue<int>() > 0,
          "Heropend: keuze zonder live bewaard, stukken staan in de eindtranscriptie, verbruik in info.json");
    nlo.Close();
    // review 2.16.0: een stuk in een vergadering zonder live gaat nooit live, ook niet via Opnieuw of geredde audio;
    // herstel bij het openen komt ook op schijf
    var nl2 = new Meeting("Zonder live 2", "An", "", null, false) { Live = false };
    nl2.SaveInfo();
    nl2.AddChunk(0, 0, Talk(6), false, null, 6.0);
    nl2.Close();
    var meta0 = Path.Combine(nl2.Dir, "stukken", "00000.json");
    File.WriteAllText(meta0, File.ReadAllText(meta0).Replace("\"opgenomen\"", "\"wachtrij\""));
    nlCalls.Clear();
    var nl2o = Meeting.Open(nl2.Dir, resume: true);
    nl2o.Retry(0);
    await Task.Delay(600);
    Check(!nl2o.Live && nlCalls.IsEmpty && nl2o.Snapshot().Chunks[0].Status == "opgenomen" && File.ReadAllText(meta0).Contains("\"opgenomen\""),
          "Zonder live: herstel na een crash stuurt niets live, wachtende stukken worden weer opgenomen (ook op schijf)");
    nl2o.Close();
    File.WriteAllText(Path.Combine(nlo.Dir, "stukken", "00001.json"),
        File.ReadAllText(Path.Combine(nlo.Dir, "stukken", "00001.json")).Replace("\"klaar\"", "\"opgenomen\"").Replace("\"vervangen\": true", "\"vervangen\": false"));
    Meeting.Open(nlo.Dir).Close();
    var meta1 = File.ReadAllText(Path.Combine(nlo.Dir, "stukken", "00001.json"));
    Check(meta1.Contains("\"klaar\"") && meta1.Contains("\"vervangen\""), "Heropenen met eindtranscriptie: herstelde stukstatus wordt bewaard");
    File.Delete(Path.Combine(nlo.Dir, "stukken", "00002.json"));      // zoals een oude vergadering zonder gegevens per stuk
    var old = Meeting.Open(nlo.Dir);
    Check(old.Snapshot().Chunks.First(c => c.Seq == 2).Replaced && File.Exists(Path.Combine(nlo.Dir, "stukken", "00002.json")),
          "Oude vergadering met eindtranscriptie: stukken zonder gegevens staan in de eindtranscriptie, niet als geen spraak");
    old.Close();
    // met live: mislukte eindtranscriptie-delen tellen in de voortgang
    Gemini.FakeResponse = (model, _) => model == "eind-nl" ? ("", "SAFETY") : ("An: live.", "STOP");
    Config.Set("final_group_seconds", 6);
    var fl = new Meeting("Deel mislukt", "An", "", null, false);
    for (int i = 0; i < 2; i++) fl.AddChunk(i, i * 6, Talk(6), false, null, 6.0);
    await IdleP(fl);
    fl.Finalize(null);
    await IdleP(fl);
    Check(LogLines().Any(l => l.Contains("delen klaar, 2 mislukt (daar komt de live-tekst)")),
          "Eindvoortgang toont het aantal mislukte delen");
    fl.Close();
    Gemini.FakeResponse = null;
    foreach (var k in new[] { "live_model", "final_model", "final_group_seconds" }) Config.Set(k, Config.Default(k)!);
    Config.Set("final_workers", Config.Default("final_workers")!);

    // PT02: oorzaak van een tijdelijke fout
    var c503 = new AiException("HTTP 503 UNAVAILABLE: The model is overloaded due to high demand.", true);
    var c429 = new AiException("HTTP 429 RESOURCE_EXHAUSTED: rate limit", true);
    var cto = new AiException("Netwerkfout of time-out: The request was canceled due to the configured HttpClient.Timeout of 45 seconds elapsing.", true);
    var cnet = new AiException("Netwerkfout of time-out: No such host is known. (generativelanguage.googleapis.com:443)", true);
    var cq = new AiException("HTTP 402 RESOURCE_EXHAUSTED: credits depleted", true, quota: true);
    Check(AiException.Cause(c503) == "overbelast" && AiException.Cause(c429) == "te veel" && AiException.Cause(cto) == "time-out" &&
          AiException.Cause(cnet) == "netwerk" && AiException.Cause(cq) == "quotum" &&
          AiException.CauseText("overbelast").Contains("overbelast") && AiException.CauseText(null).StartsWith("Geen verbinding"),
          $"Oorzaak van een tijdelijke fout: {AiException.Cause(c503)}, {AiException.Cause(c429)}, {AiException.Cause(cto)}, {AiException.Cause(cnet)}, {AiException.Cause(cq)}");

    // PT01: modellen voor een nieuwe Google-sleutel
    Check(Config.Default("final_model")!.ToString() == "gemini-3.8-flash" && Config.Default("summary_model")!.ToString() == "gemini-3.8-flash",
          "Standaardmodellen eindtranscriptie en verslag: gemini-3.8-flash");
    var newKey = new HashSet<string> { "gemini-2.5-pro", "gemini-3.5-flash", "gemini-3.7-flash", "gemini-3.8-flash" };
    Check(Health.Replacement("final_model", "gemini-2.5-pro", newKey) == "gemini-3.8-flash" &&
          Health.Replacement("final_model", "gemini-3.8-flash", newKey) == "gemini-3.7-flash" &&
          Health.Replacement("live_model", "gemini-3.5-flash", new HashSet<string> { "gemini-3.6-flash" }) == "gemini-3.6-flash" &&
          Health.Replacement("final_model", "x", new HashSet<string>()) is null,
          "Vervangmodel: standaard als het werkt, anders het nieuwste beschikbare");

    // actiepunten alleen bij een concrete afspraak: een instelling, standaard uit
    var am5 = new Meeting("Actieregel", "An", "", null, false);
    var offRep = Prompts.Report(am5, "An: we zouden eens moeten nadenken over HOAH.");
    Config.Set("actions_strict", true);
    var onRep = Prompts.Report(am5, "An: we zouden eens moeten nadenken over HOAH.");
    var onSum = Prompts.Summary(am5, "An: x");
    Config.Set("actions_strict", false);
    Check(!Config.Bool("actions_strict") && !offRep.Contains("Een actiepunt is alleen") && Prompts.Summary(am5, "An: x").Contains("Neem ALLE toezeggingen op") &&
          onRep.Contains("Een actiepunt is alleen een concrete opdracht of toezegging") && onRep.Contains("Geen actiepunten afgesproken") &&
          onSum.Contains("Een actiepunt is alleen"),
          "Instelling actiepunten alleen bij een concrete afspraak: standaard uit, aan = regel in verslag en samenvatting");
    am5.Close();

    // agenda: leeg "Aanwezig:", lege regel, genummerde agenda
    var aw = string.Join(" | ", Parse.AgendaItems("Agenda\nAanwezig:\n\n1. Opening\n2. Budget\n3. Varia").Select(x => x.Text));
    var bl = string.Join(" | ", Parse.AgendaItems("Agenda\n1. Opening\n2. Budget\n\nBijlagen:\n\n1. Financieel verslag\n2. Presentatie").Select(x => x.Text));
    Check(aw == "1. Opening | 2. Budget | 3. Varia" && bl == "1. Opening | 2. Budget", $"Leeg 'Aanwezig:' verbergt de agenda niet ({aw}); bijlagen blijven weg ({bl})");

    // PT06: geluid uit een mp4-bestand (zonder ffmpeg)
    var mp4 = Path.Combine(Path.GetTempPath(), "notulist-test-" + Guid.NewGuid().ToString("N") + ".mp4");
    try
    {
        var fmt = new NAudio.Wave.WaveFormat(44100, 16, 2);
        var tone = new byte[fmt.AverageBytesPerSecond * 3];
        for (int i = 0; i < tone.Length / 4; i++)
        {
            var v = (short)(8000 * Math.Sin(2 * Math.PI * 440 * i / 44100.0));
            BitConverter.TryWriteBytes(tone.AsSpan(i * 4), v);
            BitConverter.TryWriteBytes(tone.AsSpan(i * 4 + 2), v);
        }
        NAudio.MediaFoundation.MediaFoundationApi.Startup();
        using (var src = new NAudio.Wave.RawSourceWaveStream(new MemoryStream(tone), fmt))
            NAudio.Wave.MediaFoundationEncoder.EncodeToAac(src, mp4, 128000);
        var mp4pcm = Util.LoadAudioFile(mp4);
        var secs = mp4pcm.Length / 2.0 / Util.SR;
        Check(secs > 2.8 && secs < 3.3 && Util.Rms(mp4pcm) > 0.05, $"MP4: geluid ingelezen zonder ffmpeg ({secs:0.00} s, 16 kHz mono)");
    }
    finally { try { File.Delete(mp4); } catch { } }
}
Environment.SetEnvironmentVariable("NOTULIST_FAKE", fakeWas5i);

Console.WriteLine(fails == 0 ? "\nALLES OK" : $"\n{fails} FOUT(EN)");
return fails;

// logboek lezen terwijl de app er nog in schrijft (File.ReadAllLines eist dat niemand schrijft)
static string[] LogLines()
{
    using var fs = new FileStream(Log.FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
    using var r = new StreamReader(fs);
    return r.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.TrimEnd('\r')).ToArray();
}
