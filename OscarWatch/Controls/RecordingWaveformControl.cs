using Avalonia;
using Avalonia.Input;
using Avalonia.Media;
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

    private bool _dragging;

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
        MinHeight = 120;
        ClipToBounds = true;
        PointerPressed += OnPointerPressed;
        PointerMoved += OnPointerMoved;
        PointerReleased += OnPointerReleased;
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
        var palette = UiPaletteResolver.Current;
        context.FillRectangle(new SolidColorBrush(palette.SkyPlotBackground), bounds);

        var peaks = Peaks;
        var duration = Math.Max(0.001, DurationSeconds);
        var midY = bounds.Height * 0.55;
        var amp = bounds.Height * 0.35;

        if (peaks is { Count: > 0 })
        {
            var brush = new SolidColorBrush(Color.Parse("#3B82F6"));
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
                context.FillRectangle(brush, new Rect(x0, yMax, Math.Max(1, x1 - x0), yMin - yMax));
            }
        }

        var markerPenQso = new Pen(new SolidColorBrush(Color.Parse("#DC2626")), 1.5);
        var markerPenMode = new Pen(new SolidColorBrush(Color.Parse("#7C3AED")), 1.5);
        var markerPenAos = new Pen(new SolidColorBrush(Color.Parse("#059669")), 1.5);
        if (Markers is not null)
        {
            foreach (var marker in Markers)
            {
                if (marker.SecondsFromStart is not { } seconds || seconds < 0 || marker.BeforeRecording)
                    continue;
                var x = seconds / duration * bounds.Width;
                if (x < 0 || x > bounds.Width)
                    continue;

                var pen = marker.Kind switch
                {
                    PassRecordingMarkerKind.Qso => markerPenQso,
                    PassRecordingMarkerKind.Transmitter => markerPenMode,
                    _ => markerPenAos
                };
                context.DrawLine(pen, new Point(x, 4), new Point(x, bounds.Height - 4));

                var shape = marker.Kind switch
                {
                    PassRecordingMarkerKind.Qso => MarkerShape.Diamond,
                    PassRecordingMarkerKind.Transmitter => MarkerShape.Square,
                    _ => MarkerShape.Triangle
                };
                DrawMarkerShape(context, pen.Brush!, new Point(x, 10), shape);
            }
        }

        var playX = Math.Clamp(PositionSeconds / duration, 0, 1) * bounds.Width;
        var playPen = new Pen(new SolidColorBrush(palette.MapLabelForeground), 2);
        context.DrawLine(playPen, new Point(playX, 0), new Point(playX, bounds.Height));

        var border = new Pen(new SolidColorBrush(palette.SkyPlotBorder), 1);
        context.DrawRectangle(null, border, bounds.Deflate(0.5));
    }

    private enum MarkerShape { Triangle, Diamond, Square }

    private static void DrawMarkerShape(DrawingContext context, IBrush brush, Point centre, MarkerShape shape)
    {
        const double r = 5;
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            switch (shape)
            {
                case MarkerShape.Diamond:
                    ctx.BeginFigure(new Point(centre.X, centre.Y - r), true);
                    ctx.LineTo(new Point(centre.X + r, centre.Y));
                    ctx.LineTo(new Point(centre.X, centre.Y + r));
                    ctx.LineTo(new Point(centre.X - r, centre.Y));
                    ctx.EndFigure(true);
                    break;
                case MarkerShape.Square:
                    ctx.BeginFigure(new Point(centre.X - r, centre.Y - r), true);
                    ctx.LineTo(new Point(centre.X + r, centre.Y - r));
                    ctx.LineTo(new Point(centre.X + r, centre.Y + r));
                    ctx.LineTo(new Point(centre.X - r, centre.Y + r));
                    ctx.EndFigure(true);
                    break;
                default:
                    ctx.BeginFigure(new Point(centre.X, centre.Y - r), true);
                    ctx.LineTo(new Point(centre.X + r, centre.Y + r));
                    ctx.LineTo(new Point(centre.X - r, centre.Y + r));
                    ctx.EndFigure(true);
                    break;
            }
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
        if (!_dragging)
            return;
        SeekFromPoint(e.GetPosition(this));
    }

    private void OnPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_dragging)
            return;
        _dragging = false;
        e.Pointer.Capture(null);
        SeekFromPoint(e.GetPosition(this));
    }

    private void SeekFromPoint(Point point)
    {
        if (DurationSeconds <= 0 || Bounds.Width <= 0)
            return;
        var ratio = Math.Clamp(point.X / Bounds.Width, 0, 1);
        SeekRequested?.Invoke(this, ratio * DurationSeconds);
    }
}
