using System.Globalization;
using System.Text;
using RbgCanInsight.Analysis.Events;
using RbgCanInsight.Diagnostics;

namespace RbgCanInsight.Analysis.Insight;

internal static class InsightText
{
    public static string Seconds(long nanoseconds) =>
        (nanoseconds / 1_000_000_000d).ToString("F6", CultureInfo.InvariantCulture);

    public static string Duration(long nanoseconds)
    {
        var seconds = nanoseconds / 1_000_000_000d;
        return seconds < 1 ? (seconds * 1000).ToString("F1", CultureInfo.InvariantCulture) + " ms"
            : seconds.ToString("F3", CultureInfo.InvariantCulture) + " s";
    }

    public static string FrameNumbers(IEnumerable<int> indices, int max = 8)
    {
        var list = indices.Where(i => i >= 0).Distinct().Take(max + 1).ToArray();
        if (list.Length == 0) return "none recorded";
        return string.Join(", ", list.Take(max).Select(i => (i + 1).ToString("N0", CultureInfo.InvariantCulture))) +
               (list.Length > max ? ", \u2026" : "");
    }
}

/// <summary>One DTC lifecycle in the DTC stories list.</summary>
public sealed record DtcStoryRow(DtcStory Story)
{
    /// <summary>The name screen readers announce for the row.</summary>
    public override string ToString() => $"{Code} {Ecu}";

    public string Protocol => Story.Protocol switch { DtcProtocol.Uds => "UDS", DtcProtocol.Obd => "OBD-II", DtcProtocol.Kwp => "KWP2000", _ => "J1939" };
    /// <summary>The J1939 diagnostic message the code was last listed in (DM1, DM2, DM12, DM4); empty for UDS and OBD stories.</summary>
    public string DmLabel => Story.Protocol == DtcProtocol.J1939 ? Story.Memory : "";
    public string Ecu => Story.Ecu;
    public string Code => Story.CodeText;
    public string FirstSeenText => InsightText.Seconds(Story.FirstSeenNanoseconds);
    public string LastSeenText => InsightText.Seconds(Story.LastSeenNanoseconds);

    /// <summary>Steps in which the code was actually reported by the ECU (clears and unconfirmed clears are not occurrences).</summary>
    public int Occurrences => Story.Steps.Count(s => s.Kind is not (DtcStoryStepKind.Cleared or DtcStoryStepKind.ClearUnconfirmed));

    /// <summary>Status changes, activations, deactivations, clears and reappearances.</summary>
    public int Transitions => Story.Steps.Count(s => s.Kind is DtcStoryStepKind.StatusChanged or DtcStoryStepKind.Active
        or DtcStoryStepKind.Deactivated or DtcStoryStepKind.Cleared or DtcStoryStepKind.ClearUnconfirmed or DtcStoryStepKind.Reappeared);

    public int Clears => Story.ClearCount;
    public int Reappearances => Story.ReappearCount;
    public string LastStatusText => Story.LastStatus is { } s ? "0x" + s.ToString("X2", CultureInfo.InvariantCulture) : "n/a";
    public int FirstFrameIndex => Story.Steps.SelectMany(s => s.FrameIndices).Where(i => i >= 0).DefaultIfEmpty(-1).Min();
    public string Summary => Story.Summary;

    /// <summary>DTC text from the loaded CDD/ODX or DTC table with its "[source: ...]" tag; empty when none defines the code.</summary>
    public string CatalogText { get; init; } = "";

    /// <summary>The Description column: the catalog text, or for a J1939 code the failure mode named by SAE J1939-73.</summary>
    public string DescriptionText => CatalogText.Length > 0 || Story.Protocol != DtcProtocol.J1939 ? CatalogText
        : string.Create(CultureInfo.InvariantCulture,
            $"FMI {Story.Code & 0x1F}: {J1939DiagnosticDecoder.FmiNames[Story.Code & 0x1F]} (SAE J1939-73)");

