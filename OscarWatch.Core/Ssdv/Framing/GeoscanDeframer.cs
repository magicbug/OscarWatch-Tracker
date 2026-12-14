using System.Buffers.Binary;
using System.Numerics;

namespace OscarWatch.Core.Ssdv.Framing;

/// <summary>
/// Streaming deframer and progressive JPEG image reassembler for the Geoscan 9k6 GFSK family
/// (Geoscan-Edelveis, StratoSat-TK1, 239Alferov, Geoscan-1..6).
/// Implements the TI CC1101/CC1125 physical framing (<c>0x930B51DE</c> sync word, PN9 additive
/// whitening <c>x^9 + x^5 + 1</c> seed <c>0x1FF</c>, and CRC-16/CC11xx <c>0x8005</c> init <c>0xFFFF</c>)
/// plus both Geoscan v1 (66-byte frame, <c>0x0901/0x0905/0x0920</c>) and Geoscan v2 (74-byte frame,
/// <c>0x6F6B6F31</c> marker) JPEG chunk reassembly.
/// </summary>
public sealed class GeoscanDeframer
{
    public const uint SyncWord = 0x930B51DEu;
    public const uint SyncWordInverted = ~SyncWord;

    public const int FrameSizeV1 = 66; // 64-byte payload + 2-byte CRC-16/CC11xx
    public const int FrameSizeV2 = 74; // 72-byte payload + 2-byte CRC-16/CC11xx
    public const uint MarkerV2Image = 0x6F6B6F31u;

    private const int MaxActiveCandidates = 6;
    private const int MaxImageSizeBytes = 2 * 1024 * 1024;
    private const int MaxTrackedImages = 8;

    private static readonly byte[] Pn9Table = BuildPn9Table(256);

    private readonly int _maxSyncBitErrors;
    private readonly List<CandidateCapture> _candidates = new(MaxActiveCandidates);
    private readonly Dictionary<(byte SatNum, int FileId), GeoscanImageBuffer> _images = new();
    private readonly Dictionary<byte, int> _v1ImageSeqBySat = new();
    private long _imageTouchSeq;
    private uint _shiftReg;
    private int _bitsReceived;

    public GeoscanDeframer(int maxSyncBitErrors = 2)
    {
        _maxSyncBitErrors = Math.Clamp(maxSyncBitErrors, 0, 4);
    }

    public int ValidFramesCount { get; private set; }
    public int ImageChunksCount { get; private set; }

    public void Reset()
    {
        _shiftReg = 0;
        _bitsReceived = 0;
        _candidates.Clear();
        _images.Clear();
        _v1ImageSeqBySat.Clear();
        _imageTouchSeq = 0;
        ValidFramesCount = 0;
        ImageChunksCount = 0;
    }

    /// <summary>Feeds one hard NRZ bit (0 or 1) from the 9600-baud clock recovery loop.</summary>
    public void PushBit(int bit, Action<SsdvRawJpegFrame>? onRawJpeg, Action<byte[]>? onValidFrame = null)
    {
        var b = (uint)(bit & 1);

        // Advance active frame candidates first (bits arriving immediately after a matched sync word).
        for (var i = _candidates.Count - 1; i >= 0; i--)
        {
            var c = _candidates[i];
            var effectiveBit = c.Inverted ? (b ^ 1u) : b;
            c.CurrentByte = (byte)(((uint)c.CurrentByte << 1) | effectiveBit);
            c.BitInByte++;

            if (c.BitInByte < 8)
                continue;

            c.Buffer[c.ByteIndex++] = c.CurrentByte;
            c.CurrentByte = 0;
            c.BitInByte = 0;

            if (c.ByteIndex == FrameSizeV1)
            {
                if (TryValidateCandidate(c.Buffer.AsSpan(0, FrameSizeV1), out var payloadV1))
                {
                    _candidates.RemoveAt(i);
                    HandleValidFrame(payloadV1, onRawJpeg, onValidFrame);
                    continue;
                }
            }

            if (c.ByteIndex == FrameSizeV2)
            {
                _candidates.RemoveAt(i);
                if (TryValidateCandidate(c.Buffer.AsSpan(0, FrameSizeV2), out var payloadV2))
                    HandleValidFrame(payloadV2, onRawJpeg, onValidFrame);
            }
        }

        _shiftReg = (_shiftReg << 1) | b;
        if (_bitsReceived < 32)
        {
            _bitsReceived++;
            if (_bitsReceived < 32)
                return;
        }

        var normalDist = BitOperations.PopCount(_shiftReg ^ SyncWord);
        if (normalDist <= _maxSyncBitErrors)
        {
            StartCandidate(inverted: false);
            return;
        }

        var invDist = BitOperations.PopCount(_shiftReg ^ SyncWordInverted);
        if (invDist <= _maxSyncBitErrors)
            StartCandidate(inverted: true);
    }

