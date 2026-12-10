using OscarWatch.Core.Models;
using Serilog;

namespace OscarWatch.Rotator;

/// <summary>
/// Hamlib <c>rotctld</c> TCP rotator driver (default port 4533).
/// Compatible with standard Hamlib <c>rotctld</c> and embedded <c>rotctld</c> network adaptors
/// such as the G-5500 Hamlib Adaptor.
/// </summary>
public sealed class RotCtlTcpRotator : IRotatorDriver
{
    private static readonly ILogger Log = Serilog.Log.ForContext<RotCtlTcpRotator>();

    private readonly RotCtlTcpClient _client;

    public RotCtlTcpRotator(string host, int port, int commandTimeoutMs = 1500)
    {
        _client = new RotCtlTcpClient(host, port, commandTimeoutMs);
    }

    public void Open() => _client.Open();

    public void SetPosition(double azimuthDeg, double elevationDeg, RotatorSettings settings)
    {
        var az = Math.Clamp(azimuthDeg, 0, settings.MaxAzimuthDeg);
        var el = Math.Clamp(elevationDeg, 0, settings.MaxElevationDeg);
        var reply = _client.SendExpectReport(RotCtlCodec.BuildSetPositionCommand(az, el));
        if (!RotCtlCodec.IsReportSuccess(reply))
        {
            Log.Warning(
                "rotctld SetPosition({Az:F2}, {El:F2}) on {Endpoint} returned non-zero status: {Reply}",
                az,
                el,
                _client.EndpointDisplay,
                reply.Trim());
        }
    }

    public void Stop()
    {
        var reply = _client.SendExpectReport(RotCtlCodec.StopCommand);
        if (!RotCtlCodec.IsReportSuccess(reply))
        {
            Log.Warning(
                "rotctld Stop on {Endpoint} returned non-zero status: {Reply}",
                _client.EndpointDisplay,
                reply.Trim());
        }
    }

    public (int? Azimuth, int? Elevation) GetPosition()
    {
        var reply = _client.SendExpectPosition(RotCtlCodec.GetPositionCommand);
        if (!RotCtlCodec.TryParsePosition(reply, out var az, out var el))
            return (null, null);

        return ((int)Math.Round(az), (int)Math.Round(el));
    }

    public void Dispose()
    {
        try
        {
            _client.Dispose();
        }
        catch
        {
            // ignore dispose errors
        }
    }
}
