using System.Buffers.Binary;
using System.Globalization;
using RbgCanInsight.Analysis;
using RbgCanInsight.Analysis.E2E;
using RbgCanInsight.Analysis.Events;
using RbgCanInsight.Analysis.Insight;
using RbgCanInsight.Diagnostics;
using RbgCanInsight.Domain;
using RbgCanInsight.TraceIO;
using Xunit;

namespace RbgCanInsight.Tests;

public sealed class CorePerformanceHardeningTests
{
    private static readonly DateTime FixedUtc = new(2025, 2, 3, 4, 5, 6, DateTimeKind.Utc);

    private static string TempFile(string ext) =>
        Path.Combine(Path.GetTempPath(), $"rbg-hardening-{Guid.NewGuid():N}{ext}");

    private sealed class SyncProgress<T>(Action<T> onReport) : IProgress<T>
    {
        public void Report(T value) => onReport(value);
    }

    // ------------------------------------------------------------------------------------ 1. Locale safety

    [Fact]
    public async Task TrcErrorBurstParsingWorksUnderItalianLocale()
    {
        var saved = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("it-IT");
        var path = TempFile(".trc");
        try
        {
            var text = ";$FILEVERSION=2.0\n;$COLUMNS=N,O,T,B,I,d,R,L,D\n" +
                       string.Concat(Enumerable.Range(0, 12).Select(i =>
                           FormattableString.Invariant($"{i + 1} {10 + i * 0.5:F3} ER 1 Rx\n")));
            await File.WriteAllTextAsync(path, text);
            var frames = new List<CanFrame>();
            await foreach (var f in TraceImporter.ReadAsync(path)) frames.Add(f);
            Assert.Equal(12, frames.Count);
            Assert.All(frames, f => Assert.True(f.IsError));
            Assert.Equal(10_500_000L, frames[1].TimestampNanoseconds);
        }
        finally
        {
            CultureInfo.CurrentCulture = saved;
            if (File.Exists(path)) File.Delete(path);
        }
    }

    // ------------------------------------------------------------------------------------ 2. DiagnosticPrescan

    [Fact]
    public void DiagnosticPrescanTracksSourceAtAndIsolatesLoggers()
    {
        // Two loggers share channel 0 and IDs 0x7E0 / 0x7E8:
        // logger 0 sends FF (length 10) + CF on 0x7E0, logger 1 sends a separate CF on 0x7E0.
        var frames = new List<CanFrame>
        {
            new(0, 0x7E0, [0x10, 0x0A, 0x22, 0xF1, 0x90, 0x01, 0x02, 0x03], 1_000_000),
            new(0, 0x7E0, [0x21, 0x99, 0x88, 0x77, 0x66, 0x55, 0x44, 0x33], 2_000_000), // logger 1 (must NOT merge)
            new(0, 0x7E0, [0x21, 0x04, 0x05, 0x06, 0x07, 0x00, 0x00, 0x00], 3_000_000), // logger 0
            new(0, 0x7E8, [0x04, 0x62, 0xF1, 0x90, 0xAA, 0x00, 0x00, 0x00], 4_000_000), // logger 0
        };
        int[] sources = [0, 1, 0, 0];
        Func<int, int> sourceAt = i => sources[i];
        Func<int, int> otherSourceAt = i => 0;

        var prescan = new DiagnosticPrescan(frames, [], sourceAt);
        Assert.True(prescan.IsFor(frames, [], sourceAt));
        Assert.False(prescan.IsFor(frames, [], null));
        Assert.False(prescan.IsFor(frames, [], otherSourceAt));

        var identities = prescan.Identities();
        Assert.NotNull(identities);
        var tx = prescan.UdsTransactions();
        Assert.Single(tx);
        Assert.Equal(new byte[] { 0x22, 0xF1, 0x90, 0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07 }, tx[0].Request!.Payload);
    }

    [Fact]
    public void DiagnosticPrescanSeedUdsTransactionsSkipsReanalysis()
    {
        var frames = new List<CanFrame>
        {
            new(0, 0x7E0, [0x03, 0x22, 0xF1, 0x90, 0, 0, 0, 0], 1_000_000),
            new(0, 0x7E8, [0x04, 0x62, 0xF1, 0x90, 0x42, 0, 0, 0], 2_000_000)
        };
        var precomputed = UdsTransactionAnalyzer.Analyze(frames);
        var prescan = new DiagnosticPrescan(frames);
        prescan.SeedUdsTransactions(precomputed);

        var fetched = prescan.UdsTransactions();
        Assert.Same(precomputed, fetched);
        Assert.False(prescan.Runs.ContainsKey("uds"));
    }

