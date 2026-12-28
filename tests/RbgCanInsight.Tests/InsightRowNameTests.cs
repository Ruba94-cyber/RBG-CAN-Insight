using RbgCanInsight.Analysis.Events;
using RbgCanInsight.Analysis.Insight;
using Xunit;

namespace RbgCanInsight.Tests;

public sealed class InsightRowNameTests
{
    [Fact]
    public void StateRowIsAnnouncedInWordsNotAsARecordDump()
    {
        var finding = new InsightFindingRow("R1", "Title", VehicleEventSeverity.Warning, "ECU 0", "Message", 1_000_000_000, []);
        Assert.DoesNotContain("{", finding.ToString(), StringComparison.Ordinal);
    }
}
