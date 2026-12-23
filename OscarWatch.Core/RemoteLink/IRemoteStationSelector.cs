namespace OscarWatch.Core.RemoteLink;

/// <summary>Desktop station focus, supplied by the main tracker.</summary>
public interface IRemoteStationSelector
{
    IReadOnlyList<RemoteLinkSatellite> ListSatellites();

    bool TryFocusSatellite(string noradId);
}
