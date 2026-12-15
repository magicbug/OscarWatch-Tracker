using System.Globalization;
using System.Net.Sockets;
using OscarWatch.Core.Models;
using Serilog;

namespace OscarWatch.Rotator;

/// <summary>
/// Network rotator driver for the <c>rotctld</c> TCP text protocol (default port 4533):
/// position read (<c>p</c>), move (<c>P</c>), and stop (<c>S</c>).
/// Works with <c>rotctld</c> and compatible network adaptors such as the G-5500 Hamlib Adaptor.
/// </summary>
public sealed class RotCtlTcpRotator : IRotatorDriver
{
    private static readonly ILogger Log = Serilog.Log.ForContext<RotCtlTcpRotator>();

    private readonly RotCtlTcpClient _client;
    private readonly bool _stopOnDispose;

    public RotCtlTcpRotator(string host, int port, int commandTimeoutMs = 1500, bool stopOnDispose = true)
    {
        _client = new RotCtlTcpClient(host, port, commandTimeoutMs);
        _stopOnDispose = stopOnDispose;
    }

    public void Open() => _client.Open();

    public void SetPosition(double azimuthDeg, double elevationDeg, RotatorSettings settings)
    {
        var az = Math.Clamp(azimuthDeg, 0, settings.MaxAzimuthDeg);
        var el = Math.Clamp(elevationDeg, 0, settings.MaxElevationDeg);
        string reply;
        try
        {
            reply = _client.SendMoveOnce(RotCtlCodec.BuildSetPositionCommand(az, el));
        }
        catch (Exception ex) when (ex is IOException or SocketException)
        {
            // A dropped reply after sending P does not mean the move was lost. Reconnect and poll
            // position rather than blindly resending P (which could restart an in-progress slew).
            Log.Warning(
                ex,
                "rotctld SetPosition({Az:F2}, {El:F2}) on {Endpoint} lost connection waiting for reply; polling position",
                az,
                el,
                _client.EndpointDisplay);
            if (TryConfirmPositionAfterDroppedMove(az, el, settings))
                return;
            throw;
        }

        if (!RotCtlCodec.IsReportSuccess(reply))
        {
            var trimmed = reply.Trim();
            Log.Warning(
                "rotctld SetPosition({Az:F2}, {El:F2}) on {Endpoint} rejected: {Reply}",
                az,
                el,
                _client.EndpointDisplay,
                trimmed);
            throw new InvalidOperationException(string.Create(
                CultureInfo.InvariantCulture,
                $"rotctld SetPosition({az:F2}, {el:F2}) on {_client.EndpointDisplay} failed: {trimmed}"));
        }
    }

    public void Stop()
    {
        var reply = _client.SendExpectReport(RotCtlCodec.StopCommand);
        if (!RotCtlCodec.IsReportSuccess(reply))
        {
            var trimmed = reply.Trim();
            Log.Warning(
                "rotctld Stop on {Endpoint} rejected: {Reply}",
                _client.EndpointDisplay,
                trimmed);
            throw new InvalidOperationException(
                $"rotctld Stop on {_client.EndpointDisplay} failed: {trimmed}");
        }
    }

    public (int? Azimuth, int? Elevation) GetPosition()
    {
        var (az, el) = GetPositionDegrees();
        return (az.HasValue ? (int)Math.Round(az.Value) : null,
            el.HasValue ? (int)Math.Round(el.Value) : null);
    }

    public (double? Azimuth, double? Elevation) GetPositionDegrees()
    {
        var reply = _client.SendExpectPosition(RotCtlCodec.GetPositionCommand);
        if (!RotCtlCodec.TryParsePosition(reply, out var az, out var el))
            return (null, null);

        return (az, el);
    }

    public (int? Azimuth, int? Elevation) ProbePosition()
    {
        var (az, el) = ProbePositionDegrees();
        return (az.HasValue ? (int)Math.Round(az.Value) : null,
            el.HasValue ? (int)Math.Round(el.Value) : null);
    }

    public (double? Azimuth, double? Elevation) ProbePositionDegrees()
    {
        string reply;
        try
        {
            reply = _client.SendExpectPosition(RotCtlCodec.GetPositionCommand);
        }
        catch (TimeoutException)
        {
            return (null, null);
        }

        if (RotCtlCodec.TryParseReportCode(reply, out var code) && code != 0)
            throw new RotatorPositionRejectedException($"RPRT {code}");

        if (!RotCtlCodec.TryParsePosition(reply, out var az, out var el))
            return (null, null);

        return (az, el);
    }

    public void Dispose()
    {
        try
        {
            _client.Close(sendStop: _stopOnDispose);
        }
        catch
        {
            // ignore dispose errors
        }
    }

    private bool TryConfirmPositionAfterDroppedMove(double targetAz, double targetEl, RotatorSettings settings)
    {
        try
        {
            var reply = _client.SendExpectPosition(RotCtlCodec.GetPositionCommand);
            if (RotCtlCodec.TryParsePosition(reply, out var polledAz, out var polledEl))
            {
                var threshold = Math.Max(0.05, settings.MovementThresholdDeg);
                var azArrived = Math.Abs(polledAz - targetAz) < threshold;
                var elArrived = settings.IsAzimuthOnly || Math.Abs(polledEl - targetEl) < threshold;
                if (azArrived && elArrived)
                    return true;
            }
        }
        catch
        {
            // Fall through to disconnect without sending Stop so an in-progress slew is not interrupted.
        }

        // Disconnect without sending Stop before rethrowing so TearDownRotator() does not send S
        // and interrupt a slew that the controller may have already started.
        _client.Close(sendStop: false);
        return false;
    }
}
