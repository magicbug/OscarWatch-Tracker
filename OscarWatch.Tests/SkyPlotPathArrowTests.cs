using OscarWatch.Controls;

namespace OscarWatch.Tests;

public class SkyPlotPathArrowTests
{
    [Fact]
    public void Place_empty_or_single_point_returns_nothing()
    {
        Assert.Empty(SkyPlotPathArrows.Place([]));
        Assert.Empty(SkyPlotPathArrows.Place([ (0, 0) ]));
        Assert.Empty(SkyPlotPathArrows.Place([ null, (0, 0), null ]));
    }

    [Fact]
    public void Place_short_segment_returns_nothing()
    {
        // Usable length after 14 px insets is under the 22 px minimum.
        var projected = new (double X, double Y)?[]
        {
            (0, 0),
            (40, 0),
        };

        Assert.Empty(SkyPlotPathArrows.Place(projected));
    }

    [Fact]
    public void Place_long_eastbound_segment_agrees_with_travel_direction()
    {
        var projected = new (double X, double Y)?[]
        {
            (0, 0),
            (50, 0),
            (100, 0),
            (150, 0),
            (200, 0),
        };

        var poses = SkyPlotPathArrows.Place(projected);

        Assert.NotEmpty(poses);
        Assert.True(poses.Count <= SkyPlotPathArrows.MaxArrows);
        foreach (var pose in poses)
        {
            Assert.True(pose.Dx > 0.9, $"Expected eastbound unit dx, got ({pose.Dx}, {pose.Dy}).");
            Assert.True(Math.Abs(pose.Dy) < 0.1);
            Assert.True(pose.Dx * 1 + pose.Dy * 0 > 0);
        }
    }

    [Fact]
    public void Place_does_not_bridge_null_gap()
    {
        // Two short segments separated by a null would each be too short alone;
        // a bridged 200 px line would place arrows. Gap must keep them separate.
        var projected = new (double X, double Y)?[]
        {
            (0, 0),
            (40, 0),
            null,
            (160, 0),
            (200, 0),
        };

        Assert.Empty(SkyPlotPathArrows.Place(projected));
    }

    [Fact]
    public void Place_gap_keeps_arrows_on_each_long_side()
    {
        var projected = new (double X, double Y)?[]
        {
            (0, 0),
            (50, 0),
            (100, 0),
            (150, 0),
            (200, 0),
            null,
            (300, 50),
            (350, 50),
            (400, 50),
            (450, 50),
            (500, 50),
        };

        var poses = SkyPlotPathArrows.Place(projected);

        Assert.NotEmpty(poses);
        Assert.Contains(poses, p => p.Y < 25);
        Assert.Contains(poses, p => p.Y > 25);
        // No pose should sit in the gap between x=200 and x=300 on the first row.
        Assert.DoesNotContain(poses, p => p.Y < 25 && p.X > 200 && p.X < 300);
    }

    [Fact]
    public void Place_shifts_or_drops_pose_on_marker()
    {
        var projected = new (double X, double Y)?[]
        {
            (0, 0),
            (50, 0),
            (100, 0),
            (150, 0),
            (200, 0),
        };

        // Mid-path marker sits on the single ideal chevron for a ~172 px usable span.
        var marker = new List<(double X, double Y)> { (100, 0) };
        var poses = SkyPlotPathArrows.Place(projected, marker);

        Assert.NotEmpty(poses);
        foreach (var pose in poses)
        {
            var dx = pose.X - marker[0].X;
            var dy = pose.Y - marker[0].Y;
            var dist = Math.Sqrt(dx * dx + dy * dy);
            Assert.True(
                dist >= SkyPlotPathArrows.MarkerClearancePx - 1e-6,
                $"Pose at ({pose.X}, {pose.Y}) is too close to marker ({dist:F2} px).");
        }
    }

    [Fact]
    public void Place_marker_blocking_entire_short_usable_span_returns_nothing()
    {
        // Barely long enough for one chevron; marker covers the whole usable middle.
        var projected = new (double X, double Y)?[]
        {
            (0, 0),
            (25, 0),
            (50, 0),
            (75, 0),
        };

        var markers = new List<(double X, double Y)>();
        for (var x = 14; x <= 61; x += 4)
            markers.Add((x, 0));

        Assert.Empty(SkyPlotPathArrows.Place(projected, markers));
    }
}
