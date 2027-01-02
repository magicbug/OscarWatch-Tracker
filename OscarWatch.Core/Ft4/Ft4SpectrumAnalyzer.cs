using System.Buffers;
using System.Numerics;

namespace OscarWatch.Core.Ft4;

/// <summary>Real FFT magnitude spectrum for the FT4 waterfall (USB audio passband).</summary>
public static class Ft4SpectrumAnalyzer
{
    public const double DefaultMinHz = 200;
    public const double DefaultMaxHz = 3000;

    /// <summary>
    /// Half-width of the WSJT-X-style FT4 filter brackets around the selected tone (Hz).
    /// FT4 uses 4 tones at 20.833 Hz spacing (≈62.5 Hz span); brackets are drawn a little wider (~90 Hz total).
    /// </summary>
    public const double Ft4FilterHalfWidthHz = 45;

    private const int MinFftSize = 64;
    private const int MaxFftSize = 4096;
    private const int MinFftLog2 = 6; // 2^6 = 64
    private const int MaxFftLog2 = 12; // 2^12 = 4096
    private const int StackAllocSortLimit = 512;

    /// <summary>Most half-overlapping FFTs averaged into one row when more audio than one FFT is supplied.</summary>
    public const int MaxAveragedSegments = 4;

    /// <summary>Frequency segments whose floors make up the Flatten baseline.</summary>
    public const int FlattenSegments = 10;

    /// <summary>
    /// Low percentile per Flatten segment. Kept low so one or two FT4 signals inside a
    /// segment do not lift its floor and dim themselves.
    /// </summary>
    public const float FlattenPercentile = 0.10f;

    private static readonly FftPlan?[] Plans = new FftPlan?[MaxFftLog2 - MinFftLog2 + 1];

    /// <summary>
    /// Compute power spectrum bins (in dB) for <paramref name="minHz"/>..<paramref name="maxHz"/>
    /// from mono PCM at <paramref name="sampleRate"/>. Returns false if too few samples.
    /// When more than one FFT of audio is supplied, up to <see cref="MaxAveragedSegments"/>
    /// half-overlapping FFTs from the newest audio are averaged, which steadies the noise
    /// so weak traces stand out.
    /// </summary>
    public static bool TryComputePassband(
        ReadOnlySpan<float> samples,
        int sampleRate,
        Span<float> outputBins,
        double minHz = DefaultMinHz,
        double maxHz = DefaultMaxHz)
    {
        if (sampleRate < 8000 || outputBins.Length == 0 || samples.Length < MinFftSize)
            return false;

        var fftSize = HighestPowerOfTwoNotExceeding(Math.Min(samples.Length, MaxFftSize));
        if (fftSize < MinFftSize)
            return false;

        var maxBin = fftSize >> 1;
        var powerRent = ArrayPool<float>.Shared.Rent(maxBin + 1);
        try
        {
            var power = powerRent.AsSpan(0, maxBin + 1);
            ComputeAveragedRealPower(samples, fftSize, power);

            var binHz = (double)sampleRate / fftSize;
            var denom = Math.Max(1, outputBins.Length - 1);
            for (var c = 0; c < outputBins.Length; c++)
            {
                var hz = minHz + (maxHz - minHz) * c / denom;
                var bin = hz / binHz;
                var i0 = (int)Math.Floor(bin);
                var i1 = i0 + 1;
                if (i0 < 1)
                    i0 = 1;
                if (i1 > maxBin)
                    i1 = maxBin;
                if (i0 > maxBin)
                {
                    outputBins[c] = 0;
                    continue;
                }

                var mag0 = PowerDb(power[i0]);
                var mag1 = i1 == i0 ? mag0 : PowerDb(power[i1]);
                var frac = bin - Math.Floor(bin);
                outputBins[c] = (float)(mag0 * (1 - frac) + mag1 * frac);
            }

            return true;
        }
        finally
        {
            ArrayPool<float>.Shared.Return(powerRent);
        }
    }

