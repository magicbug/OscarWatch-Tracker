using System.Text.Json;
using OscarWatch.Core.Eme;
using OscarWatch.Core.Models;
using OscarWatch.Core.Services;
using OscarWatch.ViewModels;

namespace OscarWatch.Tests;

/// <summary>
/// Track Moon: the rotator target, the radio's Doppler, and the figures that go with them (refraction, sky noise,
/// libration, the other station, polarisation). Reference times match <see cref="EmeFrameBuilderTests"/>.
/// </summary>
public sealed class EmeTrackingTests
{
    private static readonly StationPosition London = new(51.5074, -0.1278, 11);

    // Moon at azimuth 163.7, elevation 47.5 from London.
    private static readonly DateTime High = new(2026, 3, 20, 12, 30, 0, DateTimeKind.Utc);

    // Moon at elevation -0.68 from London.
    private static readonly DateTime OnTheHorizon = new(2026, 11, 16, 13, 0, 0, DateTimeKind.Utc);

    private static EmeSettings Eme(Action<EmeSettings>? configure = null)
    {
        var eme = new EmeSettings { TrackMoon = true };
        configure?.Invoke(eme);
        return eme;
    }

    // Refraction

    [Fact]
    public void Refraction_lifts_the_horizon_by_about_half_a_degree()
    {
        var lift = AtmosphericRefraction.CorrectionDeg(0.0);
        Assert.InRange(lift, 0.40, 0.60);
        Assert.Equal(lift, AtmosphericRefraction.ApparentElevationDeg(0.0), 1e-9);
    }

    [Fact]
    public void Refraction_is_almost_nothing_high_in_the_sky()
    {
        Assert.InRange(AtmosphericRefraction.CorrectionDeg(45.0), 0.0, 0.03);
        Assert.InRange(AtmosphericRefraction.CorrectionDeg(90.0), 0.0, 0.005);
    }

    [Fact]
    public void Refraction_always_raises_the_apparent_elevation_and_never_gives_nonsense()
    {
        foreach (var elevation in new[] { -1.0, 0.0, 1.0, 5.0, 10.0, 30.0, 60.0, 90.0 })
        {
            var apparent = AtmosphericRefraction.ApparentElevationDeg(elevation);
            Assert.True(double.IsFinite(apparent));
            Assert.True(apparent >= elevation);
        }
        Assert.False(double.IsFinite(AtmosphericRefraction.ApparentElevationDeg(double.NaN)));
    }

    // Sky noise

    [Fact]
    public void The_galactic_centre_converts_to_longitude_and_latitude_near_zero()
    {
        var (l, b) = GalacticSkyNoise.ToGalactic(17.7603, -28.9362);
        var longitude = l > 180 ? l - 360 : l;
        Assert.InRange(longitude, -1.0, 1.0);
        Assert.InRange(b, -1.0, 1.0);
    }

    [Fact]
    public void The_north_galactic_pole_converts_to_latitude_ninety()
    {
        var (_, b) = GalacticSkyNoise.ToGalactic(12.8573, 27.1283);
        Assert.InRange(b, 89.5, 90.0);
    }

    [Fact]
    public void The_galactic_plane_is_much_noisier_than_the_pole_at_two_metres_and_the_gap_closes_at_23_centimetres()
    {
        var centre = GalacticSkyNoise.FromEquatorial(17.7603, -28.9362, 144.0)!;
        var pole = GalacticSkyNoise.FromEquatorial(12.8573, 27.1283, 144.0)!;
        Assert.True(centre.ExtraNoiseDb > pole.ExtraNoiseDb + 3.0, $"{centre.ExtraNoiseDb} against {pole.ExtraNoiseDb}");
        Assert.True(centre.SkyTemperatureK > pole.SkyTemperatureK);

        var centre23 = GalacticSkyNoise.FromEquatorial(17.7603, -28.9362, 1296.0)!;
        var pole23 = GalacticSkyNoise.FromEquatorial(12.8573, 27.1283, 1296.0)!;
        Assert.True(centre23.ExtraNoiseDb - pole23.ExtraNoiseDb < centre.ExtraNoiseDb - pole.ExtraNoiseDb);
    }

