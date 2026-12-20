using System.Text;
using RbgCanInsight.Diagnostics;
using RbgCanInsight.Domain;
using RbgCanInsight.Tests.Synthetic;
using Xunit;

namespace RbgCanInsight.Tests;

public sealed class EcuIdentityBuilderTests
{
    private const string Vin = "WXY12345678901234";

    private static byte[] A(string s) => Encoding.ASCII.GetBytes(s);

    private static byte[] Read(params int[] dids) => [0x22, .. dids.SelectMany(d => new[] { (byte)(d >> 8), (byte)d })];

    private static IReadOnlyList<IsoTpMessage> Messages(TraceBuilder b) => IsoTpReassembler.Reassemble(b.ToFrames());

    [Fact]
    public void SingleDidReads_BuildAnIdentitySheet()
    {
        var b = new TraceBuilder()
            .UdsExchange(0x7E0, 0x7E8, Read(0xF190), [0x62, 0xF1, 0x90, .. A(Vin)])
            .Advance(20)
            .UdsExchange(0x7E0, 0x7E8, Read(0xF189), [0x62, 0xF1, 0x89, .. A("SW 1.2.3")])
            .Advance(20)
            .UdsExchange(0x7E1, 0x7E9, Read(0xF18C), [0x62, 0xF1, 0x8C, .. A("SN-0001")]);
        var ids = EcuIdentityBuilder.Build(Messages(b));
        Assert.Equal(2, ids.Count);
        var engine = ids[0];
        Assert.Equal(0x7E8u, engine.ResponseIdentifier);
        Assert.Equal(0x7E0u, engine.RequestIdentifier);
        Assert.Equal(Vin, engine.Vin);
        Assert.Equal("SW 1.2.3", engine.Text(0xF189));
        Assert.Equal("SN-0001", ids[1].Text(0xF18C));
        Assert.Null(ids[1].Vin);
    }

    [Fact]
    public void MultiDidResponse_IsSplitUsingTheRequest()
    {
        var b = new TraceBuilder().UdsExchange(0x7E0, 0x7E8, Read(0xF190, 0xF189, 0xF18C),
            [0x62, 0xF1, 0x90, .. A(Vin), 0xF1, 0x89, .. A("V2.0"), 0xF1, 0x8C, .. A("SN9")]);
        var id = Assert.Single(EcuIdentityBuilder.Build(Messages(b)));
        Assert.Equal(Vin, id.Vin);
        Assert.Equal("V2.0", id.Text(0xF189));
        Assert.Equal("SN9", id.Text(0xF18C));
    }

    [Fact]
    public void ChangedValue_AfterUpdate_IsKeptWithBothValues()
    {
        var b = new TraceBuilder()
            .UdsExchange(0x7E0, 0x7E8, Read(0xF189), [0x62, 0xF1, 0x89, .. A("1.0")])
            .Advance(100)
            .UdsExchange(0x7E0, 0x7E8, Read(0xF189), [0x62, 0xF1, 0x89, .. A("1.0")])
            .Advance(100)
            .UdsExchange(0x7E0, 0x7E8, Read(0xF189), [0x62, 0xF1, 0x89, .. A("2.0")]);
        var entry = Assert.Single(EcuIdentityBuilder.Build(Messages(b))).Entries[0xF189];
        Assert.Equal(3, entry.ReadCount);
        Assert.Equal(2, entry.Values.Count);
        Assert.True(entry.Changed);
        Assert.Equal("2.0", entry.Latest.Text);
        var row = Assert.Single(EcuIdentityBuilder.ToRows(EcuIdentityBuilder.Build(Messages(b)), false));
        Assert.Contains("earlier: 1.0", row.Note);
    }

    [Fact]
    public void Rows_RedactSensitiveValues_OnRequest()
    {
        var b = new TraceBuilder()
            .UdsExchange(0x7E0, 0x7E8, Read(0xF190), [0x62, 0xF1, 0x90, .. A(Vin)])
            .Advance(10)
            .UdsExchange(0x7E0, 0x7E8, Read(0xF189), [0x62, 0xF1, 0x89, .. A("V2.0")]);
        var ids = EcuIdentityBuilder.Build(Messages(b));
        var redacted = EcuIdentityBuilder.ToRows(ids, true);
        Assert.DoesNotContain(redacted, r => r.Value.Contains("12345", StringComparison.Ordinal));
        Assert.Contains(redacted, r => r.Value == "WXY**************");
        Assert.Contains(redacted, r => r.Value == "V2.0");
        Assert.Contains(EcuIdentityBuilder.ToRows(ids, false), r => r.Value == Vin);
    }

