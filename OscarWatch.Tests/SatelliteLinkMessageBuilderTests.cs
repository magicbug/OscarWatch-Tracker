using OscarWatch.Core.Eme;
using OscarWatch.Core.Models;
using OscarWatch.Core.SatelliteLink;
using OscarWatch.Core.Radio;

namespace OscarWatch.Tests;

public class SatelliteLinkMessageBuilderTests
{
    private static readonly StationPosition London = new(51.5074, -0.1278, 11);
    private static readonly DateTime MoonHigh = new(2026, 3, 20, 12, 30, 0, DateTimeKind.Utc);

    [Fact]
    public void BuildEmpty_emits_no_satellite_wisp_dde()
    {
        var msg = SatelliteLinkMessageBuilder.BuildEmpty(new DateTime(2026, 7, 7, 11, 4, 0, DateTimeKind.Utc));

        Assert.False(msg.InRange);
        Assert.Null(msg.Satellite);
        Assert.Equal("** NO SATELLITE **", msg.WispDde);
        Assert.Equal("2026-07-07T11:04:00.000Z", msg.TimestampUtc);
    }

    [Fact]
    public void Build_maps_frequencies_tracking_and_bands()
    {
        var mode = new SatelliteTransponderMode
        {
            Type = "FM VOICE",
            DownlinkKHz = 145_850,
            UplinkKHz = 435_300,
            DownlinkMode = "FM",
            UplinkMode = "FM"
        };

        var corrected = DopplerFrequencyCalculator.Compute(mode, 0, 0);
        var context = new RigTrackingContext
        {
            TrackState = new SatelliteTrackState
            {
                Name = "SO-50",
                NoradId = "27607",
                Subpoint = new GeoCoordinate(0, 0, 400),
                LookAngles = new LookAngles(91.7, 1.9, 2100.5, -4.92),
                IsSunlit = true
            },
            Mode = mode,
            Corrected = corrected,
            DopplerStrategy = DopplerStrategy.Full
        };

        var msg = SatelliteLinkMessageBuilder.Build(context, onlyWhenInRange: false, DateTime.UtcNow);

        Assert.True(msg.InRange);
        Assert.Equal("SO-50", msg.Satellite!.Name);
        Assert.Equal("27607", msg.Satellite.NoradId);
        Assert.Equal("FM VOICE", msg.Satellite.ModeType);
        Assert.Equal(435_300_000, msg.Frequencies!.UplinkHz);
        Assert.Equal(145_850_000, msg.Frequencies.DownlinkHz);
        Assert.Equal("FM", msg.Frequencies.UplinkMode);
        Assert.Equal("FM", msg.Frequencies.DownlinkMode);
        Assert.Equal("70cm", msg.Bands!.Tx);
        Assert.Equal("2m", msg.Bands.Rx);
        Assert.Equal(91.7, msg.Tracking!.AzimuthDeg, precision: 1);
        Assert.Equal(1.9, msg.Tracking.ElevationDeg, precision: 1);
        Assert.Equal("full", msg.DopplerStrategy);
        Assert.Contains("SO-50", msg.WispDde, StringComparison.Ordinal);
        Assert.Contains("AZ91,7", msg.WispDde, StringComparison.Ordinal);
        Assert.Contains("EL1,9", msg.WispDde, StringComparison.Ordinal);
    }

    [Fact]
    public void Build_only_when_in_range_returns_empty_below_horizon()
    {
        var mode = new SatelliteTransponderMode
        {
            Type = "FM",
            DownlinkKHz = 145_850,
            UplinkKHz = 435_300,
            DownlinkMode = "FM",
            UplinkMode = "FM"
        };

        var context = new RigTrackingContext
        {
            TrackState = new SatelliteTrackState
            {
                Name = "SO-50",
                NoradId = "27607",
                Subpoint = new GeoCoordinate(0, 0, 400),
                LookAngles = new LookAngles(180, -5, 3000, 0)
            },
            Mode = mode,
            Corrected = DopplerFrequencyCalculator.Compute(mode, 0, 0)
        };

        var msg = SatelliteLinkMessageBuilder.Build(context, onlyWhenInRange: true, DateTime.UtcNow);

        Assert.False(msg.InRange);
        Assert.Equal("** NO SATELLITE **", msg.WispDde);
    }

    [Fact]
    public void PublishPolicy_skips_identical_payload_within_interval_unless_forced()
    {
        const string sig = "a|b|c";
        var now = DateTime.UtcNow;
        var posted = now.AddMilliseconds(-500);

        Assert.False(SatelliteLinkPublishPolicy.ShouldBroadcast(sig, sig, posted, now, 1000, force: false));
        Assert.True(SatelliteLinkPublishPolicy.ShouldBroadcast(sig, sig, posted, now, 1000, force: true));
        Assert.True(SatelliteLinkPublishPolicy.ShouldBroadcast(sig, "other", posted, now, 1000, force: false));
    }

