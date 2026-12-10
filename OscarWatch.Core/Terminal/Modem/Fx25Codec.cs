using System.Numerics;

namespace OscarWatch.Core.Terminal.Modem;

/// <summary>FX.25 Forward Error Correction operating mode (matching UZ7HO SoundModem).</summary>
public enum Fx25Mode
{
    /// <summary>Disable FX.25 correlation-tag detection and transmit.</summary>
    Off,

    /// <summary>Decode incoming FX.25 frames while transmitting standard AX.25 (default).</summary>
    RxOnly,

    /// <summary>Decode incoming FX.25 frames and wrap outgoing 1200 AFSK frames in backward-compatible FX.25.</summary>
    RxAndTx
}

/// <summary>One standard FX.25 v01.06 correlation tag and its Reed-Solomon block geometry.</summary>
public readonly record struct Fx25Tag(byte Id, ulong Value, int DataBytes, int CheckBytes)
{
    public int TotalBytes => DataBytes + CheckBytes;
}

/// <summary>
/// FX.25 v01.06 encoder and streaming bit-level decoder compatible with Direwolf and UZ7HO SoundModem.
/// Wraps a standard bit-stuffed HDLC AX.25 frame inside a Reed-Solomon codeword preceded by a 64-bit
/// correlation tag, remaining 100% backward-compatible with legacy AX.25 receivers.
/// </summary>
public static class Fx25Codec
{
    /// <summary>Standard Stensat FX.25 v01.06 correlation tags (0x01 through 0x0B).</summary>
    public static readonly Fx25Tag[] Tags =
    [
        new(0x01, 0xB74DB7DF8A532F3EUL, DataBytes: 239, CheckBytes: 16),
        new(0x02, 0x26FF60A600CC8FDEUL, DataBytes: 128, CheckBytes: 16),
        new(0x03, 0xC7DC0508F3D9B09EUL, DataBytes: 64, CheckBytes: 16),
        new(0x04, 0x8F056EB4369660EEUL, DataBytes: 32, CheckBytes: 16),
        new(0x05, 0x6E260B1AC5835FAEUL, DataBytes: 223, CheckBytes: 32),
        new(0x06, 0xFF94DC634F1CFF4EUL, DataBytes: 128, CheckBytes: 32),
        new(0x07, 0x1EB7B9CDBC09C00EUL, DataBytes: 64, CheckBytes: 32),
        new(0x08, 0xDBF869BD2DBB1776UL, DataBytes: 32, CheckBytes: 32),
        new(0x09, 0x3ADB0C13DEAE2836UL, DataBytes: 191, CheckBytes: 64),
        new(0x0A, 0xAB69DB6A543188D6UL, DataBytes: 128, CheckBytes: 64),
        new(0x0B, 0x4A4ABEC4A724B796UL, DataBytes: 64, CheckBytes: 64),
    ];

    /// <summary>Maximum Hamming distance allowed when matching a 64-bit correlation tag (matches Direwolf/UZ7HO).</summary>
    public const int MaxTagBitErrors = 6;

    /// <summary>
    /// Selects the shortest FX.25 tag that fits <paramref name="payloadBytes"/> with <paramref name="checkBytes"/>
    /// parity bytes (16, 32, or 64), or null if the frame is too large for FX.25.
    /// </summary>
    public static Fx25Tag? SelectTag(int payloadBytes, int checkBytes = 16)
    {
        Fx25Tag? best = null;
        foreach (var tag in Tags)
        {
            if (tag.CheckBytes != checkBytes || tag.DataBytes < payloadBytes)
                continue;
            if (best is null || tag.DataBytes < best.Value.DataBytes)
                best = tag;
        }

        return best;
    }

    /// <summary>
    /// Encodes one AX.25 frame (without FCS) into FX.25 pre-NRZI bits: 64-bit correlation tag followed by
    /// the K data bytes (HDLC-framed, bit-stuffed, padded with 0x7E flags) and T Reed-Solomon check bytes,
    /// all LSB-first without outer bit-stuffing. Returns null if the stuffed frame exceeds the largest RS block.
    /// </summary>
    public static List<bool>? EncodeFrameBits(byte[] ax25Frame, int checkBytes = 16)
    {
        var hdlcBits = HdlcEncoder.EncodeBits([ax25Frame], preambleFlags: 1, tailFlags: 1);
        var payloadBytes = (hdlcBits.Count + 7) / 8;
        if (SelectTag(payloadBytes, checkBytes) is not { } tag)
            return null;

        var block = new byte[tag.TotalBytes];
        // Pack bit-stuffed HDLC bits LSB-first into the K data bytes, then pad remaining bits/bytes with 0x7E.
        for (var i = 0; i < hdlcBits.Count; i++)
        {
            if (hdlcBits[i])
                block[i >> 3] |= (byte)(1 << (i & 7));
        }

        // Fill any partial final byte with the corresponding bits of 0x7E, then full 0x7E pad bytes.
        var rem = hdlcBits.Count & 7;
        var nextByte = hdlcBits.Count >> 3;
        if (rem != 0)
        {
            for (var b = rem; b < 8; b++)
            {
                if (((HdlcEncoder.Flag >> (b - rem)) & 1) != 0)
                    block[nextByte] |= (byte)(1 << b);
            }

            nextByte++;
        }

        for (var i = nextByte; i < tag.DataBytes; i++)
            block[i] = HdlcEncoder.Flag;

        ReedSolomon.Encode(block.AsSpan(0, tag.DataBytes), block.AsSpan(tag.DataBytes, tag.CheckBytes), tag.CheckBytes);

        var bits = new List<bool>(64 + block.Length * 8);
        for (var i = 0; i < 64; i++)
            bits.Add(((tag.Value >> i) & 1UL) != 0);

        foreach (var b in block)
        {
            for (var bit = 0; bit < 8; bit++)
                bits.Add(((b >> bit) & 1) != 0);
        }

        return bits;
    }

