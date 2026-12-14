using System.Runtime.InteropServices;
using OscarWatch.Core.Terminal.Modem;

namespace OscarWatch.Core.Ssdv.Modem;

/// <summary>
/// Shared 9600-baud FM/discriminator front end for both mono audio and complex I/Q baseband.
/// Normalizes any input rate &gt;= 24 kHz to 48 kHz baseband ready for <see cref="NrzBasebandDemod9600"/>
/// and <see cref="G3ruhReceiver"/>.
/// </summary>
internal sealed class FmIqFrontEnd9600
{
    public const int WorkSampleRate = G3ruhDemodulator.PreferredSampleRate; // 48000
    private const double ChannelCutoffHz = 16000.0;
    private const float ReferenceDeviationHz = 4800f;

    private PolyphaseResampler? _monoResampler;
    private int _monoInputRate;
    private readonly List<float> _resampled = new(4096);

    private int _iqSampleRate;
    private int _iqDecimFactor = 1;
    private int _iqDecimRate = WorkSampleRate;
    private int _iqDecimCount;
    private bool _iqUseChannelFir;
    private float[] _iqFirTaps = [1f];
    private float[] _iqDelayRe = [0f];
    private float[] _iqDelayIm = [0f];
    private int _iqDelayPos;
    private float _iqPrevRe = 1f;
    private float _iqPrevIm;
    private float _iqMeanHz;
    private bool _iqMeanPrimed;
    private readonly List<float> _iqDiscrimBuffer = new(4096);

    public double CarrierOffsetHz => _iqMeanHz;

    public void Reset()
    {
        _monoResampler?.Reset();
        _iqDecimCount = 0;
        Array.Clear(_iqDelayRe);
        Array.Clear(_iqDelayIm);
        _iqDelayPos = 0;
        _iqPrevRe = 1f;
        _iqPrevIm = 0f;
        _iqMeanHz = 0f;
        _iqMeanPrimed = false;
    }

    public void ProcessMonoTo48k(
        ReadOnlySpan<float> samples,
        int sampleRate,
        Action<ReadOnlySpan<float>> on48kBlock)
    {
        if (samples.Length == 0 || sampleRate < 24000)
            return;

        if (sampleRate == WorkSampleRate)
        {
            on48kBlock(samples);
            return;
        }

        EnsureMonoResampler(sampleRate);
        _resampled.Clear();
        _monoResampler!.Process(samples, _resampled);
        if (_resampled.Count > 0)
            on48kBlock(CollectionsMarshal.AsSpan(_resampled));
    }

    public void ProcessComplexIqTo48k(
        ReadOnlySpan<float> interleavedIq,
        int sampleRate,
        Action<ReadOnlySpan<float>> on48kBlock)
    {
        var complexCount = interleavedIq.Length / 2;
        if (complexCount == 0 || sampleRate < 24000)
            return;

        EnsureIqRate(sampleRate);
        var scaleHz = (float)(_iqDecimRate / (2.0 * Math.PI));
        var taps = _iqFirTaps;
        var tapLen = taps.Length;
        var delayRe = _iqDelayRe;
        var delayIm = _iqDelayIm;
        // ~12 Hz corner tracks carrier/Doppler offset quickly without distorting 9600-baud symbols.
        var meanAlpha = (float)(2.0 * Math.PI * 12.0 / _iqDecimRate);

        _iqDiscrimBuffer.Clear();
        for (var i = 0; i < complexCount; i++)
        {
            float re, im;
            if (_iqUseChannelFir)
            {
                delayRe[_iqDelayPos] = interleavedIq[2 * i];
                delayIm[_iqDelayPos] = interleavedIq[2 * i + 1];
                if (++_iqDelayPos >= tapLen)
                    _iqDelayPos = 0;

                if (++_iqDecimCount < _iqDecimFactor)
                    continue;
                _iqDecimCount = 0;

                re = 0f;
                im = 0f;
                var idx = _iqDelayPos;
                for (var k = 0; k < tapLen; k++)
                {
                    if (--idx < 0)
                        idx = tapLen - 1;
                    var w = taps[k];
                    re += delayRe[idx] * w;
                    im += delayIm[idx] * w;
                }
            }
            else
            {
                re = interleavedIq[2 * i];
                im = interleavedIq[2 * i + 1];
            }

            var dot = re * _iqPrevRe + im * _iqPrevIm;
            var cross = im * _iqPrevRe - re * _iqPrevIm;
            _iqPrevRe = re;
            _iqPrevIm = im;

            var instHz = MathF.Atan2(cross, dot) * scaleHz;
            if (!_iqMeanPrimed)
            {
                _iqMeanHz = instHz;
                _iqMeanPrimed = true;
            }
            else
            {
                _iqMeanHz += meanAlpha * (instHz - _iqMeanHz);
            }

            // Target ~0.5 peak amplitude matching discriminator audio expected by G3ruhDemodulator.
            var normalized = Math.Clamp((instHz - _iqMeanHz) / (ReferenceDeviationHz * 2.0f), -1.5f, 1.5f);
            _iqDiscrimBuffer.Add(normalized);
        }

        if (_iqDiscrimBuffer.Count > 0)
            ProcessMonoTo48k(CollectionsMarshal.AsSpan(_iqDiscrimBuffer), _iqDecimRate, on48kBlock);
    }

