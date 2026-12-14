using OscarWatch.Core.Models;

namespace OscarWatch.Core.Services;

public interface IRotatorController
{
    /// <summary>Enqueue latest target for the rotator worker (~1 Hz from UI).</summary>
    void Update(RotatorSettings settings, SatelliteTrackState? target);
    void Park(RotatorSettings settings);
    /// <summary>Manual az/el move while standby is active (browsing mode).</summary>
    void MoveTo(double azimuthDeg, double elevationDeg, RotatorSettings settings);
    void Stop(RotatorSettings settings);
    /// <summary>Clears emergency-stop hold so pass tracking can resume.</summary>
    void ResumeTracking(RotatorSettings settings);
    void SetStandby(bool active, RotatorSettings settings);
    void Disconnect();

    /// <summary>Disconnect and block until the rotator worker has closed the COM port.</summary>
    void DisconnectAndWait();

    /// <summary>Supply the active pass for keyhole planning and Smart450 north-cross detection.</summary>
    void SetActivePass(PassInfo? pass);
    RotatorPositionStatus GetPositionStatus();

    /// <summary>
    /// Probes a network rotator endpoint while coordinating with the background worker so single-client
    /// controllers never see competing TCP sessions. Reuses an active matching session on the worker,
    /// fails if the endpoint is already held by a different configuration, or reserves the endpoint
    /// against worker connection attempts while <paramref name="standaloneProbe"/> runs.
    /// Returns <see langword="null"/> when the implementation does not support session-aware probing.
    /// </summary>
    RotatorConnectionTestResult? TryProbeNetworkConnection(
        RotatorSettings settings,
        Func<RotatorSettings, RotatorConnectionTestResult> standaloneProbe) => null;
}
