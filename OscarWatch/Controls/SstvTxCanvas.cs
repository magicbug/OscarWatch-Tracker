using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using OscarWatch.Core.Sstv;
using OscarWatch.Core.Sstv.Tx;
using OscarWatch.Sstv;
using OscarWatch.ViewModels;

namespace OscarWatch.Controls;

/// <summary>Shows an <see cref="SstvImage"/> scaled to fit.</summary>
public class SstvImageView : Control
{
    public static readonly StyledProperty<SstvImage?> ImageProperty =
        AvaloniaProperty.Register<SstvImageView, SstvImage?>(nameof(Image));

    private WriteableBitmap? _bitmap;
    private SstvImage? _shown;

    static SstvImageView() => AffectsRender<SstvImageView>(ImageProperty);

    public SstvImage? Image
    {
        get => GetValue(ImageProperty);
        set => SetValue(ImageProperty, value);
    }

    protected virtual SstvImage? Source => Image;
    protected virtual double Inset => 0;

    protected Rect Fit(SstvImage image)
    {
        var w = Math.Max(1, Bounds.Width - 2 * Inset);
        var h = Math.Max(1, Bounds.Height - 2 * Inset);
        var scale = Math.Min(w / image.Width, h / image.Height);
        var fw = image.Width * scale;
        var fh = image.Height * scale;
        return new Rect((Bounds.Width - fw) / 2, (Bounds.Height - fh) / 2, fw, fh);
    }

    public override void Render(DrawingContext context)
    {
        if (Source is not { } image)
            return;
        if (!ReferenceEquals(_shown, image) || _bitmap is null)
        {
            if (_bitmap is null || _bitmap.PixelSize.Width != image.Width || _bitmap.PixelSize.Height != image.Height)
            {
                _bitmap?.Dispose();
                _bitmap = SstvBitmap.Create(image);
            }
            else
            {
                SstvBitmap.CopyInto(_bitmap, image);
            }

            _shown = image;
        }

        using (context.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.HighQuality }))
            context.DrawImage(_bitmap, new Rect(0, 0, image.Width, image.Height), Fit(image));
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _bitmap?.Dispose();
        _bitmap = null;
        _shown = null;
    }
}

/// <summary>The transmit picture with handles for moving, resizing and rotating layers.</summary>
public sealed class SstvTxCanvas : SstvImageView
{
    private static readonly IPen Halo = new Pen(Brushes.Black, 3);
    private static readonly IPen Edge = new Pen(Brushes.White, 1.5, new DashStyle([4, 3], 0));
    private static readonly IPen HandleEdge = new Pen(Brushes.Black, 1.5);
    private static readonly IPen FocusEdge = new Pen(new SolidColorBrush(Color.FromArgb(140, 157, 107, 255)), 1.5);
    private static readonly IPen FrameEdge = new Pen(new SolidColorBrush(Color.FromArgb(90, 255, 255, 255)), 1);
    private static readonly IPen GuideSafe = new Pen(new SolidColorBrush(Color.FromArgb(140, 103, 232, 249)), 1, new DashStyle([4, 4], 0));
    private static readonly IPen GuideCenter = new Pen(new SolidColorBrush(Color.FromArgb(70, 103, 232, 249)), 1);
    private static readonly IBrush Unsent = new SolidColorBrush(Color.FromArgb(150, 0, 0, 0));

    private SstvTxViewModel? _vm;

    public SstvTxCanvas()
    {
        Focusable = true;
        ClipToBounds = true;
    }

