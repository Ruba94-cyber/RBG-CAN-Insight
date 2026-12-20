using RbgCanInsight.Correlation;
using Xunit;

namespace RbgCanInsight.Tests.Events;

/// <summary>Freezes the event strip output of the original implementation (recorded before the pipeline refactor)
/// so the detector pipeline can never silently change what the strip shows for the core events.</summary>
public sealed class StripRegressionTests
{
    // Recorded with the pre-pipeline PlotEventBuilder on the scenarios of EventScenarios.All().
    private const string Golden = """
        ## mixed 14
        101000000|UdsRequest|20|Request: DiagnosticSessionControl
        109500000|UdsResponse|21|Response: DiagnosticSessionControl
        130000000|UdsRequest|22|Request: ReadDataByIdentifier
        141200000|UdsResponse|27|Response: ReadDataByIdentifier
        162200000|UdsRequest|28|Request: ReadDTCInformation
        171400000|Dtc|31|ReadDTCInformation: 2 DTC(s)
        192400000|UdsRequest|32|Request: SecurityAccess
        251400000|Nrc|34|NRC 0x37 requiredTimeDelayNotExpired: SecurityAccess
        271900000|UdsRequest|35|Request: WriteDataByIdentifier
        322400000|Dtc|36|DM1 (active DTCs): 1 DTC(s) from SA 0x00
        522400000|ErrorFrame|38|Error frame on CAN 1
        523400000|ErrorFrame|39|Error frame on CAN 1
        524400000|ErrorFrame|40|Error frame on CAN 1
        555400000|Gap|46|No frames for 3.0 s
        ## mixed-markers 17
        16000000|Marker|3|First bookmark
        51000000|Marker|11|Same time, other frame
        101000000|UdsRequest|20|Request: DiagnosticSessionControl
        109500000|UdsResponse|21|Response: DiagnosticSessionControl
        130000000|UdsRequest|22|Request: ReadDataByIdentifier
        141200000|UdsResponse|27|Response: ReadDataByIdentifier
        162200000|UdsRequest|28|Request: ReadDTCInformation
        171400000|Dtc|31|ReadDTCInformation: 2 DTC(s)
        192400000|UdsRequest|32|Request: SecurityAccess
        251400000|Nrc|34|NRC 0x37 requiredTimeDelayNotExpired: SecurityAccess
        271900000|UdsRequest|35|Request: WriteDataByIdentifier
        322400000|Dtc|36|DM1 (active DTCs): 1 DTC(s) from SA 0x00
        522400000|ErrorFrame|38|Error frame on CAN 1
        523400000|ErrorFrame|39|Error frame on CAN 1
        524400000|ErrorFrame|40|Error frame on CAN 1
        555400000|Gap|46|No frames for 3.0 s
        3580400005|Marker|-1|Bookmark
        ## demo 19
        5000000000|UdsRequest|801|Request: DiagnosticSessionControl
        5012000000|UdsResponse|805|Response: DiagnosticSessionControl
        5500000000|UdsRequest|883|Request: ReadDataByIdentifier
        5517000000|UdsResponse|890|Response: ReadDataByIdentifier
        6500000000|UdsRequest|1048|Request: ReadDTCInformation
        6514000000|Dtc|1052|ReadDTCInformation: 1 DTC(s)
        8000000000|UdsRequest|1290|Request: RoutineControl
        8009000000|Nrc|1293|NRC 0x31 requestOutOfRange: RoutineControl
        9000000000|UdsRequest|1452|Request: ReadDataByIdentifier
        9015000000|UdsResponse|1456|Response: ReadDataByIdentifier
        10007000000|Dtc|1616|DM1 (active DTCs): 1 DTC(s) from SA 0x00
        14300000000|ErrorFrame|2307|Error frame on CAN 1
        14310000000|ErrorFrame|2311|Error frame on CAN 1
        14550000000|ErrorFrame|2350|Error frame on CAN 1
        16000000000|UdsRequest|2583|Request: SecurityAccess
        16008000000|Nrc|2586|NRC 0x37 requiredTimeDelayNotExpired: SecurityAccess
        21900000000|UdsRequest|3529|Request: EcuReset
        21950000000|UdsResponse|3539|Response: EcuReset
        21950000000|Gap|3540|No frames for 1.6 s
        ## empty 0
        ## errors-only 7
        1000000|ErrorFrame|0|Error frame on CAN 1
        3000000|ErrorFrame|1|Error frame on CAN 1
        5000000|ErrorFrame|2|Error frame on CAN 1
        7000000|ErrorFrame|3|Error frame on CAN 1
        9000000|ErrorFrame|4|Error frame on CAN 1
        9000000|Gap|5|No frames for 2.0 s
        2011000000|ErrorFrame|5|Error frame on CAN 1
        ## functional-obd 1
        1000000|UdsRequest|0|Request: Freeze frame data
        """;

    private static string Render(Func<IReadOnlyList<RbgCanInsight.Domain.CanFrame>,
        IReadOnlyList<RbgCanInsight.Analysis.DiagnosticConversation>, IReadOnlyList<PlotMarkerInfo>?, IReadOnlyList<PlotEvent>> build)
    {
        var sb = new System.Text.StringBuilder();
        foreach (var (name, frames, markers) in EventScenarios.All())
        {
            var events = build(frames, EventScenarios.Conversations(frames), markers);
            sb.Append("## ").Append(name).Append(' ').Append(events.Count).Append('\n');
            foreach (var e in events) sb.Append(EventScenarios.Describe(e)).Append('\n');
        }
        return sb.ToString().TrimEnd('\n').Replace("\r\n", "\n");
    }

    private static string GoldenText => Golden.Replace("\r\n", "\n");

    [Fact]
    public void Build_MatchesTheRecordedOriginalOutput() =>
        Assert.Equal(GoldenText, Render((f, c, m) => PlotEventBuilder.Build(f, c, m)));

    [Fact]
    public void BuildAll_WithOnlyCoreDetectorsImplemented_MatchesTheRecordedOriginalOutput()
    {
        // Later batches add detectors (some use the Dtc category too), so keep only what the core slots produced.
        var all = Render((f, c, m) =>
        {
            var context = new RbgCanInsight.Analysis.Events.VehicleEventContext(f, c,
                m?.Select(x => new RbgCanInsight.Analysis.Events.VehicleEventMarker(x.TimestampNanoseconds, x.Label, x.FrameIndex)).ToArray());
            var coreOnly = RbgCanInsight.Analysis.Events.VehicleEventPipeline.Default.Run(context)
                .Where(e => e.DetectorId.StartsWith("core.", StringComparison.Ordinal)).ToArray();
            return PlotEventBuilder.ToPlotEvents(coreOnly);
        });
        Assert.Equal(GoldenText, all);
    }
}
