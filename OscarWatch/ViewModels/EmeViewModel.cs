using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OscarWatch.Core.Display;
using OscarWatch.Core.Eme;
using OscarWatch.Core.Models;
using OscarWatch.Core.Services;
using OscarWatch.Localization;
using Serilog;

namespace OscarWatch.ViewModels;

/// <summary>
/// The Moon (EME) window. Once a second it reads the map time, builds an <see cref="EmeFrame"/> for the
/// station, and updates the readable text. The timer exists only while the window is open, so nothing runs
/// when it is closed or minimised. The window is read-only: it never touches a radio or a rotator.
/// </summary>
public sealed partial class EmeViewModel : ViewModelBase, IDisposable
{
    private static readonly ILogger Log = Serilog.Log.ForContext<EmeViewModel>();

    /// <summary>How long a worked-out rise or set is reused, so the search is not repeated every second.</summary>
    private static readonly TimeSpan NextEventLifetime = TimeSpan.FromMinutes(5);

    private readonly ISettingsService _settings;
    private readonly ILiveTrackingService _tracking;
    private readonly ILocalizationService _l;
    private readonly Func<DateTime> _utcNow;

    private readonly object _nextEventLock = new();
    private MoonNextEvent? _nextEvent;
    private MoonNextEvent? _dxNextEvent;
    private bool _hasNextEventCache;
    private DateTime _nextEventComputedFor = DateTime.MinValue;
    private string _nextEventKey = "";
    private string _inFlightNextEventKey = "";
    private DateTime _inFlightNextEventComputedFor = DateTime.MinValue;
    private int _nextEventRequestId;
    private CancellationTokenSource? _nextEventCts;
    private Task _pendingNextEventTask = Task.CompletedTask;
    private EmeFrame? _summaryFrame;
    private DispatcherTimer? _timer;
    private bool _disposed;
    private bool _loading;

    /// <summary>Test seam for substituting or synchronizing background next-event searches.</summary>
    internal Func<MoonVisibilityRule, StationPosition, DateTime, CancellationToken, MoonNextEvent?> NextEventFinder { get; set; } =
        MoonNextEvent.Find;

    /// <summary>Test seam for marshaling background completions without depending on process-wide Avalonia state.</summary>
    internal Action<Action>? PostToUiOverride { get; set; }

    /// <summary>Awaits the most recently scheduled background next-event search (for deterministic tests).</summary>
    internal Task WaitForNextEventAsync()
    {
        lock (_nextEventLock)
            return _pendingNextEventTask;
    }

    public EmeViewModel(
        ISettingsService settings,
        ILiveTrackingService tracking,
        ILocalizationService localization,
        Func<DateTime>? utcNow = null)
    {
        _settings = settings;
        _tracking = tracking;
        _l = localization;
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
        _accessibleName = EmeTextBuilder.AccessibleName(_l);
        _emptyMessage = "";
        LoadFromSettings();
    }

    /// <summary>The bands offered in the band list.</summary>
    public IReadOnlyList<EmeBand> Bands => EmeBands.All;

    [ObservableProperty] private EmeBand _selectedBand = EmeBands.Default;

    /// <summary>The frequency as the operator typed it, in megahertz.</summary>
    [ObservableProperty] private string _frequencyText = "";

    /// <summary>Says why the frequency is not used. Empty while it is valid.</summary>
    [ObservableProperty] private string _frequencyError = "";

    [ObservableProperty] private string _beamwidthText = "";
    [ObservableProperty] private bool _isCircular;
    [ObservableProperty] private bool _largeDigits;

    /// <summary>Point the rotator at the Moon and tune the radio for its Doppler, at real time.</summary>
    [ObservableProperty] private bool _trackMoon;

    /// <summary>The other station's Maidenhead locator as typed. Empty for your own echo.</summary>
    [ObservableProperty] private string _dxLocatorText = "";

    /// <summary>Says why the locator is not used. Empty while it is valid or empty.</summary>
    [ObservableProperty] private string _dxLocatorError = "";

    /// <summary>The radio mode Track Moon sets: USB or CW.</summary>
    [ObservableProperty] private string _selectedRadioMode = EmeSettings.RadioModes[0];

    /// <summary>The radio modes offered.</summary>
    public IReadOnlyList<string> RadioModes => EmeSettings.RadioModes;

