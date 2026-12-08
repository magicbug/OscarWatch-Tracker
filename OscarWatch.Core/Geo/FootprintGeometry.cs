using OscarWatch.Core.Models;

namespace OscarWatch.Core.Geo;

public static class FootprintGeometry
{
    private const double EarthRadiusKm = 6371.0;
    public const int DefaultRingSamples = 90;
    private static readonly (double SinBearing, double CosBearing)[] DefaultBearings = CreateBearingTable(DefaultRingSamples);

    private static (double SinBearing, double CosBearing)[] CreateBearingTable(int samples)
    {
        var table = new (double SinBearing, double CosBearing)[samples];
        for (var i = 0; i < samples; i++)
        {
            var rad = (i * 360.0 / samples) * (Math.PI / 180.0);
            table[i] = Math.SinCos(rad);
        }

        return table;
    }

    /// <summary>
    /// Builds a geographic horizon ring around <paramref name="subpoint"/> without redundant
    /// SGP4 propagation or per-sample loop-invariant trig.
    /// </summary>
    public static IReadOnlyList<GeoCoordinate> BuildRing(
        GeoCoordinate subpoint,
        double radiusDeg,
        int samples = DefaultRingSamples)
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

        var bearings = samples == DefaultRingSamples ? DefaultBearings : null;
        var ring = new List<GeoCoordinate>(samples);

        for (var i = 0; i < samples; i++)
        {
            double sinBrng, cosBrng;
            if (bearings is not null)
                (sinBrng, cosBrng) = bearings[i];
            else
                (sinBrng, cosBrng) = Math.SinCos((i * 360.0 / samples) * degToRad);

            var sinLat2 = Math.Clamp(sinLat1CosD + cosLat1SinD * cosBrng, -1.0, 1.0);
            var lat2 = Math.Asin(sinLat2);
            var lon2 = lon1 + Math.Atan2(sinBrng * cosLat1SinD, cosD - sinLat1 * sinLat2);
            ring.Add(new GeoCoordinate(lat2 * radToDeg, lon2 * radToDeg));
        }

