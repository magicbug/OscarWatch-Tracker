using OscarWatch.Core.Models;
using OscarWatch.Rotator;

namespace OscarWatch.Tests;

public sealed class RotatorEndStopTests
{
    [Fact]
    public void South_stop_holds_177_to_190_and_resumes_with_an_unrotated_compass_command()
    {
        var driver = Reporting(177);
        using var controller = new RotatorController(_ => driver);
        var settings = Settings();

        controller.UpdateSynchronously(settings, Target(190));
        Assert.Equal(177, controller.GetPositionStatus().AzimuthDeg);
        AssertHeld(controller, driver, expectedCalls: 0);

        controller.UpdateSynchronously(settings, Target(175));
        Assert.False(controller.GetPositionStatus().IsEndStopHeld);
        Assert.Equal(175, controller.GetPositionStatus().CompassAzimuthDeg);
        Assert.Equal(175, driver.LastAzimuthDeg);
    }

    [Theory]
    [InlineData(350, 10)]
    [InlineData(10, 350)]
    public void South_stop_allows_a_short_slew_through_north(int reported, int target)
    {
        var driver = Reporting(reported);
        using var controller = new RotatorController(_ => driver);

        controller.UpdateSynchronously(Settings(), Target(target));

        Assert.False(controller.GetPositionStatus().IsEndStopHeld);
        Assert.Equal((double)target, driver.LastAzimuthDeg);
    }

    [Theory]
    [InlineData(177, 181)]
    [InlineData(183, 179)]
    public void Reaching_the_stop_does_not_allow_a_second_step_across_it(int approach, int beyond)
    {
        var driver = Reporting(approach);
        using var controller = new RotatorController(_ => driver);
        var settings = Settings();

        controller.UpdateSynchronously(settings, Target(180));
        Assert.Equal(180, driver.LastAzimuthDeg);
        driver.ForcedAzimuth = 180;
        controller.UpdateSynchronously(settings, Target(180));
        var callsAtStop = driver.SetPositionCallCount;

        controller.UpdateSynchronously(settings, Target(beyond));
        AssertHeld(controller, driver, callsAtStop);

        controller.UpdateSynchronously(settings, Target(approach));
        Assert.False(controller.GetPositionStatus().IsEndStopHeld);
        Assert.Equal((double)approach, driver.LastAzimuthDeg);
    }

    [Fact]
    public void Encoder_jitter_across_south_cannot_release_an_end_stop_hold()
    {
        var az = new RecordingRotatorSerialTransport { NextReadLine = "177.0;" };
        var el = new RecordingRotatorSerialTransport { NextReadLine = "20.0;" };
        using var controller = new RotatorController(_ => new GreenHeronRt21Rotator(az, el));
        var settings = Settings();

        controller.UpdateSynchronously(settings, Target(177));
        controller.UpdateSynchronously(settings, Target(180));
        foreach (var reply in new[] { "179.5;", "180.0;", "180.5;" })
        {
            az.NextReadLine = reply;
            controller.UpdateSynchronously(settings, Target(190));
            Assert.True(controller.GetPositionStatus().IsEndStopHeld);
        }

        Assert.Equal(new[] { "AP1177.0\r;", "AP1180.0\r;" }, az.Written.Where(w => w.StartsWith("AP1")));
    }

    [Fact]
    public void A_missing_poll_after_arrival_does_not_restart_a_custom_stop_park()
    {
        var driver = Reporting(170);
        using var controller = new RotatorController(_ => driver);
        var settings = Settings();
        settings.ParkAfterPass = true;
        settings.ParkAzimuthDeg = 170;
        settings.ParkElevationDeg = 20;

        controller.UpdateSynchronously(settings, null);
        driver.ForcedAzimuth = null;
        controller.UpdateSynchronously(settings, null);
        driver.ForcedAzimuth = 170;
        controller.UpdateSynchronously(settings, null);

        Assert.True(controller.GetPositionStatus().IsParked);
        Assert.False(controller.GetPositionStatus().IsEndStopHeld);
        Assert.Equal(1, driver.SetPositionCallCount);
    }

