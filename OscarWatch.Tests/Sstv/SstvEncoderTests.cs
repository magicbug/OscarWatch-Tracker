using OscarWatch.Core.Sstv;

namespace OscarWatch.Tests.Sstv;

internal static class SstvTxTestImages
{
    public static SstvImage Pattern(SstvMode mode) =>
        Make(mode, (x, y) => SstvTestEncoder.TestPattern(x, y, mode.Width, mode.Height));

    public static SstvImage Solid(SstvMode mode, double r, double g, double b) => Make(mode, (_, _) => (r, g, b));

    public static SstvImage Make(SstvMode mode, SstvPixelSource pixel)
    {
        var image = new SstvImage(mode.Width, mode.Height);
        for (var y = 0; y < mode.Height; y++)
        {
            for (var x = 0; x < mode.Width; x++)
            {
                var (r, g, b) = pixel(x, y);
                image.SetPixel(x, y, r, g, b);
            }
        }

        return image;
    }

    public static float[] Head(SstvMode mode, SstvImage image, int rate, double seconds)
    {
        var stream = new SstvEncoderStream(mode, image, rate);
        var audio = new float[Math.Min(stream.TotalSamples, (long)(seconds * rate))];
        stream.Read(audio);
        return audio;
    }

    public static double LineStartMs(SstvMode mode, int line) =>
        SstvEncoder.VisMs + mode.LeadInMs + line * mode.LineMs;

    public static double SegmentStartMs(SstvMode mode, int line, int index) =>
        LineStartMs(mode, line) + mode.Segments.Take(index).Sum(s => s.Ms);

    public static int IndexOf(SstvMode mode, SstvChannel channel) =>
        mode.Segments.Select((s, i) => (s, i)).First(p => p.s.Channel == channel).i;

    /// <summary>Frequency over a span from interpolated rising zero crossings.</summary>
    public static double MeasureHz(float[] audio, int rate, double startMs, double lengthMs)
    {
        var from = Math.Max(1, (int)Math.Ceiling(startMs * rate / 1000.0));
        var to = Math.Min(audio.Length, (int)Math.Floor((startMs + lengthMs) * rate / 1000.0));
        double first = -1, last = -1;
        var crossings = 0;
        for (var i = from; i < to; i++)
        {
            if (audio[i - 1] < 0 && audio[i] >= 0)
            {
                var at = i - 1 + audio[i - 1] / (double)(audio[i - 1] - audio[i]);
                if (first < 0)
                    first = at;
                last = at;
                crossings++;
            }
        }

        Assert.True(crossings >= 2, $"too few cycles in {lengthMs} ms at {startMs} ms");
        return (crossings - 1) * rate / (last - first);
    }

    /// <summary>Frequency of one scan, measured away from its edges.</summary>
    public static double ScanHz(SstvMode mode, float[] audio, int rate, int line, SstvChannel channel)
    {
        var i = IndexOf(mode, channel);
        var ms = mode.Segments[i].Ms;
        return MeasureHz(audio, rate, SegmentStartMs(mode, line, i) + ms * 0.2, ms * 0.6);
    }

    public static double Hz(double value) => 1500 + Math.Clamp(value, 0, 255) / 255.0 * 800;

    public static float[] Padded(float[] audio, int rate)
    {
        var lead = rate / 2;
        var padded = new float[lead + audio.Length + rate];
        audio.CopyTo(padded, lead);
        return padded;
    }

    public static double MeanError(SstvImage expected, SstvImage actual)
    {
        var margin = Math.Max(2, expected.Width / 64);
        double total = 0;
        var count = 0;
        for (var y = 2; y < expected.Height - 2; y++)
        {
            for (var x = margin; x < expected.Width - margin; x++)
            {
                var a = expected.GetPixel(x, y);
                var b = actual.GetPixel(x, y);
                total += Math.Abs(a.R - b.R) + Math.Abs(a.G - b.G) + Math.Abs(a.B - b.B);
                count += 3;
            }
        }

        return total / count;
    }
}

