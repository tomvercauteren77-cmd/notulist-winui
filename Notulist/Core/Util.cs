using System.Text.RegularExpressions;

namespace Notulist;

public static partial class Util
{
    public const int SR = 16000;

    public static List<string> Names(string? text) =>
        Regex.Split(text ?? "", @"[,\r\n;]+").Select(x => x.Trim()).Where(x => x != "").ToList();   // WinUI-tekstvak: \r

    /// <summary>Klanksleutel voor één woord: hoofdletters, leestekens en Nederlandse spellingvarianten tellen niet
    /// (KLIQ'T, Kliqt, KLIkt -> klikt; Fotografie/Photographie; tijd/teid).</summary>
    public static string SoundKey(string w)
    {
        var s = Regex.Replace(w.ToLowerInvariant(), @"['’`\-.]", "");
        s = s.Replace("ck", "k").Replace("qu", "kw").Replace("q", "k").Replace("ph", "f").Replace("ij", "ei")
             .Replace("y", "i").Replace("c", "k").Replace("dt", "t");
        s = Regex.Replace(s, @"d$", "t");
        s = Regex.Replace(s, @"(.)\1+", "$1");
        return s;
    }

    /// <summary>
    /// Zet woorden uit de woordenlijst in de juiste schrijfwijze, ook als het model ze anders schreef: zelfde
    /// klanksleutel (zie <see cref="SoundKey"/>) of, voor termen van meerdere woorden, dezelfde woorden in een andere
    /// hoofdletter/leesteken-vorm. Is de term een afkorting of merknaam (hoofdletters na de eerste letter), dan blijft
    /// een woord helemaal in kleine letters staan ("het klikt goed" blijft, "KLIQ'T" wordt "KLIKT").
    /// </summary>
    public static string ApplyGlossary(string text, string? glossary)
    {
        foreach (var term in Names(glossary).OrderByDescending(t => t.Length))
        {
            if (term.Contains(' '))
            {
                var words = term.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(Regex.Escape);
                text = Regex.Replace(text, @"(?<![\p{L}\p{N}])" + string.Join(@"[\s\-]+", words) + @"(?![\p{L}\p{N}])", term,
                                     RegexOptions.IgnoreCase);
                continue;
            }
            if (term.Length < 3) continue;
            var key = SoundKey(term);
            bool termHasUpper = term.Skip(1).Any(char.IsUpper);      // afkorting/merknaam (KLIKT, LPG), niet "Vredeslicht"
            text = Regex.Replace(text, @"(?<![\p{L}\p{N}])[\p{L}\p{N}][\p{L}\p{N}'’\-]*[\p{L}\p{N}]|(?<![\p{L}\p{N}])[\p{L}\p{N}](?![\p{L}\p{N}])", m =>
            {
                var w = m.Value;
                if (w == term || SoundKey(w) != key) return w;
                if (termHasUpper && w.All(c => !char.IsLetter(c) || char.IsLower(c))) return w;
                return term;
            });
        }
        return text;
    }

    public static string FmtT(double sec)
    {
        var s = (int)sec;
        return s >= 3600 ? $"{s / 3600}:{s % 3600 / 60:00}:{s % 60:00}" : $"{s / 60:00}:{s % 60:00}";
    }

    /// <summary>"mm:ss" of "h:mm:ss" naar seconden; null als het geen tijd is.</summary>
    public static double? ParseT(string s)
    {
        var m = Regex.Match(s.Trim(), @"^(?:(\d+):)?(\d{1,3}):(\d{2})$");
        if (!m.Success) return null;
        return (m.Groups[1].Success ? int.Parse(m.Groups[1].Value) * 3600 : 0) +
               int.Parse(m.Groups[2].Value) * 60 + int.Parse(m.Groups[3].Value);
    }

    static readonly System.Text.Json.JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static string Json(System.Text.Json.Nodes.JsonNode n) => n.ToJsonString(JsonOpts);

