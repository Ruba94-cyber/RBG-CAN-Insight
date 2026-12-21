using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Xml;
using RbgCanInsight.Analysis.Batch;
using RbgCanInsight.Analysis.Buses;
using RbgCanInsight.Analysis.Projects;
using RbgCanInsight.Analysis.Xcp.A2l;
using RbgCanInsight.Dbc;
using RbgCanInsight.DiagData;
using RbgCanInsight.Domain;
using RbgCanInsight.TraceIO;
using Xunit;
using Xunit.Abstractions;

namespace RbgCanInsight.Tests.R4.A;

/// <summary>
/// R4-02: seeded mutation fuzzing for the readers that ParserFuzzTests does not cover (ARXML, A2L, LDF, Vector
/// configuration import, DTC tables (csv and xlsx), catalog editor, trace sidecar JSON, batch script JSON, mapping store).
/// Same rule as ParserFuzzTests: success or a documented "bad input" exception; anything else, a hang above
/// 5 s or more than 300 MB allocated for one small input is a defect. Seeds are synthetic; iterations are kept low so the
/// whole class adds only a few seconds to the default run.
/// </summary>
public sealed class ParserFuzz2Tests : IDisposable
{
    private const int Iterations = 300;
    private static readonly TimeSpan ParseTimeout = TimeSpan.FromSeconds(5);
    private const long MaxAllocatedBytes = 300L * 1024 * 1024;

