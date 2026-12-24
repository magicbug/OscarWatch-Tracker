using OscarWatch.Core.RemoteLink;

namespace OscarWatch.RemoteLink;

/// <summary>
/// Narrow adapter between Remote Link and OscarWatch Terminal.
/// Implementations must not expose sockets.
/// </summary>
public interface IRemoteTerminalConsole
{
    void HoldRemoteSession();

    void ReleaseRemoteSession(bool haltRemoteTransmit);

    void RefreshProfile();

    RemoteLinkTerminalState ReadState();

    IReadOnlyList<RemoteLinkTerminalMessage> ReadMessages();

    IReadOnlyList<RemoteLinkTerminalStation> ReadStations();

    bool TryReadSpectrum(Span<float> binsDb);

    RemoteLinkResult Connect();

    Task<RemoteLinkResult> DisconnectAsync();

    Task<RemoteLinkResult> SendAsync(string? to, string text, CancellationToken cancellationToken = default);

    Task<RemoteLinkResult> SendMacroAsync(int index, string? to, CancellationToken cancellationToken = default);

    Task<RemoteLinkResult> SendPositionAsync(CancellationToken cancellationToken = default);

    Task<RemoteLinkResult> LogCallAsync(string call);

    RemoteLinkResult SetFormat(string format);

    RemoteLinkResult SetTxDelay(int seconds);

    RemoteLinkResult Halt();
}
