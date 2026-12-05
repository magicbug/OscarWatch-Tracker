using OscarWatch.Core.Geo;
using OscarWatch.Core.Models;
using OscarWatch.Core.Orbit;
using OscarWatch.Core.Services;
using OscarWatch.Orbit;
using OscarWatch.ViewModels;

namespace OscarWatch.Tests;

/// <summary>
/// Equivalence and regression tests for orbital mechanics and pass prediction optimizations.
/// </summary>
public sealed class OrbitalMechanicsOptimizationTests
{
    private static readonly SatelliteCatalogEntry IssEntry = new()
    {
        Name = "ISS (ZARYA)",
        NoradId = "25544",
        Line1 = "1 25544U 98067A   25205.51782528  .00016717  00000+0  10270-3 0  9993",
        Line2 = "2 25544  51.6416 247.4627 0006703 130.5360 325.0288 15.50415322908603"
    };

    private static readonly SatelliteCatalogEntry Ao07Entry = new()
    {
        Name = "AO-07",
        NoradId = "07530",
        Line1 = "1 07530U 74089B   26141.31992461 -.00000054  00000-0 -48931-4 0  9992",
        Line2 = "2 07530 101.9910 154.2858 0012269 180.6108 191.1977 12.53697584357151"
    };

    private static readonly GroundStation London = new()
    {
        DisplayName = "London",
        LatitudeDeg = 51.5,
        LongitudeDeg = -0.1,
        AltitudeMetersAsl = 50,
        GridSquare = "IO91"
    };

    private static readonly GroundStation NewYork = new()
    {
        DisplayName = "New York",
        LatitudeDeg = 40.71,
        LongitudeDeg = -74.01,
        AltitudeMetersAsl = 20,
        GridSquare = "FN20"
    };

    [Fact]
    public void HorizonMask_cache_invalidates_on_point_mutation_and_matches_compiled_lookup()
    {
        var p0 = new HorizonMaskPoint(350, 10);
        var p1 = new HorizonMaskPoint(20, 25);
        var p2 = new HorizonMaskPoint(180, 5);
        var mask = new HorizonMask { Points = [p0, p1, p2] };

        // Initial lookup populates cache.
        var initialAt0 = mask.ElevationAt(0);
        Assert.Equal(15.0, initialAt0, 6);

        // Mutating an existing point's ElevationDeg must invalidate the cache automatically.
        p1.ElevationDeg = 40;
        Assert.Equal(20.0, mask.ElevationAt(0), 6);

        // Adding a point directly to Points must invalidate the cache.
        mask.Points.Add(new HorizonMaskPoint(0, 35));
        Assert.Equal(35.0, mask.ElevationAt(0), 6);

        // Compiled snapshot matches ElevationAt across all 360 degrees.
        var compiled = mask.Compile();
        for (var az = 0; az < 360; az++)
            Assert.Equal(mask.ElevationAt(az), compiled.ElevationAt(az), 10);
    }

    [Fact]
    public void PublicOrbitToolsPropagator_includeRangeRate_false_skips_range_rate_computation()
    {
        var propagator = new PublicOrbitToolsPropagator();
        propagator.LoadSatellite(IssEntry);
        var utc = new DateTime(2026, 5, 23, 12, 0, 0, DateTimeKind.Utc);

        var withoutRr = propagator.GetLookAngles(IssEntry.NoradId, London, utc, includeRangeRate: false);
        Assert.Equal(0, propagator.RangeRateComputationCount);
        Assert.Equal(0, withoutRr.RangeRateKmPerSec);

        var withRr = propagator.GetLookAngles(IssEntry.NoradId, London, utc, includeRangeRate: true);
        Assert.Equal(1, propagator.RangeRateComputationCount);
        Assert.Equal(withRr.AzimuthDeg, withoutRr.AzimuthDeg, 9);
        Assert.Equal(withRr.ElevationDeg, withoutRr.ElevationDeg, 9);
        Assert.Equal(withRr.RangeKm, withoutRr.RangeKm, 9);
    }