    /// <summary>Feeds packed bytes MSB-first (useful for offline testing and raw bitstream ingestion).</summary>
    public void PushBytesMsbFirst(
        ReadOnlySpan<byte> wireBytes,
        Action<SsdvRawJpegFrame>? onRawJpeg,
        Action<byte[]>? onValidFrame = null)
    {
        foreach (var value in wireBytes)
        {
            for (var bit = 7; bit >= 0; bit--)
                PushBit((value >> bit) & 1, onRawJpeg, onValidFrame);
        }
    }

    /// <summary>Processes an already-deframed, CRC-verified Geoscan payload (64 or 72 bytes).</summary>
    public bool ProcessValidatedPayload(ReadOnlySpan<byte> payload, Action<SsdvRawJpegFrame>? onRawJpeg)
    {
        if (payload.Length < 16)
            return false;

        // Try Geoscan v2 format first (Geoscan-2/4/5, 239Alferov, InnoSat, etc.)
        if (TryParseV2ImageChunk(payload, out var satV2, out var fnumV2, out var offsetV2, out var dataV2))
        {
            ImageChunksCount++;
            IngestImageChunk(satV2, fnumV2, offsetV2, dataV2, isStarter: false, onRawJpeg);
            return true;
        }

        // Fall back to Geoscan v1 format (Geoscan-Edelveis, StratoSat-TK1, and reserved0 == 0x98).
        if (TryParseV1ImageChunk(payload, out var satV1, out var isStarter, out var offsetV1, out var dataV1))
        {
            ImageChunksCount++;
            IngestImageChunk(satV1, -1, offsetV1, dataV1, isStarter, onRawJpeg);
            return true;
        }

        return false;
    }

    /// <summary>Applies TI CC1101/CC1125 PN9 whitening/de-whitening in place (self-inverse).</summary>
    public static void ApplyPn9(Span<byte> data)
    {
        if (data.Length <= Pn9Table.Length)
        {
            for (var i = 0; i < data.Length; i++)
                data[i] ^= Pn9Table[i];
            return;
        }

        var lfsr = 0x1FF;
        for (var i = 0; i < data.Length; i++)
        {
            byte mask = 0;
            for (var bit = 0; bit < 8; bit++)
            {
                var outBit = lfsr & 1;
                mask |= (byte)(outBit << bit);
                var fb = (lfsr & 1) ^ ((lfsr >> 5) & 1);
                lfsr = (lfsr >> 1) | (fb << 8);
            }

            data[i] ^= mask;
        }
    }

    /// <summary>
    /// Computes TI CC11xx hardware CRC-16 (<c>poly = 0x8005</c>, <c>init = 0xFFFF</c>, MSB-first,
    /// no reflection, final XOR <c>0x0000</c>), matching <c>gr-satellites</c> <c>crc16_cc11xx</c>.
    /// </summary>
    public static ushort ComputeCrc16Cc11xx(ReadOnlySpan<byte> data)
    {
        ushort crc = 0xFFFF;
        foreach (var b in data)
        {
            crc ^= (ushort)(b << 8);
            for (var i = 0; i < 8; i++)
                crc = (crc & 0x8000) != 0 ? (ushort)((crc << 1) ^ 0x8005) : (ushort)(crc << 1);
        }

        return crc;
    }

