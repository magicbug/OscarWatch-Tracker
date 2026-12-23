using System.Globalization;
using OscarWatch.Core.Eme;
using OscarWatch.Core.Models;
using OscarWatch.Core.Services;
using OscarWatch.Localization;
using OscarWatch.ViewModels;

namespace OscarWatch.Tests;

public sealed class EmeViewModelTests
{
    // Moon at azimuth 163.7, elevation 47.5 from London at this time.
    private static readonly DateTime Now = new(2026, 3, 20, 12, 30, 0, DateTimeKind.Utc);

    private sealed class Harness
    {
        public FakeTracking Tracking { get; } = new();
        public TestSettingsService Settings { get; } = new();
        public MoonPanelViewModel Vm { get; }

        public Harness()
        {
            Settings.Current.GroundStation.LatitudeDeg = 51.5074;
            Settings.Current.GroundStation.LongitudeDeg = -0.1278;
            Settings.Current.GroundStation.AltitudeMetersAsl = 11;
            Settings.Current.DisplayTimesInUtc = true;
            Settings.Current.Use24HourClock = true;
            Vm = new MoonPanelViewModel(Settings, Tracking, new EchoLocalizer(), null, () => Now)
            {
                PostToUiOverride = static action => action()
            };
        }
    }

    [Fact]
    public void Starts_with_no_frame_and_builds_one_on_the_first_refresh()
    {
        var h = new Harness();
        Assert.False(h.Vm.HasFrame);
        h.Vm.Refresh();
        Assert.True(h.Vm.HasFrame);
        Assert.NotNull(h.Vm.Frame);
        Assert.Equal("", h.Vm.EmptyMessage);
        Assert.NotEmpty(h.Vm.StatusSections);
        Assert.Equal(47.5, h.Vm.Frame!.Sample.ElevationDeg, 0.1);
    }

    [Fact]
    public void The_readouts_follow_the_map_time_and_not_the_clock()
    {
        var h = new Harness();
        h.Tracking.SnapshotUtcOverride = Now.AddHours(6);
        h.Vm.Refresh();
        Assert.Equal(Now.AddHours(6), h.Vm.Frame!.TimeUtc);
        h.Tracking.SnapshotUtcOverride = null;
        h.Tracking.MapTimeOffset = TimeSpan.FromHours(3);
        h.Tracking.SnapshotUtcOverride = DateTime.MinValue; // before the first snapshot: clock plus the map offset
        h.Vm.Refresh();
        Assert.Equal(Now.AddHours(3), h.Vm.Frame!.TimeUtc);
    }

    [Fact]
    public void A_moved_station_is_used_without_a_restart()
    {
        var h = new Harness();
        h.Vm.Refresh();
        var london = h.Vm.Frame!.Sample.AzimuthDeg;
        h.Settings.Current.GroundStation.LatitudeDeg = -33.87;
        h.Settings.Current.GroundStation.LongitudeDeg = 151.21;
        h.Vm.Refresh();
        Assert.NotEqual(london, h.Vm.Frame!.Sample.AzimuthDeg);
        Assert.True(h.Vm.Frame.Sample.ElevationDeg < 0);
        Assert.False(h.Vm.IsUp);
    }

    [Fact]
    public void A_station_that_is_not_a_number_shows_the_empty_message_and_never_throws()
    {
        var h = new Harness();
        h.Vm.Refresh();
        h.Settings.Current.GroundStation.LatitudeDeg = double.NaN;
        h.Vm.Refresh();
        Assert.False(h.Vm.HasFrame);
        Assert.Null(h.Vm.Frame);
        Assert.Equal(EmeTextBuilder.KeyEmptyNoPosition, h.Vm.EmptyMessage);
        Assert.Empty(h.Vm.StatusSections);
        Assert.Equal("", h.Vm.PlainText);
        Assert.False(h.Vm.IsUp);
    }

