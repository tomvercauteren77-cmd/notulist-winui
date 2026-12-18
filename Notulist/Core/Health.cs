using System.Diagnostics;
using System.Net;
using System.Text.Json.Nodes;

namespace Notulist;

/// <summary>
/// Controle bij het opstarten (op de achtergrond): wordt de Gemini-sleutel aanvaard, bestaan de gekozen modellen nog
/// bij Google, Anthropic en OpenAI, en lukt een echte proeftranscriptie van een kort gesproken zinnetje (Assets\proefzin.wav)?
/// Zo blijkt een verdwenen model (bv. een preview dat Google intrekt) meteen, en niet pas na de vergadering.
/// </summary>
public static class Health
{
    /// <param name="ConfigKey">instelling die naar haar standaardwaarde terug kan om het probleem op te lossen</param>
    /// <param name="Model">het model dat niet werkt: ook andere instellingen met dit model gaan dan terug naar de standaard</param>
    /// <param name="Replacement">model dat de app met één klik kan instellen voor <paramref name="ConfigKey"/></param>
    public record Problem(string Text, string? ConfigKey = null, string? Model = null, string? Replacement = null);

    /// <summary>Gemini-modellen van nieuw naar oud: vervanging als een model niet (meer) beschikbaar is.</summary>
    public static readonly string[] GeminiPreferred =
        ["gemini-3.8-flash", "gemini-3.7-flash", "gemini-3.6-flash", "gemini-3.5-flash", "gemini-flash-latest"];

    /// <summary>
    /// Vervanging voor een model dat niet (meer) werkt: het standaardmodel als dat beschikbaar is en niet zelf het
    /// probleem is, anders het nieuwste beschikbare uit <see cref="GeminiPreferred"/>; null als er geen is.
    /// </summary>
    public static string? Replacement(string key, string broken, ISet<string> available, IEnumerable<string>? alsoBroken = null)
    {
        var bad = new HashSet<string>(alsoBroken ?? []) { broken };
        var def = Config.Default(key) is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
        if (def != null && !bad.Contains(def) && available.Contains(def)) return def;
        return GeminiRoles.Any(r => r.Key == key) ? GeminiPreferred.FirstOrDefault(x => !bad.Contains(x) && available.Contains(x)) : null;
    }

    /// <param name="Offline">Gemini was niet bereikbaar (netwerk of drukte): niets kunnen controleren</param>
    public record Report(List<Problem> Problems, List<string> Passed, bool Offline);

    public static readonly (string Key, string Label)[] GeminiRoles =
    [
        ("live_model", "live-transcriptie en acties"),
        ("final_model", "eindtranscriptie"),
        ("summary_model", "samenvatting/verslag"),
    ];

    static readonly (string Key, string Label)[] ClaudeRoles =
    [
        ("claude_model", "samenvatting/verslag"),
        ("assistant_model", "assistent"),
    ];

    static readonly (string Key, string Label)[] OpenAIRoles =
    [
        ("openai_model", "samenvatting/verslag"),
        ("assistant_model", "assistent"),
    ];

    /// <summary>Woorden die in de proeftranscriptie terug moeten komen (minstens 3 van de 4).</summary>
    static readonly string[] Expected = ["proef", "transcriptie", "notulist", "zonnig"];

