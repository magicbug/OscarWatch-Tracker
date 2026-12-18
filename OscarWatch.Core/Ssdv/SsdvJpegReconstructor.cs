namespace OscarWatch.Core.Ssdv;

/// <summary>
/// Reconstructs a standard baseline JPEG byte stream from an ordered sequence of validated
/// <see cref="SsdvPacket"/>s, including partial-image recovery when packets are missing.
/// Matches <c>fsphil/ssdv</c> (<c>ssdv.c</c>) byte-for-byte.
/// </summary>
public sealed class SsdvJpegReconstructor
{
    private const ushort MarkerSoi = 0xFFD8;
    private const ushort MarkerEoi = 0xFFD9;
    private const ushort MarkerApp0 = 0xFFE0;
    private const ushort MarkerDqt = 0xFFDB;
    private const ushort MarkerSof0 = 0xFFC0;
    private const ushort MarkerDht = 0xFFC4;
    private const ushort MarkerSos = 0xFFDA;

    private static readonly byte[] App0Header =
    [
        0x4A, 0x46, 0x49, 0x46, 0x00, 0x01, 0x01, 0x01, 0x00, 0x48, 0x00, 0x48, 0x00, 0x00
    ];

    private static readonly byte[] SosHeader =
    [
        0x03, 0x01, 0x00, 0x02, 0x11, 0x03, 0x11, 0x00, 0x3F, 0x00
    ];

    private static readonly ushort[] DqtScales = [5000, 357, 172, 116, 100, 58, 28, 0];

    private static readonly byte[] StdDqt0 =
    [
        0x00, 0x10, 0x0C, 0x0C, 0x0E, 0x0C, 0x0A, 0x10, 0x0E, 0x0E, 0x0E, 0x12, 0x12, 0x10, 0x14, 0x18,
        0x28, 0x1A, 0x18, 0x16, 0x16, 0x18, 0x32, 0x24, 0x26, 0x1E, 0x28, 0x3A, 0x34, 0x3E, 0x3C, 0x3A,
        0x34, 0x38, 0x38, 0x40, 0x48, 0x5C, 0x4E, 0x40, 0x44, 0x58, 0x46, 0x38, 0x38, 0x50, 0x6E, 0x52,
        0x58, 0x60, 0x62, 0x68, 0x68, 0x68, 0x3E, 0x4E, 0x72, 0x7A, 0x70, 0x64, 0x78, 0x5C, 0x66, 0x68,
        0x64
    ];

    private static readonly byte[] StdDqt1 =
    [
        0x01, 0x12, 0x12, 0x12, 0x16, 0x16, 0x16, 0x30, 0x1A, 0x1A, 0x30, 0x64, 0x42, 0x38, 0x42, 0x64,
        0x64, 0x64, 0x64, 0x64, 0x64, 0x64, 0x64, 0x64, 0x64, 0x64, 0x64, 0x64, 0x64, 0x64, 0x64, 0x64,
        0x64, 0x64, 0x64, 0x64, 0x64, 0x64, 0x64, 0x64, 0x64, 0x64, 0x64, 0x64, 0x64, 0x64, 0x64, 0x64,
        0x64, 0x64, 0x64, 0x64, 0x64, 0x64, 0x64, 0x64, 0x64, 0x64, 0x64, 0x64, 0x64, 0x64, 0x64, 0x64,
        0x64
    ];

    private static readonly byte[] StdDht00 =
    [
        0x00, 0x00, 0x01, 0x05, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
        0x00, 0x00, 0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08, 0x09, 0x0A, 0x0B
    ];

    private static readonly byte[] StdDht01 =
    [
        0x01, 0x00, 0x03, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x00, 0x00, 0x00, 0x00,
        0x00, 0x00, 0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08, 0x09, 0x0A, 0x0B
    ];

