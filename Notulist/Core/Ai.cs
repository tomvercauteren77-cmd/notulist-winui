using System.Text.RegularExpressions;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Anthropic;
using Anthropic.Exceptions;
using Anthropic.Models.Beta.Messages;

namespace Notulist;

public class AiException(string message, bool transient = false, bool setup = false, bool quota = false, bool blocked = false) : Exception(message)
{
    /// <summary>
    /// Gemini weigerde het antwoord (veiligheidsfilter: SAFETY, PROHIBITED_CONTENT, BLOCKLIST, SPII, of de vraag zelf
    /// geblokkeerd). Niet tijdelijk: een ander model of een kleiner stuk helpt soms.
    /// </summary>
    public bool Blocked { get; } = blocked;

    public static bool IsBlocked(Exception e) =>
        e is AiException { Blocked: true } || e.InnerException is { } i && IsBlocked(i);

    /// <summary>
    /// Tegoed of quotum op (HTTP 402, of 429 "exceeded your current quota"): ook tijdelijk (na opwaarderen of na een
    /// minuut gaat het weer), maar snel opnieuw proberen heeft geen zin en de gebruiker moet het weten.
    /// </summary>
    public bool Quota { get; } = quota;

    public static bool IsQuota(Exception e) =>
        e is AiException { Quota: true } || e.InnerException is { } i && IsQuota(i);

    /// <summary>
    /// Foutantwoord van Gemini als één regel: "HTTP 429 RESOURCE_EXHAUSTED: You exceeded ..." in plaats van het
    /// volledige JSON-blok (dat maakte het logboek bij een fout tienduizenden regels lang).
    /// </summary>
    public static string Describe(int code, string body, int max = 220)
    {
        string? msg = null, status = null;
        try
        {
            var err = JsonNode.Parse(body)?["error"];
            msg = err?["message"]?.GetValue<string>();
            status = err?["status"]?.GetValue<string>();
        }
        catch { }
        msg = (msg ?? body).ReplaceLineEndings(" ").Trim();
        if (msg.Length > max) msg = msg[..max] + "…";
        return $"HTTP {code}{(status is { Length: > 0 } ? " " + status : "")}: {msg}";
    }

    /// <summary>Is dit foutantwoord een leeg tegoed of een opgebruikt quotum?</summary>
    public static bool QuotaBody(int code, string body) =>
        code == 402 || code == 429 && (body.Contains("quota", StringComparison.OrdinalIgnoreCase) ||
                                       body.Contains("credits", StringComparison.OrdinalIgnoreCase) ||
                                       body.Contains("billing", StringComparison.OrdinalIgnoreCase));

    /// <summary>Model bestaat niet (meer), of niet meer voor nieuwe gebruikers (HTTP 404).</summary>
    public static bool ModelGone(Exception e) =>
        e.Message.StartsWith("HTTP 404") || e.Message.Contains("no longer available", StringComparison.OrdinalIgnoreCase) ||
        e.InnerException is { } i && ModelGone(i);

    /// <summary>Netwerkfout, time-out of tijdelijke serverfout (429/5xx): later opnieuw proberen heeft zin.</summary>
    public bool Transient { get; } = transient;

    /// <summary>
    /// Fout in de instellingen (geen of ongeldige sleutel, geen toegang, onbekend model): elk volgend verzoek mislukt
    /// net zo, dus terugvallen op iets anders heeft geen zin. De gebruiker moet eerst de instellingen aanpassen.
    /// </summary>
    public bool Setup { get; } = setup;

    public static bool IsTransient(Exception e) =>
        e is AiException { Transient: true } or HttpRequestException or TaskCanceledException ||
        e.InnerException is { } i && IsTransient(i);

    public static bool IsSetup(Exception e) =>
        e is AiException { Setup: true } || e.InnerException is { } i && IsSetup(i);

    /// <summary>
    /// Waarom een tijdelijke fout optrad, voor de melding: "quotum", "overbelast" (HTTP 500/502/503, drukte bij de dienst),
    /// "te veel" (HTTP 429 zonder quotum), "time-out" (geen antwoord op tijd, HTTP 504) of "netwerk" (geen verbinding).
    /// </summary>
    public static string Cause(Exception e)
    {
        if (IsQuota(e)) return "quotum";
        var all = e.ToString().Replace("Netwerkfout of time-out", "");      // vaste tekst voor elke netwerkfout: niet meetellen
        if (Regex.IsMatch(all, @"HTTP 50[023]\b|UNAVAILABLE|overloaded|high demand", RegexOptions.IgnoreCase)) return "overbelast";
        if (Regex.IsMatch(all, @"HTTP 429\b|RESOURCE_EXHAUSTED|rate limit", RegexOptions.IgnoreCase)) return "te veel";
        if (Regex.IsMatch(all, @"HTTP 504\b|time-?out|timed out|TaskCanceled|DEADLINE_EXCEEDED", RegexOptions.IgnoreCase)) return "time-out";
        return "netwerk";
    }