    [Fact]
    public void Build_moon_context_includes_norad_moon_tracking_and_eme_block()
    {
        var eme = new EmeSettings { TrackMoon = true, SelectedBandId = "432" };
        eme.FrequencyMHzByBand["432"] = 432.065;
        var solution = MoonTracking.Build(MoonHigh, London, eme, null);
        Assert.NotNull(solution);

        var frame = EmeFrameBuilder.Build(MoonHigh, London, eme, null, next: null);
        Assert.NotNull(frame);

        var window = new PassInfo
        {
            SatelliteName = "Moon",
            NoradId = MoonWindows.MoonId,
            AosUtc = MoonHigh.AddHours(-2),
            LosUtc = MoonHigh.AddHours(4),
            MaxElevationDeg = 47.5,
            MaxElevationUtc = MoonHigh,
            Body = CelestialBodyKind.Moon
        };

        var msg = SatelliteLinkMessageBuilder.Build(
            solution!.RigContext,
            onlyWhenInRange: false,
            MoonHigh,
            frame,
            window);

        Assert.True(msg.InRange);
        Assert.Equal(MoonTracking.TargetName, msg.Satellite!.Name);
        Assert.Equal(MoonWindows.MoonId, msg.Satellite.NoradId);
        Assert.NotNull(msg.Frequencies);
        Assert.NotNull(msg.Tracking);
        Assert.True(msg.Tracking!.ElevationDeg > 0);
        Assert.NotNull(msg.Eme);
        Assert.Equal(frame!.OwnEchoShiftHz, msg.Eme!.OwnEchoShiftHz);
        Assert.Equal(frame.LibrationSpreadHz, msg.Eme.LibrationSpreadHz);
        Assert.Equal(frame.ExtraPathLossDb, msg.Eme.ExtraPathLossDb);
        Assert.Equal(frame.SkyNoise?.SkyTemperatureK, msg.Eme.SkyTemperatureK);
        Assert.Equal(frame.Polarisation?.SpatialOffsetDeg, msg.Eme.SpatialPolarisationDeg);
        Assert.Equal(frame.Polarisation?.HomeFaraday?.AngleDeg, msg.Eme.HomeFaradayDeg);
        Assert.Equal("2026-03-20T10:30:00.000Z", msg.Eme.Window!.AosUtc);
        Assert.Equal("2026-03-20T16:30:00.000Z", msg.Eme.Window.LosUtc);
        Assert.Contains("MOON", msg.Signature, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(MoonTracking.TargetName, msg.WispDde, StringComparison.Ordinal);
    }

    [Fact]
    public void Build_leo_payload_omits_eme_block()
    {
        var mode = new SatelliteTransponderMode
        {
            Type = "FM VOICE",
            DownlinkKHz = 145_850,
            UplinkKHz = 435_300,
            DownlinkMode = "FM",
            UplinkMode = "FM"
        };

        var context = new RigTrackingContext
        {
            TrackState = new SatelliteTrackState
            {
                Name = "SO-50",
                NoradId = "27607",
                Subpoint = new GeoCoordinate(0, 0, 400),
                LookAngles = new LookAngles(91.7, 1.9, 2100.5, -4.92),
                IsSunlit = true
            },
            Mode = mode,
            Corrected = DopplerFrequencyCalculator.Compute(mode, 0, 0),
            DopplerStrategy = DopplerStrategy.Full
        };

        var frame = EmeFrameBuilder.Build(MoonHigh, London, new EmeSettings(), null, next: null);
        var msg = SatelliteLinkMessageBuilder.Build(context, onlyWhenInRange: false, DateTime.UtcNow, frame);

        Assert.True(msg.InRange);
        Assert.Equal("27607", msg.Satellite!.NoradId);
        Assert.Null(msg.Eme);
    }

    [Fact]
    public void Build_moon_only_when_in_range_returns_empty_below_horizon()
    {
        var mode = new SatelliteTransponderMode
        {
            Type = "USB",
            DownlinkKHz = 432_065,
            UplinkKHz = 432_065,
            DownlinkMode = "USB",
            UplinkMode = "USB"
        };

        var context = new RigTrackingContext
        {
            TrackState = new SatelliteTrackState
            {
                Name = MoonTracking.TargetName,
                NoradId = MoonWindows.MoonId,
                Subpoint = new GeoCoordinate(0, 0, 0),
                LookAngles = new LookAngles(180, -2, 380_000, 0)
            },
            Mode = mode,
            Corrected = DopplerFrequencyCalculator.Compute(mode, 0, 0)
        };

        var msg = SatelliteLinkMessageBuilder.Build(context, onlyWhenInRange: true, DateTime.UtcNow);

        Assert.False(msg.InRange);
        Assert.Null(msg.Eme);
        Assert.Equal("** NO SATELLITE **", msg.WispDde);
    }
}
