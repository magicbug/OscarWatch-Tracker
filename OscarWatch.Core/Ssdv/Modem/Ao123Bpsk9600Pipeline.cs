using OscarWatch.Core.Ssdv.Fec;
using OscarWatch.Core.Ssdv.Framing;
using OscarWatch.Core.Terminal.Modem;

namespace OscarWatch.Core.Ssdv.Modem;

/// <summary>
/// Built-in 9600 bps complex baseband BPSK demodulator + dual-phase soft-decision <c>K=7, r=1/2</c>
/// Viterbi + CCSDS concatenated deframer for AO-123 (ASRTU-1), BY70-4, and CCSDS SSDV downlinks.
/// Signal chain: decimation LPF (when &gt;= 96 kHz) → complex AGC → RRC (<c>α = 0.35</c>) matched filter →
/// carrier-independent complex Gardner TED with cubic interpolation → 2nd-order Costas carrier loop →
/// dual-alignment <see cref="ViterbiK7Decoder"/> → <see cref="CcsdsSsdvDeframer"/>.
/// </summary>
public sealed class Ao123Bpsk9600Pipeline : ISsdvAudioPipeline
{
    public const int SymbolRate = 9600;
    public const double RrcAlpha = 0.35;
    public const int RrcSymbolSpan = 8;

    private const float AgcAttack = 0.05f;
    private const float AgcDecay = 0.002f;
    private const double MaxCarrierOffsetHz = 2500.0;

    // 2nd-order Costas loop constants (damping = 0.707, Bn*T = 0.025).
    private readonly float _costasAlpha;
    private readonly float _costasBeta;
    private readonly float _maxFreqRad;

    // 2nd-order Gardner timing loop constants (damping = 0.707, Bn*T = 0.015).
    private readonly double _timingAlpha;
    private readonly double _timingBeta;

    // Decimation / rate state.
    private int _inputSampleRate;
    private int _decimFactor = 1;
    private int _workRate = 48000;
    private int _decimCount;
    private bool _useDecimFir;
    private float[] _decimTaps = [1f];
    private float[] _decimDelayRe = [0f];
    private float[] _decimDelayIm = [0f];
    private int _decimPos;

    // Complex AGC + RRC matched filter state.
    private float _agcMag = 0.5f;
    private float[] _rrcTaps = [];
    private float[] _rrcDelayRe = [];
    private float[] _rrcDelayIm = [];
    private int _rrcPos;

    // Gardner timing recovery + 4-tap cubic interpolator history.
    private double _nominalSps = 5.0;
    private double _omega = 5.0;
    private double _mu;
    private readonly float[] _histRe = new float[4];
    private readonly float[] _histIm = new float[4];
    private float _prevSymRe;
    private float _prevSymIm;
    private float _midSymRe;
    private float _midSymIm;
    private bool _haveMid;

    // Pre-RRC coarse Doppler rotator (keeps signal centered inside the RRC passband).
    private double _coarsePhase;
    private double _coarseFreqRadPerSample;

    // Costas carrier recovery loop + squared-symbol FLL acquisition aid state.
    private double _carrierPhase;
    private double _carrierFreqRad;
    private float _prevSqRe = 1f;
    private float _prevSqIm;
    private float _fllAvgRe = 1f;
    private float _fllAvgIm;

    // Dual-phase Viterbi + CCSDS deframers (resolves 2-way symbol-pair alignment).
    private readonly ViterbiK7Decoder _viterbiEven = new(invertG2: true);
    private readonly ViterbiK7Decoder _viterbiOdd = new(invertG2: true);
    private readonly CcsdsSsdvDeframer _ccsdsEven = new();
    private readonly CcsdsSsdvDeframer _ccsdsOdd = new();
    private readonly CcsdsSsdvDeframer _ccsdsUncoded = new();
    private float _prevSoftSym;
    private bool _havePrevSoftSym;
    private long _symbolIndex;

    // Deduplication across dual-phase and uncoded branches.
    private readonly Queue<ulong> _recentHashes = new(64);
    private readonly HashSet<ulong> _recentHashSet = new();
    private int _lockHoldSymbols;
    private float _lockEma;

