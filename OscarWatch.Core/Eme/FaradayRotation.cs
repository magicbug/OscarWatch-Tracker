namespace OscarWatch.Core.Eme;

/// <summary>Where the 10.7 cm solar flux figure used for the Faraday estimate came from.</summary>
public enum SolarFluxSource
{
    DefaultFallback,
    CachedNoaa,
    ManualOverride
}

/// <summary>The 10.7 cm solar flux in solar flux units (SFU), with its source and timestamps when known.</summary>
public sealed record SolarFluxInfo(
    double FluxSfu,
    SolarFluxSource Source,
    DateTime? ObservedUtc = null,
    DateTime? FetchedUtc = null)
{
    public const double DefaultFluxSfu = 120.0;
    public const double MinimumFluxSfu = 65.0;
    public const double MaximumFluxSfu = 350.0;

    public static SolarFluxInfo Default { get; } = new(DefaultFluxSfu, SolarFluxSource.DefaultFallback);

    public static double Clamp(double fluxSfu) =>
        double.IsFinite(fluxSfu) ? Math.Clamp(fluxSfu, MinimumFluxSfu, MaximumFluxSfu) : DefaultFluxSfu;
}

/// <summary>
/// Where the line of sight to the Moon crosses the thin-shell ionosphere at 350 km altitude.
/// </summary>
public sealed record IonosphericPiercePoint(
    double LatitudeDeg,
    double LongitudeDeg,
    double GeomagneticLatitudeDeg,
    double SlantFactor);

/// <summary>
/// Estimated one-way ionospheric Faraday rotation along a station's line of sight to the Moon.
/// Positive angles turn the linear polarisation plane clockwise as seen looking towards the Moon.
/// </summary>
public sealed record FaradayEstimate(
    double AngleDeg,
    double HalfWidthDeg,
    double VerticalTecTecu,
    double SlantTecTecu,
    double ParallelFieldTesla,
    IonosphericPiercePoint PiercePoint)
{
    public double MagnitudeDeg => Math.Abs(AngleDeg);
    public double MinMagnitudeDeg => Math.Max(0.0, MagnitudeDeg - HalfWidthDeg);
    public double MaxMagnitudeDeg => MagnitudeDeg + HalfWidthDeg;
}

/// <summary>
/// Estimates one-way Faraday rotation between a ground station and the Moon using a 350 km thin-shell
/// ionospheric pierce point, a climatological vertical TEC model scaled by 10.7 cm solar flux, and a
/// tilted dipole geomagnetic field. Because real ionospheric electron content varies with space weather,
/// every estimate carries an uncertainty range of plus or minus 50 percent.
/// </summary>
public static class FaradayRotation
{
    public const double EarthRadiusKm = 6371.0;
    public const double ShellHeightKm = 350.0;

    /// <summary>SI constant e^3 / (8 pi^2 eps0 m_e^2 c) in m^2 T^-1 s^-2.</summary>
    public const double FaradayConstantSi = 2.36484e4;

    /// <summary>Fractional uncertainty applied to the climatological model.</summary>
    public const double RelativeUncertainty = 0.50;

    /// <summary>Half-width above which linear polarisation mismatch cannot be predicted meaningfully.</summary>
    public const double UnpredictableHalfWidthDeg = 45.0;

    // North geomagnetic dipole pole (IGRF-14 epoch) and equatorial surface field strength.
    private const double DipoleNorthLatDeg = 80.7;
    private const double DipoleNorthLonDeg = -72.7;
    private const double EquatorialSurfaceFieldTesla = 3.0e-5;

    private const double DegToRad = Math.PI / 180.0;
    private const double RadToDeg = 180.0 / Math.PI;
    private const double TecuToElectronsPerSquareMetre = 1.0e16;