    const string Prompt = "Schrijf letterlijk uit wat er in deze opname in het Nederlands gezegd wordt. Alleen de tekst, " +
                          "zonder sprekernamen, tijden of uitleg.";

    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };

    public static bool TranscriptOk(string text)
    {
        var t = text.ToLowerInvariant();
        return Expected.Count(t.Contains) >= 3;
    }

    /// <summary>Gekozen Gemini-modellen die niet (meer) in de lijst van Google staan.</summary>
    public static List<Problem> MissingModels(ISet<string> available, Func<string, string> setting) =>
        Missing(available, setting, GeminiRoles, "Gemini", "Google");

    static List<Problem> Missing(ISet<string> available, Func<string, string> setting,
                                 (string Key, string Label)[] roles, string kind, string vendor)
    {
        var list = new List<Problem>();
        foreach (var (k, label) in roles)
        {
            var m = setting(k);
            if (m == "" || available.Contains(m)) continue;
            var alt = Replacement(k, m, available);
            list.Add(new($"Het {kind}-model '{m}' ({label}) bestaat niet meer bij {vendor}." +
                         (alt != null ? $" Voorstel: {alt}." : " Kies een ander model bij Instellingen."),
                         alt != null ? k : null, m, alt));
        }
        return list;
    }

    /// <summary>Alle Gemini-modellen die generateContent kennen, zonder "models/".</summary>
    public static async Task<HashSet<string>> GeminiModels(string key, CancellationToken ct = default)
    {
        var set = new HashSet<string>();
        string? page = null;
        do
        {
            var url = "https://generativelanguage.googleapis.com/v1beta/models?pageSize=1000" +
                      (page is null ? "" : "&pageToken=" + Uri.EscapeDataString(page));
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.Add("x-goog-api-key", key);
            var data = await Send(req, ct);
            foreach (var m in data["models"]?.AsArray() ?? new JsonArray())
                if (m?["supportedGenerationMethods"]?.AsArray().Any(x => x?.GetValue<string>() == "generateContent") == true)
                    set.Add((m["name"]?.GetValue<string>() ?? "").Replace("models/", ""));
            page = data["nextPageToken"]?.GetValue<string>() is { Length: > 0 } p ? p : null;
        } while (page != null);
        return set;
    }

    /// <summary>Alle Claude-modellen die de sleutel mag gebruiken.</summary>
    public static async Task<HashSet<string>> ClaudeModels(string key, CancellationToken ct = default)
    {
        var set = new HashSet<string>();
        string? after = null;
        do
        {
            var url = "https://api.anthropic.com/v1/models?limit=1000" + (after is null ? "" : "&after_id=" + Uri.EscapeDataString(after));
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.Add("x-api-key", key);
            req.Headers.Add("anthropic-version", "2023-06-01");
            var data = await Send(req, ct);
            foreach (var m in data["data"]?.AsArray() ?? new JsonArray())
                if (m?["id"]?.GetValue<string>() is { Length: > 0 } id) set.Add(id);
            after = data["has_more"]?.GetValue<bool>() == true ? data["last_id"]?.GetValue<string>() : null;
        } while (after != null);
        return set;
    }

    static async Task<JsonNode> Send(HttpRequestMessage req, CancellationToken ct)
    {
        using var resp = await Http.SendAsync(req, ct);
        var txt = await resp.Content.ReadAsStringAsync(ct);
        if (resp.IsSuccessStatusCode) return JsonNode.Parse(txt)!;
        var code = (int)resp.StatusCode;
        throw new AiException(AiException.Describe(code, txt),
                              transient: code is 429 or >= 500, setup: code is 400 or 401 or 403);
    }

    public static async Task<Report> Run(CancellationToken ct = default)
    {
        var problems = new List<Problem>();
        var passed = new List<string>();
        if (Gemini.Fake || Keys.Gemini is not string key) return new(problems, passed, false);

        HashSet<string> models;
        try
        {
            models = await GeminiModels(key, ct);
            passed.Add("Gemini-sleutel");
        }
        catch (Exception e) when (AiException.IsTransient(e))
        {
            Log.Write("controle: Gemini niet bereikbaar: " + e.Message);
            return new(problems, passed, true);
        }
        catch (Exception e)
        {
            problems.Add(new("De Gemini-sleutel wordt geweigerd (" + e.Message + "). Vul een geldige sleutel in bij Instellingen."));
            return new(problems, passed, false);
        }
        var missing = MissingModels(models, Config.Str);
        problems.AddRange(missing);
        if (missing.Count == 0) passed.Add("Gemini-modellen");

        // echte proeftranscriptie met elk transcriptiemodel dat bestaat (zelfde denkbudget als in de app)
        var wavPath = Path.Combine(AppContext.BaseDirectory, "Assets", "proefzin.wav");
        if (File.Exists(wavPath))
        {
            var wav = await File.ReadAllBytesAsync(wavPath, ct);
            // per model één proef: live (geen denkbudget) en eind (zoals in de app) met audio; samenvatting met tekst.
            // Een model in de lijst kan toch geweigerd worden (bv. "no longer available to new users"): dat blijkt pas hier.
            var tests = new List<(string Key, string Model, int? Thinking, bool Audio)>();
            foreach (var (k, think, audio) in new[] { ("live_model", (int?)0, true), ("final_model", 1024, true), ("summary_model", null, false) })
            {
                var m = Config.Str(k);
                if (models.Contains(m) && tests.All(t => t.Model != m)) tests.Add((k, m, think, audio));
            }
            foreach (var (k, m, thinking, audio) in tests)
            {
                var sw = Stopwatch.StartNew();
                var what = audio ? "proeftranscriptie" : "proefvraag";
                try
                {
                    var parts = audio ? new JsonArray(Gemini.Audio(wav), Gemini.Text(Prompt))
                                      : new JsonArray(Gemini.Text("Antwoord met één woord: wat is de hoofdstad van België?"));
                    var t = await Gemini.Generate(m, parts, thinking: thinking, timeoutSec: 90, maxTokens: 4096, attempts: 2, ct: ct);
                    Log.Write($"controle: {what} {m} ({sw.Elapsed.TotalSeconds:0.0} s): {Short(t)}");
                    if (audio ? TranscriptOk(t) : t.Contains("Brussel", StringComparison.OrdinalIgnoreCase)) passed.Add($"{what} {m}");
                    else problems.Add(new($"De {what} met {m} gaf een onverwacht resultaat: \"{Short(t)}\""));
                }
                catch (Exception e)
                {
                    Log.Write($"controle: {what} {m} mislukt: {e.Message}");
                    if (AiException.IsQuota(e))
                        problems.Add(new($"Gemini weigert: het tegoed of quotum van je Google-project is op ({Short(e.Message)}). " +
                                         "Vul aan op aistudio.google.com (Billing); zonder tegoed werkt de transcriptie niet."));
                    else if (AiException.ModelGone(e))
                    {
                        // ook als het standaardmodel zelf geweigerd wordt (nieuwe Google-projecten): het nieuwste beschikbare voorstellen
                        var gone = problems.Where(p => p.Model != null).Select(p => p.Model!);
                        var alt = Replacement(k, m, models, gone);
                        problems.Add(new($"Het Gemini-model '{m}' is niet (meer) beschikbaar voor jouw sleutel ({Short(e.Message)})." +
                                         (alt != null ? $" Voorstel: {alt}." : " Kies een ander model bij Instellingen."),
                                         alt != null ? k : null, m, alt));
                    }
                    else
                        problems.Add(new($"De {what} met {m} mislukte: {Short(e.Message)}" +
                                         (AiException.IsTransient(e) ? " (netwerk of drukte bij Google; later opnieuw proberen)" : "")));
                }
            }
        }
        else Log.Write("controle: proefzin.wav ontbreekt, proeftranscriptie overgeslagen");

        // Claude: alleen nakijken als er een sleutel is (anders meldt de app dat al bij het kiezen van Claude)
        if (Keys.Anthropic is string ak)
        {
            try
            {
                var cm = await ClaudeModels(ak, ct);
                var roles = ClaudeRoles.Where(r => r.Key != "claude_model" || Writer.IsClaude)
                                       .Where(r => r.Key != "assistant_model" || !ChatGpt.IsModel(Config.Str("assistant_model"))).ToArray();
                var cmiss = Missing(cm, Config.Str, roles, "Claude", "Anthropic");
                problems.AddRange(cmiss);
                if (cmiss.Count == 0) passed.Add("Claude");
            }
            catch (Exception e) when (AiException.IsTransient(e)) { Log.Write("controle: Claude niet bereikbaar: " + e.Message); }
            catch (Exception e)
            {
                problems.Add(new("De Anthropic-sleutel wordt geweigerd (" + Short(e.Message) + "). Kijk hem na bij Instellingen."));
            }
        }
        // ChatGPT: alleen met een sleutel, en alleen de modellen die echt gebruikt worden
        if (Keys.OpenAI is string ok)
        {
            var roles = OpenAIRoles.Where(r => r.Key == "openai_model" ? Writer.IsOpenAI : ChatGpt.IsModel(Config.Str(r.Key))).ToArray();
            if (roles.Length > 0)
                try
                {
                    var om = await ChatGpt.Models(ok, ct);
                    var omiss = Missing(om, Config.Str, roles, "ChatGPT", "OpenAI");
                    problems.AddRange(omiss);
                    if (omiss.Count == 0) passed.Add("ChatGPT");
                }
                catch (Exception e) when (AiException.IsTransient(e)) { Log.Write("controle: ChatGPT niet bereikbaar: " + e.Message); }
                catch (Exception e)
                {
                    problems.Add(new("De OpenAI-sleutel wordt geweigerd (" + Short(e.Message) + "). Kijk hem na bij Instellingen."));
                }
        }
        Log.Write("controle bij opstart: " + (problems.Count == 0 ? "in orde" : (problems.Count == 1 ? "1 probleem" : problems.Count + " problemen")) +
                  (passed.Count > 0 ? " - goed: " + string.Join(", ", passed) : ""));
        foreach (var p in problems) Log.Write("controle: " + p.Text);
        return new(problems, passed, false);
    }

    static string Short(string s)
    {
        s = s.ReplaceLineEndings(" ").Trim();
        return s.Length > 160 ? s[..160] + "…" : s;
    }
}
