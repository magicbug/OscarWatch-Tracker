using System.Numerics;
using OscarWatch.Core.Ssdv.Fec;

namespace OscarWatch.Core.Ssdv.Framing;

/// <summary>IL2P payload block geometry (large blocks precede small blocks on the air).</summary>
public readonly record struct Il2pPayloadLayout(
    int PayloadByteCount,
    int BlockCount,
    int LargeBlockCount,
    int LargeBlockSize,
    int SmallBlockCount,
    int SmallBlockSize,
    int ParityPerBlock,
    int EncodedBytes);

/// <summary>Decoded IL2P frame payload and FEC metadata.</summary>
public sealed record Il2pDecodedFrame(
    byte[] Header,
    byte[] Payload,
    int HeaderType,
    bool MaxFec,
    int SymbolsCorrected);

/// <summary>
/// IL2P (Improved Layer 2 Protocol) scrambler, header/payload block codec, and streaming
/// NRZ bit deframer matching Dire Wolf (<c>il2p_scramble.c</c>, <c>il2p_header.c</c>,
/// <c>il2p_payload.c</c>) for IO-86 / <c>ssdv2sat</c> 1200 AFSK SSDV transmissions.
/// </summary>
public static class Il2pCodec
{
    public const uint SyncWord = 0xF15E48u;
    public const uint InvertedSyncWord = (~SyncWord) & 0xFFFFFFu;
    public const int HeaderDataSize = 13;
    public const int HeaderParitySize = 2;
    public const int HeaderEncodedSize = HeaderDataSize + HeaderParitySize; // 15
    public const int MaxPayloadSize = 1023;

    private const int InitTxLfsr = 0x00F;
    private const int InitRxLfsr = 0x1F0;

    /// <summary>Scrambles a block prior to RS parity generation (matches Dire Wolf <c>il2p_scramble_block</c>).</summary>
    public static void ScrambleBlock(ReadOnlySpan<byte> input, Span<byte> output)
    {
        if (output.Length < input.Length)
            throw new ArgumentException("Output span is too short.", nameof(output));

        output[..input.Length].Clear();
        var state = InitTxLfsr;
        var skipping = true;
        var ob = 0;
        var om = 0x80;

        for (var ib = 0; ib < input.Length; ib++)
        {
            for (var im = 0x80; im != 0; im >>= 1)
            {
                var bit = (input[ib] & im) != 0 ? 1 : 0;
                var s = ScrambleBit(bit, ref state);
                if (ib == 0 && im == 0x04)
                    skipping = false;

                if (!skipping)
                {
                    if (s != 0)
                        output[ob] |= (byte)om;
                    om >>= 1;
                    if (om == 0)
                    {
                        om = 0x80;
                        ob++;
                    }
                }
            }
        }

        // Flush final 5 bits of LFSR delay.
        var flushState = state;
        for (var n = 0; n < 5; n++)
        {
            var s = ScrambleBit(0, ref flushState);
            if (s != 0)
                output[ob] |= (byte)om;
            om >>= 1;
            if (om == 0)
            {
                om = 0x80;
                ob++;
            }
        }
    }

    /// <summary>Descrambles a block after RS error correction (matches Dire Wolf <c>il2p_descramble_block</c>).</summary>
    public static void DescrambleBlock(ReadOnlySpan<byte> input, Span<byte> output)
    {
        if (output.Length < input.Length)
            throw new ArgumentException("Output span is too short.", nameof(output));

        output[..input.Length].Clear();
        var state = InitRxLfsr;

        for (var b = 0; b < input.Length; b++)
        {
            for (var m = 0x80; m != 0; m >>= 1)
            {
                var bit = (input[b] & m) != 0 ? 1 : 0;
                if (DescrambleBit(bit, ref state) != 0)
                    output[b] |= (byte)m;
            }
        }
    }

