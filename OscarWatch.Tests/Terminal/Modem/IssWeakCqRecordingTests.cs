using OscarWatch.Core.Sstv;
using OscarWatch.Core.Terminal;
using OscarWatch.Core.Terminal.Modem;

namespace OscarWatch.Tests.Terminal.Modem;

/// <summary>
/// WT0DX ISS recording, 9 December 2026, the 17:25:39 WT8D-2 CQ that SoundModem copied and the live
/// 48 kHz modem missed. The clip is the 44.1 kHz pass recording around that one burst.
/// </summary>
public sealed class IssWeakCqRecordingTests
{
    [Fact]
    public void Weak_cq_decodes_at_44_kHz_and_at_the_live_48_kHz_rate()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "iss-wt0dx-cq-172539.wav");
        var (samples, rate) = SstvWavReader.Read(path);

        var fromFile = AfskReceiver.DecodeAll(samples, rate, AfskBitFixMode.SingleBit);
        Assert.Contains(fromFile, IsTheCq);

        var live = new PolyphaseResampler(rate, 48000).ProcessAll(samples);
        var fromLiveRate = AfskReceiver.DecodeAll(live, 48000, AfskBitFixMode.SingleBit);
        Assert.Contains(fromLiveRate, IsTheCq);
    }

    private static bool IsTheCq(AfskDecodedFrame frame) =>
        Ax25Frame.TryParse(frame.Ax25, out var parsed)
        && parsed is not null
        && parsed.ToMonitorString().Contains("WT8D-2>APZOWT", StringComparison.Ordinal)
        && parsed.InfoText.Contains("CQ EN55", StringComparison.Ordinal);
}
