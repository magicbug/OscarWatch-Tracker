using System.Net.Sockets;
using System.Text;
using OscarWatch.Core.Models;
using OscarWatch.Diagnostics;

namespace OscarWatch.Rotator;

/// <summary>
/// TCP client for the Hamlib <c>rotctld</c> text protocol (and compatible network adaptors
/// such as the G-5500 Hamlib Adaptor on port 4533).
/// </summary>
internal sealed class RotCtlTcpClient : IDisposable
{
    private const int DefaultCommandTimeoutMs = 1500;
    private const int DefaultConnectTimeoutMs = 3000;
    private const int StopOnCloseTimeoutMs = 750;
    private const int QuitWriteTimeoutMs = 250;

    private readonly string _host;
    private readonly int _port;
    private readonly int _commandTimeoutMs;
    private readonly int _connectTimeoutMs;
    private readonly object _gate = new();
    private readonly byte[] _readBuffer = new byte[256];
    private readonly StringBuilder _rxBuffer = new();
    private TcpClient? _client;
    private NetworkStream? _stream;

    public RotCtlTcpClient(string host, int port, int commandTimeoutMs = DefaultCommandTimeoutMs)
    {
        _host = string.IsNullOrWhiteSpace(host) ? RotatorSettings.DefaultNetworkHost : host.Trim();
        _port = port > 0 ? port : RotatorSettings.DefaultRotCtlNetworkPort;
        _commandTimeoutMs = commandTimeoutMs > 0 ? commandTimeoutMs : DefaultCommandTimeoutMs;
        _connectTimeoutMs = Math.Max(_commandTimeoutMs, DefaultConnectTimeoutMs);
    }

    public string EndpointDisplay => $"{_host}:{_port}";

    public bool IsConnected
    {
        get
        {
            lock (_gate)
                return _client?.Connected == true && _stream is not null;
        }
    }

    public void Open()
    {
        lock (_gate)
        {
            DisconnectUnlocked(sendQuit: false);
            try
            {
                ConnectUnlocked();
                Trace("OPEN", "Opened");
            }
            catch (Exception ex)
            {
                Trace("ERROR", $"Open failed: {ex.GetType().Name}: {ex.Message}");
                throw;
            }
        }
    }

    /// <summary>Sends an idempotent command expecting an <c>RPRT &lt;code&gt;</c> reply (e.g. <c>S</c>).</summary>
    public string SendExpectReport(string command) =>
        SendWithSingleReconnect(command, RotCtlCodec.HasCompleteReportReply);

    /// <summary>
    /// Sends a motion command (<c>P</c>) once without blindly resending it if the connection
    /// drops while waiting for <c>RPRT</c>. On failure the socket is closed cleanly and the caller
    /// can reconnect and poll position before deciding whether another move is needed.
    /// </summary>
    public string SendMoveOnce(string command)
    {
        lock (_gate)
        {
            if (_client?.Connected != true || _stream is null || IsPeerClosedUnlocked())
            {
                DisconnectUnlocked(sendQuit: false);
                ConnectUnlocked();
            }

            try
            {
                return TransactUnlocked(command, RotCtlCodec.HasCompleteReportReply);
            }
            catch
            {
                DisconnectUnlocked(sendQuit: false);
                throw;
            }
        }
    }

    private bool IsPeerClosedUnlocked()
    {
        var socket = _client?.Client;
        if (socket is null)
            return true;
        try
        {
            return socket.Poll(0, SelectMode.SelectRead) && socket.Available == 0;
        }
        catch
        {
            return true;
        }
    }

    /// <summary>Sends a <c>p</c> position query expecting two coordinate lines (or an <c>RPRT</c> error).</summary>
    public string SendExpectPosition(string command) =>
        SendWithSingleReconnect(command, RotCtlCodec.HasCompletePositionReply);

    public void Dispose() => Close(sendStop: false);

    /// <summary>
    /// Closes the TCP connection. When <paramref name="sendStop"/> is true and the socket is
    /// currently connected, sends a best-effort <c>S\n</c> stop command before <c>q\n</c> so
    /// controllers such as the G-5500 Hamlib Adaptor halt any in-progress slew on disconnect.
    /// </summary>
    public void Close(bool sendStop)
    {
        lock (_gate)
        {
            if (sendStop && _client?.Connected == true && _stream is not null)
                SendBestEffortStopUnlocked();

            if (_client is not null || _stream is not null)
                Trace("CLOSE", "Closed");
            DisconnectUnlocked(sendQuit: true);
        }
    }

