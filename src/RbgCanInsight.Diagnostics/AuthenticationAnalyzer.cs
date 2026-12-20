using System.Globalization;

namespace RbgCanInsight.Diagnostics;

/// <summary>Authentication state of one ECU as reported by its 0x29 returnParameter values.</summary>
public enum AuthenticationState
{
    /// <summary>De-authenticated: reported by the ECU (returnParameter 0x10) or implied by a session change or reset.</summary>
    DeAuthenticated = 0,
    /// <summary>returnParameter 0x11: certificate verified, ownership verification necessary.</summary>
    CertificateVerifiedOwnershipPending = 1,
    /// <summary>returnParameter 0x13: certificate verified.</summary>
    CertificateVerified = 2,
    /// <summary>returnParameter 0x12: ownership verified, authentication complete (as reported by the ECU).</summary>
    Authenticated = 3
}

/// <summary>One observed 0x29 exchange. Challenge, certificate and proof payloads are only counted, never interpreted.</summary>
public sealed record AuthenticationRow(
    string Ecu, long TimestampNanoseconds, byte SubFunction, string SubFunctionName, bool Positive,
    byte? ReturnParameter, string ReturnText, byte? Nrc, string NrcText, int RequestParameterBytes,
    int ResponseDataBytes, AuthenticationState? StateAfter, int ConsecutiveFailures, IReadOnlyList<int> FrameIndices)
{
    public string Summary
    {
        get
        {
            var text = SubFunctionName;
            text += Positive ? $": {ReturnText}" : $": refused ({NrcText})";
            if (RequestParameterBytes > 0) text += string.Create(CultureInfo.InvariantCulture, $" · request {RequestParameterBytes} byte(s)");
            if (ResponseDataBytes > 0) text += string.Create(CultureInfo.InvariantCulture, $" · response {ResponseDataBytes} byte(s)");
            return text;
        }
    }
}

public sealed record AuthenticationRule(string Id, string Title, DiagnosticTimingSeverity DefaultSeverity, string Description);

public sealed record AuthenticationFinding(
    AuthenticationRule Rule, string Ecu, string Message, long TimestampNanoseconds, IReadOnlyList<int> FrameIndices)
{
    public string RuleId => Rule.Id;
    public DiagnosticTimingSeverity Severity => Rule.DefaultSeverity;
}

public sealed record AuthenticationReport(
    IReadOnlyList<AuthenticationRow> Rows,
    IReadOnlyList<AuthenticationFinding> Findings,
    IReadOnlyList<DiagnosticStateChange> StateChanges);

/// <summary>Per-ECU model of UDS 0x29 Authentication (ISO 14229-1:2020). State follows only what the ECU
/// reported (returnParameter of a positive response); a certificate or proof is never judged valid here.
/// A positive session change (0x10) or ECU reset (0x11) is recorded as a de-authentication event, matching the
/// way the tracker handles security access; ECU-specific behaviour can differ and the text says "recorded".</summary>
public static class AuthenticationAnalyzer
{
    public static readonly AuthenticationRule Refused = new("AUTH-001", "Authentication refused",
        DiagnosticTimingSeverity.Warning, "An Authentication request was answered with a negative response.");
    public static readonly AuthenticationRule AttemptsExceeded = new("AUTH-002", "Authentication attempts exceeded",
        DiagnosticTimingSeverity.Error, "The ECU answered NRC 0x36 exceedNumberOfAttempts.");
    public static readonly AuthenticationRule RequiredByService = new("AUTH-003", "Service needs authentication",
        DiagnosticTimingSeverity.Information, "A service was refused with NRC 0x34 authenticationRequired.");
    public static readonly AuthenticationRule OutOfSequence = new("AUTH-004", "Proof of ownership without verified certificate",
        DiagnosticTimingSeverity.Information,
        "A proof-of-ownership step was recorded while no certificate verification had been observed for the ECU; the trace may start mid-sequence.");
    public static readonly AuthenticationRule GeneralReject = new("AUTH-005", "Authentication request rejected by returnParameter",
        DiagnosticTimingSeverity.Warning, "A positive response carried returnParameter generalReject (0x01).");