    public static bool TryComputePayloadLayout(int payloadSize, bool maxFec, out Il2pPayloadLayout layout)
    {
        layout = default;
        if (payloadSize < 0 || payloadSize > MaxPayloadSize)
            return false;

        if (payloadSize == 0)
        {
            layout = new Il2pPayloadLayout(0, 0, 0, 0, 0, 0, 0, 0);
            return true;
        }

        int blockCount;
        int parityPerBlock;
        if (maxFec)
        {
            blockCount = (payloadSize + 238) / 239;
            parityPerBlock = 16;
        }
        else
        {
            blockCount = (payloadSize + 246) / 247;
            var smallTemp = payloadSize / blockCount;
            parityPerBlock = smallTemp switch
            {
                <= 61 => 2,
                <= 123 => 4,
                <= 185 => 6,
                <= 247 => 8,
                _ => -1
            };
            if (parityPerBlock < 0)
                return false;
        }

        var smallSize = payloadSize / blockCount;
        var largeSize = smallSize + 1;
        var largeCount = payloadSize - (blockCount * smallSize);
        var smallCount = blockCount - largeCount;
        var encoded = smallCount * (smallSize + parityPerBlock) + largeCount * (largeSize + parityPerBlock);

        layout = new Il2pPayloadLayout(
            payloadSize,
            blockCount,
            largeCount,
            largeSize,
            smallCount,
            smallSize,
            parityPerBlock,
            encoded);
        return true;
    }

    public static (int PayloadSize, int HeaderType, bool MaxFec) ParseHeaderAttributes(ReadOnlySpan<byte> descrambledHeader)
    {
        var maxFec = (descrambledHeader[0] & 0x80) != 0;
        var headerType = (descrambledHeader[1] & 0x80) != 0 ? 1 : 0;
        var payloadSize = 0;
        for (var i = 2; i <= 11; i++)
        {
            payloadSize <<= 1;
            if ((descrambledHeader[i] & 0x80) != 0)
                payloadSize |= 1;
        }

        return (payloadSize, headerType, maxFec);
    }

    /// <summary>
    /// Encodes a Type 0 (transparent) IL2P frame with preamble, sync word (<c>0xF15E48</c>),
    /// scrambled+RS header, and scrambled+RS payload blocks (used by tests and loopback verification).
    /// </summary>
    public static byte[] EncodeTransparentFrame(ReadOnlySpan<byte> payload, bool maxFec = true, int preambleBytes = 4)
    {
        if (!TryComputePayloadLayout(payload.Length, maxFec, out var layout))
            throw new ArgumentOutOfRangeException(nameof(payload), $"Payload length must be 0..{MaxPayloadSize}.");

        var headerPlain = new byte[HeaderDataSize];
        if (maxFec)
            headerPlain[0] |= 0x80;
        // Header type 0 (transparent): bit 7 of byte 1 = 0.
        var sizeBits = payload.Length;
        for (var i = 11; i >= 2; i--)
        {
            if ((sizeBits & 1) != 0)
                headerPlain[i] |= 0x80;
            sizeBits >>= 1;
        }

        var headerScrambled = new byte[HeaderDataSize];
        ScrambleBlock(headerPlain, headerScrambled);
        var headerParity = new byte[HeaderParitySize];
        Il2pReedSolomon.Encode(headerScrambled, headerParity, HeaderParitySize);

        var frame = new byte[preambleBytes + 3 + HeaderEncodedSize + layout.EncodedBytes];
        var pos = 0;
        for (var i = 0; i < preambleBytes; i++)
            frame[pos++] = 0x55;

        frame[pos++] = 0xF1;
        frame[pos++] = 0x5E;
        frame[pos++] = 0x48;

        Buffer.BlockCopy(headerScrambled, 0, frame, pos, HeaderDataSize);
        pos += HeaderDataSize;
        Buffer.BlockCopy(headerParity, 0, frame, pos, HeaderParitySize);
        pos += HeaderParitySize;

        var srcOffset = 0;
        var scramBuf = new byte[255];
        var parityBuf = new byte[16];

        for (var b = 0; b < layout.LargeBlockCount; b++)
        {
            var size = layout.LargeBlockSize;
            ScrambleBlock(payload.Slice(srcOffset, size), scramBuf.AsSpan(0, size));
            Il2pReedSolomon.Encode(scramBuf.AsSpan(0, size), parityBuf.AsSpan(0, layout.ParityPerBlock), layout.ParityPerBlock);
            Buffer.BlockCopy(scramBuf, 0, frame, pos, size);
            pos += size;
            Buffer.BlockCopy(parityBuf, 0, frame, pos, layout.ParityPerBlock);
            pos += layout.ParityPerBlock;
            srcOffset += size;
        }

        for (var b = 0; b < layout.SmallBlockCount; b++)
        {
            var size = layout.SmallBlockSize;
            ScrambleBlock(payload.Slice(srcOffset, size), scramBuf.AsSpan(0, size));
            Il2pReedSolomon.Encode(scramBuf.AsSpan(0, size), parityBuf.AsSpan(0, layout.ParityPerBlock), layout.ParityPerBlock);
            Buffer.BlockCopy(scramBuf, 0, frame, pos, size);
            pos += size;
            Buffer.BlockCopy(parityBuf, 0, frame, pos, layout.ParityPerBlock);
            pos += layout.ParityPerBlock;
            srcOffset += size;
        }

        return frame;
    }

