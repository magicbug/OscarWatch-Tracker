using CosineKitty;
using OscarWatch.Core.Models;

namespace OscarWatch.Core.Eme;

/// <summary>Builds multi-day EME planner outlooks and ranked windows off the UI thread.</summary>
public static class EmePlannerCompute
{
    public static readonly int[] AllowedRangeDays = [14, 30, 90];

    private static readonly TimeSpan ElevationStep = TimeSpan.FromMinutes(5);

    public static EmePlannerPlan Build(
        StationPosition home,
        EmeDxStation? dx,
        MoonVisibilityRule homeRule,
        MoonVisibilityRule dxRule,
        HorizonMask? homeMask,
        int rangeDays,
        double frequencyMHz,
        double? beamwidthDeg,
        bool useHorizonMask,
        double solarFluxSfu,
        bool circularPolarisation,
        DateTime startUtc,
        CancellationToken cancellationToken = default)
    {
        rangeDays = AllowedRangeDays.Contains(rangeDays) ? rangeDays : 14;
        var rangeStart = DateTime.SpecifyKind(startUtc.Date, DateTimeKind.Utc);
        var rangeEnd = rangeStart.AddDays(rangeDays);

        var mask = useHorizonMask ? homeMask : null;
        var effectiveHomeRule = new MoonVisibilityRule(
            homeRule.MinimumElevationDeg, homeRule.MaximumElevationDeg, mask);

        cancellationToken.ThrowIfCancellationRequested();
        var homeWindows = MoonWindows.Find(effectiveHomeRule, home, rangeStart, rangeEnd, cancellationToken);
        IReadOnlyList<PassInfo> dxWindows = [];
        IReadOnlyList<(DateTime StartUtc, DateTime EndUtc)> mutual = [];
        if (dx is not null)
        {
            dxWindows = MoonWindows.Find(dxRule, dx.Position, rangeStart, rangeEnd, cancellationToken);
            mutual = MoonWindows.Intersect(homeWindows, dxWindows);
        }

        var ranked = RankWindows(
            home, dx, homeWindows, dxWindows, mutual, frequencyMHz, beamwidthDeg,
            solarFluxSfu, circularPolarisation, cancellationToken);

        var days = BuildDayOutlooks(
            rangeStart, rangeDays, home, dx, homeWindows, dxWindows, mutual,
            frequencyMHz, beamwidthDeg, solarFluxSfu, circularPolarisation, ranked, cancellationToken);

        return new EmePlannerPlan(
            rangeStart, rangeEnd, days, ranked, homeWindows, dxWindows, mutual);
    }

    public static EmePlannerSkyViewData BuildSkyView(
        StationPosition home,
        EmeDxStation? dx,
        MoonVisibilityRule homeRule,
        MoonVisibilityRule dxRule,
        HorizonMask? homeMask,
        bool useHorizonMask,
        DateTime dayUtc,
        DateTime cursorUtc,
        IReadOnlyList<(DateTime StartUtc, DateTime EndUtc)> mutualWindows)
    {
        var mask = useHorizonMask ? homeMask : null;
        var effectiveHomeRule = new MoonVisibilityRule(
            homeRule.MinimumElevationDeg, homeRule.MaximumElevationDeg, mask);
        var dayStart = DateTime.SpecifyKind(dayUtc.Date, DateTimeKind.Utc);
        var dayEnd = dayStart.AddDays(1);

        var homeWin = FirstWindowOnDay(homeWindowsOnDay(home, effectiveHomeRule, dayStart, dayEnd));
        var dxWin = dx is null ? null : FirstWindowOnDay(homeWindowsOnDay(dx.Position, dxRule, dayStart, dayEnd));
        return BuildSkyViewFromWindows(home, dx, homeWin, dxWin, dayStart, dayEnd, cursorUtc, mutualWindows);

        static IReadOnlyList<PassInfo> homeWindowsOnDay(
            StationPosition station, MoonVisibilityRule rule, DateTime start, DateTime end) =>
            MoonWindows.Find(rule, station, start.AddHours(-12), end.AddHours(12))
                .Where(w => w.LosUtc > start && w.AosUtc < end).ToList();
    }

