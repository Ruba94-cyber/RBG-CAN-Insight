using RbgCanInsight.DiagData;
using RbgCanInsight.Diagnostics;
using RbgCanInsight.Tests.Synthetic;
using Xunit;
using static RbgCanInsight.Tests.Events.B6.B6TestSupport;

namespace RbgCanInsight.Tests.R3.B2;

public sealed class IoControlTests
{
    private static CddField Mode => new() { Name = "Mode", Bits = 8, Enum = [(0, "Off"), (1, "On")] };
    private static CddField Flow => new() { Name = "Flow", Bits = 8, Unit = "l/min", Factor = 0.5 };

    private static DidCatalog Cdd() => new CddBuilder().Ecu("ECU 0")
        .DidRecord(0xF500, "Pump", Mode, Flow)
        .IoControl(0xF500, "PumpIo", [Mode, Flow])
        .IoControl(0xF510, "LampIo", [Mode], [new CddField { Name = "MaskMode", Bits = 8 }])
        .Load();

    private static SymbolicMessage Decode(byte[] req, byte[] resp, DidCatalog catalog)
    {
        var tx = Analyze(new TraceBuilder().UdsExchange(0x7E0, 0x7E8, req, resp), catalog);
        return DiagnosticSymbolicDecoder.Decode(Assert.Single(tx), [catalog]);
    }

    [Fact]
    public void CddReaderFillsIoControlModel()
    {
        var catalog = Cdd();
        Assert.Equal(2, catalog.IoControls.Count);
        var pump = catalog.IoControls.Single(i => i.Did == 0xF500);
        Assert.Equal(["Mode", "Flow"], pump.ControlStateFields.Select(f => f.Name).ToArray());
        Assert.Empty(pump.EnableMaskFields);
        Assert.Single(catalog.IoControls.Single(i => i.Did == 0xF510).EnableMaskFields);
    }

    [Fact]
    public void ShortTermAdjustmentDecodesRequestStateAndResponseStatus()
    {
        var m = Decode([0x2F, 0xF5, 0x00, 0x03, 1, 8], [0x6F, 0xF5, 0x00, 0x03, 0, 6], Cdd());
        Assert.Contains(m.Parameters, p => p.Path.Contains("controlState") && p.Name == "Mode" && p.Meaning == "On");
        Assert.Contains(m.Parameters, p => p.Path.Contains("controlState") && p.Name == "Flow" && p.Physical == "4");
        Assert.Contains(m.Parameters, p => p.Path.Contains("controlStatus") && p.Name == "Mode" && p.Meaning == "Off");
        Assert.Contains(m.Parameters, p => p.Path.Contains("controlStatus") && p.Name == "Flow" && p.Physical == "3");
    }

    [Fact]
    public void ReturnControlHasNoRequestStateButStatusIsDecoded()
    {
        var m = Decode([0x2F, 0xF5, 0x00, 0x00], [0x6F, 0xF5, 0x00, 0x00, 1, 2], Cdd());
        Assert.DoesNotContain(m.Parameters, p => p.Path.Contains("controlState"));
        Assert.Contains(m.Parameters, p => p.Path.Contains("controlStatus") && p.Name == "Flow" && p.Physical == "1");
        Assert.Contains(m.Parameters, p => p.Name == "Control" && p.Physical == "returnControlToECU");
    }

    [Fact]
    public void ResetToDefaultAndFreezeNameTheControlParameter()
    {
        foreach (var (control, name) in new[] { ((byte)1, "resetToDefault"), ((byte)2, "freezeCurrentState") })
        {
            var m = Decode([0x2F, 0xF5, 0x00, control], [0x6F, 0xF5, 0x00, control, 1, 2], Cdd());
            Assert.Contains(m.Parameters, p => p.Name == "Control" && p.Physical == name);
        }
    }

    [Fact]
    public void EnableMaskIsTakenFromTheEndOfTheRequest()
    {
        var m = Decode([0x2F, 0xF5, 0x10, 0x03, 1, 0x80], [0x6F, 0xF5, 0x10, 0x03, 1], Cdd());
        Assert.Contains(m.Parameters, p => p.Path.Contains("controlState") && p.Name == "Mode" && p.Meaning == "On");
        Assert.Contains(m.Parameters, p => p.Path.Contains("controlEnableMask") && p.Name == "MaskMode" && p.Physical == "128");
    }

    [Fact]
    public void MaskOnlyRequestForReturnControl()
    {
        var m = Decode([0x2F, 0xF5, 0x10, 0x00, 0xC0], [0x6F, 0xF5, 0x10, 0x00, 0], Cdd());
        Assert.DoesNotContain(m.Parameters, p => p.Path.Contains("controlState"));
        Assert.Contains(m.Parameters, p => p.Path.Contains("controlEnableMask") && p.Physical == "192");
    }

    [Fact]
    public void UnknownDidStaysRawWithoutIoDefinition()
    {
        var m = Decode([0x2F, 0xAB, 0xCD, 0x03, 1, 8], [0x6F, 0xAB, 0xCD, 0x03, 1, 8], Cdd());
        var control = Assert.Single(m.Parameters);
        Assert.Equal("shortTermAdjustment", control.Physical);
    }

