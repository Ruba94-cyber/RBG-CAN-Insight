using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace RbgCanInsight.DiagData;

/// <summary>
/// Sequential walker over an <see cref="OdxDynamicLayout"/>: resolves parameter positions at decode time
/// (BYTE-POSITION / BIT-POSITION, parameter-length dependent positions, repeated fields, MUX switch key to case,
/// TABLE key to row, END-OF-PDU repetition) and yields physical values. It never executes COMPU-CODE, never
/// guesses (an unknown MUX case, an unknown table row or a too-short PDU leaves the rest raw and reports why) and
/// is bounded: nesting depth, repetitions (4096) and value count are capped.
/// </summary>
/// <remarks>
/// Units follow ISO 22901-1: a LEADING-LENGTH-INFO-TYPE prefix and a PARAM-LENGTH-INFO-TYPE length key give the
/// length of the data field (a LENGTH-KEY is read as a number of bits, a leading prefix as a number of bytes).
/// MUX case limits and TABLE-ROW keys are compared as closed ranges / numbers against the key value.
/// </remarks>
public static class OdxStructuredDecoder
{
    public const int MaximumRepetitions = 4096;
    private const int MaximumDepth = 24;
    private const int MaximumValues = 50000;
    /// <summary>Upper bound on visited nodes per decode. Nested repeated fields whose items emit no value (hidden or
    /// reserved parameters) would otherwise multiply their counts (4096^depth) without ever reaching the value cap.</summary>
    private const int MaximumSteps = 1_000_000;

    /// <summary>Decodes a DID record. <paramref name="record"/> starts at the first byte after the DID (the
    /// response byte <see cref="OdxDynamicLayout.RecordOriginByte"/>).</summary>
    public static OdxStructuredResult Decode(OdxDynamicLayout layout, ReadOnlySpan<byte> record, CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(layout);
        var walker = new Walker(record.ToArray(), cancellation);
        var origin = -(long)layout.RecordOriginByte * 8;
        var end = walker.WalkParams(layout.Parameters, origin, string.Empty, 0);
        var consumed = (int)Math.Clamp(end, 0, int.MaxValue);
        var issues = layout.Issues.Concat(walker.Issues).Distinct(StringComparer.Ordinal).ToArray();
        return new OdxStructuredResult(walker.Values, issues, consumed)
        {
            IsComplete = issues.Length == 0 && !walker.Truncated && consumed == record.Length * 8
        };
    }

    private sealed class Walker(byte[] data, CancellationToken cancellation)
    {
        public readonly List<OdxStructuredValue> Values = [];
        public readonly List<string> Issues = [];
        public bool Truncated;
        private readonly Dictionary<string, (double Raw, double? Physical)> _keys = new(StringComparer.Ordinal);
        private int Bits => data.Length * 8;

        public long WalkParams(IReadOnlyList<OdxLayoutNode> parameters, long scopeStart, string path, int depth)
        {
            long cursor = scopeStart, end = scopeStart;
            foreach (var node in parameters)
            {
                cancellation.ThrowIfCancellationRequested();
                var start = node.BytePosition is { } b ? scopeStart + b * 8L : cursor;
                var stop = WalkNode(node, start, path, depth);
                cursor = stop;
                end = Math.Max(end, stop);
            }
            return end;
        }

        private int _steps;