    /// <summary>Korte uitleg bij <see cref="Cause"/>, zonder een oorzaak te beweren die niet vaststaat.</summary>
    public static string CauseText(string? cause, string service = "Gemini") => cause switch
    {
        "quotum" => $"{service} weigert: tegoed of quotum op",
        "overbelast" => $"{service} is overbelast (drukte bij de dienst, HTTP 503)",
        "te veel" => $"{service} weigert tijdelijk: te veel aanvragen (HTTP 429)",
        "time-out" => $"{service} antwoordt niet op tijd (time-out)",
        _ => $"Geen verbinding met {service}",
    };
}

/// <summary>
/// Gedeelde pauze per AI-dienst (circuit breaker). Is het tegoed of quotum op, dan stuurt niemand nog aanvragen naar
/// die dienst tot de pauze voorbij is: niet elk stuk, elke eindgroep en de controle afzonderlijk. Daarna mag precies één
/// verkennende aanvraag door; lukt die, dan is de pauze opgeheven, anders wordt ze langer (tot 10 minuten). Een
/// wachttijd die de dienst zelf opgeeft (Retry-After, retryDelay) gaat voor.
/// </summary>
public static class Breaker
{
    /// <summary>Eerste pauze; tests zetten dit korter.</summary>
    public static TimeSpan BaseDelay = TimeSpan.FromSeconds(30);
    public static TimeSpan MaxDelay = TimeSpan.FromMinutes(10);

    record State(DateTime Until, int Fails, bool Probing);
    static readonly Dictionary<string, State> S = new();
    // per dienst een teller die bij elke quotumfout ophoogt: een aanvraag die vertrok vóór die fout, bewijst bij succes niet
    // dat het quotum terug is en mag de pauze dus niet opheffen
    static readonly Dictionary<string, long> Epoch = new();
    static readonly object L = new();

    /// <summary>Tot wanneer deze dienst gepauzeerd is, of null.</summary>
    public static DateTime? PausedUntil(string service)
    {
        lock (L) return S.TryGetValue(service, out var s) ? s.Until : null;
    }

    /// <summary>
    /// Mag er een aanvraag naar deze dienst? Zo niet: een AiException (tijdelijk, quotum) zonder iets te versturen.
    /// Geeft een kaartje terug voor <see cref="Success"/>.
    /// </summary>
    public static long Enter(string service)
    {
        lock (L)
        {
            var ticket = Epoch.GetValueOrDefault(service);
            if (!S.TryGetValue(service, out var s)) return ticket;
            var now = DateTime.Now;
            // Eén verkenner tegelijk; de rest wacht. Zijn "Until" is een termijn: mislukt hij zonder uitsluitsel (netwerkfout,
            // geannuleerd, vergadering gesloten), dan mag na die termijn vanzelf een nieuwe proef, zodat niets blijft hangen.
            if (now >= s.Until)
            {
                S[service] = s with { Probing = true, Until = now + BaseDelay };
                Log.Write($"{service}: pauze voorbij, één proefaanvraag");
                return ticket;
            }
            throw new AiException($"{service}: tegoed of quotum op; Notulist pauzeert de aanvragen tot {s.Until:HH:mm:ss}",
                                  transient: true, quota: true);
        }
    }

    /// <summary>Aanvraag gelukt: de pauze opheffen, tenzij er sinds haar vertrek (kaartje uit <see cref="Enter"/>) een quotumfout kwam.</summary>
    public static void Success(string service, long ticket)
    {
        lock (L)
            if (ticket == Epoch.GetValueOrDefault(service) && S.Remove(service)) Log.Write($"{service}: aanvragen lukken weer, pauze opgeheven");
    }

    /// <param name="retryAfter">wachttijd die de dienst zelf opgaf, of null</param>
    public static void Quota(string service, TimeSpan? retryAfter = null)
    {
        lock (L)
        {
            int fails = S.TryGetValue(service, out var s) ? s.Fails + 1 : 1;
            var wait = TimeSpan.FromTicks(Math.Min(MaxDelay.Ticks, BaseDelay.Ticks * (1L << Math.Min(fails - 1, 10))));
            if (retryAfter is { } ra && ra > wait) wait = ra > MaxDelay ? MaxDelay : ra;
            S[service] = new State(DateTime.Now + wait, fails, false);
            Epoch[service] = Epoch.GetValueOrDefault(service) + 1;
            Log.Write($"{service}: tegoed of quotum op - pauze van {wait.TotalSeconds:0} s voor alle aanvragen");
        }
    }

    /// <summary>Wachttijd uit een foutantwoord: Retry-After-kop of Gemini's "retryDelay": "30s".</summary>
    public static TimeSpan? RetryAfter(HttpResponseMessage? resp, string body)
    {
        if (resp?.Headers.RetryAfter is { } ra)
        {
            if (ra.Delta is { } d) return d;
            if (ra.Date is { } dt) return dt - DateTimeOffset.Now;
        }
        var m = System.Text.RegularExpressions.Regex.Match(body, @"""retryDelay""\s*:\s*""(\d+(?:\.\d+)?)s""");
        return m.Success ? TimeSpan.FromSeconds(double.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture)) : null;
    }

    /// <summary>Alleen voor tests.</summary>
    public static void Reset()
    {
        lock (L)
        {
            S.Clear();
            Epoch.Clear();
        }
    }
}