    /// <summary>Verifies a trailing big-endian CC11xx CRC-16 on <paramref name="frameWithCrc"/>.</summary>
    public static bool VerifyCrc16Cc11xx(ReadOnlySpan<byte> frameWithCrc)
    {
        if (frameWithCrc.Length < 3)
            return false;

        var expected = BinaryPrimitives.ReadUInt16BigEndian(frameWithCrc[^2..]);
        var actual = ComputeCrc16Cc11xx(frameWithCrc[..^2]);
        return actual == expected;
    }

    /// <summary>
    /// Encodes a Geoscan payload into a complete on-air byte sequence:
    /// preamble (<c>0xAA</c> bytes) + 4-byte sync word (<c>0x930B51DE</c>) + PN9-whitened (payload + big-endian CRC-16).
    /// </summary>
    public static byte[] EncodeFrame(ReadOnlySpan<byte> payload, int preambleBytes = 8)
    {
        if (payload.Length != FrameSizeV1 - 2 && payload.Length != FrameSizeV2 - 2)
            throw new ArgumentException($"Geoscan payload must be {FrameSizeV1 - 2} or {FrameSizeV2 - 2} bytes.", nameof(payload));

        var frameLen = payload.Length + 2;
        var output = new byte[preambleBytes + 4 + frameLen];
        output.AsSpan(0, preambleBytes).Fill(0xAA);
        BinaryPrimitives.WriteUInt32BigEndian(output.AsSpan(preambleBytes, 4), SyncWord);

        var body = output.AsSpan(preambleBytes + 4, frameLen);
        payload.CopyTo(body);
        var crc = ComputeCrc16Cc11xx(payload);
        BinaryPrimitives.WriteUInt16BigEndian(body[^2..], crc);
        ApplyPn9(body);
        return output;
    }

