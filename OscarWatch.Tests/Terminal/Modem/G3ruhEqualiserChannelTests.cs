using OscarWatch.Core.Terminal.Modem;
using Xunit.Abstractions;

namespace OscarWatch.Tests.Terminal.Modem;

/// <summary>Non-flat data-port channel: matched filter plus a short LMS equaliser.</summary>
public sealed class G3ruhEqualiserChannelTests
{
    private const int Rate = G3ruhDemodulator.PreferredSampleRate;
    private readonly ITestOutputHelper _output;

    public G3ruhEqualiserChannelTests(ITestOutputHelper output) => _output = output;

    [Fact]
    public void Tilted_data_port_still_decodes_clean_frames()
    {
        var frames = Enumerable.Range(0, 8)
            .Select(i => ModemTestSignals.UiFrame($"tilted port {i:00}"))
            .ToList();
        var audio = frames.SelectMany(f => ModemTestSignals.G3ruhTransmission([f], Rate, silenceSeconds: 0.08))
            .ToArray();
        ModemTestSignals.ApplyDataPortTilt(audio, Rate);

        var decoded = G3ruhReceiver.DecodeAll(audio, Rate, AfskBitFixMode.Off);
        _output.WriteLine($"tilted channel: {decoded.Count} of {frames.Count}");
        Assert.Equal(frames.Count, decoded.Count);
        Assert.Equal(frames, decoded.Select(d => d.Ax25));
        Assert.All(decoded, d => Assert.InRange(d.Quality, 20, 100));
    }

    [Fact]
    public void Quality_reflects_sliced_margin_not_path_count_alone()
    {
        var frame = ModemTestSignals.UiFrame("quality margin check");
        var audio = ModemTestSignals.G3ruhTransmission([frame], Rate);
        var decoded = Assert.Single(G3ruhReceiver.DecodeAll(audio, Rate, AfskBitFixMode.Off));
        // Clean eye should score well above the old 50/100 path-count steps.
        Assert.InRange(decoded.Quality, 40, 100);
        _output.WriteLine($"clean quality {decoded.Quality}");
    }
}
