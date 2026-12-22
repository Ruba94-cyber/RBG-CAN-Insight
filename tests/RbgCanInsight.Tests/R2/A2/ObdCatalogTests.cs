using RbgCanInsight.Diagnostics.Obd;
using RbgCanInsight.Tests.Synthetic;
using Xunit;

namespace RbgCanInsight.Tests.R2.A2;

public sealed class ObdCatalogTests
{
    private static ObdValue Mode01(byte pid, params byte[] data)
    {
        var b = new ObdBuilder().Request(0x01, pid).Response([0x41, pid, .. data]);
        var tx = Assert.Single(ObdDecoder.Decode(b.Frames));
        return Assert.Single(Assert.Single(tx.Responses).Values);
    }

    public static IEnumerable<object[]> Golden() =>
    [
        [(byte)0x14, new byte[] { 0x64, 0x80 }, 0.5, "V", "0.5 V, trim 0 %"],
        [(byte)0x1B, new byte[] { 0xC8, 0xFF }, 1.0, "V", "1 V, trim not used"],
        [(byte)0x22, new byte[] { 0x01, 0x00 }, 20.224, "kPa", null!],
        [(byte)0x23, new byte[] { 0x00, 0x64 }, 1000, "kPa", null!],
        [(byte)0x24, new byte[] { 0x80, 0x00, 0x00, 0x00 }, 1.0, "λ", "λ 1, 0 V"],
        [(byte)0x2B, new byte[] { 0x40, 0x00, 0x80, 0x00 }, 0.5, "λ", "λ 0.5, 4 V"],
        [(byte)0x2C, new byte[] { 0xFF }, 100, "%", null!],
        [(byte)0x2D, new byte[] { 0x00 }, -100, "%", null!],
        [(byte)0x2E, new byte[] { 0x00 }, 0, "%", null!],
        [(byte)0x30, new byte[] { 0x05 }, 5, "count", null!],
        [(byte)0x32, new byte[] { 0xFF, 0xFC }, -1, "Pa", null!],
        [(byte)0x34, new byte[] { 0x80, 0x00, 0x80, 0x00 }, 1.0, "λ", "λ 1, 0 mA"],
        [(byte)0x3B, new byte[] { 0x80, 0x00, 0x7F, 0x00 }, 1.0, "λ", "λ 1, -1 mA"],
        [(byte)0x3C, new byte[] { 0x0F, 0xA0 }, 360, "°C", null!],
        [(byte)0x3F, new byte[] { 0x00, 0x00 }, -40, "°C", null!],
        [(byte)0x44, new byte[] { 0x80, 0x00 }, 1.0, "λ", null!],
        [(byte)0x47, new byte[] { 0xFF }, 100, "%", null!],
        [(byte)0x48, new byte[] { 0x00 }, 0, "%", null!],
        [(byte)0x4B, new byte[] { 0xFF }, 100, "%", null!],
        [(byte)0x4C, new byte[] { 0x80 }, 100.0 * 128 / 255, "%", null!],
        [(byte)0x4D, new byte[] { 0x01, 0x00 }, 256, "min", null!],
        [(byte)0x4E, new byte[] { 0x00, 0x3C }, 60, "min", null!],
        [(byte)0x52, new byte[] { 0xFF }, 100, "%", null!],
        [(byte)0x53, new byte[] { 0x00, 0xC8 }, 1, "kPa", null!],
        [(byte)0x54, new byte[] { 0x80, 0x00 }, 1, "Pa", null!],
        [(byte)0x55, new byte[] { 0x80, 0xC0 }, 0, "%", "0 % / 50 %"],
        [(byte)0x58, new byte[] { 0x00, 0x80 }, -100, "%", "-100 % / 0 %"],
        [(byte)0x59, new byte[] { 0x00, 0x0A }, 100, "kPa", null!],
        [(byte)0x5A, new byte[] { 0xFF }, 100, "%", null!],
        [(byte)0x5B, new byte[] { 0x00 }, 0, "%", null!],
        [(byte)0x61, new byte[] { 0x7D }, 0, "%", null!],
        [(byte)0x62, new byte[] { 0xFA }, 125, "%", null!],
        [(byte)0x63, new byte[] { 0x03, 0xE8 }, 1000, "Nm", null!],
        [(byte)0x8D, new byte[] { 0xFF }, 100, "%", null!],
        [(byte)0x8E, new byte[] { 0x00 }, -125, "%", null!],
    ];

    [Theory]
    [MemberData(nameof(Golden))]
    public void GoldenVector(byte pid, byte[] data, double expected, string unit, string? text)
    {
        var v = Mode01(pid, data);
        Assert.True(v.IsKnown);
        Assert.Equal(expected, v.NumericValue!.Value, 3);
        Assert.Equal(unit, v.Unit);
        if (text is not null) Assert.Equal(text, v.Text);
    }