    [Fact]
    public void PublicOrbitToolsPropagator_supports_concurrent_multi_satellite_propagation()
    {
        var propagator = new PublicOrbitToolsPropagator();
        propagator.LoadSatellite(IssEntry);
        propagator.LoadSatellite(Ao07Entry);
        var baseUtc = new DateTime(2026, 5, 23, 0, 0, 0, DateTimeKind.Utc);

        Parallel.For(0, 200, i =>
        {
            var t = baseUtc.AddSeconds(i * 15);
            var id = (i & 1) == 0 ? IssEntry.NoradId : Ao07Entry.NoradId;
            var geom = propagator.GetLiveGeometry(id, London, t, includeRangeRate: (i & 3) == 0);
            Assert.True(geom.Subpoint.HasFinitePosition);
            Assert.NotNull(geom.LookAngles);
        });

        Assert.Equal(200, propagator.SatellitePositionEciCount);
        Assert.Equal(50, propagator.RangeRateComputationCount);
    }

    [Fact]
    public void FootprintGeometry_BuildRing_matches_DestinationPoint_and_skips_extra_sgp4()
    {
        var subpoint = new GeoCoordinate(42.5, -18.25, 420);
        const double radiusDeg = 20.5;
        var ring = FootprintGeometry.BuildRing(subpoint, radiusDeg);

        Assert.Equal(FootprintGeometry.DefaultRingSamples, ring.Count);
        for (var i = 0; i < ring.Count; i++)
        {
            var bearing = i * 360.0 / ring.Count;
            var (expectedLat, expectedLon) = SphericalGeo.DestinationPoint(
                subpoint.LatitudeDeg, subpoint.LongitudeDeg, radiusDeg, bearing);
            Assert.Equal(expectedLat, ring[i].LatitudeDeg, 9);
            Assert.Equal(expectedLon, ring[i].LongitudeDeg, 9);
        }

        var propagator = new PublicOrbitToolsPropagator();
        propagator.LoadSatellite(IssEntry);
        var geometry = new SampledGroundGeometry(propagator);
        var fromSubpoint = geometry.GetFootprintFromSubpoint(
            IssEntry, DateTime.UtcNow, subpoint, radiusDeg, minimumElevationDeg: 0);

        Assert.Equal(ring.Count, fromSubpoint.Count);
        Assert.Equal(0, propagator.SatellitePositionEciCount);
    }

    [Fact]
    public void TrackingOrchestrator_operational_path_preserves_focused_visuals_and_isolates_display_cache()
    {
        var propagator = new PublicOrbitToolsPropagator();
        var geometry = new CountingGroundGeometry();
        var sunSpy = new SunSpy();
        var orchestrator = new TrackingOrchestrator(
            new StubSettingsService(),
            new StubTleService([IssEntry, Ao07Entry]),
            propagator,
            geometry,
            new BruteForcePassPredictor(),
            diagnostics: null,
            satelliteDatabase: null,
            sunCalculator: sunSpy);
        orchestrator.ReloadEnabledSatellites();

        var trackingUtc = new DateTime(2026, 5, 23, 12, 0, 0, DateTimeKind.Utc);
        var displayUtc = trackingUtc.AddMinutes(45);

        // First display + operational pair populates display visual cache, operational focused cache, and both sun caches.
        var display1 = orchestrator.GetLiveStates(displayUtc, IssEntry.NoradId);
        var op1 = orchestrator.GetOperationalLiveStates(trackingUtc, IssEntry.NoradId);
        Assert.Equal(2, display1.Count);
        Assert.Equal(2, op1.Count);

        // Operational path keeps focused satellite visuals for TerminalMapViewModel,
        // while skipping non-focused satellite visuals.
        var opFocused = Assert.Single(op1, s => s.NoradId == IssEntry.NoradId);
        var opOther = Assert.Single(op1, s => s.NoradId == Ao07Entry.NoradId);
        Assert.NotEmpty(opFocused.Footprint);
        Assert.NotEmpty(opFocused.GroundTrack);
        Assert.NotNull(opFocused.MotionHeadingDeg);
        Assert.Empty(opOther.Footprint);
        Assert.Empty(opOther.GroundTrack);
        Assert.Null(opOther.MotionHeadingDeg);

        var tracksAfterFirst = geometry.TrackCalls;
        var footprintsAfterFirst = geometry.FootprintCalls;
        var sunCallsAfterFirst = sunSpy.CallCount;
        Assert.Equal(2, sunCallsAfterFirst); // 1 display + 1 operational

        // Next 250 ms tick: neither cache should evict the other.
        _ = orchestrator.GetLiveStates(displayUtc.AddMilliseconds(250), IssEntry.NoradId);
        _ = orchestrator.GetOperationalLiveStates(trackingUtc.AddMilliseconds(250), IssEntry.NoradId);

        Assert.Equal(tracksAfterFirst, geometry.TrackCalls);
        Assert.Equal(footprintsAfterFirst, geometry.FootprintCalls);
        Assert.Equal(sunCallsAfterFirst, sunSpy.CallCount);
    }

