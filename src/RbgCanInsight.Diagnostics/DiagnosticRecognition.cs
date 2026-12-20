namespace RbgCanInsight.Diagnostics;

/// <summary>How sure the engine is that a frame or conversation is diagnostic traffic.</summary>
public enum RecognitionConfidence
{
    /// <summary>Only the payload shape resembles a diagnostic message; the identifier is not a diagnostic one.</summary>
    Hypothetical,
    /// <summary>Well-formed message with a known service on an identifier learned from other diagnostic traffic.</summary>
    Probable,
    /// <summary>Standard diagnostic identifier, catalog hit or a matched request/response pair.</summary>
    Confirmed
}

public enum RecognitionProtocol { Uds, Obd, J1939Dm, Kwp }

public enum RecognitionAddressing { Normal, NormalFixed, Extended, Mixed, J1939 }

/// <summary>Result of recognising diagnostic traffic: how certain, which protocol and addressing,
/// and a one-line human readable reason for the certainty.</summary>
public sealed record DiagnosticRecognition(
    RecognitionConfidence Confidence,
    RecognitionProtocol Protocol,
    RecognitionAddressing Addressing,
    string Reason);

/// <summary>Classifies CAN identifiers that are conventionally used by ISO 15765 diagnostics.</summary>
public static class DiagnosticIdClassifier
{
    /// <summary>
    /// <see cref="RecognitionAddressing.Normal"/> for the 11-bit range 0x700-0x7FF,
    /// <see cref="RecognitionAddressing.NormalFixed"/> for 29-bit identifiers whose PDU format
    /// byte (bits 23..16) is 0xDA (physical) or 0xDB (functional), whatever the priority and
    /// reserved/data-page bits; <c>null</c> for everything else.
    /// </summary>
    public static RecognitionAddressing? ClassifyId(uint identifier, bool isExtended)
    {
        if (isExtended)
            return (identifier & 0x00FF0000u) is 0x00DA0000u or 0x00DB0000u
                ? RecognitionAddressing.NormalFixed
                : null;
        return identifier is >= 0x700u and <= 0x7FFu ? RecognitionAddressing.Normal : null;
    }

    /// <summary>True for a 29-bit functional request (PF 0xDB), any priority.</summary>
    public static bool IsFunctional29Bit(uint identifier) => (identifier & 0x00FF0000u) == 0x00DB0000u;
}

/// <summary>Single source for the one-line reasons shown next to a certainty level, so the
/// frame-level and transaction-level recognisers cannot drift apart.</summary>
public static class RecognitionReasons
{
    public const string StandardIdentifier = "Standard diagnostic identifier";
    public const string CatalogDid = "DID found in loaded catalog";
    public const string LearnedIdentifier = "Identifier learned from other diagnostic frames on this trace";
    public const string PayloadShapeOnly = "Payload looks like UDS but identifier is not a diagnostic one";
    public const string J1939Dm1 = "PGN 0xFECA is J1939 DM1";
    public const string J1939Dm2 = "PGN 0xFECB is J1939 DM2";
    public const string ObdIdentifier = "Standard OBD-II identifier and service";

    public static string RequestResponsePair(byte requestService, byte responseByte) =>
        $"Request and response pair (service 0x{requestService:X2} \u2192 0x{responseByte:X2})";
}
