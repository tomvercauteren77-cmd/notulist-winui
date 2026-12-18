using System.IO.Compression;
using System.Security;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Notulist;

/// <summary>Word-bestanden (.docx) lezen als tekst, en markdown wegschrijven als .docx.</summary>
public static class DocxIO
{
    static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";

    // ------------------------------------------------------------------ lezen
    static string ParaText(XElement p)
    {
        var sb = new StringBuilder();
        foreach (var el in p.Descendants())
        {
            if (el.Name == W + "t") sb.Append(el.Value);
            else if (el.Name == W + "tab") sb.Append('\t');
            else if (el.Name == W + "br" || el.Name == W + "cr") sb.Append('\n');
        }
        return sb.ToString().Trim();
    }

    /// <summary>Lijstopmaak uit word/numbering.xml: (numId, ilvl) → numFmt (decimal, bullet, ...).</summary>
    sealed class ListInfo
    {
        public Dictionary<(string, int), string> Fmt = new();
        public bool NumberedTop;          // in de huidige lijst kwam al een genummerd hoofdpunt voor
    }

    static ListInfo ReadNumbering(ZipArchive z)
    {
        var li = new ListInfo();
        if (z.GetEntry("word/numbering.xml") is not { } e) return li;
        try
        {
            XDocument d;
            using (var s = e.Open()) d = XDocument.Load(s);
            var abs = new Dictionary<string, Dictionary<int, string>>();
            foreach (var a in d.Root!.Elements(W + "abstractNum"))
            {
                var lv = new Dictionary<int, string>();
                foreach (var l in a.Elements(W + "lvl"))
                    lv[(int?)l.Attribute(W + "ilvl") ?? 0] = (string?)l.Element(W + "numFmt")?.Attribute(W + "val") ?? "";
                abs[(string?)a.Attribute(W + "abstractNumId") ?? ""] = lv;
            }
            foreach (var n in d.Root!.Elements(W + "num"))
            {
                var numId = (string?)n.Attribute(W + "numId") ?? "";
                if ((string?)n.Element(W + "abstractNumId")?.Attribute(W + "val") is { } aid && abs.TryGetValue(aid, out var lv))
                    foreach (var (ilvl, fmt) in lv) li.Fmt[(numId, ilvl)] = fmt;
                // een lijst kan een niveau overschrijven (bv. opsomming i.p.v. nummering)
                foreach (var o in n.Elements(W + "lvlOverride"))
                    if (o.Element(W + "lvl")?.Element(W + "numFmt")?.Attribute(W + "val") is { } f)
                        li.Fmt[(numId, (int?)o.Attribute(W + "ilvl") ?? 0)] = f.Value;
            }
        }
        catch (Exception ex) when (ex is System.Xml.XmlException or InvalidDataException or IOException or FormatException)
        {
            li.Fmt.Clear();   // lijstopmaak is alleen een hulp: zonder lezen we de tekst gewoon zonder niveaus
        }
        return li;
    }

    static string ParaPrefix(XElement p, ListInfo li)
    {
        var ppr = p.Element(W + "pPr");
        if (ppr is null) { li.NumberedTop = false; return ""; }
        var val = (string?)ppr.Element(W + "pStyle")?.Attribute(W + "val") ?? "";
        var m = Regex.Match(val, @"(?:heading|kop)\s*(\d)", RegexOptions.IgnoreCase);
        if (m.Success) { li.NumberedTop = false; return new string('#', Math.Min(int.Parse(m.Groups[1].Value), 4)) + " "; }
        if (Regex.IsMatch(val, "^(title|titel)", RegexOptions.IgnoreCase)) { li.NumberedTop = false; return "# "; }
        var num = ppr.Element(W + "numPr");
        if (num is null && !Regex.IsMatch(val, "list|lijst", RegexOptions.IgnoreCase)) { li.NumberedTop = false; return ""; }
        // niveau in de lijst; een opsomming (bullet) op niveau 0 direct onder genummerde punten is een subpunt
        var numId = (string?)num?.Element(W + "numId")?.Attribute(W + "val") ?? "";
        var ilvl = (int?)num?.Element(W + "ilvl")?.Attribute(W + "val") ?? 0;
        var fmt = li.Fmt.GetValueOrDefault((numId, ilvl), "");
        var level = ilvl;
        if (ilvl == 0 && fmt is not ("bullet" or "" or "none")) li.NumberedTop = true;
        else if (ilvl == 0 && fmt == "bullet" && li.NumberedTop) level = 1;
        return new string(' ', 2 * Math.Min(level, 3)) + "- ";
    }