    /// <summary>
    /// Computes the one-way Faraday rotation at <paramref name="utc"/>, or null when the Moon is below the
    /// geometric horizon or the inputs are not usable.
    /// </summary>
    public static FaradayEstimate? At(
        DateTime utc,
        StationPosition station,
        MoonSample sample,
        double frequencyMHz,
        double solarFluxSfu = SolarFluxInfo.DefaultFluxSfu)
    {
        if (!double.IsFinite(sample.ElevationDeg) || sample.ElevationDeg < 0.0
            || !double.IsFinite(sample.AzimuthDeg)
            || !EmeLinkMath.IsValidFrequency(frequencyMHz))
        {
            return null;
        }

        var ipp = PiercePoint(station, sample.AzimuthDeg, sample.ElevationDeg);
        if (ipp is null)
            return null;

        var vtec = VerticalTecTecu(utc, ipp, solarFluxSfu);
        var stec = vtec * ipp.SlantFactor;
        var bParallel = ParallelMagneticFieldTesla(station, sample.AzimuthDeg, sample.ElevationDeg, ipp);

        var frequencyHz = frequencyMHz * 1.0e6;
        var omegaRad = FaradayConstantSi * bParallel * (stec * TecuToElectronsPerSquareMetre) / (frequencyHz * frequencyHz);
        var angleDeg = omegaRad * RadToDeg;
        var halfWidthDeg = Math.Abs(angleDeg) * RelativeUncertainty;

        return new FaradayEstimate(angleDeg, halfWidthDeg, vtec, stec, bParallel, ipp);
    }

    /// <summary>
    /// Finds the 350 km ionospheric pierce point along (<paramref name="azimuthDeg"/>, <paramref name="elevationDeg"/>),
    /// or null when the elevation is below 0 degrees or the station coordinates are not finite.
    /// </summary>
    public static IonosphericPiercePoint? PiercePoint(
        StationPosition station,
        double azimuthDeg,
        double elevationDeg)
    {
        if (!double.IsFinite(station.LatitudeDeg)
            || !double.IsFinite(station.LongitudeDeg)
            || !double.IsFinite(azimuthDeg)
            || !double.IsFinite(elevationDeg)
            || elevationDeg < 0.0)
        {
            return null;
        }

        var elRad = Math.Clamp(elevationDeg, 0.0, 90.0) * DegToRad;
        var azRad = azimuthDeg * DegToRad;
        var latRad = station.LatitudeDeg * DegToRad;
        var lonRad = station.LongitudeDeg * DegToRad;

        var shellRatio = EarthRadiusKm / (EarthRadiusKm + ShellHeightKm);
        var sinZipp = Math.Clamp(shellRatio * Math.Cos(elRad), -0.999999, 0.999999);
        var zipp = Math.Asin(sinZipp);
        var slantFactor = 1.0 / Math.Cos(zipp);

        // Earth-central angle between the station and the pierce point.
        var psi = Math.Max(0.0, (Math.PI / 2.0 - elRad) - zipp);

        var (sinLat, cosLat) = Math.SinCos(latRad);
        var (sinPsi, cosPsi) = Math.SinCos(psi);
        var (sinAz, cosAz) = Math.SinCos(azRad);

        var sinIppLat = Math.Clamp(sinLat * cosPsi + cosLat * sinPsi * cosAz, -1.0, 1.0);
        var ippLatRad = Math.Asin(sinIppLat);
        var ippLonRad = lonRad + Math.Atan2(sinAz * sinPsi * cosLat, cosPsi - sinLat * sinIppLat);

        var ippLatDeg = ippLatRad * RadToDeg;
        var ippLonDeg = WrapLongitudeDeg(ippLonRad * RadToDeg);
        var magLatDeg = GeomagneticLatitudeDeg(ippLatDeg, ippLonDeg);

        return new IonosphericPiercePoint(ippLatDeg, ippLonDeg, magLatDeg, slantFactor);
    }

    /// <summary>
    /// Climatological vertical TEC in TECU at the pierce point, driven by local solar time, geomagnetic latitude,
    /// season, and 10.7 cm solar flux.
    /// </summary>
    public static double VerticalTecTecu(DateTime utc, IonosphericPiercePoint ipp, double solarFluxSfu)
    {
        var t = utc.Kind == DateTimeKind.Utc ? utc : DateTime.SpecifyKind(utc, DateTimeKind.Utc);
        var sfu = SolarFluxInfo.Clamp(solarFluxSfu);

        // Local solar time in hours [0, 24), peaking near 14:00 local solar time.
        var lstHours = ((t.TimeOfDay.TotalHours + ipp.LongitudeDeg / 15.0) % 24.0 + 24.0) % 24.0;
        var diurnalAngle = 2.0 * Math.PI * (lstHours - 14.0) / 24.0;
        var diurnal = 0.20 + 0.80 * Math.Pow(0.5 * (1.0 + Math.Cos(diurnalAngle)), 1.5);

        // Higher electron density towards the geomagnetic equator, tapering towards the poles.
        var magLatRad = Math.Abs(ipp.GeomagneticLatitudeDeg) * DegToRad;
        var latFactor = Math.Clamp(0.45 + 0.80 * Math.Cos(magLatRad * 0.85), 0.35, 1.25);

        // Summer hemisphere illumination plus equinoctial semi-annual enhancement.
        var dayOfYear = t.DayOfYear + t.TimeOfDay.TotalDays;
        var seasonPhase = 2.0 * Math.PI * (dayOfYear - 80.0) / 365.25;
        var solarDecRad = 23.44 * DegToRad * Math.Sin(seasonPhase);
        var ippLatRad = ipp.LatitudeDeg * DegToRad;
        var seasonFactor = Math.Clamp(
            1.0 + 0.20 * Math.Sin(ippLatRad) * Math.Sin(solarDecRad) + 0.10 * Math.Cos(2.0 * seasonPhase),
            0.70,
            1.30);

        var peakEquatorialTecu = 10.0 + 0.18 * (sfu - 70.0);
        return Math.Max(2.0, peakEquatorialTecu * diurnal * latFactor * seasonFactor);
    }

