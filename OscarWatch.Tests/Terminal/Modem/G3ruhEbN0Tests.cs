using OscarWatch.Core.Terminal.Modem;
using Xunit.Abstractions;

namespace OscarWatch.Tests.Terminal.Modem;

/// <summary>
/// Calibrated AWGN decode-rate gates for 9600 G3RUH. Amplitude 0.35 after peak normalisation; noise
/// power sigma² spread over Nyquist (sampleRate/2). Raise the percent gates as the demodulator improves.
/// </summary>
public sealed class G3ruhEbN0Tests
{
    private const int Rate = G3ruhDemodulator.PreferredSampleRate;
    private const double Amplitude = 0.35;
    private readonly ITestOutputHelper _output;

    public G3ruhEbN0Tests(ITestOutputHelper output) => _output = output;

    /// <summary>
    /// Sigma 0.045 / 0.055 / 0.07. When written the decoder managed about 70%, 50% and 17% (RMS Eb/N0
    /// about 18.8 / 17.1 / 15.0 dB with amplitude²/2 signal power). Gates sit a little under those scores.
    /// </summary>
    [Theory]
    [InlineData(0.045, 60)]
    [InlineData(0.055, 40)]
    [InlineData(0.070, 10)]
    public void Decode_rate_in_noise_stays_above_threshold(double sigma, int minimumPercent)
    {
        const int frames = 40;
        var decodedCount = 0;
        var fixedCount = 0;
        for (var i = 0; i < frames; i++)
        {
            var frame = ModemTestSignals.UiFrame($"=5555.55N/00333.33W-g3ruh noise {i:000} 73");
            var audio = ModemTestSignals.G3ruhTransmission(
                [frame], Rate, amplitude: Amplitude, silenceSeconds: 0.1);
            ModemTestSignals.AddNoise(audio, sigma, seed: 200 + i);
            var decoded = G3ruhReceiver.DecodeAll(audio, Rate);
            var hit = decoded.FirstOrDefault(d => d.Ax25.SequenceEqual(frame));
            if (hit is not null)
            {
                decodedCount++;
                if (hit.Fixed)
                    fixedCount++;
            }
        }

        var percent = 100 * decodedCount / frames;
        var ebN0Db = EbN0Db(Amplitude, sigma, Rate);
        _output.WriteLine(
            $"sigma {sigma}: Eb/N0 {ebN0Db:0.0} dB, decoded {percent}% ({fixedCount} by bit fix)");
        Assert.True(percent >= minimumPercent, $"decoded {percent}%, needed {minimumPercent}%");
    }

    /// <summary>RMS-style Eb/N0 using amplitude²/2 as bipolar signal power after peak normalisation.</summary>
    internal static double EbN0Db(double amplitude, double sigma, int sampleRate) =>
        10 * Math.Log10((amplitude * amplitude / 2) / G3ruhModulator.Baud / (sigma * sigma / (sampleRate / 2.0)));
}
