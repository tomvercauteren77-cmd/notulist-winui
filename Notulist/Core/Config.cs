using System.Text.Json;
using System.Text.Json.Nodes;

namespace Notulist;

/// <summary>Instellingen in %LOCALAPPDATA%\Notulist\config.json.</summary>
public static class Config
{
    static readonly object Lock = new();
    static JsonObject _data = new();

    public static string Path { get; } = Environment.GetEnvironmentVariable("NOTULIST_CONFIG") is { Length: > 0 } p
        ? p
        : System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Notulist", "config.json");

    static readonly Dictionary<string, JsonNode> Defaults = new()
    {
        ["live_model"] = "gemini-3.5-flash",       // 2.5-flash is sinds december 2026 dicht voor nieuwe Google-projecten
        ["final_model"] = "gemini-3.8-flash",      // 2.5-pro geeft 404 voor nieuwe Google-projecten (december 2026)
        ["summary_model"] = "gemini-3.8-flash",
        ["writer"] = "gemini",
        ["claude_model"] = "claude-opus-5-5",
        ["claude_effort"] = "high",
        ["openai_model"] = "gpt-6.3-astra",
        ["openai_effort"] = "high",
        ["final_group_seconds"] = 180,
        ["audio_days"] = 0,                   // bewaartermijn opnames zonder reeks (0 = altijd bewaren); per reeks: series.<naam>.audio_dagen
        ["final_workers"] = 4,
        ["live_workers"] = 2,
        ["live_max_lag"] = 120,          // seconden: loopt live verder achter, dan eerst de nieuwste stukken
        ["data_dir"] = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Notulist"),
        ["glossary"] = "",
        ["mic"] = "",
        ["system_audio"] = false,
        ["actions_strict"] = false,               // actiepunten alleen bij een concrete afspraak (optie, standaard uit)
        ["live_transcription"] = true,            // live-transcriptie tijdens de opname (per reeks aan te passen)
        ["assistant_on"] = true,                  // assistent meteen aan bij de opname (als er een sleutel is; per reeks)
        ["guide_shown"] = false,                  // gids "eerste stappen" al eens getoond
        ["own_name"] = "",
        ["output"] = "samenvatting",
        ["use_voices"] = false,
        ["agenda_subpoints"] = true,        // agendapunten op twee niveaus tonen (bij een lange agenda toch alleen hoofdpunten)
        ["silence_warn_seconds"] = 30,
        ["network_wait_seconds"] = 900,
        ["series_current"] = "",
        ["language"] = "nl-BE",
        ["output_language"] = "",
        ["assistant_model"] = "claude-sonnet-5-5",
        ["assistant_interval_seconds"] = 90,
    };

    /// <summary>De standaardwaarde van een instelling (voor "standaard herstellen" in het instellingenvenster).</summary>
    public static JsonNode? Default(string key) => Defaults.GetValueOrDefault(key)?.DeepClone();

    static Config()
    {
        try
        {
            if (File.Exists(Path))
                _data = JsonNode.Parse(File.ReadAllText(Path)) as JsonObject ?? new();
        }
        catch (Exception e)
        {
            // niet stilzwijgend met lege instellingen verder en het bestand bij de volgende wijziging overschrijven:
            // eerst apart zetten, zodat reeksen, deelnemers en woordenlijsten terug te halen zijn
            Log.Write("config.json onleesbaar: " + e.Message);
            var copy = System.IO.Path.ChangeExtension(Path, $".beschadigd-{DateTime.Now:yyyyMMdd-HHmmss}.json");
            try
            {
                File.Copy(Path, copy, true);
                Damaged = copy;                                   // pas na een gelukte kopie melden waar ze staat
                Log.Write("onleesbare instellingen bewaard als " + copy);
            }
            catch (Exception c)
            {
                // geen kopie: het origineel is dan de enige kopie, dus niet overschrijven (alleen-lezen tot een herstart)
                Frozen = true;
                Log.Write("onleesbare config.json niet apart gezet, instellingen worden niet bewaard: " + c.Message);
            }
        }
    }

    /// <summary>Was config.json bij het opstarten onleesbaar: waar de kopie ervan staat (om te melden).</summary>
    public static string? Damaged { get; private set; }

    /// <summary>config.json was onleesbaar en kon niet apart gezet worden: niets bewaren, anders is het origineel weg.</summary>
    public static bool Frozen { get; private set; }

