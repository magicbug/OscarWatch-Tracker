using OscarWatch.Core.Display;
using OscarWatch.Core.Models;
using OscarWatch.Core.Recording;

namespace OscarWatch.Core.Services;

public sealed class PassRecordingCoordinator
{
    private readonly IRecordingTaskScheduler _tasks;
    private bool _hasSample;
    private double _previousElevationDeg = -90.0;
    private string? _trackedNoradId;
    private int _belowStopTicks;
    private string? _suppressedAutoNoradId;

    /// <summary>
    /// Require this many consecutive below-stop samples (~1 Hz ticks) before ending a pass recording.
    /// Avoids stopping on a single noisy elevation sample mid-pass.
    /// </summary>
    public const int BelowStopConfirmTicks = 3;

    public PassRecordingCoordinator(IRecordingTaskScheduler? taskScheduler = null) =>
        _tasks = taskScheduler ?? DefaultRecordingTaskScheduler.Instance;

    /// <summary>
    /// Prevents auto-recording from immediately restarting during the current pass after the operator
    /// manually stops an auto-recorded pass. Cleared once elevation falls below StopElevationDeg or focus changes.
    /// </summary>
    public void SuppressAutoRestartForCurrentPass(string? noradId)
    {
        _suppressedAutoNoradId = string.IsNullOrWhiteSpace(noradId) ? null : noradId;
    }

    public void Process(
        string? focusedNoradId,
        SatelliteTrackState? focusedState,
        PassRecordingSettings settings,
        IAudioRecordingService recording,
        DateTime utcNow,
        PassRecordingStartInfo? startInfo = null,
        bool isManualRecording = false)
    {
        if (AudioRecordingSessions.IsManualTest(recording) || isManualRecording)
            return;

        if (recording.IsRecording
            && !string.IsNullOrEmpty(recording.ActiveNoradId)
            && !string.Equals(recording.ActiveNoradId, focusedNoradId, StringComparison.Ordinal))
        {
            _tasks.Schedule(() => recording.StopAsync(), "stop recording (focus changed)");
            ResetTracking();
        }

        if (!settings.Enabled
            || string.IsNullOrWhiteSpace(focusedNoradId)
            || (string.IsNullOrWhiteSpace(settings.DeviceId)
                && string.IsNullOrWhiteSpace(settings.DeviceDisplayName)))
        {
            ResetTracking();
            return;
        }

        // Focused sat briefly missing from the live snapshot (propagation glitch): keep elevation
        // history and leave any active recording alone so REC does not stop/restart.
        if (focusedState is null
            || !string.Equals(focusedState.NoradId, focusedNoradId, StringComparison.Ordinal))
            return;

        if (!string.Equals(_trackedNoradId, focusedNoradId, StringComparison.Ordinal))
        {
            var preservedSuppression = string.Equals(_suppressedAutoNoradId, focusedNoradId, StringComparison.Ordinal)
                ? _suppressedAutoNoradId
                : null;
            ResetTracking();
            _trackedNoradId = focusedNoradId;
            _suppressedAutoNoradId = preservedSuppression;
        }

        // Propagation can miss a tick; do not treat missing look angles as -90° or we
        // stop the recording and restart a few seconds later (REC → Passing → REC).
        if (focusedState.LookAngles is null)
            return;

        var elevation = focusedState.LookAngles.ElevationDeg;
        var stopThreshold = settings.StopElevationDeg;
        var startThreshold = settings.StartElevationDeg;

        if (elevation < stopThreshold)
        {
            _belowStopTicks++;
            if (_belowStopTicks >= BelowStopConfirmTicks)
            {
                if (string.Equals(_suppressedAutoNoradId, focusedNoradId, StringComparison.Ordinal))
                    _suppressedAutoNoradId = null;

                if (recording.IsRecording
                    && string.Equals(recording.ActiveNoradId, focusedNoradId, StringComparison.Ordinal))
                {
                    _tasks.Schedule(() => recording.StopAsync(), "stop recording (below stop elevation)");
                }
            }
        }
        else
        {
            _belowStopTicks = 0;
            if (!recording.IsRecording
                && !string.Equals(_suppressedAutoNoradId, focusedNoradId, StringComparison.Ordinal))
            {
                var crossedStart = _hasSample
                    && _previousElevationDeg < startThreshold
                    && elevation >= startThreshold;
                var alreadyAboveOnFirstSample = !_hasSample && elevation >= startThreshold;
                if (crossedStart || alreadyAboveOnFirstSample)
                    TryStartRecording(focusedNoradId, focusedState, settings, recording, utcNow, _tasks, startInfo);
            }
        }

        if (!_hasSample)
            _hasSample = true;

        _previousElevationDeg = elevation;
    }

