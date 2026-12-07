using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using OscarWatch.Core.Display;
using OscarWatch.Core.Eme;

namespace OscarWatch.Controls;

/// <summary>24-hour elevation chart for the EME planner selected day.</summary>
public sealed class EmePlannerElevationChartControl : ThemeAwareControl
{
    private readonly RenderResourceCache _cache = new();
    private readonly FormattedTextCache _textCache = new();
    private string? _tooltip;

    public static readonly StyledProperty<IReadOnlyList<EmePlannerElevationSample>?> SamplesProperty =
        AvaloniaProperty.Register<EmePlannerElevationChartControl, IReadOnlyList<EmePlannerElevationSample>?>(nameof(Samples));

    public static readonly StyledProperty<IReadOnlyList<(DateTime StartUtc, DateTime EndUtc)>?> MutualWindowsProperty =
        AvaloniaProperty.Register<EmePlannerElevationChartControl, IReadOnlyList<(DateTime StartUtc, DateTime EndUtc)>?>(nameof(MutualWindows));

    public static readonly StyledProperty<DateTime> DayStartUtcProperty =
        AvaloniaProperty.Register<EmePlannerElevationChartControl, DateTime>(nameof(DayStartUtc));

    public static readonly StyledProperty<bool> HasDxProperty =
        AvaloniaProperty.Register<EmePlannerElevationChartControl, bool>(nameof(HasDx));

    public event EventHandler<EmePlannerElevationSample>? SampleHovered;

    static EmePlannerElevationChartControl()
    {
        AffectsRender<EmePlannerElevationChartControl>(
            SamplesProperty, MutualWindowsProperty, DayStartUtcProperty, HasDxProperty);
    }

    public EmePlannerElevationChartControl()
    {
        ClipToBounds = true;
        MinHeight = 160;
        PointerMoved += OnPointerMoved;
        PointerExited += (_, _) => { _tooltip = null; ToolTip.SetTip(this, null); };
    }

    public IReadOnlyList<EmePlannerElevationSample>? Samples
    {
        get => GetValue(SamplesProperty);
        set => SetValue(SamplesProperty, value);
    }

    public IReadOnlyList<(DateTime StartUtc, DateTime EndUtc)>? MutualWindows
    {
        get => GetValue(MutualWindowsProperty);
        set => SetValue(MutualWindowsProperty, value);
    }

    public DateTime DayStartUtc
    {
        get => GetValue(DayStartUtcProperty);
        set => SetValue(DayStartUtcProperty, value);
    }

