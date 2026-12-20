using OscarWatch.Core.Models;
using OscarWatch.Core.Services;
using OscarWatch.Core.Tle;
using OscarWatch.Localization;
using OscarWatch.ViewModels;

namespace OscarWatch.Tests;

public sealed class PassPlannerSettingsPersistenceTests
{
    [Fact]
    public async Task SaveFilters_does_not_overwrite_tracking_minimum_elevation_or_pass_window()
    {
        var path = Path.Combine(Path.GetTempPath(), $"ow-planner-{Guid.NewGuid():N}", "settings.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);

        using var settings = new SettingsService(path);
        settings.Load();
        settings.Current.MinimumElevationDeg = 12;
        settings.Current.PassPredictionHours = 36;
        settings.Current.PassFilterMinDurationMinutes = 10;
        settings.Current.PassPlannerPredictionHours = 72;
        settings.Current.PassPlannerMinElevationDeg = 25;
        await settings.SaveAsync();

        var vm = new PassPlanningViewModel(
            settings,
            new StubTleService(),
            null!,
            null!,
            LocalizationService.Instance);
        vm.FilterMinElevationDeg = 45;
        vm.FilterMinDurationMinutes = 15;
        vm.FilterPredictionHours = 96;

        await vm.SaveFiltersAndStationsAsync();

        Assert.Equal(12, settings.Current.MinimumElevationDeg);
        Assert.Equal(36, settings.Current.PassPredictionHours);
        Assert.Equal(45, settings.Current.PassPlannerMinElevationDeg);
        Assert.Equal(15, settings.Current.PassFilterMinDurationMinutes);
        Assert.Equal(96, settings.Current.PassPlannerPredictionHours);
    }

    [Fact]
    public void Initialize_uses_tracking_elevation_until_the_planner_has_its_own()
    {
        var path = Path.Combine(Path.GetTempPath(), $"ow-planner-{Guid.NewGuid():N}", "settings.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);

        using var settings = new SettingsService(path);
        settings.Load();
        settings.Current.MinimumElevationDeg = 18;
        settings.Current.PassPlannerMinElevationDeg = null;
        settings.Current.PassPlannerPredictionHours = 60;
        settings.Current.PassFilterMinDurationMinutes = 3;

        var vm = new PassPlanningViewModel(
            settings,
            new StubTleService(),
            null!,
            null!,
            LocalizationService.Instance);
        vm.Initialize();

        Assert.Equal(18, vm.FilterMinElevationDeg);
        Assert.Equal(60, vm.FilterPredictionHours);
        Assert.Equal(3, vm.FilterMinDurationMinutes);
    }

    [Fact]
    public async Task Initialize_lists_settings_profiles_and_plans_from_the_selected_profile()
    {
        var path = Path.Combine(Path.GetTempPath(), $"ow-planner-profiles-{Guid.NewGuid():N}", "settings.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);

        using var settings = new SettingsService(path);
        settings.Load();
        settings.Current.GroundStation.DisplayName = "Home shack";
        settings.Current.GroundStation.Callsign = "MM9SQL";
        settings.Current.GroundStation.LatitudeDeg = 56.1;
        settings.Current.GroundStation.LongitudeDeg = -3.2;
        settings.Current.GroundStation.GridSquare = "IO85wm";
        settings.SyncActiveStationFromGroundStation();
        await settings.SaveAsync();

        var profiles = new SettingsProfileService(settings);
        profiles.EnsureInitialized();
        var portableId = profiles.CreateFresh("Portable");
        profiles.UpdateProfileStation(portableId, new GroundStation
        {
            DisplayName = "Portable",
            LatitudeDeg = 51.45,
            LongitudeDeg = -2.58,
            GridSquare = "IO81vk",
            AltitudeMetersAsl = 40
        });

        var vm = new PassPlanningViewModel(
            settings,
            new StubTleService(),
            null!,
            null!,
            LocalizationService.Instance,
            profiles);
        vm.Initialize();

        Assert.Equal(2, vm.Stations.Count);
        Assert.Equal("Home shack", vm.Stations.Single(s => s.Id == profiles.ActiveProfileId).Name);
        Assert.Equal("Portable", vm.Stations.Single(s => s.Id == portableId).Name);

        vm.SelectedPlannerStation = vm.Stations.Single(s => s.Id == portableId);
        Assert.Equal("IO81vk", vm.StationGridSquare);
        Assert.Equal(51.45, vm.StationLatitudeDeg);
        Assert.Equal("MM9SQL", settings.Current.GroundStation.Callsign);

        vm.StationLatitudeDeg = 52.1;
        vm.StationLongitudeDeg = -2.4;
        vm.StationGridSquare = "IO82ub";
        await vm.SaveFiltersAndStationsAsync();

        Assert.Equal("IO85wm", settings.Current.GroundStation.GridSquare);
        Assert.Equal("IO82ub", profiles.GetProfileSettings(portableId).GroundStation.GridSquare);

        await vm.ApplyAsActiveStationAsync();
        Assert.Equal(portableId, vm.ProfileIdToActivate);
        Assert.Equal(profiles.ActiveProfileId, vm.Stations.Single(s => s.Name == "Home shack").Id);
    }

    private sealed class StubTleService : ITleService
    {
        public IReadOnlyList<SatelliteCatalogEntry> Catalog => [];
        public DateTime? LastFetchedUtc => null;
        public string CachePath => "";
        public TleCatalogLoadDiagnostics? LastLoadDiagnostics => null;
        public bool IsStale(int staleHours) => false;
        public Task RefreshAsync(bool force = false, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task EnsureLoadedAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public void InvalidateCatalog() { }
        public string ActiveSourceLabel => "Test";
        public IReadOnlyList<SatelliteCatalogEntry> GetEnabledSatellites(AppSettings settings) => [];
    }
}
