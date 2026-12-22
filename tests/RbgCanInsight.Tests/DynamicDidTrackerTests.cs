using RbgCanInsight.Correlation;
using RbgCanInsight.DiagData;
using RbgCanInsight.Diagnostics;
using RbgCanInsight.Domain;
using RbgCanInsight.Tests.Synthetic;
using Xunit;

namespace RbgCanInsight.Tests;

public sealed class DynamicDidTrackerTests
{
    private const uint Tester = 0x7E0;
    private const uint Ecu = 0x7E8;

    private static byte[] DefineById(int dddid, params (int Did, int Pos, int Size)[] sources) =>
        [0x2C, 0x01, (byte)(dddid >> 8), (byte)dddid,
         .. sources.SelectMany(s => new[] { (byte)(s.Did >> 8), (byte)s.Did, (byte)s.Pos, (byte)s.Size })];

    private static byte[] DefineByMemory(int dddid, byte format, params byte[] body) =>
        [0x2C, 0x02, (byte)(dddid >> 8), (byte)dddid, format, .. body];

    private static byte[] Read(params int[] dids) => [0x22, .. dids.SelectMany(d => new[] { (byte)(d >> 8), (byte)d })];

    private static byte[] Ok2C(int sub, int dddid) => [0x6C, (byte)sub, (byte)(dddid >> 8), (byte)dddid];

    private static DynamicDidAnalysis Analyze(TraceBuilder b) =>
        DynamicDidTracker.Analyze(IsoTpReassembler.Reassemble(b.ToFrames()));

    private static TraceBuilder Define(TraceBuilder b, byte[] request, byte[] response, uint tester = Tester, uint ecu = Ecu)
    {
        b.UdsExchange(tester, ecu, request, response);
        return b.Advance(10);
    }

    // ------------------------------------------------------------------------------ define + read round trip

    [Fact]
    public void DefineByIdentifier_ThenRead_SplitsIntoSources()
    {
        var b = new TraceBuilder();
        Define(b, DefineById(0xF300, (0xF40C, 1, 2), (0xF405, 1, 1)), Ok2C(1, 0xF300));
        b.UdsExchange(Tester, Ecu, Read(0xF300), [0x62, 0xF3, 0x00, 0x1A, 0xF8, 0x7D]);
        var analysis = Analyze(b);
        var define = Assert.Single(analysis.Events);
        Assert.Equal(DynamicDidEventKind.DefinedByIdentifier, define.Kind);
        Assert.Equal(2, define.AddedSources);
        var read = Assert.Single(analysis.Reads);
        Assert.True(read.IsComplete);
        Assert.Equal(0xF300, read.Did);
        Assert.Equal(3, read.Definition!.TotalLength);
        Assert.Equal(2, read.Slices.Count);
        Assert.Equal(0xF40C, read.Slices[0].Source.SourceDid);
        Assert.Equal(new byte[] { 0x1A, 0xF8 }, read.Slices[0].Data);
        Assert.Equal(0xF405, read.Slices[1].Source.SourceDid);
        Assert.Equal(new byte[] { 0x7D }, read.Slices[1].Data);
        Assert.Equal(2, read.Slices[1].Offset);
        Assert.Empty(analysis.Issues);
    }

    [Fact]
    public void RepeatedDefineRequests_AppendSources()
    {
        var b = new TraceBuilder();
        Define(b, DefineById(0xF300, (0xF40C, 1, 2)), Ok2C(1, 0xF300));
        Define(b, DefineById(0xF300, (0xF405, 1, 1)), Ok2C(1, 0xF300));
        b.UdsExchange(Tester, Ecu, Read(0xF300), [0x62, 0xF3, 0x00, 1, 2, 3]);
        var read = Assert.Single(Analyze(b).Reads);
        Assert.Equal(2, read.Definition!.Sources.Count);
        Assert.True(read.IsComplete);
    }

