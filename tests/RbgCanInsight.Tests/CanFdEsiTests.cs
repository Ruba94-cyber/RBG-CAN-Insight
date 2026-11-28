using RbgCanInsight.Domain;
using RbgCanInsight.TraceIO;
using Xunit;

namespace RbgCanInsight.Tests;

public sealed class CanFdEsiTests
{
    [Fact]
    public void TextExportWarningCountsAndNamesOmittedCanFlags()
    {
        var fd = new CanFrame(0, 0x100, [0x01, 0x02], 0,
            CanFrameFlags.FlexibleDataRate | CanFrameFlags.BitRateSwitch |
            CanFrameFlags.CanFdErrorStateKnown | CanFrameFlags.CanFdErrorPassive);
        var error = new CanFrame(0, 0, [], 1, CanFrameFlags.Error);
        var plain = new CanFrame(0, 0x101, [0x03], 2);

        Assert.Equal(2, TraceExporter.CountFramesWithUnrepresentedFlags(".csv", [fd, error, plain]));
        Assert.Equal(1, TraceExporter.CountOmittedFrames(".trc", [fd, error, plain]));
        Assert.Equal(1, TraceExporter.CountFramesWithUnrepresentedFlags(".trc", [fd, error, plain]));
        Assert.Contains("2 frame(s)", TraceExporter.DescribeUnrepresentedFlagsWarning(".csv", 2));
        Assert.Contains("omits all CAN flags", TraceExporter.DescribeUnrepresentedFlagsWarning(".csv", 2));
        Assert.Contains("BRS/ESI", TraceExporter.DescribeUnrepresentedFlagsWarning(".trc", 2));
        Assert.Equal(string.Empty, TraceExporter.DescribeUnrepresentedFlagsWarning(".trc", 0));
    }

    [Fact]
    public void EsiModelDistinguishesUnknownActiveAndPassive()
    {
        var unknown = new CanFrame(0, 0x100, [0x01], 0, CanFrameFlags.FlexibleDataRate);
        var error = new CanFrame(0, 0x102, [0x02], 2,
            CanFrameFlags.Error | CanFrameFlags.FlexibleDataRate);
        var active = new CanFrame(0, 0x100, [0x01], 0,
            CanFrameFlags.FlexibleDataRate | CanFrameFlags.CanFdErrorStateKnown);
        var passive = new CanFrame(0, 0x100, [0x01], 0,
            CanFrameFlags.FlexibleDataRate | CanFrameFlags.CanFdErrorStateKnown | CanFrameFlags.CanFdErrorPassive);

        Assert.Null(unknown.IsCanFdErrorPassive);
        Assert.False(active.IsCanFdErrorPassive);
        Assert.True(passive.IsCanFdErrorPassive);
        Assert.Throws<ArgumentException>(() => new CanFrame(0, 0x100, [0x01], 0,
            CanFrameFlags.CanFdErrorStateKnown));
        Assert.Throws<ArgumentException>(() => new CanFrame(0, 0x100, [0x01], 0,
            CanFrameFlags.FlexibleDataRate | CanFrameFlags.CanFdErrorPassive));
    }

    [Fact]
    public void PolicySelectorRequiresConfirmationOnlyWhenEsiIsUnknown()
    {
        var unknown = new CanFrame(0, 0x100, [0x01], 0, CanFrameFlags.FlexibleDataRate);
        var error = new CanFrame(0, 0x102, [0x02], 2,
            CanFrameFlags.Error | CanFrameFlags.FlexibleDataRate);
        var known = new CanFrame(0, 0x101, [0x02], 1,
            CanFrameFlags.FlexibleDataRate | CanFrameFlags.CanFdErrorStateKnown);

        Assert.True(CanFdEsiExportPolicySelector.TryChoose([known, error], _ => throw new Xunit.Sdk.XunitException("Unexpected prompt"), out var knownPolicy));
        Assert.Equal(UnknownCanFdEsiExportPolicy.Reject, knownPolicy);
        Assert.False(CanFdEsiExportPolicySelector.TryChoose([unknown], _ => false, out var declinedPolicy));
        Assert.Equal(UnknownCanFdEsiExportPolicy.Reject, declinedPolicy);
        Assert.True(CanFdEsiExportPolicySelector.TryChoose([unknown, known], count => count == 1, out var acceptedPolicy));
        Assert.Equal(UnknownCanFdEsiExportPolicy.AssumeErrorActive, acceptedPolicy);
    }

    [Fact]
    public async Task BlfRejectsUnknownEsiWithoutReplacingExistingOutput()
    {
        var path = Path.Combine(Path.GetTempPath(), $"rbg-unknown-esi-{Guid.NewGuid():N}.blf");
        const string sentinel = "existing output must remain intact";
        await File.WriteAllTextAsync(path, sentinel);
        var frame = new CanFrame(0, 0x100, [0x01], 0, CanFrameFlags.FlexibleDataRate);
        try
        {
            await Assert.ThrowsAsync<NotSupportedException>(() => TraceExporter.WriteBlfAsync(path, [frame]));
            Assert.Equal(sentinel, await File.ReadAllTextAsync(path));
            Assert.Empty(Directory.EnumerateFiles(Path.GetDirectoryName(path)!, Path.GetFileName(path) + ".*.tmp"));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task BlfLossyUnknownEsiExportRequiresExplicitPolicy()
    {
        var path = Path.Combine(Path.GetTempPath(), $"rbg-assumed-esi-{Guid.NewGuid():N}.blf");
        var frame = new CanFrame(0, 0x100, [0x01], 0, CanFrameFlags.FlexibleDataRate);
        try
        {
            await TraceExporter.WriteBlfAsync(path, [frame],
                unknownEsiPolicy: UnknownCanFdEsiExportPolicy.AssumeErrorActive);
            var imported = await TraceImporter.ReadAllAsync(path);
            Assert.False(Assert.Single(imported.CanFrames).IsCanFdErrorPassive);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task AscExportRejectsCanFdWithoutReplacingExistingOutput()
    {
        var path = Path.Combine(Path.GetTempPath(), $"rbg-asc-fd-{Guid.NewGuid():N}.asc");
        const string sentinel = "existing output must remain intact";
        await File.WriteAllTextAsync(path, sentinel);
        var frame = new CanFrame(0, 0x100, [0x01], 0,
            CanFrameFlags.FlexibleDataRate | CanFrameFlags.CanFdErrorStateKnown | CanFrameFlags.CanFdErrorPassive);
        try
        {
            await Assert.ThrowsAsync<NotSupportedException>(() => TraceExporter.WriteAscAsync(path, [frame]));
            Assert.Equal(sentinel, await File.ReadAllTextAsync(path));
            Assert.Empty(Directory.EnumerateFiles(Path.GetDirectoryName(path)!, Path.GetFileName(path) + ".*.tmp"));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