    // ------------------------------------------------------------------------------------ 3. TrcImporter L/l FD

    [Fact]
    public async Task TrcImporterHandlesFdUppercaseAndLowercaseLengthColumns()
    {
        var pathL = TempFile(".trc");
        var pathl = TempFile(".trc");
        try
        {
            // Column 'L': DLC 9 with 12 bytes -> 12 bytes; byte-length 12 with 12 bytes -> 12 bytes;
            // byte-length 9 with 9 bytes -> 9 bytes.
            await File.WriteAllTextAsync(pathL,
                ";$FILEVERSION=2.0\n" +
                ";$COLUMNS=N,O,T,B,I,d,R,L,D\n" +
                "1 1.000 FD 1 0123 Rx - 9 01 02 03 04 05 06 07 08 09 0A 0B 0C\n" +
                "2 2.000 FB 1 0124 Rx - 12 01 02 03 04 05 06 07 08 09 0A 0B 0C\n" +
                "3 3.000 FD 1 0125 Rx - 9 01 02 03 04 05 06 07 08 09\n");

            var framesL = new List<CanFrame>();
            await foreach (var f in TraceImporter.ReadAsync(pathL)) framesL.Add(f);
            Assert.Equal(3, framesL.Count);
            Assert.Equal(12, framesL[0].DataLength);
            Assert.Equal(12, framesL[1].DataLength);
            Assert.True(framesL[1].Flags.HasFlag(CanFrameFlags.BitRateSwitch));
            Assert.Equal(9, framesL[2].DataLength);

            // Column 'l': always raw byte count, even when length is 9 and 12 trailing tokens exist.
            await File.WriteAllTextAsync(pathl,
                ";$FILEVERSION=2.0\n" +
                ";$COLUMNS=N,O,T,B,I,d,R,l,D\n" +
                "1 1.000 FD 1 0123 Rx - 9 01 02 03 04 05 06 07 08 09 0A 0B 0C\n" +
                "2 2.000 FD 1 0124 Rx - 12 01 02 03 04 05 06 07 08 09 0A 0B 0C\n");

            var framesl = new List<CanFrame>();
            await foreach (var f in TraceImporter.ReadAsync(pathl)) framesl.Add(f);
            Assert.Equal(2, framesl.Count);
            Assert.Equal(9, framesl[0].DataLength);
            Assert.Equal(12, framesl[1].DataLength);
        }
        finally
        {
            if (File.Exists(pathL)) File.Delete(pathL);
            if (File.Exists(pathl)) File.Delete(pathl);
        }
    }

    // ------------------------------------------------------------------------------------ 4. TraceSidecarIndex

    [Fact]
    public void TraceSidecarIndexHandlesExtremeTimestampsAndStreamsJson()
    {
        var tracePath = TempFile(".asc");
        var idxPath = TraceSidecarIndex.PathFor(tracePath);
        try
        {
            File.WriteAllText(tracePath, "dummy");
            CanFrame[] frames =
            [
                new(0, 0x100, [1], long.MinValue, CanFrameFlags.Error),
                new(0, 0x100, [2], 0, CanFrameFlags.None),
                new(0, 0x100, [3], long.MaxValue, CanFrameFlags.Error),
                new(0, 0x100, [4], 1_000, CanFrameFlags.Error),
            ];
            var index = TraceSidecarIndex.Build(tracePath, frames, checkpointInterval: 2);
            Assert.Equal(4, index.FrameCount);
            Assert.False(index.TimestampsInOrder);
            Assert.NotEmpty(index.GapSpans);

            index.Save(tracePath);
            Assert.True(TraceSidecarIndex.TryLoad(tracePath, out var loaded, out var reason), reason);
            Assert.NotNull(loaded);
            Assert.Equal(index.FrameCount, loaded!.FrameCount);
            Assert.Equal(index.GapSpans.Count, loaded.GapSpans.Count);
            Assert.Equal(index.ErrorSpans.Count, loaded.ErrorSpans.Count);
        }
        finally
        {
            if (File.Exists(tracePath)) File.Delete(tracePath);
            if (File.Exists(idxPath)) File.Delete(idxPath);
        }
    }

