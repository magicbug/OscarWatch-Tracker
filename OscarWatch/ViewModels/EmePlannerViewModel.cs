using System.Globalization;
using System.Text;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OscarWatch.Core.Eme;
using OscarWatch.Core.Export;
using OscarWatch.Core.Models;
using OscarWatch.Core.Services;
using OscarWatch.Localization;

namespace OscarWatch.ViewModels;

public sealed partial class EmePlannerViewModel : ViewModelBase, IDisposable
{
    private readonly ISettingsService _settings;
    private readonly ILocalizationService _l;
    private readonly ISolarFluxService? _solarFlux;
    private readonly Func<DateTime> _utcNow;

    private CancellationTokenSource? _computeCts;
    private int _computeGeneration;
    private int _dayDetailsGeneration;
    private (StationPosition Home, double FrequencyMHz)? _elevationSamplesSource;
    private readonly Dictionary<string, EmePlannerPlan> _planCache = new(StringComparer.Ordinal);
    private DispatcherTimer? _countdownTimer;
    private bool _disposed;

    public EmePlannerViewModel(
        ISettingsService settings,
        ILocalizationService localization,
        ISolarFluxService? solarFlux = null,
        Func<DateTime>? utcNow = null)
    {
        _settings = settings;
        _l = localization;
        _solarFlux = solarFlux;
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
        LoadFromSettings();
        _countdownTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _countdownTimer.Tick += (_, _) => UpdateCountdowns();
        _countdownTimer.Start();
    }

    public IReadOnlyList<EmeBand> Bands => EmeBands.All;
    public IReadOnlyList<int> RangeOptions => EmePlannerCompute.AllowedRangeDays;

    [ObservableProperty] private string _homeLocatorText = "";
    [ObservableProperty] private string _dxLocatorText = "";
    [ObservableProperty] private string _dxLocatorError = "";
    [ObservableProperty] private EmeBand _selectedBand = EmeBands.Default;
    [ObservableProperty] private int _selectedRangeDays = 14;
    [ObservableProperty] private bool _isComputing;
    [ObservableProperty] private string _statusText = "";

    [ObservableProperty] private IReadOnlyList<EmePlannerDayOutlook> _dayOutlooks = [];
    [ObservableProperty] private IReadOnlyList<EmePlannerWindowRow> _rankedWindowRows = [];
    [ObservableProperty] private DateTime _selectedDayUtc;
    [ObservableProperty] private DateTime _cursorUtc;
    [ObservableProperty] private EmePlannerSkyViewData? _skyViewData;
    [ObservableProperty] private IReadOnlyList<EmePlannerElevationSample> _elevationSamples = [];
    [ObservableProperty] private IReadOnlyList<(DateTime StartUtc, DateTime EndUtc)> _selectedDayMutual = [];
    [ObservableProperty] private bool _hasDx;
    [ObservableProperty] private IReadOnlyList<EmePlannerFactRow> _factRows = [];
    [ObservableProperty] private string _chartTooltipText = "";
    [ObservableProperty] private IReadOnlyList<EmePlannerStationRow> _stationTableRows = [];
    [ObservableProperty] private DateTime _mapDisplayUtc;
    [ObservableProperty] private bool _showMoonOnMap = true;
    [ObservableProperty] private MapBasemapStyle _mapBasemapStyle;

    public IReadOnlyList<string> ExtraDxLocators { get; private set; } = [];

    public void InitializeFromMoonPanel(EmeBand band, string? dxLocator)
    {
        SelectedBand = band;
        if (!string.IsNullOrWhiteSpace(dxLocator))
            DxLocatorText = dxLocator;
        RefreshPlan();
    }

    partial void OnSelectedBandChanged(EmeBand value) => RefreshPlan();
    partial void OnSelectedRangeDaysChanged(int value) => RefreshPlan();
    partial void OnDxLocatorTextChanged(string value)
    {
        DxLocatorError = EmeDxStation.IsValidLocator(value) || string.IsNullOrWhiteSpace(value)
            ? ""
            : _l.Get("Moon.DxLocatorInvalid");
        RefreshPlan();
    }

    partial void OnSelectedDayUtcChanged(DateTime value) => UpdateSelectedDayDetails();

    [RelayCommand]
    private void SelectDay(DateTime day)
    {
        SelectedDayUtc = day.Date;
    }