    [Fact]
    public void ResponseWithoutRequest_UsesTheLeadingDid()
    {
        var b = new TraceBuilder().IsoTp(0x7E8, 0x7E0, [0x62, 0xF1, 0x90, .. A(Vin)]);
        Assert.Equal(Vin, Assert.Single(EcuIdentityBuilder.Build(Messages(b))).Vin);
    }

    [Fact]
    public void NegativeResponse_AndNonStandardDids_AreIgnored()
    {
        var b = new TraceBuilder()
            .UdsNegative(0x7E0, 0x7E8, Read(0xF190), 0x31)
            .Advance(10)
            .UdsExchange(0x7E0, 0x7E8, Read(0x1234), [0x62, 0x12, 0x34, 1, 2]);
        Assert.Empty(EcuIdentityBuilder.Build(Messages(b)));
    }

    [Fact]
    public void RequestTooOld_IsNotUsedToSplit()
    {
        // Two DIDs requested long ago, a single-DID answer arrives later: only the leading DID is trusted.
        var b = new TraceBuilder()
            .IsoTp(0x7E0, 0x7E8, Read(0xF190, 0xF189))
            .Advance(10_000)
            .IsoTp(0x7E8, 0x7E0, [0x62, 0xF1, 0x90, .. A(Vin)]);
        Assert.Equal(Vin, Assert.Single(EcuIdentityBuilder.Build(Messages(b))).Vin);
    }

    [Fact]
    public void DifferentChannels_AreSeparateEcus()
    {
        var b = new TraceBuilder();
        b.OnChannel(0).UdsExchange(0x7E0, 0x7E8, Read(0xF189), [0x62, 0xF1, 0x89, .. A("A")]).Advance(10);
        b.OnChannel(1).UdsExchange(0x7E0, 0x7E8, Read(0xF189), [0x62, 0xF1, 0x89, .. A("B")]);
        var ids = EcuIdentityBuilder.Build(Messages(b));
        Assert.Equal(2, ids.Count);
        Assert.Equal("A", ids[0].Text(0xF189));
        Assert.Equal("B", ids[1].Text(0xF189));
        Assert.Contains("CAN 1", ids[1].Label);
    }

    [Fact]
    public void IncompleteMessages_AreSkipped()
    {
        var frames = new TraceBuilder()
            .UdsExchange(0x7E0, 0x7E8, Read(0xF190), [0x62, 0xF1, 0x90, .. A(Vin)]).ToFrames();
        var truncated = frames.Take(frames.Count - 1).ToList(); // last consecutive frame missing
        Assert.Empty(EcuIdentityBuilder.Build(IsoTpReassembler.Reassemble(truncated)));
    }

    [Fact]
    public void SplitResponse_DropsUndelimitableRecords()
    {
        // Two DIDs requested, the first with variable length and the second's bytes missing from the data.
        var split = EcuIdentityBuilder.SplitResponse([0x62, 0xF1, 0x89, 0x41, 0x42, 0x43], [0xF189, 0xF18C]).ToArray();
        Assert.Empty(split);
        Assert.Empty(EcuIdentityBuilder.SplitResponse([0x62, 0xF1], []));
        Assert.Empty(EcuIdentityBuilder.SplitResponse([0x22, 0xF1, 0x90], []));
        Assert.Empty(EcuIdentityBuilder.SplitResponse([0x62, 0xF1, 0x90, 1], [0xF1, 0x91]));
    }

    [Fact]
    public void FixedLengthDid_FollowedByAnother_IsSplitWithoutSearching()
    {
        var split = EcuIdentityBuilder.SplitResponse(
            [0x62, 0xF1, 0x86, 0x03, 0xF1, 0x89, 0x41, 0x42], [0xF186, 0xF189]).ToArray();
        Assert.Equal(2, split.Length);
        Assert.Equal(new byte[] { 0x03 }, split[0].Data);
        Assert.Equal(new byte[] { 0x41, 0x42 }, split[1].Data);
    }

    [Fact]
    public void RequestedDids_IgnoreTrailingOddByte() =>
        Assert.Equal([0xF190, 0xF189], EcuIdentityBuilder.RequestedDids([0x22, 0xF1, 0x90, 0xF1, 0x89, 0x01]));

    [Fact]
    public void EmptyInput_GivesNoIdentities() => Assert.Empty(EcuIdentityBuilder.Build([]));
}