    public static Task StartManualRecordingAsync(
        string? noradId,
        string? satelliteName,
        PassRecordingSettings settings,
        IAudioRecordingService recording,
        DateTime utcNow,
        PassRecordingStartInfo? startInfo = null,
        CancellationToken cancellationToken = default)
    {
        var effectiveNoradId = string.IsNullOrWhiteSpace(noradId)
            ? AudioRecordingSessions.ManualRecordingFallbackNoradId
            : noradId.Trim();
        var effectiveName = string.IsNullOrWhiteSpace(satelliteName)
            ? AudioRecordingSessions.ManualRecordingFallbackName
            : satelliteName.Trim();

        var outputFolder = RecordingFileNameFormat.ResolveOutputFolder(settings.OutputFolder);
        var preferredPath = RecordingFileNameFormat.ResolveUniquePath(
            outputFolder,
            effectiveName,
            utcNow,
            settings.Container);
        var capturePath = RecordingFileNameFormat.GetCaptureWavPath(preferredPath);
        var info = new PassRecordingStartInfo
        {
            PredictedAosUtc = startInfo?.PredictedAosUtc,
            PredictedLosUtc = startInfo?.PredictedLosUtc,
            StartElevationDeg = settings.StartElevationDeg,
            StopElevationDeg = settings.StopElevationDeg,
            InitialTransmitter = startInfo?.InitialTransmitter
        };

        return recording.StartAsync(
            effectiveNoradId,
            effectiveName,
            settings.DeviceId,
            settings.Format,
            capturePath,
            settings.DeviceDisplayName,
            settings.Container,
            info,
            cancellationToken);
    }

    private static void TryStartRecording(
        string focusedNoradId,
        SatelliteTrackState focusedState,
        PassRecordingSettings settings,
        IAudioRecordingService recording,
        DateTime utcNow,
        IRecordingTaskScheduler tasks,
        PassRecordingStartInfo? startInfo)
    {
        var outputFolder = RecordingFileNameFormat.ResolveOutputFolder(settings.OutputFolder);
        var preferredPath = RecordingFileNameFormat.ResolveUniquePath(
            outputFolder,
            focusedState.Name,
            utcNow,
            settings.Container);
        var capturePath = RecordingFileNameFormat.GetCaptureWavPath(preferredPath);
        var info = new PassRecordingStartInfo
        {
            PredictedAosUtc = startInfo?.PredictedAosUtc,
            PredictedLosUtc = startInfo?.PredictedLosUtc,
            StartElevationDeg = settings.StartElevationDeg,
            StopElevationDeg = settings.StopElevationDeg,
            InitialTransmitter = startInfo?.InitialTransmitter
        };

        tasks.Schedule(
            () => recording.StartAsync(
                focusedNoradId,
                focusedState.Name,
                settings.DeviceId,
                settings.Format,
                capturePath,
                settings.DeviceDisplayName,
                settings.Container,
                info),
            "start pass recording");
    }

    public void ResetTracking()
    {
        _hasSample = false;
        _previousElevationDeg = -90.0;
        _trackedNoradId = null;
        _belowStopTicks = 0;
        _suppressedAutoNoradId = null;
    }
}
