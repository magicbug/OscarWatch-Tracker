using System.Globalization;
using Avalonia;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using OscarWatch.Core.Recording;

namespace OscarWatch.Controls;

public sealed class RecordingWaveformControl : ThemeAwareControl
{
    public static readonly StyledProperty<IReadOnlyList<PassRecordingPeakColumn>?> PeaksProperty =
        AvaloniaProperty.Register<RecordingWaveformControl, IReadOnlyList<PassRecordingPeakColumn>?>(nameof(Peaks));

    public static readonly StyledProperty<IReadOnlyList<PassRecordingMarker>?> MarkersProperty =
        AvaloniaProperty.Register<RecordingWaveformControl, IReadOnlyList<PassRecordingMarker>?>(nameof(Markers));

    public static readonly StyledProperty<double> DurationSecondsProperty =
        AvaloniaProperty.Register<RecordingWaveformControl, double>(nameof(DurationSeconds));

    public static readonly StyledProperty<double> PositionSecondsProperty =
        AvaloniaProperty.Register<RecordingWaveformControl, double>(nameof(PositionSeconds));

    public event EventHandler<double>? SeekRequested;
    public event EventHandler<double?>? HoverSecondsChanged;

    private static readonly Typeface MonoTypeface = new("Consolas, Cascadia Mono, Courier New, monospace");
    private static readonly Typeface MonoBoldTypeface = new("Consolas, Cascadia Mono, Courier New, monospace", FontStyle.Normal, FontWeight.SemiBold);

    private bool _dragging;
    private double? _hoverX;

    static RecordingWaveformControl()
    {
        AffectsRender<RecordingWaveformControl>(
            PeaksProperty,
            MarkersProperty,
            DurationSecondsProperty,
            PositionSecondsProperty);
    }

    public RecordingWaveformControl()
    {
        Focusable = true;
        MinHeight = 140;
        ClipToBounds = true;
        Cursor = new Cursor(StandardCursorType.Cross);
        PointerPressed += OnPointerPressed;
        PointerMoved += OnPointerMoved;
        PointerReleased += OnPointerReleased;
        PointerExited += OnPointerExited;
        PointerCaptureLost += (_, _) => _dragging = false;
    }

    public IReadOnlyList<PassRecordingPeakColumn>? Peaks
    {
        get => GetValue(PeaksProperty);
        set => SetValue(PeaksProperty, value);
    }

    public IReadOnlyList<PassRecordingMarker>? Markers
    {
        get => GetValue(MarkersProperty);
        set => SetValue(MarkersProperty, value);
    }

    public double DurationSeconds
    {
        get => GetValue(DurationSecondsProperty);
        set => SetValue(DurationSecondsProperty, value);
    }

