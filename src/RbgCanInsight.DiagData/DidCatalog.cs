namespace RbgCanInsight.DiagData;

public sealed record DiagnosticEnumValue(long Value, string Text, string Description = "");

/// <summary>One decodable field inside a DID, routine option/status record, snapshot or
/// extended-data record. Offsets are expressed in bits from the start of the data payload.</summary>
public sealed record DiagnosticFieldDefinition(
    string Name,
    string LongName,
    string Description,
    int BitOffset,
    int BitLength,
    string DataType,
    string Unit,
    double? Minimum,
    double? Maximum,
    double? Factor,
    double? Offset,
    bool IsSigned,
    string ByteOrder,
    IReadOnlyList<DiagnosticEnumValue>? Values = null,
    bool SupportsPhysicalConversion = true,
    OdxFieldCoding? Odx = null)
{
    /// <summary>True when the field's physical value is produced by the ODX COMPU-METHOD evaluator.</summary>
    public bool HasOdxConversion => Odx is { IsEvaluable: true };
    public string DisplayName => string.IsNullOrWhiteSpace(LongName) ? Name : LongName;
    public IReadOnlyList<DiagnosticEnumValue> EnumValues => Values ?? [];
}

public sealed record DiagnosticConnection(
    string Name,
    uint? RequestIdentifier,
    uint? ResponseIdentifier,
    bool IsExtendedIdentifier,
    string AddressingType,
    string Ecu,
    string SourceFile);

public sealed record DiagnosticVariant(string Name, string Type, string Description);

/// <summary>
/// One diagnostic data identifier (DID) as documented in a CDD/ODX description: identity plus
/// whatever physical metadata the file provides (unit, range, scaling, coded length).
/// All fields except <see cref="Did"/> and <see cref="Name"/> are best-effort.
/// </summary>
public sealed record DidParameter(
    int Did,
    string Name,
    string LongName,
    string Description,
    string Unit,
    double? Minimum,
    double? Maximum,
    double? Factor,
    double? Offset,
    string DataType,
    int? BitLength,
    string Ecu,
    string SourceFile,
    IReadOnlyList<DiagnosticFieldDefinition>? FieldDefinitions = null,
    IReadOnlyList<DiagnosticEngineeringParameter>? EngineeringParameterDefinitions = null,
    IReadOnlyList<string>? DefinitionIssues = null)
{
    /// <summary>Compiled structured layout (MUX, TABLE, STATIC/DYNAMIC/END-OF-PDU fields, length-info types) of the
    /// DID's read response, when it uses constructs a flat <see cref="Fields"/> list cannot express. Decode it with
    /// <see cref="OdxStructuredDecoder"/>; null for plain fixed layouts and for CDD.</summary>
    public OdxDynamicLayout? DynamicLayout { get; init; }

    /// <summary>Warnings when several service definitions share a DID or have
    /// conflicting physical layouts. Never treat merged engineering metadata as
    /// evidence that those layouts are interchangeable.</summary>
    public IReadOnlyList<string> EngineeringIssues => DefinitionIssues ?? [];

    /// <summary>Nested CDD/ODX engineering definitions; not necessarily physically decodable.</summary>
    public IReadOnlyList<DiagnosticEngineeringParameter> EngineeringParameters =>
        EngineeringParameterDefinitions ?? [];

    public string DidHex => $"0x{Did:X4}";
    public string DisplayName => string.IsNullOrWhiteSpace(LongName) ? Name : LongName;
    public IReadOnlyList<DiagnosticFieldDefinition> Fields => FieldDefinitions ?? [];
}

public enum DtcLayoutKind { Snapshot, Extended }