    /// <summary>
    /// Accumulate linear power spectrum bins for <paramref name="minHz"/>..<paramref name="maxHz"/>
    /// into <paramref name="accumulatedPower"/> without converting through dB and back.
    /// </summary>
    public static bool TryAccumulatePassbandPower(
        ReadOnlySpan<float> samples,
        int sampleRate,
        Span<double> accumulatedPower,
        double minHz = DefaultMinHz,
        double maxHz = DefaultMaxHz)
    {
        if (sampleRate < 8000 || accumulatedPower.Length == 0 || samples.Length < MinFftSize)
            return false;

        var fftSize = HighestPowerOfTwoNotExceeding(Math.Min(samples.Length, MaxFftSize));
        if (fftSize < MinFftSize)
            return false;

        var maxBin = fftSize >> 1;
        var powerRent = ArrayPool<float>.Shared.Rent(maxBin + 1);
        try
        {
            var power = powerRent.AsSpan(0, maxBin + 1);
            ComputeAveragedRealPower(samples, fftSize, power);

            var binHz = (double)sampleRate / fftSize;
            var denom = Math.Max(1, accumulatedPower.Length - 1);
            for (var c = 0; c < accumulatedPower.Length; c++)
            {
                var hz = minHz + (maxHz - minHz) * c / denom;
                var bin = hz / binHz;
                var i0 = (int)Math.Floor(bin);
                var i1 = i0 + 1;
                if (i0 < 1)
                    i0 = 1;
                if (i1 > maxBin)
                    i1 = maxBin;
                if (i0 > maxBin)
                    continue;

                var p0 = Math.Max((double)power[i0], 1e-20);
                var p1 = i1 == i0 ? p0 : Math.Max((double)power[i1], 1e-20);
                var frac = bin - Math.Floor(bin);
                // Match TryComputePassband's dB-linear interpolation in linear power (geometric blend)
                // when adjacent bins span a sharp tone, or simple linear blend when close.
                accumulatedPower[c] += p0 * (1.0 - frac) + p1 * frac;
            }

            return true;
        }
        finally
        {
            ArrayPool<float>.Shared.Return(powerRent);
        }
    }

    /// <summary>
    /// Estimate the noise floor as a low percentile of the magnitude bins (not the minimum,
    /// which is too optimistic and blows out the waterfall colour map).
    /// </summary>
    public static float EstimateNoiseFloorDb(ReadOnlySpan<float> bins, float percentile = 0.20f)
    {
        if (bins.Length == 0)
            return -100f;

        if (bins.Length <= StackAllocSortLimit)
        {
            Span<float> copy = stackalloc float[bins.Length];
            bins.CopyTo(copy);
            copy.Sort();
            var idx = (int)Math.Clamp(percentile * (copy.Length - 1), 0, copy.Length - 1);
            return copy[idx];
        }

        var rented = ArrayPool<float>.Shared.Rent(bins.Length);
        try
        {
            var copy = rented.AsSpan(0, bins.Length);
            bins.CopyTo(copy);
            copy.Sort();
            var idx = (int)Math.Clamp(percentile * (copy.Length - 1), 0, copy.Length - 1);
            return copy[idx];
        }
        finally
        {
            ArrayPool<float>.Shared.Return(rented);
        }
    }

    /// <summary>Share of the gap to the latest row's floor that the waterfall floor moves each row.</summary>
    public const double NoiseFloorFollowRate = 0.35;

    /// <summary>
    /// Move the waterfall noise floor towards the floor measured on the newest row.
    /// It has to settle within a few rows: radio AGC drops the whole passband when a strong
    /// signal arrives, and a slow floor then paints the weaker signals black for whole slots.
    /// </summary>
    public static double FollowNoiseFloor(double currentDb, double rowFloorDb) =>
        currentDb + (rowFloorDb - currentDb) * NoiseFloorFollowRate;

    /// <summary>Floor of each of <paramref name="floors"/>.Length equal frequency segments of <paramref name="bins"/>.</summary>
    public static void MeasureSegmentFloorsDb(
        ReadOnlySpan<float> bins,
        Span<double> floors,
        float percentile = FlattenPercentile)
    {
        var count = floors.Length;
        for (var k = 0; k < count; k++)
        {
            var from = k * bins.Length / count;
            var to = Math.Max(from + 1, (k + 1) * bins.Length / count);
            floors[k] = EstimateNoiseFloorDb(bins[from..Math.Min(to, bins.Length)], percentile);
        }
    }