    [Fact]
    public async Task BruteForcePassPredictor_windowed_mutual_passes_match_full_scan()
    {
        var predictor = new BruteForcePassPredictor();
        var utcStart = new DateTime(2026, 5, 23, 0, 0, 0, DateTimeKind.Utc);
        var utcEnd = utcStart.AddDays(5);
        const double minEl = 5.0;

        var localPasses = await predictor.GetPassesAsync(Ao07Entry, London, utcStart, utcEnd, minEl);
        var fullRemotePasses = await predictor.GetPassesAsync(Ao07Entry, NewYork, utcStart, utcEnd, minEl);
        var windows = localPasses.Select(p => (p.AosUtc, p.LosUtc)).ToList();
        var windowedRemotePasses = await predictor.GetPassesOverlappingWindowsAsync(
            Ao07Entry, NewYork, utcStart, utcEnd, minEl, windows);

        var expectedMutual = MutualPassFinder.FindOverlaps(localPasses, fullRemotePasses, TimeSpan.FromMinutes(1));
        var actualMutual = MutualPassFinder.FindOverlaps(localPasses, windowedRemotePasses, TimeSpan.FromMinutes(1));

        Assert.NotEmpty(expectedMutual);
        Assert.Equal(expectedMutual.Count, actualMutual.Count);
        for (var i = 0; i < expectedMutual.Count; i++)
        {
            Assert.True(Math.Abs((expectedMutual[i].MutualStartUtc - actualMutual[i].MutualStartUtc).TotalSeconds) <= 2);
            Assert.True(Math.Abs((expectedMutual[i].MutualEndUtc - actualMutual[i].MutualEndUtc).TotalSeconds) <= 2);
            Assert.True(Math.Abs((expectedMutual[i].RemotePass.AosUtc - actualMutual[i].RemotePass.AosUtc).TotalSeconds) <= 2);
            Assert.True(Math.Abs((expectedMutual[i].RemotePass.LosUtc - actualMutual[i].RemotePass.LosUtc).TotalSeconds) <= 2);
        }

        // Unsorted (reversed) search windows must produce the exact same passes.
        windows.Reverse();
        var unsortedRemotePasses = await predictor.GetPassesOverlappingWindowsAsync(
            Ao07Entry, NewYork, utcStart, utcEnd, minEl, windows);
        Assert.Equal(windowedRemotePasses.Count, unsortedRemotePasses.Count);
        for (var i = 0; i < windowedRemotePasses.Count; i++)
        {
            Assert.Equal(windowedRemotePasses[i].AosUtc, unsortedRemotePasses[i].AosUtc);
            Assert.Equal(windowedRemotePasses[i].LosUtc, unsortedRemotePasses[i].LosUtc);
        }
    }

    [Fact]
    public async Task BruteForcePassPredictor_windowed_search_probes_utcEnd_for_late_los()
    {
        var predictor = new BruteForcePassPredictor();
        var baseStart = new DateTime(2026, 5, 23, 0, 0, 0, DateTimeKind.Utc);
        var baseline = await predictor.GetPassesAsync(IssEntry, London, baseStart, baseStart.AddHours(24), minimumElevationDeg: 5);
        var pass = Assert.IsType<PassInfo>(baseline.First(p => p.Duration > TimeSpan.FromMinutes(3)));

        // Choose a window start whose +30 s grid steps land 10 s before LOS, and end utcEnd 5 s after LOS
        // (15 s after the final 30 s grid step, so LOS falls inside the trailing partial interval).
        var fullStepsBeforeLos = (int)Math.Floor((pass.LosUtc - pass.AosUtc).TotalSeconds / 30.0) - 1;
        var winStart = pass.LosUtc - TimeSpan.FromSeconds(fullStepsBeforeLos * 30 + 10);
        var utcEnd = pass.LosUtc + TimeSpan.FromSeconds(5);

        var found = await predictor.GetPassesOverlappingWindowsAsync(
            IssEntry,
            London,
            baseStart,
            utcEnd,
            minimumElevationDeg: 5,
            [(winStart, pass.LosUtc - TimeSpan.FromSeconds(5))]);

        var matched = Assert.Single(found);
        Assert.True(Math.Abs((pass.AosUtc - matched.AosUtc).TotalSeconds) <= 2);
        Assert.True(Math.Abs((pass.LosUtc - matched.LosUtc).TotalSeconds) <= 2);
    }

