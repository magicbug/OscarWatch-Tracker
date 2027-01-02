using OscarWatch.Core.DxKeeper;
using OscarWatch.Core.Logbook;
using OscarWatch.Core.Models;
using OscarWatch.Core.Services;
using Serilog;

namespace OscarWatch.DxKeeper;

public sealed class DxKeeperForwardService : IDxKeeperForwardService, IDisposable
{
    public static readonly TimeSpan RetryInterval = TimeSpan.FromSeconds(5);

    private static readonly ILogger Log = Serilog.Log.ForContext<DxKeeperForwardService>();

    private readonly IQsoLogbookRepository _repository;
    private readonly IDxKeeperTcpClient _client;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _settingsGate = new();
    private DxKeeperSettings _settings = new();
    private Timer? _timer;
    private int _processing;
    private int _waitingCount;
    private string _lastError = "";

    public DxKeeperForwardService(IQsoLogbookRepository repository, IDxKeeperTcpClient client)
    {
        _repository = repository;
        _client = client;
    }

    public event Action? QueueChanged;

    public int WaitingCount => _waitingCount;

    public string LastError => _lastError;

    public void ApplySettings(DxKeeperSettings settings)
    {
        var next = Copy(settings);
        lock (_settingsGate)
        {
            _settings = next;
            if (next.Enabled)
                _timer ??= new Timer(OnRetryTick, null, RetryInterval, RetryInterval);
            else
            {
                _timer?.Dispose();
                _timer = null;
            }
        }

        if (next.Enabled)
            _ = ProcessRetryQueueAsync();
        else
            _ = RefreshWaitingAsync();
    }

    public Task QueueLoggedQsoAsync(long qsoId, CancellationToken cancellationToken = default)
    {
        _ = SendInBackgroundAsync(qsoId);
        return Task.CompletedTask;
    }

    public Task ProcessRetryQueueAsync(CancellationToken cancellationToken = default) =>
        ProcessRetryQueueInternalAsync(cancellationToken);

    public async Task RetryWaitingAsync(CancellationToken cancellationToken = default)
    {
        await _repository.ResetFailedDxKeeperForwardsAsync(cancellationToken).ConfigureAwait(false);
        await ProcessRetryQueueInternalAsync(cancellationToken).ConfigureAwait(false);
    }

    public Task<IReadOnlyList<QsoRecord>> ListWaitingQsosAsync(CancellationToken cancellationToken = default) =>
        _repository.ListQsosWaitingForDxKeeperAsync(200, cancellationToken);

    public async Task<DxKeeperConnectionTestResult> TestConnectionAsync(
        string host,
        int port,
        CancellationToken cancellationToken = default)
    {
        try
        {
            await _client.ConnectAsync(host, port, cancellationToken).ConfigureAwait(false);
            return new DxKeeperConnectionTestResult(true, null);
        }
        catch (Exception ex)
        {
            return new DxKeeperConnectionTestResult(false, Describe(ex, host, port));
        }
    }

    public Task StopAsync()
    {
        lock (_settingsGate)
        {
            _timer?.Dispose();
            _timer = null;
        }

        return Task.CompletedTask;
    }

    public void Dispose()
    {
        lock (_settingsGate)
        {
            _timer?.Dispose();
            _timer = null;
        }

        _gate.Dispose();
    }

    private void OnRetryTick(object? state)
    {
        if (!IsEnabled())
            return;

        _ = ProcessRetryQueueAsync();
    }