    [Fact]
    public void DefineByMemoryAddress_IsDecodedWithAddressFormat()
    {
        var b = new TraceBuilder();
        // 0x24: 2 size bytes, 4 address bytes (here: address 0x20001000, size 4; address 0x20002000, size 2).
        Define(b, DefineByMemory(0xF301, 0x24,
            0x20, 0x00, 0x10, 0x00, 0x00, 0x04,
            0x20, 0x00, 0x20, 0x00, 0x00, 0x02), Ok2C(2, 0xF301));
        b.UdsExchange(Tester, Ecu, Read(0xF301), [0x62, 0xF3, 0x01, 1, 2, 3, 4, 5, 6]);
        var analysis = Analyze(b);
        Assert.Equal(DynamicDidEventKind.DefinedByMemory, Assert.Single(analysis.Events).Kind);
        var read = Assert.Single(analysis.Reads);
        Assert.Equal(DynamicDidSourceKind.ByMemoryAddress, read.Slices[0].Source.Kind);
        Assert.Equal(0x20001000UL, read.Slices[0].Source.Address);
        Assert.Equal(4, read.Slices[0].Data.Length);
        Assert.Equal(0x20002000UL, read.Slices[1].Source.Address);
        Assert.Contains("memory 0x20001000", read.Slices[0].Source.Text);
    }

    // ------------------------------------------------------------------------------ clearing

    [Fact]
    public void ClearSingleDid_RemovesOnlyThatDefinition()
    {
        var b = new TraceBuilder();
        Define(b, DefineById(0xF300, (0xF405, 1, 1)), Ok2C(1, 0xF300));
        Define(b, DefineById(0xF301, (0xF405, 1, 1)), Ok2C(1, 0xF301));
        Define(b, [0x2C, 0x03, 0xF3, 0x00], Ok2C(3, 0xF300));
        b.UdsExchange(Tester, Ecu, Read(0xF300), [0x62, 0xF3, 0x00, 9]);
        b.Advance(10).UdsExchange(Tester, Ecu, Read(0xF301), [0x62, 0xF3, 0x01, 9]);
        var analysis = Analyze(b);
        Assert.Contains(analysis.Events, e => e.Kind == DynamicDidEventKind.Cleared && e.Did == 0xF300);
        Assert.Null(analysis.Reads.Single(r => r.Did == 0xF300).Definition);
        Assert.NotNull(analysis.Reads.Single(r => r.Did == 0xF301).Definition);
    }

    [Fact]
    public void ClearAll_RemovesEveryDefinitionOfTheEcu()
    {
        var b = new TraceBuilder();
        Define(b, DefineById(0xF300, (0xF405, 1, 1)), Ok2C(1, 0xF300));
        Define(b, DefineById(0xF301, (0xF405, 1, 1)), Ok2C(1, 0xF301));
        Define(b, [0x2C, 0x03], [0x6C, 0x03]);
        b.UdsExchange(Tester, Ecu, Read(0xF301), [0x62, 0xF3, 0x01, 9]);
        var analysis = Analyze(b);
        Assert.Contains(analysis.Events, e => e.Kind == DynamicDidEventKind.ClearedAll);
        Assert.Null(Assert.Single(analysis.Reads).Definition);
    }

    [Fact]
    public void NegativeResponse_DoesNotCreateADefinition()
    {
        var b = new TraceBuilder();
        b.UdsNegative(Tester, Ecu, DefineById(0xF300, (0xF405, 1, 1)), 0x31);
        b.Advance(10).UdsExchange(Tester, Ecu, Read(0xF300), [0x62, 0xF3, 0x00, 9]);
        var analysis = Analyze(b);
        Assert.Empty(analysis.Events);
        Assert.Null(Assert.Single(analysis.Reads).Definition);
    }

    // ------------------------------------------------------------------------------ problems are reported

