using OscarWatch.Core.Models;
using OscarWatch.Core.Rotator;

namespace OscarWatch.Tests;

public sealed class AzimuthReversalPlannerTests
{
    private static readonly DateTime Now = new(2026, 12, 16, 18, 49, 33, DateTimeKind.Utc);

    [Fact]
    public void Ao7_south_stop_reverses_anticlockwise_and_picks_the_pass_up_in_time()
    {
        // Antenna stopped at 181° (4° short of a 185° stop); satellite already past it, rising 0.3°/s.
        var plan = AzimuthReversalPlanner.Plan(356, 185, 5, Now, Pass(186, 0.3, 900));

        Assert.NotNull(plan);
        Assert.Equal(Now.AddSeconds(85), plan.InterceptUtc);
        Assert.Equal(211.5, plan.InterceptAzimuthDeg, 1);
        Assert.Equal(new[] { 71.2, 321.3, 211.5 }, plan.WaypointsDeg);
        AssertRouteAvoidsStop(356, 185, plan, clockwise: false);
    }

    [Fact]
    public void Antenna_at_the_low_end_reverses_clockwise_for_an_anticlockwise_pass()
    {
        var plan = AzimuthReversalPlanner.Plan(2, 180, 4, Now, Pass(178, -0.4, 900));

        Assert.NotNull(plan);
        AssertRouteAvoidsStop(2, 180, plan, clockwise: true);
        var seconds = (plan.InterceptUtc - Now).TotalSeconds;
        Assert.True(seconds >= AzimuthReversalPlanner.SlewSeconds(plan.TravelDeg, 4));
    }

    [Fact]
    public void Stop_near_north_wraps_the_compass_bearings()
    {
        // Stop 350°, antenna at 345°, satellite moving clockwise through north.
        var plan = AzimuthReversalPlanner.Plan(355, 350, 6, Now, Pass(352, 0.5, 900));

        Assert.NotNull(plan);
        AssertRouteAvoidsStop(355, 350, plan, clockwise: false);
        Assert.All(plan.WaypointsDeg, az => Assert.InRange(az, 0, 360));
    }

    [Fact]
    public void No_plan_when_the_pass_ends_before_the_antenna_could_get_round()
    {
        Assert.Null(AzimuthReversalPlanner.Plan(356, 185, 2, Now, Pass(186, 0.3, 60)));
    }

    [Fact]
    public void Past_samples_and_samples_on_the_stop_bearing_are_never_chosen()
    {
        var points = new[]
        {
            new PassProfilePoint(Now.AddSeconds(-30), 300, 40),
            new PassProfilePoint(Now.AddSeconds(200), 185.5, 40),
            new PassProfilePoint(Now.AddSeconds(201), 230, 40)
        };

        var plan = AzimuthReversalPlanner.Plan(356, 185, 5, Now, points);

        Assert.NotNull(plan);
        Assert.Equal(Now.AddSeconds(201), plan.InterceptUtc);
        Assert.Equal(230, plan.InterceptAzimuthDeg);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(-1)]
    [InlineData(361)]
    public void Unknown_travel_position_gives_no_plan(double from)
    {
        Assert.Null(AzimuthReversalPlanner.Plan(from, 185, 5, Now, Pass(186, 0.3, 900)));
    }

    private static void AssertRouteAvoidsStop(double fromTravel, int stop, AzimuthReversalPlan plan, bool clockwise)
    {
        var previous = fromTravel;
        foreach (var waypoint in plan.WaypointsDeg)
        {
            var travel = RotatorAzimuthPlanner.Normalize360(waypoint - stop);
            var leg = travel - previous;
            Assert.True(Math.Abs(leg) < 180, $"Leg {previous:0.#} -> {travel:0.#} could be taken through the stop.");
            Assert.True(clockwise ? leg > 0 : leg < 0, $"Leg {previous:0.#} -> {travel:0.#} turns the wrong way.");
            previous = travel;
        }
    }

    private static IEnumerable<PassProfilePoint> Pass(double startAz, double degPerSec, int seconds) =>
        Enumerable.Range(0, seconds + 1).Select(t => new PassProfilePoint(
            Now.AddSeconds(t),
            RotatorAzimuthPlanner.Normalize360(startAz + degPerSec * t),
            40));
}