    /// <summary>What to show. Null when the Moon's position cannot be worked out.</summary>
    [ObservableProperty] private EmeFrame? _frame;
    [ObservableProperty] private bool _hasFrame;
    [ObservableProperty] private IReadOnlyList<EarthViewStatusSection> _statusSections = [];
    [ObservableProperty] private string _emptyMessage;
    [ObservableProperty] private string _accessibleName;
    [ObservableProperty] private string _accessibleSummary = "";

    /// <summary>"Up (at or above 0.0°)" or "Below the limit of 0.0°". Empty while there is nothing to show.</summary>
    [ObservableProperty] private string _statusText = "";

    /// <summary>The short word for the large display: "Up" or "Down".</summary>
    [ObservableProperty] private string _shortStatus = "";

    /// <summary>Azimuth for the large display, to one decimal place.</summary>
    [ObservableProperty] private string _largeAzimuth = "";

    /// <summary>Elevation for the large display, to one decimal place.</summary>
    [ObservableProperty] private string _largeElevation = "";

    /// <summary>The window as plain text, for the copy button.</summary>
    [ObservableProperty] private string _plainText = "";

    public bool IsUp => Frame?.IsUp == true;

    /// <summary>Starts the clock. Call when the window opens.</summary>
    public void Start()
    {
        if (_disposed)
            return;
        Refresh();
        _timer ??= CreateTimer();
        _timer.Start();
    }

    [RelayCommand]
    private void OpenHelp() => OscarWatch.Help.HelpLauncher.TryOpenHelp("eme");

    /// <summary>Stops the clock. Call when the window is closed or minimised.</summary>
    public void Stop() => _timer?.Stop();

