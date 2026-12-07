using OscarWatch.Core.Eme;
using Xunit;

namespace OscarWatch.Tests;

public sealed class EmePlannerScoringTests
{
    [Theory]
    [InlineData(1.0, 90)]
    [InlineData(2.5, 75)]
    [InlineData(5.0, 45)]
    [InlineData(7.0, 20)]
    public void ScoreWindow_reflects_path_loss(double extraDb, int minExpected)
    {
        var score = EmePlannerScoring.ScoreWindow(
            extraDb,
            declinationDeg: 20,
            TimeSpan.FromHours(4),
            skyNoise: null,
            skyContext: null,
            spatialPolOffsetDeg: 15);
        Assert.True(score >= minExpected - 15);
        Assert.InRange(score, 0, 100);
    }

    [Fact]
    public void BandFromScore_maps_thresholds()
    {
        Assert.Equal(EmePlannerOutlookBand.Good, EmePlannerScoring.BandFromScore(80));
        Assert.Equal(EmePlannerOutlookBand.Fair, EmePlannerScoring.BandFromScore(55));
        Assert.Equal(EmePlannerOutlookBand.Poor, EmePlannerScoring.BandFromScore(30));
        Assert.Equal(EmePlannerOutlookBand.Bad, EmePlannerScoring.BandFromScore(10));
        Assert.Equal(EmePlannerOutlookBand.None, EmePlannerScoring.BandFromScore(0));
    }

    [Fact]
    public void Sun_proximity_lowers_score()
    {
        var far = new MoonSkyContext(
            MoonPhaseName.Full, 180, 99, 30, 40, 10, null,
            (DateTime.UtcNow, 380_000), (DateTime.UtcNow, 400_000), false, 1);
        var near = new MoonSkyContext(
            MoonPhaseName.Full, 180, 99, 30, 5, 10, null,
            (DateTime.UtcNow, 380_000), (DateTime.UtcNow, 400_000), false, 1);

        var good = EmePlannerScoring.ScoreWindow(2, 20, TimeSpan.FromHours(3), null, far, null);
        var bad = EmePlannerScoring.ScoreWindow(2, 20, TimeSpan.FromHours(3), null, near, null);
        Assert.True(good > bad);
    }
}