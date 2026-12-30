using OscarWatch.ViewModels;

namespace OscarWatch.Tests;

public sealed class PassesPanelHeightTests
{
    [Theory]
    [InlineData(50, 80)]
    [InlineData(80, 80)]
    [InlineData(240, 240)]
    [InlineData(500, 400)]
    public void Passes_panel_height_clamps_to_sidebar_limits(double input, double expected)
    {
        var clamped = Math.Clamp(input, MainViewModel.PassesMinPanelHeight, MainViewModel.PassesMaxPanelHeight);
        Assert.Equal(expected, clamped);
    }
}