/// <summary>One snapshot or extended-data record layout of a DTC, keyed by its record number. When the source
/// does not state a number, <see cref="NumberDeclared"/> is false and the number is the 1-based ordinal.</summary>
public sealed record DiagnosticDtcRecord(
    DtcLayoutKind Kind, int RecordNumber, bool NumberDeclared, IReadOnlyList<DiagnosticFieldDefinition> Fields)
{
    /// <summary>Display text: a declared number is a record number, an ordinal is only a position in the source.</summary>
    public string Label => NumberDeclared
        ? $"record 0x{RecordNumber:X2}"
        : $"record #{RecordNumber} (position, not declared)";

    /// <summary>Compact key for tables: "S01" / "E10" for declared numbers, "S#1 (position)" for ordinals.</summary>
    public string Key => (Kind == DtcLayoutKind.Snapshot ? "S" : "E") + (NumberDeclared
        ? RecordNumber.ToString("X2", System.Globalization.CultureInfo.InvariantCulture)
        : "#" + RecordNumber.ToString(System.Globalization.CultureInfo.InvariantCulture) + " (position)");
}

/// <summary>One OEM DTC definition recovered from CDD/ODX.</summary>
public sealed record DiagnosticTroubleCode(
    int Code,
    string Name,
    string DisplayText,
    string Description,
    string Ecu,
    string SourceFile,
    IReadOnlyList<DiagnosticFieldDefinition>? SnapshotDefinitions = null,
    IReadOnlyList<DiagnosticFieldDefinition>? ExtendedDataDefinitions = null)
{
    /// <summary>All exact source files used when compatible DTC metadata was combined.
    /// SourceFile remains the primary definition path for existing callers.</summary>
    public IReadOnlyList<string>? SourceFilesOverride { get; init; }
    public IReadOnlyList<string> DefinitionFiles => SourceFilesOverride ?? [SourceFile];
    /// <summary>Original Excel worksheet containing an imported DTC, when available.</summary>
    public string SourceSheet { get; init; } = string.Empty;
    /// <summary>Every snapshot and extended-data record layout the source declares (record number to layout).
    /// <see cref="SnapshotDefinitions"/>/<see cref="ExtendedDataDefinitions"/> keep the first record of each kind.</summary>
    public IReadOnlyList<DiagnosticDtcRecord> Records { get; init; } = [];
    /// <summary>Reasons a record layout (or part of one) of this DTC stayed raw-only.</summary>
    public IReadOnlyList<string> RecordIssues { get; init; } = [];
    /// <summary>The layout declared for a record number of the given kind, or null. Only layouts whose number is
    /// declared by the source match: an ordinal (<see cref="DiagnosticDtcRecord.NumberDeclared"/> false) is a position,
    /// never a record number seen in a trace.</summary>
    public DiagnosticDtcRecord? FindRecord(DtcLayoutKind kind, int recordNumber) =>
        Records.FirstOrDefault(r => r.Kind == kind && r.NumberDeclared && r.RecordNumber == recordNumber);

    /// <summary>True when at least one layout of the kind has a declared record number.</summary>
    public bool HasDeclaredNumbers(DtcLayoutKind kind) => Records.Any(r => r.Kind == kind && r.NumberDeclared);
    /// <summary>Severity text declared for the DTC by the description file (empty when absent).</summary>
    public string Severity { get; init; } = string.Empty;
    /// <summary>Status-availability mask declared by the description file, when stated.</summary>
    public int? StatusMask { get; init; }
    /// <summary>Uninterpreted, source-declared OEM DTC-table columns such as severity,
    /// condition or service action. These are reference text, never observed ECU evidence.</summary>
    public IReadOnlyDictionary<string, string>? TableAttributesOverride { get; init; }
    public IReadOnlyDictionary<string, string> TableAttributes =>
        TableAttributesOverride ?? new Dictionary<string, string>();
    public string CodeHex => $"0x{Code:X6}";
    public string DisplayName => string.IsNullOrWhiteSpace(DisplayText) ? Name : DisplayText;
    public IReadOnlyList<DiagnosticFieldDefinition> SnapshotFields => SnapshotDefinitions ?? [];
    public IReadOnlyList<DiagnosticFieldDefinition> ExtendedDataFields => ExtendedDataDefinitions ?? [];
}

