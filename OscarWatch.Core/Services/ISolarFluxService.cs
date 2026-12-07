using OscarWatch.Core.Eme;

namespace OscarWatch.Core.Services;

/// <summary>Outcome of a 10.7 cm solar flux check or download.</summary>
public sealed record SolarFluxFetchResult(
    bool Ok,
    SolarFluxInfo Info,
    string? ErrorMessage = null);

/// <summary>
/// Provides the 10.7 cm solar flux figure for EME Faraday rotation estimates, refreshing from NOAA SWPC at most
/// once per day and falling back to the cached or default value when offline.
/// </summary>
public interface ISolarFluxService
{
    SolarFluxInfo Current { get; }
    event EventHandler? Updated;
    Task<SolarFluxFetchResult> EnsureFreshAsync(CancellationToken cancellationToken = default);
    Task<SolarFluxFetchResult> RefreshAsync(CancellationToken cancellationToken = default);
}
