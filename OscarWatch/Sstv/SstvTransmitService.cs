using OscarWatch.Core.Hardware;
using OscarWatch.Core.Services;
using OscarWatch.Core.Sstv;
using OscarWatch.Core.Sstv.Tx;
using OscarWatch.Hardware;
using Serilog;

namespace OscarWatch.Sstv;

public enum SstvTxOutcome
{
    Sent,
    Refused,
    Aborted,
    Stopped,
    Watchdog,
    Failed,
}

public sealed record SstvTxResult(SstvTxOutcome Outcome, SstvTxBlock Block = SstvTxBlock.None, string? Detail = null);

/// <summary>What the transmit service needs from the rest of the application.</summary>
public interface ISstvTxHost
{
    SstvSettings Settings { get; }

    /// <summary>Read from a background thread while sending.</summary>
    SstvTxStation ReadStation();

    string? DescribePortConflict(string port);

    /// <summary>Stop live receive. Returns whether it was running.</summary>
    Task<bool> PauseReceiveAsync();

    Task ResumeReceiveAsync();

    /// <summary>Make sure live receive is running before a full duplex transmission. Returns whether it is.</summary>
    Task<bool> MonitorDownlinkAsync(SstvMode mode) => Task.FromResult(false);

    void EndDownlinkMonitor() { }
}

/// <summary>
/// Sends one SSTV picture: checks the gate, pauses receive, keys, plays, drains and unkeys.
/// CAT Doppler is left running throughout. PTT is dropped on every way out.
/// </summary>
public sealed class SstvTransmitService : IDisposable
{
    private static readonly ILogger Log = Serilog.Log.ForContext<SstvTransmitService>();
    private static readonly TimeSpan HoldTimeout = TimeSpan.FromSeconds(2);

    private readonly IRigController _rig;
    private readonly ISstvTxAudio _audio;
    private readonly ISstvTxHost _host;
    private readonly PttKeyer _ptt;
    private readonly object _gate = new();
    private PttOptions _options = new(PttMethod.Vox, PttLine.Rts, false, "", 0, 0);
    private Session? _session;
    private volatile bool _disposed;

    private sealed class Session(SstvMode mode)
    {
        public SstvMode Mode { get; } = mode;
        public CancellationTokenSource Cts { get; } = new();
        public SstvTxResult? StopReason;
        public int Rate;
        public bool Playing;
    }

    public SstvTransmitService(IRigController rig, ISstvTxAudio audio, ISstvTxHost host, PttSessionMarker? marker = null)
    {
        _rig = rig;
        _audio = audio;
        _host = host;
        // The options are frozen for each transmission, so unkeying always matches keying.
        _ptt = new PttKeyer(rig, () => _options, "SSTV", host.DescribePortConflict, marker);
        _ptt.SetManualPromptHandler(p => ManualPrompt = p == "key");
        TransmitActivity.SstvAbortRequested += Abort;
    }

    internal TimeSpan PollInterval { get; set; } = TimeSpan.FromMilliseconds(250);
    internal Func<TimeSpan, TimeSpan> WatchdogFor { get; set; } = SstvTxGate.Watchdog;

    public ISstvTxAudio Audio => _audio;

    /// <summary>True while the operator should be holding PTT in manual mode.</summary>
    public bool ManualPrompt { get; private set; }

    public bool IsTransmitting
    {
        get { lock (_gate) return _session is not null; }
    }

    /// <summary>True while the current transmission is also being received.</summary>
    public bool IsMonitoring { get; private set; }

    public bool UsesFullDuplex(SstvTxStation station) =>
        SstvTxGate.IsFullDuplex(_host.Settings.Duplex, station, _rig.RequiresSameBandTransmitHold);

    public SstvTxBlock CheckGate()
    {
        if (IsTransmitting)
            return SstvTxBlock.AlreadyTransmitting;
        var s = _host.Settings;
        return SstvTxGate.Check(_host.ReadStation(), s.ToPttOptions(), s.BlockTxBelowHorizon);
    }

    /// <summary>Fraction sent and the transmitted line, or (−1) before the picture starts.</summary>
    public (double Fraction, int Line, TimeSpan Remaining) Progress
    {
        get
        {
            Session? s;
            lock (_gate) s = _session;
            if (s is null)
                return (0, -1, TimeSpan.Zero);
            var total = SstvEncoder.DurationSeconds(s.Mode);
            if (!s.Playing || s.Rate == 0)
                return (0, -1, TimeSpan.FromSeconds(total));
            var played = _audio.SamplesPlayed;
            var seconds = (double)played / s.Rate;
            return (Math.Clamp(seconds / total, 0, 1), SstvEncoderStream.LineAt(s.Mode, played, s.Rate),
                TimeSpan.FromSeconds(Math.Max(0, total - seconds)));
        }
    }

    public void SetLevel(double level) => _audio.Gain = (float)SstvSettings.ClampTxLevel(level);

    /// <summary>Stop at once. PTT is down before this returns.</summary>
    public void Abort() => Stop(new SstvTxResult(SstvTxOutcome.Aborted));

    private void Stop(SstvTxResult reason, Session? only = null)
    {
        Session? s;
        lock (_gate)
        {
            s = _session;
            if (s is null || (only is not null && !ReferenceEquals(s, only)))
                return;
            s.StopReason ??= reason;
            _audio.Silence();
            _ptt.UnkeyNow();
        }

        try { s.Cts.Cancel(); } catch (ObjectDisposedException) { }
    }