    [Fact]
    public void ReadWithoutObservedDefinition_IsReportedNotDecoded()
    {
        var b = new TraceBuilder().UdsExchange(Tester, Ecu, Read(0xF300), [0x62, 0xF3, 0x00, 1, 2, 3]);
        var analysis = Analyze(b);
        var read = Assert.Single(analysis.Reads);
        Assert.False(read.IsComplete);
        Assert.Empty(read.Slices);
        Assert.Equal(new byte[] { 1, 2, 3 }, read.Data);
        Assert.Contains("without an observed definition", Assert.Single(analysis.Issues));
    }

    [Fact]
    public void ShorterResponseThanDefinition_IsMarkedIncomplete()
    {
        var b = new TraceBuilder();
        Define(b, DefineById(0xF300, (0xF40C, 1, 2), (0xF405, 1, 2)), Ok2C(1, 0xF300));
        b.UdsExchange(Tester, Ecu, Read(0xF300), [0x62, 0xF3, 0x00, 1, 2, 3]);
        var read = Assert.Single(Analyze(b).Reads);
        Assert.False(read.IsComplete);
        Assert.True(read.Slices[1].IsTruncated);
        Assert.Contains("3 data byte", read.Note);
    }

    [Fact]
    public void MalformedPositivelyAnsweredDefinition_IsIgnoredWithAnIssue()
    {
        var b = new TraceBuilder();
        Define(b, [0x2C, 0x01, 0xF3, 0x00, 0xF4, 0x05, 0x01], Ok2C(1, 0xF300)); // 3 bytes, not a 4-byte record
        var analysis = Analyze(b);
        Assert.Empty(analysis.Events);
        Assert.Contains("malformed", Assert.Single(analysis.Issues));
    }

    [Fact]
    public void MismatchedSubFunctionInResponse_IsNotApplied()
    {
        var b = new TraceBuilder();
        Define(b, DefineById(0xF300, (0xF405, 1, 1)), Ok2C(2, 0xF300));
        Assert.Empty(Analyze(b).Events);
    }

    [Fact]
    public void ResponseLongAfterRequest_IsNotPaired()
    {
        var b = new TraceBuilder();
        b.IsoTp(Tester, Ecu, DefineById(0xF300, (0xF405, 1, 1)));
        b.Advance(8000).IsoTp(Ecu, Tester, Ok2C(1, 0xF300));
        Assert.Empty(Analyze(b).Events);
    }

    // ------------------------------------------------------------------------------ isolation

    [Fact]
    public void TwoEcus_HaveIndependentDefinitions()
    {
        var b = new TraceBuilder();
        Define(b, DefineById(0xF300, (0xF40C, 1, 2)), Ok2C(1, 0xF300), 0x7E0, 0x7E8);
        Define(b, DefineById(0xF300, (0xF405, 1, 1)), Ok2C(1, 0xF300), 0x7E1, 0x7E9);
        b.UdsExchange(0x7E0, 0x7E8, Read(0xF300), [0x62, 0xF3, 0x00, 1, 2]);
        b.Advance(10).UdsExchange(0x7E1, 0x7E9, Read(0xF300), [0x62, 0xF3, 0x00, 7]);
        var reads = Analyze(b).Reads;
        Assert.Equal(2, reads.Count);
        Assert.Equal(0xF40C, reads[0].Slices[0].Source.SourceDid);
        Assert.Equal(0xF405, reads[1].Slices[0].Source.SourceDid);
        Assert.True(reads.All(r => r.IsComplete));
    }

    [Fact]
    public void DifferentChannels_DoNotShareDefinitions()
    {
        var b = new TraceBuilder();
        b.OnChannel(0);
        Define(b, DefineById(0xF300, (0xF405, 1, 1)), Ok2C(1, 0xF300));
        b.OnChannel(1).UdsExchange(Tester, Ecu, Read(0xF300), [0x62, 0xF3, 0x00, 9]);
        Assert.Null(Assert.Single(Analyze(b).Reads).Definition);
    }

    // ------------------------------------------------------------------------------ multi-DID reads