    /// <summary>
    /// Encodes one or more AX.25 frames into a complete pre-NRZI bit stream (TXDELAY flags, each frame wrapped
    /// in FX.25 with fallback to standard HDLC if a frame is too long for FX.25, then TXTAIL flags).
    /// </summary>
    public static List<bool> EncodeTransmissionBits(
        IEnumerable<byte[]> ax25Frames,
        int preambleFlags,
        int tailFlags,
        int checkBytes = 16,
        bool leadingFlags = true)
    {
        var bits = new List<bool>(4096);
        if (leadingFlags)
            bits.AddRange(HdlcEncoder.FlagBits(Math.Max(1, preambleFlags)));

        foreach (var frame in ax25Frames)
        {
            if (EncodeFrameBits(frame, checkBytes) is { } fxBits)
            {
                bits.AddRange(fxBits);
                bits.AddRange(HdlcEncoder.FlagBits(1));
            }
            else
            {
                bits.AddRange(HdlcEncoder.EncodeBits([frame], preambleFlags: 1, tailFlags: 1));
            }
        }

        if (tailFlags > 1)
            bits.AddRange(HdlcEncoder.FlagBits(tailFlags - 1));

        return bits;
    }

    /// <summary>Extracts and validates the inner AX.25 frame from a decoded FX.25 data block.</summary>
    internal static byte[]? ExtractInnerAx25(ReadOnlySpan<byte> dataBlock)
    {
        var hdlc = new HdlcDecoder();
        foreach (var b in dataBlock)
        {
            for (var bit = 0; bit < 8; bit++)
            {
                var candidate = hdlc.PushBit(((b >> bit) & 1) != 0);
                if (candidate is not null && Fcs16.Check(candidate))
                {
                    var ax25 = candidate.AsSpan(0, candidate.Length - 2);
                    if (Ax25Frame.TryParse(ax25, out _))
                        return ax25.ToArray();
                }
            }
        }

        return null;
    }
}

/// <summary>
/// Streaming bit-level FX.25 receiver for one slicer path. Watches the NRZI-decoded bit stream for any
/// of the 11 standard 64-bit correlation tags (tolerating up to <see cref="Fx25Codec.MaxTagBitErrors"/>
/// bit errors), collects the Reed-Solomon block, corrects byte errors, and emits the inner AX.25 frame.
/// </summary>
public sealed class Fx25Decoder
{
    private ulong _window;
    private int _bitsSeen;
    private Fx25Tag _activeTag;
    private bool _collecting;
    private readonly byte[] _block = new byte[255];
    private int _bitIndex;

    public void Reset()
    {
        _window = 0;
        _bitsSeen = 0;
        _collecting = false;
        _bitIndex = 0;
    }

    /// <summary>
    /// Pushes one NRZI-decoded bit. Returns the recovered AX.25 frame (without FCS) and RS error count
    /// when a valid FX.25 block completes, or null otherwise.
    /// </summary>
    public byte[]? PushBit(bool bit, out int correctedBytes)
    {
        correctedBytes = 0;
        _window = (_window >> 1) | (bit ? (1UL << 63) : 0UL);
        if (_bitsSeen < 64)
            _bitsSeen++;

        if (_collecting)
        {
            var byteIdx = _bitIndex >> 3;
            var bitPos = _bitIndex & 7;
            if (bitPos == 0)
                _block[byteIdx] = 0;
            if (bit)
                _block[byteIdx] |= (byte)(1 << bitPos);

            _bitIndex++;
            if (_bitIndex >= _activeTag.TotalBytes * 8)
            {
                _collecting = false;
                var span = _block.AsSpan(0, _activeTag.TotalBytes);
                var errors = ReedSolomon.Decode(span, _activeTag.CheckBytes);
                if (errors >= 0)
                {
                    var ax25 = Fx25Codec.ExtractInnerAx25(span[.._activeTag.DataBytes]);
                    if (ax25 is not null)
                    {
                        correctedBytes = errors;
                        return ax25;
                    }
                }
            }

            return null;
        }

        if (_bitsSeen < 64)
            return null;

        foreach (var tag in Fx25Codec.Tags)
        {
            if (BitOperations.PopCount(_window ^ tag.Value) <= Fx25Codec.MaxTagBitErrors)
            {
                _activeTag = tag;
                _collecting = true;
                _bitIndex = 0;
                break;
            }
        }

        return null;
    }
}
