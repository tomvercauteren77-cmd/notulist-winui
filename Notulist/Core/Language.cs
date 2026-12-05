namespace Notulist;

/// <summary>Taal van de vergadering (transcriptie) en van de samenvatting/het verslag.</summary>
public static class Language
{
    public record Option(string Code, string Label, string Adjective, string Name);

    /// <summary>Talen van de vergadering. Adjective: "een ... vergadering"; Name: "schrijf in het ...".</summary>
    public static readonly Option[] Spoken =
    [
        new("nl-BE", "Nederlands (Vlaanderen)", "Nederlandstalige (Vlaamse)", "Nederlands"),
        new("nl-NL", "Nederlands (Nederland)", "Nederlandstalige", "Nederlands"),
        new("en", "Engels", "Engelstalige", "Engels"),
        new("fr", "Frans", "Franstalige", "Frans"),
        new("de", "Duits", "Duitstalige", "Duits"),
        new("multi", "Meertalig (talen door elkaar)", "meertalige", "Nederlands"),
    ];

    /// <summary>Talen voor de samenvatting en het verslag; "" = zelfde als de vergadering.</summary>
    public static readonly Option[] Written =
    [
        new("", "Zelfde als de vergadering", "", ""),
        new("nl", "Nederlands", "", "Nederlands"),
        new("en", "Engels", "", "Engels"),
        new("fr", "Frans", "", "Frans"),
        new("de", "Duits", "", "Duits"),
    ];

    public static Option Meeting => Spoken.FirstOrDefault(o => o.Code == Config.Str("language")) ?? Spoken[0];

    /// <summary>Taal waarin samenvatting, verslag en acties geschreven worden ("Nederlands", "Engels" ...).</summary>
    public static string Output =>
        Written.FirstOrDefault(o => o.Code != "" && o.Code == Config.Str("output_language"))?.Name ?? Meeting.Name;

    public static bool OutputIsDutch => Output == "Nederlands";

    /// <summary>Opdracht voor de transcriptie: welke taal er gesproken wordt en dat er niet vertaald wordt.</summary>
    public static string TranscribeIntro()
    {
        var m = Meeting;
        var s = $"Transcribeer het fragment van een {m.Adjective} vergadering letterlijk, woord voor woord";
        s += m.Code == "multi"
            ? ", telkens in de taal waarin gesproken wordt; vertaal niets. "
            : m.Code.StartsWith("nl") ? ". " : $", in het {m.Name}; vertaal niets. ";
        return s;
    }

    /// <summary>Regel voor de schrijftaal van samenvatting en verslag.</summary>
    public static string WriteRule() => OutputIsDutch
        ? "Schrijf in het Nederlands."
        : $"Schrijf in het {Output}, ook de koppen, de kolomtitels en de vaste onderdelen die hierboven in het Nederlands staan.";
}
