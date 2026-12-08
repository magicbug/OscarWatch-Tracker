using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using OscarWatch.Core.Ft4;
using OscarWatch.Cw;

namespace OscarWatch.Controls;

/// <summary>
/// CW tuning view: a scrolling waterfall from 0 to 2000 Hz with the band the decoder reads
/// shaded, and a marker on the strongest steady note. Click a trace to decode it; right-click
/// to put the band back.
/// </summary>
public sealed class CwWaterfallControl : Control
{
    private const int Columns = CwReceiverService.WaterfallColumns;
    private const double MinHz = CwReceiverService.WaterfallMinHz;
    private const double MaxHz = CwReceiverService.WaterfallMaxHz;
    private const double BandLowHz = 400;
    private const double BandHighHz = 1200;
    /// <summary>Ten seconds at the receiver's row rate.</summary>
    private const int HistoryRows = (int)(CwReceiverService.SpectrumRowsPerSecond * 10);
    private const double RangeDb = 40;
    private const double ScaleHeight = 14;

    private static readonly double[] ScaleMarks = [400, 800, 1200, 1600];
    private static readonly Typeface ScaleTypeface = new("Consolas");
    private static readonly IBrush Background = new SolidColorBrush(Color.FromRgb(8, 10, 18));
    private static readonly IBrush BandShade = new SolidColorBrush(Color.FromArgb(40, 120, 200, 255));
    private static readonly IPen BandEdge = new Pen(new SolidColorBrush(Color.FromArgb(170, 140, 210, 255)), 1);
    private static readonly IPen ToneInBand = new Pen(new SolidColorBrush(Color.FromRgb(255, 235, 60)), 1.5);
    private static readonly IPen ToneOutOfBand = new Pen(new SolidColorBrush(Color.FromRgb(255, 120, 90)), 1.5, new DashStyle([4, 3], 0));
    private static readonly IBrush LabelBrush = new SolidColorBrush(Color.FromRgb(230, 230, 230));
    private static readonly Lazy<FormattedText[]> ScaleLabels = new(() =>
    {
        var labels = new FormattedText[ScaleMarks.Length];
        for (var i = 0; i < ScaleMarks.Length; i++)
        {
            labels[i] = new FormattedText(
                $"{ScaleMarks[i]:0}",
                System.Globalization.CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                ScaleTypeface,
                12,
                LabelBrush);
        }

        return labels;
    });

    private readonly float[] _rowScratch = new float[Columns];
    private WriteableBitmap? _bitmap;
    private int _headRow;
    private int _filledRows;
    private bool _primed;
    private double _noiseFloor = -80;
    private float[]? _spectrum;
    private double _toneHz = double.NaN;

    public static readonly DirectProperty<CwWaterfallControl, float[]?> SpectrumProperty =
        AvaloniaProperty.RegisterDirect<CwWaterfallControl, float[]?>(
            nameof(Spectrum),
            o => o._spectrum,
            (o, v) => o.Spectrum = v);

    public static readonly DirectProperty<CwWaterfallControl, double> ToneHzProperty =
        AvaloniaProperty.RegisterDirect<CwWaterfallControl, double>(
            nameof(ToneHz),
            o => o._toneHz,
            (o, v) => o.ToneHz = v);

    public static readonly DirectProperty<CwWaterfallControl, double> BandOffsetHzProperty =
        AvaloniaProperty.RegisterDirect<CwWaterfallControl, double>(
            nameof(BandOffsetHz),
            o => o._bandOffsetHz,
            (o, v) => o.BandOffsetHz = v);

    private double _bandOffsetHz;

    public CwWaterfallControl()
    {
        MinHeight = 64;
        ClipToBounds = true;
        Cursor = new Cursor(StandardCursorType.Cross);
    }

    /// <summary>A left click asks to decode the note at this frequency (hertz).</summary>
    public event EventHandler<double>? TuneRequested;

    /// <summary>A right click asks to put the decode band back home.</summary>
    public event EventHandler? TuneResetRequested;

    /// <summary>Hertz the shaded decode band sits above its home of 400 to 1200 Hz.</summary>
    public double BandOffsetHz
    {
        get => _bandOffsetHz;
        set
        {
            if (SetAndRaise(BandOffsetHzProperty, ref _bandOffsetHz, double.IsFinite(value) ? value : 0))
                InvalidateVisual();
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var point = e.GetCurrentPoint(this);
        var w = Bounds.Width;
        if (w < 2)
            return;

        if (point.Properties.IsRightButtonPressed)
        {
            TuneResetRequested?.Invoke(this, EventArgs.Empty);
            e.Handled = true;
        }
        else if (point.Properties.IsLeftButtonPressed)
        {
            var hz = MinHz + Math.Clamp(point.Position.X / w, 0, 1) * (MaxHz - MinHz);
            TuneRequested?.Invoke(this, hz);
            e.Handled = true;
        }
    }

    /// <summary>Power in dB from 0 to 2000 Hz. Each new array adds a waterfall row.</summary>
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

    /// <summary>Strongest steady note in hertz, or NaN for none.</summary>
    public double ToneHz
    {
        get => _toneHz;
        set
        {
            if (SetAndRaise(ToneHzProperty, ref _toneHz, value))
                InvalidateVisual();
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _bitmap?.Dispose();
        _bitmap = null;
        _headRow = 0;
        _filledRows = 0;
        base.OnDetachedFromVisualTree(e);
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
            _primed = true;
        }
        else
        {
            _noiseFloor += (floor - _noiseFloor) * (floor > _noiseFloor ? 0.02 : 0.008);
        }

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

    private static double X(double hz, double width) => Ft4SpectrumAnalyzer.HzToPixel(hz, width, MinHz, MaxHz);

    public override void Render(DrawingContext context)
    {
        var w = Bounds.Width;
        var h = Bounds.Height;
        if (w < 2 || h < ScaleHeight + 2)
            return;

        var waterfall = new Rect(0, ScaleHeight, w, h - ScaleHeight);
        context.FillRectangle(Background, new Rect(0, 0, w, h));
        if (_bitmap is not null && _filledRows > 0)
        {
            WaterfallRenderHelper.DrawRingBitmap(
                context, _bitmap, Columns, HistoryRows, _headRow, _filledRows, waterfall);
        }

        var bandLeft = Math.Round(X(BandLowHz + _bandOffsetHz, w)) + 0.5;
        var bandRight = Math.Round(X(BandHighHz + _bandOffsetHz, w)) + 0.5;
        context.FillRectangle(BandShade, new Rect(bandLeft, waterfall.Y, bandRight - bandLeft, waterfall.Height));
        context.DrawLine(BandEdge, new Point(bandLeft, waterfall.Y), new Point(bandLeft, h));
        context.DrawLine(BandEdge, new Point(bandRight, waterfall.Y), new Point(bandRight, h));

        var labels = ScaleLabels.Value;
        for (var i = 0; i < ScaleMarks.Length; i++)
        {
            var x = Math.Round(X(ScaleMarks[i], w)) + 0.5;
            var label = labels[i];
            context.DrawText(label, new Point(Math.Clamp(x - label.Width / 2, 0, w - label.Width), -1));
        }

        if (double.IsFinite(_toneHz))
        {
            var inBand = _toneHz >= BandLowHz + _bandOffsetHz && _toneHz <= BandHighHz + _bandOffsetHz;
            var x = Math.Round(X(_toneHz, w)) + 0.5;
            context.DrawLine(inBand ? ToneInBand : ToneOutOfBand, new Point(x, waterfall.Y), new Point(x, h));
        }
    }
}
