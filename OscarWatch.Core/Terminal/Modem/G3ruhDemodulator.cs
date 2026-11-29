namespace OscarWatch.Core.Terminal.Modem;

/// <summary>
/// 9600 baud G3RUH baseband front end: slow DC tracker with confirmed CAT step snap and brief fast
/// recovery, root-raised-cosine matched filter, AGC, and decision-directed floating baseline.
/// </summary>
public sealed class G3ruhDemodulator
{
    public const int MinSampleRate = 38400;
    public const int PreferredSampleRate = 48000;

    /// <summary>Slow high-pass corner (Hz) that removes discriminator baseline before the matched filter.</summary>
    public const float HighPassCornerHz = 12f;

    /// <summary>Corner (Hz) while fast DC recovery is active after a CAT step.</summary>
    public const float StepRecoveryCornerHz = 380f;

    /// <summary>Decision-directed baseline step (fraction of symbol error) after AGC.</summary>
    public const float BaselineMu = 0.01f;

    public const float StepDetectJumpMin = 0.18f;
    public const float StepDetectJumpMax = 0.55f;
    public const float StepPersistShiftMin = 0.18f;

    /// <summary>Maximum wait before confirming a step (~3.3 ms at 48 kHz).</summary>
    public const int StepConfirmSamples = 160;

    public const float StepSnapGain = 0.92f;
    public const int StepRecoveryDurationSamples = 480;

    private const float AgcFastAttack = 0.35f;
    private const float AgcSlowDecay = 0.0005f;
    private const float EnvelopeAttack = 0.015f;
    private const float EnvelopeDecay = 0.0006f;
    private const float SlowBaselineCornerHz = 2.5f;

    private readonly float[] _matched;
    private readonly float[] _delay;
    private readonly int _taps;
    private readonly float _kSlow;
    private readonly float _kFast;
    private readonly float _kBaseline;
    private int _delayIndex;
    private float _inputDc;
    private float _dcSlow;
    private float _floatBaseline;
    private float _lastSample;
    private float _envelope = 0.05f;
    private float _slowAtJumpCandidate;
    private float _pendingJump;
    private float _confirmLevelSum;
    private int _confirmLevelCount;
    private float _agcGain = 1f;
    private float _edgeEma = 0.02f;
    private int _stepRecoverySamples;
    private int _stepConfirmRemaining;
    private int _signalSamples;

    public G3ruhDemodulator(int sampleRate)
    {
        SampleRate = sampleRate;
        _kSlow = CoefficientForCornerHz(HighPassCornerHz, sampleRate);
        _kFast = CoefficientForCornerHz(StepRecoveryCornerHz, sampleRate);
        _kBaseline = CoefficientForCornerHz(SlowBaselineCornerHz, sampleRate);
        _matched = G3ruhModulator.DesignRootRaisedCosineInternal(sampleRate);
        _taps = _matched.Length;
        _delay = new float[_taps * 2];
    }

    public int SampleRate { get; }

    /// <summary>Matched-filter output after AGC and floating baseline removal. Target amplitude ±1.</summary>
    public float Filtered { get; private set; }

    /// <summary>True briefly after a CAT discriminator step snap.</summary>
    public bool StepRecoveryActive => _stepRecoverySamples > 0;

    public float Envelope => _envelope;

    public void Reset()
    {
        Array.Clear(_delay);
        _delayIndex = 0;
        _inputDc = 0;
        _dcSlow = 0;
        _floatBaseline = 0;
        _lastSample = 0;
        _envelope = 0.05f;
        _pendingJump = 0;
        _slowAtJumpCandidate = 0;
        _agcGain = 1f;
        _edgeEma = 0.02f;
        _stepRecoverySamples = 0;
        _stepConfirmRemaining = 0;
        _confirmLevelSum = 0;
        _confirmLevelCount = 0;
        _signalSamples = 0;
        Filtered = 0;
    }