    /// <summary>Eerst naar een tijdelijk bestand, dan vervangen: een crash halverwege laat het oude bestand heel.</summary>
    public static void WriteAtomic(string path, string text)
    {
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, text);
        MoveReplacing(tmp, path);
    }

    /// <summary>Zoals WriteAtomic voor tekst: een half geschreven bestand (schijf vol, crash) staat nooit onder de echte naam.</summary>
    public static void WriteAtomic(string path, byte[] data)
    {
        var tmp = path + ".tmp";
        File.WriteAllBytes(tmp, data);
        MoveReplacing(tmp, path);
    }

    /// <summary>Tijdelijk bestand over het echte zetten. Leest een andere draad (archief) of een virusscanner het echte bestand
    /// net, dan weigert Windows het vervangen even ("access denied"): dan kort opnieuw proberen. Blijft het mislukken
    /// (alleen-lezen, geen rechten), dan gaat de fout door en blijft het tijdelijke bestand niet achter.</summary>
    static void MoveReplacing(string tmp, string path)
    {
        for (var attempt = 0; ; attempt++)
        {
            try { File.Move(tmp, path, true); return; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < 5)
            {
                Thread.Sleep(20 * (attempt + 1));
            }
            catch
            {
                try { File.Delete(tmp); } catch { }
                throw;
            }
        }
    }

    public static string Slug(string s, int max = 60)
    {
        var x = Regex.Replace(s, @"[^\w\- ]+", "").Trim();
        if (x.Length > max) x = x[..max].Trim();
        return x;
    }

    // ------------------------------------------------------------------ audio

    public static byte[] WavBytes(byte[] pcm)
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write("RIFF"u8);
        w.Write(36 + pcm.Length);
        w.Write("WAVEfmt "u8);
        w.Write(16);
        w.Write((short)1);       // PCM
        w.Write((short)1);       // mono
        w.Write(SR);
        w.Write(SR * 2);
        w.Write((short)2);
        w.Write((short)16);
        w.Write("data"u8);
        w.Write(pcm.Length);
        w.Write(pcm);
        w.Flush();
        return ms.ToArray();
    }

    /// <summary>PCM uit een WAV-bestand: 16 kHz mono 16-bit (andere frequenties en stereo worden omgezet).</summary>
    public static byte[] ReadWavPcm(byte[] wav)
    {
        int pos = 12, ch = 1, rate = SR, bits = 16;
        byte[]? data = null;
        while (pos + 8 <= wav.Length)
        {
            var id = System.Text.Encoding.ASCII.GetString(wav, pos, 4);
            var len = BitConverter.ToInt32(wav, pos + 4);
            var body = pos + 8;
            if (id == "fmt ")
            {
                ch = BitConverter.ToInt16(wav, body + 2);
                rate = BitConverter.ToInt32(wav, body + 4);
                bits = BitConverter.ToInt16(wav, body + 14);
            }
            else if (id == "data")
            {
                len = Math.Min(len, wav.Length - body);
                data = wav[body..(body + len)];
                break;
            }
            pos = body + len + (len & 1);
        }
        if (data is null) throw new InvalidDataException("Geen geldig WAV-bestand");
        if (bits != 16) throw new InvalidDataException("Alleen 16-bit WAV wordt ondersteund");
        return ToMono16k(data, data.Length, ch, rate);
    }

    /// <summary>16-bit PCM (ch kanalen, rate Hz) naar 16 kHz mono.</summary>
    static byte[] ToMono16k(byte[] data, int count, int ch, int rate)
    {
        var s = new short[count / 2];
        Buffer.BlockCopy(data, 0, s, 0, s.Length * 2);
        if (ch > 1)
        {
            var m = new short[s.Length / ch];
            for (int i = 0; i < m.Length; i++)
            {
                int sum = 0;
                for (int c = 0; c < ch; c++) sum += s[i * ch + c];
                m[i] = (short)(sum / ch);
            }
            s = m;
        }
        if (rate != SR)
        {
            var step = rate / (double)SR;
            var r = new short[(int)(s.Length / step)];
            for (int i = 0; i < r.Length; i++) r[i] = s[(int)(i * step)];
            s = r;
        }
        var outb = new byte[s.Length * 2];
        Buffer.BlockCopy(s, 0, outb, 0, outb.Length);
        return outb;
    }

    public static byte[] ReadPcmFile(string path) => ReadWavPcm(File.ReadAllBytes(path));

    /// <summary>Versterk stille opnames (spreker ver van de microfoon) tot een piek van ~-6 dB.</summary>
    public static byte[] Normalize(byte[] pcm, double target = 0.5, double maxGain = 8.0)
    {
        int n = pcm.Length / 2;
        if (n == 0) return pcm;
        int peak = 0;
        for (int i = 0; i < n; i++)
        {
            int v = Math.Abs((int)BitConverter.ToInt16(pcm, i * 2));
            if (v > peak) peak = v;
        }
        double p = peak / 32768.0;
        if (p <= 0 || p >= target) return pcm;
        double g = Math.Min(maxGain, target / p);
        if (g < 1.15) return pcm;
        var outb = new byte[n * 2];
        for (int i = 0; i < n; i++)
        {
            int v = (int)(BitConverter.ToInt16(pcm, i * 2) * g);
            BitConverter.TryWriteBytes(outb.AsSpan(i * 2), (short)Math.Clamp(v, -32767, 32767));
        }
        return outb;
    }

    public static double Rms(ReadOnlySpan<byte> pcm)
    {
        int n = pcm.Length / 2;
        if (n == 0) return 0;
        double sum = 0;
        for (int i = 0; i < n; i++)
        {
            double v = (short)(pcm[i * 2] | (pcm[i * 2 + 1] << 8));
            sum += v * v;
        }
        return Math.Sqrt(sum / n) / 32768.0;
    }

    /// <summary>Hele audiobestand als 16 kHz mono PCM (voor korte bestanden en tests; lange: <see cref="StreamAudioFile"/>).</summary>
    public static byte[] LoadAudioFile(string path)
    {
        using var ms = new MemoryStream();
        StreamAudioFile(path, b => ms.Write(b));
        return ms.ToArray();
    }

    /// <summary>
    /// Geluid uit een audio- of videobestand als 16 kHz mono PCM, per blok van een seconde aan <paramref name="sink"/>:
    /// ook een opname van uren staat nooit in zijn geheel in het geheugen. Eerst met Media Foundation van Windows
    /// (wav, mp3, m4a, mp4 zoals een Teams-opname: alleen het geluid, wma, flac); lukt dat niet: wav zelf inlezen,
    /// anders ffmpeg als dat geïnstalleerd is (bv. ogg). Elke poging schrijft eerst naar een tijdelijk bestand: pas als
    /// het hele bestand gelezen is, gaat het naar <paramref name="sink"/>. Een bestand dat halverwege stukloopt, laat
    /// dus geen halve vergadering achter, en de volgende manier krijgt een eerlijke kans.
    /// </summary>
    public static void StreamAudioFile(string path, Action<byte[]> sink)
    {
        var tmp = DecodeAudioFile(path);
        try { StreamPcmFile(tmp, sink); }
        finally { try { File.Delete(tmp); } catch { } }
    }

    /// <summary>
    /// Het hele bestand omzetten naar een tijdelijk bestand met 16 kHz mono PCM (zie <see cref="StreamAudioFile"/>).
    /// Gooit bij een bestand dat niet te lezen is; de aanroeper verwijdert het tijdelijke bestand.
    /// </summary>
    public static string DecodeAudioFile(string path)
    {
        CleanImportTemp();
        var tmp = Path.Combine(Path.GetTempPath(), $"notulist-import-{Guid.NewGuid():N}.pcm");
        try
        {
            string? mfError = null;
            bool ok = TryDecode(tmp, w => StreamWithMediaFoundation(path, w), ref mfError);
            if (!ok && Path.GetExtension(path).Equals(".wav", StringComparison.OrdinalIgnoreCase))
            {
                string? wavError = null;
                ok = TryDecode(tmp, w => StreamWav(path, w), ref wavError);
                if (!ok) mfError = wavError;
            }
            if (!ok)
            {
                var ff = FindOnPath("ffmpeg.exe")
                         ?? throw new InvalidOperationException($"Dit bestand kan Windows niet lezen ({mfError}). Installeer ffmpeg " +
                                                                "(winget install Gyan.FFmpeg) voor andere formaten, zoals ogg.");
                string? ffError = null;
                if (!TryDecode(tmp, w => StreamWithFfmpeg(ff, path, w), ref ffError))
                    throw new InvalidOperationException(ffError);
            }
            return tmp;
        }
        catch
        {
            try { File.Delete(tmp); } catch { }
            throw;
        }
    }

    /// <summary>Een PCM-bestand per seconde aan <paramref name="sink"/> geven.</summary>
    public static void StreamPcmFile(string pcmPath, Action<byte[]> sink)
    {
        using var f = File.OpenRead(pcmPath);
        var buf = new byte[SR * 2];
        int fill, n;
        do
        {
            fill = 0;
            while (fill < buf.Length && (n = f.Read(buf, fill, buf.Length - fill)) > 0) fill += n;
            if (fill > 1) sink(buf[..(fill / 2 * 2)]);
        } while (fill == buf.Length);
    }

    /// <summary>Eén manier van inlezen naar het tijdelijke bestand; false (met de fout) als ze niet lukt of niets geeft.</summary>
    static bool TryDecode(string tmp, Action<Action<byte[]>> decode, ref string? error)
    {
        try
        {
            long total = 0;
            using (var f = new FileStream(tmp, FileMode.Create, FileAccess.Write))
                decode(b =>
                {
                    try { f.Write(b); }
                    catch (IOException e) { throw new TempWriteException(e); }
                    total += b.Length;
                });
            if (total == 0) throw new InvalidOperationException("geen geluid gevonden");
            return true;
        }
        catch (Exception e) when (e is not TempWriteException && e.InnerException is not TempWriteException)
        {
            error = e.Message;
            return false;
        }
        catch (Exception e)
        {
            var io = (e as TempWriteException ?? (TempWriteException)e.InnerException!).InnerException!;
            throw new InvalidOperationException($"Te weinig ruimte voor het tijdelijke bestand in {Path.GetDirectoryName(tmp)}: {io.Message}");
        }
    }

    sealed class TempWriteException(IOException e) : Exception(e.Message, e);

    /// <summary>Tijdelijke importbestanden van een vorige keer (crash, stroom weg) opruimen.</summary>
    static void CleanImportTemp()
    {
        try
        {
            foreach (var f in Directory.EnumerateFiles(Path.GetTempPath(), "notulist-import-*.pcm"))
                if (File.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddHours(-12)) try { File.Delete(f); } catch { }
        }
        catch { }
    }

    static readonly byte[] PcmSubformat = new Guid("00000001-0000-0010-8000-00aa00389b71").ToByteArray();

    /// <summary>16-bit WAV per seconde lezen en omzetten (als Media Foundation het bestand niet aankan).</summary>
    static void StreamWav(string path, Action<byte[]> sink)
    {
        using var f = File.OpenRead(path);
        using var r = new BinaryReader(f);
        if (f.Length < 12 || System.Text.Encoding.ASCII.GetString(r.ReadBytes(12)) is var head && (!head.StartsWith("RIFF") || head[8..] != "WAVE"))
            throw new InvalidDataException("Geen geldig WAV-bestand");
        int ch = 0, rate = 0, bits = 0, tag = 0;
        while (f.Position + 8 <= f.Length)
        {
            var id = System.Text.Encoding.ASCII.GetString(r.ReadBytes(4));
            long len = r.ReadUInt32();
            long body = f.Position;
            if (id == "fmt ")
            {
                if (len < 16) throw new InvalidDataException("Geen geldig WAV-formaat");
                tag = r.ReadUInt16();
                ch = r.ReadInt16();
                rate = r.ReadInt32();
                f.Position = body + 14;
                bits = r.ReadInt16();
                if (tag == 0xFFFE)                 // WAVE_FORMAT_EXTENSIBLE: subformaat moet PCM zijn
                {
                    if (len < 40) throw new InvalidDataException("Geen geldig WAV-formaat");
                    f.Position = body + 24;
                    tag = r.ReadBytes(16).SequenceEqual(PcmSubformat) ? 1 : -1;
                }
            }
            else if (id == "data")
            {
                if (ch == 0) throw new InvalidDataException("WAV-bestand zonder formaat vóór de geluidsgegevens");
                if (tag != 1) throw new InvalidDataException("Alleen gewone (PCM) WAV wordt ondersteund");
                if (bits != 16) throw new InvalidDataException("Alleen 16-bit WAV wordt ondersteund");
                if (ch < 1 || ch > 32 || rate < 4000 || rate > 384000) throw new InvalidDataException("Geen geldig WAV-bestand");
                long left = Math.Min(len, f.Length - body);
                var buf = new byte[rate * ch * 2];            // één seconde
                while (left > 0)
                {
                    int want = (int)Math.Min(buf.Length, left), fill = 0, n;
                    while (fill < want && (n = f.Read(buf, fill, want - fill)) > 0) fill += n;
                    if (fill == 0) break;
                    left -= fill;
                    fill -= fill % (ch * 2);
                    if (fill > 0) sink(ToMono16k(buf, fill, ch, rate));
                }
                return;
            }
            f.Position = body + len + (len & 1);
        }
        throw new InvalidDataException("Geen geldig WAV-bestand");
    }

    /// <summary>Geluid via ffmpeg (16 kHz mono PCM), per seconde.</summary>
    static void StreamWithFfmpeg(string ff, string path, Action<byte[]> sink)
    {
        var psi = new System.Diagnostics.ProcessStartInfo(ff)
        {
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
        };
        foreach (var a in new[] { "-v", "error", "-i", path, "-ac", "1", "-ar", SR.ToString(), "-f", "s16le", "-" })
            psi.ArgumentList.Add(a);
        using var p = System.Diagnostics.Process.Start(psi)!;
        var errTask = p.StandardError.ReadToEndAsync();
        var outp = p.StandardOutput.BaseStream;
        var buf = new byte[SR * 2];
        int fill = 0, n;
        while ((n = outp.Read(buf, fill, buf.Length - fill)) > 0)
        {
            fill += n;
            if (fill == buf.Length) { sink(buf.ToArray()); fill = 0; }
        }
        if (fill > 1) sink(buf[..(fill / 2 * 2)]);
        p.WaitForExit();
        if (p.ExitCode != 0) throw new InvalidOperationException("ffmpeg: " + errTask.Result.Trim());
    }

    /// <summary>Geluid via Media Foundation (16 kHz mono PCM), per seconde; video wordt niet gelezen.</summary>
    static void StreamWithMediaFoundation(string path, Action<byte[]> sink)
    {
        using var reader = new NAudio.Wave.MediaFoundationReader(path);
        using var resampler = new NAudio.Wave.MediaFoundationResampler(reader, new NAudio.Wave.WaveFormat(SR, 16, 1));
        var buf = new byte[SR * 2];
        int n;
        while ((n = resampler.Read(buf, 0, buf.Length)) > 0) sink(buf[..(n / 2 * 2)]);
    }

    static string? FindOnPath(string exe)
    {
        var paths = (Environment.GetEnvironmentVariable("PATH") ?? "") + ";" +
                    (Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.User) ?? "");
        foreach (var d in paths.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var f = Path.Combine(d.Trim(), exe);
                if (File.Exists(f)) return f;
            }
            catch { }
        }
        return null;
    }

    // ------------------------------------------------------------------ tekst

    static string[] NormWords(IList<string> words) =>
        words.Select(w => Regex.Replace(w.ToLowerInvariant(), @"\W+", "")).ToArray();

    static List<string> CollapseLoops(List<string> words, int maxN = 8, int keep = 2)
    {
        var norm = NormWords(words).ToList();
        bool changed = true;
        while (changed)
        {
            changed = false;
            for (int n = 1; n <= maxN; n++)
            {
                int i = 0;
                while (i + n * (keep + 1) <= words.Count)
                {
                    var pat = norm.GetRange(i, n);
                    if (pat.Any(x => x != ""))
                    {
                        int reps = 1;
                        while (i + (reps + 1) * n <= words.Count && norm.GetRange(i + reps * n, n).SequenceEqual(pat))
                            reps++;
                        if (reps > keep)
                        {
                            words.RemoveRange(i + keep * n, (reps - keep) * n);
                            norm.RemoveRange(i + keep * n, (reps - keep) * n);
                            changed = true;
                        }
                    }
                    i++;
                }
            }
        }
        return words;
    }

    /// <summary>Herhalingslussen en '[stilte]'-markeringen weghalen.</summary>
    public static string Dedupe(string text)
    {
        var outl = new List<string>();
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (Regex.IsMatch(line, @"^\s*[\[(]?\s*stilte\s*[\])]?\s*\.?\s*$", RegexOptions.IgnoreCase)) continue;
            var m = Regex.Match(line, @"^(\s*[\w .'-]{1,30}:\s+)");
            var (prefix, rest) = m.Success ? (m.Groups[1].Value, line[m.Length..]) : ("", line);
            line = prefix + string.Join(' ', CollapseLoops(rest.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList()));
            if (outl.Count >= 2 && line.Trim() != "" && line.Trim() == outl[^1].Trim() && line.Trim() == outl[^2].Trim())
                continue;
            outl.Add(line);
        }
        return string.Join('\n', outl).Trim();
    }

    /// <summary>
    /// Mag Notulist waarschuwen dat de microfoon geen signaal geeft? Niet tijdens een online vergadering terwijl de anderen
    /// praten (computergeluid): een speakerphone met echo-onderdrukking geeft dan echte digitale stilte, en
    /// de mensen in de zaal luisteren gewoon. Praat iemand met een gedempte microfoon, dan zwijgen de anderen meestal:
    /// dan komt de waarschuwing wel.
    /// </summary>
    public static bool MicSilenceWarns(bool online, double systemSilentFor) => !online || systemSilentFor > 10;

    /// <summary>Minder dan zoveel seconden aanhoudende klank in een stuk of deel: daar valt (bijna) niets te transcriberen.</summary>
    public const double LittleSpeech = 2.0;

    /// <summary>
    /// Transcriptie nakijken tegen de gemeten spraak (seconden aanhoudende klank, -1 = niet gemeten).
    /// Kind: "ok"; "stil" (leeg of [stilte] bij weinig spraak: geen fout); "leeg" (leeg antwoord terwijl er spraak was:
    /// mislukt); "weggelaten" (veel tekst bij zo goed als geen spraak: vermoedelijk verzonnen; de tekst komt in
    /// Dropped); "analyse" (uitleg van het model zelf in de tekst: opnieuw vragen); "ruis" ([stilte] bij aanhoudend geluid: gemarkeerd, geen waarschuwing); "verdacht" (meer woorden dan bij de spraak past, of een zin die steeds terugkomt: tekst blijft, met
    /// waarschuwing). Een zin die vaker dan twee keer terugkomt (een AI in een lus), wordt daarna weggelaten.
    /// </summary>
    public static (string Text, string Kind, string? Why, string? Dropped) CheckTranscript(string text, double speech)
    {
        var t = text.Trim();
        bool known = speech >= 0;
        if (t == "")
            return known && speech < LittleSpeech
                ? ("[stilte]", "stil", null, null)
                : ("", "leeg", "leeg antwoord voor een stuk met spraak", null);
        if (Regex.IsMatch(t, @"^\[?stilte\]?\.?$", RegexOptions.IgnoreCase))
            // "stilte" terwijl er aanhoudend geluid gemeten werd: muziek of ruis, of gemiste spraak. Geen waarschuwing in het
            // verslag (muziek voor de vergadering is gewoon), wel zichtbaar bij dat deel in de transcriptie
            return known && speech >= LittleSpeech
                ? ("[stilte]", "ruis", $"[stilte] bij {speech:0.0} s gemeten spraak", null)
                : ("[stilte]", "stil", null, null);
        // een AI in een lus herhaalt dezelfde zin (op één regel of op meerdere): na twee keer weglaten
        var kept = new List<string>();
        var seen = new Dictionary<string, int>();
        int dropped = 0;
        foreach (var l in t.Split('\n'))
        {
            var lm = Regex.Match(l, @"^([^:\n]{1,40}:\s*)?(.*)$");
            var label = lm.Groups[1].Value;
            // alleen splitsen vóór een hoofdletter: "bv. de", "o.a. het", "17.30 u. vandaag" blijven één zin
            var sentences = Regex.Split(lm.Groups[2].Value, @"(?<=[.!?…]['""»”’)]?)\s+(?=[\p{Lu}""'«“‘(])");
            var keep = new List<string>();
            foreach (var s in sentences)
            {
                var key = Regex.Replace(s.ToLowerInvariant(), @"[^\p{L}\p{N} ]", "").Trim();
                if (key.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length >= 4 && (seen[key] = seen.GetValueOrDefault(key) + 1) > 2)
                {
                    dropped++;
                    continue;
                }
                keep.Add(s);
            }
            if (keep.Count > 0 || sentences.All(s => s.Trim() == "")) kept.Add(label + string.Join(" ", keep));
        }
        t = string.Join("\n", kept).Trim();
        // woorden zonder sprekernamen en markeringen ([stilte], [onverstaanbaar])
        var words = Regex.Replace(Regex.Replace(t, @"(?m)^[^:\n]{1,40}:\s*", ""), @"\[[^\]]*\]", " ")
            .Split((char[])[' ', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries).Length;
        // Alleen weglaten als er zo goed als niets te horen was: stille sprekers (ook via de computer of in een stil
        // ingelezen bestand) meten soms weinig "spraak" terwijl Gemini ze na het versterken wel verstaat. Wat weggelaten
        // wordt, blijft bewaard (Dropped) zodat de gebruiker het terugvindt.
        if (known && speech < 0.5 && words > 20)
            return ("[stilte]", "weggelaten", $"{words} woorden bij {speech:0.0} s gemeten spraak", t);
        if (HasAnalysis(t))
            return (t, "analyse", "uitleg of analyse van het model in de tekst", null);
        if (known && words > 12 + speech * 6)
            return (t, "verdacht", $"{words} woorden bij {speech:0.0} s gemeten spraak", null);
        if (dropped > 0)
            return (t, "verdacht", $"{dropped} herhaalde zin(nen) weggelaten", null);
        return (t, "ok", null, null);
    }

    static readonly Regex Analysis = new(
        @"^[\s*#>_-]*(?:the user (?:wants|wanted|asks|asked|requests|requested|is asking)\b[^\n]*\btranscri|" +
        @"(?:audio )?(?:segment|fragment) analysis[\s*_]*:|" +
        @"(?:final|literal|verbatim) (?:transcript|transcription)[\s*_]*:[\s*_]*$)",
        RegexOptions.IgnoreCase | RegexOptions.Multiline);

    /// <summary>
    /// Uitleg van het model zelf ("The user wants a literal transcription…", "Audio segment analysis:"), soms gevolgd door
    /// een tweede weergave van hetzelfde gesprek. Alleen aan het begin van een regel zonder sprekernaam: wat iemand in de
    /// vergadering zegt ("Jan: The user wants…"), telt niet.
    /// </summary>
    public static bool HasAnalysis(string text) => Analysis.IsMatch(text.Replace("\r", ""));

    /// <summary>
    /// Brengt een transcriptie terug naar de vorm "Naam: tekst", één spreekbeurt per regel. Gemini wijkt daar soms van
    /// af: vette namen (**Naam:**), tijdstempels ("00:05 [Naam]: ..."), kopregels ("Batched ... transcript:"), "---".
    /// Opeenvolgende regels van dezelfde spreker worden samengevoegd.
    /// </summary>
    public static string CleanTranscript(string text, IEnumerable<string>? names = null)
    {
        var known = names?.Select(n => n.Trim()).Where(n => n != "").Append("Onbekend")
                          .ToHashSet(StringComparer.OrdinalIgnoreCase);
        text = Regex.Replace(text, @"\*\*([^*\n]{1,40}?)\s*:\s*\*\*", "$1:");                // **Naam:**
        text = Regex.Replace(text, @"\*\*([^*\n]{1,40}?)\*\*\s*:", "$1:");                  // **Naam**:
        // "Bert: Goedemiddag. Tom: Goedemiddag." -> elke spreekbeurt op een eigen regel (alleen bekende namen, na een zinseinde)
        if (known != null)
            foreach (var n in known)
                text = Regex.Replace(text, $@"(?<=[.?!…])[ \t]+(?={Regex.Escape(n)}:\s)", "\n");
        var outl = new List<(string? Who, string Text)>();
        foreach (var raw in text.Replace("\r", "").Split('\n'))
        {
            var l = raw.Trim();
            if (l == "" || Regex.IsMatch(l, @"^([-*_]\s*){3,}$")) continue;
            if (Regex.IsMatch(l, @"^[^:]{0,60}\b(transcript|transcriptie|batched|fast-forward)\b[^:]{0,60}:\s*$", RegexOptions.IgnoreCase)) continue;
            l = Regex.Replace(l, @"^[-*•]\s+", "");
            l = Regex.Replace(l, @"^\[?\d{1,2}:\d{2}(:\d{2})?\]?\s*", "");                 // tijdstempel vooraan
            l = Regex.Replace(l, @"^\[([^\]\n]{1,40})\]\s*:", "$1:");                       // [Naam]:
            var m = Regex.Match(l, @"^(\p{Lu}[\p{L}.'-]*(?: [\p{L}.'-]+){0,3}):\s*(.*)$");
            string? who = m.Success ? m.Groups[1].Value.Trim() : null;
            if (who != null && known != null && !known.Contains(who) && !known.Contains(who.Split(' ')[0])) who = null;
            var body = who != null ? m.Groups[2].Value.Trim() : l;
            if (body == "" && who == null) continue;
            if (outl.Count > 0 && (who == null || who == outl[^1].Who) && outl[^1].Who != null)
                outl[^1] = (outl[^1].Who, (outl[^1].Text + " " + body).Trim());
            else outl.Add((who, body));
        }
        return string.Join("\n", outl.Select(x => x.Who != null ? $"{x.Who}: {x.Text}" : x.Text)).Trim();
    }
}
