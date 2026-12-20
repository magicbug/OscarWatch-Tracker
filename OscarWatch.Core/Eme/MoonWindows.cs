using CosineKitty;
using OscarWatch.Core.Models;

namespace OscarWatch.Core.Eme;

/// <summary>
/// The intervals when the Moon is up at a station, as <see cref="PassInfo"/> entries so they can sit in the
/// upcoming pass list. "Up" is decided by a <see cref="MoonVisibilityRule"/>: the Moon's centre against an
/// elevation limit, with no allowance for refraction. With the default limit of 0 degrees that is a few minutes
/// inside the almanac rise and set times, which use the upper limb and refraction.
/// </summary>
public static class MoonWindows
{
    public const string MoonId = "MOON";

    /// <summary>
    /// The longest the Moon can stay up or down that the search will follow, in days. Near the poles the Moon is
    /// up for about a fortnight at a time, so a Moon already up at the start can have risen days ago.
    /// </summary>
    private const double MaxSpanDays = 21.0;

    /// <summary>Step used to find the real rise of a Moon already up, or the set of one still up at the end.</summary>
    private const double CoarseStepMinutes = 5.0;

    private const double ScanStepMinutes = 1.0;

    /// <summary>
    /// Every interval overlapping [<paramref name="startUtc"/>, <paramref name="endUtc"/>) when the Moon is up,
    /// earliest first. A Moon already up at the start is included with its real rise time, and one still up at
    /// the end with its real set time. When the Moon does not cross the limit inside the search (a limit above
    /// its highest point, or a polar day or night) the result is empty.
    /// </summary>
    public static IReadOnlyList<PassInfo> Find(
        MoonVisibilityRule rule,
        StationPosition station,
        DateTime startUtc,
        DateTime endUtc,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!double.IsFinite(station.LatitudeDeg) || !double.IsFinite(station.LongitudeDeg)
            || !double.IsFinite(station.HeightMetres) || Math.Abs(station.LatitudeDeg) > 90 || endUtc <= startUtc)
            return [];
        var observer = new Observer(station.LatitudeDeg, station.LongitudeDeg, station.HeightMetres);
        var atStart = MoonEphemeris.HorizonAt(startUtc, observer);
        if (atStart is null)
            return [];
        return rule.IsPlainLimit
            ? FindByAltitudeSearch(rule, observer, atStart.Value, startUtc, endUtc, cancellationToken)
            : FindByScan(rule, observer, atStart.Value, startUtc, endUtc, cancellationToken);
    }

    private static IReadOnlyList<PassInfo> FindByAltitudeSearch(
        MoonVisibilityRule rule, Observer observer, MoonHorizonSample atStart, DateTime startUtc, DateTime endUtc, CancellationToken cancellationToken)
    {
        var start = ToAstroTime(startUtc);
        var end = ToAstroTime(endUtc);
        var limit = rule.MinimumElevationDeg;
        var passes = new List<PassInfo>();
        var cursor = start;

        if (rule.IsUp(atStart.AzimuthDeg, atStart.ElevationDeg))
        {
            cancellationToken.ThrowIfCancellationRequested();
            // Already up: find the real rise by stepping back, and the set by searching forward.
            var set = Astronomy.SearchAltitude(Body.Moon, observer, Direction.Set, start, MaxSpanDays, limit);
            if (set is null)
                return passes;
            var riseUtc = EarlierRise(rule, observer, atStart, cancellationToken);
            passes.Add(BuildPass(observer, riseUtc, set.ToUtcDateTime(),
                PeakOf(rule, observer, riseUtc, set.ToUtcDateTime(), cancellationToken)));
            cursor = set;
        }

        // The Moon rises roughly once per ~24.8 hours; scale the safety guard to the requested span so
        // 90-day (and longer) searches are never truncated.
        var maxIterations = Math.Max(64, (int)Math.Ceiling((end.ut - start.ut) * 2.0) + 16);
        for (var guard = 0; guard < maxIterations && cursor.ut < end.ut; guard++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var rise = Astronomy.SearchAltitude(Body.Moon, observer, Direction.Rise, cursor, end.ut - cursor.ut, limit);
            if (rise is null || rise.ut >= end.ut)
                break;
            var set = Astronomy.SearchAltitude(Body.Moon, observer, Direction.Set, rise, MaxSpanDays, limit);
            if (set is null)
                break;
            passes.Add(BuildPass(observer, rise.ToUtcDateTime(), set.ToUtcDateTime(),
                PeakOf(rule, observer, rise.ToUtcDateTime(), set.ToUtcDateTime(), cancellationToken)));
            cursor = set;
        }
        return passes;
    }

    private static IReadOnlyList<PassInfo> FindByScan(
        MoonVisibilityRule rule, Observer observer, MoonHorizonSample atStart, DateTime startUtc, DateTime endUtc, CancellationToken cancellationToken)
    {
        var step = TimeSpan.FromMinutes(ScanStepMinutes);
        var passes = new List<PassInfo>();
        var previous = atStart;
        var previousUp = rule.IsUp(previous.AzimuthDeg, previous.ElevationDeg);
        DateTime? riseUtc = previousUp ? EarlierRise(rule, observer, atStart, cancellationToken) : null;
        var windowStartedInside = false;
        var bestTime = previous.TimeUtc;
        var bestElevation = double.NegativeInfinity;

        var t = startUtc;
        while (t < endUtc)
        {
            cancellationToken.ThrowIfCancellationRequested();
            t += step;
            if (t > endUtc)
                t = endUtc;
            var currentOpt = MoonEphemeris.HorizonAt(t, observer);
            if (currentOpt is not { } current)
                break;
            var up = rule.IsUp(current.AzimuthDeg, current.ElevationDeg);
            if (up && previousUp && riseUtc is { } activeRise)
            {
                // Catch brief exclusions (e.g. grazing max-elevation cap or narrow mask notch) between adjacent up samples.
                var excluded = FindExclusionInside(
                    rule, observer, previous, current, preferLatest: false, cancellationToken);
                if (excluded is { } excludedUtc)
                {
                    var set = Bisect(rule, observer, previous.TimeUtc, excludedUtc, wantUp: false, cancellationToken);
                    if (set > startUtc)
                    {
                        passes.Add(windowStartedInside
                            ? BuildFromTrackedPeak(rule, observer, activeRise, set, bestTime, bestElevation, step, cancellationToken)
                            : BuildSampled(rule, observer, activeRise, set, cancellationToken));
                    }
                    riseUtc = Bisect(rule, observer, excludedUtc, current.TimeUtc, wantUp: true, cancellationToken);
                    windowStartedInside = true;
                    bestTime = current.TimeUtc;
                    bestElevation = current.ElevationDeg;
                }
                else if (windowStartedInside && current.ElevationDeg > bestElevation)
                {
                    bestElevation = current.ElevationDeg;
                    bestTime = current.TimeUtc;
                }
            }
            else if (up && !previousUp)
            {
                riseUtc = Bisect(rule, observer, previous.TimeUtc, current.TimeUtc, wantUp: true, cancellationToken);
                windowStartedInside = true;
                bestTime = current.TimeUtc;
                bestElevation = current.ElevationDeg;
            }
            else if (!up && previousUp && riseUtc is { } rise)
            {
                var set = Bisect(rule, observer, previous.TimeUtc, current.TimeUtc, wantUp: false, cancellationToken);
                if (set > startUtc)
                {
                    passes.Add(windowStartedInside
                        ? BuildFromTrackedPeak(rule, observer, rise, set, bestTime, bestElevation, step, cancellationToken)
                        : BuildSampled(rule, observer, rise, set, cancellationToken));
                }
                riseUtc = null;
                windowStartedInside = false;
                bestElevation = double.NegativeInfinity;
            }
            previous = current;
            previousUp = up;
        }

        // Still up at the end of the range: find the real set, which may be days away near the poles.
        cancellationToken.ThrowIfCancellationRequested();
        if (previousUp && riseUtc is { } open
            && LaterSet(rule, observer, previous, cancellationToken) is { } openSet)
        {
            passes.Add(BuildSampled(rule, observer, open, openSet, cancellationToken));
        }
        return passes;
    }

    /// <summary>
    /// The real rise time of a Moon that is up at <paramref name="from"/>, found by stepping back until it is
    /// not up and then bisecting. If it was up for the whole of <see cref="MaxSpanDays"/> the earliest time
    /// searched is returned.
    /// </summary>
    private static DateTime EarlierRise(MoonVisibilityRule rule, Observer observer, MoonHorizonSample from, CancellationToken cancellationToken)
    {
        var step = TimeSpan.FromMinutes(CoarseStepMinutes);
        var limit = from.TimeUtc.AddDays(-MaxSpanDays);
        var later = from;
        for (var t = from.TimeUtc - step; t >= limit; t -= step)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var sOpt = MoonEphemeris.HorizonAt(t, observer);
            if (sOpt is not { } s)
                break;
            if (!rule.IsUp(s.AzimuthDeg, s.ElevationDeg))
                return Bisect(rule, observer, t, later.TimeUtc, wantUp: true, cancellationToken);
            var excluded = FindExclusionInside(rule, observer, s, later, preferLatest: true, cancellationToken);
            if (excluded is { } excludedUtc)
                return Bisect(rule, observer, excludedUtc, later.TimeUtc, wantUp: true, cancellationToken);
            later = s;
        }
        return later.TimeUtc;
    }

    /// <summary>The real set time of a Moon that is up at <paramref name="from"/>, or null if it stays up for the whole search.</summary>
    private static DateTime? LaterSet(MoonVisibilityRule rule, Observer observer, MoonHorizonSample from, CancellationToken cancellationToken)
    {
        var step = TimeSpan.FromMinutes(CoarseStepMinutes);
        var limit = from.TimeUtc.AddDays(MaxSpanDays);
        var earlier = from;
        for (var t = from.TimeUtc + step; t <= limit; t += step)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var sOpt = MoonEphemeris.HorizonAt(t, observer);
            if (sOpt is not { } s)
                return null;
            if (!rule.IsUp(s.AzimuthDeg, s.ElevationDeg))
                return Bisect(rule, observer, earlier.TimeUtc, t, wantUp: false, cancellationToken);
            var excluded = FindExclusionInside(rule, observer, earlier, s, preferLatest: false, cancellationToken);
            if (excluded is { } excludedUtc)
                return Bisect(rule, observer, earlier.TimeUtc, excludedUtc, wantUp: false, cancellationToken);
            earlier = s;
        }
        return null;
    }

    /// <summary>
    /// Checks whether a brief exclusion (max-elevation cap near transit, grazing minimum-elevation trough,
    /// or narrow horizon-mask obstruction) occurred strictly between two adjacent "up" samples.
    /// </summary>
    private static DateTime? FindExclusionInside(
        MoonVisibilityRule rule,
        Observer observer,
        MoonHorizonSample earlier,
        MoonHorizonSample later,
        bool preferLatest,
        CancellationToken cancellationToken)
    {
        const double SafetyMarginDeg = 2.0;
        var spanSeconds = (later.TimeUtc - earlier.TimeUtc).TotalSeconds;
        if (spanSeconds <= 1.0)
            return null;

        DateTime? best = null;
        void Record(DateTime candidate)
        {
            if (best is null || (preferLatest ? candidate > best.Value : candidate < best.Value))
                best = candidate;
        }

        // 1. Maximum-elevation cap near lunar transit (unimodal altitude peak inside the bracket).
        if (rule.MaximumElevationDeg < 90.0
            && Math.Max(earlier.ElevationDeg, later.ElevationDeg) >= rule.MaximumElevationDeg - SafetyMarginDeg)
        {
            var peak = FindExtremumInside(observer, earlier.TimeUtc, later.TimeUtc, findMax: true, cancellationToken);
            if (peak is { } p && !rule.IsUp(p.AzimuthDeg, p.ElevationDeg))
                Record(p.TimeUtc);
        }

        // 2. Grazing lower culmination near minimum elevation.
        if (Math.Min(earlier.ElevationDeg, later.ElevationDeg) <= rule.MinimumElevationDeg + SafetyMarginDeg)
        {
            var trough = FindExtremumInside(observer, earlier.TimeUtc, later.TimeUtc, findMax: false, cancellationToken);
            if (trough is { } tr && !rule.IsUp(tr.AzimuthDeg, tr.ElevationDeg))
                Record(tr.TimeUtc);
        }

        // 3. Horizon-mask obstruction: adaptively subdivide only when the Moon is within SafetyMarginDeg of
        //    the highest mask elevation across this azimuth arc.
        if (rule.Mask is { HasPoints: true } mask)
        {
            var maxMaskFloor = MaxFloorInAzimuthSpan(mask, rule.MinimumElevationDeg, earlier.AzimuthDeg, later.AzimuthDeg);
            if (Math.Min(earlier.ElevationDeg, later.ElevationDeg) <= maxMaskFloor + SafetyMarginDeg)
            {
                var masked = FindMaskExclusionSubdivide(
                    rule, mask, observer, earlier, later, preferLatest, depth: 0, cancellationToken);
                if (masked is { } maskedUtc)
                    Record(maskedUtc);
            }
        }

        return best;
    }

    private static MoonHorizonSample? FindExtremumInside(
        Observer observer,
        DateTime start,
        DateTime end,
        bool findMax,
        CancellationToken cancellationToken)
    {
        var lo = start;
        var hi = end;
        for (var i = 0; i < 18 && (hi - lo).TotalSeconds > 1.0; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var third = (hi - lo) / 3;
            var aOpt = MoonEphemeris.HorizonAt(lo + third, observer);
            var bOpt = MoonEphemeris.HorizonAt(hi - third, observer);
            if (aOpt is not { } a || bOpt is not { } b)
                return null;
            if (findMax ? a.ElevationDeg < b.ElevationDeg : a.ElevationDeg > b.ElevationDeg)
                lo = a.TimeUtc;
            else
                hi = b.TimeUtc;
        }
        return MoonEphemeris.HorizonAt(lo + (hi - lo) / 2, observer);
    }

    private static DateTime? FindMaskExclusionSubdivide(
        MoonVisibilityRule rule,
        HorizonMask mask,
        Observer observer,
        MoonHorizonSample earlier,
        MoonHorizonSample later,
        bool preferLatest,
        int depth,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        const int MaxDepth = 8; // 5 min / 2^8 ≈ 1.17 s
        if (depth >= MaxDepth || (later.TimeUtc - earlier.TimeUtc).TotalSeconds <= 2.0)
            return null;

        var midUtc = earlier.TimeUtc + (later.TimeUtc - earlier.TimeUtc) / 2;
        var midOpt = MoonEphemeris.HorizonAt(midUtc, observer);
        if (midOpt is not { } mid)
            return null;

        if (!rule.IsUp(mid.AzimuthDeg, mid.ElevationDeg))
        {
            // Keep searching on the preferred side to find an even earlier (LaterSet) or later (EarlierRise) exclusion.
            var better = preferLatest
                ? FindMaskExclusionSubdivide(rule, mask, observer, mid, later, preferLatest: true, depth + 1, cancellationToken)
                : FindMaskExclusionSubdivide(rule, mask, observer, earlier, mid, preferLatest: false, depth + 1, cancellationToken);
            return better ?? mid.TimeUtc;
        }

        var firstStart = preferLatest ? mid : earlier;
        var firstEnd = preferLatest ? later : mid;
        var secondStart = preferLatest ? earlier : mid;
        var secondEnd = preferLatest ? mid : later;

        const double SafetyMarginDeg = 2.0;
        if (Math.Min(firstStart.ElevationDeg, firstEnd.ElevationDeg)
            <= MaxFloorInAzimuthSpan(mask, rule.MinimumElevationDeg, firstStart.AzimuthDeg, firstEnd.AzimuthDeg) + SafetyMarginDeg)
        {
            var found = FindMaskExclusionSubdivide(
                rule, mask, observer, firstStart, firstEnd, preferLatest, depth + 1, cancellationToken);
            if (found is not null)
                return found;
        }

        if (Math.Min(secondStart.ElevationDeg, secondEnd.ElevationDeg)
            <= MaxFloorInAzimuthSpan(mask, rule.MinimumElevationDeg, secondStart.AzimuthDeg, secondEnd.AzimuthDeg) + SafetyMarginDeg)
        {
            return FindMaskExclusionSubdivide(
                rule, mask, observer, secondStart, secondEnd, preferLatest, depth + 1, cancellationToken);
        }

        return null;
    }

    private static double MaxFloorInAzimuthSpan(
        HorizonMask mask,
        double minimumElevationDeg,
        double az1,
        double az2)
    {
        var maxFloor = Math.Max(
            mask.EffectiveFloor(az1, minimumElevationDeg),
            mask.EffectiveFloor(az2, minimumElevationDeg));

        var a1 = ((az1 % 360.0) + 360.0) % 360.0;
        var a2 = ((az2 % 360.0) + 360.0) % 360.0;
        var delta = (a2 - a1 + 540.0) % 360.0 - 180.0; // signed shortest arc in [-180, +180)
        var arcStart = delta >= 0 ? a1 : a2;
        var arcLen = Math.Abs(delta);

        foreach (var p in mask.Points)
        {
            var pa = ((p.AzimuthDeg % 360.0) + 360.0) % 360.0;
            var offset = (pa - arcStart + 360.0) % 360.0;
            if (offset <= arcLen && p.ElevationDeg > maxFloor)
                maxFloor = p.ElevationDeg;
        }

        return maxFloor;
    }

    /// <summary>Finds the moment between two samples when the rule changes, to about a second.</summary>
    private static DateTime Bisect(
        MoonVisibilityRule rule,
        Observer observer,
        DateTime before,
        DateTime after,
        bool wantUp,
        CancellationToken cancellationToken)
    {
        var lo = before;
        var hi = after;
        for (var i = 0; i < 16 && (hi - lo).TotalSeconds > 0.5; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var mid = lo + (hi - lo) / 2;
            var sOpt = MoonEphemeris.HorizonAt(mid, observer);
            if (sOpt is not { } s)
                break;
            // The state at lo is the opposite of wantUp, and at hi equals wantUp.
            if (rule.IsUp(s.AzimuthDeg, s.ElevationDeg) == wantUp)
                hi = mid;
            else
                lo = mid;
        }
        return hi;
    }

    /// <summary>
    /// The highest point of a window found by sampling every minute from the rise to the set, so the figure is the
    /// same however late in the window the list is built, then refined around the best sample.
    /// </summary>
    private static (DateTime Utc, double ElevationDeg) SampledPeak(
        MoonVisibilityRule rule,
        Observer observer,
        DateTime rise,
        DateTime set,
        CancellationToken cancellationToken)
    {
        var step = TimeSpan.FromMinutes(ScanStepMinutes);
        var bestTime = rise;
        var bestElevation = double.NegativeInfinity;
        for (var t = rise; t <= set; t += step)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var sOpt = MoonEphemeris.HorizonAt(t, observer);
            if (sOpt is not { } s || !rule.IsUp(s.AzimuthDeg, s.ElevationDeg))
                continue;
            if (s.ElevationDeg > bestElevation)
            {
                bestElevation = s.ElevationDeg;
                bestTime = t;
            }
        }
        if (double.IsNegativeInfinity(bestElevation))
        {
            var mid = rise + (set - rise) / 2;
            var m = MoonEphemeris.HorizonAt(mid, observer);
            return (mid, m?.ElevationDeg ?? double.NaN);
        }
        return RefinePeak(rule, observer, bestTime, step, rise, set, cancellationToken);
    }

    private static (DateTime Utc, double ElevationDeg) RefinePeak(
        MoonVisibilityRule rule,
        Observer observer,
        DateTime sampleTime,
        TimeSpan step,
        DateTime rise,
        DateTime set,
        CancellationToken cancellationToken)
    {
        var lo = sampleTime - step;
        var hi = sampleTime + step;
        if (lo < rise) lo = rise;
        if (hi > set) hi = set;
        double Up(DateTime t)
        {
            var sOpt = MoonEphemeris.HorizonAt(t, observer);
            return sOpt is { } s && rule.IsUp(s.AzimuthDeg, s.ElevationDeg) ? s.ElevationDeg : double.NegativeInfinity;
        }
        for (var i = 0; i < 30 && (hi - lo).TotalSeconds > 1; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var third = (hi - lo) / 3;
            var a = lo + third;
            var b = hi - third;
            if (Up(a) < Up(b)) lo = a; else hi = b;
        }
        var best = lo + (hi - lo) / 2;
        var e = Up(best);
        if (double.IsNegativeInfinity(e))
        {
            // The refinement left the up region (a maximum elevation cap): keep the sampled best.
            var s = MoonEphemeris.HorizonAt(sampleTime, observer);
            return (sampleTime, s?.ElevationDeg ?? double.NaN);
        }
        return (best, e);
    }

    /// <summary>
    /// The highest point of a window on the plain-limit path: the upper transit between rise and set when the
    /// window is short enough to hold one, and the sampled peak when it spans days (near the poles).
    /// </summary>
    private static (DateTime Utc, double ElevationDeg) PeakOf(
        MoonVisibilityRule rule,
        Observer observer,
        DateTime rise,
        DateTime set,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if ((set - rise).TotalHours > 30)
            return SampledPeak(rule, observer, rise, set, cancellationToken);
        var riseTime = ToAstroTime(rise);
        var setTime = ToAstroTime(set);
        var transit = Astronomy.SearchHourAngle(Body.Moon, observer, 0.0, riseTime).time;
        if (transit.ut < riseTime.ut || transit.ut > setTime.ut)
            transit = riseTime.AddDays((setTime.ut - riseTime.ut) / 2.0);
        var equator = Astronomy.Equator(Body.Moon, transit, observer, EquatorEpoch.OfDate, Aberration.Corrected);
        var horizon = Astronomy.Horizon(transit, observer, equator.ra, equator.dec, Refraction.None);
        return (transit.ToUtcDateTime(), horizon.altitude);
    }

    private static PassInfo BuildFromTrackedPeak(
        MoonVisibilityRule rule,
        Observer observer,
        DateTime rise,
        DateTime set,
        DateTime bestTime,
        double bestElevation,
        TimeSpan step,
        CancellationToken cancellationToken)
    {
        if (double.IsNegativeInfinity(bestElevation) || bestTime < rise || bestTime > set)
            return BuildSampled(rule, observer, rise, set, cancellationToken);
        return BuildPass(observer, rise, set, RefinePeak(rule, observer, bestTime, step, rise, set, cancellationToken));
    }

    private static PassInfo BuildSampled(
        MoonVisibilityRule rule,
        Observer observer,
        DateTime rise,
        DateTime set,
        CancellationToken cancellationToken) =>
        BuildPass(observer, rise, set, SampledPeak(rule, observer, rise, set, cancellationToken));

    private static PassInfo BuildPass(
        Observer observer, DateTime riseUtc, DateTime setUtc, (DateTime Utc, double ElevationDeg) peak)
    {
        var aos = MoonEphemeris.HorizonAt(riseUtc, observer);
        var los = MoonEphemeris.HorizonAt(setUtc, observer);
        return new PassInfo
        {
            SatelliteName = "Moon",
            NoradId = MoonId,
            AosUtc = riseUtc,
            LosUtc = setUtc,
            MaxElevationDeg = peak.ElevationDeg,
            MaxElevationUtc = peak.Utc,
            AosAzimuthDeg = aos?.AzimuthDeg ?? 0,
            LosAzimuthDeg = los?.AzimuthDeg ?? 0,
            Body = CelestialBodyKind.Moon
        };
    }

    /// <summary>
    /// Returns the intervals where both <paramref name="home"/> and <paramref name="dx"/> have the Moon up at the
    /// same time, ordered earliest first.
    /// </summary>
    public static IReadOnlyList<(DateTime StartUtc, DateTime EndUtc)> Intersect(
        IReadOnlyList<PassInfo> home,
        IReadOnlyList<PassInfo> dx)
    {
        if (home.Count == 0 || dx.Count == 0)
            return [];

        var overlaps = new List<(DateTime StartUtc, DateTime EndUtc)>();
        for (var i = 0; i < home.Count; i++)
        {
            var aStart = home[i].AosUtc;
            var aEnd = home[i].LosUtc;
            for (var j = 0; j < dx.Count; j++)
            {
                var start = aStart >= dx[j].AosUtc ? aStart : dx[j].AosUtc;
                var end = aEnd <= dx[j].LosUtc ? aEnd : dx[j].LosUtc;
                if (end > start)
                    overlaps.Add((start, end));
            }
        }

        overlaps.Sort(static (x, y) => x.StartUtc.CompareTo(y.StartUtc));
        return overlaps;
    }

    private static AstroTime ToAstroTime(DateTime utc) =>
        new(utc.Kind == DateTimeKind.Utc ? utc : DateTime.SpecifyKind(utc, DateTimeKind.Utc));
}
