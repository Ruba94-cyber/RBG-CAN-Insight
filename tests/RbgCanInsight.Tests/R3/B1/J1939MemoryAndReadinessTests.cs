using RbgCanInsight.Analysis;
using RbgCanInsight.Tests.Synthetic;
using Xunit;

namespace RbgCanInsight.Tests.R3.B1;

/// <summary>R3-01 / R3-02: DM14-16 and DM24-26. The layouts are unverified; these tests prove round trips of the
/// documented layout, that nothing throws and that unknown content stays raw.</summary>
public sealed class J1939MemoryAndReadinessTests
{
    [Fact]
    public void Dm14_RoundTripsEveryFieldCombination()
    {
        var rng = new Random(20240601);
        for (var n = 0; n < 500; n++)
        {
            var command = rng.Next(0, 8);
            var pointer = rng.Next(0, 2);
            var length = rng.Next(0, 2048);
            var level = rng.Next(0, 16);
            var address = (uint)rng.Next(0, 0x1000000);
            var key = (ushort)rng.Next(0, 0x10000);
            var bytes = J1939Builder.Dm14(command, pointer, length, level, address, key);
            Assert.True(J1939MemoryAccessDecoders.TryDecodeDm14(bytes, out var d));
            Assert.Equal((J1939MemoryCommand)command, d!.Command);
            Assert.True(d.CommandKnown);
            Assert.Equal(pointer, d.PointerType);
            Assert.True(d.PointerTypeKnown);
            Assert.Equal(length, d.Length);
            Assert.Equal(level, d.UserLevel);
            Assert.Equal(address, d.Address);
            Assert.Equal(key, d.Key);
            Assert.Equal(bytes, d.Raw);
        }
    }

    [Fact]
    public void Dm14_UnknownCommandAndPointerStayRawWithVisibleReason()
    {
        var bytes = J1939Builder.Dm14(command: 9, pointerType: 3, 4, 1, 0x010203, 0xBEEF);
        Assert.True(J1939MemoryAccessDecoders.TryDecodeDm14(bytes, out var d));
        Assert.Equal(J1939MemoryCommand.Unknown, d!.Command);
        Assert.False(d.CommandKnown);
        Assert.Equal((byte)9, d.RawCommand);
        Assert.Contains("unknown command 9", d.CommandName);
        Assert.False(d.PointerTypeKnown);
        Assert.Contains("unknown pointer type 3", d.PointerTypeName);
        Assert.Equal(bytes, d.Raw);
        Assert.Contains("not verified", d.LayoutNote);
    }

    [Fact]
    public void Dm15_RoundTripsAndFlagsUnknownStatus()
    {
        var ok = J1939Builder.Dm15(0, 300, 0xFFFFFF, 0x5A);
        Assert.True(J1939MemoryAccessDecoders.TryDecodeDm15(ok, out var d));
        Assert.Equal("proceed", d!.StatusName);
        Assert.True(d.StatusKnown);
        Assert.Equal(300, d.Length);
        Assert.False(d.HasError);
        Assert.Equal((byte)0x5A, d.EdcpExtension);

        var failed = J1939Builder.Dm15(3, 1, 0x000102, 0);
        Assert.True(J1939MemoryAccessDecoders.TryDecodeDm15(failed, out var f));
        Assert.True(f!.HasError);
        Assert.Equal(0x000102u, f.ErrorIndicator);

        var odd = J1939Builder.Dm15(11, 1, 0xFFFFFF, 0);
        Assert.True(J1939MemoryAccessDecoders.TryDecodeDm15(odd, out var u));
        Assert.False(u!.StatusKnown);
        Assert.Contains("unknown status 11", u.StatusName);
    }

