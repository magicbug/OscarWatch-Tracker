using OscarWatch.Core.Models;

namespace OscarWatch.Core.Rotator;

/// <summary>
/// Long-way azimuth route round a non-north end stop, ending where the antenna can pick
/// the satellite up again. Each waypoint is a compass bearing for the controller.
/// </summary>
public sealed record AzimuthReversalPlan(
    IReadOnlyList<double> WaypointsDeg,
    DateTime InterceptUtc,
    double InterceptAzimuthDeg,
    double TravelDeg);

public static class AzimuthReversalPlanner
{
    /// <summary>
    /// Largest single leg. Under the 180° tie, so a controller that always takes the
    /// shortest path still turns away from the stop.
    /// </summary>
    public const double MaxLegDeg = 150;

    /// <summary>Same allowance as the park unwind wait: 25% over the rated slew, plus 2 s.</summary>
    public const double SlewMargin = 1.25;
    public const double SlewAllowanceSec = 2;

    // A target this close to the stop bearing does not say which end of travel it is at.
    private const double StopClearanceDeg = 2;

    /// <summary>Seconds to slew <paramref name="travelDeg"/> at the rated speed, with margin.</summary>
    public static double SlewSeconds(double travelDeg, double slewRateDegPerSec) =>
        Math.Abs(travelDeg) / Math.Max(slewRateDegPerSec, 0.1) * SlewMargin + SlewAllowanceSec;

    /// <summary>
    /// Plans the route from the antenna's stop-relative travel position (0° at the
    /// anticlockwise limit, 360° at the clockwise limit) to the first future sample the
    /// antenna can reach in time. Returns null when no sample before LOS can be reached.
    /// </summary>
    /// <param name="fromTravelDeg">Current antenna position, degrees clockwise from the stop.</param>
    /// <param name="stopDeg">End-stop compass heading.</param>
    /// <param name="slewRateDegPerSec">Rated azimuth slew speed.</param>
    /// <param name="nowUtc">Current time.</param>
    /// <param name="commandPoints">Pass samples with azimuth already in command space (offsets applied).</param>
    public static AzimuthReversalPlan? Plan(
        double fromTravelDeg,
        int stopDeg,
        double slewRateDegPerSec,
        DateTime nowUtc,
        IEnumerable<PassProfilePoint> commandPoints)
    {
        if (!double.IsFinite(fromTravelDeg) || fromTravelDeg is < 0 or > 360)
            return null;

        foreach (var point in commandPoints)
        {
            if (point.Utc <= nowUtc || !double.IsFinite(point.AzimuthDeg))
                continue;
            if (RotatorAzimuthPlanner.CompassSeparationDeg(point.AzimuthDeg, stopDeg) < StopClearanceDeg)
                continue;

            var to = RotatorAzimuthPlanner.Normalize360(point.AzimuthDeg - stopDeg);
            var travel = to - fromTravelDeg;
            if ((point.Utc - nowUtc).TotalSeconds < SlewSeconds(travel, slewRateDegPerSec))
                continue;

            return new AzimuthReversalPlan(
                Waypoints(fromTravelDeg, to, stopDeg),
                point.Utc,
                RotatorAzimuthPlanner.Normalize360(point.AzimuthDeg),
                Math.Abs(travel));
        }

        return null;
    }

    private static List<double> Waypoints(double from, double to, int stopDeg)
    {
        var legs = Math.Max(1, (int)Math.Ceiling(Math.Abs(to - from) / MaxLegDeg));
        var waypoints = new List<double>(legs);
        for (var i = 1; i <= legs; i++)
        {
            var travel = i == legs ? to : from + (to - from) * i / legs;
            waypoints.Add(Math.Round(RotatorAzimuthPlanner.Normalize360(travel + stopDeg), 1));
        }

        return waypoints;
    }
}
