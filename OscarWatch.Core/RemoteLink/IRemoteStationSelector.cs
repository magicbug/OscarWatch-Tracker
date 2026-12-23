namespace OscarWatch.Core.RemoteLink;

/// <summary>Desktop station focus, supplied by the main tracker.</summary>
public interface IRemoteStationSelector
{
    IReadOnlyList<RemoteLinkSatellite> ListSatellites();

    bool TryFocusSatellite(string noradId);

    RemoteLinkStationHealth ReadHealth();

    /// <summary>Turn Tracker standby on or off. Returns false when standby could not be changed.</summary>
    bool TrySetStandby(bool enabled);

    /// <summary>
    /// Schedule or unschedule the pass for <paramref name="noradId"/>.
    /// When <paramref name="aosUtc"/> is null, the next pass of that satellite is used.
    /// </summary>
    RemoteLinkScheduleResult TrySetPassScheduled(string noradId, DateTime? aosUtc, bool scheduled);
}

public enum RemoteLinkScheduleResult
{
    Ok,
    SatelliteNotFound,
    PassNotFound,
    NotSchedulable
}

public sealed class RemoteLinkStationHealth
{
    public bool RigEnabled { get; init; }
    public bool RigConnected { get; init; }
    public bool CatPaused { get; init; }
    public bool RotatorEnabled { get; init; }
    public bool RotatorConnected { get; init; }
}
