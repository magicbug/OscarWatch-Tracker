using System.Collections.Concurrent;
using OscarWatch.Diagnostics;
using OscarWatch.Core.Hardware;
using OscarWatch.Core.Models;
using OscarWatch.Core.Orbit;
using OscarWatch.Core.Rotator;
using OscarWatch.Core.Services;
using Serilog;

namespace OscarWatch.Rotator;

/// <summary>
/// All rotator I/O runs on a dedicated background thread; the UI only enqueues commands and reads status.
/// </summary>
public sealed class RotatorController : IRotatorController, IDisposable
{
    private static readonly ILogger Log = Serilog.Log.ForContext<RotatorController>();
    private readonly ThrottledLogger _connectFailureLog = new(Log);
    private static readonly TimeSpan LoopInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan CommandWaitTimeout = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Consecutive below-threshold / missing-target ticks required before park-after-pass
    /// once this pass has already been tracking. Prevents a single glitch tick at AOS from
    /// slewing home and then resuming.
    /// </summary>
    internal const int ParkAfterPassConfirmTicks = 3;

    private const int MaxAutomaticParkRetries = 3;

    /// <summary>
    /// Polled change between consecutive reads that counts as still slewing. One degree of
    /// encoder jitter on a stopped rotator must not suppress the arrival retry.
    /// </summary>
    internal const int StillSlewingThresholdDeg = 2;

    /// <summary>Clock for the no-feedback overlap unwind wait. Tests replace it.</summary>
    internal Func<DateTime> UtcNow { get; set; } = static () => DateTime.UtcNow;

    /// <summary>Maximum wait for an active network probe on the worker thread. Tests can shorten it.</summary>
    internal TimeSpan ActiveProbeWaitTimeout { get; set; } = CommandWaitTimeout;

    private readonly Func<RotatorSettings, IRotatorDriver>? _driverFactory;
    private readonly IOrbitPropagator? _propagator;
    private readonly ISettingsService? _settingsService;
    private readonly object _statusLock = new();
    private readonly object _workerStartLock = new();
    private readonly object _probeReservationLock = new();
    private readonly Dictionary<(string Host, int Port), int> _reservedProbeEndpoints = new();

    private BlockingCollection<RotatorCommand>? _commands;
    private Thread? _worker;
    private int _disposed;
    private volatile bool _shutdownRequested;

    private IRotatorDriver? _rotator;
    private string? _connectedPort;
    private string? _connectedElevationPort;
    private int _connectedBaudRate;
    private string? _connectedNetworkHost;
    private int _connectedNetworkPort;
    private bool _connectedUsesNetworkEndpoint;
    private RotatorType _connectedType;
    private bool _connectedAzimuthOnly;
    private string? _lastTargetNoradId;
    private double? _lastAzimuth;
    private double? _lastElevation;
    private bool _parked;
    private bool _manualParkActive;
    private bool _standbyActive;
    private bool _standbyManualActive;
    private bool _trackingHoldAfterStop;
    /// <summary>
    /// Re-issue the last SetPosition while polled az/el is still outside the movement threshold.
    /// Cleared by Stop so a cancelled slew is not restarted.
    /// </summary>
    private bool _retryUntilArrived;
    /// <summary>True when the last poll moved by at least <see cref="StillSlewingThresholdDeg"/> since the one before.</summary>
    private bool _stillSlewing;
    /// <summary>True after we have commanded track for the current pass (el ≥ track start).</summary>
    private bool _passTrackingActive;
    private int _parkAfterPassStreak;
    /// <summary>
    /// Park from the overlap is two commands: a primary-band waypoint, then the park heading.
    /// A single command of 0° is satisfied at 360° on many 450° controllers.
    /// </summary>
    private bool _parkUnwindPending;
    private double _parkUnwindWaypointAz;
    private double _parkUnwindFinalAz;
    private double _parkUnwindFinalEl;
    private double _parkUnwindStartAz;
    private DateTime _parkUnwindCommandedUtc;
    private int _parkRetriesRemaining;
    private readonly AzimuthEndStopGuard _endStopGuard = new();
    private bool _endStopHeld;
    /// <summary>Long-way route round a non-north end stop, one leg at a time.</summary>
    private AzimuthReversalPlan? _reversal;
    private int _reversalLeg;
    private DateTime _reversalLegSentUtc;
    private double _reversalLegStartAz;
    /// <summary>One reversal attempt per pass, so a failed route cannot swing back and forth.</summary>
    private bool _reversalSpent;
    private (double? Azimuth, double? Elevation) _latestPoll;
    private double? _lastKnownAzimuth;
    private double? _lastKnownElevation;
    private int? _displayCommandedAzimuth;
    private int? _displayCommandedElevation;
    private int? _displayCompassAzimuth;

    private RotatorSettings _cachedSettings = new();
    private SatelliteTrackState? _cachedTarget;
    private RotatorConnectionKind _connectionKind = RotatorConnectionKind.Disconnected;
    private string? _connectionDetail;
    private string? _unconfirmedStopDetail;
    private RotatorPositionStatus _positionStatus = new(false, null, null);

    // Keyhole avoidance state
    private KeyholePlan? _keyholePlan;
    private bool _keyholeFlippedActive;
    private bool _isPrePositioning;
    private PassInfo? _activePassInfo;

    public RotatorController(
        Func<RotatorSettings, IRotatorDriver>? driverFactory = null,
        IOrbitPropagator? propagator = null,
        ISettingsService? settingsService = null)
    {
        _driverFactory = driverFactory;
        _propagator = propagator;
        _settingsService = settingsService;
    }

    public RotatorPositionStatus GetPositionStatus()
    {
        lock (_statusLock)
            return _positionStatus;
    }

    public RotatorConnectionTestResult? TryProbeNetworkConnection(
        RotatorSettings settings,
        Func<RotatorSettings, RotatorConnectionTestResult> standaloneProbe)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(standaloneProbe);

        if (!settings.UsesNetworkEndpoint || !settings.HasConfiguredEndpoint)
            return standaloneProbe(settings);

        var endpoint = NormalizeNetworkEndpoint(settings);

