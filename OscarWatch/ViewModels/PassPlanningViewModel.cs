using System.Collections.ObjectModel;
using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using OscarWatch.Core.Export;
using OscarWatch.Core.Geo;
using OscarWatch.Core.Display;
using OscarWatch.Core.Models;
using OscarWatch.Core.Services;
using OscarWatch.Localization;
using OscarWatch.Services;
using OscarWatch.Views;

namespace OscarWatch.ViewModels;

public partial class PassPlanningViewModel : ViewModelBase
{
    private readonly ISettingsService _settings;
    private readonly ISettingsProfileService? _profiles;
    private readonly ITleService _tleService;
    private readonly TrackingOrchestrator _tracking;
    private readonly IHamsAtRovesService _hamsAtRoves;
    private readonly ILocalizationService _l;
    private bool _isSynchronizing;

    public IReadOnlyList<string> TimeDisplayLabels { get; }

    public ObservableCollection<PlannerStationOption> Stations { get; } = [];
    public ObservableCollection<PassPlanningPassRow> Passes { get; } = [];
    public ObservableCollection<PassPlanningPassRow> DisplayedPasses { get; } = [];
    public ObservableCollection<SatelliteFilterOption> SatelliteFilters { get; } = [];
    public ObservableCollection<HorizonMaskPoint> HorizonMaskPoints { get; } = [];

    [ObservableProperty]
    private SatelliteFilterOption? _selectedSatelliteFilter;

    [ObservableProperty]
    private PlannerStationOption? _selectedPlannerStation;

    [ObservableProperty]
    private StationProfile? _selectedStation;

    [ObservableProperty]
    private string _stationDisplayName = "";

    [ObservableProperty]
    private double _stationLatitudeDeg;

    [ObservableProperty]
    private double _stationLongitudeDeg;

    [ObservableProperty]
    private double _stationAltitudeMeters;

    [ObservableProperty]
    private string _stationGridSquare = "";

    [ObservableProperty]
    private double _filterMinElevationDeg = 5;

