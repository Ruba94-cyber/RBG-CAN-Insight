using System.Text;
using RbgCanInsight.Analysis.E2E;
using RbgCanInsight.Analysis.Events;
using RbgCanInsight.Analysis.Projects;
using RbgCanInsight.Dbc;
using RbgCanInsight.Domain;
using RbgCanInsight.Tests.Synthetic;
using Xunit;
using static RbgCanInsight.Tests.Events.B1.B1TestSupport;

namespace RbgCanInsight.Tests.R2.C1;

public sealed class E2eProfilesTests
{
    private static readonly byte[] Check = Encoding.ASCII.GetBytes("123456789");

    // ------------------------------------------------------------------ CRC check strings

    [Fact]
    public void Crc32P4_CheckString() => Assert.Equal(E2eCrc.Crc32P4Check, E2eCrc.Crc32P4(Check));

    [Fact]
    public void Crc64_CheckString() => Assert.Equal(E2eCrc.Crc64Check, E2eCrc.Crc64(Check));

    [Fact]
    public void Crc16_CheckString() => Assert.Equal(E2eCrc.Crc16Check, E2eCrc.Crc16_1021(Check));

    [Fact]
    public void Crc8H2F_CheckString() => Assert.Equal(E2eCrc.Crc8H2FCheck, E2eCrc.Crc8_2F(Check));

    [Fact]
    public void ReflectedPolynomials_AreTheBitReversalOfTheNormalOnes()
    {
        static ulong Reverse(ulong value, int bits)
        {
            ulong r = 0;
            for (var i = 0; i < bits; i++) { r = (r << 1) | (value & 1); value >>= 1; }
            return r;
        }
        Assert.Equal(E2eCrc.Crc32P4ReflectedPolynomial, (uint)Reverse(E2eCrc.Crc32P4Polynomial, 32));
        Assert.Equal(E2eCrc.Crc64ReflectedPolynomial, Reverse(E2eCrc.Crc64Polynomial, 64));
    }

    // ------------------------------------------------------------------ checker on the new profiles

    private static E2eConfig[] AllConfigs() =>
    [
        E2eConfig.P04(0, 0x100, false, 0x12345678, 16),
        E2eConfig.P06(0, 0x100, false, 0xBEEF, 8),
        E2eConfig.P07(0, 0x100, false, 0x0A0B0C0D, 28),
        E2eConfig.P11(0, 0x100, false, 0x0123),
        E2eConfig.P11(0, 0x100, false, 0x0123, E2eP11DataIdMode.Nibble),
    ];

    private static List<E2eFrame> Stream(E2eConfig c, IEnumerable<long> counters, Action<byte[], int>? tamper = null)
    {
        var list = new List<E2eFrame>();
        var i = 0;
        foreach (var counter in counters)
        {
            var data = E2eProtector.Protect(c, [0x11, 0x22, 0x33, 0x44, 0x55, 0x66], counter);
            tamper?.Invoke(data, i);
            list.Add(new E2eFrame(c.Channel, c.Id, c.Extended, i * 0.01, data));
            i++;
        }
        return list;
    }

    public static IEnumerable<object[]> ProfileIndexes() => Enumerable.Range(0, 5).Select(i => new object[] { i });

    [Theory, MemberData(nameof(ProfileIndexes))]
    public void GoodSequence_AllOk_AndWraps(int index)
    {
        var c = AllConfigs()[index];
        var wrap = c.Profile switch { E2eProfile.P11 => 15, E2eProfile.P06 => 256, _ => 40 };
        var counters = Enumerable.Range(0, 40).Select(i => (long)(i % wrap));
        var report = E2eChecker.Check(Stream(c, counters), [c]);
        Assert.Null(report.ConfigError);
        var s = Assert.Single(report.Summaries);
        Assert.Equal(40, s.Ok + (s.FrameCount - s.Ok - s.WrongCrc)); // no CRC errors
        Assert.Equal(0, s.WrongCrc);
        Assert.Equal(0, s.WrongSequence);
        Assert.Equal(0, s.OtherErrors);
        Assert.Equal(40, s.Ok);
    }