    protected override SstvImage? Source => _vm?.Preview;
    protected override double Inset => 24;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Attach(DataContext as SstvTxViewModel);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        Attach(null);
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        Attach(DataContext as SstvTxViewModel);
    }

    private void Attach(SstvTxViewModel? vm)
    {
        if (_vm is not null)
            _vm.CanvasChanged -= InvalidateVisual;
        _vm = vm;
        if (_vm is not null)
            _vm.CanvasChanged += InvalidateVisual;
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        // A transparent fill makes the margin around the picture take clicks too.
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        base.Render(context);
        if (IsFocused)
            context.DrawRectangle(FocusEdge, new Rect(Bounds.Size).Deflate(1));
        if (_vm?.Preview is not { } image)
            return;

        var r = Fit(image);
        context.DrawRectangle(FrameEdge, r);
        var k = r.Width / image.Width;
        Point P((double X, double Y) p) => new(r.X + p.X * k, r.Y + p.Y * k);
        void Line(Point a, Point b)
        {
            context.DrawLine(Halo, a, b);
            context.DrawLine(Edge, a, b);
        }

        if (_vm.SentFraction is { } sent)
        {
            var y = r.Y + r.Height * Math.Clamp(sent, 0, 1);
            context.FillRectangle(Unsent, new Rect(r.X, y, r.Width, Math.Max(0, r.Bottom - y)));
            Line(new Point(r.X, y), new Point(r.Right, y));
            return;
        }

        if (_vm.ShowGuides)
        {
            var safe = new Rect(r.X + r.Width * 0.05, r.Y + r.Height * 0.05, r.Width * 0.9, r.Height * 0.9);
            context.DrawRectangle(GuideSafe, safe);
            var cx = r.X + r.Width / 2;
            var cy = r.Y + r.Height / 2;
            context.DrawLine(GuideCenter, new Point(cx, r.Y), new Point(cx, r.Bottom));
            context.DrawLine(GuideCenter, new Point(r.X, cy), new Point(r.Right, cy));
        }

        var ed = _vm.Editor;
        ed.HandleReach = 20 / k;
        if (ed.Selected is not { } l || (ed.IsDragging && ed.Tool != SstvTxTool.Select))
            return;
        var c = SstvTxEditor.Corners.Select(q => P(ed.Corner(l, q.X, q.Y))).ToArray();
        for (var i = 0; i < 4; i++)
            Line(c[i], c[(i + 1) % 4]);
        if (l.Locked || !l.Visible)
            return;
        var handle = P(ed.RotateHandle(l));
        Line(P(ed.Corner(l, 0, -1)), handle);
        context.DrawEllipse(Brushes.White, HandleEdge, handle, 5.5, 5.5);
        foreach (var p in c)
            context.DrawRectangle(Brushes.White, HandleEdge, new Rect(p.X - 5, p.Y - 5, 10, 10));
    }

    private (double X, double Y, double K) ToImage(Point p, SstvImage image)
    {
        var r = Fit(image);
        var k = r.Width / image.Width;
        return ((p.X - r.X) / k, (p.Y - r.Y) / k, k);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (_vm?.Preview is not { } image || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;
        Focus();
        var (x, y, k) = ToImage(e.GetPosition(this), image);
        _vm.Editor.HandleReach = 20 / k;
        if (_vm.Editor.Tool != SstvTxTool.Select)
        {
            x = Math.Clamp(x, 0, image.Width);
            y = Math.Clamp(y, 0, image.Height);
        }

        _vm.PointerDown(x, y, 8 / k);
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_vm?.Preview is not { } image || !_vm.Editor.IsDragging)
            return;
        var (x, y, _) = ToImage(e.GetPosition(this), image);
        _vm.PointerMove(x, y, e.KeyModifiers.HasFlag(KeyModifiers.Shift));
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        _vm?.PointerUp();
        e.Pointer.Capture(null);
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        _vm?.PointerUp();
    }

    protected override void OnGotFocus(GotFocusEventArgs e) { base.OnGotFocus(e); InvalidateVisual(); }
    protected override void OnLostFocus(Avalonia.Interactivity.RoutedEventArgs e) { base.OnLostFocus(e); InvalidateVisual(); }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (_vm is null)
            return;
        var step = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? 10 : 1;
        switch (e.Key)
        {
            case Key.Left: _vm.Nudge(-step, 0); break;
            case Key.Right: _vm.Nudge(step, 0); break;
            case Key.Up: _vm.Nudge(0, -step); break;
            case Key.Down: _vm.Nudge(0, step); break;
            case Key.Delete: _vm.DeleteLayerCommand.Execute(null); break;
            case Key.D when e.KeyModifiers.HasFlag(KeyModifiers.Control): _vm.DuplicateLayerCommand.Execute(null); break;
            default: return;
        }

        e.Handled = true;
    }
}