    [Fact]
    public void A_typed_frequency_changes_the_echo_shift_and_is_remembered_for_the_band()
    {
        var h = new Harness();
        h.Vm.Refresh();
        var at144 = h.Vm.Frame!.OwnEchoShiftHz!.Value;
        h.Vm.FrequencyText = "432.065";
        Assert.Equal(432.065, h.Vm.Frame!.FrequencyMHz);
        Assert.Equal(at144 * 432.065 / 144.0, h.Vm.Frame.OwnEchoShiftHz!.Value, 1e-6);
        Assert.Equal(432.065, h.Settings.Current.Eme.FrequencyMHzFor(h.Settings.Current.Eme.SelectedBandId));
        Assert.Equal("", h.Vm.FrequencyError);
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("")]
    [InlineData("0")]
    [InlineData("-144")]
    [InlineData("29")]
    [InlineData("100001")]
    public void A_frequency_that_is_not_valid_is_reported_and_gives_no_doppler_or_loss(string text)
    {
        var h = new Harness();
        h.Vm.Refresh();
        h.Vm.FrequencyText = "144.1";
        h.Vm.FrequencyText = text;
        Assert.Equal(EmeTextBuilder.KeyFrequencyInvalid, h.Vm.FrequencyError);
        // The saved value is not overwritten by the bad entry, but nothing is worked out from it.
        Assert.Equal(144.1, h.Settings.Current.Eme.FrequencyMHzFor("144"));
        Assert.Null(h.Vm.Frame!.FrequencyMHz);
        Assert.Null(h.Vm.Frame.OwnEchoShiftHz);
        Assert.Null(h.Vm.Frame.AbsolutePathLossDb);
        Assert.DoesNotContain(h.Vm.StatusSections.SelectMany(s => s.Rows), r => r.Label == EmeTextBuilder.KeyLabelOwnEcho);
        Assert.DoesNotContain(h.Vm.StatusSections.SelectMany(s => s.Rows), r => r.Label == EmeTextBuilder.KeyLabelAbsoluteLoss);
        // The distance figure does not depend on the frequency and is still shown.
        Assert.Contains(h.Vm.StatusSections.SelectMany(s => s.Rows), r => r.Label == EmeTextBuilder.KeyLabelExtraLoss);
        // A good entry brings the figures back.
        h.Vm.FrequencyText = "144.2";
        Assert.Equal(144.2, h.Vm.Frame!.FrequencyMHz);
        Assert.NotNull(h.Vm.Frame.OwnEchoShiftHz);
    }

    [Fact]
    public void Changing_the_band_loads_that_bands_frequency_polarisation_and_beamwidth()
    {
        var h = new Harness();
        h.Settings.Current.Eme.FrequencyMHzByBand["1296"] = 1296.065;
        h.Settings.Current.Eme.BeamwidthDegByBand["1296"] = 2.4;
        h.Vm.Refresh();
        Assert.False(h.Vm.IsCircular);
        h.Vm.SelectedBand = EmeBands.Find("1296")!;
        Assert.Equal("1296", h.Settings.Current.Eme.SelectedBandId);
        Assert.Equal(1296.065, double.Parse(h.Vm.FrequencyText, CultureInfo.CurrentCulture));
        Assert.Equal(2.4, double.Parse(h.Vm.BeamwidthText, CultureInfo.CurrentCulture));
        Assert.True(h.Vm.IsCircular);
        Assert.Equal("1296", h.Vm.Frame!.BandId);
        // Back to 144: the polarisation and frequency of that band return.
        h.Vm.SelectedBand = EmeBands.Find("144")!;
        Assert.False(h.Vm.IsCircular);
        Assert.Equal("", h.Vm.BeamwidthText);
    }

