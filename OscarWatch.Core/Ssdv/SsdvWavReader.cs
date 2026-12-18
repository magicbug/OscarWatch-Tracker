using System.Buffers.Binary;
using System.Text;

namespace OscarWatch.Core.Ssdv;

/// <summary>WAV stream metadata (1 = mono audio, 2 = stereo I/Q interleaved).</summary>
public readonly record struct SsdvWavFormat(int SampleRate, int Channels, ushort BitsPerSample, long TotalFrames);

/// <summary>Decoded WAV samples preserving channel count (1 = mono audio, 2 = stereo I/Q interleaved).</summary>
public sealed record SsdvWavData(int SampleRate, int Channels, float[] Samples);

/// <summary>
/// Minimal RIFF/WAVE reader for SSDV offline decoding supporting PCM 16-bit, PCM 24-bit,
/// and IEEE Float 32-bit in either mono audio (1 channel) or stereo I/Q (2 channels interleaved).
/// Supports bounded-memory streaming via <see cref="Stream(string, Action{SsdvWavFormat, ReadOnlySpan{float}}, int)"/>
/// so long SDR I/Q recordings do not allocate multi-gigabyte intermediate arrays.
/// </summary>
public static class SsdvWavReader
{
    public static SsdvWavData Read(string filePath)
    {
        using var fs = File.OpenRead(filePath);
        return Read(fs);
    }

    public static SsdvWavData Read(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);

        float[]? samples = null;
        var offset = 0;
        var format = Stream(stream, (fmt, block) =>
        {
            if (samples is null)
            {
                var totalSamples = checked((int)(fmt.TotalFrames * fmt.Channels));
                samples = new float[totalSamples];
            }

            block.CopyTo(samples.AsSpan(offset));
            offset += block.Length;
        });

