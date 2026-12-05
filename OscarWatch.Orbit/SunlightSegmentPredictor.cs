using OscarWatch.Core.Models;
using OscarWatch.Core.Orbit;

namespace OscarWatch.Orbit;

public sealed class SunlightSegmentPredictor : IIlluminationPredictor
{
    private static readonly TimeSpan CoarseStep = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan RefineTolerance = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan SunRefreshInterval = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan ParallelThreshold = TimeSpan.FromDays(7);

    public SunlightSegmentPredictor(IOrbitPropagator propagator)
    {
        // Kept for DI constructor compatibility; prediction uses dedicated local Orbit instances
        // so long-horizon sweeps never contend with live tracking on the shared propagator.
        _ = propagator;
    }

    public Task<IReadOnlyList<IlluminationSegment>> PredictAsync(
        SatelliteCatalogEntry satellite,
        DateTime utcStart,
        TimeSpan duration,
        CancellationToken cancellationToken = default)
    {
        return Task.Run(
            () => PredictCore(satellite, utcStart, duration, cancellationToken),
            cancellationToken);
    }

    private static IReadOnlyList<IlluminationSegment> PredictCore(
        SatelliteCatalogEntry satellite,
        DateTime utcStart,
        TimeSpan duration,
        CancellationToken cancellationToken)
    {
        if (duration <= TimeSpan.Zero)
            return [];

        var utcEnd = utcStart + duration;
        var workerCount = Math.Max(1, Environment.ProcessorCount - 1);
        if (duration <= ParallelThreshold || workerCount <= 1)
            return PredictRange(satellite, utcStart, utcEnd, cancellationToken);

        var chunkCount = Math.Min(workerCount, (int)Math.Ceiling(duration.TotalDays / 7.0));
        // Align internal chunk boundaries to CoarseStep multiples; PredictRange also samples its exact
        // endpoint so any trailing partial interval refines transitions accurately.
        var totalSteps = duration.Ticks / CoarseStep.Ticks;
        var stepsPerChunk = Math.Max(1L, totalSteps / chunkCount);
        var chunkResults = new List<IlluminationSegment>[chunkCount];

        Parallel.For(
            0,
            chunkCount,
            new ParallelOptions
            {
                MaxDegreeOfParallelism = workerCount,
                CancellationToken = cancellationToken
            },
            chunkIndex =>
            {
                var start = chunkIndex == 0
                    ? utcStart
                    : utcStart.AddTicks(stepsPerChunk * chunkIndex * CoarseStep.Ticks);
                var end = chunkIndex == chunkCount - 1
                    ? utcEnd
                    : utcStart.AddTicks(stepsPerChunk * (chunkIndex + 1) * CoarseStep.Ticks);
                chunkResults[chunkIndex] = PredictRange(satellite, start, end, cancellationToken);
            });

        var merged = new List<IlluminationSegment>();
        for (var i = 0; i < chunkCount; i++)
        {
            var part = chunkResults[i];
            for (var j = 0; j < part.Count; j++)
            {
                var seg = part[j];
                if (merged.Count > 0 && merged[^1].IsSunlit == seg.IsSunlit)
                {
                    merged[^1] = new IlluminationSegment
                    {
                        StartUtc = merged[^1].StartUtc,
                        EndUtc = seg.EndUtc,
                        IsSunlit = seg.IsSunlit
                    };
                }
                else
                {
                    merged.Add(seg);
                }
            }
        }

        return merged;
    }

