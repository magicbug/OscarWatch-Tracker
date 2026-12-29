using OscarWatch.Core.Sstv;
using OscarWatch.Core.Sstv.Tx;

namespace OscarWatch.Tests.Sstv;

/// <summary>
/// The public transmit encoder into the receiver. Wider impairment sweeps live in
/// <see cref="SstvRoundTripTests"/> and <see cref="SstvChannelSimulationTests"/>, which run
/// on the same encoder.
/// </summary>
public sealed class SstvTxRoundTripTests
{
    private const int Rate = 24000;

    public static TheoryData<SstvModeId> AllModes() => SstvRoundTripTests.AllModes();

    private static SstvDecodedImage Decode(float[] audio, int rate = Rate) =>
        Assert.Single(SstvRoundTripTests.Decode(SstvTxTestImages.Padded(audio, rate), new SstvDecoderOptions(), rate));

    [Theory]
    [MemberData(nameof(AllModes))]
    public void Every_mode_round_trips(SstvModeId id)
    {
        var mode = SstvModeTable.Get(id);
        var image = SstvTxTestImages.Pattern(mode);
        var result = SstvLoopback.Run(mode, image);

        Assert.NotNull(result);
        Assert.Same(mode, result.Mode);
        Assert.True(result.FromVis);
        Assert.True(result.Complete);
        Assert.True(result.LockPercent > 98, $"lock {result.LockPercent:0.0}%");
        var error = SstvTxTestImages.MeanError(image, result.Image);
        Assert.True(error <= 8, $"{mode.Name}: mean error {error:0.00}");
    }

    [Theory]
    [InlineData(SstvModeId.Robot36, 12000)]
    [InlineData(SstvModeId.Robot36, 44100)]
    [InlineData(SstvModeId.Robot36, 48000)]
    [InlineData(SstvModeId.MartinM4, 44100)]
    [InlineData(SstvModeId.MartinM4, 96000)]
    [InlineData(SstvModeId.ScottieS4, 44100)]
    [InlineData(SstvModeId.Pd50, 48000)]
    public void Edges_land_on_their_column_and_row_at_any_rate(SstvModeId id, int rate)
    {
        var mode = SstvModeTable.Get(id);
        var edge = mode.Width / 4;
        var rowEdge = mode.Height / 2;
        var image = SstvTxTestImages.Make(mode, (x, y) =>
            x >= edge && y >= rowEdge ? (255, 255, 255) : (0, 0, 0));
        var decoded = Decode(SstvEncoder.Encode(mode, image, rate), rate).Image;

        var foundX = Enumerable.Range(1, mode.Width - 1).First(x => decoded.GetPixel(x, rowEdge + 20).G >= 128);
        var foundY = Enumerable.Range(1, mode.Height - 1).First(y => decoded.GetPixel(edge + 100, y).G >= 128);
        Assert.InRange(foundX, edge - 1, edge + 1);
        Assert.InRange(foundY, rowEdge - 1, rowEdge + 1);
    }

    [Theory]
    [InlineData(SstvModeId.Robot36)]
    [InlineData(SstvModeId.Robot72)]
    [InlineData(SstvModeId.Pd50)]
    [InlineData(SstvModeId.MartinM4)]
    [InlineData(SstvModeId.ScottieS4)]
    public void Colour_bars_keep_their_colours(SstvModeId id)
    {
        var mode = SstvModeTable.Get(id);
        (double R, double G, double B)[] bars =
            [(220, 220, 220), (220, 220, 40), (40, 220, 220), (40, 220, 40), (220, 40, 220), (220, 40, 40), (40, 40, 220), (40, 40, 40)];
        var image = SstvTxTestImages.Make(mode, (x, _) => bars[x * bars.Length / mode.Width]);
        var decoded = Decode(SstvEncoder.Encode(mode, image, Rate)).Image;
        for (var i = 0; i < bars.Length; i++)
        {
            var (r, g, b) = decoded.GetPixel((int)((i + 0.5) * mode.Width / bars.Length), mode.Height / 2);
            Assert.InRange(r - bars[i].R, -15, 15);
            Assert.InRange(g - bars[i].G, -15, 15);
            Assert.InRange(b - bars[i].B, -15, 15);
        }
    }

    [Fact]
    public void Two_pictures_back_to_back_both_decode()
    {
        var a = SstvEncoder.Encode(SstvModeTable.MartinM4, SstvTxTestImages.Pattern(SstvModeTable.MartinM4), Rate);
        var b = SstvEncoder.Encode(SstvModeTable.Robot36, SstvTxTestImages.Pattern(SstvModeTable.Robot36), Rate);
        var audio = SstvTxTestImages.Padded(a, Rate).Concat(SstvTxTestImages.Padded(b, Rate)).ToArray();
        var images = SstvRoundTripTests.Decode(audio, new SstvDecoderOptions(), Rate);
        Assert.Equal([SstvModeId.MartinM4, SstvModeId.Robot36], images.Select(i => i.Mode.Id));
    }

    [Theory]
    [InlineData(SstvModeId.MartinM4, 1.004, 0, 0, 0, 10)]
    [InlineData(SstvModeId.ScottieS4, 1.0, 200, 0, 0, 10)]
    [InlineData(SstvModeId.Robot36, 1.0, -150, 5, 0, 12)]
    [InlineData(SstvModeId.MartinM4, 1.0, 0, 0, 0.2, 20)]
    [InlineData(SstvModeId.MartinM2, 1.0, 0, 0, 0.3, 30)]
    public void Impaired_audio_still_decodes(SstvModeId id, double clock, double offset, double drift, double noise, double limit)
    {
        var mode = SstvModeTable.Get(id);
        var image = SstvTxTestImages.Pattern(mode);
        var result = SstvRoundTripTests.DecodeSingle(mode, new SstvTestEncoder.Settings
        {
            ClockRatio = clock, OffsetHz = offset, DriftHzPerSecond = drift, NoiseRms = noise,
        });
        Assert.Same(mode, result.Mode);
        Assert.True(SstvTxTestImages.MeanError(image, result.Image) <= limit);
    }

