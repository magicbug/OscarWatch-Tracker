using System.Text;

namespace OscarWatch.Core.Recording;

public sealed record PassRecordingWavInfo(
    int SampleRate,
    int Channels,
    int BitsPerSample,
    long DataOffset,
    long DataByteLength,
    long FrameCount,
    TimeSpan Duration);

public sealed record PassRecordingPeakColumn(float Min, float Max);

/// <summary>
/// Streaming WAV header and peak-envelope helpers for pass recordings.
/// Handles a zero data-chunk size (unfinalised / crashed capture) by reading to EOF.
/// </summary>
public static class PassRecordingWavInfoReader
{
    public static PassRecordingWavInfo Read(string path)
    {
        using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        return Read(stream);
    }

    public static PassRecordingWavInfo Read(Stream stream)
    {
        using var reader = new BinaryReader(stream, Encoding.ASCII, leaveOpen: true);
        if (ReadTag(reader) != "RIFF")
            throw new InvalidDataException("Not a RIFF file.");
        reader.ReadUInt32();
        if (ReadTag(reader) != "WAVE")
            throw new InvalidDataException("Not a WAVE file.");

        int format = 0, channels = 0, rate = 0, bits = 0;
        long dataOffset = -1;
        long dataSize = 0;

        while (stream.Position + 8 <= stream.Length)
        {
            var tag = ReadTag(reader);
            var size = reader.ReadUInt32();
            var next = stream.Position + size + (size & 1);
            if (tag == "fmt ")
            {
                format = reader.ReadUInt16();
                channels = reader.ReadUInt16();
                rate = reader.ReadInt32();
                reader.ReadInt32();
                reader.ReadUInt16();
                bits = reader.ReadUInt16();
                if (format == 0xFFFE && size >= 40)
                {
                    reader.ReadUInt16();
                    reader.ReadUInt16();
                    reader.ReadUInt32();
                    format = reader.ReadUInt16();
                }
            }
            else if (tag == "data")
            {
                if (channels <= 0 || rate <= 0 || bits <= 0)
                    throw new InvalidDataException("WAV data chunk before format chunk.");

                dataOffset = stream.Position;
                var available = stream.Length - stream.Position;
                dataSize = size == 0 || size > available ? available : size;
                break;
            }

            if (next > stream.Length)
                break;
            stream.Position = next;
        }

        if (dataOffset < 0)
            throw new InvalidDataException("WAV file has no data chunk.");

        if (format != 1 && format != 3)
            throw new InvalidDataException($"Unsupported WAV format {format}.");

        var bytesPerFrame = channels * (bits / 8);
        if (bytesPerFrame <= 0)
            throw new InvalidDataException("Invalid WAV frame size.");

        var frames = dataSize / bytesPerFrame;
        var duration = rate > 0
            ? TimeSpan.FromSeconds(frames / (double)rate)
            : TimeSpan.Zero;

        return new PassRecordingWavInfo(
            rate,
            channels,
            bits,
            dataOffset,
            dataSize,
            frames,
            duration);
    }

    /// <summary>
    /// Builds a downmixed peak envelope with up to <paramref name="columnCount"/> columns.
    /// Does not load the whole file into memory.
    /// </summary>
    public static PassRecordingPeakColumn[] BuildPeaks(string path, int columnCount = 2048)
    {
        if (columnCount < 1)
            columnCount = 1;

        using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var info = Read(stream);
        if (info.FrameCount <= 0 || info.BitsPerSample != 16 || info.Channels < 1)
            return new PassRecordingPeakColumn[columnCount];

        stream.Position = info.DataOffset;
        var framesPerColumn = Math.Max(1L, (info.FrameCount + columnCount - 1) / columnCount);
        var peaks = new PassRecordingPeakColumn[columnCount];
        var bytesPerFrame = info.Channels * 2;
        var buffer = new byte[Math.Min(framesPerColumn, 4096) * bytesPerFrame];
        var frameIndex = 0L;

        for (var col = 0; col < columnCount; col++)
        {
            var colStart = col * framesPerColumn;
            var colEnd = Math.Min(info.FrameCount, colStart + framesPerColumn);
            if (colStart >= info.FrameCount)
            {
                peaks[col] = new PassRecordingPeakColumn(0, 0);
                continue;
            }

            float min = 0, max = 0;
            var first = true;
            while (frameIndex < colEnd)
            {
                var framesWanted = (int)Math.Min(colEnd - frameIndex, buffer.Length / bytesPerFrame);
                var bytesWanted = framesWanted * bytesPerFrame;
                var read = stream.Read(buffer, 0, bytesWanted);
                if (read < bytesPerFrame)
                    break;

                var framesRead = read / bytesPerFrame;
                for (var f = 0; f < framesRead; f++)
                {
                    var offset = f * bytesPerFrame;
                    var sum = 0;
                    for (var c = 0; c < info.Channels; c++)
                        sum += BitConverter.ToInt16(buffer, offset + c * 2);
                    var sample = (sum / (float)info.Channels) / 32768f;
                    if (first)
                    {
                        min = max = sample;
                        first = false;
                    }
                    else
                    {
                        if (sample < min) min = sample;
                        if (sample > max) max = sample;
                    }
                }

                frameIndex += framesRead;
                if (read < bytesWanted)
                    break;
            }

            peaks[col] = first
                ? new PassRecordingPeakColumn(0, 0)
                : new PassRecordingPeakColumn(min, max);
        }

        return peaks;
    }

    private static string ReadTag(BinaryReader reader)
    {
        var bytes = reader.ReadBytes(4);
        return Encoding.ASCII.GetString(bytes);
    }
}
