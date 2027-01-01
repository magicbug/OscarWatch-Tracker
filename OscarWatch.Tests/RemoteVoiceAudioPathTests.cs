using OscarWatch.Core.RemoteLink;

namespace OscarWatch.Tests;

public sealed class RemoteVoiceAudioPathTests
{
    [Theory]
    [InlineData(0.0f, 0.0f)]
    [InlineData(0.5f, 0.5f)]
    [InlineData(-0.75f, -0.75f)]
    [InlineData(0.9f, 0.9f)]
    public void Soft_clip_leaves_levels_below_the_knee_unchanged(float input, float expected)
    {
        Assert.Equal(expected, VoiceAudioLimit.SoftClip(input));
    }

    [Theory]
    [InlineData(1.4f)]
    [InlineData(-2.0f)]
    [InlineData(8.0f)]
    public void Soft_clip_keeps_hot_samples_inside_the_opus_range(float input)
    {
        var limited = VoiceAudioLimit.SoftClip(input);
        Assert.InRange(limited, -1f, 1f);
        Assert.Equal(Math.Sign(input), Math.Sign(limited));
        Assert.True(Math.Abs(limited) > 0.9f);
    }

    [Fact]
    public void Soft_clip_replaces_non_finite_samples_with_silence()
    {
        Assert.Equal(0f, VoiceAudioLimit.SoftClip(float.NaN));
        Assert.Equal(0f, VoiceAudioLimit.SoftClip(float.PositiveInfinity));
    }

    [Fact]
    public void Chunked_48k_to_16k_keeps_a_one_kilohertz_tone()
    {
        var resampler = VoiceResampler.Create(48000, 16000);
        var output = new List<float>();
        var chunk = new float[512];
        var phase = 0.0;
        for (var n = 0; n < 48000; n += chunk.Length)
        {
            var count = Math.Min(chunk.Length, 48000 - n);
            for (var i = 0; i < count; i++)
            {
                chunk[i] = (float)Math.Sin(phase);
                phase += 2 * Math.PI * 1000 / 48000;
            }

            resampler.Process(chunk.AsSpan(0, count), output);
        }

        Assert.InRange(output.Count, 15900, 16100);
        var skip = output.Count / 4;
        var rms = Math.Sqrt(output.Skip(skip).Take(output.Count / 2).Average(s => (double)s * s));
        var gainDb = 20 * Math.Log10(rms / Math.Sqrt(0.5));
        Assert.InRange(gainDb, -0.5, 0.5);
    }

    [Fact]
    public void Chunked_48k_to_16k_rejects_a_tone_that_would_alias()
    {
        var resampler = VoiceResampler.Create(48000, 16000);
        var output = new List<float>();
        var input = new float[48000];
        for (var i = 0; i < input.Length; i++)
            input[i] = (float)Math.Sin(2 * Math.PI * 12000 * i / 48000);

        for (var n = 0; n < input.Length; n += 512)
            resampler.Process(input.AsSpan(n, Math.Min(512, input.Length - n)), output);

        var skip = output.Count / 4;
        var rms = Math.Sqrt(output.Skip(skip).Take(output.Count / 2).Average(s => (double)s * s));
        var gainDb = 20 * Math.Log10(Math.Max(rms, 1e-12) / Math.Sqrt(0.5));
        Assert.True(gainDb < -40, $"12 kHz was only {gainDb:0.0} dB down after conversion to 16 kHz");
    }

    [Fact]
    public void Chunked_output_length_matches_a_single_pass()
    {
        var input = new float[48000];
        for (var i = 0; i < input.Length; i++)
            input[i] = (float)Math.Sin(2 * Math.PI * 700 * i / 48000);

        var once = VoiceResampler.Create(48000, 16000).ProcessAll(input);
        var chunked = new List<float>();
        var resampler = VoiceResampler.Create(48000, 16000);
        for (var n = 0; n < input.Length; n += 512)
            resampler.Process(input.AsSpan(n, Math.Min(512, input.Length - n)), chunked);

        Assert.Equal(once.Length, chunked.Count);
    }
}
