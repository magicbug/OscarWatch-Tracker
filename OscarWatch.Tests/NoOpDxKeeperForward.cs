using OscarWatch.Core.Models;
using OscarWatch.Core.Services;

namespace OscarWatch.Tests;

internal sealed class NoOpDxKeeperForward : IDxKeeperForwardService
{
    public event Action? QueueChanged { add { } remove { } }

    public int WaitingCount => 0;

    public string LastError => "";

    public void ApplySettings(DxKeeperSettings settings)
    {
    }

    public Task QueueLoggedQsoAsync(long qsoId, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;

    public Task ProcessRetryQueueAsync(CancellationToken cancellationToken = default) =>
        Task.CompletedTask;

    public Task RetryWaitingAsync(CancellationToken cancellationToken = default) =>
        Task.CompletedTask;

    public Task<IReadOnlyList<QsoRecord>> ListWaitingQsosAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<QsoRecord>>([]);

    public Task<DxKeeperConnectionTestResult> TestConnectionAsync(
        string host,
        int port,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(new DxKeeperConnectionTestResult(true, null));

    public Task StopAsync() => Task.CompletedTask;
}
