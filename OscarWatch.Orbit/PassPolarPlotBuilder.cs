using OscarWatch.Core.Display;
using OscarWatch.Core.Models;
using OscarWatch.Core.Orbit;

namespace OscarWatch.Orbit;

public static class PassPolarPlotBuilder
{
    private static readonly TimeSpan SampleStep = TimeSpan.FromSeconds(15);

    public static PassPolarPlotData Build(
        SatelliteCatalogEntry satellite,
        IOrbitPropagator propagator,
        GroundStation site,
        PassInfo pass,
        bool useFullPass,
        DateTime mutualStartUtc,
        DateTime mutualEndUtc,
        double minimumElevationDeg = 0,
        bool includeMutualMarkers = true)
    {
        var plotStart = useFullPass ? pass.AosUtc : Max(pass.AosUtc, mutualStartUtc);
        var plotEnd = useFullPass ? pass.LosUtc : Min(pass.LosUtc, mutualEndUtc);
        if (plotEnd <= plotStart)
        {
            plotStart = pass.AosUtc;
            plotEnd = pass.LosUtc;
        }

        var samples = SamplePass(satellite, propagator, site, plotStart, plotEnd, minimumElevationDeg);
        var segments = BuildSegments(samples);
        var (aosAz, losAz, maxEl) = ComputePlotStats(
            satellite,
            propagator,
            site,
            pass,
            plotStart,
            plotEnd,
            samples,
            useFullPass);

        return new PassPolarPlotData
        {
            StationLabel = string.IsNullOrWhiteSpace(site.GridSquare)
                ? site.DisplayName
                : site.GridSquare.ToUpperInvariant(),
            AosAzimuthDeg = aosAz,
            LosAzimuthDeg = losAz,
            MaxElevationDeg = maxEl,
            Segments = segments,
            Samples = samples.Select(s => new PassPolarPlotSample
            {
                Utc = s.Utc,
                AzimuthDeg = s.AzimuthDeg,
                ElevationDeg = s.ElevationDeg
            }).ToArray(),
            MutualStart = includeMutualMarkers
                ? TryMarkerAt(satellite, propagator, site, mutualStartUtc, PassPolarPlotMarkerKind.MutualWindowStart, minimumElevationDeg)
                : null,
            MutualEnd = includeMutualMarkers
                ? TryMarkerAt(satellite, propagator, site, mutualEndUtc, PassPolarPlotMarkerKind.MutualWindowEnd, minimumElevationDeg)
                : null
        };
    }

    private static List<(DateTime Utc, double AzimuthDeg, double ElevationDeg, bool IsSunlit)> SamplePass(
        SatelliteCatalogEntry satellite,
        IOrbitPropagator propagator,
        GroundStation site,
        DateTime startUtc,
        DateTime endUtc,
        double minimumElevationDeg)
    {
        var samples = new List<(DateTime, double, double, bool)>();
        var compiledMask = site.HorizonMask?.Compile() ?? default;
        // Sun direction moves ~0.004°/min, so one normalized vector at the pass midpoint suffices.
        var midUtc = startUtc + TimeSpan.FromTicks((endUtc - startUtc).Ticks / 2);
        var hasSunUnit = SatelliteIllumination.TryNormalizeSun(SunPositionCalculator.GetPosition(midUtc), out var sunUnit);

        for (var t = startUtc; t <= endUtc; t += SampleStep)
        {
            if (!TrySample(satellite, propagator, site, t, out var geometry))
                continue;
            if (geometry.LookAngles is not { } look)
                continue;
            if (look.ElevationDeg < compiledMask.EffectiveFloor(look.AzimuthDeg, minimumElevationDeg))
                continue;

            var sunlit = !hasSunUnit || SatelliteIllumination.IsSunlitWithUnitSun(geometry.Eci, sunUnit);
            samples.Add((t, look.AzimuthDeg, look.ElevationDeg, sunlit));
        }

        if (samples.Count == 0 || samples[^1].Item1 < endUtc)
        {
            if (!TrySample(satellite, propagator, site, endUtc, out var geometry))
                return samples;

            if (geometry.LookAngles is { } look
                && look.ElevationDeg >= compiledMask.EffectiveFloor(look.AzimuthDeg, minimumElevationDeg))
            {
                var sunlit = !hasSunUnit || SatelliteIllumination.IsSunlitWithUnitSun(geometry.Eci, sunUnit);
                samples.Add((endUtc, look.AzimuthDeg, look.ElevationDeg, sunlit));
            }
        }

        return samples;
    }