    public Ao123Bpsk9600Pipeline()
    {
        const double zeta = 0.70710678;

        const double costasBnT = 0.025;
        var thetaC = costasBnT / (zeta + 1.0 / (4.0 * zeta));
        var denomC = 1.0 + 2.0 * zeta * thetaC + thetaC * thetaC;
        _costasAlpha = (float)(4.0 * zeta * thetaC / denomC);
        _costasBeta = (float)(4.0 * thetaC * thetaC / denomC);
        _maxFreqRad = (float)(2.0 * Math.PI * MaxCarrierOffsetHz / SymbolRate);

        const double timingBnT = 0.015;
        var thetaT = timingBnT / (zeta + 1.0 / (4.0 * zeta));
        var denomT = 1.0 + 2.0 * zeta * thetaT + thetaT * thetaT;
        _timingAlpha = 4.0 * zeta * thetaT / denomT;
        _timingBeta = 4.0 * thetaT * thetaT / denomT;

        ConfigureRate(48000);
    }

    public SsdvProfileId Profile => SsdvProfileId.Ao123Bpsk9600;
    public bool RequiresComplexIq => true;
    public bool IsLocked => _lockHoldSymbols > 0 || _lockEma > 0.35f;
    public double CarrierOffsetHz =>
        (_coarseFreqRadPerSample * _workRate + _carrierFreqRad * SymbolRate) / (2.0 * Math.PI);

    public int ValidCcsdsFramesCount =>
        _ccsdsEven.ValidCcsdsFramesCount + _ccsdsOdd.ValidCcsdsFramesCount + _ccsdsUncoded.ValidCcsdsFramesCount;

    public void Reset()
    {
        _decimCount = 0;
        Array.Clear(_decimDelayRe);
        Array.Clear(_decimDelayIm);
        _decimPos = 0;

        _agcMag = 0.5f;
        Array.Clear(_rrcDelayRe);
        Array.Clear(_rrcDelayIm);
        _rrcPos = 0;

        _omega = _nominalSps;
        _mu = 0;
        Array.Clear(_histRe);
        Array.Clear(_histIm);
        _prevSymRe = _prevSymIm = 0f;
        _midSymRe = _midSymIm = 0f;
        _haveMid = false;

        _coarsePhase = 0;
        _coarseFreqRadPerSample = 0;
        _carrierPhase = 0;
        _carrierFreqRad = 0;
        _prevSqRe = 1f;
        _prevSqIm = 0f;
        _fllAvgRe = 1f;
        _fllAvgIm = 0f;

        _viterbiEven.Reset();
        _viterbiOdd.Reset();
        _ccsdsEven.Reset();
        _ccsdsOdd.Reset();
        _ccsdsUncoded.Reset();
        _prevSoftSym = 0f;
        _havePrevSoftSym = false;
        _symbolIndex = 0;

        _recentHashes.Clear();
        _recentHashSet.Clear();
        _lockHoldSymbols = 0;
        _lockEma = 0f;
    }

    /// <summary>
    /// Mono audio fallback: mixes real USB audio centered at 12 kHz (or <c>sampleRate / 4</c>)
    /// to complex baseband for 9k6 BPSK recordings delivered as mono real audio.
    /// </summary>
    public void ProcessMono(
        ReadOnlySpan<float> samples,
        int sampleRate,
        Action<SsdvPacket> onPacket,
        Action<SsdvRawJpegFrame>? onRawJpeg = null)
    {
        if (samples.Length == 0 || sampleRate < 24000)
            return;

        // Analytic down-conversion centered at fs/4 (12 kHz for 48 kHz audio): cos/sin is exact {1,0,-1,0}.
        var iq = new float[samples.Length * 2];
        for (var i = 0; i < samples.Length; i++)
        {
            var s = samples[i] * 2f;
            switch (i & 3)
            {
                case 0:
                    iq[2 * i] = s;
                    iq[2 * i + 1] = 0f;
                    break;
                case 1:
                    iq[2 * i] = 0f;
                    iq[2 * i + 1] = -s;
                    break;
                case 2:
                    iq[2 * i] = -s;
                    iq[2 * i + 1] = 0f;
                    break;
                default:
                    iq[2 * i] = 0f;
                    iq[2 * i + 1] = s;
                    break;
            }
        }

        ProcessComplexIq(iq, sampleRate, onPacket, onRawJpeg);
    }