    [Theory, MemberData(nameof(ProfileIndexes))]
    public void SingleBitFlip_InPayload_IsWrongCrc(int index)
    {
        var c = AllConfigs()[index];
        var s = Assert.Single(E2eChecker.Check(Stream(c, Enumerable.Range(0, 10).Select(i => (long)i),
            (d, i) => { if (i == 5) d[^1] ^= 0x01; }), [c]).Summaries);
        Assert.Equal(1, s.WrongCrc);
        Assert.Equal(5, s.FirstFailingFrameIndex);
    }

    [Fact]
    public void P04_CounterWrapsAt16Bits_AndJumpAndRepeatAreFlagged()
    {
        var c = E2eConfig.P04(0, 0x100, false, 7, 16);
        var s = Assert.Single(E2eChecker.Check(Stream(c, [65534, 65535, 0, 1]), [c]).Summaries);
        Assert.Equal(4, s.Ok);
        s = Assert.Single(E2eChecker.Check(Stream(c, [10, 11, 11, 12, 20]), [c]).Summaries);
        Assert.Equal(1, s.Repeated);
        Assert.Equal(1, s.WrongSequence);
    }

    [Fact]
    public void P07_32BitCounter_FullWidthIsReported()
    {
        var c = E2eConfig.P07(0, 0x100, false, 1, 28);
        var report = E2eChecker.Check(Stream(c, [uint.MaxValue - 1, uint.MaxValue, 0]), [c]);
        var s = Assert.Single(report.Summaries);
        Assert.Equal(3, s.Ok);
        Assert.Equal((long)uint.MaxValue, s.Results[1].CounterWide);
        Assert.NotEqual(0UL, s.Results[0].ReceivedCrcWide >> 32); // 64-bit CRC kept
    }

    [Fact]
    public void P04_HeaderDataIdMismatch_IsWrongDataId()
    {
        var c = E2eConfig.P04(0, 0x100, false, 0x12345678, 16);
        var other = E2eConfig.P04(0, 0x100, false, 0x11111111, 16);
        var frames = Stream(other, [1, 2]); // valid for another data ID: CRC is fine, ID differs
        var s = Assert.Single(E2eChecker.Check(frames, [c]).Summaries);
        Assert.Equal(2, s.OtherErrors);
        Assert.Equal(E2eStatus.WrongDataId, s.Results[0].Status);
    }

    [Fact]
    public void P06_DataIdIsConfigurationOnly_WrongIdMeansWrongCrc()
    {
        var c = E2eConfig.P06(0, 0x100, false, 0xBEEF, 8);
        var wrong = E2eConfig.P06(0, 0x100, false, 0xBEE0, 8);
        var s = Assert.Single(E2eChecker.Check(Stream(wrong, [1, 2]), [c]).Summaries);
        Assert.Equal(2, s.WrongCrc);
    }

    [Fact]
    public void HeaderLengthMismatch_IsReported()
    {
        var shortConfig = E2eConfig.P04(0, 0x100, false, 5, 16);
        var longConfig = E2eConfig.P04(0, 0x100, false, 5, 24);
        var frames = Stream(shortConfig, [1]).Select(f => f with { Data = [.. f.Data, .. new byte[8]] }).ToList();
        // The 24 byte frame still carries length 16 in its header, but the CRC covers 16 bytes only.
        var s = Assert.Single(E2eChecker.Check(frames, [longConfig]).Summaries);
        Assert.True(s.Results[0].Status is E2eStatus.WrongCrc or E2eStatus.WrongHeaderLength);
        var onlyLength = Stream(longConfig, [1]);
        Assert.Equal(E2eStatus.Ok, Assert.Single(E2eChecker.Check(onlyLength, [longConfig]).Summaries).Results[0].Status);
    }

    [Fact]
    public void P11_NibbleModeChecksTheDataIdNibble_AndCounter15IsInvalid()
    {
        var c = E2eConfig.P11(0, 0x100, false, 0x0123, E2eP11DataIdMode.Nibble);
        var wrongNibble = E2eConfig.P11(0, 0x100, false, 0x0523, E2eP11DataIdMode.Nibble);
        var s = Assert.Single(E2eChecker.Check(Stream(wrongNibble, [1, 2]), [c]).Summaries);
        Assert.NotEqual(0, s.WrongCrc + s.OtherErrors); // the nibble and the CRC input differ only in the nibble
        s = Assert.Single(E2eChecker.Check(Stream(c, [13, 14, 15, 0]), [c]).Summaries);
        Assert.Equal(1, s.OtherErrors);
        Assert.Equal(E2eStatus.InvalidCounter, s.Results[2].Status);
    }