        private long WalkNode(OdxLayoutNode node, long start, string path, int depth, bool isItem = false)
        {
            if (++_steps > MaximumSteps)
            {
                if (_steps == MaximumSteps + 1) Issues.Add("Structure step limit reached; the rest stays raw.");
                return start;
            }
            if (depth > MaximumDepth)
            {
                Issues.Add("Structure nesting limit reached; the rest stays raw.");
                return start;
            }
            if (Values.Count >= MaximumValues)
            {
                Issues.Add("Value limit reached; the rest stays raw.");
                return start;
            }
            var childPath = isItem ? path : path.Length == 0 ? node.Name : path + "." + node.Name;
            switch (node.Kind)
            {
                case OdxLayoutKind.Scalar:
                    return WalkScalar(node, start, childPath);
                case OdxLayoutKind.Structure:
                {
                    var end = WalkParams(node.Children, start, childPath, depth + 1);
                    return node.StructureByteSize is { } size ? Math.Max(end, start + size * 8L) : end;
                }
                case OdxLayoutKind.StaticField:
                    return WalkStatic(node, start, childPath, depth);
                case OdxLayoutKind.DynamicLengthField:
                    return WalkDynamic(node, start, childPath, depth);
                case OdxLayoutKind.EndOfPduField:
                    return WalkEndOfPdu(node, start, childPath, depth);
                case OdxLayoutKind.Mux:
                    return WalkMux(node, start, childPath, depth);
                case OdxLayoutKind.TableKey:
                    return WalkTableKey(node, start, childPath);
                case OdxLayoutKind.TableStruct:
                    return WalkTableStruct(node, start, childPath, depth);
                default:
                    return start;
            }
        }

        // ------------------------------------------------------------ fields

        private long WalkStatic(OdxLayoutNode node, long start, string path, int depth)
        {
            var count = node.Count;
            if (count > MaximumRepetitions)
            {
                Issues.Add($"STATIC-FIELD '{node.Name}' declares {count} items; only the first {MaximumRepetitions} are decoded.");
                count = MaximumRepetitions;
            }
            long cursor = start, end = start;
            for (var i = 0; i < count; i++)
            {
                var itemStart = node.ItemByteSize is { } size ? start + (long)i * size * 8 : cursor;
                var before = Values.Count;
                var truncatedBefore = Truncated;
                var itemEnd = WalkNode(node.Item!, itemStart, $"{path}[{i}]", depth + 1, isItem: true);
                if (Truncated && !truncatedBefore)
                {
                    Values.RemoveRange(before, Values.Count - before);
                    Issues.Add($"The PDU is too short for item {i} of '{node.Name}'; it and the rest stay raw.");
                    break;
                }
                cursor = node.ItemByteSize is { } s ? itemStart + s * 8L : itemEnd;
                end = Math.Max(end, cursor);
                if (itemEnd <= itemStart && node.ItemByteSize is null) break;
            }
            return end;
        }

        private long WalkDynamic(OdxLayoutNode node, long start, string path, int depth)
        {
            var countNode = node.CountNode!;
            if (!TryReadNumber(countNode, start + (countNode.BytePosition ?? 0) * 8L, out var raw, out _))
            {
                Issues.Add($"The PDU is too short for the item counter of '{node.Name}'; the field stays raw.");
                return start;
            }
            var count = raw;
            if (count > MaximumRepetitions)
            {
                Issues.Add($"DYNAMIC-LENGTH-FIELD '{node.Name}' declares {count} items; only the first {MaximumRepetitions} are decoded.");
                count = MaximumRepetitions;
            }
            var counterEnd = start + ((countNode.BytePosition ?? 0) + (countNode.BitLength + 7) / 8) * 8L;
            long cursor = start + node.OffsetBytes * 8L;
            var end = Math.Max(counterEnd, cursor);
            for (var i = 0; i < (int)count; i++)
            {
                var itemStart = node.Item!.StructureByteSize is { } sz ? start + node.OffsetBytes * 8L + (long)i * sz * 8 : cursor;
                var before = Values.Count;
                var truncatedBefore = Truncated;
                var itemEnd = WalkNode(node.Item!, itemStart, $"{path}[{i}]", depth + 1, isItem: true);
                if (Truncated && !truncatedBefore)
                {
                    Values.RemoveRange(before, Values.Count - before);
                    Issues.Add($"The PDU is too short for item {i} of '{node.Name}' (counter says {count}); it and the rest stay raw.");
                    break;
                }
                cursor = Math.Max(itemEnd, itemStart + (node.Item.StructureByteSize ?? 0) * 8L);
                end = Math.Max(end, cursor);
                if (itemEnd <= itemStart && node.Item.StructureByteSize is null) break;
            }
            return end;
        }

