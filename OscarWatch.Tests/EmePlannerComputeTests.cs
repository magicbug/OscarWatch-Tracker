using OscarWatch.Core.Eme;
using OscarWatch.Core.Export;
using OscarWatch.Core.Models;
using Xunit;

namespace OscarWatch.Tests;

public sealed class EmePlannerComputeTests
{
    private static readonly StationPosition Home = new(51.5, -0.1, 50);

    [Fact]
    public void Build_returns_ranked_windows_for_home_only()
    {
        var start = new DateTime(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc);
        var plan = EmePlannerCompute.Build(
            Home,
            dx: null,
            MoonVisibilityRule.Default,
            MoonVisibilityRule.Default,
            homeMask: null,
            rangeDays: 14,
            frequencyMHz: 144,
            beamwidthDeg: null,
            useHorizonMask: false,
            solarFluxSfu: 150,
            circularPolarisation: false,
            start);

        Assert.Equal(14, plan.Days.Count);
        Assert.NotEmpty(plan.HomeWindows);
        Assert.All(plan.RankedWindows, w => Assert.InRange(w.QualityScore, 0, 100));
        Assert.True(plan.RankedWindows.SequenceEqual(plan.RankedWindows.OrderByDescending(w => w.QualityScore)));
    }

    [Fact]
    public void Ics_export_contains_event_times()
    {
        var window = new EmePlannerRankedWindow(
            new PassInfo
            {
                SatelliteName = "Moon",
                NoradId = MoonWindows.MoonId,
                AosUtc = new DateTime(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc),
                LosUtc = new DateTime(2026, 6, 1, 16, 0, 0, DateTimeKind.Utc),
                MaxElevationUtc = new DateTime(2026, 6, 1, 14, 0, 0, DateTimeKind.Utc),
                MaxElevationDeg = 35,
                Body = CelestialBodyKind.Moon
            },
            QualityScore: 72,
            IsMutual: false,
            StartUtc: new DateTime(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc),
            EndUtc: new DateTime(2026, 6, 1, 16, 0, 0, DateTimeKind.Utc),
            DegradationDb: 2.1,
            SpatialPolOffsetDeg: null,
            HomeMaxElDeg: 35,
            DxMaxElDeg: null);

        var site = new GroundStation { DisplayName = "Home", GridSquare = "IO91wm" };
        var ics = IcsEmeExporter.BuildSingleEvent(window, site, dxLocator: null);
        Assert.Contains("BEGIN:VEVENT", ics);
        Assert.Contains("20260601T120000Z", ics);
        Assert.Contains("20260601T160000Z", ics);
        Assert.Contains("score 72", ics, StringComparison.OrdinalIgnoreCase);
    }
}