    [Fact]
    public async Task BruteForcePassPredictor_does_not_skip_high_elevation_cutoff_passes()
    {
        var predictor = new BruteForcePassPredictor();
        var utcStart = new DateTime(2026, 5, 23, 0, 0, 0, DateTimeKind.Utc);
        var utcEnd = utcStart.AddDays(5);

        // Find a high-elevation ISS pass over London (> 65 deg), then query with a cutoff just below its peak.
        var allPasses = await predictor.GetPassesAsync(IssEntry, London, utcStart, utcEnd, minimumElevationDeg: 5);
        var highPass = allPasses.OrderByDescending(p => p.MaxElevationDeg).First();
        Assert.True(highPass.MaxElevationDeg > 60);

        var highCutoff = highPass.MaxElevationDeg - 2.0;
        // Anchor start an exact multiple of 30 s before culmination so a 30 s grid hits culmination;
        // adaptive stepping must drop back to 30 s below the geometric horizon and never skip it.
        var highCutoffPasses = await predictor.GetPassesAsync(
            IssEntry,
            London,
            highPass.MaxElevationUtc.AddMinutes(-20),
            highPass.MaxElevationUtc.AddMinutes(20),
            minimumElevationDeg: highCutoff);

        var matched = Assert.Single(highCutoffPasses);
        Assert.True(matched.MaxElevationDeg >= highCutoff);
        Assert.True(Math.Abs((highPass.MaxElevationUtc - matched.MaxElevationUtc).TotalSeconds) <= 35);
    }

    [Fact]
    public async Task BruteForcePassPredictor_windowed_search_hits_utcStart_grid_inside_short_window()
    {
        var predictor = new BruteForcePassPredictor();
        var scanStart = new DateTime(2026, 5, 23, 0, 0, 0, DateTimeKind.Utc);
        var allPasses = await predictor.GetPassesAsync(IssEntry, London, scanStart, scanStart.AddDays(5), minimumElevationDeg: 5);
        var highPass = allPasses.OrderByDescending(p => p.MaxElevationDeg).First();

        // High cutoff so the pass is only visible for ~10-15 s around highPass.MaxElevationUtc.
        var highCutoff = highPass.MaxElevationDeg - 1.5;
        var utcStart = highPass.MaxElevationUtc.AddMinutes(-20);
        var utcEnd = highPass.MaxElevationUtc.AddMinutes(20);

        var fullScan = await predictor.GetPassesAsync(IssEntry, London, utcStart, utcEnd, highCutoff);
        var expected = Assert.Single(fullScan);

        // Short window (~20.6 s) whose endpoints are both outside [AOS, LOS] while the
        // utcStart-anchored +20 min grid sample inside the window is visible.
        var winStart = highPass.MaxElevationUtc - TimeSpan.FromSeconds(10.3);
        var winEnd = highPass.MaxElevationUtc + TimeSpan.FromSeconds(10.3);
        Assert.True(winStart < expected.AosUtc);
        Assert.True(winEnd > expected.LosUtc);

        var windowed = await predictor.GetPassesOverlappingWindowsAsync(
            IssEntry, London, utcStart, utcEnd, highCutoff, [(winStart, winEnd)]);

        var actual = Assert.Single(windowed);
        Assert.True(Math.Abs((expected.AosUtc - actual.AosUtc).TotalSeconds) <= 2);
        Assert.True(Math.Abs((expected.LosUtc - actual.LosUtc).TotalSeconds) <= 2);
    }

