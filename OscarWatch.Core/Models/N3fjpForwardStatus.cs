namespace OscarWatch.Core.Models;

public enum N3fjpForwardStatus
{
    None,
    Pending,
    Sent,
    Failed
}

public static class N3fjpForwardStatusCodec
{
    public static string ToStorage(N3fjpForwardStatus status) => status switch
    {
        N3fjpForwardStatus.Pending => "pending",
        N3fjpForwardStatus.Sent => "sent",
        N3fjpForwardStatus.Failed => "failed",
        _ => "none"
    };

    public static N3fjpForwardStatus FromStorage(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "pending" => N3fjpForwardStatus.Pending,
        "sent" => N3fjpForwardStatus.Sent,
        "failed" => N3fjpForwardStatus.Failed,
        _ => N3fjpForwardStatus.None
    };
}
