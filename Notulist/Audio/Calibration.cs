using System.Text.Json.Nodes;

namespace Notulist;

/// <summary>
/// Meetresultaat van de microfoontest, per microfoon bewaard in config.json ("mic_calibration"). Bepaalt de
/// versterking van de microfoon, de drempel voor "spraak" (knippen, bewaking, kanaalherkenning) en hoeveel van het
/// computergeluid in de microfoon lekt (headset).
/// </summary>
public record MicProfile(double Noise, double Speech, double Peak, double Clip, double Leak, DateTime When)
{
    /// <summary>Bruikbaar om op af te stemmen: er was spraak boven de ruis.</summary>
    public bool Usable => Peak >= 0.001 && Speech > 0 && Speech >= Noise * 2;

    public const double Target = 0.08;          // gewenst spraakniveau (RMS) na versterking

    /// <summary>Digitale versterking: stille microfoons tot 4x, nooit verzwakken.</summary>
    public double Gain => Speech > 0 ? Math.Clamp(Target / Speech, 1, 4) : 1;

    /// <summary>Spraakdrempel (RMS, vóór versterking): tussen ruis en spraak in.</summary>
    public double Threshold => Math.Max(0.0015, Math.Min(Speech * 0.4, Math.Max(Noise * 3, Math.Sqrt(Math.Max(Noise, 1e-5) * Speech))));

    public double SnrDb => 20 * Math.Log10(Math.Max(Speech, 1e-5) / Math.Max(Noise, 1e-5));

    /// <summary>Verhouding microfoon/computergeluid waaronder microfoongeluid als lek telt (0 = niet gemeten).</summary>
    public double LeakRatio => Leak > 0 ? Math.Clamp(Leak * 2.5, 0.1, 0.6) : 0.25;

    public static double Db(double rms) => 20 * Math.Log10(Math.Max(rms, 1e-5));

    /// <summary>Oordeel en advies in gewone taal.</summary>
    public (bool Ok, string Verdict, string Advice) Assess()
    {
        if (Peak < 0.001)
            return (false, "Geen signaal: de microfoon geeft alleen stilte",
                    "Deze microfoon levert niets: ze staat gedempt of uitgeschakeld, of Windows geeft geen toegang. Controleer " +
                    "Instellingen > Systeem > Geluid > Invoer (volume, niet gedempt) en Instellingen > Privacy > Microfoon " +
                    "(toegang voor bureaublad-apps), of kies een andere microfoon.");
        if (Speech <= 0 || Speech < Noise * 2)
            return (false, "Geen spraak gehoord",
                    "Notulist hoorde je niet spreken. Kies de juiste microfoon, controleer of ze niet gedempt is " +
                    "(Windows: Instellingen > Systeem > Geluid > Invoer) en probeer opnieuw.");
        if (Clip > 0.002 || Peak >= 0.99)
            return (false, "Te luid: het geluid wordt afgekapt",
                    "Zet het microfoonvolume lager (Windows: Instellingen > Systeem > Geluid > Invoer > Volume) " +
                    "of houd de microfoon verder weg, en test opnieuw.");
        if (SnrDb < 12)
            return (false, "Veel achtergrondgeluid",
                    "De ruis is bijna even luid als je stem. Zet de microfoon dichter bij de sprekers, sluit ramen of " +
                    "zet ventilatoren uit, of kies een betere microfoon.");
        if (Speech < 0.01)
            return (true, "Bruikbaar, maar stil",
                    $"Notulist versterkt de microfoon {Gain:0.0}x. Beter is het microfoonvolume in Windows hoger te zetten " +
                    "of de microfoon dichter bij de sprekers te plaatsen.");
        if (SnrDb < 20)
            return (true, "Bruikbaar, met wat ruis",
                    "Spraak is goed verstaanbaar. Met minder achtergrondgeluid wordt de transcriptie nog beter.");
        return (true, "Goed", Gain > 1.05 ? $"Notulist versterkt de microfoon {Gain:0.0}x." : "Niets aan te passen.");
    }

    public JsonObject ToJson() => new()
    {
        ["ruis"] = Math.Round(Noise, 5), ["spraak"] = Math.Round(Speech, 5), ["piek"] = Math.Round(Peak, 4),
        ["afgekapt"] = Math.Round(Clip, 5), ["lek"] = Math.Round(Leak, 4), ["datum"] = When.ToString("s"),
    };