    private async Task SendInBackgroundAsync(long qsoId)
    {
        try
        {
            await _gate.WaitAsync().ConfigureAwait(false);
            try
            {
                await TrySendQsoAsync(qsoId, CancellationToken.None).ConfigureAwait(false);
            }
            finally
            {
                _gate.Release();
            }

            await RefreshWaitingAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "DXKeeper forward failed for QSO {QsoId}", qsoId);
        }
    }

    private async Task ProcessRetryQueueInternalAsync(CancellationToken cancellationToken)
    {
        if (Interlocked.CompareExchange(ref _processing, 1, 0) != 0)
            return;

        try
        {
            if (!IsEnabled())
            {
                await RefreshWaitingAsync(cancellationToken).ConfigureAwait(false);
                return;
            }

            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                while (!cancellationToken.IsCancellationRequested && IsEnabled())
                {
                    var waiting = await _repository.ListQsosWaitingForDxKeeperAsync(10, cancellationToken)
                        .ConfigureAwait(false);
                    if (waiting.Count == 0)
                        break;

                    var sentAny = false;
                    foreach (var qso in waiting)
                    {
                        if (cancellationToken.IsCancellationRequested || !IsEnabled())
                            return;

                        if (await TrySendQsoAsync(qso.Id, cancellationToken).ConfigureAwait(false))
                            sentAny = true;
                        else
                            return;
                    }

                    if (!sentAny)
                        break;
                }
            }
            finally
            {
                _gate.Release();
            }

            await RefreshWaitingAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "DXKeeper retry queue failed");
        }
        finally
        {
            Interlocked.Exchange(ref _processing, 0);
        }
    }

    /// <summary>Returns true only when the TCP write completed.</summary>
    private async Task<bool> TrySendQsoAsync(long qsoId, CancellationToken cancellationToken)
    {
        if (!IsEnabled())
            return false;

        var qso = await _repository.GetQsoByIdAsync(qsoId, cancellationToken).ConfigureAwait(false);
        if (qso is null)
            return false;

        if (qso.DxKeeperForwardStatus is DxKeeperForwardStatus.Sent or DxKeeperForwardStatus.None)
            return qso.DxKeeperForwardStatus == DxKeeperForwardStatus.Sent;

        var logbook = await _repository.GetLogbookByIdAsync(qso.LogbookId, cancellationToken).ConfigureAwait(false);
        if (logbook is null)
            return false;

        DxKeeperSettings settings;
        lock (_settingsGate)
            settings = _settings;

        try
        {
            var adif = AdifExporter.ExportRecordForDxKeeper(logbook, qso, settings.LotwSatelliteNames);
            var message = DxKeeperMessage.Log(adif);
            await _client.SendAsync(settings.Host, settings.Port, message, cancellationToken).ConfigureAwait(false);
            await _repository.UpdateQsoDxKeeperForwardStateAsync(
                qsoId,
                DxKeeperForwardStatus.Sent,
                qso.DxKeeperForwardAttempts + 1,
                null,
                DateTime.UtcNow,
                cancellationToken).ConfigureAwait(false);
            _lastError = "";
            return true;
        }
        catch (Exception ex)
        {
            var error = Describe(ex, settings.Host, settings.Port);
            _lastError = error;
            await _repository.UpdateQsoDxKeeperForwardStateAsync(
                qsoId,
                DxKeeperForwardStatus.Failed,
                qso.DxKeeperForwardAttempts + 1,
                error,
                null,
                cancellationToken).ConfigureAwait(false);
            Log.Warning(ex, "Could not send QSO {Call} to DXKeeper at {Host}:{Port}", qso.Call, settings.Host, settings.Port);
            return false;
        }
    }

    private async Task RefreshWaitingAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            _waitingCount = await _repository.CountQsosWaitingForDxKeeperAsync(cancellationToken).ConfigureAwait(false);
            if (_waitingCount == 0)
                _lastError = "";
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Could not count QSOs waiting for DXKeeper");
        }

        QueueChanged?.Invoke();
    }

    private bool IsEnabled()
    {
        lock (_settingsGate)
            return _settings.Enabled;
    }

    private static DxKeeperSettings Copy(DxKeeperSettings? settings)
    {
        settings ??= new DxKeeperSettings();
        var host = settings.Host?.Trim() ?? "";
        if (host.Length == 0)
            host = DxKeeperSettings.DefaultHost;

        var port = DxKeeperSettings.IsValidPort(settings.Port)
            ? settings.Port
            : DxKeeperSettings.DefaultPort;

        return new DxKeeperSettings
        {
            Enabled = settings.Enabled,
            LotwSatelliteNames = settings.LotwSatelliteNames,
            Host = host,
            Port = port
        };
    }

    private static string Describe(Exception ex, string host, int port)
    {
        if (ex is OperationCanceledException)
            return $"DXKeeper did not answer on {host}:{port}.";

        return string.IsNullOrWhiteSpace(ex.Message)
            ? $"DXKeeper is not listening on {host}:{port}."
            : ex.Message;
    }
}