    /// <summary>1-based drive cycle in which the code was first reported (see <see cref="DriveCycleSegmenter"/>);
    /// 0 when unknown or no cycle model was supplied.</summary>
    public int CycleNumber { get; init; }
    /// <summary>Cycles observed in this trace after the last report of the code; -1 when no cycle model was supplied.</summary>
    public int CyclesSinceLastReport { get; init; } = -1;
    /// <summary>Of those, the cycles in which the engine was seen running.</summary>
    public int WarmUpCyclesSinceLastReport { get; init; } = -1;
    /// <summary>True when the cycles were derived from bus silence (no confirmed ignition / engine signal).</summary>
    public bool CycleInferred { get; init; }
    public string CycleText => CycleNumber > 0
        ? "cycle " + CycleNumber.ToString(CultureInfo.InvariantCulture) + (CycleInferred ? " (inferred)" : "")
        : "";

    /// <summary>Observed cycle counts only; a trace cannot show how many cycles a code needs to age out.</summary>
    public string AgingHint => CyclesSinceLastReport < 0 ? "" : string.Create(CultureInfo.InvariantCulture,
        $"{CyclesSinceLastReport} later drive cycle(s) in this trace, {WarmUpCyclesSinceLastReport} with the engine running (observed only)");

    /// <summary>A step text with its leading sentence as a part of its own, so that each part can be translated.</summary>
    internal static string Parts(string step) => step
        .Replace("Active again. ", "Active again \u00B7 ", StringComparison.Ordinal)
        .Replace("Reported again after an acknowledged clear. ", "Reported again after an acknowledged clear \u00B7 ", StringComparison.Ordinal);

    /// <summary>The lifecycle step by step: time, what happened and the frames that prove it.</summary>
    public string DetailText
    {
        get
        {
            var sb = new StringBuilder(Story.Summary).Append('\n');
            if (CatalogText.Length > 0) sb.Append("Catalog: ").Append(CatalogText).Append('\n');
            else if (DescriptionText.Length > 0) sb.Append(DescriptionText).Append('\n');
            foreach (var step in Story.Steps)
                sb.Append(InsightText.Seconds(step.TimestampNanoseconds)).Append(" s \u00B7 ").Append(step.Kind).Append(" \u00B7 ")
                    .Append(Parts(step.Text)).Append(" \u00B7 frames ").Append(InsightText.FrameNumbers(step.FrameIndices, 4)).Append('\n');
            return sb.ToString().TrimEnd();
        }
    }

    public static IReadOnlyList<DtcStoryRow> Build(IEnumerable<DtcStory> stories) =>
        stories.Select(s => new DtcStoryRow(s)).OrderBy(r => r.Story.FirstSeenNanoseconds).ThenBy(r => r.Ecu, StringComparer.Ordinal)
            .ThenBy(r => r.Code, StringComparer.Ordinal).ToArray();

    /// <summary>As <see cref="Build"/>, with the drive cycle of each story and the observed cycle counts after it.</summary>
    public static IReadOnlyList<DtcStoryRow> Build(IEnumerable<DtcStory> stories, DriveCycleModel? cycles,
        InsightCatalogContext? catalog = null)
    {
        var rows = Build(stories);
        if (catalog is { IsEmpty: false })
            rows = rows.Select(r => r with
            {
                CatalogText = r.Story.Protocol == DtcProtocol.Uds ? catalog.DtcText(r.Story.Code) : ""
            }).ToArray();
        if (cycles is null || cycles.Cycles.Count == 0) return rows;
        return rows.Select(r => r with
        {
            CycleNumber = cycles.CycleNumberAt(r.FirstFrameIndex),
            CycleInferred = cycles.Basis == DriveCycleBasis.BusSilence,
            CyclesSinceLastReport = cycles.CyclesAfter(r.Story.LastSeenNanoseconds),
            WarmUpCyclesSinceLastReport = cycles.CyclesAfter(r.Story.LastSeenNanoseconds, engineRanOnly: true)
        }).ToArray();
    }

    public static string SummaryText(IReadOnlyList<DtcStoryRow> rows) => rows.Count == 0
        ? "No DTC reports were found in this trace."
        : string.Create(CultureInfo.InvariantCulture,
            $"{rows.Count:N0} DTC stor{(rows.Count == 1 ? "y" : "ies")} \u00B7 {rows.Count(r => r.Clears > 0):N0} cleared \u00B7 {rows.Count(r => r.Reappearances > 0):N0} reappeared after a clear");
}

/// <summary>One printable line of an ECU identity card.</summary>
public sealed record EcuIdentityLine(string Did, string Name, string Value, string Note, int ReadCount)
{
    /// <summary>Catalog name of the DID with its "[source: ...]" tag, empty when no loaded catalog defines it.</summary>
    public string CatalogName { get; init; } = "";
    /// <summary>The name column: the catalog name (tagged) when a catalog defines the DID, else the standard name.</summary>
    public string DisplayName => CatalogName.Length > 0 ? CatalogName : Name;
}

