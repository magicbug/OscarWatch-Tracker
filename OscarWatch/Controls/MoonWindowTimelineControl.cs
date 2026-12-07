using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Media;
using OscarWatch.Core.Models;
using OscarWatch.Localization;

namespace OscarWatch.Controls;

/// <summary>
/// Horizontal 48-hour EME window chart for the Moon panel Plan tab. Plots when the Moon is up at your station,
/// at the DX station (when set), and where both overlap.
/// </summary>
public sealed class MoonWindowTimelineControl : ThemeAwareControl
{
    private readonly RenderResourceCache _cache = new();
    private readonly FormattedTextCache _textCache = new();

    public static readonly StyledProperty<DateTime> RangeStartUtcProperty =
        AvaloniaProperty.Register<MoonWindowTimelineControl, DateTime>(nameof(RangeStartUtc));

    public static readonly StyledProperty<DateTime> RangeEndUtcProperty =
        AvaloniaProperty.Register<MoonWindowTimelineControl, DateTime>(nameof(RangeEndUtc));

    public static readonly StyledProperty<IReadOnlyList<PassInfo>?> HomeWindowsProperty =
        AvaloniaProperty.Register<MoonWindowTimelineControl, IReadOnlyList<PassInfo>?>(nameof(HomeWindows));

    public static readonly StyledProperty<IReadOnlyList<PassInfo>?> DxWindowsProperty =
        AvaloniaProperty.Register<MoonWindowTimelineControl, IReadOnlyList<PassInfo>?>(nameof(DxWindows));

    public static readonly StyledProperty<IReadOnlyList<(DateTime StartUtc, DateTime EndUtc)>?> SharedWindowsProperty =
        AvaloniaProperty.Register<MoonWindowTimelineControl, IReadOnlyList<(DateTime StartUtc, DateTime EndUtc)>?>(nameof(SharedWindows));

    public static readonly StyledProperty<bool> HasDxProperty =
        AvaloniaProperty.Register<MoonWindowTimelineControl, bool>(nameof(HasDx));

    public static readonly StyledProperty<bool> DisplayTimesInUtcProperty =
        AvaloniaProperty.Register<MoonWindowTimelineControl, bool>(nameof(DisplayTimesInUtc), true);

    public static readonly StyledProperty<string?> SummaryTextProperty =
        AvaloniaProperty.Register<MoonWindowTimelineControl, string?>(nameof(SummaryText));

    static MoonWindowTimelineControl()
    {
        AffectsRender<MoonWindowTimelineControl>(
            RangeStartUtcProperty,
            RangeEndUtcProperty,
            HomeWindowsProperty,
            DxWindowsProperty,
            SharedWindowsProperty,
            HasDxProperty,
            DisplayTimesInUtcProperty);
    }

    public DateTime RangeStartUtc
    {
        get => GetValue(RangeStartUtcProperty);
        set => SetValue(RangeStartUtcProperty, value);
    }

    public DateTime RangeEndUtc
    {
        get => GetValue(RangeEndUtcProperty);
        set => SetValue(RangeEndUtcProperty, value);
    }

    public IReadOnlyList<PassInfo>? HomeWindows
    {
        get => GetValue(HomeWindowsProperty);
        set => SetValue(HomeWindowsProperty, value);
    }

    public IReadOnlyList<PassInfo>? DxWindows
    {
        get => GetValue(DxWindowsProperty);
        set => SetValue(DxWindowsProperty, value);
    }

    public IReadOnlyList<(DateTime StartUtc, DateTime EndUtc)>? SharedWindows
    {
        get => GetValue(SharedWindowsProperty);
        set => SetValue(SharedWindowsProperty, value);
    }

    public bool HasDx
    {
        get => GetValue(HasDxProperty);
        set => SetValue(HasDxProperty, value);
    }

    public bool DisplayTimesInUtc
    {
        get => GetValue(DisplayTimesInUtcProperty);
        set => SetValue(DisplayTimesInUtcProperty, value);
    }

    public string? SummaryText
    {
        get => GetValue(SummaryTextProperty);
        set => SetValue(SummaryTextProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == SummaryTextProperty)
        {
            var title = LocalizationService.Instance.Get("Moon.Tab.Plan");
            var summary = SummaryText;
            AutomationProperties.SetName(this, string.IsNullOrWhiteSpace(summary) ? title : $"{title}: {summary}");
        }
    }

