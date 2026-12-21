using System.Globalization;
using System.Text.Json;
using RbgCanInsight.Analysis.Projects;
using RbgCanInsight.Diagnostics;
using RbgCanInsight.DiagData;
using RbgCanInsight.Domain;
using RbgCanInsight.Tests.Synthetic;
using RbgCanInsight.TraceIO;
using Xunit;

namespace RbgCanInsight.Tests.R4.A;

/// <summary>R4-04: seeded round-trip and determinism properties for writers and stores that had none
/// (ODX catalog writer, project store, project vehicle-event settings, trace sidecar index, UDS analysis).
/// The MF4 writer round trip already lives in ParserFuzzTests.RoundTrip_RandomFrames_ExportThenImport.</summary>
public sealed class RoundTripPropertyTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "rbg-r4a-rt-" + Guid.NewGuid().ToString("N"));

    public RoundTripPropertyTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private string P(string name) => Path.Combine(_dir, name);

    // ------------------------------------------------------------------ ODX writer -> reader

    private static IReadOnlyList<DidParameter> RandomDids(Random rng)
    {
        var dids = new SortedSet<int>();
        var count = rng.Next(1, 25);
        while (dids.Count < count) dids.Add(rng.Next(0x0100, 0xFFFF));
        string[] units = ["", "km/h", "rpm", "V", "°C", "kPa", "A & B", "x<y"];
        return dids.Select(did =>
        {
            var scaled = rng.Next(3) != 0;
            var bits = scaled ? new[] { 8, 16, 32 }[rng.Next(3)] : (int?)null;
            // Values with few decimals are exactly representable as text so equality is meaningful.
            double? factor = scaled ? rng.Next(1, 200) / 8.0 : null;
            double? offset = scaled ? rng.Next(-80, 80) / 2.0 : null;
            return new DidParameter(did, "Param_" + did.ToString("X4", CultureInfo.InvariantCulture), "", "",
                scaled ? units[rng.Next(units.Length)] : "", scaled ? offset : null, scaled ? offset + 100 : null,
                factor, offset, scaled ? "A_UINT32" : "", bits, "ECU1", "x.odx");
        }).ToList();
    }

    [Fact]
    public void OdxCatalog_RandomCatalogs_RoundTripThroughWriterAndReader()
    {
        for (var seed = 0; seed < 30; seed++)
        {
            var rng = new Random(4000 + seed);
            var source = new DidCatalog("Cat", "ECU1", "x.odx", RandomDids(rng), null, null, null);
            var path = P($"c{seed}.odx-d");
            OdxCatalogWriter.Write(source, path);
            Assert.Empty(OdxCatalogWriter.Validate(path));
            var loaded = OdxCatalogReader.Load(path);

            Assert.Equal(source.Parameters.Select(p => p.Did).OrderBy(d => d), loaded.Parameters.Select(p => p.Did));
            foreach (var want in source.Parameters)
            {
                var got = loaded.Parameters.Single(p => p.Did == want.Did);
                Assert.Equal(want.Name, got.Name);
                Assert.Equal(want.Unit, got.Unit);
                Assert.Equal(want.Factor, got.Factor);
                Assert.Equal(want.Offset, got.Offset);
                Assert.Equal(want.BitLength, got.BitLength);
            }
        }
    }

    [Fact]
    public void OdxCatalog_WriteIsDeterministic_AndIndependentOfParameterOrder()
    {
        var rng = new Random(77);
        var dids = RandomDids(rng);
        var a = new DidCatalog("Cat", "ECU1", "x.odx", dids, null, null, null);
        var b = new DidCatalog("Cat", "ECU1", "x.odx", dids.Reverse().ToList(), null, null, null);
        OdxCatalogWriter.Write(a, P("a.odx-d")); OdxCatalogWriter.Write(a, P("a2.odx-d")); OdxCatalogWriter.Write(b, P("b.odx-d"));
        Assert.Equal(File.ReadAllBytes(P("a.odx-d")), File.ReadAllBytes(P("a2.odx-d")));
        Assert.Equal(File.ReadAllBytes(P("a.odx-d")), File.ReadAllBytes(P("b.odx-d")));
    }

    [Fact]
    public void OdxCatalog_WriteReadWrite_IsStable()
    {
        var source = new DidCatalog("Cat", "ECU1", "x.odx", RandomDids(new Random(5)), null, null, null);
        OdxCatalogWriter.Write(source, P("one.odx-d"));
        OdxCatalogWriter.Write(OdxCatalogReader.Load(P("one.odx-d")), P("two.odx-d"));
        Assert.Equal(File.ReadAllText(P("one.odx-d")), File.ReadAllText(P("two.odx-d")));
    }

    // ------------------------------------------------------------------ project store

    private static AnalysisProject RandomProject(Random rng)
    {
        var p = new AnalysisProject
        {
            Name = "Project " + rng.Next(1000),
            CreatedUtc = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero).AddSeconds(rng.Next(100000)),
            ModifiedUtc = new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero).AddSeconds(rng.Next(100000)),
            TraceMergeMode = rng.Next(2) == 0 ? "ByTime" : "Sequential",
        };
        for (var i = rng.Next(0, 4); i > 0; i--)
            p.TraceFiles.Add(new TraceFileRef { Path = $"t{rng.Next(100)}.asc", Sha256 = new string('a', 64), Length = rng.Next(1, 1 << 20) });
        for (var i = rng.Next(0, 3); i > 0; i--)
            p.DbcFiles.Add(new DbcFileRef { Path = $"d{rng.Next(100)}.dbc", BusChannel = rng.Next(0, 4), J1939Pgn = rng.Next(2) == 0 });
        for (var i = rng.Next(0, 3); i > 0; i--) p.CatalogFiles.Add(new CatalogFileRef { Path = $"c{rng.Next(100)}.cdd" });
        for (var i = rng.Next(0, 4); i > 0; i--)
            p.Filters.Add(new SavedFilter { Name = "f" + rng.Next(50), SearchText = "q\u00e9\"\\" + rng.Next(9), FilterExpression = $"id == 0x{rng.Next(0x7FF):X}" });
        for (var i = rng.Next(0, 6); i > 0; i--)
            p.Markers.Add(new ProjectMarker { FrameIndex = rng.Next(1000), TimestampSeconds = rng.Next(100000) / 8.0, Text = "m" + i, Category = rng.Next(2) == 0 ? null : "c" });
        for (var i = rng.Next(0, 4); i > 0; i--)
            p.Annotations.Add(new ProjectAnnotation { Id = "a" + i, StartSeconds = rng.Next(100) / 4.0, EndSeconds = 50 + rng.Next(100) / 4.0, Title = "t" + i, Note = "n\nline", Tags = ["x", "y"] });
        for (var i = rng.Next(0, 4); i > 0; i--)
            p.PlottedSignals.Add(new PlottedSignal { Message = "Engine", Signal = "S" + i, Channel = rng.Next(4), Identifier = (uint)rng.Next(0x7FF) });
        if (rng.Next(2) == 0)
            p.VehicleEvents = new ProjectVehicleEventSettings
            {
                SignalRules = [new ProjectSignalRule { Name = "r", SignalKey = "k", Threshold = rng.Next(100) / 4.0 }],
                LevelRules = [new ProjectLevelRule { Name = "l", SignalKey = "k", Threshold = rng.Next(100) / 4.0, Hysteresis = 1 }],
            };
        return p;
    }

    [Fact]
    public void Project_SaveLoadSave_IsByteIdentical_ForRandomProjects()
    {
        for (var seed = 0; seed < 40; seed++)
        {
            var project = RandomProject(new Random(9000 + seed));
            var first = P($"p{seed}.rbgproj");
            var second = P($"p{seed}b.rbgproj");
            ProjectStore.Save(first, project);
            var loaded = ProjectStore.Load(first).Project;
            ProjectStore.Save(second, loaded);
            Assert.Equal(File.ReadAllBytes(first), File.ReadAllBytes(second));
            Assert.Equal(project.Name, loaded.Name);
            Assert.Equal(project.Markers.Count, loaded.Markers.Count);
            Assert.Equal(project.Annotations.Select(a => a.Note), loaded.Annotations.Select(a => a.Note));
            Assert.Equal(project.TraceMergeMode, loaded.TraceMergeMode);
        }
    }

    [Fact]
    public void Project_UnknownProperties_SurviveSaveLoadSave()
    {
        var path = P("ext.rbgproj");
        ProjectStore.Save(path, RandomProject(new Random(3)));
        var text = File.ReadAllText(path).Replace("\"schemaVersion\": 1,", "\"schemaVersion\": 1,\n  \"futureThing\": {\"a\": [1, 2, 3]},");
        File.WriteAllText(path, text);
        var out2 = P("ext2.rbgproj");
        ProjectStore.Save(out2, ProjectStore.Load(path).Project);
        Assert.Contains("futureThing", File.ReadAllText(out2));
        var out3 = P("ext3.rbgproj");
        ProjectStore.Save(out3, ProjectStore.Load(out2).Project);
        Assert.Equal(File.ReadAllBytes(out2), File.ReadAllBytes(out3));
    }

    // ------------------------------------------------------------------ project vehicle-event settings

    [Fact]
    public void ProjectVehicleEventSettings_StoredToRuntimeToStored_IsStable()
    {
        var options = new JsonSerializerOptions { WriteIndented = true };
        for (var seed = 0; seed < 25; seed++)
        {
            var rng = new Random(6000 + seed);
            var stored = new ProjectVehicleEventSettings
            {
                SignalRules = Enumerable.Range(0, rng.Next(0, 4)).Select(i => new ProjectSignalRule
                {
                    Name = "rule" + i, SignalKey = "key" + rng.Next(5), Threshold = rng.Next(1000) / 8.0,
                    MinimumEventSeparationNanoseconds = rng.Next(1000) * 1_000_000L,
                }).ToList(),
                LevelRules = Enumerable.Range(0, rng.Next(0, 3)).Select(i => new ProjectLevelRule
                {
                    Name = "lvl" + i, SignalKey = "key" + rng.Next(5), Threshold = rng.Next(1000) / 8.0, Hysteresis = rng.Next(10) / 2.0,
                    MinDurationNanoseconds = rng.Next(100) * 1_000_000L,
                }).ToList(),
            };
            var runtime = ProjectVehicleEventSettings.ToSettings(stored);
            var again = ProjectVehicleEventSettings.FromSettings(runtime);
            // Fixed point: converting the result once more changes nothing.
            var runtime2 = ProjectVehicleEventSettings.ToSettings(again);
            var again2 = ProjectVehicleEventSettings.FromSettings(runtime2);
            Assert.Equal(JsonSerializer.Serialize(again, options), JsonSerializer.Serialize(again2, options));
            Assert.Equal(stored.SignalRules.Select(r => (r.Name, r.SignalKey, r.Threshold)),
                again.SignalRules.Select(r => (r.Name, r.SignalKey, r.Threshold)));
            Assert.Equal(stored.LevelRules.Select(r => (r.Name, r.Threshold, r.Hysteresis, r.MinDurationNanoseconds)),
                again.LevelRules.Select(r => (r.Name, r.Threshold, r.Hysteresis, r.MinDurationNanoseconds)));
        }
    }

    // ------------------------------------------------------------------ sidecar index

    [Fact]
    public void SidecarIndex_BuildSaveLoadSave_IsStable_ForRandomTraces()
    {
        for (var seed = 0; seed < 10; seed++)
        {
            var rng = new Random(8000 + seed);
            var trace = P($"s{seed}.asc");
            File.WriteAllText(trace, "date x\n");
            long ts = 0;
            var frames = Enumerable.Range(0, rng.Next(1, 3000)).Select(_ =>
            {
                ts += rng.Next(1, 5_000_000);
                var data = new byte[rng.Next(0, 9)]; rng.NextBytes(data);
                return new CanFrame(rng.Next(0, 3), (uint)rng.Next(0x7FF), data, ts);
            }).ToList();
            var built = TraceSidecarIndex.Build(trace, frames, checkpointInterval: 256);
            built.Save(trace);
            Assert.True(TraceSidecarIndex.TryLoad(trace, out var loaded, out var reason), reason);
            Assert.Equal(built.FrameCount, loaded!.FrameCount);
            Assert.Equal(built.Checkpoints.Count, loaded.Checkpoints.Count);
            Assert.Equal(built.FrameRangeFor(ts / 4, ts / 2), loaded.FrameRangeFor(ts / 4, ts / 2));
            var first = File.ReadAllBytes(TraceSidecarIndex.PathFor(trace));
            loaded.Save(trace);
            Assert.Equal(first, File.ReadAllBytes(TraceSidecarIndex.PathFor(trace)));
        }
    }

    // ------------------------------------------------------------------ UDS analysis determinism

    private static List<CanFrame> UdsTrace(int seed)
    {
        var rng = new Random(seed);
        var b = new TraceBuilder();
        for (var i = 0; i < 12; i++)
        {
            var did = (byte)rng.Next(0x00, 0xFF);
            b.Advance(rng.Next(5, 50));
            if (rng.Next(4) == 0)
                b.UdsNegative(0x7E0, 0x7E8, [0x22, 0xF1, did], 0x31, pendingCount: rng.Next(0, 2), pendingSpacingMilliseconds: 50);
            else
                b.UdsExchange(0x7E0, 0x7E8, [0x22, 0xF1, did], [0x62, 0xF1, did, (byte)i, (byte)(i * 3), 0x55, 0x66, 0x77, 0x88]);
        }
        return b.ToFrames();
    }

    private static string Describe(IReadOnlyList<DiagnosticTransaction> transactions) =>
        JsonSerializer.Serialize(transactions);

    [Fact]
    public void UdsAnalysis_SameInputTwice_IsIdentical()
    {
        for (var seed = 0; seed < 10; seed++)
        {
            var frames = UdsTrace(100 + seed);
            var a = UdsTransactionAnalyzer.Analyze(frames, []);
            var b = UdsTransactionAnalyzer.Analyze(frames, []);
            Assert.NotEmpty(a);
            Assert.Contains("F1", Describe(a));
            Assert.Equal(a.Count, b.Count);
            Assert.Equal(Describe(a), Describe(b));
            Assert.Equal(a.Select(t => t.StartTimestampNanoseconds), b.Select(t => t.StartTimestampNanoseconds));
        }
    }

    [Fact]
    public void UdsAnalysis_CatalogOrderDoesNotChangeTransactions()
    {
        var frames = UdsTrace(321);
        DidCatalog Cat(string ecu, int did) => new("c" + ecu, ecu, ecu + ".odx",
            [new DidParameter(did, "Name" + did, "", "", "", null, null, 1, 0, "A_UINT32", 8, ecu, ecu + ".odx")]);
        IReadOnlyList<DidCatalog> catalogs = [Cat("ECM", 0xF100), Cat("BCM", 0xF101), Cat("TCM", 0xF102)];
        var forward = UdsTransactionAnalyzer.Analyze(frames, catalogs);
        var reversed = UdsTransactionAnalyzer.Analyze(frames, catalogs.Reverse().ToList());
        Assert.Equal(Describe(forward), Describe(reversed));
    }
}