    [RelayCommand]
    private void AddDxChip(string? locator)
    {
        if (!EmeDxStation.IsValidLocator(locator))
            return;
        var list = ExtraDxLocators.ToList();
        var upper = locator!.Trim().ToUpperInvariant();
        if (!list.Contains(upper, StringComparer.OrdinalIgnoreCase))
            list.Add(upper);
        ExtraDxLocators = list;
    }

    public void ToggleWindowAlert(EmePlannerWindowRow? row)
    {
        if (row is null)
            return;
        var wasSet = row.IsAlertScheduled;
        var display = row.IsMutual ? _l.Get("EmePlanner.Window.Mutual") : _l.Get("EmePlanner.Window.Home");
        _settings.Current.ScheduledPasses = ScheduledPassReminder.ToggleEmeWindow(
            _settings.Current.ScheduledPasses ?? [],
            row.StartUtc,
            row.EndUtc,
            display);
        _settings.RequestSave();
        ApplyAlertFlags();
        if (row.IsAlertScheduled)
            StatusText = _l.Get("EmePlanner.Alert.SetStatus", row.DateText);
        else if (wasSet)
            StatusText = _l.Get("EmePlanner.Alert.ClearedStatus", row.DateText);
    }

    public async Task ExportWindowIcsAsync(Window owner, EmePlannerWindowRow? row)
    {
        if (row?.Source is null)
            return;
        await ExportIcsAsync(owner, [row.Source], row.Label);
    }

    public async Task ExportAllWindowsIcsAsync(Window owner)
    {
        var windows = RankedWindowRows.Select(r => r.Source).Where(w => w is not null).Cast<EmePlannerRankedWindow>().ToList();
        if (windows.Count == 0)
        {
            StatusText = _l.Get("EmePlanner.Export.Empty");
            return;
        }

        await ExportIcsAsync(owner, windows, _l.Get("EmePlanner.Export.AllTitle"));
    }

    public void OnElevationSampleHovered(EmePlannerElevationSample sample)
    {
        CursorUtc = sample.Utc;
        MapDisplayUtc = sample.Utc;
        ChartTooltipText = BuildTooltip(sample);

        var gs = _settings.Current.GroundStation;
        var currentHome = new StationPosition(gs.LatitudeDeg, gs.LongitudeDeg, gs.AltitudeMetersAsl);
        var currentMhz = _settings.Current.Eme.FrequencyMHzFor(SelectedBand.Id);
        double? reusableSkyTempK = _elevationSamplesSource is { } src
            && src.Home == currentHome
            && src.FrequencyMHz == currentMhz
            ? sample.SkyTempK
            : null;

        UpdateFactsAt(sample.Utc, reusableSkyTempK);
        UpdateSkyViewCursor();
    }

    private void LoadFromSettings()
    {
        var gs = _settings.Current.GroundStation;
        HomeLocatorText = string.IsNullOrWhiteSpace(gs.GridSquare)
            ? gs.DisplayName
            : $"{gs.DisplayName} ({gs.GridSquare})";
        var eme = _settings.Current.Eme;
        DxLocatorText = eme.DxLocator;
        SelectedBand = EmeBands.Find(eme.SelectedBandId) ?? EmeBands.Default;
        SelectedDayUtc = _utcNow().Date;
        CursorUtc = _utcNow();
        MapDisplayUtc = CursorUtc;
        MapBasemapStyle = MapBasemapStyleLive.Current(_settings);
    }

