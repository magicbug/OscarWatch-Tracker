using System.Diagnostics;
using OscarWatch.Core.Geo;
using OscarWatch.Core.Models;
using OscarWatch.Core.Orbit;
using OscarWatch.Core.Tle;

namespace OscarWatch.Core.Services;

public sealed class TrackingOrchestrator
{
    private readonly ISettingsService _settings;
    private readonly ITleService _tleService;
    private readonly IOrbitPropagator _propagator;
    private readonly IGroundGeometry _groundGeometry;
    private readonly IPassPredictor _passPredictor;
    private readonly ISunPositionCalculator _sunCalculator;
    private readonly ISatelliteDatabaseService? _satelliteDatabase;
    private readonly ITrackingDiagnostics _diagnostics;
    private readonly SatelliteVisualCache _visualCache = new();
    private readonly SatelliteVisualCache _operationalVisualCache = new();
    private readonly HashSet<string> _loggedLookAngleSkips = new(StringComparer.Ordinal);
    private readonly HashSet<string> _loggedStateSkips = new(StringComparer.Ordinal);
    private List<SatelliteCatalogEntry> _cachedEnabledSats = new();
    private int _lastNonFocusedRecomputeIndex;
    
    // Reusable collection for stale tracks to avoid allocation every 250ms
    private readonly List<(SatelliteCatalogEntry Sat, SatelliteVisualCache.Entry Cache, int Priority)> _staleTracksBuffer = new();

    // Sun position cache: sun moves ~0.004°/min, so 30-second cache is very effective.
    // Display and operational (includeVisuals: false) paths keep separate caches so map-time
    // scrubbing does not thrash the sun cache on every 250 ms tick.
    private EciPosition _cachedSunUnit;
    private bool _cachedSunUnitValid;
    private DateTime _cachedSunPositionUtc = DateTime.MinValue;
    private EciPosition _cachedOperationalSunUnit;
    private bool _cachedOperationalSunUnitValid;
    private DateTime _cachedOperationalSunPositionUtc = DateTime.MinValue;
    private static readonly TimeSpan SunCacheValidDuration = TimeSpan.FromSeconds(30);

    private List<SatelliteTrackState> _bufferA = new(32);
    private List<SatelliteTrackState> _bufferB = new(32);
    private bool _useBufferA = true;

    public TrackingOrchestrator(
        ISettingsService settings,
        ITleService tleService,
        IOrbitPropagator propagator,
        IGroundGeometry groundGeometry,
        IPassPredictor passPredictor,
        ITrackingDiagnostics? diagnostics = null,
        ISatelliteDatabaseService? satelliteDatabase = null,
        ISunPositionCalculator? sunCalculator = null)
    {
        _settings = settings;
        _tleService = tleService;
        _propagator = propagator;
        _groundGeometry = groundGeometry;
        _passPredictor = passPredictor;
        _diagnostics = diagnostics ?? NullTrackingDiagnostics.Instance;
        _satelliteDatabase = satelliteDatabase;
        _sunCalculator = sunCalculator ?? DefaultSunPositionCalculator.Instance;
    }

    public void ReloadEnabledSatellites()
    {
        _propagator.Clear();
        _visualCache.Clear();
        _operationalVisualCache.Clear();
        _staleTracksBuffer.Clear(); // Clear buffer to avoid retaining stale cache references
        _loggedLookAngleSkips.Clear();
        _loggedStateSkips.Clear();
        _bufferA.Clear();
        _bufferB.Clear();
        var sats = _tleService.GetEnabledSatellites(_settings.Current);
        _cachedEnabledSats = new List<SatelliteCatalogEntry>(sats);
        foreach (var sat in sats)
            _propagator.LoadSatellite(sat);
    }

    /// <summary>
    /// Adds a single satellite to the propagator and enabled list without clearing existing state.
    /// </summary>
    public void AddSatellite(SatelliteCatalogEntry satellite)
    {
        if (_propagator.HasSatellite(satellite.NoradId))
            return; // Already loaded

        _propagator.LoadSatellite(satellite);
        _cachedEnabledSats.Add(satellite);
    }

