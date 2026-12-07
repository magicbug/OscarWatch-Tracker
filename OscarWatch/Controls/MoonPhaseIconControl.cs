using Avalonia;
using Avalonia.Media;

namespace OscarWatch.Controls;

/// <summary>
/// Small lunar phase icon for the Moon tab, paired with the text phase name and percentage illuminated.
/// </summary>
public sealed class MoonPhaseIconControl : ThemeAwareControl
{
    private readonly RenderResourceCache _cache = new();

    public static readonly StyledProperty<double> IlluminatedFractionProperty =
        AvaloniaProperty.Register<MoonPhaseIconControl, double>(nameof(IlluminatedFraction), 0.5);

    public static readonly StyledProperty<bool> IsWaxingProperty =
        AvaloniaProperty.Register<MoonPhaseIconControl, bool>(nameof(IsWaxing), true);

    static MoonPhaseIconControl()
    {
        AffectsRender<MoonPhaseIconControl>(IlluminatedFractionProperty, IsWaxingProperty);
    }

    public double IlluminatedFraction
    {
        get => GetValue(IlluminatedFractionProperty);
        set => SetValue(IlluminatedFractionProperty, value);
    }

    public bool IsWaxing
    {
        get => GetValue(IsWaxingProperty);
        set => SetValue(IsWaxingProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        var size = Math.Min(Bounds.Width, Bounds.Height);
        if (size <= 6)
            return;

        var palette = UiPaletteResolver.Current;
        var cx = Bounds.Width * 0.5;
        var cy = Bounds.Height * 0.5;
        var r = size * 0.5 - 1.5;
        var centre = new Point(cx, cy);

        var litFill = palette.MoonMarkerFill.A > 0 ? palette.MoonMarkerFill : Color.Parse("#ECEFF4");
        var darkFill = palette.SkyPlotBackground;
        var stroke = palette.MoonFootprintStroke.A > 0 ? palette.MoonFootprintStroke : palette.SkyPlotBorder;

        context.DrawEllipse(_cache.GetBrush(darkFill), null, centre, r, r);

        var k = Math.Clamp(IlluminatedFraction, 0.0, 1.0);
        if (k > 0.01)
        {
            var geometry = BuildLitGeometry(cx, cy, r, k, IsWaxing);
            context.DrawGeometry(_cache.GetBrush(litFill), null, geometry);
        }

        context.DrawEllipse(null, _cache.GetPen(stroke, 1.4), centre, r, r);
    }

    private static StreamGeometry BuildLitGeometry(double cx, double cy, double r, double k, bool waxing)
    {
        var geometry = new StreamGeometry();
        const int steps = 28;
        // Terminator horizontal scale: +r at new moon (0% lit), 0 at quarter (50%), -r at full (100%).
        var terminatorScale = 1.0 - 2.0 * k;
        var side = waxing ? 1.0 : -1.0;

        using (var g = geometry.Open())
        {
            g.BeginFigure(new Point(cx, cy - r), isFilled: true);
            for (var i = 1; i <= steps; i++)
            {
                var a = -Math.PI / 2.0 + Math.PI * i / steps;
                var (sin, cos) = Math.SinCos(a);
                g.LineTo(new Point(cx + side * r * cos, cy + r * sin));
            }
            for (var i = steps - 1; i >= 0; i--)
            {
                var a = -Math.PI / 2.0 + Math.PI * i / steps;
                var (sin, cos) = Math.SinCos(a);
                g.LineTo(new Point(cx + side * terminatorScale * r * cos, cy + r * sin));
            }
            g.EndFigure(isClosed: true);
        }
        return geometry;
    }
}
