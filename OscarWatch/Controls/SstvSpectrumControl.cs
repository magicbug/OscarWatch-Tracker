using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using OscarWatch.Core.Ft4;
using OscarWatch.Sstv;

namespace OscarWatch.Controls;

/// <summary>
/// SSTV signal view: a live spectrum trace above a scrolling waterfall, with markers at
/// the sync (1200 Hz), black (1500 Hz), VIS leader (1900 Hz) and white (2300 Hz) tones.
/// A good picture shows a steady stripe at 1200 Hz and activity between 1500 and 2300 Hz.
/// </summary>
public sealed class SstvSpectrumControl : Control
{
    private const int Columns = SstvSpectrumTap.Columns;
    private const double MinHz = SstvSpectrumTap.MinHz;
    private const double MaxHz = SstvSpectrumTap.MaxHz;
    private const int HistoryRows = 160;
    private const double RangeDb = 45;
    private const double SpectrumFraction = 0.36;

    private static readonly (double Hz, bool Dashed)[] Markers =
    [
        (1200, false),
        (1500, false),
        (1900, true),
        (2300, false),
    ];

    private static readonly Typeface MarkerTypeface = new("Consolas");
    private static readonly IBrush SpectrumBackground = new SolidColorBrush(Color.FromRgb(10, 26, 16));
    private static readonly IBrush WaterfallBackground = new SolidColorBrush(Color.FromRgb(8, 10, 18));
    private static readonly IPen TracePen = new Pen(new SolidColorBrush(Color.FromRgb(255, 235, 60)), 1.2);
    private static readonly IPen MarkerPen = new Pen(new SolidColorBrush(Color.FromArgb(150, 255, 255, 255)), 1);
    private static readonly IPen DashedMarkerPen = new Pen(new SolidColorBrush(Color.FromArgb(150, 255, 255, 255)), 1, new DashStyle([3, 3], 0));
    private static readonly IBrush LabelBrush = new SolidColorBrush(Color.FromArgb(220, 230, 230, 230));
    private static readonly Lazy<FormattedText[]> MarkerLabels = new(() =>
    {
        var labels = new FormattedText[Markers.Length];
        for (var i = 0; i < Markers.Length; i++)
        {
            labels[i] = new FormattedText(
                $"{Markers[i].Hz:0}",
                System.Globalization.CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                MarkerTypeface,
                10,
                LabelBrush);
        }

        return labels;
    });

    private readonly float[] _rowScratch = new float[Columns];
    private readonly float[] _trace = new float[Columns];
    private WriteableBitmap? _bitmap;
    private int _headRow;
    private int _filledRows;
    private bool _primed;
    private double _noiseFloor = -80;
    private float[]? _spectrum;
    private StreamGeometry? _traceGeometry;
    private double _traceGeometryWidth;
    private double _traceGeometryTopH;

    public static readonly DirectProperty<SstvSpectrumControl, float[]?> SpectrumProperty =
        AvaloniaProperty.RegisterDirect<SstvSpectrumControl, float[]?>(
            nameof(Spectrum),
            o => o._spectrum,
            (o, v) => o.Spectrum = v);

    public SstvSpectrumControl()
    {
        MinHeight = 120;
        ClipToBounds = true;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _bitmap?.Dispose();
        _bitmap = null;
        _headRow = 0;
        _filledRows = 0;
        _traceGeometry = null;
        base.OnDetachedFromVisualTree(e);
    }

    /// <summary>Power in dB across the <see cref="SstvSpectrumTap"/> range. Each new array adds a waterfall row.</summary>
    public float[]? Spectrum
    {
        get => _spectrum;
        set
        {
            SetAndRaise(SpectrumProperty, ref _spectrum, value);
            if (value is { Length: > 0 })
                AddRow(value);
        }
    }

