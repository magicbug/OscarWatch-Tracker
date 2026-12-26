using OscarWatch.Core.Models;

namespace OscarWatch.Tests;

public sealed class UiScaleTests
{
    [Theory]
    [InlineData(80, 80)]
    [InlineData(90, 90)]
    [InlineData(100, 100)]
    [InlineData(110, 110)]
    [InlineData(125, 125)]
    [InlineData(150, 150)]
    [InlineData(0, 80)]
    [InlineData(95, 100)]
    [InlineData(118, 125)]
    [InlineData(200, 150)]
    public void ClampPercent_snaps_to_allowed_values(int input, int expected) =>
        Assert.Equal(expected, UiScale.ClampPercent(input));

    [Fact]
    public void ToFactor_uses_clamped_percent()
    {
        Assert.Equal(0.8, UiScale.ToFactor(80));
        Assert.Equal(1.0, UiScale.ToFactor(95));
        Assert.Equal(1.5, UiScale.ToFactor(150));
    }
}