    private void RefreshPlan()
    {
        var generation = Interlocked.Increment(ref _computeGeneration);
        _computeCts?.Cancel();
        _computeCts = new CancellationTokenSource();
        var token = _computeCts.Token;
        IsComputing = true;
        StatusText = _l.Get("EmePlanner.Status.Computing");

        var cacheKey = BuildCacheKey();
        if (_planCache.TryGetValue(cacheKey, out var cached))
        {
            ApplyPlan(cached);
            IsComputing = false;
            StatusText = _l.Get("EmePlanner.Status.Ready", cached.RankedWindows.Count);
            return;
        }

        var gs = _settings.Current.GroundStation;
        var eme = _settings.Current.Eme;
        var home = new StationPosition(gs.LatitudeDeg, gs.LongitudeDeg, gs.AltitudeMetersAsl);
        var dx = EmeDxStation.TryParse(DxLocatorText);
        HasDx = dx is not null;
        var homeRule = new MoonVisibilityRule(eme.ElevationLimitDeg, eme.MaximumElevationDeg, null);
        var dxRule = new MoonVisibilityRule(eme.ElevationLimitDeg, eme.MaximumElevationDeg, null);
        var mask = eme.UseHorizonMask ? gs.HorizonMask : null;
        var mhz = eme.FrequencyMHzFor(SelectedBand.Id);
        var beam = eme.BeamwidthFor(SelectedBand.Id);
        var flux = eme.EffectiveSolarFlux().FluxSfu;
        var start = _utcNow().Date;

        _ = Task.Run<object?>(() =>
        {
            try
            {
                var plan = EmePlannerCompute.Build(
                    home, dx, homeRule, dxRule, mask, SelectedRangeDays, mhz, beam,
                    eme.UseHorizonMask, flux, eme.IsCircular(SelectedBand.Id), start, token);
                if (!token.IsCancellationRequested)
                {
                    lock (_planCache)
                        _planCache[cacheKey] = plan;
                }

                return plan;
            }
            catch (OperationCanceledException)
            {
                return null;
            }
            catch (Exception ex)
            {
                return ex;
            }
        }, token).ContinueWith(t =>
        {
            if (generation != _computeGeneration)
                return;
            Dispatcher.UIThread.Post(() =>
            {
                IsComputing = false;
                if (t.Result is EmePlannerPlan plan)
                {
                    ApplyPlan(plan);
                    StatusText = _l.Get("EmePlanner.Status.Ready", plan.RankedWindows.Count);
                }
                else if (t.Result is Exception ex)
                    StatusText = _l.Get("EmePlanner.Status.Failed", ex.Message);
            });
        }, token);
    }

    private void ApplyPlan(EmePlannerPlan plan)
    {
        DayOutlooks = plan.Days;
        if (SelectedDayUtc < plan.RangeStartUtc || SelectedDayUtc >= plan.RangeEndUtc)
            SelectedDayUtc = plan.RangeStartUtc;

        RankedWindowRows = plan.RankedWindows.Select(w => EmePlannerWindowRow.From(w, _l, _utcNow())).ToList();
        ApplyAlertFlags();
        UpdateSelectedDayDetails();
    }

    private void UpdateSelectedDayDetails()
    {
        var dayGeneration = Interlocked.Increment(ref _dayDetailsGeneration);
        var gs = _settings.Current.GroundStation;
        var eme = _settings.Current.Eme;
        var home = new StationPosition(gs.LatitudeDeg, gs.LongitudeDeg, gs.AltitudeMetersAsl);
        var dx = EmeDxStation.TryParse(DxLocatorText);
        var day = SelectedDayUtc.Date;
        var dayOutlook = DayOutlooks.FirstOrDefault(d => d.DateUtc.Date == day);
        SelectedDayMutual = dayOutlook?.MutualWindows ?? [];
        var homeRule = new MoonVisibilityRule(eme.ElevationLimitDeg, eme.MaximumElevationDeg, null);
        var dxRule = homeRule;
        var mask = eme.UseHorizonMask ? gs.HorizonMask : null;
        var mhz = eme.FrequencyMHzFor(SelectedBand.Id);
        var flux = eme.EffectiveSolarFlux().FluxSfu;
        var cursorUtc = CursorUtc;
        var mutual = SelectedDayMutual;
        var circular = eme.IsCircular(SelectedBand.Id);
        var useHorizonMask = eme.UseHorizonMask;

        _ = Task.Run(() =>
        {
            var sky = dayOutlook is not null
                ? EmePlannerCompute.BuildSkyViewFromOutlook(home, dx, dayOutlook, cursorUtc)
                : EmePlannerCompute.BuildSkyView(home, dx, homeRule, dxRule, mask, useHorizonMask, day, cursorUtc, mutual);
            var elev = EmePlannerCompute.BuildElevationSeries(
                home, dx, mhz, flux, circular, day, mutual);
            return (sky, elev);
        }).ContinueWith(t =>
        {
            if (_disposed || dayGeneration != Volatile.Read(ref _dayDetailsGeneration) || !t.IsCompletedSuccessfully || t.Result == default)
                return;
            Dispatcher.UIThread.Post(() =>
            {
                if (_disposed || dayGeneration != Volatile.Read(ref _dayDetailsGeneration))
                    return;
                var completedSky = t.Result.sky;
                if (CursorUtc != cursorUtc)
                    completedSky = EmePlannerCompute.UpdateSkyViewCursor(completedSky, home, dx, CursorUtc);
                SkyViewData = completedSky;
                _elevationSamplesSource = (home, mhz);
                ElevationSamples = t.Result.elev;
                BuildStationTable(dayOutlook);
                UpdateFactsAt(CursorUtc);
            });
        });
    }