    [Fact]
    public void Sky_noise_never_falls_below_the_cold_sky()
    {
        foreach (var f in new[] { 50.0, 144.0, 432.0, 1296.0, 10368.0 })
        {
            var noise = GalacticSkyNoise.FromEquatorial(12.8573, 27.1283, f)!;
            Assert.True(noise.SkyTemperatureK >= GalacticSkyNoise.CosmicMicrowaveBackgroundK);
            Assert.True(noise.ExtraNoiseDb >= -1e-9);
            Assert.Equal(GalacticSkyNoise.ColdSkyTemperatureK(f), noise.ColdSkyTemperatureK, 1e-9);
        }
    }

    // Libration

    [Fact]
    public void The_libration_spread_grows_with_frequency_and_is_a_few_hertz_at_two_metres()
    {
        var omega = MoonLibration.AngularRateRadPerS(High, London)!.Value;
        Assert.True(omega > 0);
        var at144 = EmeLinkMath.LibrationSpreadHz(144e6, omega);
        var at1296 = EmeLinkMath.LibrationSpreadHz(1296e6, omega);
        Assert.InRange(at144, 0.05, 5.0);
        Assert.Equal(9.0, at1296 / at144, 1e-9);
    }

    // The other station

    [Theory]
    [InlineData("IO91", true)]
    [InlineData("io91wm", true)]
    [InlineData("JO01AB23", true)]
    [InlineData(" JN58td ", true)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData("IO9", false)]
    [InlineData("IO91W", false)]
    [InlineData("ZZ99", false)]
    [InlineData("IO91ZZ", false)]
    [InlineData("1O91", false)]
    public void A_locator_is_four_six_or_eight_characters(string text, bool valid)
    {
        Assert.Equal(valid, EmeDxStation.IsValidLocator(text));
        Assert.Equal(valid, EmeDxStation.TryParse(text) is not null);
    }

    [Fact]
    public void A_locator_is_stored_in_upper_case_at_the_centre_of_its_square()
    {
        var dx = EmeDxStation.TryParse(" io91wm ")!;
        Assert.Equal("IO91WM", dx.Locator);
        Assert.Equal(51.5, dx.Position.LatitudeDeg, 0.1);
        Assert.Equal(-0.1, dx.Position.LongitudeDeg, 0.2);
    }

    [Fact]
    public void Two_stations_that_see_the_moon_from_the_same_place_have_no_polarisation_offset()
    {
        var moon = MoonEphemeris.At(High, London.LatitudeDeg, London.LongitudeDeg, London.HeightMetres)!;
        Assert.Equal(0.0, PolarisationGeometry.SpatialOffsetDeg(moon, London.LatitudeDeg, moon, London.LatitudeDeg), 1e-9);
    }

    [Fact]
    public void Opposite_hour_angles_at_latitude_45_and_declination_0_are_70_degrees_apart()
    {
        var east = PolarisationGeometry.ParallacticAngleDeg(45.0, -45.0, 0.0);
        var west = PolarisationGeometry.ParallacticAngleDeg(45.0, 45.0, 0.0);
        Assert.Equal(70.53, Math.Abs(PolarisationGeometry.WrapLinear(west - east)), 0.01);
    }

    [Theory]
    [InlineData(0.0, 0.0)]
    [InlineData(90.0, 90.0)]
    [InlineData(45.0, 45.0)]
    [InlineData(-90.0, 90.0)]
    [InlineData(180.0, 0.0)]
    [InlineData(100.0, -80.0)]
    [InlineData(-100.0, 80.0)]
    public void A_linear_polarisation_angle_wraps_to_a_half_turn(double deg, double expected)
    {
        var wrapped = PolarisationGeometry.WrapLinear(deg);
        Assert.InRange(wrapped, -90.0, 90.0);
        Assert.Equal(expected, wrapped, 1e-9);
    }