/// <summary>One RoutineControl identifier and its catalog metadata.</summary>
public sealed record DiagnosticRoutine(
    int Identifier,
    string Name,
    string LongName,
    string Description,
    string Ecu,
    string SourceFile,
    IReadOnlyList<DiagnosticFieldDefinition>? InputDefinitions = null,
    IReadOnlyList<DiagnosticFieldDefinition>? OutputDefinitions = null,
    string RequiredSession = "",
    string RequiredSecurityLevel = "")
{
    public string IdentifierHex => $"0x{Identifier:X4}";
    public string DisplayName => string.IsNullOrWhiteSpace(LongName) ? Name : LongName;
    public IReadOnlyList<DiagnosticFieldDefinition> InputFields => InputDefinitions ?? [];
    public IReadOnlyList<DiagnosticFieldDefinition> OutputFields => OutputDefinitions ?? [];
}

/// <summary>A diagnostic service entry retained for trace analysis, including its fixed
/// discriminator when the source description exposes one.</summary>
public sealed record DiagnosticServiceDefinition(
    byte ServiceId,
    byte? SubFunction,
    int? Identifier,
    string Name,
    string LongName,
    string Description,
    string Ecu,
    string SourceFile,
    DiagnosticServiceIdSource Source = DiagnosticServiceIdSource.Unspecified);

/// <summary>How a service identifier was determined.</summary>
public enum DiagnosticServiceIdSource
{
    /// <summary>The reader did not record provenance.</summary>
    Unspecified = 0,
    /// <summary>Read from the request PDU (a constant SID component) in the description file.</summary>
    Structural,
    /// <summary>Guessed from service/qualifier names because the structure gave no answer. Unreliable.</summary>
    NameHeuristic
}

/// <summary>A diagnostic session (0x10 sub-function) declared by a description file.</summary>
public sealed record DiagnosticSessionDefinition(byte Id, string Name, string Ecu, string SourceFile)
{
    public string IdHex => $"0x{Id:X2}";
}

/// <summary>A security level declared by a description file: the request-seed sub-function of 0x27
/// (odd value) and, when declared, the matching send-key sub-function (next even value).</summary>
public sealed record DiagnosticSecurityLevelDefinition(
    byte RequestSeedSubFunction, byte? SendKeySubFunction, string Name, string Ecu, string SourceFile)
{
    /// <summary>ISO 14229 level number: (requestSeed + 1) / 2.</summary>
    public int Level => (RequestSeedSubFunction + 1) / 2;
}

/// <summary>One communication parameter (ODX COMPARAM-REF with its value) in effect for an ECU layer.</summary>
public sealed record DiagnosticCommParam(string Name, string Value, string Unit)
{
    public double? Number => double.TryParse(Value, System.Globalization.NumberStyles.Float,
        System.Globalization.CultureInfo.InvariantCulture, out var n) && double.IsFinite(n) ? n : null;
}

/// <summary>Diagnostic timing limits derived from communication parameters, in milliseconds. A value is
/// null when the parameter is absent or its unit is not declared (never guessed).</summary>
public sealed record DiagnosticTimingLimits(double? P2ServerMaxMs, double? P2StarServerMaxMs, double? StMinMs)
{
    public bool HasAny => P2ServerMaxMs is not null || P2StarServerMaxMs is not null || StMinMs is not null;
}

/// <summary>An ECU-VARIANT-PATTERN condition: an identification read must return the expected value
/// for the variant to match (ODX MATCHING-PARAMETER).</summary>
public sealed record DiagnosticVariantMatch(int? Did, string ParameterName, string ExpectedValue);

public enum DiagnosticConditionKind { Session, Security, Other }

/// <summary>A pre-condition state a diagnostic service declares (ISO 22901 PRE-CONDITION-STATE-REF):
/// the state chart semantic decides whether it is a session, a security or another state.</summary>
public sealed record DiagnosticServiceCondition(
    byte ServiceId,
    int? Identifier,
    string ServiceName,
    DiagnosticConditionKind Kind,
    string StateChart,
    string State,
    string Ecu,
    string SourceFile);
