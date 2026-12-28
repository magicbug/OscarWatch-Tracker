using OscarWatch.Core.Cloudlog;
using OscarWatch.Core.Display;
using OscarWatch.Core.HamQth;
using OscarWatch.Core.Models;
using OscarWatch.Core.Qrz;
using OscarWatch.Core.Services;
using OscarWatch.Localization;
using OscarWatch.ViewModels;

namespace OscarWatch.Tests;

public sealed class SettingsRecordingDevicesTests
{
    [Fact]
    public void Constructor_does_not_probe_recording_devices()
    {
        using var _ = TestUiCulture.Apply(LocalizationCulture.DefaultLanguage);
        var recording = new CountingAudioRecordingService();
        using var vm = CreateViewModel(recording);

        Assert.Equal(0, recording.TryInitializeCount);
        Assert.Equal(0, recording.GetInputDevicesCount);
        Assert.False(vm.RecordingDevicesLoaded);
        Assert.True(vm.RecordingAvailable);
    }

    [Fact]
    public async Task OnRecordingTabSelected_loads_devices_off_ui_thread()
    {
        using var _ = TestUiCulture.Apply(LocalizationCulture.DefaultLanguage);
        var recording = new CountingAudioRecordingService();
        using var vm = CreateViewModel(recording);

        vm.OnRecordingTabSelected();
        await WaitForRecordingDevicesLoadedAsync(vm);

        Assert.Equal(1, recording.TryInitializeCount);
        Assert.Equal(1, recording.GetInputDevicesCount);
        Assert.True(vm.RecordingDevicesLoaded);
        Assert.True(vm.RecordingAvailable);
        Assert.Single(vm.RecordingDeviceOptions);
        Assert.Equal("Fake Input", vm.RecordingDeviceOptions[0].DisplayName);
    }

    [Fact]
    public async Task RefreshRecordingDevicesCommand_reloads_device_list()
    {
        using var _ = TestUiCulture.Apply(LocalizationCulture.DefaultLanguage);
        var recording = new CountingAudioRecordingService();
        using var vm = CreateViewModel(recording);

        await vm.RefreshRecordingDevicesCommand.ExecuteAsync(null);
        await WaitForRecordingDevicesLoadedAsync(vm);

        Assert.Equal(1, recording.TryInitializeCount);
        Assert.Equal(1, recording.GetInputDevicesCount);
        Assert.True(vm.RecordingDevicesLoaded);
    }

    [Fact]
    public void Constructor_shows_saved_device_without_enumerating()
    {
        using var _ = TestUiCulture.Apply(LocalizationCulture.DefaultLanguage);
        var settings = new TestSettingsService();
        settings.Current.PassRecording = new PassRecordingSettings
        {
            DeviceId = "DAX Audio RX 1",
            DeviceDisplayName = "DAX Audio RX 1"
        };
        var recording = new CountingAudioRecordingService();
        using var vm = CreateViewModel(recording, settings);

        Assert.Equal(0, recording.GetInputDevicesCount);
        Assert.Equal("DAX Audio RX 1", vm.SelectedRecordingDevice?.DisplayName);
        Assert.Single(vm.RecordingDeviceOptions);
    }

    [Fact]
    public void Constructor_watermark_uses_os_default_folder()
    {
        using var _ = TestUiCulture.Apply(LocalizationCulture.DefaultLanguage);
        using var vm = CreateViewModel(new CountingAudioRecordingService());

        var display = RecordingFileNameFormat.GetDefaultOutputFolderDisplay();
        Assert.Equal($"Default: {display}", vm.RecordingOutputFolderWatermark);
        Assert.DoesNotContain("%AppData%", vm.RecordingOutputFolderWatermark, StringComparison.Ordinal);
    }