    /// <summary>Bewaren mislukt (met de reden); de app meldt dat, ook waar de aanroeper het resultaat niet nakijkt.</summary>
    public static event Action<string>? SaveFailed;

    /// <summary>Waarom het laatste bewaren mislukte (null als het lukte).</summary>
    public static string? LastError { get; private set; }

    static JsonNode? Get(string key)
    {
        lock (Lock)
            return _data.TryGetPropertyValue(key, out var v) && v is not null ? v : Defaults.GetValueOrDefault(key);
    }

    public static string Str(string key) => Get(key) is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";
    public static int Int(string key) => Get(key) is JsonValue v && v.TryGetValue<int>(out var i) ? i : 0;
    public static bool Bool(string key) => Get(key) is JsonValue v && v.TryGetValue<bool>(out var b) && b;

    public static List<string> List(string key) =>
        Get(key) is JsonArray a ? a.Select(x => x?.GetValue<string>() ?? "").Where(x => x != "").ToList() : new();

    /// <summary>Kopie van een samengestelde waarde (object of lijst), of null.</summary>
    public static JsonNode? Node(string key)
    {
        lock (Lock) return Get(key)?.DeepClone();
    }

    public static string DataDir =>
        Environment.GetEnvironmentVariable("NOTULIST_DATA") is { Length: > 0 } d ? d : Str("data_dir");

    /// <summary>
    /// Instelling bewaren. Atomair (een crash laat nooit een half bestand achter). Lukt het bewaren niet, dan blijft ook
    /// de waarde in het geheugen ongewijzigd en is het resultaat false (reden in <see cref="LastError"/>): wie daarna iets
    /// onomkeerbaars doet (opnames verwijderen), moet dat nakijken.
    /// </summary>
    public static bool Set(string key, JsonNode? value)
    {
        if (Frozen)
        {
            LastError = "het bestand met de instellingen is beschadigd en kon niet apart gezet worden";
            SaveFailed?.Invoke(LastError);
            return false;
        }
        string? failed = null;
        lock (Lock)
        {
            var had = _data.TryGetPropertyValue(key, out var old);
            if (old != null) _data.Remove(key);              // loskoppelen, om terug te kunnen zetten
            _data[key] = value;
            try
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
                Util.WriteAtomic(Path, _data.ToJsonString(new JsonSerializerOptions
                {
                    WriteIndented = true,
                    Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
                }));
                LastError = null;
            }
            catch (Exception e)
            {
                _data.Remove(key);
                if (had) _data[key] = old;
                LastError = failed = e.Message;
                Log.Write("config.json bewaren mislukt: " + e.Message);
            }
        }
        if (failed is null) return true;
        SaveFailed?.Invoke(failed);                          // buiten het slot melden
        return false;
    }

    public static bool Set(string key, IEnumerable<string> list) =>
        Set(key, new JsonArray(list.Select(x => (JsonNode)JsonValue.Create(x)!).ToArray()));

    public static JsonObject Models() => new()
    {
        ["live_model"] = Str("live_model"), ["final_model"] = Str("final_model"),
        ["summary_model"] = Str("summary_model"), ["writer"] = Str("writer"), ["claude_model"] = Str("claude_model"),
        ["openai_model"] = Str("openai_model"),
    };
}

public static class Keys
{
    /// <summary>Sleutel uit de omgeving, of uit HKCU\Environment (setx-waarde zonder nieuwe aanmelding).</summary>
    public static string? Env(string name)
    {
        var v = Environment.GetEnvironmentVariable(name);
        if (string.IsNullOrWhiteSpace(v) && !ProcessOnly)
            v = Environment.GetEnvironmentVariable(name, EnvironmentVariableTarget.User);
        return string.IsNullOrWhiteSpace(v) ? null : v.Trim();
    }

    public static string? Gemini => Env("GEMINI_API_KEY");
    public static string? Anthropic => Env("ANTHROPIC_API_KEY");
    public static string? OpenAI => Env("OPENAI_API_KEY");

    /// <summary>
    /// Met een eigen config.json (NOTULIST_CONFIG, tests) blijft een sleutel in dit proces: de echte sleutels van de
    /// gebruiker in Windows worden dan nooit overschreven.
    /// </summary>
    public static bool ProcessOnly => Environment.GetEnvironmentVariable("NOTULIST_CONFIG") is { Length: > 0 };

