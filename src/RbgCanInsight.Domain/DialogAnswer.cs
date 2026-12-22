namespace RbgCanInsight.Domain;

/// <summary>Pure parsing of a scripted file-dialog answer (GUI test seam). An empty answer or the word
/// <c>CANCEL</c> means the user cancelled; otherwise the text holds one path, or several quoted paths
/// separated by spaces (the format a native multi-select dialog accepts).</summary>
public static class DialogAnswer
{
    public const string CancelWord = "CANCEL";

    /// <summary>The chosen paths, or null when the answer is a cancel.</summary>
    public static IReadOnlyList<string>? Parse(string? raw, string? defaultExtension = null, bool applyExtension = false)
    {
        var text = (raw ?? string.Empty).Trim();
        if (text.Length == 0 || string.Equals(text, CancelWord, StringComparison.OrdinalIgnoreCase)) return null;

        var paths = new List<string>();
        if (text.StartsWith('"'))
        {
            var index = 0;
            while (index < text.Length)
            {
                var open = text.IndexOf('"', index);
                if (open < 0) break;
                var close = text.IndexOf('"', open + 1);
                if (close < 0) break;
                var path = text[(open + 1)..close].Trim();
                if (path.Length > 0) paths.Add(path);
                index = close + 1;
            }
        }
        else
        {
            paths.Add(text);
        }

        if (paths.Count == 0) return null;
        return applyExtension ? paths.Select(p => WithDefaultExtension(p, defaultExtension)).ToList() : paths;
    }

    /// <summary>Adds the dialog's default extension when the path has none (native AddExtension behaviour).</summary>
    public static string WithDefaultExtension(string path, string? defaultExtension)
    {
        var ext = (defaultExtension ?? string.Empty).Trim().TrimStart('.');
        if (ext.Length == 0 || Path.GetExtension(path).Length > 0) return path;
        return path + "." + ext;
    }
}