/// <summary>A negative response code a description file declares for a service (ServiceId null = any service).
/// An empty declaration list never proves that no NRC is allowed.</summary>
public sealed record DiagnosticNrcDeclaration(byte? ServiceId, byte Nrc, string Name = "");

/// <summary>An InputOutputControlByIdentifier (0x2F) definition for one DID: the layout of controlState (request, used by
/// shortTermAdjustment, and the controlStatus record of the response) and of controlEnableMask (composite DIDs). Field bit
/// offsets are relative to the start of their own record. Empty lists mean the source declares no layout, never "no data".</summary>
public sealed record DiagnosticIoControl(
    int Did, string Name, string Ecu, string SourceFile,
    IReadOnlyList<DiagnosticFieldDefinition> ControlStateFields,
    IReadOnlyList<DiagnosticFieldDefinition> EnableMaskFields,
    IReadOnlyList<byte>? ControlParameters = null)
{
    public string DidHex => $"0x{Did:X4}";
    /// <summary>Control parameters (inputOutputControlParameter values) the source names, empty when it does not.</summary>
    public IReadOnlyList<byte> DeclaredControlParameters => ControlParameters ?? [];
}

/// <summary>One INPUT / OUTPUT / NEG-OUTPUT parameter of an ODX ECU job. <see cref="DopResolved"/> is false when the
/// DOP reference does not resolve (reported by the consistency checker).</summary>
public sealed record DiagnosticJobParameter(
    string Name, string LongName, string DopName, string DataType, string Unit, bool DopResolved, string DopReference);

/// <summary>An ODX SINGLE-ECU-JOB or MULTIPLE-ECU-JOB. Program code is metadata only: it is never executed.</summary>
public sealed record DiagnosticJob(
    string Name, string LongName, bool IsMultiEcu, string FunctionalClass,
    IReadOnlyList<DiagnosticJobParameter> InputParameters,
    IReadOnlyList<DiagnosticJobParameter> OutputParameters,
    IReadOnlyList<DiagnosticJobParameter> NegativeOutputParameters,
    IReadOnlyList<string> ProgramCodes,
    IReadOnlyList<string> DiagCommNames,
    IReadOnlyList<string> UnresolvedDiagComms,
    string Ecu, string SourceFile)
{
    public string Kind => IsMultiEcu ? "MULTIPLE-ECU-JOB" : "SINGLE-ECU-JOB";
    public string DisplayName => string.IsNullOrWhiteSpace(LongName) ? Name : LongName;
}

