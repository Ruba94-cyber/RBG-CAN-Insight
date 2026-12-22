using RbgCanInsight.DiagData;
using RbgCanInsight.Diagnostics;
using RbgCanInsight.Tests.Synthetic;
using Xunit;
using static RbgCanInsight.Tests.Events.B6.B6TestSupport;

namespace RbgCanInsight.Tests.Events.B6;

public sealed class SpecConformanceCheckerTests
{
    private static IEnumerable<SpecConformanceFinding> Of(SpecConformanceReport r, SpecConformanceRule rule) =>
        r.Findings.Where(f => f.RuleId == rule.Id);

    [Fact]
    public void ConformantTraceHasNoFindings()
    {
        var catalog = Catalog([Did(0xF405, 16)], [Routine(0x0203)], [Service(0x22), Service(0x31)]);
        var trace = new TraceBuilder()
            .UdsExchange(Req, Resp, [0x22, 0xF4, 0x05], [0x62, 0xF4, 0x05, 0x12, 0x34])
            .UdsExchange(Req, Resp, [0x31, 0x01, 0x02, 0x03], [0x71, 0x01, 0x02, 0x03]);
        var report = Check(trace, catalog);
        Assert.Empty(report.Findings);
        Assert.Equal(2, report.TransactionsEvaluated);
        Assert.Contains("differ", report.Limitations);
    }

    [Fact]
    public void UndefinedServiceIsReportedOnlyWhenTheCatalogListsServices()
    {
        var withServices = Catalog([Did(0xF405)], services: [Service(0x22)]);
        var trace = new TraceBuilder().UdsExchange(Req, Resp, [0x19, 0x02, 0xFF], [0x59, 0x02, 0xFF]);
        var finding = Assert.Single(Of(Check(trace, withServices), SpecConformanceChecker.UndefinedService));
        Assert.Equal("SID 0x19", finding.Identifier);

        var withoutServices = Catalog([Did(0xF405)]);
        Assert.Empty(Of(Check(trace, withoutServices), SpecConformanceChecker.UndefinedService));
    }

    [Fact]
    public void ImpliedServicesAreNotReportedAsUndefined()
    {
        var catalog = Catalog([Did(0xF405)], [Routine(0x0203)], [Service(0x10)]);
        var trace = new TraceBuilder()
            .UdsExchange(Req, Resp, [0x22, 0xF4, 0x05], [0x62, 0xF4, 0x05, 0x00, 0x01])
            .UdsExchange(Req, Resp, [0x31, 0x01, 0x02, 0x03], [0x71, 0x01, 0x02, 0x03])
            .TesterPresent(Req);
        Assert.Empty(Of(Check(trace, catalog), SpecConformanceChecker.UndefinedService));
    }

    [Fact]
    public void UndefinedDidAndRoutineAreReportedWithFrames()
    {
        var catalog = Catalog([Did(0xF405)], [Routine(0x0203)]);
        var trace = new TraceBuilder()
            .UdsExchange(Req, Resp, [0x22, 0xF1, 0x90], [0x62, 0xF1, 0x90, 0x41, 0x42])
            .UdsExchange(Req, Resp, [0x31, 0x01, 0x09, 0x99], [0x71, 0x01, 0x09, 0x99]);
        var report = Check(trace, catalog);
        var did = Assert.Single(Of(report, SpecConformanceChecker.UndefinedDid));
        Assert.Equal("0xF190", did.Identifier);
        Assert.NotEmpty(did.FrameIndices);
        var routine = Assert.Single(Of(report, SpecConformanceChecker.UndefinedRoutine));
        Assert.Equal("0x0999", routine.Identifier);
        Assert.All(report.Findings, f => Assert.False(string.IsNullOrEmpty(f.Caveat)));
    }

    [Fact]
    public void UndefinedDidWriteAndIoControlAreReportedToo()
    {
        var catalog = Catalog([Did(0xF405)]);
        var trace = new TraceBuilder()
            .UdsExchange(Req, Resp, [0x2E, 0xAA, 0xBB, 0x01], [0x6E, 0xAA, 0xBB])
            .UdsExchange(Req, Resp, [0x2F, 0xCC, 0xDD, 0x03], [0x6F, 0xCC, 0xDD, 0x03]);
        var ids = Of(Check(trace, catalog), SpecConformanceChecker.UndefinedDid).Select(f => f.Identifier).Order().ToArray();
        Assert.Equal(["0xAABB", "0xCCDD"], ids);
    }

