namespace OscarWatch.Core.Sstv;

/// <summary>Fine slant and horizontal phase (wrap-around) alignment stage.</summary>
public sealed record SstvSlantPhaseOptions
{
    public const double MaxSlantPixels = 60;
    public const int MaxPhasePixels = 160;

    public bool Enabled { get; init; } = true;

    /// <summary>Total horizontal shift in pixels from the top row to the bottom row (-60..+60).</summary>
    public double SlantPixels { get; init; }

    /// <summary>Horizontal wrap-around shift in pixels to move a displaced sync edge back to the border.</summary>
    public int PhaseShiftPx { get; init; }

    public bool HasEffect => Enabled && (Math.Abs(SlantPixels) >= 0.05 || PhaseShiftPx != 0);
}

/// <summary>Levels, brightness, contrast, and saturation adjustments.</summary>
public sealed record SstvToneOptions
{
    public bool Enabled { get; init; } = true;

    /// <summary>Stretch 1%–99% luminance range computed over non-protected picture pixels.</summary>
    public bool AutoLevels { get; init; }

    /// <summary>Brightness offset (-50..+50).</summary>
    public double Brightness { get; init; }

    /// <summary>Contrast adjustment (-50..+50).</summary>
    public double Contrast { get; init; }

    /// <summary>Colour saturation adjustment (-100..+100).</summary>
    public double Saturation { get; init; }

    public bool HasEffect => Enabled && (AutoLevels || Math.Abs(Brightness) >= 0.5 || Math.Abs(Contrast) >= 0.5 || Math.Abs(Saturation) >= 0.5);
}

/// <summary>Unsharp-mask sharpening applied after denoising to crisp callsigns and edges.</summary>
public sealed record SstvSharpenOptions
{
    public const double DefaultThreshold = 4;

    public bool Enabled { get; init; } = true;

    /// <summary>Sharpening amount (0..100, default 0 = off).</summary>
    public double Amount { get; init; }

    /// <summary>Minimum difference from local blur before sharpening is applied (0..30), keeping flat areas clean.</summary>
    public double Threshold { get; init; } = DefaultThreshold;

    public bool HasEffect => Enabled && Amount >= 0.5;
}

/// <summary>Non-destructive trim/crop bounds applied on save (and previewed as a frame overlay).</summary>
public sealed record SstvCropOptions
{
    public const int MinOutputSize = 16;

    public bool Enabled { get; init; }
    public int TopPx { get; init; }
    public int BottomPx { get; init; }
    public int LeftPx { get; init; }
    public int RightPx { get; init; }

    public bool HasEffect => Enabled && (TopPx > 0 || BottomPx > 0 || LeftPx > 0 || RightPx > 0);
}

/// <summary>Pure-C# implementations of the Slant/Phase, Tone/Levels, Sharpen, and Crop post-processing stages.</summary>
public static class SstvPostProcessStages
{
    /// <summary>
    /// Applies fine slant (linear horizontal shift from top to bottom) and horizontal phase shift
    /// with SSTV line wrap-around and linear interpolation.
    /// </summary>
    public static SstvImage ApplySlantAndPhase(SstvImage source, SstvSlantPhaseOptions options)
    {
        if (!options.HasEffect || source.Width < 2 || source.Height < 2)
            return source.Clone();

        var width = source.Width;
        var height = source.Height;
        var slant = double.IsFinite(options.SlantPixels)
            ? Math.Clamp(options.SlantPixels, -SstvSlantPhaseOptions.MaxSlantPixels, SstvSlantPhaseOptions.MaxSlantPixels)
            : 0;
        var phase = options.PhaseShiftPx;
        var slope = slant / Math.Max(1, height - 1);
        var midY = (height - 1) * 0.5;

        var result = new SstvImage(width, height);
        var src = source.Rgb;
        var dst = result.Rgb;

        for (var y = 0; y < height; y++)
        {
            var shift = slope * (y - midY) - phase;
            var whole = (int)Math.Floor(shift);
            var frac = shift - whole;
            var row = y * width * 3;

            for (var x = 0; x < width; x++)
            {
                var a = row + Wrap(x + whole, width) * 3;
                var b = row + Wrap(x + whole + 1, width) * 3;
                var o = row + x * 3;
                for (var c = 0; c < 3; c++)
                    dst[o + c] = ClampByte(src[a + c] * (1.0 - frac) + src[b + c] * frac);
            }
        }

        return result;
    }