    static void Walk(XElement elem, List<string> outl, ListInfo li)
    {
        foreach (var ch in elem.Elements())
        {
            if (ch.Name == W + "p")
            {
                var t = ParaText(ch);
                if (t == "") { li.NumberedTop = false; continue; }   // een lege regel beëindigt de lijst
                var pre = ParaPrefix(ch, li);
                if (pre.EndsWith("- ")) t = t.TrimStart('•', '·', '-', '–', ' ', '\t', ' ');
                outl.Add(pre + t);
            }
            else if (ch.Name == W + "tbl")
            {
                li.NumberedTop = false;
                // alleen de rijen van deze tabel; een tabel in een cel komt als tekst in die cel (niet nog eens apart)
                foreach (var tr in ch.Descendants(W + "tr").Where(r => r.Ancestors(W + "tbl").First() == ch))
                {
                    var cells = tr.Elements(W + "tc")
                        .Select(tc => string.Join(" ", tc.Descendants(W + "p").Select(ParaText).Where(x => x != "")).Trim()).ToList();
                    if (cells.Any(c => c != "")) outl.Add("| " + string.Join(" | ", cells) + " |");
                }
                outl.Add("");
            }
            else if (ch.Name == W + "sdt" || ch.Name == W + "sdtContent" || ch.Name == W + "customXml" || ch.Name == W + "smartTag")
                Walk(ch, outl, li);
        }
    }

