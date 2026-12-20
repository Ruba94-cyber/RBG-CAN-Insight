using RbgCanInsight.DiagData;
using RbgCanInsight.Diagnostics;
using RbgCanInsight.Tests.Synthetic;
using Xunit;
using static RbgCanInsight.Tests.Events.B6.B6TestSupport;

namespace RbgCanInsight.Tests.Events.B6;

public sealed class DiagnosticSymbolicDecoderTests
{
    private static DidCatalog Cdd() => new CddBuilder().Ecu("ECU 0")
        .Did(0xF405, "Coolant", 8, "degC", 1, -40)
        .DidRecord(0xF500, "Pump", new CddField { Name = "Mode", Bits = 8, Enum = [(0, "Off"), (1, "On")] },
            new CddField { Name = "Flow", Bits = 8, Unit = "l/min", Factor = 0.5 })
        .RoutineWithParams(0x0203, "Calibrate",
            [new CddField { Name = "Target", Bits = 8, Unit = "bar" }],
            [new CddField { Name = "Result", Bits = 8, Enum = [(0, "Ok"), (1, "Failed")] }])
        .Load();

    private static (IReadOnlyList<DiagnosticTransaction> Tx, DidCatalog Catalog) Run(Func<TraceBuilder, TraceBuilder> build)
    {
        var catalog = Cdd();
        var tx = Analyze(build(new TraceBuilder()), catalog);
        return (tx, catalog);
    }

    [Fact]
    public void DidReadShowsNamesValuesAndUnits()
    {
        var (tx, catalog) = Run(t => t.UdsExchange(Req, Resp, [0x22, 0xF4, 0x05], [0x62, 0xF4, 0x05, 90]));
        var message = DiagnosticSymbolicDecoder.Decode(Assert.Single(tx), catalog is null ? [] : [catalog]);
        Assert.Equal(0x22, message.ServiceId);
        Assert.Contains(message.Parameters, p => p.Name.Contains("Coolant") && p.Physical == "50" && p.Unit == "degC");
        Assert.Contains("Coolant", message.Line);
        Assert.Contains("→", message.Line);
    }

    [Fact]
    public void RoutineInputAndOutputParametersAreDecoded()
    {
        var (tx, catalog) = Run(t => t.UdsExchange(Req, Resp, [0x31, 0x01, 0x02, 0x03, 7], [0x71, 0x01, 0x02, 0x03, 1]));
        var message = DiagnosticSymbolicDecoder.Decode(Assert.Single(tx), [catalog]);
        var input = Assert.Single(message.Parameters, p => p.Path.StartsWith("in:", StringComparison.Ordinal));
        Assert.Equal("7", input.Physical);
        Assert.Equal("bar", input.Unit);
        var output = Assert.Single(message.Parameters, p => p.Path.StartsWith("out:", StringComparison.Ordinal));
        Assert.Equal("Failed", output.Meaning);
    }

    [Fact]
    public void RoutineOutputIsNotInventedForNegativeResponses()
    {
        var (tx, catalog) = Run(t => t.UdsNegative(Req, Resp, [0x31, 0x01, 0x02, 0x03, 7], 0x22));
        var message = DiagnosticSymbolicDecoder.Decode(Assert.Single(tx), [catalog]);
        Assert.DoesNotContain(message.Parameters, p => p.Path.StartsWith("out:", StringComparison.Ordinal));
        Assert.Equal((byte?)0x22, message.Nrc);
        Assert.Contains(message.Parameters, p => p.Path.StartsWith("in:", StringComparison.Ordinal));
    }

    [Fact]
    public void WrittenDidFieldsAreDecodedFromTheRequest()
    {
        var (tx, catalog) = Run(t => t.UdsExchange(Req, Resp, [0x2E, 0xF5, 0x00, 1, 20], [0x6E, 0xF5, 0x00]));
        var message = DiagnosticSymbolicDecoder.Decode(Assert.Single(tx), [catalog]);
        Assert.Contains(message.Parameters, p => p.Path.StartsWith("write:", StringComparison.Ordinal) && p.Name.Contains("Mode") && p.Meaning == "On");
        Assert.Contains(message.Parameters, p => p.Name.Contains("Flow") && p.Physical == "10");
    }

    [Fact]
    public void IoControlStateIsDecodedForShortTermAdjustment()
    {
        var (tx, catalog) = Run(t => t.UdsExchange(Req, Resp, [0x2F, 0xF5, 0x00, 0x03, 1, 8], [0x6F, 0xF5, 0x00, 0x03, 1, 8]));
        var message = DiagnosticSymbolicDecoder.Decode(Assert.Single(tx), [catalog]);
        Assert.Contains(message.Parameters, p => p.Name == "Control" && p.Physical == "shortTermAdjustment");
        Assert.Contains(message.Parameters, p => p.Path.StartsWith("io:", StringComparison.Ordinal) && p.Name.Contains("Flow") && p.Physical == "4");
    }

