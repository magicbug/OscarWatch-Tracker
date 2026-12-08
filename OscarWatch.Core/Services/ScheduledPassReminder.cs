using OscarWatch.Core.Display;
using OscarWatch.Core.Eme;
using OscarWatch.Core.Models;

namespace OscarWatch.Core.Services;

/// <summary>
/// Fires once per scheduled pass when wall-clock UTC enters the lead window before AOS.
/// </summary>
public sealed class ScheduledPassReminder
{
    public static readonly TimeSpan AosMatchTolerance = TimeSpan.FromMinutes(2);

    private readonly HashSet<string> _alertedKeys = new(StringComparer.Ordinal);

    public IReadOnlyList<PassInfo> Process(
        DateTime utcNow,
        IReadOnlyList<ScheduledPassEntry> scheduled,
        IReadOnlyList<PassInfo> upcomingPasses,
        int leadMinutesBeforeAos)
    {
        if (scheduled.Count == 0)
            return [];

        var hasMoonOnly = scheduled.Any(e =>
            string.Equals(e.NoradId, MoonWindows.MoonId, StringComparison.OrdinalIgnoreCase) && e.LosUtc is not null);
        if (upcomingPasses.Count == 0 && !hasMoonOnly)
            return [];

        var now = PassUtc.Normalize(utcNow);
        var lead = TimeSpan.FromMinutes(PassScheduleSettings.ClampLeadMinutes(leadMinutesBeforeAos));

        // Build dictionary for O(1) pass lookup by NoradId
        var passesByNoradId = new Dictionary<string, List<PassInfo>>(StringComparer.Ordinal);
        foreach (var pass in upcomingPasses)
        {
            if (string.IsNullOrWhiteSpace(pass.NoradId))
                continue;
                
            if (!passesByNoradId.TryGetValue(pass.NoradId, out var passes))
            {
                passes = new List<PassInfo>(2); // Most satellites have 1-2 upcoming passes
                passesByNoradId[pass.NoradId] = passes;
            }
            passes.Add(pass);
        }

        var due = new List<PassInfo>();

        foreach (var entry in scheduled)
        {
            if (string.IsNullOrWhiteSpace(entry.NoradId))
                continue;

            PassInfo? pass = null;
            if (passesByNoradId.TryGetValue(entry.NoradId, out var candidatePasses))
                pass = FindBestMatchFromCandidates(candidatePasses, entry.AosUtc);

            if (pass is null
                && string.Equals(entry.NoradId, MoonWindows.MoonId, StringComparison.OrdinalIgnoreCase)
                && entry.LosUtc is DateTime losUtc
                && losUtc > entry.AosUtc)
            {
                pass = BuildSyntheticMoonPass(entry, losUtc);
            }

            if (pass is null)
                continue;

            var aos = PassUtc.Normalize(pass.AosUtc);
            var los = PassUtc.Normalize(pass.LosUtc);
            if (now > los)
                continue;

            // Only alert before/at AOS entering the lead window (not mid-pass after AOS).
            if (now > aos)
                continue;

            if (aos - now > lead)
                continue;

            var key = AlertKey(pass.NoradId, aos);
            if (!_alertedKeys.Add(key))
                continue;

            due.Add(pass);
        }

        return due;
    }

    /// <summary>
    /// Optimized pass matching from a small candidate set (same NoradId).
    /// </summary>
    private static PassInfo? FindBestMatchFromCandidates(List<PassInfo> candidates, DateTime targetAosUtc)
    {
        var target = PassUtc.Normalize(targetAosUtc);
        PassInfo? best = null;
        var bestDelta = TimeSpan.MaxValue;

        for (int i = 0; i < candidates.Count; i++)
        {
            var candidate = candidates[i];
            var delta = Abs(PassUtc.Normalize(candidate.AosUtc) - target);
            if (delta > AosMatchTolerance)
                continue;

            if (delta < bestDelta)
            {
                bestDelta = delta;
                best = candidate;
            }
        }

        return best;
    }