    // The frame

    [Fact]
    public void A_frame_carries_apparent_elevation_sky_noise_and_libration()
    {
        var f = EmeFrameBuilder.Build(High, London, new EmeSettings(), null, null)!;
        Assert.True(f.ApparentElevationDeg > f.Sample.ElevationDeg);
        Assert.InRange(f.ApparentElevationDeg - f.Sample.ElevationDeg, 0.0, 0.1);
        Assert.NotNull(f.SkyNoise);
        Assert.True(f.LibrationSpreadHz > 0);
        Assert.Null(f.Dx);
    }

    [Fact]
    public void A_frame_with_no_usable_frequency_has_no_frequency_figures()
    {
        var f = EmeFrameBuilder.Build(High, London, new EmeSettings(), null, null, frequencyIsUsable: false)!;
        Assert.Null(f.LibrationSpreadHz);
        Assert.Null(f.Dx);
        Assert.True(double.IsFinite(f.ApparentElevationDeg));
    }

    [Fact]
    public void A_frame_with_a_dx_station_adds_the_mutual_doppler_and_the_polarisation_offset()
    {
        var dx = EmeDxStation.TryParse("JO01")!;
        var f = EmeFrameBuilder.Build(High, London, new EmeSettings(), null, null, dx: dx)!;
        var frame = f.Dx!;
        Assert.Equal("JO01", frame.Locator);
        Assert.True(frame.IsUp);
        Assert.True(double.IsFinite(frame.MutualShiftHz!.Value));
        Assert.InRange(frame.SpatialOffsetDeg!.Value, -10.0, 10.0);

        var homeRate = f.Sample.RangeRateKmPerS;
        var expected = EmeLinkMath.DxShiftHz(144e6, homeRate, frame.Sample.RangeRateKmPerS);
        Assert.Equal(expected, frame.MutualShiftHz.Value, 1e-6);
    }

    [Fact]
    public void A_dx_station_below_the_horizon_has_no_polarisation_offset()
    {
        // Sydney, with the Moon over London.
        var dx = EmeDxStation.TryParse("QF56")!;
        var frame = EmeFrameBuilder.Build(High, London, new EmeSettings(), null, null, dx: dx)!.Dx!;
        Assert.False(frame.IsUp);
        Assert.Null(frame.SpatialOffsetDeg);
    }

    [Fact]
    public void The_dx_next_event_is_passed_through_and_the_pending_flag_is_kept()
    {
        var dx = EmeDxStation.TryParse("JO01")!;
        var next = new MoonNextEvent(true, High.AddHours(5));
        var f = EmeFrameBuilder.Build(High, London, new EmeSettings(), null, null, isNextEventPending: true, dx: dx, dxNext: next)!;
        Assert.Equal(next, f.Dx!.Next);
        Assert.True(f.Dx.IsNextEventPending);
    }

    // Track Moon: the rotator

    [Fact]
    public void Track_moon_gives_the_rotator_the_moon_with_the_elevation_after_refraction()
    {
        var solution = MoonTracking.Build(High, London, Eme(), null)!;
        var target = solution.RotatorTarget;
        Assert.Equal(MoonTracking.TargetId, target.NoradId);
        Assert.Equal("Moon", target.Name);
        Assert.Equal(solution.Sample.AzimuthDeg, target.LookAngles!.AzimuthDeg, 1e-9);
        Assert.Equal(AtmosphericRefraction.ApparentElevationDeg(solution.Sample.ElevationDeg), target.LookAngles.ElevationDeg, 1e-9);
        Assert.True(target.LookAngles.ElevationDeg > solution.Sample.ElevationDeg);
        Assert.Equal(solution.Sample.DistanceKm, target.LookAngles.RangeKm, 1e-9);
    }