    [Fact]
    public void MultiDidRead_OfTwoDynamicDids_UsesDefinitionLengths()
    {
        var b = new TraceBuilder();
        Define(b, DefineById(0xF300, (0xF40C, 1, 2)), Ok2C(1, 0xF300));
        Define(b, DefineById(0xF301, (0xF405, 1, 1)), Ok2C(1, 0xF301));
        b.UdsExchange(Tester, Ecu, Read(0xF300, 0xF301), [0x62, 0xF3, 0x00, 0xAA, 0xBB, 0xF3, 0x01, 0xCC]);
        var reads = Analyze(b).Reads;
        Assert.Equal(2, reads.Count);
        Assert.Equal(new byte[] { 0xAA, 0xBB }, reads[0].Data);
        Assert.Equal(new byte[] { 0xCC }, reads[1].Data);
    }

    [Fact]
    public void MultiDidRead_WithUnknownLengthBeforeDynamicDid_StopsInsteadOfGuessing()
    {
        var b = new TraceBuilder();
        Define(b, DefineById(0xF300, (0xF405, 1, 1)), Ok2C(1, 0xF300));
        b.UdsExchange(Tester, Ecu, Read(0xF190, 0xF300), [0x62, 0xF1, 0x90, 0x41, 0x42, 0xF3, 0x00, 0x09]);
        Assert.Empty(Analyze(b).Reads);
    }

    [Fact]
    public void ReadOfStaticDid_IsNotReportedAsDynamic()
    {
        var b = new TraceBuilder().UdsExchange(Tester, Ecu, Read(0xF190), [0x62, 0xF1, 0x90, 0x41]);
        Assert.Empty(Analyze(b).Reads);
    }

    // ------------------------------------------------------------------------------ 0x2A schedule

    [Fact]
    public void PeriodicSchedule_IsRecordedOnlyWithPositiveResponse()
    {
        var b = new TraceBuilder();
        b.UdsExchange(Tester, Ecu, [0x2A, 0x03, 0x01, 0x02], [0x6A]);
        b.Advance(10).UdsNegative(Tester, Ecu, [0x2A, 0x01, 0x05], 0x31);
        var ev = Assert.Single(Analyze(b).Periodic);
        Assert.Equal("fast", ev.RateText);
        Assert.Equal(new byte[] { 0x01, 0x02 }, ev.PeriodicDidBytes);
        Assert.False(ev.IsStop);
    }

    [Fact]
    public void PeriodicStop_IsRecognised()
    {
        var b = new TraceBuilder();
        b.UdsExchange(Tester, Ecu, [0x2A, 0x04, 0x01], [0x6A]);
        b.Advance(10).UdsExchange(Tester, Ecu, [0x2A, 0x04], [0x6A]);
        var events = Analyze(b).Periodic;
        Assert.All(events, e => Assert.True(e.IsStop));
        Assert.Empty(events[1].PeriodicDidBytes);
    }

    [Theory]
    [InlineData(1, "slow")]
    [InlineData(2, "medium")]
    [InlineData(3, "fast")]
    [InlineData(4, "stop sending")]
    [InlineData(9, "rate 0x09")]
    public void PeriodicRateText(int raw, string text) =>
        Assert.Equal(text, new PeriodicDidEvent(default, (byte)raw, [], 0, 0).RateText);

    // ------------------------------------------------------------------------------ parsers

    [Fact]
    public void ParseSourcesById_RejectsBadInput()
    {
        Assert.Null(DynamicDidTracker.ParseSourcesById([]));
        Assert.Null(DynamicDidTracker.ParseSourcesById([0xF4, 0x05, 0x01]));
        Assert.Null(DynamicDidTracker.ParseSourcesById([0xF4, 0x05, 0x00, 0x01])); // position 0
        Assert.Null(DynamicDidTracker.ParseSourcesById([0xF4, 0x05, 0x01, 0x00])); // size 0
        Assert.Single(DynamicDidTracker.ParseSourcesById([0xF4, 0x05, 0x01, 0x02])!);
    }