    /// <summary>
    /// Flatten baseline per column: straight lines between segment centres, level beyond
    /// the outer centres. Removes the slope of the radio's SSB filter, as WSJT-X Flatten does.
    /// </summary>
    public static void InterpolateBaselineDb(ReadOnlySpan<double> floors, Span<float> baseline)
    {
        if (floors.Length == 0 || baseline.Length == 0)
            return;

        var width = (double)baseline.Length / floors.Length;
        for (var x = 0; x < baseline.Length; x++)
        {
            var pos = (x + 0.5) / width - 0.5;
            var k0 = (int)Math.Floor(pos);
            if (k0 < 0)
            {
                baseline[x] = (float)floors[0];
                continue;
            }

            if (k0 >= floors.Length - 1)
            {
                baseline[x] = (float)floors[^1];
                continue;
            }

            var frac = pos - k0;
            baseline[x] = (float)(floors[k0] * (1 - frac) + floors[k0 + 1] * frac);
        }
    }

    public static double PixelToHz(double x, double width, double minHz, double maxHz)
    {
        if (width <= 1)
            return minHz;
        var t = Math.Clamp(x / width, 0, 1);
        return minHz + t * (maxHz - minHz);
    }

    public static double HzToPixel(double hz, double width, double minHz, double maxHz)
    {
        if (width <= 1 || maxHz <= minHz)
            return 0;
        var t = (hz - minHz) / (maxHz - minHz);
        return Math.Clamp(t, 0, 1) * width;
    }

    /// <summary>
    /// Centre to use when drawing an FT4 filter bracket so both legs stay inside the plot.
    /// A centre outside the passband used to pin both legs on the same border pixel, which
    /// the control then clipped, so the bracket vanished off the waterfall.
    /// </summary>
    public static double VisibleBracketCentreHz(
        double centreHz,
        double halfWidthHz,
        double minHz,
        double maxHz)
    {
        if (!double.IsFinite(minHz) || !double.IsFinite(maxHz) || maxHz <= minHz)
            return 1500;

        var mid = (minHz + maxHz) / 2.0;
        if (!double.IsFinite(centreHz))
            return mid;

        var half = double.IsFinite(halfWidthHz) ? Math.Max(0, halfWidthHz) : 0;
        var lo = minHz + half;
        var hi = maxHz - half;
        if (hi <= lo)
            return mid;

        return Math.Clamp(centreHz, lo, hi);
    }

    private static float PowerDb(float p) =>
        p < 1e-20f ? -100f : 10f * MathF.Log10(p);

    private static int HighestPowerOfTwoNotExceeding(int n) =>
        1 << BitOperations.Log2((uint)n);

    private static FftPlan GetPlan(int fftSize)
    {
        var slot = BitOperations.Log2((uint)fftSize) - MinFftLog2;
        var plan = Volatile.Read(ref Plans[slot]);
        if (plan is not null)
            return plan;

        plan = new FftPlan(fftSize);
        Volatile.Write(ref Plans[slot], plan);
        return plan;
    }

    private static void ComputeAveragedRealPower(ReadOnlySpan<float> samples, int fftSize, Span<float> power)
    {
        power.Clear();
        var plan = GetPlan(fftSize);
        var half = fftSize >> 1;
        var halfM = half >> 1;
        var hop = half;
        var segments = Math.Min(MaxAveragedSegments, 1 + (samples.Length - fftSize) / hop);
        // Normalise by FFT length so display dB is roughly independent of window size.
        var scale = (float)(1.0 / ((double)fftSize * fftSize * segments));

        var reRent = ArrayPool<float>.Shared.Rent(half);
        var imRent = ArrayPool<float>.Shared.Rent(half);
        try
        {
            var re = reRent.AsSpan(0, half);
            var im = imRent.AsSpan(0, half);
            var window = plan.Window;
            var bitRev = plan.BitRev;
            var unpackCos = plan.UnpackCos;
            var unpackSin = plan.UnpackSin;

            for (var s = 0; s < segments; s++)
            {
                var start = samples.Length - fftSize - s * hop;
                var seg = samples.Slice(start, fftSize);

                // Pack N real windowed samples into N/2 complex samples directly in bit-reversed order.
                for (var n = 0; n < half; n++)
                {
                    var rev = bitRev[n];
                    var idx = n << 1;
                    re[rev] = seg[idx] * window[idx];
                    im[rev] = seg[idx + 1] * window[idx + 1];
                }

                FftComplexInPlace(re, im, plan);

                // Unpack N/2-point complex DFT Z into N/2+1 real-DFT bins X[0..half].
                var dc = re[0] + im[0];
                var nyq = re[0] - im[0];
                power[0] += dc * dc * scale;
                power[half] += nyq * nyq * scale;

                for (var k = 1; k < halfM; k++)
                {
                    var mk = half - k;
                    var aRe = re[k];
                    var aIm = im[k];
                    var bRe = re[mk];
                    var bIm = im[mk];

                    var eRe = 0.5f * (aRe + bRe);
                    var eIm = 0.5f * (aIm - bIm);
                    var oRe = 0.5f * (aIm + bIm);
                    var oIm = 0.5f * (bRe - aRe);

                    var c = unpackCos[k];
                    var sn = unpackSin[k];
                    var tRe = oRe * c - oIm * sn;
                    var tIm = oRe * sn + oIm * c;

                    var xkRe = eRe + tRe;
                    var xkIm = eIm + tIm;
                    power[k] += (xkRe * xkRe + xkIm * xkIm) * scale;

                    var xmkRe = eRe - tRe;
                    var xmkIm = tIm - eIm;
                    power[mk] += (xmkRe * xmkRe + xmkIm * xmkIm) * scale;
                }

                // Midpoint bin k = N/4 (halfM): X[halfM] = Z[halfM].re - j * Z[halfM].im
                var midRe = re[halfM];
                var midIm = im[halfM];
                power[halfM] += (midRe * midRe + midIm * midIm) * scale;
            }
        }
        finally
        {
            ArrayPool<float>.Shared.Return(reRent);
            ArrayPool<float>.Shared.Return(imRent);
        }
    }