/// <summary>Google Gemini via REST (generateContent).</summary>
public static class Gemini
{
    static readonly HttpClient Http = new() { Timeout = Timeout.InfiniteTimeSpan };
    public static bool Fake => Environment.GetEnvironmentVariable("NOTULIST_FAKE") == "1";
    /// <summary>Alleen voor tests (testmodus): doen alsof Gemini onbereikbaar is.</summary>
    public static volatile bool FakeOffline;
    /// <summary>Alleen voor tests (testmodus): doen alsof de sleutel ongeldig is.</summary>
    public static volatile bool FakeBadKey;
    /// <summary>Alleen voor tests (testmodus): doen alsof het tegoed op is (HTTP 402).</summary>
    public static volatile bool FakeQuota;

    public static JsonObject Text(string t) => new() { ["text"] = t };

    public static JsonObject Audio(byte[] wav) =>
        new() { ["inlineData"] = new JsonObject { ["mimeType"] = "audio/wav", ["data"] = Convert.ToBase64String(wav) } };

    /// <summary>Alleen voor tests (testmodus): eigen antwoord per aanvraag (tekst, finishReason), of null voor het gewone.</summary>
    public static Func<string, JsonArray, (string Text, string Finish)?>? FakeResponse;
    /// <summary>Aantal aanvragen dat echt vertrok (ook in testmodus); niet geteld: wat de gedeelde pauze tegenhield.</summary>
    public static int Requests;

    const string Service = "Gemini";

    /// <summary>
    /// Tekst van Gemini. Een afgekapt antwoord (MAX_TOKENS) komt terug zoals het is; wie moet weten of het volledig is,
    /// gebruikt <see cref="GenerateFull"/>. Geen tekst door een filter of een andere reden: AiException.
    /// </summary>
    public static async Task<string> Generate(string model, JsonArray parts, double temperature = 0, int? thinking = null,
                                              int timeoutSec = 240, int maxTokens = 8192, int attempts = 4,
                                              CancellationToken ct = default, bool json = false, string? fake = null, Action? onRequest = null) =>
        (await GenerateFull(model, parts, temperature, thinking, timeoutSec, maxTokens, attempts, ct, json, fake, onRequest)).Text;

    /// <summary>
    /// Modellen die het overnemen als het gekozen model weigert. gemini-3.8-flash heeft strengere ingebouwde controles dan
    /// 3.6-flash; die staan los van safetySettings en slaan soms aan bij gewone vergaderingen (SAFETY of OTHER, zonder
    /// categorie). Google raadt dan deze twee aan: https://discuss.ai.google.dev/t/197487
    /// </summary>
    public static readonly string[] FallbackModels = { "gemini-3.6-flash", "gemini-3.5-flash-lite" };

    /// <summary>
    /// Als <see cref="Generate"/>, met de finishReason (STOP, MAX_TOKENS, ...). Weigert het model (veiligheidsfilter), dan
    /// gaat dezelfde opdracht naar <see cref="FallbackModels"/>. Weigeren ze allemaal: een AiException met Blocked.
    /// </summary>
    public static async Task<(string Text, string Finish)> GenerateFull(string model, JsonArray parts, double temperature = 0, int? thinking = null,
                                              int timeoutSec = 240, int maxTokens = 8192, int attempts = 4,
                                              CancellationToken ct = default, bool json = false, string? fake = null, Action? onRequest = null)
    {
        AiException refused;
        try
        {
            return await GenerateOnce(model, parts, temperature, thinking, timeoutSec, maxTokens, attempts, ct, json, fake, onRequest);
        }
        catch (AiException e) when (e.Blocked) { refused = e; }
        foreach (var other in FallbackModels.Where(m => m != model))
        {
            Log.Write($"{model}: {refused.Message} - zelfde opdracht naar {other}");
            try
            {
                // flash-lite aanvaardt thinkingBudget 0 niet (HTTP 400); de live-tekst stuurt 0
                var think = thinking == 0 && other.EndsWith("-lite") ? 128 : thinking;
                var r = await GenerateOnce(other, parts, temperature, think, timeoutSec, maxTokens, attempts, ct, json, fake, onRequest);
                Log.Write($"{other}: gelukt nadat {model} weigerde");
                return r;
            }
            // weigert ook, bestaat niet (meer) of aanvaardt de opdracht niet: het volgende. Netwerk, quotum en sleutel gaan gewoon naar de aanroeper.
            catch (AiException e) when (e.Blocked || AiException.ModelGone(e) || !e.Transient && !e.Setup) { Log.Write($"{other}: {e.Message}"); }
        }
        throw refused;
    }

