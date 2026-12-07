using CosineKitty;

namespace OscarWatch.Core.Eme;

/// <summary>
/// How fast the Moon appears to turn as seen from a station. That turning spreads an echo in frequency, because the
/// two limbs have different speeds along the line of sight. The rate has two parts that are added in quadrature:
/// the libration of the Moon as seen from the Earth's centre, and the sweep of the station's own velocity across
/// the line of sight (the diurnal libration).
/// </summary>
public static class MoonLibration
{
    private const double KmPerAu = 149_597_870.7;
    private const double SecondsPerDay = 86_400.0;

    /// <summary>Half the time between the two libration samples, in seconds.</summary>
    private const double HalfStepSeconds = 30.0;

    /// <summary>The apparent angular rate of the Moon's surface in radians per second, or null if it cannot be worked out.</summary>
    public static double? AngularRateRadPerS(DateTime utc, StationPosition station)
    {
        if (!double.IsFinite(station.LatitudeDeg) || !double.IsFinite(station.LongitudeDeg)
            || !double.IsFinite(station.HeightMetres) || Math.Abs(station.LatitudeDeg) > 90
            || utc.Year < 1800 || utc.Year > 2200)
            return null;
        try
        {
            var time = new AstroTime(utc.Kind == DateTimeKind.Utc ? utc : DateTime.SpecifyKind(utc, DateTimeKind.Utc));
            var before = Astronomy.Libration(time.AddDays(-HalfStepSeconds / SecondsPerDay));
            var after = Astronomy.Libration(time.AddDays(HalfStepSeconds / SecondsPerDay));
            var dLon = WrapSigned(after.elon - before.elon) * Math.Cos(0.5 * (after.elat + before.elat) * Math.PI / 180.0);
            var dLat = after.elat - before.elat;
            var librationRate = Math.Sqrt(dLon * dLon + dLat * dLat) * Math.PI / 180.0 / (2.0 * HalfStepSeconds);

            var observer = new Observer(station.LatitudeDeg, station.LongitudeDeg, station.HeightMetres);
            var moon = Astronomy.GeoMoonState(time);
            var me = Astronomy.ObserverState(time, observer, EquatorEpoch.J2000);
            var rx = moon.x - me.x;
            var ry = moon.y - me.y;
            var rz = moon.z - me.z;
            var range = Math.Sqrt(rx * rx + ry * ry + rz * rz);
            var ux = rx / range;
            var uy = ry / range;
            var uz = rz / range;
            var along = me.vx * ux + me.vy * uy + me.vz * uz;
            var px = me.vx - along * ux;
            var py = me.vy - along * uy;
            var pz = me.vz - along * uz;
            var perpendicularKmPerS = Math.Sqrt(px * px + py * py + pz * pz) * KmPerAu / SecondsPerDay;
            var diurnalRate = perpendicularKmPerS / (range * KmPerAu);

            return Math.Sqrt(librationRate * librationRate + diurnalRate * diurnalRate);
        }
        catch (ArgumentException)
        {
            return null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    private static double WrapSigned(double deg)
    {
        var d = deg % 360.0;
        if (d > 180.0)
            d -= 360.0;
        else if (d < -180.0)
            d += 360.0;
        return d;
    }
}