        private long WalkEndOfPdu(OdxLayoutNode node, long start, string path, int depth)
        {
            long cursor = start;
            var items = 0;
            while (cursor < Bits && items < MaximumRepetitions)
            {
                cancellation.ThrowIfCancellationRequested();
                if (node.MaxItems is { } max && items >= max)
                {
                    Issues.Add($"END-OF-PDU-FIELD '{node.Name}' allows at most {max} item(s) but {(Bits - cursor + 7) / 8} byte(s) remain; they stay raw.");
                    break;
                }
                var before = Values.Count;
                var truncatedBefore = Truncated;
                var itemEnd = WalkNode(node.Item!, cursor, $"{path}[{items}]", depth + 1, isItem: true);
                if (Truncated && !truncatedBefore)
                {
                    Values.RemoveRange(before, Values.Count - before);
                    Issues.Add($"The trailing bytes do not form a whole item of '{node.Name}'; they stay raw.");
                    break;
                }
                if (itemEnd <= cursor) break; // an item that consumes nothing must not loop forever
                cursor = itemEnd;
                items++;
            }
            if (items >= MaximumRepetitions && cursor < Bits)
                Issues.Add($"END-OF-PDU-FIELD '{node.Name}' reached the {MaximumRepetitions} item limit; the rest stays raw.");
            if (node.MinItems is { } min && items < min)
                Issues.Add($"END-OF-PDU-FIELD '{node.Name}' needs at least {min} item(s) but holds {items}.");
            return cursor;
        }

        private long WalkMux(OdxLayoutNode node, long start, string path, int depth)
        {
            var key = node.SwitchKey!;
            var keyStart = start + (key.BytePosition ?? 0) * 8L;
            if (!TryReadNumber(key, keyStart, out var raw, out var physical))
            {
                Issues.Add($"The PDU is too short for the switch key of MUX '{node.Name}'; it stays raw.");
                return start;
            }
            EmitScalar(key, keyStart, path + "." + key.Name);
            var keyEnd = keyStart + KeyBytes(key) * 8L;
            // ODX 2.2 (ISO 22901-1): the SWITCH-KEY is compared with the case LOWER-LIMIT / UPPER-LIMIT using its
            // coded (internal) value, never the physical value of its COMPU-METHOD. No physical fallback: with a
            // non-identity conversion it could select a different case than the standard does.
            var probe = raw;
            var chosen = node.Cases.FirstOrDefault(c => probe >= c.Lower && probe <= c.Upper)?.Structure;
            var caseName = node.Cases.FirstOrDefault(c => ReferenceEquals(c.Structure, chosen))?.Name;
            if (chosen is null && node.DefaultCase is { } def)
            {
                chosen = def;
                caseName = "default";
            }
            if (chosen is null)
            {
                Issues.Add($"MUX '{node.Name}' has no case for switch key {probe.ToString(CultureInfo.InvariantCulture)} and no default case; the data stays raw.");
                return keyEnd;
            }
            var caseStart = start + node.MuxBytePosition * 8L;
            var caseEnd = WalkNode(chosen, caseStart, path + "." + (caseName ?? chosen.Name), depth + 1, isItem: true);
            return Math.Max(keyEnd, caseEnd);
        }

        private long WalkTableKey(OdxLayoutNode node, long start, string path)
        {
            var keyDop = node.Table!.KeyDop;
            if (!TryReadNumber(keyDop, start, out var raw, out var physical))
            {
                Issues.Add($"The PDU is too short for table key '{node.Name}'; it stays raw.");
                return start;
            }
            _keys[node.KeyId] = (raw, physical);
            _tables[node.KeyId] = node.Table;
            if (node.Name.Length > 0)
            {
                _keys[node.Name] = (raw, physical);
                _tables[node.Name] = node.Table;
            }
            EmitScalar(new OdxLayoutNode
            {
                Name = node.Name, LongName = node.LongName, Length = keyDop.Length, BitLength = keyDop.BitLength,
                BaseDataType = keyDop.BaseDataType, LittleEndian = keyDop.LittleEndian, Coding = keyDop.Coding, Unit = keyDop.Unit,
                BytePosition = node.BytePosition, BitPosition = node.BitPosition
            }, start, path);
            return start + KeyBytes(keyDop) * 8L;
        }