    /// <summary>
    /// Applies optional 1%–99% auto-levels (measured over non-protected pixels), brightness,
    /// contrast, and saturation. Pixels inside <paramref name="mask"/> are left untouched.
    /// </summary>
    public static SstvImage ApplyTone(SstvImage source, SstvToneOptions options, SstvProtectionMask mask)
    {
        if (!options.HasEffect)
            return source.Clone();

        var width = source.Width;
        var height = source.Height;
        var src = source.Rgb;

        double levelLow = 0.0;
        double levelScale = 1.0;
        if (options.AutoLevels)
        {
            var hist = new int[256];
            var total = 0;
            for (var y = 0; y < height; y++)
            {
                if (y < mask.ProtectedRows.Length && mask.ProtectedRows[y])
                    continue;
                var row = y * width * 3;
                for (var x = mask.LeftMarginPx; x < width - mask.RightMarginPx; x++)
                {
                    var o = row + x * 3;
                    var luma = (int)Math.Clamp(Math.Round(0.299 * src[o] + 0.587 * src[o + 1] + 0.114 * src[o + 2]), 0, 255);
                    hist[luma]++;
                    total++;
                }
            }

            if (total > 16)
            {
                var loTarget = (int)(total * 0.01);
                var hiTarget = (int)(total * 0.99);
                var acc = 0;
                int lo = 0, hi = 255;
                for (var i = 0; i < 256; i++)
                {
                    acc += hist[i];
                    if (acc >= loTarget)
                    {
                        lo = i;
                        break;
                    }
                }
                acc = 0;
                for (var i = 0; i < 256; i++)
                {
                    acc += hist[i];
                    if (acc >= hiTarget)
                    {
                        hi = i;
                        break;
                    }
                }
                if (hi - lo >= 12)
                {
                    levelLow = lo;
                    levelScale = 255.0 / (hi - lo);
                }
            }
        }

        var brightness = double.IsFinite(options.Brightness) ? Math.Clamp(options.Brightness, -50, 50) * 2.0 : 0.0;
        var contrastInput = double.IsFinite(options.Contrast) ? Math.Clamp(options.Contrast, -50, 50) : 0.0;
        var contrastFactor = Math.Pow(2.0, contrastInput / 35.0);
        var satInput = double.IsFinite(options.Saturation) ? Math.Clamp(options.Saturation, -100, 100) : 0.0;
        var satFactor = 1.0 + satInput / 100.0;

        var result = new SstvImage(width, height);
        var dst = result.Rgb;
        var stride = width * 3;
        var rightLimit = width - mask.RightMarginPx;

        for (var y = 0; y < height; y++)
        {
            var row = y * stride;
            if (y < mask.ProtectedRows.Length && mask.ProtectedRows[y])
            {
                Buffer.BlockCopy(src, row, dst, row, stride);
                continue;
            }

            for (var x = 0; x < width; x++)
            {
                var o = row + x * 3;
                if (x < mask.LeftMarginPx || x >= rightLimit)
                {
                    dst[o] = src[o];
                    dst[o + 1] = src[o + 1];
                    dst[o + 2] = src[o + 2];
                    continue;
                }

                double r = (src[o] - levelLow) * levelScale;
                double g = (src[o + 1] - levelLow) * levelScale;
                double b = (src[o + 2] - levelLow) * levelScale;

                r = (r - 127.5) * contrastFactor + 127.5 + brightness;
                g = (g - 127.5) * contrastFactor + 127.5 + brightness;
                b = (b - 127.5) * contrastFactor + 127.5 + brightness;

                if (Math.Abs(satFactor - 1.0) > 1e-4)
                {
                    var luma = 0.299 * r + 0.587 * g + 0.114 * b;
                    r = luma + (r - luma) * satFactor;
                    g = luma + (g - luma) * satFactor;
                    b = luma + (b - luma) * satFactor;
                }

                dst[o] = ClampByte(r);
                dst[o + 1] = ClampByte(g);
                dst[o + 2] = ClampByte(b);
            }
        }

        return result;
    }

