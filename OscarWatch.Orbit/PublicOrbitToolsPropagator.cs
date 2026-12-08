using System.Collections.Concurrent;
using OscarWatch.Core.Models;
using OscarWatch.Core.Orbit;

namespace OscarWatch.Orbit;

public sealed class PublicOrbitToolsPropagator : IOrbitPropagator
{
    private const int MaxCachedSitesPerThread = 64;

    private readonly ConcurrentDictionary<string, SatelliteEntry> _satellites = new(StringComparer.Ordinal);
    private readonly ThreadLocal<ThreadSiteCache> _siteCache = new(() => new ThreadSiteCache());
    private int _siteCacheGeneration;
    private long _satellitePositionEciCount;
    private long _rangeRateComputationCount;

    /// <summary>Test hook: number of satellite <c>PositionEci</c> evaluations.</summary>
    internal long SatellitePositionEciCount => Interlocked.Read(ref _satellitePositionEciCount);

    /// <summary>Test hook: number of observer/satellite range-rate evaluations.</summary>
    internal long RangeRateComputationCount => Interlocked.Read(ref _rangeRateComputationCount);

    public IReadOnlyCollection<string> LoadedNoradIds => _satellites.Keys.ToArray();

    public void LoadSatellite(SatelliteCatalogEntry entry)
    {
        _satellites[entry.NoradId] = new SatelliteEntry(entry, OrbitToolsMapping.CreateOrbit(entry));
    }

    public void RemoveSatellite(string noradId)
    {
        _satellites.TryRemove(noradId, out _);
    }

    public void Clear()
    {
        _satellites.Clear();
        Interlocked.Increment(ref _siteCacheGeneration);
        Interlocked.Exchange(ref _satellitePositionEciCount, 0);
        Interlocked.Exchange(ref _rangeRateComputationCount, 0);
    }

    public bool HasSatellite(string noradId) => _satellites.ContainsKey(noradId);

    public GeoCoordinate GetSubpoint(string noradId, DateTime utc)
    {
        var entry = GetEntry(noradId);
        lock (entry.Gate)
        {
            var (_, subpoint) = PropagateWithSubpointUnlocked(entry.Orbit, utc);
            return subpoint;
        }
    }

    public EciPosition GetEciPosition(string noradId, DateTime utc)
    {
        var entry = GetEntry(noradId);
        lock (entry.Gate)
        {
            return OrbitToolsMapping.ToEciPosition(PropagateEciUnlocked(entry.Orbit, utc));
        }
    }

    public LookAngles GetLookAngles(string noradId, GroundStation site, DateTime utc) =>
        GetLookAngles(noradId, site, utc, includeRangeRate: true);

    public LookAngles GetLookAngles(string noradId, GroundStation site, DateTime utc, bool includeRangeRate)
    {
        var entry = GetEntry(noradId);
        var groundSite = GetOrCreateSiteForCurrentThread(site);
        lock (entry.Gate)
        {
            var satEci = PropagateEciUnlocked(entry.Orbit, utc);
            var topo = groundSite.GetLookAngle(satEci);
            if (!double.IsFinite(topo.AzimuthDeg)
                || !double.IsFinite(topo.ElevationDeg)
                || !double.IsFinite(topo.Range))
                throw new Zeptomoby.OrbitTools.DecayException();

            var rangeRate = includeRangeRate
                ? ComputeRangeRateKmPerSec(groundSite, satEci, utc)
                : 0;
            return OrbitToolsMapping.ToLookAngles(topo, rangeRate);
        }
    }

    /// <inheritdoc />
    public LiveSatelliteGeometry GetLiveGeometry(
        string noradId,
        GroundStation site,
        DateTime utc,
        bool includeRangeRate = true)
    {
        var entry = GetEntry(noradId);
        var groundSite = GetOrCreateSiteForCurrentThread(site);
        lock (entry.Gate)
        {
            // One SGP4 evaluation and one geodetic conversion shared by look angles, subpoint, and ECI.
            var (satEci, subpoint) = PropagateWithSubpointUnlocked(entry.Orbit, utc);
            var eci = OrbitToolsMapping.ToEciPosition(satEci);

            LookAngles? look = null;
            Exception? lookError = null;
            try
            {
                var topo = groundSite.GetLookAngle(satEci);
                var rangeRate = includeRangeRate
                    ? ComputeRangeRateKmPerSec(groundSite, satEci, utc)
                    : 0;
                look = OrbitToolsMapping.ToLookAngles(topo, rangeRate);
            }
            catch (Exception ex)
            {
                // Preserve TrackingOrchestrator behaviour: look stays null; subpoint/ECI remain.
                lookError = ex;
            }

            return new LiveSatelliteGeometry(look, subpoint, eci, lookError);
        }
    }