    private static void FftComplexInPlace(Span<float> re, Span<float> im, FftPlan plan)
    {
        var n = plan.HalfSize;
        var stageCos = plan.StageCos;
        var stageSin = plan.StageSin;
        var twiddleOffset = 0;

        for (var len = 2; len <= n; len <<= 1)
        {
            var half = len >> 1;
            for (var i = 0; i < n; i += len)
            {
                for (var k = 0; k < half; k++)
                {
                    var wRe = stageCos[twiddleOffset + k];
                    var wIm = stageSin[twiddleOffset + k];
                    var idx1 = i + k;
                    var idx2 = idx1 + half;
                    var uRe = re[idx1];
                    var uIm = im[idx1];
                    var vRe = re[idx2] * wRe - im[idx2] * wIm;
                    var vIm = re[idx2] * wIm + im[idx2] * wRe;
                    re[idx1] = uRe + vRe;
                    im[idx1] = uIm + vIm;
                    re[idx2] = uRe - vRe;
                    im[idx2] = uIm - vIm;
                }
            }

            twiddleOffset += half;
        }
    }

    private sealed class FftPlan
    {
        public readonly int HalfSize;
        public readonly float[] Window;
        public readonly int[] BitRev;
        public readonly float[] StageCos;
        public readonly float[] StageSin;
        public readonly float[] UnpackCos;
        public readonly float[] UnpackSin;

        public FftPlan(int fftSize)
        {
            HalfSize = fftSize >> 1;
            Window = new float[fftSize];
            for (var i = 0; i < fftSize; i++)
                Window[i] = (float)(0.5 - 0.5 * Math.Cos(2.0 * Math.PI * i / (fftSize - 1)));

            BitRev = new int[HalfSize];
            var bits = BitOperations.Log2((uint)HalfSize);
            for (var i = 0; i < HalfSize; i++)
            {
                var x = i;
                var rev = 0;
                for (var b = 0; b < bits; b++)
                {
                    rev = (rev << 1) | (x & 1);
                    x >>= 1;
                }

                BitRev[i] = rev;
            }

            // Total twiddle entries across all radix-2 stages of HalfSize = 1 + 2 + ... + HalfSize/2 = HalfSize - 1.
            StageCos = new float[HalfSize - 1];
            StageSin = new float[HalfSize - 1];
            var offset = 0;
            for (var len = 2; len <= HalfSize; len <<= 1)
            {
                var half = len >> 1;
                var step = -2.0 * Math.PI / len;
                for (var k = 0; k < half; k++)
                {
                    var ang = step * k;
                    StageCos[offset + k] = (float)Math.Cos(ang);
                    StageSin[offset + k] = (float)Math.Sin(ang);
                }

                offset += half;
            }

            var unpackLen = HalfSize >> 1;
            UnpackCos = new float[unpackLen];
            UnpackSin = new float[unpackLen];
            for (var k = 0; k < unpackLen; k++)
            {
                var ang = -2.0 * Math.PI * k / fftSize;
                UnpackCos[k] = (float)Math.Cos(ang);
                UnpackSin[k] = (float)Math.Sin(ang);
            }
        }
    }
}
