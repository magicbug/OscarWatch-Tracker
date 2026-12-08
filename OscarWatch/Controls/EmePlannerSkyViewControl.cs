using Avalonia;
using Avalonia.Media;
using OscarWatch.Core.Display;
using OscarWatch.Core.Eme;
using OscarWatch.Core.Models;

namespace OscarWatch.Controls;

/// <summary>Polar sky view for home and DX Moon arcs on the selected planner day.</summary>
public sealed class EmePlannerSkyViewControl : ThemeAwareControl
{
    private readonly RenderResourceCache _cache = new();
    private readonly FormattedTextCache _textCache = new();

    public static readonly StyledProperty<EmePlannerSkyViewData?> DataProperty =
        AvaloniaProperty.Register<EmePlannerSkyViewControl, EmePlannerSkyViewData?>(nameof(Data));

    static EmePlannerSkyViewControl()
    {
        AffectsRender<EmePlannerSkyViewControl>(DataProperty);
    }

    public EmePlannerSkyViewControl()
    {
        ClipToBounds = true;
        MinHeight = 200;
    }

    public EmePlannerSkyViewData? Data
    {
        get => GetValue(DataProperty);
        set => SetValue(DataProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        var w = Bounds.Width;
        var h = Bounds.Height;
        if (w <= 40 || h <= 40)
            return;

        var palette = UiPaletteResolver.Current;
        context.FillRectangle(_cache.GetBrush(palette.SkyPlotBackground), new Rect(0, 0, w, h), cornerRadius: 6f);

        // Cardinals sit outside the horizon circle, so the circle itself stays inside the clip.
        const double labelReach = 28;
        var size = Math.Min(w, h) - labelReach * 2;
        if (size < 40)
            return;
        var cx = w * 0.5;
        var cy = h * 0.5;
        var r = size * 0.5;
        var horizonPen = _cache.GetPen(palette.SkyPlotBorder, 1.5);
        context.DrawEllipse(null, horizonPen, new Rect(cx - r, cy - r, size, size));

        foreach (var deg in new[] { 30.0, 60.0 })
        {
            var rr = r * (1.0 - deg / 90.0);
            context.DrawEllipse(null, _cache.GetPen(palette.SkyPlotRing30, 1), new Rect(cx - rr, cy - rr, rr * 2, rr * 2));
        }

        DrawCardinals(context, cx, cy, r + 14, palette);

        var data = Data;
        if (data is null)
            return;

        var homeColor = palette.MoonDialHomePlane.A > 0 ? palette.MoonDialHomePlane : PlotColors.Satellite[1];
        var dxColor = palette.MoonDialDxPlane.A > 0 ? palette.MoonDialDxPlane : PlotColors.Satellite[0];
        var mutualHome = palette.MoonTimelineSharedBar;

        DrawArc(context, data.HomeArc, cx, cy, r, _cache.GetPen(homeColor, 2), dashed: false);
        DrawArc(context, data.DxArc, cx, cy, r, _cache.GetPen(dxColor, 2), dashed: true);
        DrawArc(context, data.MutualHomeArc, cx, cy, r, _cache.GetPen(mutualHome, 3), dashed: false);

        if (data.CursorHomeEl >= 0)
            DrawMarker(context, data.CursorHomeAz, data.CursorHomeEl, cx, cy, r, homeColor);
    }

    private static void DrawArc(
        DrawingContext context,
        IReadOnlyList<SkyPlotPathPoint> points,
        double cx,
        double cy,
        double r,
        IPen pen,
        bool dashed)
    {
        if (points.Count < 2)
            return;
        var geometry = new StreamGeometry();
        using (var gc = geometry.Open())
        {
            var first = ToPoint(points[0], cx, cy, r);
            gc.BeginFigure(first, false);
            for (var i = 1; i < points.Count; i++)
                gc.LineTo(ToPoint(points[i], cx, cy, r));
        }

        if (dashed)
        {
            pen = new Pen(pen.Brush, pen.Thickness) { DashStyle = DashStyle.Dash };
        }

        context.DrawGeometry(null, pen, geometry);
    }

    private static void DrawMarker(
        DrawingContext context,
        double az,
        double el,
        double cx,
        double cy,
        double r,
        Color color)
    {
        var p = ToPoint(new SkyPlotPathPoint(az, el), cx, cy, r);
        context.DrawEllipse(
            new SolidColorBrush(color),
            new Pen(new SolidColorBrush(Colors.White), 1.5),
            new Rect(p.X - 5, p.Y - 5, 10, 10));
    }

    private void DrawCardinals(DrawingContext context, double cx, double cy, double labelR, UiPalette palette)
    {
        foreach (var (label, az) in new[] { ("N", 0.0), ("E", 90.0), ("S", 180.0), ("W", 270.0) })
        {
            var rad = az * Math.PI / 180.0;
            var x = cx + Math.Sin(rad) * labelR;
            var y = cy - Math.Cos(rad) * labelR;
            var ft = _textCache.Get(label, 12, palette);
            context.DrawText(ft, new Point(x - ft.Width * 0.5, y - ft.Height * 0.5));
        }
    }

    private static Point ToPoint(SkyPlotPathPoint p, double cx, double cy, double r)
    {
        var el = Math.Clamp(p.ElevationDeg, 0, 90);
        var rad = p.AzimuthDeg * Math.PI / 180.0;
        var dist = r * (1.0 - el / 90.0);
        return new Point(cx + Math.Sin(rad) * dist, cy - Math.Cos(rad) * dist);
    }
}