    static double D(JsonNode? n) => n is JsonValue v && v.TryGetValue<double>(out var d) ? d : 0;

    public static MicProfile? FromJson(JsonNode? n) => n is JsonObject o
        ? new MicProfile(D(o["ruis"]), D(o["spraak"]), D(o["piek"]), D(o["afgekapt"]), D(o["lek"]),
                         DateTime.TryParse(o["datum"]?.ToString(), out var w) ? w : DateTime.MinValue)
        : null;

    public static MicProfile? Load(string mic) =>
        mic == "" ? null : FromJson((Config.Node("mic_calibration") as JsonObject)?[mic]);

    public static void Save(string mic, MicProfile p)
    {
        var all = Config.Node("mic_calibration") as JsonObject ?? new JsonObject();
        all[mic] = p.ToJson();
        Config.Set("mic_calibration", all);
    }

    public static void Forget(string mic)
    {
        if (Config.Node("mic_calibration") is not JsonObject all) return;
        all.Remove(mic);
        Config.Set("mic_calibration", all);
    }
}

public static class Calibration
{
    /// <summary>RMS per frame van 100 ms.</summary>
    public static List<double> Frames(byte[] pcm)
    {
        var res = new List<double>();
        for (int i = 0; i + 3200 <= pcm.Length; i += 3200) res.Add(Util.Rms(pcm.AsSpan(i, 3200)));
        return res;
    }

    static double Median(List<double> xs)
    {
        if (xs.Count == 0) return 0;
        var s = xs.OrderBy(x => x).ToList();
        return s[s.Count / 2];
    }

    /// <summary>
    /// Ruis = mediaan van de stille frames; spraak = gemiddelde van de luidste helft van de frames die duidelijk
    /// boven de ruis liggen; piek en aandeel afgekapte monsters uit de spraakopname.
    /// </summary>
    public static MicProfile Analyze(byte[] silence, byte[] speech, double leak = 0)
    {
        var noise = Median(Frames(silence));
        var active = Frames(speech).Where(f => f > Math.Max(noise * 2, 0.0015)).OrderByDescending(f => f).ToList();
        var sp = active.Count >= 5 ? active.Take(Math.Max(1, active.Count / 2)).Average() : 0;
        int n = speech.Length / 2, clipped = 0;
        double peak = 0;
        for (int i = 0; i < n; i++)
        {
            var v = Math.Abs(BitConverter.ToInt16(speech, i * 2) / 32768.0);
            if (v > peak) peak = v;
            if (v >= 0.98) clipped++;
        }
        return new MicProfile(noise, sp, peak, n > 0 ? clipped / (double)n : 0, leak, DateTime.Now);
    }

    /// <summary>Lek van het computergeluid naar de microfoon: (microfoon tijdens de toon, min ruis) / computergeluid.</summary>
    public static double Leak(double micDuringTone, double noise, double sysLevel) =>
        sysLevel > 0.002 ? Math.Max(0, micDuringTone - noise) / sysLevel : 0;

    /// <summary>16-bit PCM versterken, met harde grens (geen overloop).</summary>
    public static byte[] ApplyGain(byte[] pcm, double gain)
    {
        if (Math.Abs(gain - 1) < 0.01) return pcm;
        var o = new byte[pcm.Length];
        for (int i = 0; i + 1 < pcm.Length; i += 2)
        {
            var x = (int)Math.Round(BitConverter.ToInt16(pcm, i) * gain);
            x = Math.Clamp(x, short.MinValue, short.MaxValue);
            o[i] = (byte)x;
            o[i + 1] = (byte)(x >> 8);
        }
        return o;
    }

    /// <summary>Sinustoon (16 kHz mono PCM) voor de lektest.</summary>
    public static byte[] Tone(double hz, double seconds, double amp)
    {
        int n = (int)(seconds * Util.SR);
        var b = new byte[n * 2];
        for (int i = 0; i < n; i++)
        {
            var fade = Math.Min(1, Math.Min(i, n - i) / (0.02 * Util.SR));
            BitConverter.TryWriteBytes(b.AsSpan(i * 2), (short)(Math.Sin(2 * Math.PI * hz * i / Util.SR) * amp * fade * 32767));
        }
        return b;
    }
}
