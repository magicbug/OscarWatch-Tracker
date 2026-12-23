using OscarWatch.Core.Display;
using OscarWatch.Core.Models;
using OscarWatch.Core.Services;

namespace OscarWatch.Core.RemoteLink;

/// <summary>Builds Remote Link pass alerts and the next pass shown on each satellite.</summary>
public static class RemoteLinkPasses
{
    public static RemoteLinkMessage BuildAlert(PassInfo pass, DateTime utcNow)
    {
        ArgumentNullException.ThrowIfNull(pass);

        var now = PassUtc.Normalize(utcNow);
        var aos = PassUtc.Normalize(pass.AosUtc);
        var seconds = (int)Math.Floor((aos - now).TotalSeconds);
        return new RemoteLinkMessage
        {
            Type = RemoteLinkProtocol.Types.PassAlert,
            TimestampUtc = RemoteLinkProtocol.FormatUtc(now),
            Pass = new RemoteLinkPassAlert
            {
                Satellite = new RemoteLinkPassSatellite
                {
                    Name = (pass.SatelliteName ?? "").Trim(),
                    NoradId = (pass.NoradId ?? "").Trim()
                },
                AosUtc = RemoteLinkProtocol.FormatUtc(aos),
                LosUtc = RemoteLinkProtocol.FormatUtc(PassUtc.Normalize(pass.LosUtc)),
                MaxElevationDeg = pass.MaxElevationDeg,
                SecondsUntilAos = Math.Max(0, seconds)
            }
        };
    }

    /// <summary>
    /// For each NORAD id, the pass in progress, or otherwise the earliest pass that has not ended.
    /// </summary>
    public static Dictionary<string, RemoteLinkPass> NextBySatellite(
        IEnumerable<PassInfo> passes,
        DateTime utcNow,
        IReadOnlyList<ScheduledPassEntry>? scheduled)
    {
        var now = PassUtc.Normalize(utcNow);
        var chosen = new Dictionary<string, PassInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var pass in passes)
        {
            if (pass is null || string.IsNullOrWhiteSpace(pass.NoradId))
                continue;
            var los = PassUtc.Normalize(pass.LosUtc);
            if (los <= now)
                continue;

            var id = pass.NoradId.Trim();
            if (!chosen.TryGetValue(id, out var current) || IsEarlier(pass, current, now))
                chosen[id] = pass;
        }

        var result = new Dictionary<string, RemoteLinkPass>(StringComparer.OrdinalIgnoreCase);
        foreach (var (id, pass) in chosen)
            result[id] = ToNextPass(pass, now, scheduled);
        return result;
    }

    /// <summary>
    /// The pass for <paramref name="noradId"/> whose AOS matches <paramref name="aosUtc"/>,
    /// or the next pass when <paramref name="aosUtc"/> is null.
    /// </summary>
    public static PassInfo? FindPass(IEnumerable<PassInfo> passes, string noradId, DateTime? aosUtc, DateTime utcNow)
    {
        var now = PassUtc.Normalize(utcNow);
        PassInfo? chosen = null;
        foreach (var pass in passes)
        {
            if (pass is null || !string.Equals((pass.NoradId ?? "").Trim(), noradId.Trim(), StringComparison.OrdinalIgnoreCase))
                continue;
            if (PassUtc.Normalize(pass.LosUtc) <= now)
                continue;

            if (aosUtc is DateTime wanted)
            {
                var delta = PassUtc.Normalize(pass.AosUtc) - PassUtc.Normalize(wanted);
                if (delta.Duration() > ScheduledPassReminder.AosMatchTolerance)
                    continue;
            }

            if (chosen is null || IsEarlier(pass, chosen, now))
                chosen = pass;
        }

        return chosen;
    }

    public static RemoteLinkPass ToNextPass(PassInfo pass, DateTime utcNow, IReadOnlyList<ScheduledPassEntry>? scheduled)
    {
        var now = PassUtc.Normalize(utcNow);
        var aos = PassUtc.Normalize(pass.AosUtc);
        var los = PassUtc.Normalize(pass.LosUtc);
        return new RemoteLinkPass
        {
            AosUtc = RemoteLinkProtocol.FormatUtc(aos),
            LosUtc = RemoteLinkProtocol.FormatUtc(los),
            MaxElevationDeg = pass.MaxElevationDeg,
            MaxElevationUtc = RemoteLinkProtocol.FormatUtc(PassUtc.Normalize(pass.MaxElevationUtc)),
            AosAzimuthDeg = pass.AosAzimuthDeg,
            LosAzimuthDeg = pass.LosAzimuthDeg,
            InProgress = aos <= now && now < los,
            Scheduled = scheduled is not null && ScheduledPassReminder.IsScheduled(scheduled, pass.NoradId, aos)
        };
    }

    private static bool IsEarlier(PassInfo candidate, PassInfo current, DateTime now)
    {
        var candidateAos = PassUtc.Normalize(candidate.AosUtc);
        var currentAos = PassUtc.Normalize(current.AosUtc);
        var candidateInProgress = candidateAos <= now;
        var currentInProgress = currentAos <= now;
        if (candidateInProgress != currentInProgress)
            return candidateInProgress;
        return candidateAos < currentAos;
    }
}
