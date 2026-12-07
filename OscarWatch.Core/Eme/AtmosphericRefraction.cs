namespace OscarWatch.Core.Eme;

/// <summary>
/// Atmospheric refraction at radio and optical wavelengths, for pointing a dish or an array at the Moon. The
/// figure is the mean for 1010 hPa and 10 degrees Celsius. It is about half a degree on the horizon and falls
/// away quickly, so it only matters for a narrow beam low in the sky.
/// </summary>
public static class AtmosphericRefraction
{
    /// <summary>Below this the formula is not valid, so the correction stays at its value here.</summary>
    public const double LowestElevationDeg = -1.0;

    /// <summary>
    /// How much refraction raises an object at the geometric elevation <paramref name="geometricElevationDeg"/>,
    /// in degrees (Saemundsson's formula).
    /// </summary>
    public static double CorrectionDeg(double geometricElevationDeg)
    {
        if (!double.IsFinite(geometricElevationDeg))
            return 0.0;
        var h = Math.Clamp(geometricElevationDeg, LowestElevationDeg, 90.0);
        var argumentDeg = h + 10.3 / (h + 5.11);
        var cotangent = 1.0 / Math.Tan(argumentDeg * Math.PI / 180.0);
        // The formula is in arcminutes. Near the zenith the cotangent turns slightly negative, which is not real.
        return Math.Max(0.0, 1.02 * cotangent) / 60.0;
    }

    /// <summary>The elevation at which an object at <paramref name="geometricElevationDeg"/> appears.</summary>
    public static double ApparentElevationDeg(double geometricElevationDeg) =>
        geometricElevationDeg + CorrectionDeg(geometricElevationDeg);
}
