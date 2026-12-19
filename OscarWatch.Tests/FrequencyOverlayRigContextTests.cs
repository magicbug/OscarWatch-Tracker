using OscarWatch.Core.Geo;
using OscarWatch.Core.Models;
using OscarWatch.Core.Orbit;
using OscarWatch.Core.Radio;
using OscarWatch.Core.Services;
using OscarWatch.Localization;
using OscarWatch.ViewModels;

namespace OscarWatch.Tests;

public class FrequencyOverlayRigContextTests
{
    [Fact]
    public void TryBuildRigTrackingContext_returns_null_when_overlay_not_synced_to_state()
    {
        var settings = new TestSettingsService();
        var database = new TestSatelliteDatabaseService(
        [
            new SatelliteRadioEntry
            {
                Name = "FO-29",
                Modes =
                [
                    new SatelliteTransponderMode
                    {
                        Type = "SSB Transponder",
                        DownlinkKHz = 435_850.45,
                        UplinkKHz = 145_952.65,
                        DownlinkMode = "USB",
                        UplinkMode = "LSB",
                        Doppler = "REV"
                    }
                ]
            },
            new SatelliteRadioEntry
            {
                Name = "JO-97",
                Modes =
                [
                    new SatelliteTransponderMode
                    {
                        Type = "SSB Transponder",
                        DownlinkKHz = 145_865,
                        UplinkKHz = 435_110.1,
                        DownlinkMode = "USB",
                        UplinkMode = "LSB",
                        Doppler = "REV"
                    }
                ]
            }
        ]);

        var vm = new FrequencyOverlayViewModel(settings, database, LocalizationService.Instance);
        vm.Update(new SatelliteTrackState
        {
            Name = "FO-29",
            NoradId = "11111",
            Subpoint = new GeoCoordinate(57, 18),
            LookAngles = new LookAngles(180, 25, 800, 2.5)
        });

        var jo97 = new SatelliteTrackState
        {
            Name = "JO-97",
            NoradId = "22222",
            Subpoint = new GeoCoordinate(57, 18),
            LookAngles = new LookAngles(180, 25, 800, 2.5)
        };

        Assert.Null(vm.TryBuildRigTrackingContext(jo97));

        vm.Update(jo97);
        Assert.NotNull(vm.TryBuildRigTrackingContext(jo97));
    }

    [Fact]
    public void SyncRigPassband_ignores_stale_rig_trim_after_satellite_change()
    {
        var settings = new TestSettingsService();
        var database = new TestSatelliteDatabaseService(
        [
            new SatelliteRadioEntry
            {
                Name = "FO-29",
                Modes =
                [
                    new SatelliteTransponderMode
                    {
                        Type = "SSB Transponder",
                        DownlinkKHz = 435_850.45,
                        UplinkKHz = 145_952.65,
                        DownlinkMode = "USB",
                        UplinkMode = "LSB",
                        Doppler = "REV"
                    }
                ]
            },
            new SatelliteRadioEntry
            {
                Name = "JO-97",
                Modes =
                [
                    new SatelliteTransponderMode
                    {
                        Type = "SSB Transponder",
                        DownlinkKHz = 145_865,
                        UplinkKHz = 435_110.1,
                        DownlinkMode = "USB",
                        UplinkMode = "LSB",
                        Doppler = "REV"
                    }
                ]
            }
        ]);

        var vm = new FrequencyOverlayViewModel(settings, database, LocalizationService.Instance);
        vm.Update(new SatelliteTrackState
        {
            Name = "FO-29",
            NoradId = "11111",
            Subpoint = new GeoCoordinate(57, 18),
            LookAngles = new LookAngles(180, 25, 800, 2.5)
        });
        vm.SyncRigPassbandAdjustments(3.0, 0);
        var trimmedFo29 = vm.RadioReceiveText;

        vm.Update(new SatelliteTrackState
        {
            Name = "JO-97",
            NoradId = "22222",
            Subpoint = new GeoCoordinate(57, 18),
            LookAngles = new LookAngles(180, 25, 800, 2.5)
        });
        var jo97Baseline = vm.RadioReceiveText;
        Assert.NotEqual(trimmedFo29, jo97Baseline);

        vm.SyncRigPassbandAdjustments(3.0, 0);
        Assert.Equal(jo97Baseline, vm.RadioReceiveText);

        vm.SyncRigPassbandAdjustments(0, 0);
        Assert.Equal(jo97Baseline, vm.RadioReceiveText);
    }

