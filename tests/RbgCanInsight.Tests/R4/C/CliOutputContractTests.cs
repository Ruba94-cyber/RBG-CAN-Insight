using System.Runtime.CompilerServices;
using RbgCanInsight.Cli;
using RbgCanInsight.Tests.R2.C2;
using Xunit;

namespace RbgCanInsight.Tests.R4.C;

/// <summary>Output contract of the command-line tool on the synthetic diagnostic trace: exact table bytes per command
/// (golden files next to this test) and the exit-code matrix. Set RBG_UPDATE_GOLDEN=1 to rewrite the golden files after an
/// intended change; review the diff before committing it.</summary>
public sealed class CliOutputContractTests : IDisposable
{
    private const string UpdateSwitch = "RBG_UPDATE_GOLDEN";
    private readonly string _dir = Directory.CreateTempSubdirectory("rbgcli-r4c").FullName;

    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private string P(string name) => Path.Combine(_dir, name);

    private static string GoldenDirectory([CallerFilePath] string sourceFile = "") =>
        Path.Combine(Path.GetDirectoryName(sourceFile)!, "golden");

    private static bool UpdateGolden => Environment.GetEnvironmentVariable(UpdateSwitch) == "1";

    private static string Normalize(string text) => text.Replace("\r\n", "\n");

    public static TheoryData<string, string> GoldenCases => new()
    {
        { "conversations", "conversations {trace} {out}" },
        { "events", "events {trace} {out}" },
        { "dtc-story", "dtc-story {trace} {out}" },
        { "conformance", "conformance {trace} {out}" },
        { "identity", "identity {trace} {out}" },
        { "report-faults", "report faults {trace} {out}" },
        { "report-timing", "report timing {trace} {out}" },
        { "report-obd", "report obd {trace} {out}" },
        { "report-j1939", "report j1939 {trace} {out}" },
        { "report-busload", "report busload {trace} {out} --kbps 500" },
    };

    [Theory]
    [MemberData(nameof(GoldenCases))]
    public async Task TableOutputMatchesTheGoldenFile(string golden, string command)
    {
        var trace = await C2Fixtures.WriteAscAsync(P("t.asc"), C2Fixtures.DiagnosticTrace());
        var args = command.Replace("{trace}", trace).Replace("{out}", P("out.csv"))
            .Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var r = await CliReportDocumentTests.Run(args);
        Assert.True(r.Code == 0, r.Out + r.Err);
        var actual = Normalize(await File.ReadAllTextAsync(P("out.csv")));
        var path = Path.Combine(GoldenDirectory(), golden + ".csv");
        if (UpdateGolden)
        {
            Directory.CreateDirectory(GoldenDirectory());
            await File.WriteAllTextAsync(path, actual);
            return;
        }
        Assert.True(File.Exists(path), $"Missing golden file {path}; run with {UpdateSwitch}=1.");
        Assert.Equal(Normalize(await File.ReadAllTextAsync(path)), actual);
    }

