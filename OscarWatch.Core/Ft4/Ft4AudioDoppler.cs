using System.Numerics;

namespace OscarWatch.Core.Ft4;

/// <summary>
/// Audio-domain Doppler helpers matching OrbitDeck iOS FT4
/// (<c>HilbertDeDoppler</c> / TX pre-comp in <c>FT4Engine</c>).
/// </summary>
public static class Ft4AudioDoppler
{
    private const int ChunkSize = 1024;
    private const int HilbertHalfOrder = 95; // 191-tap odd Type-III half-band FIR (48 non-zero odd pairs)
    private const double KaiserBeta = 7.5;

    // Positive odd lags k = 1, 3, ..., 95: h[k] = (2 / (pi * k)) * I0(beta * sqrt(1 - (k/M)^2)) / I0(beta).
    // Even lags are exact zero; negative lags satisfy h[-k] = -h[k].
    private static readonly float[] HilbertOddTaps = BuildHilbertOddTaps();

    /// <summary>
    /// Remove (or apply, when <paramref name="slopeHzPerSec"/> is negated) a linear
    /// frequency drift from a real mono buffer. Drift at t=0 is treated as zero so
    /// tones keep their slot-start audio positions. Uses a SIMD half-band Kaiser Hilbert
    /// analytic signal and SSB-mixes with <c>exp(-j π slope t²)</c> without intermediate
    /// LOH allocations.
    /// </summary>
    public static float[] RemoveLinearDrift(float[] samples, double sampleRate, double slopeHzPerSec)
    {
        if (!IsUsableSlope(samples, sampleRate, slopeHzPerSec))
            return samples;

        var n = samples.Length;
        var output = new float[n];
        var alpha = Math.PI * slopeHzPerSec / (sampleRate * sampleRate);
        var turnRe = Math.Cos(2 * alpha);
        var turnIm = Math.Sin(2 * alpha);
        Span<float> imChunk = stackalloc float[ChunkSize];

        for (var start = 0; start < n; start += ChunkSize)
        {
            var len = Math.Min(ChunkSize, n - start);
            var imSlice = imChunk[..len];
            ComputeHilbertChunk(samples, start, imSlice);
            MixChunk(samples.AsSpan(start, len), imSlice, output.AsSpan(start, len), start, alpha, turnRe, turnIm);
        }

        return output;
    }

    private static bool IsUsableSlope(float[] samples, double sampleRate, double slopeHzPerSec) =>
        samples.Length > 64
        && sampleRate >= 1000
        && double.IsFinite(slopeHzPerSec)
        && Math.Abs(slopeHzPerSec) >= 1e-9;

    /// <summary>
    /// Analytic (one-sided) form of a slot, built once so several drift slopes can be
    /// removed from the same capture without repeating the Hilbert transform.
    /// </summary>
    public sealed class AnalyticSignal
    {
        private readonly float[] _source;
        private readonly float[] _im;

        internal AnalyticSignal(float[] source, double sampleRate, float[] im)
        {
            _source = source;
            SampleRate = sampleRate;
            _im = im;
        }

        public double SampleRate { get; }

        /// <summary>Same result as <see cref="Ft4AudioDoppler.RemoveLinearDrift"/> on the source samples.</summary>
        public float[] RemoveLinearDrift(double slopeHzPerSec)
        {
            if (!IsUsableSlope(_source, SampleRate, slopeHzPerSec))
                return _source;

            var n = _source.Length;
            var output = new float[n];
            var alpha = Math.PI * slopeHzPerSec / (SampleRate * SampleRate);
            var turnRe = Math.Cos(2 * alpha);
            var turnIm = Math.Sin(2 * alpha);

            for (var start = 0; start < n; start += ChunkSize)
            {
                var len = Math.Min(ChunkSize, n - start);
                MixChunk(
                    _source.AsSpan(start, len),
                    _im.AsSpan(start, len),
                    output.AsSpan(start, len),
                    start,
                    alpha,
                    turnRe,
                    turnIm);
            }

            return output;
        }
    }

    /// <summary>Analytic signal of <paramref name="samples"/> (real part = source, imag = Hilbert transform).</summary>
    public static AnalyticSignal BuildAnalytic(float[] samples, double sampleRate)
    {
        var n = samples.Length;
        var im = new float[n];
        for (var start = 0; start < n; start += ChunkSize)
        {
            var len = Math.Min(ChunkSize, n - start);
            ComputeHilbertChunk(samples, start, im.AsSpan(start, len));
        }

        return new AnalyticSignal(samples, sampleRate, im);
    }

    /// <summary>
    /// TX audio pre-compensation slope sign for OrbitDeck parity.
    /// USB uplink: RF = dial + audio → cancel with −slope.
    /// LSB / DATA-LSB uplink: RF = dial − audio → flip sign.
    /// </summary>
    public static double TxPrecompSign(string? uplinkMode)
    {
        if (string.IsNullOrWhiteSpace(uplinkMode))
            return -1.0;
        var m = uplinkMode.Trim().ToUpperInvariant();
        if (m is "LSB" or "DATA-LSB" or "DIGL" or "PKTLSB" or "LSB-D")
            return 1.0;
        return -1.0;
    }

    /// <summary>
    /// Apply TX pre-comp to encoded PCM so emitted RF stays fixed while the CAT dial
    /// is held for the slot. <paramref name="uplinkDopplerSlopeHzPerSec"/> is the
    /// ephemeris uplink Doppler-shift slope (Hz/s), same convention as
    /// <see cref="OscarWatch.Core.Radio.DopplerFrequencyCalculator"/> shift.
    /// </summary>
    public static float[] ApplyTxPrecompensation(
        float[] pcm,
        double sampleRate,
        double uplinkDopplerSlopeHzPerSec,
        string? uplinkMode)
    {
        // removeLinearDrift(slope) applies −slope to audio frequency, so passing the
        // negated audio slope applies it.
        return RemoveLinearDrift(pcm, sampleRate, -TxPrecompAudioSlope(uplinkDopplerSlopeHzPerSec, uplinkMode));
    }

