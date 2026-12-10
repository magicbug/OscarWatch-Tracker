namespace OscarWatch.Core.Terminal.Modem;

/// <summary>
/// Direwolf 1.7 AFSK front end for one mark/space pair. Profile A mixes each tone to baseband and
/// low-passes I and Q with a root-raised-cosine filter about 2.8 symbols wide, which keeps a
/// neighbouring bit from leaking into the one being sliced. Profile B mixes to the pair's centre
/// and reads the phase rate, so a small tuning error is a threshold shift rather than a lost tone.
/// Each offset has its own narrow prefilter (about 190 Hz outside the tones, roughly ten symbols
/// long). A shared wide filter would have to open up for every offset and would let the noise back in.
/// </summary>
public sealed class AfskDirewolfDemod
{
    /// <summary>How far the prefilter opens beyond each tone, as a fraction of the baud rate. Direwolf profile A.</summary>
    private const double PrefilterBaudFraction = 0.155;

    private const double RrcWidthSymbols = 2.80;
    private const double RrcRolloff = 0.20;
    private const double PhasePrefilterBaudFraction = 0.19;
    private const double PhaseRrcWidthSymbols = 2.00;
    private const double PhaseRrcRolloff = 0.40;
    private const float AgcFastAttack = 0.50f;
    private const float AgcSlowDecay = 0.0025f;
    private const int Baud = 1200;

    private readonly StreamingFir _prefilter;
    private readonly StreamingFir _phasePrefilter;
    private readonly StreamingFir _markI;
    private readonly StreamingFir _markQ;
    private readonly StreamingFir _spaceI;
    private readonly StreamingFir _spaceQ;
    private readonly StreamingFir _centreI;
    private readonly StreamingFir _centreQ;
    private readonly ToneAgc _markAgc = new();
    private readonly ToneAgc _spaceAgc = new();
    private float _prevRate1;
    private float _prevRate2;
    private readonly double _markCos;
    private readonly double _markSin;
    private readonly double _spaceCos;
    private readonly double _spaceSin;
    private readonly double _centreCos;
    private readonly double _centreSin;
    private readonly double _phaseScale;
    private double _markRe = 1;
    private double _markIm;
    private double _spaceRe = 1;
    private double _spaceIm;
    private double _centreRe = 1;
    private double _centreIm;
    private int _nco;
    private double _previousPhase;

    public AfskDirewolfDemod(double markHz, double spaceHz)
    {
        MarkHz = markHz;
        SpaceHz = spaceHz;
        var skirt = PrefilterBaudFraction * Baud;
        _prefilter = new StreamingFir(DesignBandPass(
            Taps(10.421769),
            Math.Min(markHz, spaceHz) - skirt,
            Math.Max(markHz, spaceHz) + skirt));

        var phaseSkirt = PhasePrefilterBaudFraction * Baud;
        _phasePrefilter = new StreamingFir(DesignBandPass(
            Taps(8.163),
            Math.Min(markHz, spaceHz) - phaseSkirt,
            Math.Max(markHz, spaceHz) + phaseSkirt));

        var rrc = DesignRrc(RrcWidthSymbols, RrcRolloff);
        _markI = new StreamingFir(rrc);
        _markQ = new StreamingFir(rrc);
        _spaceI = new StreamingFir(rrc);
        _spaceQ = new StreamingFir(rrc);
        var phaseRrc = DesignRrc(PhaseRrcWidthSymbols, PhaseRrcRolloff);
        _centreI = new StreamingFir(phaseRrc);
        _centreQ = new StreamingFir(phaseRrc);

        (_markCos, _markSin) = Step(markHz);
        (_spaceCos, _spaceSin) = Step(spaceHz);
        (_centreCos, _centreSin) = Step(0.5 * (markHz + spaceHz));

        // Radians per sample at half the tone spacing, so mark lands near -1 and space near +1
        // before the sign is flipped to match the rest of the modem (positive means mark).
        _phaseScale = AfskDemodulator.SampleRate / (Math.PI * Math.Abs(markHz - spaceHz));
    }

    public double MarkHz { get; }
    public double SpaceHz { get; }