/// <summary>A set of DID definitions loaded from one diagnostic description file.</summary>
public sealed record DidCatalog(
    string Name,
    string Ecu,
    string SourcePath,
    IReadOnlyList<DidParameter> Parameters,
    IReadOnlyList<DiagnosticTroubleCode>? TroubleCodes = null,
    IReadOnlyList<DiagnosticRoutine>? Routines = null,
    IReadOnlyList<DiagnosticServiceDefinition>? Services = null,
    IReadOnlyList<DiagnosticConnection>? Connections = null,
    IReadOnlyList<DiagnosticVariant>? Variants = null,
    IReadOnlyList<DiagnosticServiceCondition>? ServiceConditions = null,
    IReadOnlyList<DiagnosticSessionDefinition>? Sessions = null,
    IReadOnlyList<DiagnosticSecurityLevelDefinition>? SecurityLevels = null)
{
    public IReadOnlyList<DiagnosticSessionDefinition> SessionDefinitions => Sessions ?? [];
    public IReadOnlyList<DiagnosticSecurityLevelDefinition> SecurityLevelDefinitions => SecurityLevels ?? [];

    /// <summary>0x2F IO-control layouts per DID (additive; empty when the source declares none).</summary>
    public IReadOnlyList<DiagnosticIoControl> IoControls { get; init; } = [];
    /// <summary>ODX ECU jobs of the layer chain (empty for CDD). Metadata only.</summary>
    public IReadOnlyList<DiagnosticJob> Jobs { get; init; } = [];
    /// <summary>Communication parameters (ODX COMPARAM-REFs) in effect for this ECU layer; empty when none.</summary>
    public IReadOnlyList<DiagnosticCommParam> CommunicationParameters { get; init; } = [];
    /// <summary>P2 / P2* / STmin limits from <see cref="CommunicationParameters"/> when their units are declared.</summary>
    public DiagnosticTimingLimits? Timing { get; init; }
    /// <summary>Visible reasons for ODX constructs present in the source that are not decoded.</summary>
    public IReadOnlyList<string> CapabilityNotes { get; init; } = [];
    /// <summary>Negative response codes declared by the description (empty when the source does not carry them;
    /// no reader populates this yet, callers and tests may set it).</summary>
    public IReadOnlyList<DiagnosticNrcDeclaration> DeclaredNegativeResponses { get; init; } = [];
    /// <summary>Identification conditions (ECU-VARIANT-PATTERN) that select this variant, keyed by variant layer.</summary>
    public IReadOnlyList<DiagnosticVariantMatch> VariantMatches { get; init; } = [];
    public IReadOnlyList<DiagnosticTroubleCode> DtcDefinitions => TroubleCodes ?? [];
    /// <summary>Pre-conditions (session, security, other states) declared on services. An empty list means none were declared or the format does not carry them; it is never proof that none are required.</summary>
    public IReadOnlyList<DiagnosticServiceCondition> ConditionDefinitions => ServiceConditions ?? [];
    public IReadOnlyList<DiagnosticRoutine> RoutineDefinitions => Routines ?? [];
    public IReadOnlyList<DiagnosticServiceDefinition> ServiceDefinitions => Services ?? [];
    public IReadOnlyList<DiagnosticConnection> ConnectionDefinitions => Connections ?? [];
    public IReadOnlyList<DiagnosticVariant> VariantDefinitions => Variants ?? [];
    /// <summary>Loads the first ECU description in a file. See <see cref="LoadAll"/> for files that
    /// hold several ECU variants.</summary>
    public static DidCatalog Load(string path) => LoadAll(path)[0];

    /// <summary>Loads every ECU description in a CDD, ODX or PDX file: one catalog per ECU variant
    /// when the ODX layers use inheritance, otherwise exactly one.</summary>
    public static IReadOnlyList<DidCatalog> LoadAll(string path)
    {
        var extension = Path.GetExtension(path).ToLowerInvariant();
        return extension switch
        {
            ".cdd" => [CddCatalogReader.Load(path)],
            ".odx" or ".odx-d" or ".xml" or ".pdx" => OdxCatalogReader.LoadAll(path),
            ".csv" or ".tsv" => DtcTableReader.LoadAll(path),
            ".xlsx" => ExcelDtcTableReader.LoadAll(path),
            _ => throw new NotSupportedException(
                $"Unsupported diagnostic description '{extension}'. Supported: .cdd, .odx, .odx-d, .pdx, .csv, .tsv and .xlsx.")
        };
    }

    public static readonly IReadOnlyList<string> SupportedExtensions = [".cdd", ".odx", ".odx-d", ".pdx", ".csv", ".tsv", ".xlsx"];

    public static string FileDialogFilter =>
        "Diagnostic data (*.cdd;*.odx;*.odx-d;*.pdx;*.csv;*.tsv;*.xlsx)|*.cdd;*.odx;*.odx-d;*.pdx;*.csv;*.tsv;*.xlsx|CANdela (*.cdd)|*.cdd|ODX (*.odx;*.odx-d)|*.odx;*.odx-d|PDX package (*.pdx)|*.pdx|DTC table (*.csv;*.tsv;*.xlsx)|*.csv;*.tsv;*.xlsx|All files (*.*)|*.*";
}