    public async Task<SstvTxResult> TransmitAsync(SstvMode mode, SstvImage image)
    {
        var settings = _host.Settings;
        var options = settings.ToPttOptions();
        var blockBelow = settings.BlockTxBelowHorizon;
        var started = _host.ReadStation();
        var session = new Session(mode);
        lock (_gate)
        {
            if (_disposed)
                return new SstvTxResult(SstvTxOutcome.Aborted);
            if (_session is not null)
                return new SstvTxResult(SstvTxOutcome.Refused, SstvTxBlock.AlreadyTransmitting);
            var block = SstvTxGate.Check(started, options, blockBelow);
            if (block != SstvTxBlock.None)
                return new SstvTxResult(SstvTxOutcome.Refused, block);
            _options = options;
            _session = session;
            TransmitActivity.SstvStarted();
        }

        var ct = session.Cts.Token;
        var resume = false;
        var held = false;
        var duplex = false;
        SstvTxResult result = new(SstvTxOutcome.Aborted);
        using var monitorCts = new CancellationTokenSource();
        Task monitor = Task.CompletedTask;
        try
        {
            var airtime = SstvTxGate.Airtime(mode, options);
            duplex = UsesFullDuplex(started);
            if (duplex)
                IsMonitoring = await _host.MonitorDownlinkAsync(mode).ConfigureAwait(false);
            else
                resume = await _host.PauseReceiveAsync().ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();

            session.Rate = await Task.Run(() => _audio.Open(settings.OutputDeviceId, settings.OutputDeviceDisplayName), ct).ConfigureAwait(false);
            SetLevel(settings.TxLevel);
            var stream = new SstvEncoderStream(mode, image, session.Rate, 1.0);

            if (_rig.RequiresSameBandTransmitHold)
            {
                held = await Task.Run(() => _rig.TryHoldSameBandTransmit(airtime + TimeSpan.FromSeconds(2), HoldTimeout), ct).ConfigureAwait(false);
                if (!held)
                    throw new GateException(SstvTxBlock.UplinkHoldFailed);
            }

            var again = SstvTxGate.CheckWhileSending(started, _host.ReadStation(), options, blockBelow);
            if (again != SstvTxBlock.None)
                throw new GateException(again);

            monitor = MonitorAsync(session, started, options, blockBelow, WatchdogFor(airtime), monitorCts.Token);

            Log.Information("SSTV transmit {Mode} via {Satellite} ({Transponder}), PTT {Method}",
                mode.Name, started.SatelliteName, started.Transponder, options.Method);
            lock (_gate)
            {
                ct.ThrowIfCancellationRequested();
                if (session.StopReason is not null)
                    throw new OperationCanceledException();
                _ptt.KeyNow();
            }

            if (options.Method != PttMethod.Vox && options.ClampedLeadMs > 0)
                await Task.Delay(options.ClampedLeadMs, ct).ConfigureAwait(false);

            Task playing;
            lock (_gate)
            {
                if (session.StopReason is not null)
                    throw new OperationCanceledException();
                session.Playing = true;
                playing = _audio.PlayAsync(stream, ct);
            }

            await playing.ConfigureAwait(false);
            await _ptt.UnkeyAsync(ct).ConfigureAwait(false);
            result = new SstvTxResult(SstvTxOutcome.Sent);
        }
        catch (GateException ex)
        {
            result = new SstvTxResult(SstvTxOutcome.Refused, ex.Block);
        }
        catch (OperationCanceledException)
        {
            result = new SstvTxResult(SstvTxOutcome.Aborted);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "SSTV transmit failed");
            result = new SstvTxResult(SstvTxOutcome.Failed, Detail: ex.Message);
        }
        finally
        {
            monitorCts.Cancel();
            _audio.Silence();
            lock (_gate)
            {
                _ptt.UnkeyNow();
                result = session.StopReason ?? result;
            }

            IsMonitoring = false;
            if (duplex)
                _host.EndDownlinkMonitor();
        }

        try
        {
            await monitor.ConfigureAwait(false);
            _ptt.ReleasePort();
            _audio.Close();
            if (held)
                _rig.ReleaseSameBandTransmitHold();
            if (resume && !_disposed)
                await _host.ResumeReceiveAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "SSTV transmit clean-up failed");
        }
        finally
        {
            lock (_gate)
            {
                _session = null;
                TransmitActivity.SstvEnded();
            }

            session.Cts.Dispose();
        }

        Log.Information("SSTV transmit ended: {Outcome} {Block}", result.Outcome, result.Block);
        return result;
    }

    private async Task MonitorAsync(Session session, SstvTxStation started, PttOptions options, bool blockBelow, TimeSpan limit, CancellationToken ct)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            while (true)
            {
                await Task.Delay(PollInterval, ct).ConfigureAwait(false);
                if (clock.Elapsed >= limit)
                {
                    Log.Warning("SSTV transmit watchdog unkeyed the radio after {Seconds:0} s", limit.TotalSeconds);
                    Stop(new SstvTxResult(SstvTxOutcome.Watchdog), session);
                    return;
                }

                SstvTxBlock block;
                try
                {
                    block = SstvTxGate.CheckWhileSending(started, _host.ReadStation(), options, blockBelow);
                }
                catch (Exception ex)
                {
                    Log.Warning(ex, "SSTV transmit could not read the station");
                    Stop(new SstvTxResult(SstvTxOutcome.Failed, Detail: ex.Message), session);
                    return;
                }

                if (block != SstvTxBlock.None)
                {
                    Stop(new SstvTxResult(SstvTxOutcome.Stopped, block), session);
                    return;
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    public void Dispose()
    {
        _disposed = true;
        TransmitActivity.SstvAbortRequested -= Abort;
        Abort();
        _ptt.Dispose();
        _audio.Dispose();
    }

    private sealed class GateException(SstvTxBlock block) : Exception
    {
        public SstvTxBlock Block { get; } = block;
    }
}
