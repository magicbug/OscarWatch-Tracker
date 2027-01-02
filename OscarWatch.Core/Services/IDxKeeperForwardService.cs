using OscarWatch.Core.Models;

namespace OscarWatch.Core.Services;

public interface IDxKeeperForwardService
{
    event Action? QueueChanged;

    int WaitingCount { get; }

    string LastError { get; }

    void ApplySettings(DxKeeperSettings settings);

    Task QueueLoggedQsoAsync(long qsoId, CancellationToken cancellationToken = default);

    Task ProcessRetryQueueAsync(CancellationToken cancellationToken = default);

    Task RetryWaitingAsync(CancellationToken cancellationToken = default);

    Task<IReadOnlyList<QsoRecord>> ListWaitingQsosAsync(CancellationToken cancellationToken = default);

    Task<DxKeeperConnectionTestResult> TestConnectionAsync(
        string host,
        int port,
        CancellationToken cancellationToken = default);

    Task StopAsync();
}

public sealed record DxKeeperConnectionTestResult(bool Ok, string? ErrorMessage);
