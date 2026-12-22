using RbgCanInsight.Analysis;
using Xunit;

namespace RbgCanInsight.Tests;

public sealed class DbcFolderMemoryTests
{
    private static RememberedDbc Dbc(string name, int channel = 0, bool pgn = false) =>
        new("/data/dbc/" + name, channel, pgn);

    [Fact]
    public void RecordedDbcsComeBackInOrderForTheSameFolder()
    {
        var memory = new DbcFolderMemory();
        memory.Record("/logs/a", [Dbc("one.dbc", 1), Dbc("two.dbc", 0, true)]);
        var found = memory.Lookup("/logs/a");
        Assert.Equal(["one.dbc", "two.dbc"], found.Select(d => Path.GetFileName(d.Path)));
        Assert.Equal(1, found[0].ChannelIndex);
        Assert.True(found[1].MatchByPgn);
    }

    [Fact]
    public void FolderKeyIgnoresCaseSeparatorsAndTrailingSlash()
    {
        var memory = new DbcFolderMemory();
        memory.Record(@"C:\Logs\Car1\", [Dbc("a.dbc")]);
        Assert.Single(memory.Lookup("c:/logs/car1"));
        Assert.Empty(memory.Lookup("c:/logs/car2"));
    }

    [Fact]
    public void RecordingAnEmptyListForgetsTheFolder()
    {
        var memory = new DbcFolderMemory();
        memory.Record("/logs/a", [Dbc("a.dbc")]);
        memory.Record("/logs/a", []);
        Assert.Empty(memory.Lookup("/logs/a"));
        Assert.Equal(0, memory.Count);
    }

    [Fact]
    public void LeastRecentlyUsedFolderIsEvictedBeyondTheLimit()
    {
        var memory = new DbcFolderMemory(maxFolders: 3);
        foreach (var f in new[] { "/f1", "/f2", "/f3" }) memory.Record(f, [Dbc("a.dbc")]);
        memory.Record("/f1", [Dbc("b.dbc")]); // f1 is now the most recent
        memory.Record("/f4", [Dbc("a.dbc")]);
        Assert.Equal(3, memory.Count);
        Assert.Empty(memory.Lookup("/f2"));
        Assert.Single(memory.Lookup("/f1"));
        Assert.Single(memory.Lookup("/f4"));
    }

    [Fact]
    public void DefaultLimitIsTwoHundredFolders()
    {
        var memory = new DbcFolderMemory();
        for (var i = 0; i < 250; i++) memory.Record("/f" + i, [Dbc("a.dbc")]);
        Assert.Equal(DbcFolderMemory.MaxFolders, memory.Count);
        Assert.Equal(200, DbcFolderMemory.MaxFolders);
    }

    [Fact]
    public void MissingFilesAreReportedAndNotApplied()
    {
        var memory = new DbcFolderMemory();
        memory.Record("/logs/a", [Dbc("here.dbc", 2), Dbc("gone.dbc")]);
        var result = memory.Resolve("/logs/a", p => p.EndsWith("here.dbc"));
        Assert.Equal("here.dbc", Path.GetFileName(Assert.Single(result.Existing).Path));
        Assert.Equal("gone.dbc", Path.GetFileName(Assert.Single(result.Missing)));
    }

    [Fact]
    public void JsonRoundTripKeepsEverything()
    {
        var memory = new DbcFolderMemory();
        memory.Record("/logs/a", [Dbc("a.dbc", 3, true)]);
        memory.Record("/logs/b", [Dbc("b.dbc")]);
        var copy = DbcFolderMemory.FromJson(memory.ToJson());
        Assert.Equal(2, copy.Count);
        Assert.Equal(new RememberedDbc("/data/dbc/a.dbc", 3, true), Assert.Single(copy.Lookup("/logs/a")));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not json {")]
    [InlineData("[1,2,3]")]
    [InlineData("{\"folders\":42}")]
    public void CorruptOrMissingDataGivesAnEmptyMemory(string? json) =>
        Assert.Equal(0, DbcFolderMemory.FromJson(json).Count);

    [Fact]
    public void MalformedEntriesAreSkippedAndGoodOnesKept()
    {
        var json = "{\"folders\":[{\"key\":5},{\"key\":\"/ok\",\"dbcs\":[{\"path\":\"/x/a.dbc\"},{\"path\":7}]},\"junk\"]}";
        var memory = DbcFolderMemory.FromJson(json);
        Assert.Equal("/x/a.dbc", Assert.Single(memory.Lookup("/ok")).Path);
    }

    [Fact]
    public void PerFolderListIsBoundedAndDeduplicated()
    {
        var memory = new DbcFolderMemory();
        var many = Enumerable.Range(0, 100).Select(i => Dbc($"d{i}.dbc")).Append(Dbc("d0.dbc"));
        memory.Record("/logs/a", many);
        Assert.Equal(DbcFolderMemory.MaxDbcsPerFolder, memory.Lookup("/logs/a").Count);
    }
}