    private DispatcherTimer CreateTimer()
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += (_, _) => Refresh();
        return timer;
    }

    private void LoadFromSettings()
    {
        _loading = true;
        try
        {
            var eme = _settings.Current.Eme;
            SelectedBand = EmeBands.Find(eme.SelectedBandId) ?? EmeBands.Default;
            LoadBandFields(eme);
            LargeDigits = eme.LargeDigits;
            TrackMoon = eme.TrackMoon;
            DxLocatorText = eme.DxLocator;
            DxLocatorError = "";
            SelectedRadioMode = eme.RadioMode;
        }
        finally
        {
            _loading = false;
        }
    }

    private void LoadBandFields(EmeSettings eme)
    {
        FrequencyText = eme.FrequencyMHzFor(SelectedBand.Id).ToString("0.######", CultureInfo.CurrentCulture);
        FrequencyError = "";
        BeamwidthText = eme.BeamwidthFor(SelectedBand.Id) is { } b ? b.ToString("0.##", CultureInfo.CurrentCulture) : "";
        IsCircular = eme.IsCircular(SelectedBand.Id);
    }

    partial void OnSelectedBandChanged(EmeBand value)
    {
        if (_loading)
            return;
        var eme = _settings.Current.Eme;
        eme.SelectedBandId = value.Id;
        _loading = true;
        try { LoadBandFields(eme); }
        finally { _loading = false; }
        _settings.RequestSave();
        Refresh();
    }

    partial void OnFrequencyTextChanged(string value)
    {
        if (_loading)
            return;
        if (TryParse(value, out var mhz) && EmeLinkMath.IsValidFrequency(mhz))
        {
            FrequencyError = "";
            _settings.Current.Eme.FrequencyMHzByBand[SelectedBand.Id] = mhz;
            _settings.RequestSave();
        }
        else
        {
            // Not a usable frequency: the saved value stays as it was, but the window shows no Doppler or loss.
            FrequencyError = _l.Get(EmeTextBuilder.KeyFrequencyInvalid);
        }
        Refresh();
    }

    partial void OnBeamwidthTextChanged(string value)
    {
        if (_loading)
            return;
        var eme = _settings.Current.Eme;
        if (string.IsNullOrWhiteSpace(value))
            eme.BeamwidthDegByBand.Remove(SelectedBand.Id);
        else if (TryParse(value, out var degrees) && degrees > 0 && degrees <= 180)
            eme.BeamwidthDegByBand[SelectedBand.Id] = degrees;
        else
            return;
        _settings.RequestSave();
        Refresh();
    }

    partial void OnIsCircularChanged(bool value)
    {
        if (_loading)
            return;
        _settings.Current.Eme.CircularByBand[SelectedBand.Id] = value;
        _settings.RequestSave();
    }

    partial void OnLargeDigitsChanged(bool value)
    {
        if (_loading)
            return;
        _settings.Current.Eme.LargeDigits = value;
        _settings.RequestSave();
    }

    partial void OnTrackMoonChanged(bool value)
    {
        if (_loading)
            return;
        _settings.Current.Eme.TrackMoon = value;
        _settings.RequestSave();
        Refresh();
    }

    partial void OnSelectedRadioModeChanged(string value)
    {
        if (_loading || !EmeSettings.RadioModes.Contains(value))
            return;
        _settings.Current.Eme.RadioMode = value;
        _settings.RequestSave();
    }

    partial void OnDxLocatorTextChanged(string value)
    {
        if (_loading)
            return;
        var text = value?.Trim() ?? "";
        if (text.Length == 0)
        {
            DxLocatorError = "";
            _settings.Current.Eme.DxLocator = "";
        }
        else if (EmeDxStation.IsValidLocator(text))
        {
            DxLocatorError = "";
            _settings.Current.Eme.DxLocator = text.ToUpperInvariant();
        }
        else
        {
            // Not a locator: the saved one stays as it was, but the window shows no other-station figures.
            DxLocatorError = _l.Get(EmeTextBuilder.KeyDxLocatorInvalid);
            return;
        }
        _settings.RequestSave();
        Refresh();
    }

    private static bool TryParse(string text, out double value) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out value)
        || double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);

    /// <summary>Reads the latest state and updates every property. Public to the tests through InternalsVisibleTo.</summary>
    internal void Refresh()
    {
        if (_disposed)
            return;
        try
        {
            var settings = _settings.Current;
            var site = settings.GroundStation;
            var station = new StationPosition(site.LatitudeDeg, site.LongitudeDeg, site.AltitudeMetersAsl);

            // The time the map shows, so scrubbing the map time previews the Moon. Falls back to the clock
            // before the first snapshot has been published.
            var snapshotUtc = _tracking.SnapshotUtc;
            var displayUtc = snapshotUtc > DateTime.MinValue ? snapshotUtc : _utcNow() + _tracking.MapTimeOffset;

            var dx = DxLocatorError.Length == 0 ? EmeDxStation.TryParse(settings.Eme.DxLocator) : null;
            var (next, dxNext, nextPending, startSearchKey) = PrepareNextEventFor(settings, station, displayUtc, dx);
            var frame = EmeFrameBuilder.Build(
                displayUtc,
                station,
                settings.Eme,
                site.HorizonMask,
                next,
                frequencyIsUsable: FrequencyError.Length == 0,
                isNextEventPending: nextPending,
                dx: dx,
                dxNext: dxNext);
            if (frame is null)
            {
                ShowNothing();
                return;
            }
            // Publish the live frame before launching any background search so a fast completion
            // can never race ahead and be overwritten by this pending publish.
            Publish(frame);
            if (startSearchKey is not null)
            {
                var mask = settings.Eme.UseHorizonMask ? site.HorizonMask : null;
                lock (_nextEventLock)
                {
                    if (!_disposed)
                        StartNextEventSearchLocked(startSearchKey, station, settings.Eme, mask, displayUtc, dx);
                }
            }
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Moon window refresh failed");
        }
    }

    private (MoonNextEvent? Next, MoonNextEvent? DxNext, bool Pending, string? StartSearchKey) PrepareNextEventFor(
        AppSettings settings, StationPosition station, DateTime displayUtc, EmeDxStation? dx)
    {
        if (!double.IsFinite(station.LatitudeDeg)
            || !double.IsFinite(station.LongitudeDeg)
            || !double.IsFinite(station.HeightMetres))
        {
            lock (_nextEventLock)
            {
                _nextEventCts?.Cancel();
                _hasNextEventCache = false;
                _nextEvent = null;
                _dxNextEvent = null;
            }
            return (null, null, false, null);
        }

        var eme = settings.Eme;
        var mask = eme.UseHorizonMask ? settings.GroundStation.HorizonMask : null;
        var key = BuildNextEventKey(station, eme, mask, dx);

        lock (_nextEventLock)
        {
            if (_hasNextEventCache
                && IsNextEventWindowValid(key, displayUtc, _nextEventKey, _nextEventComputedFor, _nextEvent, _dxNextEvent))
                return (_nextEvent, _dxNextEvent, false, null);

            // Cache is stale: clear it immediately so old station/mask/time events are not shown.
            _hasNextEventCache = false;
            _nextEvent = null;
            _dxNextEvent = null;

            // Keep an already running search when it still covers the current key and time window.
            if (!_pendingNextEventTask.IsCompleted
                && string.Equals(_inFlightNextEventKey, key, StringComparison.Ordinal)
                && displayUtc >= _inFlightNextEventComputedFor
                && displayUtc - _inFlightNextEventComputedFor <= NextEventLifetime)
            {
                return (null, null, true, null);
            }

            return (null, null, true, key);
        }
    }

    private void StartNextEventSearchLocked(
        string key,
        StationPosition station,
        EmeSettings eme,
        HorizonMask? mask,
        DateTime displayUtc,
        EmeDxStation? dx)
    {
        _nextEventCts?.Cancel();
        _nextEventCts?.Dispose();
        var cts = new CancellationTokenSource();
        _nextEventCts = cts;

        var requestId = ++_nextEventRequestId;
        _inFlightNextEventKey = key;
        _inFlightNextEventComputedFor = displayUtc;

        // Snapshot mutable settings/mask objects before handing off to the background thread.
        HorizonMask? maskSnapshot = null;
        if (mask is { HasPoints: true })
        {
            var copiedPoints = new List<HorizonMaskPoint>(mask.Points.Count);
            foreach (var p in mask.Points)
                copiedPoints.Add(new HorizonMaskPoint(p.AzimuthDeg, p.ElevationDeg));
            maskSnapshot = new HorizonMask { Points = copiedPoints };
        }

        var rule = new MoonVisibilityRule(eme.ElevationLimitDeg, eme.MaximumElevationDeg, maskSnapshot);

        // The other station's horizon mask is not known, so only the elevation limits apply there.
        var dxRule = new MoonVisibilityRule(eme.ElevationLimitDeg, eme.MaximumElevationDeg, null);
        var finder = NextEventFinder;
        var ct = cts.Token;

        _pendingNextEventTask = Task.Run(() =>
        {
            MoonNextEvent? found;
            MoonNextEvent? dxFound = null;
            try
            {
                found = finder(rule, station, displayUtc, ct);
                if (dx is not null)
                    dxFound = finder(dxRule, dx.Position, displayUtc, ct);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Moon rise/set search failed");
                return;
            }

            if (ct.IsCancellationRequested)
                return;

            PostToUi(() => ApplyNextEventResult(requestId, key, displayUtc, found, dxFound));
        }, ct);
    }

    private void ApplyNextEventResult(
        int requestId, string requestKey, DateTime requestUtc, MoonNextEvent? result, MoonNextEvent? dxResult)
    {
        if (_disposed)
            return;

        var settings = _settings.Current;
        var site = settings.GroundStation;
        var station = new StationPosition(site.LatitudeDeg, site.LongitudeDeg, site.AltitudeMetersAsl);
        var snapshotUtc = _tracking.SnapshotUtc;
        var currentUtc = snapshotUtc > DateTime.MinValue ? snapshotUtc : _utcNow() + _tracking.MapTimeOffset;
        var currentMask = settings.Eme.UseHorizonMask ? site.HorizonMask : null;
        var dx = DxLocatorError.Length == 0 ? EmeDxStation.TryParse(settings.Eme.DxLocator) : null;
        var currentKey = BuildNextEventKey(station, settings.Eme, currentMask, dx);

        lock (_nextEventLock)
        {
            if (_disposed || requestId != _nextEventRequestId)
                return;

            if (!IsNextEventWindowValid(currentKey, currentUtc, requestKey, requestUtc, result, dxResult))
                return;

            _nextEvent = result;
            _dxNextEvent = dxResult;
            _nextEventComputedFor = requestUtc;
            _nextEventKey = requestKey;
            _hasNextEventCache = true;
        }

        var frame = EmeFrameBuilder.Build(
            currentUtc, station, settings.Eme, site.HorizonMask, result, frequencyIsUsable: FrequencyError.Length == 0,
            dx: dx, dxNext: dxResult);
        if (frame is not null)
            Publish(frame);
    }

    private static bool IsNextEventWindowValid(
        string currentKey,
        DateTime currentUtc,
        string cachedKey,
        DateTime computedForUtc,
        MoonNextEvent? cachedEvent,
        MoonNextEvent? cachedDxEvent = null) =>
        string.Equals(currentKey, cachedKey, StringComparison.Ordinal)
        && currentUtc >= computedForUtc
        && currentUtc - computedForUtc <= NextEventLifetime
        && (cachedEvent is null || cachedEvent.TimeUtc > currentUtc)
        && (cachedDxEvent is null || cachedDxEvent.TimeUtc > currentUtc);

    internal static string BuildNextEventKey(
        StationPosition station, EmeSettings eme, HorizonMask? mask, EmeDxStation? dx = null)
    {
        var sb = new StringBuilder(128);
        sb.Append(CultureInfo.InvariantCulture,
            $"{station.LatitudeDeg:R}|{station.LongitudeDeg:R}|{station.HeightMetres:R}|{eme.ElevationLimitDeg:R}|{eme.MaximumElevationDeg:R}|{eme.UseHorizonMask}");
        if (dx is not null)
            sb.Append(CultureInfo.InvariantCulture, $"|dx:{dx.Locator}");
        if (eme.UseHorizonMask && mask is { HasPoints: true })
        {
            sb.Append('|').Append(mask.Points.Count);
            foreach (var p in mask.Points)
            {
                sb.Append(CultureInfo.InvariantCulture, $"|{p.AzimuthDeg:R},{p.ElevationDeg:R}");
            }
        }
        return sb.ToString();
    }

    private void PostToUi(Action action)
    {
        if (PostToUiOverride is { } post)
            post(action);
        else if (Application.Current is not null)
            Dispatcher.UIThread.Post(action);
        else
            action();
    }

    private void Publish(EmeFrame frame)
    {
        Frame = frame;
        HasFrame = true;
        EmptyMessage = "";
        StatusSections = EmeTextBuilder.Sections(_l, frame, FormatTime, TrackMoon);
        StatusText = EmeTextBuilder.StatusText(_l, frame);
        ShortStatus = _l.Get(frame.IsUp ? EmeTextBuilder.KeyShortUp : EmeTextBuilder.KeyShortDown);
        LargeAzimuth = frame.Sample.AzimuthDeg.ToString("0.0", CultureInfo.CurrentCulture);
        LargeElevation = frame.Sample.ElevationDeg.ToString("0.0", CultureInfo.CurrentCulture);
        PlainText = EmeTextBuilder.PlainText(_l, frame, FormatTime, TrackMoon);
        OnPropertyChanged(nameof(IsUp));
        if (frame.IsMaterialChange(_summaryFrame))
        {
            _summaryFrame = frame;
            AccessibleSummary = EmeTextBuilder.AccessibleSummary(_l, frame);
        }
    }

    private void ShowNothing()
    {
        Frame = null;
        HasFrame = false;
        _summaryFrame = null;
        StatusSections = [];
        StatusText = "";
        ShortStatus = "";
        LargeAzimuth = "";
        LargeElevation = "";
        PlainText = "";
        EmptyMessage = _l.Get(EmeTextBuilder.KeyEmptyNoPosition);
        AccessibleSummary = EmptyMessage;
        OnPropertyChanged(nameof(IsUp));
    }

    /// <summary>A date and time in the application's choice of UTC or local time and 12 or 24 hour clock.</summary>
    internal string FormatTime(DateTime utc)
    {
        var settings = _settings.Current;
        var clock = PassDisplayFormat.FromSettings(settings.Use24HourClock);
        var shown = settings.DisplayTimesInUtc ? utc : utc.ToLocalTime();
        var text = shown.ToString("yyyy-MM-dd ", CultureInfo.InvariantCulture)
            + shown.ToString(PassDisplayFormat.GetTimePattern(clock, includeSeconds: false), CultureInfo.CurrentCulture);
        return settings.DisplayTimesInUtc ? _l.Get(EmeTextBuilder.KeyValueTimeUtc, text) : text;
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _timer?.Stop();
        _timer = null;
        lock (_nextEventLock)
        {
            _nextEventCts?.Cancel();
            _nextEventCts?.Dispose();
            _nextEventCts = null;
        }
    }
}
