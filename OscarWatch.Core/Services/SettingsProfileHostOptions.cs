namespace OscarWatch.Core.Services;

/// <summary>How this process hosts named settings profiles.</summary>
public sealed class SettingsProfileHostOptions
{
    /// <summary>OscarWatch app-data folder that holds <c>settings.json</c> and <c>profiles.json</c>.</summary>
    public string? DataDirectory { get; init; }

    /// <summary>
    /// True when this process is a second window bound to one profile.
    /// Live settings stay in a working file; <c>settings.json</c> is left to the main window.
    /// </summary>
    public bool Sidecar { get; init; }

    /// <summary>Profile this sidecar window opened with.</summary>
    public string? BoundProfileId { get; init; }

    /// <summary>True when another OscarWatch window already has that profile open.</summary>
    public Func<string, bool>? IsProfileOpenElsewhere { get; init; }
}
