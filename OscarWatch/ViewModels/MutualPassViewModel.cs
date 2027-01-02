using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.DependencyInjection;
using CommunityToolkit.Mvvm.Input;
using OscarWatch.Core.Display;
using OscarWatch.Core.Geo;
using OscarWatch.Core.Models;
using OscarWatch.Core.Services;
using OscarWatch.Localization;

namespace OscarWatch.ViewModels;

public partial class MutualPassViewModel : ViewModelBase
{
    /// <summary>
    /// Custom ranges longer than this still run, but the status line warns about TLE ageing and search time.
    /// </summary>
    private const int LongRangeWarningDays = 30;

    private readonly ISettingsService _settings;
    private readonly ITleService _tleService;
    private readonly TrackingOrchestrator _tracking;
    private readonly ILocalizationService _l;
    private CancellationTokenSource? _searchCts;

    public IReadOnlyList<string> TimeDisplayLabels { get; }
    public IReadOnlyList<string> TimeWindowModeLabels { get; }

    public ObservableCollection<MutualPassRow> Passes { get; } = [];
    public ObservableCollection<MutualPassRow> FilteredPasses { get; } = [];
    public ObservableCollection<string> SatelliteFilters { get; } = [];

    [ObservableProperty]
    private string _selectedSatelliteFilter = "All";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PairSummaryBadgeText))]
    private string _localStationSummary = "";

    [ObservableProperty]
    private string _remoteOperatorLabel = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PairSummaryBadgeText))]
    private string _remoteGridSquare = "";

    [ObservableProperty]
    private double _filterMinElevationDeg = 5;

    [ObservableProperty]
    private int _filterMinPassDurationMinutes = 2;

    [ObservableProperty]
    private int _filterMinMutualDurationMinutes = 1;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsHours24))]
    [NotifyPropertyChangedFor(nameof(IsHours48))]
    [NotifyPropertyChangedFor(nameof(IsHours72))]
    [NotifyPropertyChangedFor(nameof(IsHours168))]
    private int _filterPredictionHours = 48;

    [ObservableProperty]
    private int _timeWindowModeIndex;

    [ObservableProperty]
    private DateTimeOffset _rangeStartDate;

    [ObservableProperty]
    private int _rangeStartHour;

    [ObservableProperty]
    private int _rangeStartMinute;

    [ObservableProperty]
    private DateTimeOffset _rangeEndDate;

    [ObservableProperty]
    private int _rangeEndHour;

    [ObservableProperty]
    private int _rangeEndMinute;

    [ObservableProperty]
    private string _statusText = "";

    [ObservableProperty]
    private string _resultsContextLine = "";

    [ObservableProperty]
    private bool _hasResultsContext;

    [ObservableProperty]
    private bool _useUtcTime;

    [ObservableProperty]
    private int _wizardStep;

    [ObservableProperty]
    private bool _isSearching;

    private string _lastLocalLabel = "";
    private string _lastRemoteLabel = "";
    private GroundStation? _lastLocalSite;
    private GroundStation? _lastRemoteSite;

    public bool UseHoursAhead => TimeWindowModeIndex == 0;
    public bool UseDateRange => TimeWindowModeIndex == 1;
    public bool IsHours24 => FilterPredictionHours == 24;
    public bool IsHours48 => FilterPredictionHours == 48;
    public bool IsHours72 => FilterPredictionHours == 72;
    public bool IsHours168 => FilterPredictionHours == 168;
    public bool IsStationsStep => WizardStep == 0;
    public bool IsCriteriaStep => WizardStep == 1;
    public bool IsWhenStep => WizardStep == 2;
    public bool IsResultsStep => WizardStep == 3;
    public bool IsWizardSetupStep => WizardStep is 0 or 1;
    public bool ShowFindButton => !IsSearching;
    public bool HasAnyPasses => FilteredPasses.Count > 0;
    public bool ShowEmptyResultsHint => !IsSearching && FilteredPasses.Count == 0;

    public string PairSummaryBadgeText
    {
        get
        {
            var localGrid = _settings.Current.GroundStation.GridSquare?.Trim().ToUpperInvariant();
            if (string.IsNullOrEmpty(localGrid)) localGrid = "Local";
            var remoteGrid = RemoteGridSquare.Trim().ToUpperInvariant();
            return string.IsNullOrEmpty(remoteGrid)
                ? $"{localGrid} ↔ Remote"
                : $"{localGrid} ↔ {remoteGrid}";
        }
    }

    public string ResultCountBadgeText => FilteredPasses.Count == 1
        ? "1 mutual window"
        : $"{FilteredPasses.Count} mutual windows";

    public string WizardProgressText => WizardStep switch
    {
        0 => _l.Get("Mutual.Wizard.Progress", 1, 3, _l.Get("Mutual.Wizard.Step.Stations")),
        1 => _l.Get("Mutual.Wizard.Progress", 2, 3, _l.Get("Mutual.Wizard.Step.Criteria")),
        2 => _l.Get("Mutual.Wizard.Progress", 3, 3, _l.Get("Mutual.Wizard.Step.When")),
        _ => _l.Get("Mutual.Wizard.Step.Results")
    };

    public MutualPassViewModel(
        ISettingsService settings,
        ITleService tleService,
        TrackingOrchestrator tracking,
        ILocalizationService localization)
    {
        _settings = settings;
        _tleService = tleService;
        _tracking = tracking;
        _l = localization;
        TimeDisplayLabels =
        [
            _l.Get("Pass.Time.Local"),
            _l.Get("Pass.Time.Utc")
        ];
        TimeWindowModeLabels =
        [
            _l.Get("Mutual.TimeWindow.HoursAhead"),
            _l.Get("Mutual.TimeWindow.DateRange")
        ];
        _rangeStartDate = DateTimeOffset.UtcNow.Date;
        _rangeEndDate = DateTimeOffset.UtcNow.Date.AddDays(2);
    }

    public void Initialize()
    {
        var local = _settings.Current.GroundStation;
        LocalStationSummary = $"{local.DisplayName} ({local.GridSquare})";

        FilterMinElevationDeg = _settings.Current.MinimumElevationDeg;
        FilterMinPassDurationMinutes = _settings.Current.PassFilterMinDurationMinutes;
        FilterMinMutualDurationMinutes = Math.Max(1, FilterMinPassDurationMinutes / 2);
        FilterPredictionHours = _settings.Current.PassPredictionHours;
        UseUtcTime = _settings.Current.PassPlannerUseUtcTime;
        InitializeDateRangeDefaults();
        WizardStep = 0;
        RebuildSatelliteFilters();
        RebuildFilteredPasses();
    }

    partial void OnSelectedSatelliteFilterChanged(string value) => RebuildFilteredPasses();

    private void RebuildSatelliteFilters()
    {
        var allLabel = _l.Get("Planner.SatelliteFilter.All");
        var previous = SelectedSatelliteFilter;
        SatelliteFilters.Clear();
        SatelliteFilters.Add(allLabel);
        foreach (var sat in Passes.Select(p => p.SatelliteName).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(s => s, StringComparer.OrdinalIgnoreCase))
            SatelliteFilters.Add(sat);

        SelectedSatelliteFilter = SatelliteFilters.Contains(previous) ? previous : allLabel;
    }

    private void RebuildFilteredPasses()
    {
        var allLabel = _l.Get("Planner.SatelliteFilter.All");
        FilteredPasses.Clear();
        foreach (var row in Passes)
        {
            if (!string.IsNullOrEmpty(SelectedSatelliteFilter)
                && !string.Equals(SelectedSatelliteFilter, allLabel, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(row.SatelliteName, SelectedSatelliteFilter, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            FilteredPasses.Add(row);
        }

        OnPropertyChanged(nameof(HasAnyPasses));
        OnPropertyChanged(nameof(ShowEmptyResultsHint));
        OnPropertyChanged(nameof(ResultCountBadgeText));
    }

    [RelayCommand]
    private void SetPredictionHours(string? hoursText)
    {
        if (int.TryParse(hoursText, out var hours) && hours is >= 6 and <= 168)
            FilterPredictionHours = hours;
    }

    [RelayCommand]
    private void SetTimeWindowMode(string? indexText)
    {
        if (int.TryParse(indexText, out var idx) && idx is 0 or 1)
            TimeWindowModeIndex = idx;
    }

    partial void OnWizardStepChanged(int value)
    {
        OnPropertyChanged(nameof(IsStationsStep));
        OnPropertyChanged(nameof(IsCriteriaStep));
        OnPropertyChanged(nameof(IsWhenStep));
        OnPropertyChanged(nameof(IsResultsStep));
        OnPropertyChanged(nameof(IsWizardSetupStep));
        OnPropertyChanged(nameof(ShowFindButton));
        OnPropertyChanged(nameof(WizardProgressText));
        WizardBackCommand.NotifyCanExecuteChanged();
        WizardNextCommand.NotifyCanExecuteChanged();
        FindPassesCommand.NotifyCanExecuteChanged();
        EditSearchCommand.NotifyCanExecuteChanged();
    }

    partial void OnIsSearchingChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowFindButton));
        OnPropertyChanged(nameof(ShowEmptyResultsHint));
        WizardBackCommand.NotifyCanExecuteChanged();
        WizardNextCommand.NotifyCanExecuteChanged();
        FindPassesCommand.NotifyCanExecuteChanged();
        EditSearchCommand.NotifyCanExecuteChanged();
        CancelSearchCommand.NotifyCanExecuteChanged();
    }

    partial void OnRemoteGridSquareChanged(string value)
    {
        WizardNextCommand.NotifyCanExecuteChanged();
        FindPassesCommand.NotifyCanExecuteChanged();
    }

    private bool CanWizardBack() => !IsSearching && WizardStep is > 0 and < 3;

    private bool CanWizardNext() => !IsSearching && WizardStep is 0 or 1 && ValidateStationsStep();

    private bool CanFindPasses() => !IsSearching && ValidateStationsStep();

    private bool CanEditSearch() => !IsSearching && WizardStep == 3;

    [RelayCommand(CanExecute = nameof(CanWizardBack))]
    private void WizardBack()
    {
        if (WizardStep > 0 && WizardStep < 3)
            WizardStep--;
    }

    [RelayCommand(CanExecute = nameof(CanWizardNext))]
    private void WizardNext()
    {
        if (WizardStep == 0 && !ValidateStationsStep(showStatus: true))
            return;

        if (WizardStep < 2)
            WizardStep++;
    }

    [RelayCommand(CanExecute = nameof(CanEditSearch))]
    private void EditSearch() => WizardStep = 0;

    [RelayCommand(CanExecute = nameof(CanFindPasses))]
    private Task FindPassesAsync() => RefreshPassesAsync();

    private bool CanCancelSearch() => IsSearching;

    [RelayCommand(CanExecute = nameof(CanCancelSearch))]
    private void CancelSearch()
    {
        _searchCts?.Cancel();
        StatusText = _l.Get("Mutual.Status.Cancelling");
    }

    private bool ValidateStationsStep(bool showStatus = false)
    {
        if (RemoteGridSquare.Trim().Length >= 4)
            return true;

        if (showStatus)
            StatusText = _l.Get("Mutual.Status.EnterGrid");

        return false;
    }

    partial void OnTimeWindowModeIndexChanged(int value)
    {
        OnPropertyChanged(nameof(UseHoursAhead));
        OnPropertyChanged(nameof(UseDateRange));
    }

    partial void OnUseUtcTimeChanged(bool value)
    {
        OnPropertyChanged(nameof(TimeDisplayIndex));
        _settings.Current.PassPlannerUseUtcTime = value;
        RefreshPassDisplayTimes();
        InitializeDateRangeDefaults();
        _settings.RequestSave();
    }

    public int TimeDisplayIndex
    {
        get => UseUtcTime ? 1 : 0;
        set
        {
            if (value is not (0 or 1) || UseUtcTime == (value == 1))
                return;

            UseUtcTime = value == 1;
        }
    }

    private void InitializeDateRangeDefaults()
    {
        var now = UseUtcTime ? DateTimeOffset.UtcNow : DateTimeOffset.Now;
        var start = now;
        var end = start.AddHours(FilterPredictionHours);

        RangeStartDate = start.Date;
        RangeStartHour = start.Hour;
        RangeStartMinute = start.Minute;
        RangeEndDate = end.Date;
        RangeEndHour = end.Hour;
        RangeEndMinute = end.Minute;
    }

    private void RefreshPassDisplayTimes()
    {
        if (Passes.Count == 0)
            return;

        var rows = Passes.ToList();
        Passes.Clear();
        foreach (var row in rows)
            Passes.Add(MutualPassRow.From(
                row.Source,
                _lastLocalLabel,
                _lastRemoteLabel,
                UseUtcTime,
                _settings.Current.Use24HourClock));

        RebuildFilteredPasses();
    }

    [RelayCommand]
    private async Task RefreshPassesAsync()
    {
        if (!ValidateStationsStep(showStatus: true))
            return;

        if (!TryGetSearchWindowUtc(out var utcStart, out var utcEnd, out var rangeErrorKey, out var longRangeDays))
        {
            StatusText = _l.Get(rangeErrorKey!);
            return;
        }

        _searchCts?.Cancel();
        _searchCts?.Dispose();
        _searchCts = new CancellationTokenSource();
        var token = _searchCts.Token;

        IsSearching = true;
        if (longRangeDays is int days)
            StatusText = _l.Get("Mutual.Status.LongRangeWarning", days) + " " + _l.Get("Pass.ComputingMutual");
        else
            StatusText = _l.Get("Pass.ComputingMutual");

        try
        {
            await _tleService.EnsureLoadedAsync().ConfigureAwait(true);
            token.ThrowIfCancellationRequested();

            var grid = RemoteGridSquare.Trim();
            var (lat, lon) = MaidenheadGrid.ToLatLonCenter(grid);
            var remoteSite = new GroundStation
            {
                DisplayName = string.IsNullOrWhiteSpace(RemoteOperatorLabel)
                    ? grid.ToUpperInvariant()
                    : RemoteOperatorLabel.Trim(),
                LatitudeDeg = lat,
                LongitudeDeg = lon,
                AltitudeMetersAsl = 50,
                GridSquare = grid.ToUpperInvariant()
            };

            var localSite = _settings.Current.GroundStation;
            var passes = await _tracking.GetMutualPassesAsync(
                localSite,
                remoteSite,
                FilterMinElevationDeg,
                utcStart,
                utcEnd,
                FilterMinPassDurationMinutes,
                FilterMinMutualDurationMinutes,
                token).ConfigureAwait(true);

            token.ThrowIfCancellationRequested();

            _lastLocalLabel = localSite.DisplayName;
            _lastRemoteLabel = remoteSite.DisplayName;
            _lastLocalSite = localSite;
            _lastRemoteSite = remoteSite;
            ResultsContextLine = _l.Get(
                "Mutual.ResultsContext",
                $"{localSite.DisplayName} ({localSite.GridSquare})",
                $"{remoteSite.DisplayName} ({remoteSite.GridSquare})");
            HasResultsContext = true;

            Passes.Clear();
            foreach (var pass in passes)
                Passes.Add(MutualPassRow.From(
                    pass,
                    _lastLocalLabel,
                    _lastRemoteLabel,
                    UseUtcTime,
                    _settings.Current.Use24HourClock));

            RebuildSatelliteFilters();
            RebuildFilteredPasses();

            var clockFormat = PassDisplayFormat.FromSettings(_settings.Current.Use24HourClock);
            if (passes.Count == 0)
            {
                StatusText = UseHoursAhead
                    ? _l.Get("Mutual.Status.NoPasses", FilterPredictionHours, localSite.GridSquare, remoteSite.GridSquare)
                    : _l.Get(
                        "Mutual.Status.NoPassesInRange",
                        FormatRangePoint(utcStart, clockFormat),
                        FormatRangePoint(utcEnd, clockFormat),
                        localSite.GridSquare,
                        remoteSite.GridSquare);
            }
            else
            {
                StatusText = UseHoursAhead
                    ? _l.Get("Pass.CountMutual", passes.Count, FilterPredictionHours)
                    : _l.Get(
                        "Pass.CountMutualInRange",
                        passes.Count,
                        FormatRangePoint(utcStart, clockFormat),
                        FormatRangePoint(utcEnd, clockFormat));
            }

            WizardStep = 3;
        }
        catch (OperationCanceledException)
        {
            StatusText = _l.Get("Mutual.Status.Cancelled");
        }
        catch (ArgumentException)
        {
            StatusText = _l.Get("Mutual.Status.InvalidGrid");
        }
        catch (Exception ex)
        {
            StatusText = _l.Get("Pass.FailedMutual", ex.Message);
        }
        finally
        {
            IsSearching = false;
        }
    }

    /// <summary>
    /// Resolves the search window. <paramref name="longRangeDays"/> is set when a custom range
    /// exceeds <see cref="LongRangeWarningDays"/> so the UI can warn without blocking.
    /// </summary>
    private bool TryGetSearchWindowUtc(
        out DateTime utcStart,
        out DateTime utcEnd,
        out string? errorKey,
        out int? longRangeDays)
    {
        errorKey = null;
        longRangeDays = null;

        if (UseHoursAhead)
        {
            utcStart = DateTime.UtcNow;
            utcEnd = utcStart.AddHours(FilterPredictionHours);
            return true;
        }

        utcStart = CombineDateAndTime(RangeStartDate, RangeStartHour, RangeStartMinute);
        utcEnd = CombineDateAndTime(RangeEndDate, RangeEndHour, RangeEndMinute);

        if (utcEnd <= utcStart)
        {
            errorKey = "Mutual.Status.InvalidRange";
            return false;
        }

        var spanDays = (utcEnd - utcStart).TotalDays;
        if (spanDays > LongRangeWarningDays)
            longRangeDays = (int)Math.Ceiling(spanDays);

        return true;
    }

    private DateTime CombineDateAndTime(DateTimeOffset date, int hour, int minute)
    {
        hour = Math.Clamp(hour, 0, 23);
        minute = Math.Clamp(minute, 0, 59);

        if (UseUtcTime)
        {
            var d = date.UtcDateTime.Date;
            return new DateTime(d.Year, d.Month, d.Day, hour, minute, 0, DateTimeKind.Utc);
        }

        var localDate = date.LocalDateTime.Date;
        var local = new DateTime(localDate.Year, localDate.Month, localDate.Day, hour, minute, 0, DateTimeKind.Local);
        return local.ToUniversalTime();
    }

    private string FormatRangePoint(DateTime utc, ClockDisplayFormat clockFormat) =>
        PassDisplayFormat.FormatLocal(utc, clockFormat, useUtc: UseUtcTime);

    public bool CanOpenVisualizer(MutualPassRow? row) =>
        row is not null && _lastLocalSite is not null && _lastRemoteSite is not null;

    public MutualPassVisualizerViewModel? CreateVisualizerViewModel(MutualPassRow row)
    {
        if (!CanOpenVisualizer(row))
            return null;

        var vm = App.Services.GetRequiredService<MutualPassVisualizerViewModel>();
        vm.Initialize(
            row.Source,
            _lastLocalSite!,
            _lastRemoteSite!,
            UseUtcTime,
            _settings.Current.Use24HourClock,
            FilterMinElevationDeg);
        return vm;
    }

    public bool CanCopyPass(MutualPassRow? row) =>
        row is not null && _lastLocalSite is not null && _lastRemoteSite is not null;

    public string? FormatCopyText(MutualPassRow? row)
    {
        if (!CanCopyPass(row))
            return null;

        return MutualPassCopyFormatter.Format(
            row!.Source,
            _lastLocalSite!,
            _lastRemoteSite!,
            BuildCopyLabels(),
            UseUtcTime,
            PassDisplayFormat.FromSettings(_settings.Current.Use24HourClock));
    }

    private MutualPassCopyFormatter.Labels BuildCopyLabels() => new()
    {
        Title = _l.Get("Mutual.Copy.Title"),
        Between = _l.Get("Mutual.Copy.Between"),
        TimesIn = _l.Get("Mutual.Copy.TimesIn"),
        MutualWindowHeader = _l.Get("Mutual.Copy.MutualWindow"),
        MutualWindowLine = _l.Get("Mutual.Copy.MutualWindowLine"),
        YourPassHeader = _l.Get("Mutual.Copy.YourPass"),
        RemotePassHeader = _l.Get("Mutual.Copy.RemotePass"),
        PassTimes = _l.Get("Mutual.Copy.PassTimes"),
        MaxElevation = _l.Get("Mutual.Copy.MaxElevation"),
        Azimuth = _l.Get("Mutual.Copy.Azimuth")
    };
}