    /// <summary>
    /// Veiligheidsinstellingen voor elke aanvraag: alle instelbare filters uit. Notulist schrijft uit wat er gezegd is,
    /// ook als dat over geweld, misbruik of andere gevoelige zaken gaat (bv. een melding in een werkgroep integriteit).
    /// De filters die Google niet laat uitzetten (o.a. kinderbescherming) blijven gelden.
    /// </summary>
    public static JsonArray SafetyOff() => new(
        new[] { "HARASSMENT", "HATE_SPEECH", "SEXUALLY_EXPLICIT", "DANGEROUS_CONTENT", "CIVIC_INTEGRITY" }
            .Select(c => (JsonNode)new JsonObject { ["category"] = "HARM_CATEGORY_" + c, ["threshold"] = "OFF" }).ToArray());

    /// <summary>Modellen die de veiligheidsinstellingen weigerden (HTTP 400): voor die modellen zonder versturen.</summary>
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> NoSafety = new();

    /// <summary>De aanvraag voor generateContent (publiek voor de tests).</summary>
    public static string Body(JsonArray parts, double temperature, int? thinking, int maxTokens, bool json, bool safety = true)
    {
        var gen = new JsonObject { ["temperature"] = temperature, ["maxOutputTokens"] = maxTokens };
        if (thinking is int tb) gen["thinkingConfig"] = new JsonObject { ["thinkingBudget"] = tb };
        if (json) gen["responseMimeType"] = "application/json";
        var body = new JsonObject
        {
            ["contents"] = new JsonArray(new JsonObject { ["role"] = "user", ["parts"] = parts.DeepClone() }),
            ["generationConfig"] = gen,
        };
        if (safety) body["safetySettings"] = SafetyOff();
        return body.ToJsonString();
    }

