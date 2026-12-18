using System.Buffers.Binary;
using System.Numerics;
using OscarWatch.Core.Ssdv.Fec;

namespace OscarWatch.Core.Ssdv.Framing;

/// <summary>
/// Streaming CCSDS TM deframer for 9k6 BPSK satellites (AO-123 / ASRTU-1, BY70-4, Longjiang-2,
/// and standard CCSDS 131.0-B-4 concatenated downlinks).
/// Searches for the 32-bit CCSDS Attached Sync Marker (<c>0x1ACFFC1D</c> and inverted <c>0xE53003E2</c>)
/// across both non-differential and differential-precoded bit streams, removes the CCSDS additive
/// pseudo-randomizer (<c>x^8 + x^7 + x^5 + x^3 + 1</c>), validates and repairs with both dual-basis
/// and conventional-basis <c>RS(255,223)</c> (interleave depth 1 and 5), and extracts SSDV packets
/// (standard 256-byte, Longjiang-2 218-byte, or KISS-encapsulated across TM frames).
/// </summary>
public sealed class CcsdsSsdvDeframer
{
    public const uint AttachedSyncMarker = 0x1ACFFC1Du;
    public const uint AttachedSyncMarkerInverted = ~AttachedSyncMarker; // 0xE53003E2

    public const int Interleave1FrameBytes = 255;
    public const int Interleave1PayloadBytes = 223;
    public const int Interleave5FrameBytes = 1275;
    public const int Interleave5PayloadBytes = 1115;

    private const int MaxActiveCandidates = 6;
    private static readonly byte[] CcsdsRandomizer = BuildCcsdsRandomizer(Interleave5FrameBytes);

    private readonly int _maxSyncBitErrors;
    private readonly BitStreamBranch _directBranch;
    private readonly BitStreamBranch _differentialBranch;
    private readonly KissAccumulator _kiss = new();
    private readonly List<byte> _streamBuffer = new(1024);
    private int _prevDiffBit;

    public CcsdsSsdvDeframer(int maxSyncBitErrors = 4)
    {
        _maxSyncBitErrors = Math.Clamp(maxSyncBitErrors, 0, 6);
        _directBranch = new BitStreamBranch(_maxSyncBitErrors);
        _differentialBranch = new BitStreamBranch(_maxSyncBitErrors);
    }

    public int ValidCcsdsFramesCount { get; private set; }
    public int TotalRsCorrectedBytes { get; private set; }

    public void Reset()
    {
        _directBranch.Reset();
        _differentialBranch.Reset();
        _kiss.Reset();
        _streamBuffer.Clear();
        _prevDiffBit = 0;
        ValidCcsdsFramesCount = 0;
        TotalRsCorrectedBytes = 0;
    }

    /// <summary>Feeds one hard bit (0 or 1) from the Viterbi decoder (or uncoded BPSK slicer).</summary>
    public void PushBit(int bit, Action<SsdvPacket> onPacket, Action<byte[]>? onCcsdsPayload = null)
    {
        var b = bit & 1;
        var diffBit = b ^ _prevDiffBit;
        _prevDiffBit = b;

        _directBranch.PushBit(b, (payload, rsCorrected) => HandleCcsdsPayload(payload, rsCorrected, onPacket, onCcsdsPayload));
        _differentialBranch.PushBit(diffBit, (payload, rsCorrected) => HandleCcsdsPayload(payload, rsCorrected, onPacket, onCcsdsPayload));
    }

    /// <summary>Applies the CCSDS 131.0-B-4 additive pseudo-randomizer in place (self-inverse).</summary>
    public static void ApplyCcsdsRandomizer(Span<byte> data)
    {
        if (data.Length <= CcsdsRandomizer.Length)
        {
            for (var i = 0; i < data.Length; i++)
                data[i] ^= CcsdsRandomizer[i];
            return;
        }

        byte reg = 0xFF;
        for (var i = 0; i < data.Length; i++)
        {
            byte mask = 0;
            for (var bit = 7; bit >= 0; bit--)
            {
                var outBit = reg & 1;
                mask |= (byte)(outBit << bit);
                var fb = (reg & 1) ^ ((reg >> 3) & 1) ^ ((reg >> 5) & 1) ^ ((reg >> 7) & 1);
                reg = (byte)((reg >> 1) | (fb << 7));
            }

            data[i] ^= mask;
        }
    }

