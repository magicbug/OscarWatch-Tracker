using OscarWatch.Core.Models;
using OscarWatch.Core.Radio;
using OscarWatch.Core.Services;

namespace OscarWatch.Tests;

public sealed class FrequencyPanelPttTimeoutTests
{
    [Theory]
    [InlineData(0, 180)]
    [InlineData(-5, 180)]
    [InlineData(1, 10)]
    [InlineData(10, 10)]
    [InlineData(45, 45)]
    [InlineData(180, 180)]
    [InlineData(600, 600)]
    [InlineData(900, 600)]
    public void ResolveSeconds_keeps_the_default_and_clamps_the_range(int input, int expected)
    {
        Assert.Equal(expected, FrequencyPanelPttTimeout.ResolveSeconds(input));
    }

    [Fact]
    public void New_rig_settings_use_the_three_minute_default()
    {
        var rig = new RigSettings();
        Assert.Equal(FrequencyPanelPttTimeout.DefaultSeconds, rig.FrequencyPanelPttTimeoutSeconds);
        Assert.Equal(180, FrequencyPanelPttTimeout.ResolveSeconds(rig.FrequencyPanelPttTimeoutSeconds));
    }

    [Fact]
    public void Clone_copies_the_timeout()
    {
        var rig = new RigSettings
        {
            FrequencyPanelPttEnabled = true,
            FrequencyPanelPttTimeoutSeconds = 45
        };

        var copy = rig.Clone();
        Assert.True(copy.FrequencyPanelPttEnabled);
        Assert.Equal(45, copy.FrequencyPanelPttTimeoutSeconds);
    }

    [Fact]
    public void TryParse_round_trips_the_timeout()
    {
        var path = Path.Combine(Path.GetTempPath(), $"oscarwatch-ptt-timeout-{Guid.NewGuid():N}.json");
        var service = new SettingsService(path);
        service.Current.Rig.FrequencyPanelPttEnabled = true;
        service.Current.Rig.FrequencyPanelPttTimeoutSeconds = 45;

        var json = service.SerializeCurrent();
        Assert.True(SettingsService.TryParse(json, out var parsed, out var error));
        Assert.Null(error);
        Assert.True(parsed.Rig.FrequencyPanelPttEnabled);
        Assert.Equal(45, parsed.Rig.FrequencyPanelPttTimeoutSeconds);
        Assert.Contains("\"frequencyPanelPttTimeoutSeconds\": 45", json, StringComparison.Ordinal);
    }

    [Fact]
    public void TryParse_defaults_the_timeout_when_the_setting_is_absent()
    {
        var path = Path.Combine(Path.GetTempPath(), $"oscarwatch-ptt-timeout-absent-{Guid.NewGuid():N}.json");
        var service = new SettingsService(path);
        var json = service.SerializeCurrent()
            .Replace("\"frequencyPanelPttTimeoutSeconds\": 180,", "", StringComparison.Ordinal)
            .Replace(",\"frequencyPanelPttTimeoutSeconds\": 180", "", StringComparison.Ordinal);

        Assert.DoesNotContain("frequencyPanelPttTimeoutSeconds", json, StringComparison.Ordinal);
        Assert.True(SettingsService.TryParse(json, out var parsed, out var error));
        Assert.Null(error);
        Assert.Equal(180, FrequencyPanelPttTimeout.ResolveSeconds(parsed.Rig.FrequencyPanelPttTimeoutSeconds));
    }
}