    /// <summary>
    /// Component of the tilted-dipole geomagnetic field (in tesla) parallel to the unit vector from the station
    /// towards the Moon, evaluated at the 350 km pierce point.
    /// </summary>
    public static double ParallelMagneticFieldTesla(
        StationPosition station,
        double azimuthDeg,
        double elevationDeg,
        IonosphericPiercePoint ipp)
    {
        var rHat = UnitVectorFromLatLon(ipp.LatitudeDeg, ipp.LongitudeDeg);
        var pHat = UnitVectorFromLatLon(DipoleNorthLatDeg, DipoleNorthLonDeg);

        var altitudeScale = Math.Pow(EarthRadiusKm / (EarthRadiusKm + ShellHeightKm), 3);
        var bEq = EquatorialSurfaceFieldTesla * altitudeScale;
        var pDotR = Dot(pHat, rHat);

        // Earth's dipole moment points southwards (-pHat), so B = B_eq * (pHat - 3 (pHat . rHat) rHat).
        var bVec = (
            X: bEq * (pHat.X - 3.0 * pDotR * rHat.X),
            Y: bEq * (pHat.Y - 3.0 * pDotR * rHat.Y),
            Z: bEq * (pHat.Z - 3.0 * pDotR * rHat.Z));

        var rayHat = RayUnitVectorEcef(station.LatitudeDeg, station.LongitudeDeg, azimuthDeg, elevationDeg);
        return Dot(bVec, rayHat);
    }

    private static double GeomagneticLatitudeDeg(double latDeg, double lonDeg)
    {
        var rHat = UnitVectorFromLatLon(latDeg, lonDeg);
        var pHat = UnitVectorFromLatLon(DipoleNorthLatDeg, DipoleNorthLonDeg);
        return Math.Asin(Math.Clamp(Dot(pHat, rHat), -1.0, 1.0)) * RadToDeg;
    }

    private static (double X, double Y, double Z) UnitVectorFromLatLon(double latDeg, double lonDeg)
    {
        var (sinLat, cosLat) = Math.SinCos(latDeg * DegToRad);
        var (sinLon, cosLon) = Math.SinCos(lonDeg * DegToRad);
        return (cosLat * cosLon, cosLat * sinLon, sinLat);
    }

    private static (double X, double Y, double Z) RayUnitVectorEcef(
        double stationLatDeg,
        double stationLonDeg,
        double azimuthDeg,
        double elevationDeg)
    {
        var (sinLat, cosLat) = Math.SinCos(stationLatDeg * DegToRad);
        var (sinLon, cosLon) = Math.SinCos(stationLonDeg * DegToRad);
        var (sinAz, cosAz) = Math.SinCos(azimuthDeg * DegToRad);
        var (sinEl, cosEl) = Math.SinCos(elevationDeg * DegToRad);

        var east = cosEl * sinAz;
        var north = cosEl * cosAz;
        var up = sinEl;

        var x = -sinLon * east - sinLat * cosLon * north + cosLat * cosLon * up;
        var y = cosLon * east - sinLat * sinLon * north + cosLat * sinLon * up;
        var z = cosLat * north + sinLat * up;
        return (x, y, z);
    }

    private static double Dot((double X, double Y, double Z) a, (double X, double Y, double Z) b) =>
        a.X * b.X + a.Y * b.Y + a.Z * b.Z;

    private static double WrapLongitudeDeg(double lonDeg)
    {
        var wrapped = ((lonDeg + 180.0) % 360.0 + 360.0) % 360.0 - 180.0;
        return wrapped == -180.0 ? 180.0 : wrapped;
    }
}
