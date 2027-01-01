using OscarWatch.Controls;
using OscarWatch.Core.Models;
using OscarWatch.Core.Services;
using Avalonia.Media;

namespace OscarWatch.Tests;

public sealed class FootprintAppearanceTests
{
    [Fact]
    public void Default_percents_keep_the_previous_fill_and_ring_alphas()
    {
        Assert.Equal(72, FootprintAppearance.FillAlpha(FootprintAppearance.DefaultFillOpacityPercent));
        Assert.Equal(200, FootprintAppearance.RingAlpha(FootprintAppearance.DefaultRingOpacityPercent));
        Assert.Equal(0, FootprintAppearance.FillAlpha(0));
        Assert.Equal(255, FootprintAppearance.RingAlpha(100));
        Assert.Equal(0, FootprintAppearance.FillAlpha(-4));
        Assert.Equal(255, FootprintAppearance.RingAlpha(140));
    }

    [Fact]
    public void Opacity_percent_to_alpha_rounds_to_the_nearest_byte()
    {
        Assert.Equal(0, FootprintAppearance.OpacityPercentToAlpha(0));
        Assert.Equal(128, FootprintAppearance.OpacityPercentToAlpha(50));
        Assert.Equal(255, FootprintAppearance.OpacityPercentToAlpha(100));
        Assert.Equal(255, FootprintAppearance.OpacityPercentToAlpha(150));
    }

    [Fact]
    public void Invalid_outline_hex_falls_back_to_white()
    {
        Assert.Equal("#FFFFFF", FootprintAppearance.NormalizeOutlineColour(null));
        Assert.Equal("#FFFFFF", FootprintAppearance.NormalizeOutlineColour(""));
        Assert.Equal("#FFFFFF", FootprintAppearance.NormalizeOutlineColour("not-a-colour"));
        Assert.Equal("#0072B2", FootprintAppearance.NormalizeOutlineColour("#0072b2"));
        Assert.Equal("#0072B2", FootprintAppearance.NormalizeOutlineColour("0072B2"));
        Assert.Equal("#AABBCC", FootprintAppearance.NormalizeOutlineColour("#abc"));
        Assert.Equal("#112233", FootprintAppearance.NormalizeOutlineColour("#FF112233"));
    }

    [Fact]
    public void Fill_keeps_satellite_rgb_and_ring_uses_custom_outline_only_when_enabled()
    {
        var fill = FootprintAppearance.FillColour(0xE6, 0x9F, 0x00, 28);
        Assert.Equal((72, (byte)0xE6, (byte)0x9F, (byte)0x00), fill);

        var satelliteRing = FootprintAppearance.RingColour(0xE6, 0x9F, 0x00, 78, false, "#FFFFFF");
        Assert.Equal((200, (byte)0xE6, (byte)0x9F, (byte)0x00), satelliteRing);

        var customRing = FootprintAppearance.RingColour(0xE6, 0x9F, 0x00, 78, true, "#0072B2");
        Assert.Equal((200, (byte)0x00, (byte)0x72, (byte)0xB2), customRing);

        var invalidCustom = FootprintAppearance.RingColour(0xE6, 0x9F, 0x00, 78, true, "nope");
        Assert.Equal((200, (byte)0xE6, (byte)0x9F, (byte)0x00), invalidCustom);
    }

    [Fact]
    public void World_map_helpers_match_the_appearance_rules()
    {
        var satellite = Color.FromRgb(0xE6, 0x9F, 0x00);
        var fill = WorldMapControl.FootprintFillColour(satellite, 28);
        Assert.Equal(Color.FromArgb(72, 0xE6, 0x9F, 0x00), fill);

        var satelliteStroke = WorldMapControl.FootprintStrokeColour(satellite, 78, false, "#FFFFFF");
        Assert.Equal(Color.FromArgb(200, 0xE6, 0x9F, 0x00), satelliteStroke);

        var customStroke = WorldMapControl.FootprintStrokeColour(satellite, 78, true, "#0072B2");
        Assert.Equal(Color.FromArgb(200, 0x00, 0x72, 0xB2), customStroke);
    }

    [Fact]
    public void TryParse_round_trips_footprint_appearance_settings()
    {
        var path = Path.Combine(Path.GetTempPath(), $"oscarwatch-footprint-{Guid.NewGuid():N}.json");
        var service = new SettingsService(path);
        service.Current.FootprintFillOpacityPercent = 40;
        service.Current.FootprintRingOpacityPercent = 90;
        service.Current.FootprintUseCustomOutlineColour = true;
        service.Current.FootprintOutlineColour = "#0072b2";

        var json = service.SerializeCurrent();
        Assert.True(SettingsService.TryParse(json, out var parsed, out var error));
        Assert.Null(error);
        Assert.Equal(40, parsed.FootprintFillOpacityPercent);
        Assert.Equal(90, parsed.FootprintRingOpacityPercent);
        Assert.True(parsed.FootprintUseCustomOutlineColour);
        Assert.Equal("#0072B2", parsed.FootprintOutlineColour);
    }

    [Fact]
    public void TryParse_clamps_footprint_opacity_and_repairs_outline_colour()
    {
        var path = Path.Combine(Path.GetTempPath(), $"oscarwatch-footprint-clamp-{Guid.NewGuid():N}.json");
        var service = new SettingsService(path);
        var json = service.SerializeCurrent()
            .Replace("\"footprintFillOpacityPercent\": 28", "\"footprintFillOpacityPercent\": -3", StringComparison.Ordinal)
            .Replace("\"footprintRingOpacityPercent\": 78", "\"footprintRingOpacityPercent\": 140", StringComparison.Ordinal)
            .Replace("\"footprintOutlineColour\": \"#FFFFFF\"", "\"footprintOutlineColour\": \"nope\"", StringComparison.Ordinal);

        Assert.True(SettingsService.TryParse(json, out var parsed, out var error));
        Assert.Null(error);
        Assert.Equal(0, parsed.FootprintFillOpacityPercent);
        Assert.Equal(100, parsed.FootprintRingOpacityPercent);
        Assert.Equal("#FFFFFF", parsed.FootprintOutlineColour);
    }

    [Fact]
    public void TryParse_defaults_footprint_appearance_when_the_settings_are_absent()
    {
        var path = Path.Combine(Path.GetTempPath(), $"oscarwatch-footprint-old-{Guid.NewGuid():N}.json");
        var service = new SettingsService(path);
        var json = service.SerializeCurrent()
            .Replace("\"footprintFillOpacityPercent\": 28,", "", StringComparison.Ordinal)
            .Replace("\"footprintRingOpacityPercent\": 78,", "", StringComparison.Ordinal)
            .Replace("\"footprintUseCustomOutlineColour\": false,", "", StringComparison.Ordinal)
            .Replace("\"footprintOutlineColour\": \"#FFFFFF\",", "", StringComparison.Ordinal);

        Assert.True(SettingsService.TryParse(json, out var parsed, out var error));
        Assert.Null(error);
        Assert.Equal(FootprintAppearance.DefaultFillOpacityPercent, parsed.FootprintFillOpacityPercent);
        Assert.Equal(FootprintAppearance.DefaultRingOpacityPercent, parsed.FootprintRingOpacityPercent);
        Assert.False(parsed.FootprintUseCustomOutlineColour);
        Assert.Equal(FootprintAppearance.DefaultOutlineColour, parsed.FootprintOutlineColour);
    }
}