public sealed class MutualPassRow
{
    public MutualPassInfo Source { get; init; } = null!;
    public string SatelliteName { get; init; } = "";
    public string MutualWindowLine { get; init; } = "";
    public string OverlapDuration { get; init; } = "";
    public string MaxElPair { get; init; } = "";
    public string LocalPassLine { get; init; } = "";
    public string RemotePassLine { get; init; } = "";
    public bool IsStrongOverlap => Source is { Duration.TotalMinutes: >= 6.0 };
    public bool IsMediumOverlap => Source is { Duration.TotalMinutes: >= 3.0 and < 6.0 };

    public static MutualPassRow From(
        MutualPassInfo pass,
        string localLabel,
        string remoteLabel,
        bool useUtc,
        bool use24HourClock)
    {
        var clockFormat = PassDisplayFormat.FromSettings(use24HourClock);
        return new()
        {
            Source = pass,
            SatelliteName = pass.SatelliteName,
            MutualWindowLine = PassDisplayFormat.FormatMutualWindowLine(
                pass.MutualStartUtc, pass.MutualEndUtc, useUtc: useUtc, clockFormat: clockFormat),
            OverlapDuration = PassDisplayFormat.FormatDurationMinutes(pass.Duration),
            MaxElPair = $"{pass.LocalPass.MaxElevationDeg:F1} / {pass.RemotePass.MaxElevationDeg:F1}",
            LocalPassLine = PassDisplayFormat.FormatPlannerAosLosLine(
                pass.LocalPass.AosUtc, pass.LocalPass.LosUtc, useUtc: useUtc, clockFormat: clockFormat),
            RemotePassLine = PassDisplayFormat.FormatPlannerAosLosLine(
                pass.RemotePass.AosUtc, pass.RemotePass.LosUtc, useUtc: useUtc, clockFormat: clockFormat)
        };
    }
}