public sealed class SstvEncoderTests
{
    private const int Rate = 48000;

    public static TheoryData<SstvModeId> AllModes() => SstvRoundTripTests.AllModes();

    [Theory]
    [MemberData(nameof(AllModes))]
    public void Vis_header_carries_the_mode_code_with_even_parity(SstvModeId id)
    {
        var mode = SstvModeTable.Get(id);
        var audio = SstvTxTestImages.Head(mode, SstvTxTestImages.Solid(mode, 0, 0, 0), Rate, 1.0);

        Assert.Equal(1900, SstvTxTestImages.MeasureHz(audio, Rate, 10, 280), 0);
        Assert.Equal(1200, SstvTxTestImages.MeasureHz(audio, Rate, 301, 8), 0);
        Assert.Equal(1900, SstvTxTestImages.MeasureHz(audio, Rate, 320, 280), 0);
        Assert.Equal(1200, SstvTxTestImages.MeasureHz(audio, Rate, 612, 26), 0);

        int Bit(int i)
        {
            var hz = SstvTxTestImages.MeasureHz(audio, Rate, 642 + i * 30, 26);
            Assert.True(Math.Abs(hz - 1100) < 2 || Math.Abs(hz - 1300) < 2, $"bit {i} at {hz} Hz");
            return hz < 1200 ? 1 : 0;
        }

        var code = 0;
        var ones = 0;
        for (var i = 0; i < 7; i++)
        {
            var bit = Bit(i);
            code |= bit << i;
            ones += bit;
        }

        ones += Bit(7);
        Assert.Equal(mode.VisCode, code);
        Assert.Equal(0, ones % 2);
        Assert.Equal(1200, SstvTxTestImages.MeasureHz(audio, Rate, 882, 26), 0);
    }

    [Theory]
    [MemberData(nameof(AllModes))]
    public void Every_line_has_its_sync_pulse_and_the_length_is_exact(SstvModeId id)
    {
        var mode = SstvModeTable.Get(id);
        const int rate = 24000;
        var audio = SstvEncoder.Encode(mode, SstvTxTestImages.Solid(mode, 255, 255, 255), rate);
        var sync = SstvTxTestImages.IndexOf(mode, SstvChannel.Sync);

        for (var line = 0; line < mode.TransmittedLines; line++)
        {
            var hz = SstvTxTestImages.MeasureHz(audio, rate, SstvTxTestImages.SegmentStartMs(mode, line, sync) + 0.3, mode.SyncMs - 0.6);
            Assert.InRange(hz, 1195, 1205);
        }

        var expected = (0.91 + mode.ImageSeconds) * rate;
        Assert.InRange(audio.Length, expected - 1, expected + 1);
        Assert.Equal(mode.TransmittedLines, SstvEncoderStream.LineAt(mode, audio.Length + 1, rate));
    }

    [Theory]
    [InlineData(12000)]
    [InlineData(24000)]
    [InlineData(44100)]
    [InlineData(48000)]
    [InlineData(96000)]
    public void Duration_is_within_one_sample_at_every_rate(int rate)
    {
        foreach (var mode in SstvModeTable.All)
        {
            var stream = new SstvEncoderStream(mode, new SstvImage(mode.Width, mode.Height), rate);
            var expected = SstvEncoder.DurationSeconds(mode) * rate;
            Assert.InRange(stream.TotalSamples, expected - 1, expected + 1);
        }
    }

