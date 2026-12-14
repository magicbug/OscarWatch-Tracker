using OscarWatch.Core.Ssdv.Framing;
using OscarWatch.Core.Terminal.Modem;

namespace OscarWatch.Core.Ssdv.Modem;

/// <summary>
/// Built-in 9600-baud 2-GFSK demodulator + Geoscan PN9 deframer &amp; JPEG reassembler
/// for Geoscan-2/4/5, 239Alferov, Geoscan-Edelveis, and StratoSat-TK1.
/// Accepts mono 9600-DATA discriminator audio or stereo complex I/Q baseband.
/// </summary>
public sealed class GeoscanGfsk9600Pipeline : ISsdvAudioPipeline
{
    private readonly FmIqFrontEnd9600 _frontEnd = new();
    private readonly NrzBasebandDemod9600 _demod = new(FmIqFrontEnd9600.WorkSampleRate);
    private readonly G3ruhClockRecovery _clock = new(FmIqFrontEnd9600.WorkSampleRate);
    private readonly GeoscanDeframer _deframer = new();

    private int _lockHoldSamples;

    public SsdvProfileId Profile => SsdvProfileId.GeoscanGfsk9600;
    public bool RequiresComplexIq => false;
    public bool IsLocked => _lockHoldSamples > 0 || _clock.TimingLocked;
    public double CarrierOffsetHz => _frontEnd.CarrierOffsetHz;

    public int ValidFramesCount => _deframer.ValidFramesCount;
    public int ImageChunksCount => _deframer.ImageChunksCount;

    public void Reset()
    {
        _frontEnd.Reset();
        _demod.Reset();
        _clock.Reset();
        _deframer.Reset();
        _lockHoldSamples = 0;
    }

    public void ProcessMono(
        ReadOnlySpan<float> samples,
        int sampleRate,
        Action<SsdvPacket> onPacket,
        Action<SsdvRawJpegFrame>? onRawJpeg = null)
    {
        _frontEnd.ProcessMonoTo48k(samples, sampleRate, block => Process48kBaseband(block, onPacket, onRawJpeg));
    }

    public void ProcessComplexIq(
        ReadOnlySpan<float> interleavedIq,
        int sampleRate,
        Action<SsdvPacket> onPacket,
        Action<SsdvRawJpegFrame>? onRawJpeg = null)
    {
        _frontEnd.ProcessComplexIqTo48k(interleavedIq, sampleRate, block => Process48kBaseband(block, onPacket, onRawJpeg));
    }

    /// <summary>Synthesizes 48 kHz RRC-shaped 9600-baud baseband audio from wire bytes (MSB-first) for tests.</summary>
    public static float[] ModulateBaseband9600(
        ReadOnlySpan<byte> wireBytes,
        int sampleRate = FmIqFrontEnd9600.WorkSampleRate,
        double amplitude = 0.75)
    {
        var bits = new bool[wireBytes.Length * 8];
        var idx = 0;
        foreach (var b in wireBytes)
        {
            for (var bit = 7; bit >= 0; bit--)
                bits[idx++] = ((b >> bit) & 1) != 0;
        }

        return G3ruhModulator.Modulate(bits, sampleRate, amplitude);
    }

    private void Process48kBaseband(
        ReadOnlySpan<float> samples48k,
        Action<SsdvPacket> onPacket,
        Action<SsdvRawJpegFrame>? onRawJpeg)
    {
        for (var i = 0; i < samples48k.Length; i++)
        {
            if (_lockHoldSamples > 0)
                _lockHoldSamples--;

            var filtered = _demod.Process(samples48k[i]);
            var bit = _clock.Push(filtered, locked: _lockHoldSamples > 0);
            if (bit < 0)
                continue;

            _deframer.PushBit(
                bit,
                onRawJpeg: jpeg =>
                {
                    _lockHoldSamples = FmIqFrontEnd9600.WorkSampleRate * 3;
                    onRawJpeg?.Invoke(jpeg);
                },
                onValidFrame: payload =>
                {
                    _lockHoldSamples = FmIqFrontEnd9600.WorkSampleRate * 3;
                    // Also extract standard SSDV packets if a Geoscan payload carries them directly.
                    if (payload.Length >= SsdvPacketParser.MinNoFecPacketSize
                        && SsdvPacketParser.TryParsePacket(payload, out var pkt)
                        && pkt is not null)
                    {
                        onPacket(pkt);
                    }
                });
        }
    }
}
