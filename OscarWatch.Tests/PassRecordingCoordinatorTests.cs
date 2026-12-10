using OscarWatch.Core.Models;
using OscarWatch.Core.Services;

namespace OscarWatch.Tests;

public sealed class PassRecordingCoordinatorTests
{
    private readonly PassRecordingCoordinator _coordinator = new();
    private readonly FakeAudioRecordingService _recording = new();

    private static PassRecordingSettings EnabledSettings => new()
    {
        Enabled = true,
        DeviceId = "Fake Input",
        DeviceDisplayName = "Fake Input",
        StartElevationDeg = 5,
        StopElevationDeg = 3,
        Format = RecordingFormatPreset.Mono44100
    };

    private static SatelliteTrackState State(string noradId, double elevationDeg) => new()
    {
        NoradId = noradId,
        Name = "SO-50",
        Subpoint = new GeoCoordinate(0, 0, 400),
        LookAngles = new LookAngles(0, elevationDeg, 1000)
    };

    [Fact]
    public void Starts_on_rising_edge_for_focused_satellite()
    {
        var utc = DateTime.UtcNow;
        _coordinator.Process("25544", State("25544", 4.0), EnabledSettings, _recording, utc);
        _coordinator.Process("25544", State("25544", 6.0), EnabledSettings, _recording, utc);

        Assert.True(_recording.IsRecording);
        Assert.Equal("25544", _recording.ActiveNoradId);
        Assert.Contains("so-50-", _recording.ActiveOutputPath!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Stops_on_falling_edge_below_stop_threshold()
    {
        var utc = DateTime.UtcNow;
        _coordinator.Process("25544", State("25544", 4.0), EnabledSettings, _recording, utc);
        _coordinator.Process("25544", State("25544", 6.0), EnabledSettings, _recording, utc);
        for (var i = 0; i < PassRecordingCoordinator.BelowStopConfirmTicks; i++)
            _coordinator.Process("25544", State("25544", 2.0), EnabledSettings, _recording, utc);

        Assert.False(_recording.IsRecording);
        Assert.Equal(1, _recording.StopCount);
    }

    [Fact]
    public void Does_not_stop_on_single_sample_below_stop_threshold()
    {
        var utc = DateTime.UtcNow;
        _coordinator.Process("25544", State("25544", 4.0), EnabledSettings, _recording, utc);
        _coordinator.Process("25544", State("25544", 6.0), EnabledSettings, _recording, utc);
        _coordinator.Process("25544", State("25544", 2.0), EnabledSettings, _recording, utc);
        _coordinator.Process("25544", State("25544", 8.0), EnabledSettings, _recording, utc);

        Assert.True(_recording.IsRecording);
        Assert.Equal(0, _recording.StopCount);
    }

    [Fact]
    public void Does_not_stop_when_look_angles_briefly_missing()
    {
        var utc = DateTime.UtcNow;
        _coordinator.Process("25544", State("25544", 4.0), EnabledSettings, _recording, utc);
        _coordinator.Process("25544", State("25544", 6.0), EnabledSettings, _recording, utc);

        var missingLook = new SatelliteTrackState
        {
            NoradId = "25544",
            Name = "SO-50",
            Subpoint = new GeoCoordinate(0, 0, 400),
            LookAngles = null
        };
        _coordinator.Process("25544", missingLook, EnabledSettings, _recording, utc);
        _coordinator.Process("25544", State("25544", 10.0), EnabledSettings, _recording, utc);

        Assert.True(_recording.IsRecording);
        Assert.Equal(0, _recording.StopCount);
        Assert.Equal(1, _recording.StartCount);
    }

    [Fact]
    public void Does_not_start_when_not_focused_or_disabled()
    {
        var utc = DateTime.UtcNow;
        var disabled = new PassRecordingSettings
        {
            Enabled = false,
            DeviceId = "Fake Input",
            StartElevationDeg = 5,
            StopElevationDeg = 3
        };

        _coordinator.Process(null, State("25544", 6.0), EnabledSettings, _recording, utc);
        _coordinator.Process("25544", State("25544", 6.0), disabled, _recording, utc);
        _coordinator.Process("25544", null, EnabledSettings, _recording, utc);

        Assert.False(_recording.IsRecording);
        Assert.Equal(0, _recording.StartCount);
    }

    [Fact]
    public void Starts_immediately_when_focused_satellite_already_above_start_elevation()
    {
        var utc = DateTime.UtcNow;
        _coordinator.Process("25544", State("25544", 20.0), EnabledSettings, _recording, utc);

        Assert.True(_recording.IsRecording);
        Assert.Equal("25544", _recording.ActiveNoradId);
    }

    [Fact]
    public void Switches_recording_when_focus_changes_to_satellite_already_above_threshold()
    {
        var utc = DateTime.UtcNow;
        _coordinator.Process("25544", State("25544", 4.0), EnabledSettings, _recording, utc);
        _coordinator.Process("25544", State("25544", 6.0), EnabledSettings, _recording, utc);

        _coordinator.Process("99999", State("99999", 8.0), EnabledSettings, _recording, utc);

        Assert.True(_recording.IsRecording);
        Assert.Equal("99999", _recording.ActiveNoradId);
        Assert.Equal(1, _recording.StopCount);
        Assert.Equal(2, _recording.StartCount);
    }

    [Fact]
    public void Stops_when_focus_changes_to_satellite_below_start_elevation()
    {
        var utc = DateTime.UtcNow;
        _coordinator.Process("25544", State("25544", 4.0), EnabledSettings, _recording, utc);
        _coordinator.Process("25544", State("25544", 6.0), EnabledSettings, _recording, utc);

        _coordinator.Process("99999", State("99999", 2.0), EnabledSettings, _recording, utc);

        Assert.False(_recording.IsRecording);
        Assert.Equal(1, _recording.StopCount);
    }

    [Fact]
    public async Task Does_not_interrupt_manual_test_recording()
    {
        var utc = DateTime.UtcNow;
        await _recording.StartAsync(
            AudioRecordingSessions.ManualTestNoradId,
            "Test",
            "0",
            RecordingFormatPreset.Mono44100,
            "test.wav");

        _coordinator.Process("25544", State("25544", 20.0), EnabledSettings, _recording, utc);

        Assert.True(_recording.IsRecording);
        Assert.Equal(AudioRecordingSessions.ManualTestNoradId, _recording.ActiveNoradId);
        Assert.Equal(0, _recording.StopCount);
    }

    [Fact]
    public void Starts_with_wav_capture_path_when_mp3_container_preferred()
    {
        var utc = new DateTime(2026, 5, 24, 14, 30, 0, DateTimeKind.Utc);
        var settings = new PassRecordingSettings
        {
            Enabled = true,
            DeviceId = "Fake Input",
            DeviceDisplayName = "Fake Input",
            StartElevationDeg = 5,
            StopElevationDeg = 3,
            Format = RecordingFormatPreset.Mono44100,
            Container = RecordingContainerFormat.Mp3,
            OutputFolder = Path.Combine(Path.GetTempPath(), "oscarwatch-mp3-coord-" + Guid.NewGuid().ToString("N"))
        };

        try
        {
            _coordinator.Process("25544", State("25544", 20.0), settings, _recording, utc);

            Assert.True(_recording.IsRecording);
            Assert.Equal(RecordingContainerFormat.Mp3, _recording.LastContainer);
            Assert.EndsWith(".wav", _recording.ActiveOutputPath!, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("so-50-26-05-24-14-30", _recording.ActiveOutputPath!, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            if (Directory.Exists(settings.OutputFolder))
                Directory.Delete(settings.OutputFolder, recursive: true);
        }
    }
}

internal sealed class FakeAudioRecordingService : IAudioRecordingService
{
    public bool IsAvailable => !_initializationFailed;
    public string? UnavailableReason => _initializationFailed ? "PortAudio unavailable (test)" : null;
    public bool IsRecording { get; private set; }
    public string? ActiveNoradId { get; private set; }
    public string? ActiveOutputPath { get; private set; }
    public string? ActiveDeviceId { get; private set; }
    public string? ActiveDeviceDisplayName { get; private set; }
    public string? LastCompletedOutputPath { get; private set; }
    public int StartCount { get; private set; }
    public int StopCount { get; private set; }
    public int TryInitializeCount { get; private set; }
    public int GetInputDevicesCount { get; private set; }
    public RecordingContainerFormat LastContainer { get; private set; }
    public string? LastDeviceId { get; private set; }
    public string? LastDeviceName { get; private set; }

    private bool _initializationFailed;

    public void SetInitializationFailed(bool failed) => _initializationFailed = failed;

    public bool TryInitialize()
    {
        TryInitializeCount++;
        return IsAvailable;
    }

    public IReadOnlyList<AudioInputDevice> GetInputDevices()
    {
        GetInputDevicesCount++;
        return [new AudioInputDevice("Fake Input", "Fake Input")];
    }

    public Task StartAsync(
        string noradId,
        string satelliteName,
        string deviceId,
        RecordingFormatPreset format,
        string outputPath,
        string? deviceName = null,
        RecordingContainerFormat container = RecordingContainerFormat.Wav,
        OscarWatch.Core.Recording.PassRecordingStartInfo? startInfo = null,
        CancellationToken cancellationToken = default)
    {
        StartCount++;
        LastContainer = container;
        LastDeviceId = deviceId;
        LastDeviceName = deviceName;
        LastCompletedOutputPath = null;
        IsRecording = true;
        ActiveNoradId = noradId;
        ActiveOutputPath = outputPath;
        ActiveDeviceId = deviceId;
        ActiveDeviceDisplayName = deviceName;
        return Task.CompletedTask;
    }

    public void NotifyTransmitterChange(OscarWatch.Core.Recording.PassRecordingTransmitterEvent transmitterEvent)
    {
    }

    public Task StopAsync(CancellationToken cancellationToken = default)
    {
        StopCount++;
        LastCompletedOutputPath = ActiveOutputPath;
        IsRecording = false;
        ActiveNoradId = null;
        ActiveOutputPath = null;
        ActiveDeviceId = null;
        ActiveDeviceDisplayName = null;
        return Task.CompletedTask;
    }
}