    [Fact]
    public void Polarisation_and_large_digits_are_remembered()
    {
        var h = new Harness();
        h.Vm.IsCircular = true;
        h.Vm.LargeDigits = true;
        Assert.True(h.Settings.Current.Eme.IsCircular("144"));
        Assert.True(h.Settings.Current.Eme.LargeDigits);
        var again = new MoonPanelViewModel(h.Settings, h.Tracking, new EchoLocalizer(), null, () => Now);
        Assert.True(again.IsCircular);
        Assert.True(again.LargeDigits);
    }

    [Fact]
    public void A_beamwidth_is_stored_and_clearing_it_removes_it()
    {
        var h = new Harness();
        h.Vm.BeamwidthText = "12";
        Assert.Equal(12, h.Settings.Current.Eme.BeamwidthFor("144"));
        Assert.Equal(12, h.Vm.Frame!.Sky!.SunFlagAngleDeg);
        h.Vm.BeamwidthText = "";
        Assert.Null(h.Settings.Current.Eme.BeamwidthFor("144"));
        Assert.Equal(10, h.Vm.Frame!.Sky!.SunFlagAngleDeg);
    }

    [Fact]
    public void The_large_digits_show_azimuth_and_elevation_to_one_decimal_place()
    {
        var h = new Harness();
        h.Vm.Refresh();
        Assert.Equal(h.Vm.Frame!.Sample.AzimuthDeg.ToString("0.0", CultureInfo.CurrentCulture), h.Vm.LargeAzimuth);
        Assert.Equal(h.Vm.Frame.Sample.ElevationDeg.ToString("0.0", CultureInfo.CurrentCulture), h.Vm.LargeElevation);
        Assert.Equal(EmeTextBuilder.KeyShortUp, h.Vm.ShortStatus);
        h.Settings.Current.Eme.ElevationLimitDeg = 60;
        h.Vm.Refresh();
        Assert.Equal(EmeTextBuilder.KeyShortDown, h.Vm.ShortStatus);
        Assert.StartsWith(EmeTextBuilder.KeyStatusDown, h.Vm.StatusText);
    }

    [Fact]
    public async Task The_next_rise_or_set_is_found_and_changes_with_the_limit()
    {
        var h = new Harness();
        h.Vm.Refresh();
        await h.Vm.WaitForNextEventAsync();
        var set = h.Vm.Frame!.Next;
        Assert.NotNull(set);
        Assert.True(set!.IsSet);
        Assert.True(set.TimeUtc > Now);
        h.Settings.Current.Eme.ElevationLimitDeg = 60;
        h.Vm.Refresh();
        await h.Vm.WaitForNextEventAsync();
        Assert.False(h.Vm.Frame!.Next!.IsSet);
    }

    [Fact]
    public void Status_and_screen_reader_report_maximum_elevation_and_horizon_mask_restrictions()
    {
        var h = new Harness();
        h.Settings.Current.Eme.MaximumElevationDeg = 40;
        h.Vm.Refresh();
        Assert.False(h.Vm.IsUp);
        Assert.StartsWith(EmeTextBuilder.KeyStatusAboveMax, h.Vm.StatusText);
        Assert.StartsWith(EmeTextBuilder.KeyAccessibleSummaryAboveMax, h.Vm.AccessibleSummary);

        h.Settings.Current.Eme.MaximumElevationDeg = 90;
        h.Settings.Current.Eme.UseHorizonMask = true;
        h.Settings.Current.GroundStation.HorizonMask = new HorizonMask
        {
            Points = [new(0, 60), new(90, 60), new(180, 60), new(270, 60)]
        };
        h.Vm.Refresh();
        Assert.False(h.Vm.IsUp);
        Assert.StartsWith(EmeTextBuilder.KeyStatusHorizonMask, h.Vm.StatusText);
        Assert.StartsWith(EmeTextBuilder.KeyAccessibleSummaryHorizonMask, h.Vm.AccessibleSummary);
    }

