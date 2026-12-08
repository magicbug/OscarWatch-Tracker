using Avalonia;
using Avalonia.Media;
using OscarWatch.Controls;
using OscarWatch.ViewModels;
using Xunit;

namespace OscarWatch.Tests;

public sealed class WaterfallAndUiIdleOptimizationTests
{
    private static Color ReferenceFt4MapColor(double normalized)
    {
        var t = Math.Pow(Math.Clamp(normalized, 0, 1), 1.15);
        if (t < 0.25)
        {
            var u = t / 0.25;
            return Color.FromRgb(0, 0, (byte)(20 + 100 * u));
        }

        if (t < 0.5)
        {
            var u = (t - 0.25) / 0.25;
            return Color.FromRgb(0, (byte)(160 * u), (byte)(120 + 80 * u));
        }

        if (t < 0.75)
        {
            var u = (t - 0.5) / 0.25;
            return Color.FromRgb((byte)(200 * u), (byte)(160 + 60 * u), (byte)(180 * (1 - u)));
        }

        {
            var u = (t - 0.75) / 0.25;
            return Color.FromRgb((byte)(200 + 55 * u), (byte)(220 + 35 * u), (byte)(40 + 215 * u));
        }
    }

    private static Color ReferenceCwSstvMapColor(double normalized)
    {
        var t = Math.Pow(Math.Clamp(normalized, 0, 1), 1.15);
        if (t < 0.25)
        {
            var u = t / 0.25;
            return Color.FromRgb(0, 0, (byte)(30 + 100 * u));
        }

        if (t < 0.5)
        {
            var u = (t - 0.25) / 0.25;
            return Color.FromRgb(0, (byte)(170 * u), (byte)(130 + 80 * u));
        }

        if (t < 0.75)
        {
            var u = (t - 0.5) / 0.25;
            return Color.FromRgb((byte)(210 * u), (byte)(170 + 50 * u), (byte)(210 * (1 - u)));
        }

        var v = (t - 0.75) / 0.25;
        return Color.FromRgb((byte)(210 + 45 * v), (byte)(220 + 35 * v), (byte)(40 + 215 * v));
    }

    [Fact]
    public void Ft4_and_CwSstv_Bgra_LUTs_match_reference_ramps_across_all_256_entries()
    {
        Assert.Equal(256, WaterfallRenderHelper.Ft4BgraLut.Length);
        Assert.Equal(256, WaterfallRenderHelper.CwSstvBgraLut.Length);

        for (var i = 0; i < 256; i++)
        {
            var t = i / 255.0;

            var ft4Ref = ReferenceFt4MapColor(t);
            var ft4Packed = WaterfallRenderHelper.Ft4BgraLut[i];
            Assert.Equal(ft4Ref.B, (byte)ft4Packed);
            Assert.Equal(ft4Ref.G, (byte)(ft4Packed >> 8));
            Assert.Equal(ft4Ref.R, (byte)(ft4Packed >> 16));
            Assert.Equal((byte)255, (byte)(ft4Packed >> 24));

            var cwRef = ReferenceCwSstvMapColor(t);
            var cwPacked = WaterfallRenderHelper.CwSstvBgraLut[i];
            Assert.Equal(cwRef.B, (byte)cwPacked);
            Assert.Equal(cwRef.G, (byte)(cwPacked >> 8));
            Assert.Equal(cwRef.R, (byte)(cwPacked >> 16));
            Assert.Equal((byte)255, (byte)(cwPacked >> 24));
        }
    }

    [Theory]
    [InlineData(double.NaN, 0)]
    [InlineData(double.NegativeInfinity, 0)]
    [InlineData(-0.5, 0)]
    [InlineData(0.0, 0)]
    [InlineData(0.5, 128)]
    [InlineData(1.0, 255)]
    [InlineData(2.5, 255)]
    [InlineData(double.PositiveInfinity, 255)]
    public void LevelToLutIndex_clamps_and_rounds_safely(double level, int expected)
    {
        Assert.Equal(expected, WaterfallRenderHelper.LevelToLutIndex(level));
    }

    [Fact]
    public void Ring_buffer_advances_newest_at_top_and_preserves_chronological_order()
    {
        const int history = 4;
        var ring = new int[history];
        var head = 0;
        var filled = 0;

        for (var seq = 1; seq <= 10; seq++)
        {
            WaterfallRenderHelper.AdvanceRingHead(ref head, ref filled, history);
            ring[head] = seq;

            var expectedFilled = Math.Min(seq, history);
            Assert.Equal(expectedFilled, filled);

            for (var age = 0; age < filled; age++)
            {
                var phys = WaterfallRenderHelper.PhysicalRow(head, age, history);
                Assert.Equal(seq - age, ring[phys]);
            }
        }
    }

