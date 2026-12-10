using OscarWatch.Core.Models;

namespace OscarWatch.Rotator;

public interface IRotatorDriver : IDisposable
{
    void Open();
    void SetPosition(double azimuthDeg, double elevationDeg, RotatorSettings settings);
    void Stop();
    (int? Azimuth, int? Elevation) GetPosition();

    /// <summary>Poll once at the driver's native precision. A missing axis stays null.</summary>
    (double? Azimuth, double? Elevation) GetPositionDegrees() => GetPosition();

    /// <summary>
    /// Performs a live position query bypassing polling caches (used by connection probes
    /// so dead transports are detected instead of returning cached results).
    /// </summary>
    (int? Azimuth, int? Elevation) ProbePosition() => GetPosition();
}
