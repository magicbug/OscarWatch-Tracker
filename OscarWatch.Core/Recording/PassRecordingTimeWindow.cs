namespace OscarWatch.Core.Recording;

public sealed record PassRecordingTimeWindow(
    DateTime FromUtcInclusive,
    DateTime ToUtcExclusive,
    bool HasSidecar,
    bool AlignmentApproximate);

public static class PassRecordingTimeAlignment
{
    /// <summary>
    /// Builds the UTC window used to match QSOs and place markers on the timeline.
    /// With a sidecar, uses first/last sample times. Without one, uses the file-name minute
    /// through minute + duration (markers can be up to about a minute early).
    /// </summary>
    public static PassRecordingTimeWindow Resolve(
        PassRecordingSidecar? sidecar,
        DateTime? fileNameUtcMinute,
        TimeSpan audioDuration)
    {
        var duration = audioDuration < TimeSpan.Zero ? TimeSpan.Zero : audioDuration;

        if (sidecar is not null && sidecar.FirstSampleUtc != default)
        {
            var from = sidecar.FirstSampleUtc.ToUniversalTime();
            var to = sidecar.LastSampleUtc?.ToUniversalTime() ?? from.Add(duration);
            if (to <= from)
                to = from.Add(duration);
            if (to <= from)
                to = from.AddSeconds(1);
            return new PassRecordingTimeWindow(from, to, HasSidecar: true, AlignmentApproximate: false);
        }

        var stamp = fileNameUtcMinute?.ToUniversalTime()
            ?? DateTime.UtcNow;
        // Truncate to the minute so QSO matching covers the whole stamp minute.
        stamp = new DateTime(stamp.Year, stamp.Month, stamp.Day, stamp.Hour, stamp.Minute, 0, DateTimeKind.Utc);
        var end = stamp.Add(duration);
        if (end <= stamp)
            end = stamp.AddSeconds(1);
        return new PassRecordingTimeWindow(stamp, end, HasSidecar: false, AlignmentApproximate: true);
    }

    /// <summary>
    /// Seconds from the start of the audio file for a wall-clock UTC instant.
    /// Null when the instant falls outside the playable span (except predicted AOS before start).
    /// </summary>
    public static double? SecondsFromStart(PassRecordingTimeWindow window, DateTime utc, bool allowBeforeStart = false)
    {
        var instant = utc.ToUniversalTime();
        if (instant < window.FromUtcInclusive)
            return allowBeforeStart ? (instant - window.FromUtcInclusive).TotalSeconds : null;
        if (instant >= window.ToUtcExclusive)
            return null;
        return (instant - window.FromUtcInclusive).TotalSeconds;
    }
}