        while (true)
        {
            BlockingCollection<RotatorCommand>? queue = null;
            var reservedForStandalone = false;

            lock (_workerStartLock)
            {
                if (Volatile.Read(ref _disposed) != 0 || _shutdownRequested || _worker is not { IsAlive: true })
                {
                    AcquireProbeReservation(endpoint);
                    reservedForStandalone = true;
                }
                else
                {
                    queue = _commands;
                }
            }

            if (reservedForStandalone)
            {
                try
                {
                    return standaloneProbe(settings);
                }
                finally
                {
                    ReleaseProbeReservation(endpoint);
                }
            }

            if (queue is null)
                continue;

            var dispatch = new ProbeDispatchState();
            var command = new RotatorCommand(
                RotatorCommandKind.ProbeActiveNetwork,
                settings: new RotatorSettings
                {
                    Type = settings.Type,
                    TransportKind = settings.TransportKind,
                    NetworkHost = settings.NetworkHost,
                    NetworkPort = settings.NetworkPort,
                    AzimuthOnly = settings.AzimuthOnly
                })
            {
                ProbeDispatch = dispatch
            };

            try
            {
                queue.Add(command);
            }
            catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
            {
                continue;
            }

            if (!dispatch.Completion.Task.Wait(ActiveProbeWaitTimeout))
            {
                dispatch.MarkTimedOut(out var mustReleaseReservation);
                if (mustReleaseReservation)
                    ReleaseProbeReservation(endpoint);

                return new RotatorConnectionTestResult(
                    RotatorConnectionTestOutcome.Failed,
                    null,
                    null,
                    "Timed out waiting for the active rotator session.");
            }

            var decision = dispatch.Completion.Task.GetAwaiter().GetResult();
            if (decision.Kind == ActiveProbeDecisionKind.Completed)
                return decision.Result;

            if (decision.Kind == ActiveProbeDecisionKind.ReservedForStandalone)
            {
                try
                {
                    return standaloneProbe(settings);
                }
                finally
                {
                    ReleaseProbeReservation(endpoint);
                }
            }

            // Worker shut down before processing this command; loop once to re-check worker state.
        }
    }

    /// <summary>Enqueue latest pass/settings for the rotator thread (~1 Hz from UI).</summary>
    public void Update(RotatorSettings settings, SatelliteTrackState? target) =>
        Enqueue(new RotatorCommand(RotatorCommandKind.PublishTarget, settings, target));

    public void Park(RotatorSettings settings) =>
        Enqueue(new RotatorCommand(RotatorCommandKind.Park, settings));

    public void MoveTo(double azimuthDeg, double elevationDeg, RotatorSettings settings) =>
        Enqueue(new RotatorCommand(RotatorCommandKind.ManualMove, settings, azimuthDeg: azimuthDeg, elevationDeg: elevationDeg));

    public void Stop(RotatorSettings settings) =>
        Enqueue(new RotatorCommand(RotatorCommandKind.Stop, settings));

    public void ResumeTracking(RotatorSettings settings) =>
        Enqueue(new RotatorCommand(RotatorCommandKind.ResumeTracking, settings));

    public void SetStandby(bool active, RotatorSettings settings) =>
        Enqueue(new RotatorCommand(RotatorCommandKind.SetStandby, settings, standbyActive: active));

    public void Disconnect() =>
        Enqueue(new RotatorCommand(RotatorCommandKind.Disconnect));

    /// <summary>Disconnect and block until the rotator worker has closed the COM port.</summary>
    public void DisconnectAndWait() =>
        EnqueueAndWait(new RotatorCommand(RotatorCommandKind.Disconnect), TimeSpan.FromSeconds(3));

    /// <summary>Supply the active pass for keyhole planning and Smart450 north-cross detection.</summary>
    public void SetActivePass(PassInfo? pass) =>
        Enqueue(new RotatorCommand(RotatorCommandKind.SetActivePass, passInfo: pass));

    /// <summary>Synchronous tracking tick (unit tests).</summary>
    internal void UpdateSynchronously(RotatorSettings settings, SatelliteTrackState? target) =>
        EnqueueAndWait(new RotatorCommand(RotatorCommandKind.UpdateSynchronously, settings, target));

    /// <summary>Supply the active pass synchronously (unit tests).</summary>
    internal void SetActivePassSynchronously(PassInfo? pass) =>
        EnqueueAndWait(new RotatorCommand(RotatorCommandKind.SetActivePass, passInfo: pass));

    /// <summary>The current keyhole plan computed on target change (exposed for testing).</summary>
    internal KeyholePlan? CurrentKeyholePlan => _keyholePlan;

    /// <summary>Inject a keyhole plan directly for unit testing (bypasses planner).</summary>
    internal void SetKeyholePlanForTests(KeyholePlan? plan) => _keyholePlan = plan;

    /// <summary>Pass samples used for end-stop reversal instead of propagating the active pass (tests).</summary>
    internal IReadOnlyList<PassProfilePoint>? ReversalProfileForTests { get; set; }

    /// <summary>Whether flipped tracking is currently active (exposed for testing).</summary>
    internal bool IsKeyholeFlippedActive => _keyholeFlippedActive;

    /// <summary>Whether the controller is currently pre-positioning for a flipped pass (exposed for testing).</summary>
    internal bool IsPrePositioning => _isPrePositioning;

    /// <summary>Blocks until queued commands are processed (unit tests).</summary>
    internal void DrainCommandQueueForTests() =>
        EnqueueAndWait(new RotatorCommand(RotatorCommandKind.Drain));

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
            return;

        try
        {
            // Bypass Enqueue (disposed check) so Shutdown can still be delivered.
            if (_commands is not null && _worker is { IsAlive: true })
            {
                using var done = new ManualResetEventSlim(false);
                var command = new RotatorCommand(RotatorCommandKind.Shutdown) { Completed = done };
                _commands.Add(command);
                if (!done.Wait(TimeSpan.FromSeconds(3)))
                    Log.Warning("Rotator worker shutdown did not complete in time");
            }
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Rotator worker shutdown did not complete cleanly");
        }

        _worker?.Join(TimeSpan.FromSeconds(2));
        _commands?.Dispose();
        _commands = null;
    }

    private void Enqueue(RotatorCommand command)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) == 1, this);
        EnsureWorker();
        _commands!.Add(command);
    }

    private void EnqueueAndWait(RotatorCommand command, TimeSpan? timeout = null)
    {
        using var done = new ManualResetEventSlim(false);
        command.Completed = done;
        Enqueue(command);
        if (!done.Wait(timeout ?? CommandWaitTimeout))
            throw new TimeoutException("Rotator worker did not complete the command in time.");
    }

    private void EnsureWorker()
    {
        lock (_workerStartLock)
        {
            if (_worker is { IsAlive: true })
                return;

            _shutdownRequested = false;
            _commands = new BlockingCollection<RotatorCommand>();
            _worker = new Thread(WorkerLoop)
            {
                IsBackground = true,
                Name = "OscarWatch.Rotator"
            };
            _worker.Start();
        }
    }

    private void WorkerLoop()
    {
        try
        {
            while (!_shutdownRequested)
            {
                var ranSynchronousTracking = false;
                if (_commands!.TryTake(out var command, LoopInterval))
                {
                    ranSynchronousTracking = ProcessCommand(command);
                    ranSynchronousTracking |= DrainPendingCommands();
                }

                if (_shutdownRequested)
                    break;

                // UpdateSynchronously already ran tracking for this wake; do not double-count
                // park-after-pass confirm ticks (or send a duplicate track/park).
                if (!ranSynchronousTracking)
                    RunTrackingIteration();
                RefreshPositionSnapshot();
            }
        }
        finally
        {
            CompletePendingProbesAsStopped();
            TearDownRotator();
            RefreshPositionSnapshot();
        }
    }

    private bool DrainPendingCommands()
    {
        var ranSynchronousTracking = false;
        while (_commands!.TryTake(out var command, 0))
            ranSynchronousTracking |= ProcessCommand(command);
        return ranSynchronousTracking;
    }

    /// <returns>True when this command already ran <see cref="RunTrackingIteration"/>.</returns>
    private bool ProcessCommand(RotatorCommand command)
    {
        var ranSynchronousTracking = false;
        try
        {
            switch (command.Kind)
            {
                case RotatorCommandKind.PublishTarget:
                    _cachedSettings = command.Settings;
                    _cachedTarget = command.Target;
                    break;

                case RotatorCommandKind.UpdateSynchronously:
                    _cachedSettings = command.Settings;
                    _cachedTarget = command.Target;
                    RunTrackingIteration();
                    ranSynchronousTracking = true;
                    break;

                case RotatorCommandKind.Park:
                    _cachedSettings = command.Settings;
                    ParkOnWorker(command.Settings);
                    break;

                case RotatorCommandKind.ManualMove:
                    _cachedSettings = command.Settings;
                    ManualMoveOnWorker(command.Settings, command.AzimuthDeg!.Value, command.ElevationDeg!.Value);
                    break;

                case RotatorCommandKind.Stop:
                    _cachedSettings = command.Settings;
                    StopOnWorker(command.Settings);
                    break;

                case RotatorCommandKind.ResumeTracking:
                    _cachedSettings = command.Settings;
                    _trackingHoldAfterStop = false;
                    _unconfirmedStopDetail = null;
                    break;

                case RotatorCommandKind.SetStandby:
                    _cachedSettings = command.Settings;
                    SetStandbyOnWorker(command.StandbyActive!.Value, command.Settings);
                    break;

                case RotatorCommandKind.SetActivePass:
                    _activePassInfo = command.PassInfo;
                    RecomputeKeyholePlan(_cachedSettings);
                    break;

                case RotatorCommandKind.Disconnect:
                    // Clear cached settings so the tracking loop does not reopen the port.
                    _cachedSettings = new RotatorSettings();
                    _cachedTarget = null;
                    TearDownRotator();
                    ResetTrackingState();
                    _connectionKind = RotatorConnectionKind.Disconnected;
                    _connectionDetail = null;
                    break;

                case RotatorCommandKind.Drain:
                    break;

                case RotatorCommandKind.ProbeActiveNetwork:
                    HandleProbeActiveNetworkOnWorker(command.Settings, command.ProbeDispatch);
                    break;

                case RotatorCommandKind.Shutdown:
                    _shutdownRequested = true;
                    break;
            }
        }
        finally
        {
            RefreshPositionSnapshot();
            command.ProbeDispatch?.Completion.TrySetResult(ActiveProbeDecision.WorkerStopped);
            command.Completed?.Set();
        }

        return ranSynchronousTracking;
    }

    private void RunTrackingIteration()
    {
        var settings = _cachedSettings;
        if (!settings.Enabled)
        {
            TearDownRotator();
            ResetTrackingState();
            _connectionKind = RotatorConnectionKind.Disabled;
            _connectionDetail = null;
            return;
        }

        if (!settings.HasConfiguredEndpoint)
        {
            TearDownRotator();
            ResetTrackingState();
            _connectionKind = RotatorConnectionKind.NoPortSelected;
            _connectionDetail = null;
            return;
        }

        if (!EnsureConnected(settings))
            return;

        if (_unconfirmedStopDetail is not null && (_trackingHoldAfterStop || _standbyManualActive))
        {
            _connectionKind = RotatorConnectionKind.ConnectFailed;
            _connectionDetail = _unconfirmedStopDetail;
        }
        else
        {
            _connectionKind = RotatorConnectionKind.Connected;
            _connectionDetail = null;
        }

        PollPosition();

        if (_trackingHoldAfterStop && !_standbyActive)
            return;

        if (_standbyActive)
        {
            if (_standbyManualActive)
            {
                RetryLastCommandIfNotArrived(settings);
                return;
            }

            if (AdvanceParkUnwind(settings))
                return;

            if (settings.ParkAfterPass)
                TryPark(settings);
            return;
        }

        var target = _cachedTarget;
        if (target?.NoradId != _lastTargetNoradId)
        {
            var switchedSatellite = target?.NoradId is { } newId
                && _lastTargetNoradId is { } oldId
                && !string.Equals(newId, oldId, StringComparison.Ordinal);
            var acquiredFocus = target?.NoradId is not null && _lastTargetNoradId is null;

            _lastTargetNoradId = target?.NoradId;
            _lastAzimuth = null;
            _lastElevation = null;
            _parked = false;
            CancelReversal("the tracked satellite changed");
            _reversalSpent = false;
            ClearTrackingAzimuthDisplay();
            RecomputeKeyholePlan(settings);

            // Do not clear pass-tracking when the target briefly becomes null (glitch tick);
            // that is handled by park-after-pass confirm streak instead.
            if (switchedSatellite || acquiredFocus)
            {
                _passTrackingActive = false;
                _parkAfterPassStreak = 0;
            }
        }

        if (_manualParkActive)
        {
            if (target?.LookAngles is { } look && look.ElevationDeg >= settings.TrackStartElevationDeg)
            {
                if (!AdvanceParkUnwind(settings))
                    TryPark(settings);
                return;
            }

            // Pass ended (or idle manual park): release the hold so tracking can resume on the next rise.
            // Keep _parked true. The rotator is still at the park position.
            _manualParkActive = false;
        }

        // Keyhole pre-positioning: if we have a flipped plan and are in the pre-position window,
        // slew to the flipped start azimuth before AOS. After AOS, flipped tracking continues.
        if (TryHandleKeyholePrePosition(settings, target))
            return;

        if (target?.LookAngles is { } lookAngles)
        {
            if (lookAngles.ElevationDeg >= settings.TrackStartElevationDeg)
            {
                CancelParkUnwind();
                _parkAfterPassStreak = 0;
                _passTrackingActive = true;

                var az = lookAngles.AzimuthDeg;
                var ahead = target.AheadAzimuthDeg;

                // FlippedStart keeps the mirrored command for the whole pass, including
                // from AOS, so the pre-position slew is not undone below the keyhole threshold.
                var el = lookAngles.ElevationDeg;
                var flipped = !settings.IsAzimuthOnly && ShouldTrackFlipped();
                if (flipped)
                {
                    az = RotatorAzimuthPlanner.Normalize360(az + 180.0);
                    el = FlippedElevationDeg(el, settings.MaxElevationDeg);
                    ahead = null; // ahead azimuth not meaningful when flipped
                }

                if (flipped)
                    CancelReversal("flipped tracking took over");

                // A held flip never reached the hardware. Keep displaying the actual beam.
                if (AdvanceReversal(settings, el))
                {
                    _keyholeFlippedActive = false;
                    _isPrePositioning = false;
                }
                else if (TryTrack(settings, az, el, ahead))
                {
                    _keyholeFlippedActive = flipped;
                    _isPrePositioning = false;
                }
                else if (!flipped && _endStopHeld && TryStartReversal(settings, el))
                {
                    _keyholeFlippedActive = false;
                    _isPrePositioning = false;
                }
            }
            else
            {
                EndPassReversal();
                _keyholeFlippedActive = false;
                if (!AdvanceParkUnwind(settings))
                    ConsiderParkAfterPass(settings);
            }
        }
        else
        {
            EndPassReversal();
            _keyholeFlippedActive = false;
            if (!AdvanceParkUnwind(settings))
                ConsiderParkAfterPass(settings);
        }
    }

    /// <summary>
    /// Parks when the satellite is below track-start (or target is missing).
    /// Before this pass has tracked, parks immediately (idle / waiting for AOS).
    /// After tracking has started, requires <see cref="ParkAfterPassConfirmTicks"/> consecutive
    /// end-of-pass ticks so a single bad sample cannot interrupt the pass.
    /// </summary>
    private void ConsiderParkAfterPass(RotatorSettings settings)
    {
        if (!settings.ParkAfterPass)
        {
            _parkAfterPassStreak = 0;
            return;
        }

        if (!_passTrackingActive)
        {
            TryPark(settings, afterPass: true);
            return;
        }

        _parkAfterPassStreak++;
        if (_parkAfterPassStreak < ParkAfterPassConfirmTicks)
            return;

        TryPark(settings, afterPass: true);
        _passTrackingActive = false;
        _parkAfterPassStreak = 0;
    }

    private void ParkOnWorker(RotatorSettings settings)
    {
        if (!settings.Enabled || !settings.HasConfiguredEndpoint)
            return;

        if (!EnsureConnected(settings))
            return;

        _trackingHoldAfterStop = false;
        CancelReversal("park was requested");
        if (settings.UsesAzimuthEndStopGuard)
            PollPosition();

        if (_standbyActive)
        {
            _standbyManualActive = false;
            _parked = false;
            TryPark(settings, force: true);
            PollPosition();
            return;
        }

        _manualParkActive = true;
        _parked = false;
        _passTrackingActive = false;
        _parkAfterPassStreak = 0;
        TryPark(settings, force: true);
        PollPosition();
    }

    private void ManualMoveOnWorker(RotatorSettings settings, double azimuthDeg, double elevationDeg)
    {
        if (!_standbyActive)
            return;

        if (!settings.Enabled || !settings.HasConfiguredEndpoint)
            return;

        if (!EnsureConnected(settings))
            return;

        if (settings.UsesAzimuthEndStopGuard)
            PollPosition();
        if (_rotator is null)
            return;

        var (az, el) = RotatorCalibration.ApplyOffsets(azimuthDeg, elevationDeg, settings);
        if (settings.IsAzimuthOnly)
            el = 0;

        _standbyManualActive = true;
        _unconfirmedStopDetail = null;
        _parked = false;
        CancelParkUnwind();
        CancelReversal("a manual move was requested");
        if (!AllowAzimuth(az))
        {
            _retryUntilArrived = false;
            ClearTrackingAzimuthDisplay();
            return;
        }
        _displayCommandedAzimuth = (int)Math.Round(az);
        _displayCommandedElevation = settings.IsAzimuthOnly ? null : (int)Math.Round(el);
        _displayCompassAzimuth = (int)Math.Round(RotatorAzimuthPlanner.Normalize360(az));

        try
        {
            if (RotatorTrace.IsActive)
                RotatorTrace.Event($"Manual move to az {az:0} el {el:0} (asked for az {azimuthDeg:0} el {elevationDeg:0} before offsets)");
            _rotator.SetPosition(az, el, settings);
            _endStopGuard.Sent(az, _latestPoll.Azimuth);
            RememberSlewTarget(az, el, settings);
        }
        catch (Exception ex)
        {
            RotatorTrace.Event($"Manual move failed: {ex.GetType().Name}: {ex.Message}");
            Log.Warning(ex, "Rotator manual move failed at Az={Az} El={El}", az, el);
            TearDownRotator();
        }

        PollPosition();
    }

    private void StopOnWorker(RotatorSettings settings)
    {
        // Hold tracking and cancel pending moves/park-unwind immediately before attempting
        // hardware I/O so a disconnected controller or rejected Stop command cannot allow
        // the next tracking tick to resume slewing without an explicit Resume.
        _endStopHeld = false;
        _retryUntilArrived = false;
        CancelParkUnwind();
        CancelReversal("Stop was pressed");
        if (_standbyActive)
            _standbyManualActive = true; // Stop also cancels a park waiting for a safe route.
        else
            _trackingHoldAfterStop = true;

        if (!settings.Enabled || !settings.HasConfiguredEndpoint)
            return;

        if (!EnsureConnected(settings))
        {
            var reason = string.IsNullOrWhiteSpace(_connectionDetail)
                ? "Hardware stop not confirmed: controller is not connected."
                : $"Hardware stop not confirmed: {_connectionDetail}";
            _unconfirmedStopDetail = reason;
            _connectionKind = RotatorConnectionKind.ConnectFailed;
            _connectionDetail = reason;
            RotatorTrace.Event("Stop held locally; hardware stop not confirmed (not connected)");
            return;
        }

        if (_rotator is null)
            return;

        try
        {
            RotatorTrace.Event("Stop");
            _rotator.Stop();
            _unconfirmedStopDetail = null;
        }
        catch (Exception ex)
        {
            var reason = $"Hardware stop not confirmed: {ex.Message}";
            _unconfirmedStopDetail = reason;
            RotatorTrace.Event($"Stop held locally; hardware stop not confirmed ({ex.GetType().Name}: {ex.Message})");
            Log.Warning(ex, "Rotator stop was not confirmed by hardware; tracking remains held");
            TearDownRotator();
            _connectionKind = RotatorConnectionKind.ConnectFailed;
            _connectionDetail = reason;
            return;
        }

        PollPosition();
    }

    private void SetStandbyOnWorker(bool active, RotatorSettings settings)
    {
        _cachedSettings = settings;
        _standbyActive = active;
        _endStopHeld = false;
        CancelReversal("standby changed");

        if (!active)
        {
            _lastTargetNoradId = null;
            _lastAzimuth = null;
            _lastElevation = null;
            _parked = false;
            _parkUnwindPending = false;
            _manualParkActive = false;
            _standbyManualActive = false;
            _trackingHoldAfterStop = false;
            _unconfirmedStopDetail = null;
            _retryUntilArrived = false;
            _passTrackingActive = false;
            _parkAfterPassStreak = 0;
            return;
        }

        _manualParkActive = false;
        _standbyManualActive = false;

        if (!settings.Enabled || !settings.HasConfiguredEndpoint)
            return;

        if (!EnsureConnected(settings))
            return;

        _parked = false;
        if (settings.ParkAfterPass)
        {
            if (settings.UsesAzimuthEndStopGuard)
                PollPosition();
            TryPark(settings);
        }
        PollPosition();
    }

    private void TearDownRotator()
    {
        _rotator?.Dispose();
        _rotator = null;
        _connectedPort = null;
        _connectedElevationPort = null;
        _connectedBaudRate = 0;
        _connectedNetworkHost = null;
        _connectedNetworkPort = 0;
        _connectedUsesNetworkEndpoint = false;
        _connectedType = default;
        _connectedAzimuthOnly = false;
        _endStopGuard.Reset();
        _endStopHeld = false;
        _reversal = null;
        _latestPoll = default;
        _lastKnownAzimuth = null;
        _lastKnownElevation = null;
        _stillSlewing = false;
    }

    private void ResetTrackingState()
    {
        _lastTargetNoradId = null;
        _lastAzimuth = null;
        _lastElevation = null;
        _parked = false;
        _manualParkActive = false;
        // Standby belongs to the main window, which does not resend it after a disconnect.
        _standbyManualActive = false;
        _trackingHoldAfterStop = false;
        _unconfirmedStopDetail = null;
        _retryUntilArrived = false;
        _passTrackingActive = false;
        _parkAfterPassStreak = 0;
        _parkUnwindPending = false;
        _displayCommandedAzimuth = null;
        _displayCommandedElevation = null;
        _displayCompassAzimuth = null;
        _keyholePlan = null;
        _keyholeFlippedActive = false;
        _isPrePositioning = false;
        _reversal = null;
        _reversalSpent = false;
    }

    private void RefreshPositionSnapshot()
    {
        lock (_statusLock)
            _positionStatus = new(
                _rotator is not null,
                DisplayDegrees(_lastKnownAzimuth),
                DisplayDegrees(_lastKnownElevation),
                _displayCommandedAzimuth,
                _displayCompassAzimuth,
                _parked,
                _connectionKind,
                _connectionDetail,
                IsKeyholeAvoidanceActive: _keyholeFlippedActive,
                IsPrePositioning: _isPrePositioning,
                IsTrackingHeld: _trackingHoldAfterStop,
                CommandedElevationDeg: _displayCommandedElevation,
                IsEndStopHeld: _endStopHeld,
                IsEndStopReversing: _reversal is not null);
    }

    private void ClearTrackingAzimuthDisplay()
    {
        _displayCommandedAzimuth = null;
        _displayCommandedElevation = null;
        _displayCompassAzimuth = null;
    }

    /// <summary>
    /// Recomputes the keyhole plan based on current settings, active pass, and target.
    /// If keyhole avoidance is disabled, the propagator is unavailable, or no active pass is set,
    /// the plan is cleared and normal tracking proceeds.
    /// </summary>
    private void RecomputeKeyholePlan(RotatorSettings settings)
    {
        _keyholeFlippedActive = false;

        if (!settings.KeyholeAvoidanceEnabled
            || settings.IsAzimuthOnly
            || settings.ElevationRange != RotatorElevationRange.Deg180
            || _propagator is null
            || _activePassInfo is null)
        {
            _keyholePlan = null;
            return;
        }

        var target = _cachedTarget;
        if (target is null)
        {
            _keyholePlan = null;
            return;
        }

        var site = _settingsService?.Current.GroundStation ?? new GroundStation();

        try
        {
            var profile = PassProfileBuilder.Build(_activePassInfo, target.NoradId, site, _propagator);
            if (profile is null)
            {
                Log.Information("Keyhole planning: profile build returned null (too many propagation failures), falling back to normal tracking");
                _keyholePlan = null;
                return;
            }

            var plannerSettings = new KeyholePlannerSettings(
                settings.KeyholeThresholdDeg,
                settings.SlewRateDegPerSec,
                settings.ParkAzimuthDeg);

            _keyholePlan = KeyholePlanner.Analyse(profile, plannerSettings);

            if (_keyholePlan.Strategy == KeyholeStrategy.Normal)
            {
                Log.Debug("Keyhole planning: pass classified as Normal (flipped not beneficial)");
            }
            else
            {
                Log.Information(
                    "Keyhole planning: FlippedStart recommended for {NoradId}, flipped az={FlippedAz:F1}°, lead time={LeadTime}",
                    target.NoradId,
                    _keyholePlan.FlippedStartAzimuthDeg,
                    _keyholePlan.PrePositionLeadTime);
            }
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Keyhole planning failed, falling back to normal tracking");
            _keyholePlan = null;
        }
    }

    /// <summary>
    /// Handles the keyhole pre-positioning branch. If a FlippedStart plan is active and the
    /// current time is within the pre-position window (AOS − PrePositionLeadTime to AOS),
    /// commands the rotator to slew to the flipped start azimuth at the mirrored
    /// track-start elevation (180° minus the sky floor, and the floor is not below 0°).
    /// Returns true if pre-positioning was handled (caller should return early), false otherwise.
    /// </summary>
    private bool TryHandleKeyholePrePosition(RotatorSettings settings, SatelliteTrackState? target)
    {
        // Only applies if we have a flipped plan with pre-position data
        if (settings.IsAzimuthOnly
            || _keyholePlan?.Strategy != KeyholeStrategy.FlippedStart
            || _keyholePlan.FlippedStartAzimuthDeg is null
            || _keyholePlan.PrePositionLeadTime is null
            || _activePassInfo is null)
        {
            _isPrePositioning = false;
            return false;
        }

        var now = DateTime.UtcNow;
        var aosUtc = _activePassInfo.AosUtc;
        var prePositionStart = aosUtc - _keyholePlan.PrePositionLeadTime.Value;

        // If we are past AOS, pre-positioning window has closed — let normal/flipped tracking handle it
        if (now >= aosUtc)
        {
            _isPrePositioning = false;
            return false;
        }

        // If we are before the pre-position start time, nothing to do yet
        if (now < prePositionStart)
        {
            _isPrePositioning = false;
            return false;
        }

        // We are in the pre-position window: AOS - PrePositionLeadTime ≤ now < AOS
        // Check if there is insufficient lead time (already past the point where we could complete the slew)
        var remainingTime = aosUtc - now;
        if (remainingTime < TimeSpan.FromSeconds(1))
        {
            // Insufficient lead time — fall back to normal tracking
            Log.Information("Keyhole pre-positioning: insufficient lead time ({Remaining}s remaining), falling back to normal tracking",
                remainingTime.TotalSeconds);
            _isPrePositioning = false;
            return false;
        }

        // Slew to the flipped beam: azimuth + 180°, elevation mirrored about 90°
        // so the antenna is already looking at the AOS azimuth.
        var skyFloor = KeyholePrePositionElevationDeg(settings);
        CancelParkUnwind();
        _isPrePositioning = TryTrack(
            settings,
            _keyholePlan.FlippedStartAzimuthDeg.Value,
            FlippedElevationDeg(skyFloor, settings.MaxElevationDeg),
            null);
        return true;
    }

    /// <summary>
    /// Sky elevation used as the floor when pre-positioning before AOS.
    /// Follows <see cref="RotatorSettings.TrackStartElevationDeg"/>, clamped to 0° so a
    /// default below-horizon track-start still pre-positions on the horizon.
    /// The rotator command is <see cref="FlippedElevationDeg"/> of this value.
    /// </summary>
    internal static double KeyholePrePositionElevationDeg(RotatorSettings settings) =>
        Math.Max(0, settings.TrackStartElevationDeg);

    /// <summary>
    /// Rotator elevation for a flipped over-the-top command.
    /// Sky elevation ε maps to 180° − ε, clamped to the rotator elevation range,
    /// so azimuth + 180° still points at the satellite.
    /// </summary>
    internal static double FlippedElevationDeg(double skyElevationDeg, double maxElevationDeg) =>
        Math.Clamp(180.0 - skyElevationDeg, 0, maxElevationDeg);

    /// <summary>
    /// True when the active plan is <see cref="KeyholeStrategy.FlippedStart"/>.
    /// A flipped plan offsets azimuth by 180° for the whole pass, from AOS until the
    /// satellite drops below track-start, matching the pre-position heading.
    /// The keyhole threshold chooses which passes are planned as flipped. It does not
    /// delay that offset until elevation reaches the threshold.
    /// </summary>
    private bool ShouldTrackFlipped() =>
        _keyholePlan?.Strategy == KeyholeStrategy.FlippedStart;

    private bool EnsureConnected(RotatorSettings settings)
    {
        if (_rotator is not null
            && _connectedType == settings.Type
            && _connectedUsesNetworkEndpoint == settings.UsesNetworkEndpoint
            && _connectedAzimuthOnly == settings.IsAzimuthOnly
            && ConnectionIdentityMatches(settings))
            return true;

        if (IsProbeEndpointReserved(settings))
            return false;

        var endpoint = FormatEndpoint(settings);
        TearDownRotator();

        try
        {
            _rotator = _driverFactory?.Invoke(settings) ?? RotatorDriverFactory.Create(settings);
            _rotator.Open();

            _connectedPort = settings.Port;
            _connectedElevationPort = settings.ElevationPort;
            _connectedBaudRate = settings.BaudRate;
            _connectedNetworkHost = settings.NetworkHost;
            _connectedNetworkPort = settings.NetworkPort;
            _connectedUsesNetworkEndpoint = settings.UsesNetworkEndpoint;
            _connectedType = settings.Type;
            _connectedAzimuthOnly = settings.IsAzimuthOnly;
            _parkRetriesRemaining = MaxAutomaticParkRetries;
            if (_connectedAzimuthOnly)
                _displayCommandedElevation = null;

            _connectFailureLog.Reset();
            if (RotatorTrace.IsActive)
                RotatorTrace.Event($"Connected: {settings.Type} on {endpoint}, baud {settings.BaudRate}, azimuth only {settings.IsAzimuthOnly}, max azimuth {settings.MaxAzimuthDeg}, threshold {settings.MovementThresholdDeg}°");
            return true;
        }
        catch (Exception ex)
        {
            RotatorTrace.Event($"Connect failed on {endpoint}: {ex.GetType().Name}: {ex.Message}");
            _connectFailureLog.Warning(ex, "Rotator connect failed on {Endpoint}", endpoint);
            _connectionKind = RotatorConnectionKind.ConnectFailed;
            _connectionDetail = ex.Message;
            TearDownRotator();
            return false;
        }
    }

    private bool ConnectionIdentityMatches(RotatorSettings settings)
    {
        if (settings.UsesNetworkEndpoint)
        {
            return string.Equals(
                    (_connectedNetworkHost ?? "").Trim(),
                    (settings.NetworkHost ?? "").Trim(),
                    StringComparison.OrdinalIgnoreCase)
                && _connectedNetworkPort == settings.NetworkPort;
        }

        if (settings.UsesDualSerialPorts)
        {
            return string.Equals(_connectedPort, settings.Port, StringComparison.OrdinalIgnoreCase)
                && string.Equals(_connectedElevationPort, settings.ElevationPort, StringComparison.OrdinalIgnoreCase)
                && _connectedBaudRate == settings.BaudRate;
        }

        return _connectedPort == settings.Port
            && _connectedBaudRate == settings.BaudRate;
    }

    private static string FormatEndpoint(RotatorSettings settings)
    {
        if (settings.UsesNetworkEndpoint)
            return $"{settings.NetworkHost.Trim()}:{settings.NetworkPort}";

        if (settings.UsesDualSerialPorts)
            return $"{settings.Port.Trim()} + {settings.ElevationPort.Trim()}";

        return settings.Port;
    }

    private bool TryTrack(
        RotatorSettings settings,
        double azimuthDeg,
        double elevationDeg,
        double? aheadAzimuthDeg = null)
    {
        if (_rotator is null)
            return false;

        var commandAzInput = RotatorCalibration.ApplyAzimuthOffset(azimuthDeg, settings)
            ?? RotatorAzimuthPlanner.Normalize360(azimuthDeg);
        var commandEl = CommandElevation(settings, elevationDeg);
        var aheadForPlanner = RotatorCalibration.ApplyAzimuthOffset(aheadAzimuthDeg, settings);
        var remainingPathCrossesNorth = false;
        if (_activePassInfo is not null)
        {
            var losCompass = RotatorCalibration.ApplyAzimuthOffset(
                _activePassInfo.LosAzimuthDeg, settings);
            remainingPathCrossesNorth = losCompass is { } losAz
                && RotatorAzimuthPlanner.RemainingPathCrossesNorthEastToWest(
                    commandAzInput, losAz, aheadForPlanner);
        }

        var useSmartAzimuth = settings.SmartAzimuth450 && settings.SupportsSmartAzimuth450;
        var effectiveLastAzimuth = _lastAzimuth ?? _lastKnownAzimuth;
        var commandAz = useSmartAzimuth
            ? RotatorAzimuthPlanner.ResolveCommandAz(
                effectiveLastAzimuth,
                commandAzInput,
                settings.MaxAzimuthDeg,
                aheadForPlanner,
                remainingPathCrossesNorth)
            : commandAzInput;

        if (!AllowAzimuth(commandAz))
            return false;

        _displayCommandedAzimuth = (int)Math.Round(commandAz);
        _displayCommandedElevation = settings.IsAzimuthOnly ? null : (int)Math.Round(commandEl);
        _displayCompassAzimuth = (int)Math.Round(RotatorAzimuthPlanner.Normalize360(azimuthDeg));

        var first = _lastAzimuth is null || _lastElevation is null;
        var moved = !first
            && (Math.Abs(commandAz - _lastAzimuth!.Value) >= settings.MovementThresholdDeg
                || Math.Abs(commandEl - _lastElevation!.Value) >= settings.MovementThresholdDeg);
        var send = first || moved || HasOutstandingArrivalError(settings, commandAz, commandEl);

        if (!send)
            return true;

        try
        {
            if (RotatorTrace.IsActive)
            {
                var reason = first ? "first command" : moved ? "target moved past the threshold" : "not arrived, sending again";
                RotatorTrace.Event($"Track to az {commandAz:0.#} el {commandEl:0.#} ({reason}; polled az {Show(_latestPoll.Azimuth)} el {Show(_latestPoll.Elevation)})");
            }

            _rotator.SetPosition(commandAz, commandEl, settings);
            _endStopGuard.Sent(commandAz, _latestPoll.Azimuth);
            RememberSlewTarget(commandAz, commandEl, settings);
            _parked = false;
            // Poll before the worker signals command completion so GetPositionStatus
            // reflects commanded az/el without waiting for the next loop iteration.
            PollPosition();
            return true;
        }
        catch (Exception ex)
        {
            RotatorTrace.Event($"Track failed: {ex.GetType().Name}: {ex.Message}");
            Log.Warning(ex, "Rotator track failed at Az={Az} El={El}", commandAz, commandEl);
            TearDownRotator();
            return false;
        }
    }

    private void RememberSlewTarget(double az, double el, RotatorSettings settings)
    {
        // The RT-21 and Prosistel Combo accept tenths. Keep whole-degree retry targets for other drivers.
        var decimals = settings.Type == RotatorType.GreenHeronRt21
            || (settings.Type == RotatorType.Prosistel && settings.ProsistelProtocol == ProsistelProtocol.ComboAzEl)
            ? 1
            : 0;
        _lastAzimuth = Math.Round(az, decimals);
        _lastElevation = Math.Round(el, decimals);
        _retryUntilArrived = true;
    }

    private static double CommandElevation(RotatorSettings settings, double skyElevationDeg) =>
        settings.IsAzimuthOnly
            ? 0
            : Math.Clamp(skyElevationDeg + settings.ElevationOffsetDeg, 0, settings.MaxElevationDeg);

    /// <summary>
    /// After the end-stop guard holds a tracking move, plans the long way round to where the
    /// antenna can pick the pass up again and sends the first leg. Needs live azimuth feedback.
    /// </summary>
    private bool TryStartReversal(RotatorSettings settings, double skyElevationDeg)
    {
        if (!settings.ReverseAtAzimuthEndStop
            || !settings.UsesAzimuthEndStopGuard
            || _reversalSpent
            || _rotator is null
            || _latestPoll.Azimuth is not { } polled
            || _endStopGuard.TravelPosition(polled) is not { } from)
            return false;

        _reversalSpent = true;
        var profile = ReversalProfile();
        if (profile is null)
        {
            RotatorTrace.Event("End-stop reversal: no pass prediction for the tracked satellite. Holding.");
            return false;
        }

        var now = UtcNow();
        var commandPoints = profile.Select(p => p with
        {
            AzimuthDeg = RotatorCalibration.ApplyAzimuthOffset(p.AzimuthDeg, settings) ?? p.AzimuthDeg
        });
        var plan = AzimuthReversalPlanner.Plan(
            from, settings.AzimuthEndStopDeg, settings.SlewRateDegPerSec, now, commandPoints);
        if (plan is null)
        {
            RotatorTrace.Event("End-stop reversal: no point left in this pass the antenna can reach in time. Holding.");
            return false;
        }

        if (RotatorTrace.IsActive)
        {
            RotatorTrace.Event(
                $"End-stop reversal: {plan.TravelDeg:0}° the long way round via az {string.Join(", ", plan.WaypointsDeg.Select(w => w.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture)))}, " +
                $"picking the pass up at az {plan.InterceptAzimuthDeg:0.#} at {plan.InterceptUtc:HH:mm:ss} UTC (polled az {Show(polled)}, stop {settings.AzimuthEndStopDeg}).");
        }

        _reversal = plan;
        _reversalLeg = 0;
        return SendReversalLeg(settings, CommandElevation(settings, skyElevationDeg), startLeg: true);
    }

    /// <summary>
    /// Continues an end-stop reversal. Returns true when this tick is spent on it; false once
    /// the last leg is reached (tracking takes over on the same tick) or the reversal is abandoned.
    /// </summary>
    private bool AdvanceReversal(RotatorSettings settings, double skyElevationDeg)
    {
        if (_reversal is not { } plan)
            return false;
        if (_rotator is null)
        {
            _reversal = null;
            return false;
        }

        var commandEl = CommandElevation(settings, skyElevationDeg);
        var legAz = plan.WaypointsDeg[_reversalLeg];
        if (_latestPoll.Azimuth is { } polled
            && RotatorAzimuthPlanner.CompassSeparationDeg(polled, legAz) <= Math.Max(settings.MovementThresholdDeg, 2))
        {
            _reversalLeg++;
            if (_reversalLeg >= plan.WaypointsDeg.Count)
            {
                RotatorTrace.Event($"End-stop reversal complete at az {Show(polled)}. Tracking again.");
                _reversal = null;
                return false;
            }

            return SendReversalLeg(settings, commandEl, startLeg: true);
        }

        var legDistance = RotatorAzimuthPlanner.CompassSeparationDeg(_reversalLegStartAz, legAz);
        var allowed = AzimuthReversalPlanner.SlewSeconds(legDistance, settings.SlewRateDegPerSec) * 2 + 5;
        if (UtcNow() >= _reversalLegSentUtc.AddSeconds(allowed))
        {
            RotatorTrace.Event(
                $"End-stop reversal abandoned: az {legAz:0.#} not reached within {allowed:0} s (polled az {Show(_latestPoll.Azimuth)}). Check the slew rate setting.");
            _reversal = null;
            return false;
        }

        if (_lastElevation is not { } lastEl || Math.Abs(commandEl - lastEl) >= settings.MovementThresholdDeg)
            return SendReversalLeg(settings, commandEl, startLeg: false);
        return true;
    }

    private bool SendReversalLeg(RotatorSettings settings, double commandEl, bool startLeg)
    {
        if (_reversal is not { } plan || _rotator is null)
            return false;

        var az = plan.WaypointsDeg[_reversalLeg];
        if (!AllowAzimuth(az))
        {
            RotatorTrace.Event($"End-stop reversal abandoned: the end-stop guard refused leg az {az:0.#}.");
            _reversal = null;
            return false;
        }

        if (startLeg)
        {
            _reversalLegStartAz = _latestPoll.Azimuth ?? _lastKnownAzimuth ?? az;
            _reversalLegSentUtc = UtcNow();
        }

        _displayCommandedAzimuth = (int)Math.Round(az);
        _displayCommandedElevation = settings.IsAzimuthOnly ? null : (int)Math.Round(commandEl);
        _displayCompassAzimuth = (int)Math.Round(RotatorAzimuthPlanner.Normalize360(az - settings.AzimuthOffsetDeg));

        try
        {
            if (RotatorTrace.IsActive)
            {
                RotatorTrace.Event(
                    $"End-stop reversal leg {_reversalLeg + 1} of {plan.WaypointsDeg.Count} to az {az:0.#} el {commandEl:0.#} (polled az {Show(_latestPoll.Azimuth)} el {Show(_latestPoll.Elevation)})");
            }

            _rotator.SetPosition(az, commandEl, settings);
            _endStopGuard.Sent(az, _latestPoll.Azimuth);
            RememberSlewTarget(az, commandEl, settings);
            _parked = false;
            PollPosition();
            return true;
        }
        catch (Exception ex)
        {
            RotatorTrace.Event($"End-stop reversal failed: {ex.GetType().Name}: {ex.Message}");
            Log.Warning(ex, "Rotator end-stop reversal failed at Az={Az} El={El}", az, commandEl);
            TearDownRotator();
            return false;
        }
    }

    private IReadOnlyList<PassProfilePoint>? ReversalProfile()
    {
        if (ReversalProfileForTests is { } points)
            return points;
        if (_propagator is null
            || _activePassInfo is not { } pass
            || _cachedTarget?.NoradId is not { } noradId
            || !string.Equals(pass.NoradId, noradId, StringComparison.Ordinal))
            return null;

        var site = _settingsService?.Current.GroundStation ?? new GroundStation();
        try
        {
            return PassProfileBuilder.Build(pass, noradId, site, _propagator)?.Points;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "End-stop reversal: pass profile build failed");
            return null;
        }
    }

    private void CancelReversal(string reason)
    {
        if (_reversal is null)
            return;

        _reversal = null;
        RotatorTrace.Event($"End-stop reversal cancelled: {reason}.");
    }

    /// <summary>The satellite is below track start or gone: the next pass may reverse again.</summary>
    private void EndPassReversal()
    {
        CancelReversal("the pass ended");
        _reversalSpent = false;
    }

    private void TryPark(RotatorSettings settings, bool afterPass = false, bool force = false)
    {
        if (afterPass && !settings.ParkAfterPass)
            return;

        if (_rotator is null)
            return;

        if (!settings.SupportsSmartAzimuth450)
            CancelParkUnwind();
        if (_parkUnwindPending)
        {
            if (force)
            {
                _parkRetriesRemaining = MaxAutomaticParkRetries;
                SendParkAim(_parkUnwindWaypointAz, _parkUnwindFinalEl, settings, parked: false);
            }
            return;
        }

        var el = settings.IsAzimuthOnly ? 0 : settings.ParkElevationDeg;
        var plan = RotatorAzimuthPlanner.ResolveParkAzimuth(
            MechanicalAzimuthForPark(),
            settings.ParkAzimuthDeg,
            settings.SupportsSmartAzimuth450 ? settings.MaxAzimuthDeg : 360);
        var parkAim = settings.AzimuthEndStopDeg == 0 ? plan.FinalAzimuthDeg : settings.ParkAzimuthDeg;
        if (_parked && !force && !HasOutstandingArrivalError(settings, plan.FinalAzimuthDeg, el))
        {
            if (_endStopHeld)
                AllowAzimuth(parkAim);
            return;
        }
        if (settings.UsesAzimuthEndStopGuard && !AllowAzimuth(parkAim))
            return;

        if (force || !_parked || _lastAzimuth != plan.FinalAzimuthDeg || _lastElevation != el)
            _parkRetriesRemaining = MaxAutomaticParkRetries;
        else if (!TryTakeParkRetry())
            return;

        if (plan.NeedsUnwindFollowUp)
        {
            _parkUnwindPending = true;
            _parkUnwindWaypointAz = plan.AzimuthDeg;
            _parkUnwindFinalAz = plan.FinalAzimuthDeg;
            _parkUnwindFinalEl = el;
            _parkUnwindStartAz = MechanicalAzimuthForPark() ?? plan.AzimuthDeg;
            _parkUnwindCommandedUtc = UtcNow();
            if (RotatorTrace.IsActive)
            {
                RotatorTrace.Event(
                    $"Park unwind to az {plan.AzimuthDeg:0} before park az {plan.FinalAzimuthDeg:0} (overlap)");
            }

            SendParkAim(plan.AzimuthDeg, el, settings, parked: false);
            return;
        }

        if (RotatorTrace.IsActive)
            RotatorTrace.Event($"Park to az {plan.AzimuthDeg:0} el {el:0}{(afterPass ? " after the pass" : "")}");
        SendParkAim(plan.AzimuthDeg, el, settings, parked: true);
    }

    /// <summary>
    /// Continues an overlap unwind. Returns true when this tick is spent on that slew
    /// (waypoint not yet reached, or the park heading was just sent).
    /// </summary>
    private bool AdvanceParkUnwind(RotatorSettings settings)
    {
        if (!settings.SupportsSmartAzimuth450)
            CancelParkUnwind();
        if (!_parkUnwindPending || _rotator is null)
            return false;

        if (!UnwindWaypointReached(settings))
        {
            if (HasOutstandingArrivalError(settings, _parkUnwindWaypointAz, _parkUnwindFinalEl) && TryTakeParkRetry())
                SendParkAim(_parkUnwindWaypointAz, _parkUnwindFinalEl, settings, parked: false);
            return true;
        }

        var finalAz = _parkUnwindFinalAz;
        var finalEl = _parkUnwindFinalEl;
        _parkUnwindPending = false;
        if (RotatorTrace.IsActive)
            RotatorTrace.Event($"Park unwind complete, continuing to az {finalAz:0} el {finalEl:0}");
        SendParkAim(finalAz, finalEl, settings, parked: true);
        return true;
    }

    /// <summary>
    /// With position feedback, wait until the rotator has stopped on the waypoint.
    /// Without it, wait out the slew from the overlap angle so a following park
    /// command of 0° is not applied while the mechanism is still in the overlap.
    /// </summary>
    private bool UnwindWaypointReached(RotatorSettings settings)
    {
        if (_latestPoll.Azimuth is { } az)
        {
            return !_stillSlewing
                && Math.Abs(az - _parkUnwindWaypointAz) < settings.MovementThresholdDeg;
        }

        // A dropped reply from a reporting controller cannot confirm the waypoint.
        if (_lastKnownAzimuth.HasValue)
            return false;

        var rate = Math.Max(settings.SlewRateDegPerSec, 0.1);
        var distance = Math.Abs(_parkUnwindStartAz - _parkUnwindWaypointAz);
        var seconds = distance / rate * 1.25 + 2;
        return UtcNow() >= _parkUnwindCommandedUtc.AddSeconds(seconds);
    }

    /// <summary>
    /// Last commanded or reported angle, preferring one that is still in the overlap.
    /// A compass-normalised poll (for example 20°) must not hide a commanded 380°.
    /// </summary>
    private double? MechanicalAzimuthForPark()
    {
        if (_lastAzimuth is >= 360)
            return _lastAzimuth;
        if (_lastKnownAzimuth is >= 360)
            return _lastKnownAzimuth;
        return _lastKnownAzimuth ?? _lastAzimuth;
    }

    private void CancelParkUnwind()
    {
        if (!_parkUnwindPending)
            return;

        _parkUnwindPending = false;
        if (_lastKnownAzimuth is { } az)
            _lastAzimuth = az;
        else if (_parkUnwindStartAz >= 360)
            _lastAzimuth = _parkUnwindStartAz;
    }

    private void SendParkAim(double azimuthDeg, double elevationDeg, RotatorSettings settings, bool parked)
    {
        if (_rotator is null)
            return;

        try
        {
            _rotator.SetPosition(azimuthDeg, elevationDeg, settings);
            _endStopGuard.Sent(azimuthDeg, _latestPoll.Azimuth);
            _lastAzimuth = azimuthDeg;
            _lastElevation = elevationDeg;
            _retryUntilArrived = true;
            _parked = parked;
            if (parked)
            {
                _parkUnwindPending = false;
                ClearTrackingAzimuthDisplay();
                return;
            }

            _displayCommandedAzimuth = (int)Math.Round(azimuthDeg);
            _displayCommandedElevation = settings.IsAzimuthOnly ? null : (int)Math.Round(elevationDeg);
            _displayCompassAzimuth = (int)Math.Round(RotatorAzimuthPlanner.Normalize360(azimuthDeg));
        }
        catch (Exception ex)
        {
            _parkUnwindPending = false;
            RotatorTrace.Event($"Park failed: {ex.GetType().Name}: {ex.Message}");
            Log.Warning(ex, "Rotator park failed");
            TearDownRotator();
        }
    }

    private bool TryTakeParkRetry()
    {
        if (_parkRetriesRemaining == 0)
            return false;

        if (--_parkRetriesRemaining == 0)
            RotatorTrace.Event("Sending the last automatic park retry for this park operation.");
        return true;
    }

    /// <summary>
    /// Re-sends the last commanded az/el when hardware feedback still shows the beam short of the target.
    /// Used in standby after a manual Rotate so a noisy encoder stop does not leave the antenna off-pointed.
    /// </summary>
    private void RetryLastCommandIfNotArrived(RotatorSettings settings)
    {
        if (_rotator is null || !_retryUntilArrived)
            return;
        if (_lastAzimuth is not { } az || _lastElevation is not { } el)
            return;
        if (!HasOutstandingArrivalError(settings, az, el))
        {
            if (_endStopHeld)
                AllowAzimuth(az);
            return;
        }
        if (!AllowAzimuth(az))
            return;

        try
        {
            if (RotatorTrace.IsActive)
                RotatorTrace.Event($"Not arrived and not moving: polled az {Show(_latestPoll.Azimuth)} el {Show(_latestPoll.Elevation)}, target az {az:0.#} el {el:0.#}. Sending the target again.");
            _rotator.SetPosition(az, el, settings);
            _endStopGuard.Sent(az, _latestPoll.Azimuth);
            PollPosition();
        }
        catch (Exception ex)
        {
            RotatorTrace.Event($"Arrival retry failed: {ex.GetType().Name}: {ex.Message}");
            Log.Warning(ex, "Rotator arrival retry failed at Az={Az} El={El}", az, el);
            TearDownRotator();
        }
    }

    /// <summary>
    /// True when polled az or el is still outside the movement threshold of the commanded position
    /// and the rotator has stopped moving. A rotator that is still slewing is not sent the same
    /// target again. Missing feedback (null poll, SAEBRTrack) is treated as unknown, not as a miss,
    /// so we do not spam.
    /// </summary>
    private bool HasOutstandingArrivalError(RotatorSettings settings, double commandAz, double commandEl)
    {
        if (!_retryUntilArrived || _stillSlewing)
            return false;

        var threshold = settings.MovementThresholdDeg;
        var azimuthOff = _latestPoll.Azimuth is { } az
            && !RotatorAzimuthPlanner.IsWithinAzimuthThreshold(az, commandAz, threshold);
        var elevationOff = _latestPoll.Elevation is { } el
            && Math.Abs(el - commandEl) >= threshold;
        return azimuthOff || elevationOff;
    }

    private void PollPosition()
    {
        if (_rotator is null)
            return;

        if (_rotator is Gs232Rotator gs232)
            gs232.CommandGapMs = _cachedSettings.CommandGapMs;

        try
        {
            var (az, el) = _rotator.GetPositionDegrees();
            if (_connectedAzimuthOnly)
                el = null;
            _stillSlewing = (_latestPoll.Azimuth is { } previousAz && az is { } currentAz
                    && RotatorAzimuthPlanner.CompassSeparationDeg(previousAz, currentAz) >= StillSlewingThresholdDeg)
                || (_latestPoll.Elevation is { } previousEl && el is { } currentEl
                    && Math.Abs(previousEl - currentEl) >= StillSlewingThresholdDeg);
            _latestPoll = (az, el);
            _endStopGuard.Observe(_cachedSettings, az);
            if (!_cachedSettings.UsesAzimuthEndStopGuard)
                _endStopHeld = false;
            _lastKnownAzimuth = az ?? _lastKnownAzimuth;
            _lastKnownElevation = el ?? _lastKnownElevation;

            if (RotatorTrace.IsActive)
                RotatorTrace.Write("POS", $"az {Show(az)} el {Show(el)}{(_stillSlewing ? ", moving" : "")}");
        }
        catch (Exception ex)
        {
            RotatorTrace.Event($"Position poll failed: {ex.GetType().Name}: {ex.Message}. Closing the connection.");
            Log.Debug(ex, "Rotator position poll failed");
            TearDownRotator();
        }
    }

    private bool AllowAzimuth(double target)
    {
        var held = _cachedSettings.UsesAzimuthEndStopGuard
            && !_endStopGuard.Allows(target, _latestPoll.Azimuth, _lastKnownAzimuth);
        if (held && !_endStopHeld && RotatorTrace.IsActive)
            RotatorTrace.Event($"Azimuth end-stop hold: target {Show(target)}, polled {Show(_latestPoll.Azimuth)}, stop {_cachedSettings.AzimuthEndStopDeg}.");
        _endStopHeld = held;
        return !held;
    }

    private static string Show(double? degrees) => degrees?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "none";

    private static int? DisplayDegrees(double? degrees) => degrees is { } d ? (int)Math.Round(d) : null;

    private void HandleProbeActiveNetworkOnWorker(RotatorSettings settings, ProbeDispatchState? dispatch)
    {
        if (dispatch is null || dispatch.IsTimedOut)
            return;

        if (_rotator is null
            || !_connectedUsesNetworkEndpoint
            || !ConnectionIdentityMatches(settings))
        {
            var endpoint = NormalizeNetworkEndpoint(settings);
            if (dispatch.TryReserveOnWorker(() => AcquireProbeReservation(endpoint)))
                dispatch.Completion.TrySetResult(ActiveProbeDecision.ReservedForStandalone);
            return;
        }

        if (_connectedType != settings.Type || _connectedAzimuthOnly != settings.IsAzimuthOnly)
        {
            dispatch.Completion.TrySetResult(ActiveProbeDecision.Completed(new RotatorConnectionTestResult(
                RotatorConnectionTestOutcome.Failed,
                null,
                null,
                "Endpoint is already connected with a different rotator configuration.")));
            return;
        }

        try
        {
            var (az, el) = _rotator.ProbePositionDegrees();
            if (_connectedAzimuthOnly)
                el = null;
            _latestPoll = (az, el);
            _endStopGuard.Observe(_cachedSettings, az);
            if (!_cachedSettings.UsesAzimuthEndStopGuard)
                _endStopHeld = false;
            _lastKnownAzimuth = az ?? _lastKnownAzimuth;
            _lastKnownElevation = el ?? _lastKnownElevation;

            RefreshPositionSnapshot();
            dispatch.Completion.TrySetResult(ActiveProbeDecision.Completed(
                RotatorNetworkConnectionTester.BuildPositionResult(settings, DisplayDegrees(az), DisplayDegrees(el))));
        }
        catch (RotatorPositionRejectedException ex)
        {
            RotatorTrace.Event($"Active network probe position rejected: {ex.Message}");
            Log.Debug(ex, "Rotator active network probe position request rejected");
            RefreshPositionSnapshot();
            dispatch.Completion.TrySetResult(ActiveProbeDecision.Completed(new RotatorConnectionTestResult(
                RotatorConnectionTestOutcome.ConnectedPositionFailed,
                null,
                null,
                ex.Message)));
        }
        catch (Exception ex)
        {
            RotatorTrace.Event($"Active network probe failed: {ex.GetType().Name}: {ex.Message}. Closing the connection.");
            Log.Debug(ex, "Rotator active network probe failed");
            TearDownRotator();
            RefreshPositionSnapshot();
            dispatch.Completion.TrySetResult(ActiveProbeDecision.Completed(new RotatorConnectionTestResult(
                RotatorConnectionTestOutcome.Failed,
                null,
                null,
                ex.Message)));
        }
    }

    private void CompletePendingProbesAsStopped()
    {
        var commands = _commands;
        if (commands is null)
            return;

        try
        {
            commands.CompleteAdding();
            while (commands.TryTake(out var pending, 0))
            {
                pending.ProbeDispatch?.Completion.TrySetResult(ActiveProbeDecision.WorkerStopped);
                pending.Completed?.Set();
            }
        }
        catch (ObjectDisposedException)
        {
            // queue already disposed
        }
    }

    private static (string Host, int Port) NormalizeNetworkEndpoint(RotatorSettings settings) =>
        ((settings.NetworkHost ?? "").Trim().ToUpperInvariant(), settings.NetworkPort);

    private void AcquireProbeReservation((string Host, int Port) endpoint)
    {
        lock (_probeReservationLock)
        {
            _reservedProbeEndpoints.TryGetValue(endpoint, out var count);
            _reservedProbeEndpoints[endpoint] = count + 1;
        }
    }

    private void ReleaseProbeReservation((string Host, int Port) endpoint)
    {
        lock (_probeReservationLock)
        {
            if (!_reservedProbeEndpoints.TryGetValue(endpoint, out var count))
                return;

            if (count <= 1)
                _reservedProbeEndpoints.Remove(endpoint);
            else
                _reservedProbeEndpoints[endpoint] = count - 1;
        }
    }

    private bool IsProbeEndpointReserved(RotatorSettings settings)
    {
        if (!settings.UsesNetworkEndpoint)
            return false;

        var endpoint = NormalizeNetworkEndpoint(settings);
        lock (_probeReservationLock)
            return _reservedProbeEndpoints.ContainsKey(endpoint);
    }

    private enum ActiveProbeDecisionKind
    {
        Completed,
        ReservedForStandalone,
        WorkerStopped
    }

    private readonly record struct ActiveProbeDecision(
        ActiveProbeDecisionKind Kind,
        RotatorConnectionTestResult? Result)
    {
        public static readonly ActiveProbeDecision ReservedForStandalone =
            new(ActiveProbeDecisionKind.ReservedForStandalone, null);

        public static readonly ActiveProbeDecision WorkerStopped =
            new(ActiveProbeDecisionKind.WorkerStopped, null);

        public static ActiveProbeDecision Completed(RotatorConnectionTestResult result) =>
            new(ActiveProbeDecisionKind.Completed, result);
    }

    private sealed class ProbeDispatchState
    {
        private readonly object _gate = new();
        private bool _timedOut;
        private bool _reservedByWorker;

        public TaskCompletionSource<ActiveProbeDecision> Completion { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool IsTimedOut
        {
            get
            {
                lock (_gate)
                    return _timedOut;
            }
        }

        public bool TryReserveOnWorker(Action acquireReservation)
        {
            lock (_gate)
            {
                if (_timedOut)
                    return false;

                acquireReservation();
                _reservedByWorker = true;
                return true;
            }
        }

        public void MarkTimedOut(out bool mustReleaseReservation)
        {
            lock (_gate)
            {
                _timedOut = true;
                mustReleaseReservation = _reservedByWorker;
                _reservedByWorker = false;
            }
        }
    }

    private enum RotatorCommandKind
    {
        PublishTarget,
        UpdateSynchronously,
        Park,
        ManualMove,
        Stop,
        ResumeTracking,
        SetStandby,
        SetActivePass,
        Disconnect,
        Drain,
        ProbeActiveNetwork,
        Shutdown
    }

    private sealed class RotatorCommand
    {
        public RotatorCommand(
            RotatorCommandKind kind,
            RotatorSettings? settings = null,
            SatelliteTrackState? target = null,
            bool? standbyActive = null,
            double? azimuthDeg = null,
            double? elevationDeg = null,
            PassInfo? passInfo = null)
        {
            Kind = kind;
            Settings = settings ?? new RotatorSettings();
            Target = target;
            StandbyActive = standbyActive;
            AzimuthDeg = azimuthDeg;
            ElevationDeg = elevationDeg;
            PassInfo = passInfo;
        }

        public RotatorCommandKind Kind { get; }
        public RotatorSettings Settings { get; }
        public SatelliteTrackState? Target { get; }
        public bool? StandbyActive { get; }
        public double? AzimuthDeg { get; }
        public double? ElevationDeg { get; }
        public PassInfo? PassInfo { get; }
        public ManualResetEventSlim? Completed { get; set; }
        public ProbeDispatchState? ProbeDispatch { get; set; }
    }
}