/// <summary>One card per ECU: its identification DIDs (VIN, software/hardware numbers, serial, dates).</summary>
public sealed record EcuIdentityCard(string Title, string Headline, IReadOnlyList<EcuIdentityLine> Lines)
{
    public static IReadOnlyList<EcuIdentityCard> Build(IReadOnlyList<EcuIdentity> identities, bool maskSensitive,
        InsightCatalogContext? catalog = null)
    {
        var rows = EcuIdentityBuilder.ToRows(identities, maskSensitive);
        var cards = new List<EcuIdentityCard>();
        foreach (var group in rows.GroupBy(r => r.Ecu))
        {
            var lines = group.Select(r => new EcuIdentityLine(r.Did, r.Name, r.Value, r.Note, r.ReadCount)
            {
                CatalogName = catalog is { IsEmpty: false } && TryDid(r.Did, out var did) ? catalog.DidText(did) : ""
            }).ToArray();
            var vin = lines.FirstOrDefault(l => l.Did.Equals("0xF190", StringComparison.OrdinalIgnoreCase));
            var headline = vin is null ? $"{lines.Length} identification value(s)" : "VIN " + vin.Value;
            cards.Add(new EcuIdentityCard(group.Key, headline, lines));
        }
        return cards;
    }

    private static bool TryDid(string text, out int did) =>
        int.TryParse(text.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? text[2..] : text, NumberStyles.HexNumber,
            CultureInfo.InvariantCulture, out did);

    public static string SummaryText(IReadOnlyList<EcuIdentityCard> cards) => cards.Count == 0
        ? "No ECU identification (service 0x22 with identification DIDs) was found in this trace."
        : string.Create(CultureInfo.InvariantCulture, $"{cards.Count:N0} ECU identity card(s)");
}

/// <summary>A flash / download session (RequestDownload to TransferExit) of the trace.</summary>
public sealed record TransferSessionRow(UdsTransferSession Session)
{
    /// <summary>The name screen readers announce for the row.</summary>
    public override string ToString() => $"{Direction} {Ecu} {StartText}";

    public string Ecu => Session.Ecu;
    public string Direction => Session.Direction == UdsTransferDirection.Download ? "Download" : "Upload";
    public string StartText => InsightText.Seconds(Session.StartTimestampNanoseconds);
    public string DurationText => InsightText.Duration(Math.Max(0, Session.EndTimestampNanoseconds - Session.StartTimestampNanoseconds));
    public string AddressText => Session.MemoryAddress is { } a ? "0x" + a.ToString("X", CultureInfo.InvariantCulture) : "n/a";
    public string SizeText => Session.MemorySize is { } s ? s.ToString("N0", CultureInfo.InvariantCulture) + " bytes" : "n/a";
    public int Blocks => Session.AcceptedBlocks;
    public int Retries => Session.Retries;
    public string BytesText => Session.BytesTransferred.ToString("N0", CultureInfo.InvariantCulture);

    public string ThroughputText => Session.ThroughputBytesPerSecond is { } t && t > 0
        ? (t / 1024d).ToString("F1", CultureInfo.InvariantCulture) + " KiB/s" : "n/a";

    public string OutcomeText => Session.Outcome.ToString();
    /// <summary>The 0x38 file this session moved (mode, redacted path, declared size, resume position); empty for 0x34/0x35.</summary>
    public string FileText => TransferFileText.Describe(Session.File);
    public string ReasonText => Session.OutcomeReason;
    public bool IsProblem => Session.Outcome != UdsTransferOutcome.Completed;
    public int FirstFrameIndex => Session.FrameIndices.Where(i => i >= 0).DefaultIfEmpty(-1).Min();

    public string DetailText
    {
        get
        {
            var sb = new StringBuilder($"{Direction} on {Ecu} \u00B7 {OutcomeText}");
            if (ReasonText.Length > 0) sb.Append(" \u00B7 ").Append(ReasonText);
            sb.Append('\n');
            if (FileText.Length > 0) sb.Append("File: ").Append(FileText).Append('\n');
            foreach (var step in Session.Steps)
                sb.Append(InsightText.Seconds(step.TimestampNanoseconds)).Append(" s \u00B7 ").Append(step.Kind).Append(" \u00B7 ")
                    .Append(step.Description).Append(step.Positive ? "" : " (not confirmed)").Append('\n');
            return sb.ToString().TrimEnd();
        }
    }

