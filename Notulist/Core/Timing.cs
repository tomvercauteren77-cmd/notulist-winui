using System.Text.RegularExpressions;

namespace Notulist;

/// <summary>
/// Schat per regel van de eindtranscriptie waar die in de opname zit, om ze te kunnen naluisteren. De transcriptie
/// heeft per deel (± 3 min) een tijd ("**[12:00]**"); binnen een deel wordt elke regel gekoppeld aan het live-stuk
/// (15-30 s) met de meeste gemeenschappelijke woorden, en binnen dat stuk naar verhouding van de tekstlengte.
/// </summary>
public static class Timing
{
    static readonly Regex Head = new(@"^\*\*\[((?:\d+:)?\d{1,3}:\d{2})\]\*\*");

    static HashSet<string> Words(string s) =>
        Regex.Matches(s.ToLowerInvariant(), @"[\p{L}\p{N}]{3,}").Select(m => m.Value).ToHashSet();

    public static bool IsSpeech(string line)
    {
        var l = line.Trim();
        return l != "" && !Regex.IsMatch(l, @"^(#|>|\||\*\*\[|\*[^*])");
    }

    public static double?[] Estimate(string md, IReadOnlyList<Chunk> chunks)
    {
        var lines = md.Replace("\r\n", "\n").Split('\n');
        var res = new double?[lines.Length];
        var heads = new List<(int Line, double T)>();
        for (int i = 0; i < lines.Length; i++)
            if (Head.Match(lines[i].Trim()) is { Success: true } m && Util.ParseT(m.Groups[1].Value) is double t)
                heads.Add((i, t));
        for (int h = 0; h < heads.Count; h++)
        {
            var (line0, t0) = heads[h];
            int end = h + 1 < heads.Count ? heads[h + 1].Line : lines.Length;
            double tEnd = h + 1 < heads.Count ? heads[h + 1].T : double.MaxValue;
            var gch = chunks.Where(c => !c.Silent && c.Start >= t0 - 0.5 && c.Start < tEnd - 0.5).OrderBy(c => c.Start).ToList();
            res[line0] = t0;
            var body = Enumerable.Range(line0 + 1, Math.Max(0, end - line0 - 1)).Where(i => IsSpeech(lines[i])).ToList();
            if (body.Count == 0) continue;
            if (gch.Count == 0)
            {
                foreach (var i in body) res[i] = t0;
                continue;
            }
            var assign = new int[body.Count];
            if (gch.All(c => c.Text.Trim() == ""))
            {
                // geen live-tekst: naar verhouding van de tekstlengte over de hele groep
                double total = body.Sum(i => lines[i].Length), cum = 0, dur = gch.Sum(c => c.Dur);
                for (int b = 0; b < body.Count; b++)
                {
                    var pos = total > 0 ? cum / total * dur : 0;
                    cum += lines[body[b]].Length;
                    foreach (var c in gch)
                    {
                        if (pos <= c.Dur) { res[body[b]] = c.Start + pos; break; }
                        pos -= c.Dur;
                    }
                    res[body[b]] ??= gch[^1].Start;
                }
                continue;
            }
            var cw = gch.Select(c => Words(c.Text)).ToList();
            int prev = 0;
            for (int b = 0; b < body.Count; b++)
            {
                var lw = Words(Regex.Replace(lines[body[b]], @"^[^:]{1,40}:\s", ""));
                int best = prev;
                if (lw.Count >= 3)
                {
                    double bestScore = 0;
                    for (int k = prev; k < gch.Count; k++)
                    {
                        var score = lw.Count(cw[k].Contains) / (double)lw.Count - 0.03 * (k - prev);
                        if (score > bestScore) { bestScore = score; best = k; }
                    }
                    if (bestScore < 0.25) best = prev;
                }
                assign[b] = prev = best;
            }
            for (int k = 0; k < gch.Count; k++)
            {
                var mine = Enumerable.Range(0, body.Count).Where(b => assign[b] == k).ToList();
                double total = mine.Sum(b => lines[body[b]].Length), cum = 0;
                foreach (var b in mine)
                {
                    res[body[b]] = gch[k].Start + (total > 0 ? cum / total * gch[k].Dur : 0);
                    cum += lines[body[b]].Length;
                }
            }
        }
        return res;
    }
}