    private static int ScrambleBit(int inputBit, ref int state)
    {
        var output = ((state >> 4) ^ state) & 1;
        state = ((((inputBit ^ state) & 1) << 9) | (state ^ ((state & 1) << 4))) >> 1;
        return output;
    }

    private static int DescrambleBit(int inputBit, ref int state)
    {
        var output = (inputBit ^ state) & 1;
        state = ((state >> 1) | ((inputBit & 1) << 8)) ^ ((inputBit & 1) << 3);
        return output;
    }
}

/// <summary>
/// Streaming NRZ bit-level IL2P deframer that detects the 24-bit sync word (<c>0xF15E48</c>
/// or inverted <c>0x0EA1B7</c>, up to 1 bit error), RS-corrects and descrambles the header
/// and all payload blocks, and emits decoded <see cref="Il2pDecodedFrame"/>s.
/// </summary>
public sealed class Il2pBitDeframer
{
    private const int MaxSyncBitErrors = 1;

    private enum State { SearchingSync, ReadingHeader, ReadingPayload }

    private State _state = State.SearchingSync;
    private uint _syncShift;
    private int _syncBitsSeen;
    private bool _invertedPolarity;

    private readonly byte[] _headerBuf = new byte[Il2pCodec.HeaderEncodedSize];
    private readonly byte[] _headerPlain = new byte[Il2pCodec.HeaderDataSize];
    private readonly byte[] _payloadEncoded = new byte[Il2pCodec.MaxPayloadSize + 5 * 16];

    private int _byteIndex;
    private int _bitIndex;
    private byte _currentByte;

    private int _headerType;
    private bool _maxFec;
    private int _headerCorrected;
    private Il2pPayloadLayout _payloadLayout;

    public void Reset()
    {
        _state = State.SearchingSync;
        _syncShift = 0;
        _syncBitsSeen = 0;
        _invertedPolarity = false;
        _byteIndex = 0;
        _bitIndex = 0;
        _currentByte = 0;
    }