    private readonly ITestOutputHelper _output;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "rbg-fuzz2-" + Guid.NewGuid().ToString("N"));

    public ParserFuzz2Tests(ITestOutputHelper output)
    {
        _output = output;
        Directory.CreateDirectory(_dir);
    }

    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private sealed record Seed(string Extension, byte[] Data, string Kind);

    private static byte[] Utf8(string s) => new UTF8Encoding(false).GetBytes(s);

    private static bool IsAllowed(Exception ex) => ex is
        InvalidDataException or FormatException or NotSupportedException or ArgumentException
        or XmlException or IOException or OperationCanceledException or ProjectFormatException
        or DbcParseException or A2lFormatException or BatchScriptException or JsonException;

    private void RunFuzz(string parser, int seedBase, IReadOnlyList<Seed> seeds, Func<string, CancellationToken, Task> run, int iterations = Iterations)
    {
        var failures = new ConcurrentDictionary<string, string>();
        var sw = Stopwatch.StartNew();
        Parallel.For(0, iterations, new ParallelOptions { MaxDegreeOfParallelism = Math.Min(Environment.ProcessorCount, 8) }, i =>
        {
            var rng = new Random(unchecked(seedBase * 100_003 + i));
            var seed = seeds[rng.Next(seeds.Count)];
            var input = ParserFuzzTests.Mutate(seed.Data, rng, seed.Kind);
            // One folder per iteration: some importers (e.g. Vector configuration) read sibling files in the
            // same directory, so a shared folder lets parallel iterations open each other's files.
            var iterDir = Path.Combine(_dir, $"{parser}-{i}");
            Directory.CreateDirectory(iterDir);
            var path = Path.Combine(iterDir, $"{parser}-{i}{seed.Extension}");
            File.WriteAllBytes(path, input);
            var allocBefore = GC.GetTotalAllocatedBytes(false);
            using var cts = new CancellationTokenSource(ParseTimeout);
            var task = Task.Run(() => run(path, cts.Token));
            Exception? error = null;
            var finished = false;
            try { finished = task.Wait(ParseTimeout + TimeSpan.FromSeconds(2)); }
            catch (AggregateException ae) { finished = true; error = ae.InnerException; }

            string? key = null;
            if (!finished) key = "HANG (> 5 s)";
            else if (error is OperationCanceledException && cts.IsCancellationRequested) key = "HANG (cancelled by timeout)";
            else if (error is not null && !IsAllowed(error))
                key = error.GetType().Name + " @ " + (error.StackTrace ?? "").Split('\n').FirstOrDefault(l => l.Contains("RbgCanInsight", StringComparison.Ordinal) && !l.Contains("ParserFuzz2", StringComparison.Ordinal))?.Trim();
            if (key is null && GC.GetTotalAllocatedBytes(false) - allocBefore > MaxAllocatedBytes)
            {
                // Process-wide counter: confirm with two re-runs and keep the minimum.
                var allocated = GC.GetTotalAllocatedBytes(false) - allocBefore;
                for (var retry = 0; retry < 2 && allocated > MaxAllocatedBytes; retry++)
                {
                    var before = GC.GetTotalAllocatedBytes(false);
                    try { Task.Run(() => run(path, CancellationToken.None)).Wait(ParseTimeout); } catch (AggregateException) { }
                    allocated = Math.Min(allocated, GC.GetTotalAllocatedBytes(false) - before);
                }
                if (allocated > MaxAllocatedBytes) key = "RUNAWAY ALLOCATION";
            }
            if (key is not null) failures.TryAdd(parser + ": " + key, error?.Message ?? "");
            if (finished)
                Directory.Delete(iterDir, recursive: true);
        });
        _output.WriteLine($"{parser}: {iterations} iterations in {sw.ElapsedMilliseconds} ms, {failures.Count} failure class(es)");
        Assert.True(failures.IsEmpty, "Fuzz failures:\n" + string.Join("\n", failures.Select(f => $"  {f.Key} - {f.Value}")));
    }

    // ------------------------------------------------------------------ seeds

    private const string ArxmlSeed = """
        <AUTOSAR><AR-PACKAGES><AR-PACKAGE><SHORT-NAME>Demo</SHORT-NAME><ELEMENTS>
          <I-SIGNAL><SHORT-NAME>Speed</SHORT-NAME><LENGTH>16</LENGTH>
            <NETWORK-REPRESENTATION-PROPS><SW-DATA-DEF-PROPS-VARIANTS><SW-DATA-DEF-PROPS-CONDITIONAL>
              <COMPU-METHOD-REF DEST="COMPU-METHOD">/Demo/SpeedCompu</COMPU-METHOD-REF>
              <UNIT-REF DEST="UNIT">/Demo/Kph</UNIT-REF>
            </SW-DATA-DEF-PROPS-CONDITIONAL></SW-DATA-DEF-PROPS-VARIANTS></NETWORK-REPRESENTATION-PROPS></I-SIGNAL>
          <UNIT><SHORT-NAME>Kph</SHORT-NAME><DISPLAY-NAME>km/h</DISPLAY-NAME></UNIT>
          <COMPU-METHOD><SHORT-NAME>SpeedCompu</SHORT-NAME><COMPU-INTERNAL-TO-PHYS><COMPU-SCALES><COMPU-SCALE>
            <COMPU-RATIONAL-COEFFS><COMPU-NUMERATOR><V>0</V><V>0.01</V></COMPU-NUMERATOR><COMPU-DENOMINATOR><V>1</V></COMPU-DENOMINATOR></COMPU-RATIONAL-COEFFS>
          </COMPU-SCALE></COMPU-SCALES></COMPU-INTERNAL-TO-PHYS></COMPU-METHOD>
          <I-SIGNAL-I-PDU><SHORT-NAME>Pdu</SHORT-NAME><I-SIGNAL-TO-PDU-MAPPINGS><I-SIGNAL-TO-I-PDU-MAPPING>
            <SHORT-NAME>Map</SHORT-NAME><START-POSITION>0</START-POSITION><I-SIGNAL-REF DEST="I-SIGNAL">/Demo/Speed</I-SIGNAL-REF>
          </I-SIGNAL-TO-I-PDU-MAPPING></I-SIGNAL-TO-PDU-MAPPINGS></I-SIGNAL-I-PDU>
          <CAN-FRAME><SHORT-NAME>Frame</SHORT-NAME><FRAME-LENGTH>8</FRAME-LENGTH><PDU-TO-FRAME-MAPPINGS><PDU-TO-FRAME-MAPPING>
            <PDU-REF DEST="I-SIGNAL-I-PDU">/Demo/Pdu</PDU-REF></PDU-TO-FRAME-MAPPING></PDU-TO-FRAME-MAPPINGS></CAN-FRAME>
          <CAN-FRAME-TRIGGERING><SHORT-NAME>Trig</SHORT-NAME><IDENTIFIER>291</IDENTIFIER><FRAME-REF DEST="CAN-FRAME">/Demo/Frame</FRAME-REF></CAN-FRAME-TRIGGERING>
        </ELEMENTS></AR-PACKAGE></AR-PACKAGES></AUTOSAR>
        """;

    private const string A2lSeed = """
        ASAP2_VERSION 1 71
        /begin PROJECT P ""
          /begin MODULE M ""
            /begin MOD_COMMON "" BYTE_ORDER MSB_LAST ALIGNMENT_BYTE 1 /end MOD_COMMON
            /begin IF_DATA XCPplus
              /begin XCP_ON_CAN 0x0101
                CAN_ID_BROADCAST 0x7DF CAN_ID_MASTER 0x7E0 CAN_ID_SLAVE 0x7E1 BAUDRATE 500000
              /end XCP_ON_CAN
            /end IF_DATA
            /begin COMPU_METHOD CM_Rpm "quarter rpm" LINEAR "%6.1" "rpm" COEFFS_LINEAR 0.25 0 /end COMPU_METHOD
            /begin COMPU_METHOD CM_State "state" TAB_VERB "%2.0" "" COMPU_TAB_REF VT_State /end COMPU_METHOD
            /begin COMPU_VTAB VT_State "states" TAB_VERB 2 0 "Off" 1 "On" DEFAULT_VALUE "Unknown" /end COMPU_VTAB
            /begin MEASUREMENT EngineSpeed "engine speed" UWORD CM_Rpm 1 0.5 0 16383 ECU_ADDRESS 0x1000 PHYS_UNIT "rpm" /end MEASUREMENT
            /begin MEASUREMENT RelayState "relay" UBYTE CM_State 1 1 0 1 ECU_ADDRESS 0x1003 /end MEASUREMENT
            /begin CHARACTERISTIC Gain "gain" VALUE 0x2000 RL_F32 0 NO_COMPU_METHOD -10 10 /end CHARACTERISTIC
          /end MODULE
        /end PROJECT
        """;

    private const string LdfSeed = """
        LIN_description_file;
        LIN_protocol_version = "2.1";
        LIN_speed = 19.2 kbps;
        Nodes { Master: ECU, 5 ms, 0.1 ms; Slaves: Door, Seat; }
        Signals { Speed: 8, 0, Door, ECU; Mode: 2, 0, Door, ECU; Temp: 8, 0, Seat, ECU; }
        Frames { DoorStatus: 0x10, Door, 2 { Speed, 0; Mode, 8; } SeatStatus: 17, Seat, 1 { Temp, 0; } }
        Event_triggered_frames { Ev: Tbl, 0x20, DoorStatus; }
        Signal_encoding_types { SpeedEnc { physical_value, 0, 250, 0.5, 0, "km/h"; } ModeEnc { logical_value, 0, "off"; logical_value, 1, "on"; } }
        Signal_representation { SpeedEnc: Speed; ModeEnc: Mode; }
        """;

    private const string XvpSeed = """
        <Panel><Object ControlName="Gauge1" Type="Vector.Gauge, X"><Property Name="Symbol" Value="CAN;1;db;Msg;Sig" /></Object></Panel>
        """;

    private const string SysVarSeed = """
        <systemvariables><namespace name="Ns"><variable name="Speed" type="int" anlyzLocal="2" /><namespace name="Inner"><variable name="Flag" type="int" /></namespace></namespace></systemvariables>
        """;

    private const string SnapshotSeed = """
        {"OfflineSources":[{"Path":"a.asc"}],"Databases":[{"Path":"a.dbc","Channel":1}],"DiagnosticDescriptions":[{"Path":"a.cdd"}]}
        """;

    private const string CsvSeed = "DTC;ECU;Name;Text;Description\n123456;ECM;PressureFault;Low pressure;\"Below threshold; at idle\"\n123457;BCM;DoorFault;Door open;x\n";

    private static byte[] DtcXlsxSeed()
    {
        var path = Path.Combine(Path.GetTempPath(), "rbg-fuzz2-seed-" + Guid.NewGuid().ToString("N") + ".xlsx");
        try
        {
            StructuredWorkbookExport.Write(path, [new ExportSheet("DTC", ["DTC", "ECU", "Name", "Text"],
                [new string[] { "123456", "ECM", "PressureFault", "Low pressure" }, new string[] { "123457", "BCM", "DoorFault", "Door open" }])]);
            return File.ReadAllBytes(path);
        }
        finally { File.Delete(path); }
    }

    private const string CddSeed = """
        <?xml version="1.0" encoding="utf-8"?>
        <!DOCTYPE CANDELA SYSTEM "https://invalid.example/candela.dtd">
        <CANDELA><ECU qual="DemoEcu"><DIAGCLASS>
          <SERVICE><NAME><TUV xml:lang="en-US">Coolant</TUV></NAME><DESC><TUV xml:lang="en-US">Old</TUV></DESC><SEMANTIC>CURRENTDATA</SEMANTIC></SERVICE>
          <STATICVALUE v="62469" />
        </DIAGCLASS></ECU></CANDELA>
        """;

    private const string OdxSeed = """
        <ODX><DIAG-LAYER-CONTAINER><SHORT-NAME>ECM</SHORT-NAME></DIAG-LAYER-CONTAINER><ECU-VARIANT><SHORT-NAME>ECM</SHORT-NAME></ECU-VARIANT>
          <REQUEST ID="REQ_A"><PARAM SEMANTIC="SERVICE-ID"><CODED-VALUE>34</CODED-VALUE><DIAG-CODED-TYPE><BIT-LENGTH>8</BIT-LENGTH></DIAG-CODED-TYPE></PARAM>
            <PARAM SEMANTIC="ID"><CODED-VALUE>62469</CODED-VALUE><DIAG-CODED-TYPE><BIT-LENGTH>16</BIT-LENGTH></DIAG-CODED-TYPE></PARAM></REQUEST>
          <DIAG-SERVICE><SHORT-NAME>Read_Temp</SHORT-NAME><LONG-NAME>Engine coolant</LONG-NAME><DESC><p>Old</p></DESC><REQUEST-REF ID-REF="REQ_A" /></DIAG-SERVICE>
        </ODX>
        """;

    private const string BatchSeed = """
        {"name":"demo","stopOnError":true,"vars":{"in":"a.asc","n":3},"steps":[
          {"name":"info","command":"info","args":["${in}"]},
          {"command":"conversations","args":["${in}","--format","csv"],"continueOnError":true,"parallel":true}]}
        """;

    private static byte[] MappingSeed()
    {
        var doc = new MappingDocument("demo", new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero),
        [
            new DidSignalMapping(0xF190, "VIN", "ECM", "db", "Msg", "Sig", 0.8, "reason", MappingStatus.Suggested, "n", 0x123, false, "fp1", "fp2"),
            new DidSignalMapping(0xF191, "Hw", "BCM", "db", "Msg2", "Sig2", 0.1, "r", MappingStatus.Suggested),
        ]);
        var path = Path.Combine(Path.GetTempPath(), "rbg-fuzz2-seed-" + Guid.NewGuid().ToString("N") + MappingDocument.FileExtension);
        try { doc.Save(path); return File.ReadAllBytes(path); }
        finally { File.Delete(path); }
    }

    private static Task Sync(Action a) { a(); return Task.CompletedTask; }

    // ------------------------------------------------------------------ fuzz tests

    [Fact]
    public void Fuzz_Arxml() => RunFuzz("arxml", 31, [new(".arxml", Utf8(ArxmlSeed), "xml")],
        (p, ct) => Sync(() => { ct.ThrowIfCancellationRequested(); new ArxmlParser().ParseFile(p); }));

    [Fact]
    public void Fuzz_A2l() => RunFuzz("a2l", 32, [new(".a2l", Utf8(A2lSeed), "text")],
        (p, ct) => Sync(() => { ct.ThrowIfCancellationRequested(); A2lReader.ReadFile(p); }));

    [Fact]
    public void Fuzz_Ldf() => RunFuzz("ldf", 33, [new(".ldf", Utf8(LdfSeed), "text")],
        (p, ct) => Sync(() => { ct.ThrowIfCancellationRequested(); LdfParser.Parse(File.ReadAllText(p)); }));

    [Fact]
    public void Fuzz_VectorConfigurationImport() => RunFuzz("vector", 34,
    [
        new(".xvp", Utf8(XvpSeed), "xml"), new(".vsysvar", Utf8(SysVarSeed), "xml"),
        new(".json", Utf8(SnapshotSeed), "json"), new(".cfg", Utf8("[General]\nName=Demo\n[Channels]\nCAN1=1\n"), "text"),
    ], (p, ct) => Sync(() => { ct.ThrowIfCancellationRequested(); VectorConfigurationImportManager.Import(p); }));

    [Fact]
    public void Fuzz_VectorCanalyzerCfgProbe() => RunFuzz("cfgprobe", 35,
        [new(".cfg", Utf8("CANalyzer binary-ish \u0001\u0002 header\nline2"), "text")],
        (p, ct) => Sync(() =>
        {
            ct.ThrowIfCancellationRequested();
            if (VectorCanalyzerCfgProbe.IsUnsupportedCandidate(p)) Assert.False(string.IsNullOrEmpty(VectorCanalyzerCfgProbe.DescribeUnsupported(p)));
        }));

    [Fact]
    public void Fuzz_DtcTables() => RunFuzz("dtc", 36,
    [
        new(".csv", Utf8(CsvSeed), "text"), new(".tsv", Utf8(CsvSeed.Replace(';', '\t')), "text"),
        new(".xlsx", DtcXlsxSeed(), "binary"),
    ], (p, ct) => Sync(() =>
    {
        ct.ThrowIfCancellationRequested();
        if (p.EndsWith(".xlsx", StringComparison.Ordinal)) ExcelDtcTableReader.LoadAll(p); else DtcTableReader.LoadAll(p);
    }));

    [Fact]
    public void Fuzz_DiagnosticCatalogEditor() => RunFuzz("editor", 37,
        [new(".cdd", Utf8(CddSeed), "xml"), new(".odx", Utf8(OdxSeed), "xml")],
        (p, ct) => Sync(() =>
        {
            ct.ThrowIfCancellationRequested();
            if (!DiagnosticCatalogEditor.CanEdit(p, out _)) return;
            var dst = p + ".out" + Path.GetExtension(p);
            try { DiagnosticCatalogEditor.SaveCopy(p, dst, [new DiagnosticTextEdit(62469, "Coolant", "Old", "New", "Desc")]); }
            finally { if (File.Exists(dst)) File.Delete(dst); }
        }));

    [Fact]
    public void Fuzz_TraceSidecarIndexJson()
    {
        var trace = Path.Combine(_dir, "seed.asc");
        File.WriteAllText(trace, "date x\n");
        var frames = Enumerable.Range(0, 40).Select(i => new CanFrame(0, 0x100u + (uint)(i % 4), new byte[] { 1, 2 }, i * 1_000_000L)).ToList();
        TraceSidecarIndex.Build(trace, frames).Save(trace);
        var json = File.ReadAllBytes(TraceSidecarIndex.PathFor(trace));
        RunFuzz("sidecar", 38, [new(".asc", json, "json")], (p, ct) => Sync(() =>
        {
            // Each mutated JSON becomes the sidecar of a throw-away trace; TryLoad must never throw, only refuse.
            ct.ThrowIfCancellationRequested();
            var t = p + ".trace.asc";
            File.WriteAllText(t, "date x\n");
            File.Copy(p, TraceSidecarIndex.PathFor(t), overwrite: true);
            try
            {
                if (TraceSidecarIndex.TryLoad(t, out var index, out var reason)) Assert.NotNull(index);
                else Assert.False(string.IsNullOrEmpty(reason));
            }
            finally { File.Delete(t); File.Delete(TraceSidecarIndex.PathFor(t)); }
        }));
    }

    [Fact]
    public void Fuzz_BatchScriptJson() => RunFuzz("batch", 39, [new(".json", Utf8(BatchSeed), "json")], (p, ct) => Sync(() =>
    {
        ct.ThrowIfCancellationRequested();
        var script = BatchScriptParser.Parse(File.ReadAllText(p));
        BatchRunner.Resolve(script, new Dictionary<string, string>(), p);
    }));

    [Fact]
    public void Fuzz_MappingStore() => RunFuzz("mapping", 40, [new(MappingDocument.FileExtension, MappingSeed(), "json")],
        (p, ct) => Sync(() => { ct.ThrowIfCancellationRequested(); MappingDocument.Load(p); }));

    [Fact]
    public void Seeds_AreAccepted_SoMutationsStartFromValidInput()
    {
        var p = Path.Combine(_dir, "ok.arxml"); File.WriteAllText(p, ArxmlSeed);
        Assert.Single(new ArxmlParser().ParseFile(p).Messages);
        p = Path.Combine(_dir, "ok.a2l"); File.WriteAllText(p, A2lSeed);
        Assert.Equal("P", A2lReader.ReadFile(p).ProjectName);
        Assert.NotNull(LdfParser.Parse(LdfSeed));
        p = Path.Combine(_dir, "ok.csv"); File.WriteAllText(p, CsvSeed);
        Assert.Equal(2, DtcTableReader.LoadAll(p).Count);
        p = Path.Combine(_dir, "ok.xlsx"); File.WriteAllBytes(p, DtcXlsxSeed());
        Assert.NotEmpty(ExcelDtcTableReader.LoadAll(p));
        p = Path.Combine(_dir, "ok.cdd"); File.WriteAllText(p, CddSeed);
        Assert.True(DiagnosticCatalogEditor.CanEdit(p, out _));
        Assert.NotNull(BatchScriptParser.Parse(BatchSeed));
        p = Path.Combine(_dir, "ok" + MappingDocument.FileExtension); File.WriteAllBytes(p, MappingSeed());
        Assert.Equal(2, MappingDocument.Load(p).Mappings.Count);
    }
}
