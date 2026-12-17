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

    static string ParaPrefix(XElement p)
    {
        var ppr = p.Element(W + "pPr");
        if (ppr is null) return "";
        var val = (string?)ppr.Element(W + "pStyle")?.Attribute(W + "val") ?? "";
        var m = Regex.Match(val, @"(?:heading|kop)\s*(\d)", RegexOptions.IgnoreCase);
        if (m.Success) return new string('#', Math.Min(int.Parse(m.Groups[1].Value), 4)) + " ";
        if (Regex.IsMatch(val, "^(title|titel)", RegexOptions.IgnoreCase)) return "# ";
        if (ppr.Element(W + "numPr") is not null || Regex.IsMatch(val, "list|lijst", RegexOptions.IgnoreCase)) return "- ";
        return "";
    }

    static void Walk(XElement elem, List<string> outl)
    {
        foreach (var ch in elem.Elements())
        {
            if (ch.Name == W + "p")
            {
                var t = ParaText(ch);
                if (t == "") continue;
                var pre = ParaPrefix(ch);
                if (pre == "- ") t = t.TrimStart('•', '·', '-', '–', ' ', '\t', ' ');
                outl.Add(pre + t);
            }
            else if (ch.Name == W + "tbl")
            {
                foreach (var tr in ch.Descendants(W + "tr"))
                {
                    var cells = tr.Elements(W + "tc")
                        .Select(tc => string.Join(" ", tc.Descendants(W + "p").Select(ParaText)).Trim()).ToList();
                    if (cells.Any(c => c != "")) outl.Add("| " + string.Join(" | ", cells) + " |");
                }
                outl.Add("");
            }
            else if (ch.Name == W + "sdt" || ch.Name == W + "sdtContent" || ch.Name == W + "customXml" || ch.Name == W + "smartTag")
                Walk(ch, outl);
        }
    }

    /// <summary>Tekst uit .docx (met # koppen, - opsommingen en | tabellen), of .txt/.md als platte tekst.</summary>
    public static string ReadDocument(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext is ".txt" or ".md") return File.ReadAllText(path);
        if (ext != ".docx")
            throw new InvalidDataException("Alleen Word-bestanden (.docx), .txt of .md. Sla een oud .doc-bestand eerst op als .docx.");
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);   // ook als Word het open heeft
        using var z = new ZipArchive(fs, ZipArchiveMode.Read);
        var entry = z.GetEntry("word/document.xml") ?? throw new InvalidDataException("Geen geldig Word-document");
        XDocument doc;
        using (var s = entry.Open()) doc = XDocument.Load(s);
        var outl = new List<string>();
        Walk(doc.Root!.Element(W + "body") ?? doc.Root!, outl);
        return Regex.Replace(string.Join("\n", outl), @"\n{3,}", "\n\n").Trim();
    }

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