    public float Mark { get; private set; }
    public float Space { get; private set; }

    /// <summary>Mark minus space after per-tone fast-attack/slow-decay AGC (removes twist and fading).</summary>
    public float RrcAgc { get; private set; }

    /// <summary>Phase-rate FM discriminator output with 3-tap median click suppression.</summary>
    public float PhaseRate { get; private set; }

    public void Reset()
    {
        _prefilter.Reset();
        _phasePrefilter.Reset();
        _markI.Reset();
        _markQ.Reset();
        _spaceI.Reset();
        _spaceQ.Reset();
        _centreI.Reset();
        _centreQ.Reset();
        _markAgc.Reset();
        _spaceAgc.Reset();
        _prevRate1 = 0;
        _prevRate2 = 0;
        _markRe = 1;
        _markIm = 0;
        _spaceRe = 1;
        _spaceIm = 0;
        _centreRe = 1;
        _centreIm = 0;
        _nco = 0;
        _previousPhase = 0;
        Mark = Space = RrcAgc = PhaseRate = 0;
    }

    public void Process(float sample)
    {
        var band = _prefilter.Process(sample);
        Mix(ref _markRe, ref _markIm, _markCos, _markSin, band, _markI, _markQ, out var mark);
        Mix(ref _spaceRe, ref _spaceIm, _spaceCos, _spaceSin, band, _spaceI, _spaceQ, out var space);
        Mark = mark;
        Space = space;
        RrcAgc = _markAgc.Push(mark) - _spaceAgc.Push(space);

        var phaseBand = _phasePrefilter.Process(sample);
        Mix(ref _centreRe, ref _centreIm, _centreCos, _centreSin, phaseBand, _centreI, _centreQ, out var centreI, out var centreQ);
        if ((++_nco & 255) == 0)
        {
            Renorm(ref _markRe, ref _markIm);
            Renorm(ref _spaceRe, ref _spaceIm);
            Renorm(ref _centreRe, ref _centreIm);
        }
        var phase = Math.Atan2(centreQ, centreI);
        var rate = phase - _previousPhase;
        if (rate > Math.PI)
            rate -= 2 * Math.PI;
        else if (rate < -Math.PI)
            rate += 2 * Math.PI;
        _previousPhase = phase;
        var rawRate = (float)(-rate * _phaseScale);
        PhaseRate = Median3(_prevRate2, _prevRate1, rawRate);
        _prevRate2 = _prevRate1;
        _prevRate1 = rawRate;
    }

    private void Mix(
        ref double re,
        ref double im,
        double cos,
        double sin,
        float sample,
        StreamingFir iFilter,
        StreamingFir qFilter,
        out float amplitude)
    {
        Mix(ref re, ref im, cos, sin, sample, iFilter, qFilter, out var i, out var q);
        amplitude = MathF.Sqrt(i * i + q * q);
    }

    private void Mix(
        ref double re,
        ref double im,
        double cos,
        double sin,
        float sample,
        StreamingFir iFilter,
        StreamingFir qFilter,
        out float i,
        out float q)
    {
        var nextRe = re * cos - im * sin;
        im = re * sin + im * cos;
        re = nextRe;
        i = iFilter.Process((float)(sample * re));
        q = qFilter.Process((float)(sample * im));
    }

    private static float Median3(float a, float b, float c) =>
        a > b ? (b > c ? b : (a > c ? c : a)) : (a > c ? a : (b > c ? c : b));

    private static void Renorm(ref double re, ref double im)
    {
        var norm = 1.5 - 0.5 * (re * re + im * im);
        re *= norm;
        im *= norm;
    }

    private static (double Cos, double Sin) Step(double hz)
    {
        var angle = 2 * Math.PI * hz / AfskDemodulator.SampleRate;
        return (Math.Cos(angle), Math.Sin(angle));
    }

    private static int Taps(double symbols) => ((int)(symbols * AfskDemodulator.SampleRate / Baud)) | 1;