    /// <summary>Tekst uit .docx (met # koppen, - opsommingen en | tabellen), .pptx (zie <see cref="ReadPresentation"/>),
    /// of .txt/.md als platte tekst.</summary>
    public static string ReadDocument(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext is ".txt" or ".md") return File.ReadAllText(path);
        if (ext == ".pptx") return ReadPresentation(path);
        if (ext is ".ppt" or ".pps")
            throw new InvalidDataException("Oude PowerPoint-bestanden (.ppt) kunnen niet gelezen worden. Sla de presentatie eerst op als .pptx.");
        if (ext != ".docx")
            throw new InvalidDataException("Alleen Word-bestanden (.docx), PowerPoint (.pptx), .txt of .md. Sla een oud .doc-bestand eerst op als .docx.");
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);   // ook als Word het open heeft
        using var z = new ZipArchive(fs, ZipArchiveMode.Read);
        var entry = z.GetEntry("word/document.xml") ?? throw new InvalidDataException("Geen geldig Word-document");
        XDocument doc;
        using (var s = entry.Open()) doc = XDocument.Load(s);
        var outl = new List<string>();
        Walk(doc.Root!.Element(W + "body") ?? doc.Root!, outl, ReadNumbering(z));
        return Regex.Replace(string.Join("\n", outl), @"\n{3,}", "\n\n").Trim();
    }

    // ------------------------------------------------------------------ PowerPoint
    static readonly XNamespace PML = "http://schemas.openxmlformats.org/presentationml/2006/main";
    static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";
    static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    static readonly XNamespace PR = "http://schemas.openxmlformats.org/package/2006/relationships";

    /// <summary>Eén dia: titel en tekstregels (niveau 0 = hoofdpunt) in de volgorde van de dia.</summary>
    public record Slide(string Title, List<(int Level, string Text)> Lines);

    /// <summary>Dia's van een .pptx in presentatievolgorde; verborgen dia's vallen weg.</summary>
    public static List<Slide> ReadSlides(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);   // ook als PowerPoint het open heeft
        using var z = new ZipArchive(fs, ZipArchiveMode.Read);
        XDocument Load(string name)
        {
            var e = z.GetEntry(name) ?? throw new InvalidDataException("Geen geldige PowerPoint-presentatie (" + name + " ontbreekt)");
            using var s = e.Open();
            return XDocument.Load(s);
        }
        var pres = Load("ppt/presentation.xml");
        var rels = Load("ppt/_rels/presentation.xml.rels").Root!.Elements(PR + "Relationship")
            .ToDictionary(r => (string)r.Attribute("Id")!, r => (string)r.Attribute("Target")!);
        var slides = new List<Slide>();
        foreach (var id in pres.Root!.Element(PML + "sldIdLst")?.Elements(PML + "sldId") ?? [])
        {
            if (!rels.TryGetValue((string?)id.Attribute(R + "id") ?? "", out var target)) continue;
            var name = target.StartsWith('/') ? target.TrimStart('/') : "ppt/" + target;
            var sld = Load(name).Root!;
            if ((string?)sld.Attribute("show") is "0" or "false") continue;
            var title = "";
            var lines = new List<(int, string)>();
            foreach (var el in sld.Descendants())
            {
                if (el.Name == PML + "sp" && el.Element(PML + "txBody") is { } body)
                {
                    var ph = (string?)el.Element(PML + "nvSpPr")?.Element(PML + "nvPr")?.Element(PML + "ph")?.Attribute("type");
                    var paras = body.Elements(A + "p")
                        .Select(p => ((int?)p.Element(A + "pPr")?.Attribute("lvl") ?? 0, SlidePara(p)))
                        .Where(x => x.Item2 != "").ToList();
                    if (ph is "title" or "ctrTitle" && title == "") title = string.Join(" ", paras.Select(x => x.Item2));
                    else if (ph is not ("sldNum" or "dt" or "ftr" or "hdr") && paras.Count > 0)
                    {
                        // niveaus per lijst in een tekstvak: het laagste niveau is 0 (sommige sjablonen beginnen op niveau 1);
                        // een vak met één regel behoudt zijn niveau (een los subpunt blijft een subpunt)
                        var min = paras.Count >= 2 ? paras.Min(x => x.Item1) : 0;
                        lines.AddRange(paras.Select(x => (x.Item1 - min, x.Item2)));
                    }
                }
                else if (el.Name == A + "tr")
                {
                    var cells = el.Elements(A + "tc").Select(tc => string.Join(" ", tc.Descendants(A + "p").Select(SlidePara)).Trim())
                        .Where(c => c != "").ToList();
                    // "01 | Status" (genummerde agendatabel) wordt "01 Status"
                    if (cells.Count > 0)
                        lines.Add((0, cells.Count >= 2 && Regex.IsMatch(cells[0], @"^\d{1,2}[.)]?$")
                            ? cells[0] + " " + string.Join(" – ", cells.Skip(1)) : string.Join(" – ", cells)));
                }
            }
            slides.Add(new Slide(title.Trim(), lines));
        }
        if (slides.Count == 0) throw new InvalidDataException("De presentatie bevat geen (zichtbare) dia's.");
        return slides;
    }

    static string SlidePara(XElement p)
    {
        var sb = new StringBuilder();
        foreach (var el in p.Elements())
        {
            if (el.Name == A + "r" || el.Name == A + "fld") sb.Append(el.Element(A + "t")?.Value);
            else if (el.Name == A + "br") sb.Append(' ');
        }
        return Regex.Replace(sb.ToString(), @"\s+", " ").Trim();
    }

    static readonly Regex AgendaTitle = new(@"^(agenda|dagorde|agendapunten|programma|overzicht)\b", RegexOptions.IgnoreCase);

    /// <summary>
    /// PowerPoint als agenda. Bovenaan de agendapunten ("- punt", "  - subpunt"), daaronder de inhoud van de dia's als
    /// achtergrond voor het verslag ("Dia n: titel" en "&gt; tekst", die <see cref="Parse.AgendaItems"/> overslaat).
    /// <list type="bullet">
    /// <item>Heeft een dia de titel Agenda (of Dagorde, Programma, ...) met minstens twee hoofdpunten, dan zijn die de
    /// agendapunten en de punten op een lager niveau de subpunten. Zijn het weinig punten zonder subpunten (zoals
    /// "Status, Beslissingen, Varia"), dan worden dia's met een titel "Status: werkgroep" subpunten van Status.</item>
    /// <item>Anders is elke diatitel een agendapunt (titeldia en herhaalde titels niet), en een titel "Punt: onderdeel"
    /// direct na dat punt een subpunt.</item>
    /// </list>
    /// </summary>
    public static string ReadPresentation(string path)
    {
        var slides = ReadSlides(path);
        // agendadia: de lijnen zonder losse datum (een datumvak naast de punten is geen agendapunt)
        // (staan de punten in losse tekstvakken met één regel, allemaal op niveau 1, dan is dat laagste niveau het hoofdniveau)
        static List<(int Level, string Text)> AgendaLines(Slide s)
        {
            var ls = s.Lines.Where(l => !Regex.IsMatch(l.Text, @"^\(?\d{1,2}[-/.]\d{1,2}[-/.]\d{2,4}\)?$")).ToList();
            if (ls.Count >= 2 && ls.Count(l => l.Level == 0) < 2) { var min = ls.Min(l => l.Level); ls = ls.Select(l => (l.Level - min, l.Text)).ToList(); }
            return ls;
        }
        var agenda = slides.FindIndex(s => AgendaTitle.IsMatch(s.Title) && AgendaLines(s).Count(l => l.Level == 0) >= 2);
        var items = new List<(string Text, List<string> Subs)>();
        if (agenda >= 0)
        {
            foreach (var (lvl, t) in AgendaLines(slides[agenda]))
                if (lvl == 0) items.Add((StripNumber(t), new()));
                else if (items.Count > 0) items[^1].Subs.Add(StripNumber(t));
            if (items.Count <= 5 && items.All(x => x.Subs.Count == 0))
            {
                // de dia's na de agenda in volgorde: een dia "02 Beslissingen" begint de sectie van dat punt;
                // "Status: werkgroep" telt alleen in de sectie Status (of zolang er nog geen sectie begonnen is).
                // Binnen een begonnen sectie volstaat één zo'n dia, anders zijn er minstens twee nodig.
                var found = items.Select(_ => new List<string>()).ToList();
                var inSection = new bool[items.Count];
                int? section = null;
                for (int i = agenda + 1; i < slides.Count; i++)
                {
                    var title = slides[i].Title;
                    var ix = items.FindIndex(x => SameTitle(x.Text, title));
                    if (ix < 0)
                    {
                        var byKey = Enumerable.Range(0, items.Count).Where(k => Key(items[k].Text) == Key(title) && SameNumber(items[k].Text, title)).ToList();
                        if (byKey.Count == 1) ix = byKey[0];
                    }
                    if (ix >= 0) { section = ix; continue; }
                    for (int k = 0; k < items.Count; k++)
                        // zonder begonnen sectie en met twee punten met dezelfde naam ("01 Status", "02 Status") is een
                        // titel "Status: ..." zonder nummer niet toe te wijzen
                        if ((section == k || section is null && (items.Count(x => Key(x.Text) == Key(items[k].Text)) == 1 || Regex.IsMatch(title, @"^\d{1,2}[.)]?\s")))
                            && SubOf(title, items[k].Text) is string sub && !found[k].Contains(sub))
                        {
                            found[k].Add(sub);
                            if (section == k) inSection[k] = true;
                        }
                }
                for (int k = 0; k < items.Count; k++)
                    if (found[k].Count >= 2 || inSection[k]) items[k].Subs.AddRange(found[k]);
            }
        }
        else
            for (int i = 0; i < slides.Count; i++)
            {
                var s = slides[i];
                if (s.Title == "" || i == 0 && slides.Count > 1 && s.Lines.Count(l => l.Level == 0) <= 2) continue;   // titeldia
                if (items.Count > 0 && SubOf(s.Title, items[^1].Text) is string sub)
                {
                    if (!items[^1].Subs.Contains(sub)) items[^1].Subs.Add(sub);
                }
                // herhaalde titel (bv. "Budget" over twee dia's) één keer; "01 Status" en "02 Status" blijven apart
                else if (!items.Any(x => SameTitle(x.Text, s.Title))) items.Add((s.Title, new()));
            }
        var outl = new List<string>();
        if (items.Count > 0) outl.Add("Agendapunten:");
        foreach (var (text, subs) in items)
        {
            outl.Add("- " + text);
            foreach (var u in subs) outl.Add("  - " + u);
        }
        outl.Add("");
        for (int i = 0; i < slides.Count; i++)
        {
            var s = slides[i];
            outl.Add($"Dia {i + 1}" + (s.Title != "" ? ": " + s.Title : ""));
            foreach (var (lvl, t) in s.Lines) outl.Add("> " + new string(' ', 2 * lvl) + t);
            outl.Add("");
        }
        return Regex.Replace(string.Join("\n", outl), @"\n{3,}", "\n\n").Trim();
    }

    static readonly Regex TrailingDate = new(@"\s*\(?\d{1,2}[-/.]\d{1,2}[-/.]\d{2,4}\)?\s*$");

    /// <summary>Vergelijkingssleutel: zonder nummer vooraan, datum achteraan, hoofdletters en leestekens.</summary>
    static string Key(string t) =>
        Regex.Replace(TrailingDate.Replace(Regex.Replace(t.Trim(), @"^\d{1,2}[.)]?\s+", ""), ""), @"[\s:–\-]+$", "").Trim().ToLowerInvariant();

    /// <summary>"Status: communicatie 04/12/2026" is onder punt "01 Status" het subpunt "communicatie";
    /// "02 Status: ..." niet (ander nummer).</summary>
    static string? SubOf(string title, string parent)
    {
        var m = Regex.Match(title, @"^(.+?)\s*(?::|\s[–-]\s)\s*(.+)$");
        var key = Key(parent);
        if (!m.Success || key == "" || Key(m.Groups[1].Value) != key || !SameNumber(parent, m.Groups[1].Value)) return null;
        var sub = Regex.Replace(TrailingDate.Replace(m.Groups[2].Value, ""), @"[\s:–\-]+$", "").Trim();   // "werkgroep A - 04/12/2026"
        return sub == "" ? null : sub;
    }

    /// <summary>Geen of hetzelfde nummer vooraan ("01 Status" en "Status" ja, "01 Status" en "02 Status" nee).</summary>
    static bool SameNumber(string a, string b)
    {
        static int? N(string t) => Regex.Match(t.Trim(), @"^(\d{1,2})[.)]?\s") is { Success: true } m ? int.Parse(m.Groups[1].Value) : null;
        return N(a) is not int x || N(b) is not int y || x == y;
    }

    /// <summary>Zelfde diatitel: zonder datum en hoofdletters, maar met het nummer vooraan.</summary>
    static bool SameTitle(string a, string b)
    {
        static string N(string t) => Regex.Replace(Regex.Replace(TrailingDate.Replace(t.Trim(), ""), @"[\s:–\-]+$", ""), @"\s+", " ").ToLowerInvariant();
        return N(a) == N(b);
    }

    // "1. Opening" en "1) Opening" blijven herkenbaar als genummerd punt; een opsommingsteken valt weg
    static string StripNumber(string t) => t.TrimStart('•', '·', '-', '–', ' ', '\t');

    // ------------------------------------------------------------------ schrijven
    const string Ct = """<?xml version="1.0" encoding="UTF-8" standalone="yes"?><Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/><Override PartName="/word/document.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml"/><Override PartName="/word/styles.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.styles+xml"/><Override PartName="/docProps/core.xml" ContentType="application/vnd.openxmlformats-package.core-properties+xml"/></Types>""";
    const string Rels = """<?xml version="1.0" encoding="UTF-8" standalone="yes"?><Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="word/document.xml"/><Relationship Id="rId2" Type="http://schemas.openxmlformats.org/package/2006/relationships/metadata/core-properties" Target="docProps/core.xml"/></Relationships>""";
    const string DocRels = """<?xml version="1.0" encoding="UTF-8" standalone="yes"?><Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles" Target="styles.xml"/></Relationships>""";
    const string Core = """<?xml version="1.0" encoding="UTF-8" standalone="yes"?><cp:coreProperties xmlns:cp="http://schemas.openxmlformats.org/package/2006/metadata/core-properties" xmlns:dc="http://purl.org/dc/elements/1.1/" xmlns:dcterms="http://purl.org/dc/terms/" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance"><dc:title>{0}</dc:title><dc:creator>Notulist</dc:creator></cp:coreProperties>""";

    static string HStyle(string sid, string name, int size, int before, string color) =>
        $"<w:style w:type=\"paragraph\" w:styleId=\"{sid}\"><w:name w:val=\"{name}\"/><w:basedOn w:val=\"Normal\"/>" +
        $"<w:next w:val=\"Normal\"/><w:qFormat/><w:pPr><w:keepNext/><w:spacing w:before=\"{before}\" w:after=\"80\"/>" +
        $"<w:outlineLvl w:val=\"{sid[^1] - '1'}\"/></w:pPr><w:rPr><w:b/><w:color w:val=\"{color}\"/>" +
        $"<w:sz w:val=\"{size}\"/></w:rPr></w:style>";

    static readonly string Styles =
        "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
        "<w:styles xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\">" +
        "<w:docDefaults><w:rPrDefault><w:rPr><w:rFonts w:ascii=\"Calibri\" w:hAnsi=\"Calibri\" w:cs=\"Calibri\"/>" +
        "<w:sz w:val=\"22\"/><w:lang w:val=\"nl-BE\"/></w:rPr></w:rPrDefault>" +
        "<w:pPrDefault><w:pPr><w:spacing w:after=\"100\" w:line=\"264\" w:lineRule=\"auto\"/></w:pPr></w:pPrDefault></w:docDefaults>" +
        "<w:style w:type=\"paragraph\" w:default=\"1\" w:styleId=\"Normal\"><w:name w:val=\"Normal\"/><w:qFormat/></w:style>" +
        HStyle("Heading1", "heading 1", 32, 240, "1F3864") +
        HStyle("Heading2", "heading 2", 27, 220, "2F5496") +
        HStyle("Heading3", "heading 3", 24, 180, "2F5496") +
        "<w:style w:type=\"paragraph\" w:styleId=\"ListBullet\"><w:name w:val=\"List Bullet\"/><w:basedOn w:val=\"Normal\"/>" +
        "<w:pPr><w:spacing w:after=\"40\"/><w:ind w:left=\"360\" w:hanging=\"240\"/></w:pPr></w:style>" +
        "<w:style w:type=\"paragraph\" w:styleId=\"ListBullet2\"><w:name w:val=\"List Bullet 2\"/><w:basedOn w:val=\"Normal\"/>" +
        "<w:pPr><w:spacing w:after=\"40\"/><w:ind w:left=\"720\" w:hanging=\"240\"/></w:pPr></w:style>" +
        "<w:style w:type=\"paragraph\" w:styleId=\"Quote\"><w:name w:val=\"Quote\"/><w:basedOn w:val=\"Normal\"/>" +
        "<w:pPr><w:ind w:left=\"360\"/></w:pPr><w:rPr><w:i/><w:color w:val=\"595959\"/></w:rPr></w:style>" +
        "<w:style w:type=\"table\" w:styleId=\"TableGrid\"><w:name w:val=\"Table Grid\"/><w:tblPr><w:tblBorders>" +
        string.Concat(new[] { "top", "left", "bottom", "right", "insideH", "insideV" }
            .Select(b => $"<w:{b} w:val=\"single\" w:sz=\"4\" w:space=\"0\" w:color=\"A6A6A6\"/>")) +
        "</w:tblBorders><w:tblCellMar><w:left w:w=\"80\" w:type=\"dxa\"/><w:right w:w=\"80\" w:type=\"dxa\"/></w:tblCellMar>" +
        "</w:tblPr></w:style></w:styles>";

    static readonly Regex Inline = new(@"(\*\*[^*]+\*\*|(?<![*\w])\*[^*\s][^*]*\*(?!\*)|`[^`]+`)");

    static string Esc(string s) => SecurityElement.Escape(s) ?? "";

    static string Runs(string text, bool bold = false)
    {
        var sb = new StringBuilder();
        foreach (var raw in Inline.Split(text))
        {
            if (raw == "") continue;
            var part = raw;
            bool b = bold, i = false;
            if (part.StartsWith("**") && part.EndsWith("**") && part.Length > 4) { part = part[2..^2]; b = true; }
            else if (part.StartsWith('`') && part.EndsWith('`') && part.Length > 1) part = part[1..^1];
            else if (part.StartsWith('*') && part.EndsWith('*') && part.Length > 2) { part = part[1..^1]; i = true; }
            var rpr = (b ? "<w:b/>" : "") + (i ? "<w:i/>" : "");
            sb.Append("<w:r>").Append(rpr != "" ? "<w:rPr>" + rpr + "</w:rPr>" : "")
              .Append("<w:t xml:space=\"preserve\">").Append(Esc(part)).Append("</w:t></w:r>");
        }
        return sb.ToString();
    }

    static string P(string text, string? style = null, bool bold = false) =>
        "<w:p>" + (style != null ? $"<w:pPr><w:pStyle w:val=\"{style}\"/></w:pPr>" : "") + Runs(text, bold) + "</w:p>";

    static string Table(List<List<string>> rows)
    {
        int ncol = rows.Max(r => r.Count);
        int width = 9600 / ncol;
        var sb = new StringBuilder("<w:tbl><w:tblPr><w:tblStyle w:val=\"TableGrid\"/><w:tblW w:w=\"5000\" w:type=\"pct\"/></w:tblPr><w:tblGrid>");
        for (int c = 0; c < ncol; c++) sb.Append($"<w:gridCol w:w=\"{width}\"/>");
        sb.Append("</w:tblGrid>");
        for (int ri = 0; ri < rows.Count; ri++)
        {
            sb.Append("<w:tr>");
            for (int ci = 0; ci < ncol; ci++)
            {
                var cell = ci < rows[ri].Count ? rows[ri][ci] : "";
                var shade = ri == 0 ? "<w:shd w:val=\"clear\" w:color=\"auto\" w:fill=\"E8EEF7\"/>" : "";
                sb.Append($"<w:tc><w:tcPr><w:tcW w:w=\"{width}\" w:type=\"dxa\"/>{shade}</w:tcPr>{P(cell, bold: ri == 0)}</w:tc>");
            }
            sb.Append("</w:tr>");
        }
        return sb.Append("</w:tbl><w:p/>").ToString();
    }

    /// <summary>Eenvoudige markdown (koppen, opsommingen, vet/cursief, tabellen) naar een Word-bestand.</summary>
    public static string MarkdownToDocx(string md, string path, string title = "")
    {
        var body = new StringBuilder();
        var table = new List<List<string>>();
        void FlushTable()
        {
            if (table.Count == 0) return;
            body.Append(Table(table));
            table.Clear();
        }
        foreach (var raw in md.Split('\n'))
        {
            var line = raw.TrimEnd();
            if (line.TrimStart().StartsWith('|'))
            {
                var cells = line.Trim().Trim('|').Split('|').Select(c => c.Trim()).ToList();
                if (cells.Where(c => c != "").All(c => Regex.IsMatch(c, "^:?-{2,}:?$"))) continue;
                table.Add(cells);
                continue;
            }
            FlushTable();
            if (line.Trim() == "") continue;
            Match m;
            if ((m = Regex.Match(line, @"^(#{1,4})\s+(.*)")).Success)
                body.Append(P(m.Groups[2].Value.Trim('*'), $"Heading{Math.Min(m.Groups[1].Length, 3)}"));
            else if ((m = Regex.Match(line, @"^(\s*)[-*•]\s+(.*)")).Success)
                body.Append(P("• " + m.Groups[2].Value, m.Groups[1].Value.Replace("\t", "    ").Length >= 2 ? "ListBullet2" : "ListBullet"));
            else if ((m = Regex.Match(line, @"^(\s*)(\d+)[.)]\s+(.*)")).Success)
                body.Append(P($"{m.Groups[2].Value}. " + m.Groups[3].Value, "ListBullet"));
            else if ((m = Regex.Match(line, @"^>\s?(.*)")).Success)
                body.Append(P(m.Groups[1].Value, "Quote"));
            else if (Regex.IsMatch(line, @"^\s*(-{3,}|\*{3,})\s*$"))
                continue;
            else
                body.Append(P(line.Trim()));
        }
        FlushTable();
        var doc = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                  "<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:body>" + body +
                  "<w:sectPr><w:pgSz w:w=\"11906\" w:h=\"16838\"/><w:pgMar w:top=\"1134\" w:right=\"1134\" w:bottom=\"1134\" " +
                  "w:left=\"1134\" w:header=\"708\" w:footer=\"708\" w:gutter=\"0\"/></w:sectPr></w:body></w:document>";
        // eerst volledig naast het oude bestand schrijven, pas dan vervangen: een mislukte schrijfbeurt laat de vorige .docx staan
        var tmp = path + ".tmp";
        if (File.Exists(tmp)) File.Delete(tmp);
        using (var z = ZipFile.Open(tmp, ZipArchiveMode.Create))
        {
            void Put(string name, string content)
            {
                using var w = new StreamWriter(z.CreateEntry(name, CompressionLevel.Optimal).Open(), new UTF8Encoding(false));
                w.Write(content);
            }
            Put("[Content_Types].xml", Ct);
            Put("_rels/.rels", Rels);
            Put("word/_rels/document.xml.rels", DocRels);
            Put("word/document.xml", doc);
            Put("word/styles.xml", Styles);
            Put("docProps/core.xml", string.Format(Core, Esc(title)));
        }
        File.Move(tmp, path, true);
        return path;
    }
}