        private long WalkTableStruct(OdxLayoutNode node, long start, string path, int depth)
        {
            if (!_keys.TryGetValue(node.TableKeyRef, out var key))
            {
                Issues.Add($"TABLE-STRUCT '{node.Name}' refers to key '{node.TableKeyRef}' which has not been decoded; it stays raw.");
                return start;
            }
            var table = FindTable(node.TableKeyRef);
            if (table is null)
            {
                Issues.Add($"TABLE-STRUCT '{node.Name}' has no table model; it stays raw.");
                return start;
            }
            var row = table.Rows.FirstOrDefault(r => KeyMatches(r.Key, key.Physical) || KeyMatches(r.Key, key.Raw));
            if (row?.Structure is null)
            {
                Issues.Add($"TABLE '{table.Name}' has no row for key {(key.Physical ?? key.Raw).ToString(CultureInfo.InvariantCulture)}; the data stays raw.");
                return start;
            }
            return WalkNode(row.Structure, start, path + "." + row.Name, depth + 1, isItem: true);
        }

        private readonly Dictionary<string, OdxTableModel> _tables = new(StringComparer.Ordinal);

        private OdxTableModel? FindTable(string keyId) => _tables.GetValueOrDefault(keyId);

        private static bool KeyMatches(string declared, double? value) =>
            value is { } v && double.TryParse(declared, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && d == v;

        // ------------------------------------------------------------ scalars

        private long WalkScalar(OdxLayoutNode node, long start, string path)
        {
            if (!node.Emit && node.Length == OdxLengthKind.Standard)
                return start + node.BitLength;
            var end = EmitScalar(node, start, path);
            if (node.IsLengthKey && TryReadNumber(node, start, out var raw, out var physical))
            {
                _keys[node.KeyId] = (raw, physical);
                if (node.Name.Length > 0) _keys[node.Name] = (raw, physical);
            }
            return end;
        }

        private static long KeyBytes(OdxLayoutNode key) => (key.BitLength + 7) / 8;

        /// <summary>Reads the numeric value of a standard-length scalar at <paramref name="start"/> (a byte boundary when
        /// the node carries a BIT-POSITION). Floats and non-integers return false.</summary>
        private bool TryReadNumber(OdxLayoutNode node, long start, out double raw, out double? physical)
        {
            raw = 0;
            physical = null;
            if (node.Length != OdxLengthKind.Standard || node.BitLength is <= 0 or > 64) return false;
            if (!TryReadBits(node, start, out var bits)) return false;
            var signed = node.BaseDataType.Contains("INT", StringComparison.OrdinalIgnoreCase) &&
                         !node.BaseDataType.Contains("UINT", StringComparison.OrdinalIgnoreCase);
            if (node.BaseDataType.Contains("FLOAT", StringComparison.OrdinalIgnoreCase)) return false;
            raw = signed ? SignExtend(bits, node.BitLength) : bits;
            var result = node.Coding?.Evaluate(raw, "0x" + bits.ToString("X", CultureInfo.InvariantCulture));
            physical = result is { Status: OdxConversionStatus.Converted } ? result.Numeric : null;
            return true;
        }

        private static double SignExtend(ulong bits, int length) =>
            length < 64 && (bits & (1UL << (length - 1))) != 0
                ? unchecked((long)(bits | (ulong.MaxValue << length)))
                : unchecked((long)bits);

        /// <summary>Position of a standard scalar: an unpositioned node (BytePosition null) is read at the cursor bit
        /// itself; a positioned one uses the ODX BIT-POSITION convention (LSB of the field inside its byte).</summary>
        private bool TryReadBits(OdxLayoutNode node, long start, out ulong value)
        {
            value = 0;
            var length = node.BitLength;
            long first;
            if (node.BytePosition is null && node.BitPosition is null)
                first = start;
            else
            {
                var bitPosition = node.BitPosition ?? 0;
                first = node.LittleEndian
                    ? start + bitPosition
                    : start + (bitPosition + length + 7) / 8 * 8 - bitPosition - length;
            }
            if (first < 0 || first + length > Bits)
            {
                Truncated = true;
                return false;
            }
            for (var i = 0; i < length; i++)
            {
                if (node.LittleEndian)
                {
                    var abs = first + i;
                    value |= (ulong)((data[abs / 8] >> (int)(abs % 8)) & 1) << i;
                }
                else
                {
                    var abs = first + i;
                    value = (value << 1) | (uint)((data[abs / 8] >> (7 - (int)(abs % 8))) & 1);
                }
            }
            return true;
        }

        private long EmitScalar(OdxLayoutNode node, long start, string path)
        {
            switch (node.Length)
            {
                case OdxLengthKind.Standard:
                    return EmitStandard(node, start, path);
                case OdxLengthKind.LeadingLength:
                {
                    var prefixBits = node.BitLength;
                    if (start < 0 || start + prefixBits > Bits)
                    {
                        Truncated = true;
                        Issues.Add($"The PDU is too short for the length prefix of '{node.Name}'; it stays raw.");
                        return start;
                    }
                    ulong length = 0;
                    var prefixBytes = prefixBits / 8;
                    if (node.LittleEndian)
                        for (var i = 0; i < prefixBytes; i++) length |= (ulong)data[start / 8 + i] << (8 * i);
                    else
                        for (var i = 0; i < prefixBytes; i++) length = (length << 8) | data[start / 8 + i];
                    var dataStart = start + prefixBits;
                    if (length > int.MaxValue || dataStart + (long)length * 8 > Bits)
                    {
                        Truncated = true;
                        Issues.Add($"'{node.Name}' announces {length} byte(s) but the PDU is shorter; it stays raw.");
                        return start;
                    }
                    AddBytes(node, dataStart, (int)length, path);
                    return dataStart + (long)length * 8;
                }
                case OdxLengthKind.ParamLength:
                {
                    if (!_keys.TryGetValue(node.LengthKeyRef, out var key))
                    {
                        Issues.Add($"'{node.Name}' takes its length from a LENGTH-KEY that has not been decoded; it stays raw.");
                        return start;
                    }
                    var lengthBits = key.Physical ?? key.Raw;
                    if (lengthBits < 0 || lengthBits % 1 != 0 || lengthBits > int.MaxValue / 8)
                    {
                        Issues.Add($"'{node.Name}' has an invalid length from its LENGTH-KEY; it stays raw.");
                        return start;
                    }
                    var bits = (int)lengthBits;
                    if (start < 0 || start + bits > Bits)
                    {
                        Truncated = true;
                        Issues.Add($"The PDU is too short for '{node.Name}' ({bits} bit(s) from its LENGTH-KEY); it stays raw.");
                        return start;
                    }
                    AddBits(node, start, bits, path);
                    return start + bits;
                }
                case OdxLengthKind.MinMax:
                {
                    if (start < 0 || start % 8 != 0 || start > Bits)
                    {
                        Truncated = true;
                        Issues.Add($"'{node.Name}' (MIN-MAX-LENGTH) is not byte aligned or lies outside the PDU; it stays raw.");
                        return start;
                    }
                    var span = data.AsSpan((int)Math.Min(start / 8, data.Length));
                    if (!node.MinMax!.TryExtract(span, out var value, out var consumed, out var issue))
                    {
                        Truncated = true;
                        Issues.Add($"'{node.Name}': {issue}");
                        return start;
                    }
                    AddBytes(node, start, value.Length, path);
                    return start + consumed * 8L;
                }
                default:
                    return start;
            }
        }

        private long EmitStandard(OdxLayoutNode node, long start, string path)
        {
            var length = node.BitLength;
            var type = node.BaseDataType.ToUpperInvariant();
            var textual = type.Contains("STRING", StringComparison.Ordinal) || type.Contains("BYTEFIELD", StringComparison.Ordinal);
            if (textual)
            {
                if (length % 8 != 0 || start % 8 != 0 && node.BytePosition is null)
                {
                    Issues.Add($"'{node.Name}': text and byte fields must be byte aligned; raw only.");
                    return start + length;
                }
                var first = start;
                if (first < 0 || first + length > Bits)
                {
                    Truncated = true;
                    Issues.Add($"The PDU is too short for '{node.Name}'; it stays raw.");
                    return start;
                }
                AddBytes(node, first, length / 8, path);
                return first + length;
            }
            if (type.Contains("FLOAT", StringComparison.Ordinal))
            {
                if (length is not (32 or 64) || start % 8 != 0)
                {
                    Issues.Add($"'{node.Name}': float fields need a byte-aligned 32 or 64 bit width; raw only.");
                    return start + length;
                }
                if (start < 0 || start + length > Bits)
                {
                    Truncated = true;
                    Issues.Add($"The PDU is too short for '{node.Name}'; it stays raw.");
                    return start;
                }
                var bytes = data.AsSpan((int)(start / 8), length / 8);
                var number = length == 32
                    ? node.LittleEndian ? BinaryPrimitives.ReadSingleLittleEndian(bytes) : BinaryPrimitives.ReadSingleBigEndian(bytes)
                    : node.LittleEndian ? BinaryPrimitives.ReadDoubleLittleEndian(bytes) : BinaryPrimitives.ReadDoubleBigEndian(bytes);
                var rawText = Hex(bytes);
                if (!double.IsFinite(number))
                    AddValue(node, path, start, length, rawText, rawText, null, "Float value is NaN or infinite; not converted.");
                else
                    Convert(node, path, start, length, number, rawText);
                return start + length;
            }
            if (length > 64)
            {
                if (start < 0 || start + length > Bits || start % 8 != 0 || length % 8 != 0)
                {
                    Truncated = true;
                    return start;
                }
                var bytes = data.AsSpan((int)(start / 8), length / 8);
                AddValue(node, path, start, length, Hex(bytes), Hex(bytes), null, "Integer wider than 64 bits: raw bytes only.");
                return start + length;
            }
            if (!TryReadBits(node, start, out var bits))
            {
                Issues.Add($"The PDU is too short for '{node.Name}'; it stays raw.");
                return start;
            }
            var signed = type.Contains("INT", StringComparison.Ordinal) && !type.Contains("UINT", StringComparison.Ordinal);
            var value = signed ? SignExtend(bits, length) : bits;
            var raw = "0x" + bits.ToString("X", CultureInfo.InvariantCulture);
            if (!signed && bits > 9007199254740991UL)
                AddValue(node, path, start, length, raw, raw, null, "Wide raw integer is not exactly representable; physical value unverified.");
            else
                Convert(node, path, start, length, value, signed && value < 0 ? $"{raw} (signed {value.ToString("R", CultureInfo.InvariantCulture)})" : raw);
            return NodeEnd(node, start, length);
        }

        /// <summary>End of a standard scalar: cursor-style nodes advance by the bit length; positioned nodes by the bytes
        /// they span (the next unpositioned parameter then starts after those bytes).</summary>
        private static long NodeEnd(OdxLayoutNode node, long start, int length)
        {
            if (node.BytePosition is null && node.BitPosition is null) return start + length;
            var span = ((node.BitPosition ?? 0) + length + 7) / 8;
            return start + span * 8L;
        }

        private void Convert(OdxLayoutNode node, string path, long start, int length, double internalValue, string rawText)
        {
            if (node.Coding is { } coding)
            {
                var result = coding.Evaluate(internalValue, rawText);
                AddValue(node, path, start, length, rawText, result.Physical, result.Numeric, result.Meaning);
            }
            else
            {
                AddValue(node, path, start, length, rawText,
                    internalValue.ToString("R", CultureInfo.InvariantCulture), internalValue,
                    "No COMPU-METHOD declared: coded value shown unconverted.");
            }
        }

        private void AddBytes(OdxLayoutNode node, long start, int byteCount, string path)
        {
            var bytes = data.AsSpan((int)(start / 8), byteCount);
            AddBytesValue(node, start, bytes, path);
        }

        private void AddBits(OdxLayoutNode node, long start, int bits, string path)
        {
            if (bits % 8 == 0 && start % 8 == 0)
            {
                AddBytes(node, start, bits / 8, path);
                return;
            }
            ulong value = 0;
            if (bits <= 64)
            {
                for (var i = 0; i < bits; i++)
                {
                    var abs = start + i;
                    value = (value << 1) | (uint)((data[abs / 8] >> (7 - (int)(abs % 8))) & 1);
                }
                AddValue(node, path, start, bits, "0x" + value.ToString("X", CultureInfo.InvariantCulture),
                    value.ToString(CultureInfo.InvariantCulture), value <= 9007199254740991UL ? value : null, string.Empty);
            }
            else
            {
                Issues.Add($"'{node.Name}': an unaligned field of {bits} bits is shown raw only.");
            }
        }

        private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

        private void AddBytesValue(OdxLayoutNode node, long start, ReadOnlySpan<byte> bytes, string path)
        {
            var type = node.BaseDataType.ToUpperInvariant();
            var hex = Hex(bytes);
            if (type.Contains("ASCII", StringComparison.Ordinal))
            {
                var printable = true;
                foreach (var b in bytes)
                    if (b is < 0x20 or > 0x7E) { printable = false; break; }
                AddValue(node, path, start, bytes.Length * 8, hex, printable ? Encoding.ASCII.GetString(bytes) : hex, null,
                    printable ? string.Empty : "Non-printable bytes: raw hex shown.");
            }
            else if (type.Contains("UTF8", StringComparison.Ordinal))
            {
                string? decoded = null;
                try
                {
                    decoded = StrictUtf8.GetString(bytes);
                    foreach (var ch in decoded)
                        if (char.IsControl(ch)) { decoded = null; break; }
                }
                catch (DecoderFallbackException)
                {
                    decoded = null;
                }
                AddValue(node, path, start, bytes.Length * 8, hex, decoded ?? hex, null,
                    decoded is not null ? string.Empty : "Non-printable or invalid UTF-8 bytes: raw hex shown.");
            }
            else if (type.Contains("UINT", StringComparison.Ordinal) && bytes.Length is > 0 and <= 7)
            {
                ulong number = 0;
                if (node.LittleEndian)
                    for (var i = 0; i < bytes.Length; i++) number |= (ulong)bytes[i] << (8 * i);
                else
                    foreach (var b in bytes) number = (number << 8) | b;
                Convert(node, path, start, bytes.Length * 8, number, hex);
            }
            else
            {
                AddValue(node, path, start, bytes.Length * 8, hex, hex, null, string.Empty);
            }
        }

        private void AddValue(OdxLayoutNode node, string path, long start, int length, string raw, string physical, double? numeric, string meaning)
        {
            if (start < 0 || Values.Count >= MaximumValues) return;
            Values.Add(new OdxStructuredValue(path, node.LongName.Length > 0 ? node.LongName : node.Name,
                (int)Math.Min(start, int.MaxValue), length, raw, physical, numeric, node.Unit, meaning));
        }

        private static string Hex(ReadOnlySpan<byte> bytes) =>
            bytes.Length == 0 ? string.Empty : "0x" + System.Convert.ToHexString(bytes);
    }
}
