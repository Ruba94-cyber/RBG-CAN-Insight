using RbgCanInsight.Dbc;
using RbgCanInsight.TraceIO;
using Xunit;

namespace RbgCanInsight.Tests;

public sealed class VectorCanalyzerComparisonFixtureTests
{
    [Fact]
    public async Task MinimalAscAndDbcFixtureImportsAndDecodesExpectedSignals()
    {
        var fixtureDirectory = Path.Combine(AppContext.BaseDirectory, "fixtures", "vector_canalyzer_compare");
        var trace = await TraceImporter.ReadAllAsync(Path.Combine(fixtureDirectory, "minimal.asc"));
        var database = new DbcParser().ParseFile(Path.Combine(fixtureDirectory, "minimal.dbc"));
        var decoder = new DbcDecoder(database);

        Assert.Equal(2, trace.CanFrames.Count);
        Assert.All(trace.CanFrames, frame => Assert.Equal(0x123u, frame.Identifier));
        Assert.Equal(0, trace.Health.RejectedRecords);

        var first = decoder.Decode(trace.CanFrames[0]).ToDictionary(value => value.Signal, value => value.PhysicalValue);
        var second = decoder.Decode(trace.CanFrames[1]).ToDictionary(value => value.Signal, value => value.PhysicalValue);
        Assert.Equal(10, first["Temperature"]);
        Assert.Equal(1, first["Enabled"]);
        Assert.Equal(11, second["Temperature"]);
        Assert.Equal(0, second["Enabled"]);
    }
}