    public static readonly IReadOnlyList<AuthenticationRule> Rules =
        [Refused, AttemptsExceeded, RequiredByService, OutOfSequence, GeneralReject];

    /// <summary>State implied by a positive response, or null when the returnParameter does not change state.</summary>
    public static AuthenticationState? StateAfter(byte subFunction, byte returnParameter) =>
        returnParameter switch
        {
            0x10 => AuthenticationState.DeAuthenticated,
            0x11 => AuthenticationState.CertificateVerifiedOwnershipPending,
            0x12 => AuthenticationState.Authenticated,
            0x13 => AuthenticationState.CertificateVerified,
            _ => null
        };

    public static string StateName(AuthenticationState state) => state switch
    {
        AuthenticationState.DeAuthenticated => "De-authenticated",
        AuthenticationState.CertificateVerifiedOwnershipPending => "Certificate verified, ownership verification required",
        AuthenticationState.CertificateVerified => "Certificate verified",
        AuthenticationState.Authenticated => "Authentication complete",
        _ => $"State {(int)state}"
    };

    public static AuthenticationReport Analyze(
        IReadOnlyList<DiagnosticTransaction> transactions, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(transactions);
        var rows = new List<AuthenticationRow>();
        var findings = new List<AuthenticationFinding>();
        var changes = new List<DiagnosticStateChange>();
        var state = new Dictionary<string, AuthenticationState>(StringComparer.OrdinalIgnoreCase);
        var failures = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var certificateSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var n = 0;
        foreach (var t in transactions.Where(t => t.Request is { Payload.Length: > 0 })
                     .OrderBy(t => t.StartTimestampNanoseconds).ThenBy(t => t.Sequence))
        {
            if ((n++ & 1023) == 0) cancellationToken.ThrowIfCancellationRequested();
            var req = t.Request!.Payload;
            var sid = req[0];
            var ecu = t.Endpoint.Ecu;
            var time = t.EndTimestampNanoseconds;
            var final = FinalResponse(t);
            var positive = t.Outcome == DiagnosticOutcome.Positive && final is { Length: > 0 } f && f[0] == (byte)(sid + 0x40);
            var nrc = final is { Length: >= 3 } nf && nf[0] == 0x7F && nf[1] == sid ? nf[2] : (byte?)null;

            if (sid is 0x10 or 0x11 && positive && req.Length >= 2)
            {
                var sub = req[1] & 0x7F;
                if (sid == 0x11 && sub is 0x04 or 0x05) continue;
                certificateSeen.Remove(ecu);
                if (state.TryGetValue(ecu, out var before) && before != AuthenticationState.DeAuthenticated)
                {
                    state[ecu] = AuthenticationState.DeAuthenticated;
                    changes.Add(Change(ecu, time, AuthenticationState.DeAuthenticated, t.FrameIndices,
                        sid == 0x10
                            ? "Authentication state reset: session change recorded (state observed before the change was " + StateName(before) + ")."
                            : "Authentication state reset: ECU reset recorded (state observed before the reset was " + StateName(before) + ")."));
                }
                continue;
            }

            if (sid != 0x29)
            {
                if (nrc == 0x34 && t.Outcome == DiagnosticOutcome.Negative)
                    findings.Add(new(RequiredByService, ecu,
                        string.Create(CultureInfo.InvariantCulture,
                            $"Service 0x{sid:X2} was refused with NRC 0x34 authenticationRequired (recorded state: {(state.TryGetValue(ecu, out var s0) ? StateName(s0) : "not observed")})."),
                        t.StartTimestampNanoseconds, t.FrameIndices));
                continue;
            }
            if (req.Length < 2) continue;

            var subFunction = (byte)(req[1] & 0x7F);
            var subName = UdsExtendedServices.AuthenticationSubFunctionName(subFunction);
            var requestBytes = Math.Max(0, req.Length - 2);

            if (positive && final is { Length: >= 3 } resp)
            {
                var rp = resp[2];
                var next = StateAfter(subFunction, rp);
                failures[ecu] = 0;
                if (subFunction is 0x01 or 0x02 && rp is 0x11 or 0x13) certificateSeen.Add(ecu);
                if (subFunction is 0x03 or 0x06 or 0x07 && !certificateSeen.Contains(ecu) &&
                    !(state.TryGetValue(ecu, out var cur) && cur != AuthenticationState.DeAuthenticated))
                    findings.Add(new(OutOfSequence, ecu, $"{subName} answered without a recorded certificate verification.",
                        t.StartTimestampNanoseconds, t.FrameIndices));
                if (rp == 0x01)
                    findings.Add(new(GeneralReject, ecu, $"{subName} answered with returnParameter generalReject.",
                        t.StartTimestampNanoseconds, t.FrameIndices));
                if (next is { } ns)
                {
                    var had = state.TryGetValue(ecu, out var prev);
                    state[ecu] = ns;
                    if (!had || prev != ns)
                        changes.Add(Change(ecu, time, ns, t.FrameIndices,
                            $"Authentication: {StateName(ns)} (returnParameter 0x{rp:X2} reported by the ECU)."));
                }
                rows.Add(new AuthenticationRow(ecu, t.StartTimestampNanoseconds, subFunction, subName, true, rp,
                    UdsExtendedServices.AuthenticationReturnName(rp), null, string.Empty, requestBytes,
                    Math.Max(0, resp.Length - 3), next ?? (state.TryGetValue(ecu, out var keep) ? keep : null), 0, t.FrameIndices));
            }
            else
            {
                var attempts = failures.GetValueOrDefault(ecu) + (nrc is not null ? 1 : 0);
                if (nrc is not null) failures[ecu] = attempts;
                var nrcText = nrc is { } c ? UdsServiceDecoder.NrcName(c) : "no positive response";
                rows.Add(new AuthenticationRow(ecu, t.StartTimestampNanoseconds, subFunction, subName, false, null,
                    string.Empty, nrc, nrcText, requestBytes, 0, state.TryGetValue(ecu, out var st) ? st : null, attempts,
                    t.FrameIndices));
                if (nrc == 0x36)
                    findings.Add(new(AttemptsExceeded, ecu,
                        string.Create(CultureInfo.InvariantCulture, $"{subName} refused with NRC 0x36 after {attempts} consecutive refusal(s)."),
                        t.StartTimestampNanoseconds, t.FrameIndices));
                else if (nrc is { } code && code != 0x78)
                    findings.Add(new(Refused, ecu,
                        string.Create(CultureInfo.InvariantCulture, $"{subName} refused with NRC 0x{code:X2} ({nrcText}); {attempts} consecutive refusal(s) recorded."),
                        t.StartTimestampNanoseconds, t.FrameIndices));
            }
        }
        return new AuthenticationReport(rows,
            findings.OrderBy(f => f.TimestampNanoseconds).ThenBy(f => f.RuleId, StringComparer.Ordinal).ToArray(), changes);
    }

    private static DiagnosticStateChange Change(string ecu, long time, AuthenticationState state,
        IReadOnlyList<int> frames, string description) =>
        new(ecu, DiagnosticStateChangeKind.AuthenticationChanged, time, (int)state, frames, description);

    private static byte[]? FinalResponse(DiagnosticTransaction t)
    {
        for (var i = t.Responses.Count - 1; i >= 0; i--)
        {
            var p = t.Responses[i].Payload;
            if (p.Length >= 3 && p[0] == 0x7F && p[2] == 0x78) continue;
            return p;
        }
        return null;
    }
}
