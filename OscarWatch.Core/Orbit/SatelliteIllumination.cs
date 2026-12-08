using OscarWatch.Core.Models;

namespace OscarWatch.Core.Orbit;

/// <summary>Earth cylindrical umbra test — sufficient for LEO battery/eclipse planning.</summary>
public static class SatelliteIllumination
{
    private const double EarthRadiusKm = 6371.0;
    private const double EarthRadiusSquaredKm = EarthRadiusKm * EarthRadiusKm;

    public static bool TryNormalizeSun(EciPosition sunKm, out EciPosition sunUnit)
    {
        var sunDistanceSq =
            sunKm.XKm * sunKm.XKm + sunKm.YKm * sunKm.YKm + sunKm.ZKm * sunKm.ZKm;
        if (sunDistanceSq <= 0)
        {
            sunUnit = default;
            return false;
        }

        var invDistance = 1.0 / Math.Sqrt(sunDistanceSq);
        sunUnit = new EciPosition(
            sunKm.XKm * invDistance,
            sunKm.YKm * invDistance,
            sunKm.ZKm * invDistance);
        return true;
    }

    public static bool IsInEclipseWithUnitSun(EciPosition satelliteKm, EciPosition sunUnit)
    {
        var alongSunAxis =
            satelliteKm.XKm * sunUnit.XKm
            + satelliteKm.YKm * sunUnit.YKm
            + satelliteKm.ZKm * sunUnit.ZKm;
        if (alongSunAxis >= 0)
            return false;

        var perpX = satelliteKm.XKm - alongSunAxis * sunUnit.XKm;
        var perpY = satelliteKm.YKm - alongSunAxis * sunUnit.YKm;
        var perpZ = satelliteKm.ZKm - alongSunAxis * sunUnit.ZKm;
        return perpX * perpX + perpY * perpY + perpZ * perpZ < EarthRadiusSquaredKm;
    }

    public static bool IsSunlitWithUnitSun(EciPosition satelliteKm, EciPosition sunUnit) =>
        !IsInEclipseWithUnitSun(satelliteKm, sunUnit);

    public static bool IsInEclipse(EciPosition satelliteKm, EciPosition sunKm) =>
        TryNormalizeSun(sunKm, out var sunUnit) && IsInEclipseWithUnitSun(satelliteKm, sunUnit);

    public static bool IsSunlit(EciPosition satelliteKm, EciPosition sunKm) =>
        !IsInEclipse(satelliteKm, sunKm);
}
