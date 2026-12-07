using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Media;
using OscarWatch.Controls;
using OscarWatch.Core.Geo;
using OscarWatch.Core.Models;
using OscarWatch.ViewModels;
using Xunit;

namespace OscarWatch.Tests;

public sealed class UiRenderingOptimizationTests
{
    private static UiPalette CreateTestPalette() => new(
        SkyPlotBackground: Colors.Black,
        SkyPlotBorder: Colors.Gray,
        SkyPlotRing30: Colors.Gray,
        SkyPlotRing60: Colors.Gray,
        SkyPlotMinElRing: Colors.Blue,
        SkyPlotSpoke: Colors.Gray,
        SkyPlotLabel: Colors.White,
        SkyPlotMessage: Colors.White,
        MapFallbackBackground: Colors.DarkBlue,
        MapLabelBackground: Color.FromArgb(230, 248, 250, 252),
        MapLabelForeground: Colors.White,
        GroundStationFill: Colors.Blue,
        GroundStationOutlineDark: Colors.Black,
        SunlightTimeline: Colors.Yellow,
        EclipseTimeline: Colors.Gray,
        GreylineNightFill: Color.FromArgb(52, 48, 58, 88),
        GreylineTerminatorStroke: Color.FromArgb(90, 180, 190, 210),
        MapGroundTrackStroke: Colors.Cyan,
        MapGroundTrackOutline: Colors.DarkCyan,
        MapNextOrbitGroundTrackStroke: Colors.LightBlue);

    [Theory]
    [InlineData(0.0)]
    [InlineData(-90.0)]
    [InlineData(90.0)]
    [InlineData(150.0)]
    [InlineData(-175.0)]
    public void Greyline_sampling_is_monotonic_periodic_and_finite_for_any_centre_longitude(double centreLon)
    {
        var summerUtc = new DateTime(2026, 6, 21, 12, 0, 0, DateTimeKind.Utc);
        var winterUtc = new DateTime(2026, 12, 21, 18, 30, 0, DateTimeKind.Utc);

        foreach (var utc in new[] { summerUtc, winterUtc })
        {
            var geometry = DayNightTerminator.GetGeometry(utc);
            Assert.False(geometry.FullNightHalf);
            Assert.True(geometry.Terminator.Count >= 2);

            const double width = 1000;
            const double height = 500;
            var (xs, yTerms) = WorldMapControl.SampleGreylineTerminator(geometry, width, height, centreLon);

            Assert.True(xs.Length >= 480);
            Assert.Equal(0.0, xs[0], precision: 6);
            Assert.Equal(width, xs[^1], precision: 6);

            for (var i = 0; i < xs.Length; i++)
            {
                Assert.True(double.IsFinite(xs[i]));
                Assert.True(double.IsFinite(yTerms[i]));
                Assert.InRange(yTerms[i], 0.0, height);
                if (i > 0)
                    Assert.True(xs[i] > xs[i - 1], "Sampled greyline X must be strictly increasing");
            }

            // Periodic boundary: left and right edges map to the same meridian, so Y matches cleanly.
            Assert.True(
                Math.Abs(yTerms[0] - yTerms[^1]) < 0.5,
                $"Expected periodic edges for centreLon={centreLon}, got y0={yTerms[0]:F2}, yEnd={yTerms[^1]:F2}");
        }
    }

    [Fact]
    public void BuildGreylineGeometry_handles_full_night_half_without_platform_geometry()
    {
        var fullNight = new DayNightGeometry(
            [],
            SubsolarLatitudeDeg: 90.0,
            NightTowardSouth: true,
            FullNightHalf: true,
            DrawTerminatorLine: false);

        var minuteTicks = WorldMapControl.FloorToUtcMinuteTicks(new DateTime(2026, 6, 21, 12, 0, 0, DateTimeKind.Utc));
        var entry = WorldMapControl.BuildGreylineGeometry(fullNight, minuteTicks, 800, 400, 0);

        Assert.True(entry.FullNightHalf);
        Assert.True(entry.NightTowardSouth);
        Assert.Null(entry.NightBodyGeometry);
        Assert.Empty(entry.TwilightBandGeometries);
        Assert.Null(entry.TerminatorLineGeometry);
    }

