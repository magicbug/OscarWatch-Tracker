using OscarWatch.Core.Models;

namespace OscarWatch.Core.Orbit;

public interface IPassPredictor
{
    Task<IReadOnlyList<PassInfo>> GetPassesAsync(
        SatelliteCatalogEntry satellite,
        GroundStation site,
        DateTime utcStart,
        DateTime utcEnd,
        double minimumElevationDeg,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Predicts passes within [<paramref name="utcStart"/>, <paramref name="utcEnd"/>] that overlap
    /// at least one of <paramref name="searchWindows"/>. Used by mutual-pass search to skip remote
    /// propagation when the satellite is below the local horizon.
    /// </summary>
    Task<IReadOnlyList<PassInfo>> GetPassesOverlappingWindowsAsync(
        SatelliteCatalogEntry satellite,
        GroundStation site,
        DateTime utcStart,
        DateTime utcEnd,
        double minimumElevationDeg,
        IReadOnlyList<(DateTime StartUtc, DateTime EndUtc)> searchWindows,
        CancellationToken cancellationToken = default) =>
        GetPassesAsync(satellite, site, utcStart, utcEnd, minimumElevationDeg, cancellationToken);
}
