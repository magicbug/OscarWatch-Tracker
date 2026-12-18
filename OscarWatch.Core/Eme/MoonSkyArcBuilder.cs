using OscarWatch.Core.Models;

namespace OscarWatch.Core.Eme;

/// <summary>
/// Builds the Moon's sky-plot arc for the current or upcoming above-horizon window at a station.
/// </summary>
public static class MoonSkyArcBuilder
{
    private static readonly TimeSpan SampleStep = TimeSpan.FromMinutes(10);

    public static IReadOnlyList<SkyPlotPathPoint> Build(
        StationPosition station,
        MoonVisibilityRule rule,
        DateTime utc,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!double.IsFinite(station.LatitudeDeg)
            || !double.IsFinite(station.LongitudeDeg)
            || !double.IsFinite(station.HeightMetres))
        {
            return [];
        }

        var horizonRule = new MoonVisibilityRule(0.0, rule.MaximumElevationDeg, null);
        var windows = MoonWindows.Find(horizonRule, station, utc.AddHours(-16), utc.AddHours(28), cancellationToken);
        PassInfo? activeOrNext = null;
        for (var i = 0; i < windows.Count; i++)
        {
            if (windows[i].LosUtc > utc)
            {
                activeOrNext = windows[i];
                break;
            }
        }

        if (activeOrNext is not { } win)
            return [];

        var points = new List<SkyPlotPathPoint>();
        for (var t = win.AosUtc; t <= win.LosUtc; t += SampleStep)
        {
            cancellationToken.ThrowIfCancellationRequested();
            TryAdd(station, t, points);
        }

        if (win.LosUtc > win.AosUtc)
        {
            cancellationToken.ThrowIfCancellationRequested();
            TryAdd(station, win.LosUtc, points);
        }

        return points;
    }

    private static void TryAdd(StationPosition station, DateTime utc, List<SkyPlotPathPoint> points)
    {
        var sample = MoonEphemeris.At(utc, station.LatitudeDeg, station.LongitudeDeg, station.HeightMetres);
        if (sample is null || sample.ElevationDeg < 0.0)
            return;

        var point = new SkyPlotPathPoint(sample.AzimuthDeg, sample.ElevationDeg);
        if (points.Count == 0 || points[^1] != point)
            points.Add(point);
    }
}
