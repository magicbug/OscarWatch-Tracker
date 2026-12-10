namespace OscarWatch.Core.Models;

public enum RotatorConnectionTestOutcome
{
    ConnectedWithPosition,
    ConnectedNoPosition,
    Failed
}

public readonly record struct RotatorConnectionTestResult(
    RotatorConnectionTestOutcome Outcome,
    int? AzimuthDeg,
    int? ElevationDeg,
    string? ErrorMessage);