    [Fact]
    public void RepeatedObservationsAreAggregatedWithCount()
    {
        var catalog = Catalog([Did(0xF405)]);
        var trace = new TraceBuilder();
        for (var i = 0; i < 5; i++)
            trace.UdsExchange(Req, Resp, [0x22, 0xF1, 0x90], [0x62, 0xF1, 0x90, 0x41, 0x42]).Advance(10);
        var finding = Assert.Single(Of(Check(trace, catalog), SpecConformanceChecker.UndefinedDid));
        Assert.Equal(5, finding.Count);
        Assert.True(finding.FrameIndices.Count <= 20);
    }

    [Fact]
    public void SessionPreconditionViolationIsReportedWhenAccepted()
    {
        var catalog = Catalog([], [Routine(0x0203, session: "0x03")]);
        var wrong = Session(new TraceBuilder(), 0x01)
            .UdsExchange(Req, Resp, [0x31, 0x01, 0x02, 0x03], [0x71, 0x01, 0x02, 0x03]);
        var finding = Assert.Single(Of(Check(wrong, catalog), SpecConformanceChecker.SessionPrecondition));
        Assert.Contains("0x01", finding.Message);
        Assert.Contains("0x03", finding.Message);
        Assert.Contains("accepted", finding.Message);

        var right = Session(new TraceBuilder(), 0x03)
            .UdsExchange(Req, Resp, [0x31, 0x01, 0x02, 0x03], [0x71, 0x01, 0x02, 0x03]);
        Assert.Empty(Of(Check(right, catalog), SpecConformanceChecker.SessionPrecondition));
    }

    [Fact]
    public void RefusalInTheWrongStateIsWhatTheSpecPredictsAndNotReported()
    {
        var catalog = Catalog([], [Routine(0x0203, session: "0x03")]);
        var trace = Session(new TraceBuilder(), 0x01)
            .UdsNegative(Req, Resp, [0x31, 0x01, 0x02, 0x03], 0x7F);
        Assert.Empty(Of(Check(trace, catalog), SpecConformanceChecker.SessionPrecondition));
    }