    [Fact]
    public void IoControlReturnControlHasNoStateFields()
    {
        var (tx, catalog) = Run(t => t.UdsExchange(Req, Resp, [0x2F, 0xF5, 0x00, 0x00], [0x6F, 0xF5, 0x00, 0x00]));
        var message = DiagnosticSymbolicDecoder.Decode(Assert.Single(tx), [catalog]);
        var control = Assert.Single(message.Parameters);
        Assert.Equal("returnControlToECU", control.Physical);
    }

    [Fact]
    public void UnknownRoutineAndDidStayRaw()
    {
        var (tx, catalog) = Run(t => t
            .UdsExchange(Req, Resp, [0x31, 0x01, 0x09, 0x99, 1], [0x71, 0x01, 0x09, 0x99, 2])
            .UdsExchange(Req, Resp, [0x2E, 0xAB, 0xCD, 1], [0x6E, 0xAB, 0xCD]));
        foreach (var t in tx)
            Assert.Empty(DiagnosticSymbolicDecoder.Decode(t, [catalog]).Parameters);
    }

    [Fact]
    public void WorksWithoutAnyCatalog()
    {
        var tx = Analyze(new TraceBuilder().UdsExchange(Req, Resp, [0x10, 0x03], [0x50, 0x03, 0, 0x32, 1, 0xF4]));
        var message = DiagnosticSymbolicDecoder.Decode(Assert.Single(tx), []);
        Assert.Contains("extended session", message.Line);
    }

    [Fact]
    public void NegativeResponseNamesTheNrc()
    {
        var (tx, catalog) = Run(t => t.UdsNegative(Req, Resp, [0x22, 0xF4, 0x05], 0x31));
        var message = DiagnosticSymbolicDecoder.Decode(Assert.Single(tx), [catalog]);
        Assert.Equal((byte?)0x31, message.Nrc);
        Assert.Contains("requestOutOfRange", message.Line, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void UnansweredRequestShowsTheOutcome()
    {
        var (tx, catalog) = Run(t => t.UdsExchange(Req, Resp, [0x22, 0xF4, 0x05], null));
        var message = DiagnosticSymbolicDecoder.Decode(Assert.Single(tx), [catalog]);
        Assert.Contains("No response", message.Line);
    }

    [Fact]
    public void OneLineIsDeterministicAndSharedByEverySurface()
    {
        var (tx, catalog) = Run(t => t
            .UdsExchange(Req, Resp, [0x22, 0xF4, 0x05], [0x62, 0xF4, 0x05, 90]).Advance(5)
            .UdsExchange(Req, Resp, [0x31, 0x01, 0x02, 0x03, 7], [0x71, 0x01, 0x02, 0x03, 0]));
        foreach (var t in tx)
        {
            var viaMessage = DiagnosticSymbolicDecoder.Decode(t, [catalog]).Line;
            Assert.Equal(viaMessage, DiagnosticSymbolicDecoder.Line(t, [catalog]));
            Assert.Equal(viaMessage, DiagnosticSymbolicDecoder.Decode(t, [catalog]).Line);
        }
    }

    [Fact]
    public void DidSeriesCollectsNumericSamplesPerEcuAndField()
    {
        var (tx, _) = Run(t => t
            .UdsExchange(Req, Resp, [0x22, 0xF4, 0x05], [0x62, 0xF4, 0x05, 80]).Advance(100)
            .UdsExchange(Req, Resp, [0x22, 0xF4, 0x05], [0x62, 0xF4, 0x05, 90]).Advance(100)
            .UdsExchange(Req, Resp, [0x2E, 0xF4, 0x05, 1], [0x6E, 0xF4, 0x05])
            .UdsNegative(Req, Resp, [0x22, 0xF4, 0x05], 0x31));
        var series = Assert.Single(DiagnosticSymbolicDecoder.BuildDidSeries(tx));
        Assert.Equal(0xF405, series.Did);
        Assert.Equal([40d, 50d], series.Samples.Select(s => s.Value).ToArray());
        Assert.True(series.Samples[0].TimestampNanoseconds < series.Samples[1].TimestampNanoseconds);
        Assert.Contains("0xF405", series.DisplayName);
        Assert.Contains("ECU 0", series.Key);
    }

    [Fact]
    public void DidSeriesIgnoresEmptyInputAndRawOnlyValues()
    {
        Assert.Empty(DiagnosticSymbolicDecoder.BuildDidSeries([]));
        var tx = Analyze(new TraceBuilder().UdsExchange(Req, Resp, [0x22, 0xF4, 0x05], [0x62, 0xF4, 0x05, 90]));
        Assert.Empty(DiagnosticSymbolicDecoder.BuildDidSeries(tx));
    }

    [Fact]
    public void SymbolicParameterTextFallsBackToRaw()
    {
        Assert.Equal("X = 0x01", new SymbolicParameter("p", "X", "0x01", "", "", "").Text);
        Assert.Equal("X = 5 bar", new SymbolicParameter("p", "X", "0x05", "5", "bar", "").Text);
        Assert.Equal("path = 1", new SymbolicParameter("path", "", "1", "", "", "").Text);
    }
}
