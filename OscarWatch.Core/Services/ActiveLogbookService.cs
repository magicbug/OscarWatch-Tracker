using OscarWatch.Core.Models;

namespace OscarWatch.Core.Services;

public sealed class ActiveLogbookService : IActiveLogbookService
{
    private readonly IQsoLogbookRepository _repository;
    private readonly ISettingsService _settings;
    private int _identityLoadGeneration;

    public ActiveLogbookService(IQsoLogbookRepository repository, ISettingsService settings)
    {
        _repository = repository;
        _settings = settings;
        if (ActiveLogbookId is long id)
            _ = LoadIdentityAsync(id);
    }

    public event Action? Changed;

    public long? ActiveLogbookId => _settings.Current.QsoLogbook.ActiveLogbookId;

    public string? ActiveMyCallsign { get; private set; }

    public string? ActiveMyGridSquare { get; private set; }

    public void SetActiveLogbookId(long? logbookId)
    {
        if (_settings.Current.QsoLogbook.ActiveLogbookId == logbookId)
            return;

        _settings.Current.QsoLogbook.ActiveLogbookId = logbookId;
        _settings.RequestSave();
        if (logbookId is null)
        {
            ApplyIdentity(null);
            Changed?.Invoke();
            return;
        }

        _ = LoadIdentityThenNotifyAsync(logbookId.Value);
    }

    public void SetActiveLogbook(QsoLogbook? logbook)
    {
        var id = logbook?.Id;
        var idChanged = _settings.Current.QsoLogbook.ActiveLogbookId != id;
        if (idChanged)
        {
            _settings.Current.QsoLogbook.ActiveLogbookId = id;
            _settings.RequestSave();
        }

        var identityChanged = ApplyIdentity(logbook);
        if (idChanged || identityChanged)
            Changed?.Invoke();
    }

    public void RememberIdentity(QsoLogbook? logbook)
    {
        if (!ApplyIdentity(logbook))
            return;

        Changed?.Invoke();
    }

    public void NotifyWorkedLookupScopeChanged() => Changed?.Invoke();

    public QsoLogbook? ResolveSelection(IReadOnlyList<QsoLogbook> logbooks)
    {
        if (logbooks.Count == 0)
        {
            SetActiveLogbook(null);
            return null;
        }

        if (ActiveLogbookId is long savedId)
        {
            var match = logbooks.FirstOrDefault(l => l.Id == savedId);
            if (match is not null)
            {
                if (ApplyIdentity(match))
                    Changed?.Invoke();
                return match;
            }
        }

        var fallback = logbooks[0];
        SetActiveLogbook(fallback);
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
        SetActiveLogbook(created);
        return created;
    }

    private bool ApplyIdentity(QsoLogbook? logbook)
    {
        var call = logbook?.MyCallsign;
        var grid = logbook?.MyGridSquare;
        if (string.Equals(ActiveMyCallsign, call, StringComparison.Ordinal)
            && string.Equals(ActiveMyGridSquare, grid, StringComparison.Ordinal))
            return false;

        ActiveMyCallsign = call;
        ActiveMyGridSquare = grid;
        return true;
    }

    private async Task LoadIdentityThenNotifyAsync(long logbookId)
    {
        await LoadIdentityAsync(logbookId).ConfigureAwait(false);
        Changed?.Invoke();
    }

    private async Task LoadIdentityAsync(long logbookId)
    {
        var generation = Interlocked.Increment(ref _identityLoadGeneration);
        try
        {
            var logbook = await _repository.GetLogbookByIdAsync(logbookId).ConfigureAwait(false);
            if (generation != _identityLoadGeneration)
                return;
            if (ActiveLogbookId != logbookId)
                return;
            ApplyIdentity(logbook);
        }
        catch
        {
            // Identity stays empty until the next successful resolve; FT4 falls back to Station.
        }
    }
}