    [Fact]
    public void Custom_stop_checks_the_calibrated_bearing_before_sending_it_to_the_driver()
    {
        var driver = Reporting(118);
        using var controller = new RotatorController(_ => driver);
        var settings = Settings(stop: 120);
        settings.AzimuthOffsetDeg = 10;

        controller.UpdateSynchronously(settings, Target(115)); // 125 crosses 120.
        AssertHeld(controller, driver, expectedCalls: 0);

        controller.UpdateSynchronously(settings, Target(107.5));
        Assert.False(controller.GetPositionStatus().IsEndStopHeld);
        Assert.Equal(117.5, driver.LastAzimuthDeg);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(90)]
    public void Custom_stop_needs_a_known_side_at_startup_and_fresh_azimuth_after_feedback_loss(int? initial)
    {
        var driver = Reporting(initial);
        using var controller = new RotatorController(_ => driver);
        var settings = Settings(stop: 90);

        controller.UpdateSynchronously(settings, Target(80));
        AssertHeld(controller, driver, expectedCalls: 0);

        driver.ForcedAzimuth = 80;
        controller.UpdateSynchronously(settings, Target(80));
        Assert.False(controller.GetPositionStatus().IsEndStopHeld);
        Assert.Equal(80, driver.LastAzimuthDeg);

        // Even though 85 looks safe from the last command and reading, neither is a fresh azimuth.
        driver.ForcedAzimuth = null;
        controller.UpdateSynchronously(settings, Target(85));
        AssertHeld(controller, driver, expectedCalls: 1);
        driver.ForcedAzimuth = 100;
        controller.UpdateSynchronously(settings, Target(85));
        AssertHeld(controller, driver, expectedCalls: 1);

        driver.ForcedAzimuth = 85;
        controller.UpdateSynchronously(settings, Target(85));
        Assert.False(controller.GetPositionStatus().IsEndStopHeld);
        Assert.Equal(85, driver.LastAzimuthDeg);
    }

    [Fact]
    public void Standby_manual_move_obeys_the_stop()
    {
        var driver = Reporting(177);
        using var controller = new RotatorController(_ => driver);
        var settings = Settings();
        controller.SetStandby(true, settings);

        controller.MoveTo(190, 20, settings);
        controller.UpdateSynchronously(settings, null);
        AssertHeld(controller, driver, expectedCalls: 0);

        controller.MoveTo(177, 20, settings);
        controller.UpdateSynchronously(settings, null);
        Assert.False(controller.GetPositionStatus().IsEndStopHeld);
        Assert.Equal(177, driver.LastAzimuthDeg);
    }

    [Fact]
    public void Stop_cancels_a_standby_park_waiting_for_a_safe_route()
    {
        var driver = Reporting(177);
        using var controller = new RotatorController(_ => driver);
        var settings = Settings();
        settings.ParkAfterPass = true;
        settings.ParkAzimuthDeg = 190;
        controller.SetStandby(true, settings);
        controller.UpdateSynchronously(settings, null);
        AssertHeld(controller, driver, expectedCalls: 0);

        controller.Stop(settings);
        controller.UpdateSynchronously(settings, null);
        driver.ForcedAzimuth = 185;
        controller.UpdateSynchronously(settings, null);
        Assert.False(controller.GetPositionStatus().IsEndStopHeld);
        Assert.Equal(0, driver.SetPositionCallCount);
        Assert.Equal(1, driver.StopCallCount);

        controller.Park(settings);
        controller.UpdateSynchronously(settings, null);
        Assert.Equal(190, driver.LastAzimuthDeg);
    }

    [Fact]
    public void Manual_park_checks_the_current_bearing_even_when_automatic_parking_is_off()
    {
        var driver = Reporting(190);
        using var controller = new RotatorController(_ => driver);
        var settings = Settings();
        settings.ParkAzimuthDeg = 190;
        controller.UpdateSynchronously(settings, null);

        driver.ForcedAzimuth = 177;
        controller.Park(settings);
        controller.UpdateSynchronously(settings, null);
        AssertHeld(controller, driver, expectedCalls: 0);
        Assert.False(controller.GetPositionStatus().IsParked);

        driver.ForcedAzimuth = 190;
        controller.Park(settings);
        controller.UpdateSynchronously(settings, null);
        Assert.False(controller.GetPositionStatus().IsEndStopHeld);
        Assert.True(controller.GetPositionStatus().IsParked);
        Assert.Equal(190, driver.LastAzimuthDeg);
    }