    private static readonly byte[] StdDht10 =
    [
        0x10, 0x00, 0x02, 0x01, 0x03, 0x03, 0x02, 0x04, 0x03, 0x05, 0x05, 0x04, 0x04, 0x00, 0x00, 0x01,
        0x7D, 0x01, 0x02, 0x03, 0x00, 0x04, 0x11, 0x05, 0x12, 0x21, 0x31, 0x41, 0x06, 0x13, 0x51, 0x61,
        0x07, 0x22, 0x71, 0x14, 0x32, 0x81, 0x91, 0xA1, 0x08, 0x23, 0x42, 0xB1, 0xC1, 0x15, 0x52, 0xD1,
        0xF0, 0x24, 0x33, 0x62, 0x72, 0x82, 0x09, 0x0A, 0x16, 0x17, 0x18, 0x19, 0x1A, 0x25, 0x26, 0x27,
        0x28, 0x29, 0x2A, 0x34, 0x35, 0x36, 0x37, 0x38, 0x39, 0x3A, 0x43, 0x44, 0x45, 0x46, 0x47, 0x48,
        0x49, 0x4A, 0x53, 0x54, 0x55, 0x56, 0x57, 0x58, 0x59, 0x5A, 0x63, 0x64, 0x65, 0x66, 0x67, 0x68,
        0x69, 0x6A, 0x73, 0x74, 0x75, 0x76, 0x77, 0x78, 0x79, 0x7A, 0x83, 0x84, 0x85, 0x86, 0x87, 0x88,
        0x89, 0x8A, 0x92, 0x93, 0x94, 0x95, 0x96, 0x97, 0x98, 0x99, 0x9A, 0xA2, 0xA3, 0xA4, 0xA5, 0xA6,
        0xA7, 0xA8, 0xA9, 0xAA, 0xB2, 0xB3, 0xB4, 0xB5, 0xB6, 0xB7, 0xB8, 0xB9, 0xBA, 0xC2, 0xC3, 0xC4,
        0xC5, 0xC6, 0xC7, 0xC8, 0xC9, 0xCA, 0xD2, 0xD3, 0xD4, 0xD5, 0xD6, 0xD7, 0xD8, 0xD9, 0xDA, 0xE1,
        0xE2, 0xE3, 0xE4, 0xE5, 0xE6, 0xE7, 0xE8, 0xE9, 0xEA, 0xF1, 0xF2, 0xF3, 0xF4, 0xF5, 0xF6, 0xF7,
        0xF8, 0xF9, 0xFA
    ];

    private static readonly byte[] StdDht11 =
    [
        0x11, 0x00, 0x02, 0x01, 0x02, 0x04, 0x04, 0x03, 0x04, 0x07, 0x05, 0x04, 0x04, 0x00, 0x01, 0x02,
        0x77, 0x00, 0x01, 0x02, 0x03, 0x11, 0x04, 0x05, 0x21, 0x31, 0x06, 0x12, 0x41, 0x51, 0x07, 0x61,
        0x71, 0x13, 0x22, 0x32, 0x81, 0x08, 0x14, 0x42, 0x91, 0xA1, 0xB1, 0xC1, 0x09, 0x23, 0x33, 0x52,
        0xF0, 0x15, 0x62, 0x72, 0xD1, 0x0A, 0x16, 0x24, 0x34, 0xE1, 0x25, 0xF1, 0x17, 0x18, 0x19, 0x1A,
        0x26, 0x27, 0x28, 0x29, 0x2A, 0x35, 0x36, 0x37, 0x38, 0x39, 0x3A, 0x43, 0x44, 0x45, 0x46, 0x47,
        0x48, 0x49, 0x4A, 0x53, 0x54, 0x55, 0x56, 0x57, 0x58, 0x59, 0x5A, 0x63, 0x64, 0x65, 0x66, 0x67,
        0x68, 0x69, 0x6A, 0x73, 0x74, 0x75, 0x76, 0x77, 0x78, 0x79, 0x7A, 0x82, 0x83, 0x84, 0x85, 0x86,
        0x87, 0x88, 0x89, 0x8A, 0x92, 0x93, 0x94, 0x95, 0x96, 0x97, 0x98, 0x99, 0x9A, 0xA2, 0xA3, 0xA4,
        0xA5, 0xA6, 0xA7, 0xA8, 0xA9, 0xAA, 0xB2, 0xB3, 0xB4, 0xB5, 0xB6, 0xB7, 0xB8, 0xB9, 0xBA, 0xC2,
        0xC3, 0xC4, 0xC5, 0xC6, 0xC7, 0xC8, 0xC9, 0xCA, 0xD2, 0xD3, 0xD4, 0xD5, 0xD6, 0xD7, 0xD8, 0xD9,
        0xDA, 0xE2, 0xE3, 0xE4, 0xE5, 0xE6, 0xE7, 0xE8, 0xE9, 0xEA, 0xF2, 0xF3, 0xF4, 0xF5, 0xF6, 0xF7,
        0xF8, 0xF9, 0xFA
    ];