    [Fact]
    public void UnknownStateIsListedAsNotEvaluatedNeverGuessed()
    {
        var catalog = Catalog([], [Routine(0x0203, session: "0x03")]);
        var trace = new TraceBuilder().UdsExchange(Req, Resp, [0x31, 0x01, 0x02, 0x03], [0x71, 0x01, 0x02, 0x03]);
        var report = Check(trace, catalog);
        Assert.Empty(report.Findings);
        Assert.Contains(report.NotEvaluated, n => n.Contains("session", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void SecurityPreconditionFromServiceConditionIsEvaluated()
    {
        var catalog = Catalog([Did(0xF405)], conditions:
            [Condition(0x2E, 0xF405, DiagnosticConditionKind.Security, "Level 1")]);
        var locked = Session(new TraceBuilder(), 0x03)
            .UdsExchange(Req, Resp, [0x2E, 0xF4, 0x05, 0x01, 0x02], [0x6E, 0xF4, 0x05]);
        var finding = Assert.Single(Of(Check(locked, catalog), SpecConformanceChecker.SecurityPrecondition));
        Assert.Contains("security locked", finding.Message);

        var unlocked = Unlock(Session(new TraceBuilder(), 0x03), 0x01)
            .UdsExchange(Req, Resp, [0x2E, 0xF4, 0x05, 0x01, 0x02], [0x6E, 0xF4, 0x05]);
        Assert.Empty(Of(Check(unlocked, catalog), SpecConformanceChecker.SecurityPrecondition));
    }

    [Fact]
    public void UnparseablePrerequisiteIsNotEvaluated()
    {
        var catalog = Catalog([], [Routine(0x0203, session: "somewhere nice")]);
        var trace = Session(new TraceBuilder(), 0x01)
            .UdsExchange(Req, Resp, [0x31, 0x01, 0x02, 0x03], [0x71, 0x01, 0x02, 0x03]);
        var report = Check(trace, catalog);
        Assert.Empty(report.Findings);
        Assert.Contains(report.NotEvaluated, n => n.Contains("cannot be parsed"));
    }

    [Theory]
    [InlineData(1, "shorter")]
    [InlineData(3, "longer")]
    public void ResponseLengthDifferentFromLayoutIsReported(int dataBytes, string _)
    {
        var catalog = Catalog([Did(0xF405, 16)]);
        var response = new byte[] { 0x62, 0xF4, 0x05 }.Concat(Enumerable.Repeat((byte)0x11, dataBytes)).ToArray();
        var trace = new TraceBuilder().UdsExchange(Req, Resp, [0x22, 0xF4, 0x05], response);
        var finding = Assert.Single(Of(Check(trace, catalog), SpecConformanceChecker.LengthMismatch));
        Assert.Contains($"{dataBytes} data byte", finding.Message);
        Assert.Contains("declares 2", finding.Message);
    }

    [Fact]
    public void MultiFrameResponseLengthIsCheckedAgainstTheLayout()
    {
        var catalog = Catalog([Did(0xF190, 17 * 8)]);
        var vin = new byte[] { 0x62, 0xF1, 0x90 }.Concat(Enumerable.Repeat((byte)'A', 17)).ToArray();
        var ok = Check(new TraceBuilder().UdsExchange(Req, Resp, [0x22, 0xF1, 0x90], vin), catalog);
        Assert.Empty(ok.Findings);
        var bad = Check(new TraceBuilder().UdsExchange(Req, Resp, [0x22, 0xF1, 0x90], vin[..^3]), catalog);
        Assert.Single(Of(bad, SpecConformanceChecker.LengthMismatch));
    }

    [Fact]
    public void WriteRequestLengthIsCheckedAgainstTheLayout()
    {
        var catalog = Catalog([Did(0xF405, 16)]);
        var trace = new TraceBuilder().UdsExchange(Req, Resp, [0x2E, 0xF4, 0x05, 0x01], [0x6E, 0xF4, 0x05]);
        var finding = Assert.Single(Of(Check(trace, catalog), SpecConformanceChecker.LengthMismatch));
        Assert.Contains("write request", finding.Message);
    }

    [Fact]
    public void UnknownLengthIsNeverJudged()
    {
        var catalog = Catalog([Did(0xF405, bits: null)]);
        var trace = new TraceBuilder().UdsExchange(Req, Resp, [0x22, 0xF4, 0x05], [0x62, 0xF4, 0x05, 1, 2, 3]);
        Assert.Empty(Check(trace, catalog).Findings);
    }

    [Fact]
    public void MultiDidResponseIsSegmentedByDeclaredLengths()
    {
        var catalog = Catalog([Did(0xF405, 8), Did(0xF406, 16)]);
        var good = new TraceBuilder().UdsExchange(Req, Resp, [0x22, 0xF4, 0x05, 0xF4, 0x06],
            [0x62, 0xF4, 0x05, 0x01, 0xF4, 0x06, 0x02, 0x03]);
        Assert.Empty(Check(good, catalog).Findings);
        var truncated = new TraceBuilder().UdsExchange(Req, Resp, [0x22, 0xF4, 0x05, 0xF4, 0x06],
            [0x62, 0xF4, 0x05, 0x01, 0xF4, 0x06, 0x02]);
        Assert.Single(Of(Check(truncated, catalog), SpecConformanceChecker.LengthMismatch));
    }

    [Fact]
    public void ScalarOutOfRangeValueIsReported()
    {
        var catalog = Catalog([Did(0xF405, 8, min: 0, max: 100)]);
        var trace = new TraceBuilder()
            .UdsExchange(Req, Resp, [0x22, 0xF4, 0x05], [0x62, 0xF4, 0x05, 50])
            .UdsExchange(Req, Resp, [0x22, 0xF4, 0x05], [0x62, 0xF4, 0x05, 200]);
        var finding = Assert.Single(Of(Check(trace, catalog), SpecConformanceChecker.ValueOutOfSpec));
        Assert.Contains("above the maximum", finding.Message);
        Assert.Equal(1, finding.Count);
    }

    [Fact]
    public void FieldRangeAndEnumerationAreChecked()
    {
        var fields = new[]
        {
            Field("Mode", 0, 8, values: [new DiagnosticEnumValue(0, "Off"), new DiagnosticEnumValue(1, "On")]),
            Field("Temp", 8, 8, min: 10, max: 90)
        };
        var catalog = Catalog([Did(0xF500, fields: fields)]);
        var trace = new TraceBuilder()
            .UdsExchange(Req, Resp, [0x22, 0xF5, 0x00], [0x62, 0xF5, 0x00, 1, 50])
            .UdsExchange(Req, Resp, [0x22, 0xF5, 0x00], [0x62, 0xF5, 0x00, 7, 5]);
        var findings = Of(Check(trace, catalog), SpecConformanceChecker.ValueOutOfSpec).ToArray();
        Assert.Equal(2, findings.Length);
        Assert.Contains(findings, f => f.Message.Contains("not in the declared enumeration"));
        Assert.Contains(findings, f => f.Message.Contains("below the minimum"));
    }

    [Fact]
    public void WrittenOutOfRangeValueIsReportedEvenWhenRefused()
    {
        var catalog = Catalog([Did(0xF405, 8, min: 0, max: 100)]);
        var trace = new TraceBuilder().UdsNegative(Req, Resp, [0x2E, 0xF4, 0x05, 250], 0x31);
        Assert.Single(Of(Check(trace, catalog), SpecConformanceChecker.ValueOutOfSpec));
    }

    [Fact]
    public void NrcIsCheckedOnlyWhenTheCatalogDeclaresNrcs()
    {
        var trace = new TraceBuilder().UdsNegative(Req, Resp, [0x22, 0xF4, 0x05], 0x13);
        var none = Catalog([Did(0xF405)]);
        Assert.Empty(Of(Check(trace, none), SpecConformanceChecker.NrcNotDeclared));

        var declared = Catalog([Did(0xF405)], nrcs: [new DiagnosticNrcDeclaration(0x22, 0x31)]);
        var finding = Assert.Single(Of(Check(trace, declared), SpecConformanceChecker.NrcNotDeclared));
        Assert.Equal("SID 0x22 / NRC 0x13", finding.Identifier);
        Assert.Equal(DiagnosticTimingSeverity.Information, finding.Severity);

        var ok = Catalog([Did(0xF405)], nrcs: [new DiagnosticNrcDeclaration(0x22, 0x13)]);
        Assert.Empty(Of(Check(trace, ok), SpecConformanceChecker.NrcNotDeclared));
    }

    [Fact]
    public void ResponsePendingIsNeverAnUndeclaredNrc()
    {
        var catalog = Catalog([Did(0xF405)], nrcs: [new DiagnosticNrcDeclaration(0x22, 0x31)]);
        var trace = new TraceBuilder().UdsNegative(Req, Resp, [0x22, 0xF4, 0x05], 0x31, pendingCount: 2,
            pendingSpacingMilliseconds: 100);
        Assert.Empty(Of(Check(trace, catalog), SpecConformanceChecker.NrcNotDeclared));
    }

    [Fact]
    public void P2LimitFromTheCatalogIsEnforced()
    {
        var timing = new DiagnosticTimingLimits(50, 5000, null);
        var catalog = Catalog([Did(0xF405, 8)], timing: timing);
        var slow = new TraceBuilder().UdsExchange(Req, Resp, [0x22, 0xF4, 0x05], [0x62, 0xF4, 0x05, 1], p2Milliseconds: 80);
        var fast = new TraceBuilder().UdsExchange(Req, Resp, [0x22, 0xF4, 0x05], [0x62, 0xF4, 0x05, 1], p2Milliseconds: 8);
        var finding = Assert.Single(Of(Check(slow, catalog), SpecConformanceChecker.TimingExceeded));
        Assert.Contains("P2 max 50", finding.Message);
        Assert.Empty(Of(Check(fast, catalog), SpecConformanceChecker.TimingExceeded));
    }

    [Fact]
    public void P2StarLimitIsEnforcedBetweenPendingAndFinalResponse()
    {
        var timing = new DiagnosticTimingLimits(50, 1000, null);
        var catalog = Catalog([Did(0xF405)], timing: timing);
        var trace = new TraceBuilder().UdsNegative(Req, Resp, [0x22, 0xF4, 0x05], 0x31, pendingCount: 1,
            pendingSpacingMilliseconds: 3000);
        var finding = Assert.Single(Of(Check(trace, catalog), SpecConformanceChecker.TimingExceeded));
        Assert.Contains("P2* max 1000", finding.Message);
    }

    [Fact]
    public void MissingTimingLimitsMeanNoTimingFindings()
    {
        var catalog = Catalog([Did(0xF405, 8)]);
        var slow = new TraceBuilder().UdsExchange(Req, Resp, [0x22, 0xF4, 0x05], [0x62, 0xF4, 0x05, 1], p2Milliseconds: 900);
        Assert.Empty(Of(Check(slow, catalog), SpecConformanceChecker.TimingExceeded));
    }

    [Fact]
    public void FunctionalRequestsAreNotJudgedAgainstAnEcuCatalog()
    {
        var catalog = Catalog([Did(0xF405)], services: [Service(0x22)]);
        var trace = new TraceBuilder().FunctionalRequest(0x7DF, [0x19, 0x02, 0xFF], (Resp, [0x59, 0x02, 0xFF]));
        Assert.Empty(Check(trace, catalog).Findings);
    }

    [Fact]
    public void VariantResolvedFromIdentificationSelectsTheMatchingCatalog()
    {
        var a = Catalog([Did(0xF405), Did(0xF187, 24)], ecu: "VarA", name: "A",
            matches: [new DiagnosticVariantMatch(0xF187, "PartNo", "AAA")]);
        var b = Catalog([Did(0xF406), Did(0xF187, 24)], ecu: "VarB", name: "B",
            matches: [new DiagnosticVariantMatch(0xF187, "PartNo", "BBB")]);
        var trace = new TraceBuilder()
            .UdsExchange(Req, Resp, [0x22, 0xF1, 0x87], [0x62, 0xF1, 0x87, (byte)'B', (byte)'B', (byte)'B'])
            .UdsExchange(Req, Resp, [0x22, 0xF4, 0x06], [0x62, 0xF4, 0x06, 1, 2])
            .UdsExchange(Req, Resp, [0x22, 0xF4, 0x05], [0x62, 0xF4, 0x05, 1, 2]);
        var report = Check(trace, a, b);
        // Only variant B is active: its DID 0xF406 is fine, DID 0xF405 (variant A) is undefined.
        Assert.Equal(["0xF405"], Of(report, SpecConformanceChecker.UndefinedDid).Select(f => f.Identifier).ToArray());
        Assert.DoesNotContain(report.Findings, f => f.RuleId == SpecConformanceChecker.VariantUnresolved.Id);
        Assert.Equal("VarB", Assert.Single(report.Ecus).Variant);
    }

    [Fact]
    public void UnresolvedVariantKeepsAllCandidatesAndSaysSo()
    {
        var a = Catalog([Did(0xF405), Did(0xF187, 24)], ecu: "VarA", name: "A",
            matches: [new DiagnosticVariantMatch(0xF187, "PartNo", "AAA")]);
        var b = Catalog([Did(0xF406), Did(0xF187, 24)], ecu: "VarB", name: "B",
            matches: [new DiagnosticVariantMatch(0xF187, "PartNo", "BBB")]);
        var trace = new TraceBuilder()
            .UdsExchange(Req, Resp, [0x22, 0xF4, 0x06], [0x62, 0xF4, 0x06, 1, 2])
            .UdsExchange(Req, Resp, [0x22, 0xF4, 0x05], [0x62, 0xF4, 0x05, 1, 2]);
        var report = Check(trace, a, b);
        Assert.Empty(Of(report, SpecConformanceChecker.UndefinedDid));
        var note = Assert.Single(Of(report, SpecConformanceChecker.VariantUnresolved));
        Assert.Contains("unresolved", note.Message);
        Assert.StartsWith("unresolved", Assert.Single(report.Ecus).Variant);
    }

    [Fact]
    public void CatalogsAreAttributedToEcusByConnectionIdentifiers()
    {
        var ecu1 = Catalog([Did(0xF405)], ecu: "ENGINE", name: "E",
            connections: [new DiagnosticConnection("c", Req, Resp, false, "physical", "ENGINE", "e.odx")]);
        var ecu2 = Catalog([Did(0xF406)], ecu: "BRAKE", name: "B",
            connections: [new DiagnosticConnection("c", Req2, Resp2, false, "physical", "BRAKE", "b.odx")]);
        var trace = new TraceBuilder()
            .UdsExchange(Req, Resp, [0x22, 0xF4, 0x05], [0x62, 0xF4, 0x05, 1, 2])
            .UdsExchange(Req2, Resp2, [0x22, 0xF4, 0x06], [0x62, 0xF4, 0x06, 1, 2])
            .UdsExchange(Req2, Resp2, [0x22, 0xF4, 0x05], [0x62, 0xF4, 0x05, 1, 2]);
        var report = Check(trace, ecu1, ecu2);
        var undefined = Assert.Single(Of(report, SpecConformanceChecker.UndefinedDid));
        Assert.Equal("BRAKE", undefined.Ecu);
        Assert.Equal("0xF405", undefined.Identifier);
        Assert.Equal(2, report.Ecus.Count);
    }

    [Fact]
    public void EcuWithoutAnyAttributableCatalogIsListedNotEvaluated()
    {
        var ecu1 = Catalog([Did(0xF405)], ecu: "ENGINE", name: "E",
            connections: [new DiagnosticConnection("c", Req, Resp, false, "physical", "ENGINE", "e.odx")]);
        var trace = new TraceBuilder().UdsExchange(Req2, Resp2, [0x22, 0xF4, 0x06], [0x62, 0xF4, 0x06, 1, 2]);
        var report = Check(trace, ecu1);
        Assert.Empty(report.Findings);
        Assert.Equal(0, report.TransactionsEvaluated);
        Assert.Contains(report.NotEvaluated, n => n.Contains("no loaded catalog"));
    }

    [Fact]
    public void ReportsAreOrderedByTimeAndDeterministic()
    {
        var catalog = Catalog([Did(0xF405)], [Routine(0x0203)]);
        var trace = new TraceBuilder()
            .UdsExchange(Req, Resp, [0x31, 0x01, 0x09, 0x99], [0x71, 0x01, 0x09, 0x99]).Advance(20)
            .UdsExchange(Req, Resp, [0x22, 0xF1, 0x90], [0x62, 0xF1, 0x90, 0x41]);
        var first = Check(trace, catalog);
        var second = Check(trace, catalog);
        Assert.Equal(first.Findings.Select(f => (f.RuleId, f.Identifier, f.Count)),
            second.Findings.Select(f => (f.RuleId, f.Identifier, f.Count)));
        Assert.True(first.Findings.Zip(first.Findings.Skip(1)).All(p => p.First.TimestampNanoseconds <= p.Second.TimestampNanoseconds));
    }

    [Fact]
    public void CsvExportsEscapeAndNeutraliseFormulas()
    {
        var catalog = Catalog([Did(0xF405)], services: [Service(0x22)]);
        var trace = new TraceBuilder().UdsExchange(Req, Resp, [0x19, 0x02, 0xFF], [0x59, 0x02, 0xFF]);
        var report = Check(trace, catalog);
        var csv = report.ToCsv().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.StartsWith("rule,severity,ecu", csv[0]);
        Assert.StartsWith("SPC-001,Warning", csv[1]);
        Assert.StartsWith("ecu,transactions", report.ToSummaryCsv());
        Assert.Equal("'=cmd", SpecConformanceReport.Csv("=cmd"));
        Assert.Equal("\"a,\"\"b\"\"\"", SpecConformanceReport.Csv("a,\"b\""));
    }

    [Fact]
    public void CancellationIsHonoured()
    {
        var catalog = Catalog([Did(0xF405)]);
        var trace = new TraceBuilder().UdsExchange(Req, Resp, [0x22, 0xF4, 0x05], [0x62, 0xF4, 0x05, 1, 2]);
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() =>
            SpecConformanceChecker.Check(Analyze(trace, catalog), [catalog], cts.Token));
    }

    [Fact]
    public void ExistingCheckerFacadeDelegates()
    {
        var catalog = Catalog([Did(0xF405)], services: [Service(0x22)]);
        var trace = new TraceBuilder().UdsExchange(Req, Resp, [0x19, 0x02, 0xFF], [0x59, 0x02, 0xFF]);
        var report = DiagnosticSpecTraceChecker.CheckConformance(Analyze(trace, catalog), [catalog]);
        Assert.Single(report.Findings);
    }

    [Fact]
    public void EmptyInputsAreHarmless()
    {
        var report = SpecConformanceChecker.Check([], []);
        Assert.Empty(report.Findings);
        Assert.Empty(report.Ecus);
        Assert.Equal(0, report.TransactionsAnalyzed);
    }

    [Fact]
    public void RealReaderCatalogsWorkWithTheChecker()
    {
        var catalog = new CddBuilder().Did(0xF405, "Speed", 16, "km/h").Routine(0x0203, "Erase").Load();
        var trace = new TraceBuilder()
            .UdsExchange(Req, Resp, [0x22, 0xF4, 0x05], [0x62, 0xF4, 0x05, 0x00, 0x10])
            .UdsExchange(Req, Resp, [0x22, 0xF4, 0x99], [0x62, 0xF4, 0x99, 0x00, 0x10]);
        var report = Check(trace, catalog);
        Assert.Equal(["0xF499"], Of(report, SpecConformanceChecker.UndefinedDid).Select(f => f.Identifier).ToArray());
    }
}
