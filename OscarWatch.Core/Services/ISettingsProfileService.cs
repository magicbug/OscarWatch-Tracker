using OscarWatch.Core.Models;

namespace OscarWatch.Core.Services;

public interface ISettingsProfileService
{
    IReadOnlyList<SettingsProfileEntry> Profiles { get; }
    string ActiveProfileId { get; }
    string ActiveProfileName { get; }
    bool HasMultipleProfiles { get; }
    event Action? Changed;

    void EnsureInitialized();
    SettingsProfileSummary GetSummary(string profileId);
    SettingsProfileSummary GetActiveSummary();
    AppSettings GetProfileSettings(string profileId);
    void UpdateProfileStation(string profileId, GroundStation station);
    string CreateFresh(string name);
    string Clone(string sourceProfileId, string name);
    void Rename(string profileId, string name);
    void Delete(string profileId);
    Task SwitchAsync(string profileId, CancellationToken cancellationToken = default);
}
