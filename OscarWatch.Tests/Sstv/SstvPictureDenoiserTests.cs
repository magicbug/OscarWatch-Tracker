using OscarWatch.Core.Sstv;

namespace OscarWatch.Tests.Sstv;

public sealed class SstvPictureDenoiserTests
{
    private static SstvImage MakeCleanScene(int width = 160, int height = 128)
    {
        var img = new SstvImage(width, height);
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                // Smooth sky gradient + crisp horizontal and vertical colour bars.
                double r = 30 + 140.0 * y / height;
                double g = 60 + 110.0 * x / width;
                double b = 180 - 90.0 * y / height;
                if (y is >= 32 and < 52 && x is >= 24 and < 120)
                {
                    r = (x / 8) % 2 == 0 ? 235 : 25;
                    g = (x / 8) % 2 == 0 ? 235 : 30;
                    b = (x / 8) % 2 == 0 ? 235 : 40;
                }
                img.SetPixel(x, y, r, g, b);
            }
        }
        return img;
    }

    private static SstvImage AddFmSpeckle(SstvImage clean, int seed = 145800)
    {
        var noisy = clean.Clone();
        var rng = new Random(seed);
        var rgb = noisy.Rgb;
        for (var i = 0; i < rgb.Length; i += 3)
        {
            var gauss = (rng.NextDouble() + rng.NextDouble() + rng.NextDouble() - 1.5) * 46.0;
            var click = rng.NextDouble() < 0.05 ? (rng.NextDouble() < 0.5 ? -140.0 : 140.0) : 0.0;
            for (var c = 0; c < 3; c++)
                rgb[i + c] = (byte)Math.Clamp(Math.Round(rgb[i + c] + gauss + click), 0, 255);
        }
        return noisy;
    }

    private static double MeanAbsError(SstvImage a, SstvImage b, int yFrom = 0, int yTo = -1, int xFrom = 0, int xTo = -1)
    {
        if (yTo < 0) yTo = a.Height;
        if (xTo < 0) xTo = a.Width;
        long sum = 0;
        long count = 0;
        for (var y = yFrom; y < yTo; y++)
        {
            for (var x = xFrom; x < xTo; x++)
            {
                var pa = a.GetPixel(x, y);
                var pb = b.GetPixel(x, y);
                sum += Math.Abs(pa.R - pb.R) + Math.Abs(pa.G - pb.G) + Math.Abs(pa.B - pb.B);
                count += 3;
            }
        }
        return count == 0 ? 0 : (double)sum / count;
    }

    [Theory]
    [InlineData(3)]
    [InlineData(5)]
    [InlineData(7)]
    public void Denoise_reduces_fm_speckle_error(int patchSize)
    {
        var clean = MakeCleanScene();
        var noisy = AddFmSpeckle(clean);
        var beforeErr = MeanAbsError(clean, noisy);

        var options = new SstvDenoiseOptions
        {
            Strength = SstvDenoiseOptions.DefaultStrength,
            PatchSize = patchSize,
            PreserveCleanAreas = true,
        };

        var denoised = SstvPictureDenoiser.Denoise(noisy, options);
        var afterErr = MeanAbsError(clean, denoised);

        Assert.True(afterErr < beforeErr * 0.70, $"Patch {patchSize}: error before={beforeErr:0.00}, after={afterErr:0.00}");
    }

    [Fact]
    public void Clean_picture_is_not_visibly_softened_at_default_strength()
    {
        var clean = MakeCleanScene();
        var options = new SstvDenoiseOptions(); // Default strength 28, PreserveCleanAreas = true

        var denoised = SstvPictureDenoiser.Denoise(clean, options);
        var diff = MeanAbsError(clean, denoised);

        Assert.True(diff < 0.5, $"Clean picture mean RGB diff at default strength was {diff:0.000} (expected < 0.5)");
    }

    [Fact]
    public void Denoise_never_mutates_source_image()
    {
        var source = AddFmSpeckle(MakeCleanScene());
        var snapshot = source.Rgb.ToArray();

        _ = SstvPostProcessPipeline.Run(source, new SstvPostProcessOptions());

        Assert.Equal(snapshot, source.Rgb);
    }

    [Fact]
    public void Protected_noise_bands_and_sync_margins_remain_bit_for_bit_untouched()
    {
        var img = AddFmSpeckle(MakeCleanScene(160, 140));
        var rng = new Random(999);
        // Inject pure FM snow into top 16 rows and bottom 16 rows, plus a 12px left sync bar.
        for (var y = 0; y < img.Height; y++)
        {
            var isSnowBand = y < 16 || y >= img.Height - 16;
            for (var x = 0; x < img.Width; x++)
            {
                if (isSnowBand || x < 12)
                    img.SetPixel(x, y, rng.Next(256), rng.Next(256), rng.Next(256));
            }
        }

        var options = new SstvPostProcessOptions
        {
            Denoise = new SstvDenoiseOptions { Strength = 45, PatchSize = 5 },
            BandProtection = new SstvBandProtectionOptions
            {
                Enabled = true,
                AutoDetect = true,
                AutoSensitivity = 50,
                LeftSyncMarginPx = 12,
                RightMarginPx = 6,
            },
        };

        var result = SstvPostProcessPipeline.Run(img, options);

        // Auto-detector should have caught the top and bottom pure-snow bands.
        Assert.True(result.ProtectionMask.AutoTopRows >= 12, $"Expected auto top rows >= 12, got {result.ProtectionMask.AutoTopRows}");
        Assert.True(result.ProtectionMask.AutoBottomRows >= 12, $"Expected auto bottom rows >= 12, got {result.ProtectionMask.AutoBottomRows}");

        // Every protected pixel (auto rows + left/right margins) must be bit-for-bit identical.
        for (var y = 0; y < img.Height; y++)
        {
            for (var x = 0; x < img.Width; x++)
            {
                if (result.ProtectionMask.IsProtected(x, y, img.Width))
                    Assert.Equal(img.GetPixel(x, y), result.Image.GetPixel(x, y));
            }
        }
    }

    [Fact]
    public void Denoise_honours_cancellation()
    {
        var img = AddFmSpeckle(MakeCleanScene(160, 128));
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.Throws<OperationCanceledException>(() =>
            SstvPostProcessPipeline.Run(img, new SstvPostProcessOptions(), cancellationToken: cts.Token));
    }

    [Fact]
    public void Catalog_parses_denoised_and_processed_copies_and_build_copy_path_never_overwrites()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "oscarwatch-pp-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var original = Path.Combine(tempDir, "20261209_181500Z_ISS_Pd120.png");
            File.WriteAllBytes(original, [1, 2, 3]);

            var copy1 = SstvPostProcessPipeline.BuildCopyPath(original, tempDir, DateTime.UtcNow, SstvModeTable.Pd120, "ISS");
            Assert.Equal(Path.Combine(tempDir, "20261209_181500Z_ISS_Pd120_denoised.png"), copy1);
            File.WriteAllBytes(copy1, [1, 2, 3]);

            var copy2 = SstvPostProcessPipeline.BuildCopyPath(original, tempDir, DateTime.UtcNow, SstvModeTable.Pd120, "ISS");
            Assert.Equal(Path.Combine(tempDir, "20261209_181500Z_ISS_Pd120_denoised_2.png"), copy2);

            // Re-processing a denoised copy should not stack "_denoised_denoised".
            var copyFromCopy = SstvPostProcessPipeline.BuildCopyPath(copy1, tempDir, DateTime.UtcNow, SstvModeTable.Pd120, "ISS");
            Assert.Equal(Path.Combine(tempDir, "20261209_181500Z_ISS_Pd120_denoised_2.png"), copyFromCopy);

            // Catalog should still parse UTC time, satellite, and mode from derived filenames.
            var desc1 = SstvPictureCatalog.Describe(copy1, DateTime.UtcNow, 123);
            Assert.Equal("ISS", desc1.Satellite);
            Assert.Equal(SstvModeTable.Pd120, desc1.Mode);
            Assert.Equal(new DateTime(2026, 12, 9, 18, 15, 0, DateTimeKind.Utc), desc1.ReceivedUtc);

            var combinedDenoised = Path.Combine(tempDir, "20261209_181500Z_ISS_Pd120_combined_denoised_2.png");
            var desc2 = SstvPictureCatalog.Describe(combinedDenoised, DateTime.UtcNow, 456);
            Assert.Equal("ISS", desc2.Satellite);
            Assert.Equal(SstvModeTable.Pd120, desc2.Mode);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void Slant_and_phase_wraps_horizontally_and_straightens_lines()
    {
        var img = new SstvImage(100, 60);
        // Draw a vertical white line at x = 20.
        for (var y = 0; y < img.Height; y++)
            img.SetPixel(20, y, 255, 255, 255);

        // Shift right by 15 px via phase wrap: line should move to x = 35.
        var shifted = SstvPostProcessStages.ApplySlantAndPhase(img, new SstvSlantPhaseOptions { PhaseShiftPx = 15 });
        Assert.Equal((255, 255, 255), shifted.GetPixel(35, 30));
        Assert.Equal((0, 0, 0), shifted.GetPixel(20, 30));

        // Wrap across right edge: shifting by +90 moves x=20 to (20+90)%100 = 10.
        var wrapped = SstvPostProcessStages.ApplySlantAndPhase(img, new SstvSlantPhaseOptions { PhaseShiftPx = 90 });
        Assert.Equal((255, 255, 255), wrapped.GetPixel(10, 30));
    }

    [Fact]
    public void Tone_auto_levels_stretches_washed_out_image_while_protecting_masked_rows()
    {
        var img = new SstvImage(80, 60);
        // Washed-out picture in middle rows (range 90..150), black/white snow in top 10 rows.
        for (var y = 0; y < 60; y++)
        {
            for (var x = 0; x < 80; x++)
            {
                if (y < 10)
                    img.SetPixel(x, y, x % 2 == 0 ? 0 : 255, x % 2 == 0 ? 0 : 255, x % 2 == 0 ? 0 : 255);
                else
                {
                    var v = 90 + 60.0 * x / 79.0;
                    img.SetPixel(x, y, v, v, v);
                }
            }
        }

        var mask = SstvNoiseBandDetector.BuildMask(img, new SstvBandProtectionOptions
        {
            Enabled = true,
            AutoDetect = false,
            TopBandRows = 10,
        });

        var stretched = SstvPostProcessStages.ApplyTone(img, new SstvToneOptions { AutoLevels = true }, mask);

        // Protected top rows must stay untouched.
        Assert.Equal(img.GetPixel(0, 5), stretched.GetPixel(0, 5));
        Assert.Equal(img.GetPixel(1, 5), stretched.GetPixel(1, 5));

        // Non-protected left/right pixels should stretch close to 0 and 255.
        Assert.True(stretched.GetPixel(0, 30).R <= 10, $"Expected dark end <= 10, got {stretched.GetPixel(0, 30).R}");
        Assert.True(stretched.GetPixel(79, 30).R >= 245, $"Expected bright end >= 245, got {stretched.GetPixel(79, 30).R}");
    }

    [Fact]
    public void Sharpen_increases_edge_contrast_and_respects_threshold()
    {
        var img = new SstvImage(40, 40);
        for (var y = 0; y < 40; y++)
        {
            for (var x = 0; x < 40; x++)
            {
                var v = x < 20 ? 80 : 180;
                img.SetPixel(x, y, v, v, v);
            }
        }

        var mask = SstvProtectionMask.Empty(40);
        var sharp = SstvPostProcessStages.ApplySharpen(img, new SstvSharpenOptions { Amount = 80, Threshold = 2 }, mask);

        // Edge pixels should overshoot slightly for crisper contrast; flat interior pixels stay unchanged.
        Assert.True(sharp.GetPixel(20, 20).R > 180);
        Assert.True(sharp.GetPixel(19, 20).R < 80);
        Assert.Equal(80, sharp.GetPixel(5, 20).R);
        Assert.Equal(180, sharp.GetPixel(35, 20).R);
    }

    [Fact]
    public void Crop_trims_to_requested_bounds_and_pipeline_selects_processed_suffix()
    {
        var img = MakeCleanScene(160, 128);
        var options = new SstvPostProcessOptions
        {
            Denoise = new SstvDenoiseOptions { Enabled = true, Strength = 28 },
            Crop = new SstvCropOptions { Enabled = true, TopPx = 12, BottomPx = 16, LeftPx = 10, RightPx = 6 },
        };

        Assert.Equal("processed", options.CopySuffix);

        var preview = SstvPostProcessPipeline.Run(img, options, applyCrop: false);
        Assert.Equal(160, preview.Image.Width);
        Assert.Equal(128, preview.Image.Height);

        var final = SstvPostProcessPipeline.Run(img, options, applyCrop: true);
        Assert.Equal(144, final.Image.Width);
        Assert.Equal(100, final.Image.Height);
    }
}
