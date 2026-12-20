using OscarWatch.Core.Models;
using OscarWatch.Core.Services;

namespace OscarWatch.Tests;

public sealed class SettingsProfileServiceTests
{
    [Fact]
    public async Task EnsureInitialized_migrates_existing_settings_into_one_named_profile()
    {
        using var folder = new TempSettingsFolder();
        var settings = folder.CreateLoadedService();
        settings.Current.GroundStation.DisplayName = "Home shack";
        settings.Current.GroundStation.Callsign = "MM9SQL";
        settings.Current.GroundStation.LatitudeDeg = 56.1;
        settings.Current.GroundStation.LongitudeDeg = -3.2;
        settings.Current.GroundStation.GridSquare = "IO85wm";
        settings.SyncActiveStationFromGroundStation();
        await settings.SaveAsync();

        var profiles = new SettingsProfileService(settings);
        profiles.EnsureInitialized();

        Assert.Single(profiles.Profiles);
        Assert.Equal("Home shack", profiles.ActiveProfileName);
        Assert.False(profiles.HasMultipleProfiles);
        Assert.True(File.Exists(Path.Combine(folder.Path, "profiles.json")));
        Assert.True(File.Exists(Path.Combine(folder.Path, "profiles", profiles.Profiles[0].File)));

        var reloaded = folder.CreateLoadedService();
        Assert.Equal("MM9SQL", reloaded.Current.GroundStation.Callsign);
        Assert.Equal("IO85wm", reloaded.Current.GroundStation.GridSquare);
    }

    [Fact]
    public async Task CreateFresh_and_clone_keep_independent_snapshots()
    {
        using var folder = new TempSettingsFolder();
        var settings = folder.CreateLoadedService();
        settings.Current.GroundStation.Callsign = "MM9SQL";
        settings.Current.Rig.Enabled = true;
        settings.Current.Rig.Type = RigType.IcomIc9700;
        settings.SyncActiveStationFromGroundStation();
        await settings.SaveAsync();

        var profiles = new SettingsProfileService(settings);
        profiles.EnsureInitialized();
        var freshId = profiles.CreateFresh("Portable");
        var cloneId = profiles.Clone(profiles.ActiveProfileId, "Club copy");

        Assert.Equal(3, profiles.Profiles.Count);
        Assert.Equal("MM9SQL", profiles.GetSummary(cloneId).Callsign);
        Assert.Equal("IC-9700", profiles.GetSummary(cloneId).RadioLabel);
        Assert.Equal("", profiles.GetSummary(freshId).Callsign);
        Assert.Equal("none", profiles.GetSummary(freshId).RadioLabel);
        Assert.Equal(profiles.ActiveProfileId, profiles.Profiles[0].Id);
    }

    [Fact]
    public async Task Switch_replaces_live_settings_and_keeps_the_previous_profile()
    {
        using var folder = new TempSettingsFolder();
        var settings = folder.CreateLoadedService();
        settings.Current.GroundStation.Callsign = "MM9SQL";
        settings.Current.GroundStation.LatitudeDeg = 56.1;
        settings.Current.GroundStation.GridSquare = "IO85wm";
        settings.Current.Cloudlog.Enabled = true;
        settings.SyncActiveStationFromGroundStation();
        await settings.SaveAsync();

        var profiles = new SettingsProfileService(settings);
        profiles.EnsureInitialized();
        var homeId = profiles.ActiveProfileId;
        var portableId = profiles.CreateFresh("Portable FT-817");

        await profiles.SwitchAsync(portableId);

        Assert.Equal(portableId, profiles.ActiveProfileId);
        Assert.Equal("", settings.Current.GroundStation.Callsign);
        Assert.False(settings.Current.Cloudlog.Enabled);

        await profiles.SwitchAsync(homeId);
        Assert.Equal("MM9SQL", settings.Current.GroundStation.Callsign);
        Assert.True(settings.Current.Cloudlog.Enabled);
        Assert.Equal("IO85wm", settings.Current.GroundStation.GridSquare);
    }

    [Fact]
    public void Rename_rejects_duplicate_names_and_delete_refuses_the_last_profile()
    {
        using var folder = new TempSettingsFolder();
        var settings = folder.CreateLoadedService();
        var profiles = new SettingsProfileService(settings);
        profiles.EnsureInitialized();
        var extraId = profiles.CreateFresh("Portable");

        var duplicate = Assert.Throws<SettingsProfileException>(() => profiles.Rename(extraId, profiles.ActiveProfileName));
        Assert.Equal(SettingsProfileError.NameDuplicate, duplicate.Error);

        profiles.Rename(extraId, "Portable FT-817");
        Assert.Equal("Portable FT-817", profiles.Profiles.Single(p => p.Id == extraId).Name);

        profiles.Delete(extraId);
        var last = Assert.Throws<SettingsProfileException>(() => profiles.Delete(profiles.ActiveProfileId));
        Assert.Equal(SettingsProfileError.LastProfile, last.Error);
    }

    [Fact]
    public async Task Save_updates_the_active_profile_snapshot()
    {
        using var folder = new TempSettingsFolder();
        var settings = folder.CreateLoadedService();
        var profiles = new SettingsProfileService(settings);
        profiles.EnsureInitialized();

        settings.Current.GroundStation.Callsign = "GM4XYZ";
        settings.Current.GroundStation.LatitudeDeg = 55.8;
        settings.SyncActiveStationFromGroundStation();
        await settings.SaveAsync();

        var snapshotPath = Path.Combine(folder.Path, "profiles", profiles.Profiles[0].File);
        Assert.True(SettingsService.TryParse(File.ReadAllText(snapshotPath), out var parsed, out _));
        Assert.Equal("GM4XYZ", parsed.GroundStation.Callsign);
    }