    public double PositionSeconds
    {
        get => GetValue(PositionSecondsProperty);
        set => SetValue(PositionSecondsProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        var bounds = new Rect(Bounds.Size);
        if (bounds.Width <= 0 || bounds.Height <= 0)
            return;

        var isDark = Application.Current?.ActualThemeVariant == ThemeVariant.Dark;
        var palette = UiPaletteResolver.Current;

        var bgBrush = new SolidColorBrush(isDark ? Color.Parse("#151921") : Color.Parse("#F4F6FA"));
        var rulerBgBrush = new SolidColorBrush(isDark ? Color.Parse("#1E2430") : Color.Parse("#E8ECF2"));
        var rulerTextBrush = new SolidColorBrush(isDark ? Color.Parse("#9CA3AF") : Color.Parse("#4B5563"));
        var gridPen = new Pen(new SolidColorBrush(isDark ? Color.Parse("#20FFFFFF") : Color.Parse("#18000000")), 1);
        var playedBrush = new SolidColorBrush(isDark ? Color.Parse("#60A5FA") : Color.Parse("#2563EB"));
        var unplayedBrush = new SolidColorBrush(isDark ? Color.Parse("#2D5BA6") : Color.Parse("#93C5FD"));

        context.FillRectangle(bgBrush, bounds);

        const double rulerHeight = 22;
        context.FillRectangle(rulerBgBrush, new Rect(0, 0, bounds.Width, rulerHeight));
        context.DrawLine(gridPen, new Point(0, rulerHeight), new Point(bounds.Width, rulerHeight));

        var duration = Math.Max(0.001, DurationSeconds);
        var waveTop = rulerHeight + 6;
        var waveHeight = Math.Max(20, bounds.Height - waveTop - 8);
        var midY = waveTop + waveHeight * 0.54;
        var amp = waveHeight * 0.40;

        // Top time ruler ticks
        if (DurationSeconds > 0)
        {
            var tickStep = ChooseTickStepSeconds(DurationSeconds, bounds.Width);
            for (var t = 0.0; t <= DurationSeconds; t += tickStep)
            {
                var tx = t / duration * bounds.Width;
                context.DrawLine(gridPen, new Point(tx, rulerHeight - 5), new Point(tx, rulerHeight));
                if (tx < bounds.Width - 44)
                {
                    var label = FormatTickTime(t);
                    var ft = new FormattedText(
                        label,
                        CultureInfo.InvariantCulture,
                        FlowDirection.LeftToRight,
                        MonoTypeface,
                        11,
                        rulerTextBrush);
                    context.DrawText(ft, new Point(tx + 4, 4));
                }
            }
        }

        // Subtle centre zero-line
        context.DrawLine(gridPen, new Point(0, midY), new Point(bounds.Width, midY));

        var playX = Math.Clamp(PositionSeconds / duration, 0, 1) * bounds.Width;

        // Waveform columns (played vs unplayed tint)
        var peaks = Peaks;
        if (peaks is { Count: > 0 })
        {
            var width = bounds.Width;
            for (var i = 0; i < peaks.Count; i++)
            {
                var x0 = i * width / peaks.Count;
                var x1 = (i + 1) * width / peaks.Count;
                var col = peaks[i];
                var yMax = midY - col.Max * amp;
                var yMin = midY - col.Min * amp;
                if (yMin < yMax)
                    (yMin, yMax) = (yMax, yMin);
                if (Math.Abs(yMin - yMax) < 1)
                    yMin = yMax + 1;
                var barBrush = x0 <= playX ? playedBrush : unplayedBrush;
                context.FillRectangle(barBrush, new Rect(x0, yMax, Math.Max(1, x1 - x0), yMin - yMax));
            }
        }

        // Markers with staggered callout pills
        var qsoColor = isDark ? Color.Parse("#EF4444") : Color.Parse("#DC2626");
        var modeColor = isDark ? Color.Parse("#8B5CF6") : Color.Parse("#7C3AED");
        var aosColor = isDark ? Color.Parse("#10B981") : Color.Parse("#059669");
        var qsoBrush = new SolidColorBrush(qsoColor);
        var modeBrush = new SolidColorBrush(modeColor);
        var aosBrush = new SolidColorBrush(aosColor);
        var qsoPen = new Pen(qsoBrush, 1.5);
        var modePen = new Pen(modeBrush, 1.5);
        var aosPen = new Pen(aosBrush, 1.5);
        var whiteBrush = Brushes.White;

        if (Markers is not null)
        {
            var laneRightEdge = new double[] { -100, -100, -100 };
            foreach (var marker in Markers)
            {
                if (marker.SecondsFromStart is not { } seconds || seconds < 0 || marker.BeforeRecording)
                    continue;
                var x = seconds / duration * bounds.Width;
                if (x < 0 || x > bounds.Width)
                    continue;

                var (pen, fillBrush, label) = marker.Kind switch
                {
                    PassRecordingMarkerKind.Qso => (qsoPen, qsoBrush, ShortMarkerLabel(marker.Title, "QSO")),
                    PassRecordingMarkerKind.Transmitter => (modePen, modeBrush, ShortMarkerLabel(marker.Title, "MODE")),
                    PassRecordingMarkerKind.PredictedLos => (aosPen, aosBrush, "LOS"),
                    _ => (aosPen, aosBrush, "AOS")
                };

                context.DrawLine(pen, new Point(x, rulerHeight), new Point(x, bounds.Height - 2));

                var ft = new FormattedText(
                    label,
                    CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight,
                    MonoBoldTypeface,
                    11,
                    whiteBrush);

                var pillW = ft.Width + 10;
                const double pillH = 17;
                var lx = Math.Clamp(x - pillW / 2, 3, Math.Max(3, bounds.Width - pillW - 3));

                var lane = 0;
                for (var l = 0; l < laneRightEdge.Length; l++)
                {
                    if (lx >= laneRightEdge[l] + 4)
                    {
                        lane = l;
                        break;
                    }
                    lane = (l + 1) % laneRightEdge.Length;
                }

                laneRightEdge[lane] = lx + pillW;
                var ly = waveTop + lane * (pillH + 3);
                if (ly + pillH < bounds.Height - 4)
                {
                    context.DrawRectangle(fillBrush, null, new RoundedRect(new Rect(lx, ly, pillW, pillH), 3));
                    context.DrawText(ft, new Point(lx + 5, ly + 1.5));
                }
            }
        }

        // Hover cursor dashed line
        if (_hoverX is { } hx && hx >= 0 && hx <= bounds.Width)
        {
            var hoverPen = new Pen(
                new SolidColorBrush(isDark ? Color.Parse("#66FFFFFF") : Color.Parse("#55000000")),
                1,
                new DashStyle([3, 3], 0));
            context.DrawLine(hoverPen, new Point(hx, rulerHeight), new Point(hx, bounds.Height));
        }

        // Playhead line + downward triangle cap
        var playBrush = new SolidColorBrush(isDark ? Colors.White : Color.Parse("#111827"));
        var playPen = new Pen(playBrush, 2);
        context.DrawLine(playPen, new Point(playX, rulerHeight), new Point(playX, bounds.Height));
        DrawPlayheadCap(context, playBrush, playX, rulerHeight);

        var border = new Pen(new SolidColorBrush(palette.SkyPlotBorder), 1);
        context.DrawRectangle(null, border, bounds.Deflate(0.5));
    }

    private static string ShortMarkerLabel(string? title, string fallback)
    {
        var trimmed = (title ?? "").Trim();
        if (string.IsNullOrEmpty(trimmed))
            return fallback;
        return trimmed.Length <= 10 ? trimmed : trimmed[..10];
    }

    private static double ChooseTickStepSeconds(double durationSeconds, double widthPx)
    {
        var candidates = new[] { 15.0, 30.0, 60.0, 120.0, 300.0, 600.0, 900.0 };
        const double minSpacingPx = 64;
        foreach (var step in candidates)
        {
            var px = step / durationSeconds * widthPx;
            if (px >= minSpacingPx)
                return step;
        }
        return 1800.0;
    }

    private static string FormatTickTime(double seconds)
    {
        var span = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return span.TotalHours >= 1
            ? span.ToString(@"h\:mm\:ss", CultureInfo.InvariantCulture)
            : span.ToString(@"mm\:ss", CultureInfo.InvariantCulture);
    }

    private static void DrawPlayheadCap(DrawingContext context, IBrush brush, double x, double topY)
    {
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            ctx.BeginFigure(new Point(x - 5, topY), true);
            ctx.LineTo(new Point(x + 5, topY));
            ctx.LineTo(new Point(x, topY + 7));
            ctx.EndFigure(true);
        }
        context.DrawGeometry(brush, null, geo);
    }