    public void ProcessComplexIq(
        ReadOnlySpan<float> interleavedIq,
        int sampleRate,
        Action<SsdvPacket> onPacket,
        Action<SsdvRawJpegFrame>? onRawJpeg = null)
    {
        var complexCount = interleavedIq.Length / 2;
        if (complexCount == 0 || sampleRate < 24000)
            return;

        if (sampleRate != _inputSampleRate)
            ConfigureRate(sampleRate);

        var decimTaps = _decimTaps;
        var decimLen = decimTaps.Length;

        for (var i = 0; i < complexCount; i++)
        {
            float re, im;
            if (_useDecimFir)
            {
                _decimDelayRe[_decimPos] = interleavedIq[2 * i];
                _decimDelayIm[_decimPos] = interleavedIq[2 * i + 1];
                if (++_decimPos >= decimLen)
                    _decimPos = 0;

                if (++_decimCount < _decimFactor)
                    continue;
                _decimCount = 0;

                re = 0f;
                im = 0f;
                var dIdx = _decimPos;
                for (var k = 0; k < decimLen; k++)
                {
                    if (--dIdx < 0)
                        dIdx = decimLen - 1;
                    var w = decimTaps[k];
                    re += _decimDelayRe[dIdx] * w;
                    im += _decimDelayIm[dIdx] * w;
                }
            }
            else
            {
                re = interleavedIq[2 * i];
                im = interleavedIq[2 * i + 1];
            }

            ProcessWorkComplexSample(re, im, onPacket);
        }
    }

    /// <summary>
    /// Synthesizes RRC-shaped (<c>α = 0.35</c>) complex baseband 9600 bps BPSK I/Q samples with
    /// optional carrier frequency/phase offset and additive white Gaussian noise (for unit tests).
    /// </summary>
    public static float[] ModulateComplexBpsk(
        ReadOnlySpan<float> symbols,
        int sampleRate = 48000,
        double carrierOffsetHz = 0.0,
        double initialPhaseRad = 0.0,
        double noiseSigma = 0.0,
        int seed = 42)
    {
        var sps = sampleRate / (double)SymbolRate;
        var rrc = DesignRrcTaps(sampleRate, RrcAlpha, RrcSymbolSpan);
        var half = rrc.Length / 2;
        var totalSamples = (int)Math.Ceiling((symbols.Length - 1) * sps + rrc.Length);
        var bb = new float[totalSamples];

        for (var s = 0; s < symbols.Length; s++)
        {
            var center = s * sps + half;
            var cFloor = (int)Math.Floor(center);
            var frac = (float)(center - cFloor);
            var val = symbols[s];
            for (var t = 0; t < rrc.Length; t++)
            {
                var idx = cFloor - half + t;
                var c = val * rrc[t];
                if (idx >= 0 && idx < totalSamples)
                    bb[idx] += c * (1f - frac);
                if (idx + 1 >= 0 && idx + 1 < totalSamples)
                    bb[idx + 1] += c * frac;
            }
        }

        // Normalize baseband peak to ~0.75.
        var peak = 0f;
        for (var i = 0; i < totalSamples; i++)
            peak = Math.Max(peak, Math.Abs(bb[i]));
        var scale = peak > 1e-6f ? 0.75f / peak : 1f;

        var iq = new float[totalSamples * 2];
        var rng = noiseSigma > 0 ? new Random(seed) : null;
        var phase = initialPhaseRad;
        var phaseStep = 2.0 * Math.PI * carrierOffsetHz / sampleRate;

        for (var i = 0; i < totalSamples; i++)
        {
            var a = bb[i] * scale;
            var re = a * Math.Cos(phase);
            var im = a * Math.Sin(phase);
            if (rng is not null)
            {
                re += NextGaussian(rng) * noiseSigma;
                im += NextGaussian(rng) * noiseSigma;
            }

            iq[2 * i] = (float)re;
            iq[2 * i + 1] = (float)im;

            phase += phaseStep;
            if (phase >= Math.PI)
                phase -= 2.0 * Math.PI;
            else if (phase < -Math.PI)
                phase += 2.0 * Math.PI;
        }

        return iq;
    }

