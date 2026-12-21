namespace RbgCanInsight.TraceIO.Demo;

/// <summary>Paths of the demo capture, its DBC and its diagnostic description (CDD) next to the application.</summary>
public sealed record DemoFiles(string TracePath, string DbcPath, string? CddPath = null);

public static class DemoLocator
{
    public const string MissingMessage =
        "The demo files were not found next to the application. Reinstall or re-extract RBG CAN Insight to restore the Demo folder.";

    /// <summary>Looks for <c>Demo/demo.asc</c> and <c>Demo/demo.dbc</c> (also directly in the folder, and in
    /// <c>runtime/Demo</c> for the portable layout). Returns null when either file is missing.</summary>
    public static DemoFiles? Find(string? baseDirectory = null)
    {
        var root = string.IsNullOrWhiteSpace(baseDirectory) ? AppContext.BaseDirectory : baseDirectory;
        foreach (var folder in new[]
                 {
                     Path.Combine(root, "Demo"),
                     Path.Combine(root, "runtime", "Demo"),
                     root
                 })
        {
            var trace = Path.Combine(folder, DemoTraceFactory.AscFileName);
            var dbc = Path.Combine(folder, DemoTraceFactory.DbcFileName);
            var cdd = Path.Combine(folder, DemoTraceFactory.CddFileName);
            if (File.Exists(trace) && File.Exists(dbc))
                return new DemoFiles(trace, dbc, File.Exists(cdd) ? cdd : null);
        }

        return null;
    }
}
