using OscarWatch.Core.Ssdv.Framing;
using OscarWatch.Core.Terminal.Modem;

namespace OscarWatch.Core.Ssdv.Modem;

/// <summary>
/// Built-in multi-baud (200 &amp; 800 baud) 2-FSK demodulator + AMSAT-EA HADES SSDV deframer
/// for HADES-SA (SO-127) and the AMSAT-EA pocketqube family. Supports both complex I/Q baseband
/// (e.g. 50 kHz SDR I/Q) and mono audio (FM discriminator baseband or SSB/FM audio tones).
/// </summary>
public sealed class HadesFskAudioPipeline : ISsdvAudioPipeline
{
    private const int TargetDecimatedRate = 10000;
    private const double ChannelCutoffHz = 2400.0;
    private const double MonoSubcarrierCutoffHz = 1500.0;
    private const float ClipHz = 2500f;

    private readonly BaudBranch[] _iqBranches = [new(200), new(800)];
    private readonly BaudBranch[] _monoBasebandBranches = [new(200), new(800)];
    private readonly BaudBranch[] _monoSubcarrierBranches = [new(200), new(800)];

    // Complex I/Q polyphase windowed-sinc channel filter + quadrature FM discriminator state.
    private int _iqSampleRate;
    private int _iqDecimFactor = 1;
    private int _iqDecimRate = TargetDecimatedRate;
    private int _iqDecimCount;
    private float[] _iqFirTaps = [1f];
    private float[] _iqDelayRe = [0f];
    private float[] _iqDelayIm = [0f];
    private int _iqDelayPos;
    private float _iqPrevRe = 1f;
    private float _iqPrevIm;

    // Mono audio subcarrier-to-complex mixer (centered at 1500 Hz) + polyphase LPF/decimator state.
    private int _monoSampleRate;
    private int _monoDecimFactor = 1;
    private int _monoDecimRate = TargetDecimatedRate;
    private int _monoDecimCount;
    private float _monoAccumBaseband;
    private float[] _monoFirTaps = [1f];
    private float[] _monoDelayRe = [0f];
    private float[] _monoDelayIm = [0f];
    private int _monoDelayPos;
    private double _monoMixerPhase;
    private float _monoPrevRe = 1f;
    private float _monoPrevIm;

    private int _lockHoldSamples;
    private double _carrierOffsetHz;

    public SsdvProfileId Profile => SsdvProfileId.HadesFsk;
    public bool RequiresComplexIq => false;
    public bool IsLocked => _lockHoldSamples > 0;
    public double CarrierOffsetHz => _carrierOffsetHz;

    public void Reset()
    {
        _iqDecimCount = 0;
        Array.Clear(_iqDelayRe);
        Array.Clear(_iqDelayIm);
        _iqDelayPos = 0;
        _iqPrevRe = 1f;
        _iqPrevIm = 0f;

        _monoDecimCount = 0;
        _monoAccumBaseband = 0f;
        Array.Clear(_monoDelayRe);
        Array.Clear(_monoDelayIm);
        _monoDelayPos = 0;
        _monoMixerPhase = 0;
        _monoPrevRe = 1f;
        _monoPrevIm = 0f;

        _lockHoldSamples = 0;
        _carrierOffsetHz = 0;

        foreach (var b in _iqBranches) b.Reset(_iqDecimRate);
        foreach (var b in _monoBasebandBranches) b.Reset(_monoDecimRate);
        foreach (var b in _monoSubcarrierBranches) b.Reset(_monoDecimRate);
    }