    [Fact]
    public void TryBuildRigTrackingContext_includes_receive_offset_on_radio_and_sat_rows()
    {
        var settings = new TestSettingsService();
        var database = new TestSatelliteDatabaseService(
        [
            new SatelliteRadioEntry
            {
                Name = "RS-44",
                Modes =
                [
                    new SatelliteTransponderMode
                    {
                        Type = "SSB Transponder",
                        DownlinkKHz = 435_667,
                        UplinkKHz = 145_937,
                        DownlinkMode = "USB",
                        UplinkMode = "LSB",
                        Doppler = "REV"
                    }
                ]
            }
        ]);

        var vm = new FrequencyOverlayViewModel(settings, database, LocalizationService.Instance);
        vm.Update(new SatelliteTrackState
        {
            Name = "RS-44",
            NoradId = "99999",
            Subpoint = new GeoCoordinate(0, 0),
            LookAngles = new LookAngles(180, 20, 800, 0)
        });

        const double rxOffsetKHz = 4.025;
        vm.ReceiveOffsetKHz = rxOffsetKHz;

        var ctx = vm.TryBuildRigTrackingContext(new SatelliteTrackState
        {
            Name = "RS-44",
            NoradId = "99999",
            Subpoint = new GeoCoordinate(0, 0),
            LookAngles = new LookAngles(180, 20, 800, 0)
        });

        Assert.NotNull(ctx);
        Assert.Equal(rxOffsetKHz, ctx.ReceiveOffsetKHz);

        var baseline = DopplerFrequencyCalculator.Compute(ctx.Mode, 0, 0);
        var withOffset = DopplerFrequencyCalculator.Compute(ctx.Mode, 0, rxOffsetKHz);

        Assert.InRange(ctx.Corrected.RadioReceiveKHz - baseline.RadioReceiveKHz, 4.0, 4.1);
        Assert.InRange(ctx.Corrected.SatelliteReceiveKHz - ctx.Mode.DownlinkKHz, 4.0, 4.1);
        Assert.Equal(withOffset.RadioReceiveKHz, ctx.Corrected.RadioReceiveKHz, 3);
        Assert.Equal(baseline.RadioTransmitKHz, ctx.Corrected.RadioTransmitKHz, 3);
    }

    [Fact]
    public void TryBuildRigTrackingContext_includes_transmit_offset_on_uplink()
    {
        var settings = new TestSettingsService();
        var database = new TestSatelliteDatabaseService(
        [
            new SatelliteRadioEntry
            {
                Name = "RS-44",
                Modes =
                [
                    new SatelliteTransponderMode
                    {
                        Type = "SSB Transponder",
                        DownlinkKHz = 435_667,
                        UplinkKHz = 145_937,
                        DownlinkMode = "USB",
                        UplinkMode = "LSB",
                        Doppler = "REV"
                    }
                ]
            }
        ]);

        var vm = new FrequencyOverlayViewModel(settings, database, LocalizationService.Instance);
        vm.Update(new SatelliteTrackState
        {
            Name = "RS-44",
            NoradId = "99999",
            Subpoint = new GeoCoordinate(0, 0),
            LookAngles = new LookAngles(180, 20, 800, 0)
        });

        const double txOffsetKHz = -1.5;
        vm.IsTransmitOffsetSelected = true;
        vm.TransmitOffsetKHz = txOffsetKHz;

        var ctx = vm.TryBuildRigTrackingContext(new SatelliteTrackState
        {
            Name = "RS-44",
            NoradId = "99999",
            Subpoint = new GeoCoordinate(0, 0),
            LookAngles = new LookAngles(180, 20, 800, 0)
        });

        Assert.NotNull(ctx);
        Assert.Equal(txOffsetKHz, ctx.TransmitOffsetKHz);

        var baseline = DopplerFrequencyCalculator.Compute(ctx.Mode, 0, 0);
        Assert.Equal(baseline.RadioReceiveKHz, ctx.Corrected.RadioReceiveKHz, 3);
        Assert.InRange(ctx.Corrected.RadioTransmitKHz - baseline.RadioTransmitKHz, -1.6, -1.4);
    }

