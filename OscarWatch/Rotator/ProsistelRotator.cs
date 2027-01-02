using OscarWatch.Core.Models;

namespace OscarWatch.Rotator;

/// <summary>
/// PRO.SIS.TEL az/el driver on one serial link. Disables CPM on open so unsolicited
/// position frames do not mix with command replies.
/// </summary>
public sealed class ProsistelRotator : IRotatorDriver
{
    private const int MaxReplyFrames = 8;

    private readonly IRotatorSerialTransport _port;
    private readonly ProsistelProtocol _protocol;
    private readonly bool _stopOnDispose;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public ProsistelRotator(string portName, int baudRate, ProsistelProtocol protocol)
        : this(
            new SerialRotatorTransport(portName, baudRate, 3000, 3000, "\r"),
            protocol)
    {
    }

    internal ProsistelRotator(
        IRotatorSerialTransport transport,
        ProsistelProtocol protocol,
        bool stopOnDispose = true)
    {
        _port = transport;
        _protocol = protocol;
        _stopOnDispose = stopOnDispose;
    }

    public void Open()
    {
        _port.Open();
        DisableCpm();
    }

    public void SetPosition(double azimuthDeg, double elevationDeg, RotatorSettings settings)
    {
        var az = Math.Clamp(azimuthDeg, 0, settings.MaxAzimuthDeg);
        var el = Math.Clamp(elevationDeg, 0, settings.MaxElevationDeg);
        var azId = ProsistelCodec.AzimuthId(_protocol);
        var elId = ProsistelCodec.ElevationId(_protocol);

        _gate.Wait();
        try
        {
            TransactAck(ProsistelCodec.FormatGoto(azId, az, _protocol), azId, 'G');
            TransactAck(ProsistelCodec.FormatGoto(elId, el, _protocol), elId, 'G');
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Stop()
    {
        var azId = ProsistelCodec.AzimuthId(_protocol);
        var elId = ProsistelCodec.ElevationId(_protocol);

        _gate.Wait();
        try
        {
            if (!_port.IsOpen)
                return;

            TransactAck(ProsistelCodec.FormatStop(azId, _protocol), azId, 'G');
            TransactAck(ProsistelCodec.FormatStop(elId, _protocol), elId, 'G');
        }
        finally
        {
            _gate.Release();
        }
    }

    public (int? Azimuth, int? Elevation) GetPosition()
    {
        var (az, el) = GetPositionDegrees();
        return (ToDisplayDegrees(az), ToDisplayDegrees(el));
    }

    public (double? Azimuth, double? Elevation) GetPositionDegrees() =>
        ReadPosition(throwOnTransportError: false);

    public (int? Azimuth, int? Elevation) ProbePosition()
    {
        var (az, el) = ProbePositionDegrees();
        return (ToDisplayDegrees(az), ToDisplayDegrees(el));
    }

    public (double? Azimuth, double? Elevation) ProbePositionDegrees() =>
        ReadPosition(throwOnTransportError: true);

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

        try { _port.Dispose(); } catch { /* ignore */ }
        _gate.Dispose();
    }

    private void DisableCpm()
    {
        _gate.Wait();
        try
        {
            var azId = ProsistelCodec.AzimuthId(_protocol);
            var elId = ProsistelCodec.ElevationId(_protocol);
            TransactAck(ProsistelCodec.FormatStopCpm(azId), azId, 'S');
            TransactAck(ProsistelCodec.FormatStopCpm(elId), elId, 'S');
        }
        finally
        {
            _gate.Release();
        }
    }

    private (double? Azimuth, double? Elevation) ReadPosition(bool throwOnTransportError)
    {
        _gate.Wait();
        try
        {
            if (throwOnTransportError && !_port.IsOpen)
                throw new IOException("PRO.SIS.TEL rotator transport is not open.");

            var az = QueryAxis(ProsistelCodec.AzimuthId(_protocol), throwOnTransportError);
            var el = QueryAxis(ProsistelCodec.ElevationId(_protocol), throwOnTransportError);
            return (az, el);
        }
        finally
        {
            _gate.Release();
        }
    }

    private double? QueryAxis(char unitId, bool throwOnTransportError)
    {
        var reply = Transact(ProsistelCodec.FormatQuery(unitId), unitId, '?', throwOnTransportError);
        return ProsistelCodec.TryParsePosition(reply, unitId, _protocol, out var degrees)
            ? degrees
            : null;
    }

    private void TransactAck(string command, char unitId, char expectedCommand)
    {
        var reply = Transact(command, unitId, expectedCommand, throwOnTransportError: false);
        if (ProsistelCodec.TryParseAck(reply, unitId, expectedCommand, out var accepted) && !accepted)
            throw new IOException($"PRO.SIS.TEL rejected command for unit {unitId}.");
    }

    private string? Transact(string command, char unitId, char expectedCommand, bool throwOnTransportError)
    {
        if (!_port.IsOpen)
        {
            if (throwOnTransportError)
                throw new IOException("PRO.SIS.TEL rotator transport is not open.");
            return null;
        }

        try
        {
            _port.DiscardInBuffer();
            _port.Write(command);
            return ReadMatchingReply(unitId, expectedCommand);
        }
        catch (Exception ex) when (throwOnTransportError && ex is IOException or TimeoutException)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    private string? ReadMatchingReply(char unitId, char expectedCommand)
    {
        string? last = null;
        for (var i = 0; i < MaxReplyFrames; i++)
        {
            var line = ReadLine();
            if (line is null)
                return last;

            last = line;
            if (ProsistelCodec.Matches(line, unitId, expectedCommand))
                return line;
        }

        return last;
    }

    private string? ReadLine()
    {
        try
        {
            var line = _port.ReadLine();
            return string.IsNullOrWhiteSpace(line) ? ReadExistingLine() : line;
        }
        catch (TimeoutException)
        {
            return ReadExistingLine();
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
            var text = _port.ReadExisting();
            if (string.IsNullOrWhiteSpace(text))
                return null;

            if (ProsistelCodec.TryExtractFrame(text, out var frame, out _))
                return frame;
            return text.Trim('\r', '\n', ' ');
        }
        catch
        {
            return null;
        }
    }

    private static int? ToDisplayDegrees(double? degrees) =>
        degrees.HasValue ? (int)Math.Clamp(Math.Round(degrees.Value), 0, 450) : null;
}
