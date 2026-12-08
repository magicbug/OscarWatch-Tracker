using OscarWatch.Core.Display;
using OscarWatch.Core.Models;
using OscarWatch.Core.Orbit;
using Zeptomoby.OrbitTools;
using SatelliteOrbit = Zeptomoby.OrbitTools.Orbit;

namespace OscarWatch.Orbit;

public sealed class BruteForcePassPredictor : IPassPredictor
{
    private static readonly TimeSpan CoarseStep = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan RefineTolerance = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan InProgressLookback = TimeSpan.FromHours(3);
    // Conservative upper bound on below-horizon elevation rise rate (deg/s) for adaptive stepping.
    private const double ConservativeMaxRiseRateDegPerSec = 0.35;
    private const double AdaptiveMarginDeg = 10.0;
    private const int MaxAdaptiveStepSeconds = 240;

    public Task<IReadOnlyList<PassInfo>> GetPassesAsync(
        SatelliteCatalogEntry satellite,
        GroundStation site,
        DateTime utcStart,
        DateTime utcEnd,
        double minimumElevationDeg,
        CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            var orbit = OrbitToolsMapping.CreateOrbit(satellite);
            var groundSite = OrbitToolsMapping.CreateSite(site);
            var mask = (site.HorizonMask ?? new HorizonMask()).Compile();

            var passes = new List<PassInfo>();
            var t = utcStart;
            var prevStep = CoarseStep;
            var inPass = false;
            DateTime? aos = null;
            double maxEl = double.MinValue;
            DateTime maxElTime = t;
            double aosAz = 0;

            while (t <= utcEnd)
            {
                cancellationToken.ThrowIfCancellationRequested();
                // One PositionEci + GetLookAngle per coarse sample.
                var (visible, el, failed) = EvaluateCoarseSampleCore(orbit, groundSite, mask, minimumElevationDeg, t);

                if (!inPass && visible)
                {
                    inPass = true;
                    DateTime riseBefore;
                    DateTime riseAfter;
                    if (t == utcStart)
                    {
                        (riseBefore, riseAfter) = FindRiseWindowBefore(
                            orbit, groundSite, mask, minimumElevationDeg, utcStart, utcStart - InProgressLookback);
                    }
                    else if (prevStep > CoarseStep)
                    {
                        (riseBefore, riseAfter) = FindRiseBracketBackward(
                            orbit, groundSite, mask, minimumElevationDeg, t, t - prevStep);
                    }
                    else
                    {
                        riseBefore = t - CoarseStep;
                        riseAfter = t;
                    }

                    (var refinedAos, aosAz) = RefineBoundary(
                        orbit, groundSite, mask, minimumElevationDeg, riseBefore, riseAfter, rising: true);
                    aos = refinedAos;
                    maxEl = double.MinValue;
                    maxElTime = refinedAos;
                    for (var scan = refinedAos; scan <= t; scan += CoarseStep)
                    {
                        var (_, scanEl, _) = EvaluateCoarseSampleCore(orbit, groundSite, mask, minimumElevationDeg, scan);
                        if (scanEl > maxEl)
                        {
                            maxEl = scanEl;
                            maxElTime = scan;
                        }
                    }

                    if (el > maxEl)
                    {
                        maxEl = el;
                        maxElTime = t;
                    }

                    prevStep = CoarseStep;
                    t += CoarseStep;
                    continue;
                }

                if (inPass)
                {
                    if (el > maxEl)
                    {
                        maxEl = el;
                        maxElTime = t;
                    }

                    if (!visible)
                    {
                        var (los, losAz) = RefineBoundary(
                            orbit, groundSite, mask, minimumElevationDeg, t - CoarseStep, t, rising: false);

                        passes.Add(new PassInfo
                        {
                            SatelliteName = satellite.Name,
                            NoradId = satellite.NoradId,
                            AosUtc = PassUtc.Normalize(aos!.Value),
                            LosUtc = PassUtc.Normalize(los),
                            MaxElevationDeg = maxEl,
                            MaxElevationUtc = PassUtc.Normalize(maxElTime),
                            AosAzimuthDeg = aosAz,
                            LosAzimuthDeg = losAz
                        });

                        inPass = false;
                        aos = null;
                        maxEl = double.MinValue;
                    }

                    prevStep = CoarseStep;
                    t += CoarseStep;
                    continue;
                }

                // Below the geometric horizon and not in a pass: adapt step size safely when well below 0°.
                var step = ComputeAdaptiveBelowHorizonStep(el, failed);
                prevStep = step;
                t += step;
            }

            return (IReadOnlyList<PassInfo>)passes;
        }, cancellationToken);
    }

    public Task<IReadOnlyList<PassInfo>> GetPassesOverlappingWindowsAsync(
        SatelliteCatalogEntry satellite,
        GroundStation site,
        DateTime utcStart,
        DateTime utcEnd,
        double minimumElevationDeg,
        IReadOnlyList<(DateTime StartUtc, DateTime EndUtc)> searchWindows,
        CancellationToken cancellationToken = default)
    {
        if (searchWindows.Count == 0)
            return Task.FromResult<IReadOnlyList<PassInfo>>([]);

        return Task.Run(() =>
        {
            var orbit = OrbitToolsMapping.CreateOrbit(satellite);
            var groundSite = OrbitToolsMapping.CreateSite(site);
            var mask = (site.HorizonMask ?? new HorizonMask()).Compile();

            var passes = new List<PassInfo>();
            var orderedWindows = EnsureSortedByStart(searchWindows);
            var lastEmittedLos = DateTime.MinValue;

            for (var wi = 0; wi < orderedWindows.Count; wi++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var (winStart, winEnd) = orderedWindows[wi];
                if (winStart < utcStart)
                    winStart = utcStart;
                if (winEnd > utcEnd)
                    winEnd = utcEnd;
                if (winEnd <= winStart)
                    continue;

                // Skip window portions already covered by a previously emitted remote pass, aligning
                // resumption to the utcStart-anchored coarse grid.
                var scanStart = winStart;
                if (lastEmittedLos > DateTime.MinValue)
                {
                    var resumeAfter = NextGridTickAfter(utcStart, CoarseStep, lastEmittedLos);
                    if (resumeAfter > scanStart)
                        scanStart = resumeAfter;
                }

                if (scanStart > winEnd)
                    continue;

                var t = scanStart;
                var prevT = scanStart;
                var probedWinEnd = false;
                while (t <= winEnd)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (t == winEnd)
                        probedWinEnd = true;

                    var (visible, el, _) = EvaluateCoarseSampleCore(orbit, groundSite, mask, minimumElevationDeg, t);
                    if (!visible)
                    {
                        prevT = t;
                        // Preserve utcStart-anchored 30 s grid probes inside the window plus winEnd.
                        var next = NextGridTickAfter(utcStart, CoarseStep, t);
                        if (next > winEnd && !probedWinEnd)
                            t = winEnd;
                        else
                            t = next;
                        continue;
                    }

                    // Found remote visibility overlapping this local window; trace full pass [AOS, LOS].
                    DateTime riseBefore;
                    DateTime riseAfter;
                    if (t == scanStart)
                    {
                        var baseLimit = utcStart - InProgressLookback;
                        var lookbackLimit = lastEmittedLos > baseLimit ? lastEmittedLos : baseLimit;
                        (riseBefore, riseAfter) = FindRiseWindowBefore(
                            orbit, groundSite, mask, minimumElevationDeg, t, lookbackLimit);
                    }
                    else
                    {
                        riseBefore = prevT;
                        riseAfter = t;
                    }

                    var (aos, aosAz) = RefineBoundary(
                        orbit, groundSite, mask, minimumElevationDeg, riseBefore, riseAfter, rising: true);

                    var maxEl = double.MinValue;
                    var maxElTime = aos;
                    for (var scan = aos; scan <= t; scan += CoarseStep)
                    {
                        var (_, scanEl, _) = EvaluateCoarseSampleCore(orbit, groundSite, mask, minimumElevationDeg, scan);
                        if (scanEl > maxEl)
                        {
                            maxEl = scanEl;
                            maxElTime = scan;
                        }
                    }

                    if (el > maxEl)
                    {
                        maxEl = el;
                        maxElTime = t;
                    }

                    // Follow pass forward along the utcStart-anchored coarse grid until LOS
                    // (probing utcEnd explicitly so passes ending in the final partial interval are kept).
                    DateTime? los = null;
                    double losAz = 0;
                    var prevForward = t;
                    var forward = NextGridTickAfter(utcStart, CoarseStep, t);
                    if (forward > utcEnd && t < utcEnd)
                        forward = utcEnd;

                    var probedUtcEnd = false;
                    while (forward <= utcEnd)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (forward == utcEnd)
                            probedUtcEnd = true;

                        var (fwdVisible, fwdEl, _) = EvaluateCoarseSampleCore(
                            orbit, groundSite, mask, minimumElevationDeg, forward);
                        if (fwdEl > maxEl)
                        {
                            maxEl = fwdEl;
                            maxElTime = forward;
                        }

                        if (!fwdVisible)
                        {
                            (los, losAz) = RefineBoundary(
                                orbit, groundSite, mask, minimumElevationDeg, prevForward, forward, rising: false);
                            prevT = forward;
                            var nextAfterLos = NextGridTickAfter(utcStart, CoarseStep, forward);
                            if (forward < winEnd && nextAfterLos > winEnd && !probedWinEnd)
                                t = winEnd;
                            else
                                t = nextAfterLos;
                            break;
                        }

                        prevForward = forward;
                        var nextForward = NextGridTickAfter(utcStart, CoarseStep, forward);
                        if (nextForward > utcEnd && !probedUtcEnd)
                            forward = utcEnd;
                        else
                            forward = nextForward;
                    }

                    if (los is null)
                    {
                        // Pass did not end before utcEnd (same as full scan, which does not emit unclosed passes).
                        return (IReadOnlyList<PassInfo>)passes;
                    }

                    passes.Add(new PassInfo
                    {
                        SatelliteName = satellite.Name,
                        NoradId = satellite.NoradId,
                        AosUtc = PassUtc.Normalize(aos),
                        LosUtc = PassUtc.Normalize(los.Value),
                        MaxElevationDeg = maxEl,
                        MaxElevationUtc = PassUtc.Normalize(maxElTime),
                        AosAzimuthDeg = aosAz,
                        LosAzimuthDeg = losAz
                    });

                    lastEmittedLos = los.Value;
                }
            }

            return (IReadOnlyList<PassInfo>)passes;
        }, cancellationToken);
    }

    private static DateTime NextGridTickAfter(DateTime gridOrigin, TimeSpan step, DateTime after)
    {
        var stepTicks = step.Ticks;
        var deltaTicks = after.Ticks - gridOrigin.Ticks;
        if (deltaTicks < 0)
            return gridOrigin;

        var nextStepIndex = (deltaTicks / stepTicks) + 1;
        return new DateTime(gridOrigin.Ticks + nextStepIndex * stepTicks, gridOrigin.Kind);
    }

    private static IReadOnlyList<(DateTime StartUtc, DateTime EndUtc)> EnsureSortedByStart(
        IReadOnlyList<(DateTime StartUtc, DateTime EndUtc)> windows)
    {
        if (windows.Count <= 1)
            return windows;

        var needsSort = false;
        for (var i = 1; i < windows.Count; i++)
        {
            if (windows[i].StartUtc < windows[i - 1].StartUtc)
            {
                needsSort = true;
                break;
            }
        }

        if (!needsSort)
            return windows;

        var sorted = new (DateTime StartUtc, DateTime EndUtc)[windows.Count];
        for (var i = 0; i < windows.Count; i++)
            sorted[i] = windows[i];
        Array.Sort(sorted, static (a, b) => a.StartUtc.CompareTo(b.StartUtc));
        return sorted;
    }

    private static TimeSpan ComputeAdaptiveBelowHorizonStep(
        double elevationDeg,
        bool failed)
    {
        // Only adapt steps well below the 0° geometric horizon where slant range bounds
        // elevation rise rate; above the horizon keep strict 30 s steps for high-elevation cutoffs.
        if (failed || elevationDeg >= -(AdaptiveMarginDeg + 2.0))
            return CoarseStep;

        var deficitDeg = -elevationDeg;
        var safeSeconds = (int)((deficitDeg - AdaptiveMarginDeg) / ConservativeMaxRiseRateDegPerSec);
        var snappedSeconds = (safeSeconds / 30) * 30;
        if (snappedSeconds <= 30)
            return CoarseStep;

        return TimeSpan.FromSeconds(Math.Min(snappedSeconds, MaxAdaptiveStepSeconds));
    }

    private static (DateTime Before, DateTime After) FindRiseBracketBackward(
        SatelliteOrbit orbit,
        Site groundSite,
        CompiledHorizonMask mask,
        double minimumElevationDeg,
        DateTime visibleTime,
        DateTime lowerBound)
    {
        var after = visibleTime;
        for (var probe = visibleTime - CoarseStep; probe > lowerBound; probe -= CoarseStep)
        {
            var (visible, _, _) = EvaluateCoarseSampleCore(orbit, groundSite, mask, minimumElevationDeg, probe);
            if (!visible)
                return (probe, after);
            after = probe;
        }

        return (lowerBound, after);
    }

    private static (DateTime Before, DateTime After) FindRiseWindowBefore(
        SatelliteOrbit orbit,
        Site groundSite,
        CompiledHorizonMask mask,
        double minimumElevationDeg,
        DateTime visibleTime,
        DateTime limit)
    {
        var after = visibleTime;
        for (var probe = visibleTime - CoarseStep; probe >= limit; probe -= CoarseStep)
        {
            var (visible, _, _) = EvaluateCoarseSampleCore(orbit, groundSite, mask, minimumElevationDeg, probe);
            if (!visible)
                return (probe, after);
            after = probe;
        }

        return (limit, limit + CoarseStep);
    }

    /// <summary>
    /// Coarse-step visibility and elevation from a single look-angle evaluation.
    /// </summary>
    internal static (bool Visible, double ElevationDeg) EvaluateCoarseSample(
        SatelliteOrbit orbit,
        Site groundSite,
        HorizonMask mask,
        double minimumElevationDeg,
        DateTime time)
    {
        var (visible, el, _) = EvaluateCoarseSampleCore(
            orbit, groundSite, mask.Compile(), minimumElevationDeg, time);
        return (visible, el);
    }

    private static (bool Visible, double ElevationDeg, bool Failed) EvaluateCoarseSampleCore(
        SatelliteOrbit orbit,
        Site groundSite,
        CompiledHorizonMask mask,
        double minimumElevationDeg,
        DateTime time)
    {
        try
        {
            var look = groundSite.GetLookAngle(orbit.PositionEci(time));
            var visible = look.ElevationDeg >= mask.EffectiveFloor(look.AzimuthDeg, minimumElevationDeg);
            return (visible, look.ElevationDeg, false);
        }
        catch
        {
            return (false, -90, true);
        }
    }

    private static (DateTime Time, double AzimuthDeg) RefineBoundary(
        SatelliteOrbit orbit,
        Site site,
        CompiledHorizonMask mask,
        double minimumElevationDeg,
        DateTime before,
        DateTime after,
        bool rising)
    {
        var lo = before;
        var hi = after;
        double lastAz = 0;
        var lastAzTime = before;
        var hasAz = false;

        while ((hi - lo) > RefineTolerance)
        {
            var mid = lo + (hi - lo) / 2;
            var (above, az, ok) = TryEvaluateVisibilityAndAzimuth(orbit, site, mask, minimumElevationDeg, mid);
            if (ok)
            {
                lastAz = az;
                lastAzTime = mid;
                hasAz = true;
            }

            if (rising)
            {
                if (above)
                    hi = mid;
                else
                    lo = mid;
            }
            else
            {
                if (above)
                    lo = mid;
                else
                    hi = mid;
            }
        }

        if (hasAz)
            return (lastAzTime, lastAz);

        var boundary = lo + (hi - lo) / 2;
        return (boundary, AzAt(orbit, site, boundary));
    }

    private static (bool Visible, double AzimuthDeg, bool Succeeded) TryEvaluateVisibilityAndAzimuth(
        SatelliteOrbit orbit,
        Site site,
        CompiledHorizonMask mask,
        double minimumElevationDeg,
        DateTime time)
    {
        try
        {
            var look = site.GetLookAngle(orbit.PositionEci(time));
            var visible = look.ElevationDeg >= mask.EffectiveFloor(look.AzimuthDeg, minimumElevationDeg);
            return (visible, look.AzimuthDeg, true);
        }
        catch
        {
            return (false, 0, false);
        }
    }

    private static double AzAt(SatelliteOrbit orbit, Site site, DateTime time)
    {
        try
        {
            return site.GetLookAngle(orbit.PositionEci(time)).AzimuthDeg;
        }
        catch
        {
            return 0;
        }
    }
}
