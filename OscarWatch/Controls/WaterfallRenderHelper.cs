using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace OscarWatch.Controls;

/// <summary>
/// Shared color lookup tables and circular ring-buffer slice math for scrolling waterfall bitmaps.
/// Eliminates per-pixel <see cref="Math.Pow"/> calls and per-row full-bitmap <see cref="Buffer.MemoryCopy"/> shifts.
/// </summary>
internal static class WaterfallRenderHelper
{
    public const int LutSize = 256;

    /// <summary>BGRA LUT for FT4 / Terminal waterfalls (dark → blue → cyan → yellow → white).</summary>
    public static readonly uint[] Ft4BgraLut = BuildLut(
        lowBlueBase: 20,
        midGreenScale: 160,
        midBlueBase: 120,
        highRedScale: 200,
        highGreenBase: 160,
        highGreenScale: 60,
        highBlueScale: 180,
        topRedBase: 200,
        topRedScale: 55);

    /// <summary>BGRA LUT for CW and SSTV waterfalls.</summary>
    public static readonly uint[] CwSstvBgraLut = BuildLut(
        lowBlueBase: 30,
        midGreenScale: 170,
        midBlueBase: 130,
        highRedScale: 210,
        highGreenBase: 170,
        highGreenScale: 50,
        highBlueScale: 210,
        topRedBase: 210,
        topRedScale: 45);

    /// <summary>Advances a newest-at-top circular ring cursor by one row.</summary>
    public static void AdvanceRingHead(ref int headRow, ref int filledRows, int historyRows)
    {
        if (filledRows == 0)
        {
            headRow = 0;
            filledRows = 1;
            return;
        }

        headRow = (headRow - 1 + historyRows) % historyRows;
        if (filledRows < historyRows)
            filledRows++;
    }

    /// <summary>Maps a logical age (0 = newest) to its physical row index in the ring buffer.</summary>
    public static int PhysicalRow(int headRow, int age, int historyRows) =>
        (headRow + age) % historyRows;

    /// <summary>
    /// Computes the 1 or 2 (source, destination) image slices needed to draw a circular ring-buffer
    /// waterfall newest-at-top into <paramref name="dest"/> with a pixel-aligned seam.
    /// </summary>
    public static (Rect TopSrc, Rect TopDest, Rect? BottomSrc, Rect? BottomDest) ComputeRingSlices(
        int columns,
        int historyRows,
        int headRow,
        int filledRows,
        Rect dest)
    {
        var count = Math.Clamp(filledRows, 0, historyRows);
        if (count == 0)
            return (default, default, null, null);

        var totalFilledHeight = dest.Height * count / historyRows;
        var firstCount = Math.Min(count, historyRows - headRow);
        var secondCount = count - firstCount;

        if (secondCount == 0)
        {
            return (
                new Rect(0, headRow, columns, firstCount),
                new Rect(dest.X, dest.Y, dest.Width, totalFilledHeight),
                null,
                null);
        }

        var rawTopHeight = dest.Height * firstCount / historyRows;
        var splitY = Math.Clamp(Math.Round(dest.Y + rawTopHeight), dest.Y, dest.Y + totalFilledHeight);
        var topHeight = splitY - dest.Y;
        var bottomHeight = dest.Y + totalFilledHeight - splitY;

        return (
            new Rect(0, headRow, columns, firstCount),
            new Rect(dest.X, dest.Y, dest.Width, topHeight),
            new Rect(0, 0, columns, secondCount),
            new Rect(dest.X, splitY, dest.Width, bottomHeight));
    }

    public static void DrawRingBitmap(
        DrawingContext context,
        WriteableBitmap bitmap,
        int columns,
        int historyRows,
        int headRow,
        int filledRows,
        Rect dest)
    {
        if (filledRows <= 0)
            return;

        var (topSrc, topDest, bottomSrc, bottomDest) = ComputeRingSlices(
            columns, historyRows, headRow, filledRows, dest);

        if (topDest.Height > 0)
            context.DrawImage(bitmap, topSrc, topDest);

        if (bottomSrc is { } bSrc && bottomDest is { } bDest && bDest.Height > 0)
            context.DrawImage(bitmap, bSrc, bDest);
    }

