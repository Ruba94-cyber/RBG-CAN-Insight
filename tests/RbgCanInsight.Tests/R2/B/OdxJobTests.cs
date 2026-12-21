using System.Xml.Linq;
using RbgCanInsight.DiagData;
using RbgCanInsight.Tests.Synthetic;
using RbgCanInsight.TraceIO;
using Xunit;

namespace RbgCanInsight.Tests.R2.B;

/// <summary>R2-10: ODX ECU jobs (metadata only), trace matching and the consistency rule.</summary>
public sealed class OdxJobTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "odx-job-" + Guid.NewGuid().ToString("N"));
    public OdxJobTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private static string Request(string id, int sid, int? sub) =>
        $"<REQUEST ID=\"{id}\"><PARAM SEMANTIC=\"SERVICE-ID\"><CODED-VALUE>{sid}</CODED-VALUE><DIAG-CODED-TYPE><BIT-LENGTH>8</BIT-LENGTH></DIAG-CODED-TYPE></PARAM>" +
        (sub is { } s ? $"<PARAM SEMANTIC=\"SUBFUNCTION\"><CODED-VALUE>{s}</CODED-VALUE><DIAG-CODED-TYPE><BIT-LENGTH>8</BIT-LENGTH></DIAG-CODED-TYPE></PARAM>" : "") +
        "</REQUEST>";

    private const string Dops =
        "<DATA-OBJECT-PROPS><DATA-OBJECT-PROP ID=\"DOP_Level\"><SHORT-NAME>Level</SHORT-NAME><COMPU-METHOD><CATEGORY>IDENTICAL</CATEGORY></COMPU-METHOD>" +
        "<DIAG-CODED-TYPE BASE-DATA-TYPE=\"A_UINT32\"><BIT-LENGTH>8</BIT-LENGTH></DIAG-CODED-TYPE><UNIT-REF ID-REF=\"U1\"/></DATA-OBJECT-PROP></DATA-OBJECT-PROPS>" +
        "<UNITS><UNIT ID=\"U1\"><SHORT-NAME>u</SHORT-NAME><DISPLAY-NAME>lvl</DISPLAY-NAME></UNIT></UNITS>";

    private DidCatalog Load(string jobs, string extraServices = "")
    {
        var layer = "<BASE-VARIANT ID=\"BV\"><SHORT-NAME>Synth</SHORT-NAME><DIAG-DATA-DICTIONARY-SPEC>" + Dops + "</DIAG-DATA-DICTIONARY-SPEC><DIAG-COMMS>" +
            "<DIAG-SERVICE ID=\"S1\"><SHORT-NAME>Session_Extended</SHORT-NAME><REQUEST-REF ID-REF=\"R1\"/></DIAG-SERVICE>" +
            "<DIAG-SERVICE ID=\"S2\"><SHORT-NAME>Seed_Request</SHORT-NAME><REQUEST-REF ID-REF=\"R2\"/></DIAG-SERVICE>" + extraServices +
            "<SINGLE-ECU-JOB ID=\"J0\"><SHORT-NAME>Placeholder</SHORT-NAME></SINGLE-ECU-JOB>".Replace("Placeholder", "Ignored") + jobs +
            "</DIAG-COMMS><REQUESTS>" + Request("R1", 0x10, 3) + Request("R2", 0x27, 1) + "</REQUESTS></BASE-VARIANT>";
        var path = Path.Combine(_dir, Guid.NewGuid().ToString("N") + ".odx");
        File.WriteAllText(path, OdxBuilder.RawDocument(layer));
        return Assert.Single(DidCatalog.LoadAll(path));
    }

    private const string SingleJob =
        "<SINGLE-ECU-JOB ID=\"J1\"><SHORT-NAME>UnlockJob</SHORT-NAME><LONG-NAME>Unlock sequence</LONG-NAME>" +
        "<FUNCTIONAL-CLASS-REFS><FUNCTIONAL-CLASS-SNREF SHORT-NAME=\"Security\"/></FUNCTIONAL-CLASS-REFS>" +
        "<DIAG-COMMS><DIAG-COMM-REF ID-REF=\"S1\"/><DIAG-COMM-SNREF SHORT-NAME=\"Seed_Request\"/></DIAG-COMMS>" +
        "<PROG-CODES><PROG-CODE><CODE-FILE>unlock.jar</CODE-FILE><SYNTAX>JAR</SYNTAX><REVISION>1</REVISION><ENTRYPOINT>run</ENTRYPOINT></PROG-CODE></PROG-CODES>" +
        "<INPUT-PARAMS><INPUT-PARAM><SHORT-NAME>Wanted</SHORT-NAME><DOP-BASE-REF ID-REF=\"DOP_Level\"/></INPUT-PARAM></INPUT-PARAMS>" +
        "<OUTPUT-PARAMS><OUTPUT-PARAM><SHORT-NAME>Result</SHORT-NAME><DOP-BASE-REF ID-REF=\"DOP_Level\"/></OUTPUT-PARAM></OUTPUT-PARAMS>" +
        "<NEG-OUTPUT-PARAMS><NEG-OUTPUT-PARAM><SHORT-NAME>Err</SHORT-NAME><DOP-BASE-REF ID-REF=\"DOP_Level\"/></NEG-OUTPUT-PARAM></NEG-OUTPUT-PARAMS></SINGLE-ECU-JOB>";

    [Fact]
    public void SingleJob_ImportsParametersServicesAndCodeMetadata()
    {
        var job = Assert.Single(Load(SingleJob).Jobs, j => j.Name == "UnlockJob");
        Assert.False(job.IsMultiEcu);
        Assert.Equal("SINGLE-ECU-JOB", job.Kind);
        Assert.Equal("Unlock sequence", job.DisplayName);
        Assert.Equal("Security", job.FunctionalClass);
        Assert.Equal(["Session_Extended", "Seed_Request"], job.DiagCommNames);
        Assert.Empty(job.UnresolvedDiagComms);
        var input = Assert.Single(job.InputParameters);
        Assert.True(input.DopResolved);
        Assert.Equal("Level", input.DopName);
        Assert.Equal("A_UINT32", input.DataType);
        Assert.Equal("lvl", input.Unit);
        Assert.Single(job.OutputParameters);
        Assert.Single(job.NegativeOutputParameters);
    }

    [Fact]
    public void ProgCode_IsShownAsMetadataOnly()
    {
        var job = Assert.Single(Load(SingleJob).Jobs, j => j.Name == "UnlockJob");
        Assert.Equal(["unlock.jar"], job.ProgramCodes);
        var row = OdxCapabilityAudit.Matrix.Single(r => r.Construct == "PROG-CODE");
        Assert.Equal(OdxSupportLevel.NotDecoded, row.Level);
        Assert.Contains("never executed", row.Note);
    }

    [Fact]
    public void MultipleJob_IsImportedAsMultiEcu()
    {
        var jobs = "<MULTIPLE-ECU-JOB ID=\"J2\"><SHORT-NAME>FleetJob</SHORT-NAME><INPUT-PARAMS><INPUT-PARAM><SHORT-NAME>In</SHORT-NAME>" +
                   "<DOP-BASE-REF ID-REF=\"DOP_Level\"/></INPUT-PARAM></INPUT-PARAMS></MULTIPLE-ECU-JOB>";
        var job = Assert.Single(Load(jobs).Jobs, j => j.Name == "FleetJob");
        Assert.True(job.IsMultiEcu);
        Assert.Equal("MULTIPLE-ECU-JOB", job.Kind);
    }

    [Fact]
    public void DanglingDopAndService_AreReportedByTheConsistencyChecker()
    {
        var jobs = "<SINGLE-ECU-JOB ID=\"J3\"><SHORT-NAME>BrokenJob</SHORT-NAME><DIAG-COMMS><DIAG-COMM-SNREF SHORT-NAME=\"NoSuchService\"/></DIAG-COMMS>" +
                   "<INPUT-PARAMS><INPUT-PARAM><SHORT-NAME>X</SHORT-NAME><DOP-BASE-REF ID-REF=\"DOP_Missing\"/></INPUT-PARAM></INPUT-PARAMS></SINGLE-ECU-JOB>";
        var catalog = Load(jobs);
        var job = Assert.Single(catalog.Jobs, j => j.Name == "BrokenJob");
        Assert.False(job.InputParameters[0].DopResolved);
        Assert.Contains("NoSuchService", job.UnresolvedDiagComms);
        var report = CatalogConsistencyChecker.Check(catalog);
        var findings = report.Findings.Where(f => f.Rule.Id == "CAT-027").ToArray();
        Assert.Equal(2, findings.Length);
        Assert.Contains(CatalogConsistencyChecker.Rules, r => r.Id == "CAT-027");
    }

    [Fact]
    public void CleanJob_HasNoDanglingFinding()
    {
        var report = CatalogConsistencyChecker.Check(Load(SingleJob));
        Assert.DoesNotContain(report.Findings, f => f.Rule.Id == "CAT-027");
    }

    [Fact]
    public void AuditRows_ExistAndAreReportedWhenPresent()
    {
        Assert.Equal(OdxSupportLevel.Partial, OdxCapabilityAudit.Matrix.Single(r => r.Construct == "SINGLE-ECU-JOB").Level);
        Assert.Equal(OdxSupportLevel.Partial, OdxCapabilityAudit.Matrix.Single(r => r.Construct == "MULTIPLE-ECU-JOB").Level);
        var report = OdxCapabilityAudit.Analyze([XDocument.Parse(OdxBuilder.RawDocument(SingleJob))]);
        Assert.Contains(report.Findings, f => f.Support.Construct == "SINGLE-ECU-JOB");
        Assert.Contains(report.Findings, f => f.Support.Construct == "PROG-CODE");
    }

    // ---------------------------------------------------------------- trace linking

    [Fact]
    public void ObservedSequence_EqualToTheDeclaredOne_IsAProbableJob()
    {
        var catalog = Load(SingleJob);
        var matches = DiagnosticJobMatcher.Match(catalog, [(0x10, null), (0x27, null)]);
        var match = Assert.Single(matches);
        Assert.Equal("Probable", match.Certainty);
        Assert.Contains("Possible ECU job", match.Note);
    }

    [Fact]
    public void ObservedSequence_Different_OrSingleService_DoesNotMatch()
    {
        var catalog = Load(SingleJob);
        Assert.Empty(DiagnosticJobMatcher.Match(catalog, [(0x27, null), (0x10, null)]));
        Assert.Empty(DiagnosticJobMatcher.Match(catalog, [(0x10, null)]));
        Assert.Empty(DiagnosticJobMatcher.Match(catalog, [(0x10, null), (0x27, null), (0x3E, null)]));
    }

    [Fact]
    public void JobWithUnresolvedService_IsNeverMatched()
    {
        var jobs = "<SINGLE-ECU-JOB ID=\"J3\"><SHORT-NAME>BrokenJob</SHORT-NAME><DIAG-COMMS><DIAG-COMM-REF ID-REF=\"S1\"/><DIAG-COMM-SNREF SHORT-NAME=\"Nope\"/></DIAG-COMMS></SINGLE-ECU-JOB>";
        Assert.Empty(DiagnosticJobMatcher.Match(Load(jobs), [(0x10, null), (0x27, null)]));
    }

    // ---------------------------------------------------------------------- export

    [Fact]
    public void Export_ListsJobsAndTheirParameters_OnlyWhenPresent()
    {
        var withJobs = CatalogDefinitionExport.CreateDiagnosticSheets([Load(SingleJob)]);
        var sheet = Assert.Single(withJobs, s => s.Name == "ECU Jobs");
        Assert.Contains(sheet.Rows, r => r[2] == "UnlockJob" && r[6] == "in" && r[7] == "Wanted");
        Assert.Contains(sheet.Rows, r => r[11].Contains("not executed"));
        var without = CatalogDefinitionExport.CreateDiagnosticSheets([new CddBuilder().Load()]);
        Assert.DoesNotContain(without, s => s.Name == "ECU Jobs");
    }
}