    // Precompiled Huffman tables indexed by [ac ? 1 : 0, chroma ? 1 : 0].
    private static readonly HuffmanTable[,] Tables = BuildTables();

    private enum DecodeState { Huff, Int, Eoi }
    private enum StepResult { Ok, FeedMe, Eoi, Error }

    private readonly List<byte> _output = new(16384);
    private readonly int[] _dc = new int[3];

    private bool _headersWritten;
    private bool _outStuff;
    private uint _outBits;
    private int _outLen;

    private uint _workBits;
    private int _workLen;

    private int _width;
    private int _height;
    private int _mcuCount;
    private int _mcuId;
    private int _ycParts;
    private SsdvSubsamplingMode _subsampling;
    private byte _quality;

    private int _expectedPacketId;
    private uint _resetMcu;
    private uint _nextResetMcu;

    private DecodeState _state = DecodeState.Huff;
    private int _component;
    private int _mcuPart;
    private int _acPart;
    private int _needBits;
    private byte _acRle;

    /// <summary>Reconstructs a complete baseline JPEG from sorted systematic SSDV packets.</summary>
    public static byte[] Reconstruct(IEnumerable<SsdvPacket> packets)
    {
        ArgumentNullException.ThrowIfNull(packets);
        var reconstructor = new SsdvJpegReconstructor();
        foreach (var packet in packets)
        {
            if (packet.Header.IsErasureFec)
                continue;
            reconstructor.FeedPacket(packet);
        }

        return reconstructor.FinishJpeg();
    }

    public bool HasImage => _headersWritten;

    /// <summary>Feeds one systematic SSDV packet in ascending <see cref="SsdvPacketHeader.PacketId"/> order.</summary>
    public void FeedPacket(SsdvPacket packet)
    {
        ArgumentNullException.ThrowIfNull(packet);
        if (_state == DecodeState.Eoi || packet.Header.IsErasureFec)
            return;

        var h = packet.Header;
        if (h.McuId != SsdvPacketHeader.NoMcuSentinel)
            _nextResetMcu = h.McuId;

        if (!_headersWritten)
        {
            _width = h.WidthPixels;
            _height = h.HeightPixels;
            _mcuCount = h.McuCount;
            _quality = h.Quality;
            _subsampling = h.Subsampling;
            _ycParts = h.Subsampling switch
            {
                SsdvSubsamplingMode.Yuv420 => 4,
                SsdvSubsamplingMode.Yuv422Vertical => 2,
                SsdvSubsamplingMode.Yuv422Horizontal => 2,
                SsdvSubsamplingMode.Yuv444 => 1,
                _ => 4
            };

            WriteHeaders();
            _headersWritten = true;
            _outStuff = true;
        }

        var payload = packet.Payload;
        var i = 0;

        if (h.PacketId != _expectedPacketId)
        {
            if (h.PacketId < _expectedPacketId)
                return;

            // One or more packets were lost before this packet.
            if (h.McuId == SsdvPacketHeader.NoMcuSentinel)
                return;

            FillGap(h.McuId);

            i = h.McuOffset;
            _state = DecodeState.Huff;
            _component = 0;
            _mcuPart = 0;
            _acPart = 0;
            _expectedPacketId = h.PacketId;
        }

        for (; i < payload.Length; i++)
        {
            if (i == h.McuOffset && h.McuId != SsdvPacketHeader.NoMcuSentinel)
            {
                // First MCU in each packet is byte-aligned; discard any trailing pad bits.
                _workBits = 0;
                _workLen = 0;

                if (_mcuId != h.McuId)
                    return;
            }

            _workBits = (_workBits << 8) | payload[i];
            _workLen += 8;

            StepResult r;
            while ((r = ProcessStep()) == StepResult.Ok)
            {
            }

            if (r == StepResult.Eoi)
            {
                _state = DecodeState.Eoi;
                return;
            }

            if (r != StepResult.FeedMe)
                return;
        }

        _expectedPacketId++;
    }

