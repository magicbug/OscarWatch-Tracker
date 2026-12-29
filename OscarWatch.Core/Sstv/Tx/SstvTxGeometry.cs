namespace OscarWatch.Core.Sstv.Tx;

/// <summary>Hit testing and dragging of layers, in canvas pixels.</summary>
public static class SstvTxGeometry
{
    public const double MinSize = 0.02;

    public static double NormaliseAngle(double degrees)
    {
        if (!double.IsFinite(degrees))
            return 0;
        var a = degrees % 360;
        if (a > 180) a -= 360;
        if (a <= -180) a += 360;
        return a;
    }

    public static (double X, double Y) Centre(SstvTxLayer l, double w, double h) =>
        ((l.X + l.Width / 2) * w, (l.Y + l.Height / 2) * h);

    /// <summary>Canvas point to a point measured from the layer centre, with rotation removed.</summary>
    public static (double X, double Y) ToLocal(SstvTxLayer l, double x, double y, double w, double h)
    {
        var (cx, cy) = Centre(l, w, h);
        return Rotate(x - cx, y - cy, -l.Rotation);
    }

    public static (double X, double Y) ToCanvas(SstvTxLayer l, double lx, double ly, double w, double h)
    {
        var (cx, cy) = Centre(l, w, h);
        var (rx, ry) = Rotate(lx, ly, l.Rotation);
        return (cx + rx, cy + ry);
    }

    public static (double X, double Y) Rotate(double x, double y, double degrees)
    {
        var r = degrees * Math.PI / 180;
        var (sin, cos) = Math.SinCos(r);
        return (x * cos - y * sin, x * sin + y * cos);
    }

    public static bool Contains(SstvTxLayer l, double x, double y, double w, double h, double slop = 0)
    {
        var (lx, ly) = ToLocal(l, x, y, w, h);
        return Math.Abs(lx) <= l.Width * w / 2 + slop && Math.Abs(ly) <= l.Height * h / 2 + slop;
    }

    /// <summary>Topmost visible, unlocked layer under the point.</summary>
    public static SstvTxLayer? HitTest(SstvTxDocument doc, double x, double y, double w, double h, double slop = 0)
    {
        for (var i = doc.Layers.Count - 1; i >= 0; i--)
        {
            var l = doc.Layers[i];
            if (l.Visible && !l.Locked && Contains(l, x, y, w, h, slop))
                return l;
        }

        return null;
    }

    public static void Move(SstvTxLayer target, SstvTxLayer start, double dx, double dy, double w, double h)
    {
        target.X = Math.Clamp(start.X + dx / w, -start.Width + MinSize, 1 - MinSize);
        target.Y = Math.Clamp(start.Y + dy / h, -start.Height + MinSize, 1 - MinSize);
    }

    /// <summary>Drag a corner (signs −1 or +1) to a canvas point, holding the opposite corner still.</summary>
    public static void Resize(SstvTxLayer target, SstvTxLayer start, int sx, int sy, double x, double y, double w, double h)
    {
        var (lx, ly) = ToLocal(start, x, y, w, h);
        var ax = -sx * start.Width * w / 2;
        var ay = -sy * start.Height * h / 2;
        var nw = Math.Clamp((lx - ax) * sx, MinSize * w, 4 * w);
        var nh = Math.Clamp((ly - ay) * sy, MinSize * h, 4 * h);
        var (cx, cy) = ToCanvas(start, ax + sx * nw / 2, ay + sy * nh / 2, w, h);
        target.Width = nw / w;
        target.Height = nh / h;
        target.X = (cx - nw / 2) / w;
        target.Y = (cy - nh / 2) / h;
    }

    /// <summary>As <see cref="Resize"/>, scaling both sides together.</summary>
    public static void ResizeKeepingAspect(SstvTxLayer target, SstvTxLayer start, int sx, int sy, double x, double y, double w, double h)
    {
        var bw = start.Width * w;
        var bh = start.Height * h;
        var (lx, ly) = ToLocal(start, x, y, w, h);
        var ax = -sx * bw / 2;
        var ay = -sy * bh / 2;
        var scale = Math.Max((lx - ax) * sx / bw, (ly - ay) * sy / bh);
        scale = Math.Max(scale, MinSize / Math.Min(start.Width, start.Height));
        var (cx, cy) = ToCanvas(start, ax + sx * bw * scale, ay + sy * bh * scale, w, h);
        Resize(target, start, sx, sy, cx, cy, w, h);
    }

    /// <summary>Angle that points the top of the layer at a canvas point.</summary>
    public static double RotationTowards(SstvTxLayer l, double x, double y, double w, double h, bool snap = false)
    {
        var (cx, cy) = Centre(l, w, h);
        var a = Math.Atan2(y - cy, x - cx) * 180 / Math.PI + 90;
        if (snap)
            a = Math.Round(a / 15) * 15;
        return NormaliseAngle(a);
    }

    /// <summary>Fit a layer's box around canvas points and store them inside it.</summary>
    public static void SetPath(SstvTxLayer l, IReadOnlyList<(double X, double Y)> points, double w, double h)
    {
        if (points.Count == 0)
            return;
        var minX = points.Min(p => p.X);
        var minY = points.Min(p => p.Y);
        var bw = points.Max(p => p.X) - minX;
        var bh = points.Max(p => p.Y) - minY;
        var minW = MinSize * w;
        var minH = MinSize * h;
        if (bw < minW) { minX -= (minW - bw) / 2; bw = minW; }
        if (bh < minH) { minY -= (minH - bh) / 2; bh = minH; }
        l.X = minX / w;
        l.Y = minY / h;
        l.Width = bw / w;
        l.Height = bh / h;
        l.Rotation = 0;
        l.Points = points.Take(SstvTxDocument.MaxPoints)
            .Select(p => new SstvTxPoint((p.X - minX) / bw, (p.Y - minY) / bh)).ToList();
    }

    /// <summary>Where a picture of the given size is drawn inside a box, relative to the box origin.</summary>
    public static (double X, double Y, double W, double H) FitRect(SstvTxFit fit, double iw, double ih, double bw, double bh)
    {
        if (fit == SstvTxFit.Stretch || iw <= 0 || ih <= 0)
            return (0, 0, bw, bh);
        var scale = fit == SstvTxFit.Fill ? Math.Max(bw / iw, bh / ih) : Math.Min(bw / iw, bh / ih);
        var dw = iw * scale;
        var dh = ih * scale;
        return ((bw - dw) / 2, (bh - dh) / 2, dw, dh);
    }
}
