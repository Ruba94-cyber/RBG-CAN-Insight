using System.Globalization;
using RbgCanInsight.Diagnostics;
using RbgCanInsight.Domain;
using RbgCanInsight.DiagData;
using RbgCanInsight.Tests.Synthetic;
using Xunit;

namespace RbgCanInsight.Tests.R4.B;

/// <summary>Shared helpers of the R4-10 / R4-11 seeded random-input suites. Every suite uses fixed seeds, so a failure
/// reproduces exactly; iteration counts are chosen so the whole R4/B folder adds only a few seconds to a test run.</summary>
internal static class FuzzSupport
{
    public const string Ecu = "SYNTH_ECU";

    public static byte[] Bytes(Random random, int length)
    {
        var data = new byte[length];
        random.NextBytes(data);
        return data;
    }

    /// <summary>Prefix byte(s) followed by random bytes so that the total length is exactly <paramref name="length"/>
    /// (or the prefix length when that is longer).</summary>
    public static byte[] WithPrefix(Random random, int length, params byte[] prefix)
    {
        var data = new byte[Math.Max(length, prefix.Length)];
        random.NextBytes(data);
        prefix.CopyTo(data, 0);
        return data;
    }

    /// <summary>Text that a user would see must never expose a floating-point failure.</summary>
    public static void AssertSane(string? text, string context)
    {
        if (text is null) return;
        Assert.False(text.Contains("NaN", StringComparison.Ordinal), $"'NaN' in text of {context}: {text}");
        Assert.False(text.Contains("Infinity", StringComparison.OrdinalIgnoreCase), $"'Infinity' in text of {context}: {text}");
    }

    public static void AssertSane(double? value, string context) =>
        Assert.False(value is { } v && (double.IsNaN(v) || double.IsInfinity(v)), $"non-finite number in {context}: {value}");

    public static IsoTpMessage Message(uint id, byte[] payload, long time = 0, int frame = 0, int channel = 0) =>
        new(channel, id, false, time, time, [frame], payload, true, "");

    /// <summary>A catalog set with a few DIDs, a DTC and a routine from the synthetic CDD and ODX builders.</summary>
    public static IReadOnlyList<DidCatalog> Catalogs()
    {
        var cdd = new CddBuilder().Ecu(Ecu)
            .Did(0xF405, "Speed", 16, "km/h", 0.5)
            .Did(0xF190, "Identifier", 8)
            .Did(0x0100, "Wide", 32, "V", 0.001, -3)
            .Routine(0x0203, "Erase")
            .Dtc(0x123456, "Synthetic fault", "Text")
            .Load();
        var odx = new OdxBuilder().Ecu(Ecu)
            .Did(0xF410, "Temp", "degC", 0.1, -40)
            .Did(0x0200, "Counter")
            .Dtc(0x654321, "Synthetic odx fault")
            .Service(0x22, "ReadData")
            .ToCatalog();
        return [cdd, odx];
    }

    public static string Fingerprint(DecodedUdsOperation op)
    {
        var c = CultureInfo.InvariantCulture;
        var parts = new List<string>
        {
            op.ServiceId.ToString("X2", c), op.ServiceName, op.ObjectText, op.RequestSummary, op.ResponseSummary,
            op.NegativeResponseCode?.ToString("X2", c) ?? "-", op.NegativeResponseText, op.DidPayloadFullyDecoded.ToString()
        };
        parts.AddRange(op.Values.Select(v => $"{v.Path}|{v.Name}|{v.Raw}|{v.Physical}|{v.Unit}|{v.Meaning}|{v.NumericValue?.ToString("R", c)}"));
        parts.AddRange(op.Dtcs.Select(d => $"{d.Code}|{d.CodeText}|{d.Name}|{d.StatusText}|{d.ExtraData}"));
        parts.AddRange(op.DtcRecords.Select(r => r.SummaryText));
        return string.Join("\n", parts);
    }