    static async Task<(string Text, string Finish)> GenerateOnce(string model, JsonArray parts, double temperature, int? thinking,
                                              int timeoutSec, int maxTokens, int attempts,
                                              CancellationToken ct, bool json, string? fake, Action? onRequest)
    {
        var ticket = Breaker.Enter(Service);
        if (Fake)
        {
            Interlocked.Increment(ref Requests);
            onRequest?.Invoke();
            await Task.Delay(300, ct);
            if (FakeOffline) throw new AiException("Netwerkfout of time-out: (testmodus, offline)", true);
            if (FakeQuota)
            {
                Breaker.Quota(Service);
                throw new AiException("HTTP 402 RESOURCE_EXHAUSTED: (testmodus) prepayment credits are depleted", true, quota: true);
            }
            if (FakeBadKey) throw new AiException("HTTP 400: API key not valid (testmodus)", setup: true);
            Breaker.Success(Service, ticket);
            if (FakeResponse?.Invoke(model, parts) is { } r)
                return Finish(model, r.Text, r.Finish);
            if (fake != null) return (fake, "STOP");
            return (parts.Any(p => p is JsonObject o && o.ContainsKey("inlineData"))
                ? "Onbekend: (testmodus) tekst."
                : "### Kernpunten\n- (testmodus)", "STOP");
        }
        var key = Keys.Gemini ?? throw new AiException("Geen Gemini API-sleutel. Vul hem in bij Instellingen.", setup: true);
        bool transient = false;
        bool safety = !NoSafety.ContainsKey(model);
        var body = Body(parts, temperature, thinking, maxTokens, json, safety);
        var url = $"https://generativelanguage.googleapis.com/v1beta/models/{model}:generateContent";
        string last = "";
        for (int attempt = 0; attempt < attempts; attempt++)
        {
            bool retry = attempt < attempts - 1;
            using var req = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            };
            req.Headers.Add("x-goog-api-key", key);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(timeoutSec));
            try
            {
                Interlocked.Increment(ref Requests);
                onRequest?.Invoke();               // elke echte aanvraag, ook een nieuwe poging (verbruik per fase)
                using var resp = await Http.SendAsync(req, cts.Token);
                var txt = await resp.Content.ReadAsStringAsync(cts.Token);
                if (!resp.IsSuccessStatusCode)
                {
                    var code = (int)resp.StatusCode;
                    last = AiException.Describe(code, txt);
                    // tegoed of quotum op: alle aanvragen naar Gemini pauzeren (gedeelde pauze), en meteen melden
                    if (AiException.QuotaBody(code, txt))
                    {
                        Breaker.Quota(Service, Breaker.RetryAfter(resp, txt));
                        throw new AiException(last, transient: true, quota: true);
                    }
                    transient = resp.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.InternalServerError
                            or HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout;
                    if (retry && transient)
                    {
                        var wait = Breaker.RetryAfter(resp, txt) is { } ra && ra < TimeSpan.FromMinutes(2) && ra > TimeSpan.Zero
                            ? ra : TimeSpan.FromSeconds(3 * (attempt + 1) * (attempt + 1));
                        Log.Write($"{model}: {Trunc(last, 120)} - nieuwe poging over {wait.TotalSeconds:0} s");
                        await Task.Delay(wait, ct);
                        continue;
                    }
                    // een (ouder) model dat de veiligheidsinstellingen niet aanvaardt: zonder opnieuw, en voortaan zonder
                    if (code == 400 && safety && txt.Contains("safety", StringComparison.OrdinalIgnoreCase))
                    {
                        NoSafety[model] = true;
                        safety = false;
                        body = Body(parts, temperature, thinking, maxTokens, json, false);
                        Log.Write($"{model}: veiligheidsinstellingen geweigerd ({Trunc(last, 120)}) - opnieuw zonder");
                        attempt--;
                        continue;
                    }
                    // ongeldige sleutel (400 API_KEY_INVALID), geen toegang (401/403) of onbekend model (404)
                    var setup = resp.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.NotFound ||
                                resp.StatusCode == HttpStatusCode.BadRequest &&
                                (txt.Contains("API_KEY_INVALID") || txt.Contains("API key not valid", StringComparison.OrdinalIgnoreCase));
                    throw new AiException(last, transient, setup);
                }
                Breaker.Success(Service, ticket);
                var data = JsonNode.Parse(txt)!;
                // de vraag zelf geblokkeerd (promptFeedback.blockReason): geen kandidaat
                if (data["promptFeedback"]?["blockReason"]?.GetValue<string>() is { Length: > 0 } br)
                    throw new AiException($"Gemini weigerde de vraag (veiligheidsfilter, blockReason {br})", blocked: true);
                var cand = data["candidates"]?[0]
                           ?? throw new AiException($"Geen antwoord van {model}: {Trunc(data["promptFeedback"]?.ToJsonString() ?? txt, 300)}");
                var sb = new StringBuilder();
                foreach (var p in cand["content"]?["parts"]?.AsArray() ?? new JsonArray())
                    if (p?["thought"]?.GetValue<bool>() != true)
                        sb.Append(p?["text"]?.GetValue<string>() ?? "");
                return Finish(model, sb.ToString(), cand["finishReason"]?.GetValue<string>() ?? "");   // ontbreekt de reden: niet als volledig beschouwen
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                // een verlopen time-out heet in .NET "The operation was canceled": zeg dat het een time-out was
                last = "Netwerkfout of time-out: " + (e is TaskCanceledException ? $"time-out na {timeoutSec} s" : e.Message);
                transient = true;
                if (!retry) throw new AiException(last, true);
                Log.Write($"{model}: {Trunc(last, 100)} - nieuwe poging");
                await Task.Delay(TimeSpan.FromSeconds(2 * (attempt + 1)), ct);
            }
        }
        throw new AiException(last, transient);
    }

    /// <summary>
    /// Antwoord nakijken: STOP is in orde (ook zonder tekst: een stil stuk), MAX_TOKENS geeft de afgekapte tekst terug,
    /// een weigering van de veiligheidsfilter (SAFETY, PROHIBITED_CONTENT, BLOCKLIST, SPII, RECITATION, OTHER) is een fout met Blocked,
    /// elke andere reden een gewone fout: daar ontbreekt tekst.
    /// </summary>
    static (string Text, string Finish) Finish(string model, string text, string finish)
    {
        text = text.Trim();
        // zonder geldige afsluitreden is een antwoord nooit volledig: leeg is dan geen bewijs van stilte, en tekst kan
        // afgebroken zijn (een volledig antwoord van generateContent heeft altijd een finishReason)
        if (finish is "" or "FINISH_REASON_UNSPECIFIED")
            throw new AiException(text == "" ? $"{model} gaf een leeg antwoord zonder afsluitreden"
                                             : $"{model} gaf een antwoord zonder afsluitreden ({text.Length} tekens); mogelijk onvolledig", true);
        if (finish == "MAX_TOKENS")
        {
            Log.Write($"{model}: antwoord afgekapt (MAX_TOKENS), herhalingen verwijderd");
            return (Util.Dedupe(text), finish);
        }
        if (finish is "SAFETY" or "PROHIBITED_CONTENT" or "BLOCKLIST" or "SPII" or "RECITATION" or "IMAGE_SAFETY" or "OTHER")
            throw new AiException($"Gemini weigerde het antwoord (veiligheidsfilter, finishReason {finish})" +
                                  (text == "" ? "" : $"; {text.Length} tekens ontvangen"), blocked: true);
        if (finish != "STOP")
            throw new AiException($"{model} gaf geen volledig antwoord (finishReason {finish})" +
                                  (text == "" ? "" : $"; {text.Length} tekens ontvangen"));
        return (Util.Dedupe(text), "STOP");
    }

    static string Trunc(string s, int n) => s.Length <= n ? s : s[..n];

    /// <summary>Sleutel nakijken met een lichte aanvraag (lijst van modellen). null = goed, anders de fout.</summary>
    public static Task<string?> CheckKey(string key) =>
        KeyCheck.Run(Fake, "https://generativelanguage.googleapis.com/v1beta/models?pageSize=1",
                     r => r.Headers.Add("x-goog-api-key", key));
}

