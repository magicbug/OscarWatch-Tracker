using OscarWatch.Core.Models;
using OscarWatch.Orbit;

namespace OscarWatch.Tests;

public sealed class BruteForcePassPredictorInProgressTests
{
    private static readonly SatelliteCatalogEntry IssEntry = new()
    {
        Name = "ISS (ZARYA)",
        NoradId = "25544",
        Line1 = "1 25544U 98067A   25205.51782528  .00016717  00000+0  10270-3 0  9993",
        Line2 = "2 25544  51.6416 247.4627 0006703 130.5360 325.0288 15.50415322908603"
    };

    private static readonly GroundStation London = new()
    {
        DisplayName = "London",
        LatitudeDeg = 51.5,
        LongitudeDeg = -0.1,
        AltitudeMetersAsl = 50,
        GridSquare = "IO91"
    };

    [Fact]
    public async Task GetPassesAsync_mid_pass_start_uses_real_aos_not_now()
    {
        var predictor = new BruteForcePassPredictor();
        var utcStart = new DateTime(2026, 5, 23, 0, 0, 0, DateTimeKind.Utc);
        var baseline = await predictor.GetPassesAsync(
            IssEntry,
            London,
            utcStart,
            utcStart.AddDays(2),
            minimumElevationDeg: 5);

        var reference = baseline.First(p => p.AosUtc < utcStart.AddHours(6));
        var midPass = reference.AosUtc + (reference.LosUtc - reference.AosUtc) / 2;
        Assert.True(midPass > reference.AosUtc);
        Assert.True(midPass < reference.LosUtc);

        var rediscovered = await predictor.GetPassesAsync(
            IssEntry,
            London,
            midPass,
            reference.LosUtc.AddMinutes(30),
            minimumElevationDeg: 5);

        var inProgress = Assert.Single(rediscovered);
        Assert.True(Math.Abs((reference.AosUtc - inProgress.AosUtc).TotalSeconds) <= 2);
        Assert.True(Math.Abs((reference.LosUtc - inProgress.LosUtc).TotalSeconds) <= 2);
    }
}