    [Fact]
    public void ParseSourcesByMemory_RejectsBadInput()
    {
        Assert.Null(DynamicDidTracker.ParseSourcesByMemory([]));
        Assert.Null(DynamicDidTracker.ParseSourcesByMemory([0x00, 1, 2]));      // no sizes or addresses
        Assert.Null(DynamicDidTracker.ParseSourcesByMemory([0x12, 1, 2]));      // too short for one entry of 3
        Assert.Null(DynamicDidTracker.ParseSourcesByMemory([0x11, 0x10, 0x00])); // size 0
        var ok = DynamicDidTracker.ParseSourcesByMemory([0x12, 0x10, 0x00, 0x04])!;
        Assert.Equal(0x1000UL, Assert.Single(ok).Address);
        Assert.Equal(4, ok[0].Size);
    }

    [Fact]
    public void EmptyAndIncompleteInput_AreHandled()
    {
        var empty = DynamicDidTracker.Analyze([]);
        Assert.Empty(empty.Events);
        Assert.Empty(empty.Reads);
        var frames = new TraceBuilder().UdsExchange(Tester, Ecu, DefineById(0xF300, (0xF40C, 1, 2), (0xF405, 1, 1), (0xF406, 1, 1)),
            Ok2C(1, 0xF300)).ToFrames();
        var truncated = IsoTpReassembler.Reassemble(frames.Take(3).ToList());
        Assert.Empty(DynamicDidTracker.Analyze(truncated).Events);
    }

    // ------------------------------------------------------------------------------ periodic frames

    private static IReadOnlyList<PeriodicDidEvent> Schedule(TraceBuilder b) => Analyze(b).Periodic;

    private static TraceBuilder StartPeriodic(TraceBuilder b, params byte[] pdids)
    {
        b.UdsExchange(Tester, Ecu, [0x2A, 0x03, .. pdids], [0x6A]);
        return b.Advance(10);
    }

    [Fact]
    public void PeriodicFrames_AreFoundOnTheirOwnIdentifier()
    {
        var b = new TraceBuilder();
        StartPeriodic(b, 0x01, 0x02);
        for (var i = 0; i < 6; i++)
        {
            b.Frame(0x5A0, [0x01, (byte)i, 0x11, 0, 0, 0, 0, 0]).Advance(5);
            b.Frame(0x5A0, [0x02, (byte)i, 0x22, 0, 0, 0, 0, 0]).Advance(5);
        }
        var frames = b.ToFrames();
        var found = PeriodicDidFrameFinder.Find(frames, Schedule(b));
        Assert.Equal(12, found.Count);
        Assert.Equal(0xF201, found[0].Did);
        Assert.Equal(0xF202, found[1].Did);
        Assert.Equal(0x5A0u, found[0].Identifier);
        Assert.Equal(0x11, found[0].Data[1]);
        Assert.Equal(Ecu, found[0].Ecu!.Value.ResponseIdentifier);
    }

    [Fact]
    public void FramesBeforeTheScheduleAndAfterStop_AreNotPeriodicData()
    {
        var b = new TraceBuilder();
        for (var i = 0; i < 4; i++) b.Frame(0x5A0, [0x01, 1, 2, 3, 0, 0, 0, 0]).Advance(5);
        StartPeriodic(b, 0x01);
        for (var i = 0; i < 4; i++) b.Frame(0x5A0, [0x01, 1, 2, 3, 0, 0, 0, 0]).Advance(5);
        b.UdsExchange(Tester, Ecu, [0x2A, 0x04], [0x6A]).Advance(10);
        for (var i = 0; i < 4; i++) b.Frame(0x5A0, [0x01, 1, 2, 3, 0, 0, 0, 0]).Advance(5);
        var found = PeriodicDidFrameFinder.Find(b.ToFrames(), Schedule(b));
        Assert.Equal(4, found.Count);
    }