static class KeyCheck
{
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };

    public static async Task<string?> Run(bool fake, string url, Action<HttpRequestMessage> auth)
    {
        if (fake)
        {
            await Task.Delay(200);
            return null;
        }
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            auth(req);
            using var resp = await Http.SendAsync(req);
            if (resp.IsSuccessStatusCode) return null;
            return (int)resp.StatusCode switch
            {
                400 or 401 or 403 => "de sleutel wordt geweigerd (ongeldig of ingetrokken)",
                429 => "te veel aanvragen of tegoed op; de sleutel zelf lijkt wel geldig",
                _ => $"HTTP {(int)resp.StatusCode}",
            };
        }
        catch (Exception e) { return "geen verbinding: " + e.Message; }
    }
}

/// <summary>Claude (Anthropic) schrijft de samenvatting of het verslag.</summary>
public static class Claude
{
    public static string? Unavailable() =>
        Keys.Anthropic is null ? "Geen Anthropic API-sleutel (ANTHROPIC_API_KEY). Vul hem in bij Instellingen." : null;

    public static Task<string?> CheckKey(string key) =>
        KeyCheck.Run(Gemini.Fake, "https://api.anthropic.com/v1/models?limit=1", r =>
        {
            r.Headers.Add("x-api-key", key);
            r.Headers.Add("anthropic-version", "2023-06-01");
        });

    /// <param name="model">standaard claude_model</param>
    /// <param name="effort">standaard claude_effort</param>
    /// <param name="onText">krijgt elk stukje tekst zodra het binnenkomt (streaming)</param>
    /// <param name="fake">antwoord in testmodus</param>
    public static async Task<string> Write(string prompt, CancellationToken ct = default, string? model = null, string? effort = null,
                                           int maxTokens = 64000, Action<string>? onText = null, string? fake = null)
    {
        model ??= Config.Str("claude_model");
        if (Gemini.Fake)
        {
            fake ??= "### Kernpunten\n- (testmodus, Claude)";
            foreach (var part in fake.Split(' '))
            {
                await Task.Delay(300 / Math.Max(1, fake.Split(' ').Length) + 5, ct);
                onText?.Invoke(part + " ");
            }
            return fake;
        }
        if (Unavailable() is string reason) throw new AiException(reason, setup: true);
        var ticket = Breaker.Enter(Service);
        var client = new AnthropicClient { ApiKey = Keys.Anthropic!, MaxRetries = 4, Timeout = TimeSpan.FromMinutes(15) };
        var p = new MessageCreateParams
        {
            Model = model,
            MaxTokens = maxTokens,
            OutputConfig = new BetaOutputConfig { Effort = EffortFrom(effort ?? Config.Str("claude_effort")) },
            Betas = ["server-side-fallback-2026-07-01"],
            // weigert het model (veiligheidsfilter), dan neemt een ander Claude-model het over
            Fallbacks = new Default(),
            Messages = [new BetaUserMessageParam { Content = prompt }],
        };
        var sb = new StringBuilder();
        string? stop = null;
        long inTok = 0, outTok = 0;
        try
        {
            await foreach (var ev in client.Beta.Messages.CreateStreaming(p, ct))
            {
                if (ev.TryPickContentBlockDelta(out var d) && d.Delta.TryPickText(out var t))
                {
                    sb.Append(t.Text);
                    onText?.Invoke(t.Text);
                }
                else if (ev.TryPickStart(out var s))
                    inTok = s.Message.Usage.InputTokens;
                else if (ev.TryPickDelta(out var md))
                {
                    stop = md.Delta.StopReason?.ToString();
                    outTok = md.Usage.OutputTokens;
                }
            }
        }
        catch (AnthropicException e) { throw Classify(e); }
        catch (HttpRequestException e)
        {
            throw new AiException("Claude: netwerkfout of time-out: " + e.Message, true);
        }
        Breaker.Success(Service, ticket);
        // zonder stop_reason is de stream onderbroken: geen volledig antwoord, ook al is er tekst
        if (stop is null) throw new AiException("Claude: het antwoord werd onderbroken (geen bevestiging dat het volledig is).", true);
        if (stop is not null && stop.Contains("refusal", StringComparison.OrdinalIgnoreCase))
            throw new AiException("Claude weigerde dit document te schrijven.");
        Log.Write($"{model}: {inTok} tokens in, {outTok} uit");
        if (sb.ToString().Trim() == "") throw new AiException("Claude gaf een leeg antwoord.");
        if (stop is not null && stop.Contains("max_tokens", StringComparison.OrdinalIgnoreCase))
        {
            Log.Write($"{model}: antwoord afgekapt (max_tokens)");
            return sb.ToString().Trim() + Truncated;
        }
        return sb.ToString().Trim();
    }

    const string Service = "Claude";

    /// <summary>Zin die achter een afgekapt document komt, zodat het niet als volledig doorgaat.</summary>
    public const string Truncated = "\n\n> **Let op:** dit antwoord is afgekapt (maximale lengte bereikt); het document is mogelijk onvolledig.";

