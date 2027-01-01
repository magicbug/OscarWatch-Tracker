namespace OscarWatch.Core.RemoteLink;

/// <summary>Soft peak limit so Opus float input stays inside the ±1 range without hard clipping.</summary>
public static class VoiceAudioLimit
{
    private const float Knee = 0.9f;

    public static float SoftClip(float sample)
    {
        if (!float.IsFinite(sample))
            return 0;

        var magnitude = Math.Abs(sample);
        if (magnitude <= Knee)
            return sample;

        var over = magnitude - Knee;
        var limited = Knee + (1f - Knee) * MathF.Tanh(over / (1f - Knee));
        return MathF.CopySign(Math.Min(limited, 1f), sample);
    }

    public static void SoftClip(Span<float> samples)
    {
        for (var i = 0; i < samples.Length; i++)
            samples[i] = SoftClip(samples[i]);
    }
}
