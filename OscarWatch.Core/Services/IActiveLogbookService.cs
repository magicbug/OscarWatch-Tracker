using OscarWatch.Core.Models;

namespace OscarWatch.Core.Services;

/// <summary>
/// App-wide selected logbook for the Logbook window and automatic QSO logging (FT4, Terminal).
/// </summary>
public interface IActiveLogbookService
{
    /// <summary>
    /// Raised when the active logbook id changes, when cached My callsign/grid change, or when
    /// <see cref="NotifyWorkedLookupScopeChanged"/> is called after the worked-lookup setting changes.
    /// </summary>
    event Action? Changed;

    long? ActiveLogbookId { get; }

    /// <summary>Cached My callsign for the active logbook. Null or empty until resolved.</summary>
    string? ActiveMyCallsign { get; }

    /// <summary>Cached My grid for the active logbook. Null or empty until resolved.</summary>
    string? ActiveMyGridSquare { get; }

    void SetActiveLogbookId(long? logbookId);

    /// <summary>
    /// Sets the active logbook id and caches My callsign/grid from <paramref name="logbook"/> in one go.
    /// Prefer this when the selected <see cref="QsoLogbook"/> is already loaded.
    /// </summary>
    void SetActiveLogbook(QsoLogbook? logbook);

    /// <summary>
    /// Updates cached My callsign/grid (for example after Edit logbook) and raises
    /// <see cref="Changed"/> when they differ.
    /// </summary>
    void RememberIdentity(QsoLogbook? logbook);

    /// <summary>Tell FT4 / CW / Terminal to reload worked-call shading after the scope setting changes.</summary>
    void NotifyWorkedLookupScopeChanged();

    /// <summary>
    /// Pick the logbook to show after loading the list. Updates persistence when falling back.
    /// </summary>
    QsoLogbook? ResolveSelection(IReadOnlyList<QsoLogbook> logbooks);

    /// <summary>
    /// Logbook target for live auto-logging. Creates the default logbook when none exist.
    /// </summary>
    Task<QsoLogbook> GetLogTargetAsync(
        QsoLogbookCreateRequest createIfEmpty,
        CancellationToken cancellationToken = default);
}
