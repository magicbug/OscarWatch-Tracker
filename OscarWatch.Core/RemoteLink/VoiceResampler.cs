using OscarWatch.Core.Terminal.Modem;

namespace OscarWatch.Core.RemoteLink;

/// <summary>
/// Streaming voice resampler. A polyphase low-pass keeps soundcard energy above
/// the 16 kHz Nyquist from folding back into the phone audio.
/// </summary>
public static class VoiceResampler
{
    public const double CutoffHz = 7000;
    public const double TransitionHz = 1600;

    public static PolyphaseResampler Create(int inputRate, int outputRate)
    {
        if (inputRate <= 0)
            inputRate = 48000;
        if (outputRate <= 0)
            outputRate = 48000;

        var nyquist = 0.5 * Math.Min(inputRate, outputRate);
        var cutoff = Math.Min(CutoffHz, nyquist * 0.9);
        var transition = Math.Min(TransitionHz, Math.Max(400, nyquist * 0.25));
        return new PolyphaseResampler(inputRate, outputRate, cutoff, transition);
    }
}
