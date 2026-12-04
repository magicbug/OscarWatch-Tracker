using OscarWatch.Core.Geo;
using OscarWatch.Core.Models;
using OscarWatch.Core.Orbit;
using OscarWatch.Core.Services;
using OscarWatch.Orbit;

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
    public void TrackingOrchestrator_operational_path_preserves_display_visual_and_sun_caches()
    {
        var propagator = new PublicOrbitToolsPropagator();
        var geometry = new CountingGroundGeometry();
        var sunSpy = new SunSpy();
        var orchestrator = new TrackingOrchestrator(
            new StubSettingsService(),
            new StubTleService([IssEntry]),
            propagator,
            geometry,
            new BruteForcePassPredictor(),
            diagnostics: null,
            satelliteDatabase: null,
            sunCalculator: sunSpy);
        orchestrator.ReloadEnabledSatellites();

        var trackingUtc = new DateTime(2026, 5, 23, 12, 0, 0, DateTimeKind.Utc);
        var displayUtc = trackingUtc.AddMinutes(45);

        // First display + operational pair populates display visual cache and both sun caches.
        var display1 = orchestrator.GetLiveStates(displayUtc, IssEntry.NoradId, includeVisuals: true);
        var op1 = orchestrator.GetLiveStates(trackingUtc, IssEntry.NoradId, includeVisuals: false);
        Assert.Single(display1);
        Assert.Single(op1);
        Assert.NotEmpty(display1[0].Footprint);
        Assert.Empty(op1[0].Footprint);
        Assert.Empty(op1[0].GroundTrack);

        var tracksAfterFirst = geometry.TrackCalls;
        var footprintsAfterFirst = geometry.FootprintCalls;
        var sunCallsAfterFirst = sunSpy.CallCount;
        Assert.Equal(2, sunCallsAfterFirst); // 1 display + 1 operational

        // Next 250 ms tick: operational call must NOT evict display visual or sun caches.
        _ = orchestrator.GetLiveStates(displayUtc.AddMilliseconds(250), IssEntry.NoradId, includeVisuals: true);
        _ = orchestrator.GetLiveStates(trackingUtc.AddMilliseconds(250), IssEntry.NoradId, includeVisuals: false);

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
    }

    [Fact]
    public async Task SunlightSegmentPredictor_parallel_long_range_is_contiguous_and_lock_free()
    {
        var propagator = new PublicOrbitToolsPropagator();
        propagator.LoadSatellite(IssEntry);
        var predictor = new SunlightSegmentPredictor(propagator);

        var utcStart = new DateTime(2026, 5, 23, 0, 0, 0, DateTimeKind.Utc);
        var duration = TimeSpan.FromDays(30);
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
