namespace OscarWatch.Core.RemoteLink;

/// <summary>Desktop station focus, supplied by the main tracker.</summary>
public interface IRemoteStationSelector
{
    IReadOnlyList<RemoteLinkSatellite> ListSatellites();

    bool TryFocusSatellite(string noradId);

    RemoteLinkStationHealth ReadHealth();

    /// <summary>Turn Tracker standby on or off. Returns false when standby could not be changed.</summary>
    bool TrySetStandby(bool enabled);

    /// <summary>Current Upcoming Passes Auto tracking state.</summary>
    RemoteLinkAutoPassState ReadAutoPass();

    /// <summary>Turn Upcoming Passes Auto tracking on or off.</summary>
    bool TrySetAutoPassTracking(bool enabled);

    /// <summary>Star or unstar a satellite for Auto tracking.</summary>
    RemoteLinkStarResult TrySetAutoPassStar(string noradId, bool starred);

    /// <summary>
    /// Schedule or unschedule the pass for <paramref name="noradId"/>.
    /// When <paramref name="aosUtc"/> is null, the next pass of that satellite is used.
    /// </summary>
    RemoteLinkScheduleResult TrySetPassScheduled(string noradId, DateTime? aosUtc, bool scheduled);

    /// <summary>Enter or leave Track Moon. Returns false when the mode could not be changed.</summary>
    bool TrySetMoonMode(bool enabled);

    /// <summary>
    /// Submit an OscarWatch.org status report for the focused satellite and mode.
    /// <paramref name="status"/> is <c>on</c>, <c>off</c>, or <c>telemetryOnly</c>.
    /// A null return means the report was accepted. Otherwise the string is the failure message.
    /// </summary>
    Task<string?> ReportSatelliteStatusAsync(string status);

    /// <summary>Key or unkey frequency-panel CAT PTT.</summary>
    RemoteLinkPttResult TrySetFrequencyPanelPtt(bool keyed);

    /// <summary>Unkey frequency-panel PTT if it is keyed.</summary>
    void ReleaseFrequencyPanelPtt();
}

public enum RemoteLinkPttResult
{
    Ok,
    Unavailable,
    Blocked
}

public enum RemoteLinkScheduleResult
{
    Ok,
    SatelliteNotFound,
    PassNotFound,
    NotSchedulable
}

public enum RemoteLinkStarResult
{
    Ok,
    SatelliteNotFound,
    NotStarable
}

public sealed class RemoteLinkAutoPassState
{
    public bool Enabled { get; init; }
    public bool Hold { get; init; }
    public string HoldNoradId { get; init; } = "";
}

public sealed class RemoteLinkStationHealth
{
    public bool RigEnabled { get; init; }
    public bool RigConnected { get; init; }
    public bool CatPaused { get; init; }
    public bool RotatorEnabled { get; init; }
    public bool RotatorConnected { get; init; }
}