    [ObservableProperty]
    private int _filterMinDurationMinutes = 2;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsWindow12h))]
    [NotifyPropertyChangedFor(nameof(IsWindow24h))]
    [NotifyPropertyChangedFor(nameof(IsWindow48h))]
    [NotifyPropertyChangedFor(nameof(IsWindow168h))]
    private int _filterPredictionHours = 48;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsQuickFilterAll))]
    [NotifyPropertyChangedFor(nameof(IsQuickFilterHighEl))]
    [NotifyPropertyChangedFor(nameof(IsQuickFilterScheduled))]
    private string _quickFilterMode = "all";

    public bool IsWindow12h => FilterPredictionHours == 12;
    public bool IsWindow24h => FilterPredictionHours == 24;
    public bool IsWindow48h => FilterPredictionHours == 48;
    public bool IsWindow168h => FilterPredictionHours == 168;

    public bool IsQuickFilterAll => QuickFilterMode == "all";
    public bool IsQuickFilterHighEl => QuickFilterMode == "high";
    public bool IsQuickFilterScheduled => QuickFilterMode == "scheduled";

    public string DisplayedPassCountText => $"{DisplayedPasses.Count} passes";
    public string HighElevationCountText => $"{DisplayedPasses.Count(p => p.Source.MaxElevationDeg >= 40.0)}";
    public string ScheduledCountText => $"{Passes.Count(p => p.IsScheduled)}";

    [ObservableProperty]
    private string _statusText = "";

    [ObservableProperty]
    private bool _canDeleteStation;

    [ObservableProperty]
    private bool _useUtcTime;

    public bool HasHamsAtApiKey =>
        !string.IsNullOrWhiteSpace(_settings.Current.HamsAt.ApiKey);

    public string? ProfileIdToActivate { get; private set; }

    public PassPlanningViewModel(
        ISettingsService settings,
        ITleService tleService,
        TrackingOrchestrator tracking,
        IHamsAtRovesService hamsAtRoves,
        ILocalizationService localization,
        ISettingsProfileService? profiles = null)
    {
        _settings = settings;
        _profiles = profiles;
        _tleService = tleService;
        _tracking = tracking;
        _hamsAtRoves = hamsAtRoves;
        _l = localization;
        TimeDisplayLabels =
        [
            _l.Get("Pass.Time.Local"),
            _l.Get("Pass.Time.Utc")
        ];
    }

    public void Initialize()
    {
        ProfileIdToActivate = null;
        ReloadStations();

        FilterMinElevationDeg = _settings.Current.PassPlannerMinElevationDeg ?? _settings.Current.MinimumElevationDeg;
        FilterMinDurationMinutes = _settings.Current.PassFilterMinDurationMinutes;
        FilterPredictionHours = _settings.Current.PassPlannerPredictionHours;
        UseUtcTime = _settings.Current.PassPlannerUseUtcTime;
    }

    private void ReloadStations(string? preferredId = null)
    {
        Stations.Clear();
        if (_profiles is not null)
        {
            _profiles.EnsureInitialized();
            foreach (var entry in _profiles.Profiles)
            {
                var snapshot = _profiles.GetProfileSettings(entry.Id);
                Stations.Add(new PlannerStationOption(
                    entry.Id,
                    entry.Name,
                    StationProfile.FromGroundStation(snapshot.GroundStation, entry.Id)));
            }

            SelectedPlannerStation = Stations.FirstOrDefault(s => s.Id == (preferredId ?? _profiles.ActiveProfileId))
                ?? Stations.FirstOrDefault();
        }
        else
        {
            _settings.EnsureSavedStations();
            foreach (var station in _settings.Current.SavedStations)
                Stations.Add(new PlannerStationOption(station.Id, station.DisplayName, station));

            SelectedPlannerStation = Stations.FirstOrDefault(s => s.Id == (preferredId ?? _settings.Current.ActiveStationId))
                ?? Stations.FirstOrDefault();
        }

        UpdateCanDeleteStation();
    }

    partial void OnSelectedPlannerStationChanged(PlannerStationOption? value)
    {
        SelectedStation = value?.Station;
    }

    partial void OnSelectedStationChanged(StationProfile? value)
    {
        if (value is null)
            return;

        _isSynchronizing = true;
        try
        {
            StationDisplayName = value.DisplayName;
            StationLatitudeDeg = value.LatitudeDeg;
            StationLongitudeDeg = value.LongitudeDeg;
            StationAltitudeMeters = value.AltitudeMetersAsl;
            StationGridSquare = value.GridSquare;
            HorizonMaskPoints.Clear();
            foreach (var p in (value.HorizonMask ?? new HorizonMask()).Points)
                HorizonMaskPoints.Add(new HorizonMaskPoint(p.AzimuthDeg, p.ElevationDeg));
        }
        finally
        {
            _isSynchronizing = false;
        }
    }

    private void ApplyEditableFieldsToSelectedStation()
    {
        if (SelectedStation is null)
            return;

        SelectedStation.DisplayName = StationDisplayName;
        SelectedStation.LatitudeDeg = StationLatitudeDeg;
        SelectedStation.LongitudeDeg = StationLongitudeDeg;
        SelectedStation.AltitudeMetersAsl = StationAltitudeMeters;
        SelectedStation.GridSquare = StationGridSquare.Trim();
        var mask = new HorizonMask();
        foreach (var p in HorizonMaskPoints)
            mask.Points.Add(new HorizonMaskPoint(p.AzimuthDeg, p.ElevationDeg));
        mask.Normalize();
        SelectedStation.HorizonMask = mask;
    }

    partial void OnStationLatitudeDegChanged(double value)
    {
        if (_isSynchronizing)
            return;

        _isSynchronizing = true;
        try
        {
            var grid = MaidenheadGrid.FromLatLon(StationLatitudeDeg, StationLongitudeDeg);
            if (!string.Equals(StationGridSquare, grid, StringComparison.Ordinal))
                StationGridSquare = grid;
        }
        finally
        {
            _isSynchronizing = false;
        }

        SyncStationFromEditableFields();
    }

    partial void OnStationLongitudeDegChanged(double value)
    {
        if (_isSynchronizing)
            return;

        _isSynchronizing = true;
        try
        {
            var grid = MaidenheadGrid.FromLatLon(StationLatitudeDeg, StationLongitudeDeg);
            if (!string.Equals(StationGridSquare, grid, StringComparison.Ordinal))
                StationGridSquare = grid;
        }
        finally
        {
            _isSynchronizing = false;
        }
    }

    partial void OnStationDisplayNameChanged(string value) => SyncStationFromEditableFields();
    partial void OnStationAltitudeMetersChanged(double value) => SyncStationFromEditableFields();

    partial void OnStationGridSquareChanged(string value)
    {
        if (_isSynchronizing || string.IsNullOrWhiteSpace(value) || value.Length < 4)
            return;

        _isSynchronizing = true;
        try
        {
            var (lat, lon) = MaidenheadGrid.ToLatLonCenter(value.Trim());
            if (!StationLatitudeDeg.Equals(lat))
                StationLatitudeDeg = lat;
            if (!StationLongitudeDeg.Equals(lon))
                StationLongitudeDeg = lon;
        }
        catch
        {
            // invalid grid
        }
        finally
        {
            _isSynchronizing = false;
        }

        SyncStationFromEditableFields();
    }

    private void SyncStationFromEditableFields()
    {
        if (_isSynchronizing)
            return;

        ApplyEditableFieldsToSelectedStation();
    }

    public async Task AddStationAsync(Window owner)
    {
        if (_profiles is not null)
        {
            await PersistStationsAsync();
            var created = await new NewSettingsProfileWindow(
                    _profiles,
                    _l,
                    SelectedPlannerStation?.Id ?? _profiles.ActiveProfileId,
                    clonePreferred: true)
                .ShowDialog<NewSettingsProfileResult?>(owner);
            if (created is null)
                return;

            ReloadStations(created.ProfileId);
            return;
        }

        var home = SelectedStation;
        var profile = new StationProfile
        {
            DisplayName = _l.Get("Planner.PortableName", Stations.Count + 1),
            Callsign = home?.Callsign ?? "",
            LatitudeDeg = home?.LatitudeDeg ?? 51.5,
            LongitudeDeg = home?.LongitudeDeg ?? -0.1,
            AltitudeMetersAsl = home?.AltitudeMetersAsl ?? 50,
            GridSquare = home?.GridSquare ?? "IO91wm"
        };
        _settings.Current.SavedStations.Add(profile);
        Stations.Add(new PlannerStationOption(profile.Id, profile.DisplayName, profile));
        SelectedPlannerStation = Stations[^1];
        UpdateCanDeleteStation();
    }

    public async Task DeleteStationAsync(Window owner)
    {
        if (SelectedPlannerStation is null || Stations.Count <= 1)
            return;

        if (_profiles is not null)
        {
            var id = SelectedPlannerStation.Id;
            var name = SelectedPlannerStation.Name;
            try
            {
                if (id == _profiles.ActiveProfileId)
                {
                    await SimpleConfirmDialog.ShowAsync(
                        owner,
                        _l.Get("Profiles.Delete.Title"),
                        _l.Get("Profiles.Error.DeleteActive"));
                    return;
                }

                if (!await SimpleConfirmDialog.ShowAsync(
                        owner,
                        _l.Get("Profiles.Delete.Title"),
                        _l.Get("Profiles.Delete.Message", name)))
                    return;

                _profiles.Delete(id);
                ReloadStations();
            }
            catch (SettingsProfileException ex)
            {
                await SimpleConfirmDialog.ShowAsync(
                    owner,
                    _l.Get("Profiles.Delete.Title"),
                    SettingsProfileUi.LocalizeError(ex, _l));
            }

            return;
        }

        var removed = SelectedPlannerStation;
        _settings.Current.SavedStations.Remove(removed.Station);
        Stations.Remove(removed);

        if (_settings.Current.ActiveStationId == removed.Id)
            _settings.Current.ActiveStationId = Stations[0].Id;

        SelectedPlannerStation = Stations[0];
        UpdateCanDeleteStation();
    }

    private void UpdateCanDeleteStation() => CanDeleteStation = Stations.Count > 1;

    partial void OnUseUtcTimeChanged(bool value)
    {
        OnPropertyChanged(nameof(TimeDisplayIndex));
        _settings.Current.PassPlannerUseUtcTime = value;
        RefreshPassDisplayTimes();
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

    private void RefreshPassDisplayTimes()
    {
        if (Passes.Count == 0)
            return;

        var rows = Passes.ToList();
        Passes.Clear();
        var scheduled = _settings.Current.ScheduledPasses ?? [];
        foreach (var row in rows)
        {
            var updated = PassPlanningPassRow.From(row.Source, UseUtcTime, _settings.Current.Use24HourClock);
            updated.IsScheduled = ScheduledPassReminder.IsScheduled(
                scheduled,
                row.Source.NoradId,
                row.Source.AosUtc);
            Passes.Add(updated);
        }

        RebuildDisplayedPasses();
    }

    partial void OnSelectedSatelliteFilterChanged(SatelliteFilterOption? value) =>
        RebuildDisplayedPasses();

    private void RebuildSatelliteFilters()
    {
        var previousNorad = SelectedSatelliteFilter?.NoradId;
        SatelliteFilters.Clear();
        SatelliteFilters.Add(SatelliteFilterOption.All(_l));

        foreach (var group in Passes
                     .Select(p => p.Source)
                     .GroupBy(p => p.NoradId)
                     .OrderBy(g => g.First().SatelliteName, StringComparer.OrdinalIgnoreCase))
        {
            var first = group.First();
            SatelliteFilters.Add(new SatelliteFilterOption(first.SatelliteName, first.NoradId));
        }

        SelectedSatelliteFilter = previousNorad is null
            ? SatelliteFilters.FirstOrDefault()
            : SatelliteFilters.FirstOrDefault(f => f.NoradId == previousNorad)
              ?? SatelliteFilters.FirstOrDefault();
    }

    [RelayCommand]
    private void SetQuickFilter(string? mode)
    {
        QuickFilterMode = mode is "high" or "scheduled" ? mode : "all";
        RebuildDisplayedPasses();
    }

    [RelayCommand]
    private async Task SetPredictionHoursAsync(string? hoursText)
    {
        if (int.TryParse(hoursText, out var hours) && hours is >= 6 and <= 168)
        {
            FilterPredictionHours = hours;
            await RefreshPassesAsync();
        }
    }

    private void RebuildDisplayedPasses()
    {
        DisplayedPasses.Clear();
        var noradId = SelectedSatelliteFilter?.NoradId;
        foreach (var row in Passes)
        {
            if (noradId is not null && row.Source.NoradId != noradId)
                continue;
            if (QuickFilterMode == "high" && row.Source.MaxElevationDeg < 30.0)
                continue;
            if (QuickFilterMode == "scheduled" && !row.IsScheduled)
                continue;

            DisplayedPasses.Add(row);
        }

        OnPropertyChanged(nameof(CanOpenPassRadarGallery));
        OnPropertyChanged(nameof(DisplayedPassCountText));
        OnPropertyChanged(nameof(HighElevationCountText));
        OnPropertyChanged(nameof(ScheduledCountText));
    }

    public bool CanOpenPassRadarGallery =>
        SelectedSatelliteFilter?.NoradId is not null && DisplayedPasses.Count > 0;

    public async Task<PassRadarGalleryViewModel?> CreatePassRadarGalleryViewModelAsync()
    {
        if (!CanOpenPassRadarGallery)
            return null;

        ApplyEditableFieldsToSelectedStation();
        var site = SelectedStation?.ToGroundStation() ?? _settings.Current.GroundStation;
        var passes = DisplayedPasses.Select(p => p.Source).ToList();
        var satelliteName = passes[0].SatelliteName;

        var vm = App.Services.GetRequiredService<PassRadarGalleryViewModel>();
        await vm.InitializeAsync(
            satelliteName,
            site,
            passes,
            UseUtcTime,
            _settings.Current.Use24HourClock,
            FilterMinElevationDeg,
            FilterPredictionHours);
        return vm;
    }

    [RelayCommand]
    private async Task RefreshPassesAsync()
    {
        ApplyEditableFieldsToSelectedStation();
        StatusText = _l.Get("Pass.Computing");

        try
        {
            await _tleService.EnsureLoadedAsync();
            var site = SelectedStation?.ToGroundStation() ?? _settings.Current.GroundStation;
            var now = DateTime.UtcNow;
            var rematchHours = ScheduledPassHorizon.Hours(_settings.Current, now, FilterPredictionHours);
            var fetchHours = Math.Max(FilterPredictionHours, rematchHours);
            // Predict once for the wider horizon with zero duration filter, then filter in memory
            // for the planner table so we avoid running SGP4 twice across all enabled satellites.
            var allPasses = await _tracking.GetPassesAsync(
                site,
                FilterMinElevationDeg,
                fetchHours,
                minimumDurationMinutes: 0);

            var plannerEnd = now.AddHours(FilterPredictionHours);
            var minDuration = TimeSpan.FromMinutes(Math.Max(0, FilterMinDurationMinutes));

            Passes.Clear();
            var scheduled = _settings.Current.ScheduledPasses ?? [];
            foreach (var pass in allPasses)
            {
                if (!IsPassWithinPlannerHorizon(pass, plannerEnd, minDuration))
                    continue;

                var row = PassPlanningPassRow.From(pass, UseUtcTime, _settings.Current.Use24HourClock);
                row.IsScheduled = ScheduledPassReminder.IsScheduled(scheduled, pass.NoradId, pass.AosUtc);
                Passes.Add(row);
            }

            RematchScheduledPasses(allPasses, now.AddHours(rematchHours));
            ApplyScheduledFlags();
            RebuildSatelliteFilters();
            RebuildDisplayedPasses();

            StatusText = _l.Get("Pass.CountPasses", Passes.Count, FilterPredictionHours);
        }
        catch (Exception ex)
        {
            StatusText = _l.Get("Pass.Failed", ex.Message);
        }
    }

    /// <summary>
    /// Matches <see cref="BruteForcePassPredictor"/> closed-pass horizon semantics: a pass belongs
    /// in the planner window only when it finishes (<see cref="PassInfo.LosUtc"/>) within
    /// <paramref name="plannerEnd"/> and meets <paramref name="minDuration"/>.
    /// </summary>
    internal static bool IsPassWithinPlannerHorizon(PassInfo pass, DateTime plannerEnd, TimeSpan minDuration) =>
        pass.LosUtc <= plannerEnd && pass.Duration >= minDuration;

    public async Task<bool> ExportSatelliteIcsAsync(Window owner, PassPlanningPassRow row)
    {
        var passInfos = Passes
            .Where(p => p.Source.NoradId == row.Source.NoradId)
            .Select(p => p.Source)
            .ToList();

        if (passInfos.Count == 0)
        {
            StatusText = _l.Get("Planner.Export.RefreshFirst");
            return false;
        }

        var storage = TopLevel.GetTopLevel(owner)?.StorageProvider;
        if (storage is null)
            return false;

        var safeName = SanitizeFileName(row.SatelliteName, _l);
        var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = _l.Get("Planner.Export.Title", row.SatelliteName),
            SuggestedFileName = $"oscarwatch-{safeName}.ics",
            DefaultExtension = "ics",
            FileTypeChoices =
            [
                new FilePickerFileType(_l.Get("Planner.Export.FileType")) { Patterns = ["*.ics"] }
            ]
        });

        if (file is null)
            return false;

        ApplyEditableFieldsToSelectedStation();
        var site = SelectedStation?.ToGroundStation() ?? _settings.Current.GroundStation;
        var ics = IcsPassExporter.BuildCalendar(
            passInfos,
            site,
            _l.Get("Planner.Export.CalendarTitle", row.SatelliteName, site.DisplayName));

        await using var stream = await file.OpenWriteAsync();
        await using var writer = new StreamWriter(stream);
        await writer.WriteAsync(ics);

        StatusText = _l.Get("Planner.Export.Done", passInfos.Count, row.SatelliteName);
        return true;
    }

    public bool OpenGoogleCalendar(PassPlanningPassRow row)
    {
        ApplyEditableFieldsToSelectedStation();
        var site = SelectedStation?.ToGroundStation() ?? _settings.Current.GroundStation;
        var url = GoogleCalendarEventUrl.Build(row.Source, site);

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = url,
                UseShellExecute = true
            });
            StatusText = _l.Get("Planner.Export.GoogleCalendarOpened", row.SatelliteName);
            return true;
        }
        catch (Exception ex)
        {
            StatusText = _l.Get("Planner.Export.GoogleCalendarFailed", ex.Message);
            return false;
        }
    }

    private static string SanitizeFileName(string name, ILocalizationService l)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var chars = name.Select(c => invalid.Contains(c) ? '_' : c).ToArray();
        var sanitized = new string(chars).Trim();
        return string.IsNullOrEmpty(sanitized) ? l.Get("Planner.Export.SatelliteFile") : sanitized;
    }

    [RelayCommand]
    private async Task CopySatelliteDetailsAsync(PassPlanningPassRow row)
    {
        var pass = row.Source;
        var details = string.Join(
            Environment.NewLine,
            $"Satellite: {row.SatelliteName}",
            $"NORAD ID: {pass.NoradId}",
            $"AOS: {row.AosLocal}",
            $"LOS: {row.LosLocal}",
            $"TCA: {row.TcaLocal}",
            $"Max Elevation: {row.MaxEl}",
            $"Duration: {row.Duration}",
            $"Azimuth: {row.AzimuthSummary}");

        var clipboard = TopLevel.GetTopLevel(App.MainWindow)?.Clipboard;
        if (clipboard is not null)
            await clipboard.SetTextAsync(details);
    }

    [RelayCommand]
    private void OpenPassVisualizer(PassPlanningPassRow row)
    {
        if (App.MainWindow is null)
            return;

        ApplyEditableFieldsToSelectedStation();
        var site = SelectedStation?.ToGroundStation() ?? _settings.Current.GroundStation;

        var vm = App.Services.GetRequiredService<PassVisualizerViewModel>();
        vm.Initialize(
            row.Source,
            site,
            UseUtcTime,
            _settings.Current.Use24HourClock,
            FilterMinElevationDeg);

        new PassVisualizerWindow
        {
            DataContext = vm
        }.Show(App.MainWindow);
    }

    [RelayCommand]
    private async Task OpenPassRadarGalleryForSatelliteAsync(PassPlanningPassRow row)
    {
        if (App.MainWindow is null)
            return;

        ApplyEditableFieldsToSelectedStation();
        var site = SelectedStation?.ToGroundStation() ?? _settings.Current.GroundStation;
        
        // Get all passes for this satellite
        var passes = Passes
            .Where(p => p.Source.NoradId == row.Source.NoradId)
            .Select(p => p.Source)
            .ToList();

        if (passes.Count == 0)
            return;

        var vm = App.Services.GetRequiredService<PassRadarGalleryViewModel>();
        await vm.InitializeAsync(
            row.SatelliteName,
            site,
            passes,
            UseUtcTime,
            _settings.Current.Use24HourClock,
            FilterMinElevationDeg,
            FilterPredictionHours);

        new PassRadarGalleryWindow
        {
            DataContext = vm
        }.Show(App.MainWindow);
    }

    public async Task SaveFiltersAndStationsAsync()
    {
        await PersistStationsAsync();
        await SavePlannerFiltersAsync();
    }

    public async Task ApplyAsActiveStationAsync()
    {
        if (SelectedPlannerStation is null)
            return;

        await PersistStationsAsync();
        if (_profiles is not null)
        {
            if (SelectedPlannerStation.Id != _profiles.ActiveProfileId)
                ProfileIdToActivate = SelectedPlannerStation.Id;
        }
        else
        {
            _settings.Current.ActiveStationId = SelectedPlannerStation.Id;
            _settings.ApplyActiveStation();
        }

        await SavePlannerFiltersAsync();
    }

    private async Task PersistStationsAsync()
    {
        ApplyEditableFieldsToSelectedStation();
        if (_profiles is null)
            return;

        foreach (var option in Stations)
            _profiles.UpdateProfileStation(option.Id, option.Station.ToGroundStation());
    }

    private async Task SavePlannerFiltersAsync()
    {
        _settings.Current.PassPlannerMinElevationDeg = FilterMinElevationDeg;
        _settings.Current.PassFilterMinDurationMinutes = FilterMinDurationMinutes;
        _settings.Current.PassPlannerPredictionHours = FilterPredictionHours;
        _settings.Current.PassPlannerUseUtcTime = UseUtcTime;
        await _settings.SaveAsync();
    }

    [RelayCommand]
    private async Task PostHamsAtActivationAsync(PassPlanningPassRow? row)
    {
        if (row is null || App.MainWindow is null)
            return;

        ApplyEditableFieldsToSelectedStation();
        var observer = SelectedStation?.ToGroundStation() ?? _settings.Current.GroundStation;
        var timeRange = _l.Get("Pass.TimeRange", row.AosLocal, row.LosLocal);
        var details = _l.Get(
            "Pass.Details",
            FormatPlannerPassDuration(row.Source.Duration),
            $"{row.Source.MaxElevationDeg:F0}°");

        var posted = await HamsAtActivationCoordinator.PostAsync(
            App.MainWindow,
            row.Source,
            observer,
            _settings.Current.GroundStation.Callsign,
            _settings.Current.HamsAt,
            _hamsAtRoves,
            _l,
            timeRange,
            details,
            frequencies: null,
            status => StatusText = status,
            satelliteDatabase: App.Services.GetRequiredService<ISatelliteDatabaseService>(),
            frequencySelections: _settings.Current.FrequencySelections,
            cwKeepSidebandDownlink: _settings.Current.Rig?.CwKeepSidebandDownlink == true).ConfigureAwait(true);

        if (posted)
            EnsurePassScheduled(row);
    }

    private void EnsurePassScheduled(PassPlanningPassRow row)
    {
        var current = _settings.Current.ScheduledPasses ?? [];
        if (ScheduledPassReminder.IsScheduled(current, row.Source.NoradId, row.Source.AosUtc))
        {
            ApplyScheduledFlags();
            return;
        }

        _settings.Current.ScheduledPasses = ScheduledPassReminder.EnsureScheduled(
            current,
            row.Source.NoradId,
            row.Source.AosUtc);
        _settings.RequestSave();
        ApplyScheduledFlags();
    }

    private string FormatPlannerPassDuration(TimeSpan duration)
    {
        var minutes = duration.TotalSeconds < 30
            ? 0
            : (int)Math.Round(duration.TotalMinutes, MidpointRounding.AwayFromZero);
        return minutes == 1
            ? _l.Get("Pass.DurationOneMinute")
            : _l.Get("Pass.DurationMinutes", minutes);
    }

    [RelayCommand]
    private void TogglePassScheduled(PassPlanningPassRow? row)
    {
        if (row is null)
            return;

        _settings.Current.ScheduledPasses = ScheduledPassReminder.Toggle(
            _settings.Current.ScheduledPasses ?? [],
            row.Source.NoradId,
            row.Source.AosUtc);
        _settings.RequestSave();
        ApplyScheduledFlags();
    }

    private void ApplyScheduledFlags()
    {
        var scheduled = _settings.Current.ScheduledPasses ?? [];
        foreach (var row in Passes)
            row.IsScheduled = ScheduledPassReminder.IsScheduled(scheduled, row.Source.NoradId, row.Source.AosUtc);
        foreach (var row in DisplayedPasses)
            row.IsScheduled = ScheduledPassReminder.IsScheduled(scheduled, row.Source.NoradId, row.Source.AosUtc);

        if (QuickFilterMode == "scheduled")
            RebuildDisplayedPasses();
        else
            OnPropertyChanged(nameof(ScheduledCountText));
    }

    private void RematchScheduledPasses(IReadOnlyList<PassInfo> upcoming, DateTime coveredUntilUtc)
    {
        var rematched = ScheduledPassReminder.RematchAndPrune(
            _settings.Current.ScheduledPasses ?? [],
            upcoming,
            DateTime.UtcNow,
            coveredUntilUtc);
        _settings.Current.ScheduledPasses = rematched;
        _settings.RequestSave();
    }
}

