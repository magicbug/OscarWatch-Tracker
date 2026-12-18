using System.Numerics;

namespace OscarWatch.Core.Ssdv.Framing;

/// <summary>
/// AMSAT-EA HADES family (HADES-SA / SO-127, UNNE-1B, HADES-L) SSDV frame deframer and
/// Genesis self-synchronizing scrambler (<c>x^17 + x^12 + 1</c>, seed <c>0x2C350000</c>).
/// Matches <c>N6RFM/HADESx-Decoder</c> (<c>ssdv_plain</c> / <c>ssdv_repair</c>).
/// </summary>
public sealed class HadesSsdvDeframer
{
    public const ushort SyncWord = 0xBF35;
    public const ushort InvertedSyncWord = 0x40CA;
    public const byte SsdvSizeByte = 251; // 0xFB
    public const int FrameBytesAfterSync = 252; // sizeByte (1) + body (251)

    private const uint GenesisScramblerInit = 0x2C350000u;
    private const int MaxSyncBitErrors = 1;

    private readonly List<PendingCandidate> _candidates = [];
    private ushort _syncShift;
    private int _bitsSeen;

    public void Reset()
    {
        _syncShift = 0;
        _bitsSeen = 0;
        _candidates.Clear();
    }

    /// <summary>
    /// Feeds one MSB-first FSK bit (0 or 1) and invokes <paramref name="onPacket"/> whenever a
    /// verified (or CCSDS RS-repaired) HADES-SA SSDV packet is decoded.
    /// </summary>
    public void PushBit(int bit, Action<SsdvPacket> onPacket)
    {
        var b = bit != 0 ? 1u : 0u;

        // Advance any in-progress frame candidates first (multiple overlapping candidates allowed
        // because 0xBF35 is 16 bits and can appear by chance inside noise or payload).
        for (var i = _candidates.Count - 1; i >= 0; i--)
        {
            var cand = _candidates[i];
            var rxBit = cand.Inverted ? (1u - b) : b;
            cand.CurrentByte = (byte)(((uint)cand.CurrentByte << 1) | rxBit);
            if (++cand.BitCount < 8)
                continue;

            cand.Buffer[cand.ByteCount++] = cand.CurrentByte;
            cand.CurrentByte = 0;
            cand.BitCount = 0;

            // Fast early reject on byte 0 (size byte = 0xFB, allowing up to 2 bit errors before RS).
            if (cand.ByteCount == 1 && BitOperations.PopCount((uint)(cand.Buffer[0] ^ SsdvSizeByte)) > 2)
            {
                _candidates.RemoveAt(i);
                continue;
            }

            if (cand.ByteCount < FrameBytesAfterSync)
                continue;

            _candidates.RemoveAt(i);
            if (TryDecodeHadesBody(cand.Buffer, out var packet) && packet is not null)
                onPacket(packet);
        }

        _syncShift = (ushort)((((uint)_syncShift << 1) | b) & 0xFFFFu);
        if (++_bitsSeen < 16)
            return;

        // Cap simultaneous candidates to bound CPU during heavy noise bursts.
        if (_candidates.Count >= 16)
            return;

        if (BitOperations.PopCount((uint)(_syncShift ^ SyncWord)) <= MaxSyncBitErrors)
            _candidates.Add(new PendingCandidate(inverted: false));
        else if (BitOperations.PopCount((uint)(_syncShift ^ InvertedSyncWord)) <= MaxSyncBitErrors)
            _candidates.Add(new PendingCandidate(inverted: true));
    }