    /// <summary>Pads any remaining unreceived MCUs and emits the trailing JPEG EOI marker.</summary>
    public byte[] FinishJpeg()
    {
        if (!_headersWritten)
            return [];

        if (_mcuId < _mcuCount)
            FillGap(_mcuCount);

        OutBitsSync();
        _outStuff = false;
        WriteMarker(MarkerEoi, []);
        return _output.ToArray();
    }

    private StepResult ProcessStep()
    {
        if (_state == DecodeState.Huff)
        {
            if (_mcuPart == 0 && _acPart == 0 && _nextResetMcu > _resetMcu)
                _resetMcu = _nextResetMcu;

            var table = CurrentTable();
            var lookup = table.Decode(_workBits, _workLen, out var symbol, out var width);
            if (lookup != StepResult.Ok)
                return lookup;

            if (_acPart == 0)
            {
                if (symbol == 0x00)
                {
                    if (_resetMcu == _mcuId && (_mcuPart == 0 || _mcuPart >= _ycParts))
                    {
                        OutJpegInt(0, -_dc[_component]);
                        _dc[_component] = 0;
                    }
                    else
                    {
                        OutJpegInt(0, 0);
                    }

                    _acPart++;
                }
                else
                {
                    _state = DecodeState.Int;
                    _needBits = symbol;
                }
            }
            else
            {
                _acRle = 0;
                if (symbol == 0x00)
                {
                    // EOB: all remaining AC coefficients are zero.
                    OutJpegInt(0, 0);
                    _acPart = 64;
                }
                else if (symbol == 0xF0)
                {
                    // ZRL: 16 consecutive zero AC coefficients.
                    OutJpegInt(15, 0);
                    _acPart += 16;
                }
                else
                {
                    _state = DecodeState.Int;
                    _acRle = (byte)(symbol >> 4);
                    _acPart += _acRle;
                    _needBits = symbol & 0x0F;
                }
            }

            ConsumeWorkBits(width);
        }
        else if (_state == DecodeState.Int)
        {
            if (_workLen < _needBits)
                return StepResult.FeedMe;

            var rawBits = (int)(_workBits >> (_workLen - _needBits));
            var value = DecodeJpegInt(rawBits, _needBits);

            if (_acPart == 0)
            {
                if (_resetMcu == _mcuId && (_mcuPart == 0 || _mcuPart >= _ycParts))
                {
                    OutJpegInt(0, value - _dc[_component]);
                    _dc[_component] = value;
                }
                else
                {
                    _dc[_component] += value;
                    OutJpegInt(0, value);
                }
            }
            else
            {
                OutJpegInt(_acRle, value);
            }

            _acPart++;
            _state = DecodeState.Huff;
            ConsumeWorkBits(_needBits);
        }

        if (_acPart >= 64)
        {
            _mcuPart++;

            if (_mcuPart == _ycParts + 2)
            {
                _mcuPart = 0;
                _mcuId++;

                if (_mcuId >= _mcuCount)
                {
                    OutBitsSync();
                    return StepResult.Eoi;
                }
            }

            _component = _mcuPart < _ycParts ? 0 : _mcuPart - _ycParts + 1;
            _acPart = 0;
        }

        return StepResult.Ok;
    }

    private void ConsumeWorkBits(int width)
    {
        _workLen -= width;
        _workBits = _workLen == 0 ? 0u : _workBits & ((1u << _workLen) - 1u);
    }

