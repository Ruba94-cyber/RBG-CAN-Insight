using System.Text;

namespace RbgCanInsight.Analysis;

/// <summary>Text form of a log-session source as the application passes it around: <c>rbgsession:&lt;root&gt;|&lt;id&gt;</c>.
/// This project does not reference the trace layer, so the format is duplicated here (and pinned by a test that compares
/// it with the trace layer's own key). '%' and '|' are percent-escaped inside both parts.</summary>
public static class SessionReferenceKey
{
    public const string Prefix = "rbgsession:";

    public static bool IsSessionKey(string? text) =>
        text is not null && text.StartsWith(Prefix, StringComparison.Ordinal);

    public static string Format(string root, string id)
    {
        ArgumentException.ThrowIfNullOrEmpty(root);
        ArgumentException.ThrowIfNullOrEmpty(id);
        return Prefix + Escape(root) + "|" + Escape(id);
    }

    public static bool TryParse(string? text, out string root, out string id)
    {
        root = id = string.Empty;
        if (!IsSessionKey(text)) return false;
        var body = text![Prefix.Length..];
        var bar = body.IndexOf('|');
        if (bar <= 0 || bar == body.Length - 1 || body.IndexOf('|', bar + 1) >= 0) return false;
        if (!TryUnescape(body[..bar], out var r) || !TryUnescape(body[(bar + 1)..], out var i)) return false;
        root = r;
        id = i;
        return true;
    }

    private static string Escape(string value) => value.Replace("%", "%25").Replace("|", "%7C");

    private static bool TryUnescape(string value, out string result)
    {
        var sb = new StringBuilder(value.Length);
        for (var i = 0; i < value.Length; i++)
        {
            if (value[i] != '%') { sb.Append(value[i]); continue; }
            if (i + 2 >= value.Length) { result = string.Empty; return false; }
            var hex = value.Substring(i + 1, 2);
            if (hex == "25") sb.Append('%');
            else if (hex == "7C") sb.Append('|');
            else { result = string.Empty; return false; }
            i += 2;
        }

        result = sb.ToString();
        return result.Length > 0;
    }
}

/// <summary>Relative-path rules for the file lists stored with a session reference (project and configuration files).</summary>
public static class SessionRelativePath
{
    /// <summary>Normalises a stored relative path to '/' separators without "." segments. Returns false for anything that
    /// is empty, rooted (leading separator, drive letter, UNC), contains control characters or ".." segments.</summary>
    public static bool TryNormalize(string? path, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrWhiteSpace(path)) return false;
        if (path.Any(char.IsControl)) return false;
        var text = path.Replace('\\', '/');
        if (text.StartsWith('/')) return false;
        if (text.Length >= 2 && char.IsAsciiLetter(text[0]) && text[1] == ':') return false;
        var parts = new List<string>();
        foreach (var segment in text.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (segment == ".") continue;
            if (segment == "..") return false;
            parts.Add(segment);
        }

        if (parts.Count == 0) return false;
        normalized = string.Join('/', parts);
        return true;
    }
}
