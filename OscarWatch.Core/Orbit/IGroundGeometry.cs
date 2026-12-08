using OscarWatch.Core.Models;

namespace OscarWatch.Core.Orbit;

public interface IGroundGeometry
{
    IReadOnlyList<GeoCoordinate> GetFootprint(
        SatelliteCatalogEntry satellite,
        DateTime utc,
        double minimumElevationDeg);

    /// <summary>
    /// Builds a footprint ring from an already-propagated <paramref name="subpoint"/> and
    /// <paramref name="radiusDeg"/>, avoiding a second SGP4 evaluation.
    /// </summary>
    IReadOnlyList<GeoCoordinate> GetFootprintFromSubpoint(
        SatelliteCatalogEntry satellite,
        DateTime utc,
        GeoCoordinate subpoint,
        double radiusDeg,
        double minimumElevationDeg) =>
        GetFootprint(satellite, utc, minimumElevationDeg);

    IReadOnlyList<GeoCoordinate> GetGroundTrack(
        SatelliteCatalogEntry satellite,
        DateTime utcStart,
        DateTime utcEnd,
        TimeSpan step);
}