    [Theory]
    [InlineData(SstvModeId.ScottieS1)]
    [InlineData(SstvModeId.ScottieS2)]
    [InlineData(SstvModeId.ScottieS3)]
    [InlineData(SstvModeId.ScottieS4)]
    [InlineData(SstvModeId.ScottieDx)]
    public void Scottie_sends_a_lead_in_sync_before_the_first_line(SstvModeId id)
    {
        var mode = SstvModeTable.Get(id);
        var audio = SstvTxTestImages.Head(mode, SstvTxTestImages.Solid(mode, 255, 255, 255), Rate, 1.0);
        Assert.InRange(SstvTxTestImages.MeasureHz(audio, Rate, 910.5, 8), 1198, 1202);
        Assert.InRange(SstvTxTestImages.MeasureHz(audio, Rate, 922, 40), 2298, 2302);
    }

    [Theory]
    [MemberData(nameof(AllModes))]
    public void Black_and_white_sit_at_the_ends_of_the_band(SstvModeId id)
    {
        var mode = SstvModeTable.Get(id);
        var channel = mode.ColourSpace == SstvColourSpace.Rgb ? SstvChannel.Green : SstvChannel.Y0;
        var seconds = (SstvTxTestImages.LineStartMs(mode, 1)) / 1000;
        var black = SstvTxTestImages.Head(mode, SstvTxTestImages.Solid(mode, 0, 0, 0), Rate, seconds);
        var white = SstvTxTestImages.Head(mode, SstvTxTestImages.Solid(mode, 255, 255, 255), Rate, seconds);
        Assert.InRange(SstvTxTestImages.ScanHz(mode, black, Rate, 0, channel), 1499, 1501);
        Assert.InRange(SstvTxTestImages.ScanHz(mode, white, Rate, 0, channel), 2299, 2301);
    }

    [Theory]
    [InlineData(SstvModeId.MartinM1)]
    [InlineData(SstvModeId.ScottieS1)]
    [InlineData(SstvModeId.WraaseSc2180)]
    public void Rgb_channels_go_out_in_their_own_scans(SstvModeId id)
    {
        var mode = SstvModeTable.Get(id);
        var audio = SstvTxTestImages.Head(mode, SstvTxTestImages.Solid(mode, 200, 100, 40), Rate, 2);
        Assert.InRange(SstvTxTestImages.ScanHz(mode, audio, Rate, 0, SstvChannel.Red) - SstvTxTestImages.Hz(200), -1, 1);
        Assert.InRange(SstvTxTestImages.ScanHz(mode, audio, Rate, 0, SstvChannel.Green) - SstvTxTestImages.Hz(100), -1, 1);
        Assert.InRange(SstvTxTestImages.ScanHz(mode, audio, Rate, 0, SstvChannel.Blue) - SstvTxTestImages.Hz(40), -1, 1);
    }

    [Theory]
    [InlineData(SstvModeId.Pd50)]
    [InlineData(SstvModeId.Pd120)]
    [InlineData(SstvModeId.Pd290)]
    public void Pd_sends_both_rows_and_their_average_chroma(SstvModeId id)
    {
        var mode = SstvModeTable.Get(id);
        (double R, double G, double B) top = (200, 60, 50), bottom = (60, 160, 180);
        var audio = SstvTxTestImages.Head(mode, SstvTxTestImages.Make(mode, (_, y) => y % 2 == 0 ? top : bottom), Rate, 2);
        AssertTone(SstvEncoder.Luma(top), SstvTxTestImages.ScanHz(mode, audio, Rate, 0, SstvChannel.Y0));
        AssertTone(SstvEncoder.Luma(bottom), SstvTxTestImages.ScanHz(mode, audio, Rate, 0, SstvChannel.Y1));
        AssertTone((SstvEncoder.Cr(top) + SstvEncoder.Cr(bottom)) / 2, SstvTxTestImages.ScanHz(mode, audio, Rate, 0, SstvChannel.RMinusY));
        AssertTone((SstvEncoder.Cb(top) + SstvEncoder.Cb(bottom)) / 2, SstvTxTestImages.ScanHz(mode, audio, Rate, 0, SstvChannel.BMinusY));
    }

