using System.Globalization;
using System.Text;
using System.Text.Json;

namespace RbgCanInsight.PerfBench;

/// <summary>Flattens the per-run result JSON files of <c>run</c> into one CSV (one row per run and stage) so sizes can be
/// compared side by side: elapsed time, stage and process peak working set, managed heap, frames per second.</summary>
public static class ResultsCsv
{
    private static readonly string[] Columns =
        ["file", "trace", "format", "frames", "stage", "elapsedMs", "stageMaxWorkingSetMB", "stageMaxPrivateMB", "processPeakWorkingSetMB", "managedHeapMB", "framesPerSecond", "correct"];

    public static int Run(string folder, string outPath)
    {
        if (!Directory.Exists(folder)) { Console.Error.WriteLine("results folder not found"); return 2; }
        var sb = new StringBuilder();
        sb.AppendLine(string.Join(",", Columns));
        var rows = 0;
        foreach (var file in Directory.EnumerateFiles(folder, "*.json").OrderBy(f => f, StringComparer.Ordinal))
        {
            if (Path.GetFileName(file).StartsWith("cli-", StringComparison.Ordinal)) continue;
            JsonDocument doc;
            try { doc = JsonDocument.Parse(File.ReadAllText(file)); }
            catch (JsonException) { continue; }
            using (doc)
            {
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("stages", out var stages) || stages.ValueKind != JsonValueKind.Object) continue;
                foreach (var stage in stages.EnumerateObject())
                {
                    string Text(JsonElement e, string name) =>
                        e.TryGetProperty(name, out var v) ? v.ValueKind == JsonValueKind.String ? v.GetString()! : v.GetRawText() : "";
                    var cells = new[]
                    {
                        Path.GetFileName(file), Text(root, "trace"), Text(root, "format"), Text(root, "frames"), stage.Name,
                        Text(stage.Value, "elapsedMs"), Text(stage.Value, "stageMaxWorkingSetMB"), Text(stage.Value, "stageMaxPrivateMB"),
                        Text(stage.Value, "processPeakWorkingSetMB"), Text(stage.Value, "managedHeapMB"), Text(stage.Value, "framesPerSecond"),
                        Text(root, "correct")
                    };
                    sb.AppendLine(string.Join(",", cells.Select(c => c.Contains(',') || c.Contains('"') ? "\"" + c.Replace("\"", "\"\"") + "\"" : c)));
                    rows++;
                }
            }
        }
        File.WriteAllText(outPath, sb.ToString(), new UTF8Encoding(false));
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"wrote {rows} rows to {Path.GetFileName(outPath)}"));
        return 0;
    }
}
