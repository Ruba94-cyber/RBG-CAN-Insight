using System.Globalization;
using RbgCanInsight.Diagnostics;

namespace RbgCanInsight.Analysis.Insight;

/// <summary>One 0x29 Authentication exchange for the Flash / Security / State tab. Challenge and certificate payloads are only counted.</summary>
public sealed record AuthenticationRowView(AuthenticationRow Row)
{
    public string Ecu => Row.Ecu;
    public string TimeText => InsightText.Seconds(Row.TimestampNanoseconds);
    public string SubFunctionText => Row.SubFunctionName;
    public string OutcomeText => Row.Positive ? Row.ReturnText : $"Refused ({Row.NrcText})";
    public string StateText => Row.StateAfter is { } s ? AuthenticationAnalyzer.StateName(s) : "";
    public int Failures => Row.ConsecutiveFailures;
    public bool IsProblem => !Row.Positive;
    public int FirstFrameIndex => Row.FrameIndices.Where(i => i >= 0).DefaultIfEmpty(-1).Min();
    public string DetailText => Row.Summary;

    public static IReadOnlyList<AuthenticationRowView> Build(AuthenticationReport? report) =>
        report is null ? [] : report.Rows.Select(r => new AuthenticationRowView(r)).OrderBy(r => r.Row.TimestampNanoseconds).ToArray();

    public static IReadOnlyList<InsightFindingRow> Findings(AuthenticationReport? report) =>
        report is null ? [] : report.Findings.Select(f => new InsightFindingRow(f.RuleId, f.Rule.Title,
            ConformanceRows.Map(f.Severity), f.Ecu, f.Message, f.TimestampNanoseconds, f.FrameIndices))
            .OrderBy(r => r.TimestampNanoseconds).ToArray();

    public static string SummaryText(AuthenticationReport? report) => report is null || report.Rows.Count == 0
        ? "No Authentication (0x29) exchange was found in this trace."
        : string.Create(CultureInfo.InvariantCulture,
            $"{report.Rows.Count:N0} Authentication exchange(s) \u00B7 {report.Rows.Count(r => !r.Positive):N0} refused \u00B7 {report.Findings.Count:N0} finding(s). Certificates and proofs are counted, never judged.");
}

/// <summary>One ResponseOnEvent (0x86) setup with the spontaneous responses attributed to it.</summary>
public sealed record RoeSetupRow(RoeSetup Setup)
{
    public string Ecu => Setup.Ecu;
    public string TimeText => InsightText.Seconds(Setup.SetupTimestampNanoseconds);
    public string EventText => Setup.EventTypeName;
    public string ServiceText => Setup.ServiceToRespondTo is { } s ? "0x" + s.ToString("X2", CultureInfo.InvariantCulture) : "any";
    public string WindowText => Setup.EventWindowTime is { } w
        ? "0x" + w.ToString("X2", CultureInfo.InvariantCulture) + " \u00B7 " + Setup.WindowNote
        : "n/a";
    public string StateText => Setup.State.ToString();
    public int LinkedEvents => Setup.LinkedEvents;
    public int FirstFrameIndex => Setup.FrameIndices.Where(i => i >= 0).DefaultIfEmpty(-1).Min();

    public static IReadOnlyList<RoeSetupRow> Build(RoeReport? report) =>
        report is null ? [] : report.Setups.Select(s => new RoeSetupRow(s)).OrderBy(r => r.Setup.SetupTimestampNanoseconds).ToArray();

    public static string SummaryText(RoeReport? report) => report is null || report.Setups.Count == 0 && report.Events.Count == 0
        ? "No ResponseOnEvent (0x86) setup or event-triggered response was found in this trace."
        : string.Create(CultureInfo.InvariantCulture,
            $"{report.Setups.Count:N0} ResponseOnEvent setup(s) \u00B7 {report.Events.Count:N0} event-triggered response(s) \u00B7 a window is judged only where its value is decodable and a cycle boundary was observed.");
}

/// <summary>One event-triggered (unsolicited) response, listed individually next to the setups.</summary>
public sealed record RoeEventRow(RoeEvent Event)
{
    public string Ecu => Event.Ecu;
    public string TimeText => InsightText.Seconds(Event.TimestampNanoseconds);
    public string ServiceText => "0x" + Event.ResponseServiceId.ToString("X2", CultureInfo.InvariantCulture);
    public string SetupText => Event.SetupId is { } id ? "setup " + (id + 1).ToString(CultureInfo.InvariantCulture) : "none";
    public string StatusText => Event.Status switch
    {
        RoeLinkStatus.Linked => Event.AfterWindow ? "Linked, after the setup's window had ended" : "Linked to a started event",
        RoeLinkStatus.LinkedStartNotObserved => Event.AfterWindow ? "Linked, start not observed, after the window had ended" : "Linked, start not observed",
        RoeLinkStatus.OrphanAfterStop => "After the event was stopped",
        _ => "No matching setup"
    };
    public string Description => Event.Description;
    public int FirstFrameIndex => Event.FrameIndices.Where(i => i >= 0).DefaultIfEmpty(-1).Min();

    public static IReadOnlyList<RoeEventRow> Build(RoeReport? report) =>
        report is null ? [] : report.Events.OrderBy(e => e.TimestampNanoseconds).Select(e => new RoeEventRow(e)).ToArray();
}

/// <summary>File-transfer (0x38) display text. Paths are always redacted to "[path]/name".</summary>
public static class TransferFileText
{
    public static string Describe(UdsFileTransferInfo? file)
    {
        if (file is null) return "";
        var text = file.Mode.ToString();
        if (file.Path is not null) text += " " + UdsFileTransfer.RedactPath(file.Path);
        if (file.DeclaredSize is { } size) text += string.Create(CultureInfo.InvariantCulture, $" ({size:N0} bytes declared)");
        if (file.ResumePosition is { } pos) text += string.Create(CultureInfo.InvariantCulture, $" resume at {pos:N0}");
        return text;
    }

    public static string Describe(UdsFileOperation op) =>
        string.Create(CultureInfo.InvariantCulture,
            $"{InsightText.Seconds(op.TimestampNanoseconds)} s \u00B7 {op.Ecu} \u00B7 {op.Mode} {UdsFileTransfer.RedactPath(op.Path)} \u00B7 {(op.Positive ? "accepted" : "refused" + (op.Nrc is { } n ? $" (NRC 0x{n:X2})" : ""))}");
}