    private void FillGap(int nextMcu)
    {
        if (nextMcu > _mcuCount)
            nextMcu = _mcuCount;

        if (_mcuPart > 0 || _acPart > 0)
        {
            if (_acPart > 0)
            {
                OutJpegInt(0, 0);
                _mcuPart++;
            }

            for (; _mcuPart < _ycParts + 2; _mcuPart++)
            {
                _component = _mcuPart < _ycParts ? 0 : _mcuPart - _ycParts + 1;
                _acPart = 0;
                OutJpegInt(0, 0);
                _acPart = 1;
                OutJpegInt(0, 0);
            }

            _mcuId++;
        }

        for (; _mcuId < nextMcu; _mcuId++)
        {
            for (_mcuPart = 0; _mcuPart < _ycParts + 2; _mcuPart++)
            {
                _component = _mcuPart < _ycParts ? 0 : _mcuPart - _ycParts + 1;
                _acPart = 0;
                OutJpegInt(0, 0);
                _acPart = 1;
                OutJpegInt(0, 0);
            }
        }

        _mcuPart = 0;
        _acPart = 0;
        _component = 0;
    }

    private void WriteHeaders()
    {
        Span<byte> dqt0 = stackalloc byte[65];
        Span<byte> dqt1 = stackalloc byte[65];
        ScaleDqt(StdDqt0, _quality, dqt0);
        ScaleDqt(StdDqt1, _quality, dqt1);

        WriteMarker(MarkerSoi, []);
        WriteMarker(MarkerApp0, App0Header);
        WriteMarker(MarkerDqt, dqt0);
        WriteMarker(MarkerDqt, dqt1);

        Span<byte> sof0 = stackalloc byte[15];
        sof0[0] = 8;
        sof0[1] = (byte)(_height >> 8);
        sof0[2] = (byte)(_height & 0xFF);
        sof0[3] = (byte)(_width >> 8);
        sof0[4] = (byte)(_width & 0xFF);
        sof0[5] = 3; // Y, Cb, Cr
        sof0[6] = 1; // Y
        sof0[7] = _subsampling switch
        {
            SsdvSubsamplingMode.Yuv420 => 0x22,
            SsdvSubsamplingMode.Yuv422Vertical => 0x12,
            SsdvSubsamplingMode.Yuv422Horizontal => 0x21,
            SsdvSubsamplingMode.Yuv444 => 0x11,
            _ => 0x22
        };
        sof0[8] = 0x00;
        sof0[9] = 2; // Cb
        sof0[10] = 0x11;
        sof0[11] = 0x01;
        sof0[12] = 3; // Cr
        sof0[13] = 0x11;
        sof0[14] = 0x01;
        WriteMarker(MarkerSof0, sof0);

        WriteMarker(MarkerDht, StdDht00);
        WriteMarker(MarkerDht, StdDht10);
        WriteMarker(MarkerDht, StdDht01);
        WriteMarker(MarkerDht, StdDht11);
        WriteMarker(MarkerSos, SosHeader);
    }

    private static void ScaleDqt(ReadOnlySpan<byte> source, byte quality, Span<byte> destination)
    {
        destination[0] = source[0];
        var scale = DqtScales[Math.Min((int)quality, 7)];
        for (var i = 1; i < 65; i++)
        {
            var scaled = (source[i] * scale + 50) / 100;
            if (scaled == 0)
                scaled = 1;
            else if (scaled > 255)
                scaled = 255;
            destination[i] = (byte)scaled;
        }
    }

    private void WriteMarker(ushort markerId, ReadOnlySpan<byte> data)
    {
        OutBits(markerId, 16);
        if (data.Length > 0)
        {
            OutBits((ushort)(data.Length + 2), 16);
            for (var i = 0; i < data.Length; i++)
                OutBits(data[i], 8);
        }
    }

    private void OutBits(uint bits, int length)
    {
        if (length > 0)
        {
            _outBits = (_outBits << length) | (bits & ((1u << length) - 1u));
            _outLen += length;
        }

        while (_outLen >= 8)
        {
            var b = (byte)(_outBits >> (_outLen - 8));
            _output.Add(b);
            _outLen -= 8;

            if (_outStuff && b == 0xFF)
                _output.Add(0x00);
        }

        if (_outLen == 0)
            _outBits = 0;
        else
            _outBits &= (1u << _outLen) - 1u;
    }