    public void ProcessComplexIq(
        ReadOnlySpan<float> interleavedIq,
        int sampleRate,
        Action<SsdvPacket> onPacket,
        Action<SsdvRawJpegFrame>? onRawJpeg = null)
    {
        _ = onRawJpeg;
        var complexCount = interleavedIq.Length / 2;
        if (complexCount == 0 || sampleRate <= 0)
            return;

        EnsureIqRate(sampleRate);
        var scaleHz = (float)(_iqDecimRate / (2.0 * Math.PI));
        var taps = _iqFirTaps;
        var tapLen = taps.Length;
        var delayRe = _iqDelayRe;
        var delayIm = _iqDelayIm;

        for (var i = 0; i < complexCount; i++)
        {
            delayRe[_iqDelayPos] = interleavedIq[2 * i];
            delayIm[_iqDelayPos] = interleavedIq[2 * i + 1];
            if (++_iqDelayPos >= tapLen)
                _iqDelayPos = 0;

            if (++_iqDecimCount < _iqDecimFactor)
                continue;
            _iqDecimCount = 0;

            // Polyphase FIR dot product computed only on decimated output samples.
            float re = 0f, im = 0f;
            var idx = _iqDelayPos;
            for (var k = 0; k < tapLen; k++)
            {
                if (--idx < 0)
                    idx = tapLen - 1;
                var w = taps[k];
                re += delayRe[idx] * w;
                im += delayIm[idx] * w;
            }

            var dot = re * _iqPrevRe + im * _iqPrevIm;
            var cross = im * _iqPrevRe - re * _iqPrevIm;
            _iqPrevRe = re;
            _iqPrevIm = im;

            var instHz = Math.Clamp(MathF.Atan2(cross, dot) * scaleHz, -ClipHz, ClipHz);
            if (_lockHoldSamples > 0)
                _lockHoldSamples--;

            // Lower tone = mark = 1 in AMSAT-EA spec, so invert sign (-instHz > 0 => mark).
            var demod = -instHz;
            foreach (var branch in _iqBranches)
            {
                branch.Push(demod, pkt =>
                {
                    _lockHoldSamples = _iqDecimRate * 3;
                    _carrierOffsetHz = -branch.CurrentMeanHz;
                    onPacket(pkt);
                });
            }
        }
    }

    public void ProcessMono(
        ReadOnlySpan<float> samples,
        int sampleRate,
        Action<SsdvPacket> onPacket,
        Action<SsdvRawJpegFrame>? onRawJpeg = null)
    {
        _ = onRawJpeg;
        if (samples.Length == 0 || sampleRate <= 0)
            return;

        EnsureMonoRate(sampleRate);
        var scaleHz = (float)(_monoDecimRate / (2.0 * Math.PI));
        var mixerStep = 2.0 * Math.PI * 1500.0 / sampleRate;
        var taps = _monoFirTaps;
        var tapLen = taps.Length;
        var delayRe = _monoDelayRe;
        var delayIm = _monoDelayIm;

        for (var i = 0; i < samples.Length; i++)
        {
            var s = samples[i];
            _monoAccumBaseband += s;

            // Mix mono SSB/audio FSK tones around 1500 Hz down to complex baseband and push
            // into the persistent Blackman LPF delay line to reject the conjugate image.
            var cos = (float)Math.Cos(_monoMixerPhase);
            var sin = (float)Math.Sin(_monoMixerPhase);
            _monoMixerPhase += mixerStep;
            if (_monoMixerPhase >= 2.0 * Math.PI)
                _monoMixerPhase -= 2.0 * Math.PI;

            delayRe[_monoDelayPos] = s * cos;
            delayIm[_monoDelayPos] = -s * sin;
            if (++_monoDelayPos >= tapLen)
                _monoDelayPos = 0;

            if (++_monoDecimCount < _monoDecimFactor)
                continue;

            var bb = _monoAccumBaseband / _monoDecimFactor;
            _monoAccumBaseband = 0f;
            _monoDecimCount = 0;

            float re = 0f, im = 0f;
            var idx = _monoDelayPos;
            for (var k = 0; k < tapLen; k++)
            {
                if (--idx < 0)
                    idx = tapLen - 1;
                var w = taps[k];
                re += delayRe[idx] * w;
                im += delayIm[idx] * w;
            }

            var dot = re * _monoPrevRe + im * _monoPrevIm;
            var cross = im * _monoPrevRe - re * _monoPrevIm;
            _monoPrevRe = re;
            _monoPrevIm = im;
            var instHz = Math.Clamp(MathF.Atan2(cross, dot) * scaleHz, -ClipHz, ClipHz);

            if (_lockHoldSamples > 0)
                _lockHoldSamples--;

            foreach (var branch in _monoBasebandBranches)
            {
                branch.Push(bb, pkt =>
                {
                    _lockHoldSamples = _monoDecimRate * 3;
                    onPacket(pkt);
                });
            }

            foreach (var branch in _monoSubcarrierBranches)
            {
                branch.Push(-instHz, pkt =>
                {
                    _lockHoldSamples = _monoDecimRate * 3;
                    _carrierOffsetHz = 1500.0 - branch.CurrentMeanHz;
                    onPacket(pkt);
                });
            }
        }
    }