public sealed class PlannerStationOption
{
    public PlannerStationOption(string id, string name, StationProfile station)
    {
        Id = id;
        Name = name;
        Station = station;
    }

    public string Id { get; }
    public string Name { get; }
    public StationProfile Station { get; }
}

public partial class PassPlanningPassRow : ObservableObject
{
    public PassInfo Source { get; init; } = null!;
    public string SatelliteName { get; init; } = "";
    public string AosLocal { get; init; } = "";
    public string LosLocal { get; init; } = "";
    public string TcaLocal { get; init; } = "";
    public string MaxEl { get; init; } = "";
    public string Duration { get; init; } = "";
    public bool IsHighElevation => Source is { MaxElevationDeg: >= 40.0 };
    public bool IsMediumElevation => Source is { MaxElevationDeg: >= 20.0 and < 40.0 };
    public string AzimuthSummary { get; init; } = "";
    public string AosLosLine { get; init; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ScheduleLabel))]
    [NotifyPropertyChangedFor(nameof(ScheduleToolTip))]
    private bool _isScheduled;

    public string ScheduleLabel => IsScheduled
        ? LocalizationService.Instance.Get("Pass.Schedule.RemoveShort")
        : LocalizationService.Instance.Get("Pass.Schedule.AddShort");

    public string ScheduleToolTip => IsScheduled
        ? LocalizationService.Instance.Get("Pass.Schedule.RemoveTooltip")
        : LocalizationService.Instance.Get("Pass.Schedule.AddTooltip");

    public static PassPlanningPassRow From(PassInfo p, bool useUtc, bool use24HourClock)
    {
        var clockFormat = PassDisplayFormat.FromSettings(use24HourClock);
        var aosLosLine = PassDisplayFormat.FormatPlannerAosLosLine(p.AosUtc, p.LosUtc, useUtc: useUtc, clockFormat: clockFormat);
        var (aos, los) = PassDisplayFormat.FormatLocalTimes(p.AosUtc, p.LosUtc, useUtc: useUtc, clockFormat: clockFormat);
        var tca = PassDisplayFormat.FormatPlannerTca(p.MaxElevationUtc, p.AosUtc, useUtc: useUtc, clockFormat: clockFormat);
        var az = $"{p.AosAzimuthDeg:F0}°→{p.LosAzimuthDeg:F0}°";

        return new()
        {
            Source = p,
            SatelliteName = p.SatelliteName,
            AosLocal = aos,
            LosLocal = los,
            TcaLocal = tca,
            MaxEl = $"{p.MaxElevationDeg:F1}°",
            Duration = p.Duration.ToString(@"mm\:ss"),
            AzimuthSummary = az,
            AosLosLine = aosLosLine
        };
    }
}

public sealed class SatelliteFilterOption
{
    public string DisplayName { get; }
    public string? NoradId { get; }

    public SatelliteFilterOption(string displayName, string? noradId)
    {
        DisplayName = displayName;
        NoradId = noradId;
    }

    public static SatelliteFilterOption All(ILocalizationService l) =>
        new(l.Get("Planner.SatelliteFilter.All"), noradId: null);

    public override string ToString() => DisplayName;
}