    /// <summary>Feeds one NRZ bit (0 or 1, MSB first) and invokes <paramref name="onFrame"/> on each valid IL2P frame.</summary>
    public void PushBit(int bit, Action<Il2pDecodedFrame> onFrame)
    {
        var b = bit != 0 ? 1u : 0u;

        if (_state == State.SearchingSync)
        {
            _syncShift = ((_syncShift << 1) | b) & 0xFFFFFFu;
            if (++_syncBitsSeen < 24)
                return;

            var normalErrors = BitOperations.PopCount(_syncShift ^ Il2pCodec.SyncWord);
            var invertedErrors = BitOperations.PopCount(_syncShift ^ Il2pCodec.InvertedSyncWord);
            if (normalErrors <= MaxSyncBitErrors)
            {
                _invertedPolarity = false;
                BeginReadingHeader();
            }
            else if (invertedErrors <= MaxSyncBitErrors)
            {
                _invertedPolarity = true;
                BeginReadingHeader();
            }

            return;
        }

        var rxBit = _invertedPolarity ? (1u - b) : b;
        _currentByte = (byte)(((uint)_currentByte << 1) | rxBit);
        if (++_bitIndex < 8)
            return;

        var completed = _currentByte;
        _currentByte = 0;
        _bitIndex = 0;

        if (_state == State.ReadingHeader)
        {
            _headerBuf[_byteIndex++] = completed;
            if (_byteIndex < Il2pCodec.HeaderEncodedSize)
                return;

            var corrected = Il2pReedSolomon.Decode(_headerBuf.AsSpan(), Il2pCodec.HeaderParitySize);
            if (corrected < 0)
            {
                Reset();
                return;
            }

            Il2pCodec.DescrambleBlock(_headerBuf.AsSpan(0, Il2pCodec.HeaderDataSize), _headerPlain);
            var (payloadSize, headerType, maxFec) = Il2pCodec.ParseHeaderAttributes(_headerPlain);
            if (!Il2pCodec.TryComputePayloadLayout(payloadSize, maxFec, out var layout))
            {
                Reset();
                return;
            }

            _headerType = headerType;
            _maxFec = maxFec;
            _headerCorrected = corrected;
            _payloadLayout = layout;

            if (layout.EncodedBytes == 0)
            {
                onFrame(new Il2pDecodedFrame(_headerPlain.ToArray(), [], _headerType, _maxFec, _headerCorrected));
                Reset();
                return;
            }

            _state = State.ReadingPayload;
            _byteIndex = 0;
            return;
        }

        // State.ReadingPayload
        _payloadEncoded[_byteIndex++] = completed;
        if (_byteIndex < _payloadLayout.EncodedBytes)
            return;

        if (TryDecodePayload(out var payload, out var payloadCorrected))
        {
            onFrame(new Il2pDecodedFrame(
                _headerPlain.ToArray(),
                payload,
                _headerType,
                _maxFec,
                _headerCorrected + payloadCorrected));
        }

        Reset();
    }

    private void BeginReadingHeader()
    {
        _state = State.ReadingHeader;
        _byteIndex = 0;
        _bitIndex = 0;
        _currentByte = 0;
    }

    private bool TryDecodePayload(out byte[] payload, out int totalCorrected)
    {
        var result = new byte[_payloadLayout.PayloadByteCount];
        totalCorrected = 0;

        var srcOffset = 0;
        var dstOffset = 0;
        var parity = _payloadLayout.ParityPerBlock;

        bool DecodeBlocks(int count, int size, ref int correctedSum)
        {
            var blockLen = size + parity;
            Span<byte> work = stackalloc byte[blockLen];
            for (var i = 0; i < count; i++)
            {
                _payloadEncoded.AsSpan(srcOffset, blockLen).CopyTo(work);
                var fixedCount = Il2pReedSolomon.Decode(work, parity);
                if (fixedCount < 0)
                    return false;

                correctedSum += fixedCount;
                Il2pCodec.DescrambleBlock(work[..size], result.AsSpan(dstOffset, size));
                srcOffset += blockLen;
                dstOffset += size;
            }

            return true;
        }

        var ok = DecodeBlocks(_payloadLayout.LargeBlockCount, _payloadLayout.LargeBlockSize, ref totalCorrected)
            && DecodeBlocks(_payloadLayout.SmallBlockCount, _payloadLayout.SmallBlockSize, ref totalCorrected);
        payload = ok ? result : [];
        return ok;
    }
}