    [Fact]
    public void Manual_arrival_retry_rechecks_the_route_from_the_reported_side()
    {
        var driver = Reporting(190);
        using var controller = new RotatorController(_ => driver);
        var settings = Settings();
        controller.SetStandby(true, settings);
        controller.MoveTo(190, 20, settings);
        controller.UpdateSynchronously(settings, null);
        Assert.Equal(190, driver.LastAzimuthDeg);

        // Two identical polls distinguish a stopped rotator from one still slewing.
        driver.ForcedAzimuth = 177;
        controller.UpdateSynchronously(settings, null);
        controller.UpdateSynchronously(settings, null);
        AssertHeld(controller, driver, expectedCalls: 1);

        driver.ForcedAzimuth = 185;
        controller.UpdateSynchronously(settings, null);
        controller.UpdateSynchronously(settings, null);
        Assert.False(controller.GetPositionStatus().IsEndStopHeld);
        Assert.True(driver.SetPositionCallCount > 1);
        Assert.Equal(190, driver.LastAzimuthDeg);
    }

    [Fact]
    public void Automatic_park_is_not_sent_or_marked_parked_until_the_route_is_safe()
    {
        var driver = Reporting(177);
        using var controller = new RotatorController(_ => driver);
        var settings = Settings();
        settings.ParkAfterPass = true;
        settings.ParkAzimuthDeg = 190;
        controller.UpdateSynchronously(settings, Target(177));
        Assert.Equal(177, driver.LastAzimuthDeg);

        var belowHorizon = Target(177, elevation: -5);
        for (var i = 0; i < RotatorController.ParkAfterPassConfirmTicks; i++)
            controller.UpdateSynchronously(settings, belowHorizon);
        AssertHeld(controller, driver, expectedCalls: 1);
        Assert.False(controller.GetPositionStatus().IsParked);

        driver.ForcedAzimuth = 190;
        controller.UpdateSynchronously(settings, belowHorizon);
        Assert.False(controller.GetPositionStatus().IsEndStopHeld);
        Assert.True(controller.GetPositionStatus().IsParked);
        Assert.Equal(190, driver.LastAzimuthDeg);
    }

    [Fact]
    public void Custom_450_uses_neither_an_extended_target_nor_a_park_unwind_waypoint()
    {
        // A 360 reading triggers overlap planning on north-stop 450 hardware.
        var driver = Reporting(360);
        var settings = Settings(stop: 120);
        settings.AzimuthRange = RotatorAzimuthRange.Deg450;
        settings.SmartAzimuth450 = true;
        settings.ParkAfterPass = true;
        settings.ParkAzimuthDeg = 0;
        using (var controller = new RotatorController(_ => driver))
        {
            controller.UpdateSynchronously(settings, Target(10));
            Assert.Equal(10, driver.LastAzimuthDeg);

            var belowHorizon = Target(10, elevation: -5);
            for (var i = 0; i < RotatorController.ParkAfterPassConfirmTicks; i++)
                controller.UpdateSynchronously(settings, belowHorizon);
            Assert.True(controller.GetPositionStatus().IsParked);
            Assert.Equal(0, driver.LastAzimuthDeg);
        }

        Assert.All(driver.AzimuthHistory, az => Assert.True(az is 10 or 0, $"Unexpected driver bearing: {az}"));
    }

    [Fact]
    public void Flipped_tracking_checks_the_mirrored_command_not_the_sky_bearing()
    {
        var driver = Reporting(177);
        using var controller = new RotatorController(_ => driver);
        var settings = Settings();
        settings.KeyholeAvoidanceEnabled = true;
        controller.UpdateSynchronously(settings, Target(10, elevation: -5));
        controller.SetKeyholePlanForTests(new KeyholePlan(
            KeyholeStrategy.FlippedStart, null, null, TimeSpan.Zero, TimeSpan.Zero));

        controller.UpdateSynchronously(settings, Target(10, elevation: 85)); // Flips to 190.
        Assert.False(controller.GetPositionStatus().IsKeyholeAvoidanceActive);
        AssertHeld(controller, driver, expectedCalls: 0);

        controller.UpdateSynchronously(settings, Target(357, elevation: 85)); // Flips to 177.
        Assert.False(controller.GetPositionStatus().IsEndStopHeld);
        Assert.True(controller.GetPositionStatus().IsKeyholeAvoidanceActive);
        Assert.Equal(177, driver.LastAzimuthDeg);
        Assert.Equal(95, driver.LastElevationDeg);
    }

