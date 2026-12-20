namespace OscarWatch.Core.Models;

/// <summary>Named settings profiles stored beside the live <c>settings.json</c>.</summary>
public sealed class SettingsProfileIndex
{
    public string ActiveProfileId { get; set; } = "";
    public List<SettingsProfileEntry> Profiles { get; set; } = [];
}

public sealed class SettingsProfileEntry
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string File { get; set; } = "";
}

public sealed class SettingsProfileSummary
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Callsign { get; init; }
    public required string GridSquare { get; init; }
    public required string DisplayName { get; init; }
    public required string RadioLabel { get; init; }
    public required bool CloudlogEnabled { get; init; }
    public required bool RotatorEnabled { get; init; }
    public required string UiLanguage { get; init; }
    public bool IsActive { get; init; }
}
