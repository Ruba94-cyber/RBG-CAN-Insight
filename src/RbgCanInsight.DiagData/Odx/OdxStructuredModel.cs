namespace RbgCanInsight.DiagData;

/// <summary>Kind of a node in a compiled ODX response layout (ISO 22901-1 data object property classes).</summary>
public enum OdxLayoutKind { Scalar, Structure, StaticField, DynamicLengthField, EndOfPduField, Mux, TableKey, TableStruct }

/// <summary>How the length of a scalar is determined (ISO 22901-1 DIAG-CODED-TYPE kinds).</summary>
public enum OdxLengthKind { Standard, LeadingLength, ParamLength, MinMax }

/// <summary>One CASE of a MUX: the inclusive switch-key range and the structure used for it.</summary>
public sealed record OdxMuxCase(string Name, double Lower, double Upper, OdxLayoutNode Structure);

/// <summary>One TABLE-ROW: its key (as declared) and the structure it selects.</summary>
public sealed record OdxTableRow(string Name, string Key, OdxLayoutNode? Structure);

/// <summary>A compiled ODX TABLE: the key data object and its rows.</summary>
public sealed record OdxTableModel(string Name, OdxLayoutNode KeyDop, IReadOnlyList<OdxTableRow> Rows);

/// <summary>
/// An immutable, XML-free node of a compiled response layout. Positions are BYTE-POSITION / BIT-POSITION relative
/// to the start of the enclosing structure (or of the data record at top level); a missing position means the node
/// follows the previous parameter.
/// </summary>
public sealed class OdxLayoutNode
{
    public string Name { get; init; } = string.Empty;
    public string LongName { get; init; } = string.Empty;
    public OdxLayoutKind Kind { get; init; } = OdxLayoutKind.Scalar;
    /// <summary>ID (or SHORT-NAME) under which LENGTH-KEY and TABLE-KEY values are looked up.</summary>
    public string KeyId { get; init; } = string.Empty;
    public int? BytePosition { get; init; }
    public int? BitPosition { get; init; }

    // Scalar
    public OdxLengthKind Length { get; init; } = OdxLengthKind.Standard;
    public int BitLength { get; init; }
    public string BaseDataType { get; init; } = string.Empty;
    public bool LittleEndian { get; init; }
    public OdxFieldCoding? Coding { get; init; }
    public string Unit { get; init; } = string.Empty;
    /// <summary>False for constants, reserved bits and request echoes: they take space but yield no value.</summary>
    public bool Emit { get; init; } = true;
    /// <summary>True for a LENGTH-KEY parameter (its value gives the length of a PARAM-LENGTH-INFO-TYPE field).</summary>
    public bool IsLengthKey { get; init; }
    public string LengthKeyRef { get; init; } = string.Empty;
    public OdxVariableLengthType? MinMax { get; init; }

    // Structure / fields
    public IReadOnlyList<OdxLayoutNode> Children { get; init; } = [];
    public int? StructureByteSize { get; init; }
    public OdxLayoutNode? Item { get; init; }
    public int Count { get; init; }
    public int? ItemByteSize { get; init; }
    public int OffsetBytes { get; init; }
    public OdxLayoutNode? CountNode { get; init; }
    public int? MinItems { get; init; }
    public int? MaxItems { get; init; }

    // MUX
    public OdxLayoutNode? SwitchKey { get; init; }
    public int MuxBytePosition { get; init; }
    public IReadOnlyList<OdxMuxCase> Cases { get; init; } = [];
    public OdxLayoutNode? DefaultCase { get; init; }

    // TABLE
    public OdxTableModel? Table { get; init; }
    public string TableKeyRef { get; init; } = string.Empty;
}

/// <summary>The compiled response layout of one DID read service, for responses whose layout is not a flat list
/// of fixed fields. <see cref="RecordOriginByte"/> is the response byte (0 = SID) at which the DID record starts;
/// node positions are PDU positions, decoding subtracts this origin.</summary>
public sealed class OdxDynamicLayout
{
    public IReadOnlyList<OdxLayoutNode> Parameters { get; init; } = [];
    public int RecordOriginByte { get; init; }
    /// <summary>The ODX constructs the layout uses (for example "MUX", "END-OF-PDU-FIELD").</summary>
    public IReadOnlyList<string> Constructs { get; init; } = [];
    /// <summary>Reasons parts of the layout could not be compiled (those parts stay raw).</summary>
    public IReadOnlyList<string> Issues { get; init; } = [];
}

/// <summary>One decoded value of a structured response. <see cref="BitOffset"/> is relative to the DID record start.</summary>
public sealed record OdxStructuredValue(
    string Path, string Name, int BitOffset, int BitLength, string Raw, string Physical,
    double? Numeric, string Unit, string Meaning);

/// <summary>Outcome of walking a structured response.</summary>
public sealed record OdxStructuredResult(
    IReadOnlyList<OdxStructuredValue> Values, IReadOnlyList<string> Issues, int ConsumedBits)
{
    /// <summary>True when no issue was raised and the whole record was consumed.</summary>
    public bool IsComplete { get; init; }
}
