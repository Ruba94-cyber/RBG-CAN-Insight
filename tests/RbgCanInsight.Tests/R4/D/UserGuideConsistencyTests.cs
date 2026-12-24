using System.Text.RegularExpressions;
using System.Xml.Linq;
using RbgCanInsight.Cli;
using Xunit;

namespace RbgCanInsight.Tests.R4.D;

/// <summary>Keeps USER_GUIDE.md in step with the CLI usage text, the navigation rail and the keyboard bindings (R4-41, R4-42).</summary>
public sealed class UserGuideConsistencyTests
{
    private static string Root()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !File.Exists(Path.Combine(d.FullName, "RbgCanInsight.sln"))) d = d.Parent;
        return d?.FullName ?? throw new DirectoryNotFoundException();
    }

    private static string Guide() => File.ReadAllText(Path.Combine(Root(), "docs", "USER_GUIDE.md"));

    [Fact]
    public void EveryCliCommandWordIsInTheGuide()
    {
        var guide = Guide();
        var words = new SortedSet<string>();
        foreach (var line in CliCommands.UsageText.Split('\n'))
        {
            var m = Regex.Match(line, @"^  (\S.*)$");
            if (!m.Success || line.StartsWith("   ")) continue;
            foreach (var w in m.Groups[1].Value.Split(' ')[0].Split('|')) words.Add(w);
        }
        Assert.NotEmpty(words);
        foreach (var w in words) Assert.True(guide.Contains(w, StringComparison.Ordinal), $"Guide misses CLI word '{w}'");
    }

    [Fact]
    public void GuideContainsTheUsageTextVerbatim()
    {
        var guide = Guide().Replace("\r\n", "\n");
        foreach (var line in CliCommands.UsageText.Split('\n').Where(l => l.StartsWith("  ")))
            Assert.Contains(line.TrimEnd(), guide);
    }

    [Fact]
    public void EveryNavigationItemTitleIsInTheGuide()
    {
        var guide = Guide();
        var doc = XDocument.Load(Path.Combine(Root(), "src", "RbgCanInsight.App", "MainWindow.xaml"));
        var titles = doc.Descendants().Where(e => e.Name.LocalName == "RadioButton" &&
                ((string?)e.Attribute("GroupName")) == "Nav")
            .Select(e => UiTextKey.Of((string?)e.Attribute("Content"))).Where(t => !string.IsNullOrEmpty(t)).ToList();
        Assert.NotEmpty(titles);
        foreach (var t in titles) Assert.True(guide.Contains(t!, StringComparison.OrdinalIgnoreCase), $"Guide misses nav item '{t}'");
    }

    [Fact]
    public void EveryXamlKeyBindingIsInTheShortcutTable()
    {
        var guide = Guide();
        var doc = XDocument.Load(Path.Combine(Root(), "src", "RbgCanInsight.App", "MainWindow.xaml"));
        foreach (var kb in doc.Descendants().Where(e => e.Name.LocalName == "KeyBinding"))
        {
            var key = (string)kb.Attribute("Key")!;
            var mods = ((string?)kb.Attribute("Modifiers") ?? "").Replace("Ctrl", "Ctrl").Split('+', StringSplitOptions.RemoveEmptyEntries);
            if (key.Length == 2 && key[0] == 'D' && char.IsDigit(key[1])) continue; // covered by the Ctrl+1 to Ctrl+9 row
            var text = string.Join("+", mods.Append(key));
            Assert.True(guide.Contains($"`{text}`", StringComparison.Ordinal), $"Shortcut table misses {text}");
        }
        Assert.Contains("`Ctrl+1` to `Ctrl+9`", guide);
        Assert.Contains("`Ctrl+S`", guide);
    }

    [Fact]
    public void GuideDocumentsTheVersionOption()
    {
        Assert.Contains("--version", Guide());
        Assert.Contains("--version", CliCommands.UsageText);
    }
}
