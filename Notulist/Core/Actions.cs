using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Notulist;

/// <summary>Een actiepunt of beslissing, met eigenaar en termijn. Open acties gaan mee naar de volgende vergadering.</summary>
public class ActionItem
{
    public string Id = Guid.NewGuid().ToString("N")[..8];
    public string Soort = "actie";            // actie | beslissing
    public string Wat = "", Wie = "", Tegen = "";
    public string Status = "open";            // open | lopend | afgerond (alleen voor acties)
    public string Opmerking = "";             // bv. stand van zaken bij de opvolging
    public string Sinds = "";                 // datum van de vergadering waar het ontstond (dd-MM-yyyy)
    public string Bron = "";                  // titel van die vergadering
    public bool Overgenomen;                  // uit een vorige vergadering
    public bool Bewerkt;                      // door de gebruiker aangepast: niet overschrijven bij opnieuw ophalen

    public bool IsOpen => Soort == "actie" && Status != "afgerond";

    public JsonObject ToJson() => new()
    {
        ["id"] = Id, ["soort"] = Soort, ["wat"] = Wat, ["wie"] = Wie, ["tegen"] = Tegen, ["status"] = Status,
        ["opmerking"] = Opmerking, ["sinds"] = Sinds, ["bron"] = Bron, ["overgenomen"] = Overgenomen, ["bewerkt"] = Bewerkt,
    };

    public static ActionItem FromJson(JsonNode n)
    {
        string S(string k) => n[k] is JsonValue v && v.TryGetValue<string>(out var s) ? s.Trim() : "";
        bool B(string k) => n[k] is JsonValue v && v.TryGetValue<bool>(out var b) && b;
        var a = new ActionItem
        {
            Soort = S("soort") == "beslissing" ? "beslissing" : "actie", Wat = S("wat"), Wie = S("wie"), Tegen = S("tegen"),
            Status = S("status") is "lopend" or "afgerond" ? S("status") : "open", Opmerking = S("opmerking"),
            Sinds = S("sinds"), Bron = S("bron"), Overgenomen = B("overgenomen"), Bewerkt = B("bewerkt"),
        };
        if (S("id") != "") a.Id = S("id");
        return a;
    }

    public ActionItem Copy() => (ActionItem)MemberwiseClone();
}

public static class Actions
{
    public static string PathIn(string dir) => System.IO.Path.Combine(dir, "acties.json");

    public static List<ActionItem> Load(string dir)
    {
        try
        {
            if (File.Exists(PathIn(dir)) && JsonNode.Parse(File.ReadAllText(PathIn(dir))) is JsonArray a)
                return a.Where(x => x != null).Select(x => ActionItem.FromJson(x!)).ToList();
        }
        catch (Exception e) { Log.Write("acties.json onleesbaar: " + e.Message); }
        return new();
    }

    /// <summary>acties.json (voor de app) en acties.md (om te lezen of te kopiëren).</summary>
    public static void Save(string dir, IEnumerable<ActionItem> items, string title = "")
    {
        var list = items.ToList();
        Util.WriteAtomic(PathIn(dir), Util.Json(new JsonArray(list.Select(x => (JsonNode)x.ToJson()).ToArray())));
        Util.WriteAtomic(System.IO.Path.Combine(dir, "acties.md"), Markdown(list, title));
    }

    public static string Markdown(List<ActionItem> list, string title = "")
    {
        static string C(string s) => s.Replace("|", "/").Replace("\n", " ");
        var sb = new StringBuilder(title != "" ? $"# Acties en beslissingen: {title}\n\n" : "");
        var acts = list.Where(x => x.Soort == "actie").ToList();
        if (acts.Count > 0)
        {
            sb.Append("### Actiepunten\n\n| Wie | Wat | Tegen wanneer | Status | Sinds |\n|---|---|---|---|---|\n");
            foreach (var a in acts)
                sb.Append($"| {C(a.Wie)} | {C(a.Wat)}{(a.Opmerking != "" ? " (" + C(a.Opmerking) + ")" : "")} | {C(a.Tegen)} | {a.Status} | {C(a.Sinds)} |\n");
            sb.Append('\n');
        }
        var dec = list.Where(x => x.Soort == "beslissing").ToList();
        if (dec.Count > 0)
        {
            sb.Append("### Beslissingen\n\n");
            foreach (var d in dec) sb.Append($"- {d.Wat}\n");
        }
        return sb.ToString();
    }

