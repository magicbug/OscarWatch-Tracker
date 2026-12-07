using Avalonia;
using Avalonia.Media;
using OscarWatch.Core.Display;
using OscarWatch.Core.Models;

namespace OscarWatch.Controls;

/// <summary>Draws the obstructed band under a horizon mask on polar sky plots.</summary>
internal static class HorizonMaskPlotDrawing
{
    private static readonly Color ObstructionFill = Color.FromArgb(70, 80, 90, 100);
    private static readonly Color ObstructionStroke = Color.FromArgb(160, 90, 100, 110);

    private const int MaxCachedGeometries = 4;
    private static readonly object CacheLock = new();
    private static readonly List<CachedMaskGeometry> Cache = new(MaxCachedGeometries);

    public static void DrawObstruction(
        DrawingContext context,
        double cx,
        double cy,
        double plotRadius,
        HorizonMask? mask,
        RenderResourceCache renderCache)
    {
        if (mask is null || !mask.HasPoints || plotRadius <= 0)
            return;

        var geometry = GetOrBuildGeometry(mask, plotRadius);
        if (geometry is null)
            return;

        using (context.PushTransform(Matrix.CreateTranslation(cx, cy)))
        {
            context.DrawGeometry(
                renderCache.GetBrush(ObstructionFill),
                renderCache.GetPen(ObstructionStroke, 1.2),
                geometry);
        }
    }

    /// <summary>
    /// Returns a cached origin-centred skyline obstruction <see cref="StreamGeometry"/> for the
    /// given <paramref name="mask"/> and <paramref name="plotRadius"/>. Cache matching compares
    /// exact point values so in-place edits to <see cref="HorizonMaskPoint"/> always invalidate.
    /// </summary>
    internal static StreamGeometry? GetOrBuildGeometry(HorizonMask mask, double plotRadius)
    {
        if (!mask.HasPoints || plotRadius <= 0)
            return null;

        var points = mask.Points;
        var hash = ComputePointsHash(points);

        lock (CacheLock)
        {
            for (var i = 0; i < Cache.Count; i++)
            {
                var entry = Cache[i];
                if (entry.PointsHash == hash
                    && Math.Abs(entry.PlotRadius - plotRadius) < 0.01
                    && PointsEqual(entry.PointSnapshot, points))
                {
                    // Promote hit to most-recently-used slot.
                    if (i != Cache.Count - 1)
                    {
                        Cache.RemoveAt(i);
                        Cache.Add(entry);
                    }

                    return entry.Geometry;
                }
            }
        }

        var skyline = HorizonMaskPolarGeometry.SampleSkyline(mask);
        if (skyline.Count < 3)
            return null;

        var geometry = new StreamGeometry();
        using (var g = geometry.Open())
        {
            var started = false;
            for (var i = 0; i < skyline.Count; i++)
            {
                var (az, el) = skyline[i];
                if (!SkyPlotControl.TryAzElToPoint(0, 0, plotRadius, az, el, out var pt))
                    continue;
                var point = new Point(pt.X, pt.Y);
                if (!started)
                {
                    g.BeginFigure(point, isFilled: true);
                    started = true;
                }
                else
                {
                    g.LineTo(point);
                }
            }

            // Close along outer horizon (el = 0) in reverse azimuth order.
            for (var i = skyline.Count - 1; i >= 0; i--)
            {
                var az = skyline[i].AzimuthDeg;
                if (!SkyPlotControl.TryAzElToPoint(0, 0, plotRadius, az, 0, out var outer))
                    continue;
                g.LineTo(new Point(outer.X, outer.Y));
            }

            if (started)
                g.EndFigure(isClosed: true);
        }

        var snapshot = new (double Az, double El)[points.Count];
        for (var i = 0; i < points.Count; i++)
            snapshot[i] = (points[i].AzimuthDeg, points[i].ElevationDeg);

        lock (CacheLock)
        {
            for (var i = 0; i < Cache.Count; i++)
            {
                var entry = Cache[i];
                if (entry.PointsHash == hash
                    && Math.Abs(entry.PlotRadius - plotRadius) < 0.01
                    && PointsEqual(entry.PointSnapshot, points))
                {
                    return entry.Geometry;
                }
            }

            if (Cache.Count >= MaxCachedGeometries)
                Cache.RemoveAt(0);

            Cache.Add(new CachedMaskGeometry(plotRadius, hash, snapshot, geometry));
        }

        return geometry;
    }

    internal static void ClearCache()
    {
        lock (CacheLock)
        {
            Cache.Clear();
        }
    }

    internal static int ComputePointsHash(IReadOnlyList<HorizonMaskPoint> points)
    {
        var hc = new HashCode();
        hc.Add(points.Count);
        for (var i = 0; i < points.Count; i++)
        {
            hc.Add(points[i].AzimuthDeg);
            hc.Add(points[i].ElevationDeg);
        }

        return hc.ToHashCode();
    }

    internal static bool PointsEqual((double Az, double El)[] snapshot, IReadOnlyList<HorizonMaskPoint> points)
    {
        if (snapshot.Length != points.Count)
            return false;

        for (var i = 0; i < snapshot.Length; i++)
        {
            if (snapshot[i].Az != points[i].AzimuthDeg || snapshot[i].El != points[i].ElevationDeg)
                return false;
        }

        return true;
    }

    private sealed record CachedMaskGeometry(
        double PlotRadius,
        int PointsHash,
        (double Az, double El)[] PointSnapshot,
        StreamGeometry Geometry);
}
