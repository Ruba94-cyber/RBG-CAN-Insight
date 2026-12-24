using System.Globalization;
using System.Text;

namespace RbgCanInsight.Analysis.FaultTests;

/// <summary>The result of the check for DITM: one line per test, all loops together, found again by the "Unique ID" that the CANalyzer
/// Suite writes in the sheet DITM_Import. The file is the whole contract; see docs/USER_GUIDE.md.</summary>
public static class FaultVerificationFile
{
    public const string Suffix = "_CANInsight.csv";
    public const string Header =
        "RBG CAN Insight Verification;Unique ID;Result;Reaction ms;Recovery ms;Runs;Confirmed;Different;Not comparable;Recording;Tool Version;Remark";

    /// <summary>The name DITM looks for next to the Excel report.</summary>
    public static string NameFor(FaultTestReport report) => report.Name + Suffix;

    /// <param name="folder">Where the file will be saved: recordings are written relative to it, so the folder can be moved.</param>
    public static string Build(FaultTestReport report, IReadOnlyList<FaultReactionResult> results, IEnumerable<string> recordings,
        string folder, string version)
    {
        var text = new StringBuilder(Header).Append("\r\n");
        var recording = string.Join("|", recordings.Select(path => Path.GetRelativePath(folder, path)));
        foreach (var test in results.GroupBy(r => r.Run.Test).OrderBy(g => g.Key))
        {
            int Count(VerdictComparison comparison) => test.Count(r => r.Comparison == comparison);
            var (same, different, open) = (Count(VerdictComparison.Same), Count(VerdictComparison.Different), Count(VerdictComparison.NotComparable));
            // One run that the recording contradicts is enough; "confirmed" needs every run.
            var result = different > 0 ? "DIFFERENT" : open == 0 ? "CONFIRMED" : same > 0 ? "PARTIAL" : "NOT VERIFIABLE";
            var remark = (test.FirstOrDefault(r => r.Comparison == VerdictComparison.Different)
                          ?? test.FirstOrDefault(r => r.Comparison == VerdictComparison.NotComparable))?.Remark ?? string.Empty;
            string[] fields =
            [
                "1", $"RBG:{report.Name}#{test.Key}", result, Slowest(test.Select(r => r.ReactionMs)), Slowest(test.Select(r => r.RecoveryMs)),
                Number(test.Count()), Number(same), Number(different), Number(open), recording, version, remark
            ];
            text.AppendJoin(';', fields.Select(Plain)).Append("\r\n");
        }
        return text.ToString();
    }

    private static string Slowest(IEnumerable<double?> values) => values.Max() is { } ms ? ms.ToString("0.0", CultureInfo.InvariantCulture) : string.Empty;
    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);
    private static string Plain(string value) => value.Replace(';', ',').Replace('\r', ' ').Replace('\n', ' ').Trim();
}
