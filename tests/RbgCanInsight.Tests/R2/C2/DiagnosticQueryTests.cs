using System.Diagnostics;
using System.Text.Json;
using RbgCanInsight.Analysis;
using RbgCanInsight.Analysis.Projects;
using RbgCanInsight.Analysis.Query;
using RbgCanInsight.DiagData;
using Xunit;

namespace RbgCanInsight.Tests.R2.C2;

public sealed class DiagnosticQueryTests
{
    private static readonly Lazy<IReadOnlyList<DiagnosticConversationRow>> Rows = new(() =>
    {
        var frames = C2Fixtures.DiagnosticTrace();
        var data = RbgCanInsight.Analysis.Reports.DiagnosticReportData.Compute(frames);
        return DiagnosticConversationRows.Build(data.Conversations);
    });

    private static DidCatalog Catalog()
    {
        var field = new DiagnosticFieldDefinition("A", "A", "", 0, 8, "A_UINT8", "", null, null, 1, 0, false, "BIG_ENDIAN");
        var p = new DidParameter(0xF190, "EngineSpeed", "", "", "", null, null, 1, 0, "A_UINT8", 8, "ECU1", "x", [field]);
        return new DidCatalog("c", "ECU1", "x", [p]);
    }

    private static IReadOnlyList<DiagnosticConversationRow> Run(string query, DiagnosticQueryOptions? options = null)
    {
        var r = DiagnosticQuery.Parse(query, options);
        Assert.True(r.IsValid, query + " -> " + r.FeedbackText);
        return r.Query!.Filter(Rows.Value);
    }

    [Theory]
    [InlineData("svc=22", 4)]
    [InlineData("svc=0x22", 4)]
    [InlineData("svc=ReadDataByIdentifier", 4)]
    [InlineData("svc=readdatabyidentifier", 4)]
    [InlineData("svc=19", 1)]
    [InlineData("svc=22|19", 5)]
    [InlineData("svc!=22", 6)]
    [InlineData("did=F190", 1)]
    [InlineData("did=0xF190|F191", 2)]
    [InlineData("did=F192", 1)]
    [InlineData("rid=FF00", 0)]
    [InlineData("nrc=31", 1)]
    [InlineData("nrc=31|24", 2)]
    [InlineData("nrc=requestOutOfRange", 1)]
    [InlineData("sub=02", 2)]
    [InlineData("sub=01", 1)]
    [InlineData("dtc=P0420", 1)]
    [InlineData("dtc=p0420", 1)]
    [InlineData("dtc=0x042000", 1)]
    [InlineData("dtc=0x0420", 1)]
    [InlineData("dtc=P0421", 0)]
    [InlineData("ecu=0x7E1", 1)]
    [InlineData("ecu=0x7E8", 9)]
    [InlineData("ecu=0x7E0", 9)]
    [InlineData("ecu=\"ECU 0\"", 9)]
    [InlineData("ecu=ecu*", 10)]
    [InlineData("kind=negative", 3)]
    [InlineData("kind=positive", 7)]
    [InlineData("kind=pending", 0)]
    [InlineData("kind=request", 10)]
    [InlineData("kind=noresponse", 0)]
    [InlineData("cert=confirmed", 10)]
    [InlineData("cert>=probable", 10)]
    [InlineData("cert<confirmed", 0)]
    [InlineData("proto=uds", 10)]
    [InlineData("proto=obd", 0)]
    [InlineData("text~vin", 1)]
    [InlineData("text~\"read did 0xf19\"", 3)]
    [InlineData("dur>5ms", 10)]
    [InlineData("dur>50ms", 0)]
    [InlineData("dur<=0.5s", 10)]
    [InlineData("dur<100us", 0)]
    [InlineData("t:0..0.2", 4)]
    [InlineData("t>=0.3", 1)]
    [InlineData("t:0.3..", 1)]
    public void Terms(string query, int expected) => Assert.Equal(expected, Run(query).Count);

    [Fact]
    public void ConversationCountIsAsAssumed() => Assert.Equal(10, Rows.Value.Count);

    [Fact]
    public void Precedence()
    {
        // Implicit AND binds tighter than OR, like the frame filter.
        Assert.Equal(Run("svc=22 nrc=31").Count + Run("svc=19").Count, Run("svc=22 nrc=31 OR svc=19").Count);
        Assert.Equal(Run("svc=22 nrc=31 OR svc=19").Count, Run("svc=22 AND nrc=31 | svc=19").Count);
        Assert.Equal(Run("svc=22 nrc=31 OR svc=19").Count, Run("(svc=22 nrc=31) OR svc=19").Count);
        // Parentheses change it.
        Assert.Equal(Run("svc=22").Count, Run("svc=22 (nrc=31 OR nrc=24 OR kind=positive)").Count);
        Assert.Equal(1, Run("svc=22 (nrc=31 OR svc=19)").Count);
        // NOT forms agree.
        var n = Run("NOT svc=22").Count;
        Assert.Equal(n, Run("-svc=22").Count);
        Assert.Equal(n, Run("!svc=22").Count);
        Assert.Equal(n, Run("NOT (svc=22)").Count);
        Assert.Equal(Rows.Value.Count, Run("svc=22 OR NOT svc=22").Count);
        Assert.Equal(0, Run("svc=22 AND NOT svc=22").Count);
        Assert.Equal(Run("svc=22").Count, Run("svc=22 && -nrc=31 || svc=22 nrc=31").Count);
    }

