using OscarWatch.Core.Display;
using OscarWatch.Core.Models;

namespace OscarWatch.Core.Services;

/// <summary>One upcoming or in-progress pass that Auto tracking may follow.</summary>
public readonly record struct AutoPassCandidate(
    string NoradId,
    DateTime AosUtc,
    DateTime LosUtc,
    double MaxElevationDeg,
    bool IsCelestialBody);

/// <summary>
/// Chooses which satellite Auto tracking should focus.
/// Starred NORAD ids limit the set; an empty star list means every satellite in the upcoming list.
/// </summary>
public static class AutoPassTracker
{
    public const double HorizonDeg = 0.0;
    public const double SwitchHysteresisDeg = 2.0;

    public static bool UsesStarredSet(IReadOnlyCollection<string>? starredNoradIds) =>
        starredNoradIds is { Count: > 0 };

    public static bool IsInAutoSet(string? noradId, IReadOnlyCollection<string>? starredNoradIds)
    {
        if (string.IsNullOrWhiteSpace(noradId))
            return false;

        if (!UsesStarredSet(starredNoradIds))
            return true;

        foreach (var starred in starredNoradIds!)
        {
            if (string.Equals(starred, noradId, StringComparison.Ordinal))
                return true;
        }

        return false;
    }

    public static IReadOnlyList<string> ToggleStar(IReadOnlyList<string>? starredNoradIds, string noradId)
    {
        var id = (noradId ?? "").Trim();
        if (id.Length == 0)
            return starredNoradIds is null ? [] : [.. starredNoradIds];

        var next = new List<string>();
        var removed = false;
        if (starredNoradIds is not null)
        {
            foreach (var existing in starredNoradIds)
            {
                if (string.IsNullOrWhiteSpace(existing))
                    continue;
                if (string.Equals(existing, id, StringComparison.Ordinal))
                {
                    removed = true;
                    continue;
                }

                if (!next.Contains(existing, StringComparer.Ordinal))
                    next.Add(existing);
            }
        }

        if (!removed)
            next.Add(id);

        return next;
    }

    /// <summary>
    /// Picks the Auto satellite: highest live elevation among those above the horizon,
    /// otherwise the soonest upcoming Auto pass so the rotator and SSTV can prepare.
    /// </summary>
    public static string? ChooseNoradId(
        DateTime utcNow,
        IReadOnlyList<AutoPassCandidate> passes,
        IReadOnlyDictionary<string, double?> elevationsByNoradId,
        IReadOnlyCollection<string>? starredNoradIds,
        string? currentNoradId)
    {
        var now = PassUtc.Normalize(utcNow);
        var autoPasses = FilterAutoPasses(passes, starredNoradIds);
        if (autoPasses.Count == 0)
            return null;

        var inProgress = new Dictionary<string, AutoPassCandidate>(StringComparer.Ordinal);
        foreach (var pass in autoPasses)
        {
            var aos = PassUtc.Normalize(pass.AosUtc);
            var los = PassUtc.Normalize(pass.LosUtc);
            if (aos <= now && now < los)
                inProgress[pass.NoradId] = pass;
        }

        if (inProgress.Count > 0)
            return ChooseHighest(inProgress, elevationsByNoradId, currentNoradId);

        AutoPassCandidate? soonest = null;
        foreach (var pass in autoPasses)
        {
            var los = PassUtc.Normalize(pass.LosUtc);
            if (los <= now)
                continue;

            if (soonest is null
                || PassUtc.Normalize(pass.AosUtc) < PassUtc.Normalize(soonest.Value.AosUtc)
                || (PassUtc.Normalize(pass.AosUtc) == PassUtc.Normalize(soonest.Value.AosUtc)
                    && string.CompareOrdinal(pass.NoradId, soonest.Value.NoradId) < 0))
            {
                soonest = pass;
            }
        }

        return soonest?.NoradId;
    }

    /// <summary>
    /// LOS of the current or next pass of <paramref name="noradId"/>, used to end a manual hold.
    /// Null when that satellite has no remaining pass in the list.
    /// </summary>
    public static DateTime? HoldUntilUtc(
        string? noradId,
        DateTime utcNow,
        IReadOnlyList<AutoPassCandidate> passes)
    {
        if (string.IsNullOrWhiteSpace(noradId))
            return null;

        var now = PassUtc.Normalize(utcNow);
        AutoPassCandidate? current = null;
        AutoPassCandidate? next = null;
        foreach (var pass in passes)
        {
            if (pass.IsCelestialBody
                || !string.Equals(pass.NoradId, noradId, StringComparison.Ordinal))
            {
                continue;
            }

            var aos = PassUtc.Normalize(pass.AosUtc);
            var los = PassUtc.Normalize(pass.LosUtc);
            if (los <= now)
                continue;

            if (aos <= now)
            {
                current = pass;
                break;
            }

            if (next is null || aos < PassUtc.Normalize(next.Value.AosUtc))
                next = pass;
        }

        var chosen = current ?? next;
        return chosen is { } passToHold ? PassUtc.Normalize(passToHold.LosUtc) : null;
    }

    public static bool IsHoldActive(DateTime utcNow, DateTime? holdUntilUtc, bool holdWithoutPass) =>
        holdWithoutPass || (holdUntilUtc is { } until && PassUtc.Normalize(utcNow) < PassUtc.Normalize(until));

    private static List<AutoPassCandidate> FilterAutoPasses(
        IReadOnlyList<AutoPassCandidate> passes,
        IReadOnlyCollection<string>? starredNoradIds)
    {
        var autoPasses = new List<AutoPassCandidate>();
        foreach (var pass in passes)
        {
            if (pass.IsCelestialBody || string.IsNullOrWhiteSpace(pass.NoradId))
                continue;
            if (!IsInAutoSet(pass.NoradId, starredNoradIds))
                continue;
            autoPasses.Add(pass);
        }

        return autoPasses;
    }

    private static string ChooseHighest(
        Dictionary<string, AutoPassCandidate> inProgress,
        IReadOnlyDictionary<string, double?> elevationsByNoradId,
        string? currentNoradId)
    {
        string? bestNorad = null;
        var bestElevation = double.NegativeInfinity;
        foreach (var (noradId, pass) in inProgress)
        {
            var elevation = ElevationFor(noradId, pass, elevationsByNoradId);
            if (bestNorad is null
                || elevation > bestElevation
                || (elevation == bestElevation && string.CompareOrdinal(noradId, bestNorad) < 0))
            {
                bestNorad = noradId;
                bestElevation = elevation;
            }
        }

        if (bestNorad is null)
            return inProgress.Keys.First();

        if (!string.IsNullOrEmpty(currentNoradId)
            && inProgress.TryGetValue(currentNoradId, out var currentPass)
            && !string.Equals(currentNoradId, bestNorad, StringComparison.Ordinal))
        {
            var currentElevation = ElevationFor(currentNoradId, currentPass, elevationsByNoradId);
            if (bestElevation < currentElevation + SwitchHysteresisDeg)
                return currentNoradId;
        }

        return bestNorad;
    }

    private static double ElevationFor(
        string noradId,
        AutoPassCandidate pass,
        IReadOnlyDictionary<string, double?> elevationsByNoradId)
    {
        if (elevationsByNoradId.TryGetValue(noradId, out var live)
            && live is { } elevation
            && double.IsFinite(elevation))
        {
            return elevation;
        }

        return pass.MaxElevationDeg;
    }
}