    /// <summary>Truncated sinc bandpass (Direwolf profile A/B), zero DC gain, unity gain at the middle of the passband.</summary>
    internal static float[] DesignBandPass(int taps, double lowHz, double highHz)
    {
        var h = new float[taps];
        var centre = (taps - 1) / 2.0;
        var fl = lowHz / AfskDemodulator.SampleRate;
        var fh = highHz / AfskDemodulator.SampleRate;
        var raw = new double[taps];
        var mean = 0.0;
        for (var i = 0; i < taps; i++)
        {
            var x = i - centre;
            double Low(double fc) => Math.Abs(x) < 1e-9 ? 2 * fc : Math.Sin(2 * Math.PI * fc * x) / (Math.PI * x);
            raw[i] = Low(fh) - Low(fl);
            mean += raw[i];
        }

        mean /= taps;
        for (var i = 0; i < taps; i++)
            raw[i] -= mean;

        var mid = Math.PI * (lowHz + highHz) / AfskDemodulator.SampleRate;
        double re = 0, im = 0;
        for (var i = 0; i < taps; i++)
        {
            re += raw[i] * Math.Cos(mid * i);
            im += raw[i] * Math.Sin(mid * i);
        }

        var peak = Math.Sqrt(re * re + im * im);
        if (peak < 1e-12)
            return h;
        for (var i = 0; i < taps; i++)
            h[i] = (float)(raw[i] / peak);
        return h;
    }

    private static float[] DesignRrc(double widthSymbols, double alpha)
    {
        var samplesPerSymbol = AfskDemodulator.SampleRate / (double)Baud;
        var length = ((int)(widthSymbols * samplesPerSymbol)) | 1;
        var half = length / 2;
        var taps = new float[length];
        var sum = 0.0;
        for (var n = -half; n <= half; n++)
        {
            var t = n / samplesPerSymbol;
            double value;
            if (Math.Abs(t) < 1e-12)
                value = 1.0 - alpha + 4 * alpha / Math.PI;
            else if (Math.Abs(Math.Abs(4 * alpha * t) - 1.0) < 1e-6)
            {
                value = (alpha / Math.Sqrt(2)) *
                        ((1 + 2 / Math.PI) * Math.Sin(Math.PI / (4 * alpha))
                         + (1 - 2 / Math.PI) * Math.Cos(Math.PI / (4 * alpha)));
            }
            else
            {
                var fourAt = 4 * alpha * t;
                value = (Math.Sin(Math.PI * t * (1 - alpha)) + fourAt * Math.Cos(Math.PI * t * (1 + alpha)))
                        / (Math.PI * t * (1 - fourAt * fourAt));
            }

            taps[n + half] = (float)value;
            sum += value;
        }

        if (Math.Abs(sum) > 1e-12)
        {
            for (var i = 0; i < taps.Length; i++)
                taps[i] = (float)(taps[i] / sum);
        }

        return taps;
    }

    private sealed class ToneAgc
    {
        private float _peak;
        private float _valley;

        public float Push(float x)
        {
            _peak = x >= _peak ? x * AgcFastAttack + _peak * (1 - AgcFastAttack) : x * AgcSlowDecay + _peak * (1 - AgcSlowDecay);
            _valley = x <= _valley ? x * AgcFastAttack + _valley * (1 - AgcFastAttack) : x * AgcSlowDecay + _valley * (1 - AgcSlowDecay);
            var span = _peak - _valley;
            return span > 1e-9f ? (x - 0.5f * (_peak + _valley)) / span : 0f;
        }

        public void Reset() => _peak = _valley = 0;
    }

    /// <summary>Linear convolution with a doubled history so the inner loop does not wrap.</summary>
    private sealed class StreamingFir
    {
        private readonly float[] _coeff;
        private readonly float[] _history;
        private int _index;

        public StreamingFir(float[] coefficients)
        {
            _coeff = coefficients;
            _history = new float[coefficients.Length * 2];
        }

        public void Reset()
        {
            Array.Clear(_history);
            _index = 0;
        }

        public float Process(float sample)
        {
            var n = _coeff.Length;
            _index = (_index + n - 1) % n;
            _history[_index] = sample;
            _history[_index + n] = sample;
            return SimdDot.Dot(_coeff, _history.AsSpan(_index, n));
        }
    }
}