    [Fact]
    public void Track_moon_looks_two_seconds_ahead_for_the_direction_of_travel()
    {
        var solution = MoonTracking.Build(High, London, Eme(), null)!;
        var ahead = MoonEphemeris.At(High.AddSeconds(MoonTracking.AheadSeconds), London.LatitudeDeg, London.LongitudeDeg, London.HeightMetres)!;
        Assert.Equal(ahead.AzimuthDeg, solution.RotatorTarget.AheadAzimuthDeg!.Value, 1e-9);
        Assert.NotEqual(solution.Sample.AzimuthDeg, solution.RotatorTarget.AheadAzimuthDeg!.Value);
    }

    [Fact]
    public void Track_moon_holds_when_the_moon_is_below_the_elevation_limit()
    {
        Assert.Null(MoonTracking.Build(OnTheHorizon, London, Eme(), null));
        Assert.NotNull(MoonTracking.Build(OnTheHorizon, London, Eme(e => e.ElevationLimitDeg = -2.0), null));
    }

    [Fact]
    public void Track_moon_holds_when_the_moon_is_above_the_maximum_elevation()
    {
        Assert.Null(MoonTracking.Build(High, London, Eme(e => e.MaximumElevationDeg = 40.0), null));
        Assert.NotNull(MoonTracking.Build(High, London, Eme(e => e.MaximumElevationDeg = 60.0), null));
    }

    [Fact]
    public void Track_moon_holds_when_the_horizon_mask_hides_the_moon()
    {
        var mask = new HorizonMask();
        for (var az = 0; az < 360; az += 10)
            mask.Points.Add(new HorizonMaskPoint(az, 60.0));
        Assert.Null(MoonTracking.Build(High, London, Eme(e => e.UseHorizonMask = true), mask));
        Assert.NotNull(MoonTracking.Build(High, London, Eme(e => e.UseHorizonMask = false), mask));
    }

    // Track Moon: the radio

    [Fact]
    public void Track_moon_tunes_the_radio_to_the_eme_frequency_in_the_selected_mode_with_fixed_range_rates()
    {
        var eme = Eme(e =>
        {
            e.SelectedBandId = "432";
            e.FrequencyMHzByBand["432"] = 432.065;
            e.RadioMode = "CW";
        });
        var context = MoonTracking.Build(High, London, eme, null)!.RigContext;
        Assert.NotNull(context.FixedRangeRates);
        Assert.Equal(432_065.0, context.Mode.DownlinkKHz);
        Assert.Equal(432_065.0, context.Mode.UplinkKHz);
        Assert.Equal("CW", context.Mode.DownlinkMode);
        Assert.Equal("CW", context.Mode.UplinkMode);
        Assert.Equal(MoonTracking.TargetId, context.TrackState.NoradId);
    }

    [Fact]
    public void Track_moon_data_mode_is_sent_as_data_usb()
    {
        var eme = Eme(e => e.RadioMode = "DATA-USB");
        var context = MoonTracking.Build(High, London, eme, null)!.RigContext;
        Assert.Equal("DATA-USB", context.Mode.DownlinkMode);
        Assert.Equal("DATA-USB", context.Mode.UplinkMode);
        Assert.Equal("DATA-USB", context.EffectiveDownlinkMode);
        Assert.Equal("USB", EmeSettings.DopplerModeFor(context.Mode.DownlinkMode));
    }

    [Fact]
    public void Own_echo_raises_the_transmit_dial_and_lowers_the_receive_dial_by_the_same_amount()
    {
        var solution = MoonTracking.Build(High, London, Eme(), null)!;
        var corrected = solution.RigContext.Corrected;
        var rates = solution.RigContext.FixedRangeRates!.Value;
        Assert.Equal(rates.RxRangeRateKmPerSec, rates.TxRangeRateKmPerSec, 1e-12);
        Assert.Equal(solution.Sample.RangeRateKmPerS, rates.RxRangeRateKmPerSec, 1e-12);

        var nominalKHz = 144_000.0;
        var transmitShift = corrected.RadioTransmitKHz - nominalKHz;
        var receiveShift = corrected.RadioReceiveKHz - nominalKHz;
        Assert.Equal(-transmitShift, receiveShift, 1e-9);

        // The echo comes back on the receive dial, so the two differ by the own-echo shift.
        var echoHz = EmeLinkMath.OwnEchoShiftHz(144e6, solution.Sample.RangeRateKmPerS);
        Assert.Equal(echoHz, (corrected.RadioReceiveKHz - corrected.RadioTransmitKHz) * 1000.0, 1e-3);
    }

