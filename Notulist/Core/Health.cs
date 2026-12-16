using System.Diagnostics;
using System.Net;
using System.Text.Json.Nodes;

namespace Notulist;

/// <summary>
/// Controle bij het opstarten (op de achtergrond): wordt de Gemini-sleutel aanvaard, bestaan de gekozen modellen nog
/// bij Google en Anthropic, en lukt een echte proeftranscriptie van een kort gesproken zinnetje (Assets\proefzin.wav)?
/// Zo blijkt een verdwenen model (bv. een preview dat Google intrekt) meteen, en niet pas na de vergadering.
/// </summary>
public static class Health
{
    /// <param name="ConfigKey">instelling die naar haar standaardwaarde terug kan om het probleem op te lossen</param>
    public record Problem(string Text, string? ConfigKey = null);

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
            var def = Config.Default(k) is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
            bool canReset = def != null && def != m && available.Contains(def);
            list.Add(new($"Het {kind}-model '{m}' ({label}) bestaat niet meer bij {vendor}." +
                         (canReset ? $" Het standaardmodel is {def}." : " Kies een ander model bij Instellingen."),
                         canReset ? k : null));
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
        throw new AiException($"HTTP {code}: {(txt.Length > 200 ? txt[..200] : txt)}",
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
            var tests = new List<(string Model, int Thinking)>();
            string live = Config.Str("live_model"), fin = Config.Str("final_model");
            if (models.Contains(live)) tests.Add((live, 0));
            if (models.Contains(fin) && fin != live) tests.Add((fin, 1024));
            foreach (var (m, thinking) in tests)
            {
                var sw = Stopwatch.StartNew();
                try
                {
                    var t = await Gemini.Generate(m, new JsonArray(Gemini.Audio(wav), Gemini.Text(Prompt)),
                                                  thinking: thinking, timeoutSec: 90, maxTokens: 4096, attempts: 2, ct: ct);
                    Log.Write($"controle: proeftranscriptie {m} ({sw.Elapsed.TotalSeconds:0.0} s): {Short(t)}");
                    if (TranscriptOk(t)) passed.Add($"proeftranscriptie {m}");
                    else problems.Add(new($"De proeftranscriptie met {m} gaf een onverwacht resultaat: \"{Short(t)}\""));
                }
                catch (Exception e)
                {
                    Log.Write($"controle: proeftranscriptie {m} mislukt: {e.Message}");
                    problems.Add(new($"De proeftranscriptie met {m} mislukte: {Short(e.Message)}" +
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
                var roles = ClaudeRoles.Where(r => r.Key != "claude_model" || Writer.IsClaude).ToArray();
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