    /// <summary>
    /// Builds polar sky arcs from already-computed day windows (avoiding redundant 48-hour <see cref="MoonWindows.Find"/> scans).
    /// </summary>
    public static EmePlannerSkyViewData BuildSkyViewFromOutlook(
        StationPosition home,
        EmeDxStation? dx,
        EmePlannerDayOutlook dayOutlook,
        DateTime cursorUtc)
    {
        var dayStart = DateTime.SpecifyKind(dayOutlook.DateUtc.Date, DateTimeKind.Utc);
        var dayEnd = dayStart.AddDays(1);
        return BuildSkyViewFromWindows(
            home,
            dx,
            FirstWindowOnDay(dayOutlook.HomeWindows),
            dx is null ? null : FirstWindowOnDay(dayOutlook.DxWindows),
            dayStart,
            dayEnd,
            cursorUtc,
            dayOutlook.MutualWindows);
    }

    /// <summary>
    /// Updates only the cursor azimuth/elevation markers on an existing sky view without rebuilding arcs or re-scanning windows.
    /// </summary>
    public static EmePlannerSkyViewData UpdateSkyViewCursor(
        EmePlannerSkyViewData existing,
        StationPosition home,
        EmeDxStation? dx,
        DateTime cursorUtc)
    {
        var homeSample = MoonEphemeris.HorizonAt(cursorUtc, home.LatitudeDeg, home.LongitudeDeg, home.HeightMetres);
        MoonHorizonSample? dxSample = dx is null
            ? null
            : MoonEphemeris.HorizonAt(cursorUtc, dx.Position.LatitudeDeg, dx.Position.LongitudeDeg, dx.Position.HeightMetres);

        return existing with
        {
            CursorUtc = cursorUtc,
            CursorHomeAz = homeSample?.AzimuthDeg ?? 0,
            CursorHomeEl = homeSample?.ElevationDeg ?? 0,
            CursorDxAz = dxSample?.AzimuthDeg ?? 0,
            CursorDxEl = dxSample?.ElevationDeg ?? 0
        };
    }

    private static EmePlannerSkyViewData BuildSkyViewFromWindows(
        StationPosition home,
        EmeDxStation? dx,
        PassInfo? homeWin,
        PassInfo? dxWin,
        DateTime dayStart,
        DateTime dayEnd,
        DateTime cursorUtc,
        IReadOnlyList<(DateTime StartUtc, DateTime EndUtc)> mutualWindows)
    {
        var homeArc = homeWin is null ? [] : ArcForWindow(home, homeWin);
        var dxArc = dxWin is null || dx is null ? [] : ArcForWindow(dx.Position, dxWin);

        var dayMutual = mutualWindows.Where(m => m.EndUtc > dayStart && m.StartUtc < dayEnd).ToList();
        var mutualHome = dayMutual.Count == 0 ? [] : ArcForInterval(home, dayMutual[0].StartUtc, dayMutual[0].EndUtc);
        var mutualDx = dayMutual.Count == 0 || dx is null
            ? []
            : ArcForInterval(dx.Position, dayMutual[0].StartUtc, dayMutual[0].EndUtc);

        var homeSample = MoonEphemeris.HorizonAt(cursorUtc, home.LatitudeDeg, home.LongitudeDeg, home.HeightMetres);
        MoonHorizonSample? dxSample = dx is null
            ? null
            : MoonEphemeris.HorizonAt(cursorUtc, dx.Position.LatitudeDeg, dx.Position.LongitudeDeg, dx.Position.HeightMetres);

        return new EmePlannerSkyViewData(
            homeArc, dxArc, mutualHome, mutualDx,
            cursorUtc,
            homeSample?.AzimuthDeg ?? 0,
            homeSample?.ElevationDeg ?? 0,
            dxSample?.AzimuthDeg ?? 0,
            dxSample?.ElevationDeg ?? 0);
    }

