namespace OscarWatch.Core.Sstv;

/// <summary>
/// Post-processing Non-Local Means (NLM) denoiser for saved SSTV pictures.
/// Uses 2D integral images (summed-area tables) and offset symmetry so runtime is
/// independent of patch size (3×3, 5×5, 7×7), with max-neighbour self-weighting to
/// remove isolated FM clicks and adaptive noise-floor gating so clean pictures are not
/// visibly softened at the default strength.
/// </summary>
public static class SstvPictureDenoiser
{
    /// <summary>
    /// Returns a denoised copy of <paramref name="source"/> without modifying the original.
    /// Pixels inside <paramref name="protectionMask"/> are copied verbatim and excluded from
    /// neighbour sampling so noise-only bands never bleed into valid picture rows.
    /// </summary>
    public static SstvImage Denoise(
        SstvImage source,
        SstvDenoiseOptions options,
        SstvProtectionMask? protectionMask = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(options);

        var strength = options.ClampedStrength();
        var width = source.Width;
        var height = source.Height;
        if (!options.Enabled || strength <= 0 || width < 3 || height < 3)
            return source.Clone();

        var mask = protectionMask ?? SstvProtectionMask.Empty(height);
        var patchRadius = options.ClampedPatchRadius();
        var searchRadius = options.ClampedSearchRadius();

        // Map 0–100 operator strength to NLM filter parameter h (0–255 RGB scale).
        // Default strength 28 → h = 21.0: effective on weak FM speckle while preserving edges.
        var h = 0.75 * strength;
        var invH2 = 1.0 / (h * h);

        var n = width * height;
        var accR = new float[n];
        var accG = new float[n];
        var accB = new float[n];
        var accW = new float[n];
        var maxW = new float[n];

        var satW = width + 1;
        var sat = new double[(height + 1) * satW];
        var src = source.Rgb;
        var protectedRows = mask.ProtectedRows;
        var leftMargin = mask.LeftMarginPx;
        var rightLimit = width - mask.RightMarginPx;

        // Build half-plane of symmetric offset pairs (dy > 0, or dy == 0 && dx > 0).
        var offsets = new List<(int Dx, int Dy)>(2 * searchRadius * (searchRadius + 1));
        for (var dy = 0; dy <= searchRadius; dy++)
        {
            var dxStart = dy == 0 ? 1 : -searchRadius;
            for (var dx = dxStart; dx <= searchRadius; dx++)
                offsets.Add((dx, dy));
        }

        var parallelOptions = new ParallelOptions { CancellationToken = cancellationToken };

        foreach (var (dx, dy) in offsets)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // 1. Horizontal prefix sums of squared per-pixel RGB differences for (dx, dy).
            Parallel.For(0, height, parallelOptions, y =>
            {
                var qy = Math.Clamp(y + dy, 0, height - 1);
                var rowP = y * width * 3;
                var rowQ = qy * width * 3;
                var satRow = (y + 1) * satW;
                sat[satRow] = 0;
                double rowSum = 0;
                for (var x = 0; x < width; x++)
                {
                    var qx = Math.Clamp(x + dx, 0, width - 1);
                    var oP = rowP + x * 3;
                    var oQ = rowQ + qx * 3;
                    var dr = src[oP] - src[oQ];
                    var dg = src[oP + 1] - src[oQ + 1];
                    var db = src[oP + 2] - src[oQ + 2];
                    rowSum += dr * dr + dg * dg + db * db;
                    sat[satRow + x + 1] = rowSum;
                }
            });

            // 2. Vertical prefix sum in-place to complete the 2D summed-area table.
            for (var y = 1; y <= height; y++)
            {
                var prevRow = (y - 1) * satW;
                var currRow = y * satW;
                for (var x = 1; x <= width; x++)
                    sat[currRow + x] += sat[prevRow + x];
            }

            // 3. Pass A: accumulate (x, y) ← (x + dx, y + dy). Each row y writes only to its own slice.
            Parallel.For(0, height, parallelOptions, y =>
            {
                if (protectedRows[y])
                    return;
                var qy = y + dy;
                if ((uint)qy >= (uint)height || protectedRows[qy])
                    return;

                var y0 = Math.Max(0, y - patchRadius);
                var y1 = Math.Min(height - 1, y + patchRadius);
                var satY0 = y0 * satW;
                var satY1 = (y1 + 1) * satW;
                var rowPix = y * width;
                var qRowRgb = qy * width * 3;
                var yCount = y1 - y0 + 1;

                for (var x = leftMargin; x < rightLimit; x++)
                {
                    var qx = x + dx;
                    if (qx < leftMargin || qx >= rightLimit)
                        continue;

                    var x0 = Math.Max(0, x - patchRadius);
                    var x1 = Math.Min(width - 1, x + patchRadius);
                    var sum = sat[satY1 + x1 + 1] - sat[satY0 + x1 + 1] - sat[satY1 + x0] + sat[satY0 + x0];
                    var d2 = sum / (3.0 * yCount * (x1 - x0 + 1));
                    var w = (float)Math.Exp(-d2 * invH2);

                    var idx = rowPix + x;
                    var oQ = qRowRgb + qx * 3;
                    accR[idx] += w * src[oQ];
                    accG[idx] += w * src[oQ + 1];
                    accB[idx] += w * src[oQ + 2];
                    accW[idx] += w;
                    if (w > maxW[idx])
                        maxW[idx] = w;
                }
            });

            // 4. Pass B (symmetric): accumulate (x, y) ← (x - dx, y - dy) reusing the same integral image.
            Parallel.For(0, height, parallelOptions, y =>
            {
                if (protectedRows[y])
                    return;
                var qy = y - dy;
                if ((uint)qy >= (uint)height || protectedRows[qy])
                    return;

                var y0 = Math.Max(0, qy - patchRadius);
                var y1 = Math.Min(height - 1, qy + patchRadius);
                var satY0 = y0 * satW;
                var satY1 = (y1 + 1) * satW;
                var rowPix = y * width;
                var qRowRgb = qy * width * 3;
                var yCount = y1 - y0 + 1;

                for (var x = leftMargin; x < rightLimit; x++)
                {
                    var qx = x - dx;
                    if (qx < leftMargin || qx >= rightLimit)
                        continue;

                    var x0 = Math.Max(0, qx - patchRadius);
                    var x1 = Math.Min(width - 1, qx + patchRadius);
                    var sum = sat[satY1 + x1 + 1] - sat[satY0 + x1 + 1] - sat[satY1 + x0] + sat[satY0 + x0];
                    var d2 = sum / (3.0 * yCount * (x1 - x0 + 1));
                    var w = (float)Math.Exp(-d2 * invH2);

                    var idx = rowPix + x;
                    var oQ = qRowRgb + qx * 3;
                    accR[idx] += w * src[oQ];
                    accG[idx] += w * src[oQ + 1];
                    accB[idx] += w * src[oQ + 2];
                    accW[idx] += w;
                    if (w > maxW[idx])
                        maxW[idx] = w;
                }
            });
        }