    private static IReadOnlyList<PassPolarPlotSegment> BuildSegments(
        List<(DateTime Utc, double AzimuthDeg, double ElevationDeg, bool IsSunlit)> samples)
    {
        if (samples.Count == 0)
            return [];

        var segments = new List<PassPolarPlotSegment>();
        var currentSunlit = samples[0].IsSunlit;
        var currentPoints = new List<(double, double)> { (samples[0].AzimuthDeg, samples[0].ElevationDeg) };

        for (var i = 1; i < samples.Count; i++)
        {
            var sample = samples[i];
            if (sample.IsSunlit == currentSunlit)
            {
                currentPoints.Add((sample.AzimuthDeg, sample.ElevationDeg));
                continue;
            }

            segments.Add(new PassPolarPlotSegment
            {
                IsSunlit = currentSunlit,
                Points = currentPoints.ToArray()
            });
            currentSunlit = sample.IsSunlit;
            currentPoints = [(sample.AzimuthDeg, sample.ElevationDeg)];
        }

        segments.Add(new PassPolarPlotSegment
        {
            IsSunlit = currentSunlit,
            Points = currentPoints.ToArray()
        });

        return segments;
    }

    private static (double AosAzimuthDeg, double LosAzimuthDeg, double MaxElevationDeg) ComputePlotStats(
        SatelliteCatalogEntry satellite,
        IOrbitPropagator propagator,
        GroundStation site,
        PassInfo pass,
        DateTime plotStart,
        DateTime plotEnd,
        List<(DateTime Utc, double AzimuthDeg, double ElevationDeg, bool IsSunlit)> samples,
        bool useFullPass)
    {
        if (useFullPass)
            return (pass.AosAzimuthDeg, pass.LosAzimuthDeg, pass.MaxElevationDeg);

        try
        {
            var aos = propagator.GetLookAngles(satellite.NoradId, site, plotStart, includeRangeRate: false);
            var los = propagator.GetLookAngles(satellite.NoradId, site, plotEnd, includeRangeRate: false);
            var maxEl = samples.Count > 0
                ? samples.Max(s => s.ElevationDeg)
                : 0.0;

            return (aos.AzimuthDeg, los.AzimuthDeg, maxEl);
        }
        catch (Exception)
        {
            var maxEl = samples.Count > 0 ? samples.Max(s => s.ElevationDeg) : pass.MaxElevationDeg;
            return (pass.AosAzimuthDeg, pass.LosAzimuthDeg, maxEl);
        }
    }

    private static bool TrySample(
        SatelliteCatalogEntry satellite,
        IOrbitPropagator propagator,
        GroundStation site,
        DateTime utc,
        out LiveSatelliteGeometry geometry)
    {
        try
        {
            geometry = propagator.GetLiveGeometry(satellite.NoradId, site, utc, includeRangeRate: false);
            return true;
        }
        catch (Exception)
        {
            // A decayed element set must not fail the whole plot.
            geometry = default;
            return false;
        }
    }

    private static PassPolarPlotMarker? TryMarkerAt(
        SatelliteCatalogEntry satellite,
        IOrbitPropagator propagator,
        GroundStation site,
        DateTime utc,
        PassPolarPlotMarkerKind kind,
        double minimumElevationDeg)
    {
        LookAngles look;
        try
        {
            look = propagator.GetLookAngles(satellite.NoradId, site, utc, includeRangeRate: false);
        }
        catch (Exception)
        {
            return null;
        }

        if (HorizonMaskPolarGeometry.IsObstructed(
                site.HorizonMask, look.AzimuthDeg, look.ElevationDeg, minimumElevationDeg))
            return null;

        return new PassPolarPlotMarker
        {
            AzimuthDeg = look.AzimuthDeg,
            ElevationDeg = look.ElevationDeg,
            Kind = kind
        };
    }

    private static DateTime Max(DateTime a, DateTime b) => a > b ? a : b;

    private static DateTime Min(DateTime a, DateTime b) => a < b ? a : b;
}
