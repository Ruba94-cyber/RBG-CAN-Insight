using RbgCanInsight.Analysis.Insight;
using RbgCanInsight.DiagData;
using RbgCanInsight.Diagnostics;
using RbgCanInsight.Tests.Synthetic;
using Xunit;

namespace RbgCanInsight.Tests.R4.C;

public sealed class InsightAndReaderBehaviourTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("r4c-reader").FullName;

    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    [Fact]
    public void RoeBoundariesCollectOnlyPositiveEcuResets()
    {
        var frames = new TraceBuilder().At(100)
            .UdsExchange(0x7E0, 0x7E8, [0x11, 0x01], [0x51, 0x01]).Advance(50)
            .UdsNegative(0x7E0, 0x7E8, [0x11, 0x02], 0x12).Advance(50)
            .UdsExchange(0x7E0, 0x7E8, [0x22, 0xF1, 0x90], [0x62, 0xF1, 0x90, 0x41]).Advance(20)
            .ToFrames();
        var transactions = UdsTransactionAnalyzer.Analyze(frames);

        var boundaries = RoeCycleBoundaries.From(null, transactions);

        var reset = Assert.Single(transactions, t => t.Decoded.ServiceId == 0x11 && t.Outcome == DiagnosticOutcome.Positive);
        Assert.Equal([reset.EndTimestampNanoseconds], boundaries);
    }

    [Fact]
    public void RoeBoundariesWithoutResetsOrCyclesAreEmptyAndNullTransactionsAreRejected()
    {
        Assert.Empty(RoeCycleBoundaries.From(null, []));
        Assert.Throws<ArgumentNullException>(() => RoeCycleBoundaries.From(null, null!));
    }

    [Fact]
    public void ExcelReaderRejectsMissingArgumentsAndNonZipContent()
    {
        Assert.ThrowsAny<ArgumentException>(() => ExcelDtcTableReader.LoadAll(" "));
        Assert.ThrowsAny<ArgumentException>(() => ExcelDtcTableReader.LoadAll(null!));

        var notZip = Path.Combine(_dir, "not-a-workbook.xlsx");
        File.WriteAllText(notZip, "this is plain text, not a workbook");
        Assert.Throws<InvalidDataException>(() => ExcelDtcTableReader.LoadAll(notZip));
    }
}
