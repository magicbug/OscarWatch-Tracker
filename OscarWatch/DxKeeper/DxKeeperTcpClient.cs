using System.Net;
using System.Net.Sockets;
using System.Text;
using OscarWatch.Core.Services;

namespace OscarWatch.DxKeeper;

/// <summary>Sends one DXKeeper TCP directive. Prefers IPv4 when a name has both kinds of address.</summary>
public sealed class DxKeeperTcpClient : IDxKeeperTcpClient
{
    public static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(2);
    public static readonly TimeSpan RetryDelay = TimeSpan.FromMilliseconds(200);

    public Task ConnectAsync(string host, int port, CancellationToken cancellationToken = default) =>
        ConnectCoreAsync(host, port, message: null, cancellationToken);

    public Task SendAsync(string host, int port, string message, CancellationToken cancellationToken = default) =>
        ConnectCoreAsync(host, port, message, cancellationToken);

    private static async Task ConnectCoreAsync(
        string host,
        int port,
        string? message,
        CancellationToken cancellationToken)
    {
        try
        {
            await ConnectOnceAsync(host, port, message, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is SocketException or IOException or TimeoutException)
        {
            await Task.Delay(RetryDelay, cancellationToken).ConfigureAwait(false);
            await ConnectOnceAsync(host, port, message, cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task ConnectOnceAsync(
        string host,
        int port,
        string? message,
        CancellationToken cancellationToken)
    {
        var address = await ResolveAsync(host, cancellationToken).ConfigureAwait(false);
        using var client = new TcpClient(address.AddressFamily);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(ConnectTimeout);
        await client.ConnectAsync(address, port, timeout.Token).ConfigureAwait(false);

        if (message is null)
            return;

        var bytes = Encoding.UTF8.GetBytes(message);
        await using var stream = client.GetStream();
        await stream.WriteAsync(bytes, timeout.Token).ConfigureAwait(false);
        await stream.FlushAsync(timeout.Token).ConfigureAwait(false);
    }

    private static async Task<IPAddress> ResolveAsync(string host, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(host))
            throw new ArgumentException("A server address is required.", nameof(host));

        if (IPAddress.TryParse(host.Trim(), out var literal))
            return literal;

        var addresses = await Dns.GetHostAddressesAsync(host.Trim(), cancellationToken).ConfigureAwait(false);
        var v4 = addresses.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);
        if (v4 is not null)
            return v4;

        if (addresses.Length == 0)
            throw new SocketException((int)SocketError.HostNotFound);

        return addresses[0];
    }
}
