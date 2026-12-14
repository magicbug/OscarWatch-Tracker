using System.Buffers.Binary;
using System.Text;

namespace OscarWatch.Core.Ssdv;

/// <summary>Decoded WAV samples preserving channel count (1 = mono audio, 2 = stereo I/Q interleaved).</summary>
public sealed record SsdvWavData(int SampleRate, int Channels, float[] Samples);

/// <summary>
/// Minimal RIFF/WAVE reader for SSDV offline decoding supporting PCM 16-bit, PCM 24-bit,
/// and IEEE Float 32-bit in either mono audio (1 channel) or stereo I/Q (2 channels interleaved).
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
        using var br = new BinaryReader(stream, Encoding.ASCII, leaveOpen: true);
        if (Encoding.ASCII.GetString(br.ReadBytes(4)) != "RIFF")
            throw new InvalidDataException("Not a RIFF WAV file.");
        _ = br.ReadInt32();
        if (Encoding.ASCII.GetString(br.ReadBytes(4)) != "WAVE")
            throw new InvalidDataException("Not a WAVE file.");

        ushort audioFormat = 0;
        ushort channels = 0;
        int sampleRate = 0;
        ushort bitsPerSample = 0;
        byte[]? dataBytes = null;

        while (stream.Position + 8 <= stream.Length)
        {
            var chunkId = Encoding.ASCII.GetString(br.ReadBytes(4));
            var chunkSize = br.ReadInt32();
            if (chunkSize < 0 || stream.Position + chunkSize > stream.Length)
                break;

            var chunkStart = stream.Position;
            if (chunkId == "fmt " && chunkSize >= 16)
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
            else if (chunkId == "data")
            {
                dataBytes = br.ReadBytes(chunkSize);
            }

            var next = chunkStart + chunkSize + (chunkSize & 1);
            if (next > stream.Length)
                break;
            stream.Position = next;
        }

        if (dataBytes is null || sampleRate <= 0 || channels is < 1 or > 2)
            throw new InvalidDataException("Unsupported WAV format (expected 1 or 2 channels).");

        var bytesPerSample = bitsPerSample / 8;
        if (bytesPerSample <= 0)
            throw new InvalidDataException($"Unsupported WAV bit depth: {bitsPerSample}.");

        var totalSamples = dataBytes.Length / bytesPerSample;
        var samples = new float[totalSamples];

        if (audioFormat == 1 && bitsPerSample == 16)
        {
            const float inv = 1f / 32768f;
            for (var i = 0; i < totalSamples; i++)
                samples[i] = BinaryPrimitives.ReadInt16LittleEndian(dataBytes.AsSpan(i * 2, 2)) * inv;
        }
        else if (audioFormat == 3 && bitsPerSample == 32)
        {
            for (var i = 0; i < totalSamples; i++)
                samples[i] = BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(dataBytes.AsSpan(i * 4, 4)));
        }
        else if (audioFormat == 1 && bitsPerSample == 24)
        {
            const float inv = 1f / 8388608f;
            for (var i = 0; i < totalSamples; i++)
            {
                var off = i * 3;
                var val = dataBytes[off] | (dataBytes[off + 1] << 8) | (dataBytes[off + 2] << 16);
                if ((val & 0x800000) != 0)
                    val |= unchecked((int)0xFF000000);
                samples[i] = val * inv;
            }
        }
        else
        {
            throw new InvalidDataException($"Unsupported WAV encoding (format={audioFormat}, bits={bitsPerSample}).");
        }

        return new SsdvWavData(sampleRate, channels, samples);
    }
}
