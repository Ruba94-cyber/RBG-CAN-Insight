using RbgCanInsight.Diagnostics;

namespace RbgCanInsight.Analysis.Events;

/// <summary>Optional input of <see cref="IsoTpConformanceDetector"/>: the analyser options (timing limits, padding
/// check, addressing). Without it the analyser defaults apply.</summary>
public sealed class IsoTpConformanceSettings(IsoTpConformanceOptions options)
{
    public IsoTpConformanceOptions Options { get; } = options ?? throw new ArgumentNullException(nameof(options));
}

/// <summary>U5: ISO-TP transport conformance findings (ITP-001..025) as events. Deterministic (the analyser is a pure
/// function of the frames) and cancellable. Each event cites the frames that justify the finding.</summary>
[VehicleEventDetector(VehicleEventSlots.IsoTpConformance)]
public sealed class IsoTpConformanceDetector : IVehicleEventDetector
{
    public const string KindPrefix = "isotp.conformance.";

    public IEnumerable<VehicleEvent> Detect(VehicleEventContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Frames.Count == 0) return [];
        var options = context.Services.Get<IsoTpConformanceSettings>()?.Options;
        var report = IsoTpConformanceAnalyzer.Analyze(context.Frames, options, cancellationToken);
        var events = new List<VehicleEvent>();
        foreach (var finding in report.Findings)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var evidence = UdsEventInputs.Evidence(finding.FrameIndices, context.Frames.Count);
            if (evidence.Count == 0) continue;
            events.Add(new VehicleEvent(finding.TimestampNanoseconds, KindPrefix + finding.RuleId.ToLowerInvariant(),
                VehicleEventCategory.Conformance, Map(finding.Severity),
                $"{finding.RuleId}: {finding.Message}", evidence, SourceOf(finding)));
        }
        return events;
    }

    private static VehicleEventSeverity Map(IsoTpFindingSeverity severity) => severity switch
    {
        IsoTpFindingSeverity.Error => VehicleEventSeverity.Error,
        IsoTpFindingSeverity.Warning => VehicleEventSeverity.Warning,
        _ => VehicleEventSeverity.Info
    };

    private static string SourceOf(IsoTpFinding f) =>
        string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"CAN {f.Channel} 0x{f.Identifier:X}");
}