        // Optional adaptive noise-floor gating so clean pictures stay sharp at default strength.
        float[]? rowBlend = null;
        if (options.PreserveCleanAreas)
            rowBlend = ComputeCleanAreaBlend(source, strength);

        var result = new SstvImage(width, height);
        var dst = result.Rgb;
        var stride = width * 3;

        Parallel.For(0, height, parallelOptions, y =>
        {
            var rowRgb = y * stride;
            if (protectedRows[y])
            {
                Buffer.BlockCopy(src, rowRgb, dst, rowRgb, stride);
                return;
            }

            var blend = rowBlend is not null ? rowBlend[y] : 1f;
            if (blend <= 0f)
            {
                Buffer.BlockCopy(src, rowRgb, dst, rowRgb, stride);
                return;
            }

            var rowPix = y * width;
            for (var x = 0; x < width; x++)
            {
                var o = rowRgb + x * 3;
                if (x < leftMargin || x >= rightLimit)
                {
                    dst[o] = src[o];
                    dst[o + 1] = src[o + 1];
                    dst[o + 2] = src[o + 2];
                    continue;
                }

                var idx = rowPix + x;
                // Self-weight equals the strongest neighbour (Buades et al.) so lone FM clicks are removed.
                var selfW = maxW[idx] > 1e-6f ? maxW[idx] : 1f;
                var totalW = accW[idx] + selfW;
                var nr = (accR[idx] + selfW * src[o]) / totalW;
                var ng = (accG[idx] + selfW * src[o + 1]) / totalW;
                var nb = (accB[idx] + selfW * src[o + 2]) / totalW;

                if (blend >= 1f)
                {
                    dst[o] = ClampByte(nr);
                    dst[o + 1] = ClampByte(ng);
                    dst[o + 2] = ClampByte(nb);
                }
                else
                {
                    var keep = 1f - blend;
                    dst[o] = ClampByte(keep * src[o] + blend * nr);
                    dst[o + 1] = ClampByte(keep * src[o + 1] + blend * ng);
                    dst[o + 2] = ClampByte(keep * src[o + 2] + blend * nb);
                }
            }
        });

        return result;
    }

    /// <summary>
    /// Computes a per-row blend factor (0..1) using <see cref="SstvPictureSmoother.RowWeights"/>.
    /// At or below strength 35 (which includes the default 28), clean rows receive 0 blend so
    /// clean pictures are not visibly softened. Above 35, the operator can gradually override
    /// the clean-area floor if desired.
    /// </summary>
    private static float[] ComputeCleanAreaBlend(SstvImage source, double strength)
    {
        var width = source.Width;
        var height = source.Height;
        var stride = width * 3;
        var med = new byte[source.Rgb.Length];
        Median3x3(source.Rgb, med, height, width);

        var weights = SstvPictureSmoother.RowWeights(source.Rgb, med, height, stride);
        var floor = strength <= 35.0 ? 0f : (float)Math.Clamp((strength - 35.0) / 65.0, 0.0, 1.0);
        if (floor > 0f)
        {
            for (var y = 0; y < height; y++)
                weights[y] = Math.Max(weights[y], floor);
        }

        return weights;
    }

    private static void Median3x3(ReadOnlySpan<byte> src, Span<byte> dst, int rows, int width)
    {
        var stride = width * 3;
        Span<byte> window = stackalloc byte[9];
        for (var y = 0; y < rows; y++)
        {
            var up = Math.Max(0, y - 1) * stride;
            var mid = y * stride;
            var down = Math.Min(rows - 1, y + 1) * stride;
            for (var x = 0; x < width; x++)
            {
                var l = Math.Max(0, x - 1) * 3;
                var c = x * 3;
                var r = Math.Min(width - 1, x + 1) * 3;
                for (var ch = 0; ch < 3; ch++)
                {
                    window[0] = src[up + l + ch];
                    window[1] = src[up + c + ch];
                    window[2] = src[up + r + ch];
                    window[3] = src[mid + l + ch];
                    window[4] = src[mid + c + ch];
                    window[5] = src[mid + r + ch];
                    window[6] = src[down + l + ch];
                    window[7] = src[down + c + ch];
                    window[8] = src[down + r + ch];
                    window.Sort();
                    dst[mid + c + ch] = window[4];
                }
            }
        }
    }

    private static byte ClampByte(float v) => (byte)Math.Clamp((int)MathF.Round(v), 0, 255);
}
