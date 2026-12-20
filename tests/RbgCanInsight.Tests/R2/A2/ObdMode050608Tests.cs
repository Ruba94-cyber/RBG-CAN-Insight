using RbgCanInsight.Diagnostics.Obd;
using RbgCanInsight.Tests.Synthetic;
using Xunit;

namespace RbgCanInsight.Tests.R2.A2;

public sealed class ObdMode050608Tests
{
    [Fact]
    public void Mode06DecodesRecordsWithLimitsPassAndFail()
    {
        // OBDMID 0x21 catalyst bank 1, TID 0x80 (manufacturer), UASID 0x0B (0.001 V): value 1500 (1.5 V)
        // min 1000 max 2000 -> pass; second record value 2500 -> above maximum.
        byte[] rec1 = [0x21, 0x80, 0x0B, 0x05, 0xDC, 0x03, 0xE8, 0x07, 0xD0];
        byte[] rec2 = [0x21, 0x81, 0x0B, 0x09, 0xC4, 0x03, 0xE8, 0x07, 0xD0];
        var b = new ObdBuilder().Request(0x06, 0x21).Response([0x46, .. rec1, .. rec2]);
        var tx = Assert.Single(ObdDecoder.Decode(b.Frames));
        Assert.Equal(ObdOutcome.Positive, tx.Outcome);
        var values = Assert.Single(tx.Responses).Values;
        Assert.Equal(2, values.Count);
        var t1 = values[0].Test!;
        Assert.Equal("Catalyst monitor bank 1", t1.MonitorName);
        Assert.Equal(1.5, t1.Value!.Value, 6);
        Assert.Equal(1.0, t1.Min!.Value, 6);
        Assert.Equal(2.0, t1.Max!.Value, 6);
        Assert.Equal("V", t1.Unit);
        Assert.StartsWith("pass", t1.Verdict);
        Assert.Contains("computed from the reported limits", t1.Verdict);
        Assert.StartsWith("fail (above maximum)", values[1].Test!.Verdict);
        Assert.Contains("Manufacturer test 0x80", values[0].Text);
    }

    [Fact]
    public void Mode06BelowMinimumAndSignedScaling()
    {
        // UASID 0x96 = signed 0.1 degC: value -50 (0xFFCE) min -20 (0xFFEC) max 100
        byte[] rec = [0x01, 0x01, 0x96, 0xFF, 0xCE, 0xFF, 0xEC, 0x00, 0x64];
        var b = new ObdBuilder().Request(0x06, 0x01).Response([0x46, .. rec]);
        var t = Assert.Single(Assert.Single(Assert.Single(ObdDecoder.Decode(b.Frames)).Responses).Values).Test!;
        Assert.Equal(-5.0, t.Value!.Value, 6);
        Assert.StartsWith("fail (below minimum)", t.Verdict);
    }

    [Fact]
    public void Mode06UnknownScalingStaysRaw()
    {
        byte[] rec = [0x01, 0x01, 0x7E, 0x00, 0x05, 0x00, 0x01, 0x00, 0x09];
        var b = new ObdBuilder().Request(0x06, 0x01).Response([0x46, .. rec]);
        var v = Assert.Single(Assert.Single(Assert.Single(ObdDecoder.Decode(b.Frames)).Responses).Values);
        Assert.False(v.Test!.UnitScalingKnown);
        Assert.Null(v.Test.Value);
        Assert.Contains("raw 5", v.Text);
        Assert.StartsWith("pass", v.Test.Verdict);
    }

    [Fact]
    public void Mode06SupportedMidBitmapAndTruncatedTail()
    {
        var b = new ObdBuilder().Request(0x06, 0x00).Response(0x46, 0x00, 0xC0, 0x00, 0x00, 0x01);
        var v = Assert.Single(Assert.Single(Assert.Single(ObdDecoder.Decode(b.Frames)).Responses).Values);
        Assert.Equal(new[] { 1, 2, 32 }, v.SupportedPids);

        var c = new ObdBuilder().Request(0x06, 0x21).Response(0x46, 0x21, 0x80, 0x0B, 0x00);
        var r = Assert.Single(Assert.Single(ObdDecoder.Decode(c.Frames)).Responses);
        Assert.False(Assert.Single(r.Values).IsKnown);
        Assert.Contains("Truncated", r.Issue);
    }

