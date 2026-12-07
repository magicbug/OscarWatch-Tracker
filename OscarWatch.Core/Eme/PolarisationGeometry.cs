namespace OscarWatch.Core.Eme;

/// <summary>Strong one-way linear polarisation mismatch between two stations caused by non-reciprocal Faraday rotation.</summary>
public enum PolarisationAsymmetry
{
    None,
    TheyHearYouPoorly,
    YouHearThemPoorly
}

/// <summary>
/// Linear polarisation alignment and mismatch loss for one propagation path (own echo, home to DX, or DX to home).
/// </summary>
/// <param name="UnwrappedAngleDeg">Total signed rotation before wrapping to minus 90 to plus 90 degrees.</param>
/// <param name="OffsetDeg">Linear plane mismatch wrapped to minus 90 (exclusive) to plus 90 (inclusive) degrees.</param>
/// <param name="HalfWidthDeg">Estimated plus or minus uncertainty on the angle in degrees.</param>
/// <param name="LossDb">Linear polarisation mismatch loss in decibels, 20 log10 |cos(offset)| clamped at minus 30 dB.</param>
/// <param name="IsUnpredictable">True when the uncertainty exceeds plus or minus 45 degrees.</param>
public sealed record PolarisationLeg(
    double UnwrappedAngleDeg,
    double OffsetDeg,
    double HalfWidthDeg,
    double LossDb,
    bool IsUnpredictable);

/// <summary>
/// Combined spatial and ionospheric Faraday polarisation summary at one instant.
/// </summary>
public sealed record EmePolarisationSummary(
    bool Circular,
    SolarFluxInfo SolarFlux,
    FaradayEstimate? HomeFaraday,
    PolarisationLeg? OwnEcho,
    double? SpatialOffsetDeg,
    FaradayEstimate? DxFaraday,
    PolarisationLeg? HomeToDx,
    PolarisationLeg? DxToHome,
    PolarisationAsymmetry Asymmetry);

/// <summary>
/// Spatial polarisation offset and combined Faraday mismatch for EME paths. Two stations that both use a fixed
/// linear polarisation see the Moon's disc turned by different parallactic angles, which is reciprocal in loss
/// but opposite in sign in the two directions. Ionospheric Faraday rotation is non-reciprocal and adds on both
/// legs, so one direction can align while the reverse direction is cross-polarised.
/// </summary>
public static class PolarisationGeometry
{
    public const double MinimumLossDb = -30.0;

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

    /// <summary>
    /// Linear polarisation mismatch loss in decibels: 20 log10 |cos(theta)|, clamped at <see cref="MinimumLossDb"/>.
    /// Returns 0 dB when aligned and minus 30 dB when cross-polarised.
    /// </summary>
    public static double LinearMismatchLossDb(double offsetDeg)
    {
        var cos = Math.Abs(Math.Cos(offsetDeg * (Math.PI / 180.0)));
        if (cos <= 1.0e-6)
            return MinimumLossDb;
        var db = Math.Max(MinimumLossDb, 20.0 * Math.Log10(cos));
        return Math.Abs(db) < 1.0e-12 ? 0.0 : db;
    }

    /// <summary>Builds a <see cref="PolarisationLeg"/> from a total rotation angle and its uncertainty half-width.</summary>
    public static PolarisationLeg BuildLeg(double unwrappedAngleDeg, double halfWidthDeg)
    {
        var offset = WrapLinear(unwrappedAngleDeg);
        var cleanHalfWidth = Math.Max(0.0, halfWidthDeg);
        var unpredictable = cleanHalfWidth > FaradayRotation.UnpredictableHalfWidthDeg;
        var loss = LinearMismatchLossDb(offset);
        return new PolarisationLeg(unwrappedAngleDeg, offset, cleanHalfWidth, loss, unpredictable);
    }

    /// <summary>
    /// Combines spatial polarisation offset and one-way Faraday estimates into own-echo and two-way DX results.
    /// </summary>
    public static EmePolarisationSummary BuildSummary(
        bool circular,
        SolarFluxInfo solarFlux,
        MoonSample homeSample,
        double homeLatitudeDeg,
        FaradayEstimate? homeFaraday,
        MoonSample? dxSample = null,
        double? dxLatitudeDeg = null,
        FaradayEstimate? dxFaraday = null)
    {
        double? spatial = null;
        if (dxSample is not null && dxLatitudeDeg is { } dxLat
            && homeSample.ElevationDeg >= 0.0 && dxSample.ElevationDeg >= 0.0)
        {
            spatial = SpatialOffsetDeg(homeSample, homeLatitudeDeg, dxSample, dxLat);
        }

        if (circular)
        {
            return new EmePolarisationSummary(
                Circular: true,
                SolarFlux: solarFlux,
                HomeFaraday: homeFaraday,
                OwnEcho: null,
                SpatialOffsetDeg: spatial,
                DxFaraday: dxFaraday,
                HomeToDx: null,
                DxToHome: null,
                Asymmetry: PolarisationAsymmetry.None);
        }

        var ownEcho = homeFaraday is not null
            ? BuildLeg(2.0 * homeFaraday.AngleDeg, 2.0 * homeFaraday.HalfWidthDeg)
            : null;

        PolarisationLeg? homeToDx = null;
        PolarisationLeg? dxToHome = null;
        var asymmetry = PolarisationAsymmetry.None;

        if (spatial is { } s && homeFaraday is not null && dxFaraday is not null)
        {
            var faradaySum = homeFaraday.AngleDeg + dxFaraday.AngleDeg;
            var halfWidthSum = homeFaraday.HalfWidthDeg + dxFaraday.HalfWidthDeg;

            // Spatial offset changes sign with propagation direction while Faraday rotation adds in the same sense.
            homeToDx = BuildLeg(-s + faradaySum, halfWidthSum);
            dxToHome = BuildLeg(s + faradaySum, halfWidthSum);

            if (!homeToDx.IsUnpredictable)
            {
                if (homeToDx.LossDb <= -10.0 && dxToHome.LossDb - homeToDx.LossDb >= 6.0)
                    asymmetry = PolarisationAsymmetry.TheyHearYouPoorly;
                else if (dxToHome.LossDb <= -10.0 && homeToDx.LossDb - dxToHome.LossDb >= 6.0)
                    asymmetry = PolarisationAsymmetry.YouHearThemPoorly;
            }
        }

        return new EmePolarisationSummary(
            Circular: false,
            SolarFlux: solarFlux,
            HomeFaraday: homeFaraday,
            OwnEcho: ownEcho,
            SpatialOffsetDeg: spatial,
            DxFaraday: dxFaraday,
            HomeToDx: homeToDx,
            DxToHome: dxToHome,
            Asymmetry: asymmetry);
    }
}