    private static PassInfo? FindPassContainingAos(List<PassInfo> candidates, DateTime aosUtc)
    {
        PassInfo? best = null;
        var bestLength = TimeSpan.MaxValue;
        foreach (var pass in candidates)
        {
            var aos = PassUtc.Normalize(pass.AosUtc);
            var los = PassUtc.Normalize(pass.LosUtc);
            if (aosUtc < aos || aosUtc > los)
                continue;

            var length = los - aos;
            if (length < bestLength)
            {
                bestLength = length;
                best = pass;
            }
        }

        return best;
    }

    public static string AlertKey(string noradId, DateTime aosUtc)
    {
        var aos = PassUtc.Normalize(aosUtc);
        var roundedTicks = RoundToMinute(aos).Ticks;
        return $"{noradId}|{roundedTicks}";
    }

    public static PassInfo? FindMatchingPass(
        IReadOnlyList<PassInfo> passes,
        string noradId,
        DateTime aosUtc)
    {
        var target = PassUtc.Normalize(aosUtc);
        PassInfo? best = null;
        var bestDelta = TimeSpan.MaxValue;

        foreach (var pass in passes)
        {
            if (!string.Equals(pass.NoradId, noradId, StringComparison.Ordinal))
                continue;

            var delta = Abs(PassUtc.Normalize(pass.AosUtc) - target);
            if (delta > AosMatchTolerance)
                continue;

            if (delta < bestDelta)
            {
                bestDelta = delta;
                best = pass;
            }
        }

        return best;
    }

    public static List<ScheduledPassEntry> RematchAndPrune(
        IReadOnlyList<ScheduledPassEntry> scheduled,
        IReadOnlyList<PassInfo> upcomingPasses,
        DateTime utcNow,
        DateTime? coveredUntilUtc = null)
    {
        var now = PassUtc.Normalize(utcNow);
        var result = new List<ScheduledPassEntry>(scheduled.Count);
        var seen = new HashSet<string>(scheduled.Count, StringComparer.Ordinal);

        // Build pass lookup dictionary for efficiency
        var passesByNoradId = new Dictionary<string, List<PassInfo>>(StringComparer.Ordinal);
        foreach (var pass in upcomingPasses)
        {
            if (string.IsNullOrWhiteSpace(pass.NoradId))
                continue;
                
            if (!passesByNoradId.TryGetValue(pass.NoradId, out var passes))
            {
                passes = new List<PassInfo>(2);
                passesByNoradId[pass.NoradId] = passes;
            }
            passes.Add(pass);
        }

        var coveredUntil = coveredUntilUtc is DateTime covered ? PassUtc.Normalize(covered) : (DateTime?)null;

        foreach (var entry in scheduled)
        {
            if (string.IsNullOrWhiteSpace(entry.NoradId))
                continue;

            var entryAos = PassUtc.Normalize(entry.AosUtc);
            if (TryKeepEmeWindow(entry, entryAos, now, seen, result))
                continue;

            passesByNoradId.TryGetValue(entry.NoradId, out var candidatePasses);

            var pass = candidatePasses is null
                ? null
                : FindBestMatchFromCandidates(candidatePasses, entry.AosUtc);
            var keepStoredAos = false;
            if (pass is null && candidatePasses is not null)
            {
                // A higher elevation threshold moves AOS later, often by more than the 2-minute
                // retarget window. The scheduled time still falls inside the same pass.
                pass = FindPassContainingAos(candidatePasses, entryAos);
                keepStoredAos = pass is not null;
            }

            if (pass is null)
            {
                if (coveredUntil is DateTime until
                    && entryAos > until
                    && now <= entryAos
                    && seen.Add(AlertKey(entry.NoradId, entryAos)))
                {
                    result.Add(new ScheduledPassEntry
                    {
                        NoradId = entry.NoradId,
                        AosUtc = entryAos
                    });
                }

                continue;
            }

            var los = PassUtc.Normalize(pass.LosUtc);
            if (now > los)
                continue;

            var aos = keepStoredAos ? entryAos : PassUtc.Normalize(pass.AosUtc);
            var key = AlertKey(pass.NoradId, aos);
            if (!seen.Add(key))
                continue;

            result.Add(new ScheduledPassEntry
            {
                NoradId = pass.NoradId,
                AosUtc = aos
            });
        }

        return result;
    }