    [Fact]
    public void ConfigValidation_RejectsHeadersThatDoNotFit()
    {
        Assert.NotNull(E2eChecker.Validate(E2eConfig.P07(0, 1, false, 1, 16)));
        Assert.NotNull(E2eChecker.Validate(E2eConfig.P04(0, 1, false, 1, 16, headerByteOffset: 8)));
        Assert.Null(E2eChecker.Validate(E2eConfig.P04(0, 1, false, 1, 24, headerByteOffset: 8)));
    }

    [Fact]
    public void P04_WithHeaderOffset_CoversTheBytesAroundTheHeader()
    {
        var c = E2eConfig.P04(0, 0x100, false, 9, 24, headerByteOffset: 4);
        var good = Stream(c, [1, 2]);
        Assert.Equal(2, Assert.Single(E2eChecker.Check(good, [c]).Summaries).Ok);
        var bad = Stream(c, [1, 2], (d, i) => { if (i == 1) d[0] ^= 0x80; }); // byte before the header
        Assert.Equal(1, Assert.Single(E2eChecker.Check(bad, [c]).Summaries).WrongCrc);
    }

    // ------------------------------------------------------------------ old profiles unchanged

    [Fact]
    public void OldProfiles_StillOkAndByteIdenticalCrcFunctions()
    {
        foreach (var c in new[]
                 {
                     E2eConfig.P01(0, 0x100, false, 0x1234), E2eConfig.P02(0, 0x100, false, new byte[16]),
                     E2eConfig.P05(0, 0x100, false, 0x4321)
                 })
        {
            var s = Assert.Single(E2eChecker.Check(Stream(c, Enumerable.Range(0, 14).Select(i => (long)i)), [c]).Summaries);
            Assert.Equal(14, s.Ok);
            Assert.All(s.Results, r => Assert.Equal(r.ReceivedCrc, (uint)r.ReceivedCrcWide));
        }
        Assert.Equal((byte)0x4B, E2eCrc.Crc8_1D(Check));
        Assert.Equal((byte)0xDF, E2eCrc.Crc8_2F(Check));
    }

    // ------------------------------------------------------------------ event detector

    private static List<CanFrame> ToCan(IEnumerable<E2eFrame> frames, int channel = 0) =>
        frames.Select((f, i) => new CanFrame(channel, f.Id, f.Data, (long)(f.TimestampSeconds * 1e9),
            f.Extended ? CanFrameFlags.Extended : CanFrameFlags.None, i + 1)).ToList();

    private static VehicleEventServices WithConfigs(params E2eConfig[] configs) =>
        VehicleEventServices.Empty.With(new E2eEventSettings { Configs = configs });

    private static readonly E2eEventDetector Detector = new();

    [Fact]
    public void Detector_IsRegistered() => AssertRegistered<E2eEventDetector>(VehicleEventSlots.E2e);

    [Fact]
    public void NoConfiguration_NoEvents()
    {
        var c = E2eConfig.P04(0, 0x100, false, 1, 16);
        Assert.Empty(Run(Detector, ToCan(Stream(c, [1, 2, 3]))));
        Assert.Empty(Run(Detector, [], WithConfigs(c)));
    }

    [Fact]
    public void GoodStream_NoEvents()
    {
        var c = E2eConfig.P04(0, 0x100, false, 1, 16);
        Assert.Empty(Run(Detector, ToCan(Stream(c, Enumerable.Range(0, 50).Select(i => (long)i))), WithConfigs(c)));
    }