    /// <summary>
    /// Encodes a 223-byte payload into a complete CCSDS CADU (<c>0x1ACFFC1D</c> ASM + optional randomizer +
    /// RS(255,223) parity in dual or conventional basis), with optional differential precoding.
    /// </summary>
    public static byte[] EncodeCcsdsFrame(
        ReadOnlySpan<byte> payload223,
        bool useDualBasis = true,
        bool applyRandomizer = true,
        bool differentialEncode = false,
        int preambleBytes = 8)
    {
        if (payload223.Length != Interleave1PayloadBytes)
            throw new ArgumentException($"CCSDS payload must be {Interleave1PayloadBytes} bytes.", nameof(payload223));

        var cadu = new byte[preambleBytes + 4 + Interleave1FrameBytes];
        cadu.AsSpan(0, preambleBytes).Fill(0x55);
        BinaryPrimitives.WriteUInt32BigEndian(cadu.AsSpan(preambleBytes, 4), AttachedSyncMarker);

        var body = cadu.AsSpan(preambleBytes + 4, Interleave1FrameBytes);
        payload223.CopyTo(body);
        if (useDualBasis)
            CcsdsReedSolomon255.EncodeDualBasis(body[..Interleave1PayloadBytes], body[Interleave1PayloadBytes..]);
        else
            CcsdsReedSolomon255.Encode(body[..Interleave1PayloadBytes], body[Interleave1PayloadBytes..]);

        if (applyRandomizer)
            ApplyCcsdsRandomizer(body);

        if (differentialEncode)
        {
            var prev = 0;
            for (var i = 0; i < cadu.Length; i++)
            {
                byte encoded = 0;
                for (var bit = 7; bit >= 0; bit--)
                {
                    var plain = (cadu[i] >> bit) & 1;
                    prev ^= plain;
                    encoded |= (byte)(prev << bit);
                }

                cadu[i] = encoded;
            }
        }

        return cadu;
    }

