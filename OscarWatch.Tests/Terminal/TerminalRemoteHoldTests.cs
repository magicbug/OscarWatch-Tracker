using OscarWatch.Core.Dxcc;
using OscarWatch.Core.Logbook;
using OscarWatch.Core.Models;
using OscarWatch.Core.Orbit;
using OscarWatch.Core.Services;
using OscarWatch.Core.Terminal;
using OscarWatch.Localization;
using OscarWatch.Services;
using OscarWatch.Terminal;
using OscarWatch.Tests;
using OscarWatch.ViewModels;

namespace OscarWatch.Tests.Terminal;

public sealed class TerminalRemoteHoldTests : IDisposable
{
    private readonly string _dbPath;
    private readonly QsoLogbookRepository _repository;

    public TerminalRemoteHoldTests()
    {
        _dbPath = Path.Combine(Path.GetTempPath(), $"oscarwatch-terminal-hold-{Guid.NewGuid():N}.db");
        _repository = new QsoLogbookRepository(_dbPath);
    }

    public void Dispose()
    {
        _repository.Dispose();
        try
        {
            File.Delete(_dbPath);
        }
        catch
        {
            // ignore
        }
    }

    [Fact]
    public async Task Closing_the_desktop_window_leaves_a_remote_held_session_running()
    {
        var service = CreateService();
        service.HoldRemoteSession();
        service.SetDesktopWindowOpen(true);
        service.Start();
        Assert.True(service.IsRunning);

        service.SetDesktopWindowOpen(false);
        Assert.True(service.RemoteSessionHeld);
        Assert.True(service.IsRunning);

        await service.ReleaseRemoteSessionAsync(haltRemoteTransmit: false).ConfigureAwait(true);
        Assert.False(service.RemoteSessionHeld);
        Assert.False(service.IsRunning);
        await service.DisposeAsync();
    }

    [Fact]
    public async Task Release_does_not_stop_terminal_while_the_desktop_window_is_open()
    {
        var service = CreateService();
        service.HoldRemoteSession();
        service.SetDesktopWindowOpen(true);
        service.Start();

        await service.ReleaseRemoteSessionAsync(haltRemoteTransmit: false).ConfigureAwait(true);
        Assert.True(service.IsRunning);

        service.SetDesktopWindowOpen(false);
        await service.StopAsync().ConfigureAwait(true);
        Assert.False(service.IsRunning);
        await service.DisposeAsync();
    }

    private TerminalService CreateService()
    {
        _ = _repository.InitializeAsync();
        var settings = new TestSettingsService();
        settings.Current.GroundStation.Callsign = "MM9SQL";
        settings.Current.Terminal.Transport = TerminalTransportKind.Agwpe;
        var tracking = new StubLiveTracking();
        var database = new EmptySatelliteDatabase();
        var frequencies = new FrequencyOverlayViewModel(settings, database, LocalizationService.Instance);
        var qsoLogger = new LiveQsoLogger(
            settings,
            new ActiveLogbookService(_repository, settings),
            _repository,
            new NoOpCloudlogUpload(),
            new NoOpSatelliteLink(),
            new NoOpWsjtxUdp(),
            new NoOpDxKeeperForward(),
            new NoOpN3fjpForward(),
            new EmptySnapshotProvider(),
            tracking,
            frequencies,
            LocalizationService.Instance,
            new NoOpDxcc());

        return new TerminalService(
            settings,
            qsoLogger,
            new NullPropagator(),
            tracking);
    }

    private sealed class TestSettingsService : ISettingsService
    {
        public AppSettings Current { get; } = new();
        public string SettingsPath => "";
        public string? LoadError => null;
        public bool CanPersist => true;
        public string SerializeCurrent() => "";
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

    private sealed class StubLiveTracking : ILiveTrackingService
    {
        public string? FocusedNoradId { get; set; }
        public DateTime SnapshotUtc => DateTime.MinValue;
        public TimeSpan MapTimeOffset { get; set; }
        public DateTime LiveNowSnapshotUtc => DateTime.MinValue;
        public IReadOnlyList<SatelliteTrackState> GetSnapshot() => [];
        public IReadOnlyList<SatelliteTrackState> GetLiveNowSnapshot() => [];
        public void Start() { }
        public void RequestReload() { }
        public void Dispose() { }
    }

    private sealed class NullPropagator : IOrbitPropagator
    {
        public IReadOnlyCollection<string> LoadedNoradIds { get; } = [];
        public void Clear() { }
        public void LoadSatellite(SatelliteCatalogEntry entry) { }
        public void RemoveSatellite(string noradId) { }
        public bool HasSatellite(string noradId) => false;
        public GeoCoordinate GetSubpoint(string noradId, DateTime utc) => new(0, 0, 0);
        public EciPosition GetEciPosition(string noradId, DateTime utc) => new(0, 0, 0);
        public LookAngles GetLookAngles(string noradId, GroundStation site, DateTime utc) => new(0, 0, 0, 0);
    }

    private sealed class EmptySnapshotProvider : ILiveTrackerSnapshotProvider
    {
        public string? FocusedNoradId => null;
        public LiveTrackerSnapshot GetCurrent() => LiveTrackerSnapshot.Empty;
    }

    private sealed class EmptySatelliteDatabase : ISatelliteDatabaseService
    {
        public IReadOnlyList<SatelliteRadioEntry> Entries => [];
        public string ActiveDatabasePath => "";
        public bool IsUsingUserDatabase => false;
        public SatelliteRadioEntry? TryGetEntry(string satelliteName, string? noradId = null) => null;
        public void Reload() { }
    }

    private sealed class NoOpCloudlogUpload : ICloudlogQsoUploadService
    {
        public event Action<long>? UploadStateChanged { add { } remove { } }
        public Task QueueUploadIfEnabledAsync(long qsoId, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
        public Task ReuploadQsoAsync(long qsoId, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
        public Task ProcessRetryQueueAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task ResetFailedUploadsForRetryAsync(long logbookId, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task<CloudlogBulkUploadResult> SendAllToCloudlogAsync(
            long logbookId,
            IProgress<(int Done, int Total)>? progress = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(CloudlogBulkUploadResult.Blocked(CloudlogBulkUploadOutcome.NotConfigured));
    }

    private sealed class NoOpSatelliteLink : ISatelliteLinkBroadcastService
    {
        public event Action? StateChanged { add { } remove { } }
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

    private sealed class NoOpDxcc : IDxccLookupService
    {
        public string ActiveCountryFilePath => "";
        public DateTime? CountryFileLastWriteUtc => null;
        public bool TryResolve(string? callsign, out DxccMatch match)
        {
            match = default;
            return false;
        }

        public void EnsureLoaded() { }
        public void Reload() { }
        public Task<DxccCountryFileUpdateResult> UpdateCountryFileAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new DxccCountryFileUpdateResult());
    }
}