    private void ProcessWorkComplexSample(float re, float im, Action<SsdvPacket> onPacket)
    {
        // 1) Complex AGC normalizing envelope magnitude toward 1.0, followed by pre-RRC Doppler mixer.
        var mag = MathF.Sqrt(re * re + im * im);
        var kAgc = mag > _agcMag ? AgcAttack : AgcDecay;
        _agcMag += kAgc * (Math.Max(mag, 1e-4f) - _agcMag);
        var invAgc = 1f / Math.Max(_agcMag, 1e-4f);
        re *= invAgc;
        im *= invAgc;

        if (_coarseFreqRadPerSample != 0.0)
        {
            var cCos = (float)Math.Cos(_coarsePhase);
            var cSin = (float)Math.Sin(_coarsePhase);
            var mixRe = re * cCos + im * cSin;
            var mixIm = im * cCos - re * cSin;
            re = mixRe;
            im = mixIm;

            _coarsePhase += _coarseFreqRadPerSample;
            if (_coarsePhase >= Math.PI)
                _coarsePhase -= 2.0 * Math.PI;
            else if (_coarsePhase < -Math.PI)
                _coarsePhase += 2.0 * Math.PI;
        }

        // 2) Complex RRC matched filter.
        var taps = _rrcTaps;
        var tapLen = taps.Length;
        _rrcDelayRe[_rrcPos] = re;
        _rrcDelayIm[_rrcPos] = im;
        if (++_rrcPos >= tapLen)
            _rrcPos = 0;

        float fRe = 0f, fIm = 0f;
        var idx = _rrcPos;
        for (var k = 0; k < tapLen; k++)
        {
            if (--idx < 0)
                idx = tapLen - 1;
            var w = taps[k];
            fRe += _rrcDelayRe[idx] * w;
            fIm += _rrcDelayIm[idx] * w;
        }

        // Shift into 4-sample cubic interpolation history: [0]=oldest .. [3]=newest.
        _histRe[0] = _histRe[1];
        _histRe[1] = _histRe[2];
        _histRe[2] = _histRe[3];
        _histRe[3] = fRe;

        _histIm[0] = _histIm[1];
        _histIm[1] = _histIm[2];
        _histIm[2] = _histIm[3];
        _histIm[3] = fIm;

        // 3) Complex Gardner TED with Catmull-Rom cubic interpolation.
        _mu -= 1.0;

        // Sample midpoint halfway through the symbol interval (carrier-phase independent).
        if (!_haveMid && _mu <= _omega * 0.5)
        {
            var fracMid = (float)Math.Clamp(_mu + 1.0 - _omega * 0.5, 0.0, 1.0);
            _midSymRe = CubicInterpolate(_histRe, fracMid);
            _midSymIm = CubicInterpolate(_histIm, fracMid);
            _haveMid = true;
        }

        if (_mu > 0.0)
            return;

        // Symbol strobe! Interpolate at fractional delay frac in [0, 1).
        var frac = (float)Math.Clamp(_mu + 1.0, 0.0, 1.0);
        var symRe = CubicInterpolate(_histRe, frac);
        var symIm = CubicInterpolate(_histIm, frac);

        // Complex Gardner error (negative feedback): Re{ (sym_{k-1} - sym_k) * conj(mid_k) }.
        // Early strobe => positive error (increase period); late strobe => negative error (decrease period).
        var dRe = _prevSymRe - symRe;
        var dIm = _prevSymIm - symIm;
        var timingErr = (double)(dRe * _midSymRe + dIm * _midSymIm);
        timingErr = Math.Clamp(timingErr, -1.5, 1.5);

        _omega = Math.Clamp(_omega + _timingBeta * timingErr, _nominalSps * 0.97, _nominalSps * 1.03);
        _mu += _omega + _timingAlpha * timingErr;
        _prevSymRe = symRe;
        _prevSymIm = symIm;
        _haveMid = false;

        // 4) Unconditionally stable open-loop squared-symbol FLL acquisition aid + 2nd-order BPSK Costas loop.
        // Normalize symbol magnitude so both Costas loop gain and lock metric are scale-invariant under AWGN.
        var symMagSq = symRe * symRe + symIm * symIm;
        var symInvMag = symMagSq > 1e-6f ? 1f / MathF.Sqrt(symMagSq) : 1f;
        var normRe = symRe * symInvMag;
        var normIm = symIm * symInvMag;

        // Squaring removes ±1 BPSK modulation so norm_k^2 * conj(norm_{k-1}^2) directly measures
        // the exact carrier frequency across ±Rs/4 (±2400 Hz) with zero feedback oscillation.
        var rawSqRe = normRe * normRe - normIm * normIm;
        var rawSqIm = 2f * normRe * normIm;
        var prodRe = rawSqRe * _prevSqRe + rawSqIm * _prevSqIm;
        var prodIm = rawSqIm * _prevSqRe - rawSqRe * _prevSqIm;
        _prevSqRe = rawSqRe;
        _prevSqIm = rawSqIm;
        _fllAvgRe += 0.08f * (prodRe - _fllAvgRe);
        _fllAvgIm += 0.08f * (prodIm - _fllAvgIm);

        if (_lockEma < 0.35f)
        {
            var estFreqRad = 0.5 * Math.Atan2(_fllAvgIm, _fllAvgRe);
            _carrierFreqRad = Math.Clamp(_carrierFreqRad + 0.15 * (estFreqRad - _carrierFreqRad), -_maxFreqRad, _maxFreqRad);
        }

        var cos = (float)Math.Cos(_carrierPhase);
        var sin = (float)Math.Sin(_carrierPhase);
        var rotI = normRe * cos + normIm * sin;
        var rotQ = normIm * cos - normRe * sin;

        var phaseErr = rotI * rotQ;
        _carrierFreqRad = Math.Clamp(_carrierFreqRad + _costasBeta * phaseErr, -_maxFreqRad, _maxFreqRad);
        _carrierPhase += _carrierFreqRad + _costasAlpha * phaseErr;
        if (_carrierPhase >= Math.PI)
            _carrierPhase -= 2.0 * Math.PI;
        else if (_carrierPhase < -Math.PI)
            _carrierPhase += 2.0 * Math.PI;

        // Gently bleed steady-state carrier frequency offset back to the pre-RRC mixer so large
        // Doppler offsets stay centered inside the RRC matched filter with zero ISI.
        var maxCoarsePerSample = 2.0 * Math.PI * MaxCarrierOffsetHz / _workRate;
        var bleed = 0.008 * _carrierFreqRad;
        var nextCoarse = Math.Clamp(_coarseFreqRadPerSample + bleed / _nominalSps, -maxCoarsePerSample, maxCoarsePerSample);
        var appliedBleed = (nextCoarse - _coarseFreqRadPerSample) * _nominalSps;
        _coarseFreqRadPerSample = nextCoarse;
        _carrierFreqRad -= appliedBleed;

        // Scale-invariant lock metric = cos(2 * phaseError) in [-1, +1].
        var lockMetric = rotI * rotI - rotQ * rotQ;
        _lockEma += 0.02f * (lockMetric - _lockEma);
        if (_lockHoldSymbols > 0)
            _lockHoldSymbols--;

        // 5) Feed soft BPSK symbol (unnormalized amplitude preserves soft reliability for Viterbi!).
        var softI = symRe * cos + symIm * sin;
        PushSoftSymbol(softI, onPacket);
    }

