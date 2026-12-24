using RbgCanInsight.Diagnostics;
using Xunit;

namespace RbgCanInsight.Tests;

public sealed class WwhObdUnitTests
{
    [Fact]
    public void UnitIsReturnedOnceNextToTheValue()
    {
        var result = WwhObdDecoder.DecodeDid(0xF405, [50])!;
        Assert.Equal("10 °C", result.Text);
        Assert.Equal(("10", "°C"), WwhObdDecoder.ValueAndUnit(result));
    }
}
