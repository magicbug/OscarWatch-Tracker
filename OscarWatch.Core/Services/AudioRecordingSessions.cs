using OscarWatch.Core.Models;

namespace OscarWatch.Core.Services;

public static class AudioRecordingSessions
{
    public const string ManualTestNoradId = "TEST";
    public const string ManualRecordingFallbackNoradId = "MANUAL";
    public const string ManualRecordingFallbackName = "Manual";

    public static bool IsManualTest(IAudioRecordingService recording) =>
        recording.IsRecording
        && string.Equals(recording.ActiveNoradId, ManualTestNoradId, StringComparison.Ordinal);

    public static bool HasConfiguredInputDevice(PassRecordingSettings? settings) =>
        settings is not null
        && (!string.IsNullOrWhiteSpace(settings.DeviceId)
            || !string.IsNullOrWhiteSpace(settings.DeviceDisplayName));

    public static bool DidCaptureDeviceChange(IAudioRecordingService recording, PassRecordingSettings? settings)
    {
        if (!recording.IsRecording)
            return false;

        if (!HasConfiguredInputDevice(settings))
            return true;

        var activeId = recording.ActiveDeviceId?.Trim() ?? "";
        var nextId = settings!.DeviceId?.Trim() ?? "";
        if (!string.IsNullOrEmpty(activeId) || !string.IsNullOrEmpty(nextId))
            return !string.Equals(activeId, nextId, StringComparison.Ordinal);

        var activeName = recording.ActiveDeviceDisplayName?.Trim() ?? "";
        var nextName = settings.DeviceDisplayName?.Trim() ?? "";
        return !string.Equals(activeName, nextName, StringComparison.OrdinalIgnoreCase);
    }
}