    private void HandleCcsdsPayload(
        byte[] payload,
        int rsCorrected,
        Action<SsdvPacket> onPacket,
        Action<byte[]>? onCcsdsPayload)
    {
        ValidCcsdsFramesCount++;
        TotalRsCorrectedBytes += rsCorrected;
        onCcsdsPayload?.Invoke(payload);

        // 1) Direct 218-byte Longjiang-2 / ASRTU SSDV packet inside a 223-byte CCSDS frame (at offset 0 or 5).
        if (payload.Length >= 218 && payload.Length <= Interleave1PayloadBytes)
        {
            if (SsdvErasureFecCodec.TryConvertLongjiang2ToStandardPacket(payload.AsSpan(0, 218), "AO123", out var lj0)
                && lj0 is not null)
            {
                onPacket(lj0);
                return;
            }

            if (payload.Length >= 223
                && SsdvErasureFecCodec.TryConvertLongjiang2ToStandardPacket(payload.AsSpan(5, 218), "AO123", out var lj5)
                && lj5 is not null)
            {
                onPacket(lj5);
                return;
            }
        }

        // 2) Streaming standard 256-byte SSDV packets across consecutive interleave-1 (223 B) or
        //    interleave-5 (1115 B) CCSDS frames, always retaining trailing partial packet bytes.
        HashSet<ulong>? emittedThisPayload = null;
        _streamBuffer.AddRange(payload);
        if (_streamBuffer.Count >= SsdvPacket.StandardPacketSize)
        {
            var span = _streamBuffer.ToArray();
            var found = new List<SsdvPacket>();
            SsdvPacketParser.ExtractPackets(span, found, out var consumedBytes);
            if (found.Count > 0)
            {
                emittedThisPayload = new HashSet<ulong>(found.Count);
                foreach (var pkt in found)
                {
                    emittedThisPayload.Add(ComputePacketHash(pkt.RawBytes));
                    onPacket(pkt);
                }

                if (consumedBytes > 0)
                    _streamBuffer.RemoveRange(0, consumedBytes);
            }
            else
            {
                var maxKeep = Math.Max(2048, payload.Length + SsdvPacket.StandardPacketSize);
                if (_streamBuffer.Count > maxKeep)
                    _streamBuffer.RemoveRange(0, _streamBuffer.Count - SsdvPacket.StandardPacketSize);
            }
        }

        // 3) Always feed the KISS accumulator for CCSDS TM frames (ASRTU-1 / BY70-4 "TM short KISS")
        //    so multi-frame KISS streams are never dropped even if raw scanning matched a packet.
        var tmData = payload.Length > 6 && (payload[0] & 0xC0) == 0 ? payload.AsSpan(6) : payload.AsSpan();
        _kiss.PushBytes(tmData, kissFrame => ExtractFromKissFrame(kissFrame, pkt =>
        {
            if (emittedThisPayload is not null && emittedThisPayload.Contains(ComputePacketHash(pkt.RawBytes)))
                return;
            onPacket(pkt);
        }));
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

    private static void ExtractFromKissFrame(ReadOnlySpan<byte> kissFrame, Action<SsdvPacket> onPacket)
    {
        if (kissFrame.Length < SsdvPacketParser.MinNoFecPacketSize)
            return;

        if (SsdvPacketParser.TryParsePacket(kissFrame, out var direct) && direct is not null)
        {
            onPacket(direct);
            return;
        }

        if (kissFrame.Length == 218
            && SsdvErasureFecCodec.TryConvertLongjiang2ToStandardPacket(kissFrame, "AO123", out var lj2)
            && lj2 is not null)
        {
            onPacket(lj2);
            return;
        }

        var extracted = new List<SsdvPacket>();
        SsdvPacketParser.ExtractPackets(kissFrame, extracted);
        foreach (var pkt in extracted)
            onPacket(pkt);
    }

    private static bool TryDecodeInterleave1(
        ReadOnlySpan<byte> raw255,
        out byte[] payload223,
        out int corrected)
    {
        // Try standard CCSDS randomized (dual basis, then conventional basis), then unrandomized.
        if (TryDecodeRs255Variant(raw255, derandomize: true, dualBasis: true, out payload223, out corrected))
            return true;
        if (TryDecodeRs255Variant(raw255, derandomize: true, dualBasis: false, out payload223, out corrected))
            return true;
        if (TryDecodeRs255Variant(raw255, derandomize: false, dualBasis: true, out payload223, out corrected))
            return true;
        if (TryDecodeRs255Variant(raw255, derandomize: false, dualBasis: false, out payload223, out corrected))
            return true;

        payload223 = [];
        corrected = 0;
        return false;
    }

    private static bool TryDecodeRs255Variant(
        ReadOnlySpan<byte> raw255,
        bool derandomize,
        bool dualBasis,
        out byte[] payload223,
        out int corrected)
    {
        Span<byte> buf = stackalloc byte[Interleave1FrameBytes];
        raw255.CopyTo(buf);
        if (derandomize)
            ApplyCcsdsRandomizer(buf);

        var errs = dualBasis
            ? CcsdsReedSolomon255.DecodeDualBasis(buf)
            : CcsdsReedSolomon255.Decode(buf);
        if (errs < 0)
        {
            payload223 = [];
            corrected = 0;
            return false;
        }

        payload223 = buf[..Interleave1PayloadBytes].ToArray();
        corrected = errs;
        return true;
    }

    private static bool TryDecodeInterleave5(
        ReadOnlySpan<byte> raw1275,
        out byte[] payload1115,
        out int totalCorrected)
    {
        Span<byte> codeword = stackalloc byte[Interleave1FrameBytes];
        foreach (var dualBasis in new[] { true, false })
        {
            var work = raw1275.ToArray();
            ApplyCcsdsRandomizer(work);

            var outBuf = new byte[Interleave5PayloadBytes];
            var sumErrs = 0;
            var allOk = true;

            for (var branch = 0; branch < 5; branch++)
            {
                for (var j = 0; j < Interleave1FrameBytes; j++)
                    codeword[j] = work[j * 5 + branch];

                var errs = dualBasis
                    ? CcsdsReedSolomon255.DecodeDualBasis(codeword)
                    : CcsdsReedSolomon255.Decode(codeword);
                if (errs < 0)
                {
                    allOk = false;
                    break;
                }

                sumErrs += errs;
                for (var j = 0; j < Interleave1PayloadBytes; j++)
                    outBuf[j * 5 + branch] = codeword[j];
            }

            if (allOk)
            {
                payload1115 = outBuf;
                totalCorrected = sumErrs;
                return true;
            }
        }

        payload1115 = [];
        totalCorrected = 0;
        return false;
    }

    private static byte[] BuildCcsdsRandomizer(int length)
    {
        var table = new byte[length];
        byte reg = 0xFF;
        for (var i = 0; i < length; i++)
        {
            byte mask = 0;
            for (var bit = 7; bit >= 0; bit--)
            {
                var outBit = reg & 1;
                mask |= (byte)(outBit << bit);
                var fb = (reg & 1) ^ ((reg >> 3) & 1) ^ ((reg >> 5) & 1) ^ ((reg >> 7) & 1);
                reg = (byte)((reg >> 1) | (fb << 7));
            }

            table[i] = mask;
        }

        return table;
    }

    private sealed class BitStreamBranch(int maxSyncBitErrors)
    {
        private readonly List<Candidate> _candidates = new(MaxActiveCandidates);
        private uint _shiftReg;
        private int _bits;

        public void Reset()
        {
            _candidates.Clear();
            _shiftReg = 0;
            _bits = 0;
        }

        public void PushBit(int bit, Action<byte[], int> onValidPayload)
        {
            var b = (uint)(bit & 1);
            for (var i = _candidates.Count - 1; i >= 0; i--)
            {
                var c = _candidates[i];
                var eff = c.Inverted ? (b ^ 1u) : b;
                c.CurrentByte = (byte)(((uint)c.CurrentByte << 1) | eff);
                c.BitInByte++;
                if (c.BitInByte < 8)
                    continue;

                c.Buffer[c.ByteIndex++] = c.CurrentByte;
                c.CurrentByte = 0;
                c.BitInByte = 0;

                if (c.ByteIndex == Interleave1FrameBytes)
                {
                    if (TryDecodeInterleave1(c.Buffer.AsSpan(0, Interleave1FrameBytes), out var p1, out var e1))
                    {
                        // Always keep the candidate alive through Interleave5FrameBytes:
                        // an interleave-5 frame whose first 255 bytes are all-zero (or coincide with a valid
                        // RS(255,223) codeword) also passes interleave-1 here with e1 == 0.
                        if (IsAllZero(p1))
                            c.DeferredAllZeroInterleave1 = (p1, e1);
                        else
                            onValidPayload(p1, e1);
                    }
                }

                if (c.ByteIndex == Interleave5FrameBytes)
                {
                    _candidates.RemoveAt(i);
                    if (TryDecodeInterleave5(c.Buffer.AsSpan(0, Interleave5FrameBytes), out var p5, out var e5))
                        onValidPayload(p5, e5);
                    else if (c.DeferredAllZeroInterleave1 is { } deferred)
                        onValidPayload(deferred.Payload, deferred.Errors);
                }
            }

            _shiftReg = (_shiftReg << 1) | b;
            if (_bits < 32)
            {
                _bits++;
                if (_bits < 32)
                    return;
            }

            if (BitOperations.PopCount(_shiftReg ^ AttachedSyncMarker) <= maxSyncBitErrors)
            {
                StartCandidate(inverted: false);
                return;
            }

            if (BitOperations.PopCount(_shiftReg ^ AttachedSyncMarkerInverted) <= maxSyncBitErrors)
                StartCandidate(inverted: true);
        }

        private void StartCandidate(bool inverted)
        {
            if (_candidates.Count >= MaxActiveCandidates)
                _candidates.RemoveAt(0);
            _candidates.Add(new Candidate(inverted));
        }

        private static bool IsAllZero(ReadOnlySpan<byte> data)
        {
            foreach (var b in data)
            {
                if (b != 0)
                    return false;
            }

            return true;
        }

        private sealed class Candidate(bool inverted)
        {
            public bool Inverted { get; } = inverted;
            public byte[] Buffer { get; } = new byte[Interleave5FrameBytes];
            public int ByteIndex;
            public byte CurrentByte;
            public int BitInByte;
            public (byte[] Payload, int Errors)? DeferredAllZeroInterleave1;
        }
    }

    /// <summary>Minimal KISS (FEND=0xC0, FESC=0xDB, TFEND=0xDC, TFESC=0xDD) accumulator for TM-KISS frames.</summary>
    private sealed class KissAccumulator
    {
        private const byte Fend = 0xC0;
        private const byte Fesc = 0xDB;
        private const byte Tfend = 0xDC;
        private const byte Tfesc = 0xDD;
        private const int MaxFrameBytes = 1024;

        private readonly List<byte> _frame = new(300);
        private bool _inFrame;
        private bool _escaped;

        public void Reset()
        {
            _frame.Clear();
            _inFrame = false;
            _escaped = false;
        }

        public void PushBytes(ReadOnlySpan<byte> bytes, Action<ReadOnlySpan<byte>> onFrame)
        {
            foreach (var b in bytes)
            {
                if (b == Fend)
                {
                    if (_inFrame && _frame.Count > 1)
                    {
                        // Strip leading KISS command byte (0x00 for data frame on port 0).
                        var data = _frame[0] == 0x00 ? _frame.ToArray().AsSpan(1) : _frame.ToArray().AsSpan();
                        onFrame(data);
                    }

                    _frame.Clear();
                    _inFrame = true;
                    _escaped = false;
                    continue;
                }

                if (!_inFrame)
                    continue;

                if (_escaped)
                {
                    _escaped = false;
                    if (b == Tfend)
                        _frame.Add(Fend);
                    else if (b == Tfesc)
                        _frame.Add(Fesc);
                    else
                        _frame.Add(b);
                }
                else if (b == Fesc)
                {
                    _escaped = true;
                }
                else
                {
                    _frame.Add(b);
                }

                if (_frame.Count > MaxFrameBytes)
                {
                    _frame.Clear();
                    _inFrame = false;
                }
            }
        }
    }
}