    [Fact]
    public async Task Editing_horizon_mask_point_values_with_same_count_invalidates_next_event_cache()
    {
        var h = new Harness();
        var calls = 0;
        h.Vm.NextEventFinder = (rule, _, t, _) =>
        {
            Interlocked.Increment(ref calls);
            return new MoonNextEvent(true, t.AddHours(1));
        };

        h.Settings.Current.Eme.UseHorizonMask = true;
        h.Settings.Current.GroundStation.HorizonMask = new HorizonMask
        {
            Points = [new(0, 10), new(180, 10)]
        };
        h.Vm.Refresh();
        await h.Vm.WaitForNextEventAsync();
        Assert.Equal(1, calls);

        // Same point count (2), edited elevation value: must invalidate cache immediately.
        h.Settings.Current.GroundStation.HorizonMask.Points[1].ElevationDeg = 55;
        h.Vm.Refresh();
        await h.Vm.WaitForNextEventAsync();
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task Scrubbing_backward_within_cache_lifetime_invalidates_next_event_cache()
    {
        var h = new Harness();
        var calls = 0;
        h.Vm.NextEventFinder = (_, _, t, _) =>
        {
            var n = Interlocked.Increment(ref calls);
            return new MoonNextEvent(n == 1, t.AddMinutes(30));
        };

        h.Tracking.SnapshotUtcOverride = Now;
        h.Vm.Refresh();
        await h.Vm.WaitForNextEventAsync();
        Assert.Equal(1, calls);
        Assert.True(h.Vm.Frame!.Next!.IsSet);

        // Scrub backward by 2 minutes (well inside 5-minute cache lifetime): must invalidate and recompute.
        h.Tracking.SnapshotUtcOverride = Now.AddMinutes(-2);
        h.Vm.Refresh();
        await h.Vm.WaitForNextEventAsync();
        Assert.Equal(2, calls);
        Assert.False(h.Vm.Frame!.Next!.IsSet);
    }

    [Fact]
    public async Task Next_event_search_runs_off_ui_thread_and_discards_stale_results()
    {
        var h = new Harness();
        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var staleEvent = new MoonNextEvent(true, Now.AddHours(9));
        var freshEvent = new MoonNextEvent(false, Now.AddHours(2));
        var call = 0;

        h.Vm.NextEventFinder = (_, _, _, _) =>
        {
            var id = Interlocked.Increment(ref call);
            if (id == 1)
            {
                firstStarted.TrySetResult();
                releaseFirst.Task.Wait();
                return staleEvent;
            }
            return freshEvent;
        };

        // First Refresh returns immediately with the live frame even while the search is blocked,
        // and omits the Next row instead of falsely claiming no rise/set within 3 days.
        h.Vm.Refresh();
        Assert.True(h.Vm.HasFrame);
        Assert.Null(h.Vm.Frame!.Next);
        Assert.True(h.Vm.Frame.IsNextEventPending);
        Assert.DoesNotContain(h.Vm.StatusSections.SelectMany(s => s.Rows), r => r.Label == EmeTextBuilder.KeyLabelNext);
        await firstStarted.Task;

        // Change limit so a second search supersedes the blocked first search.
        h.Settings.Current.Eme.ElevationLimitDeg = 60;
        h.Vm.Refresh();
        await h.Vm.WaitForNextEventAsync();
        Assert.False(h.Vm.Frame!.IsNextEventPending);
        Assert.Equal(freshEvent, h.Vm.Frame!.Next);
        Assert.Contains(h.Vm.StatusSections.SelectMany(s => s.Rows), r => r.Label == EmeTextBuilder.KeyLabelNext);

        // Letting the stale first search finish must not overwrite the newer result.
        releaseFirst.TrySetResult();
        await Task.Delay(50);
        Assert.Equal(freshEvent, h.Vm.Frame!.Next);
    }

    [Fact]
    public async Task Completed_search_with_no_event_displays_no_rise_or_set_message()
    {
        var h = new Harness();
        h.Vm.NextEventFinder = (_, _, _, _) => null;

        h.Vm.Refresh();
        await h.Vm.WaitForNextEventAsync();

        Assert.False(h.Vm.Frame!.IsNextEventPending);
        Assert.Null(h.Vm.Frame.Next);
        var nextRow = h.Vm.StatusSections.SelectMany(s => s.Rows).Single(r => r.Label == EmeTextBuilder.KeyLabelNext);
        Assert.Equal(EmeTextBuilder.KeyNextNone, nextRow.Value);
    }

    [Fact]
    public void The_screen_reader_summary_changes_only_for_a_material_change()
    {
        var h = new Harness();
        h.Vm.Refresh();
        var first = h.Vm.AccessibleSummary;
        Assert.StartsWith(EmeTextBuilder.KeyAccessibleSummaryUp, first);
        h.Tracking.SnapshotUtcOverride = Now.AddSeconds(30);
        h.Vm.Refresh();
        Assert.Equal(first, h.Vm.AccessibleSummary);
        h.Settings.Current.Eme.ElevationLimitDeg = 60;
        h.Vm.Refresh();
        Assert.StartsWith(EmeTextBuilder.KeyAccessibleSummaryDown, h.Vm.AccessibleSummary);
    }

    [Fact]
    public void The_plain_text_has_a_header_and_a_line_for_each_fact()
    {
        var h = new Harness();
        h.Vm.Refresh();
        Assert.StartsWith(EmeTextBuilder.KeyCopyHeader, h.Vm.PlainText);
        Assert.Contains(EmeTextBuilder.KeyLabelAzimuth, h.Vm.PlainText);
        Assert.Contains(EmeTextBuilder.KeyLabelOwnEcho, h.Vm.PlainText);
    }

    [Fact]
    public void Times_follow_the_choice_of_utc_or_local_and_12_or_24_hours()
    {
        var previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo("en-GB");
        try
        {
            var h = new Harness();
            var t = new DateTime(2026, 3, 20, 15, 5, 0, DateTimeKind.Utc);
            Assert.Equal("Moon.Value.TimeUtc|20/03/2026 15:05", h.Vm.FormatTime(t));
            h.Settings.Current.Use24HourClock = false;
            Assert.Contains("3:05", h.Vm.FormatTime(t));
            Assert.Contains("PM", h.Vm.FormatTime(t).ToUpperInvariant());
            h.Settings.Current.DisplayTimesInUtc = false;
            Assert.DoesNotContain("TimeUtc", h.Vm.FormatTime(t));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public void Dates_use_the_regional_order_of_the_operating_system()
    {
        var previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo("en-US");
        try
        {
            var h = new Harness();
            h.Settings.Current.DisplayTimesInUtc = false;
            var t = new DateTime(2026, 3, 20, 15, 5, 0, DateTimeKind.Utc);
            Assert.StartsWith("3/20/2026", h.Vm.FormatTime(t), StringComparison.Ordinal);
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public void Shifting_the_working_frequency_moves_the_selected_band_setting()
    {
        var h = new Harness();
        var band = h.Vm.SelectedBand.Id;
        var before = h.Settings.Current.Eme.FrequencyMHzFor(band);

        h.Vm.ShiftWorkingFrequencyKHz(5.25);

        Assert.Equal(before + 0.00525, h.Settings.Current.Eme.FrequencyMHzFor(band), 6);
    }

    [Fact]
    public void Rig_passband_trim_moves_the_radio_readouts_with_the_dial()
    {
        var h = new Harness();
        h.Vm.Refresh();
        var baseRx = double.Parse(h.Vm.RadioReceiveText.Replace(" MHz", "", StringComparison.Ordinal), CultureInfo.InvariantCulture);
        var baseTx = double.Parse(h.Vm.RadioTransmitText.Replace(" MHz", "", StringComparison.Ordinal), CultureInfo.InvariantCulture);
        var moonRx = h.Vm.MoonReceiveText;

        h.Vm.SyncRigPassbandAdjustments(1.64, 1.64);

        var shiftedRx = double.Parse(h.Vm.RadioReceiveText.Replace(" MHz", "", StringComparison.Ordinal), CultureInfo.InvariantCulture);
        var shiftedTx = double.Parse(h.Vm.RadioTransmitText.Replace(" MHz", "", StringComparison.Ordinal), CultureInfo.InvariantCulture);
        Assert.Equal(baseRx + 0.00164, shiftedRx, 1e-6);
        Assert.Equal(baseTx + 0.00164, shiftedTx, 1e-6);
        Assert.Equal(moonRx, h.Vm.MoonReceiveText);
    }

    [Fact]
    public void Without_a_radio_or_rotator_nothing_else_is_touched()
    {
        // The Moon panel view model needs only settings, tracking snapshot time, localisation, and optional solar flux. It has no rig or rotator input.
        var ctor = typeof(MoonPanelViewModel).GetConstructors().Single().GetParameters().Select(p => p.ParameterType.Name).ToList();
        Assert.Equal(["ISettingsService", "ILiveTrackingService", "ILocalizationService", "ISolarFluxService", "Func`1"], ctor);
    }

    [Fact]
    public void A_stopped_or_disposed_model_does_not_refresh()
    {
        var h = new Harness();
        h.Vm.Dispose();
        h.Vm.Refresh();
        Assert.False(h.Vm.HasFrame);
    }

    [Fact]
    public void A_typed_dx_locator_is_saved_in_upper_case_and_adds_the_dx_section()
    {
        var h = new Harness();
        h.Vm.Refresh();
        Assert.DoesNotContain(h.Vm.StatusSections, s => s.Heading == EmeTextBuilder.KeySectionDx);

        h.Vm.DxLocatorText = "jo01";
        Assert.Equal("JO01", h.Settings.Current.Eme.DxLocator);
        Assert.Equal("", h.Vm.DxLocatorError);
        Assert.NotNull(h.Vm.Frame!.Dx);
        Assert.Contains(h.Vm.StatusSections, s => s.Heading == EmeTextBuilder.KeySectionDx);
        Assert.Contains(EmeTextBuilder.KeyLabelDxMutual, h.Vm.PlainText, StringComparison.Ordinal);
    }

    [Fact]
    public void A_bad_dx_locator_is_reported_and_leaves_the_saved_one_alone()
    {
        var h = new Harness();
        h.Vm.DxLocatorText = "JO01";
        h.Vm.DxLocatorText = "ZZ";
        Assert.Equal(EmeTextBuilder.KeyDxLocatorInvalid, h.Vm.DxLocatorError);
        Assert.Equal("JO01", h.Settings.Current.Eme.DxLocator);
        h.Vm.Refresh();
        Assert.Null(h.Vm.Frame!.Dx);

        h.Vm.DxLocatorText = "";
        Assert.Equal("", h.Vm.DxLocatorError);
        Assert.Equal("", h.Settings.Current.Eme.DxLocator);
    }

    [Fact]
    public void Track_moon_from_the_window_is_saved_and_shows_a_tracking_row()
    {
        var h = new Harness();
        h.Vm.Refresh();
        Assert.DoesNotContain(h.Vm.StatusSections.SelectMany(s => s.Rows), r => r.Label == EmeTextBuilder.KeyLabelTracking);

        h.Vm.TrackMoon = true;
        Assert.True(h.Settings.Current.Eme.TrackMoon);
        Assert.Contains(h.Vm.StatusSections.SelectMany(s => s.Rows), r => r.Label == EmeTextBuilder.KeyLabelTracking);

        h.Vm.TrackMoon = false;
        Assert.False(h.Settings.Current.Eme.TrackMoon);
    }

    [Fact]
    public void The_radio_mode_choice_is_saved_and_an_unknown_mode_is_ignored()
    {
        var h = new Harness();
        h.Vm.SelectedRadioMode = "CW";
        Assert.Equal("CW", h.Settings.Current.Eme.RadioMode);
        h.Vm.SelectDataRadioModeCommand.Execute(null);
        Assert.Equal("DATA-USB", h.Settings.Current.Eme.RadioMode);
        Assert.True(h.Vm.IsDataRadioMode);
        Assert.False(h.Vm.IsUsbRadioMode);
        Assert.False(h.Vm.IsCwRadioMode);
        h.Vm.SelectedRadioMode = "FM";
        Assert.Equal("DATA-USB", h.Settings.Current.Eme.RadioMode);
    }

    [Fact]
    public void Tab_selection_and_band_tuning_offsets_persist_and_shift_radio_readouts()
    {
        var h = new Harness();
        h.Vm.Refresh();
        Assert.Equal("Now", h.Vm.SelectedTab);
        h.Vm.SelectTabCommand.Execute("polar");
        Assert.Equal("Polar", h.Vm.SelectedTab);
        Assert.Equal("Polar", h.Settings.Current.Eme.SelectedTab);
        Assert.True(h.Vm.IsPolarTab);

        var baseRx = double.Parse(h.Vm.RadioReceiveText.Replace(" MHz", "", StringComparison.Ordinal), CultureInfo.InvariantCulture);
        h.Vm.StepOffsetCommand.Execute("1000"); // +1000 Hz = +0.001 MHz
        var shiftedRx = double.Parse(h.Vm.RadioReceiveText.Replace(" MHz", "", StringComparison.Ordinal), CultureInfo.InvariantCulture);
        Assert.Equal(baseRx + 0.001, shiftedRx, 1e-6);
        Assert.Equal(1.0, h.Settings.Current.Eme.ReceiveOffsetKHzFor("144"), 1e-6);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Default_finder_sliced_72h_scan_matches_independent_48h_home_dx_and_shared_windows(bool useMask)
    {
        var h = new Harness();
        var gs = h.Settings.Current.GroundStation;
        var home = new StationPosition(gs.LatitudeDeg, gs.LongitudeDeg, gs.AltitudeMetersAsl);
        var dx = EmeDxStation.TryParse("FN31pr")!;
        h.Settings.Current.Eme.DxLocator = "FN31pr";
        h.Vm.DxLocatorText = "FN31pr";

        HorizonMask? mask = null;
        if (useMask)
        {
            mask = new HorizonMask
            {
                Points =
                [
                    new HorizonMaskPoint(0, 4),
                    new HorizonMaskPoint(130, 10),
                    new HorizonMaskPoint(230, 12),
                    new HorizonMaskPoint(359, 4)
                ]
            };
            gs.HorizonMask = mask;
            h.Settings.Current.Eme.UseHorizonMask = true;
        }

        // Choose a start time where a home Moon window actively crosses the +48 h cutoff.
        var probeStart = new DateTime(2026, 11, 16, 0, 0, 0, DateTimeKind.Utc);
        var homeRule = new MoonVisibilityRule(
            h.Settings.Current.Eme.ElevationLimitDeg,
            h.Settings.Current.Eme.MaximumElevationDeg,
            mask);
        var dxRule = new MoonVisibilityRule(
            h.Settings.Current.Eme.ElevationLimitDeg,
            h.Settings.Current.Eme.MaximumElevationDeg,
            null);
        var probeWindows = MoonWindows.Find(homeRule, home, probeStart, probeStart.AddDays(4));
        var crossingTarget = probeWindows.First(w => w.AosUtc > probeStart.AddHours(48));
        var displayUtc = crossingTarget.AosUtc + (crossingTarget.LosUtc - crossingTarget.AosUtc) / 2 - TimeSpan.FromHours(48);

        h.Tracking.SnapshotUtcOverride = displayUtc;
        h.Vm.Refresh();
        await h.Vm.WaitForNextEventAsync();

        var expectedEnd = displayUtc.AddHours(48);
        var expectedHome = MoonWindows.Find(homeRule, home, displayUtc, expectedEnd);
        var expectedDx = MoonWindows.Find(dxRule, dx.Position, displayUtc, expectedEnd);
        var expectedShared = MoonWindows.Intersect(expectedHome, expectedDx);

        // Sanity check that the chosen timestamp really has a window straddling the 48-hour cutoff.
        Assert.Contains(expectedHome, w => w.AosUtc < expectedEnd && w.LosUtc > expectedEnd);

        AssertWindowsMatch(expectedHome, h.Vm.HomeWindows);
        AssertWindowsMatch(expectedDx, h.Vm.DxWindows);
        Assert.Equal(expectedShared.Count, h.Vm.SharedWindows.Count);
        for (var i = 0; i < expectedShared.Count; i++)
        {
            Assert.True(Math.Abs((expectedShared[i].StartUtc - h.Vm.SharedWindows[i].StartUtc).TotalSeconds) <= 1.0);
            Assert.True(Math.Abs((expectedShared[i].EndUtc - h.Vm.SharedWindows[i].EndUtc).TotalSeconds) <= 1.0);
        }

        Assert.Equal(MoonNextEvent.Find(homeRule, home, displayUtc), h.Vm.Frame!.Next);
        Assert.Equal(MoonNextEvent.Find(dxRule, dx.Position, displayUtc), h.Vm.Frame!.Dx!.Next);

        static void AssertWindowsMatch(IReadOnlyList<PassInfo> expected, IReadOnlyList<PassInfo> actual)
        {
            Assert.Equal(expected.Count, actual.Count);
            for (var i = 0; i < expected.Count; i++)
            {
                Assert.True(Math.Abs((expected[i].AosUtc - actual[i].AosUtc).TotalSeconds) <= 1.0);
                Assert.True(Math.Abs((expected[i].LosUtc - actual[i].LosUtc).TotalSeconds) <= 1.0);
                Assert.Equal(expected[i].MaxElevationDeg, actual[i].MaxElevationDeg, 2);
            }
        }
    }

    private sealed class EchoLocalizer : ILocalizationService
    {
        public string Get(string key) => key;

        public string Get(string key, params object[] args) =>
            key + "|" + string.Join("|", args.Select(a => Convert.ToString(a, CultureInfo.InvariantCulture)));
    }

    private sealed class FakeTracking : ILiveTrackingService
    {
        public DateTime SnapshotUtc => SnapshotUtcOverride ?? Now + MapTimeOffset;
        public DateTime? SnapshotUtcOverride { get; set; }
        public TimeSpan MapTimeOffset { get; set; }
        public string? FocusedNoradId { get; set; }
        public DateTime LiveNowSnapshotUtc => Now;
        public IReadOnlyList<SatelliteTrackState> GetSnapshot() => [];
        public IReadOnlyList<SatelliteTrackState> GetLiveNowSnapshot() => [];
        public void Start() { }
        public void RequestReload() { }
        public void Dispose() { }
    }

    private sealed class TestSettingsService : ISettingsService
    {
        public AppSettings Current { get; } = new();
        public string? LoadError => null;
        public bool CanPersist => true;
        public string SettingsPath { get; } = Path.Combine(Path.GetTempPath(), "eme-vm-test.json");
        public string SerializeCurrent() => "{}";
        public Task ReplaceAndSaveAsync(AppSettings imported, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public void Load() { }
        public Task LoadAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task SaveAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public void RequestSave() { }
        public Task FlushAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public void SyncGridFromLatLon() { }
        public void SyncLatLonFromGrid() { }
        public void EnsureSavedStations() { }
        public void ApplyActiveStation() { }
        public void SyncActiveStationFromGroundStation() { }
    }
}
