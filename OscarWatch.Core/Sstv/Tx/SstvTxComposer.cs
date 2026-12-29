using System.Globalization;
using SkiaSharp;

namespace OscarWatch.Core.Sstv.Tx;

/// <summary>Draws an <see cref="SstvTxDocument"/> into the exact pixels that will be sent.</summary>
public sealed class SstvTxComposer : IDisposable
{
    /// <summary>Longest side kept for a loaded photo. The largest mode is 800 pixels wide.</summary>
    public const int MaxImageSide = 1600;
    public const long MaxSourcePixels = 100_000_000;
    private const int CacheLimit = 24;

    private static readonly object FontGate = new();
    private static readonly List<(byte[] Data, bool Bold)> FallbackFonts = [];
    private static readonly List<SKTypeface> FallbackFaces = [];

    private readonly object _gate = new();
    private readonly Dictionary<string, SKBitmap> _images = [];
    private readonly Dictionary<(string, int, int, bool), SKBitmap> _scaled = [];
    private readonly Dictionary<(string, bool, bool), SKTypeface> _faces = [];

    /// <summary>Add a font used when the system has none, or lacks a glyph.</summary>
    public static void AddFallbackFont(byte[] data, bool bold = false)
    {
        lock (FontGate)
        {
            using var skData = SKData.CreateCopy(data);
            var face = SKTypeface.FromData(skData);
            if (face is null)
                return;
            FallbackFonts.Add((data, bold));
            FallbackFaces.Add(face);
        }
    }

    public static IReadOnlyList<string> FontFamilies() =>
        SKFontManager.Default.FontFamilies.Where(f => !string.IsNullOrWhiteSpace(f) && !f.StartsWith('@'))
            .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();

    public SstvImage Compose(SstvTxDocument doc, SstvMode mode, SstvTxMacroContext macros) =>
        Compose(doc, mode.Width, mode.Height, macros);

