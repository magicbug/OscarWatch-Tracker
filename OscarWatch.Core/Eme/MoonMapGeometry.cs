using OscarWatch.Core.Models;

namespace OscarWatch.Core.Eme;

/// <summary>
/// The Moon's sublunar point and 0° geometric horizon visibility ring at one instant, for plotting on the world map.
/// </summary>
public sealed record MoonMapGeometry(
    DateTime Utc,
    GeoCoordinate Subpoint,
    double HorizonRadiusDeg,
    IReadOnlyList<GeoCoordinate> Footprint)
{
    private const double EarthRadiusKm = 6371.0;

    /// <summary>Ring sample count (every 2° around the ~89° lunar visibility boundary for a smooth map curve).</summary>
    public const int DefaultRingSamples = 180;

    /// <summary>
    /// Computes the Moon's sublunar position and 0° geometric horizon footprint at <paramref name="utc"/>,
    /// or null when the ephemeris cannot evaluate that instant.
    /// </summary>
    public static MoonMapGeometry? At(DateTime utc, int ringSamples = DefaultRingSamples)
    {
        var sample = MoonEphemeris.At(utc, 0.0, 0.0, 0.0);
        if (sample is null)
            return null;

        var subpoint = new GeoCoordinate(sample.SublunarLatitudeDeg, sample.SublunarLongitudeDeg);
        if (!subpoint.HasFinitePosition)
            return null;

        var distanceKm = sample.GeocentricDistanceKm;
        if (!double.IsFinite(distanceKm) || distanceKm <= EarthRadiusKm)
            return null;

        var horizonRadiusDeg = Math.Acos(Math.Clamp(EarthRadiusKm / distanceKm, -1.0, 1.0)) * (180.0 / Math.PI);
        var footprint = BuildRing(subpoint, horizonRadiusDeg, ringSamples);
        if (footprint.Count < 3)
            return null;

        return new MoonMapGeometry(sample.TimeUtc, subpoint, horizonRadiusDeg, footprint);
    }

    private static IReadOnlyList<GeoCoordinate> BuildRing(
        GeoCoordinate subpoint,
        double radiusDeg,
        int samples)
    {
        if (!subpoint.HasFinitePosition || radiusDeg <= 0 || samples < 3)
            return [];

        const double degToRad = Math.PI / 180.0;
        const double radToDeg = 180.0 / Math.PI;

        var lat1 = subpoint.LatitudeDeg * degToRad;
        var lon1 = subpoint.LongitudeDeg * degToRad;
        var d = radiusDeg * degToRad;

        var (sinLat1, cosLat1) = Math.SinCos(lat1);
        var (sinD, cosD) = Math.SinCos(d);
        var sinLat1CosD = sinLat1 * cosD;
        var cosLat1SinD = cosLat1 * sinD;

        var ring = new List<GeoCoordinate>(samples);
        for (var i = 0; i < samples; i++)
        {
            var (sinBrng, cosBrng) = Math.SinCos((i * 360.0 / samples) * degToRad);
            var sinLat2 = Math.Clamp(sinLat1CosD + cosLat1SinD * cosBrng, -1.0, 1.0);
            var lat2 = Math.Asin(sinLat2);
            var lon2 = lon1 + Math.Atan2(sinBrng * cosLat1SinD, cosD - sinLat1 * sinLat2);
            ring.Add(new GeoCoordinate(lat2 * radToDeg, lon2 * radToDeg));
        }

        return ring;
    }
}
