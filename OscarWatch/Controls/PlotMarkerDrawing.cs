using Avalonia;
using Avalonia.Media;
using OscarWatch.Core.Geo;
using OscarWatch.Core.Models;

namespace OscarWatch.Controls;

internal static class PlotMarkerDrawing
{
    private static readonly Color OutlineDark = Color.Parse("#1a2028");
    private static readonly Color RemoteStationFill = Color.Parse("#E69F00");
    private static readonly Color HeardStationFill = Color.Parse("#56B4E9");
    private static readonly Color HeardStationFadedFill = Color.FromArgb(150, 0x56, 0xB4, 0xE9);
    private static readonly Color MoonBadgeFill = Color.FromArgb(215, 18, 24, 36);
    private static readonly Color MoonFallbackFill = Color.Parse("#ECEFF4");
    private static readonly Color MotionArrowOutline = Color.FromArgb(240, 26, 32, 40);
    private static readonly Color MutualWindowStartFill = Color.Parse("#3DBB6D");

    private const int MinMotionArrowHalfLenPx = 7;
    private const int MaxMotionArrowHalfLenPx = 24;

    private static readonly Lazy<StreamGeometry> DiamondMarkerGeometry = new(() => CreateDiamondGeometry(7));
    private static readonly Lazy<StreamGeometry[]> MotionArrowGeometries = new(CreateMotionArrowGeometries);

    private static StreamGeometry CreateDiamondGeometry(double radius)
    {
        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            ctx.BeginFigure(new Point(0, -radius), true);
            ctx.LineTo(new Point(radius, 0));
            ctx.LineTo(new Point(0, radius));
            ctx.LineTo(new Point(-radius, 0));
            ctx.EndFigure(true);
        }