    public SstvImage Compose(SstvTxDocument doc, int width, int height, SstvTxMacroContext macros)
    {
        lock (_gate)
        {
            var info = new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul);
            using var bitmap = new SKBitmap(info);
            using (var canvas = new SKCanvas(bitmap))
            {
                canvas.Clear(SKColors.Black);
                if (ParseColour(doc.Background) is { } bg)
                    canvas.Clear(bg.WithAlpha(255));
                foreach (var layer in doc.Layers)
                {
                    if (layer.Visible && layer.Opacity > 0)
                        DrawLayer(canvas, doc, layer, width, height, macros);
                }

                canvas.Flush();
            }

            var pixels = bitmap.Bytes;
            var image = new SstvImage(width, height);
            var rgb = image.Rgb;
            for (int s = 0, d = 0; d < rgb.Length; s += 4, d += 3)
            {
                rgb[d] = pixels[s];
                rgb[d + 1] = pixels[s + 1];
                rgb[d + 2] = pixels[s + 2];
            }

            return image;
        }
    }

    /// <summary>
    /// Read a PNG, JPEG, BMP or other picture, apply its EXIF rotation and shrink it to a
    /// sensible size. Throws <see cref="InvalidDataException"/> when it is not a picture.
    /// </summary>
    public static (byte[] Encoded, int Width, int Height) ImportImage(byte[] data)
    {
        using var skData = SKData.CreateCopy(data);
        using var codec = SKCodec.Create(skData) ?? throw new InvalidDataException("Not a supported picture.");
        var (w, h) = (codec.Info.Width, codec.Info.Height);
        if (w <= 0 || h <= 0 || (long)w * h > MaxSourcePixels)
            throw new InvalidDataException("The picture is too large or empty.");

        using var decoded = SKBitmap.Decode(codec, new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Premul))
            ?? throw new InvalidDataException("The picture could not be decoded.");
        var origin = codec.EncodedOrigin;
        var swap = origin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop
            or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
        var ow = swap ? h : w;
        var oh = swap ? w : h;
        var scale = Math.Min(1.0, (double)MaxImageSide / Math.Max(ow, oh));
        var tw = Math.Max(1, (int)Math.Round(ow * scale));
        var th = Math.Max(1, (int)Math.Round(oh * scale));

        using var output = new SKBitmap(new SKImageInfo(tw, th, SKColorType.Rgba8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(output))
        using (var paint = new SKPaint { FilterQuality = SKFilterQuality.Medium, IsAntialias = true })
        {
            canvas.Clear(SKColors.Transparent);
            canvas.Scale((float)tw / ow, (float)th / oh);
            switch (origin)
            {
                case SKEncodedOrigin.TopRight: canvas.Translate(ow, 0); canvas.Scale(-1, 1); break;
                case SKEncodedOrigin.BottomRight: canvas.Translate(ow, oh); canvas.RotateDegrees(180); break;
                case SKEncodedOrigin.BottomLeft: canvas.Translate(0, oh); canvas.Scale(1, -1); break;
                case SKEncodedOrigin.LeftTop: canvas.RotateDegrees(90); canvas.Scale(1, -1); break;
                case SKEncodedOrigin.RightTop: canvas.Translate(ow, 0); canvas.RotateDegrees(90); break;
                case SKEncodedOrigin.RightBottom: canvas.Translate(ow, oh); canvas.RotateDegrees(90); canvas.Scale(-1, 1); break;
                case SKEncodedOrigin.LeftBottom: canvas.Translate(0, oh); canvas.RotateDegrees(-90); break;
            }

            canvas.DrawBitmap(decoded, new SKRect(0, 0, w, h), paint);
        }

        var opaque = codec.EncodedFormat == SKEncodedImageFormat.Jpeg;
        using var image = SKImage.FromBitmap(output);
        using var encoded = image.Encode(opaque ? SKEncodedImageFormat.Jpeg : SKEncodedImageFormat.Png, 92);
        return (encoded.ToArray(), tw, th);
    }

    public static byte[] EncodePng(SstvImage image)
    {
        using var stream = new MemoryStream();
        SstvPngWriter.Write(image, stream);
        return stream.ToArray();
    }

    public static SKColor? ParseColour(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        var hex = text.Trim().TrimStart('#');
        if (hex.Length is not (6 or 8) || !uint.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var v))
            return null;
        return new SKColor(hex.Length == 6 ? v | 0xFF000000 : v);
    }

    private void DrawLayer(SKCanvas canvas, SstvTxDocument doc, SstvTxLayer l, int width, int height, SstvTxMacroContext macros)
    {
        var bw = (float)(l.Width * width);
        var bh = (float)(l.Height * height);
        if (bw <= 0 || bh <= 0)
            return;
        var stroke = (float)(l.StrokeWidth * height);
        var fill = ParseColour(l.Fill);
        var line = stroke > 0 ? ParseColour(l.Stroke) : null;

        canvas.Save();
        canvas.Translate((float)(l.X * width) + bw / 2, (float)(l.Y * height) + bh / 2);
        canvas.RotateDegrees((float)l.Rotation);
        canvas.Translate(-bw / 2, -bh / 2);
        if (l.Opacity < 1)
        {
            using var fade = new SKPaint { Color = SKColors.White.WithAlpha((byte)Math.Round(l.Opacity * 255)) };
            canvas.SaveLayer(fade);
        }

        var box = new SKRect(0, 0, bw, bh);
        switch (l.Kind)
        {
            case SstvTxLayerKind.Image:
                DrawImage(canvas, doc, l, box);
                if (line is { } border)
                {
                    using var p = StrokePaint(border, stroke);
                    canvas.DrawRect(box, p);
                }
                break;
            case SstvTxLayerKind.Rectangle:
            case SstvTxLayerKind.Ellipse:
                using (var path = new SKPath())
                {
                    if (l.Kind == SstvTxLayerKind.Ellipse) path.AddOval(box); else path.AddRect(box);
                    if (fill is { } f)
                    {
                        using var p = FillPaint(f);
                        canvas.DrawPath(path, p);
                    }

                    if (line is { } s)
                    {
                        using var p = StrokePaint(s, stroke);
                        canvas.DrawPath(path, p);
                    }
                }
                break;
            case SstvTxLayerKind.Line:
            case SstvTxLayerKind.Freehand:
                if (line is { } pen && l.Points.Count > 0)
                {
                    using var path = new SKPath();
                    using var p = StrokePaint(pen, stroke);
                    p.StrokeCap = SKStrokeCap.Round;
                    for (var i = 0; i < l.Points.Count; i++)
                    {
                        var pt = new SKPoint((float)(l.Points[i].X * bw), (float)(l.Points[i].Y * bh));
                        if (i == 0) path.MoveTo(pt); else path.LineTo(pt);
                    }

                    if (l.Points.Count == 1)
                        canvas.DrawPoint(path[0], p);
                    else
                        canvas.DrawPath(path, p);
                }
                break;
            case SstvTxLayerKind.Text:
                DrawText(canvas, l, macros.Expand(l.Text), box, height, fill, line, stroke);
                break;
        }

        canvas.Restore();
        if (l.Opacity < 1)
            canvas.Restore();
    }

    private void DrawImage(SKCanvas canvas, SstvTxDocument doc, SstvTxLayer l, SKRect box)
    {
        if (l.ImageId is null || !doc.Images.TryGetValue(l.ImageId, out var data))
            return;
        if (!_images.TryGetValue(l.ImageId, out var bitmap))
        {
            using var skData = SKData.CreateCopy(data);
            using var codec = SKCodec.Create(skData);
            if (codec is null || (long)codec.Info.Width * codec.Info.Height > MaxSourcePixels)
                return;
            bitmap = SKBitmap.Decode(codec);
            if (bitmap is null)
                return;
            if (_images.Count >= CacheLimit)
            {
                var oldest = _images.Keys.First();
                _images[oldest].Dispose();
                _images.Remove(oldest);
            }

            _images[l.ImageId] = bitmap;
        }

        var (x, y, w, h) = SstvTxGeometry.FitRect(l.Fit, bitmap.Width, bitmap.Height, box.Width, box.Height);
        canvas.Save();
        var tw = (int)Math.Round(w);
        var th = (int)Math.Round(h);
        if (tw >= 1 && th >= 1 && (tw < bitmap.Width || th < bitmap.Height) && (long)tw * th <= 4_000_000)
        {
            var scaled = Scaled(l.ImageId, bitmap, tw, th, l.IsLogo);
            if (l.Rotation == 0)
            {
                // Land on whole pixels so the resampled picture is copied one to one.
                var m = canvas.TotalMatrix;
                x = Math.Round(m.TransX + x) - m.TransX;
                y = Math.Round(m.TransY + y) - m.TransY;
                canvas.ClipRect(l.IsLogo ? new SKRect((float)x, (float)y, (float)x + tw, (float)y + th) : box, antialias: true);
                canvas.DrawBitmap(scaled, (float)x, (float)y);
            }
            else
            {
                canvas.ClipRect(box, antialias: true);
                using var smooth = new SKPaint { FilterQuality = SKFilterQuality.Medium, IsAntialias = true };
                canvas.DrawBitmap(scaled, new SKRect((float)x, (float)y, (float)(x + w), (float)(y + h)), smooth);
            }

            canvas.Restore();
            return;
        }

        canvas.ClipRect(box, antialias: true);
        using var paint = new SKPaint { FilterQuality = SKFilterQuality.High, IsAntialias = true };
        canvas.DrawBitmap(bitmap, new SKRect((float)x, (float)y, (float)(x + w), (float)(y + h)), paint);
        canvas.Restore();
    }

    private SKBitmap Scaled(string id, SKBitmap source, int w, int h, bool logo)
    {
        var key = (id, w, h, logo);
        if (_scaled.TryGetValue(key, out var hit))
            return hit;
        if (_scaled.Count >= CacheLimit)
            ClearScaled();
        // Small logos get a little extra contrast so the lettering stays readable.
        var sharpen = logo ? Math.Clamp((200 - h) / 140f, 0.2f, 0.9f) : 0f;
        return _scaled[key] = SstvTxResampler.Downscale(source, w, h, sharpen);
    }

    private void ClearScaled()
    {
        foreach (var b in _scaled.Values)
            b.Dispose();
        _scaled.Clear();
    }

    private void DrawText(SKCanvas canvas, SstvTxLayer l, string text, SKRect box, int height, SKColor? fill, SKColor? outline, float stroke)
    {
        if (string.IsNullOrWhiteSpace(text))
            return;
        var lines = text.Replace("\r", "").Split('\n');
        var face = FaceFor(l, text);
        using var paint = new SKPaint
        {
            Typeface = face,
            IsAntialias = true,
            SubpixelText = true,
            TextSize = (float)Math.Max(4, l.FontSize * height),
            FakeBoldText = l.Bold && face.FontWeight < 600,
            TextSkewX = l.Italic && !face.IsItalic ? -0.2f : 0,
        };

        // Shrink text that would spill out of its box, outline and shadow included.
        var pad = outline is null ? 0 : stroke;
        var shadow = l.Shadow ? Math.Max(1f, paint.TextSize * 0.06f) : 0;
        var widest = lines.Max(s => paint.MeasureText(s));
        var block = paint.FontSpacing * lines.Length;
        var fit = Math.Min(1f, Math.Min((box.Width - 2 * pad - shadow) / Math.Max(1, widest), (box.Height - 2 * pad - shadow) / Math.Max(1, block)));
        if (fit < 1)
        {
            paint.TextSize = Math.Max(2, paint.TextSize * Math.Max(0.05f, fit));
            shadow = l.Shadow ? Math.Max(1f, paint.TextSize * 0.06f) : 0;
        }

        var metrics = paint.FontMetrics;
        var spacing = paint.FontSpacing;
        var baseline = (box.Height - spacing * lines.Length) / 2 - metrics.Ascent + metrics.Leading / 2;

        using var path = new SKPath();
        foreach (var s in lines)
        {
            var tw = paint.MeasureText(s);
            var x = l.Align switch
            {
                SstvTxAlign.Left => pad,
                SstvTxAlign.Right => box.Width - pad - shadow - tw,
                _ => (box.Width - tw) / 2,
            };
            if (s.Length > 0)
            {
                using var glyphs = paint.GetTextPath(s, x, baseline);
                if (glyphs is not null)
                    path.AddPath(glyphs);
            }

            baseline += spacing;
        }

        canvas.Save();
        canvas.ClipRect(box, antialias: true);
        if (l.Shadow)
        {
            using var sp = FillPaint(new SKColor(0, 0, 0, 170));
            if (outline is not null)
            {
                sp.Style = SKPaintStyle.StrokeAndFill;
                sp.StrokeWidth = stroke * 2;
                sp.StrokeJoin = SKStrokeJoin.Round;
            }

            canvas.Save();
            canvas.Translate(shadow, shadow);
            canvas.DrawPath(path, sp);
            canvas.Restore();
        }

        if (outline is { } o)
        {
            using var op = StrokePaint(o, stroke * 2);
            canvas.DrawPath(path, op);
        }

        if (fill is { } f)
        {
            using var fp = FillPaint(f);
            canvas.DrawPath(path, fp);
        }

        canvas.Restore();
    }

    private SKTypeface FaceFor(SstvTxLayer l, string text)
    {
        var key = (l.FontFamily ?? "", l.Bold, l.Italic);
        var style = new SKFontStyle(l.Bold ? SKFontStyleWeight.Bold : SKFontStyleWeight.Normal, SKFontStyleWidth.Normal,
            l.Italic ? SKFontStyleSlant.Italic : SKFontStyleSlant.Upright);
        if (!_faces.TryGetValue(key, out var face))
        {
            face = string.IsNullOrEmpty(key.Item1)
                ? Fallback(l.Bold) ?? SKTypeface.FromFamilyName(null, style)
                : SKTypeface.FromFamilyName(key.Item1, style);
            face ??= SKTypeface.Default;
            _faces[key] = face;
        }

        foreach (var rune in text.EnumerateRunes())
        {
            if (System.Text.Rune.IsWhiteSpace(rune) || System.Text.Rune.IsControl(rune) || face.ContainsGlyph(rune.Value))
                continue;
            lock (FontGate)
            {
                var fallback = FallbackFaces.FirstOrDefault(f => f.ContainsGlyph(rune.Value));
                if (fallback is not null)
                    return fallback;
            }

            var matchKey = ("\0" + rune.Value, l.Bold, l.Italic);
            if (!_faces.TryGetValue(matchKey, out var match))
            {
                match = SKFontManager.Default.MatchCharacter(null, style, null, rune.Value) ?? face;
                _faces[matchKey] = match;
            }

            return match;
        }

        return face;
    }

    private static SKTypeface? Fallback(bool bold)
    {
        lock (FontGate)
        {
            if (FallbackFaces.Count == 0)
                return null;
            var i = FallbackFonts.FindIndex(f => f.Bold == bold);
            return FallbackFaces[Math.Max(0, i)];
        }
    }

    private static SKPaint FillPaint(SKColor c) => new() { Color = c, IsAntialias = true, Style = SKPaintStyle.Fill };

    private static SKPaint StrokePaint(SKColor c, float width) => new()
    {
        Color = c, IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = width, StrokeJoin = SKStrokeJoin.Round,
    };

    public void Dispose()
    {
        lock (_gate)
        {
            foreach (var b in _images.Values)
                b.Dispose();
            _images.Clear();
            ClearScaled();
        }
    }
}
