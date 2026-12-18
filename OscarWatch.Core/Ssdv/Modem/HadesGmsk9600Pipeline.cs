using OscarWatch.Core.Ssdv.Fec;
using OscarWatch.Core.Ssdv.Framing;
using OscarWatch.Core.Terminal;
using OscarWatch.Core.Terminal.Modem;

namespace OscarWatch.Core.Ssdv.Modem;

/// <summary>
/// Built-in 9600-baud GMSK / G3RUH demodulator and multi-framing SSDV extractor for
/// AO-129 (Erminaz-2U), AO-130 (Erminaz-2V), and 9k6 GMSK HADES/AX.25 SSDV downlinks.
/// Runs three complementary deframers in parallel over 48 kHz baseband (mono discriminator
/// audio or FM-demodulated stereo I/Q):
/// 1) 9k6 G3RUH AX.25 (<see cref="G3ruhReceiver"/>) extracting SSDV packets from AX.25 info payloads,
/// 2) 9k6 HADES <c>0xBF35</c> (<see cref="HadesSsdvDeframer"/>, normal + inverted polarity),
/// 3) 9k6 raw &amp; G3RUH-descrambled standard SSDV (<c>0x55 0x66</c> / <c>0x55 0x67</c>) sync detector.
/// </summary>
public sealed class HadesGmsk9600Pipeline : ISsdvAudioPipeline
{
    private readonly FmIqFrontEnd9600 _frontEnd = new();
    private readonly G3ruhReceiver _ax25Receiver = new(FmIqFrontEnd9600.WorkSampleRate);
    private readonly List<AfskDecodedFrame> _ax25Frames = new(8);
    private float[] _ax25ScaledBuf = new float[4096];
    private float _ax25Peak = 0.35f;

    private readonly NrzBasebandDemod9600 _demod = new(FmIqFrontEnd9600.WorkSampleRate);
    private readonly G3ruhClockRecovery _clock = new(FmIqFrontEnd9600.WorkSampleRate);

    private readonly HadesSsdvDeframer _hadesNormal = new();
    private readonly HadesSsdvDeframer _hadesInverted = new();
    private readonly RawSsdvBitDeframer _rawNormal = new();
    private readonly RawSsdvBitDeframer _rawInverted = new();
    private readonly G3ruhScrambler _g3ruhDescrambler = new();
    private readonly RawSsdvBitDeframer _rawG3ruhNormal = new();
    private readonly RawSsdvBitDeframer _rawG3ruhInverted = new();

    private readonly Queue<ulong> _recentHashes = new(64);
    private readonly HashSet<ulong> _recentHashSet = new();
    private int _lockHoldSamples;

    public SsdvProfileId Profile => SsdvProfileId.HadesGmsk9600;
    public bool RequiresComplexIq => false;
    public bool IsLocked => _lockHoldSamples > 0 || _ax25Receiver.Dcd || _clock.TimingLocked;
    public double CarrierOffsetHz => _frontEnd.CarrierOffsetHz;

    public void Reset()
    {
        _frontEnd.Reset();
        _ax25Receiver.Reset();
        _ax25Frames.Clear();
        _ax25Peak = 0.35f;
        _demod.Reset();
        _clock.Reset();
        _hadesNormal.Reset();
        _hadesInverted.Reset();
        _rawNormal.Reset();
        _rawInverted.Reset();
        _g3ruhDescrambler.Reset();
        _rawG3ruhNormal.Reset();
        _rawG3ruhInverted.Reset();
        _recentHashes.Clear();
        _recentHashSet.Clear();
        _lockHoldSamples = 0;
    }

    public void ProcessMono(
        ReadOnlySpan<float> samples,
        int sampleRate,
        Action<SsdvPacket> onPacket,
        Action<SsdvRawJpegFrame>? onRawJpeg = null)
    {
        _frontEnd.ProcessMonoTo48k(samples, sampleRate, block => Process48kBaseband(block, onPacket));
    }

    public void ProcessComplexIq(
        ReadOnlySpan<float> interleavedIq,
        int sampleRate,
        Action<SsdvPacket> onPacket,
        Action<SsdvRawJpegFrame>? onRawJpeg = null)
    {
        _frontEnd.ProcessComplexIqTo48k(interleavedIq, sampleRate, block => Process48kBaseband(block, onPacket));
    }