    /// <summary>
    /// Applies a thresholded unsharp mask using a fast separable 3×3 Gaussian blur [1, 2, 1] / 4.
    /// Pixels inside <paramref name="mask"/> are left untouched.
    /// </summary>
    public static SstvImage ApplySharpen(SstvImage source, SstvSharpenOptions options, SstvProtectionMask mask)
    {
        if (!options.HasEffect || source.Width < 3 || source.Height < 3)
            return source.Clone();

        var width = source.Width;
        var height = source.Height;
        var stride = width * 3;
        var src = source.Rgb;

        var amount = Math.Clamp(options.Amount, 0, 100) / 50.0; // 0..2.0 gain
        var threshold = double.IsFinite(options.Threshold) ? Math.Clamp(options.Threshold, 0, 30) : SstvSharpenOptions.DefaultThreshold;

        // Horizontal pass [1, 2, 1] / 4
        var temp = new float[src.Length];
        for (var y = 0; y < height; y++)
        {
            var row = y * stride;
            for (var x = 0; x < width; x++)
            {
                var l = Math.Max(0, x - 1) * 3;
                var c = x * 3;
                var r = Math.Min(width - 1, x + 1) * 3;
                for (var ch = 0; ch < 3; ch++)
                    temp[row + c + ch] = (src[row + l + ch] + 2f * src[row + c + ch] + src[row + r + ch]) * 0.25f;
            }
        }

        var result = new SstvImage(width, height);
        var dst = result.Rgb;
        var rightLimit = width - mask.RightMarginPx;

        // Vertical pass + unsharp mask
        for (var y = 0; y < height; y++)
        {
            var row = y * stride;
            if (y < mask.ProtectedRows.Length && mask.ProtectedRows[y])
            {
                Buffer.BlockCopy(src, row, dst, row, stride);
                continue;
            }

            var up = Math.Max(0, y - 1) * stride;
            var dn = Math.Min(height - 1, y + 1) * stride;

            for (var x = 0; x < width; x++)
            {
                var c = x * 3;
                var o = row + c;
                if (x < mask.LeftMarginPx || x >= rightLimit)
                {
                    dst[o] = src[o];
                    dst[o + 1] = src[o + 1];
                    dst[o + 2] = src[o + 2];
                    continue;
                }

                for (var ch = 0; ch < 3; ch++)
                {
                    var blur = (temp[up + c + ch] + 2f * temp[o + ch] + temp[dn + c + ch]) * 0.25f;
                    var diff = src[o + ch] - blur;
                    if (Math.Abs(diff) <= threshold)
                        dst[o + ch] = src[o + ch];
                    else
                        dst[o + ch] = ClampByte(src[o + ch] + amount * diff);
                }
            }
        }

        return result;
    }

    /// <summary>Computes clamped crop rectangle (Left, Top, Width, Height) guaranteed to be at least 16 × 16.</summary>
    public static (int Left, int Top, int Width, int Height) GetCropBounds(int imageWidth, int imageHeight, SstvCropOptions options)
    {
        if (!options.HasEffect || imageWidth <= SstvCropOptions.MinOutputSize || imageHeight <= SstvCropOptions.MinOutputSize)
            return (0, 0, imageWidth, imageHeight);

        var left = Math.Clamp(options.LeftPx, 0, imageWidth - SstvCropOptions.MinOutputSize);
        var right = Math.Clamp(options.RightPx, 0, imageWidth - left - SstvCropOptions.MinOutputSize);
        var top = Math.Clamp(options.TopPx, 0, imageHeight - SstvCropOptions.MinOutputSize);
        var bottom = Math.Clamp(options.BottomPx, 0, imageHeight - top - SstvCropOptions.MinOutputSize);

        return (left, top, imageWidth - left - right, imageHeight - top - bottom);
    }

    /// <summary>Returns a cropped copy of <paramref name="source"/>.</summary>
    public static SstvImage ApplyCrop(SstvImage source, SstvCropOptions options)
    {
        var (left, top, cropW, cropH) = GetCropBounds(source.Width, source.Height, options);
        if (left == 0 && top == 0 && cropW == source.Width && cropH == source.Height)
            return source.Clone();

        var result = new SstvImage(cropW, cropH);
        var srcStride = source.Width * 3;
        var dstStride = cropW * 3;
        for (var y = 0; y < cropH; y++)
            Buffer.BlockCopy(source.Rgb, (top + y) * srcStride + left * 3, result.Rgb, y * dstStride, dstStride);
        return result;
    }

    private static int Wrap(int x, int width)
    {
        x %= width;
        return x < 0 ? x + width : x;
    }

    private static byte ClampByte(double v) => (byte)Math.Clamp(Math.Round(v), 0, 255);
}
