using OscarWatch.Core.Logbook;
using OscarWatch.Core.Models;
using OscarWatch.Core.N3fjp;
using OscarWatch.Core.Services;
using Serilog;

namespace OscarWatch.N3fjp;

public sealed class N3fjpForwardService : IN3fjpForwardService, IDisposable
{
    public static readonly TimeSpan RetryInterval = TimeSpan.FromSeconds(5);

    private static readonly ILogger Log = Serilog.Log.ForContext<N3fjpForwardService>();

    private readonly IQsoLogbookRepository _repository;
    private readonly IN3fjpTcpClient _client;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _settingsGate = new();
    private N3fjpSettings _settings = new();
    private Timer? _timer;
    private int _processing;
    private int _waitingCount;
    private string _lastError = "";

    public N3fjpForwardService(IQsoLogbookRepository repository, IN3fjpTcpClient client)
    {
        _repository = repository;
        _client = client;
    }

    public event Action? QueueChanged;

    public int WaitingCount => _waitingCount;

    public string LastError => _lastError;

    public void ApplySettings(N3fjpSettings settings)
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
        await _repository.ResetFailedN3fjpForwardsAsync(cancellationToken).ConfigureAwait(false);
        await ProcessRetryQueueInternalAsync(cancellationToken).ConfigureAwait(false);
    }

    public Task<IReadOnlyList<QsoRecord>> ListWaitingQsosAsync(CancellationToken cancellationToken = default) =>
        _repository.ListQsosWaitingForN3fjpAsync(200, cancellationToken);

    public async Task<N3fjpConnectionTestResult> TestConnectionAsync(
        string host,
        int port,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var reply = await _client.SendAsync(host, port, N3fjpMessage.Program(), cancellationToken)
                .ConfigureAwait(false);
            var blocks = N3fjpApiParser.ExtractBlocks(reply, out _);
            foreach (var block in blocks)
            {
                if (N3fjpApiParser.IsCommandNotFound(block))
                    return new N3fjpConnectionTestResult(false, "N3FJP did not recognise the PROGRAM query.", null);

                if (!N3fjpApiParser.TryReadProgram(block, out var info))
                    continue;

                if (!N3fjpApiParser.ApiSupportsAddAdifRecord(info.ApiVersion))
                {
                    var version = string.IsNullOrWhiteSpace(info.ApiVersion) ? "unknown" : info.ApiVersion;
                    return new N3fjpConnectionTestResult(
                        false,
                        $"N3FJP API {version} cannot import ADIF. Amateur Contact Log 7.0.5 or later is needed.",
                        info);
                }

                return new N3fjpConnectionTestResult(true, null, info);
            }

            return new N3fjpConnectionTestResult(false, $"N3FJP did not answer on {host}:{port}.", null);
        }
        catch (Exception ex)
        {
            return new N3fjpConnectionTestResult(false, Describe(ex, host, port), null);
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
            Log.Warning(ex, "N3FJP forward failed for QSO {QsoId}", qsoId);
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
                    var waiting = await _repository.ListQsosWaitingForN3fjpAsync(10, cancellationToken)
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
            Log.Warning(ex, "N3FJP retry queue failed");
        }
        finally
        {
            Interlocked.Exchange(ref _processing, 0);
        }
    }

    /// <summary>Returns true only when N3FJP confirmed the ADIF import.</summary>
    private async Task<bool> TrySendQsoAsync(long qsoId, CancellationToken cancellationToken)
    {
        if (!IsEnabled())
            return false;

        var qso = await _repository.GetQsoByIdAsync(qsoId, cancellationToken).ConfigureAwait(false);
        if (qso is null)
            return false;

        if (qso.N3fjpForwardStatus is N3fjpForwardStatus.Sent or N3fjpForwardStatus.None)
            return qso.N3fjpForwardStatus == N3fjpForwardStatus.Sent;

        var logbook = await _repository.GetLogbookByIdAsync(qso.LogbookId, cancellationToken).ConfigureAwait(false);
        if (logbook is null)
            return false;

        N3fjpSettings settings;
        lock (_settingsGate)
            settings = _settings;

        try
        {
            var adif = AdifExporter.ExportRecord(logbook, qso, lotwSatelliteNames: settings.LotwSatelliteNames);
            var command = N3fjpMessage.AddAdifRecord(adif);
            var reply = await _client.SendAsync(settings.Host, settings.Port, command, cancellationToken)
                .ConfigureAwait(false);
            if (!TryConfirmAdd(reply, out var confirmError))
                throw new IOException(confirmError);

            await _repository.UpdateQsoN3fjpForwardStateAsync(
                qsoId,
                N3fjpForwardStatus.Sent,
                qso.N3fjpForwardAttempts + 1,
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
            await _repository.UpdateQsoN3fjpForwardStateAsync(
                qsoId,
                N3fjpForwardStatus.Failed,
                qso.N3fjpForwardAttempts + 1,
                error,
                null,
                cancellationToken).ConfigureAwait(false);
            Log.Warning(ex, "Could not send QSO {Call} to N3FJP at {Host}:{Port}", qso.Call, settings.Host, settings.Port);
            return false;
        }
    }

    private static bool TryConfirmAdd(string reply, out string error)
    {
        error = "N3FJP did not confirm the ADIF import.";
        var blocks = N3fjpApiParser.ExtractBlocks(reply, out _);
        foreach (var block in blocks)
        {
            if (N3fjpApiParser.IsCommandNotFound(block)
                || string.Equals(block.CommandId, "ADDADIFRECORDRESPONSE", StringComparison.OrdinalIgnoreCase)
                || string.Equals(block.CommandId, "ADDADIFRECORD", StringComparison.OrdinalIgnoreCase))
            {
                return N3fjpApiParser.AddAdifRecordSucceeded(block, out error);
            }
        }

        return false;
    }

    private async Task RefreshWaitingAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            _waitingCount = await _repository.CountQsosWaitingForN3fjpAsync(cancellationToken).ConfigureAwait(false);
            if (_waitingCount == 0)
                _lastError = "";
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Could not count QSOs waiting for N3FJP");
        }

        QueueChanged?.Invoke();
    }

    private bool IsEnabled()
    {
        lock (_settingsGate)
            return _settings.Enabled;
    }

    private static N3fjpSettings Copy(N3fjpSettings? settings)
    {
        settings ??= new N3fjpSettings();
        var host = settings.Host?.Trim() ?? "";
        if (host.Length == 0)
            host = N3fjpSettings.DefaultHost;

        var port = N3fjpSettings.IsValidPort(settings.Port)
            ? settings.Port
            : N3fjpSettings.DefaultPort;

        return new N3fjpSettings
        {
            Enabled = settings.Enabled,
            LotwSatelliteNames = settings.LotwSatelliteNames,
            Host = host,
            Port = port
        };
    }

    private static string Describe(Exception ex, string host, int port)
    {
        if (ex is OperationCanceledException or TimeoutException)
            return $"N3FJP did not answer on {host}:{port}.";

        return string.IsNullOrWhiteSpace(ex.Message)
            ? $"N3FJP is not listening on {host}:{port}."
            : ex.Message;
    }
}
