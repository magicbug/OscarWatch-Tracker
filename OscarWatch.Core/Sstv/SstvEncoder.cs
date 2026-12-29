namespace OscarWatch.Core.Sstv;

/// <summary>Reads one pixel of the picture being sent, each channel 0 to 255.</summary>
public delegate (double R, double G, double B) SstvPixelSource(int x, int y);

/// <summary>
/// Channel impairments and header faults laid over the encoder. Only the decoder tests use
/// these, so they exercise the same waveform the radio is sent.
/// </summary>
internal sealed class SstvEncoderImpairments
{
    public double ClockRatio { get; init; } = 1.0;
    public double OffsetHz { get; init; }
    public double DriftHzPerSecond { get; init; }
    public double TimeCompressionPpm { get; init; }
    public double TotalMs { get; init; } = 1;
    public bool IncludeVis { get; init; } = true;
    public int? VisCodeOverride { get; init; }
    public int? DoubtfulVisBit { get; init; }
    public bool FlipParity { get; init; }
    public Func<double>? Noise { get; init; }
}

/// <summary>SSTV transmitter: turns a picture into the audio sent to the radio.</summary>
public static class SstvEncoder
{
    public const double SyncHz = 1200;
    public const double BlackHz = 1500;
    public const double WhiteHz = 2300;
    public const double LeaderHz = 1900;
    public const double VisOneHz = 1100;
    public const double VisZeroHz = 1300;

    /// <summary>Leader, break, leader, start bit, seven data bits, parity and stop bit.</summary>
    public const double VisMs = 910;

    public const double DefaultAmplitude = 0.5;
    public const int MinSampleRate = 8000;
    public const int MaxSampleRate = 384000;

    /// <summary>Seconds of audio for one picture, VIS header included.</summary>
    public static double DurationSeconds(SstvMode mode) => VisMs / 1000.0 + mode.ImageSeconds;

    /// <summary>Encode a whole picture into one buffer. Prefer <see cref="SstvEncoderStream"/> for playback.</summary>
    public static float[] Encode(SstvMode mode, SstvImage image, int sampleRate, double amplitude = DefaultAmplitude)
    {
        var stream = new SstvEncoderStream(mode, image, sampleRate, amplitude);
        var audio = new float[stream.TotalSamples];
        stream.Read(audio);
        return audio;
    }

    /// <summary>Even parity bit for a seven-bit VIS code.</summary>
    public static int VisParity(int visCode) => System.Numerics.BitOperations.PopCount((uint)(visCode & 0x7F)) & 1;

    public static double Luma((double R, double G, double B) p) => 0.299 * p.R + 0.587 * p.G + 0.114 * p.B;
    public static double Cb((double R, double G, double B) p) => 128 - 0.168736 * p.R - 0.331264 * p.G + 0.5 * p.B;
    public static double Cr((double R, double G, double B) p) => 128 + 0.5 * p.R - 0.418688 * p.G - 0.081312 * p.B;

    /// <summary>Tone sent in a porch or separator. Robot marks R-Y with 1500 Hz and B-Y with 2300 Hz.</summary>
    internal static double GapHz(SstvMode mode, int index, int line)
    {
        if (mode.Id is not (SstvModeId.Robot36 or SstvModeId.Robot72))
            return BlackHz;

        var segments = mode.Segments;
        var seg = segments[index];
        if (seg.Ms == 1.5)
            return LeaderHz;
        if (seg.Ms != 4.5)
            return BlackHz;

        var next = segments[index + 2].Channel;
        var blue = next == SstvChannel.BMinusY
            || (next == SstvChannel.AlternatingChroma && line % 2 == 1);
        return blue ? WhiteHz : BlackHz;
    }

    internal static double ChannelValue(SstvMode mode, SstvPixelSource pixel, SstvChannel channel, int x, int line)
    {
        var row = line * mode.RowsPerLine;
        (double R, double G, double B) Px(int y) => pixel(x, Math.Clamp(y, 0, mode.Height - 1));

        switch (channel)
        {
            case SstvChannel.Red: return Px(row).R;
            case SstvChannel.Green: return Px(row).G;
            case SstvChannel.Blue: return Px(row).B;
            case SstvChannel.Y0: return Luma(Px(row));
            case SstvChannel.Y1: return Luma(Px(row + 1));
            case SstvChannel.RMinusY:
                return mode.RowsPerLine == 2 ? (Cr(Px(row)) + Cr(Px(row + 1))) / 2 : Cr(Px(row));
            case SstvChannel.BMinusY:
                return mode.RowsPerLine == 2 ? (Cb(Px(row)) + Cb(Px(row + 1))) / 2 : Cb(Px(row));
            case SstvChannel.AlternatingChroma:
                return line % 2 == 0
                    ? (Cr(Px(row)) + Cr(Px(row + 1))) / 2
                    : (Cb(Px(row - 1)) + Cb(Px(row))) / 2;
            default:
                return 0;
        }
    }
}