    private void PushSoftSymbol(float softSym, Action<SsdvPacket> onPacket)
    {
        var hardBit = softSym >= 0f ? 1 : 0;
        _ccsdsUncoded.PushBit(hardBit, pkt => EmitDeduplicated(pkt, onPacket));

        if (_havePrevSoftSym)
        {
            if ((_symbolIndex & 1) == 1)
            {
                var bit = _viterbiEven.PushSymbolPair(_prevSoftSym, softSym);
                if (bit >= 0)
                    _ccsdsEven.PushBit(bit, pkt => EmitDeduplicated(pkt, onPacket));
            }
            else
            {
                var bit = _viterbiOdd.PushSymbolPair(_prevSoftSym, softSym);
                if (bit >= 0)
                    _ccsdsOdd.PushBit(bit, pkt => EmitDeduplicated(pkt, onPacket));
            }
        }

        _prevSoftSym = softSym;
        _havePrevSoftSym = true;
        _symbolIndex++;
    }

    private void EmitDeduplicated(SsdvPacket packet, Action<SsdvPacket> onPacket)
    {
        _lockHoldSymbols = SymbolRate * 3;
        var hash = ComputePacketHash(packet.RawBytes);
        if (!_recentHashSet.Add(hash))
            return;

        _recentHashes.Enqueue(hash);
        while (_recentHashes.Count > 48)
            _recentHashSet.Remove(_recentHashes.Dequeue());

        onPacket(packet);
    }

