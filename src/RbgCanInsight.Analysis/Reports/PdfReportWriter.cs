using System.Globalization;
using System.Text;

namespace RbgCanInsight.Analysis.Reports;

/// <summary>Dependency-free PDF writer for <see cref="DiagnosticReportModel"/>: A4 pages, the standard Courier and
/// Helvetica fonts, headings, wrapped paragraphs and fixed-width text tables. No scripts, links or embedded files; the
/// output is a pure function of the model (no dates, no random ids).</summary>
public static class PdfReportWriter
{
    private const int PageWidth = 595, PageHeight = 842, Margin = 40;
    private const double BodySize = 8, BodyLeading = 10.5, CharWidth = BodySize * 0.6;
    private static readonly int MaxChars = (int)((PageWidth - 2 * Margin) / CharWidth);

    private enum Face { Body, Bold, Title }

    private readonly record struct Line(Face Face, double Size, double Leading, string Text);

    public static byte[] Write(DiagnosticReportModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        var lines = new List<Line>();
        lines.Add(new Line(Face.Title, 16, 22, Ascii(model.Title)));
        lines.Add(new Line(Face.Body, BodySize, BodyLeading,
            Ascii(model.GeneratedText.Length > 0 ? string.Format(model.Words.Generated, model.GeneratedText) : model.Words.NotStamped)));
        if (model.Redacted) lines.Add(new Line(Face.Body, BodySize, BodyLeading,
            Ascii(char.ToUpperInvariant(model.Words.Redacted[0]) + model.Words.Redacted[1..] + ".")));
        foreach (var s in model.Sections)
        {
            lines.Add(new Line(Face.Body, BodySize, BodyLeading, ""));
            lines.Add(new Line(Face.Bold, 12, 17, Ascii(s.Title)));
            foreach (var p in s.Paragraphs)
                foreach (var w in Wrap(Ascii(p), MaxChars)) lines.Add(new Line(Face.Body, BodySize, BodyLeading, w));
            foreach (var t in s.Tables)
            {
                lines.Add(new Line(Face.Body, BodySize, BodyLeading, ""));
                foreach (var w in Wrap(Ascii(t.Caption), MaxChars)) lines.Add(new Line(Face.Bold, 9, BodyLeading, w));
                foreach (var l in TableLines(t)) lines.Add(new Line(Face.Body, BodySize, BodyLeading, l));
                if (t.IsTruncated)
                    lines.Add(new Line(Face.Body, BodySize, BodyLeading,
                        Ascii(string.Format(CultureInfo.InvariantCulture, model.Words.Showing, t.Rows.Count, t.TotalRows))));
            }
        }

        // Paginate by height.
        var pages = new List<List<(Line Line, double Y)>>();
        var current = new List<(Line, double)>();
        var y = (double)PageHeight - Margin;
        foreach (var line in lines)
        {
            if (y - line.Leading < Margin + 20 && current.Count > 0)
            {
                pages.Add(current);
                current = [];
                y = PageHeight - Margin;
            }
            y -= line.Leading;
            current.Add((line, y));
        }
        pages.Add(current);

        const int fixedObjects = 5; // 1 catalog, 2 pages, 3 Courier, 4 Helvetica-Bold, 5 info
        var objects = new SortedDictionary<int, byte[]>();
        objects[1] = Bytes("<< /Type /Catalog /Pages 2 0 R >>");
        objects[2] = Bytes($"<< /Type /Pages /Kids [{string.Join(' ', Enumerable.Range(0, pages.Count).Select(i => $"{fixedObjects + 1 + i * 2} 0 R"))}] /Count {pages.Count} >>");
        objects[3] = Bytes("<< /Type /Font /Subtype /Type1 /BaseFont /Courier /Encoding /WinAnsiEncoding >>");
        objects[4] = Bytes("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold /Encoding /WinAnsiEncoding >>");
        objects[5] = Bytes($"<< /Title ({Escape(Ascii(model.Title))}) /Producer (RBG CAN Insight) >>");
        for (var i = 0; i < pages.Count; i++)
        {
            var pageObj = fixedObjects + 1 + i * 2;
            var sb = new StringBuilder();
            foreach (var (line, ly) in pages[i])
            {
                if (line.Text.Length == 0) continue;
                sb.Append("BT /").Append(line.Face == Face.Body ? "F1" : "F2").Append(' ')
                    .Append(line.Size.ToString("0.##", CultureInfo.InvariantCulture)).Append(" Tf ")
                    .Append(Margin).Append(' ').Append(ly.ToString("0.##", CultureInfo.InvariantCulture))
                    .Append(" Td (").Append(Escape(line.Text)).Append(") Tj ET\n");
            }
            sb.Append("BT /F1 7 Tf ").Append(PageWidth - Margin - 80).Append(" 24 Td (")
                .Append(Escape(Ascii(string.Format(CultureInfo.InvariantCulture, model.Words.Page, i + 1, pages.Count)))).Append(") Tj ET\n");
            var content = Bytes(sb.ToString());
            objects[pageObj] = Bytes($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {PageWidth} {PageHeight}] /Resources << /Font << /F1 3 0 R /F2 4 0 R >> >> /Contents {pageObj + 1} 0 R >>");
            objects[pageObj + 1] = [.. Bytes($"<< /Length {content.Length} >>\nstream\n"), .. content, .. Bytes("endstream")];
        }

        using var stream = new MemoryStream();
        Put(stream, "%PDF-1.4\n");
        var offsets = new Dictionary<int, long>();
        foreach (var (number, body) in objects)
        {
            offsets[number] = stream.Position;
            Put(stream, $"{number} 0 obj\n");
            stream.Write(body);
            Put(stream, "\nendobj\n");
        }
        var xref = stream.Position;
        Put(stream, $"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n");
        foreach (var number in Enumerable.Range(1, objects.Count))
            Put(stream, offsets[number].ToString("D10", CultureInfo.InvariantCulture) + " 00000 n \n");
        Put(stream, $"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R /Info 5 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return stream.ToArray();
    }

    public static void Write(string path, DiagnosticReportModel model) => File.WriteAllBytes(path, Write(model));

    // ---- tables as fixed-width text ----

    private static IEnumerable<string> TableLines(ReportTableModel table)
    {
        var cols = table.Headers.Count;
        if (cols == 0) yield break;
        var natural = new int[cols];
        for (var c = 0; c < cols; c++)
        {
            natural[c] = Ascii(table.Headers[c]).Length;
            foreach (var row in table.Rows)
                if (c < row.Count) natural[c] = Math.Max(natural[c], Ascii(row[c]).Length);
            natural[c] = Math.Clamp(natural[c], 3, 60);
        }
        var gaps = (cols - 1) * 2;
        var width = (int[])natural.Clone();
        while (width.Sum() + gaps > MaxChars)
        {
            var widest = Array.IndexOf(width, width.Max());
            if (width[widest] <= 4) break;
            width[widest]--;
        }

        foreach (var l in RowLines(table.Headers.Select(Ascii).ToArray(), width)) yield return l;
        yield return string.Join("  ", width.Select(w => new string('-', w)));
        foreach (var row in table.Rows)
        {
            var cells = new string[cols];
            for (var c = 0; c < cols; c++) cells[c] = c < row.Count ? Ascii(row[c]) : "";
            foreach (var l in RowLines(cells, width)) yield return l;
        }
    }

    private static IEnumerable<string> RowLines(string[] cells, int[] width)
    {
        var wrapped = cells.Select((c, i) => Wrap(c, width[i]).ToArray()).ToArray();
        var height = wrapped.Max(w => w.Length);
        for (var h = 0; h < height; h++)
        {
            var sb = new StringBuilder();
            for (var c = 0; c < cells.Length; c++)
            {
                if (c > 0) sb.Append("  ");
                var part = h < wrapped[c].Length ? wrapped[c][h] : "";
                sb.Append(c == cells.Length - 1 ? part : part.PadRight(width[c]));
            }
            yield return sb.ToString().TrimEnd();
        }
    }

    private static IEnumerable<string> Wrap(string text, int width)
    {
        if (string.IsNullOrEmpty(text)) { yield return ""; yield break; }
        text = text.Replace("\r", "");
        foreach (var paragraph in text.Split('\n'))
        {
            var rest = paragraph;
            if (rest.Length == 0) { yield return ""; continue; }
            while (rest.Length > width)
            {
                var split = rest.LastIndexOf(' ', width);
                if (split < width / 2) split = width;
                yield return rest[..split].TrimEnd();
                rest = rest[split..].TrimStart();
            }
            yield return rest;
        }
    }

    public static string Ascii(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        var sb = new StringBuilder(value.Length);
        foreach (var ch in value)
        {
            switch (ch)
            {
                case '\u00B7' or '\u2022': sb.Append('-'); break;
                case '\u2026': sb.Append("..."); break;
                case '\u2013' or '\u2014': sb.Append('-'); break;
                case '\u00B5': sb.Append('u'); break;
                case '\u2713': sb.Append("[x]"); break;
                case '\t': sb.Append(' '); break;
                case '\n' or '\r': sb.Append(ch); break;
                case >= ' ' and <= '~' or >= '\u00A0' and <= '\u00FF': sb.Append(ch); break; // as in WinAnsiEncoding
                default: sb.Append('?'); break;
            }
        }
        return sb.ToString();
    }

    private static string Escape(string text) => text.Replace("\\", "\\\\").Replace("(", "\\(").Replace(")", "\\)");
    private static byte[] Bytes(string text) => Encoding.Latin1.GetBytes(text);
    private static void Put(Stream stream, string text) => stream.Write(Bytes(text));
}
