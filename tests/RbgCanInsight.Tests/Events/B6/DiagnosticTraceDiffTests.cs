using RbgCanInsight.Analysis;
using RbgCanInsight.DiagData;
using RbgCanInsight.Diagnostics;
using RbgCanInsight.Tests.Synthetic;
using Xunit;
using static RbgCanInsight.Tests.Events.B6.B6TestSupport;

namespace RbgCanInsight.Tests.Events.B6;

public sealed class DiagnosticTraceDiffTests
{
    private static readonly byte[] ReadTemp = [0x22, 0xF4, 0x05];

    private static IReadOnlyList<DiagnosticDiffFinding> Diff(TraceBuilder a, TraceBuilder b, DidCatalog[]? catalogs = null,
        DiagnosticDiffOptions? options = null) =>
        DiagnosticTraceDiff.Compare(Analyze(a, catalogs ?? []), Analyze(b, catalogs ?? []), catalogs, options);

    private static TraceBuilder Read(byte value, double p2 = 8) =>
        new TraceBuilder().UdsExchange(Req, Resp, ReadTemp, [0x62, 0xF4, 0x05, value], p2);

    [Fact]
    public void IdenticalTracesHaveNoDifferences()
    {
        Assert.Empty(Diff(Read(5), Read(5)));
    }

    [Fact]
    public void MissingAndNewRequestsAreReported()
    {
        var a = Read(5).UdsExchange(Req, Resp, [0x19, 0x02, 0xFF], [0x59, 0x02, 0xFF]);
        var b = Read(5).UdsExchange(Req, Resp, [0x10, 0x03], [0x50, 0x03, 0, 0x32, 1, 0xF4]);
        var findings = Diff(a, b);
        Assert.Contains(findings, f => f.Kind == DiagnosticDiffKind.RequestOnlyInBaseline && f.Request.StartsWith("19"));
        Assert.Contains(findings, f => f.Kind == DiagnosticDiffKind.RequestOnlyInCandidate && f.Request.StartsWith("10"));
        Assert.All(findings, f => Assert.True(f.BaselineFrames.Count + f.CandidateFrames.Count > 0));
    }

    [Fact]
    public void NewNegativeResponseIsAWarningWithTheCode()
    {
        var b = new TraceBuilder().UdsNegative(Req, Resp, ReadTemp, 0x31);
        var findings = Diff(Read(5), b);
        var nrc = Assert.Single(findings, f => f.Kind == DiagnosticDiffKind.NewNegativeResponse);
        Assert.Equal(RegressionSeverity.Warning, nrc.Severity);
        Assert.Contains("0x31", nrc.Summary);
    }

    [Fact]
    public void VanishedNegativeResponseIsInfo()
    {
        var a = new TraceBuilder().UdsNegative(Req, Resp, ReadTemp, 0x22);
        var findings = Diff(a, Read(5));
        Assert.Equal(RegressionSeverity.Info, Assert.Single(findings, f => f.Kind == DiagnosticDiffKind.NegativeResponseGone).Severity);
        Assert.Contains(findings, f => f.Kind == DiagnosticDiffKind.OutcomeChanged && f.Summary.Contains("answered positively"));
    }

    [Fact]
    public void MissingResponsesAreDetected()
    {
        var b = new TraceBuilder().UdsExchange(Req, Resp, ReadTemp, null);
        var finding = Assert.Single(Diff(Read(5), b), f => f.Kind == DiagnosticDiffKind.MissingResponses);
        Assert.Equal("0 unanswered", finding.Baseline);
        Assert.Equal("1 unanswered", finding.Candidate);
    }

    [Fact]
    public void ChangedDidValueIsShownSymbolically()
    {
        var catalog = new CddBuilder().Ecu("ECU 0").Did(0xF405, "Coolant", 8, "degC", 1, -40).Load();
        var finding = Assert.Single(Diff(Read(80), Read(130), [catalog]), f => f.Kind == DiagnosticDiffKind.ResponseValueChanged);
        Assert.Contains("40", finding.Baseline);
        Assert.Contains("90", finding.Candidate);
        Assert.Contains("degC", finding.Candidate);
    }

    [Fact]
    public void ChangedRawResponseIsShownWithoutCatalog()
    {
        Assert.Contains(Diff(Read(1), Read(2)), f => f.Kind == DiagnosticDiffKind.ResponseValueChanged);
    }