    internal static SettingsViewModel CreateViewModel(
        IAudioRecordingService recording,
        ISettingsService? settings = null)
    {
        settings ??= new TestSettingsService();
        return new SettingsViewModel(
            settings,
            LocalizationService.Instance,
            new StubSpeechService(),
            new StubAlertSoundService(),
            recording,
            new StubCloudlogRadioSyncService(),
            new StubCloudlogLookupService(),
            new StubQrzCallbookService(),
            new StubHamQthCallbookService(),
            new StubHamsAtRovesService(),
            new StubGpsService(),
            new StubSatelliteLinkBroadcastService(),
            new StubSatelliteStatusReportService());
    }

    private static async Task WaitForRecordingDevicesLoadedAsync(SettingsViewModel vm)
    {
        // Wait until the refresh finishes (!Loading) so options are populated, not merely flagged loaded.
        for (var attempt = 0;
             attempt < 100 && !(vm.RecordingDevicesLoaded && !vm.RecordingDevicesLoading);
             attempt++)
            await Task.Delay(50);
    }

    internal sealed class CountingAudioRecordingService : IAudioRecordingService
    {
        public bool IsAvailable => true;
        public string? UnavailableReason => null;
        public bool IsRecording => false;
        public string? ActiveNoradId => null;
        public string? ActiveOutputPath => null;
        public string? ActiveDeviceId => null;
        public string? ActiveDeviceDisplayName => null;
        public string? LastCompletedOutputPath => null;
        public int TryInitializeCount { get; private set; }
        public int GetInputDevicesCount { get; private set; }