    private void UpdateSkyViewCursor()
    {
        var gs = _settings.Current.GroundStation;
        var home = new StationPosition(gs.LatitudeDeg, gs.LongitudeDeg, gs.AltitudeMetersAsl);
        var dx = EmeDxStation.TryParse(DxLocatorText);

        if (SkyViewData is { } existing)
        {
            SkyViewData = EmePlannerCompute.UpdateSkyViewCursor(existing, home, dx, CursorUtc);
            return;
        }

        var dayOutlook = DayOutlooks.FirstOrDefault(d => d.DateUtc.Date == SelectedDayUtc.Date);
        if (dayOutlook is not null)
        {
            SkyViewData = EmePlannerCompute.BuildSkyViewFromOutlook(home, dx, dayOutlook, CursorUtc);
            return;
        }

        var eme = _settings.Current.Eme;
        var homeRule = new MoonVisibilityRule(eme.ElevationLimitDeg, eme.MaximumElevationDeg, null);
        SkyViewData = EmePlannerCompute.BuildSkyView(
            home, dx, homeRule, homeRule, gs.HorizonMask, eme.UseHorizonMask,
            SelectedDayUtc, CursorUtc, SelectedDayMutual);
    }

    private void BuildStationTable(EmePlannerDayOutlook? day)
    {
        var rows = new List<EmePlannerStationRow>();
        if (day is null || day.HomeWindows.Count == 0)
        {
            StationTableRows = rows;
            return;
        }

        var home = day.HomeWindows[0];
        rows.Add(EmePlannerStationRow.ForHome(_l.Get("EmePlanner.Station.Home"), home));
        if (day.DxWindows.Count > 0)
            rows.Add(EmePlannerStationRow.ForHome(_l.Get("EmePlanner.Station.Dx"), day.DxWindows[0]));
        StationTableRows = rows;
    }

    private void UpdateFactsAt(DateTime utc, double? precomputedSkyTempK = null)
    {
        var gs = _settings.Current.GroundStation;
        var eme = _settings.Current.Eme;
        var home = new StationPosition(gs.LatitudeDeg, gs.LongitudeDeg, gs.AltitudeMetersAsl);
        var mhz = eme.FrequencyMHzFor(SelectedBand.Id);
        var sample = MoonEphemeris.At(utc, home.LatitudeDeg, home.LongitudeDeg, home.HeightMetres);
        if (sample is null)
        {
            FactRows = [];
            return;
        }

        var phase = MoonSkyContext.PhaseAt(utc);
        var skyTempK = precomputedSkyTempK ?? GalacticSkyNoise.At(utc, home, mhz)?.SkyTemperatureK;
        var extra = EmeLinkMath.ExtraPathLossDb(sample.DistanceKm);
        var delay = EmeLinkMath.EchoDelaySeconds(sample.DistanceKm);
        double? echo = EmeLinkMath.IsValidFrequency(mhz)
            ? EmeLinkMath.OwnEchoShiftHz(mhz * 1e6, sample.RangeRateKmPerS)
            : null;
        double? lib = null;
        if (EmeLinkMath.IsValidFrequency(mhz) && MoonLibration.AngularRateRadPerS(utc, home) is { } omega)
            lib = EmeLinkMath.LibrationSpreadHz(mhz * 1e6, omega);

        var dayScore = DayOutlooks.FirstOrDefault(d => d.DateUtc.Date == utc.Date)?.QualityScore;
        var culture = CultureInfo.CurrentCulture;
        FactRows =
        [
            new(_l.Get("EmePlanner.Facts.Phase"), phase?.ToString() ?? "-"),
            new(_l.Get("EmePlanner.Facts.Distance"), string.Format(culture, "{0:N0} km", sample.DistanceKm)),
            new(_l.Get("EmePlanner.Facts.Declination"), string.Format(culture, "{0:F1}°", sample.DeclinationDeg)),
            new(_l.Get("EmePlanner.Facts.Degradation"), string.Format(culture, "{0:F2} dB", extra)),
            new(_l.Get("EmePlanner.Facts.EchoDelay"), string.Format(culture, "{0:F3} s", delay)),
            new(_l.Get("EmePlanner.Facts.SkyNoise"), skyTempK is not { } temp ? "-" : string.Format(culture, "{0:F0} K", temp)),
            new(_l.Get("EmePlanner.Facts.Libration"), lib is null ? "-" : string.Format(culture, "{0:F0} Hz", lib)),
            new(_l.Get("EmePlanner.Facts.OwnEcho"), echo is null ? "-" : string.Format(culture, "{0:+#,##0;-#,##0;0} Hz", echo)),
            new(_l.Get("EmePlanner.Facts.Quality"), dayScore?.ToString(culture) ?? "-")
        ];
    }