    /// <summary>One line per 0x38 operation that moved no data (DeleteFile), with a redacted path.</summary>
    public static IReadOnlyList<string> FileOperationLines(UdsTransferReport report) =>
        report.FileOperations is { } ops ? ops.OrderBy(o => o.TimestampNanoseconds).Select(TransferFileText.Describe).ToArray() : [];

    public static IReadOnlyList<TransferSessionRow> Build(UdsTransferReport report) =>
        report.Sessions.Select(s => new TransferSessionRow(s)).OrderBy(r => r.Session.StartTimestampNanoseconds).ToArray();

    public static string SummaryText(IReadOnlyList<TransferSessionRow> rows) => rows.Count == 0
        ? "No flash or data-transfer sessions (RequestDownload / TransferData) were found."
        : string.Create(CultureInfo.InvariantCulture,
            $"{rows.Count:N0} transfer session(s) \u00B7 {rows.Count(r => r.Session.Outcome == UdsTransferOutcome.Completed):N0} completed \u00B7 {rows.Count(r => r.IsProblem):N0} aborted or incomplete");
}

/// <summary>A rule finding of the flash or security analyser.</summary>
public sealed record InsightFindingRow(
    string RuleId, string Title, VehicleEventSeverity Severity, string Ecu, string Message, long TimestampNanoseconds,
    IReadOnlyList<int> FrameIndices)
{
    /// <summary>The name screen readers announce for the row.</summary>
    public override string ToString() => $"{SeverityText} {TimeText}";

    public string SeverityText => Severity.ToString();
    public string TimeText => InsightText.Seconds(TimestampNanoseconds);
    public int FirstFrameIndex => FrameIndices.Where(i => i >= 0).DefaultIfEmpty(-1).Min();

    public static IReadOnlyList<InsightFindingRow> FromTransfer(UdsTransferReport report) =>
        report.Findings.Select(f => new InsightFindingRow(f.RuleId, f.Rule.Title, ConformanceRows.Map(f.Severity), f.Ecu, f.Message,
            f.TimestampNanoseconds, f.FrameIndices)).OrderBy(r => r.TimestampNanoseconds).ToArray();

    public static IReadOnlyList<InsightFindingRow> FromSecurity(SecurityAccessReport report) =>
        report.Findings.Select(f => new InsightFindingRow(f.RuleId, f.Rule.Title, ConformanceRows.Map(f.Severity), f.Ecu, f.Message,
            f.TimestampNanoseconds, f.FrameIndices)).OrderBy(r => r.TimestampNanoseconds).ToArray();
}

/// <summary>One SecurityAccess seed/key attempt. Only the length of seed and key is shown, never their values.</summary>
public sealed record SecurityAttemptRow(SecurityAttempt Attempt)
{
    /// <summary>The name screen readers announce for the row.</summary>
    public override string ToString() => $"{Ecu} {LevelText} {SeedTimeText}";

    public const string NoSecretsText = "Seed and key values are never shown; only their lengths and the outcome are listed.";

    public string Ecu => Attempt.Ecu;
    public string LevelText => "0x" + Attempt.Level.ToString("X2", CultureInfo.InvariantCulture);
    /// <summary>Level name from the loaded CDD/ODX ("[source: ...]" tagged); empty when no catalog names the level.</summary>
    public string LevelName { get; init; } = "";
    public string SeedTimeText => InsightText.Seconds(Attempt.SeedTimestampNanoseconds);
    public string SeedLengthText => Attempt.SeedLength.ToString(CultureInfo.InvariantCulture) + " bytes" + (Attempt.SeedAllZero ? " (all zero)" : "");
    public string KeyLengthText => Attempt.KeyLength is { } k ? k.ToString(CultureInfo.InvariantCulture) + " bytes" : "no key sent";
    public string OutcomeText => Attempt.Outcome.ToString();
    public string NrcText => Attempt.Nrc is { } n ? "0x" + n.ToString("X2", CultureInfo.InvariantCulture) : "";

    public string SeedToKeyText => Attempt.SeedToKeyMilliseconds is { } v
        ? v.ToString("F1", CultureInfo.InvariantCulture) + " ms" : "";