    private void OutBitsSync()
    {
        var rem = _outLen % 8;
        if (rem != 0)
            OutBits(0xFF, 8 - rem);
    }

    private void OutJpegInt(byte rle, int value)
    {
        EncodeJpegInt(value, out var intBits, out var intLen);
        var symbol = (byte)((rle << 4) | (intLen & 0x0F));
        var table = CurrentTable();
        if (table.TryEncode(symbol, out var huffBits, out var huffLen))
        {
            OutBits(huffBits, huffLen);
            if (intLen > 0)
                OutBits((uint)intBits, intLen);
        }
    }

    private HuffmanTable CurrentTable() => Tables[_acPart != 0 ? 1 : 0, _component != 0 ? 1 : 0];

    private static int DecodeJpegInt(int bits, int width)
    {
        var mask = (1 << width) - 1;
        if (bits <= (mask >> 1))
            bits = -(bits ^ mask);
        return bits;
    }

    private static void EncodeJpegInt(int value, out int bits, out int width)
    {
        bits = value;
        var abs = value < 0 ? -value : value;
        width = 0;
        while (abs > 0)
        {
            abs >>= 1;
            width++;
        }

        if (bits < 0)
            bits = (-bits) ^ ((1 << width) - 1);
    }

    private static HuffmanTable[,] BuildTables()
    {
        var tables = new HuffmanTable[2, 2];
        tables[0, 0] = new HuffmanTable(StdDht00);
        tables[0, 1] = new HuffmanTable(StdDht01);
        tables[1, 0] = new HuffmanTable(StdDht10);
        tables[1, 1] = new HuffmanTable(StdDht11);
        return tables;
    }

    private sealed class HuffmanTable
    {
        // Fast decode per bit-width 1..16: code range [MinCode[w], MaxCode[w]] maps to Symbols[ValPtr[w] + (code - MinCode[w])].
        private readonly int[] _minCode = new int[17];
        private readonly int[] _maxCode = new int[17];
        private readonly int[] _valPtr = new int[17];
        private readonly byte[] _symbols;

        // O(1) encode tables indexed by symbol byte 0..255.
        private readonly ushort[] _encCode = new ushort[256];
        private readonly byte[] _encLen = new byte[256];

        public HuffmanTable(byte[] dht)
        {
            var totalSymbols = dht.Length - 17;
            _symbols = new byte[totalSymbols];
            Buffer.BlockCopy(dht, 17, _symbols, 0, totalSymbols);

            var code = 0;
            var symIdx = 0;
            for (var width = 1; width <= 16; width++)
            {
                var count = dht[width];
                if (count == 0)
                {
                    _minCode[width] = 0;
                    _maxCode[width] = -1;
                    _valPtr[width] = 0;
                }
                else
                {
                    _minCode[width] = code;
                    _valPtr[width] = symIdx;
                    for (var n = 0; n < count; n++)
                    {
                        var sym = _symbols[symIdx++];
                        _encCode[sym] = (ushort)code;
                        _encLen[sym] = (byte)width;
                        code++;
                    }

                    _maxCode[width] = code - 1;
                }

                code <<= 1;
            }
        }

        public StepResult Decode(uint workBits, int workLen, out byte symbol, out int width)
        {
            symbol = 0;
            width = 0;
            for (var cw = 1; cw <= 16; cw++)
            {
                if (cw > workLen)
                    return StepResult.FeedMe;

                var candidate = (int)(workBits >> (workLen - cw));
                var max = _maxCode[cw];
                if (max >= 0 && candidate >= _minCode[cw] && candidate <= max)
                {
                    symbol = _symbols[_valPtr[cw] + (candidate - _minCode[cw])];
                    width = cw;
                    return StepResult.Ok;
                }
            }

            return StepResult.Error;
        }

        public bool TryEncode(byte symbol, out ushort bits, out int width)
        {
            width = _encLen[symbol];
            if (width == 0)
            {
                bits = 0;
                return false;
            }

            bits = _encCode[symbol];
            return true;
        }
    }
}