    private string BuildTooltip(EmePlannerElevationSample sample)
    {
        var sb = new StringBuilder();
        sb.Append(sample.Utc.ToString("u", CultureInfo.InvariantCulture));
        if (sample.HomeElDeg is { } h)
            sb.Append(CultureInfo.InvariantCulture, $"  {_l.Get("EmePlanner.Station.Home")} {h:F1}°");
        if (sample.DxElDeg is { } d)
            sb.Append(CultureInfo.InvariantCulture, $"  {_l.Get("EmePlanner.Station.Dx")} {d:F1}°");
        if (sample.DegradationDb is { } deg)
            sb.Append(CultureInfo.InvariantCulture, $"  {deg:F1} dB");
        if (sample.SkyTempK is { } t)
            sb.Append(CultureInfo.InvariantCulture, $"  {t:F0} K");
        if (sample.SpatialPolOffsetDeg is { } p)
            sb.Append(CultureInfo.InvariantCulture, $"  {_l.Get("EmePlanner.Tooltip.Polarisation")} {p:F0}°");
        if (sample.MutualDopplerHz is { } dop)
            sb.Append(CultureInfo.InvariantCulture, $"  Doppler {dop:+0;-0;0} Hz");
        return sb.ToString();
    }

    private void ApplyAlertFlags()
    {
        var scheduled = _settings.Current.ScheduledPasses ?? [];
        foreach (var row in RankedWindowRows)
        {
            row.IsAlertScheduled = ScheduledPassReminder.IsScheduled(
                scheduled, MoonWindows.MoonId, row.StartUtc);
            row.AlertLabel = row.IsAlertScheduled
                ? _l.Get("EmePlanner.AlertSet")
                : _l.Get("EmePlanner.AlertMe");
            row.AlertToolTip = row.IsAlertScheduled
                ? _l.Get("EmePlanner.Alert.RemoveTooltip")
                : _l.Get("EmePlanner.Alert.AddTooltip");
        }
    }

    private void UpdateCountdowns()
    {
        var now = _utcNow();
        MapBasemapStyle = MapBasemapStyleLive.Current(_settings);
        foreach (var row in RankedWindowRows)
            row.CountdownText = EmePlannerWindowRow.FormatLead(now, row.StartUtc);
    }

    private async Task ExportIcsAsync(Window owner, IReadOnlyList<EmePlannerRankedWindow> windows, string title)
    {
        var storage = TopLevel.GetTopLevel(owner)?.StorageProvider;
        if (storage is null)
            return;

        var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = title,
            SuggestedFileName = "oscarwatch-eme.ics",
            DefaultExtension = "ics",
            FileTypeChoices =
            [
                new FilePickerFileType(_l.Get("Planner.Export.FileType")) { Patterns = ["*.ics"] }
            ]
        });
        if (file is null)
            return;

        var ics = windows.Count == 1
            ? IcsEmeExporter.BuildSingleEvent(windows[0], _settings.Current.GroundStation, DxLocatorText)
            : IcsEmeExporter.BuildCalendar(windows, _settings.Current.GroundStation, DxLocatorText);

        await using var stream = await file.OpenWriteAsync();
        await using var writer = new StreamWriter(stream);
        await writer.WriteAsync(ics);
        StatusText = _l.Get("EmePlanner.Export.Saved");
    }

    private string BuildCacheKey()
    {
        var gs = _settings.Current.GroundStation;
        var eme = _settings.Current.Eme;
        return string.Join('|',
            gs.LatitudeDeg.ToString("F4", CultureInfo.InvariantCulture),
            gs.LongitudeDeg.ToString("F4", CultureInfo.InvariantCulture),
            eme.ElevationLimitDeg.ToString("F1", CultureInfo.InvariantCulture),
            eme.MaximumElevationDeg.ToString("F1", CultureInfo.InvariantCulture),
            eme.UseHorizonMask,
            DxLocatorText.Trim().ToUpperInvariant(),
            SelectedBand.Id,
            SelectedRangeDays,
            _utcNow().Date.Ticks);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _computeCts?.Cancel();
        _computeCts?.Dispose();
        _computeCts = null;
        _countdownTimer?.Stop();
    }
}

