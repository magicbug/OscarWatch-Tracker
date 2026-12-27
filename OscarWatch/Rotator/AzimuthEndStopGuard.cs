using OscarWatch.Core.Models;
using OscarWatch.Core.Rotator;

namespace OscarWatch.Rotator;

/// <summary>Checks compass GOTO commands without changing the bearing sent on the wire.</summary>
internal sealed class AzimuthEndStopGuard
{
    // A parked encoder can alternate between 359.5° and 0.5° relative to the stop.
    // Such a reading does not establish that the antenna moved to the other end of its travel.
    private const double StopJitterDeg = 1;
    private int? _stop;
    private double? _lastCommand;
    private double? _approach;

    public void Reset()
    {
        _stop = null;
        _lastCommand = null;
        _approach = null;
    }

    public void Observe(RotatorSettings settings, double? azimuth)
    {
        int? stop = settings.UsesAzimuthEndStopGuard ? settings.AzimuthEndStopDeg : null;
        if (stop != _stop)
        {
            Reset();
            _stop = stop;
        }

        if (stop is { } s && azimuth is { } az && double.IsFinite(az))
        {
            var distance = RotatorAzimuthPlanner.CompassSeparationDeg(az, s);
            if (distance > StopJitterDeg || (_approach is null && distance > 0))
                _approach = az;
        }
    }

    public void Sent(double azimuth, double? feedback)
    {
        if (_stop is not { } stop)
            return;

        if (feedback is null && _lastCommand is { } last && Relative(last, stop) != 0)
            _approach = last;
        _lastCommand = azimuth;
    }

    public bool Allows(double target, double? feedback, double? lastKnownAzimuth)
    {
        if (_stop is not { } stop)
            return true;
        if (!double.IsFinite(target) || target is < 0 or > 360)
            return false;

        // Existing north-stop, write-only interfaces can start blind, then use their command
        // history. A custom installation needs a real reading; a target is not a measurement.
        var reference = feedback ?? (stop == 0 ? _lastCommand ?? lastKnownAzimuth : null);
        if (reference is not { } az || !double.IsFinite(az))
            return stop == 0 && reference is null;

        var to = Relative(target, stop);
        var from = Relative(az, stop);
        if (to == 0)
            return true; // Reaching the limit is not crossing it.
        if (RotatorAzimuthPlanner.CompassSeparationDeg(az, stop) <= StopJitterDeg && _approach is { } approach)
        {
            // Same compass bearing at both ends. A reading on the limit or just past
            // it must not allow 177 -> 180 -> 183 in two south-stop commands.
            var end = Relative(approach, stop) > 180 ? 360 : 0;
            if (Math.Abs(to - end) >= 180)
                return false;
            if (from == 0)
                from = end;
        }
        else if (from == 0)
        {
            if (stop != 0)
                return false;
            from = az >= 360 ? 360 : 0;
        }

        // A 180° tie gives a shortest-path controller two choices, only one of them safe.
        return Math.Abs(to - from) < 180;
    }

    /// <summary>
    /// Degrees clockwise from the stop (0 to 360) for a reading, or null when there is no
    /// stop or a reading on the stop bearing has no approach side to place it.
    /// </summary>
    public double? TravelPosition(double azimuth)
    {
        if (_stop is not { } stop || !double.IsFinite(azimuth))
            return null;
        if (RotatorAzimuthPlanner.CompassSeparationDeg(azimuth, stop) > StopJitterDeg)
            return Relative(azimuth, stop);
        if (_approach is not { } approach)
            return null;
        return Relative(approach, stop) > 180 ? 360 : 0;
    }

    private static double Relative(double bearing, int stop) =>
        RotatorAzimuthPlanner.Normalize360(bearing - stop);
}
