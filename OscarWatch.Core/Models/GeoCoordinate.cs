namespace OscarWatch.Core.Models;

public sealed record GeoCoordinate(double LatitudeDeg, double LongitudeDeg, double AltitudeKm = 0)
{
    /// <summary>True when latitude and longitude are real numbers a map can plot.</summary>
    public bool HasFinitePosition =>
        double.IsFinite(LatitudeDeg) && double.IsFinite(LongitudeDeg);
}
