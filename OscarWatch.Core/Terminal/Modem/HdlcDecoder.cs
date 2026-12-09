namespace OscarWatch.Core.Terminal.Modem;

/// <summary>
/// HDLC deframer for one slicer: flag hunt, bit unstuffing, abort on seven ones, length limits.
/// Bits arrive NRZI-decoded, least significant bit of each byte first. Returns candidate frames with
/// their FCS still attached; the caller checks it.
/// </summary>
public sealed class HdlcDecoder
{
    /// <summary>Two addresses, control and FCS.</summary>
    public const int MinFrameBytes = 17;

    /// <summary>AX.25 allows 256 info bytes and 8 digipeaters; leave headroom.</summary>
    public const int MaxFrameBytes = 340;

    /// <summary>Maximum raw (pre-unstuffing) symbols in a frame including worst-case 1-in-5 stuffing and closing flag.</summary>
    internal const int MaxRawSymbols = MaxFrameBytes * 10 + 16;

    private readonly byte[] _buffer = new byte[MaxFrameBytes + 2];
    private readonly float[] _rawDemod = new float[MaxRawSymbols];
    private int _rawCount;
    private float _prevFlagDemod;
    private float _openingToneDemod;
    private int _bitCount;
    private byte _pattern;
    private int _ones;
    private bool _inFrame;
    private int _bitsSinceFlag = int.MaxValue / 2;
    private int _flagRun;

    /// <summary>
    /// Data carrier detect: true after two flags in a row (a TXDELAY preamble or frames back to back)
    /// until an abort or an over-long frame. Single flags in open-squelch noise do not set it.
    /// </summary>
    public bool Dcd { get; private set; }

    /// <summary>True after the most recent <see cref="PushBit(bool, float, out float[]?)"/> opened a new frame on a flag.</summary>
    public bool OpenedFrame { get; private set; }

    /// <summary>
    /// Raw pre-NRZI demodulator samples for the last candidate emitted by <see cref="PushBit(bool, float, out float[]?)"/>,
    /// starting with the final symbol of the opening flag (needed to seed NRZI) through the last body symbol.
    /// </summary>
    public void Reset()
    {
        _bitCount = 0;
        _rawCount = 0;
        _prevFlagDemod = 0;
        _openingToneDemod = 0;
        _pattern = 0;
        _ones = 0;
        _inFrame = false;
        _bitsSinceFlag = int.MaxValue / 2;
        _flagRun = 0;
        Dcd = false;
        OpenedFrame = false;
    }

    public byte[]? PushBit(bool bit) => PushBit(bit, bit ? 1f : -1f, out _);

    /// <summary>
    /// Pushes one NRZI-decoded bit along with its raw signed demodulator sample (<paramref name="demod"/>).
    /// When a closing flag completes a candidate frame, returns the unstuffed bytes (if byte-aligned and within
    /// length limits) and sets <paramref name="rawDemod"/> when the raw symbol stream is plausible for soft-decision repair.
    /// </summary>
    public byte[]? PushBit(bool bit, float demod, out float[]? rawDemod)
    {
        rawDemod = null;
        OpenedFrame = false;
        _pattern = (byte)((_pattern >> 1) | (bit ? 0x80 : 0));
        if (_pattern == HdlcEncoder.Flag)
            return OnFlag(demod, out rawDemod);

        if (_bitsSinceFlag < int.MaxValue / 2)
            _bitsSinceFlag++;

        if (_inFrame && _rawCount < MaxRawSymbols)
            _rawDemod[_rawCount++] = demod;

        if (bit)
        {
            if (++_ones >= 7)
            {
                rawDemod = TryExtractBeforeAbort();
                Abort();
                return null;
            }
        }
        else
        {
            if (_ones == 5)
            {
                _ones = 0;
                return null;
            }

            _ones = 0;
        }

        if (!_inFrame)
            return null;

        if (_bitCount >= MaxFrameBytes * 8 + 8)
        {
            Abort();
            return null;
        }

        var index = _bitCount >> 3;
        if ((_bitCount & 7) == 0)
            _buffer[index] = 0;
        if (bit)
            _buffer[index] |= (byte)(1 << (_bitCount & 7));
        _bitCount++;
        return null;
    }

    private byte[]? OnFlag(float closingFlagDemod, out float[]? rawDemod)
    {
        byte[]? frame = null;
        rawDemod = null;
        if (_inFrame)
        {
            // The first seven bits of this flag were stored before the pattern completed.
            var bits = _bitCount - 7;
            if (bits > 0 && bits % 8 == 0)
            {
                var bytes = bits / 8;
                if (bytes is >= MinFrameBytes and <= MaxFrameBytes)
                    frame = _buffer.AsSpan(0, bytes).ToArray();
            }

            // Capture raw pre-NRZI symbols (seed symbol from opening flag + body symbols before the 7 flag bits)
            // so soft-decision repair can recover single-symbol NRZI errors even when bit stuffing was disturbed.
            var bodyRaw = _rawCount - 7;
            if (bodyRaw >= MinFrameBytes * 8 && bodyRaw <= MaxRawSymbols - 8)
            {
                rawDemod = new float[bodyRaw + 1];
                rawDemod[0] = _openingToneDemod;
                Array.Copy(_rawDemod, 0, rawDemod, 1, bodyRaw);
            }
        }

        _flagRun = _bitsSinceFlag is 6 or 7 ? _flagRun + 1 : 1;
        if (_flagRun >= 2)
            Dcd = true;
        _bitsSinceFlag = 0;
        _inFrame = true;
        _bitCount = 0;
        _rawCount = 0;
        _openingToneDemod = closingFlagDemod;
        _prevFlagDemod = closingFlagDemod;
        _ones = 0;
        OpenedFrame = true;
        return frame;
    }

    /// <summary>
    /// When a closing flag was corrupted and noise triggered an abort, look back up to 64 symbols for a
    /// 1-symbol-corrupted <c>0x7E</c> flag boundary so the preceding frame can still be recovered.
    /// </summary>
    private float[]? TryExtractBeforeAbort()
    {
        if (!_inFrame || _rawCount < MinFrameBytes * 8 + 8)
            return null;

        var minEnd = Math.Max(MinFrameBytes * 8, _rawCount - 64);
        for (var end = _rawCount - 8; end >= minEnd; end--)
        {
            var seed = end == 0 ? _openingToneDemod > 0 : _rawDemod[end - 1] > 0;
            var mismatches = 0;
            for (var i = 0; i < 7; i++)
            {
                if ((_rawDemod[end + i] > 0) == seed && ++mismatches > 1)
                    break;
            }

            if (mismatches <= 1 && (_rawDemod[end + 7] > 0) != seed)
                mismatches++;

            if (mismatches <= 1)
            {
                var raw = new float[end + 1];
                raw[0] = _openingToneDemod;
                Array.Copy(_rawDemod, 0, raw, 1, end);
                return raw;
            }
        }

        return null;
    }

    private void Abort()
    {
        _inFrame = false;
        _bitCount = 0;
        _rawCount = 0;
        _flagRun = 0;
        Dcd = false;
    }
}