    private void ConfigureRate(int sampleRate)
    {
        _inputSampleRate = sampleRate;
        var factor = Math.Max(1, sampleRate / 48000);
        var workRate = Math.Max(1, sampleRate / factor);

        _decimFactor = factor;
        _workRate = workRate;
        _decimCount = 0;
        _useDecimFir = factor > 1;

        if (_useDecimFir)
        {
            var tapCount = Math.Clamp(factor * 16 + 1, 33, 129) | 1;
            var cutoff = Math.Min(12000.0, 0.45 * workRate);
            _decimTaps = HadesFskAudioPipeline.DesignLowPassFir(tapCount, cutoff, sampleRate);
            _decimDelayRe = new float[tapCount];
            _decimDelayIm = new float[tapCount];
            _decimPos = 0;
        }

        _nominalSps = workRate / (double)SymbolRate;
        _omega = _nominalSps;
        _mu = _nominalSps;

        _rrcTaps = DesignRrcTaps(workRate, RrcAlpha, RrcSymbolSpan);
        _rrcDelayRe = new float[_rrcTaps.Length];
        _rrcDelayIm = new float[_rrcTaps.Length];
        _rrcPos = 0;
    }

    private static float[] DesignRrcTaps(int sampleRate, double alpha, int symbolSpan)
    {
        var sps = sampleRate / (double)SymbolRate;
        var length = (int)Math.Ceiling(symbolSpan * sps) | 1;
        var half = length / 2;
        var taps = new float[length];
        var sum = 0.0;

        for (var i = 0; i < length; i++)
        {
            var t = (i - half) / sps;
            double v;
            if (Math.Abs(t) < 1e-8)
            {
                v = 1.0 - alpha + 4.0 * alpha / Math.PI;
            }
            else if (Math.Abs(Math.Abs(4.0 * alpha * t) - 1.0) < 1e-6)
            {
                v = (alpha / Math.Sqrt(2.0)) *
                    ((1.0 + 2.0 / Math.PI) * Math.Sin(Math.PI / (4.0 * alpha))
                     + (1.0 - 2.0 / Math.PI) * Math.Cos(Math.PI / (4.0 * alpha)));
            }
            else
            {
                var num = Math.Sin(Math.PI * t * (1.0 - alpha))
                          + 4.0 * alpha * t * Math.Cos(Math.PI * t * (1.0 + alpha));
                var den = Math.PI * t * (1.0 - 16.0 * alpha * alpha * t * t);
                v = num / den;
            }

            taps[i] = (float)v;
            sum += v;
        }

        if (sum > 0)
        {
            for (var i = 0; i < length; i++)
                taps[i] = (float)(taps[i] / sum);
        }

        return taps;
    }

    private static float CubicInterpolate(float[] h, float mu)
    {
        // Catmull-Rom cubic interpolation between h[1] (mu=0) and h[2] (mu=1).
        var a0 = -0.5f * h[0] + 1.5f * h[1] - 1.5f * h[2] + 0.5f * h[3];
        var a1 = h[0] - 2.5f * h[1] + 2.0f * h[2] - 0.5f * h[3];
        var a2 = -0.5f * h[0] + 0.5f * h[2];
        var a3 = h[1];
        return ((a0 * mu + a1) * mu + a2) * mu + a3;
    }

    private static double NextGaussian(Random rng)
    {
        var u1 = Math.Max(1e-12, 1.0 - rng.NextDouble());
        var u2 = 1.0 - rng.NextDouble();
        return Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2.0 * Math.PI * u2);
    }

    private static ulong ComputePacketHash(byte[] data)
    {
        var h = 14695981039346656037UL;
        foreach (var b in data)
        {
            h ^= b;
            h *= 1099511628211UL;
        }

        return h ^ (ulong)data.Length;
    }
}
