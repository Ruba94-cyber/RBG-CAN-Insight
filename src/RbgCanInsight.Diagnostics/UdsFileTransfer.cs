using System.Globalization;
using System.Text;

namespace RbgCanInsight.Diagnostics;

/// <summary>modeOfOperation of UDS service 0x38 RequestFileTransfer (ISO 14229-1:2020).</summary>
public enum UdsFileMode { AddFile = 1, DeleteFile = 2, ReplaceFile = 3, ReadFile = 4, ReadDir = 5, ResumeFile = 6 }

/// <summary>Parsed 0x38 request. <see cref="Problem"/> is non-empty when a field was missing or inconsistent;
/// fields that could not be read stay null.</summary>
public sealed record UdsFileRequest(
    byte ModeByte, UdsFileMode? Mode, int? DeclaredPathLength, string? Path, bool PathTruncated,
    byte? DataFormatIdentifier, int? FileSizeParameterLength, ulong? FileSizeUncompressed,
    ulong? FileSizeCompressed, string Problem);

/// <summary>Parsed 0x78 positive response.</summary>
public sealed record UdsFileResponse(
    byte ModeByte, UdsFileMode? Mode, int? LengthFormatIdentifier, ulong? MaxNumberOfBlockLength,
    byte? DataFormatIdentifier, ulong? FileSizeOrDirInfoUncompressed, ulong? FileSizeCompressed,
    ulong? FilePosition, string Problem);

/// <summary>What a file-transfer session did, attached to <see cref="UdsTransferSession"/>. The file
/// path is shown as sent by the tester; file content is never decoded or displayed.</summary>
public sealed record UdsFileTransferInfo(
    UdsFileMode Mode, string? Path, ulong? DeclaredSize, ulong? ResumePosition, bool IsDirectoryListing);

/// <summary>Parser for ISO 14229-1:2020 service 0x38. Layouts (request): modeOfOperation (1),
/// filePathAndNameLength (2), filePathAndName (n), then for add/replace/read/resume a
/// dataFormatIdentifier (1), and for add/replace/resume fileSizeParameterLength (1) followed by
/// fileSizeUncompressed and fileSizeCompressed. Response: modeOfOperation (1), except for delete a
/// lengthFormatIdentifier (1), maxNumberOfBlockLength and dataFormatIdentifier, then mode specific
/// size fields (read file / read dir: 2-byte length + sizes; resume: 8-byte file position).
/// Never throws; malformed input yields a populated <c>Problem</c>.</summary>
public static class UdsFileTransfer
{
    public const byte Sid = 0x38;
    public const int MaxPathBytes = 512;

    public static string ModeName(byte mode) => mode switch
    {
        1 => "AddFile", 2 => "DeleteFile", 3 => "ReplaceFile", 4 => "ReadFile", 5 => "ReadDir", 6 => "ResumeFile",
        _ => $"modeOfOperation 0x{mode:X2}"
    };

    private static UdsFileMode? ToMode(byte mode) => mode is >= 1 and <= 6 ? (UdsFileMode)mode : null;

    private static bool HasDataFormat(UdsFileMode mode) => mode != UdsFileMode.DeleteFile && mode != UdsFileMode.ReadDir;
    private static bool HasSizes(UdsFileMode mode) => mode is UdsFileMode.AddFile or UdsFileMode.ReplaceFile or UdsFileMode.ResumeFile;

    public static UdsFileRequest ParseRequest(byte[] request)
    {
        if (request.Length < 2 || request[0] != Sid)
            return new UdsFileRequest(request.Length > 1 ? request[1] : (byte)0, null, null, null, false, null, null, null, null,
                "Truncated RequestFileTransfer");
        var modeByte = request[1];
        var mode = ToMode(modeByte);
        if (mode is null)
            return new UdsFileRequest(modeByte, null, null, null, false, null, null, null, null, "Unknown modeOfOperation");
        if (request.Length < 4)
            return new UdsFileRequest(modeByte, mode, null, null, false, null, null, null, null, "Truncated file path length");

        var declared = (request[2] << 8) | request[3];
        var available = request.Length - 4;
        var take = Math.Min(Math.Min(declared, available), MaxPathBytes);
        var truncated = declared > available;
        var path = SanitizePath(request.AsSpan(4, take));
        var problem = truncated ? $"File path truncated ({available} of {declared} byte(s) present)" : string.Empty;
        if (declared > MaxPathBytes) problem = string.IsNullOrEmpty(problem) ? $"File path longer than {MaxPathBytes} bytes, shortened" : problem;
        var position = 4 + declared;
        byte? dfi = null;
        int? sizeLen = null;
        ulong? uncompressed = null, compressed = null;
        if (!truncated && HasDataFormat(mode.Value))
        {
            if (request.Length <= position)
                problem = Append(problem, "dataFormatIdentifier missing");
            else
            {
                dfi = request[position++];
                if (HasSizes(mode.Value))
                {
                    if (request.Length <= position) problem = Append(problem, "fileSizeParameterLength missing");
                    else
                    {
                        sizeLen = request[position++];
                        var n = sizeLen.Value;
                        if (n is < 1 or > 8 || request.Length < position + 2 * n)
                            problem = Append(problem, "file size fields truncated or invalid length");
                        else
                        {
                            uncompressed = ReadBigEndian(request.AsSpan(position, n));
                            compressed = ReadBigEndian(request.AsSpan(position + n, n));
                        }
                    }
                }
            }
        }
        return new UdsFileRequest(modeByte, mode, declared, path, truncated, dfi, sizeLen, uncompressed, compressed, problem);
    }

