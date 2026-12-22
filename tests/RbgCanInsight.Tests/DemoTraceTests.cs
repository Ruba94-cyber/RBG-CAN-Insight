using RbgCanInsight.Analysis;
using RbgCanInsight.Correlation;
using RbgCanInsight.Dbc;
using RbgCanInsight.Diagnostics;
using RbgCanInsight.Domain;
using RbgCanInsight.TraceIO;
using RbgCanInsight.TraceIO.Demo;
using Xunit;

namespace RbgCanInsight.Tests;

public sealed class DemoTraceTests
{
    private static string Normalize(string text) => text.Replace("\r\n", "\n");

    private static string DemoFile(string name) => Path.Combine(AppContext.BaseDirectory, "Demo", name);

    private static DbcDatabase Dbc() =>
        new DbcParser().Parse("demo", new StringReader(DemoTraceFactory.CreateDbcText()));

    [Fact]
    public void Frames_AreNonEmptyAndTimeSorted()
    {
        var frames = DemoTraceFactory.CreateFrames();
        Assert.True(frames.Count > 4_000);
        for (var i = 1; i < frames.Count; i++)
            Assert.True(frames[i].TimestampNanoseconds >= frames[i - 1].TimestampNanoseconds);
    }

    [Fact]
    public void Frames_AreDeterministic()
    {
        Assert.Equal(DemoTraceFactory.CreateAscText(), DemoTraceFactory.CreateAscText());
        Assert.Equal(DemoTraceFactory.CreateFrames().Count, DemoTraceFactory.CreateFrames().Count);
    }

    [Fact]
    public void CommittedFiles_MatchTheFactory()
    {
        Assert.Equal(Normalize(DemoTraceFactory.CreateAscText()), Normalize(File.ReadAllText(DemoFile("demo.asc"))));
        Assert.Equal(Normalize(DemoTraceFactory.CreateDbcText()), Normalize(File.ReadAllText(DemoFile("demo.dbc"))));
        Assert.Equal(Normalize(DemoTraceFactory.CreateCddText()), Normalize(File.ReadAllText(DemoFile("demo.cdd"))));
    }

    [Fact]
    public void DemoCdd_LoadsAndNamesTheDemoUdsTraffic()
    {
        var catalog = DemoCatalog();
        var interpreter = new CatalogUdsInterpreter([catalog]);
        Assert.Equal("VehicleIdentificationNumber", interpreter.DidName(0xF190).Text);
        Assert.Equal(CatalogSources.Cdd, interpreter.DidName(0xF190).Source);
        Assert.Equal("ActiveDiagnosticSession", interpreter.DidName(0xF186).Text);
        Assert.Equal("CheckProgrammingPreconditions", interpreter.RoutineName(0xFF00).Text);
        Assert.Contains("Throttle position sensor", interpreter.DtcText(0x012300).Text);
        Assert.Equal("ExtendedDiagnosticSession", interpreter.SessionName(0x03).Text);
        Assert.Equal(CatalogSources.Cdd, interpreter.SessionName(0x03).Source);
        Assert.Contains("SecurityLevel1", interpreter.SecurityLevelName(0x01).Text);
        Assert.Equal("HardReset", interpreter.ServiceName(0x11, 0x01).Text);
    }

    internal static RbgCanInsight.DiagData.DidCatalog DemoCatalog() => RbgCanInsight.DiagData.DidCatalog.Load(DemoFile("demo.cdd"));

    [Fact]
    public void Files_AreAsciiOnly()
    {
        foreach (var text in new[] { DemoTraceFactory.CreateAscText(), DemoTraceFactory.CreateDbcText(), DemoTraceFactory.CreateCddText() })
            Assert.All(text, c => Assert.True(c < 128, "Demo text must be plain ASCII"));
    }

    [Fact]
    public async Task AscImport_HasNoRejectedRecordsAndMatchesFactoryFrames()
    {
        var result = await TraceImporter.ReadAllAsync(DemoFile("demo.asc"));
        Assert.Equal(0, result.Health.RejectedRecords);
        Assert.True(result.Health.Completed);

        var expected = DemoTraceFactory.CreateFrames();
        Assert.Equal(expected.Count, result.CanFrames.Count);
        for (var i = 0; i < expected.Count; i++)
        {
            var a = expected[i];
            var b = result.CanFrames[i];
            Assert.Equal(a.Identifier, b.Identifier);
            Assert.Equal(a.TimestampNanoseconds, b.TimestampNanoseconds);
            Assert.Equal(a.Flags, b.Flags);
            Assert.Equal(a.GetPayload(), b.GetPayload());
        }
    }

    [Fact]
    public void Dbc_HasExpectedMessagesAndSignals()
    {
        var db = Dbc();
        Assert.Equal(3, db.Messages.Count);
        Assert.Equal(8, db.Messages.Values.Sum(m => m.Signals.Count));
        Assert.Equal("Running", db.Messages[256u].Signals.Single(s => s.Name == "EngineState").GetValueDescription(2));
        Assert.Equal("degC", db.Messages[768u].Signals.Single(s => s.Name == "CoolantTemp").Unit);
    }