    [Fact]
    public void A_dx_station_changes_only_the_receive_leg()
    {
        var own = MoonTracking.Build(High, London, Eme(), null)!.RigContext;
        var dx = MoonTracking.Build(High, London, Eme(e => e.DxLocator = "JO01"), null)!.RigContext;
        Assert.Equal(own.Corrected.RadioTransmitKHz, dx.Corrected.RadioTransmitKHz, 1e-9);
        Assert.NotEqual(own.Corrected.RadioReceiveKHz, dx.Corrected.RadioReceiveKHz);
        Assert.NotEqual(dx.FixedRangeRates!.Value.RxRangeRateKmPerSec, dx.FixedRangeRates.Value.TxRangeRateKmPerSec);
    }

    [Fact]
    public void Range_rates_for_own_echo_use_this_station_for_both_legs()
    {
        var rates = MoonTracking.RangeRates(0.25, null);
        Assert.Equal(0.25, rates.RxRangeRateKmPerSec);
        Assert.Equal(0.25, rates.TxRangeRateKmPerSec);
        Assert.Equal(0.0, rates.LeadBlend);
    }

    [Fact]
    public void Range_rates_for_a_dx_station_sum_both_stations_on_receive_and_use_this_station_on_transmit()
    {
        var rates = MoonTracking.RangeRates(0.25, -0.1);
        Assert.Equal(0.15, rates.RxRangeRateKmPerSec, 1e-12);
        Assert.Equal(0.25, rates.TxRangeRateKmPerSec, 1e-12);
    }

    [Fact]
    public void The_lead_moves_the_doppler_to_a_slightly_later_time()
    {
        var now = MoonTracking.Build(High, London, Eme(), null)!.RigContext.FixedRangeRates!.Value;
        var later = MoonTracking.Build(High, London, Eme(), null, leadSeconds: 600.0)!.RigContext.FixedRangeRates!.Value;
        Assert.NotEqual(now.RxRangeRateKmPerSec, later.RxRangeRateKmPerSec);
        var expected = MoonEphemeris.At(High.AddSeconds(600), London.LatitudeDeg, London.LongitudeDeg, London.HeightMetres)!.RangeRateKmPerS;
        Assert.Equal(expected, later.RxRangeRateKmPerSec, 1e-9);
    }

    // Settings

    [Fact]
    public void Track_moon_is_off_by_default()
    {
        Assert.False(new EmeSettings().TrackMoon);
        Assert.Equal("", new EmeSettings().DxLocator);
        Assert.Equal("USB", new EmeSettings().RadioMode);
    }

    [Fact]
    public void The_new_settings_survive_a_round_trip_and_are_tidied()
    {
        var eme = new EmeSettings { TrackMoon = true, DxLocator = " jo01ab ", RadioMode = "data-usb" };
        var copy = JsonSerializer.Deserialize<EmeSettings>(JsonSerializer.Serialize(eme))!;
        copy.Normalise();
        Assert.True(copy.TrackMoon);
        Assert.Equal("JO01AB", copy.DxLocator);
        Assert.Equal("DATA-USB", copy.RadioMode);
    }

    [Fact]
    public void A_bad_locator_or_mode_in_a_settings_file_falls_back_and_never_throws()
    {
        var eme = new EmeSettings { DxLocator = "not a locator", RadioMode = "FM" };
        eme.Normalise();
        Assert.Equal("", eme.DxLocator);
        Assert.Equal("USB", eme.RadioMode);

        var empty = JsonSerializer.Deserialize<EmeSettings>("{}")!;
        empty.Normalise();
        Assert.False(empty.TrackMoon);
    }
}