        public bool TryInitialize()
        {
            TryInitializeCount++;
            return true;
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
            CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public void NotifyTransmitterChange(OscarWatch.Core.Recording.PassRecordingTransmitterEvent transmitterEvent)
        {
        }

        public Task StopAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    internal sealed class TestSettingsService : ISettingsService
    {
        public AppSettings Current { get; } = new();
        public string? LoadError => null;
        public bool CanPersist => true;
        public string SettingsPath { get; } = Path.Combine(Path.GetTempPath(), "oscarwatch-test-settings.json");
        public string SerializeCurrent() => "{}";
        public Task ReplaceAndSaveAsync(AppSettings imported, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
        public void Load() { }
        public Task LoadAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task SaveAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public void RequestSave() { }
        public Task FlushAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public void SyncGridFromLatLon() { }
        public void SyncLatLonFromGrid() { }
        public void EnsureSavedStations() { }
        public void ApplyActiveStation() { }
        public void SyncActiveStationFromGroundStation() { }
    }

    private sealed class StubSpeechService : ISpeechService
    {
        public bool IsAvailable => true;
        public IReadOnlyList<SpeechVoiceOption> GetAvailableVoices() => [];
        public Task SpeakAsync(string text, string? voiceName = null, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }

    private sealed class StubAlertSoundService : IAlertSoundService
    {
        public void PlayAlert() { }

        public void PlayCall() { }

        public void PlayWatch() { }
    }

    private sealed class StubCloudlogRadioSyncService : ICloudlogRadioSyncService
    {
        public event Action? StateChanged
        {
            add { }
            remove { }
        }

        public string? LastError => null;
        public DateTimeOffset? LastSuccessUtc => null;
        public void Publish(CloudlogSettings settings, CloudlogRadioUpdate? update) { }
        public void ResetThrottle() { }
        public Task<bool> TestConnectionAsync(CloudlogSettings settings, CancellationToken cancellationToken = default) =>
            Task.FromResult(true);
    }

    private sealed class StubCloudlogLookupService : ICloudlogLookupService
    {
        public bool CanCheckGrids(CloudlogSettings settings) => false;
        public Task<CloudlogLogbooksResult> FetchLogbooksAsync(
            CloudlogSettings settings,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new CloudlogLogbooksResult());
        public Task<CloudlogGridCheckResult?> CheckGridWorkedAsync(
            CloudlogSettings settings,
            string grid,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<CloudlogGridCheckResult?>(null);
        public bool CanUploadQsos(CloudlogSettings settings) => false;
        public Task<CloudlogStationProfilesResult> FetchStationProfilesAsync(
            CloudlogSettings settings,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new CloudlogStationProfilesResult());
    }

    private sealed class StubQrzCallbookService : IQrzCallbookService
    {
        public bool CanLookup(QrzSettings? settings) => false;

        public Task<QrzConnectionTestResult> TestConnectionAsync(
            QrzSettings settings,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(QrzConnectionTestResult.Success(null));

        public Task<QrzCallbookEntry?> LookupAsync(
            QrzSettings settings,
            string callsign,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<QrzCallbookEntry?>(null);
    }

    private sealed class StubHamQthCallbookService : IHamQthCallbookService
    {
        public bool CanLookup(HamQthSettings? settings) => false;

        public Task<HamQthConnectionTestResult> TestConnectionAsync(
            HamQthSettings settings,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(HamQthConnectionTestResult.Success());

        public Task<QrzCallbookEntry?> LookupAsync(
            HamQthSettings settings,
            string callsign,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<QrzCallbookEntry?>(null);
    }

    private sealed class StubHamsAtRovesService : IHamsAtRovesService
    {
        public Task<HamsAtFetchResult> FetchUpcomingAsync(
            HamsAtSettings settings,
            bool bypassCache = false,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(HamsAtFetchResult.Success([]));
        public Task<(bool Ok, string Message)> TestConnectionAsync(
            HamsAtSettings settings,
            CancellationToken cancellationToken = default) =>
            Task.FromResult((true, "ok"));

        public Task<HamsAtCreateAlertResult> CreateAlertAsync(
            HamsAtSettings settings,
            HamsAtCreateAlertRequest request,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(HamsAtCreateAlertResult.Success("https://hams.at/alerts/test", 201));

        public void InvalidateCache() { }
    }

    private sealed class StubGpsService : IGpsService
    {
        public void Update(GpsSettings settings) { }
        public void Disconnect() { }
        public void DisconnectAndWait() { }
        public GpsConnectionStatus GetStatus() =>
            new(false, false, null, null, null, null, null, null);
        public DateTime? GetTrackingUtc() => null;
        public void Dispose() { }
    }

    private sealed class StubSatelliteLinkBroadcastService : ISatelliteLinkBroadcastService
    {
        public event Action? StateChanged
        {
            add { }
            remove { }
        }

        public bool IsListening => false;
        public int ClientCount => 0;
        public string? LastError => null;
        public void ApplySettings(SatelliteLinkSettings settings) { }
        public void Publish(
            SatelliteTrackState? track,
            RigTrackingContext? context,
            bool force = false,
            OscarWatch.Core.Eme.EmeFrame? emeFrame = null,
            PassInfo? moonWindow = null) { }
        public void PublishQso(QsoRecord record, QsoLogbook logbook, SatelliteLinkQsoEventKind kind, string? noradId = null) { }
        public void PublishPassAlert(PassInfo pass, DateTime utcNow) { }
        public Task<bool> TestBindAsync(SatelliteLinkSettings settings, CancellationToken cancellationToken = default) =>
            Task.FromResult(true);
        public Task StopAsync() => Task.CompletedTask;
    }

    private sealed class StubSatelliteStatusReportService : ISatelliteStatusReportService
    {
        public Task<SatelliteStatusTokenTestResult> TestTokenAsync(
            SatelliteStatusSettings settings,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new SatelliteStatusTokenTestResult(true, "ok", 200));

        public Task<SatelliteStatusReportResult> SubmitReportAsync(
            SatelliteStatusSettings settings,
            SatelliteStatusReportRequest request,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new SatelliteStatusReportResult(true, true, "ok", 201));

        public Task<SatelliteStatusFetchResult> FetchCommunityAsync(
            SatelliteStatusSettings settings,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new SatelliteStatusFetchResult(true, false, null, "ok", 200));
    }
}