    /// <summary>Open acties uit een vorige vergadering, klaar om mee te nemen.</summary>
    public static List<ActionItem> CarryOver(string? prevDir)
    {
        if (prevDir is null || !Directory.Exists(prevDir)) return new();
        return Load(prevDir).Where(x => x.IsOpen).Select(x =>
        {
            var c = x.Copy();
            c.Overgenomen = true;
            c.Bewerkt = false;
            return c;
        }).ToList();
    }

    /// <summary>
    /// Acties en beslissingen uit het verslag of de samenvatting halen (Gemini, JSON), en de stand van zaken van de
    /// meegenomen acties bijwerken. Wat de gebruiker zelf aanpaste (Bewerkt), blijft staan.
    /// </summary>
    public static async Task<List<ActionItem>> Extract(Meeting m, string document, List<ActionItem> current, string? writer = null)
    {
        writer ??= Config.Str("writer");
        var carried = current.Where(x => x.Overgenomen).ToList();
        var prompt = new StringBuilder(
            "Hieronder staat het verslag van een vergadering. Haal er alle actiepunten en beslissingen uit als JSON:\n" +
            "{\"nieuw\": [{\"soort\": \"actie\" of \"beslissing\", \"wat\": \"...\", \"wie\": \"naam of leeg\", " +
            "\"tegen\": \"termijn zoals in het verslag, of leeg\"}], " +
            "\"opvolging\": [{\"id\": \"...\", \"status\": \"open\" | \"lopend\" | \"afgerond\", \"opmerking\": \"korte stand van zaken\"}]}\n" +
            "Regels: één item per actiepunt of beslissing; 'wat' kort en volledig (wat moet er gebeuren, of wat werd beslist); " +
            "'wie' alleen de naam (meerdere namen met komma's); verzin niets. " +
            (Prompts.StrictActions
                ? Prompts.ActionRule.Replace("schrijf dan \"Geen actiepunten afgesproken.\" en verzin er geen", "geef dan geen acties") +
                  " Een beslissing is alleen wat de vergadering echt besliste of goedkeurde. "
                : "") +
            "Neem acties die al in de lijst " +
            "OPENSTAANDE ACTIES staan NIET op bij 'nieuw', maar geef ze bij 'opvolging' (zelfde id). Wordt een openstaande " +
            "actie niet vermeld, laat ze dan weg uit 'opvolging'. Niets anders dan de JSON.\n");
        if (carried.Count > 0)
        {
            prompt.Append("\n=== OPENSTAANDE ACTIES ===\n");
            foreach (var c in carried)
                prompt.Append($"- id {c.Id}: {c.Wie}: {c.Wat}{(c.Tegen != "" ? " (tegen " + c.Tegen + ")" : "")} [{c.Status}]\n");
        }
        prompt.Append("\n=== VERSLAG ===\n").Append(document);
        var fake = "{\"nieuw\": [{\"soort\": \"actie\", \"wat\": \"(testmodus) offerte maken\", \"wie\": \"An\", \"tegen\": \"volgende week\"}, " +
                   "{\"soort\": \"beslissing\", \"wat\": \"(testmodus) budget goedgekeurd\"}], \"opvolging\": [" +
                   string.Join(",", carried.Take(1).Select(c => $"{{\"id\": \"{c.Id}\", \"status\": \"afgerond\", \"opmerking\": \"(testmodus) gedaan\"}}")) + "]}";
        // dezelfde dienst als die het verslag schreef: het verslag (met notities, agenda, vorig verslag) gaat niet
        // ongevraagd naar een tweede dienst
        string outp;
        bool cut;
        if (writer == "claude")
        {
            outp = await Claude.Write(prompt.ToString(), effort: "low", maxTokens: 8192, fake: fake);
            cut = outp.EndsWith(Claude.Truncated);
        }
        else if (writer == "openai")
        {
            outp = await ChatGpt.Write(prompt.ToString(), effort: "low", maxTokens: 8192, fake: fake);
            cut = outp.EndsWith(Claude.Truncated);
        }
        else
        {
            string finish;
            (outp, finish) = await Gemini.GenerateFull(Config.Str("live_model"), new JsonArray(Gemini.Text(prompt.ToString())),
                                                       thinking: 1024, timeoutSec: 120, maxTokens: 8192, json: true, fake: fake);
            cut = finish == "MAX_TOKENS";
        }
        // afgekapte JSON kan geldig lijken (bv. een korte lijst "nieuw") en zou dan acties laten verdwijnen
        if (cut) throw new AiException("Acties: het antwoord is afgekapt (maximale lengte).");
        return Merge(m, current, outp);
    }