        samples ??= [];
        if (offset != samples.Length)
            Array.Resize(ref samples, offset);
        return new SsdvWavData(format.SampleRate, format.Channels, samples);
    }

    /// <summary>
    /// Streams a RIFF/WAVE file in frame-aligned blocks into <paramref name="onBlock"/> using a fixed-size
    /// reusable buffer (preserving I/Q channel pairing on every callback).
    /// </summary>
    public static SsdvWavFormat Stream(
        string filePath,
        Action<SsdvWavFormat, ReadOnlySpan<float>> onBlock,
        int maxFramesPerBlock = 4096)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        using var fs = File.OpenRead(filePath);
        return Stream(fs, onBlock, maxFramesPerBlock);
    }

    /// <summary>
    /// Streams a seekable RIFF/WAVE stream in frame-aligned blocks into <paramref name="onBlock"/>
    /// using a fixed-size reusable buffer.
    /// </summary>
    public static SsdvWavFormat Stream(
        Stream stream,
        Action<SsdvWavFormat, ReadOnlySpan<float>> onBlock,
        int maxFramesPerBlock = 4096)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(onBlock);
        if (maxFramesPerBlock <= 0)
            throw new ArgumentOutOfRangeException(nameof(maxFramesPerBlock));

        using var br = new BinaryReader(stream, Encoding.ASCII, leaveOpen: true);
        if (Encoding.ASCII.GetString(br.ReadBytes(4)) != "RIFF")
            throw new InvalidDataException("Not a RIFF WAV file.");
        _ = br.ReadUInt32();
        if (Encoding.ASCII.GetString(br.ReadBytes(4)) != "WAVE")
            throw new InvalidDataException("Not a WAVE file.");

        ushort audioFormat = 0;
        ushort channels = 0;
        int sampleRate = 0;
        ushort bitsPerSample = 0;
        long dataOffset = -1;
        long dataLength = 0;

        while (stream.Position + 8 <= stream.Length)
        {
            var chunkId = Encoding.ASCII.GetString(br.ReadBytes(4));
            var chunkSize = (long)br.ReadUInt32();
            var chunkStart = stream.Position;
            var remainingStream = stream.Length - chunkStart;

            if (chunkId == "fmt " && chunkSize >= 16 && chunkSize <= remainingStream)
            {
                audioFormat = br.ReadUInt16();
                channels = br.ReadUInt16();
                sampleRate = br.ReadInt32();
                _ = br.ReadInt32(); // byteRate
                _ = br.ReadUInt16(); // blockAlign
                bitsPerSample = br.ReadUInt16();
                if (audioFormat == 0xFFFE && chunkSize >= 40)
                {
                    _ = br.ReadUInt16(); // cbSize
                    _ = br.ReadUInt16(); // validBits
                    _ = br.ReadUInt32(); // channelMask
                    audioFormat = br.ReadUInt16(); // SubFormat GUID first 2 bytes (1 = PCM, 3 = IEEE float)
                }
            }
            else if (chunkId == "data" && dataOffset < 0)
            {
                dataOffset = chunkStart;
                dataLength = Math.Min(chunkSize, remainingStream);
            }

            if (chunkSize > remainingStream)
                break;

            var next = chunkStart + chunkSize + (chunkSize & 1L);
            if (next > stream.Length)
                break;
            stream.Position = next;
        }

        if (dataOffset < 0 || sampleRate <= 0 || channels is < 1 or > 2)
            throw new InvalidDataException("Unsupported WAV format (expected 1 or 2 channels).");

        var bytesPerSample = bitsPerSample / 8;
        if (bytesPerSample <= 0)
            throw new InvalidDataException($"Unsupported WAV bit depth: {bitsPerSample}.");

        if (!((audioFormat == 1 && bitsPerSample is 16 or 24) || (audioFormat == 3 && bitsPerSample == 32)))
            throw new InvalidDataException($"Unsupported WAV encoding (format={audioFormat}, bits={bitsPerSample}).");

        var frameBytes = channels * bytesPerSample;
        var totalFrames = dataLength / frameBytes;
        var format = new SsdvWavFormat(sampleRate, channels, bitsPerSample, totalFrames);

        if (totalFrames == 0)
            return format;

        stream.Position = dataOffset;

        var blockFrames = (int)Math.Min(maxFramesPerBlock, totalFrames);
        var byteBuffer = new byte[blockFrames * frameBytes];
        var floatBuffer = new float[blockFrames * channels];
        var remainingBytes = totalFrames * frameBytes;

        while (remainingBytes > 0)
        {
            var toRead = (int)Math.Min(byteBuffer.Length, remainingBytes);
            var bytesRead = ReadFullBlock(stream, byteBuffer, toRead);
            var framesRead = bytesRead / frameBytes;
            if (framesRead == 0)
                break;

            var sampleCount = framesRead * channels;
            ConvertBlock(byteBuffer.AsSpan(0, framesRead * frameBytes), floatBuffer.AsSpan(0, sampleCount), audioFormat, bitsPerSample);
            onBlock(format, floatBuffer.AsSpan(0, sampleCount));
            remainingBytes -= (long)framesRead * frameBytes;

            if (bytesRead < toRead)
                break;
        }

        return format;
    }

    private static int ReadFullBlock(Stream stream, byte[] buffer, int count)
    {
        var total = 0;
        while (total < count)
        {
            var n = stream.Read(buffer, total, count - total);
            if (n <= 0)
                break;
            total += n;
        }

        return total;
    }

    private static void ConvertBlock(
        ReadOnlySpan<byte> src,
        Span<float> dst,
        ushort audioFormat,
        ushort bitsPerSample)
    {
        if (audioFormat == 1 && bitsPerSample == 16)
        {
            const float inv = 1f / 32768f;
            for (var i = 0; i < dst.Length; i++)
                dst[i] = BinaryPrimitives.ReadInt16LittleEndian(src.Slice(i * 2, 2)) * inv;
        }
        else if (audioFormat == 3 && bitsPerSample == 32)
        {
            for (var i = 0; i < dst.Length; i++)
                dst[i] = BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(src.Slice(i * 4, 4)));
        }
        else if (audioFormat == 1 && bitsPerSample == 24)
        {
            const float inv = 1f / 8388608f;
            for (var i = 0; i < dst.Length; i++)
            {
                var off = i * 3;
                var val = src[off] | (src[off + 1] << 8) | (src[off + 2] << 16);
                if ((val & 0x800000) != 0)
                    val |= unchecked((int)0xFF000000);
                dst[i] = val * inv;
            }
        }
    }
}
