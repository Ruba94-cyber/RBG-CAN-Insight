using System.Diagnostics;
using RbgCanInsight.Analysis.Xcp;
using RbgCanInsight.Diagnostics;
using RbgCanInsight.Domain;
using RbgCanInsight.TraceIO.Doip;
using RbgCanInsight.Tests.Synthetic;
using Xunit;

namespace RbgCanInsight.Tests.R4.B;

/// <summary>Tests that read the process-wide heap size (GC.GetTotalMemory) run alone, so that the allocations of
/// other test classes are not counted against their limits.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class MemoryMeasurementCollection
{
    public const string Name = "memory measurements";
}

/// <summary>R4-10 (transport and stateful analyzers): random ISO-TP frame sequences, random DoIP TCP segment streams,
/// random XCP/CCP traffic and random UDS message pairs through the transfer / authentication / conformance analyzers.</summary>
[Collection(MemoryMeasurementCollection.Name)]
public sealed class TransportAndAnalyzerFuzzTests
{
    [Fact]
    public void IsoTpReassembler_RandomFirstConsecutiveAndFlowControlSequences_NeverThrowsAndIsDeterministic()
    {
        for (var seed = 0; seed < 60; seed++)
        {
            var random = new Random(42000 + seed);
            var frames = FrameFuzz.RandomTrace(random, 400);
            var a = IsoTpReassembler.Reassemble(frames);
            var b = IsoTpReassembler.Reassemble(frames);
            Assert.Equal(Describe(a), Describe(b));
            foreach (var message in a)
            {
                Assert.All(message.FrameIndices, i => Assert.InRange(i, 0, frames.Count - 1));
                Assert.NotNull(message.Payload);
                // A message flagged complete carries bytes; an incomplete one must say why.
                if (!message.IsComplete) Assert.False(string.IsNullOrWhiteSpace(message.TransportIssue));
            }
            // Both addressing modes must tolerate arbitrary input.
            IsoTpReassembler.Reassemble(frames, addressingPrefixBytes: 1);
        }
    }

    [Fact]
    public void IsoTpReassembler_FirstFrameWithMaximumLength_DoesNotAllocateTheAnnouncedSize()
    {
        // FF_DL = 0xFFF and the 32-bit escape (FF_DL = 0 followed by four length bytes) announce huge messages.
        var frames = new List<CanFrame>
        {
            new(0, 0x7E0, [0x1F, 0xFF, 0x22, 0xF1, 0x90, 0, 0, 0], 1_000, sequence: 1),
            new(0, 0x7E0, [0x10, 0x00, 0xFF, 0xFF, 0xFF, 0xFF, 0x22, 0xF1], 2_000, sequence: 2),
            new(0, 0x7E0, [0x21, 1, 2, 3, 4, 5, 6, 7], 3_000, sequence: 3)
        };
        var before = GC.GetTotalMemory(true);
        var result = IsoTpReassembler.Reassemble(frames);
        var delta = GC.GetTotalMemory(false) - before;
        Assert.True(delta < 64L * 1024 * 1024, $"retained {delta} bytes");
        Assert.All(result, m => Assert.True(m.Payload.Length <= 16 * 1024 * 1024));
    }