    private string SendWithSingleReconnect(string command, Func<string, bool> isComplete)
    {
        lock (_gate)
        {
            var wasConnected = _client?.Connected == true && _stream is not null;
            if (!wasConnected)
            {
                DisconnectUnlocked(sendQuit: false);
                ConnectUnlocked();
            }

            try
            {
                return TransactUnlocked(command, isComplete);
            }
            catch (Exception ex) when (wasConnected && ex is IOException or SocketException)
            {
                // Some embedded rotctld servers (e.g. g5500-hamlib-adaptor's 60 s idle timeout)
                // close an idle TCP socket cleanly. Reconnect once transparently before failing.
                Trace("RECONN", $"Stale connection ({ex.GetType().Name}); reconnecting once");
                DisconnectUnlocked(sendQuit: false);
                try
                {
                    ConnectUnlocked();
                    return TransactUnlocked(command, isComplete);
                }
                catch
                {
                    DisconnectUnlocked(sendQuit: false);
                    throw;
                }
            }
            catch
            {
                DisconnectUnlocked(sendQuit: false);
                throw;
            }
        }
    }

    private string TransactUnlocked(string command, Func<string, bool> isComplete)
    {
        DrainPendingBytesUnlocked();

        var bytes = Encoding.ASCII.GetBytes(command);
        _stream!.Write(bytes, 0, bytes.Length);
        _stream.Flush();

        if (RotatorTrace.IsActive)
            Trace("TX", RotatorTrace.DescribeText(command));

        var reply = ReadResponseUnlocked(isComplete);

        if (RotatorTrace.IsActive)
            Trace("RX", RotatorTrace.DescribeText(reply));

        return reply;
    }

    private void DrainPendingBytesUnlocked()
    {
        _rxBuffer.Clear();
        if (_stream is null || !_stream.CanRead)
            return;

        try
        {
            var staleText = RotatorTrace.IsActive ? new StringBuilder() : null;
            while (_stream.DataAvailable)
            {
                var read = _stream.Read(_readBuffer, 0, _readBuffer.Length);
                if (read <= 0)
                    break;

                if (staleText is not null)
                    AppendAsciiWithoutNuls(staleText, _readBuffer, read);
            }

            if (staleText is { Length: > 0 })
                Trace("STALE", RotatorTrace.DescribeText(staleText.ToString()));
        }
        catch
        {
            // Ignore drain errors; the subsequent write/read will detect a broken socket.
        }
    }

    private string ReadResponseUnlocked(Func<string, bool> isComplete)
    {
        if (_stream is null)
            throw new IOException($"rotctld socket to {EndpointDisplay} is not connected.");

        _rxBuffer.Clear();
        var savedTimeout = _stream.ReadTimeout;
        var deadline = DateTime.UtcNow.AddMilliseconds(_commandTimeoutMs);

        try
        {
            while (DateTime.UtcNow < deadline)
            {
                var remainingMs = (int)Math.Max(1, (deadline - DateTime.UtcNow).TotalMilliseconds);
                _stream.ReadTimeout = remainingMs;

                int read;
                try
                {
                    read = _stream.Read(_readBuffer, 0, _readBuffer.Length);
                }
                catch (IOException ex) when (ex.InnerException is SocketException
                {
                    SocketErrorCode: SocketError.TimedOut or SocketError.WouldBlock or SocketError.TryAgain
                })
                {
                    break;
                }

                if (read <= 0)
                {
                    if (_rxBuffer.Length > 0 && isComplete(_rxBuffer.ToString()))
                        return _rxBuffer.ToString();

                    throw new IOException($"rotctld peer {EndpointDisplay} closed the connection.");
                }

                var sawNewline = AppendAsciiWithoutNuls(_rxBuffer, _readBuffer, read);
                if (sawNewline)
                {
                    var text = _rxBuffer.ToString();
                    if (isComplete(text))
                        return text;
                }
            }
        }
        finally
        {
            if (_stream is not null)
            {
                try { _stream.ReadTimeout = savedTimeout; } catch { /* ignore */ }
            }
        }

        var partial = _rxBuffer.ToString();
        if (partial.Length > 0 && isComplete(partial))
            return partial;

        Trace("TIMEOUT", $"Timed out waiting for reply (partial: {RotatorTrace.DescribeText(partial)})");
        throw new TimeoutException($"rotctld read from {EndpointDisplay} timed out.");
    }