    public static List<ActionItem> Merge(Meeting m, List<ActionItem> current, string json)
    {
        // Eerst nakijken, dan pas vervangen: een antwoord zonder geldige JSON, of zonder de lijsten "nieuw" en
        // "opvolging", is een fout. Anders zou een mislukte aanvraag de bestaande acties stilzwijgend wissen.
        var mt = Regex.Match(json, @"\{.*\}", RegexOptions.Singleline);
        JsonNode? d;
        try { d = mt.Success ? JsonNode.Parse(mt.Value) : null; }
        catch (Exception e) { throw new AiException("Acties: het antwoord is geen geldige JSON (" + e.Message + ")."); }
        // "nieuw" moet er altijd zijn; "opvolging" zodra er overgenomen acties zijn (anders verdwijnt hun stand)
        if (d is not JsonObject o || o["nieuw"] is not JsonArray)
            throw new AiException("Acties: het antwoord bevat geen lijst met acties.");
        if (o["opvolging"] is not (null or JsonArray) || o["opvolging"] is null && current.Any(x => x.Overgenomen))
            throw new AiException("Acties: het antwoord is onvolledig (de opvolging van de openstaande acties ontbreekt).");
        var result = new List<ActionItem>();
        // dubbele id's in de opvolging: de eerste telt
        var updates = (d["opvolging"] as JsonArray ?? new JsonArray()).OfType<JsonObject>()
            .GroupBy(x => x["id"]?.ToString() ?? "", StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => (JsonNode)g.First(), StringComparer.Ordinal);
        foreach (var c in current.Where(x => x.Overgenomen))
        {
            var c2 = c.Copy();
            if (!c2.Bewerkt && updates.TryGetValue(c2.Id, out var u))
            {
                var st = u["status"]?.ToString() ?? "";
                if (st is "open" or "lopend" or "afgerond") c2.Status = st;
                c2.Opmerking = u["opmerking"]?.ToString()?.Trim() ?? "";
            }
            result.Add(c2);
        }
        var kept = current.Where(x => !x.Overgenomen && x.Bewerkt).ToList();
        result.AddRange(kept);
        static string Key(string s) => Regex.Replace(s.ToLowerInvariant(), @"\W+", "");
        var seen = kept.Select(x => Key(x.Wat)).ToHashSet();
        foreach (var n in d["nieuw"] as JsonArray ?? new JsonArray())
        {
            if (n is not JsonObject) continue;
            var a = ActionItem.FromJson(n);
            if (a.Wat == "" || !seen.Add(Key(a.Wat))) continue;
            a.Sinds = m.Created.ToString("dd-MM-yyyy");
            a.Bron = m.Title;
            a.Id = Guid.NewGuid().ToString("N")[..8];
            result.Add(a);
        }
        return result;
    }
}
