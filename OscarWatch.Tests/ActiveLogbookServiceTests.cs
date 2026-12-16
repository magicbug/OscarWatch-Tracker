using Microsoft.Data.Sqlite;
using OscarWatch.Core.Logbook;
using OscarWatch.Core.Models;
using OscarWatch.Core.Services;

namespace OscarWatch.Tests;

public class ActiveLogbookServiceTests : IDisposable
{
    private readonly string _path;
    private readonly QsoLogbookRepository _repository;
    private readonly TrackingSettingsService _settings;

    public ActiveLogbookServiceTests()
    {
        _path = Path.Combine(Path.GetTempPath(), $"oscarwatch-active-logbook-{Guid.NewGuid():N}.db");
        _repository = new QsoLogbookRepository(_path);
        _settings = new TrackingSettingsService();
    }

    public void Dispose()
    {
        _repository.Dispose();
        SqliteConnection.ClearAllPools();
        if (File.Exists(_path))
            File.Delete(_path);
    }

    [Fact]
    public async Task ResolveSelection_restores_saved_logbook()
    {
        await _repository.InitializeAsync();
        var first = await _repository.CreateLogbookAsync(Request("First"));
        var second = await _repository.CreateLogbookAsync(Request("Second"));
        _settings.Current.QsoLogbook.ActiveLogbookId = first.Id;

        var service = CreateService();
        var listed = await _repository.ListLogbooksAsync();
        var selected = service.ResolveSelection(listed);

        Assert.NotNull(selected);
        Assert.Equal(first.Id, selected.Id);
    }

    [Fact]
    public async Task ResolveSelection_falls_back_when_saved_logbook_deleted()
    {
        await _repository.InitializeAsync();
        var first = await _repository.CreateLogbookAsync(Request("First"));
        var second = await _repository.CreateLogbookAsync(Request("Second"));
        _settings.Current.QsoLogbook.ActiveLogbookId = first.Id;
        await _repository.DeleteLogbookAsync(first.Id);

        var service = CreateService();
        var listed = await _repository.ListLogbooksAsync();
        var selected = service.ResolveSelection(listed);

        Assert.NotNull(selected);
        Assert.Equal(second.Id, selected.Id);
        Assert.Equal(second.Id, service.ActiveLogbookId);
    }

    [Fact]
    public async Task GetLogTargetAsync_creates_default_when_no_logbooks_exist()
    {
        await _repository.InitializeAsync();
        var service = CreateService();

        var book = await service.GetLogTargetAsync(Request("Main"));

        Assert.NotNull(book);
        Assert.Equal(book.Id, service.ActiveLogbookId);
        var listed = await _repository.ListLogbooksAsync();
        Assert.Single(listed);
    }

    [Fact]
    public async Task SetActiveLogbookId_and_NotifyWorkedLookupScopeChanged_raise_Changed()
    {
        await _repository.InitializeAsync();
        var first = await _repository.CreateLogbookAsync(Request("First"));
        var second = await _repository.CreateLogbookAsync(Request("Second"));
        var service = CreateService();
        var count = 0;
        service.Changed += () => count++;

        service.SetActiveLogbookId(first.Id);
        service.SetActiveLogbookId(first.Id);
        service.SetActiveLogbookId(second.Id);
        service.NotifyWorkedLookupScopeChanged();

        Assert.Equal(3, count);
    }

    [Fact]
    public async Task SetActiveLogbook_caches_My_callsign_and_grid()
    {
        await _repository.InitializeAsync();
        var home = await _repository.CreateLogbookAsync(Request("Home"));
        var special = await _repository.CreateLogbookAsync(new QsoLogbookCreateRequest
        {
            Name = "Special",
            MyCallsign = "GB4ABC",
            MyGridSquare = "IO91"
        });
        var service = CreateService();

        service.SetActiveLogbook(home);
        Assert.Equal("MM9SQL", service.ActiveMyCallsign);
        Assert.Equal("IO87IP", service.ActiveMyGridSquare);

        service.SetActiveLogbook(special);
        Assert.Equal(special.Id, service.ActiveLogbookId);
        Assert.Equal("GB4ABC", service.ActiveMyCallsign);
        Assert.Equal("IO91", service.ActiveMyGridSquare);
    }

    [Fact]
    public async Task RememberIdentity_raises_Changed_when_My_fields_change()
    {
        await _repository.InitializeAsync();
        var book = await _repository.CreateLogbookAsync(Request("Home"));
        var service = CreateService();
        service.SetActiveLogbook(book);
        var count = 0;
        service.Changed += () => count++;

        service.RememberIdentity(book);
        Assert.Equal(0, count);

        var updated = await _repository.UpdateLogbookAsync(new QsoLogbookUpdateRequest
        {
            Id = book.Id,
            Name = book.Name,
            MyCallsign = "2E0TEST",
            MyGridSquare = "JO01"
        });
        service.RememberIdentity(updated);
        Assert.Equal(1, count);
        Assert.Equal("2E0TEST", service.ActiveMyCallsign);
        Assert.Equal("JO01", service.ActiveMyGridSquare);
    }

    private ActiveLogbookService CreateService() => new(_repository, _settings);

    private static QsoLogbookCreateRequest Request(string name) => new()
    {
        Name = name,
        MyCallsign = "MM9SQL",
        MyGridSquare = "IO87IP"
    };

    private sealed class TrackingSettingsService : ISettingsService
    {
        public AppSettings Current { get; } = new();
        public string SettingsPath => "";
        public string? LoadError => null;
        public bool CanPersist => true;
        public int SaveCount { get; private set; }
        public string SerializeCurrent() => "";
        public Task ReplaceAndSaveAsync(AppSettings imported, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
        public void Load() { }
        public Task LoadAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task SaveAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public void RequestSave() => SaveCount++;
        public Task FlushAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public void SyncGridFromLatLon() { }
        public void SyncLatLonFromGrid() { }
        public void EnsureSavedStations() { }
        public void ApplyActiveStation() { }
        public void SyncActiveStationFromGroundStation() { }
    }
}