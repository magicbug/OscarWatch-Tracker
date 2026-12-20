using System.Text.Json;
using System.Text.Json.Serialization;
using OscarWatch.Core.Models;

namespace OscarWatch.Core.Services;

/// <summary>Reads the profile index before the app UI starts, so a launch can pick a profile.</summary>
public static class SettingsProfileLaunch
{
    private static readonly JsonSerializerOptions IndexJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static string DefaultDataDirectory =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "OscarWatch");

    public static string DefaultSettingsPath =>
        Path.Combine(DefaultDataDirectory, "settings.json");

    public static bool TryResolve(string dataDirectory, string nameOrId, out SettingsProfileEntry entry, out string snapshotPath)
    {
        entry = new SettingsProfileEntry();
        snapshotPath = "";
        if (string.IsNullOrWhiteSpace(nameOrId))
            return false;

        var indexPath = Path.Combine(dataDirectory, "profiles.json");
        if (!File.Exists(indexPath))
            return false;

        try
        {
            var index = JsonSerializer.Deserialize<SettingsProfileIndex>(File.ReadAllText(indexPath), IndexJsonOptions);
            if (index?.Profiles is null || index.Profiles.Count == 0)
                return false;

            var match = index.Profiles.FirstOrDefault(p =>
                    string.Equals(p.Id, nameOrId, StringComparison.OrdinalIgnoreCase))
                ?? index.Profiles.FirstOrDefault(p =>
                    string.Equals(p.Name, nameOrId, StringComparison.OrdinalIgnoreCase));
            if (match is null || string.IsNullOrWhiteSpace(match.Id))
                return false;

            var file = string.IsNullOrWhiteSpace(match.File) ? match.Id + ".json" : match.File;
            var path = Path.Combine(dataDirectory, "profiles", file);
            if (!File.Exists(path))
                return false;

            entry = match;
            snapshotPath = path;
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static string? ReadActiveProfileId(string dataDirectory)
    {
        var indexPath = Path.Combine(dataDirectory, "profiles.json");
        if (!File.Exists(indexPath))
            return null;

        try
        {
            var index = JsonSerializer.Deserialize<SettingsProfileIndex>(File.ReadAllText(indexPath), IndexJsonOptions);
            return string.IsNullOrWhiteSpace(index?.ActiveProfileId) ? null : index.ActiveProfileId;
        }
        catch
        {
            return null;
        }
    }
}