    [Fact]
    public void Gaussian_noise_added_after_encoding_is_survived()
    {
        var mode = SstvModeTable.MartinM4;
        var image = SstvTxTestImages.Pattern(mode);
        var audio = SstvTxTestImages.Padded(SstvEncoder.Encode(mode, image, Rate), Rate);
        var random = new Random(5);
        for (var i = 0; i < audio.Length; i++)
            audio[i] += (float)(0.2 * Math.Sqrt(-2 * Math.Log(1 - random.NextDouble())) * Math.Cos(2 * Math.PI * random.NextDouble()));
        var result = Assert.Single(SstvRoundTripTests.Decode(audio, new SstvDecoderOptions(), Rate));
        Assert.True(result.LockPercent > 90);
        Assert.True(SstvTxTestImages.MeanError(image, result.Image) < 22);
    }

    [Theory]
    [InlineData(30, 0, 0, 0, 12)]
    [InlineData(16, 0, 0, 0, 20)]
    [InlineData(25, 75, 0, 0, 15)]
    [InlineData(18, 0, 4, 0.3, 30)]
    public void Public_encoder_survives_the_fm_link(double cnr, double deEmphasis, double fade, double dropout, double limit)
    {
        var mode = SstvModeTable.Robot36;
        var image = SstvTxTestImages.Pattern(mode);
        var audio = SstvTxTestImages.Padded(SstvEncoder.Encode(mode, image, Rate), Rate);
        var linked = SstvTestEncoder.OverFmLink(audio, Rate, new SstvTestEncoder.Settings
        {
            CnrDb = cnr,
            DeEmphasisUs = deEmphasis,
            FadePeriodSeconds = fade,
            FadeDepthDb = fade > 0 ? 10 : 0,
            DropoutEverySeconds = dropout > 0 ? 9 : 0,
            DropoutSeconds = dropout,
            DropoutStartSeconds = 5,
        });
        var result = SstvRoundTripTests.Decode(linked, new SstvDecoderOptions(), Rate).First(i => i.Mode == mode);
        Assert.True(result.LockPercent > 70, $"lock {result.LockPercent:0.0}%");
        var error = SstvTxTestImages.MeanError(image, result.Image);
        Assert.True(error <= limit, $"error {error:0.0}");
    }

    [Fact]
    public void Doppler_time_compression_is_survived()
    {
        var mode = SstvModeTable.Pd50;
        var result = SstvRoundTripTests.DecodeSingle(mode, new SstvTestEncoder.Settings { TimeCompressionPpm = 23 });
        SstvRoundTripTests.AssertImageClose(mode, result.Image, 9);
    }

    [Theory]
    [InlineData(SstvModeId.Robot36)]
    [InlineData(SstvModeId.MartinM2)]
    [InlineData(SstvModeId.Pd50)]
    public void Composed_photo_with_callsign_survives(SstvModeId id)
    {
        OscarWatch.Sstv.SstvTxFonts.EnsureLoaded();
        var mode = SstvModeTable.Get(id);
        var doc = SstvTxStarterTemplates.Create(SstvTxStarter.PhotoCallsign);
        doc.Layers[0].ImageId = doc.AddImage(SstvTxComposer.EncodePng(SstvTxTestImages.Pattern(mode)));
        using var composer = new SstvTxComposer();
        var image = composer.Compose(doc, mode, SstvTxComposerTests.Macros);
        var decoded = Decode(SstvEncoder.Encode(mode, image, Rate)).Image;

        var match = SstvImageCompare.Compare(decoded, image, 2);
        Assert.True(match.Ssim > 0.8, $"ssim {match.Ssim:0.00}");

        // The callsign band must keep its shape, which is what makes it readable.
        var expected = SstvImageCompare.Luma(image);
        var actual = SstvImageCompare.Luma(decoded);
        int agree = 0, total = 0;
        for (var i = (int)(0.03 * mode.Height) * mode.Width; i < (int)(0.23 * mode.Height) * mode.Width; i++)
        {
            total++;
            if ((expected[i] > 200) == (actual[i] > 200)) agree++;
        }

        Assert.True(agree > total * 0.9, $"{agree}/{total} callsign pixels agree");

        if (id == SstvModeId.Robot36)
        {
            const string name = "sstv_tx_composed.png";
            if (Environment.GetEnvironmentVariable("OSCARWATCH_WRITE_SSTV_GOLDEN") is { Length: > 0 } dir)
                SstvPngWriter.Save(decoded, Path.Combine(dir, name));
            else
            {
                using var fixture = SkiaSharp.SKBitmap.Decode(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));
                var golden = SstvTxTestImages.Make(mode, (x, y) => { var c = fixture.GetPixel(x, y); return (c.Red, c.Green, c.Blue); });
                Assert.True(SstvImageCompare.Compare(decoded, golden, 2).Ssim > 0.9);
            }
        }
    }

    [Fact]
    public void Loopback_can_be_cancelled()
    {
        var mode = SstvModeTable.Robot36;
        Assert.Throws<OperationCanceledException>(() =>
            SstvLoopback.Run(mode, new SstvImage(mode.Width, mode.Height), new CancellationToken(true)));
    }
}