        return geometry;
    }

    private static StreamGeometry[] CreateMotionArrowGeometries()
    {
        var table = new StreamGeometry[MaxMotionArrowHalfLenPx - MinMotionArrowHalfLenPx + 1];
        for (var halfLen = MinMotionArrowHalfLenPx; halfLen <= MaxMotionArrowHalfLenPx; halfLen++)
        {
            var wing = halfLen * 0.55;
            var geometry = new StreamGeometry();
            using (var g = geometry.Open())
            {
                g.BeginFigure(new Point(halfLen, 0), true);
                g.LineTo(new Point(halfLen - wing, -wing * 0.6));
                g.LineTo(new Point(-halfLen * 0.45, 0));
                g.LineTo(new Point(halfLen - wing, wing * 0.6));
                g.EndFigure(true);
            }

            table[halfLen - MinMotionArrowHalfLenPx] = geometry;
        }

        return table;
    }

    public static void DrawSatelliteMarker(
        DrawingContext context,
        double x,
        double y,
        Color fill,
        bool isFocused,
        RenderResourceCache cache,
        bool belowMinimumElevation = false)
    {
        var radius = isFocused ? 7.0 : 5.0;
        var rect = new Rect(x - radius, y - radius, radius * 2, radius * 2);
        var fillColor = belowMinimumElevation
            ? Color.FromArgb(200, fill.R, fill.G, fill.B)
            : fill;

        context.DrawEllipse(
            cache.GetBrush(fillColor),
            cache.GetPen(OutlineDark, isFocused ? 3 : 2.5),
            rect);

        if (belowMinimumElevation)
        {
            var lightPen = cache.GetDashedPen(Colors.White, isFocused ? 2 : 1.5);
            context.DrawEllipse(null, lightPen, rect);
        }
        else
        {
            var lightPen = cache.GetPen(Colors.White, isFocused ? 2 : 1.5);
            context.DrawEllipse(null, lightPen, rect);
        }

        if (isFocused)
        {
            context.DrawEllipse(
                null,
                cache.GetPen(Colors.Gold, 2),
                new Rect(x - radius - 4, y - radius - 4, (radius + 4) * 2, (radius + 4) * 2));
        }
    }

    public static void DrawGroundStationMarker(DrawingContext context, double x, double y, UiPalette palette, RenderResourceCache cache)
    {
        const double radius = 6;
        var rect = new Rect(x - radius, y - radius, radius * 2, radius * 2);
        context.DrawEllipse(
            cache.GetBrush(palette.GroundStationFill),
            cache.GetPen(palette.GroundStationOutlineDark, 2.5),
            rect);
        context.DrawEllipse(null, cache.GetPen(Colors.White, 1.5), rect);
    }

    public static void DrawRemoteStationMarker(DrawingContext context, double x, double y, RenderResourceCache cache)
    {
        var geometry = DiamondMarkerGeometry.Value;
        using (context.PushTransform(Matrix.CreateTranslation(x, y)))
        {
            context.DrawGeometry(cache.GetBrush(RemoteStationFill), cache.GetPen(OutlineDark, 2.5), geometry);
            context.DrawGeometry(null, cache.GetPen(Colors.White, 1.5), geometry);
        }
    }

    /// <summary>Square marker for a heard Terminal station; faded stations get a translucent fill and dashed ring.</summary>
    public static void DrawHeardStationMarker(DrawingContext context, double x, double y, bool faded, RenderResourceCache cache)
    {
        const double half = 5;
        var fill = faded ? HeardStationFadedFill : HeardStationFill;
        var rect = new Rect(x - half, y - half, half * 2, half * 2);
        context.DrawRectangle(cache.GetBrush(fill), cache.GetPen(OutlineDark, 2.5), rect);
        context.DrawRectangle(null, faded ? cache.GetDashedPen(Colors.White, 1.5) : cache.GetPen(Colors.White, 1.5), rect);
    }

    private static readonly Lazy<StreamGeometry> MoonCrescentGeometry = new(CreateMoonCrescentGeometry);

    private static StreamGeometry CreateMoonCrescentGeometry()
    {
        // Unit-centred crescent (radius ~5.5 px) facing right for clear recognition at 1x and 2x DPI.
        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            ctx.BeginFigure(new Point(1.6, -5.2), true);
            ctx.ArcTo(new Point(1.6, 5.2), new Size(5.5, 5.5), 0, isLargeArc: true, SweepDirection.CounterClockwise);
            ctx.ArcTo(new Point(1.6, -5.2), new Size(4.3, 5.2), 0, isLargeArc: false, SweepDirection.Clockwise);
            ctx.EndFigure(true);
        }

        return geometry;
    }

    /// <summary>Crescent Moon marker inside a dark-outlined circular badge for high contrast over any map tile.</summary>
    public static void DrawMoonMarker(
        DrawingContext context,
        double x,
        double y,
        UiPalette palette,
        RenderResourceCache cache,
        bool isFocused = false)
    {
        const double badgeRadius = 8.5;
        var badgeRect = new Rect(x - badgeRadius, y - badgeRadius, badgeRadius * 2, badgeRadius * 2);
        var rimColor = palette.MoonFootprintStroke.A > 0 ? palette.MoonFootprintStroke : Colors.Silver;
        var moonFill = palette.MoonMarkerFill.A > 0 ? palette.MoonMarkerFill : MoonFallbackFill;
        var outline = palette.MoonMarkerStroke.A > 0 ? palette.MoonMarkerStroke : OutlineDark;

        context.DrawEllipse(cache.GetBrush(MoonBadgeFill), cache.GetPen(outline, isFocused ? 3.0 : 2.5), badgeRect);
        context.DrawEllipse(null, cache.GetPen(isFocused ? Colors.White : rimColor, isFocused ? 1.8 : 1.3), badgeRect);

        using (context.PushTransform(Matrix.CreateTranslation(x, y)))
        {
            context.DrawGeometry(cache.GetBrush(moonFill), null, MoonCrescentGeometry.Value);
        }

        if (isFocused)
        {
            context.DrawEllipse(
                null,
                cache.GetPen(Colors.Gold, 2),
                new Rect(x - badgeRadius - 4, y - badgeRadius - 4, (badgeRadius + 4) * 2, (badgeRadius + 4) * 2));
        }
    }

    public static void DrawFootprintMotionArrow(
        DrawingContext context,
        GeoCoordinate subpoint,
        double headingDeg,
        double footprintRadiusDeg,
        double centerX,
        double centerY,
        double mapWidth,
        double mapHeight,
        double mapCentreLongitudeDeg,
        Color color,
        bool isFocused,
        RenderResourceCache cache)
    {
        var (endLat, endLon) = SphericalGeo.DestinationPoint(
            subpoint.LatitudeDeg,
            subpoint.LongitudeDeg,
            2.0,
            headingDeg);
        endLon = EquirectangularProjection.NormalizeLongitudeNear(endLon, subpoint.LongitudeDeg);

        var (rawX, rawY) = EquirectangularProjection.GeoToPixel(
            subpoint.LatitudeDeg,
            subpoint.LongitudeDeg,
            mapWidth,
            mapHeight,
            mapCentreLongitudeDeg);
        var (endX, endY) = EquirectangularProjection.GeoToPixel(
            endLat,
            endLon,
            mapWidth,
            mapHeight,
            mapCentreLongitudeDeg);
        endX += centerX - rawX;

        var dx = endX - centerX;
        var dy = endY - centerY;
        var len = Math.Sqrt(dx * dx + dy * dy);
        if (len < 2)
            return;

        dx /= len;
        dy /= len;

        var radiusPx = footprintRadiusDeg / 180.0 * mapHeight;
        var halfLen = (int)Math.Round(
            Math.Clamp(radiusPx * 0.38, MinMotionArrowHalfLenPx, isFocused ? MaxMotionArrowHalfLenPx : 20),
            MidpointRounding.AwayFromZero);
        var geometry = MotionArrowGeometries.Value[halfLen - MinMotionArrowHalfLenPx];

        var fillColor = Color.FromArgb((byte)(isFocused ? 220 : 190), color.R, color.G, color.B);
        // Rigid orthonormal rotation + translation (scale = 1) keeps stroke thickness exact.
        var transform = new Matrix(dx, dy, -dy, dx, centerX, centerY);
        using (context.PushTransform(transform))
        {
            context.DrawGeometry(
                cache.GetBrush(fillColor),
                cache.GetPen(MotionArrowOutline, isFocused ? 2 : 1.5),
                geometry);
        }
    }

    public static void DrawMutualWindowStartMarker(DrawingContext context, double x, double y, RenderResourceCache cache)
    {
        var geometry = DiamondMarkerGeometry.Value;
        using (context.PushTransform(Matrix.CreateTranslation(x, y)))
        {
            context.DrawGeometry(cache.GetBrush(MutualWindowStartFill), cache.GetPen(OutlineDark, 2), geometry);
            context.DrawGeometry(null, cache.GetPen(Colors.White, 1.5), geometry);
        }
    }

    public static void DrawRotatorMarker(
        DrawingContext context,
        double x,
        double y,
        UiPalette palette,
        RenderResourceCache cache)
    {
        const double arm = 8;
        var color = palette.SkyPlotMinElRing;
        var pen = cache.GetPen(color, 2.5);
        context.DrawLine(pen, new Point(x - arm, y), new Point(x + arm, y));
        context.DrawLine(pen, new Point(x, y - arm), new Point(x, y + arm));

        const double radius = 3.5;
        context.DrawEllipse(
            cache.GetBrush(color),
            cache.GetPen(OutlineDark, 2),
            new Rect(x - radius, y - radius, radius * 2, radius * 2));
    }

    /// <summary>
    /// Open chevron pointing along <paramref name="dx"/>/<paramref name="dy"/> (unit vector) for pass travel direction.
    /// </summary>
    public static void DrawPathChevron(
        DrawingContext context,
        double x,
        double y,
        double dx,
        double dy,
        Color color,
        RenderResourceCache cache)
    {
        const double size = 8;
        var len = Math.Sqrt(dx * dx + dy * dy);
        if (len < 1e-6)
            return;

        dx /= len;
        dy /= len;

        // Wing tips sit behind the tip along the path direction.
        var tipX = x + dx * size * 0.35;
        var tipY = y + dy * size * 0.35;
        var leftX = tipX - dx * size + dy * size * 0.65;
        var leftY = tipY - dy * size - dx * size * 0.65;
        var rightX = tipX - dx * size - dy * size * 0.65;
        var rightY = tipY - dy * size + dx * size * 0.65;

        var left = new Point(leftX, leftY);
        var tip = new Point(tipX, tipY);
        var right = new Point(rightX, rightY);

        context.DrawLine(cache.GetPen(OutlineDark, 3.2), left, tip);
        context.DrawLine(cache.GetPen(OutlineDark, 3.2), tip, right);
        context.DrawLine(cache.GetPen(Colors.White, 2.2), left, tip);
        context.DrawLine(cache.GetPen(Colors.White, 2.2), tip, right);
        context.DrawLine(cache.GetPen(color, 1.6), left, tip);
        context.DrawLine(cache.GetPen(color, 1.6), tip, right);
    }

    public static void DrawMutualWindowEndMarker(DrawingContext context, double x, double y, RenderResourceCache cache)
    {
        const double radius = 7;
        var rect = new Rect(x - radius, y - radius, radius * 2, radius * 2);
        context.DrawEllipse(cache.GetBrush(RemoteStationFill), cache.GetPen(OutlineDark, 2), rect);
        context.DrawEllipse(null, cache.GetPen(Colors.White, 1.5), rect);

        var pen = cache.GetPen(OutlineDark, 2.2);
        context.DrawLine(pen, new Point(x - 4, y - 4), new Point(x + 4, y + 4));
        context.DrawLine(pen, new Point(x + 4, y - 4), new Point(x - 4, y + 4));
    }
}