    // ------------------------------------------------------------------------------------ 5. BlfImporter flags

    [Fact]
    public async Task BlfImporterTreatsTimestampFlagAsBitmask()
    {
        var path = TempFile(".blf");
        try
        {
            var bytes = new byte[72 + 48 * 2];
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(0), 0x47474F4C); // "LOGG"
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), 72);
            BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(16), (ulong)bytes.Length);

            WriteCanMessageObject(bytes.AsSpan(72), flags: 0x05u, rawTimestamp: 100UL, id: 0x111u); // 10us bit set + extra bit
            WriteCanMessageObject(bytes.AsSpan(120), flags: 0x03u, rawTimestamp: 100UL, id: 0x222u); // both bits -> ns

            await File.WriteAllBytesAsync(path, bytes);
            var frames = new List<CanFrame>();
            await foreach (var f in BlfImporter.ReadAsync(path)) frames.Add(f);

            Assert.Equal(2, frames.Count);
            Assert.Equal(100L * 10_000L, frames[0].TimestampNanoseconds);
            Assert.Equal(100L, frames[1].TimestampNanoseconds);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    private static void WriteCanMessageObject(Span<byte> dest, uint flags, ulong rawTimestamp, uint id)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(dest, 0x4A424F4C); // "LOBJ"
        BinaryPrimitives.WriteUInt16LittleEndian(dest[4..], 32);    // V1 header size
        BinaryPrimitives.WriteUInt16LittleEndian(dest[6..], 1);     // version
        BinaryPrimitives.WriteUInt32LittleEndian(dest[8..], 48);    // total object size
        BinaryPrimitives.WriteUInt32LittleEndian(dest[12..], 1);    // CAN_MESSAGE
        BinaryPrimitives.WriteUInt32LittleEndian(dest[16..], flags);
        BinaryPrimitives.WriteUInt64LittleEndian(dest[24..], rawTimestamp);
        BinaryPrimitives.WriteUInt16LittleEndian(dest[32..], 1);    // channel 1 -> index 0
        dest[34] = 0;                                               // flags
        dest[35] = 2;                                               // dlc
        BinaryPrimitives.WriteUInt32LittleEndian(dest[36..], id);
        dest[40] = 0xAA;
        dest[41] = 0xBB;
    }

    // ------------------------------------------------------------------------------------ 6. Mdf4Importer chunking

    [Fact]
    public async Task Mdf4ImporterDirectChunkParsingHandlesSplitRecords()
    {
        var path = TempFile(".mf4");
        try
        {
            var source = Enumerable.Range(0, 40)
                .Select(i => new CanFrame(i % 2, (uint)(0x100 + i), [(byte)i, (byte)(i ^ 0x55)], i * 1_000_000L))
                .ToArray();
            await Mdf4Writer.WriteAsync(path, source);

            var smallChunk = new List<CanFrame>();
            await foreach (var f in Mdf4Importer.ReadAsync(path, options: new Mdf4ReadOptions { ChunkBytes = 64 }))
                smallChunk.Add(f);

            var defaultChunk = new List<CanFrame>();
            await foreach (var f in Mdf4Importer.ReadAsync(path))
                defaultChunk.Add(f);

            Assert.Equal(defaultChunk.Count, smallChunk.Count);
            for (var i = 0; i < defaultChunk.Count; i++)
            {
                Assert.Equal(defaultChunk[i].Channel, smallChunk[i].Channel);
                Assert.Equal(defaultChunk[i].Identifier, smallChunk[i].Identifier);
                Assert.Equal(defaultChunk[i].TimestampNanoseconds, smallChunk[i].TimestampNanoseconds);
                Assert.Equal(defaultChunk[i].GetPayload(), smallChunk[i].GetPayload());
            }
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    // ------------------------------------------------------------------------------------ 7. E2eChecker CRCs

    [Fact]
    public void E2eCrcProfilesMatchReferenceSpanCalculations()
    {
        byte[] payload = [0x00, 0x11, 0x22, 0x33, 0x44, 0x55, 0x66, 0x77];
        const ushort dataId = 0xABCD;

        foreach (var mode in Enum.GetValues<E2eP1DataIdMode>())
        {
            foreach (var counter in new[] { 0, 1 })
            {
                var actual = E2eCrc.Profile1(payload, crcByte: 0, dataId, mode, counter);
                byte crc = 0xFF;
                var lo = (byte)(dataId & 0xFF);
                var hi = (byte)(dataId >> 8);
                byte[] prefix = mode switch
                {
                    E2eP1DataIdMode.Both => [lo, hi],
                    E2eP1DataIdMode.Alt => [(counter & 1) == 0 ? lo : hi],
                    E2eP1DataIdMode.Low => [lo],
                    _ => [hi]
                };
                crc = E2eCrc.Crc8Update(crc, 0x1D, prefix);
                crc = E2eCrc.Crc8Update(crc, 0x1D, payload.AsSpan(1));
                Assert.Equal((byte)(crc ^ 0xFF), actual);
            }
        }

        var p2Actual = E2eCrc.Profile2(payload, crcByte: 0, dataIdForCounter: 0x5A);
        var p2Ref = E2eCrc.Crc8Update(E2eCrc.Crc8Update(0xFF, 0x2F, payload.AsSpan(1)), 0x2F, [0x5A]);
        Assert.Equal((byte)(p2Ref ^ 0xFF), p2Actual);

        var p5Actual = E2eCrc.Profile5(payload, crcByte: 0, dataId);
        var p5Ref = E2eCrc.Crc16Update(
            E2eCrc.Crc16Update(0xFFFF, 0x1021, payload.AsSpan(2)),
            0x1021, [(byte)(dataId & 0xFF), (byte)(dataId >> 8)]);
        Assert.Equal(p5Ref, p5Actual);
    }

    // ------------------------------------------------------------------------------------ 8. AiTraceContextExport

    [Fact]
    public void AiTraceContextExportReportsProgressAndHonorsCancellation()
    {
        var frames = Enumerable.Range(0, 20)
            .Select(i => new CanFrame(0, 0x200, [(byte)i, 0x01], i * 10_000_000L))
            .ToArray();
        var input = new AiTraceContextInput(frames, [new AiTraceSourceInfo("t.asc", "ASC", frames.Length)], [], "Tool", "1.0", FixedUtc);

        var stages = new List<(string Stage, double? Percent)>();
        var text = AiTraceContextExport.Build(input, progress: new SyncProgress<(string, double?)>(stages.Add));
        Assert.NotEmpty(text);
        Assert.NotEmpty(stages);
        Assert.Contains(stages, s => s.Stage == "Scanning frames");
        for (var i = 1; i < stages.Count; i++)
            Assert.True((stages[i].Percent ?? 0) >= (stages[i - 1].Percent ?? 0));

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() => AiTraceContextExport.Build(input, cancellationToken: cts.Token));
        Assert.Throws<OperationCanceledException>(() => AiTraceContextExport.BuildParts(input, cancellationToken: cts.Token));
        Assert.Throws<OperationCanceledException>(() => AiTraceContextExport.WriteParts(TempFile(".md"), input, cancellationToken: cts.Token));
    }

    [Fact]
    public void AiTraceContextExportSinglePassGapsAndWindowedRawSample()
    {
        var frames = new List<CanFrame>
        {
            new(0, 0x300, [0x01], 0),
            new(0, 0x300, [0x02], 10_000_000),
            new(0, 0x300, [0x03], 20_000_000),
            new(0, 0x300, [0x04], 30_000_000),
            new(0, 0x300, [0x05], 40_000_000),
            new(0, 0x300, [0x06], 110_000_000), // 70 ms gap > 3 * 10 ms
            new(0, 0x300, [0x07], 120_000_000)
        };
        var input = new AiTraceContextInput(frames, [], [], "Tool", "1.0", FixedUtc);
        var text = AiTraceContextExport.Build(input, new AiTraceContextOptions(
            IncludeRawFrameExcerpt: true,
            MaxRawFrameRows: 2,
            WindowStartSeconds: 0.01,
            WindowEndSeconds: 0.11));

        Assert.Contains("Timing gaps (> 3x expected period", text);
        Assert.Contains("| 0.11 | 1 | 0x300 | 70 | 10 |", text);
        Assert.Contains("SAMPLED: 2 of 5 frames, evenly spaced.", text);
        Assert.Contains("| 0.01 | 1 | 0x300 |", text);
        Assert.Contains("| 0.11 | 1 | 0x300 |", text);
    }

    [Fact]
    public void AiTraceContextExportIncludesE2eSummaryWhenE2eEventsPresent()
    {
        var frames = new[]
        {
            new CanFrame(0, 0x100, [0x01, 0x02], 0),
            new CanFrame(0, 0x100, [0x03, 0x04], 10_000_000)
        };
        var e2eEvents = new[]
        {
            new VehicleEvent(10_000_000, E2eEventDetector.CrcKind, VehicleEventCategory.E2E,
                VehicleEventSeverity.Error, "E2E CRC error: received 0x01, expected 0x02", [1], "CAN 1 ID 0x100")
            {
                DetectorId = VehicleEventSlots.E2e
            }
        };
        var diagnostics = new AiDiagnosticsInput(e2eEvents, [], [], [], []);
        var input = new AiTraceContextInput(frames, [], [], "Tool", "1.0", FixedUtc, Diagnostics: diagnostics);

        var text = AiTraceContextExport.Build(input);
        Assert.Contains("E2E (counter/checksum) summaries follow below", text);
        Assert.Contains("### E2E / Counter & Checksum summary", text);
        Assert.Contains("E2E events in scope: 1 across 1 stream(s)", text);
        Assert.Contains("e2e.crc-error", text);

        var emptyDiag = new AiDiagnosticsInput([], [], [], [], []);
        var noE2eText = AiTraceContextExport.Build(input with { Diagnostics = emptyDiag });
        Assert.DoesNotContain("### E2E / Counter & Checksum summary", noE2eText);
        Assert.Contains("No E2E (counter/checksum) findings were reported", noE2eText);
    }

    [Fact]
    public void CatalogReadingRedactsIdentificationDidValues()
    {
        var frame = new CanFrame(0, 0x7E0, [0x03, 0x22, 0xF1, 0x90, 0, 0, 0, 0], 1_000_000, CanFrameFlags.None);
        var identity = new EcuIdentity { Channel = 0, ResponseIdentifier = 0x7E8, IsExtended = false };
        identity.Entries[0xF190] = new EcuIdentityEntry
        {
            Did = 0xF190,
            Name = "VIN",
            FirstTimestampNanoseconds = 1_000_000,
            FirstFrameIndex = 0
        };
        identity.Entries[0xF190].Values.Add(new StandardDidValue(0xF190, "VIN", "SECRET12345678901",
            StandardDidEncoding.Ascii, true, true, true, "ASCII", "SECRET12345678901"u8.ToArray()));

        var diag = new AiDiagnosticsInput([], [], [], [identity], []);
        var input = new AiTraceContextInput([frame], [], [], "Tool", "1.0", FixedUtc, Diagnostics: diag);

        var redacted = AiTraceContextExport.Build(input,
            new AiTraceContextOptions(Redactor: new RbgCanInsight.Analysis.Reports.DefaultRedactor(6)));
        Assert.DoesNotContain("SECRET12345678901", redacted);

        var unredacted = AiTraceContextExport.Build(input, new AiTraceContextOptions(RedactIdentifiers: false, Redactor: null));
        Assert.Contains("SECRET12345678901", unredacted);
    }

    // ------------------------------------------------------------------------------------ 9. AnalysisInvalidation

    [Fact]
    public void AnalysisInvalidationDistinguishesFullAnalysisFromUnrelatedBusyWork()
    {
        var legacyBusy = AnalysisInvalidation.PlanFor(AnalysisSettingsSection.VehicleEvents, isBusy: true);
        Assert.True(legacyBusy.FullRefresh);
        Assert.False(legacyBusy.RebuildEvents);

        var unrelatedBusy = AnalysisInvalidation.PlanFor(AnalysisSettingsSection.VehicleEvents, isBusy: true, isFullAnalysisRunning: false);
        Assert.False(unrelatedBusy.FullRefresh);
        Assert.True(unrelatedBusy.RebuildEvents);

        var activeFullAnalysis = AnalysisInvalidation.PlanFor(AnalysisSettingsSection.VehicleEvents, isBusy: true, isFullAnalysisRunning: true);
        Assert.True(activeFullAnalysis.FullRefresh);
        Assert.False(activeFullAnalysis.RebuildEvents);
    }
}
