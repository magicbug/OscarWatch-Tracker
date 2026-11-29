namespace OscarWatch.Core.Terminal.Modem;

/// <summary>
/// Five-tap decision-directed LMS equaliser at symbol rate. Tap 0 is the current soft sample so the
/// default weights pass the prompt through with no delay; older symbols sit in taps 1–4.
/// </summary>
public sealed class G3ruhEqualiser
{
    public const int Taps = 5;
    public const float Mu = 0.004f;

    private readonly float[] _w = new float[Taps];
    private readonly float[] _x = new float[Taps];
    private int _fill;

    public G3ruhEqualiser() => Reset();

    public void Reset()
    {
        Array.Clear(_w);
        Array.Clear(_x);
        _w[0] = 1f;
        _fill = 0;
    }

    /// <summary>Push one soft symbol sample. Returns the equalised soft value.</summary>
    public float Push(float sample, bool update, float decision)
    {
        for (var i = Taps - 1; i > 0; i--)
            _x[i] = _x[i - 1];
        _x[0] = sample;
        if (_fill < Taps)
            _fill++;

        var y = 0f;
        for (var i = 0; i < Taps; i++)
            y += _w[i] * _x[i];

        if (update && _fill >= Taps)
        {
            var error = decision - y;
            for (var i = 0; i < Taps; i++)
                _w[i] += Mu * error * _x[i];
        }

        return y;
    }
}