    [Fact]
    public void PassPlanningViewModel_horizon_filter_excludes_passes_ending_after_plannerEnd()
    {
        var plannerEnd = new DateTime(2026, 5, 24, 12, 0, 0, DateTimeKind.Utc);
        var minDuration = TimeSpan.FromMinutes(2);

        var closedInside = new PassInfo
        {
            SatelliteName = "ISS",
            NoradId = "25544",
            AosUtc = plannerEnd.AddMinutes(-10),
            LosUtc = plannerEnd.AddMinutes(-1)
        };
        var straddlingEnd = new PassInfo
        {
            SatelliteName = "ISS",
            NoradId = "25544",
            AosUtc = plannerEnd.AddMinutes(-5),
            LosUtc = plannerEnd.AddMinutes(5)
        };
        var tooShort = new PassInfo
        {
            SatelliteName = "ISS",
            NoradId = "25544",
            AosUtc = plannerEnd.AddMinutes(-5),
            LosUtc = plannerEnd.AddMinutes(-4)
        };

        Assert.True(PassPlanningViewModel.IsPassWithinPlannerHorizon(closedInside, plannerEnd, minDuration));
        Assert.False(PassPlanningViewModel.IsPassWithinPlannerHorizon(straddlingEnd, plannerEnd, minDuration));
        Assert.False(PassPlanningViewModel.IsPassWithinPlannerHorizon(tooShort, plannerEnd, minDuration));
    }

    [Fact]
    public async Task BruteForcePassPredictor_windowed_search_includes_initial_probe_in_max_elevation_and_long_lookback()
    {
        var predictor = new BruteForcePassPredictor();
        var utcStart = new DateTime(2026, 5, 23, 0, 0, 0, DateTimeKind.Utc);

        // Part 1: Window starting right at culmination must include the initial probe's elevation.
        var issPasses = await predictor.GetPassesAsync(IssEntry, London, utcStart, utcStart.AddHours(24), minimumElevationDeg: 5);
        var issPass = issPasses.First(p => p.Duration > TimeSpan.FromMinutes(5));
        // Shift culmination probe off the AOS + k*30s grid by starting the window at MaxElevationUtc.
        var peakWinStart = issPass.MaxElevationUtc;
        var peakFound = await predictor.GetPassesOverlappingWindowsAsync(
            IssEntry,
            London,
            utcStart,
            utcStart.AddHours(24),
            minimumElevationDeg: 5,
            [(peakWinStart, issPass.LosUtc)]);
        var peakMatched = Assert.Single(peakFound);
        Assert.True(peakMatched.MaxElevationDeg >= issPass.MaxElevationDeg - 0.1);

        // Part 2: Long MEO pass (> 4 hours) observed > 3 hours after AOS must look back past 3h to true AOS.
        var meoEntry = new SatelliteCatalogEntry
        {
            Name = "MEO-TEST",
            NoradId = "99991",
            Line1 = "1 99991U 25001A   26141.00000000  .00000000  00000-0  00000-0 0  9990",
            Line2 = "2 99991  55.0000 100.0000 0005000  90.0000 270.0000  2.00560000    10"
        };
        var meoFull = await predictor.GetPassesAsync(meoEntry, London, utcStart, utcStart.AddHours(24), minimumElevationDeg: 5);
        var longPass = meoFull.First(p => p.Duration > TimeSpan.FromHours(4));
        var lateWinStart = longPass.AosUtc.AddHours(3.5);
        var meoWindowed = await predictor.GetPassesOverlappingWindowsAsync(
            meoEntry,
            London,
            utcStart,
            utcStart.AddHours(24),
            minimumElevationDeg: 5,
            [(lateWinStart, longPass.LosUtc)]);

        var meoMatched = Assert.Single(meoWindowed);
        Assert.True(
            Math.Abs((longPass.AosUtc - meoMatched.AosUtc).TotalSeconds) <= 2,
            $"Expected AOS near {longPass.AosUtc:O}, got {meoMatched.AosUtc:O}");
        Assert.True(Math.Abs((longPass.MaxElevationDeg - meoMatched.MaxElevationDeg)) <= 0.5);
    }

