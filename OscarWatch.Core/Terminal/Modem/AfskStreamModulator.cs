namespace OscarWatch.Core.Terminal.Modem;

/// <summary>
/// AFSK for one keyed transmission built in pieces, so frames queued while it is on the air can be
/// appended. NRZI state, phase and bit timing carry across pieces; the ramp is applied only at the
/// start of the first piece and the end of <see cref="Finish"/>.
/// </summary>
public sealed class AfskStreamModulator
{
    private readonly int _sampleRate;
    private readonly double _samplesPerBit;
    private readonly double _amplitude;
    private readonly double _markGain;
    private readonly double _spaceGain;
    private readonly double _markStep;
    private readonly double _spaceStep;
    private readonly int _rampSamples;
    private readonly AfskDemodulator.BiquadLowPass? _txLpf;
    private bool _tone = true;
    private double _env;
    private double _phase;
    private long _bits;
    private long _samples;

    public AfskStreamModulator(int sampleRate, double amplitude, double twistDb = 0, bool bandLimit = false)
    {
        if (sampleRate < 8000)
            throw new ArgumentOutOfRangeException(nameof(sampleRate));
        _sampleRate = sampleRate;
        _samplesPerBit = sampleRate / AfskModulator.Baud;
        _amplitude = Math.Clamp(amplitude, 0, 1);
        (_markGain, _spaceGain) = AfskModulator.TwistGains(twistDb);
        _env = _markGain;
        _markStep = 2 * Math.PI * AfskModulator.MarkHz / sampleRate;
        _spaceStep = 2 * Math.PI * AfskModulator.SpaceHz / sampleRate;
        _rampSamples = (int)(sampleRate * AfskModulator.RampMs / 1000);
        if (bandLimit && sampleRate >= 12000)
            _txLpf = new AfskDemodulator.BiquadLowPass(3200, sampleRate);
    }

    /// <summary>Seconds of audio produced so far.</summary>
    public double Seconds => _samples / (double)_sampleRate;

    /// <summary>Modulates HDLC bits (before NRZI) and returns the next piece of audio.</summary>
    public float[] Append(IReadOnlyList<bool> hdlcBits) => Render(hdlcBits, rampOut: false);

    /// <summary>Last piece of the transmission, ramped down at the end.</summary>
    public float[] Finish(IReadOnlyList<bool> hdlcBits) => Render(hdlcBits, rampOut: true);

    private float[] Render(IReadOnlyList<bool> hdlcBits, bool rampOut)
    {
        if (hdlcBits.Count == 0)
            return [];

        // Precompute NRZI tone per bit in this piece so fractional-sample boundary integration can look ahead by 1 bit.
        var pieceTones = new bool[hdlcBits.Count];
        var t = _tone;
        for (var b = 0; b < hdlcBits.Count; b++)
        {
            if (!hdlcBits[b])
                t = !t;
            pieceTones[b] = t;
        }

        _tone = t;

        var firstBit = _bits;
        var endBit = _bits + hdlcBits.Count;
        var endSample = (long)Math.Ceiling(endBit * _samplesPerBit);
        var output = new float[Math.Max(0, endSample - _samples)];
        var startSample = _samples;

        for (var i = 0; i < output.Length; i++)
        {
            var n = startSample + i;
            var bitStart = Math.Clamp((int)((long)(n / _samplesPerBit) - firstBit), 0, pieceTones.Length - 1);
            var bitEnd = Math.Clamp((int)((long)((n + 1) / _samplesPerBit) - firstBit), 0, pieceTones.Length - 1);

            var targetGain = pieceTones[bitStart] ? _markGain : _spaceGain;
            _env += 0.35 * (targetGain - _env);
            var gain = n < _rampSamples ? 0.5 - 0.5 * Math.Cos(Math.PI * n / _rampSamples) : 1.0;
            var sample = (float)(_amplitude * _env * gain * Math.Sin(_phase));
            output[i] = _txLpf is not null ? _txLpf.Push(sample) : sample;

            if (bitEnd == bitStart)
            {
                _phase += pieceTones[bitStart] ? _markStep : _spaceStep;
            }
            else
            {
                var boundary = (firstBit + bitEnd) * _samplesPerBit;
                var frac = Math.Clamp(boundary - n, 0.0, 1.0);
                var step0 = pieceTones[bitStart] ? _markStep : _spaceStep;
                var step1 = pieceTones[bitEnd] ? _markStep : _spaceStep;
                _phase += frac * step0 + (1.0 - frac) * step1;
            }

            if (_phase > 2 * Math.PI)
                _phase -= 2 * Math.PI;
        }

        if (rampOut)
        {
            var ramp = Math.Min(output.Length, _rampSamples);
            for (var i = 0; i < ramp; i++)
                output[output.Length - 1 - i] *= (float)(0.5 - 0.5 * Math.Cos(Math.PI * i / ramp));
        }

        _bits = endBit;
        _samples = endSample;
        return output;
    }
}