    [Fact]
    public void AbsurdlyLongQueryIsRejectedInsteadOfOverflowingTheStack()
    {
        var q = string.Join(" ", Enumerable.Repeat("svc=22", 200_000));
        var r = DiagnosticQuery.Parse(q);
        Assert.False(r.IsValid);
        Assert.NotEmpty(r.Errors);
        Assert.True(DiagnosticQuery.Parse(string.Join(" ", Enumerable.Repeat("svc=22", 100))).IsValid);
    }

    [Fact]
    public void EmptyQueryMatchesEverything()
    {
        Assert.Equal(10, Run("").Count);
        Assert.Equal(10, Run("   ").Count);
        Assert.True(DiagnosticQuery.Parse(null).IsValid);
    }

    [Fact]
    public void CatalogNamesResolveAndSuggest()
    {
        var options = new DiagnosticQueryOptions { Catalogs = [Catalog()] };
        Assert.Equal(1, Run("did=EngineSpeed", options).Count);
        Assert.Equal(1, Run("did=enginespeed", options).Count);
        var bad = DiagnosticQuery.Parse("did=EngineSpeeed", options);
        Assert.False(bad.IsValid);
        Assert.Contains("did=EngineSpeed".ToLowerInvariant(), bad.Errors[0].Suggestions.Select(s => s.ToLowerInvariant()));
        // Without the catalog the name is unknown.
        Assert.False(DiagnosticQuery.Parse("did=EngineSpeed").IsValid);
    }

    [Fact]
    public void DtcLetterCodes()
    {
        Assert.Equal("P0420", DiagnosticQuery.Facts.SaeCode(0x042000));
        Assert.Equal("C0123", DiagnosticQuery.Facts.SaeCode(0x4123));
        Assert.Equal("B1234", DiagnosticQuery.Facts.SaeCode(0x9234));
        Assert.Equal("U3FFF", DiagnosticQuery.Facts.SaeCode(0xFFFF));
    }

    [Theory]
    [InlineData("foo=1", 0, "Unknown key")]
    [InlineData("svc=22 bar=3", 7, "Unknown key")]
    [InlineData("svc=", 0, "needs a value")]
    [InlineData("svc=ZZ", 4, "not a hexadecimal")]
    [InlineData("svc=1FFF", 4, "larger")]
    [InlineData("kind=weird", 5, "conversation kind")]
    [InlineData("cert=maybe", 5, "certainty")]
    [InlineData("dur>fast", 4, "duration")]
    [InlineData("t:abc..2", 2, "time range")]
    [InlineData("(svc=22", 0, "not closed")]
    [InlineData("svc=22)", 6, "Unbalanced")]
    [InlineData("svc=22 OR", 7, "OR needs")]
    [InlineData("NOT", 0, "NOT needs")]
    [InlineData("svc=22 AND", 7, "AND needs")]
    [InlineData("text~\"abc", 5, "not closed")]
    [InlineData("svc>22", 0, "only = and !=")]
    [InlineData("dtc=Z9999", 4, "not a DTC")]
    [InlineData("ecu=0xZZ", 4, "not a CAN identifier")]
    [InlineData("proto=can", 6, "not a protocol")]
    [InlineData("hello", 0, "not a condition")]
    public void ErrorsCarryPositionAndMessage(string query, int position, string messagePart)
    {
        var r = DiagnosticQuery.Parse(query);
        Assert.False(r.IsValid);
        Assert.Null(r.Query);
        var e = r.Errors.First(x => x.Message.Contains(messagePart, StringComparison.OrdinalIgnoreCase));
        Assert.Equal(position, e.Position);
        Assert.True(e.Length >= 1);
        Assert.StartsWith("Position " + (r.Errors[0].Position + 1), r.FeedbackText);
    }

    [Fact]
    public void UnknownKeySuggestsTheNearestOnes()
    {
        var r = DiagnosticQuery.Parse("sv=22");
        Assert.Contains("svc=", r.Errors[0].Suggestions);
        r = DiagnosticQuery.Parse("kind=negativ");
        Assert.Contains("kind=negative", r.Errors[0].Suggestions);
        Assert.Contains("Try:", r.FeedbackText);
    }

    [Fact]
    public void NestingIsBounded()
    {
        var text = new string('(', 500) + "svc=22" + new string(')', 500);
        var r = DiagnosticQuery.Parse(text);
        Assert.False(r.IsValid);
    }