    [Fact]
    public async Task SunlightSegmentPredictor_parallel_long_range_is_contiguous_and_lock_free()
    {
        var propagator = new PublicOrbitToolsPropagator();
        propagator.LoadSatellite(IssEntry);
        var predictor = new SunlightSegmentPredictor(propagator);

        var utcStart = new DateTime(2026, 5, 23, 0, 0, 0, DateTimeKind.Utc);
        // Non-minute-aligned duration > 7 days to exercise parallel chunking + trailing partial interval.
        var duration = TimeSpan.FromDays(15) + TimeSpan.FromSeconds(37);
        var segments = await predictor.PredictAsync(IssEntry, utcStart, duration);

        // Must use dedicated local Orbit instances instead of contending on shared propagator.
        Assert.Equal(0, propagator.SatellitePositionEciCount);

        Assert.NotEmpty(segments);
        Assert.Equal(utcStart, segments[0].StartUtc, TimeSpan.FromSeconds(2));
        Assert.Equal(utcStart + duration, segments[^1].EndUtc, TimeSpan.FromSeconds(2));
        for (var i = 1; i < segments.Count; i++)
        {
            Assert.Equal(segments[i - 1].EndUtc, segments[i].StartUtc, TimeSpan.FromMilliseconds(500));
            Assert.NotEqual(segments[i - 1].IsSunlit, segments[i].IsSunlit);
        }
    }

    [Fact]
    public void SunlightSegmentPredictor_refines_transition_inside_non_aligned_trailing_interval()
    {
        var utcStart = new DateTime(2026, 5, 23, 0, 0, 0, DateTimeKind.Utc);
        var reference = SunlightSegmentPredictor.PredictRange(
            IssEntry, utcStart, utcStart.AddHours(3), CancellationToken.None);

        Assert.True(reference.Count >= 2);
        var transition = reference[0].EndUtc;

        // Pick a start time so a 60 s grid lands 35 s before the transition, and end 15 s after the
        // transition (total trailing partial interval = 50 s < 60 s).
        var start = transition - TimeSpan.FromMinutes(10) - TimeSpan.FromSeconds(35);
        var end = transition + TimeSpan.FromSeconds(15);

        var partial = SunlightSegmentPredictor.PredictRange(IssEntry, start, end, CancellationToken.None);

        Assert.Equal(2, partial.Count);
        Assert.True(
            Math.Abs((transition - partial[0].EndUtc).TotalSeconds) <= 2,
            $"Expected refined transition near {transition:O}, got {partial[0].EndUtc:O}");
        Assert.Equal(partial[0].EndUtc, partial[1].StartUtc);
        Assert.Equal(end, partial[1].EndUtc);
        Assert.NotEqual(partial[0].IsSunlit, partial[1].IsSunlit);
    }

    private sealed class CountingGroundGeometry : IGroundGeometry
    {
        public int TrackCalls { get; private set; }
        public int FootprintCalls { get; private set; }

        public IReadOnlyList<GeoCoordinate> GetGroundTrack(
            SatelliteCatalogEntry satellite, DateTime utcStart, DateTime utcEnd, TimeSpan step)
        {
            TrackCalls++;
            return [new GeoCoordinate(0, 0, 420), new GeoCoordinate(1, 1, 420)];
        }

        public IReadOnlyList<GeoCoordinate> GetFootprint(
            SatelliteCatalogEntry satellite, DateTime utc, double minimumElevationDeg)
        {
            FootprintCalls++;
            return [new GeoCoordinate(0, 0), new GeoCoordinate(1, 0), new GeoCoordinate(0, 1)];
        }
    }

    private sealed class SunSpy : ISunPositionCalculator
    {
        public int CallCount { get; private set; }
        public EciPosition GetPosition(DateTime utc)
        {
            CallCount++;
            return SunPositionCalculator.GetPosition(utc);
        }
    }

    private sealed class StubTleService(IReadOnlyList<SatelliteCatalogEntry> sats) : ITleService
    {
        public IReadOnlyList<SatelliteCatalogEntry> Catalog => sats;
        public DateTime? LastFetchedUtc => DateTime.UtcNow;
        public string CachePath => "";
        public TleCatalogLoadDiagnostics? LastLoadDiagnostics => null;
        public string ActiveSourceLabel => "Test";
        public IReadOnlyList<SatelliteCatalogEntry> GetEnabledSatellites(AppSettings settings) => sats;
        public Task EnsureLoadedAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task RefreshAsync(bool force = false, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public void InvalidateCatalog() { }
        public bool IsStale(int staleHours) => false;
    }

    private sealed class StubSettingsService : ISettingsService
    {
        public AppSettings Current { get; } = new() { GroundStation = London };
        public string? LoadError => null;
        public bool CanPersist => true;
        public string SettingsPath => "";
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
