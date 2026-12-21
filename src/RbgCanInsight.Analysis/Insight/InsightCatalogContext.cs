using System.Globalization;
using RbgCanInsight.DiagData;
using RbgCanInsight.Diagnostics;

namespace RbgCanInsight.Analysis.Insight;

/// <summary>
/// The loaded CDD/ODX files as seen by the Events &amp; Diagnostics views: catalog-sourced names for DTCs, DIDs, sessions
/// and security levels plus the conversation-level interpretation of the frames behind an event or finding. Every text
/// carries its "[source: ...]" tag. <see cref="Empty"/> (no catalogs) makes every lookup return an empty string, so rows
/// stay exactly as before.
/// </summary>
public sealed class InsightCatalogContext
{
    public static InsightCatalogContext Empty { get; } = new([], []);

    private readonly Dictionary<int, DiagnosticConversation> _byFrame = [];

    public InsightCatalogContext(IReadOnlyList<DidCatalog> catalogs, IReadOnlyList<DiagnosticConversation> conversations)
    {
        Catalogs = catalogs ?? [];
        Interpreter = Catalogs.Count > 0 ? new CatalogUdsInterpreter(Catalogs) : null;
        if (Interpreter is null) return;
        foreach (var c in conversations)
        {
            if (c.CatalogText.Length == 0) continue;
            foreach (var index in c.FrameIndices)
                _byFrame.TryAdd(index, c);
        }
    }

    public IReadOnlyList<DidCatalog> Catalogs { get; }
    public CatalogUdsInterpreter? Interpreter { get; }
    public bool IsEmpty => Interpreter is null;

    /// <summary>The conversation-level catalog text of the first frame that belongs to a UDS conversation.</summary>
    public string ForFrames(IEnumerable<int> frameIndices)
    {
        if (Interpreter is null) return string.Empty;
        foreach (var index in frameIndices)
            if (_byFrame.TryGetValue(index, out var conversation))
            {
                var jobs = DiagnosticConversationRows.JobsText(conversation);
                return jobs.Length == 0 ? conversation.CatalogText : conversation.CatalogText + " \u00B7 " + jobs;
            }
        return string.Empty;
    }

    /// <summary>"Throttle position sensor circuit high [source: CDD]" or empty when no catalog defines the DTC.</summary>
    public string DtcText(int code, string? ecu = null) =>
        Interpreter?.DtcText(code, ecu) is { IsCatalog: true } text ? text.Tagged : string.Empty;

    /// <summary>The catalog or ISO name of the DID of an identification line, tagged; empty when unknown.</summary>
    public string DidText(int did, string? ecu = null) =>
        Interpreter?.DidName(did, ecu) is { IsCatalog: true } text ? text.Tagged : string.Empty;

    /// <summary>Session or security-level name for the text of a state lane segment such as "Extended session (0x03)"
    /// or "Unlocked level 0x01"; empty for other lanes or states.</summary>
    public string StateText(EcuStateLaneKind lane, string state)
    {
        if (Interpreter is null || lane is not (EcuStateLaneKind.Session or EcuStateLaneKind.Security)) return string.Empty;
        var at = state.LastIndexOf("0x", StringComparison.Ordinal);
        if (at < 0) return string.Empty;
        var hex = new string(state.Skip(at + 2).TakeWhile(Uri.IsHexDigit).ToArray());
        if (!byte.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var value)) return string.Empty;
        var text = lane == EcuStateLaneKind.Session ? Interpreter.SessionName(value) : Interpreter.SecurityLevelName(value);
        return text.IsCatalog ? text.Tagged : string.Empty;
    }

    /// <summary>Security level name for the seed/key sub-function of an attempt.</summary>
    public string SecurityLevel(byte level) =>
        Interpreter?.SecurityLevelName(level) is { IsCatalog: true } text ? text.Tagged : string.Empty;
}