    [Fact]
    public void Dm16_KeepsBinaryDataUninterpretedAndExposesPaddingAndTruncation()
    {
        byte[] data = [0x01, 0x02, 0xFF, 0x00, 0x7E];
        Assert.True(J1939MemoryAccessDecoders.TryDecodeDm16(J1939Builder.Dm16(data, padTo: 8), out var d));
        Assert.Equal(data, d!.Data);
        Assert.Equal(2, d.PaddingBytes);
        Assert.True(d.LengthMatches);

        // Declared longer than present: reported, never padded out.
        Assert.True(J1939MemoryAccessDecoders.TryDecodeDm16(J1939Builder.Dm16(data, declared: 9), out var t));
        Assert.True(t!.Truncated);
        Assert.False(t.LengthMatches);
        Assert.Equal(data, t.Data);

        // Non-padding bytes beyond the declared length are kept as data.
        Assert.True(J1939MemoryAccessDecoders.TryDecodeDm16([2, 1, 2, 3, 4], out var extra));
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, extra!.Data);
        Assert.False(extra.LengthMatches);
    }

    [Fact]
    public void Dm24_DecodesSpnSupportAndIgnoresPadding()
    {
        var payload = J1939Builder.Dm24((110, 1, 0b00011), (520_000 & 0x7FFFF, 2, 0b00100), (91, 2, 0)).Concat(new byte[] { 0xFF, 0xFF, 0xFF, 0xFF }).ToArray();
        Assert.True(J1939ReadinessDecoders.TryDecodeDm24(payload, out var d));
        Assert.Equal(3, d!.Entries.Count);
        Assert.Equal(1, d.PaddingEntries);
        Assert.Equal(110, d.Entries[0].Spn);
        Assert.True(d.Entries[0].InExpandedFreezeFrame);
        Assert.True(d.Entries[0].InDataStream);
        Assert.False(d.Entries[0].InTestResults);
        Assert.Equal(520_000 & 0x7FFFF, d.Entries[1].Spn);
        Assert.True(d.Entries[1].InTestResults);
        Assert.Equal(2, d.Entries[1].DataLength);
        Assert.Equal(91, d.Entries[2].Spn);
        Assert.Contains("SPN 110", J1939ReadinessDecoders.Describe(d.Entries[0]));
    }

    [Fact]
    public void Dm24_RejectsTrailingNonPaddingBytes()
    {
        Assert.False(J1939ReadinessDecoders.TryDecodeDm24([1, 0, 0, 1, 0x12], out _));
        Assert.False(J1939ReadinessDecoders.TryDecodeDm24([], out _));
    }

    [Fact]
    public void Dm25_CarriesDtcAndOpaqueData()
    {
        var payload = J1939Builder.FreezeFrame(110, 3, 4, 0xAA, 0xBB, 0xCC);
        Assert.True(J1939ReadinessDecoders.TryDecodeDm25(payload, out var d));
        Assert.Equal(110, d!.Dtc.Spn);
        Assert.Equal(3, d.Dtc.Fmi);
        Assert.Equal(4, d.Dtc.OccurrenceCount);
        Assert.Equal(new byte[] { 0xAA, 0xBB, 0xCC }, d.Data);
        Assert.True(d.LengthMatches);
        Assert.False(J1939ReadinessDecoders.TryDecodeDm25([1, 2, 3], out _));
    }

    [Fact]
    public void Dm26_DecodesCountersAndKeepsStatusWordsRaw()
    {
        Assert.True(J1939ReadinessDecoders.TryDecodeDm26(J1939Builder.Dm26(3600, 12, 0x1234, 0xABCD), out var d));
        Assert.Equal(3600, d!.TimeSinceEngineStartSeconds);
        Assert.Equal(12, d.WarmUpsSinceClear);
        Assert.Equal((ushort)0x1234, d.StatusWord1);
        Assert.Equal((ushort)0xABCD, d.StatusWord2);

        Assert.True(J1939ReadinessDecoders.TryDecodeDm26([0xFF, 0xFF, 0xFF, 0xFF, 0, 0, 0, 0], out var na));
        Assert.Null(na!.TimeSinceEngineStartSeconds);
        Assert.Null(na.WarmUpsSinceClear);
    }

    [Fact]
    public void TruncatedPayloads_OfEveryLength0To12_NeverThrow()
    {
        for (var len = 0; len <= 12; len++)
        {
            var bytes = Enumerable.Range(0, len).Select(i => (byte)(0x10 + i)).ToArray();
            var ex = Record.Exception(() =>
            {
                J1939MemoryAccessDecoders.TryDecodeDm14(bytes, out var a);
                J1939MemoryAccessDecoders.TryDecodeDm15(bytes, out var b);
                J1939MemoryAccessDecoders.TryDecodeDm16(bytes, out var c);
                J1939ReadinessDecoders.TryDecodeDm24(bytes, out var d);
                J1939ReadinessDecoders.TryDecodeDm25(bytes, out var e);
                J1939ReadinessDecoders.TryDecodeDm26(bytes, out var f);
            });
            Assert.Null(ex);
            // Fixed-size messages only decode at exactly 8 bytes.
            Assert.Equal(len == 8, J1939MemoryAccessDecoders.TryDecodeDm14(bytes, out _));
            Assert.Equal(len == 8, J1939MemoryAccessDecoders.TryDecodeDm15(bytes, out _));
            Assert.Equal(len == 8, J1939ReadinessDecoders.TryDecodeDm26(bytes, out _));
            Assert.Equal(len >= 1, J1939MemoryAccessDecoders.TryDecodeDm16(bytes, out _));
        }
    }

    [Fact]
    public void RandomBytes_NeverThrow_AndDm14DecodeReEncodesToTheSameBytes()
    {
        var rng = new Random(7);
        for (var n = 0; n < 2000; n++)
        {
            var bytes = new byte[rng.Next(0, 40)];
            rng.NextBytes(bytes);
            var ex = Record.Exception(() =>
            {
                J1939MemoryAccessDecoders.TryDecodeDm14(bytes, out var a);
                J1939MemoryAccessDecoders.TryDecodeDm15(bytes, out var b);
                J1939MemoryAccessDecoders.TryDecodeDm16(bytes, out var c);
                J1939ReadinessDecoders.TryDecodeDm24(bytes, out var d);
                J1939ReadinessDecoders.TryDecodeDm25(bytes, out var e);
                J1939ReadinessDecoders.TryDecodeDm26(bytes, out var f);
            });
            Assert.Null(ex);
            if (bytes.Length == 8 && (bytes[0] & 0x0F) <= 7 && (bytes[0] & 0xC0) == 0 && (bytes[2] & 0x08) == 0)
            {
                Assert.True(J1939MemoryAccessDecoders.TryDecodeDm14(bytes, out var d14));
                Assert.Equal(bytes, J1939Builder.Dm14((int)d14!.RawCommand, d14.PointerType, d14.Length, d14.UserLevel, d14.Address, d14.Key));
            }
        }
    }

    [Fact]
    public void PgnsComeFromTheCatalog_AndRequestPgnsMatchTheDocumentedValues()
    {
        Assert.Equal(0xD900u, J1939MemoryAccessDecoders.RequestPgn("DM14"));
        Assert.Equal(0xD800u, J1939MemoryAccessDecoders.RequestPgn("DM15"));
        Assert.Equal(0xD700u, J1939MemoryAccessDecoders.RequestPgn("DM16"));
        Assert.Equal("DM14", J1939Catalog.TryDescribe(J1939MemoryAccessDecoders.Dm14Pgn)!.Acronym);
        Assert.Equal("DM15", J1939Catalog.TryDescribe(J1939MemoryAccessDecoders.Dm15Pgn)!.Acronym);
        Assert.Equal("DM16", J1939Catalog.TryDescribe(J1939MemoryAccessDecoders.Dm16Pgn)!.Acronym);
        Assert.Equal("DM24", J1939Catalog.TryDescribe(J1939Catalog.Dm24Pgn)!.Acronym);
        Assert.Equal("DM25", J1939Catalog.TryDescribe(J1939Catalog.Dm25Pgn)!.Acronym);
        Assert.Equal("DM26", J1939Catalog.TryDescribe(J1939Catalog.Dm26Pgn)!.Acronym);
        Assert.Throws<ArgumentOutOfRangeException>(() => J1939MemoryAccessDecoders.RequestPgn("DM99"));
    }
}
