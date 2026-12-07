namespace OscarWatch.Core.Eme;

/// <summary>
/// Spatial polarisation offset for linear feeds. Two stations that both use a fixed linear polarisation (both
/// horizontal, say) see the Moon's disc turned by different amounts, because each station's horizon is tilted
/// differently to the sky at the Moon. The turn is the parallactic angle, and the difference of the two angles is
/// the offset between the polarisation planes. Faraday rotation in the ionosphere comes on top of this and is not
/// included.
/// </summary>
public static class PolarisationGeometry
{
    /// <summary>
    /// The parallactic angle in degrees: the angle at the Moon between the direction to the celestial pole and the
    /// direction to the zenith. Positive after the Moon has crossed the meridian.
    /// </summary>
    /// <param name="latitudeDeg">Latitude of the station.</param>
    /// <param name="hourAngleDeg">Hour angle of the Moon, increasing westwards.</param>
    /// <param name="declinationDeg">Declination of the Moon.</param>
    public static double ParallacticAngleDeg(double latitudeDeg, double hourAngleDeg, double declinationDeg)
    {
        const double ToRad = Math.PI / 180.0;
        var phi = latitudeDeg * ToRad;
        var h = hourAngleDeg * ToRad;
        var delta = declinationDeg * ToRad;
        var y = Math.Sin(h);
        var x = Math.Tan(phi) * Math.Cos(delta) - Math.Sin(delta) * Math.Cos(h);
        return Math.Atan2(y, x) / ToRad;
    }

    /// <summary>
    /// The offset between this station's linear polarisation and the other station's, in degrees, wrapped to minus
    /// 90 up to plus 90 because a linear polarisation turned through 180 degrees is the same polarisation.
    /// </summary>
    public static double SpatialOffsetDeg(MoonSample home, double homeLatitudeDeg, MoonSample dx, double dxLatitudeDeg)
    {
        var homeAngle = ParallacticAngleDeg(homeLatitudeDeg, home.LocalHourAngleDeg, home.DeclinationDeg);
        var dxAngle = ParallacticAngleDeg(dxLatitudeDeg, dx.LocalHourAngleDeg, dx.DeclinationDeg);
        return WrapLinear(homeAngle - dxAngle);
    }

    /// <summary>Wraps an angle into the range minus 90 (exclusive) to plus 90 (inclusive).</summary>
    public static double WrapLinear(double deg)
    {
        var d = deg % 180.0;
        if (d > 90.0)
            d -= 180.0;
        else if (d <= -90.0)
            d += 180.0;
        return d;
    }
}
