using Avalonia;
using Avalonia.Automation;
using Avalonia.Media;
using OscarWatch.Core.Eme;
using OscarWatch.Localization;

namespace OscarWatch.Controls;

/// <summary>
/// Polarisation plane diagram for the Moon panel. Draws the operator's linear plane (solid), the DX spatial plane
/// (dashed), and the arrived Faraday-rotated wave with a shaded uncertainty wedge. All values are also rendered as
/// text beside the control so colour or vision is never required.
/// </summary>
public sealed class MoonPolarisationDialControl : ThemeAwareControl
{
    private readonly RenderResourceCache _cache = new();

    public static readonly StyledProperty<EmePolarisationSummary?> SummaryProperty =
        AvaloniaProperty.Register<MoonPolarisationDialControl, EmePolarisationSummary?>(nameof(Summary));

    public static readonly StyledProperty<string?> AccessibleSummaryProperty =
        AvaloniaProperty.Register<MoonPolarisationDialControl, string?>(nameof(AccessibleSummary));

    static MoonPolarisationDialControl()
    {
        AffectsRender<MoonPolarisationDialControl>(SummaryProperty);
    }

    public EmePolarisationSummary? Summary
    {
        get => GetValue(SummaryProperty);
        set => SetValue(SummaryProperty, value);
    }

    public string? AccessibleSummary
    {
        get => GetValue(AccessibleSummaryProperty);
        set => SetValue(AccessibleSummaryProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == AccessibleSummaryProperty || change.Property == SummaryProperty)
        {
            var label = LocalizationService.Instance.Get("Moon.Tab.Polar");
            var detail = AccessibleSummary;
            AutomationProperties.SetName(this, string.IsNullOrWhiteSpace(detail) ? label : $"{label}: {detail}");
        }
    }

    public override void Render(DrawingContext context)
    {
        var w = Bounds.Width;
        var h = Bounds.Height;
        if (w <= 8 || h <= 8)
            return;

        var palette = UiPaletteResolver.Current;
        var cx = w * 0.5;
        var cy = h * 0.5;
        var r = Math.Max(4.0, Math.Min(w, h) * 0.5 - 4.0);
        var centre = new Point(cx, cy);

        context.DrawEllipse(
            _cache.GetBrush(palette.SkyPlotBackground),
            _cache.GetPen(palette.SkyPlotBorder, 1.5),
            centre,
            r,
            r);

        // Faint reference axes.
        var gridPen = _cache.GetPen(palette.SkyPlotRing30, 1.0);
        context.DrawLine(gridPen, new Point(cx - r + 3, cy), new Point(cx + r - 3, cy));
        context.DrawLine(gridPen, new Point(cx, cy - r + 3), new Point(cx, cy + r - 3));

        var summary = Summary;
        if (summary is null)
            return;

        var homeColor = palette.MoonDialHomePlane.A > 0 ? palette.MoonDialHomePlane : PlotColors.Satellite[1];
        var dxColor = palette.MoonDialDxPlane.A > 0 ? palette.MoonDialDxPlane : PlotColors.Satellite[0];
        var wedgeFill = palette.MoonDialFaradayWedgeFill.A > 0
            ? palette.MoonDialFaradayWedgeFill
            : Color.FromArgb(68, 0, 158, 115);
        var faradayColor = palette.MoonDialFaradayStroke.A > 0 ? palette.MoonDialFaradayStroke : PlotColors.Satellite[2];

        if (summary.Circular)
        {
            context.DrawEllipse(
                null,
                _cache.GetPen(homeColor, 2.2),
                centre,
                r * 0.58,
                r * 0.58);
            return;
        }

        // Active arrived wave: HomeToDx when DX is present, otherwise OwnEcho.
        var activeLeg = summary.HomeToDx ?? summary.OwnEcho;
        var baseAngleDeg = summary.HomeToDx is not null && summary.SpatialOffsetDeg is { } sp
            ? sp + activeLeg!.OffsetDeg
            : activeLeg?.OffsetDeg ?? 0.0;

        if (activeLeg is not null)
        {
            var halfSpan = Math.Clamp(activeLeg.HalfWidthDeg, 2.0, 89.5);
            DrawBowtieWedge(context, cx, cy, r - 3.0, baseAngleDeg, halfSpan, _cache.GetBrush(wedgeFill));
            DrawDiameter(context, cx, cy, r - 3.0, baseAngleDeg, _cache.GetPen(faradayColor, 2.0));
        }

        // DX linear plane (dashed) when known.
        if (summary.SpatialOffsetDeg is { } spatial)
            DrawDiameter(context, cx, cy, r - 3.0, spatial, _cache.GetDashedPen(dxColor, 2.0));

        // Home linear plane (horizontal reference, solid).
        DrawDiameter(context, cx, cy, r - 3.0, 0.0, _cache.GetPen(homeColor, 2.5));
        context.DrawEllipse(_cache.GetBrush(palette.MapLabelForeground), null, centre, 2.5, 2.5);
    }

    private static void DrawDiameter(DrawingContext context, double cx, double cy, double r, double angleDeg, IPen pen)
    {
        var rad = angleDeg * (Math.PI / 180.0);
        var (sin, cos) = Math.SinCos(rad);
        var dx = r * cos;
        var dy = r * sin;
        context.DrawLine(pen, new Point(cx - dx, cy - dy), new Point(cx + dx, cy + dy));
    }

    private static void DrawBowtieWedge(
        DrawingContext context,
        double cx,
        double cy,
        double r,
        double centreDeg,
        double halfWidthDeg,
        IBrush fill)
    {
        var geometry = new StreamGeometry();
        using (var g = geometry.Open())
        {
            AppendSector(g, cx, cy, r, centreDeg - halfWidthDeg, centreDeg + halfWidthDeg);
            AppendSector(g, cx, cy, r, centreDeg + 180.0 - halfWidthDeg, centreDeg + 180.0 + halfWidthDeg);
        }
        context.DrawGeometry(fill, null, geometry);
    }

    private static void AppendSector(StreamGeometryContext g, double cx, double cy, double r, double startDeg, double endDeg)
    {
        const int steps = 16;
        g.BeginFigure(new Point(cx, cy), isFilled: true);
        for (var i = 0; i <= steps; i++)
        {
            var deg = startDeg + (endDeg - startDeg) * i / steps;
            var (sin, cos) = Math.SinCos(deg * (Math.PI / 180.0));
            g.LineTo(new Point(cx + r * cos, cy + r * sin));
        }
        g.EndFigure(isClosed: true);
    }
}
