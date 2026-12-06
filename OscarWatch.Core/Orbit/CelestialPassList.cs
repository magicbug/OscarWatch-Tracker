using OscarWatch.Core.Eme;
using OscarWatch.Core.Models;

namespace OscarWatch.Core.Orbit;

/// <summary>The Moon entries for the upcoming pass list, following the settings and the active station.</summary>
public static class CelestialPassList
{
    /// <summary>
    /// Moon rise and set entries covering <paramref name="hours"/> hours from <paramref name="utcNow"/>.
    /// Empty when the Moon is switched off.
    /// </summary>
    public static IReadOnlyList<PassInfo> Build(
        AppSettings settings,
        DateTime utcNow,
        int hours,
        CancellationToken cancellationToken = default)
    {
        var eme = settings.Eme;
        if (eme is null || !eme.ShowMoonInPasses)
            return [];
        var site = settings.GroundStation;
        var mask = eme.UseHorizonMask ? CloneMask(site.HorizonMask) : null;
        var rule = new MoonVisibilityRule(eme.ElevationLimitDeg, eme.MaximumElevationDeg, mask);
        var station = new StationPosition(site.LatitudeDeg, site.LongitudeDeg, site.AltitudeMetersAsl);
        return Build(station, rule, utcNow, hours, cancellationToken);
    }

    /// <summary>
    /// Builds Moon rise and set entries from an already-snapshotted station and visibility rule,
    /// safe to execute on a background thread.
    /// </summary>
    public static IReadOnlyList<PassInfo> Build(
        StationPosition station,
        MoonVisibilityRule rule,
        DateTime utcNow,
        int hours,
        CancellationToken cancellationToken = default) =>
        MoonWindows.Find(rule, station, utcNow, utcNow.AddHours(Math.Max(1, hours)), cancellationToken);

    /// <summary>Snapshots a mutable <see cref="HorizonMask"/> so background searches never read live UI state.</summary>
    public static HorizonMask? CloneMask(HorizonMask? mask)
    {
        if (mask is not { HasPoints: true })
            return null;
        var copied = new List<HorizonMaskPoint>(mask.Points.Count);
        foreach (var p in mask.Points)
            copied.Add(new HorizonMaskPoint(p.AzimuthDeg, p.ElevationDeg));
        return new HorizonMask { Points = copied };
    }
}