    public static bool IsScheduled(
        IReadOnlyList<ScheduledPassEntry> scheduled,
        string noradId,
        DateTime aosUtc) =>
        FindMatchingEntry(scheduled, noradId, aosUtc) is not null;

    public static ScheduledPassEntry? FindMatchingEntry(
        IReadOnlyList<ScheduledPassEntry> scheduled,
        string noradId,
        DateTime aosUtc)
    {
        var target = PassUtc.Normalize(aosUtc);
        ScheduledPassEntry? best = null;
        var bestDelta = TimeSpan.MaxValue;

        for (int i = 0; i < scheduled.Count; i++)
        {
            var entry = scheduled[i];
            if (!string.Equals(entry.NoradId, noradId, StringComparison.Ordinal))
                continue;

            var delta = Abs(PassUtc.Normalize(entry.AosUtc) - target);
            if (delta > AosMatchTolerance)
                continue;

            if (delta < bestDelta)
            {
                bestDelta = delta;
                best = entry;
            }
        }

        return best;
    }

    /// <summary>
    /// False for the Moon's rise and set entries, which are information only and are not satellite passes, so
    /// they can never be given a reminder.
    /// </summary>
    public static bool CanSchedule(string noradId) =>
        !string.Equals(noradId, OscarWatch.Core.Eme.MoonWindows.MoonId, StringComparison.OrdinalIgnoreCase);
    public static List<ScheduledPassEntry> Toggle(
        IReadOnlyList<ScheduledPassEntry> scheduled,
        string noradId,
        DateTime aosUtc)
    {
        if (!CanSchedule(noradId))
            return new List<ScheduledPassEntry>(scheduled);
        var list = new List<ScheduledPassEntry>(scheduled.Count + 1);
        var existing = FindMatchingEntry(scheduled, noradId, aosUtc);
        var foundMatch = false;
        
        foreach (var entry in scheduled)
        {
            if (!foundMatch && ReferenceEquals(entry, existing))
            {
                foundMatch = true;
                continue; // Skip the matching entry (remove it)
            }
            list.Add(entry);
        }

        if (!foundMatch)
        {
            // No existing entry found, add new one
            list.Add(new ScheduledPassEntry
            {
                NoradId = noradId,
                AosUtc = PassUtc.Normalize(aosUtc)
            });
        }

        return list;
    }

    public static List<ScheduledPassEntry> EnsureScheduled(
        IReadOnlyList<ScheduledPassEntry> scheduled,
        string noradId,
        DateTime aosUtc)
    {
        if (!CanSchedule(noradId))
            return new List<ScheduledPassEntry>(scheduled);
        if (IsScheduled(scheduled, noradId, aosUtc))
            return scheduled.Count == 0 ? new List<ScheduledPassEntry>() : new List<ScheduledPassEntry>(scheduled);

        var list = new List<ScheduledPassEntry>(scheduled.Count + 1);
        foreach (var entry in scheduled)
            list.Add(entry);
            
        list.Add(new ScheduledPassEntry
        {
            NoradId = noradId,
            AosUtc = PassUtc.Normalize(aosUtc)
        });
        return list;
    }

