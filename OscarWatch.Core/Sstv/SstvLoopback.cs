namespace OscarWatch.Core.Sstv;

/// <summary>Encodes a picture and decodes it again in software, without touching the radio.</summary>
public static class SstvLoopback
{
    public const int SampleRate = 24000;

    public static SstvDecodedImage? Run(SstvMode mode, SstvImage image, CancellationToken cancellationToken = default)
    {
        var decoder = new SstvDecoder(SampleRate);
        SstvDecodedImage? result = null;
        decoder.ImageCompleted += (_, decoded) => result ??= decoded;

        decoder.Process(new float[SampleRate / 2]);
        var stream = new SstvEncoderStream(mode, image, SampleRate);
        var chunk = new float[4096];
        int n;
        while ((n = stream.Read(chunk)) > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            decoder.Process(chunk.AsSpan(0, n));
        }

        decoder.Process(new float[SampleRate]);
        decoder.Flush();
        return result;
    }
}