    public int Failures => Attempt.ConsecutiveFailures;
    public bool IsProblem => Attempt.Outcome is not (SecurityAttemptOutcome.Unlocked or SecurityAttemptOutcome.SeedOnly);
    public int FirstFrameIndex => Attempt.FrameIndices.Where(i => i >= 0).DefaultIfEmpty(-1).Min();

    public static IReadOnlyList<SecurityAttemptRow> Build(SecurityAccessReport report, InsightCatalogContext? catalog = null) =>
        report.Attempts.Select(a => new SecurityAttemptRow(a)
        {
            LevelName = catalog is { IsEmpty: false } && a.Level is >= 0 and <= 0xFF ? catalog.SecurityLevel((byte)a.Level) : ""
        }).OrderBy(r => r.Attempt.SeedTimestampNanoseconds).ToArray();

    public static string SummaryText(SecurityAccessReport report)
    {
        if (report.Attempts.Count == 0) return "No SecurityAccess (service 0x27) attempts were found.";
        var unlocks = report.Attempts.Count(a => a.Outcome == SecurityAttemptOutcome.Unlocked);
        var bad = report.Attempts.Count(a => a.Outcome is SecurityAttemptOutcome.InvalidKey or SecurityAttemptOutcome.ExceededAttempts
            or SecurityAttemptOutcome.DelayNotExpired);
        return string.Create(CultureInfo.InvariantCulture,
            $"{report.Attempts.Count:N0} SecurityAccess attempt(s) \u00B7 {unlocks:N0} unlocked \u00B7 {bad:N0} rejected");
    }
}

/// <summary>One stretch of a state lane (session, security, communication, DTC setting) of an ECU.</summary>
public sealed record StateLaneRow(EcuStateSegment Segment, long TraceEndNanoseconds)
{
    /// <summary>The name screen readers announce for the row.</summary>
    public override string ToString() => $"{Ecu} {Lane} {State}";

    public string Ecu => Segment.Ecu;

    public string Lane => Segment.Lane switch
    {
        EcuStateLaneKind.Session => "Session",
        EcuStateLaneKind.Security => "Security",
        EcuStateLaneKind.Communication => "Communication",
        EcuStateLaneKind.DtcSetting => "DTC setting",
        EcuStateLaneKind.Authentication => "Authentication",
        EcuStateLaneKind.ResponseOnEvent => "ResponseOnEvent",
        _ => Segment.Lane.ToString()
    };

    public string State => Segment.State;
    /// <summary>Session / security-level name from the loaded CDD/ODX ("[source: ...]" tagged), empty when none applies.</summary>
    public string CatalogName { get; init; } = "";
    public string StateDisplay => CatalogName.Length > 0 ? $"{Segment.State} \u00B7 {CatalogName}" : Segment.State;
    public string StartText => InsightText.Seconds(Segment.StartNanoseconds);
    public string EndText => Segment.EndNanoseconds is { } e ? InsightText.Seconds(e) : "end of trace";

    public string DurationText => InsightText.Duration(Math.Max(0, (Segment.EndNanoseconds ?? Math.Max(TraceEndNanoseconds, Segment.StartNanoseconds)) - Segment.StartNanoseconds));

    public string BasisText => Segment.Inferred ? "Inferred (assumed S3 expiry)" : "Confirmed by a response";
    public int FirstFrameIndex => Segment.FrameIndices.Where(i => i >= 0).DefaultIfEmpty(-1).Min();

    public static IReadOnlyList<StateLaneRow> Build(IReadOnlyList<EcuStateSegment> segments, long traceEndNanoseconds,
        InsightCatalogContext? catalog = null) =>
        segments.Select(s => new StateLaneRow(s, traceEndNanoseconds)
        {
            CatalogName = catalog is { IsEmpty: false } ? catalog.StateText(s.Lane, s.State) : ""
        }).ToArray();

    public static string SummaryText(IReadOnlyList<StateLaneRow> rows) => rows.Count == 0
        ? "No ECU session, security or communication state changes were confirmed in this trace."
        : string.Create(CultureInfo.InvariantCulture,
            $"{rows.Select(r => r.Ecu).Distinct(StringComparer.Ordinal).Count():N0} ECU(s) \u00B7 {rows.Count:N0} state segment(s)");
}
