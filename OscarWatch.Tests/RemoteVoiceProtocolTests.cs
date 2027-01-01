using OscarWatch.Core.Hardware;
using OscarWatch.Core.Models;
using OscarWatch.Core.RemoteLink;

namespace OscarWatch.Tests;

public class RemoteVoiceProtocolTests
{
    [Fact]
    public void Voice_settings_are_off_by_default_and_share_ft4_devices()
    {
        var settings = new RemoteVoiceSettings();
        Assert.False(settings.Enabled);
        Assert.True(settings.UseFt4Devices);
        Assert.Equal(PttMethod.Cat, settings.PttMethod);
        Assert.Equal(60, settings.TimeoutSeconds);
        Assert.True(settings.UnkeyIfTxAudioStops);
        Assert.True(settings.BlockWhenDigitalBusy);
    }

    [Fact]
    public void Binary_header_round_trips_rx_and_tx_frames()
    {
        var payload = new byte[] { 1, 2, 3, 4 };
        var frame = new RemoteVoiceAudioFrame(
            RemoteVoiceAudioFrame.DirectionRx,
            RemoteVoiceAudioFrame.PeakToByte(0.5),
            42,
            1234,
            payload);

        Assert.True(RemoteVoiceAudioFrame.TryParse(frame.ToArray(), out var parsed));
        Assert.True(parsed.IsRx);
        Assert.Equal(42, parsed.Sequence);
        Assert.Equal(1234u, parsed.TimestampMs);
        Assert.Equal(payload, parsed.Payload.ToArray());
        Assert.InRange(RemoteVoiceAudioFrame.PeakFromByte(parsed.Peak), 0.49, 0.51);

        var tx = new RemoteVoiceAudioFrame(RemoteVoiceAudioFrame.DirectionTx, 255, 1, 2, payload);
        Assert.True(RemoteVoiceAudioFrame.TryParse(tx.ToArray(), out var txParsed));
        Assert.True(txParsed.IsTx);
        Assert.Equal(1.0, RemoteVoiceAudioFrame.PeakFromByte(txParsed.Peak));
    }

    [Fact]
    public void Binary_header_rejects_short_or_mismatched_frames()
    {
        Assert.False(RemoteVoiceAudioFrame.TryParse([1, 2, 3], out _));
        var bytes = new RemoteVoiceAudioFrame(RemoteVoiceAudioFrame.DirectionRx, 0, 1, 1, new byte[] { 9 }).ToArray();
        bytes[10] = 9;
        Assert.False(RemoteVoiceAudioFrame.TryParse(bytes, out _));
    }

    [Fact]
    public void Listen_commands_do_not_require_control_but_voice_ptt_does()
    {
        Assert.True(RemoteLinkProtocol.IsKnownClientCommand("startListen"));
        Assert.True(RemoteLinkProtocol.IsKnownClientCommand("stopListen"));
        Assert.True(RemoteLinkProtocol.IsKnownClientCommand("setVoicePtt"));
        Assert.True(RemoteLinkProtocol.IsKnownClientCommand("setVoiceRxGain"));
        Assert.True(RemoteLinkProtocol.IsKnownClientCommand("setVoiceTxLevel"));
        Assert.False(RemoteLinkProtocol.RequiresControl("startListen"));
        Assert.False(RemoteLinkProtocol.RequiresControl("stopListen"));
        Assert.True(RemoteLinkProtocol.RequiresControl("setVoicePtt"));
        Assert.True(RemoteLinkProtocol.RequiresControl("setVoiceRxGain"));
        Assert.True(RemoteLinkProtocol.RequiresControl("setVoiceTxLevel"));
    }
}