    [Fact]
    public void AntRunner_does_not_apply_the_compass_end_stop_guard()
    {
        var driver = Reporting(177);
        using var controller = new RotatorController(_ => driver);
        var settings = Settings();
        settings.Type = RotatorType.AntRunner;

        controller.UpdateSynchronously(settings, Target(190));

        Assert.False(controller.GetPositionStatus().IsEndStopHeld);
        Assert.Equal(190, driver.LastAzimuthDeg);
    }

    [Theory]
    [InlineData(10, 350)]
    [InlineData(350, 10)]
    public void North_stop_with_360_range_allows_a_compass_slew_across_north(int reported, int target)
    {
        // G-5500-class stations left on 360° must not freeze west of north (#345).
        var driver = Reporting(reported);
        using var controller = new RotatorController(_ => driver);
        var settings = Settings(stop: 0);
        settings.Type = RotatorType.YaesuGs232;
        settings.Port = "COM3";
        settings.ElevationPort = "";
        settings.SmartAzimuth450 = true;

        controller.UpdateSynchronously(settings, Target(target));

        Assert.False(controller.GetPositionStatus().IsEndStopHeld);
        Assert.Equal((double)target, driver.LastAzimuthDeg);
    }

    [Fact]
    public void Reversal_swings_the_long_way_round_and_picks_the_pass_up_again()
    {
        // AO-7 (#344): held at 181° against a 185° stop while the satellite carries on past it.
        var driver = Reporting(181);
        var now = ReversalStart;
        using var controller = ReversingController(driver, () => now);
        var settings = ReversalSettings();

        controller.UpdateSynchronously(settings, Target(186));
        var status = controller.GetPositionStatus();
        Assert.True(status.IsEndStopReversing);
        Assert.False(status.IsEndStopHeld);
        Assert.Equal(71.2, driver.LastAzimuthDeg);
        Assert.Equal(20, driver.LastElevationDeg);

        now = now.AddSeconds(10);
        driver.ForcedAzimuth = 120;
        controller.UpdateSynchronously(settings, Target(189));
        Assert.Equal(1, driver.SetPositionCallCount);

        foreach (var (reached, next) in new[] { (71, 321.3), (321, 211.5) })
        {
            now = now.AddSeconds(25);
            driver.ForcedAzimuth = reached;
            controller.UpdateSynchronously(settings, Target(200));
            Assert.True(controller.GetPositionStatus().IsEndStopReversing);
            Assert.Equal(next, driver.LastAzimuthDeg);
        }

        now = now.AddSeconds(25);
        driver.ForcedAzimuth = 211;
        controller.UpdateSynchronously(settings, Target(205));
        status = controller.GetPositionStatus();
        Assert.False(status.IsEndStopReversing);
        Assert.False(status.IsEndStopHeld);
        Assert.Equal(new[] { 71.2, 321.3, 211.5, 205 }, driver.AzimuthHistory);
    }

    [Fact]
    public void Reversal_is_off_unless_enabled()
    {
        var driver = Reporting(181);
        using var controller = ReversingController(driver, () => ReversalStart);
        var settings = ReversalSettings();
        settings.ReverseAtAzimuthEndStop = false;

        controller.UpdateSynchronously(settings, Target(186));

        AssertHeld(controller, driver, expectedCalls: 0);
        Assert.False(controller.GetPositionStatus().IsEndStopReversing);
    }

    [Fact]
    public void Reversal_holds_when_the_pass_ends_before_the_antenna_could_get_round()
    {
        var driver = Reporting(181);
        using var controller = ReversingController(driver, () => ReversalStart, passSeconds: 60);
        var settings = ReversalSettings();

        controller.UpdateSynchronously(settings, Target(186));
        controller.UpdateSynchronously(settings, Target(186));

        AssertHeld(controller, driver, expectedCalls: 0);
        Assert.False(controller.GetPositionStatus().IsEndStopReversing);
    }