    private void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;
        _dragging = true;
        e.Pointer.Capture(this);
        SeekFromPoint(e.GetPosition(this));
    }

    private void OnPointerMoved(object? sender, PointerEventArgs e)
    {
        var pos = e.GetPosition(this);
        _hoverX = pos.X;
        if (DurationSeconds > 0 && Bounds.Width > 0)
        {
            var ratio = Math.Clamp(pos.X / Bounds.Width, 0, 1);
            HoverSecondsChanged?.Invoke(this, ratio * DurationSeconds);
        }
        InvalidateVisual();

        if (_dragging)
            SeekFromPoint(pos);
    }

    private void OnPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_dragging)
            return;
        _dragging = false;
        e.Pointer.Capture(null);
        SeekFromPoint(e.GetPosition(this));
    }

    private void OnPointerExited(object? sender, PointerEventArgs e)
    {
        _hoverX = null;
        HoverSecondsChanged?.Invoke(this, null);
        InvalidateVisual();
    }

    private void SeekFromPoint(Point point)
    {
        if (DurationSeconds <= 0 || Bounds.Width <= 0)
            return;
        var ratio = Math.Clamp(point.X / Bounds.Width, 0, 1);
        SeekRequested?.Invoke(this, ratio * DurationSeconds);
    }
}
