using Xunit;
using RbgCanInsight.Analysis.Projects;

namespace RbgCanInsight.Tests.R3.B5;

public class WindowTitleFormatterTests
{
    [Fact]
    public void CleanUnnamedProjectShowsProductTitleOnly() =>
        Assert.Equal(WindowTitleFormatter.ProductTitle, WindowTitleFormatter.Format(null, false));

    [Fact]
    public void DirtyAddsTrailingAsterisk() =>
        Assert.EndsWith(" *", WindowTitleFormatter.Format("", true));

    [Fact]
    public void NamedProjectIsPrefixedAndDirtyMarked()
    {
        Assert.StartsWith("Bench A — ", WindowTitleFormatter.Format(" Bench A ", false));
        Assert.EndsWith(" *", WindowTitleFormatter.Format("Bench A", true));
        Assert.False(WindowTitleFormatter.Format("Bench A", false).EndsWith("*"));
    }
}