    [Fact]
    public void Dbc_DecodesExpectedValues()
    {
        var decoder = new DbcDecoder(Dbc());
        var frames = DemoTraceFactory.CreateFrames();

        // At 3 s the engine is Running and the car is in first gear.
        var engine = frames.First(f => f.Identifier == 0x100 && f.TimestampNanoseconds >= 3_000_000_000L);
        var engineValues = decoder.Decode(engine);
        Assert.Equal(2, engineValues.Single(v => v.Signal == "EngineState").PhysicalValue);
        Assert.InRange(engineValues.Single(v => v.Signal == "EngineSpeed").PhysicalValue, 800, 3_200);

        var vehicle = frames.First(f => f.Identifier == 0x200 && f.TimestampNanoseconds >= 3_000_000_000L);
        Assert.Equal(1, decoder.Decode(vehicle).Single(v => v.Signal == "Gear").PhysicalValue);

        var body = frames.First(f => f.Identifier == 0x300 && f.TimestampNanoseconds >= 10_000_000_000L);
        Assert.Equal(50, decoder.Decode(body).Single(v => v.Signal == "CoolantTemp").PhysicalValue);
    }

    [Fact]
    public void GearChanges_AreVisibleAsDistinctPayloads()
    {
        var gears = DemoTraceFactory.CreateFrames().Where(f => f.Identifier == 0x200)
            .Select(f => f.GetPayload()[2]).Distinct().ToArray();
        Assert.True(gears.Length >= 4, "the demo should shift through several gears (ghost-row material)");
    }

    [Fact]
    public void ContainsErrorFramesAndATimingGap()
    {
        var frames = DemoTraceFactory.CreateFrames();
        Assert.Equal(3, frames.Count(f => f.IsError));
        var gap = 0L;
        for (var i = 1; i < frames.Count; i++)
            gap = Math.Max(gap, frames[i].TimestampNanoseconds - frames[i - 1].TimestampNanoseconds);
        Assert.True(gap > PlotEventBuilder.DefaultGapThresholdNanoseconds);
    }

    private static IReadOnlyList<DiagnosticConversation> Conversations(out IReadOnlyList<CanFrame> frames)
    {
        frames = DemoTraceFactory.CreateFrames();
        return DiagnosticConversationBuilder.Build(frames, UdsTransactionAnalyzer.Analyze(frames));
    }

    [Fact]
    public void UdsTransactions_IncludeNegativeAndMultiFrameResponses()
    {
        var transactions = UdsTransactionAnalyzer.Analyze(DemoTraceFactory.CreateFrames());
        Assert.True(transactions.Count >= 6);
        Assert.Contains(transactions, t => t.Outcome == DiagnosticOutcome.Negative);
        Assert.Equal(2, transactions.Count(t => t.Outcome == DiagnosticOutcome.Negative));
    }

    [Fact]
    public void ConversationBuilder_FindsExpectedConversations()
    {
        var conversations = Conversations(out _);
        Assert.Contains(conversations, c => c.Protocol == RecognitionProtocol.J1939Dm && c.HasDtc);
        Assert.Contains(conversations, c => c.HasDtc && c.Service.Contains("ReadDTC", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(conversations, c => c.NegativeResponseCode == 0x31);
        Assert.Contains(conversations, c => c.NegativeResponseCode == 0x37);
        Assert.Contains(conversations, c => c.Subject.Contains("0xF190", StringComparison.Ordinal) && c.OutcomeKind == ConversationOutcomeKind.Ok);
    }

    [Fact]
    public void PlotEvents_CoverEveryEventKindTheDemoPromises()
    {
        var conversations = Conversations(out var frames);
        var kinds = PlotEventBuilder.Build(frames, conversations).Select(e => e.Kind).Distinct().ToHashSet();
        Assert.Contains(PlotEventKind.ErrorFrame, kinds);
        Assert.Contains(PlotEventKind.Gap, kinds);
        Assert.Contains(PlotEventKind.Nrc, kinds);
        Assert.Contains(PlotEventKind.Dtc, kinds);
        Assert.Contains(PlotEventKind.UdsRequest, kinds);
    }

    [Fact]
    public void DemoLocator_FindsFilesNextToTheApplication()
    {
        var files = DemoLocator.Find(AppContext.BaseDirectory);
        Assert.NotNull(files);
        Assert.True(File.Exists(files!.TracePath));
        Assert.True(File.Exists(files.DbcPath));
    }

    [Fact]
    public void DemoLocator_ReturnsNullWhenMissing()
    {
        var empty = Path.Combine(Path.GetTempPath(), "rbg-demo-missing-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(empty);
        try
        {
            Assert.Null(DemoLocator.Find(empty));
            Assert.False(string.IsNullOrWhiteSpace(DemoLocator.MissingMessage));
        }
        finally { Directory.Delete(empty, true); }
    }

    [Fact]
    public void DemoLocator_FindsPortableRuntimeFolder()
    {
        var root = Path.Combine(Path.GetTempPath(), "rbg-demo-portable-" + Guid.NewGuid().ToString("N"));
        var folder = Path.Combine(root, "runtime", "Demo");
        Directory.CreateDirectory(folder);
        try
        {
            File.WriteAllText(Path.Combine(folder, "demo.asc"), "x");
            File.WriteAllText(Path.Combine(folder, "demo.dbc"), "x");
            Assert.Equal(Path.Combine(folder, "demo.asc"), DemoLocator.Find(root)?.TracePath);
        }
        finally { Directory.Delete(root, true); }
    }
}