    [Fact]
    public void GroundTrackCacheKey_distinguishes_current_and_next_orbit_for_same_norad_id()
    {
        var current = new WorldMapControl.GroundTrackCacheKey("25544", IsNextOrbit: false);
        var next = new WorldMapControl.GroundTrackCacheKey("25544", IsNextOrbit: true);
        var sameNext = new WorldMapControl.GroundTrackCacheKey("25544", IsNextOrbit: true);

        Assert.NotEqual(current, next);
        Assert.Equal(next, sameNext);
        Assert.Equal("25544", current.NoradId);
        Assert.Equal("25544", next.NoradId);
    }

    [Fact]
    public void WrapOffsetBuffer_AddUnique_deduplicates_without_exceeding_capacity()
    {
        var buffer = new WrapOffsetBuffer();
        buffer.AddUnique(0);
        buffer.AddUnique(0);
        buffer.AddUnique(800);
        buffer.AddUnique(800);
        buffer.AddUnique(-800);
        buffer.AddUnique(0);

        Assert.Equal(new[] { 0.0, 800.0, -800.0 }, buffer.ToArray());
    }

    [Fact]
    public void WrapOffsetBuffer_foreach_preserves_all_offsets_across_stack_heavy_loop_body()
    {
        var wrapsRightChain = new (double X, double Y)[] { (200, 100), (600, 150), (1050, 200) };
        var seen = new List<double>();

        foreach (var xOffset in WorldMapControl.GetGroundTrackChainWrapOffsets(wrapsRightChain, 800))
        {
            var acc = 0.0;
            for (var i = 0; i < wrapsRightChain.Length - 1; i++)
            {
                var p0 = new Point(wrapsRightChain[i].X + xOffset, wrapsRightChain[i].Y);
                var p1 = new Point(wrapsRightChain[i + 1].X + xOffset, wrapsRightChain[i + 1].Y);
                acc += p0.X + p1.X;
            }

            Assert.True(double.IsFinite(acc));
            seen.Add(xOffset);
        }

        Assert.Equal(new[] { 0.0, -800.0 }, seen);
    }

    [Fact]
    public void GetSubpointWrapOffsets_matches_edge_margin_rules()
    {
        Assert.Equal(new[] { 0.0 }, WorldMapControl.GetSubpointWrapOffsets(400, 800).ToArray());
        Assert.Equal(new[] { 0.0, 800.0 }, WorldMapControl.GetSubpointWrapOffsets(20, 800).ToArray());
        Assert.Equal(new[] { 0.0, -800.0 }, WorldMapControl.GetSubpointWrapOffsets(780, 800).ToArray());
    }

    [Fact]
    public void GetGroundTrackChainWrapOffsets_returns_only_overlapping_offsets()
    {
        var centreChain = new (double X, double Y)[] { (200, 100), (600, 150) };
        Assert.Equal(new[] { 0.0 }, WorldMapControl.GetGroundTrackChainWrapOffsets(centreChain, 800).ToArray());

        var wrapsRightChain = new (double X, double Y)[] { (600, 100), (1050, 150) };
        Assert.Equal(new[] { 0.0, -800.0 }, WorldMapControl.GetGroundTrackChainWrapOffsets(wrapsRightChain, 800).ToArray());

        var wrapsLeftChain = new (double X, double Y)[] { (-250, 100), (200, 150) };
        Assert.Equal(new[] { 0.0, 800.0 }, WorldMapControl.GetGroundTrackChainWrapOffsets(wrapsLeftChain, 800).ToArray());

        // Propagators returning longitudes in [0, 360) produce chains spanning [1.28*w, 2.20*w]
        // (e.g. RS-44), which require both -w and -2*w to draw the wrapped left-edge segment.
        var rs44RangeChain = new (double X, double Y)[] { (1279.0, 372.2), (1720.0, 200.0), (2199.6, 367.1) };
        var (kMin, kMax) = WorldMapControl.GetGroundTrackChainWrapRange(rs44RangeChain, 1000.0);
        Assert.Equal((-2, -1), (kMin, kMax));
        Assert.Equal(new[] { -1000.0, -2000.0 }, WorldMapControl.GetGroundTrackChainWrapOffsets(rs44RangeChain, 1000.0).ToArray());
    }