    public static int LevelToLutIndex(double normalizedLevel)
    {
        if (double.IsNaN(normalizedLevel) || normalizedLevel <= 0)
            return 0;
        if (normalizedLevel >= 1)
            return LutSize - 1;
        return (int)(normalizedLevel * (LutSize - 1) + 0.5);
    }

    public static void WriteRow(Span<byte> rowBytes, int columns, uint[] lut, ReadOnlySpan<float> bins, double noiseFloor, double invRangeDb)
    {
        if (BitConverter.IsLittleEndian)
        {
            var pixels = MemoryMarshal.Cast<byte, uint>(rowBytes);
            for (var x = 0; x < columns; x++)
                pixels[x] = lut[LevelToLutIndex((bins[x] - noiseFloor) * invRangeDb)];
        }
        else
        {
            for (var x = 0; x < columns; x++)
            {
                var bgra = lut[LevelToLutIndex((bins[x] - noiseFloor) * invRangeDb)];
                var o = x * 4;
                rowBytes[o] = (byte)bgra;
                rowBytes[o + 1] = (byte)(bgra >> 8);
                rowBytes[o + 2] = (byte)(bgra >> 16);
                rowBytes[o + 3] = (byte)(bgra >> 24);
            }
        }
    }

    public static void WriteRowWithBaseline(
        Span<byte> rowBytes,
        int columns,
        uint[] lut,
        ReadOnlySpan<float> bins,
        ReadOnlySpan<float> baseline,
        double invRangeDb)
    {
        if (BitConverter.IsLittleEndian)
        {
            var pixels = MemoryMarshal.Cast<byte, uint>(rowBytes);
            for (var x = 0; x < columns; x++)
                pixels[x] = lut[LevelToLutIndex((bins[x] - baseline[x]) * invRangeDb)];
        }
        else
        {
            for (var x = 0; x < columns; x++)
            {
                var bgra = lut[LevelToLutIndex((bins[x] - baseline[x]) * invRangeDb)];
                var o = x * 4;
                rowBytes[o] = (byte)bgra;
                rowBytes[o + 1] = (byte)(bgra >> 8);
                rowBytes[o + 2] = (byte)(bgra >> 16);
                rowBytes[o + 3] = (byte)(bgra >> 24);
            }
        }
    }

    private static uint[] BuildLut(
        double lowBlueBase,
        double midGreenScale,
        double midBlueBase,
        double highRedScale,
        double highGreenBase,
        double highGreenScale,
        double highBlueScale,
        double topRedBase,
        double topRedScale)
    {
        var lut = new uint[LutSize];
        for (var i = 0; i < LutSize; i++)
        {
            var t = Math.Pow(i / (double)(LutSize - 1), 1.15);
            byte r, g, b;
            if (t < 0.25)
            {
                var u = t / 0.25;
                r = 0;
                g = 0;
                b = (byte)(lowBlueBase + 100 * u);
            }
            else if (t < 0.5)
            {
                var u = (t - 0.25) / 0.25;
                r = 0;
                g = (byte)(midGreenScale * u);
                b = (byte)(midBlueBase + 80 * u);
            }
            else if (t < 0.75)
            {
                var u = (t - 0.5) / 0.25;
                r = (byte)(highRedScale * u);
                g = (byte)(highGreenBase + highGreenScale * u);
                b = (byte)(highBlueScale * (1 - u));
            }
            else
            {
                var u = (t - 0.75) / 0.25;
                r = (byte)(topRedBase + topRedScale * u);
                g = (byte)(220 + 35 * u);
                b = (byte)(40 + 215 * u);
            }

            lut[i] = (uint)(b | (g << 8) | (r << 16) | (255 << 24));
        }

        return lut;
    }
}