    /// <summary>Sleutel bewaren (null of leeg = verwijderen) als Windows-omgevingsvariabele van deze gebruiker.</summary>
    public static void Set(string name, string? value)
    {
        value = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        Environment.SetEnvironmentVariable(name, value);                     // dit proces: meteen in gebruik
        if (!ProcessOnly)
            Environment.SetEnvironmentVariable(name, value, EnvironmentVariableTarget.User);   // HKCU\Environment
        Log.Write($"{name} {(value is null ? "verwijderd" : "bewaard")}{(ProcessOnly ? " (alleen dit proces)" : "")}");
    }

    /// <summary>Kort teken dat een sleutel er is, zonder hem te tonen.</summary>
    public static string Describe(string? key) => key is null ? "niet ingesteld" : "ingesteld";
}

public static class Log
{
    public static event Action<string>? Line;
    static readonly object L = new();

    const long MaxSize = 5_000_000;           // daarboven wordt het logboek notulist.vorige.log
    const int MaxSteps = 40;
    static readonly Queue<string> Steps = new();

    public static string FilePath => System.IO.Path.Combine(System.IO.Path.GetDirectoryName(Config.Path)!, "notulist.log");

    // vangnet: sleutelachtige tekst (Google, Anthropic, OpenAI, ?key=) nooit in het logboek, ook niet via een foutmelding
    static readonly System.Text.RegularExpressions.Regex Secret = new(
        @"AIza[0-9A-Za-z_\-]{20,}|sk-ant-[0-9A-Za-z_\-]{10,}|sk-(?:proj-)?[0-9A-Za-z_\-]{20,}|(?<=[?&]key=)[^&\s""]+|(?<=Bearer )[0-9A-Za-z_\-\.]{20,}",
        System.Text.RegularExpressions.RegexOptions.Compiled);
    public static string Mask(string s) => Secret.Replace(s, "[sleutel verborgen]");

    public static void Write(string msg)
    {
        var line = DateTime.Now.ToString("HH:mm:ss ") + Mask(msg);
        System.Diagnostics.Debug.WriteLine(line);
        lock (L)
        {
            try
            {
                var path = FilePath;
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
                if (File.Exists(path) && new FileInfo(path).Length > MaxSize)
                    File.Move(path, System.IO.Path.ChangeExtension(path, ".vorige.log"), true);
                File.AppendAllText(path, line + Environment.NewLine);
            }
            catch { /* logboek is niet belangrijk genoeg om op te falen */ }
        }
        Line?.Invoke(line);
    }

    /// <summary>Begin van een sessie: datum, versie en Windows-versie (de regels zelf hebben alleen een uur).</summary>
    public static void Start(string version)
    {
        Write($"===== Notulist {version} gestart op {DateTime.Now:yyyy-MM-dd}, Windows {Environment.OSVersion.Version}, " +
              $".NET {Environment.Version}, proces {Environment.ProcessId}");
    }

    /// <summary>Een handeling van de gebruiker onthouden (niet naar het bestand); bij een fout komen de laatste mee in het logboek.</summary>
    public static void Step(string what)
    {
        lock (L)
        {
            Steps.Enqueue(DateTime.Now.ToString("HH:mm:ss.fff ") + what);
            while (Steps.Count > MaxSteps) Steps.Dequeue();
        }
    }

    /// <summary>Een onverwachte fout volledig in het logboek: soort, foutcode, melding, stapelspoor, onderliggende fouten en de laatste handelingen.</summary>
    public static void Crash(string where, Exception? ex, string? message = null)
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"!!!!! ONVERWACHTE FOUT ({where})");
        if (!string.IsNullOrWhiteSpace(message)) sb.AppendLine("melding: " + message.Trim());
        for (var (e, depth) = (ex, 0); e is not null && depth < 6; e = e.InnerException, depth++)
        {
            sb.AppendLine($"{(depth == 0 ? "fout" : "onderliggend")}: {e.GetType().FullName} (0x{e.HResult:X8})");
            sb.AppendLine("  " + e.Message.Trim().Replace("\n", "\n  "));
            if (!string.IsNullOrWhiteSpace(e.StackTrace)) sb.AppendLine(e.StackTrace.TrimEnd());
        }
        string[] steps;
        lock (L) steps = Steps.ToArray();
        sb.AppendLine("laatste handelingen:" + (steps.Length == 0 ? " (geen)" : ""));
        foreach (var s in steps) sb.AppendLine("  " + s);
        Write(sb.ToString().TrimEnd());
    }
}