    private static List<GeoCoordinate> BuildRing(GeoCoordinate subpoint, double radiusDeg, int steps = 36)
    {
        var ring = new List<GeoCoordinate>(steps);
        for (var i = 0; i < steps; i++)
        {
            var bearing = i * (360.0 / steps);
            var (lat, lon) = SphericalGeo.DestinationPoint(subpoint.LatitudeDeg, subpoint.LongitudeDeg, radiusDeg, bearing);
            ring.Add(new GeoCoordinate(lat, lon));
        }

        return ring;
    }

    [Fact]
    public void GetFootprintWrapOffsets_returns_single_zero_for_polar_cap_and_wraps_edge_footprints()
    {
        var polarSubpoint = new GeoCoordinate(80, 0);
        var polarRing = BuildRing(polarSubpoint, 25);
        var polarPixels = FootprintGeometry.ProjectRingToMap(polarSubpoint, polarRing, 25, 800, 400, 0);
        Assert.Equal(
            new[] { 0.0 },
            WorldMapControl.GetFootprintWrapOffsets(polarSubpoint, polarRing, polarPixels, 25, 800, 400, 0)
                .ToArray());

        var edgeSubpoint = new GeoCoordinate(0, -175);
        var edgeRing = BuildRing(edgeSubpoint, 15);
        var edgePixels = FootprintGeometry.ProjectRingToMap(edgeSubpoint, edgeRing, 15, 800, 400, 0);
        var edgeOffsets = WorldMapControl.GetFootprintWrapOffsets(edgeSubpoint, edgeRing, edgePixels, 15, 800, 400, 0)
            .ToArray();
        Assert.Contains(0.0, edgeOffsets);
        Assert.Contains(800.0, edgeOffsets);
    }

    [Fact]
    public void FormattedTextCache_Evict_removes_only_departed_satellites_and_tracks_count()
    {
        var palette = CreateTestPalette();
        var cache = new FormattedTextCache();
        _ = cache.Get("ISS", 11, palette);
        _ = cache.Get("AO-7", 11, palette);
        _ = cache.Get("SO-50", 11, palette);
        Assert.Equal(3, cache.Count);

        var active = new[]
        {
            new SatelliteTrackState { Name = "ISS", NoradId = "25544", Subpoint = new GeoCoordinate(0, 0) },
            new SatelliteTrackState { Name = "SO-50", NoradId = "27607", Subpoint = new GeoCoordinate(10, 10) }
        };

        cache.Evict(active);
        Assert.Equal(2, cache.Count);

        // Second eviction with same active set is a no-op.
        cache.Evict(active);
        Assert.Equal(2, cache.Count);

        cache.Clear();
        Assert.Equal(0, cache.Count);
    }

    [Fact]
    public void PassElevationTimeline_ShouldInvalidateForTimeAdvance_returns_false_when_hidden_or_zero_sized()
    {
        var control = new PassElevationTimelineControl
        {
            IsVisible = false,
            TimeWindowMinutes = 120,
            MapDisplayUtc = DateTime.UtcNow
        };

        Assert.False(control.ShouldInvalidateForTimeAdvance());

        control.IsVisible = true;
        // Still zero Bounds (not measured/arranged yet) -> must not spin invalidations.
        Assert.False(control.ShouldInvalidateForTimeAdvance());
    }

    [Fact]
    public void PassElevationTimeline_QuantizePassFillOpacity_preserves_endpoints_and_bounds_brush_count()
    {
        Assert.Equal(220, PassElevationTimelineControl.QuantizePassFillOpacity(30, 120, isFocused: true));
        Assert.Equal(128, PassElevationTimelineControl.QuantizePassFillOpacity(0, 120, isFocused: false));
        Assert.Equal(64, PassElevationTimelineControl.QuantizePassFillOpacity(120, 120, isFocused: false));

        var distinctOpacities = new HashSet<byte>();
        byte prev = 255;
        for (var min = 0; min <= 120; min++)
        {
            var opacity = PassElevationTimelineControl.QuantizePassFillOpacity(min, 120, isFocused: false);
            Assert.InRange(opacity, (byte)64, (byte)128);
            Assert.True(opacity <= prev, "Opacity should be monotonically non-increasing with AOS distance");
            prev = opacity;
            distinctOpacities.Add(opacity);
        }

        Assert.True(distinctOpacities.Count <= 9, $"Expected at most 9 quantized steps, got {distinctOpacities.Count}");
    }

