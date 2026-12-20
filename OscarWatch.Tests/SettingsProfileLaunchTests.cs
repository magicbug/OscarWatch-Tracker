using OscarWatch.Core.Models;
using OscarWatch.Core.Services;
using OscarWatch.Services;

namespace OscarWatch.Tests;

public sealed class SettingsProfileLaunchTests
{
    [Fact]
    public void ReadProfileArgument_accepts_separate_and_equals_forms()
    {
        Assert.Equal("GEO", AppLaunch.ReadProfileArgument(["--profile", "GEO"]));
        Assert.Equal("LEO shack", AppLaunch.ReadProfileArgument(["--profile=LEO shack"]));
        Assert.Null(AppLaunch.ReadProfileArgument(["--allow-multiple"]));
    }

    [Fact]
    public async Task TryResolve_finds_a_profile_by_name_or_id()
    {
        using var folder = new TempSettingsFolder();
        var settings = folder.CreateLoadedService();
        settings.Current.GroundStation.Callsign = "MM9SQL";
        settings.SyncActiveStationFromGroundStation();
        await settings.SaveAsync();

        var profiles = new SettingsProfileService(settings);
        profiles.EnsureInitialized();
        var geoId = profiles.CreateFresh("GEO");

        Assert.True(SettingsProfileLaunch.TryResolve(folder.Path, "GEO", out var byName, out var snapshot));
        Assert.Equal(geoId, byName.Id);
        Assert.True(File.Exists(snapshot));

        Assert.True(SettingsProfileLaunch.TryResolve(folder.Path, geoId, out var byId, out _));
        Assert.Equal("GEO", byId.Name);
        Assert.False(SettingsProfileLaunch.TryResolve(folder.Path, "Missing", out _, out _));
    }

    [Fact]
    public async Task Sidecar_window_saves_its_profile_without_rewriting_settings_json()
    {
        using var folder = new TempSettingsFolder();
        var primarySettings = folder.CreateLoadedService();
        primarySettings.Current.GroundStation.Callsign = "MM9SQL";
        primarySettings.Current.GroundStation.GridSquare = "IO85wm";
        primarySettings.SyncActiveStationFromGroundStation();
        await primarySettings.SaveAsync();

        var primary = new SettingsProfileService(primarySettings);
        primary.EnsureInitialized();
        var geoId = primary.CreateFresh("GEO");
        primary.UpdateProfileStation(geoId, new GroundStation
        {
            DisplayName = "GEO",
            Callsign = "MM9SQL",
            LatitudeDeg = 51.45,
            LongitudeDeg = -2.58,
            GridSquare = "IO81vk",
            AltitudeMetersAsl = 40
        });

        var workingPath = Path.Combine(folder.Path, "instances", geoId, "settings.json");
        Directory.CreateDirectory(Path.GetDirectoryName(workingPath)!);
        File.Copy(Path.Combine(folder.Path, "profiles", geoId + ".json"), workingPath);

        using var sidecarSettings = new SettingsService(workingPath);
        sidecarSettings.Load();
        var sidecar = new SettingsProfileService(
            sidecarSettings,
            new SettingsProfileHostOptions
            {
                DataDirectory = folder.Path,
                Sidecar = true,
                BoundProfileId = geoId
            });
        sidecar.EnsureInitialized();

        Assert.Equal(geoId, sidecar.ActiveProfileId);
        Assert.Equal("GEO", sidecar.ActiveProfileName);
        Assert.Equal("IO81vk", sidecarSettings.Current.GroundStation.GridSquare);

        sidecarSettings.Current.GroundStation.GridSquare = "IO82aa";
        sidecarSettings.SyncActiveStationFromGroundStation();
        await sidecarSettings.SaveAsync();

        Assert.Equal("IO85wm", primarySettings.Current.GroundStation.GridSquare);
        Assert.Equal(primary.ActiveProfileId, SettingsProfileLaunch.ReadActiveProfileId(folder.Path));
        Assert.Equal("IO82aa", primary.GetProfileSettings(geoId).GroundStation.GridSquare);
        Assert.True(SettingsService.TryParse(File.ReadAllText(Path.Combine(folder.Path, "settings.json")), out var live, out _));
        Assert.Equal("IO85wm", live.GroundStation.GridSquare);
    }

    private sealed class TempSettingsFolder : IDisposable
    {
        public TempSettingsFolder()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "oscarwatch-launch-" + Guid.NewGuid().ToString("N"));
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
            }
        }
    }
}