    [Fact]
    public void ObdStandardAndFuelTypeAreNamed()
    {
        Assert.Equal("EOBD (Europe)", Mode01(0x1C, 0x06).Text);
        Assert.Equal("World Wide Harmonized OBD (WWH OBD)", Mode01(0x1C, 21).Text);
        Assert.StartsWith("unknown", Mode01(0x1C, 200).Text);
        Assert.Equal("diesel", Mode01(0x51, 4).Text);
        Assert.Equal("hybrid regenerative", Mode01(0x51, 22).Text);
    }

    [Fact]
    public void SensorPresenceAndSecondaryAir()
    {
        Assert.Equal("B1S1, B1S2, B2S1", Mode01(0x13, 0x13).Text);
        Assert.Equal("B1S1, B4S1", Mode01(0x1D, 0x41).Text);
        Assert.Equal("downstream of catalytic converter", Mode01(0x12, 0x02).Text);
        Assert.StartsWith("unknown", Mode01(0x12, 0x03).Text);
        Assert.Equal("PTO active", Mode01(0x1E, 0x01).Text);
    }

    [Fact]
    public void MonitorStatusThisDriveCycleIgnoresReservedByteA()
    {
        // A = 0xFF is reserved; B = 0x07 spark; C = 0x01 catalyst supported; D = 0x01 catalyst not complete
        var v = Mode01(0x41, 0xFF, 0x07, 0x01, 0x01);
        Assert.Contains(v.Readiness!.Incomplete, m => m.Name == "Catalyst");
        Assert.Equal(1, v.NumericValue);
        Assert.DoesNotContain("MIL", v.Text);
    }

    [Fact]
    public void MultiSensorCompositePids()
    {
        Assert.Contains("sensor A 32 g/s", Mode01(0x66, 0x01, 0x04, 0x00, 0, 0).Text);
        Assert.Contains("sensor B n/a", Mode01(0x66, 0x01, 0x04, 0x00, 0, 0).Text);
        Assert.Equal("sensor 1 50 °C, sensor 2 n/a", Mode01(0x67, 0x01, 90, 0).Text);
        Assert.Contains("point 4 0 %", Mode01(0x64, 125, 130, 135, 140, 125).Text);
        Assert.Contains("bank 1 sensor 1 300 ppm", Mode01(0x83, 0x01, 0x01, 0x2C, 0, 0).Text);
    }

    [Fact]
    public void UnknownPidsStayRawAndSupportedBitmapInterplay()
    {
        var v = Mode01(0x5F, 0x07);
        Assert.False(v.IsKnown);
        var unknown = Mode01(0xE0, 0x01, 0x02);
        Assert.False(unknown.IsKnown);
        // supported-PID bitmap for [21-40]: PID 0x24 and 0x3C present
        var s = Mode01(0x20, 0x10, 0x00, 0x00, 0x10);
        Assert.Contains(0x24, s.SupportedPids!);
        Assert.Contains(0x3C, s.SupportedPids!);
        foreach (var pid in s.SupportedPids!)
            Assert.True(ObdPidCatalog.TryGet(1, (byte)pid, out _), $"PID {pid:X2} in bitmap should be known");
    }

    [Fact]
    public void FreezeFrameUsesExtendedPids()
    {
        var b = new ObdBuilder().Request(0x02, 0x3C, 0x00).Response(0x42, 0x3C, 0x00, 0x0F, 0xA0);
        var tx = Assert.Single(ObdDecoder.Decode(b.Frames));
        var v = Assert.Single(Assert.Single(tx.Responses).Values);
        Assert.Equal(360, v.NumericValue);
    }

    [Fact]
    public void TruncatedExtendedPidIsFlagged()
    {
        var b = new ObdBuilder().Request(0x01, 0x24).Response(0x41, 0x24, 0x80, 0x00);
        var tx = Assert.Single(ObdDecoder.Decode(b.Frames));
        var r = Assert.Single(tx.Responses);
        Assert.NotEqual("", r.Issue);
        Assert.Contains("Truncated", Assert.Single(r.Values).Issue);
    }

    [Fact]
    public void Mode09MessageCountsAndMonitorTracking()
    {
        var b = new ObdBuilder().Request(0x09, 0x01).Response(0x49, 0x01, 0x05);
        var v = Assert.Single(Assert.Single(Assert.Single(ObdDecoder.Decode(b.Frames)).Responses).Values);
        Assert.Equal(5, v.NumericValue);
        Assert.True(ObdPidCatalog.TryGet(9, 0x14, out _));
        var c = new ObdBuilder().Request(0x09, 0x14).Response(0x49, 0x14, 0x01, 0x02);
        var v2 = Assert.Single(Assert.Single(Assert.Single(ObdDecoder.Decode(c.Frames)).Responses).Values);
        Assert.True(v2.IsKnown);
        Assert.Equal("0102", v2.Text);
    }
}
