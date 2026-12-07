using OscarWatch.Core.Display;
using OscarWatch.Core.Models;

namespace OscarWatch.Core.Services;

/// <summary>Sidebar pass list helpers: keep in-progress rows across refresh and match recording badges.</summary>
public static class PassSidebarMerge
{
    /// <summary>
    /// Recording may start slightly before listed AOS when elevation thresholds and the
    /// coarse pass predictor disagree by a few seconds.
    /// </summary>
    public static readonly TimeSpan RecordingEarlyStartGrace = TimeSpan.FromMinutes(2);

    /// <summary>
    /// Passes the sidebar and timeline should show: AOS inside the tracking prediction window,
    /// and at least the upcoming-pass minimum duration.
    /// </summary>
    public static IReadOnlyList<PassInfo> WithinPredictionWindow(
        IReadOnlyList<PassInfo> passes,
        DateTime utcNow,
        int predictionHours,
        int minimumDurationMinutes)
    {
        var end = PassUtc.Normalize(utcNow).AddHours(Math.Max(0, predictionHours));
        var minDuration = TimeSpan.FromMinutes(Math.Max(0, minimumDurationMinutes));
        return passes
            .Where(p => PassUtc.Normalize(p.AosUtc) < end && p.Duration >= minDuration)
            .ToList();
    }

    public const int DefaultMaxSidebarSatellitePasses = 50;

    /// <summary>
    /// Caps satellite rows to <paramref name="maxSatellitePasses"/> while keeping every celestial entry (Moon rise
    /// and set) inside the prediction window so dense LEO schedules never push the Moon off the list.
    /// </summary>
    public static IReadOnlyList<PassInfo> SelectForSidebar(
        IReadOnlyList<PassInfo> passes,
        int maxSatellitePasses = DefaultMaxSidebarSatellitePasses)
    {
        if (passes.Count == 0)
            return passes;

        var limit = Math.Max(0, maxSatellitePasses);
        var result = new List<PassInfo>(Math.Min(passes.Count, limit + 4));
        var satCount = 0;
        for (var i = 0; i < passes.Count; i++)
        {
            var p = passes[i];
            if (p.IsCelestialBody)
            {
                result.Add(p);
            }
            else if (satCount < limit)
            {
                result.Add(p);
                satCount++;
            }
        }

        return result;
    }

    /// <summary>
    /// Satellite passes and Moon rise and set entries as one list, earliest first. Entries that start at
    /// the same time keep the satellite first.
    /// </summary>
    public static IReadOnlyList<PassInfo> WithCelestialBodies(
        IReadOnlyList<PassInfo> satellitePasses,
        IReadOnlyList<PassInfo> celestialPasses)
    {
        if (celestialPasses.Count == 0)
            return satellitePasses;
        return satellitePasses
            .Concat(celestialPasses)
            .OrderBy(p => PassUtc.Normalize(p.AosUtc))
            .ToList();
    }

    /// <summary>
    /// Re-adds passes that are still in progress when the predictor omits them (e.g. elevation dipped
    /// below the list threshold before the next 15-minute refresh).
    /// </summary>
    public static IReadOnlyList<PassInfo> MergeInProgressPasses(
        IReadOnlyList<PassInfo> predicted,
        IReadOnlyList<PassInfo> inProgressToRetain,
        DateTime utcNow)
    {
        if (inProgressToRetain.Count == 0)
            return predicted;

        var now = PassUtc.Normalize(utcNow);
        var merged = predicted.ToList();
        var changed = false;
        foreach (var pass in inProgressToRetain)
        {
            var aos = PassUtc.Normalize(pass.AosUtc);
            var los = PassUtc.Normalize(pass.LosUtc);
            if (aos > now || los <= now)
                continue;

            var overlapIndex = merged.FindIndex(p => PassesOverlap(p, pass));
            if (overlapIndex >= 0)
            {
                if (aos < PassUtc.Normalize(merged[overlapIndex].AosUtc))
                {
                    merged[overlapIndex] = PreferEarlierAos(merged[overlapIndex], pass);
                    changed = true;
                }

                continue;
            }

            merged.Add(pass);
            changed = true;
        }

        return !changed
            ? predicted
            : merged.OrderBy(p => p.AosUtc).ToList();
    }