/// <summary>
/// Generates one SSTV transmission a chunk at a time. The phase runs on across tones and
/// chunks, and every tone boundary is placed from the start of the transmission, so timing
/// does not drift over a long picture. Not thread-safe.
/// </summary>
public sealed class SstvEncoderStream
{
    private readonly SstvMode _mode;
    private readonly SstvPixelSource _pixel;
    private readonly int _rate;
    private readonly double _amplitude;
    private readonly SstvEncoderImpairments? _impairments;
    private readonly (double Hz, double Ms)[] _header;
    private readonly double[] _scanHz;

    private int _headerIndex;
    private int _line;
    private int _segment;
    private bool _finished;
    private bool _scanning;
    private double _toneHz;
    private double _startMs;
    private double _endMs;
    private long _endSample;
    private long _position;
    private double _phase;

    public SstvEncoderStream(SstvMode mode, SstvImage image, int sampleRate, double amplitude = SstvEncoder.DefaultAmplitude)
        : this(mode, SourceFor(mode, image), sampleRate, amplitude, null)
    {
    }

    internal SstvEncoderStream(
        SstvMode mode,
        SstvPixelSource pixel,
        int sampleRate,
        double amplitude,
        SstvEncoderImpairments? impairments)
    {
        ArgumentNullException.ThrowIfNull(mode);
        ArgumentNullException.ThrowIfNull(pixel);
        ArgumentOutOfRangeException.ThrowIfLessThan(sampleRate, SstvEncoder.MinSampleRate);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(sampleRate, SstvEncoder.MaxSampleRate);
        if (!double.IsFinite(amplitude) || amplitude < 0 || amplitude > 1)
            throw new ArgumentOutOfRangeException(nameof(amplitude), "Amplitude must be between 0 and 1.");

        _mode = mode;
        _pixel = pixel;
        _rate = sampleRate;
        _amplitude = amplitude;
        _impairments = impairments;
        _scanHz = new double[mode.Width];
        _header = BuildHeader(mode, impairments);
        TotalSamples = impairments is null ? MeasureLength() : -1;
        CurrentLine = -1;
        Advance();
    }

    public SstvMode Mode => _mode;
    public int SampleRate => _rate;

    /// <summary>Samples in the whole transmission.</summary>
    public long TotalSamples { get; }

    public long SamplesGenerated => _position;
    public bool IsFinished => _finished;

    /// <summary>Transmitted line being generated, or −1 during the header.</summary>
    public int CurrentLine { get; private set; }

    /// <summary>Transmitted line at <paramref name="sample"/> of a clean transmission, or −1 in the header.</summary>
    public static int LineAt(SstvMode mode, long sample, int sampleRate)
    {
        var ms = sample * 1000.0 / sampleRate - SstvEncoder.VisMs - mode.LeadInMs;
        if (ms < 0)
            return -1;
        return (int)Math.Min(mode.TransmittedLines, Math.Floor(ms / mode.LineMs));
    }

    /// <summary>Fill <paramref name="destination"/>. Returns the number written, fewer only at the end.</summary>
    public int Read(Span<float> destination)
    {
        var written = 0;
        var impairments = _impairments;
        var width = _scanHz.Length;
        while (written < destination.Length && !_finished)
        {
            var count = (int)Math.Min(destination.Length - written, _endSample - _position);
            var span = _endMs - _startMs;
            for (var i = 0; i < count; i++)
            {
                var n = _position + i;
                var hz = _toneHz;
                if (_scanning)
                {
                    var fraction = (n * 1000.0 / _rate - _startMs) / span;
                    hz = _scanHz[Math.Clamp((int)(fraction * width), 0, width - 1)];
                }

                if (impairments is not null)
                    hz = hz + impairments.OffsetHz + impairments.DriftHzPerSecond * (n * 1000.0 / _rate / 1000.0);

                _phase += 2 * Math.PI * hz / _rate;
                if (_phase > 2 * Math.PI)
                    _phase -= 2 * Math.PI;
                var value = _amplitude * Math.Sin(_phase);
                if (impairments?.Noise is { } noise)
                    value += noise();
                destination[written + i] = (float)value;
            }

            written += count;
            _position += count;
            if (_position >= _endSample)
                Advance();
        }

        return written;
    }