    /// <summary>Generates synthetic complex I/Q 2-FSK samples (lower tone = mark = 1) for unit tests.</summary>
    public static float[] ModulateComplexFsk(
        ReadOnlySpan<byte> wireBytes,
        int sampleRate = 50000,
        int baud = 800,
        double deviationHz = 820.0,
        double carrierOffsetHz = 0.0)
    {
        var totalBits = wireBytes.Length * 8;
        var totalSamples = (int)Math.Ceiling(totalBits * (double)sampleRate / baud);
        var iq = new float[totalSamples * 2];
        var phase = 0.0;

        for (var n = 0; n < totalSamples; n++)
        {
            var bitIdx = (int)((long)n * baud / sampleRate);
            if (bitIdx >= totalBits)
                bitIdx = totalBits - 1;
            var bit = (wireBytes[bitIdx >> 3] >> (7 - (bitIdx & 7))) & 1;
            // Lower tone = mark (1), higher tone = space (0).
            var freq = carrierOffsetHz + (bit != 0 ? -deviationHz : +deviationHz);
            phase += 2.0 * Math.PI * freq / sampleRate;
            if (phase >= 2.0 * Math.PI)
                phase -= 2.0 * Math.PI;
            else if (phase < -2.0 * Math.PI)
                phase += 2.0 * Math.PI;

            iq[2 * n] = (float)(0.7 * Math.Cos(phase));
            iq[2 * n + 1] = (float)(0.7 * Math.Sin(phase));
        }

        return iq;
    }

    /// <summary>Generates synthetic real-audio 2-FSK samples centered at <paramref name="centerHz"/> (lower tone = mark = 1) for unit tests.</summary>
    public static float[] ModulateMonoAudioFsk(
        ReadOnlySpan<byte> wireBytes,
        int sampleRate = 48000,
        int baud = 800,
        double centerHz = 1500.0,
        double deviationHz = 820.0)
    {
        var totalBits = wireBytes.Length * 8;
        var totalSamples = (int)Math.Ceiling(totalBits * (double)sampleRate / baud);
        var audio = new float[totalSamples];
        var phase = 0.0;

        for (var n = 0; n < totalSamples; n++)
        {
            var bitIdx = (int)((long)n * baud / sampleRate);
            if (bitIdx >= totalBits)
                bitIdx = totalBits - 1;
            var bit = (wireBytes[bitIdx >> 3] >> (7 - (bitIdx & 7))) & 1;
            // Lower tone = mark (1), higher tone = space (0).
            var freq = centerHz + (bit != 0 ? -deviationHz : +deviationHz);
            phase += 2.0 * Math.PI * freq / sampleRate;
            if (phase >= 2.0 * Math.PI)
                phase -= 2.0 * Math.PI;
            else if (phase < -2.0 * Math.PI)
                phase += 2.0 * Math.PI;

            audio[n] = (float)(0.7 * Math.Cos(phase));
        }

        return audio;
    }

    private void EnsureIqRate(int sampleRate)
    {
        if (sampleRate == _iqSampleRate)
            return;

        _iqSampleRate = sampleRate;
        var factor = Math.Max(1, (int)Math.Round(sampleRate / (double)TargetDecimatedRate));
        var decimated = Math.Max(1, sampleRate / factor);

        _iqDecimFactor = factor;
        _iqDecimRate = decimated;
        _iqDecimCount = 0;

        var tapCount = Math.Clamp(factor * 16 + 1, 33, 129) | 1;
        var cutoff = Math.Min(ChannelCutoffHz, 0.45 * decimated);
        _iqFirTaps = DesignLowPassFir(tapCount, cutoff, sampleRate);
        _iqDelayRe = new float[tapCount];
        _iqDelayIm = new float[tapCount];
        _iqDelayPos = 0;

        foreach (var b in _iqBranches)
            b.Reset(decimated);
    }

