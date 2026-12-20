using System.Globalization;
using OscarWatch.Core.Eme;
using OscarWatch.Core.Export;
using OscarWatch.Core.Models;
using OscarWatch.Core.Services;
using OscarWatch.Localization;
using OscarWatch.ViewModels;
using Xunit;

namespace OscarWatch.Tests;

public sealed class EmePlannerComputeTests
{
    private static readonly StationPosition Home = new(51.5, -0.1, 50);

    [Fact]
    public void Build_returns_ranked_windows_for_home_only()
    {
        var start = new DateTime(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc);
        var plan = EmePlannerCompute.Build(
            Home,
            dx: null,
            MoonVisibilityRule.Default,
            MoonVisibilityRule.Default,
            homeMask: null,
            rangeDays: 14,
            frequencyMHz: 144,
            beamwidthDeg: null,
            useHorizonMask: false,
            solarFluxSfu: 150,
            circularPolarisation: false,
            start);

        Assert.Equal(14, plan.Days.Count);
        Assert.NotEmpty(plan.HomeWindows);
        Assert.All(plan.RankedWindows, w => Assert.InRange(w.QualityScore, 0, 100));
        Assert.True(plan.RankedWindows.SequenceEqual(plan.RankedWindows.OrderByDescending(w => w.QualityScore)));
    }