    [Fact]
    public void SameValuesInADifferentOrderAreNotAChange()
    {
        var a = Read(1).Advance(10).UdsExchange(Req, Resp, ReadTemp, [0x62, 0xF4, 0x05, 2]);
        var b = Read(2).Advance(10).UdsExchange(Req, Resp, ReadTemp, [0x62, 0xF4, 0x05, 1]);
        Assert.Empty(Diff(a, b));
    }

    [Fact]
    public void RequestCountChangeIsInfoOnly()
    {
        var b = Read(1).Advance(10).UdsExchange(Req, Resp, ReadTemp, [0x62, 0xF4, 0x05, 1]);
        var finding = Assert.Single(Diff(Read(1), b));
        Assert.Equal(DiagnosticDiffKind.CountChanged, finding.Kind);
        Assert.Equal(RegressionSeverity.Info, finding.Severity);
    }

    [Fact]
    public void TimingShiftBeyondToleranceIsReportedSmallOneIsNot()
    {
        var slow = Diff(Read(1, 10), Read(1, 60));
        var finding = Assert.Single(slow, f => f.Kind == DiagnosticDiffKind.TimingChanged);
        Assert.Contains("increased", finding.Summary);
        Assert.Empty(Diff(Read(1, 10), Read(1, 12)));
        Assert.Empty(Diff(Read(1, 10), Read(1, 60), options: new DiagnosticDiffOptions(TimingToleranceRatio: 10)));
    }

    [Fact]
    public void EcusAreAlignedSeparately()
    {
        var a = new TraceBuilder().UdsExchange(Req, Resp, ReadTemp, [0x62, 0xF4, 0x05, 1])
            .UdsExchange(Req2, Resp2, ReadTemp, [0x62, 0xF4, 0x05, 1]);
        var b = new TraceBuilder().UdsExchange(Req, Resp, ReadTemp, [0x62, 0xF4, 0x05, 1])
            .UdsExchange(Req2, Resp2, ReadTemp, [0x62, 0xF4, 0x05, 9]);
        var finding = Assert.Single(Diff(a, b));
        Assert.Equal("ECU 1", finding.Ecu);
    }

    [Fact]
    public void EmptyAndCancelledInputs()
    {
        Assert.Empty(DiagnosticTraceDiff.Compare([], []));
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var tx = Analyze(Read(1));
        Assert.Throws<OperationCanceledException>(() => DiagnosticTraceDiff.Compare(tx, tx, null, null, cts.Token));
    }

    [Fact]
    public void OrderingIsDeterministicAndWarningsComeFirst()
    {
        var b = new TraceBuilder().UdsNegative(Req, Resp, ReadTemp, 0x31)
            .UdsExchange(Req, Resp, [0x19, 0x02, 0xFF], [0x59, 0x02, 0xFF]);
        var first = Diff(Read(5), b);
        var second = Diff(Read(5), b);
        Assert.Equal(first.Select(f => (f.Kind, f.Request)), second.Select(f => (f.Kind, f.Request)));
        Assert.True(first.Zip(first.Skip(1)).All(p => p.First.Severity >= p.Second.Severity));
    }

    [Fact]
    public void RequestKeyGroupsByServiceAndIdentifier()
    {
        Assert.Equal("22 F405", DiagnosticTraceDiff.RequestKey([0x22, 0xF4, 0x05]));
        Assert.Equal("2E F405", DiagnosticTraceDiff.RequestKey([0x2E, 0xF4, 0x05, 1, 2]));
        Assert.Equal("31 010203", DiagnosticTraceDiff.RequestKey([0x31, 1, 2, 3, 9]));
        Assert.Equal("10 03", DiagnosticTraceDiff.RequestKey([0x10, 0x03]));
        Assert.Equal("3E", DiagnosticTraceDiff.RequestKey([0x3E]));
        Assert.Equal("34", DiagnosticTraceDiff.RequestKey([0x34, 0, 0x44]));
    }

    [Fact]
    public void RegressionAnalyzerIncludesDiagnosticDiffWhenTransactionsAreSupplied()
    {
        var a = Analyze(Read(1));
        var b = Analyze(new TraceBuilder().UdsNegative(Req, Resp, ReadTemp, 0x31));
        var withDiff = TraceRegressionAnalyzer.Compare([], [], baselineTransactions: a, candidateTransactions: b);
        Assert.Contains(withDiff, f => f.Category == "Diagnostics" && f.Summary.Contains("New negative response"));
        Assert.Empty(TraceRegressionAnalyzer.Compare([], []));
    }
}