    public bool HasDx
    {
        get => GetValue(HasDxProperty);
        set => SetValue(HasDxProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        var samples = Samples;
        var w = Bounds.Width;
        var h = Bounds.Height;
        if (samples is null || samples.Count < 2 || w <= 60 || h <= 50)
            return;

        var palette = UiPaletteResolver.Current;
        const double left = 34;
        const double bottom = 18;
        var chartW = w - left - 4;
        var chartH = h - bottom - 8;
        var dayEnd = DayStartUtc.AddDays(1);
        var span = (dayEnd - DayStartUtc).TotalSeconds;

        context.FillRectangle(_cache.GetBrush(palette.SkyPlotBackground), new Rect(left, 4, chartW, chartH), cornerRadius: 4f);

        DrawMutualShading(context, left, chartW, chartH, span, palette);
        DrawWarningBands(context, samples, left, chartW, chartH, span);

        var homeColor = palette.MoonDialHomePlane.A > 0 ? palette.MoonDialHomePlane : PlotColors.Satellite[1];
        var dxColor = palette.MoonDialDxPlane.A > 0 ? palette.MoonDialDxPlane : PlotColors.Satellite[0];
        DrawCurve(context, samples, s => s.HomeElDeg, left, chartH, chartW, span, _cache.GetPen(homeColor, 2));
        if (HasDx)
            DrawCurve(context, samples, s => s.DxElDeg, left, chartH, chartW, span, _cache.GetPen(dxColor, 2));

        DrawPolStrip(context, samples, w, chartH);

        for (var hour = 0; hour <= 24; hour += 6)
        {
            var t = DayStartUtc.AddHours(hour);
            var frac = (t - DayStartUtc).TotalSeconds / span;
            var x = left + frac * chartW;
            var tick = _textCache.Get(t.ToString("HH", CultureInfo.InvariantCulture), 10, palette);
            context.DrawText(tick, new Point(x - tick.Width * 0.5, chartH + 6));
        }
    }

    private void DrawMutualShading(
        DrawingContext context,
        double left,
        double chartW,
        double chartH,
        double spanSeconds,
        UiPalette palette)
    {
        var spans = MutualWindows;
        if (spans is null)
            return;
        var brush = _cache.GetBrush(Color.FromArgb(48, palette.MoonTimelineSharedBar.R, palette.MoonTimelineSharedBar.G, palette.MoonTimelineSharedBar.B));
        foreach (var (start, end) in spans)
        {
            var s = start < DayStartUtc ? DayStartUtc : start;
            var e = end > DayStartUtc.AddDays(1) ? DayStartUtc.AddDays(1) : end;
            if (e <= s)
                continue;
            var x0 = left + ((s - DayStartUtc).TotalSeconds / spanSeconds) * chartW;
            var x1 = left + ((e - DayStartUtc).TotalSeconds / spanSeconds) * chartW;
            context.FillRectangle(brush, new Rect(x0, 4, Math.Max(2, x1 - x0), chartH));
        }
    }

    private static void DrawWarningBands(
        DrawingContext context,
        IReadOnlyList<EmePlannerElevationSample> samples,
        double left,
        double chartW,
        double chartH,
        double spanSeconds)
    {
        var dayStart = samples[0].Utc.Date;
        var sunBrush = new SolidColorBrush(Color.FromArgb(40, 255, 200, 80));
        var galBrush = new SolidColorBrush(Color.FromArgb(40, 180, 120, 255));
        DateTime? sunStart = null;
        DateTime? galStart = null;
        for (var i = 0; i < samples.Count; i++)
        {
            var s = samples[i];
            if (s.SunProximityWarning)
            {
                galStart = null;
                sunStart ??= s.Utc;
            }
            else if (s.GalacticPlaneWarning)
            {
                FlushBand(context, sunStart, s.Utc, dayStart, left, chartW, chartH, spanSeconds, sunBrush);
                sunStart = null;
                galStart ??= s.Utc;
            }
            else
            {
                FlushBand(context, sunStart, s.Utc, dayStart, left, chartW, chartH, spanSeconds, sunBrush);
                FlushBand(context, galStart, s.Utc, dayStart, left, chartW, chartH, spanSeconds, galBrush);
                sunStart = null;
                galStart = null;
            }
        }

        var end = samples[^1].Utc;
        FlushBand(context, sunStart, end, dayStart, left, chartW, chartH, spanSeconds, sunBrush);
        FlushBand(context, galStart, end, dayStart, left, chartW, chartH, spanSeconds, galBrush);

        static void FlushBand(
            DrawingContext ctx,
            DateTime? start,
            DateTime endUtc,
            DateTime dayStart,
            double left,
            double chartW,
            double chartH,
            double spanSeconds,
            IBrush brush)
        {
            if (start is not DateTime a)
                return;
            var x0 = left + ((a - dayStart).TotalSeconds / spanSeconds) * chartW;
            var x1 = left + ((endUtc - dayStart).TotalSeconds / spanSeconds) * chartW;
            ctx.FillRectangle(brush, new Rect(x0, 4, Math.Max(2, x1 - x0), chartH));
        }
    }

    private void DrawCurve(
        DrawingContext context,
        IReadOnlyList<EmePlannerElevationSample> samples,
        Func<EmePlannerElevationSample, double?> selector,
        double left,
        double chartH,
        double chartW,
        double spanSeconds,
        IPen pen)
    {
        var geometry = new StreamGeometry();
        using (var gc = geometry.Open())
        {
            var started = false;
            for (var i = 0; i < samples.Count; i++)
            {
                var el = selector(samples[i]);
                if (el is not { } e || e < 0 || !double.IsFinite(e))
                {
                    started = false;
                    continue;
                }

                var frac = (samples[i].Utc - DayStartUtc).TotalSeconds / spanSeconds;
                var x = left + frac * chartW;
                var y = 4 + chartH * (1.0 - Math.Clamp(e, 0, 90) / 90.0);
                var pt = new Point(x, y);
                if (!started)
                {
                    gc.BeginFigure(pt, false);
                    started = true;
                }
                else
                {
                    gc.LineTo(pt);
                }
            }
        }

        context.DrawGeometry(null, pen, geometry);
    }

    private void DrawPolStrip(
        DrawingContext context,
        IReadOnlyList<EmePlannerElevationSample> samples,
        double w,
        double chartH)
    {
        var stripH = 6.0;
        var y = chartH + 10;
        var cellW = w / samples.Count;
        for (var i = 0; i < samples.Count; i++)
        {
            var band = samples[i].PolLossBand;
            var color = band switch
            {
                PathLossClass.Good => Color.Parse("#3d9a5d"),
                PathLossClass.Fair => Color.Parse("#c9a227"),
                PathLossClass.Poor => Color.Parse("#d97917"),
                _ => Color.Parse("#c94c4c")
            };
            context.FillRectangle(_cache.GetBrush(color), new Rect(i * cellW, y, Math.Max(1, cellW), stripH));
        }
    }

    private void OnPointerMoved(object? sender, PointerEventArgs e)
    {
        var samples = Samples;
        if (samples is null || samples.Count == 0 || Bounds.Width <= 0)
            return;
        var pos = e.GetPosition(this);
        const double left = 34;
        var chartW = Bounds.Width - left - 4;
        if (pos.X < left)
            return;
        var frac = (pos.X - left) / chartW;
        var index = (int)Math.Clamp(frac * samples.Count, 0, samples.Count - 1);
        var sample = samples[index];
        SampleHovered?.Invoke(this, sample);
        _tooltip = $"{sample.Utc:HH:mm} UTC";
        ToolTip.SetTip(this, _tooltip);
    }
}