    /// <summary>
    /// Attempts to validate or RS-repair a 252-byte HADES SSDV frame (<c>[sizeByte, body[251]]</c>)
    /// by reconstructing the standard 256-byte SSDV header <c>55 66 BF 35 FB</c> + <c>body[251]</c>.
    /// Checks both unscrambled (HADES-SA on-orbit default) and Genesis-descrambled layouts.
    /// </summary>
    public static bool TryDecodeHadesBody(ReadOnlySpan<byte> frame252, out SsdvPacket? packet)
    {
        packet = null;
        if (frame252.Length < FrameBytesAfterSync)
            return false;

        var body = frame252.Slice(1, 251);
        Span<byte> candidate = stackalloc byte[SsdvPacket.StandardPacketSize];
        candidate[0] = SsdvPacket.SyncByte;
        candidate[1] = SsdvPacket.WireTypeBase + (byte)SsdvPacketType.NormalFec;
        candidate[2] = 0xBF;
        candidate[3] = 0x35;
        candidate[4] = SsdvSizeByte;

        // Layout 0: plain unscrambled body (actual HADES-SA on-orbit format).
        body.CopyTo(candidate.Slice(5, 251));
        if (SsdvPacketParser.TryParsePacket(candidate, out packet) && packet is not null)
            return true;

        // Layout 1: bytes 1..250 scrambled with AMSAT-EA Genesis scrambler.
        candidate[5] = body[0];
        DescrambleGenesis(body[1..], candidate.Slice(6, 250));
        if (SsdvPacketParser.TryParsePacket(candidate, out packet) && packet is not null)
            return true;

        // Layout 2: data scrambled (1..214), CRC-32 and RS parity unscrambled (215..250).
        candidate[5] = body[0];
        DescrambleGenesis(body.Slice(1, 214), candidate.Slice(6, 214));
        body.Slice(215, 36).CopyTo(candidate.Slice(220, 36));
        if (SsdvPacketParser.TryParsePacket(candidate, out packet) && packet is not null)
            return true;

        return false;
    }

    /// <summary>
    /// Encodes a standard 256-byte Normal FEC SSDV packet into a HADES-SA over-the-air byte frame
    /// (training <c>0xAA</c> + sync <c>0xBF35</c> + <c>0xFB</c> + 251 bytes) for loopback testing.
    /// Note: overwrites callsign bytes 2..4 with <c>BF 35 FB</c> and recomputes CRC + RS parity.
    /// </summary>
    public static byte[] EncodeHadesSsdvFrame(ReadOnlySpan<byte> standardSsdvPacket256, int trainingBytes = 16)
    {
        if (standardSsdvPacket256.Length != SsdvPacket.StandardPacketSize)
            throw new ArgumentException("Expected 256-byte SSDV packet.", nameof(standardSsdvPacket256));

        var pkt = standardSsdvPacket256.ToArray();
        pkt[0] = SsdvPacket.SyncByte;
        pkt[1] = SsdvPacket.WireTypeBase + (byte)SsdvPacketType.NormalFec;
        pkt[2] = 0xBF;
        pkt[3] = 0x35;
        pkt[4] = SsdvSizeByte;
        // Recompute CRC-32 (bytes 1..219 -> 220..223) and CCSDS RS(255,223) parity (bytes 1..223 -> 224..255).
        var crc = SsdvCrc32.Compute(pkt.AsSpan(1, 219));
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(pkt.AsSpan(220, 4), crc);
        Fec.CcsdsReedSolomon255.Encode(pkt.AsSpan(1, 223), pkt.AsSpan(224, 32));

        var frame = new byte[trainingBytes + 2 + FrameBytesAfterSync];
        var pos = 0;
        for (var i = 0; i < trainingBytes; i++)
            frame[pos++] = 0xAA;

        frame[pos++] = 0xBF;
        frame[pos++] = 0x35;
        frame[pos++] = SsdvSizeByte;
        Buffer.BlockCopy(pkt, 5, frame, pos, 251);
        return frame;
    }

    /// <summary>AMSAT-EA Genesis self-synchronizing descrambler (<c>x^17 + x^12 + 1</c>, bit 0 per byte untouched).</summary>
    public static void DescrambleGenesis(ReadOnlySpan<byte> input, Span<byte> output)
    {
        var reg = GenesisScramblerInit;
        for (var k = 0; k < input.Length; k++)
        {
            var b = input[k];
            for (var i = 7; i >= 1; i--)
            {
                var inBit = (uint)((b >> i) & 1);
                var fb = ((reg >> 16) & 1u) ^ inBit ^ ((reg >> 11) & 1u);
                if (fb != 0)
                    b |= (byte)(1 << i);
                else
                    b &= (byte)~(1 << i);
                reg = ((reg << 1) | inBit) & 0x1FFFFu;
            }

            output[k] = b;
        }
    }

    private sealed class PendingCandidate(bool inverted)
    {
        public bool Inverted { get; } = inverted;
        public byte[] Buffer { get; } = new byte[FrameBytesAfterSync];
        public int ByteCount;
        public int BitCount;
        public byte CurrentByte;
    }
}