    [Fact]
    public void DoipFrameReader_RandomTcpSegmentStreams_FinishQuicklyAndStayBounded()
    {
        var watch = Stopwatch.StartNew();
        var before = GC.GetTotalMemory(true);
        var totalUds = 0;
        for (var seed = 0; seed < 40; seed++)
        {
            var random = new Random(43000 + seed);
            var builder = new PcapBuilder();
            uint seq = (uint)random.Next();
            for (var i = 0; i < 120; i++)
            {
                byte[] payload;
                switch (random.Next(0, 6))
                {
                    case 0: // header announcing a gigantic payload
                        payload = PcapBuilder.Doip((ushort)random.Next(0, 0x10000), []);
                        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(4), (uint)random.NextInt64(0x7FFF_0000L, 0x1_0000_0000L));
                        break;
                    case 1: payload = PcapBuilder.DiagnosticMessage((ushort)random.Next(0x10000), (ushort)random.Next(0x10000), FuzzSupport.Bytes(random, random.Next(0, 40))); break;
                    case 2: payload = FuzzSupport.Bytes(random, random.Next(0, 200)); break;
                    case 3: payload = PcapBuilder.Doip((ushort)random.Next(0, 0x10000), FuzzSupport.Bytes(random, random.Next(0, 60)), (byte)random.Next(0, 256)); break;
                    default: payload = PcapBuilder.DiagnosticMessage(0x0E80, 0x1000, FuzzSupport.Bytes(random, random.Next(1, 12))); break;
                }
                // Out-of-order, repeated and overlapping sequence numbers.
                seq = random.Next(0, 4) switch
                {
                    0 => seq - (uint)random.Next(0, 300),
                    1 => seq + (uint)random.Next(0, 5000),
                    2 => seq,
                    _ => seq + (uint)payload.Length
                };
                var toDoip = random.Next(0, 2) == 0;
                builder.Packet(PcapBuilder.Tcp(payload, seq, toDoip ? 40000 : 13400, toDoip ? 13400 : 40000,
                    flags: (byte)(random.Next(0, 8) == 0 ? 0x02 : 0x18)), random.Next(0, 4));
            }
            var pcap = seed % 2 == 0 ? builder.ToPcap() : builder.ToPcapng();
            var first = DoipFrameReader.Read(pcap);
            var second = DoipFrameReader.Read(pcap);
            Assert.Equal(first.Messages.Count, second.Messages.Count);
            Assert.Equal(first.UdsMessages.Count, second.UdsMessages.Count);
            Assert.Equal(first.Issues, second.Issues);
            totalUds += first.UdsMessages.Count;
            Assert.All(first.UdsMessages, m => Assert.True(m.Payload.Length <= DoipFrameReader.ReorderMaxBytes * 4));
        }
        Assert.True(totalUds > 0, "the generator never produced a decodable DoIP diagnostic message");
        var retained = GC.GetTotalMemory(true) - before;
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(2), watch.Elapsed.ToString());
        Assert.True(retained < 64L * 1024 * 1024, $"retained {retained}");
    }

    [Fact]
    public void XcpAnalyzerAndDetector_RandomCanTraffic_NeverThrowAndIsDeterministic()
    {
        var totalTransactions = 0;
        foreach (var protocol in new[] { XcpProtocol.Xcp, XcpProtocol.Ccp })
        for (var seed = 0; seed < 25; seed++)
        {
            var random = new Random(44000 + seed);
            var endpoint = new XcpEndpoint(protocol, 0x7F0, 0x7F1, DaqIds: [0x7F2]);
            var frames = new List<CanFrame>();
            long time = 0;
            for (var i = 0; i < 500; i++)
            {
                time += random.Next(0, 4_000_000);
                var id = random.Next(0, 5) switch { 0 => 0x7F0u, 1 => 0x7F1u, 2 => 0x7F2u, _ => (uint)random.Next(0x7F0, 0x7F4) };
                var data = FuzzSupport.Bytes(random, random.Next(0, 9));
                if (data.Length > 0 && random.Next(0, 3) > 0)
                    data[0] = protocol == XcpProtocol.Xcp
                        ? (byte)(random.Next(0, 2) == 0 ? 0xFF : random.Next(0xC0, 0x100))
                        : (byte)random.Next(0, 0x20);
                frames.Add(new CanFrame(random.Next(0, 3), id, data, time, sequence: i + 1));
            }
            var a = XcpAnalyzer.Analyze(frames, endpoint);
            var b = XcpAnalyzer.Analyze(frames, endpoint);
            Assert.Equal(a.Transactions.Count, b.Transactions.Count);
            Assert.Equal(a.Transactions.Select(t => t.CommandName + t.Outcome), b.Transactions.Select(t => t.CommandName + t.Outcome));
            Assert.All(a.Transactions, t => FuzzSupport.AssertSane(t.CommandName, "xcp transaction"));
            XcpDetector.Detect(frames);
            totalTransactions += a.Transactions.Count;
        }
        Assert.True(totalTransactions > 0);
    }

    [Fact]
    public void StatefulAnalyzers_RandomUdsMessagePairs_NeverThrowAndAreDeterministic()
    {
        var catalogs = FuzzSupport.Catalogs();
        // Services that drive the transfer, authentication and session state machines are over-represented.
        byte[] services = [0x10, 0x11, 0x27, 0x29, 0x31, 0x34, 0x35, 0x36, 0x37, 0x38, 0x3E, 0x85, 0x28, 0x22, 0x2E, 0x19, 0x14, 0x2F];
        var totalFindings = 0;
        for (var seed = 0; seed < 40; seed++)
        {
            var random = new Random(45000 + seed);
            var messages = new List<IsoTpMessage>();
            long time = 0;
            for (var i = 0; i < 150; i++)
            {
                time += random.Next(0, 80_000_000);
                var sid = random.Next(0, 6) == 0 ? (byte)random.Next(0, 256) : services[random.Next(services.Length)];
                var length = random.Next(1, 20);
                var ecuOffset = (uint)random.Next(0, 3);
                messages.Add(FuzzSupport.Message(0x7E0 + ecuOffset, FuzzSupport.WithPrefix(random, length, sid), time, messages.Count));
                var kind = random.Next(0, 5);
                if (kind == 0) continue; // no response
                var response = kind switch
                {
                    1 => FuzzSupport.WithPrefix(random, 3, 0x7F, sid, (byte)random.Next(0, 256)),
                    2 => FuzzSupport.WithPrefix(random, 3, 0x7F, sid, 0x78),
                    _ => FuzzSupport.WithPrefix(random, random.Next(1, 20), (byte)(sid + 0x40))
                };
                time += random.Next(0, 60_000_000);
                messages.Add(FuzzSupport.Message(0x7E8 + ecuOffset, response, time, messages.Count));
            }
            var transactions = UdsTransactionAnalyzer.AnalyzeMessages(messages, catalogs);
            var again = UdsTransactionAnalyzer.AnalyzeMessages(messages, catalogs);
            Assert.Equal(transactions.Count, again.Count);
            foreach (var t in transactions)
            {
                FuzzSupport.AssertSane(t.Decoded, $"seed {seed} tx {t.Sequence}");
                FuzzSupport.AssertSane(DiagnosticSymbolicDecoder.Line(t, catalogs), "symbolic line");
                Assert.All(t.FrameIndices, i => Assert.InRange(i, 0, messages.Count - 1));
            }
            DiagnosticSymbolicDecoder.BuildDidSeries(transactions);

            var transfer = UdsTransferAnalyzer.Analyze(transactions);
            Assert.Equal(transfer.Findings.Select(f => f.RuleId + f.Message), UdsTransferAnalyzer.Analyze(transactions).Findings.Select(f => f.RuleId + f.Message));
            var auth = AuthenticationAnalyzer.Analyze(transactions);
            Assert.Equal(auth.Findings.Select(f => f.RuleId + f.Message), AuthenticationAnalyzer.Analyze(transactions).Findings.Select(f => f.RuleId + f.Message));
            var conformance = UdsConformanceChecker.Check(transactions);
            Assert.Equal(conformance.Select(f => f.RuleId + f.Message), UdsConformanceChecker.Check(transactions).Select(f => f.RuleId + f.Message));
            var spec = SpecConformanceChecker.Check(transactions, catalogs);
            Assert.Equal(spec.Findings.Select(f => f.RuleId + f.Message), SpecConformanceChecker.Check(transactions, catalogs).Findings.Select(f => f.RuleId + f.Message));
            totalFindings += transfer.Findings.Count + auth.Findings.Count + conformance.Count + spec.Findings.Count;
            foreach (var f in transfer.Findings) FuzzSupport.AssertSane(f.Message, "transfer finding");
            foreach (var f in auth.Findings) FuzzSupport.AssertSane(f.Message, "auth finding");
            foreach (var f in conformance) FuzzSupport.AssertSane(f.Message, "conformance finding");
            foreach (var f in spec.Findings) FuzzSupport.AssertSane(f.Message, "spec finding");
        }
        Assert.True(totalFindings > 0, "random traffic should trigger at least one rule");
    }

    [Fact]
    public void CatalogUdsInterpreter_RandomArguments_NeverThrow()
    {
        var interpreter = new CatalogUdsInterpreter(FuzzSupport.Catalogs());
        var random = new Random(46000);
        for (var i = 0; i < 4000; i++)
        {
            var did = random.Next(0, 0x10000);
            var record = FuzzSupport.Bytes(random, random.Next(0, 24));
            var ecu = random.Next(0, 3) == 0 ? null : random.Next(0, 2) == 0 ? FuzzSupport.Ecu : "OTHER";
            Assert.False(string.IsNullOrWhiteSpace(interpreter.DidName(did, ecu).Text));
            foreach (var value in interpreter.DecodeDid(did, record, ecu))
            {
                FuzzSupport.AssertSane(value.Physical, "catalog value");
                FuzzSupport.AssertSane(value.Numeric, "catalog value");
            }
            interpreter.DecodeIoControl(did, (byte)random.Next(0, 256), record, random.Next(0, 2) == 0, ecu);
            Assert.False(string.IsNullOrWhiteSpace(interpreter.RoutineName(did, ecu).Text));
            interpreter.DtcText(random.Next(0, 0x1000000), ecu);
            Assert.False(string.IsNullOrWhiteSpace(interpreter.ServiceName((byte)random.Next(0, 256), (byte)random.Next(0, 256), ecu).Text));
            interpreter.NrcMeaning((byte)random.Next(0, 256), (byte)random.Next(0, 256), ecu);
            interpreter.SessionName((byte)random.Next(0, 256), ecu);
            interpreter.SecurityLevelName((byte)random.Next(0, 256), ecu);
            interpreter.PossibleJobs([((byte)random.Next(0, 256), random.Next(0, 2) == 0 ? null : random.Next(0, 0x10000))], ecu);
        }
    }

    private static string Describe(IReadOnlyList<IsoTpMessage> messages) =>
        string.Join("\n", messages.Select(m =>
            $"{m.Channel}|{m.Identifier:X}|{m.StartTimestampNanoseconds}|{m.IsComplete}|{m.TransportIssue}|{Convert.ToHexString(m.Payload)}|{string.Join(',', m.FrameIndices)}"));
}
