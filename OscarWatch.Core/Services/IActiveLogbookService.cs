using OscarWatch.Core.Models;

namespace OscarWatch.Core.Services;

/// <summary>
/// App-wide selected logbook for the Logbook window and automatic QSO logging (FT4, Terminal).
/// </summary>
public interface IActiveLogbookService
{
    /// <summary>
    /// Raised when the active logbook id changes, or when
    /// <see cref="NotifyWorkedLookupScopeChanged"/> is called after the worked-lookup setting changes.
    /// </summary>
    event Action? Changed;

    long? ActiveLogbookId { get; }

    void SetActiveLogbookId(long? logbookId);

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