    [Theory]
    [InlineData("conversations", "Seq,Time [s],Protocol,ECU,Service,Subject,Request,Response,NRC,Timing,Outcome,Certainty,Frame")]
    [InlineData("events", "Time [s],Severity,Category,Detector,Event,Source,Confidence,Description,Frame")]
    [InlineData("dtc-story", "ECU,DTC,Protocol,First seen [s],Last seen [s],Steps,Clears,Reappeared,Last status,Summary")]
    [InlineData("conformance", "Source,Rule,Title,Severity,ECU,Time [s],Count,Frames,Message")]
    [InlineData("identity", "ECU,DID,Name,Value,Reads,Changed")]
    [InlineData("report-busload", "Ch,Time [s],Frames,Load % (upper estimate),Errors,Remote,IDs")]
    [InlineData("report-j1939", "Time [s],Ch,SA,DA,PGN,Kind,Bytes,Status,Decoded / evidence,Frames")]
    [InlineData("report-obd", "Time [s],Mode,PID,Name,Value,Outcome,Responder,Latency [ms],Frames")]
    [InlineData("report-timing", "Rule,Title,Severity,ECU,Time (s),Measured (ms),Limit (ms),Message,Source frames")]
    public async Task HeaderRowIsExactlyTheDocumentedColumnSet(string golden, string expectedHeader)
    {
        var trace = await C2Fixtures.WriteAscAsync(P("t.asc"), C2Fixtures.DiagnosticTrace());
        var command = golden switch
        {
            "report-busload" => "report busload {trace} {out} --kbps 500",
            "report-j1939" => "report j1939 {trace} {out}",
            "report-obd" => "report obd {trace} {out}",
            "report-timing" => "report timing {trace} {out}",
            _ => golden + " {trace} {out}",
        };
        var args = command.Replace("{trace}", trace).Replace("{out}", P("out.csv"))
            .Split(' ', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(0, (await CliReportDocumentTests.Run(args)).Code);
        var header = (await File.ReadAllLinesAsync(P("out.csv")))[0];
        Assert.Equal(expectedHeader, header);
    }

    public static TheoryData<string[], int> ExitCodeCases => new()
    {
        { new[] { "--version" }, 0 },
        { new[] { "version" }, 0 },
        { new[] { "--help" }, 0 },
        { Array.Empty<string>(), 2 },
        { new[] { "no-such-command" }, 2 },
        { new[] { "report", "no-such-kind", "TRACE", "OUT" }, 2 },
        { new[] { "identity", "TRACE" }, 2 },
        { new[] { "identity", "TRACE", "OUT", "--no-such-option" }, 2 },
        { new[] { "identity", "TRACE", "OUT", "--threads", "0" }, 2 },
        { new[] { "identity", "TRACE", "OUT", "--format" }, 2 },
        { new[] { "identity", "TRACE", "OUT", "--format", "xml" }, 2 },
        { new[] { "identity", "MISSING", "OUT" }, 1 },
        { new[] { "identity", "TRACE", "OUT" }, 0 },
        { new[] { "identity", "TRACE", "-" }, 0 },
        { new[] { "events", "TRACE", "OUT", "--assert", "events.count(" }, 2 },
        { new[] { "events", "TRACE", "OUT", "--assert", "events.count(BusState) == 0 && frames.count > 10" }, 0 },
        { new[] { "events", "TRACE", "OUT", "--assert", "events.count(Nrc) == 0" }, 1 },
        { new[] { "conformance", "TRACE", "OUT", "--fail-on", "error" }, 0 },
        { new[] { "conformance", "TRACE", "OUT", "--fail-on", "warning" }, 1 },
        { new[] { "conformance", "TRACE", "OUT", "--fail-on", "bogus" }, 2 },
        { new[] { "report", "e2e", "TRACE", "OUT", "--id", "7FF", "--profile", "p1", "--data-id", "0x1234" }, 1 },
        { new[] { "report", "e2e", "TRACE", "OUT", "--id", "7FF", "--profile", "p9", "--data-id", "0x1234" }, 2 },
        { new[] { "report", "e2e", "TRACE", "OUT", "--id", "7FF", "--profile", "p1" }, 2 },
    };

    [Theory]
    [MemberData(nameof(ExitCodeCases))]
    public async Task ExitCodeMatrix(string[] template, int expected)
    {
        var trace = await C2Fixtures.WriteAscAsync(P("t.asc"), C2Fixtures.DiagnosticTrace());
        var args = template.Select(a => a switch
        {
            "TRACE" => trace,
            "OUT" => P("out.csv"),
            "MISSING" => P("missing.asc"),
            _ => a,
        }).ToArray();
        var r = await CliReportDocumentTests.Run(args);
        Assert.True(expected == r.Code, $"exit {r.Code}, expected {expected}\n{r.Out}{r.Err}");
    }
}
