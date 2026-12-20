using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using OscarWatch.Core.Display;
using OscarWatch.Core.Eme;
using OscarWatch.Localization;

namespace OscarWatch.Controls;

/// <summary>24-hour elevation chart for the EME planner selected day.</summary>
public sealed class EmePlannerElevationChartControl : ThemeAwareControl
{
    private static readonly double[] GridFractions = [0.0, 0.5, 1.0];
    private static readonly Color PolGoodColor = Color.Parse("#3d9a5d");
    private static readonly Color PolFairColor = Color.Parse("#c9a227");
    private static readonly Color PolPoorColor = Color.Parse("#d97917");
    private static readonly Color PolBadColor = Color.Parse("#c94c4c");

    private readonly RenderResourceCache _cache = new();
    private readonly FormattedTextCache _textCache = new();
    private string? _tooltip;
    private int _lastHoveredIndex = -1;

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
        PointerExited += (_, _) => { _lastHoveredIndex = -1; _tooltip = null; ToolTip.SetTip(this, null); };
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == SamplesProperty)
            _lastHoveredIndex = -1;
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
        const double left = 40;
        const double right = 12;
        const double top = 8;
        const double stripH = 6;
        const double axisH = 16;
        var chartW = Math.Max(10, w - left - right);
        var chartH = Math.Max(24, h - top - stripH - axisH - 10);
        var dayEnd = DayStartUtc.AddDays(1);
        var span = (dayEnd - DayStartUtc).TotalSeconds;
        var yMax = ResolveYMax(samples);

        var plot = new Rect(left, top, chartW, chartH);
        context.FillRectangle(_cache.GetBrush(palette.SkyPlotBackground), plot, cornerRadius: 4f);

        using (context.PushClip(plot))
        {
            DrawMutualShading(context, left, top, chartW, chartH, span, palette);
            DrawWarningBands(context, samples, left, top, chartW, chartH, span);

            var gridPen = _cache.GetPen(palette.SkyPlotRing30, 1);
            foreach (var frac in GridFractions)
            {
                var y = top + chartH * (1.0 - frac);
                context.DrawLine(gridPen, new Point(left, y), new Point(left + chartW, y));
            }

            var homeColor = palette.MoonDialHomePlane.A > 0 ? palette.MoonDialHomePlane : PlotColors.Satellite[1];
            var dxColor = palette.MoonDialDxPlane.A > 0 ? palette.MoonDialDxPlane : PlotColors.Satellite[0];
            DrawCurve(context, samples, s => s.HomeElDeg, left, top, chartH, chartW, span, yMax, _cache.GetRoundCapPen(homeColor, 2));
            if (HasDx)
                DrawCurve(context, samples, s => s.DxElDeg, left, top, chartH, chartW, span, yMax, _cache.GetDashedPen(dxColor, 1.5));
            DrawLegend(context, left, top, chartW, palette, homeColor, dxColor);
        }

        context.DrawRectangle(null, _cache.GetPen(palette.SkyPlotBorder, 1), plot, 4, 4);
        foreach (var frac in GridFractions)
        {
            var y = top + chartH * (1.0 - frac);
            var label = _textCache.Get($"{yMax * frac:0}°", 10, palette);
            context.DrawText(label, new Point(Math.Max(0, left - label.Width - 4), y - label.Height * 0.5));
        }

        var stripY = top + chartH + 4;
        DrawPolStrip(context, samples, left, stripY, chartW, stripH);

        var labelY = stripY + stripH + 2;
        for (var hour = 0; hour <= 24; hour += 6)
        {
            var t = DayStartUtc.AddHours(hour);
            var frac = (t - DayStartUtc).TotalSeconds / span;
            var x = left + frac * chartW;
            var tick = _textCache.Get(t.ToString("HH", CultureInfo.InvariantCulture), 10, palette);
            var tx = Math.Clamp(x - tick.Width * 0.5, 0, Math.Max(0, w - tick.Width));
            context.DrawText(tick, new Point(tx, labelY));
        }
    }

    private static double ResolveYMax(IReadOnlyList<EmePlannerElevationSample> samples)
    {
        var peak = 0.0;
        foreach (var sample in samples)
        {
            if (sample.HomeElDeg is { } home && home > peak)
                peak = home;
            if (sample.DxElDeg is { } dx && dx > peak)
                peak = dx;
        }

        return Math.Max(20, Math.Ceiling(peak / 10.0) * 10);
    }

    private void DrawMutualShading(
        DrawingContext context,
        double left,
        double top,
        double chartW,
        double chartH,
        double spanSeconds,
        UiPalette palette)
    {
        var spans = MutualWindows;
        if (spans is null)
            return;
        var brush = _cache.GetBrush(Color.FromArgb(40, palette.MoonTimelineSharedBar.R, palette.MoonTimelineSharedBar.G, palette.MoonTimelineSharedBar.B));
        foreach (var (start, end) in spans)
        {
            var s = start < DayStartUtc ? DayStartUtc : start;
            var e = end > DayStartUtc.AddDays(1) ? DayStartUtc.AddDays(1) : end;
            if (e <= s)
                continue;
            var x0 = left + ((s - DayStartUtc).TotalSeconds / spanSeconds) * chartW;
            var x1 = left + ((e - DayStartUtc).TotalSeconds / spanSeconds) * chartW;
            context.FillRectangle(brush, new Rect(x0, top, Math.Max(2, x1 - x0), chartH));
        }
    }

    private void DrawWarningBands(
        DrawingContext context,
        IReadOnlyList<EmePlannerElevationSample> samples,
        double left,
        double top,
        double chartW,
        double chartH,
        double spanSeconds)
    {
        var dayStart = DayStartUtc;
        var sunBrush = _cache.GetBrush(Color.FromArgb(28, 255, 196, 64));
        var galBrush = _cache.GetBrush(Color.FromArgb(28, 168, 112, 255));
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
                FlushBand(context, sunStart, s.Utc, dayStart, left, top, chartW, chartH, spanSeconds, sunBrush);
                sunStart = null;
                galStart ??= s.Utc;
            }
            else
            {
                FlushBand(context, sunStart, s.Utc, dayStart, left, top, chartW, chartH, spanSeconds, sunBrush);
                FlushBand(context, galStart, s.Utc, dayStart, left, top, chartW, chartH, spanSeconds, galBrush);
                sunStart = null;
                galStart = null;
            }
        }

        var end = samples[^1].Utc;
        FlushBand(context, sunStart, end, dayStart, left, top, chartW, chartH, spanSeconds, sunBrush);
        FlushBand(context, galStart, end, dayStart, left, top, chartW, chartH, spanSeconds, galBrush);

        static void FlushBand(
            DrawingContext ctx,
            DateTime? start,
            DateTime endUtc,
            DateTime dayStart,
            double left,
            double top,
            double chartW,
            double chartH,
            double spanSeconds,
            IBrush brush)
        {
            if (start is not DateTime a)
                return;
            var x0 = left + ((a - dayStart).TotalSeconds / spanSeconds) * chartW;
            var x1 = left + ((endUtc - dayStart).TotalSeconds / spanSeconds) * chartW;
            ctx.FillRectangle(brush, new Rect(x0, top, Math.Max(2, x1 - x0), chartH));
        }
    }

    private void DrawCurve(
        DrawingContext context,
        IReadOnlyList<EmePlannerElevationSample> samples,
        Func<EmePlannerElevationSample, double?> selector,
        double left,
        double top,
        double chartH,
        double chartW,
        double spanSeconds,
        double yMax,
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
                var y = top + chartH * (1.0 - Math.Clamp(e, 0, yMax) / yMax);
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

    private void DrawLegend(
        DrawingContext context,
        double left,
        double top,
        double chartW,
        UiPalette palette,
        Color homeColor,
        Color dxColor)
    {
        var l = LocalizationService.Instance;
        var homeText = _textCache.Get(l.Get("EmePlanner.Station.Home"), 11, palette);
        FormattedText? dxText = HasDx
            ? _textCache.Get(l.Get("EmePlanner.Station.Dx"), 11, palette)
            : null;
        var width = 18 + homeText.Width;
        if (dxText is not null)
            width += 16 + 18 + dxText.Width;
        var height = homeText.Height;
        var x = left + chartW - width - 8;
        var y = top + 6;
        var bg = _cache.GetBrush(Color.FromArgb(
            210,
            palette.SkyPlotBackground.R,
            palette.SkyPlotBackground.G,
            palette.SkyPlotBackground.B));
        context.FillRectangle(bg, new Rect(x - 6, y - 3, width + 12, height + 6), cornerRadius: 3f);
        var mid = y + height * 0.5;
        context.DrawLine(_cache.GetRoundCapPen(homeColor, 2), new Point(x, mid), new Point(x + 14, mid));
        context.DrawText(homeText, new Point(x + 18, y));
        if (dxText is null)
            return;
        var dxX = x + 18 + homeText.Width + 12;
        context.DrawLine(_cache.GetDashedPen(dxColor, 1.5), new Point(dxX, mid), new Point(dxX + 14, mid));
        context.DrawText(dxText, new Point(dxX + 18, y));
    }

    private void DrawPolStrip(
        DrawingContext context,
        IReadOnlyList<EmePlannerElevationSample> samples,
        double left,
        double y,
        double chartW,
        double stripH)
    {
        var cellW = chartW / samples.Count;
        var runStart = 0;
        var runBand = samples[0].PolLossBand;
        for (var i = 1; i <= samples.Count; i++)
        {
            if (i < samples.Count && samples[i].PolLossBand == runBand)
                continue;

            var color = runBand switch
            {
                PathLossClass.Good => PolGoodColor,
                PathLossClass.Fair => PolFairColor,
                PathLossClass.Poor => PolPoorColor,
                _ => PolBadColor
            };
            var x0 = left + runStart * cellW;
            var width = Math.Max(1, (i - runStart) * cellW + 0.5);
            context.FillRectangle(_cache.GetBrush(color), new Rect(x0, y, width, stripH));

            if (i < samples.Count)
            {
                runStart = i;
                runBand = samples[i].PolLossBand;
            }
        }
    }

    private void OnPointerMoved(object? sender, PointerEventArgs e)
    {
        var samples = Samples;
        if (samples is null || samples.Count == 0 || Bounds.Width <= 0)
            return;
        var pos = e.GetPosition(this);
        const double left = 40;
        const double right = 12;
        var chartW = Bounds.Width - left - right;
        if (pos.X < left || chartW <= 0)
            return;
        var frac = (pos.X - left) / chartW;
        var index = (int)Math.Clamp(frac * samples.Count, 0, samples.Count - 1);
        if (index == _lastHoveredIndex)
            return;
        _lastHoveredIndex = index;
        var sample = samples[index];
        SampleHovered?.Invoke(this, sample);
        _tooltip = $"{sample.Utc:HH:mm} UTC";
        ToolTip.SetTip(this, _tooltip);
    }
}