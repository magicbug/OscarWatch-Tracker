using OscarWatch.Core.Models;
using OscarWatch.Core.Orbit;
using OscarWatch.Core.Services;
using OscarWatch.Orbit;
using Zeptomoby.OrbitTools;

namespace OscarWatch.Tests;

/// <summary>
/// A decayed element set can come back as a non-finite position instead of
/// <see cref="DecayException"/>. That position must be dropped, and the other satellites kept.
/// </summary>
public sealed class DecayedSatelliteTests
{
    private static readonly DateTime DecayedUtc = new(2026, 11, 30, 10, 37, 0, DateTimeKind.Utc);

    private static SatelliteCatalogEntry ArcticSat => new()
    {
        Name = "ArcticSat-1",
        NoradId = "61762",
        Line1 = "1 61762U 24199AD  26165.34303744 0.07242378  25559-5  25151-3 0 09996",
        Line2 = "2 61762  97.2729  49.6147 0010303 244.1546 115.8695 16.47295417137679"
    };

    private static SatelliteCatalogEntry Iss => new()
    {
        Name = "ISS (ZARYA)",
        NoradId = "25544",
        Line1 = "1 25544U 98067A   25205.51782528  .00016717  00000+0  10270-3 0  9993",
        Line2 = "2 25544  51.6416 247.4627 0006703 130.5360 325.0288 15.50415322908603"
    };

    [Fact]
    public void Decayed_position_is_reported_as_decay()
    {
        var propagator = new PublicOrbitToolsPropagator();
        propagator.LoadSatellite(ArcticSat);

        var atEpoch = propagator.GetSubpoint(ArcticSat.NoradId, new DateTime(2026, 6, 14, 8, 13, 58, DateTimeKind.Utc));
        Assert.True(atEpoch.HasFinitePosition);

        Assert.Throws<DecayException>(() => propagator.GetSubpoint(ArcticSat.NoradId, DecayedUtc));
        Assert.Throws<DecayException>(() =>
            propagator.GetLiveGeometry(ArcticSat.NoradId, new GroundStation(), DecayedUtc));
    }

    [Fact]
    public void Decayed_satellite_has_no_footprint_or_ground_track_to_draw()
    {
        var propagator = new PublicOrbitToolsPropagator();
        propagator.LoadSatellite(ArcticSat);
        var geometry = new SampledGroundGeometry(propagator);

        Assert.Empty(geometry.GetFootprint(ArcticSat, DecayedUtc, minimumElevationDeg: 0));

        var track = geometry.GetGroundTrack(
            ArcticSat,
            DecayedUtc.AddMinutes(-10),
            DecayedUtc.AddMinutes(10),
            TimeSpan.FromMinutes(2));
        Assert.NotEmpty(track);
        Assert.All(track, point => Assert.False(point.HasFinitePosition));
    }

    [Fact]
    public void Live_states_keep_healthy_satellites_when_one_has_decayed()
    {
        var propagator = new PublicOrbitToolsPropagator();
        var orchestrator = new TrackingOrchestrator(
            new TestSettingsService(),
            new StubTleService([Iss, ArcticSat]),
            propagator,
            new SampledGroundGeometry(propagator),
            new NullPassPredictor());
        orchestrator.ReloadEnabledSatellites();

        var states = orchestrator.GetLiveStates(DecayedUtc);

        var state = Assert.Single(states);
        Assert.Equal(Iss.NoradId, state.NoradId);
        Assert.True(state.Subpoint.HasFinitePosition);
    }

    [Fact]
    public void Non_finite_subpoint_is_omitted_even_when_the_propagator_does_not_throw()
    {
        var orchestrator = new TrackingOrchestrator(
            new TestSettingsService(),
            new StubTleService([Iss, ArcticSat]),
            new NanSubpointPropagator(),
            new EmptyGroundGeometry(),
            new NullPassPredictor());
        orchestrator.ReloadEnabledSatellites();

        var states = orchestrator.GetLiveStates(DecayedUtc);

        var state = Assert.Single(states);
        Assert.Equal(Iss.NoradId, state.NoradId);
    }

    [Fact]
    public void Polar_plot_of_a_decayed_satellite_does_not_throw()
    {
        var propagator = new PublicOrbitToolsPropagator();
        propagator.LoadSatellite(ArcticSat);
        var pass = new PassInfo
        {
            SatelliteName = ArcticSat.Name,
            NoradId = ArcticSat.NoradId,
            AosUtc = DecayedUtc,
            LosUtc = DecayedUtc.AddMinutes(10),
            MaxElevationUtc = DecayedUtc.AddMinutes(5)
        };

        var plot = PassPolarPlotBuilder.Build(
            ArcticSat,
            propagator,
            new GroundStation(),
            pass,
            useFullPass: true,
            pass.AosUtc,
            pass.LosUtc,
            includeMutualMarkers: false);

        Assert.Empty(plot.Samples);
    }

    private sealed class NanSubpointPropagator : IOrbitPropagator
    {
        public IReadOnlyCollection<string> LoadedNoradIds { get; } = [Iss.NoradId, ArcticSat.NoradId];

        public void Clear() { }
        public void LoadSatellite(SatelliteCatalogEntry entry) { }
        public void RemoveSatellite(string noradId) { }
        public bool HasSatellite(string noradId) => true;

        public GeoCoordinate GetSubpoint(string noradId, DateTime utc) =>
            noradId == ArcticSat.NoradId ? new GeoCoordinate(double.NaN, double.NaN, double.NaN) : new(10, 20, 420);

        public EciPosition GetEciPosition(string noradId, DateTime utc) => new(6800, 0, 0);

        public LookAngles GetLookAngles(string noradId, GroundStation site, DateTime utc) =>
            new(AzimuthDeg: 90, ElevationDeg: 20, RangeKm: 800);
    }

    private sealed class EmptyGroundGeometry : IGroundGeometry
    {
        public IReadOnlyList<GeoCoordinate> GetGroundTrack(
            SatelliteCatalogEntry satellite, DateTime utcStart, DateTime utcEnd, TimeSpan step) => [];

        public IReadOnlyList<GeoCoordinate> GetFootprint(
            SatelliteCatalogEntry satellite, DateTime utc, double minimumElevationDeg) => [];
    }

    private sealed class StubTleService(IReadOnlyList<SatelliteCatalogEntry> satellites) : ITleService
    {
        public IReadOnlyList<SatelliteCatalogEntry> Catalog => satellites;
        public DateTime? LastFetchedUtc => DecayedUtc;
        public string CachePath => Path.Combine(Path.GetTempPath(), "decayed-sat-test");
        public TleCatalogLoadDiagnostics? LastLoadDiagnostics => null;
        public string ActiveSourceLabel => "test";
        public IReadOnlyList<SatelliteCatalogEntry> GetEnabledSatellites(AppSettings settings) => satellites;
        public Task EnsureLoadedAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task RefreshAsync(bool force = false, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public void InvalidateCatalog() { }
        public bool IsStale(int staleHours) => false;
    }

    private sealed class NullPassPredictor : IPassPredictor
    {
        public Task<IReadOnlyList<PassInfo>> GetPassesAsync(
            SatelliteCatalogEntry satellite,
            GroundStation site,
            DateTime utcStart,
            DateTime utcEnd,
            double minimumElevationDeg,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<PassInfo>>([]);
    }

    private sealed class TestSettingsService : ISettingsService
    {
        public AppSettings Current { get; } = new();
        public string? LoadError => null;
        public bool CanPersist => true;
        public string SettingsPath { get; } = Path.Combine(Path.GetTempPath(), "decayed-sat-test.json");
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