    [Fact]
    public void HorizonMaskPlotDrawing_fingerprint_detects_in_place_point_mutations()
    {
        var mask = new HorizonMask();
        mask.Points.Add(new HorizonMaskPoint(0, 5));
        mask.Points.Add(new HorizonMaskPoint(120, 15));
        mask.Points.Add(new HorizonMaskPoint(240, 10));

        var initialHash = HorizonMaskPlotDrawing.ComputePointsHash(mask.Points);
        var snapshot = mask.Points.Select(p => (p.AzimuthDeg, p.ElevationDeg)).ToArray();
        Assert.True(HorizonMaskPlotDrawing.PointsEqual(snapshot, mask.Points));

        // Mutate an existing point in place (same list reference and count).
        mask.Points[1].ElevationDeg = 22.5;

        Assert.False(HorizonMaskPlotDrawing.PointsEqual(snapshot, mask.Points));
        Assert.NotEqual(initialHash, HorizonMaskPlotDrawing.ComputePointsHash(mask.Points));
    }

    [Fact]
    public void SunlightTimelineControl_initializes_with_expected_height()
    {
        var control = new SunlightTimelineControl();
        Assert.Equal(14, control.Height);
        Assert.Equal(14, control.MinHeight);
    }

    [Fact]
    public void DopplerChart_refreshes_cached_metrics_when_bound_collection_is_cleared_and_refilled()
    {
        var samples = new ObservableCollection<DopplerInsightChartSample>
        {
            new(0, 100, 50, 100, 100, 10, 5, false, false, true),
            new(10, 200, 100, 100, 100, 45, 10, true, false, false),
            new(20, 150, 75, 100, 100, 20, 5, false, false, true),
            new(30, 120, 60, 100, 100, 5, 2, false, false, true),
        };

        var chart = new DopplerTimeSeriesChartControl { PrimarySamples = samples };
        Assert.Equal(1, chart.CachedTcaIndex);
        Assert.Equal(45, chart.CachedMaxElev, precision: 3);

        // Simulate RebuildChartSamples() opening a shorter CSV with peak at index 0.
        samples.Clear();
        samples.Add(new(0, 500, 250, 100, 100, 80, 15, true, true, false));
        samples.Add(new(5, 300, 150, 100, 100, 30, 8, false, false, true));

        Assert.Equal(0, chart.CachedTcaIndex);
        Assert.Equal(80, chart.CachedMaxElev, precision: 3);
        Assert.Equal(5, chart.CachedMaxSeconds, precision: 3);

        samples.Clear();
        Assert.Equal(-1, chart.CachedTcaIndex);
    }

    [Fact]
    public void DopplerChart_ComputeTcaIndex_ignores_leading_NaN_elevation_and_selects_peak()
    {
        var samples = new DopplerInsightChartSample[]
        {
            new(0, 100, 50, 100, 100, double.NaN, 5, false, false, true),
            new(10, 200, 100, 100, 100, 12.5, 10, false, false, true),
            new(20, 250, 120, 100, 100, 64.0, 15, true, false, false),
            new(30, 150, 75, 100, 100, double.NaN, 5, false, false, true),
        };

        Assert.Equal(2, DopplerTimeSeriesChartControl.ComputeTcaIndex(samples));

        var allNaN = new DopplerInsightChartSample[]
        {
            new(0, 100, 50, 100, 100, double.NaN, 5, false, false, true),
            new(10, 100, 50, 100, 100, double.NaN, 5, false, false, true),
        };

        Assert.Equal(0, DopplerTimeSeriesChartControl.ComputeTcaIndex(allNaN));
    }
}
