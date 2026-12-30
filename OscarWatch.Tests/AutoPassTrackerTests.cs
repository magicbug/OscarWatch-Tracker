using OscarWatch.Core.Services;

namespace OscarWatch.Tests;

public sealed class AutoPassTrackerTests
{
    private static readonly DateTime Now = new(2026, 12, 30, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void ChooseNoradId_with_no_stars_uses_every_upcoming_satellite()
    {
        var passes = new[]
        {
            Candidate("25544", Now.AddMinutes(20), Now.AddMinutes(30)),
            Candidate("27607", Now.AddMinutes(5), Now.AddMinutes(15))
        };

        var chosen = AutoPassTracker.ChooseNoradId(Now, passes, EmptyElevations(), starredNoradIds: [], currentNoradId: null);

        Assert.Equal("27607", chosen);
    }

    [Fact]
    public void ChooseNoradId_with_stars_ignores_unstarred_satellites()
    {
        var passes = new[]
        {
            Candidate("25544", Now.AddMinutes(-2), Now.AddMinutes(8), maxElevationDeg: 20),
            Candidate("27607", Now.AddMinutes(-1), Now.AddMinutes(9), maxElevationDeg: 70)
        };
        var elevations = Elevations(("25544", 18), ("27607", 65));

        var chosen = AutoPassTracker.ChooseNoradId(Now, passes, elevations, ["25544"], currentNoradId: null);

        Assert.Equal("25544", chosen);
    }

    [Fact]
    public void ChooseNoradId_picks_the_higher_elevation_when_two_are_up()
    {
        var passes = new[]
        {
            Candidate("25544", Now.AddMinutes(-4), Now.AddMinutes(6), maxElevationDeg: 40),
            Candidate("27607", Now.AddMinutes(-3), Now.AddMinutes(7), maxElevationDeg: 25)
        };
        var elevations = Elevations(("25544", 22), ("27607", 31));

        var chosen = AutoPassTracker.ChooseNoradId(Now, passes, elevations, starredNoradIds: null, currentNoradId: null);

        Assert.Equal("27607", chosen);
    }

    [Fact]
    public void ChooseNoradId_keeps_the_current_satellite_until_another_is_clearly_higher()
    {
        var passes = new[]
        {
            Candidate("25544", Now.AddMinutes(-4), Now.AddMinutes(6)),
            Candidate("27607", Now.AddMinutes(-3), Now.AddMinutes(7))
        };
        var close = Elevations(("25544", 30), ("27607", 31.5));
        var clear = Elevations(("25544", 30), ("27607", 33));

        Assert.Equal("25544", AutoPassTracker.ChooseNoradId(Now, passes, close, null, "25544"));
        Assert.Equal("27607", AutoPassTracker.ChooseNoradId(Now, passes, clear, null, "25544"));
    }

    [Fact]
    public void ChooseNoradId_ignores_moon_rows()
    {
        var passes = new[]
        {
            new AutoPassCandidate("MOON", Now.AddMinutes(-10), Now.AddMinutes(50), 80, IsCelestialBody: true),
            Candidate("25544", Now.AddMinutes(12), Now.AddMinutes(22))
        };

        var chosen = AutoPassTracker.ChooseNoradId(Now, passes, EmptyElevations(), null, null);

        Assert.Equal("25544", chosen);
    }

    [Fact]
    public void ChooseNoradId_focuses_the_soonest_pass_when_none_are_up()
    {
        var passes = new[]
        {
            Candidate("25544", Now.AddMinutes(40), Now.AddMinutes(50)),
            Candidate("27607", Now.AddMinutes(8), Now.AddMinutes(18))
        };

        var chosen = AutoPassTracker.ChooseNoradId(Now, passes, EmptyElevations(), null, "25544");

        Assert.Equal("27607", chosen);
    }

    [Fact]
    public void HoldUntilUtc_uses_the_current_pass_then_the_next_pass()
    {
        var passes = new[]
        {
            Candidate("25544", Now.AddMinutes(-3), Now.AddMinutes(7)),
            Candidate("27607", Now.AddMinutes(15), Now.AddMinutes(25))
        };

        Assert.Equal(Now.AddMinutes(7), AutoPassTracker.HoldUntilUtc("25544", Now, passes));
        Assert.Equal(Now.AddMinutes(25), AutoPassTracker.HoldUntilUtc("27607", Now, passes));
        Assert.Null(AutoPassTracker.HoldUntilUtc("43017", Now, passes));
    }

    [Fact]
    public void ToggleStar_adds_then_removes_a_norad_id()
    {
        var starred = AutoPassTracker.ToggleStar([], "25544");
        Assert.Equal(["25544"], starred);

        starred = AutoPassTracker.ToggleStar(starred, "27607");
        Assert.Equal(["25544", "27607"], starred);

        starred = AutoPassTracker.ToggleStar(starred, "25544");
        Assert.Equal(["27607"], starred);
    }

    [Fact]
    public void IsHoldActive_ends_at_los()
    {
        Assert.True(AutoPassTracker.IsHoldActive(Now, Now.AddMinutes(1), holdWithoutPass: false));
        Assert.False(AutoPassTracker.IsHoldActive(Now.AddMinutes(1), Now.AddMinutes(1), holdWithoutPass: false));
        Assert.True(AutoPassTracker.IsHoldActive(Now, holdUntilUtc: null, holdWithoutPass: true));
    }

    private static AutoPassCandidate Candidate(
        string noradId,
        DateTime aosUtc,
        DateTime losUtc,
        double maxElevationDeg = 45) =>
        new(noradId, aosUtc, losUtc, maxElevationDeg, IsCelestialBody: false);

    private static Dictionary<string, double?> EmptyElevations() => new(StringComparer.Ordinal);

    private static Dictionary<string, double?> Elevations(params (string NoradId, double ElevationDeg)[] values)
    {
        var map = new Dictionary<string, double?>(StringComparer.Ordinal);
        foreach (var (noradId, elevationDeg) in values)
            map[noradId] = elevationDeg;
        return map;
    }
}