    [Fact]
    public async Task Missing_live_settings_restore_the_active_profile_instead_of_factory_defaults()
    {
        using var folder = new TempSettingsFolder();
        var settings = folder.CreateLoadedService();
        settings.Current.GroundStation.Callsign = "MM9SQL";
        settings.Current.GroundStation.LatitudeDeg = 56.1;
        settings.Current.GroundStation.LongitudeDeg = -3.2;
        settings.Current.GroundStation.GridSquare = "IO85wm";
        settings.SyncActiveStationFromGroundStation();
        await settings.SaveAsync();

        var profiles = new SettingsProfileService(settings);
        profiles.EnsureInitialized();
        File.Delete(Path.Combine(folder.Path, "settings.json"));

        var reloadedSettings = folder.CreateLoadedService();
        Assert.True(reloadedSettings.CreatedMissingFile);
        Assert.Equal("", reloadedSettings.Current.GroundStation.Callsign);

        var reloadedProfiles = new SettingsProfileService(reloadedSettings);
        reloadedProfiles.EnsureInitialized();

        Assert.Equal("MM9SQL", reloadedSettings.Current.GroundStation.Callsign);
        Assert.Equal("IO85wm", reloadedSettings.Current.GroundStation.GridSquare);
        Assert.Equal("MM9SQL", reloadedProfiles.GetActiveSummary().Callsign);
    }

    [Fact]
    public async Task UpdateProfileStation_writes_an_inactive_profile_without_changing_live_settings()
    {
        using var folder = new TempSettingsFolder();
        var settings = folder.CreateLoadedService();
        settings.Current.GroundStation.Callsign = "MM9SQL";
        settings.Current.GroundStation.GridSquare = "IO85wm";
        settings.SyncActiveStationFromGroundStation();
        await settings.SaveAsync();

        var profiles = new SettingsProfileService(settings);
        profiles.EnsureInitialized();
        var portableId = profiles.CreateFresh("Portable");
        profiles.UpdateProfileStation(portableId, new GroundStation
        {
            DisplayName = "Portable",
            Callsign = "MM9SQL",
            LatitudeDeg = 51.45,
            LongitudeDeg = -2.58,
            GridSquare = "IO81vk",
            AltitudeMetersAsl = 40
        });

        Assert.Equal("IO85wm", settings.Current.GroundStation.GridSquare);
        Assert.Equal("IO81vk", profiles.GetProfileSettings(portableId).GroundStation.GridSquare);
        Assert.Equal("MM9SQL", profiles.GetProfileSettings(profiles.ActiveProfileId).GroundStation.Callsign);
    }

    [Fact]
    public void Extra_planner_stations_become_named_profiles()
    {
        using var folder = new TempSettingsFolder();
        var settings = folder.CreateLoadedService();
        settings.EnsureSavedStations();
        settings.Current.GroundStation.DisplayName = "Home shack";
        settings.Current.GroundStation.Callsign = "MM9SQL";
        settings.Current.GroundStation.GridSquare = "IO85wm";
        settings.SyncActiveStationFromGroundStation();
        settings.Current.SavedStations.Add(new StationProfile
        {
            DisplayName = "Portable",
            Callsign = "MM9SQL",
            LatitudeDeg = 51.45,
            LongitudeDeg = -2.58,
            GridSquare = "IO81vk",
            AltitudeMetersAsl = 40
        });

        var profiles = new SettingsProfileService(settings);
        profiles.EnsureInitialized();

        Assert.Equal(2, profiles.Profiles.Count);
        Assert.Equal("Home shack", profiles.ActiveProfileName);
        var portable = profiles.Profiles.Single(p => p.Name == "Portable");
        Assert.Equal("IO81vk", profiles.GetSummary(portable.Id).GridSquare);
        Assert.Equal("IO85wm", settings.Current.GroundStation.GridSquare);
        Assert.Single(settings.Current.SavedStations);
    }

    [Fact]
    public void Damaged_inactive_profile_does_not_block_startup()
    {
        using var folder = new TempSettingsFolder();
        var settings = folder.CreateLoadedService();
        var profiles = new SettingsProfileService(settings);
        profiles.EnsureInitialized();
        var extraId = profiles.CreateFresh("Broken");
        var extra = profiles.Profiles.Single(p => p.Id == extraId);
        File.WriteAllText(Path.Combine(folder.Path, "profiles", extra.File), "{ not json");

        var reloadedSettings = folder.CreateLoadedService();
        var reloadedProfiles = new SettingsProfileService(reloadedSettings);
        reloadedProfiles.EnsureInitialized();

        Assert.Equal(2, reloadedProfiles.Profiles.Count);
        Assert.Equal("", reloadedProfiles.GetSummary(extraId).Callsign);
    }

    private sealed class TempSettingsFolder : IDisposable
    {
        public TempSettingsFolder()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "oscarwatch-profiles-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public SettingsService CreateLoadedService()
        {
            var service = new SettingsService(System.IO.Path.Combine(Path, "settings.json"));
            service.Load();
            return service;
        }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(Path))
                    Directory.Delete(Path, recursive: true);
            }
            catch
            {
                // ignore temp cleanup
            }
        }
    }
}