    private void AddRow(float[] bins)
    {
        var n = Math.Min(Columns, bins.Length);
        Array.Copy(bins, _rowScratch, n);
        var fill = _rowScratch[Math.Max(0, n - 1)];
        for (var i = n; i < Columns; i++)
            _rowScratch[i] = fill;

        var floor = Ft4SpectrumAnalyzer.EstimateNoiseFloorDb(_rowScratch, percentile: 0.20f);
        if (!_primed)
        {
            _noiseFloor = floor;
            Array.Copy(_rowScratch, _trace, Columns);
            _primed = true;
        }
        else
        {
            _noiseFloor += (floor - _noiseFloor) * (floor > _noiseFloor ? 0.05 : 0.02);
            for (var i = 0; i < Columns; i++)
                _trace[i] += 0.5f * (_rowScratch[i] - _trace[i]);
        }

        _traceGeometry = null;
        PaintRow(_rowScratch);
        InvalidateVisual();
    }

    private unsafe void PaintRow(ReadOnlySpan<float> row)
    {
        _bitmap ??= new WriteableBitmap(
            new PixelSize(Columns, HistoryRows),
            new Vector(96, 96),
            PixelFormat.Bgra8888,
            AlphaFormat.Premul);

        WaterfallRenderHelper.AdvanceRingHead(ref _headRow, ref _filledRows, HistoryRows);

        using var fb = _bitmap.Lock();
        var ptr = (byte*)fb.Address.ToPointer();
        var stride = fb.RowBytes;
        WaterfallRenderHelper.WriteRow(
            new Span<byte>(ptr + (_headRow * stride), Columns * 4),
            Columns,
            WaterfallRenderHelper.CwSstvBgraLut,
            row,
            _noiseFloor,
            1.0 / RangeDb);
    }

    private double Level(float db) => Math.Clamp((db - _noiseFloor) / RangeDb, 0, 1);

    private static double X(double hz, double width) => Ft4SpectrumAnalyzer.HzToPixel(hz, width, MinHz, MaxHz);

    public override void Render(DrawingContext context)
    {
        var w = Bounds.Width;
        var h = Bounds.Height;
        if (w < 2 || h < 2)
            return;

        var topH = Math.Round(h * SpectrumFraction);
        var spectrumRect = new Rect(0, 0, w, topH);
        var waterfallRect = new Rect(0, topH + 2, w, Math.Max(1, h - topH - 2));
        context.FillRectangle(SpectrumBackground, spectrumRect);
        context.FillRectangle(WaterfallBackground, waterfallRect);

        if (_bitmap is not null && _filledRows > 0)
        {
            WaterfallRenderHelper.DrawRingBitmap(
                context, _bitmap, Columns, HistoryRows, _headRow, _filledRows, waterfallRect);
        }

        if (_primed)
        {
            if (_traceGeometry is null
                || Math.Abs(_traceGeometryWidth - w) >= 0.5
                || Math.Abs(_traceGeometryTopH - topH) >= 0.5)
            {
                var geometry = new StreamGeometry();
                using (var g = geometry.Open())
                {
                    for (var i = 0; i < Columns; i++)
                    {
                        var x = w * i / (Columns - 1);
                        var y = topH - 2 - Level(_trace[i]) * (topH - 14);
                        if (i == 0)
                            g.BeginFigure(new Point(x, y), false);
                        else
                            g.LineTo(new Point(x, y));
                    }

                    g.EndFigure(false);
                }

                _traceGeometry = geometry;
                _traceGeometryWidth = w;
                _traceGeometryTopH = topH;
            }

            context.DrawGeometry(null, TracePen, _traceGeometry);
        }

        var labels = MarkerLabels.Value;
        for (var i = 0; i < Markers.Length; i++)
        {
            var (hz, dashed) = Markers[i];
            var x = Math.Round(X(hz, w)) + 0.5;
            context.DrawLine(dashed ? DashedMarkerPen : MarkerPen, new Point(x, 12), new Point(x, topH));
            var label = labels[i];
            context.DrawText(label, new Point(Math.Clamp(x - label.Width / 2, 0, w - label.Width), 0));
        }
    }
}