    [Fact]
    public void WithoutIoDefinitionTheOldDidRecordTextIsKept()
    {
        var catalog = new CddBuilder().Ecu("ECU 0").DidRecord(0xF500, "Pump", Mode, Flow).Load();
        var m = Decode([0x2F, 0xF5, 0x00, 0x03, 1, 8], [0x6F, 0xF5, 0x00, 0x03, 1, 8], catalog);
        Assert.Contains(m.Parameters, p => p.Path.StartsWith("io:", StringComparison.Ordinal) && p.Name.Contains("Flow") && p.Physical == "4");
    }

    [Fact]
    public void TruncatedRecordsNeverThrow()
    {
        var catalog = Cdd();
        for (var len = 4; len <= 6; len++)
        {
            var req = new byte[] { 0x2F, 0xF5, 0x00, 0x03, 1, 8 }[..len];
            var m = Decode(req, [0x6F, 0xF5, 0x00, 0x03], catalog);
            Assert.NotNull(m);
        }
    }

    [Fact]
    public void NegativeResponseGivesNoStatus()
    {
        var tx = Analyze(new TraceBuilder().UdsNegative(0x7E0, 0x7E8, [0x2F, 0xF5, 0x00, 0x03, 1, 8], 0x31), Cdd());
        var m = DiagnosticSymbolicDecoder.Decode(Assert.Single(tx), [Cdd()]);
        Assert.DoesNotContain(m.Parameters, p => p.Path.Contains("controlStatus"));
        Assert.Contains(m.Parameters, p => p.Path.Contains("controlState"));
    }

    [Fact]
    public void InterpreterDecodesRequestAndResponseRecords()
    {
        var interpreter = new CatalogUdsInterpreter([Cdd()]);
        var req = interpreter.DecodeIoControl(0xF500, 0x03, [1, 8], isResponse: false, "ECU 0");
        Assert.Equal(["Mode", "Flow"], req.Select(v => v.Name).ToArray());
        Assert.All(req, v => Assert.Equal("CDD", v.Source));
        var resp = interpreter.DecodeIoControl(0xF500, 0x03, [0, 4], isResponse: true, "ECU 0");
        Assert.Equal("2", resp[1].Physical);
        Assert.Empty(interpreter.DecodeIoControl(0x1234, 0x03, [1], false, "ECU 0"));
        Assert.Empty(interpreter.DecodeIoControl(0xF500, 0x03, [1, 8], false, "OTHER"));
    }

    [Fact]
    public void ConflictingDefinitionsOfTwoCatalogsAreNotGuessed()
    {
        var a = new CddBuilder().Ecu("ECU 0").IoControl(0xF500, "IoA", [Mode]).Load();
        var b = new CddBuilder().Ecu("ECU 0").IoControl(0xF500, "IoB", [Flow]).Load();
        Assert.Null(IoControlDecoding.Find(0xF500, [a, b], "ECU 0"));
        Assert.NotNull(IoControlDecoding.Find(0xF500, [a, a], "ECU 0"));
    }

    [Fact]
    public void OdxReaderFillsIoControlFromRequestAndResponseParameters()
    {
        const string doc = """
            <LAYER><SHORT-NAME>SYNTH_ODX</SHORT-NAME>
            <REQUEST ID="REQ_Io">
              <PARAM SEMANTIC="SERVICE-ID"><CODED-VALUE>47</CODED-VALUE><DIAG-CODED-TYPE><BIT-LENGTH>8</BIT-LENGTH></DIAG-CODED-TYPE></PARAM>
              <PARAM SEMANTIC="ID"><CODED-VALUE>62720</CODED-VALUE><DIAG-CODED-TYPE><BIT-LENGTH>16</BIT-LENGTH></DIAG-CODED-TYPE></PARAM>
              <PARAM SEMANTIC="DATA"><SHORT-NAME>Speed</SHORT-NAME><BYTE-POSITION>4</BYTE-POSITION><DOP-REF ID-REF="DOP_Speed"/></PARAM>
              <PARAM SEMANTIC="CONTROL-ENABLE-MASK"><SHORT-NAME>Mask</SHORT-NAME><BYTE-POSITION>5</BYTE-POSITION><DOP-REF ID-REF="DOP_Speed"/></PARAM>
            </REQUEST>
            <POS-RESPONSE ID="RESP_Io"/>
            <DATA-OBJECT-PROP ID="DOP_Speed"><SHORT-NAME>DOP_Speed</SHORT-NAME><COMPU-METHOD><CATEGORY>IDENTICAL</CATEGORY></COMPU-METHOD><DIAG-CODED-TYPE BASE-DATA-TYPE="A_UINT32"><BIT-LENGTH>8</BIT-LENGTH></DIAG-CODED-TYPE></DATA-OBJECT-PROP>
            <DIAG-SERVICE><SHORT-NAME>Io_Speed</SHORT-NAME><REQUEST-REF ID-REF="REQ_Io"/><POS-RESPONSE-REF ID-REF="RESP_Io"/></DIAG-SERVICE>
            </LAYER>
            """;
        var path = Path.Combine(Path.GetTempPath(), $"rbg-r3b2-{Guid.NewGuid():N}.odx-d");
        try
        {
            File.WriteAllText(path, OdxBuilder.RawDocument(doc));
            var io = Assert.Single(Assert.Single(DidCatalog.LoadAll(path)).IoControls);
            Assert.Equal(0xF500, io.Did);
            Assert.Equal("Speed", Assert.Single(io.ControlStateFields).Name);
            Assert.Equal("Mask", Assert.Single(io.EnableMaskFields).Name);
            Assert.Equal(0, io.ControlStateFields[0].BitOffset);
        }
        finally { File.Delete(path); }
    }
}