    /// <summary>
    /// SDK-fouten indelen zoals bij Gemini: tegoed op (402, \"credit balance\"), tijdelijk (429, 5xx, overbelast, netwerk),
    /// instellingen (sleutel, toegang, onbekend model) of blijvend.
    /// </summary>
    public static AiException Classify(AnthropicException e)
    {
        var msg = "Claude: " + e.Message;
        bool credit = e.Message.Contains("credit balance", StringComparison.OrdinalIgnoreCase) ||
                      e.Message.Contains("billing", StringComparison.OrdinalIgnoreCase);
        if (e is AnthropicPaymentRequiredException || credit)
        {
            Breaker.Quota(Service);
            return new AiException(msg, transient: true, quota: true);
        }
        return e switch
        {
            AnthropicUnauthorizedException or AnthropicForbiddenException or AnthropicNotFoundException => new AiException(msg, setup: true),
            AnthropicRateLimitException or Anthropic5xxException or AnthropicRequestTimeoutException or AnthropicIOException
                => new AiException(msg, transient: true),
            _ => new AiException(msg),
        };
    }

    static Effort EffortFrom(string s) => s switch
    {
        "low" => Effort.Low,
        "medium" => Effort.Medium,
        "xhigh" => Effort.Xhigh,
        "max" => Effort.Max,
        _ => Effort.High,
    };
}

/// <summary>
/// ChatGPT (OpenAI, Responses API) als alternatief voor Claude: schrijft de samenvatting of het verslag, of is de
/// assistent. Rechtstreeks over HTTP met streaming (server-sent events); geen extra bibliotheek nodig.
/// </summary>
public static class ChatGpt
{
    /// <summary>Basisadres van de API; tests zetten NOTULIST_OPENAI_URL naar een lokale nepserver.</summary>
    static string Base => Environment.GetEnvironmentVariable("NOTULIST_OPENAI_URL") is { Length: > 0 } u ? u.TrimEnd('/') : "https://api.openai.com/v1";

