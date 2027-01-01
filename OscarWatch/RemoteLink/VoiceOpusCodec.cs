using Concentus;
using Concentus.Enums;
using OscarWatch.Core.RemoteLink;

namespace OscarWatch.RemoteLink;

/// <summary>Opus encoder and decoder for 20 ms mono voice frames.</summary>
internal sealed class VoiceOpusCodec : IDisposable
{
    private readonly IOpusEncoder _encoder;
    private readonly IOpusDecoder _decoder;
    private readonly int _sampleRateHz;
    private readonly int _frameSamples;
    private readonly float[] _pcm = new float[RemoteLinkProtocol.VoiceWideSampleRateHz * RemoteLinkProtocol.VoiceFrameMs / 1000];
    private readonly byte[] _packet = new byte[RemoteVoiceAudioFrame.MaxPacketBytes];

    public VoiceOpusCodec(int sampleRateHz)
    {
        _sampleRateHz = sampleRateHz is RemoteLinkProtocol.VoiceWideSampleRateHz
            ? RemoteLinkProtocol.VoiceWideSampleRateHz
            : RemoteLinkProtocol.VoiceSampleRateHz;
        _frameSamples = _sampleRateHz * RemoteLinkProtocol.VoiceFrameMs / 1000;
        _encoder = OpusCodecFactory.CreateEncoder(_sampleRateHz, 1, OpusApplication.OPUS_APPLICATION_VOIP);
        _encoder.Bitrate = 24000;
        _decoder = OpusCodecFactory.CreateDecoder(_sampleRateHz, 1);
    }

    public int SampleRateHz => _sampleRateHz;
    public int FrameSamples => _frameSamples;

    public byte[] Encode(ReadOnlySpan<float> samples)
    {
        var n = Math.Min(samples.Length, _frameSamples);
        samples[..n].CopyTo(_pcm);
        if (n < _frameSamples)
            Array.Clear(_pcm, n, _frameSamples - n);

        var length = _encoder.Encode(_pcm.AsSpan(0, _frameSamples), _frameSamples, _packet.AsSpan(), _packet.Length);
        var packet = new byte[Math.Max(length, 0)];
        if (length > 0)
            _packet.AsSpan(0, length).CopyTo(packet);
        return packet;
    }

    public int Decode(ReadOnlySpan<byte> packet, Span<float> destination)
    {
        var decoded = packet.Length == 0
            ? _decoder.Decode(ReadOnlySpan<byte>.Empty, destination, _frameSamples, false)
            : _decoder.Decode(packet, destination, _frameSamples, false);
        return Math.Max(decoded, 0);
    }

    public void Dispose()
    {
    }
}