    public static UdsFileResponse ParseResponse(byte[] response)
    {
        if (response.Length < 2 || response[0] != Sid + 0x40)
            return new UdsFileResponse(response.Length > 1 ? response[1] : (byte)0, null, null, null, null, null, null, null,
                "Truncated RequestFileTransfer response");
        var modeByte = response[1];
        var mode = ToMode(modeByte);
        if (mode is null)
            return new UdsFileResponse(modeByte, null, null, null, null, null, null, null, "Unknown modeOfOperation");
        if (mode == UdsFileMode.DeleteFile)
            return new UdsFileResponse(modeByte, mode, null, null, null, null, null, null,
                response.Length > 2 ? "Unexpected trailing bytes" : string.Empty);
        if (response.Length < 3)
            return new UdsFileResponse(modeByte, mode, null, null, null, null, null, null, "lengthFormatIdentifier missing");
        var lfi = response[2];
        var count = lfi >> 4;
        if (count is < 1 or > 8 || response.Length < 3 + count + 1)
            return new UdsFileResponse(modeByte, mode, lfi, null, null, null, null, null,
                "maxNumberOfBlockLength or dataFormatIdentifier truncated");
        var max = ReadBigEndian(response.AsSpan(3, count));
        var position = 3 + count;
        var dfi = response[position++];
        ulong? size = null, compressed = null, filePosition = null;
        var problem = string.Empty;
        switch (mode)
        {
            case UdsFileMode.ReadFile or UdsFileMode.ReadDir:
            {
                if (response.Length < position + 2) { problem = "fileSizeOrDirInfoParameterLength missing"; break; }
                var n = (response[position] << 8) | response[position + 1];
                position += 2;
                var fields = mode == UdsFileMode.ReadFile ? 2 : 1;
                if (n is < 1 or > 8 || response.Length < position + fields * n)
                { problem = "size fields truncated or invalid length"; break; }
                size = ReadBigEndian(response.AsSpan(position, n));
                if (fields == 2) compressed = ReadBigEndian(response.AsSpan(position + n, n));
                break;
            }
            case UdsFileMode.ResumeFile:
                if (response.Length < position + 8) problem = "filePosition truncated";
                else filePosition = ReadBigEndian(response.AsSpan(position, 8));
                break;
        }
        return new UdsFileResponse(modeByte, mode, lfi, max, dfi, size, compressed, filePosition, problem);
    }

    /// <summary>One-line request text for conversation rows.</summary>
    public static string DescribeRequest(byte[] request, out string objectText)
    {
        var r = ParseRequest(request);
        objectText = r.Path ?? string.Empty;
        var parts = new List<string> { ModeName(r.ModeByte) };
        if (r.Path is { Length: > 0 } p) parts.Add($"path \"{p}\"");
        if (r.DataFormatIdentifier is { } dfi) parts.Add($"dataFormat 0x{dfi:X2}");
        if (r.FileSizeUncompressed is { } u) parts.Add(Fmt($"size {u} byte(s)"));
        if (r.FileSizeCompressed is { } c && c != r.FileSizeUncompressed) parts.Add(Fmt($"compressed {c} byte(s)"));
        if (r.Problem.Length > 0) parts.Add(r.Problem);
        return string.Join(" · ", parts);
    }

    public static string DescribeResponse(byte[] response)
    {
        var r = ParseResponse(response);
        var parts = new List<string> { ModeName(r.ModeByte) + " accepted" };
        if (r.MaxNumberOfBlockLength is { } m) parts.Add(Fmt($"maxNumberOfBlockLength {m} byte(s)"));
        if (r.DataFormatIdentifier is { } dfi) parts.Add($"dataFormat 0x{dfi:X2}");
        if (r.FileSizeOrDirInfoUncompressed is { } s)
            parts.Add(r.Mode == UdsFileMode.ReadDir ? Fmt($"dirInfoLength {s} byte(s)") : Fmt($"size {s} byte(s)"));
        if (r.FileSizeCompressed is { } c && c != r.FileSizeOrDirInfoUncompressed) parts.Add(Fmt($"compressed {c} byte(s)"));
        if (r.FilePosition is { } fp) parts.Add(Fmt($"resume at position {fp}"));
        if (r.Problem.Length > 0) parts.Add(r.Problem);
        return string.Join(" · ", parts);
    }

    /// <summary>Reduces a path to its last component for sharing; use when exporting traces to third parties.</summary>
    public static string RedactPath(string? path)
    {
        if (string.IsNullOrEmpty(path)) return string.Empty;
        var cut = path.LastIndexOfAny(['/', '\\']);
        return cut >= 0 && cut < path.Length - 1 ? "[path]/" + path[(cut + 1)..] : "[path]";
    }

    internal static string SanitizePath(ReadOnlySpan<byte> bytes)
    {
        string text;
        try { text = new UTF8Encoding(false, true).GetString(bytes); }
        catch (ArgumentException) { text = Encoding.Latin1.GetString(bytes); }
        var sb = new StringBuilder(text.Length);
        foreach (var ch in text) sb.Append(char.IsControl(ch) ? '?' : ch);
        return sb.ToString();
    }

    private static ulong ReadBigEndian(ReadOnlySpan<byte> data)
    {
        ulong value = 0;
        foreach (var b in data) value = (value << 8) | b;
        return value;
    }

    private static string Append(string text, string add) => text.Length == 0 ? add : text + "; " + add;
    private static string Fmt(FormattableString s) => s.ToString(CultureInfo.InvariantCulture);
}