    [Fact]
    public void CrcErrorsInARun_AreOneEventWithCount()
    {
        var c = E2eConfig.P06(0, 0x100, false, 3, 8);
        var frames = ToCan(Stream(c, Enumerable.Range(0, 20).Select(i => (long)i), (d, i) => { if (i is >= 5 and <= 8) d[7] ^= 0xFF; }));
        var e = Assert.Single(Run(Detector, frames, WithConfigs(c)));
        Assert.Equal(E2eEventDetector.CrcKind, e.KindId);
        Assert.Equal(VehicleEventSeverity.Error, e.Severity);
        Assert.Contains("4 consecutive", e.Description);
        Assert.Equal([5, 8], e.FrameIndices);
    }

    [Fact]
    public void CounterJumpRepeatAndLoss_AreSeparateKinds()
    {
        var c = E2eConfig.P04(0, 0x100, false, 3, 16) with { MaxDeltaCounter = 2 };
        var frames = ToCan(Stream(c, [1, 2, 2, 3, 5, 9]));
        var kinds = Run(Detector, frames, WithConfigs(c)).Select(e => e.KindId).ToList();
        Assert.Equal([E2eEventDetector.CounterRepeatKind, E2eEventDetector.FramesLostKind, E2eEventDetector.CounterJumpKind], kinds);
    }

    [Fact]
    public void Timeout_IsReportedWhenAConfigDeclaresACycle()
    {
        var c = E2eConfig.P06(0, 0x100, false, 3, 8) with { CycleTimeSeconds = 0.01, TimeoutFactor = 2 };
        var frames = ToCan(Stream(c, [1, 2, 3])).Concat(ToCan(Stream(c, [4])).Select(f =>
            new CanFrame(0, f.Identifier, f.GetPayload(), 500_000_000L, f.Flags, 99))).ToList();
        Assert.Contains(Run(Detector, frames, WithConfigs(c)), e => e.KindId == E2eEventDetector.TimeoutKind);
    }

    [Fact]
    public void MixedProfilesOnDifferentMessages_AreCheckedIndependently()
    {
        var a = E2eConfig.P04(0, 0x100, false, 1, 16);
        var b = E2eConfig.P07(0, 0x200, false, 2, 28);
        var good = Stream(a, Enumerable.Range(0, 10).Select(i => (long)i));
        var bad = Stream(b, Enumerable.Range(0, 10).Select(i => (long)i), (d, i) => { if (i == 3) d[27] ^= 1; });
        var frames = ToCan(good).Concat(ToCan(bad)).OrderBy(f => f.TimestampNanoseconds).ThenBy(f => f.Identifier).ToList();
        var e = Assert.Single(Run(Detector, frames, WithConfigs(a, b)));
        Assert.Contains("0x200", e.Source);
        Assert.Contains("P07", e.Description);
    }

    [Fact]
    public void EventBudget_Caps()
    {
        var c = E2eConfig.P06(0, 0x100, false, 3, 8);
        var frames = ToCan(Stream(c, Enumerable.Range(0, 60).Select(i => (long)i), (d, i) => { if (i % 2 == 1) d[7] ^= 0xFF; }));
        var services = VehicleEventServices.Empty.With(new E2eEventSettings { Configs = [c], MaxEventsPerStream = 4 });
        Assert.Equal(4, Run(Detector, frames, services).Count);
    }

    [Fact]
    public void DbcDeclaredProfile_IsAutoDetected()
    {
        var cfg = E2eConfig.P04(0, 0x321, false, 0xAABBCCDD, 16);
        var message = new DbcMessage(0x321, "Brake", 16, "ESP", false, [],
            Attributes: [new DbcSourceAttribute("E2EProfile", "\"PROFILE_04\""), new DbcSourceAttribute("E2EDataID", "2864434397")]);
        var db = new DbcDatabase("Synthetic", new Dictionary<uint, DbcMessage> { [0x321] = message });
        var frames = ToCan(Stream(cfg with { Id = 0x321 }, Enumerable.Range(0, 10).Select(i => (long)i), (d, i) => { if (i == 4) d[0] ^= 1; }));
        var services = VehicleEventServices.Empty.With(new VehicleEventDatabases([db]));
        var e = Assert.Single(Run(Detector, frames, services));
        Assert.Contains("Brake", e.Description);
    }

