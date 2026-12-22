using System.Text.RegularExpressions;

namespace RbgCanInsight.Analysis.Reports;

/// <summary>Hook that removes identifying values (VIN, serial numbers, file paths, author names) from text that
/// leaves the application in a report or an export. Implementations must be deterministic and pure.</summary>
public interface IRedactor
{
    /// <summary>Redacts free text: VIN-shaped tokens and absolute file paths.</summary>
    string Redact(string text);

    /// <summary>Redacts the value of an identification DID (VIN, serial number, ...).</summary>
    string RedactIdentifier(int did, string name, string value, bool isSensitive);

    /// <summary>Redacts an author or user name.</summary>
    string RedactPerson(string name);
}

/// <summary>Leaves everything unchanged.</summary>
public sealed class NullRedactor : IRedactor
{
    public static NullRedactor Instance { get; } = new();
    public string Redact(string text) => text;
    public string RedactIdentifier(int did, string name, string value, bool isSensitive) => value;
    public string RedactPerson(string name) => name;
}

/// <summary>Default redaction shared by the report writers: a VIN keeps only its last characters, serial-number-like
/// values become <c>[redacted serial]</c>, absolute file paths shrink to the file name and authors are hidden.</summary>
public sealed class DefaultRedactor(int vinVisibleCharacters = 4) : IRedactor
{
    private const int VinDid = 0xF190;
    public const string PersonPlaceholder = "[redacted author]";
    public const string SerialPlaceholder = "[redacted serial]";

    private static readonly Regex VinPattern = new(
        "(?<![A-Za-z0-9])(?=[A-HJ-NPR-Z0-9]*[0-9])(?=[A-HJ-NPR-Z0-9]*[A-Z])[A-HJ-NPR-Z0-9]{17}(?![A-Za-z0-9])",
        RegexOptions.CultureInvariant | RegexOptions.Compiled, TimeSpan.FromSeconds(5));

    // Directory names of drive-letter and UNC paths may contain spaces ("C:\Users\Jane Doe\..."), so they are matched
    // up to the next separator; the file name may too when it ends in an extension ("my trace.blf").
    private static readonly Regex PathPattern = new(
        @"(?:(?:[A-Za-z]:[\\/]|\\\\[^\\/\s]+[\\/])(?:[^\\/:*?""<>|\r\n]+[\\/])*(?<name>[^\\/:*?""<>|\r\n]*?\.[A-Za-z0-9]{1,8}(?![A-Za-z0-9])|[^\\/:*?""<>|\r\n\s]*)" +
        @"|/(?:home|Users|tmp|var|mnt|media|opt|root|srv|data)/(?:[^\\/:*?""<>|\r\n\s]+[\\/])*(?<name>[^\\/:*?""<>|\r\n\s]*))",
        RegexOptions.CultureInvariant | RegexOptions.Compiled, TimeSpan.FromSeconds(5));

    private int Keep => Math.Clamp(vinVisibleCharacters, 0, 17);

    public string Redact(string text)
    {
        if (string.IsNullOrEmpty(text)) return text ?? "";
        var keep = Keep;
        text = VinPattern.Replace(text, m => new string(AiTraceContextExport.MaskCharacter, 17 - keep) + m.Value[^keep..]);
        return PathPattern.Replace(text, m => m.Groups["name"].Value);
    }

    public string RedactIdentifier(int did, string name, string value, bool isSensitive)
    {
        value ??= "";
        if (did == VinDid || AiTraceContextExport.LooksLikeVin(value)) return AiTraceContextExport.MaskKeepingEnd(value, Keep);
        if (isSensitive || (name ?? "").Contains("serial", StringComparison.OrdinalIgnoreCase) || AiTraceContextExport.LooksLikeSerial(value))
            return SerialPlaceholder;
        return Redact(value);
    }

    public string RedactPerson(string name) => string.IsNullOrWhiteSpace(name) ? "" : PersonPlaceholder;
}