    [Fact]
    public void FrameAdapterMapsConversationsToFrames()
    {
        var q = DiagnosticQuery.Parse("did=F190").Query!;
        var frames = q.MatchingFrameIndices(Rows.Value);
        var expected = Rows.Value.Single(r => r.Subject.Contains("F190")).Conversation.FrameIndices;
        Assert.Equal(expected.OrderBy(i => i), frames.OrderBy(i => i));
        Assert.NotEmpty(frames);
        Assert.Empty(DiagnosticQuery.Parse("rid=FF00").Query!.MatchingFrameIndices(Rows.Value));
    }

    [Theory]
    [InlineData("svc=22", true)]
    [InlineData("nrc=31|78", true)]
    [InlineData("text~\"x\"", true)]
    [InlineData("-dtc=P0420", true)]
    [InlineData("id:100..1FF", false)]
    [InlineData("t>=2", false)]
    [InlineData("100|200", false)]
    [InlineData("", false)]
    public void LooksDiagnosticRoutesTheText(string text, bool expected) =>
        Assert.Equal(expected, DiagnosticQuery.LooksDiagnostic(text));

    [Fact]
    public void TimeOriginShiftsTimeTerms()
    {
        var absolute = Run("t>=0.3").Count;
        var origin = new DiagnosticQueryOptions { OriginNanoseconds = 100_000_000L };
        Assert.True(Run("t>=0.3", origin).Count < absolute);
    }

    [Fact]
    public void HundredThousandRowsAreFast()
    {
        var one = Rows.Value;
        var rows = new List<DiagnosticConversationRow>(100_000);
        while (rows.Count < 100_000) rows.AddRange(one);
        var query = DiagnosticQuery.Parse("(svc=22 did=F190|F191|F192 OR nrc=31|78|24) AND NOT ecu=0x7E1 dur>1ms text~\"read\"").Query!;
        query.Filter(rows); // warm up
        // Bound is generous (CI runners measured ~280 ms single-shot); it still catches quadratic regressions. Best of several runs: a CPU-starved CI host can stall any single run, but a genuinely slow filter is slow every time.
        long best = long.MaxValue;
        IReadOnlyList<DiagnosticConversationRow>? hits = null;
        for (var attempt = 0; attempt < 5; attempt++)
        {
            var sw = Stopwatch.StartNew();
            hits = query.Filter(rows);
            sw.Stop();
            best = Math.Min(best, sw.ElapsedMilliseconds);
            if (best < 1000) break;
        }
        Assert.NotEmpty(hits!);
        Assert.True(best < 1000, $"{best} ms");
    }

    [Fact]
    public void FilterIsCancellable()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() => DiagnosticQuery.Parse("svc=22").Query!.Filter(Rows.Value, cts.Token));
    }

    // ---- saved queries ----

    [Fact]
    public void SavedQueriesRoundTripThroughTheProject()
    {
        var project = new AnalysisProject { Name = "p" };
        project.Filters.Add(new SavedFilter { Name = "frames", SearchText = "id:100..1FF" });
        SavedQueries.Save(project, "Bad reads", "svc=22 nrc=31|78");
        SavedQueries.Save(project, "bad reads", "svc=22 nrc=31"); // replaces, case-insensitive
        Assert.Equal(2, project.Filters.Count);
        Assert.Single(SavedQueries.List(project));

        var dir = Directory.CreateTempSubdirectory("rbgq").FullName;
        try
        {
            var path = Path.Combine(dir, "p.rbgproj");
            ProjectStore.Save(path, project);
            var json = File.ReadAllText(path);
            Assert.Contains("\"Diagnostic\"", json);
            var loaded = ProjectStore.Load(path).Project;
            var saved = Assert.Single(SavedQueries.List(loaded));
            Assert.Equal("svc=22 nrc=31", saved.SearchText);
            Assert.Null(loaded.Filters.Single(f => f.Name == "frames").Kind);
            Assert.True(SavedQueries.Remove(loaded, "BAD READS"));
            Assert.Empty(SavedQueries.List(loaded));
            Assert.Single(loaded.Filters);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void OldProjectsWithoutKindStillLoadAndUnknownKindsSurvive()
    {
        var dir = Directory.CreateTempSubdirectory("rbgq").FullName;
        try
        {
            var path = Path.Combine(dir, "old.rbgproj");
            File.WriteAllText(path, "{\"schemaVersion\":1,\"filters\":[{\"name\":\"a\",\"searchText\":\"x\"},{\"name\":\"b\",\"kind\":\"Future\",\"extra\":5}]}");
            var p = ProjectStore.Load(path).Project;
            Assert.Null(p.Filters[0].Kind);
            Assert.Equal("Future", p.Filters[1].Kind);
            Assert.Empty(SavedQueries.List(p));
            ProjectStore.Save(path, p);
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            Assert.Equal(5, doc.RootElement.GetProperty("filters")[1].GetProperty("extra").GetInt32());
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void SavingAnInvalidQueryIsRejected()
    {
        var project = new AnalysisProject();
        Assert.Throws<ArgumentException>(() => SavedQueries.Save(project, "x", "foo=1"));
        Assert.Throws<ArgumentException>(() => SavedQueries.Save(project, " ", "svc=22"));
        Assert.Empty(project.Filters);
    }
}