    /// <summary>Testmodus zonder nepserver: niets versturen.</summary>
    static bool Fake => Gemini.Fake && Environment.GetEnvironmentVariable("NOTULIST_OPENAI_URL") is not { Length: > 0 };

    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(15) };

    public static bool IsModel(string model) => model.StartsWith("gpt-", StringComparison.OrdinalIgnoreCase) ||
                                                 System.Text.RegularExpressions.Regex.IsMatch(model, @"^o\d");

    public static string? Unavailable() =>
        Keys.OpenAI is null ? "Geen OpenAI API-sleutel (OPENAI_API_KEY). Vul hem in bij Instellingen." : null;

    public static Task<string?> CheckKey(string key) =>
        KeyCheck.Run(Fake, Base + "/models", r => r.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key));

    /// <summary>Alle modellen die de sleutel mag gebruiken.</summary>
    public static async Task<HashSet<string>> Models(string key, CancellationToken ct = default)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, Base + "/models");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(20));
        HttpResponseMessage resp;
        try { resp = await Http.SendAsync(req, cts.Token); }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { throw new AiException("ChatGPT: " + e.Message, true); }
        using (resp)
        {
            var body = await resp.Content.ReadAsStringAsync(ct);
            if (!resp.IsSuccessStatusCode) throw new AiException("ChatGPT: " + AiException.Describe((int)resp.StatusCode, body), (int)resp.StatusCode >= 500);
            return (JsonNode.Parse(body)?["data"]?.AsArray() ?? [])
                .Select(m => m?["id"]?.GetValue<string>()).OfType<string>().ToHashSet();
        }
    }

    /// <param name="model">standaard openai_model</param>
    /// <param name="effort">standaard openai_effort (none, low, medium, high, xhigh, max)</param>
    /// <param name="onText">krijgt elk stukje tekst zodra het binnenkomt (streaming)</param>
    /// <param name="fake">antwoord in testmodus</param>
    public static async Task<string> Write(string prompt, CancellationToken ct = default, string? model = null, string? effort = null,
                                           int maxTokens = 64000, Action<string>? onText = null, string? fake = null)
    {
        model ??= Config.Str("openai_model");
        if (Fake)
        {
            fake ??= "### Kernpunten\n- (testmodus, ChatGPT)";
            foreach (var part in fake.Split(' '))
            {
                await Task.Delay(300 / Math.Max(1, fake.Split(' ').Length) + 5, ct);
                onText?.Invoke(part + " ");
            }
            return fake;
        }
        var key = Keys.OpenAI ?? (Gemini.Fake ? "test" : null);
        if (key is null) throw new AiException(Unavailable()!, setup: true);
        var ticket = Breaker.Enter("ChatGPT");
        var body = new JsonObject
        {
            ["model"] = model,
            ["input"] = prompt,
            ["max_output_tokens"] = maxTokens,
            ["reasoning"] = new JsonObject { ["effort"] = effort ?? Config.Str("openai_effort") },
            ["stream"] = true,
            ["store"] = false,       // OpenAI bewaart het antwoord dan niet voor later gebruik in de API
        };
        var sb = new StringBuilder();
        var refusal = new StringBuilder();
        string? status = null, reason = null, error = null;
        long inTok = 0, outTok = 0;
        for (int attempt = 0; ; attempt++)
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, Base + "/responses")
            {
                Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
            };
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            HttpResponseMessage resp;
            try { resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct); }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                if (attempt < 3) { await Task.Delay(TimeSpan.FromSeconds(3 * (attempt + 1)), ct); continue; }
                throw new AiException("ChatGPT: netwerkfout of time-out: " + e.Message, true);
            }
            using (resp)
            {
                var code = (int)resp.StatusCode;
                if (!resp.IsSuccessStatusCode)
                {
                    var err = await resp.Content.ReadAsStringAsync(ct);
                    var quota = code == 402 || code == 429 && err.Contains("quota", StringComparison.OrdinalIgnoreCase);
                    if (quota) Breaker.Quota("ChatGPT", Breaker.RetryAfter(resp, err));
                    if ((code == 429 && !quota || code >= 500) && attempt < 3)
                    {
                        Log.Write($"{model}: HTTP {code} - nieuwe poging");
                        await Task.Delay(TimeSpan.FromSeconds(5 * (attempt + 1)), ct);
                        continue;
                    }
                    throw new AiException("ChatGPT: " + AiException.Describe(code, err), code == 429 || code >= 500,
                                          setup: code is 401 or 403, quota: quota);
                }
                try
                {
                    using var stream = await resp.Content.ReadAsStreamAsync(ct);
                    using var rd = new StreamReader(stream);
                    while (await rd.ReadLineAsync(ct) is string line)
                    {
                        if (!line.StartsWith("data:")) continue;
                        var data = line[5..].Trim();
                        if (data is "" or "[DONE]") continue;
                        JsonNode? ev;
                        try { ev = JsonNode.Parse(data); } catch { continue; }
                        switch (ev?["type"]?.GetValue<string>())
                        {
                            case "response.output_text.delta":
                                var t = ev["delta"]?.GetValue<string>() ?? "";
                                sb.Append(t);
                                onText?.Invoke(t);
                                break;
                            case "response.refusal.delta":
                                refusal.Append(ev["delta"]?.GetValue<string>());
                                break;
                            case "response.completed" or "response.incomplete" or "response.failed":
                                var r = ev["response"];
                                status = r?["status"]?.GetValue<string>();
                                reason = r?["incomplete_details"]?["reason"]?.GetValue<string>();
                                inTok = r?["usage"]?["input_tokens"]?.GetValue<long>() ?? 0;
                                outTok = r?["usage"]?["output_tokens"]?.GetValue<long>() ?? 0;
                                error ??= r?["error"]?["message"]?.GetValue<string>();
                                break;
                            case "error":
                                error = ev["message"]?.GetValue<string>() ?? ev["error"]?["message"]?.GetValue<string>() ?? data;
                                break;
                        }
                    }
                }
                catch (Exception e) when (e is IOException or HttpRequestException)
                {
                    throw new AiException("ChatGPT: verbinding verbroken: " + e.Message, true);
                }
            }
            break;
        }
        Breaker.Success("ChatGPT", ticket);
        if (error != null) throw new AiException("ChatGPT: " + error);
        // zonder response.completed/incomplete/failed is de stream onderbroken: niet als volledig aanvaarden
        if (status is null) throw new AiException("ChatGPT: het antwoord werd onderbroken (geen bevestiging dat het volledig is).", true);
        if (sb.Length == 0 && refusal.Length > 0 || reason == "content_filter")
            throw new AiException("ChatGPT weigerde dit document te schrijven." + (refusal.Length > 0 ? " " + refusal : ""));
        if (status == "failed") throw new AiException("ChatGPT: de aanvraag mislukte.", true);
        Log.Write($"{model}: {inTok} tokens in, {outTok} uit");
        if (sb.ToString().Trim() == "") throw new AiException("ChatGPT gaf een leeg antwoord" + (reason != null ? $" ({reason})" : "") + ".");
        if (reason == "max_output_tokens")
        {
            Log.Write($"{model}: antwoord afgekapt (max_output_tokens)");
            return sb.ToString().Trim() + Claude.Truncated;
        }
        return sb.ToString().Trim();
    }
}

/// <summary>Wie de samenvatting en het verslag schrijft: gemini, claude of openai (ChatGPT).</summary>
public static class Writer
{
    public static bool IsClaude => Config.Str("writer") == "claude";
    public static bool IsOpenAI => Config.Str("writer") == "openai";

    public static string Name => IsClaude ? "Claude" : IsOpenAI ? "ChatGPT" : "Gemini";

    public static string Label => IsClaude ? $"Claude ({Config.Str("claude_model")})"
                                : IsOpenAI ? $"ChatGPT ({Config.Str("openai_model")})"
                                : $"Gemini ({Config.Str("summary_model")})";

    /// <summary>Waarom deze schrijver niet kan (geen sleutel), of null.</summary>
    public static string? Unavailable(string writer) => writer switch
    {
        "claude" => Claude.Unavailable(),
        "openai" => ChatGpt.Unavailable(),
        _ => null,
    };
}
