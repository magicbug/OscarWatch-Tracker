namespace OscarWatch.Core.Terminal.Modem;

/// <summary>Bell 202 continuous phase AFSK: mark 1200 Hz, space 2200 Hz, 1200 baud, at any output sample rate.</summary>
public static class AfskModulator
{
    public const double MarkHz = 1200;
    public const double SpaceHz = 2200;
    public const double Baud = 1200;

    /// <summary>Short raised-cosine ramp at each end so keying does not click.</summary>
    public const double RampMs = 2;

    public const double MinTwistDb = -6;
    public const double MaxTwistDb = 6;

    /// <summary>
    /// Computes normalised mark and space gains for <paramref name="twistDb"/> (2200 Hz space relative to
    /// 1200 Hz mark, UZ7HO HiToneRaise style) so peak output never exceeds 1.0.
    /// </summary>
    internal static (double MarkGain, double SpaceGain) TwistGains(double twistDb)
    {
        if (!double.IsFinite(twistDb) || Math.Abs(twistDb) < 1e-6)
            return (1.0, 1.0);
        var clamped = Math.Clamp(twistDb, MinTwistDb, MaxTwistDb);
        return clamped > 0
            ? (Math.Pow(10.0, -clamped / 20.0), 1.0)
            : (1.0, Math.Pow(10.0, clamped / 20.0));
    }

    public static float[] Modulate(IReadOnlyList<bool> tones, int sampleRate, double amplitude, double twistDb = 0)
    {
        if (sampleRate < 8000)
            throw new ArgumentOutOfRangeException(nameof(sampleRate));
        if (tones.Count == 0)
            return [];

        amplitude = Math.Clamp(amplitude, 0, 1);
        var (markGain, spaceGain) = TwistGains(twistDb);
        var samplesPerBit = sampleRate / Baud;
        var total = (int)Math.Ceiling(tones.Count * samplesPerBit);
        var output = new float[total];
        var phase = 0.0;
        var markStep = 2 * Math.PI * MarkHz / sampleRate;
        var spaceStep = 2 * Math.PI * SpaceHz / sampleRate;
        var env = tones[0] ? markGain : spaceGain;
        for (var n = 0; n < total; n++)
        {
            var bitStart = Math.Min(tones.Count - 1, (int)(n / samplesPerBit));
            var bitEnd = Math.Min(tones.Count - 1, (int)((n + 1) / samplesPerBit));
            var targetGain = tones[bitStart] ? markGain : spaceGain;
            env += 0.35 * (targetGain - env);
            output[n] = (float)(amplitude * env * Math.Sin(phase));

            if (bitEnd == bitStart)
            {
                phase += tones[bitStart] ? markStep : spaceStep;
            }
            else
            {
                var boundary = bitEnd * samplesPerBit;
                var frac = Math.Clamp(boundary - n, 0.0, 1.0);
                var step0 = tones[bitStart] ? markStep : spaceStep;
                var step1 = tones[bitEnd] ? markStep : spaceStep;
                phase += frac * step0 + (1.0 - frac) * step1;
            }

            if (phase > 2 * Math.PI)
                phase -= 2 * Math.PI;
        }

        var ramp = Math.Min(total / 2, (int)(sampleRate * RampMs / 1000));
        for (var i = 0; i < ramp; i++)
        {
            var g = (float)(0.5 - 0.5 * Math.Cos(Math.PI * i / ramp));
            output[i] *= g;
            output[total - 1 - i] *= g;
        }

        return output;
    }

    /// <summary>Alternating, mark-only or space-only test tones for setting the transmit level and twist.</summary>
    public static float[] TestTone(AfskTestTone kind, double seconds, int sampleRate, double amplitude, double twistDb = 0)
    {
        var bits = Math.Max(1, (int)(seconds * Baud));
        var tones = new bool[bits];
        for (var i = 0; i < bits; i++)
        {
            tones[i] = kind switch
            {
                AfskTestTone.Mark => true,
                AfskTestTone.Space => false,
                _ => i % 2 == 0
            };
        }

        return Modulate(tones, sampleRate, amplitude, twistDb);
    }
}

public enum AfskTestTone
{
    Alternating,
    Mark,
    Space
}
