using OscarWatch.Core.Models;

namespace OscarWatch.Core.Services;

public interface IRemoteLinkService
{
    event Action? StateChanged;

    bool IsListening { get; }

    int ClientCount { get; }

    string? LastError { get; }

    void ApplySettings(RemoteLinkSettings settings);

    void AttachStationSelector(OscarWatch.Core.RemoteLink.IRemoteStationSelector selector);

    void PublishPassAlert(PassInfo pass, DateTime utcNow);

    Task<bool> TestBindAsync(RemoteLinkSettings settings, CancellationToken cancellationToken = default);

    Task StopAsync();
}