    public static void AssertSane(DecodedUdsOperation op, string context)
    {
        AssertSane(op.ServiceName, context + " ServiceName");
        AssertSane(op.ObjectText, context + " ObjectText");
        AssertSane(op.RequestSummary, context + " RequestSummary");
        AssertSane(op.ResponseSummary, context + " ResponseSummary");
        AssertSane(op.NegativeResponseText, context + " NegativeResponseText");
        foreach (var v in op.Values)
        {
            AssertSane(v.Raw, context + " value raw");
            AssertSane(v.Physical, context + " value physical");
            AssertSane(v.Meaning, context + " value meaning");
            AssertSane(v.NumericValue, context + " value number");
        }
        foreach (var d in op.Dtcs) { AssertSane(d.CodeText, context); AssertSane(d.Name, context); AssertSane(d.StatusText, context); AssertSane(d.ExtraData, context); }
        foreach (var r in op.DtcRecords) AssertSane(r.SummaryText, context + " dtc record");
    }
}

internal static class FrameFuzz
{
    private static readonly uint[] DiagIds = [0x7E0, 0x7E8, 0x7DF, 0x7E1, 0x7E9, 0x7A0, 0x7A8];
    private static readonly uint[] ExtendedIds = [0x18DA00F1, 0x18DAF100, 0x18DB33F1, 0x18DAF110, 0x18FECA00, 0x18FECB00, 0x18EA00FF, 0x1CECFF00, 0x1CEBFF00];

    /// <summary>Random capture: diagnostic identifiers mixed with noise, ISO-TP shaped payloads, J1939 ids, CAN FD lengths up
    /// to 64, duplicate and non-monotonic time stamps and channels 0..7.</summary>
    public static List<CanFrame> RandomTrace(Random random, int count)
    {
        var frames = new List<CanFrame>(count);
        long time = 1_000_000_000;
        for (var i = 0; i < count; i++)
        {
            switch (random.Next(0, 10))
            {
                case 0: break;                                 // duplicate time stamp
                case 1: time -= random.Next(0, 5_000_000); break; // non-monotonic
                case 2: time += random.Next(0, 2_000_000_000); break; // large gap
                default: time += random.Next(0, 3_000_000); break;
            }
            var extended = random.Next(0, 5) == 0;
            var id = random.Next(0, 4) switch
            {
                0 => (uint)random.Next(0, 0x800),
                1 when extended => ExtendedIds[random.Next(ExtendedIds.Length)],
                _ => DiagIds[random.Next(DiagIds.Length)]
            };
            if (!extended && id > 0x7FF) extended = true;
            var flags = extended ? CanFrameFlags.Extended : CanFrameFlags.None;
            var fd = random.Next(0, 8) == 0;
            if (fd) flags |= CanFrameFlags.FlexibleDataRate | (random.Next(0, 2) == 0 ? CanFrameFlags.BitRateSwitch : 0);
            if (random.Next(0, 40) == 0) flags |= CanFrameFlags.Transmit;
            var length = fd ? random.Next(0, 65) : random.Next(0, 9);
            var payload = IsoTpShaped(random, length);
            if (random.Next(0, 60) == 0) { flags |= CanFrameFlags.Error; }
            frames.Add(new CanFrame(random.Next(0, 8), id, payload, time, flags, i + 1));
        }
        return frames;
    }

    /// <summary>First byte chosen so that single, first, consecutive and flow-control PCI types all occur.</summary>
    public static byte[] IsoTpShaped(Random random, int length)
    {
        var data = FuzzSupport.Bytes(random, length);
        if (length == 0) return data;
        switch (random.Next(0, 8))
        {
            case 0: data[0] = (byte)random.Next(0, 16); break;                       // single frame
            case 1: data[0] = (byte)(0x10 | random.Next(0, 16)); break;              // first frame
            case 2: data[0] = (byte)(0x20 | random.Next(0, 16)); break;              // consecutive frame
            case 3: data[0] = (byte)(0x30 | random.Next(0, 4)); break;               // flow control
            case 4 when length > 1:
                data[0] = (byte)Math.Min(length - 1, 7);
                data[1] = (byte)(new byte[] { 0x10, 0x22, 0x19, 0x27, 0x2E, 0x31, 0x34, 0x36, 0x37, 0x3E, 0x7F, 0x62, 0x59, 0x50, 0x29, 0x14, 0x85 }[random.Next(17)]);
                break;
        }
        return data;
    }

    public static int ValidIndexCount(IEnumerable<int> indices, int frameCount) =>
        indices.Count(i => i >= 0 && i < frameCount);
}