public sealed partial class EmePlannerWindowRow : ObservableObject
{
    public EmePlannerRankedWindow? Source { get; private init; }

    [ObservableProperty] private string _dateText = "";
    [ObservableProperty] private string _timeRangeText = "";
    [ObservableProperty] private string _durationText = "";
    [ObservableProperty] private string _degradationText = "";
    [ObservableProperty] private string _polText = "";
    [ObservableProperty] private string _maxElText = "";
    [ObservableProperty] private string _scoreText = "";
    [ObservableProperty] private string _countdownText = "";
    [ObservableProperty] private bool _isMutual;
    [ObservableProperty] private bool _isAlertScheduled;
    [ObservableProperty] private string _alertLabel = "";
    [ObservableProperty] private string _alertToolTip = "";
    public DateTime StartUtc { get; private init; }
    public DateTime EndUtc { get; private init; }
    public string Label { get; private init; } = "";

    public static EmePlannerWindowRow From(EmePlannerRankedWindow w, ILocalizationService l, DateTime now)
    {
        var label = w.IsMutual ? l.Get("EmePlanner.Window.Mutual") : l.Get("EmePlanner.Window.Home");
        return new EmePlannerWindowRow
        {
            Source = w,
            Label = label,
            IsMutual = w.IsMutual,
            StartUtc = w.StartUtc,
            EndUtc = w.EndUtc,
            DateText = w.StartUtc.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            TimeRangeText = $"{w.StartUtc:HH:mm}–{w.EndUtc:HH:mm} UTC",
            DurationText = (w.EndUtc - w.StartUtc).ToString(@"hh\:mm", CultureInfo.InvariantCulture),
            DegradationText = string.Format(CultureInfo.CurrentCulture, "{0:F1} dB", w.DegradationDb),
            PolText = w.SpatialPolOffsetDeg is { } p ? $"{p:F0}°" : "-",
            MaxElText = string.Format(CultureInfo.CurrentCulture, "{0:F1}°", w.HomeMaxElDeg),
            ScoreText = w.QualityScore.ToString(CultureInfo.CurrentCulture),
            AlertLabel = l.Get("EmePlanner.AlertMe"),
            AlertToolTip = l.Get("EmePlanner.Alert.AddTooltip"),
            CountdownText = FormatLead(now, w.StartUtc)
        };
    }

    internal static string FormatLead(DateTime now, DateTime startUtc)
    {
        if (startUtc <= now)
            return "";

        var delta = startUtc - now;
        if (delta.TotalDays >= 1)
            return FormattableString.Invariant($"{(int)delta.TotalDays}d {delta.Hours}h");
        if (delta.TotalHours >= 1)
            return FormattableString.Invariant($"{(int)delta.TotalHours}h {delta.Minutes:00}m");
        return FormattableString.Invariant($"{delta.Minutes}m {delta.Seconds:00}s");
    }
}

public sealed record EmePlannerFactRow(string Label, string Value);

public sealed record EmePlannerStationRow(string Station, string Rise, string MaxEl, string Set)
{
    public static EmePlannerStationRow ForHome(string name, PassInfo pass) => new(
        name,
        pass.AosUtc.ToString("HH:mm", CultureInfo.InvariantCulture),
        $"{pass.MaxElevationDeg:F1}°",
        pass.LosUtc.ToString("HH:mm", CultureInfo.InvariantCulture));
}