    /// <summary>Synthesizes complex I/Q FM samples from normalized 9600-baud baseband (for unit tests).</summary>
    public static float[] ModulateComplexFm(
        ReadOnlySpan<float> baseband,
        int sampleRate = WorkSampleRate,
        double deviationHz = 4800.0,
        double carrierOffsetHz = 0.0)
    {
        var iq = new float[baseband.Length * 2];
        var phase = 0.0;
        var twoPi = 2.0 * Math.PI;

        for (var i = 0; i < baseband.Length; i++)
        {
            var freq = carrierOffsetHz + baseband[i] * deviationHz;
            phase += twoPi * freq / sampleRate;
            if (phase >= twoPi)
                phase -= twoPi;
            else if (phase < -twoPi)
                phase += twoPi;

            iq[2 * i] = (float)(0.75 * Math.Cos(phase));
            iq[2 * i + 1] = (float)(0.75 * Math.Sin(phase));
        }

        return iq;
    }

    private void EnsureMonoResampler(int sampleRate)
    {
        if (sampleRate == _monoInputRate && _monoResampler is not null)
            return;

        _monoInputRate = sampleRate;
        var cutoff = Math.Min(9600.0, sampleRate * 0.44);
        var transition = Math.Min(4000.0, Math.Max(800.0, sampleRate * 0.12));
        _monoResampler = new PolyphaseResampler(sampleRate, WorkSampleRate, cutoff, transition);
    }

    private void EnsureIqRate(int sampleRate)
    {
        if (sampleRate == _iqSampleRate)
            return;

        _iqSampleRate = sampleRate;
        // Decimate high SDR rates down toward 48 kHz while keeping >= 48 kHz for full 9k6 FM Carson bandwidth.
        var factor = Math.Max(1, sampleRate / WorkSampleRate);
        var decimated = Math.Max(1, sampleRate / factor);

        _iqDecimFactor = factor;
        _iqDecimRate = decimated;
        _iqDecimCount = 0;
        // Only apply a channel decimation FIR when actually decimating (factor > 1) or above 64 kHz;
        // at 48-50 kHz the full Nyquist band (~±24 kHz) is already needed for 9k6 FM Carson sidebands.
        _iqUseChannelFir = factor > 1 || sampleRate > 64000;

        if (_iqUseChannelFir)
        {
            var tapCount = Math.Clamp(factor * 16 + 1, 33, 129) | 1;
            var cutoff = Math.Min(ChannelCutoffHz, 0.45 * decimated);
            _iqFirTaps = HadesFskAudioPipeline.DesignLowPassFir(tapCount, cutoff, sampleRate);
            _iqDelayRe = new float[tapCount];
            _iqDelayIm = new float[tapCount];
            _iqDelayPos = 0;
        }

        _iqPrevRe = 1f;
        _iqPrevIm = 0f;
        _iqMeanHz = 0f;
        _iqMeanPrimed = false;
    }
}

/// <summary>
/// Clean 48 kHz 9600-baud NRZ baseband matched-filter + DC blocker + AGC front end for
/// Geoscan GFSK and raw/HADES GMSK streams (handles sustained alternating 0xAA preambles
/// without false CAT-step triggering).
/// </summary>
internal sealed class NrzBasebandDemod9600
{
    private const float HighPassCornerHz = 12f;
    private const float AgcFastAttack = 0.25f;
    private const float AgcSlowDecay = 0.0005f;

    private readonly float[] _matched;
    private readonly float[] _delay;
    private readonly int _taps;
    private readonly float _dcAlpha;
    private int _delayIndex;
    private float _dc;
    private float _agc = 0.25f;

    public NrzBasebandDemod9600(int sampleRate = FmIqFrontEnd9600.WorkSampleRate)
    {
        _matched = G3ruhModulator.DesignRootRaisedCosineInternal(sampleRate);
        _taps = _matched.Length;
        _delay = new float[_taps * 2];
        _dcAlpha = (float)(2.0 * Math.PI * HighPassCornerHz / sampleRate);
    }

    public float Filtered { get; private set; }

    public void Reset()
    {
        Array.Clear(_delay);
        _delayIndex = 0;
        _dc = 0f;
        _agc = 0.25f;
        Filtered = 0f;
    }

    public float Process(float sample)
    {
        _dc += _dcAlpha * (sample - _dc);
        var centered = sample - _dc;

        _delayIndex = (_delayIndex + _taps - 1) % _taps;
        _delay[_delayIndex] = centered;
        _delay[_delayIndex + _taps] = centered;

        var filtered = 0f;
        for (var i = 0; i < _taps; i++)
            filtered += _matched[i] * _delay[_delayIndex + i];

        var mag = Math.Abs(filtered);
        var k = mag > _agc ? AgcFastAttack : AgcSlowDecay;
        _agc += k * (Math.Max(mag, 1e-5f) - _agc);
        Filtered = filtered / Math.Max(_agc, 1e-4f);
        return Filtered;
    }
}