    /// <summary>
    /// Removes a single satellite from the propagator, visual cache, and enabled list without clearing other state.
    /// </summary>
    public void RemoveSatellite(string noradId)
    {
        _propagator.RemoveSatellite(noradId);
        _visualCache.Remove(noradId);
        _operationalVisualCache.Remove(noradId);
        _loggedLookAngleSkips.Remove(noradId);
        _loggedStateSkips.Remove(noradId);
        
        // Optimized: in-place removal instead of LINQ allocation
        for (int i = _cachedEnabledSats.Count - 1; i >= 0; i--)
        {
            if (_cachedEnabledSats[i].NoradId == noradId)
            {
                _cachedEnabledSats.RemoveAt(i);
                break; // Assuming unique NORAD IDs
            }
        }
    }

    /// <summary>Clears cached ground tracks and footprints (e.g. after map-time scrub).</summary>
    public void InvalidateVisualCache()
    {
        _visualCache.Clear();
        _operationalVisualCache.Clear();
        _staleTracksBuffer.Clear(); // Clear buffer to avoid retaining stale cache references
    }

    /// <summary>Gets normalized sun direction with caching. Sun moves ~0.004°/min so 30-second cache is effective.</summary>
    private bool TryGetCachedSunUnit(DateTime utc, bool operational, out EciPosition sunUnit)
    {
        if (operational)
        {
            if (_cachedOperationalSunPositionUtc == DateTime.MinValue
                || Math.Abs((utc - _cachedOperationalSunPositionUtc).TotalSeconds) > SunCacheValidDuration.TotalSeconds)
            {
                _cachedOperationalSunUnitValid = SatelliteIllumination.TryNormalizeSun(
                    _sunCalculator.GetPosition(utc), out _cachedOperationalSunUnit);
                _cachedOperationalSunPositionUtc = utc;
            }

            sunUnit = _cachedOperationalSunUnit;
            return _cachedOperationalSunUnitValid;
        }

        if (_cachedSunPositionUtc == DateTime.MinValue
            || Math.Abs((utc - _cachedSunPositionUtc).TotalSeconds) > SunCacheValidDuration.TotalSeconds)
        {
            _cachedSunUnitValid = SatelliteIllumination.TryNormalizeSun(
                _sunCalculator.GetPosition(utc), out _cachedSunUnit);
            _cachedSunPositionUtc = utc;
        }

        sunUnit = _cachedSunUnit;
        return _cachedSunUnitValid;
    }

    /// <summary>Propagates all enabled satellites at <paramref name="utc"/>. UI should use <see cref="ILiveTrackingService"/>.</summary>
    /// <param name="groundTrackNoradId">When set, ground track geometry is computed immediately for this NORAD id (map focus).</param>
    public IReadOnlyList<SatelliteTrackState> GetLiveStates(
        DateTime utc,
        string? groundTrackNoradId = null) =>
        GetLiveStatesCore(utc, groundTrackNoradId, includeNonFocusedVisuals: true);

    /// <summary>
    /// Operational live-now propagation for when the main map is time-scrubbed. Retains focused satellite
    /// visuals (footprint, ground track, heading) in a dedicated operational cache so live consumers such as
    /// <c>TerminalMapViewModel</c> stay intact while skipping non-focused visuals and avoiding display-cache thrashing.
    /// </summary>
    public IReadOnlyList<SatelliteTrackState> GetOperationalLiveStates(
        DateTime utc,
        string? focusedNoradId = null) =>
        GetLiveStatesCore(utc, focusedNoradId, includeNonFocusedVisuals: false);

