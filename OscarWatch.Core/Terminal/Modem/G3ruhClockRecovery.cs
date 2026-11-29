namespace OscarWatch.Core.Terminal.Modem;

/// <summary>
/// Bit clock for NRZ G3RUH baseband. A signed 32-bit NCO advances by 2^32·baud/rate per sample;
/// the matched-filter level is sampled on wrap. Zero crossings pull the NCO toward zero, harder while
/// searching than once HDLC has carrier. Soft prompt samples are kept for repair and quality.
/// </summary>
public sealed class G3ruhClockRecovery
{
    private const float LockMargin = 0.30f;

    private readonly int _step;
    private int _pll;
    private bool _prevPositive;
    private float _eyeOpen;

    public G3ruhClockRecovery(int sampleRate)
    {
        _step = (int)Math.Round(4294967296.0 * G3ruhModulator.Baud / sampleRate);
    }

    public float LastSampledDemod { get; private set; }

    /// <summary>Absolute sliced level of the most recent symbol (eye opening).</summary>
    public float LastMargin { get; private set; }

    /// <summary>True when recent symbol margins look like an open eye.</summary>
    public bool TimingLocked => _eyeOpen >= LockMargin;

    public void Reset()
    {
        _pll = 0;
        _prevPositive = false;
        _eyeOpen = 0;
        LastSampledDemod = 0;
        LastMargin = 0;
    }

    /// <summary>
    /// Returns -1 when no bit is due, otherwise 0 or 1 for the sliced NRZ level.
    /// The soft prompt sample is in <see cref="LastSampledDemod"/>.
    /// </summary>
    public int Push(float demod, bool locked)
    {
        var result = -1;
        var previous = _pll;
        _pll = unchecked(_pll + _step);
        if (previous > 0 && _pll < 0)
        {
            LastSampledDemod = demod;
            LastMargin = Math.Abs(demod);
            _eyeOpen += 0.08f * (LastMargin - _eyeOpen);
            result = demod >= 0 ? 1 : 0;
        }

        var positive = demod >= 0;
        if (positive != _prevPositive)
        {
            var inertia = locked || TimingLocked
                ? AfskClockRecovery.LockedInertia
                : AfskClockRecovery.SearchingInertia;
            _pll = (int)(_pll * inertia);
            _prevPositive = positive;
        }

        return result;
    }
}

/// <summary>Turns NRZI line levels into HDLC NRZ bits.</summary>
public sealed class G3ruhNrziDecoder
{
    private bool _lastLevel;
    private bool _haveLevel;

    public void Reset()
    {
        _lastLevel = false;
        _haveLevel = false;
    }

    public bool PushLevel(bool level)
    {
        if (!_haveLevel)
        {
            _lastLevel = level;
            _haveLevel = true;
            return true;
        }

        var hdlcOne = level == _lastLevel;
        _lastLevel = level;
        return hdlcOne;
    }
}
