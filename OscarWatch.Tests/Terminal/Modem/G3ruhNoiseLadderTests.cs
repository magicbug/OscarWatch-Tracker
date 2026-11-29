using OscarWatch.Core.Terminal.Modem;
using Xunit.Abstractions;

namespace OscarWatch.Tests.Terminal.Modem;

/// <summary>
/// The <c>gen_packets -B 9600 -n 50</c> benchmark without Direwolf installed: 50 frames with noise rising
/// to the last one. Self-generated, so it guards against receiver regressions; independence from our own
/// modulator is what <see cref="DirewolfInteropTests"/> is for.
/// </summary>
public sealed class G3ruhNoiseLadderTests
{
    private const int Count = 50;
    private readonly ITestOutputHelper _output;

    public G3ruhNoiseLadderTests(ITestOutputHelper output) => _output = output;

    /// <summary>
    /// Gates sit a little under the scores measured when written (about 10 of 50 at 44.1 kHz and
    /// 13 of 50 at 48 kHz with bit fix off). Raise them as the demodulator improves.
    /// </summary>
    [Theory]
    [InlineData(44100, 8)]
    [InlineData(48000, 10)]
    public void Decodes_the_gen_packets_9600_noise_ladder(int sampleRate, int gate)
    {
        var (audio, frames) = ModemTestSignals.G3ruhGenPacketsNoiseLadder(Count, sampleRate);

        var off = G3ruhReceiver.DecodeAll(audio, sampleRate, AfskBitFixMode.Off);
        var single = G3ruhReceiver.DecodeAll(audio, sampleRate, AfskBitFixMode.SingleBit);
        _output.WriteLine($"{sampleRate} Hz: {off.Count} of {Count} with bit fix off, {single.Count} with single-bit fix");

        Assert.All(single, d => Assert.Contains(frames, f => f.SequenceEqual(d.Ax25)));
        Assert.True(off.Count >= gate, $"Decoded {off.Count} of {Count}, gate {gate}");
    }
}