        return ring;
    }

    /// <summary>
    /// The ring wraps around a pole only when the angular distance from the subpoint to that
    /// pole is strictly less than the footprint radius, i.e. lat + radius &gt; 90°.  Using 90°
    /// as the threshold (with ≥) is the exact mathematical condition; values below 90° would
    /// trigger the polar-cap projection for rings that don't actually encircle the pole,
    /// producing wide horizontal-band artefacts on the map.
    /// </summary>
    private const double PoleLatitudeLimit = 90.0;

    public static bool ContainsNorthPole(GeoCoordinate subpoint, double footprintRadiusDeg) =>
        subpoint.LatitudeDeg + footprintRadiusDeg >= PoleLatitudeLimit;

    public static bool ContainsSouthPole(GeoCoordinate subpoint, double footprintRadiusDeg) =>
        subpoint.LatitudeDeg - footprintRadiusDeg <= -PoleLatitudeLimit;

    public static double EstimateRingRadiusDeg(GeoCoordinate subpoint, IReadOnlyList<GeoCoordinate> ring)
    {
        var maxDeg = 0.0;
        var lat0 = subpoint.LatitudeDeg * Math.PI / 180.0;
        foreach (var p in ring)
        {
            var dLat = (p.LatitudeDeg - subpoint.LatitudeDeg) * Math.PI / 180.0;
            var dLon = (p.LongitudeDeg - subpoint.LongitudeDeg) * Math.PI / 180.0;
            var dist = Math.Sqrt(
                dLat * dLat + dLon * dLon * Math.Cos(lat0) * Math.Cos(lat0)) * 180.0 / Math.PI;
            if (dist > maxDeg)
                maxDeg = dist;
        }

        return maxDeg;
    }

    public static double HorizonRadiusDeg(double altitudeKm, double minimumElevationDeg = 0)
    {
        if (altitudeKm <= 0)
            return 0;

        var ratio = EarthRadiusKm / (EarthRadiusKm + altitudeKm);
        var horizonRad = Math.Acos(Math.Clamp(ratio, -1, 1));
        var minElRad = minimumElevationDeg * Math.PI / 180.0;
        var footprintRad = horizonRad - minElRad;
        return footprintRad > 0 ? footprintRad * 180.0 / Math.PI : 0;
    }

    public static IReadOnlyList<(double X, double Y)> ProjectRingToMap(
        GeoCoordinate subpoint,
        IReadOnlyList<GeoCoordinate> ring,
        double footprintRadiusDeg,
        double mapWidth,
        double mapHeight,
        double centerLongitudeDeg = 0)
    {
        if (ring.Count < 3 || mapWidth <= 0 || mapHeight <= 0)
            return [];

        if (footprintRadiusDeg > 0)
        {
            if (ContainsNorthPole(subpoint, footprintRadiusDeg))
                return ProjectPolarCap(ring, mapWidth, mapHeight, southCap: false, centerLongitudeDeg);

            if (ContainsSouthPole(subpoint, footprintRadiusDeg))
                return ProjectPolarCap(ring, mapWidth, mapHeight, southCap: true, centerLongitudeDeg);
        }

        return ProjectGeographicRing(subpoint, ring, mapWidth, mapHeight, centerLongitudeDeg);
    }

    private static List<(double X, double Y)> ProjectGeographicRing(
        GeoCoordinate subpoint,
        IReadOnlyList<GeoCoordinate> ring,
        double mapWidth,
        double mapHeight,
        double centerLongitudeDeg)
    {
        var points = new List<(double X, double Y)>(ring.Count);
        foreach (var p in ring)
        {
            var lon = EquirectangularProjection.NormalizeLongitudeNear(
                p.LongitudeDeg, subpoint.LongitudeDeg);
            points.Add(EquirectangularProjection.GeoToPixel(
                p.LatitudeDeg, lon, mapWidth, mapHeight, centerLongitudeDeg));
        }

        return points;
    }

    /// <summary>
    /// Polar-cap polygon. When the horizon ring encloses a pole, walking the ring in bearing
    /// order sweeps every longitude exactly once. Longitudes are wrapped relative to the map
    /// centre so the viewport seam (centre ± 180°) maps to the left/right edges; sorting by x
    /// then closing along the pole rim stays valid for any centre.
    /// </summary>
    private static List<(double X, double Y)> ProjectPolarCap(
        IReadOnlyList<GeoCoordinate> ring,
        double mapWidth,
        double mapHeight,
        bool southCap,
        double centerLongitudeDeg)
    {
        var boundary = new List<(double X, double Y)>(ring.Count);
        foreach (var p in ring)
        {
            var lon = EquirectangularProjection.NormalizeLongitudeNear(
                p.LongitudeDeg, centerLongitudeDeg);
            var (x, y) = EquirectangularProjection.GeoToPixel(
                p.LatitudeDeg, lon, mapWidth, mapHeight, centerLongitudeDeg);
            boundary.Add((x, y));
        }

        boundary.Sort(static (a, b) => a.X.CompareTo(b.X));

        var rimY = southCap ? mapHeight - 0.5 : 0.5;
        var leftEdgeY = boundary[0].Y;
        var rightEdgeY = boundary[^1].Y;

        // Polygon order (north cap shown; south is mirrored to the bottom rim):
        //   (0, rimY) → (0, leftEdgeY) → boundary left→right → (mapWidth, rightEdgeY) → (mapWidth, rimY)
        // implicitly closes back to (0, rimY) along the rim.
        var polygon = new List<(double X, double Y)>(boundary.Count + 4)
        {
            (0.0, rimY),
            (0.0, leftEdgeY)
        };
        polygon.AddRange(boundary);
        polygon.Add((mapWidth, rightEdgeY));
        polygon.Add((mapWidth, rimY));

        return polygon;
    }
}
