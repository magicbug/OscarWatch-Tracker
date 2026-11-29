using OscarWatch.Core.Terminal.Modem;
using Xunit.Abstractions;

namespace OscarWatch.Tests.Terminal.Modem;

/// <summary>Checks the matched-filter front end retains scrambled 9600 baseband energy.</summary>
public sealed class G3ruhHighPassMeasurementTests
{
    private const int Rate = G3ruhDemodulator.PreferredSampleRate;
    private readonly ITestOutputHelper _output;

    public G3ruhHighPassMeasurementTests(ITestOutputHelper output) => _output = output;

    [Fact]
    public void Matched_filter_retains_scrambled_9600_energy()
    {
        var frame = ModemTestSignals.UiFrame("spectral measurement key fill");
        var audio = ModemTestSignals.G3ruhTransmission([frame], Rate, silenceSeconds: 0.05);
        var start = ModemTestSignals.G3ruhPayloadStart(Rate, 0.05);
        var payload = audio.AsSpan(start);

        var demod = new G3ruhDemodulator(Rate);
        var sumSqIn = 0.0;
        var sumSqOut = 0.0;
        foreach (var sample in payload)
        {
            sumSqIn += sample * sample;
            demod.Process(sample);
            sumSqOut += demod.Filtered * demod.Filtered;
        }

        var ratio = sumSqOut / Math.Max(sumSqIn, 1e-12);
        _output.WriteLine(
            $"After matched filter + AGC, output/input power ratio {ratio:F2} (payload only).");
        // AGC drives |Filtered| toward 1 on symbols; ratio vs raw amplitude 0.35 audio is order-1 to tens.
        Assert.True(ratio > 0.5, $"expected retained energy, got ratio {ratio:F3}");
    }

    [Fact]
    public void Documented_legacy_high_pass_corner_constant_is_stable()
    {
        var k = G3ruhDemodulator.CoefficientForCornerHz(G3ruhDemodulator.HighPassCornerHz, Rate);
        var measuredHz = k * Rate / (2 * Math.PI);
        Assert.InRange(measuredHz, 10, 14);
    }
}