    [Fact]
    public void StopOfOneDid_KeepsTheOthers()
    {
        var b = new TraceBuilder();
        StartPeriodic(b, 0x01, 0x02);
        b.UdsExchange(Tester, Ecu, [0x2A, 0x04, 0x02], [0x6A]).Advance(10);
        for (var i = 0; i < 4; i++)
        {
            b.Frame(0x5A0, [0x01, 1, 2, 3, 0, 0, 0, 0]).Advance(5);
            b.Frame(0x5A1, [0x02, 1, 2, 3, 0, 0, 0, 0]).Advance(5);
        }
        var found = PeriodicDidFrameFinder.Find(b.ToFrames(), Schedule(b));
        Assert.All(found, f => Assert.Equal(0xF201, f.Did));
        Assert.Equal(4, found.Count);
    }

    [Fact]
    public void IdentifierThatMostlyCarriesOtherData_IsRejected()
    {
        var b = new TraceBuilder();
        StartPeriodic(b, 0x01);
        for (var i = 0; i < 10; i++) b.Frame(0x123, [(byte)(i % 2 == 0 ? 0x01 : 0x77), 1, 2, 3, 4, 5, 6, 7]).Advance(5);
        Assert.Empty(PeriodicDidFrameFinder.Find(b.ToFrames(), Schedule(b)));
    }

    [Fact]
    public void FewOccurrences_AreRejected_AndDiagnosticIdsCanBeExcluded()
    {
        var b = new TraceBuilder();
        StartPeriodic(b, 0x01);
        b.Frame(0x5A0, [0x01, 1, 2, 3, 0, 0, 0, 0]).Advance(5);
        b.Frame(0x5A0, [0x01, 1, 2, 3, 0, 0, 0, 0]).Advance(5);
        Assert.Empty(PeriodicDidFrameFinder.Find(b.ToFrames(), Schedule(b)));
        for (var i = 0; i < 4; i++) b.Frame(0x5A0, [0x01, 1, 2, 3, 0, 0, 0, 0]).Advance(5);
        var excluded = new HashSet<(int, uint)> { (0, 0x5A0u) };
        Assert.Empty(PeriodicDidFrameFinder.Find(b.ToFrames(), Schedule(b), excluded));
        Assert.Equal(6, PeriodicDidFrameFinder.Find(b.ToFrames(), Schedule(b)).Count);
    }

    [Fact]
    public void NoSchedule_NoFrames()
    {
        var b = new TraceBuilder().Periodic(0x5A0, [0x01, 1, 2, 3, 0, 0, 0, 0], 10, 5);
        Assert.Empty(PeriodicDidFrameFinder.Find(b.ToFrames(), []));
        Assert.Empty(PeriodicDidFrameFinder.Find([], [new PeriodicDidEvent(default, 3, [1], 0, 0)]));
    }

    [Fact]
    public void PeriodicFrames_OnAnotherChannel_AreIgnored()
    {
        var b = new TraceBuilder();
        StartPeriodic(b, 0x01);
        b.OnChannel(1);
        for (var i = 0; i < 5; i++) b.Frame(0x5A0, [0x01, 1, 2, 3, 0, 0, 0, 0]).Advance(5);
        Assert.Empty(PeriodicDidFrameFinder.Find(b.ToFrames(), Schedule(b)));
    }

    // ------------------------------------------------------------------------------ frame interpreter

    [Fact]
    public void Interpreter_DescribesDynamicDefinitionRequests()
    {
        var text = UdsFrameInterpreter.Describe(
            [0x08, 0x2C, 0x01, 0xF3, 0x00, 0xF4, 0x05, 0x01, 0x01], Tester, false);
        // 8 data bytes need a first frame; a single frame carries up to 7: use the FF form.
        Assert.Null(text);
        var ff = UdsFrameInterpreter.Describe(
            [0x10, 0x08, 0x2C, 0x01, 0xF3, 0x00, 0xF4, 0x05], Tester, false)!;
        Assert.Contains("DynamicallyDefineDataIdentifier", ff);
        Assert.Contains("define by identifier", ff);
        Assert.Contains("0xF300", ff);
    }