    /// <summary>Schedules an EME planner Moon window for pre-AOS reminders.</summary>
    public static List<ScheduledPassEntry> EnsureEmeWindowScheduled(
        IReadOnlyList<ScheduledPassEntry> scheduled,
        DateTime aosUtc,
        DateTime losUtc,
        string displayName)
    {
        if (losUtc <= aosUtc)
            return scheduled.Count == 0 ? [] : new List<ScheduledPassEntry>(scheduled);

        var aos = PassUtc.Normalize(aosUtc);
        if (IsScheduled(scheduled, MoonWindows.MoonId, aos))
            return scheduled.Count == 0 ? [] : new List<ScheduledPassEntry>(scheduled);

        var list = new List<ScheduledPassEntry>(scheduled.Count + 1);
        foreach (var entry in scheduled)
            list.Add(entry);

        list.Add(new ScheduledPassEntry
        {
            NoradId = MoonWindows.MoonId,
            AosUtc = aos,
            LosUtc = PassUtc.Normalize(losUtc),
            DisplayName = displayName
        });
        return list;
    }

    public static List<ScheduledPassEntry> ToggleEmeWindow(
        IReadOnlyList<ScheduledPassEntry> scheduled,
        DateTime aosUtc,
        DateTime? losUtc = null,
        string? displayName = null)
    {
        var aos = PassUtc.Normalize(aosUtc);
        var list = new List<ScheduledPassEntry>(scheduled.Count + 1);
        var removed = false;
        foreach (var entry in scheduled)
        {
            if (!removed
                && string.Equals(entry.NoradId, MoonWindows.MoonId, StringComparison.OrdinalIgnoreCase)
                && Abs(PassUtc.Normalize(entry.AosUtc) - aos) <= AosMatchTolerance)
            {
                removed = true;
                continue;
            }

            list.Add(entry);
        }

        if (!removed && losUtc is DateTime los && los > aos)
        {
            list.Add(new ScheduledPassEntry
            {
                NoradId = MoonWindows.MoonId,
                AosUtc = aos,
                LosUtc = PassUtc.Normalize(los),
                DisplayName = displayName
            });
        }

        return list;
    }

    private static PassInfo BuildSyntheticMoonPass(ScheduledPassEntry entry, DateTime losUtc) =>
        new()
        {
            SatelliteName = string.IsNullOrWhiteSpace(entry.DisplayName)
                ? "Moon (EME)"
                : entry.DisplayName!,
            NoradId = MoonWindows.MoonId,
            AosUtc = PassUtc.Normalize(entry.AosUtc),
            LosUtc = PassUtc.Normalize(losUtc),
            MaxElevationUtc = PassUtc.Normalize(entry.AosUtc),
            Body = CelestialBodyKind.Moon
        };

    /// <summary>
    /// Moon windows are not satellite passes, so the usual rematch would drop them or strip the end time
    /// the reminder needs. Keep the stored window until it has set.
    /// </summary>
    private static bool TryKeepEmeWindow(
        ScheduledPassEntry entry,
        DateTime entryAos,
        DateTime now,
        HashSet<string> seen,
        List<ScheduledPassEntry> result)
    {
        if (!string.Equals(entry.NoradId, MoonWindows.MoonId, StringComparison.OrdinalIgnoreCase)
            || entry.LosUtc is not DateTime rawLos)
            return false;

        var los = PassUtc.Normalize(rawLos);
        if (los <= entryAos || now > los)
            return true;

        if (seen.Add(AlertKey(entry.NoradId, entryAos)))
        {
            result.Add(new ScheduledPassEntry
            {
                NoradId = entry.NoradId,
                AosUtc = entryAos,
                LosUtc = los,
                DisplayName = entry.DisplayName
            });
        }

        return true;
    }

    private static DateTime RoundToMinute(DateTime utc) =>
        new(utc.Year, utc.Month, utc.Day, utc.Hour, utc.Minute, 0, DateTimeKind.Utc);

    private static TimeSpan Abs(TimeSpan value) => value < TimeSpan.Zero ? -value : value;
}