    internal static List<IlluminationSegment> PredictRange(
        SatelliteCatalogEntry satellite,
        DateTime utcStart,
        DateTime utcEnd,
        CancellationToken cancellationToken)
    {
        // Dedicated local Orbit eliminates lock contention with live tracking and avoids GeoTime overhead.
        var orbit = OrbitToolsMapping.CreateOrbit(satellite);
        var segments = new List<IlluminationSegment>();

        var sunT0 = DateTime.MinValue;
        var sunT1 = DateTime.MinValue;
        EciPosition sunUnit0 = default;
        EciPosition sunUnit1 = default;
        var sunValid0 = false;
        var sunValid1 = false;

        // Smoothly interpolate the normalized Sun vector across 30-minute brackets (~0.02° solar arc;
        // chord error < 2e-8). Because CoarseStep (1 min) evenly divides SunRefreshInterval (30 min),
        // coarse samples and bisection midpoints always use the exact same continuous Sun function.
        bool GetInterpolatedSunUnit(DateTime time, out EciPosition sunUnit)
        {
            if (sunT1 == DateTime.MinValue || time < sunT0 || time > sunT1)
            {
                if (sunT1 != DateTime.MinValue && time > sunT1 && time <= sunT1 + SunRefreshInterval)
                {
                    sunT0 = sunT1;
                    sunUnit0 = sunUnit1;
                    sunValid0 = sunValid1;
                    sunT1 = sunT0 + SunRefreshInterval;
                    sunValid1 = SatelliteIllumination.TryNormalizeSun(
                        SunPositionCalculator.GetPosition(sunT1), out sunUnit1);
                }
                else
                {
                    sunT0 = time;
                    sunValid0 = SatelliteIllumination.TryNormalizeSun(
                        SunPositionCalculator.GetPosition(sunT0), out sunUnit0);
                    sunT1 = sunT0 + SunRefreshInterval;
                    sunValid1 = SatelliteIllumination.TryNormalizeSun(
                        SunPositionCalculator.GetPosition(sunT1), out sunUnit1);
                }
            }

            if (!sunValid0 || !sunValid1)
            {
                sunUnit = default;
                return false;
            }

            var alpha = (time - sunT0).Ticks / (double)(sunT1 - sunT0).Ticks;
            sunUnit = new EciPosition(
                sunUnit0.XKm + alpha * (sunUnit1.XKm - sunUnit0.XKm),
                sunUnit0.YKm + alpha * (sunUnit1.YKm - sunUnit0.YKm),
                sunUnit0.ZKm + alpha * (sunUnit1.ZKm - sunUnit0.ZKm));
            return true;
        }

        bool IsSunlitAt(DateTime time)
        {
            if (!GetInterpolatedSunUnit(time, out var sunUnit))
                return true;

            try
            {
                var eci = OrbitToolsMapping.ToEciPosition(orbit.PositionEci(time));
                return SatelliteIllumination.IsSunlitWithUnitSun(eci, sunUnit);
            }
            catch
            {
                return true;
            }
        }

        DateTime RefineTransition(DateTime before, DateTime after, bool sunlitBefore)
        {
            var lo = before;
            var hi = after;

            while ((hi - lo) > RefineTolerance)
            {
                var mid = lo + (hi - lo) / 2;
                var midSunlit = IsSunlitAt(mid);
                if (midSunlit == sunlitBefore)
                    lo = mid;
                else
                    hi = mid;
            }

            return lo + (hi - lo) / 2;
        }

        var currentSunlit = IsSunlitAt(utcStart);
        var segmentStart = utcStart;
        var prevT = utcStart;

        var t = utcStart + CoarseStep;
        if (t > utcEnd && utcStart < utcEnd)
            t = utcEnd;

        var probedEnd = false;
        while (t <= utcEnd)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (t == utcEnd)
                probedEnd = true;

            var sunlit = IsSunlitAt(t);
            if (sunlit != currentSunlit)
            {
                var boundary = RefineTransition(prevT, t, currentSunlit);
                segments.Add(new IlluminationSegment
                {
                    StartUtc = segmentStart,
                    EndUtc = boundary,
                    IsSunlit = currentSunlit
                });
                segmentStart = boundary;
                currentSunlit = sunlit;
            }

            prevT = t;
            var next = t + CoarseStep;
            if (next > utcEnd && !probedEnd)
                t = utcEnd;
            else
                t = next;
        }

        if (segmentStart < utcEnd)
        {
            segments.Add(new IlluminationSegment
            {
                StartUtc = segmentStart,
                EndUtc = utcEnd,
                IsSunlit = currentSunlit
            });
        }

        return segments;
    }
}
