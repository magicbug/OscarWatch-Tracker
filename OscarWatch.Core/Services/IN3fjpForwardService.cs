using OscarWatch.Core.Models;
using OscarWatch.Core.N3fjp;

namespace OscarWatch.Core.Services;

public interface IN3fjpForwardService
{
    event Action? QueueChanged;

    int WaitingCount { get; }

    string LastError { get; }

    void ApplySettings(N3fjpSettings settings);

    Task QueueLoggedQsoAsync(long qsoId, CancellationToken cancellationToken = default);

    Task ProcessRetryQueueAsync(CancellationToken cancellationToken = default);

    Task RetryWaitingAsync(CancellationToken cancellationToken = default);

    Task<IReadOnlyList<QsoRecord>> ListWaitingQsosAsync(CancellationToken cancellationToken = default);

    Task<N3fjpConnectionTestResult> TestConnectionAsync(
        string host,
        int port,
        CancellationToken cancellationToken = default);

    Task StopAsync();
}

public sealed record N3fjpConnectionTestResult(bool Ok, string? ErrorMessage, N3fjpProgramInfo? Program);
