namespace OscarWatch.Core.Services;

public interface IDxKeeperTcpClient
{
    /// <summary>Opens the DXKeeper TCP port and closes it. Does not send a QSO.</summary>
    Task ConnectAsync(string host, int port, CancellationToken cancellationToken = default);

    /// <summary>Connects, writes one directive, and closes.</summary>
    Task SendAsync(string host, int port, string message, CancellationToken cancellationToken = default);
}
