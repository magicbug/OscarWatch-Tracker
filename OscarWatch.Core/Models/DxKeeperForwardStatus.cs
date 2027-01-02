namespace OscarWatch.Core.Models;

public enum DxKeeperForwardStatus
{
    None,
    Pending,
    Sent,
    Failed
}

public static class DxKeeperForwardStatusCodec
{
    public static string ToStorage(DxKeeperForwardStatus status) => status switch
    {
        DxKeeperForwardStatus.Pending => "pending",
        DxKeeperForwardStatus.Sent => "sent",
        DxKeeperForwardStatus.Failed => "failed",
        _ => "none"
    };

    public static DxKeeperForwardStatus FromStorage(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "pending" => DxKeeperForwardStatus.Pending,
        "sent" => DxKeeperForwardStatus.Sent,
        "failed" => DxKeeperForwardStatus.Failed,
        _ => DxKeeperForwardStatus.None
    };
}
