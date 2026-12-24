using System.Net;
using System.Text;

namespace RbgCanInsight.Analysis.Reports;

/// <summary>Writes a <see cref="DiagnosticReportModel"/> as one self-contained HTML document: inline CSS, no script,
/// no external resources. Every cell is HTML-encoded, so ECU names or notes with markup characters cannot inject elements.</summary>
public static class HtmlReportWriter
{
    private const string Css =
        "body{font-family:Segoe UI,Arial,sans-serif;margin:24px;color:#17202a;background:#f6f8fb}" +
        "h1{margin:0 0 4px}h2{margin:0 0 8px;font-size:18px}section{background:#fff;border:1px solid #d8e0ea;border-radius:6px;padding:12px 16px;margin:14px 0}" +
        "table{border-collapse:collapse;width:100%;margin:8px 0;font-size:13px}th,td{border:1px solid #d8e0ea;padding:3px 6px;text-align:left;vertical-align:top;overflow-wrap:anywhere}" +
        "th{background:#eef2f7}caption{text-align:left;font-weight:600;padding:4px 0}.muted{color:#5d6b7a;font-size:12px}nav ul{margin:4px 0;padding-left:18px}";

    public static string Write(DiagnosticReportModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        var sb = new StringBuilder(16 * 1024);
        sb.Append("<!doctype html>\n<html lang=\"").Append(model.Words.Language).Append("\"><head><meta charset=\"utf-8\">\n");
        sb.Append("<meta http-equiv=\"Content-Security-Policy\" content=\"default-src 'none'; style-src 'unsafe-inline'\">\n");
        sb.Append("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">\n");
        sb.Append("<title>").Append(E(model.Title)).Append("</title>\n<style>").Append(Css).Append("</style></head><body>\n");
        sb.Append("<h1>").Append(E(model.Title)).Append("</h1>\n");
        sb.Append("<div class=\"muted\">")
            .Append(E(model.GeneratedText.Length > 0 ? string.Format(model.Words.Generated, model.GeneratedText) : model.Words.NotStamped))
            .Append(model.Redacted ? " &middot; " + E(model.Words.Redacted) : "").Append("</div>\n");
        sb.Append("<nav><ul>\n");
        foreach (var s in model.Sections)
            sb.Append("<li><a href=\"#").Append(E(s.Id)).Append("\">").Append(E(s.Title)).Append("</a></li>\n");
        sb.Append("</ul></nav>\n");
        foreach (var s in model.Sections)
        {
            sb.Append("<section id=\"").Append(E(s.Id)).Append("\"><h2>").Append(E(s.Title)).Append("</h2>\n");
            foreach (var p in s.Paragraphs) sb.Append("<p>").Append(E(p)).Append("</p>\n");
            foreach (var t in s.Tables)
            {
                sb.Append("<table><caption>").Append(E(t.Caption)).Append("</caption><thead><tr>");
                foreach (var h in t.Headers) sb.Append("<th>").Append(E(h)).Append("</th>");
                sb.Append("</tr></thead><tbody>\n");
                foreach (var row in t.Rows)
                {
                    sb.Append("<tr>");
                    foreach (var cell in row) sb.Append("<td>").Append(E(cell)).Append("</td>");
                    sb.Append("</tr>\n");
                }
                sb.Append("</tbody></table>\n");
                if (t.IsTruncated)
                    sb.Append("<p class=\"muted\">").Append(E(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                        model.Words.Showing, t.Rows.Count.ToString("N0", System.Globalization.CultureInfo.InvariantCulture),
                        t.TotalRows.ToString("N0", System.Globalization.CultureInfo.InvariantCulture)))).Append("</p>\n");
            }
            sb.Append("</section>\n");
        }
        sb.Append("</body></html>\n");
        return sb.ToString();
    }

    public static void Write(string path, DiagnosticReportModel model) =>
        File.WriteAllText(path, Write(model), new UTF8Encoding(false));

    private static string E(string text) => WebUtility.HtmlEncode(text ?? "");
}