    /// <summary>Builds a 72-byte Geoscan v2 image chunk payload (for tests and simulation).</summary>
    public static byte[] BuildV2ImagePayload(byte satNum, ushort fileNum, uint offset, ReadOnlySpan<byte> jpegChunk)
    {
        var payload = new byte[FrameSizeV2 - 2];
        payload[0] = satNum;
        payload[1] = 0x00;
        payload[2] = (byte)Math.Min(54, jpegChunk.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(5, 4), MarkerV2Image);
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(9, 4), offset);
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(13, 2), fileNum);
        jpegChunk[..Math.Min(54, jpegChunk.Length)].CopyTo(payload.AsSpan(15));
        return payload;
    }

    /// <summary>Builds a 64-byte Geoscan v1 image chunk payload (for tests and simulation).</summary>
    public static byte[] BuildV1ImagePayload(
        byte satNum,
        ushort messageType,
        uint offset,
        ReadOnlySpan<byte> jpegChunk)
    {
        var payload = new byte[FrameSizeV1 - 2];
        var chunkLen = Math.Min(56, jpegChunk.Length);
        payload[0] = satNum;
        payload[1] = 0x00;
        payload[2] = (byte)(chunkLen + 6);
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(3, 2), messageType);
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(5, 2), (ushort)(offset & 0xFFFF));
        payload[7] = (byte)((offset >> 16) & 0xFF);
        jpegChunk[..chunkLen].CopyTo(payload.AsSpan(8));
        return payload;
    }

    private void StartCandidate(bool inverted)
    {
        if (_candidates.Count >= MaxActiveCandidates)
            _candidates.RemoveAt(0);
        _candidates.Add(new CandidateCapture(inverted));
    }

    private static bool TryValidateCandidate(ReadOnlySpan<byte> whitenedFrame, out byte[] payload)
    {
        Span<byte> decoded = stackalloc byte[FrameSizeV2];
        var slice = decoded[..whitenedFrame.Length];
        whitenedFrame.CopyTo(slice);
        ApplyPn9(slice);

        if (!VerifyCrc16Cc11xx(slice))
        {
            payload = [];
            return false;
        }

        payload = slice[..^2].ToArray();
        return true;
    }

    private void HandleValidFrame(byte[] payload, Action<SsdvRawJpegFrame>? onRawJpeg, Action<byte[]>? onValidFrame)
    {
        ValidFramesCount++;
        onValidFrame?.Invoke(payload);
        ProcessValidatedPayload(payload, onRawJpeg);
    }

    private static bool TryParseV2ImageChunk(
        ReadOnlySpan<byte> payload,
        out byte satNum,
        out int fileId,
        out int offset,
        out ReadOnlySpan<byte> data)
    {
        satNum = 0;
        fileId = 0;
        offset = 0;
        data = default;

        if (payload.Length < 69)
            return false;

        satNum = payload[0];
        if (!IsKnownGeoscanSat(satNum))
            return false;

        var marker = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(5, 4));
        if (marker != MarkerV2Image)
            return false;

        var rawOffset = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(9, 4));
        if (rawOffset > MaxImageSizeBytes)
            return false;

        fileId = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(13, 2));
        offset = (int)rawOffset;
        data = payload.Slice(15, 54);
        return true;
    }

    private static bool TryParseV1ImageChunk(
        ReadOnlySpan<byte> payload,
        out byte satNum,
        out bool isStarter,
        out int offset,
        out ReadOnlySpan<byte> data)
    {
        satNum = 0;
        isStarter = false;
        offset = 0;
        data = default;

        if (payload.Length < 16)
            return false;

        satNum = payload[0];
        if (!IsKnownGeoscanSat(satNum))
            return false;

        var dlen = payload[2];
        if (dlen < 7)
            return false;

        var mtype = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(3, 2));
        isStarter = mtype == 0x0901;
        var isImageFrame = isStarter || mtype is 0x0905 or 0x0920 or 0x9820 or 0x411C or 0x4150;
        if (!isImageFrame)
            return false;

        var lowOffset = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(5, 2));
        var highOffset = payload[7];
        var rawOffset = ((uint)highOffset << 16) | lowOffset;
        if (rawOffset > MaxImageSizeBytes)
            return false;

        var dataLen = Math.Min(dlen - 6, payload.Length - 8);
        if (dataLen <= 0)
            return false;

        offset = (int)rawOffset;
        data = payload.Slice(8, dataLen);
        return true;
    }

    private void IngestImageChunk(
        byte satNum,
        int fileId,
        int rawOffset,
        ReadOnlySpan<byte> chunk,
        bool isStarter,
        Action<SsdvRawJpegFrame>? onRawJpeg)
    {
        var key = (satNum, fileId);
        var hasSoi = chunk.Length >= 2 && chunk[0] == 0xFF && chunk[1] == 0xD8;

        if (!_images.TryGetValue(key, out var buffer) || (isStarter && buffer.HasData))
        {
            if (!_images.ContainsKey(key) && _images.Count >= MaxTrackedImages)
                EvictOldestImage();
            var imageId = AllocateImageId(satNum, fileId);
            buffer = new GeoscanImageBuffer(imageId);
            _images[key] = buffer;
        }

        buffer.LastTouchedSeq = ++_imageTouchSeq;

        if (isStarter || (hasSoi && !buffer.HasSoi))
        {
            buffer.RebaseTo(rawOffset);
            if (hasSoi)
                buffer.HasSoi = true;
        }

        var relOffset = rawOffset - buffer.BaseOffset;
        if (relOffset < 0)
        {
            if (hasSoi)
            {
                var imageId = AllocateImageId(satNum, fileId);
                buffer = new GeoscanImageBuffer(imageId) { BaseOffset = rawOffset, HasSoi = true };
                _images[key] = buffer;
                relOffset = 0;
            }
            else
            {
                return;
            }
        }

        if (relOffset + chunk.Length > MaxImageSizeBytes)
            return;

        buffer.Write(relOffset, chunk);

        if (buffer.HasSoi && onRawJpeg is not null)
        {
            var jpeg = buffer.BuildJpegSnapshot(out var hasEoi);
            if (jpeg.Length >= 4)
                onRawJpeg(new SsdvRawJpegFrame(
                    GetSatelliteLabel(satNum),
                    buffer.ImageId,
                    jpeg,
                    hasEoi,
                    IsGeneratedImageId: fileId < 0));
        }
    }

    private void EvictOldestImage()
    {
        (byte SatNum, int FileId)? oldestKey = null;
        var oldestSeq = long.MaxValue;
        foreach (var kv in _images)
        {
            if (kv.Value.LastTouchedSeq < oldestSeq)
            {
                oldestSeq = kv.Value.LastTouchedSeq;
                oldestKey = kv.Key;
            }
        }

        if (oldestKey.HasValue)
            _images.Remove(oldestKey.Value);
    }

    private int AllocateImageId(byte satNum, int fileId)
    {
        if (fileId >= 0)
            return fileId;

        _v1ImageSeqBySat.TryGetValue(satNum, out var nextSeq);
        _v1ImageSeqBySat[satNum] = nextSeq + 1;
        return nextSeq;
    }

    private static string GetSatelliteLabel(byte satNum) => satNum switch
    {
        0x01 => "GEOSCAN",
        0x02 => "STRATOSAT",
        0x03 => "HORIZON",
        0x04 => "RTUMIREA1",
        0x05 => "TUSURGO",
        0x06 => "COLIBRIS",
        0x07 => "VIZARDION",
        0x09 => "239ALFEROV",
        0x0A => "INNOSAT3",
        0x0B => "GEOSCAN-1",
        0x0C => "GEOSCAN-2",
        0x0D => "GEOSCAN-3",
        0x0E => "GEOSCAN-4",
        0x0F => "GEOSCAN-5",
        0x10 => "GEOSCAN-6",
        0x11 => "INNOSAT16",
        0x12 => "LOBACHEVSKY",
        _ => $"GEOSCAN-{satNum:X2}"
    };

    private static bool IsKnownGeoscanSat(byte satNum) => satNum is >= 0x01 and <= 0x1F;

    private static byte[] BuildPn9Table(int length)
    {
        var table = new byte[length];
        var lfsr = 0x1FF;
        for (var i = 0; i < length; i++)
        {
            byte mask = 0;
            for (var bit = 0; bit < 8; bit++)
            {
                var outBit = lfsr & 1;
                mask |= (byte)(outBit << bit);
                var fb = (lfsr & 1) ^ ((lfsr >> 5) & 1);
                lfsr = (lfsr >> 1) | (fb << 8);
            }

            table[i] = mask;
        }

        return table;
    }

    private sealed class CandidateCapture(bool inverted)
    {
        public bool Inverted { get; } = inverted;
        public byte[] Buffer { get; } = new byte[FrameSizeV2];
        public int ByteIndex { get; set; }
        public byte CurrentByte { get; set; }
        public int BitInByte { get; set; }
    }

    private sealed class GeoscanImageBuffer(int imageId)
    {
        private byte[] _bytes = new byte[4096];
        private int _length;

        public int ImageId { get; } = imageId;
        public int BaseOffset { get; set; }
        public bool HasSoi { get; set; }
        public bool HasData => _length > 0;
        public long LastTouchedSeq { get; set; }

        public void RebaseTo(int newBaseOffset)
        {
            if (_length == 0)
            {
                BaseOffset = newBaseOffset;
                return;
            }

            var shift = newBaseOffset - BaseOffset;
            if (shift == 0)
                return;

            if (shift > 0)
            {
                if (shift >= _length)
                {
                    Array.Clear(_bytes, 0, _length);
                    _length = 0;
                }
                else
                {
                    Buffer.BlockCopy(_bytes, shift, _bytes, 0, _length - shift);
                    Array.Clear(_bytes, _length - shift, shift);
                    _length -= shift;
                }
            }
            else
            {
                var pad = (long)BaseOffset - newBaseOffset;
                if (_length + pad > MaxImageSizeBytes)
                {
                    Array.Clear(_bytes, 0, _length);
                    _length = 0;
                    BaseOffset = newBaseOffset;
                    return;
                }

                var padInt = (int)pad;
                EnsureCapacity(_length + padInt);
                Buffer.BlockCopy(_bytes, 0, _bytes, padInt, _length);
                Array.Clear(_bytes, 0, padInt);
                _length += padInt;
            }

            BaseOffset = newBaseOffset;
        }

        public void Write(int offset, ReadOnlySpan<byte> chunk)
        {
            var end = offset + chunk.Length;
            EnsureCapacity(end);
            chunk.CopyTo(_bytes.AsSpan(offset));
            if (end > _length)
                _length = end;
        }

        public byte[] BuildJpegSnapshot(out bool hasEoi)
        {
            hasEoi = false;
            if (_length < 2 || _bytes[0] != 0xFF || _bytes[1] != 0xD8)
                return [];

            // Parse JPEG segments forward (ITU-T T.81), skipping length-delimited metadata segments
            // (APP0..APP15 including EXIF thumbnails, COM, DQT, DHT, SOF*) so embedded thumbnail EOI
            // markers can never trigger premature completion or truncate main image data.
            var eoiEnd = FindOuterEoiEnd(_bytes.AsSpan(0, _length));
            if (eoiEnd > 0)
            {
                hasEoi = true;
                var complete = new byte[eoiEnd];
                Buffer.BlockCopy(_bytes, 0, complete, 0, eoiEnd);
                return complete;
            }

            // Append synthetic EOI so progressive partial images decode cleanly in Avalonia,
            // while reporting hasEoi = false so the UI does not falsely mark partial receptions complete.
            var partial = new byte[_length + 2];
            Buffer.BlockCopy(_bytes, 0, partial, 0, _length);
            partial[_length] = 0xFF;
            partial[_length + 1] = 0xD9;
            return partial;
        }

        private static int FindOuterEoiEnd(ReadOnlySpan<byte> data)
        {
            var pos = 2;
            while (pos < data.Length)
            {
                // Advance to next marker prefix 0xFF.
                if (data[pos] != 0xFF)
                {
                    pos++;
                    continue;
                }

                while (pos < data.Length && data[pos] == 0xFF)
                    pos++;
                if (pos >= data.Length)
                    return -1;

                var marker = data[pos++];
                if (marker == 0xD9) // Outer EOI
                    return pos;
                if (marker is 0x00 or 0x01 or 0xD8 or (>= 0xD0 and <= 0xD7))
                    continue;

                // All remaining JPEG markers carry a 2-byte big-endian segment length (including the 2 length bytes).
                if (pos + 2 > data.Length)
                    return -1;
                var segLen = (data[pos] << 8) | data[pos + 1];
                if (segLen < 2 || pos + segLen > data.Length)
                    return -1;

                pos += segLen;

                // Start of Scan (0xDA) is followed immediately by entropy-coded scan data until the next
                // non-stuffed (not 0x00), non-restart (not 0xD0..0xD7) marker.
                if (marker == 0xDA)
                {
                    while (pos < data.Length)
                    {
                        if (data[pos] != 0xFF)
                        {
                            pos++;
                            continue;
                        }

                        var markerStart = pos;
                        while (pos < data.Length && data[pos] == 0xFF)
                            pos++;
                        if (pos >= data.Length)
                            return -1;

                        var scanByte = data[pos];
                        if (scanByte is 0x00 or (>= 0xD0 and <= 0xD7))
                        {
                            pos++;
                            continue;
                        }

                        // Real marker encountered at end of scan: rewind to markerStart so the outer loop parses it.
                        pos = markerStart;
                        break;
                    }
                }
            }

            return -1;
        }

        private void EnsureCapacity(int required)
        {
            if (required > MaxImageSizeBytes)
                throw new ArgumentOutOfRangeException(nameof(required), $"Required image buffer size {required} exceeds limit {MaxImageSizeBytes}.");
            if (required <= _bytes.Length)
                return;

            var next = _bytes.Length;
            while (next < required && next < MaxImageSizeBytes)
                next = Math.Min(MaxImageSizeBytes, next * 2);

            Array.Resize(ref _bytes, next);
        }
    }
}