    [Fact]
    public void DbcWithoutDataId_IsNotGuessed()
    {
        var message = new DbcMessage(0x321, "Brake", 8, "ESP", false, [],
            Attributes: [new DbcSourceAttribute("E2EProfile", "\"P01\"")]);
        Assert.Null(E2eEventDetector.FromDbcMessage(0, 0x321, false, message));
        Assert.Null(E2eEventDetector.FromDbcMessage(0, 1, false, new DbcMessage(1, "X", 8, "", false, [])));
    }

    [Fact]
    public void DbcLayoutFollowsCrcAndCounterSignals()
    {
        DbcSignal Sig(string n, int start, int len) => new(n, start, len, DbcByteOrder.Intel, false, 1, 0, 0, 0, "", "");
        var message = new DbcMessage(0x10, "M", 8, "", false, [Sig("Msg_CRC", 56, 8), Sig("Msg_AliveCounter", 52, 4)],
            Attributes: [new DbcSourceAttribute("E2EProfile", "1"), new DbcSourceAttribute("E2EDataID", "0x1A2B")]);
        var c = E2eEventDetector.FromDbcMessage(0, 0x10, false, message)!;
        Assert.Equal(E2eProfile.P01, c.Profile);
        Assert.Equal(56, c.CrcBitOffset);
        Assert.Equal(52, c.CounterBitOffset);
        Assert.Equal(0x1A2B, c.DataId);
    }

    [Fact]
    public void Cancellation_Determinism_AndPipeline()
    {
        var c = E2eConfig.P06(0, 0x100, false, 3, 8);
        var frames = ToCan(Stream(c, Enumerable.Range(0, 9000).Select(i => (long)(i % 256)), (d, i) => { if (i == 7) d[7] ^= 1; }));
        AssertCancellable(Detector, frames, WithConfigs(c));
        AssertDeterministic(Detector, frames, WithConfigs(c));
        var result = VehicleEventPipeline.Default.Run(Context(frames, WithConfigs(c)), CancellationToken.None);
        Assert.Contains(result, e => e.KindId == E2eEventDetector.CrcKind && e.DetectorId == VehicleEventSlots.E2e);
    }

    // ------------------------------------------------------------------ persistence

    [Fact]
    public void Persistence_RoundTrips_AndOldProjectsGetDefaults()
    {
        var settings = new VehicleEventSettings
        {
            E2e = new E2eEventSettings { Configs = AllConfigs().Append(E2eConfig.P01(1, 0x55, true, 9)).ToArray(), MaxEventsPerStream = 7 }
        };
        var json = System.Text.Json.JsonSerializer.Serialize(ProjectVehicleEventSettings.FromSettings(settings));
        var back = ProjectVehicleEventSettings.ToSettings(System.Text.Json.JsonSerializer.Deserialize<ProjectVehicleEventSettings>(json));
        Assert.Equal(6, back.E2e.Configs.Count);
        Assert.Equal(7, back.E2e.MaxEventsPerStream);
        Assert.Equal(E2eProfile.P07, back.E2e.Configs[2].Profile);
        Assert.Equal(0x0A0B0C0Du, back.E2e.Configs[2].DataId32);
        Assert.Equal(E2eP11DataIdMode.Nibble, back.E2e.Configs[4].P11DataIdMode);

        Assert.Empty(ProjectVehicleEventSettings.ToSettings(new ProjectVehicleEventSettings()).E2e.Configs);
        var broken = new ProjectVehicleEventSettings
        {
            E2e = new ProjectE2eSettings { Configs = [new ProjectE2eConfig { Profile = "P99" }, new ProjectE2eConfig { Profile = "P07", PayloadLength = 8 }] }
        };
        Assert.Empty(ProjectVehicleEventSettings.ToSettings(broken).E2e.Configs);
    }

    [Fact]
    public void Composer_PutsE2eSettingsIntoTheServices()
    {
        var c = E2eConfig.P04(0, 1, false, 1, 16);
        var services = VehicleEventServicesComposer.Compose(new VehicleEventSettings { E2e = new E2eEventSettings { Configs = [c] } }, null, null, null);
        Assert.Single(services.Get<E2eEventSettings>()!.Configs);
        Assert.NotNull(VehicleEventServicesComposer.Compose(null, null, null, null).Get<E2eEventSettings>());
    }
}
