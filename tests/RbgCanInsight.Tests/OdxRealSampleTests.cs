using RbgCanInsight.DiagData;
using Xunit;

namespace RbgCanInsight.Tests;

/// <summary>Exact regression numbers from the public odxtools <c>somersault.pdx</c> example package. The package is
/// never committed: the tests read it only from the folder named by the <c>RBG_ODX_REAL_DIR</c> environment variable
/// and pass immediately when the variable is unset or the file is missing.</summary>
public sealed class OdxRealSampleTests
{
    private static string? FindSomersault()
    {
        var folder = Environment.GetEnvironmentVariable("RBG_ODX_REAL_DIR");
        if (string.IsNullOrWhiteSpace(folder)) return null;
        var path = Path.Combine(folder, "somersault.pdx");
        return File.Exists(path) ? path : null;
    }

    [Fact]
    public void SomersaultVariantsGetTheirEffectiveServicesThroughInheritance()
    {
        var path = FindSomersault();
        if (path is null) return;
        var catalogs = DidCatalog.LoadAll(path).ToDictionary(c => c.Ecu);

        Assert.Equal(["somersault_assiduous", "somersault_lazy"], catalogs.Keys.Order().ToArray());
        Assert.Equal(
            ["session_start", "session_stop", "tester_present", "do_forward_flips", "report_status"],
            catalogs["somersault_lazy"].ServiceDefinitions.Select(s => s.Name).ToArray());
        Assert.Equal(8, catalogs["somersault_assiduous"].ServiceDefinitions.Count);
        // The variant adds services on top of what the lazy variant has, never fewer.
        Assert.Subset(
            catalogs["somersault_assiduous"].ServiceDefinitions.Select(s => s.Name).ToHashSet(),
            catalogs["somersault_lazy"].ServiceDefinitions.Select(s => s.Name).ToHashSet());
        Assert.Equal(3, catalogs["somersault_lazy"].VariantDefinitions.Count);
        Assert.Equal(2, catalogs["somersault_lazy"].ConditionDefinitions.Count);
    }
}