    [Fact]
    public void TryBuildRigTrackingContext_adds_ft4_uplink_calibration_to_transmit_offset()
    {
        var settings = new TestSettingsService();
        settings.Current.Ft4.SetUplinkCalibrationKHz("HO-113", 0.25);
        var database = new TestSatelliteDatabaseService(
        [
            new SatelliteRadioEntry
            {
                Name = "HO-113",
                Modes =
                [
                    new SatelliteTransponderMode
                    {
                        Type = "FT4",
                        DownlinkKHz = 435_500,
                        UplinkKHz = 145_900,
                        DownlinkMode = "USB",
                        UplinkMode = "USB",
                        Doppler = "REV"
                    }
                ]
            }
        ]);

        var vm = new FrequencyOverlayViewModel(settings, database, LocalizationService.Instance);
        var state = new SatelliteTrackState
        {
            Name = "HO-113",
            NoradId = "43803",
            Subpoint = new GeoCoordinate(0, 0),
            LookAngles = new LookAngles(180, 20, 800, 0)
        };
        vm.Update(state);
        vm.TransmitOffsetKHz = -0.10;

        var ctx = vm.TryBuildRigTrackingContext(state);
        Assert.NotNull(ctx);
        Assert.Equal("FT4", ctx.Mode.Type);
        Assert.Equal(0.15, ctx.TransmitOffsetKHz, 3);

        var withoutCal = DopplerFrequencyCalculator.Compute(ctx.Mode, 0, receiveOffsetKHz: 0, transmitOffsetKHz: -0.10);
        var withCal = DopplerFrequencyCalculator.Compute(ctx.Mode, 0, receiveOffsetKHz: 0, transmitOffsetKHz: 0.15);
        Assert.Equal(withCal.RadioTransmitKHz, ctx.Corrected.RadioTransmitKHz, 3);
        Assert.NotEqual(withoutCal.RadioTransmitKHz, ctx.Corrected.RadioTransmitKHz, 3);
    }

    [Fact]
    public void Update_does_not_fire_ReportSatelliteStatusCommand_CanExecuteChanged_when_unchanged()
    {
        var settings = new TestSettingsService();
        settings.Current.SatelliteStatus.Enabled = true;
        settings.Current.SatelliteStatus.ApiToken = "test-token";
        var database = new TestSatelliteDatabaseService(
        [
            new SatelliteRadioEntry
            {
                Name = "JO-97",
                Modes =
                [
                    new SatelliteTransponderMode
                    {
                        Type = "SSB Transponder",
                        DownlinkKHz = 145_865,
                        UplinkKHz = 435_110.1,
                        DownlinkMode = "USB",
                        UplinkMode = "LSB",
                        Doppler = "REV"
                    }
                ]
            }
        ]);

        var vm = new FrequencyOverlayViewModel(settings, database, LocalizationService.Instance);
        var aboveHorizon = new SatelliteTrackState
        {
            Name = "JO-97",
            NoradId = "22222",
            Subpoint = new GeoCoordinate(52, 0),
            LookAngles = new LookAngles(180, 25, 800, 1.0)
        };
        var belowHorizon = new SatelliteTrackState
        {
            Name = "JO-97",
            NoradId = "22222",
            Subpoint = new GeoCoordinate(52, 0),
            LookAngles = new LookAngles(180, -15, 2800, 1.0)
        };

        var changes = 0;
        vm.ReportSatelliteStatusCommand.CanExecuteChanged += (_, _) => changes++;

        // First update transitions false -> true: fires once.
        vm.Update(aboveHorizon);
        Assert.True(vm.CanReportSatelliteStatus);
        Assert.Equal(1, changes);

        // Repeated 4 Hz ticks with unchanged eligibility must not fire CanExecuteChanged again.
        for (var i = 0; i < 10; i++)
            vm.Update(aboveHorizon);
        Assert.Equal(1, changes);

        // Transitioning below reportable elevation flips true -> false: fires once more.
        vm.Update(belowHorizon);
        Assert.False(vm.CanReportSatelliteStatus);
        Assert.Equal(2, changes);

        // Repeated ticks below horizon stay silent.
        for (var i = 0; i < 5; i++)
            vm.Update(belowHorizon);
        Assert.Equal(2, changes);
    }

