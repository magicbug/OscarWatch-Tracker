namespace OscarWatch.Core.Services;

public interface IN3fjpTcpClient
{
    /// <summary>Connects, sends one API command, and returns the reply text.</summary>
    Task<string> SendAsync(string host, int port, string command, CancellationToken cancellationToken = default);
}