    [Fact]
    public void Mode06NegativeResponseAndPidMismatch()
    {
        var b = new ObdBuilder().Request(0x06, 0x21).Response(0x7F, 0x06, 0x12);
        var tx = Assert.Single(ObdDecoder.Decode(b.Frames));
        Assert.Equal(ObdOutcome.Negative, tx.Outcome);
        // a response for a different MID does not pair with the request
        byte[] rec = [0x22, 0x80, 0x01, 0x00, 0x01, 0x00, 0x00, 0x00, 0x02];
        var c = new ObdBuilder().Request(0x06, 0x21).Response([0x46, .. rec]);
        Assert.Equal(2, ObdDecoder.Decode(c.Frames).Count);
    }

    [Fact]
    public void Mode05O2TestResult()
    {
        var b = new ObdBuilder().Request(0x05, 0x01, 0x01).Response(0x45, 0x01, 0x01, 0xB4);
        var tx = Assert.Single(ObdDecoder.Decode(b.Frames));
        Assert.Equal((byte)5, tx.Mode);
        var v = Assert.Single(Assert.Single(tx.Responses).Values);
        Assert.Equal(0.9, v.NumericValue!.Value, 6);
        Assert.Equal("sensor 1: 0.9 V", v.Text);
        var t = new ObdBuilder().Request(0x05, 0x05, 0x01).Response(0x45, 0x05, 0x01, 0x0A);
        Assert.Equal(0.4, Assert.Single(Assert.Single(Assert.Single(ObdDecoder.Decode(t.Frames)).Responses).Values).NumericValue!.Value, 6);
    }

    [Fact]
    public void Mode05UnknownTidStaysRaw()
    {
        var b = new ObdBuilder().Request(0x05, 0x77, 0x01).Response(0x45, 0x77, 0x01, 0x10);
        var v = Assert.Single(Assert.Single(Assert.Single(ObdDecoder.Decode(b.Frames)).Responses).Values);
        Assert.False(v.IsKnown);
    }

    [Fact]
    public void Mode08RequestAndResponse()
    {
        var b = new ObdBuilder().Request(0x08, 0x01, 0x00, 0x01).Response(0x48, 0x01, 0x00, 0x01);
        var tx = Assert.Single(ObdDecoder.Decode(b.Frames));
        Assert.Equal((byte)8, tx.Mode);
        Assert.Equal(ObdOutcome.Positive, tx.Outcome);
        Assert.Equal((byte)1, tx.Pid);
        var v = Assert.Single(Assert.Single(tx.Responses).Values);
        Assert.True(v.IsKnown);
        Assert.Equal("0001", v.Text);
        Assert.Equal("Control of on-board system", ObdPidCatalog.ModeName(8));
    }

    [Fact]
    public void Mode08SupportedTidsAndUnknownTid()
    {
        var b = new ObdBuilder().Request(0x08, 0x00).Response(0x48, 0x00, 0x80, 0x00, 0x00, 0x00);
        var v = Assert.Single(Assert.Single(Assert.Single(ObdDecoder.Decode(b.Frames)).Responses).Values);
        Assert.Equal(new[] { 1 }, v.SupportedPids);
        var c = new ObdBuilder().Request(0x08, 0x55).Response(0x48, 0x55, 0x01);
        Assert.False(Assert.Single(Assert.Single(Assert.Single(ObdDecoder.Decode(c.Frames)).Responses).Values).IsKnown);
    }

    [Fact]
    public void UdsTrafficOnObdIdsIsNotClassifiedAsObd()
    {
        var b = new ObdBuilder().Send(0x7E0, [0x10, 0x03]).Send(0x7E8, [0x50, 0x03, 0x00, 0x32, 0x01, 0xF4]);
        Assert.Empty(ObdDecoder.Decode(b.Frames));
    }
}