    [Theory]
    [InlineData(new byte[] { 0x04, 0x2C, 0x02, 0xF3, 0x01 }, "define by memory address")]
    [InlineData(new byte[] { 0x04, 0x2C, 0x03, 0xF3, 0x00 }, "clear DID 0xF300")]
    [InlineData(new byte[] { 0x02, 0x2C, 0x03 }, "clear all dynamic DIDs")]
    [InlineData(new byte[] { 0x04, 0x6C, 0x01, 0xF3, 0x00 }, "UDS Resp")]
    public void Interpreter_DescribesDynamicDefinitionVariants(byte[] payload, string expected) =>
        Assert.Contains(expected, UdsFrameInterpreter.Describe(payload, Tester, false));

    [Fact]
    public void Interpreter_DoesNotMisreadSubFunctionAsDidForDynamicDefinition()
    {
        var text = UdsFrameInterpreter.Describe([0x04, 0x2C, 0x01, 0xF3, 0x00], Tester, false)!;
        Assert.DoesNotContain("0x0 1F3", text);
        Assert.DoesNotContain("DID 0x01F3", text);
    }

    [Fact]
    public void Interpreter_DescribesPeriodicRequests()
    {
        var text = UdsFrameInterpreter.Describe([0x04, 0x2A, 0x03, 0x01, 0x02], Tester, false)!;
        Assert.Contains("ReadDataByPeriodicIdentifier", text);
        Assert.Contains("fast", text);
        Assert.Contains("0xF201, 0xF202", text);
        Assert.Contains("stop sending", UdsFrameInterpreter.Describe([0x02, 0x2A, 0x04], Tester, false)!);
    }

    [Fact]
    public void Interpreter_RecognisesPeriodicDataFrames()
    {
        var active = new HashSet<byte> { 0x01 };
        var text = UdsFrameInterpreter.DescribePeriodicFrame([0x01, 0x11, 0x22], active)!;
        Assert.Contains("periodic DID 0xF201", text);
        Assert.Contains("11 22", text);
        Assert.Null(UdsFrameInterpreter.DescribePeriodicFrame([0x02, 0x11, 0x22], active));
        Assert.Null(UdsFrameInterpreter.DescribePeriodicFrame([0x01], active));
        Assert.Null(UdsFrameInterpreter.DescribePeriodicFrame([], active));
        Assert.Contains("(Engine)", UdsFrameInterpreter.DescribePeriodicFrame([0x01, 5], active,
            did => did == 0xF201 ? "Engine" : null)!);
    }

    [Fact]
    public void Interpreter_NamesRangeDids()
    {
        var text = UdsFrameInterpreter.Describe([0x03, 0x22, 0xF3, 0x00], Tester, false)!;
        Assert.Contains("DynamicallyDefinedDataIdentifier", text);
        Assert.Contains("ObdPid 0x0C", UdsFrameInterpreter.Describe([0x03, 0x22, 0xF4, 0x0C], Tester, false)!);
    }

    // ------------------------------------------------------------------------------ extractor

    private static DidParameter Scalar(int did, string type, int bits, double factor = 1) =>
        new(did, "N" + did.ToString("X"), "D", "", "", null, null, factor, 0, type, bits, "ECM", "synthetic.odx");

    [Fact]
    public void ExtractDynamic_AttributesSlicesToTheirSourceDids()
    {
        var b = new TraceBuilder();
        Define(b, DefineById(0xF300, (0xF40C, 1, 2), (0xF405, 1, 1)), Ok2C(1, 0xF300));
        b.UdsExchange(Tester, Ecu, Read(0xF300), [0x62, 0xF3, 0x00, 0x1A, 0xF8, 0x7D]);
        b.Advance(10).UdsExchange(Tester, Ecu, Read(0xF300), [0x62, 0xF3, 0x00, 0x1B, 0x00, 0x7E]);
        var values = IsoTpDidExtractor.ExtractDynamic(b.ToFrames(),
            [Scalar(0xF40C, "A_UINT16", 16, 0.25), Scalar(0xF405, "A_UINT8", 8)]);
        Assert.Equal(4, values.Count);
        var rpm = values.Where(v => v.Did == 0xF40C).Select(v => v.Value).ToArray();
        Assert.Equal([0x1AF8 * 0.25, 0x1B00 * 0.25], rpm);
        Assert.Equal([0x7D, 0x7E], values.Where(v => v.Did == 0xF405).Select(v => v.Value).ToArray());
    }

