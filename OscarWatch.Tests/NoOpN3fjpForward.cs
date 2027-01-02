using OscarWatch.Core.Models;
using OscarWatch.Core.N3fjp;
using OscarWatch.Core.Services;

namespace OscarWatch.Tests;

internal sealed class NoOpN3fjpForward : IN3fjpForwardService
{
    public event Action? QueueChanged { add { } remove { } }

    public int WaitingCount => 0;

    public string LastError => "";

    public void ApplySettings(N3fjpSettings settings)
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

    public Task<N3fjpConnectionTestResult> TestConnectionAsync(
        string host,
        int port,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(new N3fjpConnectionTestResult(true, null, new N3fjpProgramInfo("N3FJP", "7.0", "2.2")));

    public Task StopAsync() => Task.CompletedTask;
}