    [Fact]
    public void ResolveRangeRates_reuses_same_tick_cache_across_Update_RigContext_and_CloudlogUpdate()
    {
        var settings = new TestSettingsService();
        settings.Current.Rig.DopplerCatLeadEnabled = true;
        settings.Current.Rig.DopplerCatLeadMs = 500;
        settings.Current.Rig.DopplerCatLeadGainPercent = 100;
        var database = new TestSatelliteDatabaseService(
        [
            new SatelliteRadioEntry
            {
                Name = "JO-97",
                Modes =
                [
                    new SatelliteTransponderMode
                    {
                        Type = "SSB Transponder",
                        DownlinkKHz = 145_865,
                        UplinkKHz = 435_110.1,
                        DownlinkMode = "USB",
                        UplinkMode = "LSB",
                        Doppler = "REV"
                    }
                ]
            }
        ]);

        var now = new DateTime(2026, 6, 15, 12, 0, 0, DateTimeKind.Utc);
        var propagator = new CountingPropagator(() => now);
        var vm = new FrequencyOverlayViewModel(settings, database, LocalizationService.Instance, propagator)
        {
            RangeRateClock = () => now
        };
        var state = new SatelliteTrackState
        {
            Name = "JO-97",
            NoradId = "22222",
            Subpoint = new GeoCoordinate(52, 0),
            LookAngles = new LookAngles(180, 45, 700, 1.2)
        };

        vm.Update(state);
        var callsAfterUpdate = propagator.LookAngleCalls;
        Assert.True(callsAfterUpdate >= 2, "Expected lead slope + lead probe calls on initial Update.");

        // Same frozen clock: RigTrackingContext and CloudlogUpdate reuse the cached ResolveRangeRates result.
        var ctx = vm.TryBuildRigTrackingContext(state);
        var cloudlog = vm.TryBuildCloudlogUpdate(state);
        Assert.NotNull(ctx);
        Assert.NotNull(cloudlog);
        Assert.Equal(callsAfterUpdate, propagator.LookAngleCalls);

        // Still within 150 ms TTL -> cache hit.
        now = now.AddMilliseconds(100);
        Assert.NotNull(vm.TryBuildRigTrackingContext(state));
        Assert.Equal(callsAfterUpdate, propagator.LookAngleCalls);

        // Changing a lead setting on the exact same frozen instant invalidates the cache via key mismatch (not TTL).
        settings.Current.Rig.DopplerCatLeadMs = 900;
        var ctx2 = vm.TryBuildRigTrackingContext(state);
        Assert.NotNull(ctx2);
        var callsAfterSettingChange = propagator.LookAngleCalls;
        Assert.True(callsAfterSettingChange > callsAfterUpdate);

        // Advancing past the 150 ms TTL expires the cache even with identical key.
        now = now.AddMilliseconds(200);
        Assert.NotNull(vm.TryBuildRigTrackingContext(state));
        Assert.True(propagator.LookAngleCalls > callsAfterSettingChange);
    }

    private sealed class CountingPropagator(Func<DateTime> clock) : IOrbitPropagator
    {
        public int LookAngleCalls { get; private set; }
        public IReadOnlyCollection<string> LoadedNoradIds => ["22222"];
        public void Clear() { }
        public void LoadSatellite(SatelliteCatalogEntry entry) { }
        public void RemoveSatellite(string noradId) { }
        public bool HasSatellite(string noradId) => noradId == "22222";
        public GeoCoordinate GetSubpoint(string noradId, DateTime utc) => new(52, 0, 600);
        public EciPosition GetEciPosition(string noradId, DateTime utc) => new(7000, 0, 0);
        public LookAngles GetLookAngles(string noradId, GroundStation site, DateTime utc)
        {
            LookAngleCalls++;
            // Steep slope (~0.06 km/s^2) so DopplerCatLead engages blend > 0 and probes lead time.
            var rate = 1.2 + 0.06 * (utc - clock()).TotalSeconds;
            return new LookAngles(180, 45, 700, rate);
        }
    }

    private sealed class TestSettingsService : ISettingsService
    {
        public AppSettings Current { get; } = new();
        public string? LoadError => null;
        public bool CanPersist => true;
        public string SettingsPath { get; } = Path.Combine(Path.GetTempPath(), "oscarwatch-test-settings.json");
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

    private sealed class TestSatelliteDatabaseService(IReadOnlyList<SatelliteRadioEntry> entries) : ISatelliteDatabaseService
    {
        public IReadOnlyList<SatelliteRadioEntry> Entries { get; } = entries;
        public string ActiveDatabasePath { get; } = "test";
        public bool IsUsingUserDatabase => false;

        public SatelliteRadioEntry? TryGetEntry(string satelliteName, string? noradId = null) =>
            Entries.FirstOrDefault(e => e.Name.Equals(satelliteName, StringComparison.OrdinalIgnoreCase))
            ?? (noradId is null
                ? null
                : Entries.FirstOrDefault(e =>
                    string.Equals(e.NoradId, noradId, StringComparison.OrdinalIgnoreCase)));

        public void Reload() { }
    }
}