    /// <summary>
    /// Audio frequency slope (Hz/s from the slot start) that keeps the emitted RF fixed:
    /// sign · uplink slope. The native encoder applies it directly while synthesising, which
    /// matches <see cref="ApplyTxPrecompensation"/> without the Hilbert pass.
    /// </summary>
    public static double TxPrecompAudioSlope(double uplinkDopplerSlopeHzPerSec, string? uplinkMode) =>
        double.IsFinite(uplinkDopplerSlopeHzPerSec)
            ? TxPrecompSign(uplinkMode) * uplinkDopplerSlopeHzPerSec
            : 0.0;

    // Mix chunk with exp(-jθn), θn = α n². Reseeded at every ChunkSize boundary from the
    // exact angle so recurrence rounding never accumulates across a slot.
    private static void MixChunk(
        ReadOnlySpan<float> re,
        ReadOnlySpan<float> im,
        Span<float> output,
        int startIndex,
        double alpha,
        double turnRe,
        double turnIm)
    {
        var theta = alpha * startIndex * (double)startIndex;
        var zRe = Math.Cos(theta);
        var zIm = Math.Sin(theta);
        var stepAngle = alpha * (2.0 * startIndex + 1);
        var stepRe = Math.Cos(stepAngle);
        var stepIm = Math.Sin(stepAngle);

        for (var i = 0; i < re.Length; i++)
        {
            // Re{ a · e^{-jθ} } = ar·cosθ + ai·sinθ
            output[i] = (float)(re[i] * zRe + im[i] * zIm);

            var nextZRe = zRe * stepRe - zIm * stepIm;
            zIm = zRe * stepIm + zIm * stepRe;
            zRe = nextZRe;
            var nextStepRe = stepRe * turnRe - stepIm * turnIm;
            stepIm = stepRe * turnIm + stepIm * turnRe;
            stepRe = nextStepRe;
        }
    }

    private static void ComputeHilbertChunk(ReadOnlySpan<float> source, int start, Span<float> imDest)
    {
        var n = source.Length;
        var end = start + imDest.Length;
        var taps = HilbertOddTaps;
        var tapCount = taps.Length;
        var maxLag = HilbertHalfOrder;

        var interiorStart = Math.Max(start, maxLag);
        var interiorEnd = Math.Min(end, n - maxLag);

        // Left boundary (zero-padded out-of-range samples)
        for (var i = start; i < interiorStart && i < end; i++)
            imDest[i - start] = ComputeHilbertSampleBoundary(source, i, taps);

        // Interior samples: 100% contiguous SIMD loads across output lanes
        if (interiorStart < interiorEnd)
        {
            var i = interiorStart;
            var width = Vector<float>.Count;
            if (Vector.IsHardwareAccelerated)
            {
                var vecLimit = interiorEnd - width;
                for (; i <= vecLimit; i += width)
                {
                    var acc = Vector<float>.Zero;
                    for (var t = 0; t < tapCount; t++)
                    {
                        var lag = (t << 1) + 1;
                        var left = new Vector<float>(source.Slice(i - lag, width));
                        var right = new Vector<float>(source.Slice(i + lag, width));
                        acc += new Vector<float>(taps[t]) * (left - right);
                    }

                    acc.CopyTo(imDest.Slice(i - start, width));
                }
            }

            for (; i < interiorEnd; i++)
            {
                var acc = 0f;
                for (var t = 0; t < tapCount; t++)
                {
                    var lag = (t << 1) + 1;
                    acc += taps[t] * (source[i - lag] - source[i + lag]);
                }

                imDest[i - start] = acc;
            }
        }

        // Right boundary (zero-padded out-of-range samples)
        var rightStart = Math.Max(start, interiorEnd);
        for (var i = rightStart; i < end; i++)
            imDest[i - start] = ComputeHilbertSampleBoundary(source, i, taps);
    }

    private static float ComputeHilbertSampleBoundary(ReadOnlySpan<float> source, int i, float[] taps)
    {
        var n = source.Length;
        var acc = 0f;
        for (var t = 0; t < taps.Length; t++)
        {
            var lag = (t << 1) + 1;
            var l = i - lag >= 0 ? source[i - lag] : 0f;
            var r = i + lag < n ? source[i + lag] : 0f;
            acc += taps[t] * (l - r);
        }

        return acc;
    }

    private static float[] BuildHilbertOddTaps()
    {
        var count = (HilbertHalfOrder + 1) / 2; // lags 1, 3, ..., 95 -> 48 taps
        var taps = new float[count];
        var denom = BesselI0(KaiserBeta);
        for (var t = 0; t < count; t++)
        {
            var k = (t << 1) + 1;
            var ratio = k / (double)HilbertHalfOrder;
            var arg = KaiserBeta * Math.Sqrt(Math.Max(0.0, 1.0 - ratio * ratio));
            var window = BesselI0(arg) / denom;
            taps[t] = (float)((2.0 / (Math.PI * k)) * window);
        }

        return taps;
    }

    private static double BesselI0(double x)
    {
        var sum = 1.0;
        var term = 1.0;
        var halfX = 0.5 * x;
        var halfX2 = halfX * halfX;
        for (var k = 1; k <= 30; k++)
        {
            term *= halfX2 / (k * (double)k);
            sum += term;
            if (term < sum * 1e-15)
                break;
        }

        return sum;
    }
}