    [Fact]
    public void ExtractDynamic_SkipsSlicesThatAreOnlyPartOfASourceDid()
    {
        var b = new TraceBuilder();
        Define(b, DefineById(0xF300, (0xF40C, 2, 1)), Ok2C(1, 0xF300)); // second byte only
        b.UdsExchange(Tester, Ecu, Read(0xF300), [0x62, 0xF3, 0x00, 0x1A]);
        Assert.Empty(IsoTpDidExtractor.ExtractDynamic(b.ToFrames(), [Scalar(0xF40C, "A_UINT8", 8)]));
    }

    [Fact]
    public void ExtractDynamic_IgnoresUnknownSourcesAndMemorySlices()
    {
        var b = new TraceBuilder();
        Define(b, DefineById(0xF300, (0xF999, 1, 1)), Ok2C(1, 0xF300));
        Define(b, DefineByMemory(0xF301, 0x12, 0x10, 0x00, 0x01), Ok2C(2, 0xF301));
        b.UdsExchange(Tester, Ecu, Read(0xF300), [0x62, 0xF3, 0x00, 9]);
        b.Advance(10).UdsExchange(Tester, Ecu, Read(0xF301), [0x62, 0xF3, 0x01, 9]);
        Assert.Empty(IsoTpDidExtractor.ExtractDynamic(b.ToFrames(), [Scalar(0xF405, "A_UINT8", 8)]));
    }

    [Fact]
    public void ExtractDynamic_EmptyInputsAndMultipleRecordingsFailClosed()
    {
        Assert.Empty(IsoTpDidExtractor.ExtractDynamic([], [Scalar(0xF405, "A_UINT8", 8)]));
        var b = new TraceBuilder();
        Define(b, DefineById(0xF300, (0xF405, 1, 1)), Ok2C(1, 0xF300));
        b.UdsExchange(Tester, Ecu, Read(0xF300), [0x62, 0xF3, 0x00, 9]);
        var frames = b.ToFrames();
        Assert.NotEmpty(IsoTpDidExtractor.ExtractDynamic(frames, [Scalar(0xF405, "A_UINT8", 8)]));
        Assert.Empty(IsoTpDidExtractor.ExtractDynamic(frames, [Scalar(0xF405, "A_UINT8", 8)], i => i < 4 ? 0 : 1));
        Assert.Empty(IsoTpDidExtractor.ExtractDynamic(frames, []));
    }

    [Fact]
    public void ConcurrentRequestsToTwoEcus_AreNotCrossPaired()
    {
        // Requests to 0x7E0 and 0x7E1 are both open when 0x7E8 answers the first one: it must not
        // be paired with the later request to the other ECU.
        var t = new TraceBuilder().At(1);
        t.Frame(0x7E0, [0x04, 0x2C, 0x03, 0xF3, 0x00, 0, 0, 0]).Advance(1);
        t.Frame(0x7E1, [0x04, 0x2C, 0x03, 0xF3, 0x01, 0, 0, 0]).Advance(1);
        t.Frame(0x7E8, [0x04, 0x6C, 0x03, 0xF3, 0x00, 0, 0, 0]).Advance(1);
        t.Frame(0x7E9, [0x04, 0x6C, 0x03, 0xF3, 0x01, 0, 0, 0]).Advance(1);
        var analysis = Analyze(t);
        Assert.Equal(2, analysis.Events.Count);
        Assert.Contains(analysis.Events, e => e.Ecu.ResponseIdentifier == 0x7E8 && e.Did == 0xF300);
        Assert.Contains(analysis.Events, e => e.Ecu.ResponseIdentifier == 0x7E9 && e.Did == 0xF301);
    }
}