    private static SstvPixelSource SourceFor(SstvMode mode, SstvImage image)
    {
        ArgumentNullException.ThrowIfNull(mode);
        ArgumentNullException.ThrowIfNull(image);
        if (image.Width != mode.Width || image.Height != mode.Height)
        {
            throw new ArgumentException(
                $"{mode.Name} needs a {mode.Width}x{mode.Height} picture, not {image.Width}x{image.Height}.",
                nameof(image));
        }

        var rgb = (byte[])image.Rgb.Clone();
        var width = image.Width;
        return (x, y) =>
        {
            var o = (y * width + x) * 3;
            return (rgb[o], rgb[o + 1], rgb[o + 2]);
        };
    }

    private static (double Hz, double Ms)[] BuildHeader(SstvMode mode, SstvEncoderImpairments? impairments)
    {
        var header = new List<(double, double)>(14);
        if (impairments is null || impairments.IncludeVis)
        {
            header.Add((SstvEncoder.LeaderHz, 300));
            header.Add((SstvEncoder.SyncHz, 10));
            header.Add((SstvEncoder.LeaderHz, 300));
            header.Add((SstvEncoder.SyncHz, 30));
            var code = impairments?.VisCodeOverride ?? mode.VisCode;
            for (var i = 0; i < 7; i++)
            {
                var bit = (code >> i) & 1;
                header.Add((i == impairments?.DoubtfulVisBit ? SstvEncoder.SyncHz : BitHz(bit), 30));
            }

            var parity = SstvEncoder.VisParity(code) ^ (impairments?.FlipParity == true ? 1 : 0);
            header.Add((BitHz(parity), 30));
            header.Add((SstvEncoder.SyncHz, 30));
        }

        if (mode.LeadInMs > 0)
            header.Add((SstvEncoder.SyncHz, mode.LeadInMs));
        return header.ToArray();
    }

    private static double BitHz(int bit) => bit == 1 ? SstvEncoder.VisOneHz : SstvEncoder.VisZeroHz;

    private long MeasureLength()
    {
        var t = 0.0;
        foreach (var h in _header)
            t += h.Ms;
        var segments = _mode.Segments;
        for (var line = 0; line < _mode.TransmittedLines; line++)
        {
            for (var s = 0; s < segments.Count; s++)
                t += segments[s].Ms;
        }

        return SampleAt(t);
    }

    private long SampleAt(double ms) => (long)Math.Ceiling(ms * _rate / 1000.0);

    private void Advance()
    {
        while (true)
        {
            double ms;
            if (_headerIndex < _header.Length)
            {
                (_toneHz, ms) = _header[_headerIndex++];
                _scanning = false;
            }
            else if (_line < _mode.TransmittedLines)
            {
                CurrentLine = _line;
                var seg = _mode.Segments[_segment];
                ms = seg.Ms;
                switch (seg.Channel)
                {
                    case SstvChannel.Sync:
                        _toneHz = SstvEncoder.SyncHz;
                        _scanning = false;
                        break;
                    case SstvChannel.Gap:
                        _toneHz = SstvEncoder.GapHz(_mode, _segment, _line);
                        _scanning = false;
                        break;
                    default:
                        for (var x = 0; x < _scanHz.Length; x++)
                        {
                            var v = SstvEncoder.ChannelValue(_mode, _pixel, seg.Channel, x, _line);
                            _scanHz[x] = 1500 + Math.Clamp(v, 0, 255) / 255.0 * 800;
                        }

                        _scanning = true;
                        break;
                }

                if (++_segment == _mode.Segments.Count)
                {
                    _segment = 0;
                    _line++;
                }
            }
            else
            {
                _finished = true;
                CurrentLine = _mode.TransmittedLines;
                return;
            }

            _startMs = _endMs;
            if (_impairments is { } imp)
            {
                var compression = imp.TimeCompressionPpm * (1 - 2 * Math.Clamp(_startMs / imp.TotalMs, 0, 1)) * 1e-6;
                _endMs = _startMs + ms * imp.ClockRatio * (1 + compression);
            }
            else
            {
                _endMs = _startMs + ms;
            }

            _endSample = SampleAt(_endMs);
            if (_endSample > _position)
                return;
        }
    }
}