    private static bool AppendAsciiWithoutNuls(StringBuilder destination, byte[] buffer, int count)
    {
        var sawNewline = false;
        for (var i = 0; i < count; i++)
        {
            var b = buffer[i];
            if (b == 0)
                continue;

            if (b == (byte)'\n')
                sawNewline = true;

            destination.Append((char)b);
        }

        return sawNewline;
    }

    private void ConnectUnlocked()
    {
        _client = new TcpClient { NoDelay = true };
        _client.ReceiveTimeout = _commandTimeoutMs;
        _client.SendTimeout = _commandTimeoutMs;
        ConnectWithTimeout(_client, _host, _port, _connectTimeoutMs);

        _stream = _client.GetStream();
        _stream.ReadTimeout = _commandTimeoutMs;
        _stream.WriteTimeout = _commandTimeoutMs;
        _rxBuffer.Clear();
    }

    private void SendBestEffortStopUnlocked()
    {
        if (_stream is null)
            return;

        try
        {
            _stream.WriteTimeout = StopOnCloseTimeoutMs;
            var stopBytes = Encoding.ASCII.GetBytes(RotCtlCodec.StopCommand);
            _stream.Write(stopBytes, 0, stopBytes.Length);
            _stream.Flush();

            if (RotatorTrace.IsActive)
                Trace("TX", RotatorTrace.DescribeText(RotCtlCodec.StopCommand));

            // Wait briefly for RPRT so embedded servers that parse one command per TCP read
            // (e.g. g5500-hamlib-adaptor) do not coalesce S\n and q\n into a single read.
            _rxBuffer.Clear();
            var deadline = DateTime.UtcNow.AddMilliseconds(StopOnCloseTimeoutMs);
            while (DateTime.UtcNow < deadline)
            {
                var remainingMs = (int)Math.Max(1, (deadline - DateTime.UtcNow).TotalMilliseconds);
                _stream.ReadTimeout = remainingMs;
                var read = _stream.Read(_readBuffer, 0, _readBuffer.Length);
                if (read <= 0)
                    break;
                if (AppendAsciiWithoutNuls(_rxBuffer, _readBuffer, read)
                    && RotCtlCodec.HasCompleteReportReply(_rxBuffer.ToString()))
                    break;
            }
        }
        catch
        {
            // Best-effort stop during teardown; proceed to close the socket regardless.
        }
    }

    private void DisconnectUnlocked(bool sendQuit)
    {
        if (sendQuit && _client?.Connected == true && _stream is not null)
        {
            try
            {
                _stream.WriteTimeout = QuitWriteTimeoutMs;
                var quitBytes = Encoding.ASCII.GetBytes(RotCtlCodec.QuitCommand);
                _stream.Write(quitBytes, 0, quitBytes.Length);
                _stream.Flush();
            }
            catch
            {
                // Best-effort quit so servers with limited socket slots release immediately.
            }
        }

        try { _stream?.Dispose(); } catch { /* ignore */ }
        try { _client?.Dispose(); } catch { /* ignore */ }
        _stream = null;
        _client = null;
        _rxBuffer.Clear();
    }

    private void Trace(string tag, string message)
    {
        if (RotatorTrace.IsActive)
            RotatorTrace.Write(tag, $"[{EndpointDisplay}] {message}");
    }

    private static void ConnectWithTimeout(TcpClient client, string host, int port, int timeoutMs)
    {
        using var cts = new CancellationTokenSource(timeoutMs);
        try
        {
            client.ConnectAsync(host, port, cts.Token).GetAwaiter().GetResult();
        }
        catch (OperationCanceledException)
        {
            throw new TimeoutException($"rotctld connect to {host}:{port} timed out.");
        }
    }
}