    internal static float[] DesignLowPassFir(int tapCount, double cutoffHz, double sampleRate)
    {
        var taps = new float[tapCount];
        var half = (tapCount - 1) / 2.0;
        var fc = cutoffHz / sampleRate;
        double sum = 0;

        for (var i = 0; i < tapCount; i++)
        {
            var n = i - half;
            var sinc = Math.Abs(n) < 1e-9
                ? 2.0 * fc
                : Math.Sin(2.0 * Math.PI * fc * n) / (Math.PI * n);
            var window = 0.42 - 0.5 * Math.Cos(2.0 * Math.PI * i / (tapCount - 1))
                + 0.08 * Math.Cos(4.0 * Math.PI * i / (tapCount - 1)); // Blackman window (~58 dB stopband)
            var v = sinc * window;
            taps[i] = (float)v;
            sum += v;
        }

        if (sum > 0)
        {
            for (var i = 0; i < tapCount; i++)
                taps[i] = (float)(taps[i] / sum);
        }

        return taps;
    }

    private void EnsureMonoRate(int sampleRate)
    {
        if (sampleRate == _monoSampleRate)
            return;

        _monoSampleRate = sampleRate;
        var factor = Math.Max(1, (int)Math.Round(sampleRate / (double)TargetDecimatedRate));
        var decimated = Math.Max(1, sampleRate / factor);

        _monoDecimFactor = factor;
        _monoDecimRate = decimated;
        _monoDecimCount = 0;
        _monoAccumBaseband = 0f;

        var tapCount = Math.Clamp((int)Math.Ceiling(sampleRate / 180.0) | 1, 65, 513);
        var cutoff = Math.Min(MonoSubcarrierCutoffHz, 0.42 * decimated);
        _monoFirTaps = DesignLowPassFir(tapCount, cutoff, sampleRate);
        _monoDelayRe = new float[tapCount];
        _monoDelayIm = new float[tapCount];
        _monoDelayPos = 0;
        _monoPrevRe = 1f;
        _monoPrevIm = 0f;

        foreach (var b in _monoBasebandBranches)
            b.Reset(decimated);
        foreach (var b in _monoSubcarrierBranches)
            b.Reset(decimated);
    }

    private sealed class BaudBranch
    {
        private readonly int _baud;
        private readonly HadesSsdvDeframer _deframer = new();
        private AfskClockRecovery _clock;
        private float[] _dcRing = [];
        private int _dcIndex;
        private float _dcSum;
        private float[] _smoothRing = [];
        private int _smoothIndex;
        private float _smoothSum;

        public BaudBranch(int baud)
        {
            _baud = baud;
            _clock = new AfskClockRecovery(TargetDecimatedRate, baud);
            Reset(TargetDecimatedRate);
        }

        public double CurrentMeanHz { get; private set; }

        public void Reset(int sampleRate)
        {
            var sps = Math.Max(2.0, sampleRate / (double)_baud);
            var dcLen = Math.Max(8, (int)Math.Round(128.0 * sps));
            var smoothLen = Math.Max(1, (int)Math.Round(sps / 4.0));

            _dcRing = new float[dcLen];
            _dcIndex = 0;
            _dcSum = 0f;
            _smoothRing = new float[smoothLen];
            _smoothIndex = 0;
            _smoothSum = 0f;
            _clock = new AfskClockRecovery(sampleRate, _baud);
            _deframer.Reset();
            CurrentMeanHz = 0;
        }

        public void Push(float sample, Action<SsdvPacket> onPacket)
        {
            _dcSum -= _dcRing[_dcIndex];
            _dcRing[_dcIndex] = sample;
            _dcSum += sample;
            if (++_dcIndex >= _dcRing.Length)
                _dcIndex = 0;

            var mean = _dcSum / _dcRing.Length;
            CurrentMeanHz = mean;
            var centered = sample - mean;

            _smoothSum -= _smoothRing[_smoothIndex];
            _smoothRing[_smoothIndex] = centered;
            _smoothSum += centered;
            if (++_smoothIndex >= _smoothRing.Length)
                _smoothIndex = 0;

            var smoothed = _smoothSum / _smoothRing.Length;
            if (_clock.Push(smoothed, locked: false) >= 0)
            {
                var bit = _clock.LastSampledDemod > 0 ? 1 : 0;
                _deframer.PushBit(bit, onPacket);
            }
        }
    }
}
