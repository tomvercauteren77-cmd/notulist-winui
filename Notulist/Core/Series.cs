using System.Text.Json.Nodes;

namespace Notulist;

/// <summary>
/// Vergaderreeksen: per terugkerende vergadering (bv. "Teamoverleg", "Kerkraad") een eigen deelnemerslijst,
/// woordenlijst, keuze samenvatting/verslag, sjabloon en de laatste vergadering (vorig verslag + open acties).
/// Bewaard in config.json onder "series".
/// </summary>
public static class Series
{
    /// <summary>Instellingen die per reeks gelden; zonder reeks staan ze gewoon in config.json.</summary>
    public static readonly string[] ScopedKeys = ["people", "not_expected", "glossary", "output", "live_transcription", "assistant_on"];

    static JsonObject All() => Config.Node("series") as JsonObject ?? new JsonObject();

    public static List<string> Names() => All().Select(kv => kv.Key).OrderBy(x => x, StringComparer.CurrentCultureIgnoreCase).ToList();

    public static bool Exists(string name) => All().ContainsKey(name);

    public static JsonObject Get(string name) => All()[name] as JsonObject ?? new JsonObject();

    /// <summary>Huidige reeks, of "" (geen reeks).</summary>
    public static string Current
    {
        get => Config.Str("series_current") is { Length: > 0 } s && Exists(s) ? s : "";
        set => Config.Set("series_current", value);
    }

    /// <summary>Zoals <see cref="Current"/> zetten, maar met resultaat: false als het niet bewaard kon worden (dan ongewijzigd).</summary>
    public static bool SetCurrent(string value) => Config.Set("series_current", value);

    /// <summary>Instelling van een bestaande reeks. Een onbekende (hernoemde of verwijderde) reeks wordt niet opnieuw aangemaakt.</summary>
    public static bool Set(string name, string key, JsonNode? value)
    {
        var all = All();
        if (all[name] is not JsonObject s)
        {
            Log.Write($"reeks \"{name}\" bestaat niet (meer): {key} niet bewaard");
            return false;
        }
        all[name] = null;            // loskoppelen voor we het opnieuw toevoegen
        s[key] = value?.DeepClone();
        all[name] = s;
        return Config.Set("series", all);
    }

    /// <summary>Nieuwe reeks, gevuld met de huidige instellingen (deelnemers, woordenlijst ...).</summary>
    public static bool Create(string name, string from)
    {
        var all = All();
        var s = new JsonObject();
        foreach (var k in ScopedKeys)
            s[k] = (from != "" ? Get(from)[k]?.DeepClone() : Config.Node(k));
        all[name] = s;
        return Config.Set("series", all);
    }

    /// <returns>null als de reeks zelf niet hernoemd kon worden; anders de vergaderingen die hun oude reeksnaam hielden</returns>
    public static List<string>? Rename(string old, string name)
    {
        var all = All();
        if (all[old] is not JsonObject s || all.ContainsKey(name)) return null;
        all.Remove(old);
        all[name] = s;
        if (!Config.Set("series", all)) return null;
        if (Config.Str("series_current") == old) Current = name;
        // ook de vergaderingen van de reeks: anders vindt het archief ze niet meer onder de nieuwe naam en geldt er
        // een andere bewaartermijn voor hun opnames
        return Archive.RenameSeries(old, name).Failed;
    }

    public static bool Delete(string name)
    {
        var all = All();
        all.Remove(name);
        if (!Config.Set("series", all)) return false;
        if (Config.Str("series_current") == name) Current = "";
        return true;
    }

    // ------------------------------------------------------------------ instellingen per reeks (of globaal)
    static JsonNode? Scoped(string key)
    {
        var cur = Current;
        if (cur != "" && Get(cur)[key] is JsonNode n) return n;
        return cur == "" ? Config.Node(key) : null;
    }

    /// <summary>Aan/uit van de huidige reeks; heeft de reeks er (nog) geen eigen keuze voor, dan de instelling.</summary>
    public static bool Bool(string key, string? series = null)
    {
        var cur = series ?? Current;
        if (cur != "" && Get(cur)[key] is JsonValue v && v.TryGetValue<bool>(out var b)) return b;
        return Config.Bool(key);
    }

    public static string Str(string key) => Scoped(key) is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";

    public static List<string> List(string key) =>
        Scoped(key) is JsonArray a ? a.Select(x => x?.ToString() ?? "").Where(x => x != "").ToList() : new();

    public static bool SetScoped(string key, JsonNode? value) =>
        Current is { Length: > 0 } cur ? Set(cur, key, value) : Config.Set(key, value);

    public static bool SetScoped(string key, IEnumerable<string> list) =>
        SetScoped(key, new JsonArray(list.Select(x => (JsonNode)JsonValue.Create(x)!).ToArray()));

    // ------------------------------------------------------------------ laatste vergadering
    public static string? LastMeetingDir(string name) =>
        name != "" && Get(name)["laatste_vergadering"]?.ToString() is { Length: > 0 } d && Directory.Exists(d) ? d : null;

    /// <summary>Het verslag (of anders de samenvatting) van de laatste vergadering van de reeks.</summary>
    public static (string Name, string Text)? LastReport(string name)
    {
        if (LastMeetingDir(name) is not string d) return null;
        foreach (var k in new[] { "verslag", "samenvatting" })
        {
            var p = Path.Combine(d, k + ".md");
            if (File.Exists(p)) return ($"{k} {Path.GetFileName(d)}", File.ReadAllText(p));
        }
        return null;
    }

    public static (string Name, string Text)? Template(string name)
    {
        if (name == "") return null;
        var s = Get(name);
        return s["sjabloon"]?.ToString() is { Length: > 0 } t ? (s["sjabloon_naam"]?.ToString() ?? "sjabloon", t) : null;
    }
}
