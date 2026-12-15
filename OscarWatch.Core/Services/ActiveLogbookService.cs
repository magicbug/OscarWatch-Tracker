using OscarWatch.Core.Models;

namespace OscarWatch.Core.Services;

public sealed class ActiveLogbookService : IActiveLogbookService
{
    private readonly IQsoLogbookRepository _repository;
    private readonly ISettingsService _settings;

    public ActiveLogbookService(IQsoLogbookRepository repository, ISettingsService settings)
    {
        _repository = repository;
        _settings = settings;
    }

    public event Action? Changed;

    public long? ActiveLogbookId => _settings.Current.QsoLogbook.ActiveLogbookId;

    public void SetActiveLogbookId(long? logbookId)
    {
        if (_settings.Current.QsoLogbook.ActiveLogbookId == logbookId)
            return;

        _settings.Current.QsoLogbook.ActiveLogbookId = logbookId;
        _settings.RequestSave();
        Changed?.Invoke();
    }

    public void NotifyWorkedLookupScopeChanged() => Changed?.Invoke();

    public QsoLogbook? ResolveSelection(IReadOnlyList<QsoLogbook> logbooks)
    {
        if (logbooks.Count == 0)
        {
            SetActiveLogbookId(null);
            return null;
        }

        if (ActiveLogbookId is long savedId)
        {
            var match = logbooks.FirstOrDefault(l => l.Id == savedId);
            if (match is not null)
                return match;
        }

        var fallback = logbooks[0];
        SetActiveLogbookId(fallback.Id);
        return fallback;
    }

    public async Task<QsoLogbook> GetLogTargetAsync(
        QsoLogbookCreateRequest createIfEmpty,
        CancellationToken cancellationToken = default)
    {
        var logbooks = await _repository.ListLogbooksAsync(cancellationToken).ConfigureAwait(false);
        var selected = ResolveSelection(logbooks);
        if (selected is not null)
            return selected;

        var created = await _repository.GetOrCreateLogbookAsync(createIfEmpty, cancellationToken).ConfigureAwait(false);
        SetActiveLogbookId(created.Id);
        return created;
    }
}