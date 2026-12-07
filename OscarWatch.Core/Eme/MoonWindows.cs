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
            || !double.IsFinite(station.HeightMetres) || endUtc <= startUtc)
            return [];
        if (MoonEphemeris.At(startUtc, station.LatitudeDeg, station.LongitudeDeg, station.HeightMetres) is null)
            return [];
        return rule.IsPlainLimit
            ? FindByAltitudeSearch(rule, station, startUtc, endUtc, cancellationToken)
            : FindByScan(rule, station, startUtc, endUtc, cancellationToken);
    }

    private static IReadOnlyList<PassInfo> FindByAltitudeSearch(
        MoonVisibilityRule rule, StationPosition station, DateTime startUtc, DateTime endUtc, CancellationToken cancellationToken)
    {
        var observer = new Observer(station.LatitudeDeg, station.LongitudeDeg, station.HeightMetres);
        var start = ToAstroTime(startUtc);
        var end = ToAstroTime(endUtc);
        var limit = rule.MinimumElevationDeg;
        var passes = new List<PassInfo>();
        var cursor = start;

        var atStart = MoonEphemeris.At(startUtc, station.LatitudeDeg, station.LongitudeDeg, station.HeightMetres);
        if (atStart is not null && rule.IsUp(atStart))
        {
            cancellationToken.ThrowIfCancellationRequested();
            // Already up: find the real rise by stepping back, and the set by searching forward.
            var set = Astronomy.SearchAltitude(Body.Moon, observer, Direction.Set, start, MaxSpanDays, limit);
            if (set is null)
                return passes;
            var riseUtc = EarlierRise(rule, station, startUtc, cancellationToken);
            passes.Add(BuildPass(station, riseUtc, set.ToUtcDateTime(),
                PeakOf(rule, station, observer, riseUtc, set.ToUtcDateTime(), cancellationToken)));
            cursor = set;
        }

        for (var guard = 0; guard < 64 && cursor.ut < end.ut; guard++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var rise = Astronomy.SearchAltitude(Body.Moon, observer, Direction.Rise, cursor, end.ut - cursor.ut, limit);
            if (rise is null || rise.ut >= end.ut)
                break;
            var set = Astronomy.SearchAltitude(Body.Moon, observer, Direction.Set, rise, MaxSpanDays, limit);
            if (set is null)
                break;
            passes.Add(BuildPass(station, rise.ToUtcDateTime(), set.ToUtcDateTime(),
                PeakOf(rule, station, observer, rise.ToUtcDateTime(), set.ToUtcDateTime(), cancellationToken)));
            cursor = set;
        }
        return passes;
    }

    private static IReadOnlyList<PassInfo> FindByScan(
        MoonVisibilityRule rule, StationPosition station, DateTime startUtc, DateTime endUtc, CancellationToken cancellationToken)
    {
        var step = TimeSpan.FromMinutes(ScanStepMinutes);
        var passes = new List<PassInfo>();
        var previous = Sample(startUtc);
        if (previous is null)
            return [];
        var previousUp = rule.IsUp(previous);
        DateTime? riseUtc = previousUp ? EarlierRise(rule, station, startUtc, cancellationToken) : null;

        var t = startUtc;
        while (t < endUtc)
        {
            cancellationToken.ThrowIfCancellationRequested();
            t += step;
            if (t > endUtc)
                t = endUtc;
            var current = Sample(t);
            if (current is null)
                break;
            var up = rule.IsUp(current);
            if (up && previousUp && riseUtc is { } activeRise)
            {
                // Catch brief exclusions (e.g. grazing max-elevation cap or narrow mask notch) between adjacent up samples.
                var excluded = FindExclusionInside(
                    rule, station, previous, current, preferLatest: false, cancellationToken);
                if (excluded is { } excludedUtc)
                {
                    var set = Bisect(rule, station, previous.TimeUtc, excludedUtc, wantUp: false, cancellationToken);
                    if (set > startUtc)
                        passes.Add(BuildSampled(rule, station, activeRise, set, cancellationToken));
                    riseUtc = Bisect(rule, station, excludedUtc, current.TimeUtc, wantUp: true, cancellationToken);
                }
            }
            else if (up && !previousUp)
            {
                riseUtc = Bisect(rule, station, previous.TimeUtc, current.TimeUtc, wantUp: true, cancellationToken);
            }
            else if (!up && previousUp && riseUtc is { } rise)
            {
                var set = Bisect(rule, station, previous.TimeUtc, current.TimeUtc, wantUp: false, cancellationToken);
                if (set > startUtc)
                    passes.Add(BuildSampled(rule, station, rise, set, cancellationToken));
                riseUtc = null;
            }
            previous = current;
            previousUp = up;
        }

        // Still up at the end of the range: find the real set, which may be days away near the poles.
        cancellationToken.ThrowIfCancellationRequested();
        if (previousUp && riseUtc is { } open
            && LaterSet(rule, station, previous, cancellationToken) is { } openSet)
        {
            passes.Add(BuildSampled(rule, station, open, openSet, cancellationToken));
        }
        return passes;

        MoonSample? Sample(DateTime time) =>
            MoonEphemeris.At(time, station.LatitudeDeg, station.LongitudeDeg, station.HeightMetres);
    }

    /// <summary>
    /// The real rise time of a Moon that is up at <paramref name="from"/>, found by stepping back until it is
    /// not up and then bisecting. If it was up for the whole of <see cref="MaxSpanDays"/> the earliest time
    /// searched is returned.
    /// </summary>
    private static DateTime EarlierRise(MoonVisibilityRule rule, StationPosition station, DateTime from, CancellationToken cancellationToken)
    {
        var step = TimeSpan.FromMinutes(CoarseStepMinutes);
        var limit = from.AddDays(-MaxSpanDays);
        var later = MoonEphemeris.At(from, station.LatitudeDeg, station.LongitudeDeg, station.HeightMetres);
        if (later is null)
            return from;
        for (var t = from - step; t >= limit; t -= step)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var s = MoonEphemeris.At(t, station.LatitudeDeg, station.LongitudeDeg, station.HeightMetres);
            if (s is null)
                break;
            if (!rule.IsUp(s))
                return Bisect(rule, station, t, later.TimeUtc, wantUp: true, cancellationToken);
            var excluded = FindExclusionInside(rule, station, s, later, preferLatest: true, cancellationToken);
            if (excluded is { } excludedUtc)
                return Bisect(rule, station, excludedUtc, later.TimeUtc, wantUp: true, cancellationToken);
            later = s;
        }
        return later.TimeUtc;
    }

    /// <summary>The real set time of a Moon that is up at <paramref name="from"/>, or null if it stays up for the whole search.</summary>
    private static DateTime? LaterSet(MoonVisibilityRule rule, StationPosition station, MoonSample from, CancellationToken cancellationToken)
    {
        var step = TimeSpan.FromMinutes(CoarseStepMinutes);
        var limit = from.TimeUtc.AddDays(MaxSpanDays);
        var earlier = from;
        for (var t = from.TimeUtc + step; t <= limit; t += step)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var s = MoonEphemeris.At(t, station.LatitudeDeg, station.LongitudeDeg, station.HeightMetres);
            if (s is null)
                return null;
            if (!rule.IsUp(s))
                return Bisect(rule, station, earlier.TimeUtc, t, wantUp: false, cancellationToken);
            var excluded = FindExclusionInside(rule, station, earlier, s, preferLatest: false, cancellationToken);
            if (excluded is { } excludedUtc)
                return Bisect(rule, station, earlier.TimeUtc, excludedUtc, wantUp: false, cancellationToken);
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
        StationPosition station,
        MoonSample earlier,
        MoonSample later,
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
            var peak = FindExtremumInside(station, earlier.TimeUtc, later.TimeUtc, findMax: true, cancellationToken);
            if (peak is not null && !rule.IsUp(peak))
                Record(peak.TimeUtc);
        }

        // 2. Grazing lower culmination near minimum elevation.
        if (Math.Min(earlier.ElevationDeg, later.ElevationDeg) <= rule.MinimumElevationDeg + SafetyMarginDeg)
        {
            var trough = FindExtremumInside(station, earlier.TimeUtc, later.TimeUtc, findMax: false, cancellationToken);
            if (trough is not null && !rule.IsUp(trough))
                Record(trough.TimeUtc);
        }

        // 3. Horizon-mask obstruction: adaptively subdivide only when the Moon is within SafetyMarginDeg of
        //    the highest mask elevation across this azimuth arc.
        if (rule.Mask is { HasPoints: true } mask)
        {
            var maxMaskFloor = MaxFloorInAzimuthSpan(mask, rule.MinimumElevationDeg, earlier.AzimuthDeg, later.AzimuthDeg);
            if (Math.Min(earlier.ElevationDeg, later.ElevationDeg) <= maxMaskFloor + SafetyMarginDeg)
            {
                var masked = FindMaskExclusionSubdivide(
                    rule, mask, station, earlier, later, preferLatest, depth: 0, cancellationToken);
                if (masked is { } maskedUtc)
                    Record(maskedUtc);
            }
        }

        return best;
    }

    private static MoonSample? FindExtremumInside(
        StationPosition station,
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
            var a = MoonEphemeris.At(lo + third, station.LatitudeDeg, station.LongitudeDeg, station.HeightMetres);
            var b = MoonEphemeris.At(hi - third, station.LatitudeDeg, station.LongitudeDeg, station.HeightMetres);
            if (a is null || b is null)
                return null;
            if (findMax ? a.ElevationDeg < b.ElevationDeg : a.ElevationDeg > b.ElevationDeg)
                lo = a.TimeUtc;
            else
                hi = b.TimeUtc;
        }
        return MoonEphemeris.At(lo + (hi - lo) / 2, station.LatitudeDeg, station.LongitudeDeg, station.HeightMetres);
    }

    private static DateTime? FindMaskExclusionSubdivide(
        MoonVisibilityRule rule,
        HorizonMask mask,
        StationPosition station,
        MoonSample earlier,
        MoonSample later,
        bool preferLatest,
        int depth,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        const int MaxDepth = 8; // 5 min / 2^8 ≈ 1.17 s
        if (depth >= MaxDepth || (later.TimeUtc - earlier.TimeUtc).TotalSeconds <= 2.0)
            return null;

        var midUtc = earlier.TimeUtc + (later.TimeUtc - earlier.TimeUtc) / 2;
        var mid = MoonEphemeris.At(midUtc, station.LatitudeDeg, station.LongitudeDeg, station.HeightMetres);
        if (mid is null)
            return null;

        if (!rule.IsUp(mid))
        {
            // Keep searching on the preferred side to find an even earlier (LaterSet) or later (EarlierRise) exclusion.
            var better = preferLatest
                ? FindMaskExclusionSubdivide(rule, mask, station, mid, later, preferLatest: true, depth + 1, cancellationToken)
                : FindMaskExclusionSubdivide(rule, mask, station, earlier, mid, preferLatest: false, depth + 1, cancellationToken);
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
                rule, mask, station, firstStart, firstEnd, preferLatest, depth + 1, cancellationToken);
            if (found is not null)
                return found;
        }

        if (Math.Min(secondStart.ElevationDeg, secondEnd.ElevationDeg)
            <= MaxFloorInAzimuthSpan(mask, rule.MinimumElevationDeg, secondStart.AzimuthDeg, secondEnd.AzimuthDeg) + SafetyMarginDeg)
        {
            return FindMaskExclusionSubdivide(
                rule, mask, station, secondStart, secondEnd, preferLatest, depth + 1, cancellationToken);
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
        StationPosition station,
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
            var s = MoonEphemeris.At(mid, station.LatitudeDeg, station.LongitudeDeg, station.HeightMetres);
            if (s is null)
                break;
            // The state at lo is the opposite of wantUp, and at hi equals wantUp.
            if (rule.IsUp(s) == wantUp)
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
        StationPosition station,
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
            var s = MoonEphemeris.At(t, station.LatitudeDeg, station.LongitudeDeg, station.HeightMetres);
            if (s is null || !rule.IsUp(s))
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
            var m = MoonEphemeris.At(mid, station.LatitudeDeg, station.LongitudeDeg, station.HeightMetres);
            return (mid, m?.ElevationDeg ?? double.NaN);
        }
        return RefinePeak(rule, station, bestTime, step, rise, set, cancellationToken);
    }

    private static (DateTime Utc, double ElevationDeg) RefinePeak(
        MoonVisibilityRule rule,
        StationPosition station,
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
            var s = MoonEphemeris.At(t, station.LatitudeDeg, station.LongitudeDeg, station.HeightMetres);
            return s is not null && rule.IsUp(s) ? s.ElevationDeg : double.NegativeInfinity;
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
            var s = MoonEphemeris.At(sampleTime, station.LatitudeDeg, station.LongitudeDeg, station.HeightMetres);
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
        StationPosition station,
        Observer observer,
        DateTime rise,
        DateTime set,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if ((set - rise).TotalHours > 30)
            return SampledPeak(rule, station, rise, set, cancellationToken);
        var riseTime = ToAstroTime(rise);
        var setTime = ToAstroTime(set);
        var transit = Astronomy.SearchHourAngle(Body.Moon, observer, 0.0, riseTime).time;
        if (transit.ut < riseTime.ut || transit.ut > setTime.ut)
            transit = riseTime.AddDays((setTime.ut - riseTime.ut) / 2.0);
        var equator = Astronomy.Equator(Body.Moon, transit, observer, EquatorEpoch.OfDate, Aberration.Corrected);
        var horizon = Astronomy.Horizon(transit, observer, equator.ra, equator.dec, Refraction.None);
        return (transit.ToUtcDateTime(), horizon.altitude);
    }

    private static PassInfo BuildSampled(
        MoonVisibilityRule rule,
        StationPosition station,
        DateTime rise,
        DateTime set,
        CancellationToken cancellationToken) =>
        BuildPass(station, rise, set, SampledPeak(rule, station, rise, set, cancellationToken));

    private static PassInfo BuildPass(
        StationPosition station, DateTime riseUtc, DateTime setUtc, (DateTime Utc, double ElevationDeg) peak)
    {
        var aos = MoonEphemeris.At(riseUtc, station.LatitudeDeg, station.LongitudeDeg, station.HeightMetres);
        var los = MoonEphemeris.At(setUtc, station.LatitudeDeg, station.LongitudeDeg, station.HeightMetres);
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
