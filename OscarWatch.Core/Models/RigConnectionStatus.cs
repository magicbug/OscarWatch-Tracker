namespace OscarWatch.Core.Models;

public sealed record RigConnectionStatus(
    bool IsConnected,
    bool IsTracking,
    RigStatusKind StatusKind,
    string? StatusPort,
    string? StatusDetail,
    long? LastReceiveHz,
    long? LastTransmitHz,
    bool CatUpdatesPaused = false,
    double ManualReceiveAdjustKHz = 0,
    double ManualTransmitAdjustKHz = 0)
{
    public bool OneWayDownlink { get; init; }
    public bool OneWayUplink { get; init; }
    public bool SdrConsoleStandalone { get; init; }
    public bool ShowOneWayWarning => IsConnected && (OneWayDownlink || OneWayUplink)
        && StatusKind is RigStatusKind.Connected or RigStatusKind.Tracking or RigStatusKind.CatPaused;
}