    [Theory]
    [InlineData(400, 120, 14, 185)]
    [InlineData(400, 250, 14, 94)]
    public void ComputeRingSlices_covers_exact_filled_height_with_zero_seam_for_all_states(
        int cols, int history, double destY, double destHeight)
    {
        var dest = new Rect(0, destY, 800, destHeight);
        var head = 0;
        var filled = 0;

        for (var push = 1; push <= history * 2 + 7; push++)
        {
            WaterfallRenderHelper.AdvanceRingHead(ref head, ref filled, history);
            var (topSrc, topDest, bottomSrc, bottomDest) = WaterfallRenderHelper.ComputeRingSlices(
                cols, history, head, filled, dest);

            var expectedHeight = dest.Height * filled / history;
            Assert.Equal(dest.X, topDest.X);
            Assert.Equal(dest.Y, topDest.Y);
            Assert.Equal(dest.Width, topDest.Width);
            Assert.Equal(cols, topSrc.Width);
            Assert.Equal(head, topSrc.Y);
            Assert.True(topDest.Height > 0);

            if (bottomSrc is null)
            {
                Assert.Null(bottomDest);
                Assert.Equal(filled, topSrc.Height);
                Assert.Equal(expectedHeight, topDest.Height, precision: 6);
            }
            else
            {
                Assert.NotNull(bottomDest);
                var bSrc = bottomSrc.Value;
                var bDest = bottomDest.Value;

                Assert.Equal(0, bSrc.Y);
                Assert.Equal(cols, bSrc.Width);
                Assert.Equal(filled, topSrc.Height + bSrc.Height);
                Assert.True(bDest.Height > 0);
                Assert.Equal(dest.Height * topSrc.Height / history, topDest.Height, precision: 6);
                Assert.Equal(dest.Height * bSrc.Height / history, bDest.Height, precision: 6);
                Assert.Equal(topDest.Bottom, bDest.Top, precision: 6);
                Assert.Equal(expectedHeight, topDest.Height + bDest.Height, precision: 6);
            }
        }
    }

    [Fact]
    public void WriteRow_and_WriteRowWithBaseline_emit_expected_LUT_pixels()
    {
        var bins = new float[] { -90f, -80f, -60f, -40f, -20f };
        var baseline = new float[] { -80f, -80f, -80f, -80f, -80f };
        var bufferA = new byte[bins.Length * 4];
        var bufferB = new byte[bins.Length * 4];

        WaterfallRenderHelper.WriteRow(bufferA, bins.Length, WaterfallRenderHelper.Ft4BgraLut, bins, -80.0, 1.0 / 40.0);
        WaterfallRenderHelper.WriteRowWithBaseline(bufferB, bins.Length, WaterfallRenderHelper.Ft4BgraLut, bins, baseline, 1.0 / 40.0);

        Assert.Equal(bufferA, bufferB);

        // Index 0 (-90 dB < -80 dB floor) -> LUT[0], Index 3 (-40 dB = floor + range) -> LUT[255]
        var lut0 = WaterfallRenderHelper.Ft4BgraLut[0];
        var lut255 = WaterfallRenderHelper.Ft4BgraLut[255];
        Assert.Equal((byte)lut0, bufferA[0]);
        Assert.Equal((byte)(lut0 >> 8), bufferA[1]);
        Assert.Equal((byte)(lut0 >> 16), bufferA[2]);
        Assert.Equal((byte)255, bufferA[3]);

        Assert.Equal((byte)lut255, bufferA[3 * 4 + 0]);
        Assert.Equal((byte)(lut255 >> 8), bufferA[3 * 4 + 1]);
        Assert.Equal((byte)(lut255 >> 16), bufferA[3 * 4 + 2]);
        Assert.Equal((byte)255, bufferA[3 * 4 + 3]);
    }

    [Fact]
    public void Waterfall_controls_initialize_static_fields_cleanly_without_Skia_platform()
    {
        // Accessing styled/direct properties triggers static constructors; lazy FormattedText caches
        // must not throw when Avalonia's Skia render platform is not initialized.
        Assert.NotNull(Ft4WaterfallControl.SpectrumProperty);
        Assert.NotNull(CwWaterfallControl.SpectrumProperty);

        var sstv = new SstvSpectrumControl();
        Assert.Null(sstv.Spectrum);
    }

    [Theory]
    [InlineData(false, false, false, false)]
    [InlineData(true, false, false, false)]
    [InlineData(false, true, false, false)]
    [InlineData(true, true, false, true)]
    [InlineData(true, true, true, false)]
    public void CwViewModel_ShouldRunWaterfallTimer_only_runs_when_window_open_and_running(
        bool windowOpen,
        bool isRunning,
        bool disposed,
        bool expected)
    {
        Assert.Equal(expected, CwViewModel.ShouldRunWaterfallTimer(windowOpen, isRunning, disposed));
    }

    [Fact]
    public void SstvViewModel_ReleaseActiveBitmapsOnUiThread_is_safe_when_no_instance_exists()
    {
        SstvViewModel.ReleaseActiveBitmapsOnUiThread();
    }
}
