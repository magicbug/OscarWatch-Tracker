namespace OscarWatch.Core.Sstv;

/// <summary>
/// Detects noise-only horizontal bands (such as AOS/LOS FM snow or unreceived black rows)
/// and combines them with the operator's manual top/bottom/sync-edge margins so post-processing
/// filters leave those areas untouched.
/// </summary>
public static class SstvNoiseBandDetector
{
    private const int RegionalRadius = 3;
    private const int MinNoiseRunRows = 4;

    /// <summary>Build the full protection mask combining auto-detected bands and manual bounds.</summary>
    public static SstvProtectionMask BuildMask(
        SstvImage image,
        SstvBandProtectionOptions options,
        IReadOnlyList<SstvLineQuality>? lineQuality = null)
    {
        ArgumentNullException.ThrowIfNull(image);
        ArgumentNullException.ThrowIfNull(options);

        var height = image.Height;
        var width = image.Width;
        if (!options.Enabled || height <= 0 || width <= 0)
            return SstvProtectionMask.Empty(height);

        var protectedRows = new bool[height];
        var autoDetectedCount = 0;
        var autoTop = 0;
        var autoBottom = 0;

        if (options.AutoDetect)
        {
            var autoRows = DetectNoiseRows(image, options.AutoSensitivity, lineQuality);
            for (var y = 0; y < height; y++)
            {
                if (autoRows[y])
                {
                    protectedRows[y] = true;
                    autoDetectedCount++;
                }
            }

            while (autoTop < height && autoRows[autoTop])
                autoTop++;
            while (autoBottom < height - autoTop && autoRows[height - 1 - autoBottom])
                autoBottom++;
        }

        var manualTop = Math.Clamp(options.TopBandRows, 0, height);
        for (var y = 0; y < manualTop; y++)
            protectedRows[y] = true;

        var manualBottom = Math.Clamp(options.BottomBandRows, 0, height);
        for (var y = height - manualBottom; y < height; y++)
            protectedRows[y] = true;

        var leftMargin = Math.Clamp(options.LeftSyncMarginPx, 0, Math.Max(0, width - 1));
        var rightMargin = Math.Clamp(options.RightMarginPx, 0, Math.Max(0, width - 1 - leftMargin));

        return new SstvProtectionMask(
            protectedRows,
            leftMargin,
            rightMargin,
            autoTop,
            autoBottom,
            autoDetectedCount);
    }

    /// <summary>
    /// Classifies each row as noise-only / unreceived using along-row impulse residuals,
    /// solid-black missing-line detection, and optional decoder <paramref name="lineQuality"/>.
    /// </summary>
    internal static bool[] DetectNoiseRows(
        SstvImage image,
        double sensitivity,
        IReadOnlyList<SstvLineQuality>? lineQuality)
    {
        var height = image.Height;
        var width = image.Width;
        var result = new bool[height];
        if (height < 4 || width < 4)
            return result;

        var sens = double.IsFinite(sensitivity) ? Math.Clamp(sensitivity, 0, 100) : SstvBandProtectionOptions.DefaultAutoSensitivity;
        // At default sensitivity 50: threshold = 31.0 (pure FM snow sits around 35–65; weak-FM picture rows sit below ~20).
        var snowThreshold = 46.0 - 0.30 * sens;

        var stride = width * 3;
        var rgb = image.Rgb;
        var along = new double[height];
        var isBlack = new bool[height];
        Span<byte> w3 = stackalloc byte[3];

        for (var y = 0; y < height; y++)
        {
            var rowStart = y * stride;
            long alongSum = 0;
            byte maxVal = 0;
            for (var x = 0; x < width; x++)
            {
                var l = Math.Max(0, x - 1) * 3;
                var c = x * 3;
                var r = Math.Min(width - 1, x + 1) * 3;
                for (var ch = 0; ch < 3; ch++)
                {
                    var v = rgb[rowStart + c + ch];
                    if (v > maxVal)
                        maxVal = v;
                    w3[0] = rgb[rowStart + l + ch];
                    w3[1] = v;
                    w3[2] = rgb[rowStart + r + ch];
                    w3.Sort();
                    alongSum += Math.Abs(v - w3[1]);
                }
            }

            along[y] = (double)alongSum / stride;
            isBlack[y] = maxVal <= 4;
        }

        // Regional median over +/- RegionalRadius rows so one sharp detail row is never misclassified.
        var scratch = new double[2 * RegionalRadius + 1];
        var raw = new bool[height];
        var rowsPerLine = lineQuality is { Count: > 0 } ? Math.Max(1, height / lineQuality.Count) : 1;

        for (var y = 0; y < height; y++)
        {
            if (isBlack[y])
            {
                raw[y] = true;
                continue;
            }

            if (lineQuality is { Count: > 0 })
            {
                var lineIndex = y / rowsPerLine;
                if (lineIndex < lineQuality.Count && lineQuality[lineIndex] == SstvLineQuality.Missing)
                {
                    raw[y] = true;
                    continue;
                }
            }

            var from = Math.Max(0, y - RegionalRadius);
            var to = Math.Min(height - 1, y + RegionalRadius);
            var n = to - from + 1;
            Array.Copy(along, from, scratch, 0, n);
            Array.Sort(scratch, 0, n);
            var regional = n % 2 == 1 ? scratch[n / 2] : 0.5 * (scratch[n / 2 - 1] + scratch[n / 2]);
            raw[y] = regional >= snowThreshold;
        }

        // Keep only contiguous runs of at least MinNoiseRunRows so isolated lines inside a picture stay untouched.
        var runStart = -1;
        for (var y = 0; y <= height; y++)
        {
            var flag = y < height && raw[y];
            if (flag && runStart < 0)
            {
                runStart = y;
            }
            else if (!flag && runStart >= 0)
            {
                if (y - runStart >= MinNoiseRunRows)
                {
                    for (var k = runStart; k < y; k++)
                        result[k] = true;
                }
                runStart = -1;
            }
        }

        return result;
    }
}
