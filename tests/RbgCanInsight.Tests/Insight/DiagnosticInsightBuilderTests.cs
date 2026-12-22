using System.Reflection;
using RbgCanInsight.Analysis;
using RbgCanInsight.Analysis.Events;
using RbgCanInsight.Analysis.Insight;
using RbgCanInsight.Diagnostics;
using RbgCanInsight.Domain;
using RbgCanInsight.Tests.Events;
using RbgCanInsight.Tests.Events.B3;
using RbgCanInsight.Tests.Synthetic;
using RbgCanInsight.TraceIO.Demo;
using Xunit;

namespace RbgCanInsight.Tests.Insight;

public sealed class DiagnosticInsightBuilderTests
{
    private static DiagnosticInsightReport Build(IReadOnlyList<CanFrame> frames, VehicleEventServices? services = null)
    {
        var transactions = UdsTransactionAnalyzer.Analyze(frames);
        var conversations = DiagnosticConversationBuilder.Build(frames, transactions);
        return DiagnosticInsightBuilder.Build(frames, conversations, transactions, services);
    }

    [Fact]
    public void EmptyTraceGivesTheEmptyReport()
    {
        var report = Build([]);
        Assert.Empty(report.Events);
        Assert.Empty(report.DtcStories);
        Assert.Empty(report.StructuralConformance);
        Assert.Empty(report.Transfers.Sessions);
    }

    [Fact]
    public void DemoTraceFillsTheEventsAndDiagnosticSections()
    {
        var report = Build(DemoTraceFactory.CreateFrames());
        Assert.NotEmpty(report.Events);
        Assert.Empty(VehicleEventValidator.Validate(report.Events, DemoTraceFactory.CreateFrames().Count));
        Assert.NotEmpty(report.Identities);
        var cards = EcuIdentityCard.Build(report.Identities, maskSensitive: false);
        Assert.Contains(cards, c => c.Headline.Contains(DemoTraceFactory.Vin, StringComparison.Ordinal));
        Assert.Equal(report.Events.Count, report.Events.Count(e => e.TimestampNanoseconds >= 0));
    }

    [Fact]
    public void IdentityCardMasksTheVinOnRequest()
    {
        var report = Build(DemoTraceFactory.CreateFrames());
        var cards = EcuIdentityCard.Build(report.Identities, maskSensitive: true);
        Assert.DoesNotContain(cards, c => c.Headline.Contains(DemoTraceFactory.Vin, StringComparison.Ordinal));
        Assert.Contains(cards, c => c.Headline.StartsWith("VIN DEM", StringComparison.Ordinal));
    }

    [Fact]
    public void MixedTraceYieldsDtcStoriesWithOccurrences()
    {
        var report = Build(EventScenarios.MixedFrames());
        var rows = DtcStoryRow.Build(report.DtcStories);
        Assert.NotEmpty(rows);
        Assert.All(rows, r => Assert.True(r.Occurrences >= 1));
        Assert.All(rows, r => Assert.False(string.IsNullOrWhiteSpace(r.DetailText)));
        Assert.Contains("DTC stor", DtcStoryRow.SummaryText(rows));
        Assert.Equal("No DTC reports were found in this trace.", DtcStoryRow.SummaryText([]));
    }

    [Fact]
    public void FlashTraceYieldsATransferSessionAndSecurityAttemptsWithoutSecrets()
    {
        var frames = FlashScenario.Clean(blocks: 3).ToFrames();
        var report = Build(frames);

        var session = Assert.Single(TransferSessionRow.Build(report.Transfers));
        Assert.Equal("Completed", session.OutcomeText);
        Assert.Equal(3, session.Blocks);
        Assert.Equal("Download", session.Direction);
        Assert.False(session.IsProblem);
        Assert.Contains("1 transfer session", TransferSessionRow.SummaryText([session]));

        var attempts = SecurityAttemptRow.Build(report.Security);
        Assert.NotEmpty(attempts);
        // Seed 11 22 33 44 and key AA BB CC DD of the synthetic prologue must not show up in any visible text.
        foreach (var row in attempts)
            foreach (var property in typeof(SecurityAttemptRow).GetProperties(BindingFlags.Public | BindingFlags.Instance)
                         .Where(p => p.PropertyType == typeof(string)))
            {
                var text = (string)property.GetValue(row)!;
                Assert.DoesNotContain("11223344", text.Replace(" ", ""), StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("AABBCCDD", text.Replace(" ", ""), StringComparison.OrdinalIgnoreCase);
            }
        Assert.Contains("never shown", SecurityAttemptRow.NoSecretsText);
        Assert.Contains(attempts, a => a.KeyLengthText == "4 bytes");
    }

    [Fact]
    public void FlashTraceYieldsStateLanesPerEcu()
    {
        var report = Build(FlashScenario.Clean().ToFrames());
        var lanes = StateLaneRow.Build(report.StateSegments, report.TraceEndNanoseconds);
        Assert.Contains(lanes, l => l.Lane == "Session" && l.State.Contains("Programming", StringComparison.Ordinal));
        Assert.All(lanes, l => Assert.False(string.IsNullOrEmpty(l.DurationText)));
        Assert.Equal("No ECU session, security or communication state changes were confirmed in this trace.",
            StateLaneRow.SummaryText([]));
    }

    [Fact]
    public void UdsConformanceFindingsBecomeGroupableRowsWithCaveatAndFrames()
    {
        // 0x3E answered with NRC 0x31 is a defined NRC the service does not list (CNF-001).
        var t = new TraceBuilder().At(1).UdsNegative(0x7E0, 0x7E8, [0x3E, 0x00], 0x31);
        var report = Build(t.ToFrames());
        var row = Assert.Single(report.StructuralConformance, r => r.RuleId == "CNF-001");
        Assert.Equal(ConformanceSource.Uds, row.Source);
        Assert.Equal("CNF-001 \u00B7 " + UdsConformanceChecker.NrcNotAllowed.Title, row.RuleGroup);
        Assert.NotEmpty(row.FrameIndices);
        Assert.Contains("Caveat:", row.DetailText);
        Assert.Contains("First frames: 1", row.DetailText);
    }

    [Fact]
    public void SpecRowsAreEmptyWithoutCatalogsOrTransactions()
    {
        Assert.Empty(DiagnosticInsightBuilder.SpecRows([], []));
        Assert.Empty(DiagnosticInsightBuilder.SpecRows(UdsTransactionAnalyzer.Analyze(EventScenarios.MixedFrames()), []));
    }

    [Fact]
    public void CancellationIsHonoured()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var frames = EventScenarios.MixedFrames();
        Assert.Throws<OperationCanceledException>(() =>
            DiagnosticInsightBuilder.Build(frames, [], UdsTransactionAnalyzer.Analyze(frames), null, cts.Token));
    }
}