    [Fact]
    public void Stop_cancels_a_reversal()
    {
        var driver = Reporting(181);
        using var controller = ReversingController(driver, () => ReversalStart);
        var settings = ReversalSettings();
        controller.UpdateSynchronously(settings, Target(186));
        Assert.True(controller.GetPositionStatus().IsEndStopReversing);

        controller.Stop(settings);
        driver.ForcedAzimuth = 71;
        controller.UpdateSynchronously(settings, Target(190));

        Assert.False(controller.GetPositionStatus().IsEndStopReversing);
        Assert.Equal(1, driver.StopCallCount);
        Assert.Equal(1, driver.SetPositionCallCount);
    }

    [Fact]
    public void A_stalled_leg_abandons_the_reversal_and_holds_for_the_rest_of_the_pass()
    {
        var driver = Reporting(181);
        var now = ReversalStart;
        using var controller = ReversingController(driver, () => now);
        var settings = ReversalSettings();
        controller.UpdateSynchronously(settings, Target(186));
        Assert.True(controller.GetPositionStatus().IsEndStopReversing);

        // 109.8° at 5°/s is allowed twice the expected 29 s plus 5 s.
        now = now.AddSeconds(70);
        controller.UpdateSynchronously(settings, Target(187));
        AssertHeld(controller, driver, expectedCalls: 1);
        Assert.False(controller.GetPositionStatus().IsEndStopReversing);

        now = now.AddSeconds(1);
        controller.UpdateSynchronously(settings, Target(187));
        AssertHeld(controller, driver, expectedCalls: 1);
    }

    [Fact]
    public void Manual_rotate_and_park_never_reverse()
    {
        var driver = Reporting(181);
        using var controller = ReversingController(driver, () => ReversalStart);
        var settings = ReversalSettings();
        settings.ParkAzimuthDeg = 190;
        controller.SetStandby(true, settings);

        controller.MoveTo(190, 20, settings);
        controller.UpdateSynchronously(settings, Target(186));
        AssertHeld(controller, driver, expectedCalls: 0);

        controller.Park(settings);
        controller.UpdateSynchronously(settings, Target(186));
        AssertHeld(controller, driver, expectedCalls: 0);
        Assert.False(controller.GetPositionStatus().IsEndStopReversing);
    }

    [Fact]
    public void No_reversal_without_a_position_reading()
    {
        var driver = Reporting(null);
        using var controller = ReversingController(driver, () => ReversalStart);

        controller.UpdateSynchronously(ReversalSettings(), Target(186));

        AssertHeld(controller, driver, expectedCalls: 0);
        Assert.False(controller.GetPositionStatus().IsEndStopReversing);
    }

    private static readonly DateTime ReversalStart = new(2026, 12, 16, 18, 49, 33, DateTimeKind.Utc);

    private static RotatorSettings ReversalSettings()
    {
        var settings = Settings(stop: 185);
        settings.ReverseAtAzimuthEndStop = true;
        settings.SlewRateDegPerSec = 5;
        return settings;
    }

    private static RotatorController ReversingController(
        RecordingRotatorDriver driver, Func<DateTime> clock, int passSeconds = 900) =>
        new(_ => driver)
        {
            UtcNow = clock,
            ReversalProfileForTests = Enumerable.Range(0, passSeconds + 1)
                .Select(t => new PassProfilePoint(ReversalStart.AddSeconds(t), 186 + 0.3 * t, 20))
                .ToList()
        };

    private static void AssertHeld(RotatorController controller, RecordingRotatorDriver driver, int expectedCalls)
    {
        Assert.True(controller.GetPositionStatus().IsEndStopHeld);
        Assert.Equal(expectedCalls, driver.SetPositionCallCount);
    }

    private static RotatorSettings Settings(int stop = 180) => new()
    {
        Enabled = true,
        Type = RotatorType.GreenHeronRt21,
        Port = "COM3",
        ElevationPort = "COM4",
        AzimuthRange = RotatorAzimuthRange.Deg360,
        AzimuthEndStopDeg = stop,
        TrackStartElevationDeg = 5,
        ParkAfterPass = false
    };

    private static RecordingRotatorDriver Reporting(int? azimuth) => new()
    {
        ForceReportedPosition = true,
        ForcedAzimuth = azimuth,
        ForcedElevation = 20
    };

    private static SatelliteTrackState Target(double azimuth, double elevation = 20) => new()
    {
        Name = "TEST",
        NoradId = "25544",
        Subpoint = new GeoCoordinate(0, 0),
        LookAngles = new LookAngles(azimuth, elevation, 800, 0)
    };
}