    public static IReadOnlyList<EmePlannerElevationSample> BuildElevationSeries(
        StationPosition home,
        EmeDxStation? dx,
        double frequencyMHz,
        double solarFluxSfu,
        bool circularPolarisation,
        DateTime dayUtc,
        IReadOnlyList<(DateTime StartUtc, DateTime EndUtc)> mutualWindows)
    {
        var dayStart = DateTime.SpecifyKind(dayUtc.Date, DateTimeKind.Utc);
        Observer? homeObserver = double.IsFinite(home.LatitudeDeg) && double.IsFinite(home.LongitudeDeg)
            && double.IsFinite(home.HeightMetres) && Math.Abs(home.LatitudeDeg) <= 90
            ? new Observer(home.LatitudeDeg, home.LongitudeDeg, home.HeightMetres)
            : null;
        var samples = new List<EmePlannerElevationSample>(288);
        for (var t = dayStart; t < dayStart.AddDays(1); t += ElevationStep)
            samples.Add(SampleAt(t, home, homeObserver, dx, frequencyMHz, solarFluxSfu, circularPolarisation, mutualWindows));
        return samples;
    }

    private static List<EmePlannerRankedWindow> RankWindows(
        StationPosition home,
        EmeDxStation? dx,
        IReadOnlyList<PassInfo> homeWindows,
        IReadOnlyList<PassInfo> dxWindows,
        IReadOnlyList<(DateTime StartUtc, DateTime EndUtc)> mutual,
        double frequencyMHz,
        double? beamwidthDeg,
        double solarFluxSfu,
        bool circularPolarisation,
        CancellationToken cancellationToken)
    {
        var list = new List<EmePlannerRankedWindow>();

        if (dx is not null && mutual.Count > 0)
        {
            foreach (var span in mutual)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var pass = BuildMutualPass(span, homeWindows, dxWindows);
                if (pass is null)
                    continue;
                var metrics = MetricsAt(home, dx, pass.MaxElevationUtc, frequencyMHz, beamwidthDeg,
                    solarFluxSfu, circularPolarisation, span.StartUtc, span.EndUtc);
                var score = EmePlannerScoring.ScoreWindow(
                    metrics.DegradationDb, metrics.DeclinationDeg, span.EndUtc - span.StartUtc,
                    metrics.SkyNoise, metrics.SkyContext, metrics.SpatialPolOffsetDeg);
                list.Add(new EmePlannerRankedWindow(
                    pass, score, true, span.StartUtc, span.EndUtc,
                    metrics.DegradationDb, metrics.SpatialPolOffsetDeg,
                    pass.MaxElevationDeg, metrics.DxMaxElDeg));
            }
        }
        else
        {
            foreach (var win in homeWindows)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var metrics = MetricsAt(home, null, win.MaxElevationUtc, frequencyMHz, beamwidthDeg,
                    solarFluxSfu, circularPolarisation, win.AosUtc, win.LosUtc);
                var score = EmePlannerScoring.ScoreWindow(
                    metrics.DegradationDb, metrics.DeclinationDeg, win.Duration,
                    metrics.SkyNoise, metrics.SkyContext, null);
                list.Add(new EmePlannerRankedWindow(
                    win, score, false, win.AosUtc, win.LosUtc,
                    metrics.DegradationDb, null, win.MaxElevationDeg, null));
            }
        }

        return list.OrderByDescending(w => w.QualityScore)
            .ThenBy(w => w.StartUtc)
            .ToList();
    }

    private static List<EmePlannerDayOutlook> BuildDayOutlooks(
        DateTime rangeStart,
        int rangeDays,
        StationPosition home,
        EmeDxStation? dx,
        IReadOnlyList<PassInfo> homeWindows,
        IReadOnlyList<PassInfo> dxWindows,
        IReadOnlyList<(DateTime StartUtc, DateTime EndUtc)> mutual,
        double frequencyMHz,
        double? beamwidthDeg,
        double solarFluxSfu,
        bool circularPolarisation,
        IReadOnlyList<EmePlannerRankedWindow> ranked,
        CancellationToken cancellationToken)
    {
        var days = new List<EmePlannerDayOutlook>(rangeDays);
        for (var d = 0; d < rangeDays; d++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var day = rangeStart.AddDays(d);
            var dayEnd = day.AddDays(1);
            var dayHome = homeWindows.Where(w => w.LosUtc > day && w.AosUtc < dayEnd).ToList();
            var dayDx = dxWindows.Where(w => w.LosUtc > day && w.AosUtc < dayEnd).ToList();
            var dayMutual = mutual.Where(m => m.EndUtc > day && m.StartUtc < dayEnd).ToList();

            var dayRanked = ranked.Where(w => w.EndUtc > day && w.StartUtc < dayEnd).ToList();
            var best = dayRanked.Count > 0
                ? dayRanked.MaxBy(w => w.QualityScore)
                : null;
            var score = best?.QualityScore ?? 0;
            var band = dayHome.Count == 0 ? EmePlannerOutlookBand.None : EmePlannerScoring.BandFromScore(score);

            var sampleUtc = best?.Window.MaxElevationUtc ?? day.AddHours(12);
            var homeSample = MoonEphemeris.At(sampleUtc, home.LatitudeDeg, home.LongitudeDeg, home.HeightMetres);
            MoonSkyContext? sky = homeSample is null
                ? null
                : MoonSkyContext.At(sampleUtc, home, frequencyMHz, beamwidthDeg, homeSample.DistanceKm);

            var phase = sky?.Phase ?? MoonPhaseName.New;
            var illum = sky?.IlluminatedPercent ?? 0;
            var perigee = sky is not null && sky.NextPerigee.Utc.Date == day.Date;
            var apogee = sky is not null && sky.NextApogee.Utc.Date == day.Date;

            days.Add(new EmePlannerDayOutlook(
                day, score, band, phase, illum, perigee, apogee,
                dayHome, dayDx, dayMutual));
        }

        return days;
    }

    private static EmePlannerElevationSample SampleAt(
        DateTime utc,
        StationPosition home,
        Observer? homeObserver,
        EmeDxStation? dx,
        double frequencyMHz,
        double solarFluxSfu,
        bool circularPolarisation,
        IReadOnlyList<(DateTime StartUtc, DateTime EndUtc)> mutualWindows)
    {
        var homeSample = MoonEphemeris.At(utc, home.LatitudeDeg, home.LongitudeDeg, home.HeightMetres);
        MoonSample? dxSample = dx is null
            ? null
            : MoonEphemeris.At(utc, dx.Position.LatitudeDeg, dx.Position.LongitudeDeg, dx.Position.HeightMetres);

        var (sunTooClose, galacticTooClose, noise) = homeSample is not null && homeObserver is { } obs
            ? MoonSkyContext.ProximityAndNoiseAt(utc, obs, frequencyMHz, null)
            : (false, false, null);
        double? polOffset = null;
        double? mutualDoppler = null;
        if (homeSample is not null && dxSample is not null && dx is not null
            && homeSample.ElevationDeg >= 0 && dxSample.ElevationDeg >= 0)
        {
            polOffset = PolarisationGeometry.SpatialOffsetDeg(
                homeSample, home.LatitudeDeg, dxSample, dx.Position.LatitudeDeg);
            if (EmeLinkMath.IsValidFrequency(frequencyMHz))
                mutualDoppler = EmeLinkMath.DxShiftHz(
                    frequencyMHz * 1e6, homeSample.RangeRateKmPerS, dxSample.RangeRateKmPerS);
        }

        var polBand = EmePlannerScoring.PolLossBandFromOffset(polOffset);
        return new EmePlannerElevationSample(
            utc,
            homeSample?.ElevationDeg,
            dxSample?.ElevationDeg,
            homeSample is null ? null : EmeLinkMath.ExtraPathLossDb(homeSample.DistanceKm),
            noise?.SkyTemperatureK,
            polOffset,
            mutualDoppler,
            sunTooClose,
            galacticTooClose,
            polBand);
    }

    private sealed record WindowMetrics(
        double DegradationDb,
        double DeclinationDeg,
        SkyNoise? SkyNoise,
        MoonSkyContext? SkyContext,
        double? SpatialPolOffsetDeg,
        double? DxMaxElDeg);

    private static WindowMetrics MetricsAt(
        StationPosition home,
        EmeDxStation? dx,
        DateTime utc,
        double frequencyMHz,
        double? beamwidthDeg,
        double solarFluxSfu,
        bool circularPolarisation,
        DateTime windowStart,
        DateTime windowEnd)
    {
        var homeSample = MoonEphemeris.At(utc, home.LatitudeDeg, home.LongitudeDeg, home.HeightMetres);
        if (homeSample is null)
            return new WindowMetrics(double.NaN, double.NaN, null, null, null, null);

        MoonSample? dxSample = dx is null
            ? null
            : MoonEphemeris.At(utc, dx.Position.LatitudeDeg, dx.Position.LongitudeDeg, dx.Position.HeightMetres);

        double? polOffset = null;
        if (dxSample is not null && dx is not null
            && homeSample.ElevationDeg >= 0 && dxSample.ElevationDeg >= 0)
        {
            polOffset = PolarisationGeometry.SpatialOffsetDeg(
                homeSample, home.LatitudeDeg, dxSample, dx.Position.LatitudeDeg);
        }

        var (sky, moonRaJ2000, moonDecJ2000) = MoonSkyContext.AtWithMoonEquatorial(
            utc, home, frequencyMHz, beamwidthDeg, homeSample.DistanceKm);
        var noise = sky is not null
            ? GalacticSkyNoise.FromEquatorial(moonRaJ2000, moonDecJ2000, frequencyMHz)
            : GalacticSkyNoise.At(utc, home, frequencyMHz);
        return new WindowMetrics(
            EmeLinkMath.ExtraPathLossDb(homeSample.DistanceKm),
            homeSample.DeclinationDeg,
            noise,
            sky,
            polOffset,
            dxSample?.ElevationDeg);
    }

    private static PassInfo? BuildMutualPass(
        (DateTime StartUtc, DateTime EndUtc) span,
        IReadOnlyList<PassInfo> homeWindows,
        IReadOnlyList<PassInfo> dxWindows)
    {
        var home = homeWindows.FirstOrDefault(w => w.AosUtc <= span.StartUtc && w.LosUtc >= span.EndUtc)
            ?? homeWindows.FirstOrDefault(w => w.LosUtc > span.StartUtc && w.AosUtc < span.EndUtc);
        if (home is null)
            return null;

        return new PassInfo
        {
            SatelliteName = "Moon (mutual)",
            NoradId = MoonWindows.MoonId,
            AosUtc = span.StartUtc,
            LosUtc = span.EndUtc,
            MaxElevationUtc = home.MaxElevationUtc,
            MaxElevationDeg = home.MaxElevationDeg,
            AosAzimuthDeg = home.AosAzimuthDeg,
            LosAzimuthDeg = home.LosAzimuthDeg,
            Body = CelestialBodyKind.Moon
        };
    }

    private static PassInfo? FirstWindowOnDay(IReadOnlyList<PassInfo> windows) =>
        windows.Count > 0 ? windows[0] : null;

    private static IReadOnlyList<SkyPlotPathPoint> ArcForWindow(StationPosition station, PassInfo window) =>
        ArcForInterval(station, window.AosUtc, window.LosUtc);

    private static IReadOnlyList<SkyPlotPathPoint> ArcForInterval(
        StationPosition station, DateTime start, DateTime end)
    {
        var points = new List<SkyPlotPathPoint>();
        if (!double.IsFinite(station.LatitudeDeg) || !double.IsFinite(station.LongitudeDeg)
            || !double.IsFinite(station.HeightMetres) || Math.Abs(station.LatitudeDeg) > 90)
            return points;
        var observer = new Observer(station.LatitudeDeg, station.LongitudeDeg, station.HeightMetres);
        var step = TimeSpan.FromMinutes(10);
        for (var t = start; t <= end; t += step)
        {
            var sOpt = MoonEphemeris.HorizonAt(t, observer);
            if (sOpt is not { } s || s.ElevationDeg < 0)
                continue;
            var p = new SkyPlotPathPoint(s.AzimuthDeg, s.ElevationDeg);
            if (points.Count == 0 || points[^1] != p)
                points.Add(p);
        }

        return points;
    }
}