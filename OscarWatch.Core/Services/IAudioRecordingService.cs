using OscarWatch.Core.Models;
using OscarWatch.Core.Recording;

namespace OscarWatch.Core.Services;

public sealed record AudioInputDevice(string Id, string DisplayName);

public interface IAudioRecordingService
{
    /// <summary>True before any probe, or after a successful PortAudio initialisation.</summary>
    bool IsAvailable { get; }
    /// <summary>Non-null only after an initialisation attempt failed.</summary>
    string? UnavailableReason { get; }
    bool IsRecording { get; }
    string? ActiveNoradId { get; }
    string? ActiveOutputPath { get; }
    /// <summary>Durable PortAudio id passed into the active <see cref="StartAsync"/> call.</summary>
    string? ActiveDeviceId { get; }
    /// <summary>Display name passed into the active <see cref="StartAsync"/> call.</summary>
    string? ActiveDeviceDisplayName { get; }

    /// <summary>Initialises PortAudio when recording or device enumeration is needed.</summary>
    bool TryInitialize();

    IReadOnlyList<AudioInputDevice> GetInputDevices();
    /// <summary>Path of the last completed recording (WAV or converted MP3). Cleared on the next start.</summary>
    string? LastCompletedOutputPath { get; }

    Task StartAsync(
        string noradId,
        string satelliteName,
        string deviceId,
        RecordingFormatPreset format,
        string outputPath,
        string? deviceName = null,
        RecordingContainerFormat container = RecordingContainerFormat.Wav,
        PassRecordingStartInfo? startInfo = null,
        CancellationToken cancellationToken = default);
    Task StopAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Appends a transmitter / mode change to the active recording sidecar.
    /// No-op when not recording or the pass key is unchanged.
    /// </summary>
    void NotifyTransmitterChange(PassRecordingTransmitterEvent transmitterEvent);
}