    public override void Render(DrawingContext context)
    {
        var w = Bounds.Width;
        var h = Bounds.Height;
        var spanSeconds = (RangeEndUtc - RangeStartUtc).TotalSeconds;
        if (w <= 60 || h <= 36 || spanSeconds <= 0)
            return;

        var palette = UiPaletteResolver.Current;
        var l = LocalizationService.Instance;
        const double labelWidth = 46.0;
        const double axisHeight = 18.0;
        var chartX = labelWidth;
        var chartW = Math.Max(10.0, w - labelWidth - 4.0);
        var chartH = Math.Max(16.0, h - axisHeight);

        context.FillRectangle(
            _cache.GetBrush(palette.SkyPlotBackground),
            new Rect(chartX, 0, chartW, chartH),
            cornerRadius: 4f);
        context.DrawRectangle(
            null,
            _cache.GetPen(palette.SkyPlotBorder, 1.0),
            new Rect(chartX, 0, chartW, chartH),
            radiusX: 4,
            radiusY: 4);

        // 6-hour grid lines and hour labels.
        var gridPen = _cache.GetPen(palette.SkyPlotRing30, 1.0);
        var firstTick = AlignNextSixHourTick(RangeStartUtc);
        for (var t = firstTick; t < RangeEndUtc; t = t.AddHours(6))
        {
            var frac = (t - RangeStartUtc).TotalSeconds / spanSeconds;
            if (frac <= 0.02 || frac >= 0.98)
                continue;
            var x = chartX + frac * chartW;
            context.DrawLine(gridPen, new Point(x, 1), new Point(x, chartH - 1));

            var shown = DisplayTimesInUtc ? t : t.ToLocalTime();
            var tickText = _textCache.Get(shown.ToString("HH", CultureInfo.InvariantCulture), 10, palette);
            context.DrawText(tickText, new Point(x - tickText.Width * 0.5, chartH + 2));
        }

        var homeColor = palette.MoonDialHomePlane.A > 0 ? palette.MoonDialHomePlane : PlotColors.Satellite[1];
        var dxColor = palette.MoonDialDxPlane.A > 0 ? palette.MoonDialDxPlane : PlotColors.Satellite[0];
        var sharedColor = palette.MoonTimelineSharedBar.A > 0 ? palette.MoonTimelineSharedBar : PlotColors.Satellite[2];

        var rows = HasDx ? 3 : 1;
        var rowStep = chartH / rows;
        var barH = Math.Clamp(rowStep - 6.0, 6.0, 16.0);

        DrawRowLabel(context, l.Get("Moon.Plan.RowYou"), 0, rowStep, palette);
        DrawPassBars(context, HomeWindows, chartX, chartW, (rowStep - barH) * 0.5, barH, spanSeconds, _cache.GetBrush(homeColor));

        if (HasDx)
        {
            DrawRowLabel(context, l.Get("Moon.Plan.RowDx"), 1, rowStep, palette);
            DrawPassBars(context, DxWindows, chartX, chartW, rowStep + (rowStep - barH) * 0.5, barH, spanSeconds, _cache.GetBrush(dxColor));

            DrawRowLabel(context, l.Get("Moon.Plan.RowBoth"), 2, rowStep, palette);
            DrawSpanBars(context, SharedWindows, chartX, chartW, 2 * rowStep + (rowStep - barH) * 0.5, barH, spanSeconds, _cache.GetBrush(sharedColor));
        }
    }

    private void DrawRowLabel(DrawingContext context, string label, int rowIndex, double rowStep, UiPalette palette)
    {
        var ft = _textCache.Get(label, 11, palette);
        var y = rowIndex * rowStep + (rowStep - ft.Height) * 0.5;
        context.DrawText(ft, new Point(2, y));
    }

    private void DrawPassBars(
        DrawingContext context,
        IReadOnlyList<PassInfo>? passes,
        double chartX,
        double chartW,
        double y,
        double barH,
        double spanSeconds,
        IBrush brush)
    {
        if (passes is null)
            return;
        for (var i = 0; i < passes.Count; i++)
            DrawInterval(context, passes[i].AosUtc, passes[i].LosUtc, chartX, chartW, y, barH, spanSeconds, brush);
    }

    private void DrawSpanBars(
        DrawingContext context,
        IReadOnlyList<(DateTime StartUtc, DateTime EndUtc)>? spans,
        double chartX,
        double chartW,
        double y,
        double barH,
        double spanSeconds,
        IBrush brush)
    {
        if (spans is null)
            return;
        for (var i = 0; i < spans.Count; i++)
            DrawInterval(context, spans[i].StartUtc, spans[i].EndUtc, chartX, chartW, y, barH, spanSeconds, brush);
    }

    private void DrawInterval(
        DrawingContext context,
        DateTime startUtc,
        DateTime endUtc,
        double chartX,
        double chartW,
        double y,
        double barH,
        double spanSeconds,
        IBrush brush)
    {
        var s = startUtc < RangeStartUtc ? RangeStartUtc : startUtc;
        var e = endUtc > RangeEndUtc ? RangeEndUtc : endUtc;
        if (e <= s)
            return;

        var x0 = chartX + ((s - RangeStartUtc).TotalSeconds / spanSeconds) * chartW;
        var x1 = chartX + ((e - RangeStartUtc).TotalSeconds / spanSeconds) * chartW;
        var w = Math.Max(2.0, x1 - x0);
        context.FillRectangle(brush, new Rect(x0, y, w, barH), cornerRadius: 2f);
    }

    private static DateTime AlignNextSixHourTick(DateTime utc)
    {
        var t = utc.Kind == DateTimeKind.Utc ? utc : DateTime.SpecifyKind(utc, DateTimeKind.Utc);
        var hourFloor = new DateTime(t.Year, t.Month, t.Day, (t.Hour / 6) * 6, 0, 0, DateTimeKind.Utc);
        return hourFloor <= t ? hourFloor.AddHours(6) : hourFloor;
    }
}