    [Fact]
    public void Robot36_alternates_chroma_and_marks_it_with_the_separator()
    {
        var mode = SstvModeTable.Robot36;
        (double R, double G, double B) even = (200, 60, 50), odd = (180, 90, 70);
        var audio = SstvTxTestImages.Head(mode, SstvTxTestImages.Make(mode, (_, y) => y % 2 == 0 ? even : odd), 96000, 1.3);
        AssertTone((SstvEncoder.Cr(even) + SstvEncoder.Cr(odd)) / 2, SstvTxTestImages.ScanHz(mode, audio, 96000, 0, SstvChannel.AlternatingChroma));
        AssertTone((SstvEncoder.Cb(even) + SstvEncoder.Cb(odd)) / 2, SstvTxTestImages.ScanHz(mode, audio, 96000, 1, SstvChannel.AlternatingChroma));
        Assert.InRange(SstvTxTestImages.MeasureHz(audio, 96000, SstvTxTestImages.SegmentStartMs(mode, 0, 3) + 0.2, 4.1), 1495, 1505);
        Assert.InRange(SstvTxTestImages.MeasureHz(audio, 96000, SstvTxTestImages.SegmentStartMs(mode, 1, 3) + 0.2, 4.1), 2295, 2305);
        Assert.Equal(1900, SstvEncoder.GapHz(mode, 4, 0));
    }

    [Fact]
    public void Robot72_marks_each_chroma_scan()
    {
        var mode = SstvModeTable.Robot72;
        Assert.Equal(1500, SstvEncoder.GapHz(mode, 1, 0));
        Assert.Equal(1500, SstvEncoder.GapHz(mode, 3, 0));
        Assert.Equal(1900, SstvEncoder.GapHz(mode, 4, 0));
        Assert.Equal(2300, SstvEncoder.GapHz(mode, 6, 0));
        Assert.Equal(1900, SstvEncoder.GapHz(mode, 7, 0));
    }

