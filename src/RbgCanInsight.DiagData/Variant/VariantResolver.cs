using System.Globalization;
using System.Text;

namespace RbgCanInsight.DiagData;

/// <summary>One identification value read from the trace: the data bytes that followed the DID in a positive
/// ReadDataByIdentifier response.</summary>
public sealed record ObservedDidData(int Did, byte[] Data);

public enum VariantResolutionStatus
{
    /// <summary>Exactly one variant's identification pattern is satisfied by the observed values.</summary>
    Resolved,
    /// <summary>Several variants are satisfied equally; none is selected.</summary>
    Ambiguous,
    /// <summary>The catalogs declare patterns, but the trace holds none of the identification DIDs they need.</summary>
    NoEvidence,
    /// <summary>Identification values were observed and no variant's pattern accepts them.</summary>
    NoMatch,
    /// <summary>The catalogs declare no variant patterns, so no selection can be made from identification data.</summary>
    NoPatterns
}

public sealed record VariantCandidate(
    DidCatalog Catalog, int Satisfied, int Contradicted, int Unobserved, int Unverifiable, IReadOnlyList<string> Reasons)
{
    public bool FullyMatches => Contradicted == 0 && Unobserved == 0 && Unverifiable == 0 && Satisfied > 0;
}

public sealed record VariantResolution(
    VariantResolutionStatus Status, DidCatalog? Selected, IReadOnlyList<VariantCandidate> Candidates, string Explanation);

/// <summary>
/// Picks the active ECU variant from observed identification values (for example F187 / F189 / F18A reads).
/// A variant is selected only when every one of its MATCHING-PARAMETER conditions is evidenced by the trace; a
/// condition that cannot be evaluated never counts as satisfied, and ties are reported instead of broken.
/// </summary>
public static class VariantResolver
{
    public static VariantResolution Resolve(
        IReadOnlyList<DidCatalog> variants, IEnumerable<ObservedDidData> observations)
    {
        ArgumentNullException.ThrowIfNull(variants);
        ArgumentNullException.ThrowIfNull(observations);
        // The latest observation of a DID wins: a re-flash can change identification mid-trace.
        var latest = new Dictionary<int, byte[]>();
        foreach (var observation in observations) latest[observation.Did] = observation.Data;

        var withPatterns = variants.Where(v => v.VariantMatches.Count > 0).ToArray();
        if (withPatterns.Length == 0)
            return new VariantResolution(VariantResolutionStatus.NoPatterns, variants.Count == 1 ? variants[0] : null, [],
                variants.Count == 1
                    ? "The only catalog is used: no variant patterns are declared."
                    : "No variant patterns are declared, so the variant cannot be derived from identification data.");

        var candidates = withPatterns.Select(v => Evaluate(v, latest)).ToArray();
        var full = candidates.Where(c => c.FullyMatches).ToArray();
        if (full.Length == 1)
            return new VariantResolution(VariantResolutionStatus.Resolved, full[0].Catalog, candidates,
                $"Variant '{full[0].Catalog.Ecu}' matches {full[0].Satisfied} identification condition(s).");
        if (full.Length > 1)
            return new VariantResolution(VariantResolutionStatus.Ambiguous, null, candidates,
                "Several variants match the observed identification: " +
                string.Join(", ", full.Select(c => c.Catalog.Ecu)) + ".");
        if (candidates.All(c => c.Satisfied == 0 && c.Contradicted == 0))
            return new VariantResolution(VariantResolutionStatus.NoEvidence, null, candidates,
                "The trace holds none of the identification values the variant patterns need.");
        return new VariantResolution(VariantResolutionStatus.NoMatch, null, candidates,
            "No variant pattern is fully satisfied by the observed identification values.");
    }

    public static VariantCandidate Evaluate(DidCatalog catalog, IReadOnlyDictionary<int, byte[]> latest)
    {
        int satisfied = 0, contradicted = 0, unobserved = 0, unverifiable = 0;
        var reasons = new List<string>();
        foreach (var match in catalog.VariantMatches)
        {
            if (match.Did is not { } did)
            {
                unverifiable++;
                reasons.Add($"Condition '{match.ParameterName}' names a service whose DID is unknown.");
            }
            else if (!latest.TryGetValue(did, out var data))
            {
                unobserved++;
                reasons.Add($"DID 0x{did:X4} was not read in the trace.");
            }
            else if (Matches(data, match.ExpectedValue))
            {
                satisfied++;
                reasons.Add($"DID 0x{did:X4} equals '{match.ExpectedValue}'.");
            }
            else
            {
                contradicted++;
                reasons.Add($"DID 0x{did:X4} is '{Describe(data)}', expected '{match.ExpectedValue}'.");
            }
        }
        return new VariantCandidate(catalog, satisfied, contradicted, unobserved, unverifiable, reasons);
    }

    /// <summary>Accepts the expected value as ASCII text, a hex byte string (optionally 0x-prefixed or
    /// space-separated) or a decimal number compared as a big-endian integer.</summary>
    public static bool Matches(byte[] data, string expected)
    {
        expected = expected.Trim();
        if (expected.Length == 0) return false;
        var text = AsText(data);
        if (text is not null && string.Equals(text, expected, StringComparison.Ordinal)) return true;
        if (TryHex(expected, out var bytes) && bytes.AsSpan().SequenceEqual(data)) return true;
        if (ulong.TryParse(expected, NumberStyles.None, CultureInfo.InvariantCulture, out var number) &&
            data.Length is > 0 and <= 8)
        {
            ulong value = 0;
            foreach (var b in data) value = (value << 8) | b;
            return value == number;
        }
        return false;
    }

    private static string? AsText(byte[] data)
    {
        var end = data.Length;
        while (end > 0 && (data[end - 1] == 0 || data[end - 1] == 0x20)) end--;
        if (end == 0) return null;
        for (var i = 0; i < end; i++)
            if (data[i] is < 0x20 or > 0x7E) return null;
        return Encoding.ASCII.GetString(data, 0, end);
    }

    private static bool TryHex(string text, out byte[] bytes)
    {
        bytes = [];
        var cleaned = text.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? text[2..] : text;
        cleaned = cleaned.Replace(" ", "", StringComparison.Ordinal);
        if (cleaned.Length == 0 || cleaned.Length % 2 != 0) return false;
        // Pure decimal digits are ambiguous with a hex string; they are compared numerically instead.
        if (!text.StartsWith("0x", StringComparison.OrdinalIgnoreCase) && !text.Contains(' ') &&
            cleaned.All(char.IsAsciiDigit))
            return false;
        var result = new byte[cleaned.Length / 2];
        for (var i = 0; i < result.Length; i++)
            if (!byte.TryParse(cleaned.AsSpan(i * 2, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out result[i]))
                return false;
        bytes = result;
        return true;
    }

    private static string Describe(byte[] data) =>
        AsText(data) ?? Convert.ToHexString(data);
}
