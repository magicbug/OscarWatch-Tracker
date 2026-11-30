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
            var mask = site.HorizonMask ?? new HorizonMask();

            var passes = new List<PassInfo>();
            var t = utcStart;
            var inPass = false;
            DateTime? aos = null;
            double maxEl = double.MinValue;
            DateTime maxElTime = t;
            double aosAz = 0;
            double losAz = 0;

            while (t <= utcEnd)
            {
                cancellationToken.ThrowIfCancellationRequested();
                // One PositionEci + GetLookAngle per coarse sample (was IsVisible + ElAt).
                var (visible, el) = EvaluateCoarseSample(orbit, groundSite, mask, minimumElevationDeg, t);

                if (!inPass && visible)
                {
                    inPass = true;
                    var riseBefore = t - CoarseStep;
                    var riseAfter = t;
                    if (t == utcStart)
                        (riseBefore, riseAfter) = FindRiseWindowBefore(
                            orbit, groundSite, mask, minimumElevationDeg, utcStart);

                    aos = RefineBoundary(orbit, groundSite, mask, minimumElevationDeg, riseBefore, riseAfter, rising: true);
                    aosAz = AzAt(orbit, groundSite, aos.Value);
                    maxEl = double.MinValue;
                    maxElTime = aos.Value;
                    for (var scan = aos.Value; scan <= t; scan += CoarseStep)
                    {
                        var (_, scanEl) = EvaluateCoarseSample(orbit, groundSite, mask, minimumElevationDeg, scan);
                        if (scanEl > maxEl)
                        {
                            maxEl = scanEl;
                            maxElTime = scan;
                        }
                    }

                    if (maxEl == double.MinValue)
                    {
                        maxEl = el;
                        maxElTime = t;
                    }
                }
                else if (inPass)
                {
                    if (el > maxEl)
                    {
                        maxEl = el;
                        maxElTime = t;
                    }

                    if (!visible)
                    {
                        var los = RefineBoundary(orbit, groundSite, mask, minimumElevationDeg, t - CoarseStep, t, rising: false);
                        losAz = AzAt(orbit, groundSite, los);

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
                }

                t += CoarseStep;
            }

            return (IReadOnlyList<PassInfo>)passes;
        }, cancellationToken);
    }

    private static (DateTime Before, DateTime After) FindRiseWindowBefore(
        SatelliteOrbit orbit,
        Site groundSite,
        HorizonMask mask,
        double minimumElevationDeg,
        DateTime utcStart)
    {
        var limit = utcStart - InProgressLookback;
        var after = utcStart;
        for (var probe = utcStart - CoarseStep; probe >= limit; probe -= CoarseStep)
        {
            var (visible, _) = EvaluateCoarseSample(orbit, groundSite, mask, minimumElevationDeg, probe);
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
        try
        {
            var look = groundSite.GetLookAngle(orbit.PositionEci(time));
            var visible = look.ElevationDeg >= mask.EffectiveFloor(look.AzimuthDeg, minimumElevationDeg);
            return (visible, look.ElevationDeg);
        }
        catch
        {
            return (false, -90);
        }
    }

    private static DateTime RefineBoundary(
        SatelliteOrbit orbit,
        Site site,
        HorizonMask mask,
        double minimumElevationDeg,
        DateTime before,
        DateTime after,
        bool rising)
    {
        var lo = before;
        var hi = after;

        while ((hi - lo) > RefineTolerance)
        {
            var mid = lo + (hi - lo) / 2;
            var above = IsVisibleAt(orbit, site, mask, minimumElevationDeg, mid);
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

        return lo + (hi - lo) / 2;
    }

    private static bool IsVisibleAt(
        SatelliteOrbit orbit,
        Site site,
        HorizonMask mask,
        double minimumElevationDeg,
        DateTime time)
    {
        try
        {
            var look = site.GetLookAngle(orbit.PositionEci(time));
            return look.ElevationDeg >= mask.EffectiveFloor(look.AzimuthDeg, minimumElevationDeg);
        }
        catch
        {
            return false;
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
