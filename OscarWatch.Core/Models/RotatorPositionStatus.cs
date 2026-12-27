namespace OscarWatch.Core.Models;

public sealed record RotatorPositionStatus(
    bool IsConnected,
    int? AzimuthDeg,
    int? ElevationDeg,
    int? CommandedAzimuthDeg = null,
    int? CompassAzimuthDeg = null,
    bool IsParked = false,
    RotatorConnectionKind ConnectionKind = RotatorConnectionKind.Unknown,
    string? ConnectionDetail = null,
    bool IsKeyholeAvoidanceActive = false,
    bool IsPrePositioning = false,
    bool IsTrackingHeld = false,
    int? CommandedElevationDeg = null,
    bool IsEndStopHeld = false,
    bool IsEndStopReversing = false);