    private void Process48kBaseband(ReadOnlySpan<float> samples48k, Action<SsdvPacket> onPacket)
    {
        // Path 1: 9k6 G3RUH AX.25 receiver (covers AX.25-encapsulated SSDV frames).
        // Keep signal amplitude <= 0.35 nominal so full-scale WAV recordings never trigger
        // G3ruhDemodulator's CAT-hop step detector on normal symbol edges.
        if (_ax25ScaledBuf.Length < samples48k.Length)
            _ax25ScaledBuf = new float[samples48k.Length];
        var peak = _ax25Peak;
        for (var i = 0; i < samples48k.Length; i++)
        {
            var abs = Math.Abs(samples48k[i]);
            peak = abs > peak ? abs : peak * 0.9999f;
            var gain = peak > 0.40f ? 0.35f / peak : 1f;
            _ax25ScaledBuf[i] = samples48k[i] * gain;
        }
        _ax25Peak = Math.Max(peak, 0.25f);

        _ax25Frames.Clear();
        _ax25Receiver.Process(_ax25ScaledBuf.AsSpan(0, samples48k.Length), _ax25Frames);
        if (_ax25Frames.Count > 0)
        {
            foreach (var frame in _ax25Frames)
                ExtractFromAx25Frame(frame.Ax25, onPacket);
        }

        // Paths 2 & 3: Raw NRZ and G3RUH-descrambled bitstreams into HADES 0xBF35 and raw SSDV deframers.
        for (var i = 0; i < samples48k.Length; i++)
        {
            if (_lockHoldSamples > 0)
                _lockHoldSamples--;

            var filtered = _demod.Process(samples48k[i]);
            var bit = _clock.Push(filtered, locked: _lockHoldSamples > 0);
            if (bit < 0)
                continue;

            var invBit = bit ^ 1;

            _hadesNormal.PushBit(bit, pkt => EmitDeduplicated(pkt, onPacket));
            _hadesInverted.PushBit(invBit, pkt => EmitDeduplicated(pkt, onPacket));

            _rawNormal.PushBit(bit, pkt => EmitDeduplicated(pkt, onPacket));
            _rawInverted.PushBit(invBit, pkt => EmitDeduplicated(pkt, onPacket));

            var descrambled = _g3ruhDescrambler.DescrambleBit(bit != 0) ? 1 : 0;
            _rawG3ruhNormal.PushBit(descrambled, pkt => EmitDeduplicated(pkt, onPacket));
            _rawG3ruhInverted.PushBit(descrambled ^ 1, pkt => EmitDeduplicated(pkt, onPacket));
        }
    }

    private void ExtractFromAx25Frame(byte[] ax25Bytes, Action<SsdvPacket> onPacket)
    {
        if (!Ax25Frame.TryParse(ax25Bytes, out var ax25) || ax25 is null || ax25.Info.Length < 20)
            return;

        var info = ax25.Info.AsSpan();
        if (SsdvPacketParser.TryParsePacket(info, out var direct) && direct is not null)
        {
            EmitDeduplicated(direct, onPacket);
            return;
        }

        if (info.Length == 218
            && SsdvErasureFecCodec.TryConvertLongjiang2ToStandardPacket(info, ax25.Source.Callsign, out var lj2)
            && lj2 is not null)
        {
            EmitDeduplicated(lj2, onPacket);
            return;
        }

        var extracted = new List<SsdvPacket>();
        SsdvPacketParser.ExtractPackets(info, extracted);
        foreach (var pkt in extracted)
            EmitDeduplicated(pkt, onPacket);
    }

    private void EmitDeduplicated(SsdvPacket packet, Action<SsdvPacket> onPacket)
    {
        _lockHoldSamples = FmIqFrontEnd9600.WorkSampleRate * 3;
        var hash = ComputePacketHash(packet.RawBytes);
        if (!_recentHashSet.Add(hash))
            return;

        _recentHashes.Enqueue(hash);
        while (_recentHashes.Count > 48)
            _recentHashSet.Remove(_recentHashes.Dequeue());

        onPacket(packet);
    }

    private static ulong ComputePacketHash(byte[] data)
    {
        var h = 14695981039346656037UL;
        foreach (var b in data)
        {
            h ^= b;
            h *= 1099511628211UL;
        }

        return h ^ (ulong)data.Length;
    }

    /// <summary>
    /// Streaming bit-level standard SSDV (<c>0x55 0x66</c> / <c>0x55 0x67</c>) sync scanner.
    /// Maintains multiple concurrent candidates so random <c>0x55 0x66</c> occurrences in noise
    /// never mask a genuine packet boundary.
    /// </summary>
    private sealed class RawSsdvBitDeframer
    {
        private const int MaxCandidates = 4;

        private readonly List<Candidate> _candidates = new(MaxCandidates);
        private ushort _shiftReg;
        private int _bits;

        public void Reset()
        {
            _candidates.Clear();
            _shiftReg = 0;
            _bits = 0;
        }

        public void PushBit(int bit, Action<SsdvPacket> onPacket)
        {
            var b = (uint)(bit & 1);
            for (var i = _candidates.Count - 1; i >= 0; i--)
            {
                var c = _candidates[i];
                c.CurrentByte = (byte)(((uint)c.CurrentByte << 1) | b);
                c.BitInByte++;
                if (c.BitInByte < 8)
                    continue;

                c.Buffer[c.ByteIndex++] = c.CurrentByte;
                c.CurrentByte = 0;
                c.BitInByte = 0;

                if (c.ByteIndex == SsdvPacket.StandardPacketSize)
                {
                    _candidates.RemoveAt(i);
                    if (SsdvPacketParser.TryParsePacket(c.Buffer, out var pkt) && pkt is not null)
                        onPacket(pkt);
                }
            }

            _shiftReg = (ushort)(((uint)_shiftReg << 1) | b);
            if (_bits < 16)
            {
                _bits++;
                if (_bits < 16)
                    return;
            }

            if (_shiftReg is 0x5566 or 0x5567)
            {
                if (_candidates.Count >= MaxCandidates)
                    _candidates.RemoveAt(0);
                var cand = new Candidate();
                cand.Buffer[0] = (byte)(_shiftReg >> 8);
                cand.Buffer[1] = (byte)(_shiftReg & 0xFF);
                cand.ByteIndex = 2;
                _candidates.Add(cand);
            }
        }

        private sealed class Candidate
        {
            public byte[] Buffer { get; } = new byte[SsdvPacket.StandardPacketSize];
            public int ByteIndex { get; set; }
            public byte CurrentByte { get; set; }
            public int BitInByte { get; set; }
        }
    }
}
