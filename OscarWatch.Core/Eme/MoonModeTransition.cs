using OscarWatch.Core.Models;

namespace OscarWatch.Core.Eme;

/// <summary>
/// Pure transitions into and out of Moon mode, keeping <see cref="EmeSettings.TrackMoon"/> as the single source of truth.
/// </summary>
public static class MoonModeTransition
{
    /// <summary>
    /// Enters Moon mode, remembering the currently focused satellite (if any) and ensuring the Moon map overlay is on.
    /// </summary>
    public static void Enter(EmeSettings eme, string? currentFocusedNoradId)
    {
        ArgumentNullException.ThrowIfNull(eme);
        if (!string.IsNullOrWhiteSpace(currentFocusedNoradId)
            && !string.Equals(currentFocusedNoradId, MoonTracking.TargetId, StringComparison.Ordinal))
        {
            eme.PreviousSatelliteNoradId = currentFocusedNoradId;
        }

        eme.TrackMoon = true;
        eme.ShowMoonOnMap = true;
    }

    /// <summary>
    /// Exits Moon mode and returns the satellite NORAD ID to focus, preferring <paramref name="explicitNoradId"/>,
    /// then the remembered satellite if still available, and finally the first available satellite.
    /// </summary>
    public static string? ExitToSatellite(
        EmeSettings eme,
        IReadOnlyList<string> availableNoradIds,
        string? explicitNoradId = null)
    {
        ArgumentNullException.ThrowIfNull(eme);
        ArgumentNullException.ThrowIfNull(availableNoradIds);

        eme.TrackMoon = false;

        if (!string.IsNullOrWhiteSpace(explicitNoradId)
            && !string.Equals(explicitNoradId, MoonTracking.TargetId, StringComparison.Ordinal))
        {
            eme.PreviousSatelliteNoradId = explicitNoradId;
            return explicitNoradId;
        }

        if (!string.IsNullOrWhiteSpace(eme.PreviousSatelliteNoradId)
            && (availableNoradIds.Count == 0 || availableNoradIds.Contains(eme.PreviousSatelliteNoradId, StringComparer.Ordinal)))
        {
            return eme.PreviousSatelliteNoradId;
        }

        return availableNoradIds.FirstOrDefault();
    }
}
