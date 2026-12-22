using System.Globalization;
using System.Runtime.CompilerServices;
using RbgCanInsight.Domain;

namespace RbgCanInsight.TraceIO;

/// <summary>
/// PCAN-View .trc trace reader. Supports the common 1.x layout
/// ("1)  123.4  Rx  0100  8  01 02 ...") and the 2.x layout
/// ("1  123.456 DT 0100 Rx 8 01 02 ..."), tolerating minor column variations.
/// </summary>
public static class TrcImporter
{
    public static async IAsyncEnumerable<CanFrame> ReadAsync(
        string path,
        [EnumeratorCancellation] CancellationToken cancellationToken = default,
        TraceImportHealth? diagnostics = null)
    {
        await using var stream = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite,
            bufferSize: 1 << 20, FileOptions.SequentialScan);
        using var reader = new StreamReader(stream, bufferSize: 1 << 20);
        long sequence = 0;
        long lineNumber = 0;
        ColumnLayout? layout = null;
        while (await reader.ReadLineAsync(cancellationToken) is { } line)
        {
            lineNumber++;
            diagnostics?.RecordTextLine();
            if (string.IsNullOrWhiteSpace(line) ||
                line.AsSpan().TrimStart().StartsWith(";", StringComparison.Ordinal))
            {
                // PCAN-View 2.x declares its exact column order: ";$COLUMNS=N,O,T,B,I,d,R,L,D".
                var meta = line.Trim();
                if (meta.StartsWith(";$COLUMNS=", StringComparison.OrdinalIgnoreCase))
                {
                    var columns = meta[10..].Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
                    layout = ColumnLayout.From(columns);
                }
                diagnostics?.RecordMetadataLine();
                continue;
            }

            if (ProcessLine(line, layout, out var isStatus, out var statusType, out var frame, out var counters))
            {
                if (isStatus)
                {
                    if (frame is { } errorRow)
                        yield return errorRow with { Sequence = ++sequence };
                    else if (counters is { } counterRow)
                        diagnostics?.RecordLogged(counterRow);
                    else
                        diagnostics?.RecordSkippedStatusRow(statusType);
                }
                else if (frame is { } dataFrame)
                {
                    yield return dataFrame with { Sequence = ++sequence };
                }
                continue;
            }

            diagnostics?.RecordRejectedLine(
                "Unrecognized, invalid DLC or incomplete PCAN-TRC data record.", lineNumber);
        }
    }

    private readonly record struct ColumnLayout(
        string[] Columns,
        bool SupportsDataParse,
        bool HasType,
        int TypeIndex,
        int NumberIndex,
        int OffsetIndex,
        int BusIndex)
    {
        public static ColumnLayout From(string[] columns)
        {
            var hasO = false;
            var hasL = false;
            var hasType = false;
            int typeIndex = -1, numberIndex = -1, offsetIndex = -1, busIndex = -1;
            for (var i = 0; i < columns.Length; i++)
            {
                switch (columns[i])
                {
                    case "O": hasO = true; if (offsetIndex < 0) offsetIndex = i; break;
                    case "L" or "l": hasL = true; break;
                    case "T": hasType = true; if (typeIndex < 0) typeIndex = i; break;
                    case "N": if (numberIndex < 0) numberIndex = i; break;
                    case "B": if (busIndex < 0) busIndex = i; break;
                }
            }
            return new ColumnLayout(columns, hasO && hasL, hasType, typeIndex, numberIndex, offsetIndex, busIndex);
        }
    }

    private static bool ProcessLine(
        string line,
        ColumnLayout? layout,
        out bool isStatus,
        out string statusType,
        out CanFrame? frame,
        out LoggedControllerStatus? counters)
    {
        var span = line.AsSpan().Trim();
        Span<Range> cells = stackalloc Range[128];
        var count = TraceImporter.Tokenize(span, cells);

        // Status rows (ER error frame, EC error counters, ST bus status): recognised by layout, otherwise counted.
        if (TryReadStatusRow(span, cells, count, layout, out statusType, out var errorFrame, out counters))
        {
            isStatus = true;
            frame = errorFrame;
            return true;
        }

        isStatus = false;
        // Only the standard PEAK layout (offset + length columns) is parsed by column;
        // any other header keeps the tolerant heuristic parser.
        try
        {
            frame = layout is { SupportsDataParse: true } col
                ? ParseWithColumns(span, cells, count, col.Columns)
                : Parse(span, cells, count);
        }
        catch (Exception ex) when (ex is FormatException or OverflowException or ArgumentException)
        {
            frame = null;
        }
        return frame is not null;
    }

    /// <summary>
    /// Column-driven PCAN-TRC 2.x record. Honors the declared column order
    /// (including the bus column), takes the bus as the channel, treats 8-digit
    /// identifiers as 29-bit and skips status/error-counter rows without an ID.
    /// </summary>
    internal static CanFrame? ParseWithColumns(string line, string[] columns)
    {
        var span = line.AsSpan().Trim();
        Span<Range> cells = stackalloc Range[128];
        var count = TraceImporter.Tokenize(span, cells);
        return ParseWithColumns(span, cells, count, columns);
    }

    private static CanFrame? ParseWithColumns(ReadOnlySpan<char> span, ReadOnlySpan<Range> cells, int count, string[] columns)
    {
        var cursor = 0;
        ReadOnlySpan<char> type = default, idText = default;
        var transmitted = false;
        int bus = 0, length = -1;
        double milliseconds = 0;
        var seenNumber = false;
        var lengthIsBytesOnly = false;
        foreach (var column in columns)
        {
            if (column == "D")
                break; // Data bytes are the remaining tokens; handled below.
            if (cursor >= count)
                return null;
            var token = span[cells[cursor]];
            switch (column)
            {
                case "N":
                    if (!long.TryParse(token.TrimEnd(')'), NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
                        return null;
                    seenNumber = true;
                    break;
                case "O":
                    if (!double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out milliseconds))
                        return null;
                    break;
                case "T": type = token; break;
                case "B":
                    if (!int.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out bus)) return null;
                    break;
                case "I": idText = token; break;
                case "d": transmitted = token.Equals("Tx", StringComparison.OrdinalIgnoreCase); break;
                case "R": break;
                case "L":
                    if (!int.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out length)) return null;
                    lengthIsBytesOnly = false;
                    break;
                case "l":
                    if (!int.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out length)) return null;
                    lengthIsBytesOnly = true;
                    break;
                default: break; // unknown column: consume one token, never guess meaning
            }
            cursor++;
        }

        if (!seenNumber || type.IsEmpty) return null;
        // Status (ST), error (ER) and error-counter (EC) rows carry no CAN identifier.
        if (type is "ST" or "ER" or "EC" || idText.IsEmpty || idText is "-") return null;
        if (!uint.TryParse(idText, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var id))
            return null;
        var isRemote = type is "RR";
        var isFd = type is "FD" or "FB" or "FE" or "BI";
        var isBrs = type is "FB" or "BI";
        if (length is < 0 or > 64) return null;
        var dataTokens = count - cursor;
        var byteCount = isFd && !lengthIsBytesOnly && length is >= 9 and <= 15 && dataTokens == DlcToLength(length)
            ? DlcToLength(length)
            : length;
        if (!isRemote && (byteCount > 64 || dataTokens < byteCount)) return null;
        var payloadLength = isRemote ? 0 : byteCount;
        Span<byte> payload = stackalloc byte[64];
        for (var i = 0; i < payloadLength; i++)
            if (!byte.TryParse(span[cells[cursor + i]], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out payload[i]))
                return null;

        var flags = isRemote ? CanFrameFlags.Remote : CanFrameFlags.None;
        // PEAK writes 8 hex digits for 29-bit identifiers and 4 for 11-bit ones.
        if (idText.Length > 4 || id > 0x7FF) flags |= CanFrameFlags.Extended;
        if (isFd) flags |= CanFrameFlags.FlexibleDataRate;
        if (isBrs) flags |= CanFrameFlags.BitRateSwitch;
        if (transmitted) flags |= CanFrameFlags.Transmit;
        if (isRemote && length > 8) return null;
        return new CanFrame(Math.Max(bus, 0), id, payload[..payloadLength],
            checked((long)Math.Round(milliseconds * 1_000_000d)), flags,
            declaredDataLength: isRemote ? (byte)length : null);
    }

    /// <summary>
    /// Recognises PCAN-View status rows by their type column (ER, EC, ST). The exact column layout of these rows is NOT
    /// verified against the PEAK specification (it cannot be checked offline); only the following conservative shape is
    /// accepted, anything else is returned as an unrecognised status row so the importer counts it ("skipped N status
    /// rows") instead of dropping it silently:
    /// <list type="bullet">
    /// <item>ER: message number, time offset [ms] and (when a bus column is declared) bus number parse; the remaining
    /// columns are ignored. Result: an error frame (channel = bus, no identifier, no payload).</item>
    /// <item>EC: as ER plus the last two tokens are non-negative integers, read as transmit and receive error counter in
    /// that order (assumption, labelled in the state text). Result: a controller status record.</item>
    /// <item>ST: always counted as skipped (bus status text is not interpreted).</item>
    /// </list>
    /// Returns false for ordinary data rows and comments.
    /// </summary>
    public static bool TryReadStatusRow(string line, string[]? columns, out string type, out CanFrame? errorFrame,
        out LoggedControllerStatus? counters)
    {
        var layout = columns is not null ? ColumnLayout.From(columns) : (ColumnLayout?)null;
        var span = line.AsSpan().Trim();
        Span<Range> cells = stackalloc Range[128];
        var count = TraceImporter.Tokenize(span, cells);
        return TryReadStatusRow(span, cells, count, layout, out type, out errorFrame, out counters);
    }

    private static bool TryReadStatusRow(
        ReadOnlySpan<char> span,
        ReadOnlySpan<Range> cells,
        int count,
        ColumnLayout? layout,
        out string type,
        out CanFrame? errorFrame,
        out LoggedControllerStatus? counters)
    {
        type = "";
        errorFrame = null;
        counters = null;
        var columnMode = layout is { HasType: true };
        var typeIndex = columnMode ? layout!.Value.TypeIndex : 2;
        if (count <= typeIndex || typeIndex < 0) return false;
        var candidate = span[cells[typeIndex]];
        if (candidate is not ("ER" or "EC" or "ST")) return false;
        type = candidate is "ER" ? "ER" : candidate is "EC" ? "EC" : "ST";
        if (candidate is "ST") return true;

        // Message number and time offset must be where the declared (or classic) layout puts them.
        var numberIndex = columnMode ? layout!.Value.NumberIndex : 0;
        var offsetIndex = columnMode ? layout!.Value.OffsetIndex : 1;
        if (numberIndex < 0 || offsetIndex < 0 || numberIndex >= count || offsetIndex >= count) return true;
        if (!long.TryParse(span[cells[numberIndex]].TrimEnd(')'), NumberStyles.Integer, CultureInfo.InvariantCulture, out _) ||
            !double.TryParse(span[cells[offsetIndex]], NumberStyles.Float, CultureInfo.InvariantCulture, out var milliseconds) ||
            double.IsNaN(milliseconds) || double.IsInfinity(milliseconds) || milliseconds < 0 || milliseconds > 1e13)
            return true;
        var bus = 0;
        var busIndex = columnMode ? layout!.Value.BusIndex : -1;
        if (busIndex >= 0 && (busIndex >= count ||
                              !int.TryParse(span[cells[busIndex]], NumberStyles.Integer, CultureInfo.InvariantCulture, out bus) || bus < 0))
            return true;
        var timestamp = checked((long)Math.Round(milliseconds * 1_000_000d));
        if (candidate is "ER")
        {
            errorFrame = new CanFrame(bus, 0, [], timestamp, CanFrameFlags.Error);
            return true;
        }
        if (count >= 2 &&
            int.TryParse(span[cells[count - 2]], NumberStyles.None, CultureInfo.InvariantCulture, out var tx) &&
            int.TryParse(span[cells[count - 1]], NumberStyles.None, CultureInfo.InvariantCulture, out var rx) &&
            count - 2 > typeIndex)
            counters = new LoggedControllerStatus(timestamp, bus, "TRC error counters (Tx, Rx order assumed)", tx, rx);
        return true;
    }

    private static int DlcToLength(int dlc) => dlc switch
    {
        <= 8 => dlc, 9 => 12, 10 => 16, 11 => 20, 12 => 24, 13 => 32, 14 => 48, 15 => 64, _ => dlc
    };

    internal static CanFrame? Parse(string line)
    {
        var span = line.AsSpan().Trim();
        if (span.IsEmpty || span[0] == ';')
        {
            return null;
        }

        Span<Range> cells = stackalloc Range[128];
        var count = TraceImporter.Tokenize(span, cells);
        return Parse(span, cells, count);
    }

    private static CanFrame? Parse(ReadOnlySpan<char> span, ReadOnlySpan<Range> cells, int count)
    {
        if (span.IsEmpty || span[0] == ';')
        {
            return null;
        }

        if (count < 4)
        {
            return null;
        }

        // Column 0 is the message number: "1)" in 1.x, "1" in 2.x.
        var first = span[cells[0]].TrimEnd(')');
        if (!long.TryParse(first, NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
        {
            return null;
        }

        if (!double.TryParse(span[cells[1]], NumberStyles.Float, CultureInfo.InvariantCulture, out var milliseconds))
        {
            return null;
        }

        // Walk the remaining columns: skip direction/type mnemonics, take the first hex token as
        // the identifier, then the first small integer as the DLC, then the data bytes.
        uint? identifier = null;
        var dataLength = -1;
        var dataStart = -1;
        var isFd = false;
        var isBrs = false;
        var isRemote = false;
        var isTransmit = false;
        for (var index = 2; index < count; index++)
        {
            var token = span[cells[index]];
            if (identifier is null)
            {
                if (IsMnemonic(token))
                {
                    isFd |= token is "FD" || token is "FB" || token is "FE" || token is "BI";
                    isBrs |= token is "FB" || token is "BI";
                    isRemote |= token is "RR";
                    isTransmit |= token is "Tx";
                    continue;
                }

                // Error frames and bus state lines have no parsable ID; skip the whole line.
                if (uint.TryParse(token, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var id))
                {
                    identifier = id;
                    continue;
                }

                return null;
            }

            if (dataLength < 0)
            {
                if (IsMnemonic(token))
                {
                    isRemote |= token is "RR";
                    isTransmit |= token is "Tx";
                    continue;
                }

                if (int.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out var length))
                {
                    if (length is < 0 or > 64) return null;
                    dataLength = length;
                    dataStart = index + 1;
                    break;
                }

                return null;
            }
        }

        if (identifier is null || dataLength < 0 || dataStart < 0)
        {
            return null;
        }

        if (isRemote && dataLength > 8) return null;
        if (!isRemote && count - dataStart < dataLength)
            return null; // A short capture row must not become a full CAN payload.
        var payloadLength = isRemote ? 0 : dataLength;
        Span<byte> data = stackalloc byte[64];
        for (var index = 0; index < payloadLength; index++)
        {
            if (!byte.TryParse(span[cells[dataStart + index]],
                    NumberStyles.HexNumber, CultureInfo.InvariantCulture, out data[index]))
                return null;
        }

        var flags = isRemote ? CanFrameFlags.Remote : CanFrameFlags.None;
        if (isTransmit) flags |= CanFrameFlags.Transmit;
        if (identifier > 0x7FF)
        {
            flags |= CanFrameFlags.Extended;
        }

        if (isFd)
        {
            flags |= CanFrameFlags.FlexibleDataRate;
        }

        if (isBrs)
        {
            flags |= CanFrameFlags.BitRateSwitch;
        }

        return new CanFrame(
            0,
            identifier.Value,
            data[..payloadLength],
            checked((long)Math.Round(milliseconds * 1_000_000d)),
            flags,
            declaredDataLength: isRemote ? (byte)dataLength : null);
    }

    private static bool IsMnemonic(ReadOnlySpan<char> token) =>
        token is "Rx" or "Tx" or "DT" or "FD" or "FB" or "FE" or "BI" or "RR" or "ST" or "ER" or "EC";
}