    /// <summary>
    /// Picks the list row that owns an active recording. Never attaches to a future pass once recording
    /// has already started (except a short pre-AOS grace for the pass being recorded).
    /// </summary>
    public static PassInfo? FindPassForRecording(
        IReadOnlyList<PassInfo> passes,
        string noradId,
        DateTime utcNow,
        DateTime? recordingStartedUtc)
    {
        var now = PassUtc.Normalize(utcNow);
        var rows = passes
            .Where(p => string.Equals(p.NoradId, noradId, StringComparison.Ordinal))
            .OrderBy(p => p.AosUtc)
            .ToList();

        if (rows.Count == 0)
            return null;

        var inProgress = rows.LastOrDefault(p =>
        {
            var aos = PassUtc.Normalize(p.AosUtc);
            var los = PassUtc.Normalize(p.LosUtc);
            return now >= aos && now <= los;
        });
        if (inProgress is not null)
            return inProgress;

        if (recordingStartedUtc is { } startedRaw)
        {
            var started = PassUtc.Normalize(startedRaw);
            var atStart = rows.LastOrDefault(p =>
            {
                var aos = PassUtc.Normalize(p.AosUtc);
                var los = PassUtc.Normalize(p.LosUtc);
                return started >= aos - RecordingEarlyStartGrace && started <= los;
            });
            if (atStart is not null)
                return atStart;

            return null;
        }

        return rows.FirstOrDefault(p => now < PassUtc.Normalize(p.LosUtc));
    }

    /// <summary>
    /// Whether the sidebar row should show the REC badge while a pass recording is active.
    /// Matches the bound list row (<see cref="FindPassForRecording"/>) or any in-progress row
    /// that was active when recording started (covers AOS drift after pass-list refresh).
    /// </summary>
    public static bool IsPassRecordingTarget(
        PassInfo pass,
        string? recordingNoradId,
        DateTime? recordingPassAosUtc,
        DateTime? recordingStartedUtc,
        DateTime utcNow,
        bool isRecording)
    {
        if (!isRecording
            || string.IsNullOrEmpty(recordingNoradId)
            || !string.Equals(pass.NoradId, recordingNoradId, StringComparison.Ordinal))
            return false;

        var now = PassUtc.Normalize(utcNow);
        var aos = PassUtc.Normalize(pass.AosUtc);
        var los = PassUtc.Normalize(pass.LosUtc);

        // Still show REC in the short pre-AOS window when capture already started.
        if (now > los || now < aos - RecordingEarlyStartGrace)
            return false;

        if (recordingPassAosUtc is not null && pass.AosUtc == recordingPassAosUtc)
            return true;

        if (recordingPassAosUtc is not null
            && PassUtc.Normalize(recordingPassAosUtc.Value) == aos)
            return true;

        return recordingStartedUtc is { } startedRaw
            && PassUtc.Normalize(startedRaw) >= aos - RecordingEarlyStartGrace
            && PassUtc.Normalize(startedRaw) <= los;
    }

    private static bool PassesOverlap(PassInfo a, PassInfo b) =>
        string.Equals(a.NoradId, b.NoradId, StringComparison.Ordinal)
        && a.AosUtc <= b.LosUtc
        && b.AosUtc <= a.LosUtc;

    private static PassInfo PreferEarlierAos(PassInfo current, PassInfo earlier)
    {
        var maxEl = Math.Max(current.MaxElevationDeg, earlier.MaxElevationDeg);
        var maxElUtc = earlier.MaxElevationDeg >= current.MaxElevationDeg
            ? earlier.MaxElevationUtc
            : current.MaxElevationUtc;

        return new PassInfo
        {
            SatelliteName = current.SatelliteName,
            NoradId = current.NoradId,
            PaletteIndex = current.PaletteIndex,
            AosUtc = earlier.AosUtc,
            LosUtc = current.LosUtc,
            MaxElevationDeg = maxEl,
            MaxElevationUtc = maxElUtc,
            AosAzimuthDeg = earlier.AosAzimuthDeg,
            LosAzimuthDeg = current.LosAzimuthDeg
        };
    }
}