    [Theory]
    [MemberData(nameof(AllModes))]
    public void Phase_runs_on_across_every_boundary(SstvModeId id)
    {
        var mode = SstvModeTable.Get(id);
        var image = SstvTxTestImages.Make(mode, (x, y) => ((x / 8 + y) % 2 == 0) ? (255, 255, 255) : (0, 0, 0));
        var audio = SstvTxTestImages.Head(mode, image, Rate, (SstvTxTestImages.LineStartMs(mode, 3)) / 1000);
        var limit = 0.5 * 2 * Math.PI * 2300 / Rate + 1e-4;
        for (var i = 1; i < audio.Length; i++)
        {
            if (Math.Abs(audio[i] - audio[i - 1]) > limit)
                Assert.Fail($"{mode.Name}: click at sample {i}");
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(333)]
    [InlineData(4096)]
    [InlineData(100000)]
    public void Streamed_chunks_match_the_whole_buffer(int chunk)
    {
        var mode = SstvModeTable.MartinM4;
        const int rate = 12000;
        var image = SstvTxTestImages.Pattern(mode);
        var whole = SstvEncoder.Encode(mode, image, rate);
        var stream = new SstvEncoderStream(mode, image, rate);
        var buffer = new float[chunk];
        var at = 0;
        var limit = chunk == 1 ? 20000 : whole.Length;
        while (at < limit)
        {
            var n = stream.Read(buffer);
            Assert.True(n > 0);
            Assert.True(whole.AsSpan(at, n).SequenceEqual(buffer.AsSpan(0, n)));
            at += n;
        }

        if (chunk > 1)
        {
            Assert.Equal(whole.Length, at);
            Assert.True(stream.IsFinished);
            Assert.Equal(0, stream.Read(buffer));
        }
    }

    [Fact]
    public void Progress_follows_the_line_being_sent()
    {
        var mode = SstvModeTable.Robot36;
        var stream = new SstvEncoderStream(mode, new SstvImage(mode.Width, mode.Height), 12000);
        Assert.Equal(-1, stream.CurrentLine);
        stream.Read(new float[(int)((0.91 + 0.15 * 10 + 0.05) * 12000)]);
        Assert.Equal(10, stream.CurrentLine);
        Assert.Equal(10, SstvEncoderStream.LineAt(mode, stream.SamplesGenerated, 12000));
        Assert.Equal(-1, SstvEncoderStream.LineAt(mode, 100, 12000));
    }

    [Fact]
    public void Amplitude_scales_the_output()
    {
        var mode = SstvModeTable.Robot36;
        var stream = new SstvEncoderStream(mode, new SstvImage(mode.Width, mode.Height), Rate, 0.25);
        var audio = new float[Rate / 4];
        stream.Read(audio);
        Assert.InRange(audio.Max(), 0.249, 0.2501);
    }

    [Fact]
    public void Bad_input_is_refused()
    {
        var mode = SstvModeTable.Robot36;
        var good = new SstvImage(mode.Width, mode.Height);
        Assert.Throws<ArgumentException>(() => new SstvEncoderStream(mode, new SstvImage(10, 10), Rate));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SstvEncoderStream(mode, good, 4000));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SstvEncoderStream(mode, good, Rate, 1.5));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SstvEncoderStream(mode, good, Rate, double.NaN));
    }

    [Fact]
    public void Changing_the_picture_after_the_start_does_not_change_the_audio()
    {
        var mode = SstvModeTable.MartinM4;
        var image = SstvTxTestImages.Solid(mode, 255, 255, 255);
        var stream = new SstvEncoderStream(mode, image, Rate);
        Array.Clear(image.Rgb);
        var audio = new float[Rate * 2];
        stream.Read(audio);
        Assert.InRange(SstvTxTestImages.ScanHz(mode, audio, Rate, 0, SstvChannel.Green), 2299, 2301);
    }

    [Theory]
    [InlineData(SstvModeId.Robot36)]
    [InlineData(SstvModeId.Pd120)]
    [InlineData(SstvModeId.MartinM1)]
    [InlineData(SstvModeId.ScottieS1)]
    public void Golden_wav_still_matches(SstvModeId id)
    {
        // The header and the first lines, kept short so the fixtures stay small.
        var mode = SstvModeTable.Get(id);
        const int rate = 12000;
        var audio = SstvTxTestImages.Head(mode, SstvTxTestImages.Pattern(mode), rate, 3.0);
        var name = $"sstv_tx_{id}.wav";
        if (Environment.GetEnvironmentVariable("OSCARWATCH_WRITE_SSTV_GOLDEN") is { Length: > 0 } dir)
        {
            WriteWav(Path.Combine(dir, name), audio, rate);
            return;
        }

        var (golden, goldenRate) = SstvWavReader.Read(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));
        Assert.Equal(rate, goldenRate);
        Assert.Equal(golden.Length, audio.Length);
        for (var i = 0; i < audio.Length; i++)
        {
            if (Math.Abs(audio[i] - golden[i]) > 3.0 / 32768)
                Assert.Fail($"{mode.Name} drifted from the golden WAV at sample {i}");
        }
    }

    private static void AssertTone(double value, double hz) =>
        Assert.InRange(hz - SstvTxTestImages.Hz(value), -1.5, 1.5);

    private static void WriteWav(string path, float[] audio, int rate)
    {
        using var w = new BinaryWriter(File.Create(path));
        w.Write("RIFF"u8);
        w.Write(36 + audio.Length * 2);
        w.Write("WAVEfmt "u8);
        w.Write(16);
        w.Write((short)1);
        w.Write((short)1);
        w.Write(rate);
        w.Write(rate * 2);
        w.Write((short)2);
        w.Write((short)16);
        w.Write("data"u8);
        w.Write(audio.Length * 2);
        foreach (var s in audio)
            w.Write((short)Math.Round(s * 32767));
    }
}