    [Fact]
    public void Ics_export_contains_event_times()
    {
        var window = new EmePlannerRankedWindow(
            new PassInfo
            {
                SatelliteName = "Moon",
                NoradId = MoonWindows.MoonId,
                AosUtc = new DateTime(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc),
                LosUtc = new DateTime(2026, 6, 1, 16, 0, 0, DateTimeKind.Utc),
                MaxElevationUtc = new DateTime(2026, 6, 1, 14, 0, 0, DateTimeKind.Utc),
                MaxElevationDeg = 35,
                Body = CelestialBodyKind.Moon
            },
            QualityScore: 72,
            IsMutual: false,
            StartUtc: new DateTime(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc),
            EndUtc: new DateTime(2026, 6, 1, 16, 0, 0, DateTimeKind.Utc),
            DegradationDb: 2.1,
            SpatialPolOffsetDeg: null,
            HomeMaxElDeg: 35,
            DxMaxElDeg: null);

        var site = new GroundStation { DisplayName = "Home", GridSquare = "IO91wm" };
        var ics = IcsEmeExporter.BuildSingleEvent(window, site, dxLocator: null);
        Assert.Contains("BEGIN:VEVENT", ics);
        Assert.Contains("20260601T120000Z", ics);
        Assert.Contains("20260601T160000Z", ics);
        Assert.Contains("score 72", ics, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void BuildSkyViewFromOutlook_matches_BuildSkyView_and_UpdateSkyViewCursor_reuses_arcs()
    {
        var start = new DateTime(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc);
        var dx = EmeDxStation.TryParse("FN31pr")!;
        var plan = EmePlannerCompute.Build(
            Home,
            dx,
            MoonVisibilityRule.Default,
            MoonVisibilityRule.Default,
            homeMask: null,
            rangeDays: 14,
            frequencyMHz: 144,
            beamwidthDeg: null,
            useHorizonMask: false,
            solarFluxSfu: 150,
            circularPolarisation: false,
            start);

        var dayOutlook = plan.Days[3];
        var cursorA = dayOutlook.DateUtc.AddHours(6);
        var fromOutlook = EmePlannerCompute.BuildSkyViewFromOutlook(Home, dx, dayOutlook, cursorA);
        var fromScan = EmePlannerCompute.BuildSkyView(
            Home, dx, MoonVisibilityRule.Default, MoonVisibilityRule.Default,
            homeMask: null, useHorizonMask: false, dayOutlook.DateUtc, cursorA, dayOutlook.MutualWindows);

        AssertArcsClose(fromScan.HomeArc, fromOutlook.HomeArc);
        AssertArcsClose(fromScan.DxArc, fromOutlook.DxArc);
        AssertArcsClose(fromScan.MutualHomeArc, fromOutlook.MutualHomeArc);
        AssertArcsClose(fromScan.MutualDxArc, fromOutlook.MutualDxArc);
        Assert.Equal(fromScan.CursorHomeAz, fromOutlook.CursorHomeAz, 9);
        Assert.Equal(fromScan.CursorHomeEl, fromOutlook.CursorHomeEl, 9);
        Assert.Equal(fromScan.CursorDxAz, fromOutlook.CursorDxAz, 9);
        Assert.Equal(fromScan.CursorDxEl, fromOutlook.CursorDxEl, 9);

        var cursorB = dayOutlook.DateUtc.AddHours(18);
        var updated = EmePlannerCompute.UpdateSkyViewCursor(fromOutlook, Home, dx, cursorB);
        Assert.Same(fromOutlook.HomeArc, updated.HomeArc);
        Assert.Same(fromOutlook.DxArc, updated.DxArc);
        Assert.Same(fromOutlook.MutualHomeArc, updated.MutualHomeArc);
        Assert.Same(fromOutlook.MutualDxArc, updated.MutualDxArc);
        Assert.Equal(cursorB, updated.CursorUtc);

        var expectedHome = MoonEphemeris.At(cursorB, Home.LatitudeDeg, Home.LongitudeDeg, Home.HeightMetres)!;
        var expectedDx = MoonEphemeris.At(cursorB, dx.Position.LatitudeDeg, dx.Position.LongitudeDeg, dx.Position.HeightMetres)!;
        Assert.Equal(expectedHome.AzimuthDeg, updated.CursorHomeAz, 9);
        Assert.Equal(expectedHome.ElevationDeg, updated.CursorHomeEl, 9);
        Assert.Equal(expectedDx.AzimuthDeg, updated.CursorDxAz, 9);
        Assert.Equal(expectedDx.ElevationDeg, updated.CursorDxEl, 9);

        static void AssertArcsClose(IReadOnlyList<SkyPlotPathPoint> expected, IReadOnlyList<SkyPlotPathPoint> actual)
        {
            // Ignore a boundary point sitting right on 0.0° horizon where ±1e-6° root-finder jitter
            // can fall on either side of the El >= 0 filter.
            var expInterior = expected.Where(p => p.ElevationDeg > 0.1).ToList();
            var actInterior = actual.Where(p => p.ElevationDeg > 0.1).ToList();
            Assert.Equal(expInterior.Count, actInterior.Count);
            for (var i = 0; i < expInterior.Count; i++)
            {
                Assert.Equal(expInterior[i].AzimuthDeg, actInterior[i].AzimuthDeg, 3);
                Assert.Equal(expInterior[i].ElevationDeg, actInterior[i].ElevationDeg, 3);
            }
        }
    }

    [Fact]
    public void BuildElevationSeries_proximity_and_sky_temp_match_full_sky_context()
    {
        var day = new DateTime(2026, 11, 9, 0, 0, 0, DateTimeKind.Utc); // near New Moon -> tests SunProximityWarning too
        var series = EmePlannerCompute.BuildElevationSeries(
            Home, dx: null, frequencyMHz: 144, solarFluxSfu: 150, circularPolarisation: false, day, []);

        Assert.Equal(288, series.Count);
        for (var i = 0; i < series.Count; i += 24)
        {
            var s = series[i];
            var moon = MoonEphemeris.At(s.Utc, Home.LatitudeDeg, Home.LongitudeDeg, Home.HeightMetres)!;
            var fullCtx = MoonSkyContext.At(s.Utc, Home, 144, null, moon.DistanceKm)!;
            var fullNoise = GalacticSkyNoise.At(s.Utc, Home, 144)!;

            Assert.Equal(fullCtx.SunTooClose, s.SunProximityWarning);
            Assert.Equal(fullCtx.GalacticCentreTooClose, s.GalacticPlaneWarning);
            Assert.NotNull(s.SkyTempK);
            Assert.Equal(fullNoise.SkyTemperatureK, s.SkyTempK!.Value, 9);
        }
    }

    [Fact]
    public void OnElevationSampleHovered_refreshes_tooltip_and_recomputes_sky_noise_after_band_change()
    {
        using var _ = TestUiCulture.Apply(LocalizationCulture.DefaultLanguage);
        var settings = new StubSettingsService();
        settings.Current.GroundStation.LatitudeDeg = Home.LatitudeDeg;
        settings.Current.GroundStation.LongitudeDeg = Home.LongitudeDeg;
        settings.Current.GroundStation.AltitudeMetersAsl = Home.HeightMetres;
        settings.Current.Eme.SelectedBandId = "144";

        var t = new DateTime(2026, 6, 15, 12, 0, 0, DateTimeKind.Utc);
        using var vm = new EmePlannerViewModel(settings, LocalizationService.Instance, utcNow: () => t);

        var twoMetreNoise = GalacticSkyNoise.At(t, Home, 144.0)!.SkyTemperatureK;
        var twentyThreeCmNoise = GalacticSkyNoise.At(t, Home, 1296.0)!.SkyTemperatureK;
        Assert.NotEqual(Math.Round(twoMetreNoise), Math.Round(twentyThreeCmNoise));

        var stale2mSample = new EmePlannerElevationSample(
            t, HomeElDeg: 25.0, DxElDeg: null, DegradationDb: 1.5, SkyTempK: twoMetreNoise,
            SpatialPolOffsetDeg: null, MutualDopplerHz: null,
            SunProximityWarning: false, GalacticPlaneWarning: false, PolLossBand: PathLossClass.Good);

        // Hover on 2m -> tooltip and sky noise reflect 2m.
        vm.OnElevationSampleHovered(stale2mSample);
        var skyLabel = LocalizationService.Instance.Get("EmePlanner.Facts.SkyNoise");
        Assert.Equal(
            string.Format(CultureInfo.CurrentCulture, "{0:F0} K", twoMetreNoise),
            vm.FactRows.Single(r => r.Label == skyLabel).Value);

        // Switch band to 23cm and hover the exact same timestamp with a stale 2m sample (async refresh pending):
        // facts must NOT reuse the stale 2m SkyTempK, and hovering a fresh 23cm sample at the same timestamp must refresh ChartTooltipText.
        vm.SelectedBand = EmeBands.Find("1296")!;
        vm.OnElevationSampleHovered(stale2mSample);
        Assert.Equal(
            string.Format(CultureInfo.CurrentCulture, "{0:F0} K", twentyThreeCmNoise),
            vm.FactRows.Single(r => r.Label == skyLabel).Value);

        var fresh23cmSample = stale2mSample with { SkyTempK = twentyThreeCmNoise, DxElDeg = 18.0 };
        vm.OnElevationSampleHovered(fresh23cmSample);
        Assert.Contains("18.0°", vm.ChartTooltipText, StringComparison.Ordinal);
        Assert.Contains(
            string.Format(CultureInfo.InvariantCulture, "{0:F0} K", twentyThreeCmNoise),
            vm.ChartTooltipText,
            StringComparison.Ordinal);
    }

    private sealed class StubSettingsService : ISettingsService
    {
        public AppSettings Current { get; } = new();
        public string SettingsPath => "";
        public string? LoadError => null;
        public bool CanPersist => true;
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