    public void Process(float sample)
    {
        _dcSlow += _kBaseline * (sample - _dcSlow);
        var jump = sample - _lastSample;
        _lastSample = sample;

        var absSample = Math.Abs(sample - _inputDc);
        var envTarget = absSample > _envelope ? EnvelopeAttack : EnvelopeDecay;
        _envelope += envTarget * (Math.Max(absSample, 1e-4f) - _envelope);
        if (_envelope > 0.08f)
            _signalSamples++;
        else
            _signalSamples = Math.Max(0, _signalSamples - 2);

        var stepArmed = _signalSamples > SampleRate / 150;

        var absJump = Math.Abs(jump);
        var edgeBaseline = _edgeEma;
        // Train the edge EMA on ordinary samples only (not while recovering from a snap).
        if (_stepRecoverySamples == 0 && _stepConfirmRemaining == 0)
            _edgeEma += 0.03f * (absJump - _edgeEma);

        if (_stepConfirmRemaining > 0)
        {
            _confirmLevelSum += sample;
            _confirmLevelCount++;
            if (--_stepConfirmRemaining == 0)
            {
                var postMean = _confirmLevelSum / Math.Max(1, _confirmLevelCount);
                var shift = postMean - _slowAtJumpCandidate;
                var sameSign = Math.Sign(shift) == Math.Sign(_pendingJump);
                var confirmed = Math.Abs(shift) >= StepPersistShiftMin && sameSign;
                if (confirmed && Math.Abs(_pendingJump) < 0.30f)
                {
                    confirmed = Math.Abs(shift - _pendingJump) <= Math.Max(0.06f, Math.Abs(_pendingJump) * 0.45f)
                                && Math.Abs(shift) >= 0.20f;
                }
                else if (confirmed && Math.Abs(_pendingJump) >= 0.30f)
                {
                    confirmed = Math.Abs(shift) >= 0.16f;
                }

                if (confirmed)
                    SnapStep(shift);
            }
        }
        else if (stepArmed && edgeBaseline >= 0.04f)
        {
            // Outlier jump vs trained edge EMA: CAT steps (~0.38) sit well above ordinary RRC edges.
            // Absolute floor of 0.34 catches the documented MaxDiscriminatorStep even when the EMA is busy.
            var outlier = absJump >= 0.34f
                          && absJump <= StepDetectJumpMax
                          && (absJump >= 3.0f * edgeBaseline || absJump >= 0.36f);
            if (outlier)
            {
                SnapStep(jump);
            }
            else
            {
                var minJump = StepDetectJumpMin + 0.12f * Math.Clamp(_agcGain, 0.35f, 1f);
                if (absJump <= StepDetectJumpMax && absJump >= minJump)
                {
                    _pendingJump = jump;
                    _slowAtJumpCandidate = _dcSlow;
                    _confirmLevelSum = sample;
                    _confirmLevelCount = 1;
                    _stepConfirmRemaining = StepConfirmSamples;
                }
            }
        }

        if (_stepRecoverySamples > 0)
            _stepRecoverySamples--;

        var error = sample - _inputDc;
        var k = _stepRecoverySamples > 0 ? _kFast : _kSlow;
        _inputDc += k * error;
        var centered = sample - _inputDc;

        _delayIndex = (_delayIndex + _taps - 1) % _taps;
        _delay[_delayIndex] = centered;
        _delay[_delayIndex + _taps] = centered;
        var filtered = 0f;
        for (var i = 0; i < _taps; i++)
            filtered += _matched[i] * _delay[_delayIndex + i];

        var magnitude = Math.Abs(filtered);
        var agcTarget = magnitude > _agcGain ? AgcFastAttack : AgcSlowDecay;
        _agcGain += agcTarget * (Math.Max(magnitude, 1e-6f) - _agcGain);
        var agc = filtered / Math.Max(_agcGain, 1e-4f);
        Filtered = agc - _floatBaseline;
    }

    public void NudgeBaseline(float soft, float decision)
    {
        _floatBaseline += BaselineMu * (soft - decision);
        _floatBaseline = Math.Clamp(_floatBaseline, -1.5f, 1.5f);
    }

    private void SnapStep(float shift)
    {
        _stepRecoverySamples = StepRecoveryDurationSamples;
        var applied = StepSnapGain * shift;
        _inputDc += applied;
        _floatBaseline = 0;
        // Matched-filter memory still holds pre-step centred samples; remove the same step so the
        // pulse does not ring for a full symbol span after a CAT hop.
        for (var i = 0; i < _delay.Length; i++)
            _delay[i] -= applied;
    }

    internal static float CoefficientForCornerHz(double cornerHz, int sampleRate) =>
        (float)(2 * Math.PI * cornerHz / sampleRate);
}
