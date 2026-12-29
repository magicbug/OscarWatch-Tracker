using System.Runtime.InteropServices;
using SkiaSharp;

namespace OscarWatch.Core.Sstv.Tx;

/// <summary>
/// Lanczos downscaling. Skia's cubic filter samples only a few source pixels, which leaves
/// jagged, muddy detail when a large picture is shrunk to SSTV size.
/// </summary>
internal static class SstvTxResampler
{
    public static SKBitmap Downscale(SKBitmap source, int width, int height, float sharpen)
    {
        var sw = source.Width;
        var sh = source.Height;
        var input = new byte[sw * sh * 4];
        var info = new SKImageInfo(sw, sh, SKColorType.Rgba8888, SKAlphaType.Premul);
        using (var pixmap = source.PeekPixels())
        {
            var handle = GCHandle.Alloc(input, GCHandleType.Pinned);
            try { pixmap.ReadPixels(info, handle.AddrOfPinnedObject(), sw * 4, 0, 0); }
            finally { handle.Free(); }
        }

        var fx = Weights(sw, width);
        var fy = Weights(sh, height);
        var mid = new float[width * sh * 4];
        Parallel.For(0, sh, y =>
        {
            var row = y * sw * 4;
            for (var x = 0; x < width; x++)
            {
                var (start, w) = fx[x];
                float r = 0, g = 0, b = 0, a = 0;
                for (var k = 0; k < w.Length; k++)
                {
                    var i = row + (start + k) * 4;
                    var f = w[k];
                    r += input[i] * f;
                    g += input[i + 1] * f;
                    b += input[i + 2] * f;
                    a += input[i + 3] * f;
                }

                var o = (y * width + x) * 4;
                mid[o] = r; mid[o + 1] = g; mid[o + 2] = b; mid[o + 3] = a;
            }
        });

        var stride = width * 4;
        var result = new float[stride * height];
        Parallel.For(0, height, y =>
        {
            var (start, w) = fy[y];
            var dst = result.AsSpan(y * stride, stride);
            for (var k = 0; k < w.Length; k++)
            {
                var src = mid.AsSpan((start + k) * stride, stride);
                var f = w[k];
                for (var i = 0; i < stride; i++)
                    dst[i] += src[i] * f;
            }
        });

        if (sharpen > 0)
            result = Sharpen(result, width, height, sharpen);

        var output = new byte[result.Length];
        for (var i = 0; i < result.Length; i += 4)
        {
            var a = Math.Clamp(result[i + 3], 0, 255);
            output[i + 3] = (byte)MathF.Round(a);
            for (var c = 0; c < 3; c++)
                output[i + c] = (byte)Math.Min(output[i + 3], MathF.Round(Math.Clamp(result[i + c], 0, 255)));
        }

        var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul));
        Marshal.Copy(output, 0, bitmap.GetPixels(), output.Length);
        return bitmap;
    }

    private static float[] Sharpen(float[] p, int w, int h, float amount)
    {
        var o = (float[])p.Clone();
        for (var y = 1; y < h - 1; y++)
        {
            for (var x = 1; x < w - 1; x++)
            {
                var i = (y * w + x) * 4;
                if (p[i + 3] < 250)
                    continue;
                for (var c = 0; c < 3; c++)
                {
                    var j = i + c;
                    var blur = (p[j - 4] + p[j + 4] + p[j - w * 4] + p[j + w * 4]) / 4;
                    o[j] = p[j] + (p[j] - blur) * amount;
                }
            }
        }

        return o;
    }

    private static (int Start, float[] W)[] Weights(int from, int to)
    {
        var scale = (double)from / to;
        var support = Math.Max(1, scale);
        var radius = 3 * support;
        var all = new (int, float[])[to];
        for (var i = 0; i < to; i++)
        {
            var centre = (i + 0.5) * scale;
            var lo = Math.Max(0, (int)Math.Floor(centre - radius));
            var hi = Math.Min(from, (int)Math.Ceiling(centre + radius));
            var w = new float[hi - lo];
            float sum = 0;
            for (var k = 0; k < w.Length; k++)
            {
                var t = Math.Abs((lo + k + 0.5 - centre) / support);
                w[k] = t < 1e-6 ? 1 : t >= 3 ? 0 : (float)(3 * Math.Sin(Math.PI * t) * Math.Sin(Math.PI * t / 3) / (Math.PI * Math.PI * t * t));
                sum += w[k];
            }

            for (var k = 0; k < w.Length; k++)
                w[k] /= sum;
            all[i] = (lo, w);
        }

        return all;
    }
}
