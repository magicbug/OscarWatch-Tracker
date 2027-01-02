using System.Net;
using System.Net.Sockets;
using System.Text;
using OscarWatch.Core.N3fjp;
using OscarWatch.Core.Services;

namespace OscarWatch.N3fjp;

/// <summary>Sends one N3FJP API command and reads until a complete reply or timeout. Prefers IPv4.</summary>
public sealed class N3fjpTcpClient : IN3fjpTcpClient
{
    public static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(2);
    public static readonly TimeSpan ReplyTimeout = TimeSpan.FromSeconds(3);
    public static readonly TimeSpan RetryDelay = TimeSpan.FromMilliseconds(200);

    public Task<string> SendAsync(string host, int port, string command, CancellationToken cancellationToken = default) =>
        SendCoreAsync(host, port, command, cancellationToken);

    private static async Task<string> SendCoreAsync(
        string host,
        int port,
        string command,
        CancellationToken cancellationToken)
    {
        try
        {
            return await SendOnceAsync(host, port, command, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is SocketException or IOException or TimeoutException)
        {
            await Task.Delay(RetryDelay, cancellationToken).ConfigureAwait(false);
            return await SendOnceAsync(host, port, command, cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task<string> SendOnceAsync(
        string host,
        int port,
        string command,
        CancellationToken cancellationToken)
    {
        var address = await ResolveAsync(host, cancellationToken).ConfigureAwait(false);
        using var client = new TcpClient(address.AddressFamily);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(ConnectTimeout + ReplyTimeout);
        await client.ConnectAsync(address, port, timeout.Token).ConfigureAwait(false);

        await using var stream = client.GetStream();
        var bytes = Encoding.UTF8.GetBytes(command ?? "");
        await stream.WriteAsync(bytes, timeout.Token).ConfigureAwait(false);
        await stream.FlushAsync(timeout.Token).ConfigureAwait(false);

        return await ReadReplyAsync(stream, timeout.Token).ConfigureAwait(false);
    }

    private static async Task<string> ReadReplyAsync(NetworkStream stream, CancellationToken cancellationToken)
    {
        var buffer = new byte[1024];
        var text = new StringBuilder();
        while (!cancellationToken.IsCancellationRequested)
        {
            var read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (read <= 0)
                break;

            text.Append(Encoding.UTF8.GetString(buffer, 0, read));
            var blocks = N3fjpApiParser.ExtractBlocks(text.ToString(), out _);
            if (blocks.Count > 0)
                return text.ToString();
        }

        if (text.Length == 0)
            throw new TimeoutException("N3FJP did not answer.");

        return text.ToString();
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