    private Zeptomoby.OrbitTools.Site GetOrCreateSiteForCurrentThread(GroundStation site)
    {
        var cache = _siteCache.Value!;
        var generation = Volatile.Read(ref _siteCacheGeneration);
        if (cache.Generation != generation)
        {
            cache.Sites.Clear();
            cache.Generation = generation;
        }

        var key = (
            Math.Round(site.LatitudeDeg, 6),
            Math.Round(site.LongitudeDeg, 6),
            Math.Round(site.AltitudeKm, 6));

        if (!cache.Sites.TryGetValue(key, out var groundSite))
        {
            if (cache.Sites.Count >= MaxCachedSitesPerThread)
                cache.Sites.Clear();

            groundSite = OrbitToolsMapping.CreateSite(site);
            cache.Sites[key] = groundSite;
        }

        return groundSite;
    }

    private double ComputeRangeRateKmPerSec(
        Zeptomoby.OrbitTools.Site groundSite,
        Zeptomoby.OrbitTools.EciTime satEci,
        DateTime utc)
    {
        try
        {
            Interlocked.Increment(ref _rangeRateComputationCount);
            var obsEci = groundSite.PositionEci(utc);
            return RangeRateCalculator.ComputeKmPerSec(satEci, obsEci);
        }
        catch
        {
            return 0;
        }
    }

    /// <summary>
    /// One SGP4 evaluation. A decayed element set sometimes comes back as a non-finite
    /// position instead of <see cref="Zeptomoby.OrbitTools.DecayException"/>. Callers already
    /// skip that exception, so a non-finite position is reported the same way.
    /// </summary>
    private Zeptomoby.OrbitTools.EciTime PropagateEciUnlocked(Zeptomoby.OrbitTools.Orbit orbit, DateTime utc)
    {
        Interlocked.Increment(ref _satellitePositionEciCount);
        var eci = orbit.PositionEci(utc);
        var x = eci.Position.X;
        var y = eci.Position.Y;
        var z = eci.Position.Z;
        if (!double.IsFinite(x)
            || !double.IsFinite(y)
            || !double.IsFinite(z)
            || (x == 0 && y == 0 && z == 0))
            throw new Zeptomoby.OrbitTools.DecayException();

        return eci;
    }

    private (Zeptomoby.OrbitTools.EciTime Eci, GeoCoordinate Subpoint) PropagateWithSubpointUnlocked(
        Zeptomoby.OrbitTools.Orbit orbit,
        DateTime utc)
    {
        var eci = PropagateEciUnlocked(orbit, utc);
        var geo = OrbitToolsMapping.ToGeoCoordinate(eci);
        if (!geo.HasFinitePosition || !double.IsFinite(geo.AltitudeKm))
            throw new Zeptomoby.OrbitTools.DecayException();

        return (eci, geo);
    }

    private SatelliteEntry GetEntry(string noradId)
    {
        if (!_satellites.TryGetValue(noradId, out var entry))
            throw new KeyNotFoundException($"Satellite {noradId} not loaded.");
        return entry;
    }

    private sealed class SatelliteEntry(SatelliteCatalogEntry entry, Zeptomoby.OrbitTools.Orbit orbit)
    {
        public readonly object Gate = new();
        public SatelliteCatalogEntry Entry { get; } = entry;
        public Zeptomoby.OrbitTools.Orbit Orbit { get; } = orbit;
    }

    private sealed class ThreadSiteCache
    {
        public int Generation;
        public readonly Dictionary<(double, double, double), Zeptomoby.OrbitTools.Site> Sites = new();
    }
}
