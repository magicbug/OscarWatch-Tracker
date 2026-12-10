using System.Globalization;
using System.Net.Sockets;
using OscarWatch.Core.Models;

namespace OscarWatch.Rotator;

/// <summary>EasyComm II rotator driver (combined AZ/EL commands).</summary>
public sealed class EasyCommRotator : IRotatorDriver
{
    private const string LineEnding = "\n";

    private readonly IRotatorSerialTransport _port;
    private readonly bool _stopOnDispose;
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>
    /// Null until the first position read. False when the controller never answered, so later
    /// reads skip the serial queries (write-only interfaces). Once true, every read queries.
    /// </summary>
    private bool? _positionFeedback;

    public EasyCommRotator(string portName, int baudRate)
        : this(new SerialRotatorTransport(portName, baudRate, 1000, 1000, LineEnding))
    {
    }

    internal EasyCommRotator(IRotatorSerialTransport transport, bool stopOnDispose = true)
    {
        _port = transport;
        _stopOnDispose = stopOnDispose;
    }

    public void Open() => _port.Open();

    public void SetPosition(double azimuthDeg, double elevationDeg, RotatorSettings settings)
    {
        var az = Math.Clamp(azimuthDeg, 0, settings.MaxAzimuthDeg);
        var el = Math.Clamp(elevationDeg, 0, settings.MaxElevationDeg);
        var command = string.Create(CultureInfo.InvariantCulture, $"AZ{az:F1} EL{el:F1}");
        SendCommand(command);
    }

    public void Stop() => SendCommand("SA SE");

    public (int? Azimuth, int? Elevation) GetPosition() =>
        ReadPosition(bypassFeedbackCache: false);

    public (int? Azimuth, int? Elevation) ProbePosition() =>
        ReadPosition(bypassFeedbackCache: true);

    private (int? Azimuth, int? Elevation) ReadPosition(bool bypassFeedbackCache)
    {
        _gate.Wait();
        try
        {
            if (bypassFeedbackCache && !_port.IsOpen)
                throw new IOException("EasyComm rotator transport is not open.");

            if (!bypassFeedbackCache && _positionFeedback == false)
                return (null, null);

            var az = QueryAxis("AZ", bypassFeedbackCache);
            var el = QueryAxis("EL", bypassFeedbackCache);
            if (az is not null || el is not null)
                _positionFeedback = true;
            else if (!bypassFeedbackCache)
                _positionFeedback ??= false;
            return (az, el);
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose()
    {
        try
        {
            if (_stopOnDispose && _port.IsOpen)
            {
                try { Stop(); } catch { /* ignore */ }
            }
        }
        catch
        {
            // ignore dispose errors
        }

        _port.Dispose();
        _gate.Dispose();
    }

    private int? QueryAxis(string axis, bool throwOnTransportError = false)
    {
        _port.DiscardInBuffer();
        _port.Write(axis + LineEnding);
        return EasyCommPositionParser.TryParseAxis(ReadLineResponse(throwOnTransportError), axis);
    }

    private void SendCommand(string command)
    {
        _gate.Wait();
        try
        {
            _port.DiscardInBuffer();
            _port.Write(command + LineEnding);
            Thread.Sleep(150);
            _port.DiscardInBuffer();
        }
        finally
        {
            _gate.Release();
        }
    }

    private string? ReadLineResponse(bool throwOnTransportError)
    {
        try
        {
            Thread.Sleep(150);
            var line = _port.ReadLine().Trim();
            return string.IsNullOrWhiteSpace(line) ? null : line;
        }
        catch (TimeoutException)
        {
            return ReadExistingLine();
        }
        catch (Exception ex) when (throwOnTransportError && ex is IOException or SocketException)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    private string? ReadExistingLine()
    {
        try
        {
            var text = _port.ReadExisting().Trim('\r', '\n', ' ');
            return string.IsNullOrWhiteSpace(text) ? null : text;
        }
        catch
        {
            return null;
        }
    }
}