    private IReadOnlyList<SatelliteTrackState> GetLiveStatesCore(
        DateTime utc,
        string? groundTrackNoradId,
        bool includeNonFocusedVisuals)
    {
        var site = _settings.Current.GroundStation;
        var sats = _cachedEnabledSats;
        var states = _useBufferA ? _bufferB : _bufferA;
        states.Clear();
        var hasSunUnit = TryGetCachedSunUnit(utc, operational: !includeNonFocusedVisuals, out var sunUnit);
        var visualCache = includeNonFocusedVisuals ? _visualCache : _operationalVisualCache;

        for (var enabledIndex = 0; enabledIndex < sats.Count; enabledIndex++)
        {
            var sat = sats[enabledIndex];
            if (!_propagator.HasSatellite(sat.NoradId))
                continue;

            try
            {
                var isFocusedTrack = !string.IsNullOrWhiteSpace(groundTrackNoradId)
                    && string.Equals(sat.NoradId, groundTrackNoradId, StringComparison.OrdinalIgnoreCase);

                LiveSatelliteGeometry geometry;
                try
                {
                    // Doppler / Satellite Link / frequency overlay only consume range rate for the
                    // focused sat. Skip observer ECI + range-rate maths for everyone else.
                    geometry = _propagator.GetLiveGeometry(sat.NoradId, site, utc, isFocusedTrack);
                }
                catch (Exception ex)
                {
                    if (_loggedStateSkips.Add(sat.NoradId))
                        _diagnostics.SatelliteStateSkipped(sat.NoradId, utc, ex);
                    continue;
                }

                // A propagator that returns a non-finite subpoint (instead of throwing) must not
                // be published. One such state blanks the whole map.
                if (!geometry.Subpoint.HasFinitePosition)
                {
                    if (_loggedStateSkips.Add(sat.NoradId))
                    {
                        _diagnostics.SatelliteStateSkipped(
                            sat.NoradId,
                            utc,
                            new InvalidOperationException("Satellite position is not finite."));
                    }

                    continue;
                }

                if (geometry.LookAngles is null && geometry.LookAnglesError is { } lookEx
                    && _loggedLookAngleSkips.Add(sat.NoradId))
                {
                    _diagnostics.LookAnglesSkipped(sat.NoradId, utc, lookEx);
                }

                var look = geometry.LookAngles;
                var subpoint = geometry.Subpoint;
                var satEci = geometry.Eci;
                var altKm = TleAltitude.ResolveAltitudeKm(subpoint.AltitudeKm, sat);
                var isSunlit = !hasSunUnit || SatelliteIllumination.IsSunlitWithUnitSun(satEci, sunUnit);

                // In operational mode (main map time-scrubbed), only the focused satellite's visuals
                // are needed (e.g. TerminalMapViewModel.TrackStates); skip all non-focused visuals.
                if (!includeNonFocusedVisuals && !isFocusedTrack)
                {
                    states.Add(new SatelliteTrackState
                    {
                        Name = ResolveDisplayName(sat),
                        NoradId = sat.NoradId,
                        PaletteIndex = enabledIndex,
                        Subpoint = subpoint,
                        AltitudeKm = altKm,
                        LookAngles = look,
                        MotionHeadingDeg = null,
                        GroundTrack = [],
                        NextOrbitGroundTrack = [],
                        Footprint = [],
                        FootprintRadiusDeg = 0,
                        IsSunlit = isSunlit
                    });
                    continue;
                }

                var cache = visualCache.GetOrAdd(sat.NoradId);

                double? motionHeadingDeg;
                if (visualCache.TryGetFreshMotionHeading(sat.NoradId, utc, out var cachedHeading))
                {
                    motionHeadingDeg = cachedHeading;
                }
                else
                {
                    motionHeadingDeg = TryEstimateMotionHeadingDeg(sat.NoradId, utc, subpoint);
                    cache.MotionHeadingDeg = motionHeadingDeg;
                    cache.MotionHeadingUtc = utc;
                }

                IReadOnlyList<GeoCoordinate> groundTrack = [];
                IReadOnlyList<GeoCoordinate> nextOrbitGroundTrack = [];
                if (!visualCache.TryGetFreshGroundTrack(sat.NoradId, utc, isFocusedTrack, out groundTrack))
                {
                    if (isFocusedTrack)
                    {
                        // Focused satellite: always recompute immediately
                        var periodMin = EstimatePeriodMinutes(sat);
                        var halfPeriod = TimeSpan.FromMinutes(periodMin / 2.0);
                        groundTrack = _groundGeometry.GetGroundTrack(
                            sat, utc - halfPeriod, utc + halfPeriod, TimeSpan.FromSeconds(60));
                        cache.GroundTrack = groundTrack;
                        cache.GroundTrackUtc = utc;

                        // Compute next orbit track (one period ahead) for overlay
                        var period = TimeSpan.FromMinutes(periodMin);
                        nextOrbitGroundTrack = _groundGeometry.GetGroundTrack(
                            sat, utc + halfPeriod, utc + halfPeriod + period, TimeSpan.FromSeconds(120));
                        cache.NextOrbitGroundTrack = nextOrbitGroundTrack;
                    }
                    else
                    {
                        // Non-focused: use stale cache as placeholder; recompute below with stagger
                        groundTrack = cache.GroundTrack;
                    }
                }
                else if (isFocusedTrack)
                {
                    nextOrbitGroundTrack = cache.NextOrbitGroundTrack;
                    if (nextOrbitGroundTrack.Count < 2)
                    {
                        // Next orbit not yet computed — compute it now
                        var periodMin = EstimatePeriodMinutes(sat);
                        var halfPeriod = TimeSpan.FromMinutes(periodMin / 2.0);
                        var period = TimeSpan.FromMinutes(periodMin);
                        nextOrbitGroundTrack = _groundGeometry.GetGroundTrack(
                            sat, utc + halfPeriod, utc + halfPeriod + period, TimeSpan.FromSeconds(120));
                        cache.NextOrbitGroundTrack = nextOrbitGroundTrack;
                    }
                }

                if (!visualCache.TryGetFreshFootprint(sat.NoradId, utc, out var footprint))
                {
                    var radiusDeg = FootprintGeometry.HorizonRadiusDeg(altKm, minimumElevationDeg: 0);
                    footprint = _groundGeometry.GetFootprintFromSubpoint(
                        sat, utc, subpoint, radiusDeg, minimumElevationDeg: 0);
                    cache.Footprint = footprint;
                    cache.FootprintUtc = utc;
                    cache.FootprintRadiusDeg = radiusDeg;
                }
                else if (cache.FootprintRadiusDeg <= 0)
                {
                    cache.FootprintRadiusDeg = FootprintGeometry.HorizonRadiusDeg(altKm, minimumElevationDeg: 0);
                }

                var footprintRadiusDeg = cache.FootprintRadiusDeg > 0
                    ? cache.FootprintRadiusDeg
                    : FootprintGeometry.EstimateRingRadiusDeg(subpoint, footprint);

                states.Add(new SatelliteTrackState
                {
                    Name = ResolveDisplayName(sat),
                    NoradId = sat.NoradId,
                    PaletteIndex = enabledIndex,
                    Subpoint = subpoint,
                    AltitudeKm = altKm,
                    LookAngles = look,
                    MotionHeadingDeg = motionHeadingDeg,
                    GroundTrack = groundTrack,
                    NextOrbitGroundTrack = nextOrbitGroundTrack,
                    Footprint = footprint,
                    FootprintRadiusDeg = footprintRadiusDeg,
                    IsSunlit = isSunlit
                });
            }
            catch (Exception ex)
            {
                if (_loggedStateSkips.Add(sat.NoradId))
                    _diagnostics.SatelliteStateSkipped(sat.NoradId, utc, ex);
            }
        }

        if (!includeNonFocusedVisuals)
        {
            _useBufferA = !_useBufferA;
            return states;
        }

        // Staggered non-focused ground track recomputation: max 2 per tick, 20ms timeout.
        // Prefer above-horizon satellites so visible tracks stay fresh.
        _staleTracksBuffer.Clear();
        foreach (var sat in sats)
        {
            if (!_propagator.HasSatellite(sat.NoradId))
                continue;
            if (string.Equals(sat.NoradId, groundTrackNoradId, StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrWhiteSpace(groundTrackNoradId))
                continue;
            if (!_visualCache.TryGetFreshGroundTrack(sat.NoradId, utc, isFocused: false, out _))
            {
                LookAngles? look = null;
                for (var si = 0; si < states.Count; si++)
                {
                    if (states[si].NoradId == sat.NoradId)
                    {
                        look = states[si].LookAngles;
                        break;
                    }
                }

                _staleTracksBuffer.Add((sat, _visualCache.GetOrAdd(sat.NoradId), GroundTrackRebuildPriority(look)));
            }
        }

        if (_staleTracksBuffer.Count > 0)
        {
            var sw = Stopwatch.StartNew();
            var recomputedCount = 0;
            var preferredPriority = MinStalePriority(_staleTracksBuffer);
            var preferredCount = CountStaleWithPriority(_staleTracksBuffer, preferredPriority);
            var startIndex = preferredCount > 0
                ? _lastNonFocusedRecomputeIndex % preferredCount
                : 0;
            var preferredSeen = 0;

            for (var i = 0; i < _staleTracksBuffer.Count && recomputedCount < 2; i++)
            {
                if (sw.ElapsedMilliseconds >= 20)
                    break;

                // Walk preferred-priority entries in round-robin order first.
                var idx = FindNthStaleWithPriority(
                    _staleTracksBuffer, preferredPriority, (startIndex + preferredSeen) % preferredCount);
                preferredSeen++;
                if (idx < 0)
                    break;

                var (staleSat, staleCache, _) = _staleTracksBuffer[idx];

                var periodMin = EstimatePeriodMinutes(staleSat);
                var halfPeriod = TimeSpan.FromMinutes(periodMin / 2.0);
                var track = _groundGeometry.GetGroundTrack(
                    staleSat, utc - halfPeriod, utc + halfPeriod, TimeSpan.FromSeconds(120));
                staleCache.GroundTrack = track;
                staleCache.GroundTrackUtc = utc;

                // Update the corresponding state in the buffer
                for (var si = 0; si < states.Count; si++)
                {
                    if (states[si].NoradId == staleSat.NoradId)
                    {
                        var s = states[si];
                        states[si] = new SatelliteTrackState
                        {
                            Name = s.Name,
                            NoradId = s.NoradId,
                            PaletteIndex = s.PaletteIndex,
                            Subpoint = s.Subpoint,
                            AltitudeKm = s.AltitudeKm,
                            LookAngles = s.LookAngles,
                            MotionHeadingDeg = s.MotionHeadingDeg,
                            GroundTrack = track,
                            NextOrbitGroundTrack = s.NextOrbitGroundTrack,
                            Footprint = s.Footprint,
                            FootprintRadiusDeg = s.FootprintRadiusDeg,
                            IsSunlit = s.IsSunlit
                        };
                        break;
                    }
                }

                recomputedCount++;
            }

            _lastNonFocusedRecomputeIndex = preferredCount > 0
                ? (startIndex + recomputedCount) % preferredCount
                : 0;
        }

        _useBufferA = !_useBufferA;
        return states;
    }

    /// <summary>0 = above horizon (rebuild first); 1 = below / unknown.</summary>
    internal static int GroundTrackRebuildPriority(LookAngles? look)
        => look is { ElevationDeg: >= 0 } ? 0 : 1;

    private static int MinStalePriority(
        List<(SatelliteCatalogEntry Sat, SatelliteVisualCache.Entry Cache, int Priority)> buffer)
    {
        var min = int.MaxValue;
        for (var i = 0; i < buffer.Count; i++)
        {
            if (buffer[i].Priority < min)
                min = buffer[i].Priority;
        }

        return min;
    }

    private static int CountStaleWithPriority(
        List<(SatelliteCatalogEntry Sat, SatelliteVisualCache.Entry Cache, int Priority)> buffer,
        int priority)
    {
        var count = 0;
        for (var i = 0; i < buffer.Count; i++)
        {
            if (buffer[i].Priority == priority)
                count++;
        }

        return count;
    }

    private static int FindNthStaleWithPriority(
        List<(SatelliteCatalogEntry Sat, SatelliteVisualCache.Entry Cache, int Priority)> buffer,
        int priority,
        int n)
    {
        var seen = 0;
        for (var i = 0; i < buffer.Count; i++)
        {
            if (buffer[i].Priority != priority)
                continue;
            if (seen == n)
                return i;
            seen++;
        }

        return -1;
    }

    private double? TryEstimateMotionHeadingDeg(string noradId, DateTime utc, GeoCoordinate subpoint)
    {
        try
        {
            var ahead = _propagator.GetSubpoint(noradId, utc.AddSeconds(45));
            return SphericalGeo.InitialBearingDeg(
                subpoint.LatitudeDeg,
                subpoint.LongitudeDeg,
                ahead.LatitudeDeg,
                EquirectangularProjection.NormalizeLongitudeNear(ahead.LongitudeDeg, subpoint.LongitudeDeg));
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Compass azimuth a few seconds ahead for rotator north-wrap lookahead.</summary>
    public IReadOnlyList<SkyPlotPathPoint> BuildSkyPlotPassPath(PassInfo pass, GroundStation site)
    {
        if (!_propagator.HasSatellite(pass.NoradId))
            return [];

        return SkyPlotPathBuilder.Build(pass, _propagator, site, _settings.Current.MinimumElevationDeg);
    }

    public double? TryGetAheadAzimuthDeg(string noradId, double secondsAhead = 3.0)
    {
        if (!_propagator.HasSatellite(noradId))
            return null;

        try
        {
            var look = _propagator.GetLookAngles(
                noradId,
                _settings.Current.GroundStation,
                DateTime.UtcNow.AddSeconds(secondsAhead),
                includeRangeRate: false);
            return look.AzimuthDeg;
        }
        catch (Exception ex)
        {
            if (_loggedLookAngleSkips.Add(noradId))
                _diagnostics.LookAnglesSkipped(noradId, DateTime.UtcNow.AddSeconds(secondsAhead), ex);
            return null;
        }
    }

    public Task<IReadOnlyList<PassInfo>> GetUpcomingPassesAsync(CancellationToken cancellationToken = default)
    {
        var s = _settings.Current;
        return GetPassesAsync(
            s.GroundStation,
            s.MinimumElevationDeg,
            s.PassPredictionHours,
            s.UpcomingPassesMinDurationMinutes,
            cancellationToken);
    }

    public async Task<IReadOnlyList<PassInfo>> GetPassesAsync(
        GroundStation site,
        double minimumElevationDeg,
        int predictionHours,
        int minimumDurationMinutes,
        CancellationToken cancellationToken = default)
    {
        var utcStart = DateTime.UtcNow;
        var utcEnd = utcStart.AddHours(predictionHours);
        var minDuration = TimeSpan.FromMinutes(Math.Max(0, minimumDurationMinutes));

        var sats = _tleService.GetEnabledSatellites(_settings.Current);
        var perSatPasses = await PredictSatellitesBoundedAsync(
            sats,
            (sat, ct) => _passPredictor.GetPassesAsync(sat, site, utcStart, utcEnd, minimumElevationDeg, ct),
            cancellationToken).ConfigureAwait(false);

        var passes = perSatPasses
            .SelectMany(list => list)
            .Where(p => p.Duration >= minDuration)
            .Select(ApplyDisplayName)
            .OrderBy(p => p.AosUtc)
            .ToList();
        StampPaletteIndices(sats, passes);
        return passes;
    }

    public Task<IReadOnlyList<MutualPassInfo>> GetMutualPassesAsync(
        GroundStation localSite,
        GroundStation remoteSite,
        double minimumElevationDeg,
        int predictionHours,
        int minimumPassDurationMinutes,
        int minimumMutualDurationMinutes,
        CancellationToken cancellationToken = default)
    {
        var utcStart = DateTime.UtcNow;
        return GetMutualPassesAsync(
            localSite,
            remoteSite,
            minimumElevationDeg,
            utcStart,
            utcStart.AddHours(predictionHours),
            minimumPassDurationMinutes,
            minimumMutualDurationMinutes,
            cancellationToken);
    }

    public async Task<IReadOnlyList<MutualPassInfo>> GetMutualPassesAsync(
        GroundStation localSite,
        GroundStation remoteSite,
        double minimumElevationDeg,
        DateTime utcStart,
        DateTime utcEnd,
        int minimumPassDurationMinutes,
        int minimumMutualDurationMinutes,
        CancellationToken cancellationToken = default)
    {
        var minPassDuration = TimeSpan.FromMinutes(Math.Max(0, minimumPassDurationMinutes));
        var minMutualDuration = TimeSpan.FromMinutes(Math.Max(0, minimumMutualDurationMinutes));

        var sats = _tleService.GetEnabledSatellites(_settings.Current);

        // Predict local passes first, then query remote visibility only across windows where the
        // satellite is actually above the local horizon (eliminates ~95% of remote LEO propagation).
        var localPerSat = await PredictSatellitesBoundedAsync(
            sats,
            (sat, ct) => _passPredictor.GetPassesAsync(sat, localSite, utcStart, utcEnd, minimumElevationDeg, ct),
            cancellationToken).ConfigureAwait(false);

        var localPasses = new List<PassInfo>();
        var remoteJobs = new List<(SatelliteCatalogEntry Sat, List<(DateTime StartUtc, DateTime EndUtc)> Windows)>();

        for (var i = 0; i < sats.Count; i++)
        {
            var satLocal = localPerSat[i];
            if (satLocal.Count == 0)
                continue;

            List<(DateTime StartUtc, DateTime EndUtc)>? windows = null;
            for (var p = 0; p < satLocal.Count; p++)
            {
                var pass = satLocal[p];
                if (pass.Duration < minPassDuration)
                    continue;

                ApplyDisplayName(pass);
                localPasses.Add(pass);
                windows ??= new List<(DateTime StartUtc, DateTime EndUtc)>();
                windows.Add((pass.AosUtc, pass.LosUtc));
            }

            if (windows is not null)
                remoteJobs.Add((sats[i], windows));
        }

        StampPaletteIndices(sats, localPasses);

        if (remoteJobs.Count == 0)
            return [];

        var remotePerSat = await PredictSatellitesBoundedAsync(
            remoteJobs,
            (job, ct) => _passPredictor.GetPassesOverlappingWindowsAsync(
                job.Sat, remoteSite, utcStart, utcEnd, minimumElevationDeg, job.Windows, ct),
            cancellationToken).ConfigureAwait(false);

        var remotePasses = remotePerSat
            .SelectMany(list => list)
            .Where(p => p.Duration >= minPassDuration)
            .Select(ApplyDisplayName)
            .ToList();
        StampPaletteIndices(sats, remotePasses);

        return MutualPassFinder.FindOverlaps(localPasses, remotePasses, minMutualDuration)
            .Select(ApplyDisplayName)
            .ToList();
    }

    private static async Task<IReadOnlyList<PassInfo>[]> PredictSatellitesBoundedAsync<TItem>(
        IReadOnlyList<TItem> items,
        Func<TItem, CancellationToken, Task<IReadOnlyList<PassInfo>>> predict,
        CancellationToken cancellationToken)
    {
        var results = new IReadOnlyList<PassInfo>[items.Count];
        for (var i = 0; i < results.Length; i++)
            results[i] = [];

        if (items.Count == 0)
            return results;

        var maxParallelism = Math.Max(1, Environment.ProcessorCount - 1);
        using var gate = new SemaphoreSlim(maxParallelism, maxParallelism);
        var tasks = new Task[items.Count];

        for (var i = 0; i < items.Count; i++)
        {
            var index = i;
            var item = items[i];
            tasks[index] = RunOneAsync(index, item);
        }

        await Task.WhenAll(tasks).ConfigureAwait(false);
        return results;

        async Task RunOneAsync(int index, TItem item)
        {
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                results[index] = await predict(item, cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                // Preserve partial results when an individual satellite fails prediction.
            }
            finally
            {
                gate.Release();
            }
        }
    }

    private string ResolveDisplayName(SatelliteCatalogEntry sat) =>
        SatelliteDisplayName.Resolve(sat.Name, sat.NoradId, _satelliteDatabase);

    private static void StampPaletteIndices(IReadOnlyList<SatelliteCatalogEntry> enabled, IEnumerable<PassInfo> passes)
    {
        var indexByNorad = new Dictionary<string, int>(enabled.Count, StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < enabled.Count; i++)
        {
            var id = enabled[i].NoradId;
            if (!string.IsNullOrEmpty(id))
                indexByNorad.TryAdd(id, i);
        }

        foreach (var pass in passes)
        {
            if (indexByNorad.TryGetValue(pass.NoradId, out var index))
                pass.PaletteIndex = index;
        }
    }

    private PassInfo ApplyDisplayName(PassInfo pass)
    {
        pass.SatelliteName = SatelliteDisplayName.Resolve(pass.SatelliteName, pass.NoradId, _satelliteDatabase);
        return pass;
    }

    private MutualPassInfo ApplyDisplayName(MutualPassInfo pass)
    {
        pass.SatelliteName = SatelliteDisplayName.Resolve(pass.SatelliteName, pass.NoradId, _satelliteDatabase);
        ApplyDisplayName(pass.LocalPass);
        ApplyDisplayName(pass.RemotePass);
        return pass;
    }

    private static double EstimatePeriodMinutes(SatelliteCatalogEntry sat)
    {
        if (!TleOrbitalSanity.TryReadLine2Elements(sat.Line2, out _, out _, out var meanMotion)
            || meanMotion <= 0)
            return 90;

        return 1440.0 / meanMotion;
    }
}
