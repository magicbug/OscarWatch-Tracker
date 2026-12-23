using System.Globalization;
using System.Linq;
using System.Text;
using Avalonia;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OscarWatch.Core.Display;
using OscarWatch.Core.Eme;
using OscarWatch.Core.Models;
using OscarWatch.Core.Radio;
using OscarWatch.Core.Services;
using OscarWatch.Localization;
using Serilog;

namespace OscarWatch.ViewModels;

/// <summary>
/// Moon mode view model hosted inside the frequency panel. Once a second while Moon mode is active it reads the
/// map time, builds an <see cref="EmeFrame"/> for the station, and updates the per-tab readouts and graphics.
/// It never touches a radio or rotator directly; hardware follows <see cref="EmeSettings.TrackMoon"/> in real time.
/// </summary>
public sealed partial class MoonPanelViewModel : ViewModelBase, IDisposable
{
    private static readonly ILogger Log = Serilog.Log.ForContext<MoonPanelViewModel>();

    /// <summary>How long worked-out rise/set and 48-hour plan windows are reused.</summary>
    private static readonly TimeSpan NextEventLifetime = TimeSpan.FromMinutes(5);
    private const int PlanWindowHours = 48;
    private static readonly Func<MoonVisibilityRule, StationPosition, DateTime, CancellationToken, MoonNextEvent?> DefaultNextEventFinder =
        MoonNextEvent.Find;

    private readonly ISettingsService _settings;
    private readonly ILiveTrackingService? _tracking;
    private readonly ILocalizationService _l;
    private readonly ISolarFluxService? _solarFlux;
    private readonly Func<DateTime> _utcNow;

    private readonly object _nextEventLock = new();
    private MoonNextEvent? _nextEvent;
    private MoonNextEvent? _dxNextEvent;
    private IReadOnlyList<PassInfo> _cachedHomeWindows = [];
    private IReadOnlyList<PassInfo> _cachedDxWindows = [];
    private IReadOnlyList<(DateTime StartUtc, DateTime EndUtc)> _cachedSharedWindows = [];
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
    private double _rigPassbandDownlinkAdjustKHz;
    private double _rigPassbandUplinkAdjustKHz;

    /// <summary>Raised when band, frequency, radio mode, DX locator, or offset changes so CAT tuning updates immediately.</summary>
    public event EventHandler? TuningChanged;

    /// <summary>Raised when the one-line collapsed summary text changes.</summary>
    public event EventHandler? CollapsedSummaryChanged;

    /// <summary>Raised when the operator opens the multi-day EME planner window.</summary>
    public event EventHandler? OpenPlannerRequested;

    /// <summary>Test seam for substituting or synchronizing background next-event searches.</summary>
    internal Func<MoonVisibilityRule, StationPosition, DateTime, CancellationToken, MoonNextEvent?> NextEventFinder { get; set; } =
        DefaultNextEventFinder;

    /// <summary>Test seam for marshaling background completions without depending on process-wide Avalonia state.</summary>
    internal Action<Action>? PostToUiOverride { get; set; }

    /// <summary>Awaits the most recently scheduled background next-event search (for deterministic tests).</summary>
    internal Task WaitForNextEventAsync()
    {
        lock (_nextEventLock)
            return _pendingNextEventTask;
    }

    public MoonPanelViewModel(
        ISettingsService settings,
        ILiveTrackingService? tracking,
        ILocalizationService localization,
        ISolarFluxService? solarFlux = null,
        Func<DateTime>? utcNow = null)
    {
        _settings = settings;
        _tracking = tracking;
        _l = localization;
        _solarFlux = solarFlux;
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
        _accessibleName = EmeTextBuilder.AccessibleName(_l);
        _emptyMessage = "";
        if (_solarFlux is not null)
            _solarFlux.Updated += OnSolarFluxUpdated;
        LoadFromSettings();
    }

    private void OnSolarFluxUpdated(object? sender, EventArgs e) =>
        PostToUi(Refresh);

    /// <summary>The bands offered in the band list.</summary>
    public IReadOnlyList<EmeBand> Bands => EmeBands.All;

    [ObservableProperty] private EmeBand _selectedBand = EmeBands.Default;
    [ObservableProperty] private string _frequencyText = "";
    [ObservableProperty] private string _frequencyError = "";
    [ObservableProperty] private string _beamwidthText = "";
    [ObservableProperty] private bool _isCircular;
    [ObservableProperty] private bool _largeDigits;
    [ObservableProperty] private bool _trackMoon;
    [ObservableProperty] private string _dxLocatorText = "";
    [ObservableProperty] private string _dxLocatorError = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsUsbRadioMode))]
    [NotifyPropertyChangedFor(nameof(IsCwRadioMode))]
    [NotifyPropertyChangedFor(nameof(IsDataRadioMode))]
    private string _selectedRadioMode = EmeSettings.UsbRadioMode;

    public IReadOnlyList<string> RadioModes => EmeSettings.RadioModes;
    public bool IsUsbRadioMode => string.Equals(SelectedRadioMode, EmeSettings.UsbRadioMode, StringComparison.OrdinalIgnoreCase);
    public bool IsCwRadioMode => string.Equals(SelectedRadioMode, EmeSettings.CwRadioMode, StringComparison.OrdinalIgnoreCase);
    public bool IsDataRadioMode => string.Equals(SelectedRadioMode, EmeSettings.DataRadioMode, StringComparison.OrdinalIgnoreCase);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNowTab))]
    [NotifyPropertyChangedFor(nameof(IsPathTab))]
    [NotifyPropertyChangedFor(nameof(IsPolarTab))]
    [NotifyPropertyChangedFor(nameof(IsMoonTab))]
    [NotifyPropertyChangedFor(nameof(IsPlanTab))]
    [NotifyPropertyChangedFor(nameof(IsSetupTab))]
    private string _selectedTab = EmeSettings.Tabs[0];

    public bool IsNowTab => SelectedTab == "Now" && !LargeDigits;
    public bool IsPathTab => SelectedTab == "Path" && !LargeDigits;
    public bool IsPolarTab => SelectedTab == "Polar" && !LargeDigits;
    public bool IsMoonTab => SelectedTab == "Moon" && !LargeDigits;
    public bool IsPlanTab => SelectedTab == "Plan" && !LargeDigits;
    public bool IsSetupTab => SelectedTab == "Setup" && !LargeDigits;

    [ObservableProperty] private double _receiveOffsetKHz;
    [ObservableProperty] private double _transmitOffsetKHz;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActiveOffsetKHz))]
    [NotifyPropertyChangedFor(nameof(OffsetLabelText))]
    private bool _isTransmitOffsetSelected;

    public string OffsetLabelText => IsTransmitOffsetSelected
        ? _l.Get("Freq.TxOffsetKHz")
        : _l.Get("Freq.RxOffsetKHz");

    public double ActiveOffsetKHz
    {
        get => IsTransmitOffsetSelected ? TransmitOffsetKHz : ReceiveOffsetKHz;
        set
        {
            var clamped = Math.Clamp(value, -EmeSettings.MaxOffsetKHz, EmeSettings.MaxOffsetKHz);
            if (IsTransmitOffsetSelected)
                TransmitOffsetKHz = clamped;
            else
                ReceiveOffsetKHz = clamped;
        }
    }

    [ObservableProperty] private EmeFrame? _frame;
    [ObservableProperty] private bool _hasFrame;
    [ObservableProperty] private IReadOnlyList<EarthViewStatusSection> _statusSections = [];
    [ObservableProperty] private IReadOnlyList<EarthViewStatusRow> _pathRows = [];
    [ObservableProperty] private IReadOnlyList<EarthViewStatusRow> _polarisationRows = [];
    [ObservableProperty] private IReadOnlyList<EarthViewStatusRow> _moonTabRows = [];
    [ObservableProperty] private EmePolarisationSummary? _polarisationSummary;
    [ObservableProperty] private string _polarisationAccessibleSummary = "";

    [ObservableProperty] private string _emptyMessage;
    [ObservableProperty] private string _accessibleName;
    [ObservableProperty] private string _accessibleSummary = "";

    [ObservableProperty] private string _statusText = "";
    [ObservableProperty] private string _liveBannerText = "";
    [ObservableProperty] private string _warningBannerText = "";
    [ObservableProperty] private bool _showWarningBanner;
    [ObservableProperty] private string _shortStatus = "";
    [ObservableProperty] private string _largeAzimuth = "";
    [ObservableProperty] private string _largeElevation = "";
    [ObservableProperty] private string _plainText = "";

    [ObservableProperty] private string _moonTransmitText = "---";
    [ObservableProperty] private string _moonReceiveText = "---";
    [ObservableProperty] private string _radioTransmitText = "---";
    [ObservableProperty] private string _radioReceiveText = "---";
    [ObservableProperty] private string _ownEchoText = "";
    [ObservableProperty] private string _dxSignalText = "";
    [ObservableProperty] private bool _showDxSignal;
    [ObservableProperty] private string _collapsedSummaryText = "";

    [ObservableProperty] private string _nowAzElText = "";
    [ObservableProperty] private string _extraLossValueText = "";
    [ObservableProperty] private string _extraLossClassText = "";
    [ObservableProperty] private double _extraLossLevel;
    [ObservableProperty] private string _skyNoiseNowText = "";
    [ObservableProperty] private double _skyNoiseLevel;
    [ObservableProperty] private bool _showSkyNoiseNow;
    [ObservableProperty] private string _polarisationNowLine1 = "";
    [ObservableProperty] private string _polarisationNowLine2 = "";
    [ObservableProperty] private bool _showPolarisationNowLine2;

    [ObservableProperty] private string _phaseTitleText = "";
    [ObservableProperty] private double _illuminatedFraction;
    [ObservableProperty] private bool _isWaxingPhase;

    [ObservableProperty] private DateTime _planStartUtc = DateTime.UtcNow;
    [ObservableProperty] private DateTime _planEndUtc = DateTime.UtcNow.AddHours(PlanWindowHours);
    [ObservableProperty] private IReadOnlyList<PassInfo> _homeWindows = [];
    [ObservableProperty] private IReadOnlyList<PassInfo> _dxWindows = [];
    [ObservableProperty] private IReadOnlyList<(DateTime StartUtc, DateTime EndUtc)> _sharedWindows = [];
    [ObservableProperty] private bool _hasDxWindows;
    [ObservableProperty] private string _planSummaryText = "";

    public bool IsUp => Frame?.IsUp == true;

    /// <summary>
    /// True while Track Moon is on but the Moon is below the operator's limits. The rig is then held and receives no
    /// Doppler writes, so the Radio row is only a prediction and is shown greyed out.
    /// </summary>
    public bool RadioHeld => Frame is { FrequencyMHz: not null, IsUp: false } && _settings.Current.Eme.TrackMoon;

    public string RadioHeldText => RadioHeld ? _l.Get("Moon.Radio.Held") : "";

    /// <summary>Starts the 1 Hz clock and requests a daily solar flux check if needed.</summary>
    public void Start()
    {
        if (_disposed)
            return;
        ReloadFromSettings();
        Refresh();
        _timer ??= CreateTimer();
        _timer.Start();
        if (_solarFlux is not null)
            _ = _solarFlux.EnsureFreshAsync();
    }

    /// <summary>Stops the 1 Hz clock while in satellite mode.</summary>
    public void Stop() => _timer?.Stop();

    public void ReloadFromSettings()
    {
        LoadFromSettings();
    }

    [RelayCommand]
    private void OpenHelp() => Help.HelpLauncher.TryOpenHelp("eme");

    [RelayCommand]
    private void OpenPlanner() => OpenPlannerRequested?.Invoke(this, EventArgs.Empty);

    [RelayCommand]
    private void SelectTab(string? tabId)
    {
        if (string.IsNullOrWhiteSpace(tabId))
            return;
        var match = EmeSettings.Tabs.FirstOrDefault(t => string.Equals(t, tabId, StringComparison.OrdinalIgnoreCase));
        if (match is null)
            return;
        if (LargeDigits)
            LargeDigits = false;
        SelectedTab = match;
    }

    [RelayCommand]
    private void SelectUsbRadioMode() => SelectedRadioMode = EmeSettings.UsbRadioMode;

    [RelayCommand]
    private void SelectCwRadioMode() => SelectedRadioMode = EmeSettings.CwRadioMode;

    [RelayCommand]
    private void SelectDataRadioMode() => SelectedRadioMode = EmeSettings.DataRadioMode;

    [RelayCommand]
    private void StepOffset(string? deltaHzText)
    {
        if (!double.TryParse(deltaHzText, NumberStyles.Float, CultureInfo.InvariantCulture, out var deltaHz))
            return;
        ActiveOffsetKHz = Math.Round(ActiveOffsetKHz + deltaHz / 1000.0, 3);
    }

    [RelayCommand]
    private void ResetOffset() => ActiveOffsetKHz = 0.0;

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
            SelectedTab = EmeSettings.Tabs.FirstOrDefault(t => string.Equals(t, eme.SelectedTab, StringComparison.OrdinalIgnoreCase))
                ?? EmeSettings.Tabs[0];
        }
        finally
        {
            _loading = false;
        }
    }

    /// <summary>
    /// Moves the selected band's working frequency by <paramref name="deltaKHz"/>. Used when the operator tunes the
    /// radio across the band in Moon mode. It writes the setting directly so the rig is not re-published from here.
    /// </summary>
    public void ShiftWorkingFrequencyKHz(double deltaKHz)
    {
        var eme = _settings.Current.Eme;
        var next = Math.Round(eme.FrequencyMHzFor(SelectedBand.Id) + deltaKHz / 1000.0, 6);
        if (!EmeLinkMath.IsValidFrequency(next))
            return;

        eme.FrequencyMHzByBand[SelectedBand.Id] = next;
        _settings.RequestSave();
        _loading = true;
        try
        {
            FrequencyText = next.ToString("0.######", CultureInfo.CurrentCulture);
            FrequencyError = "";
        }
        finally
        {
            _loading = false;
        }
        Refresh();
    }

    /// <summary>
    /// Main-dial passband trim from the rig while Track Moon is on. Updates the Radio TX/RX readouts so they match
    /// the dial; large moves are absorbed into the working frequency elsewhere.
    /// </summary>
    public void SyncRigPassbandAdjustments(double downlinkAdjustKHz, double uplinkAdjustKHz)
    {
        if (Math.Abs(_rigPassbandDownlinkAdjustKHz - downlinkAdjustKHz) < 0.0001
            && Math.Abs(_rigPassbandUplinkAdjustKHz - uplinkAdjustKHz) < 0.0001)
            return;

        _rigPassbandDownlinkAdjustKHz = downlinkAdjustKHz;
        _rigPassbandUplinkAdjustKHz = uplinkAdjustKHz;
        if (Frame is { } frame)
            UpdateFrequencyReadouts(frame);
    }

    private void LoadBandFields(EmeSettings eme)
    {
        FrequencyText = eme.FrequencyMHzFor(SelectedBand.Id).ToString("0.######", CultureInfo.CurrentCulture);
        FrequencyError = "";
        BeamwidthText = eme.BeamwidthFor(SelectedBand.Id) is { } b ? b.ToString("0.##", CultureInfo.CurrentCulture) : "";
        IsCircular = eme.IsCircular(SelectedBand.Id);
        ReceiveOffsetKHz = eme.ReceiveOffsetKHzFor(SelectedBand.Id);
        TransmitOffsetKHz = eme.TransmitOffsetKHzFor(SelectedBand.Id);
        OnPropertyChanged(nameof(ActiveOffsetKHz));
    }

    partial void OnSelectedBandChanged(EmeBand value)
    {
        if (_loading || value is null)
            return;
        var eme = _settings.Current.Eme;
        eme.SelectedBandId = value.Id;
        _loading = true;
        try { LoadBandFields(eme); }
        finally { _loading = false; }
        _settings.RequestSave();
        Refresh();
        TuningChanged?.Invoke(this, EventArgs.Empty);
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
            Refresh();
            TuningChanged?.Invoke(this, EventArgs.Empty);
        }
        else
        {
            FrequencyError = _l.Get(EmeTextBuilder.KeyFrequencyInvalid);
            Refresh();
        }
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
        Refresh();
    }

    partial void OnLargeDigitsChanged(bool value)
    {
        OnPropertyChanged(nameof(IsNowTab));
        OnPropertyChanged(nameof(IsPathTab));
        OnPropertyChanged(nameof(IsPolarTab));
        OnPropertyChanged(nameof(IsMoonTab));
        OnPropertyChanged(nameof(IsPlanTab));
        OnPropertyChanged(nameof(IsSetupTab));
        if (_loading)
            return;
        _settings.Current.Eme.LargeDigits = value;
        _settings.RequestSave();
    }

    partial void OnSelectedTabChanged(string value)
    {
        if (_loading)
            return;
        _settings.Current.Eme.SelectedTab = value;
        _settings.RequestSave();
    }

    partial void OnTrackMoonChanged(bool value)
    {
        if (_loading)
            return;
        _settings.Current.Eme.TrackMoon = value;
        _settings.RequestSave();
        Refresh();
        TuningChanged?.Invoke(this, EventArgs.Empty);
    }

    partial void OnSelectedRadioModeChanged(string value)
    {
        if (_loading || !EmeSettings.RadioModes.Any(m => string.Equals(m, value, StringComparison.OrdinalIgnoreCase)))
            return;
        value = EmeSettings.RadioModes.First(m => string.Equals(m, value, StringComparison.OrdinalIgnoreCase));
        _settings.Current.Eme.RadioMode = value;
        _settings.RequestSave();
        TuningChanged?.Invoke(this, EventArgs.Empty);
    }

    partial void OnReceiveOffsetKHzChanged(double value)
    {
        OnPropertyChanged(nameof(ActiveOffsetKHz));
        if (_loading)
            return;
        var clamped = Math.Clamp(value, -EmeSettings.MaxOffsetKHz, EmeSettings.MaxOffsetKHz);
        if (Math.Abs(clamped) <= 1e-9)
            _settings.Current.Eme.ReceiveOffsetKHzByBand.Remove(SelectedBand.Id);
        else
            _settings.Current.Eme.ReceiveOffsetKHzByBand[SelectedBand.Id] = clamped;
        _settings.RequestSave();
        Refresh();
        TuningChanged?.Invoke(this, EventArgs.Empty);
    }

    partial void OnTransmitOffsetKHzChanged(double value)
    {
        OnPropertyChanged(nameof(ActiveOffsetKHz));
        if (_loading)
            return;
        var clamped = Math.Clamp(value, -EmeSettings.MaxOffsetKHz, EmeSettings.MaxOffsetKHz);
        if (Math.Abs(clamped) <= 1e-9)
            _settings.Current.Eme.TransmitOffsetKHzByBand.Remove(SelectedBand.Id);
        else
            _settings.Current.Eme.TransmitOffsetKHzByBand[SelectedBand.Id] = clamped;
        _settings.RequestSave();
        Refresh();
        TuningChanged?.Invoke(this, EventArgs.Empty);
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
            DxLocatorError = _l.Get(EmeTextBuilder.KeyDxLocatorInvalid);
            return;
        }
        _settings.RequestSave();
        Refresh();
        TuningChanged?.Invoke(this, EventArgs.Empty);
    }

    private static bool TryParse(string text, out double value) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out value)
        || double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);

    private DateTime ResolveDisplayUtc()
    {
        if (_tracking is null)
            return _utcNow();
        var snapshotUtc = _tracking.SnapshotUtc;
        return snapshotUtc > DateTime.MinValue ? snapshotUtc : _utcNow() + _tracking.MapTimeOffset;
    }

    /// <summary>Reads the latest state and updates every property. Internal to tests through InternalsVisibleTo.</summary>
    internal void Refresh()
    {
        if (_disposed)
            return;
        try
        {
            var settings = _settings.Current;
            var site = settings.GroundStation;
            var station = new StationPosition(site.LatitudeDeg, site.LongitudeDeg, site.AltitudeMetersAsl);
            var displayUtc = ResolveDisplayUtc();

            var dx = DxLocatorError.Length == 0 ? EmeDxStation.TryParse(settings.Eme.DxLocator) : null;
            var (next, dxNext, homeWin, dxWin, sharedWin, nextPending, startSearchKey) =
                PrepareNextEventFor(settings, station, displayUtc, dx);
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
            Publish(frame, homeWin, dxWin, sharedWin, dx is not null);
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
            Log.Warning(ex, "Moon panel refresh failed");
        }
    }

    private (
        MoonNextEvent? Next,
        MoonNextEvent? DxNext,
        IReadOnlyList<PassInfo> HomeWin,
        IReadOnlyList<PassInfo> DxWin,
        IReadOnlyList<(DateTime StartUtc, DateTime EndUtc)> SharedWin,
        bool Pending,
        string? StartSearchKey)
        PrepareNextEventFor(AppSettings settings, StationPosition station, DateTime displayUtc, EmeDxStation? dx)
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
                _cachedHomeWindows = [];
                _cachedDxWindows = [];
                _cachedSharedWindows = [];
            }
            return (null, null, [], [], [], false, null);
        }

        var eme = settings.Eme;
        var mask = eme.UseHorizonMask ? settings.GroundStation.HorizonMask : null;
        var key = BuildNextEventKey(station, eme, mask, dx);

        lock (_nextEventLock)
        {
            if (_hasNextEventCache
                && IsNextEventWindowValid(key, displayUtc, _nextEventKey, _nextEventComputedFor, _nextEvent, _dxNextEvent))
            {
                return (_nextEvent, _dxNextEvent, _cachedHomeWindows, _cachedDxWindows, _cachedSharedWindows, false, null);
            }

            _hasNextEventCache = false;
            _nextEvent = null;
            _dxNextEvent = null;
            _cachedHomeWindows = [];
            _cachedDxWindows = [];
            _cachedSharedWindows = [];

            if (!_pendingNextEventTask.IsCompleted
                && string.Equals(_inFlightNextEventKey, key, StringComparison.Ordinal)
                && displayUtc >= _inFlightNextEventComputedFor
                && displayUtc - _inFlightNextEventComputedFor <= NextEventLifetime)
            {
                return (null, null, [], [], [], true, null);
            }

            return (null, null, [], [], [], true, key);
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

        HorizonMask? maskSnapshot = null;
        if (mask is { HasPoints: true })
        {
            var copiedPoints = new List<HorizonMaskPoint>(mask.Points.Count);
            foreach (var p in mask.Points)
                copiedPoints.Add(new HorizonMaskPoint(p.AzimuthDeg, p.ElevationDeg));
            maskSnapshot = new HorizonMask { Points = copiedPoints };
        }

        var rule = new MoonVisibilityRule(eme.ElevationLimitDeg, eme.MaximumElevationDeg, maskSnapshot);
        var dxRule = new MoonVisibilityRule(eme.ElevationLimitDeg, eme.MaximumElevationDeg, null);
        var finder = NextEventFinder;
        var ct = cts.Token;

        _pendingNextEventTask = Task.Run(() =>
        {
            MoonNextEvent? found;
            MoonNextEvent? dxFound = null;
            IReadOnlyList<PassInfo> homeWin = [];
            IReadOnlyList<PassInfo> dxWin = [];
            IReadOnlyList<(DateTime StartUtc, DateTime EndUtc)> sharedWin = [];
            try
            {
                var planEnd = displayUtc.AddHours(PlanWindowHours);
                if (ReferenceEquals(finder, DefaultNextEventFinder))
                {
                    // Single 72-hour scan per station satisfies both MoonNextEvent (3 days) and the 48-hour plan strip.
                    var horizonUtc = displayUtc.AddDays(3);
                    var allHome = MoonWindows.Find(rule, station, displayUtc, horizonUtc, ct);
                    found = MoonNextEvent.FromWindows(allHome, displayUtc, horizonUtc);
                    homeWin = SliceOverlapping(allHome, displayUtc, planEnd);
                    if (dx is not null)
                    {
                        var allDx = MoonWindows.Find(dxRule, dx.Position, displayUtc, horizonUtc, ct);
                        dxFound = MoonNextEvent.FromWindows(allDx, displayUtc, horizonUtc);
                        dxWin = SliceOverlapping(allDx, displayUtc, planEnd);
                        sharedWin = MoonWindows.Intersect(homeWin, dxWin);
                    }
                }
                else
                {
                    found = finder(rule, station, displayUtc, ct);
                    if (dx is not null)
                        dxFound = finder(dxRule, dx.Position, displayUtc, ct);

                    homeWin = MoonWindows.Find(rule, station, displayUtc, planEnd, ct);
                    if (dx is not null)
                    {
                        dxWin = MoonWindows.Find(dxRule, dx.Position, displayUtc, planEnd, ct);
                        sharedWin = MoonWindows.Intersect(homeWin, dxWin);
                    }
                }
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

            PostToUi(() => ApplyNextEventResult(requestId, key, displayUtc, found, dxFound, homeWin, dxWin, sharedWin));
        }, ct);
    }

    private static IReadOnlyList<PassInfo> SliceOverlapping(
        IReadOnlyList<PassInfo> windows,
        DateTime startUtc,
        DateTime endUtc)
    {
        if (windows.Count == 0)
            return [];
        var sliced = new List<PassInfo>(windows.Count);
        for (var i = 0; i < windows.Count; i++)
        {
            var w = windows[i];
            if (w.LosUtc > startUtc && w.AosUtc < endUtc)
                sliced.Add(w);
        }
        return sliced;
    }

    private void ApplyNextEventResult(
        int requestId,
        string requestKey,
        DateTime requestUtc,
        MoonNextEvent? result,
        MoonNextEvent? dxResult,
        IReadOnlyList<PassInfo> homeWin,
        IReadOnlyList<PassInfo> dxWin,
        IReadOnlyList<(DateTime StartUtc, DateTime EndUtc)> sharedWin)
    {
        if (_disposed)
            return;

        var settings = _settings.Current;
        var site = settings.GroundStation;
        var station = new StationPosition(site.LatitudeDeg, site.LongitudeDeg, site.AltitudeMetersAsl);
        var currentUtc = ResolveDisplayUtc();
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
            _cachedHomeWindows = homeWin;
            _cachedDxWindows = dxWin;
            _cachedSharedWindows = sharedWin;
            _nextEventComputedFor = requestUtc;
            _nextEventKey = requestKey;
            _hasNextEventCache = true;
        }

        var frame = EmeFrameBuilder.Build(
            currentUtc, station, settings.Eme, site.HorizonMask, result, frequencyIsUsable: FrequencyError.Length == 0,
            dx: dx, dxNext: dxResult);
        if (frame is not null)
            Publish(frame, homeWin, dxWin, sharedWin, dx is not null);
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

    private void Publish(
        EmeFrame frame,
        IReadOnlyList<PassInfo> homeWin,
        IReadOnlyList<PassInfo> dxWin,
        IReadOnlyList<(DateTime StartUtc, DateTime EndUtc)> sharedWin,
        bool hasDx)
    {
        Frame = frame;
        HasFrame = true;
        EmptyMessage = "";
        StatusSections = EmeTextBuilder.Sections(_l, frame, FormatTime, TrackMoon);
        PathRows = EmeTextBuilder.PathRows(_l, frame);
        PolarisationRows = EmeTextBuilder.PolarisationRows(_l, frame, FormatTime);
        MoonTabRows = EmeTextBuilder.MoonTabRows(_l, frame, FormatTime);
        PolarisationSummary = frame.Polarisation;
        PolarisationAccessibleSummary = PolarisationRows.Count > 0
            ? string.Join("; ", PolarisationRows.Select(r => r.Label is null ? r.Value : $"{r.Label} {r.Value}"))
            : "";

        StatusText = EmeTextBuilder.StatusText(_l, frame);
        LiveBannerText = EmeTextBuilder.LiveBannerText(_l, frame, FormatTime);
        var warning = EmeTextBuilder.WarningBannerText(_l, frame);
        WarningBannerText = warning ?? "";
        ShowWarningBanner = !string.IsNullOrEmpty(warning);

        ShortStatus = _l.Get(frame.IsUp ? EmeTextBuilder.KeyShortUp : EmeTextBuilder.KeyShortDown);
        LargeAzimuth = frame.Sample.AzimuthDeg.ToString("0.0", CultureInfo.CurrentCulture);
        LargeElevation = frame.Sample.ElevationDeg.ToString("0.0", CultureInfo.CurrentCulture);
        PlainText = EmeTextBuilder.PlainText(_l, frame, FormatTime, TrackMoon);

        UpdateFrequencyReadouts(frame);
        UpdateNowSummary(frame);
        UpdatePhaseReadout(frame);

        PlanStartUtc = frame.TimeUtc;
        PlanEndUtc = frame.TimeUtc.AddHours(PlanWindowHours);
        HomeWindows = homeWin;
        DxWindows = dxWin;
        SharedWindows = sharedWin;
        HasDxWindows = hasDx;
        PlanSummaryText = frame.IsNextEventPending
            ? ""
            : EmeTextBuilder.PlanWindowSummary(_l, frame.TimeUtc, hasDx, homeWin, sharedWin, FormatTime);

        OnPropertyChanged(nameof(IsUp));
        OnPropertyChanged(nameof(RadioHeld));
        OnPropertyChanged(nameof(RadioHeldText));
        if (frame.IsMaterialChange(_summaryFrame))
        {
            _summaryFrame = frame;
            AccessibleSummary = EmeTextBuilder.AccessibleSummary(_l, frame);
        }
    }

    private void UpdateFrequencyReadouts(EmeFrame frame)
    {
        if (frame.FrequencyMHz is not { } mhz)
        {
            MoonTransmitText = "---";
            MoonReceiveText = "---";
            RadioTransmitText = "---";
            RadioReceiveText = "---";
            OwnEchoText = "";
            DxSignalText = "";
            ShowDxSignal = false;
            var prev = CollapsedSummaryText;
            CollapsedSummaryText = EmeTextBuilder.CollapsedSummary(_l, frame, "---");
            if (prev != CollapsedSummaryText)
                CollapsedSummaryChanged?.Invoke(this, EventArgs.Empty);
            return;
        }

        var nominalKHz = mhz * 1000.0;
        var mode = MoonTracking.Mode(_settings.Current.Eme);
        mode.DownlinkKHz = nominalKHz;
        mode.UplinkKHz = nominalKHz;
        var rates = MoonTracking.RangeRates(frame.Sample.RangeRateKmPerS, frame.Dx?.Sample.RangeRateKmPerS);
        var rxOff = _settings.Current.Eme.ReceiveOffsetKHzFor(frame.BandId);
        var txOff = _settings.Current.Eme.TransmitOffsetKHzFor(frame.BandId);
        var corrected = DopplerFrequencyCalculator.Compute(
            mode,
            rates.RxRangeRateKmPerSec,
            rxOff,
            txOff,
            _rigPassbandDownlinkAdjustKHz,
            _rigPassbandUplinkAdjustKHz,
            DopplerStrategy.Full,
            rates.TxRangeRateKmPerSec);

        MoonTransmitText = FrequencyDisplayFormat.FormatEmeMHz(nominalKHz);
        MoonReceiveText = FrequencyDisplayFormat.FormatEmeMHz(nominalKHz);
        RadioTransmitText = FrequencyDisplayFormat.FormatEmeMHz(corrected.RadioTransmitKHz);
        RadioReceiveText = FrequencyDisplayFormat.FormatEmeMHz(corrected.RadioReceiveKHz);
        OwnEchoText = frame.OwnEchoShiftHz is { } echo ? _l.Get(EmeTextBuilder.KeyNowOwnEcho, echo) : "";
        if (frame.Dx?.MutualShiftHz is { } mutual)
        {
            DxSignalText = _l.Get(EmeTextBuilder.KeyNowDxSignal, mutual);
            ShowDxSignal = true;
        }
        else
        {
            DxSignalText = "";
            ShowDxSignal = false;
        }

        var previousSummary = CollapsedSummaryText;
        CollapsedSummaryText = EmeTextBuilder.CollapsedSummary(_l, frame, RadioReceiveText);
        if (previousSummary != CollapsedSummaryText)
            CollapsedSummaryChanged?.Invoke(this, EventArgs.Empty);
    }

    private void UpdateNowSummary(EmeFrame frame)
    {
        var apparent = double.IsFinite(frame.ApparentElevationDeg) ? frame.ApparentElevationDeg : frame.Sample.ElevationDeg;
        NowAzElText = _l.Get(EmeTextBuilder.KeyNowAzEl, frame.Sample.AzimuthDeg, frame.Sample.ElevationDeg, apparent);
        ExtraLossValueText = _l.Get(EmeTextBuilder.KeyValueDecibels, frame.ExtraPathLossDb);
        ExtraLossClassText = EmeTextBuilder.ClassWord(_l, frame.LossClass);
        ExtraLossLevel = Math.Clamp(frame.ExtraPathLossDb / 6.5, 0.0, 1.0);

        if (frame.SkyNoise is { } noise)
        {
            SkyNoiseNowText = _l.Get(EmeTextBuilder.KeyValueSkyNoise, noise.SkyTemperatureK, noise.ExtraNoiseDb);
            SkyNoiseLevel = Math.Clamp(noise.ExtraNoiseDb / 10.0, 0.0, 1.0);
            ShowSkyNoiseNow = true;
        }
        else
        {
            SkyNoiseNowText = "";
            SkyNoiseLevel = 0.0;
            ShowSkyNoiseNow = false;
        }

        var pol = frame.Polarisation;
        if (frame.Circular || pol is { Circular: true })
        {
            PolarisationNowLine1 = _l.Get(EmeTextBuilder.KeyValueSpatialCircular);
            PolarisationNowLine2 = "";
            ShowPolarisationNowLine2 = false;
        }
        else if (pol?.HomeToDx is { } toDx && pol.DxToHome is { } toHome)
        {
            PolarisationNowLine1 = $"{_l.Get(EmeTextBuilder.KeyLabelTheyHearYou)}: {EmeTextBuilder.FormatLeg(_l, toDx)}";
            PolarisationNowLine2 = $"{_l.Get(EmeTextBuilder.KeyLabelYouHearThem)}: {EmeTextBuilder.FormatLeg(_l, toHome)}";
            ShowPolarisationNowLine2 = true;
        }
        else if (pol?.OwnEcho is { } ownEcho)
        {
            PolarisationNowLine1 = $"{_l.Get(EmeTextBuilder.KeyLabelOwnEchoPolar)}: {EmeTextBuilder.FormatLeg(_l, ownEcho)}";
            PolarisationNowLine2 = "";
            ShowPolarisationNowLine2 = false;
        }
        else
        {
            PolarisationNowLine1 = _l.Get(EmeTextBuilder.KeyValueSpatialNone);
            PolarisationNowLine2 = "";
            ShowPolarisationNowLine2 = false;
        }
    }

    private void UpdatePhaseReadout(EmeFrame frame)
    {
        if (frame.Sky is { } sky)
        {
            PhaseTitleText = _l.Get(EmeTextBuilder.KeyValuePhase, EmeTextBuilder.PhaseWord(_l, sky.Phase), sky.IlluminatedPercent);
            IlluminatedFraction = Math.Clamp(sky.IlluminatedPercent / 100.0, 0.0, 1.0);
            IsWaxingPhase = sky.Phase is MoonPhaseName.New
                or MoonPhaseName.WaxingCrescent
                or MoonPhaseName.FirstQuarter
                or MoonPhaseName.WaxingGibbous;
        }
        else
        {
            PhaseTitleText = "";
            IlluminatedFraction = 0.0;
            IsWaxingPhase = true;
        }
    }

    private void ShowNothing()
    {
        Frame = null;
        HasFrame = false;
        _summaryFrame = null;
        StatusSections = [];
        PathRows = [];
        PolarisationRows = [];
        MoonTabRows = [];
        PolarisationSummary = null;
        PolarisationAccessibleSummary = "";
        StatusText = "";
        LiveBannerText = "";
        WarningBannerText = "";
        ShowWarningBanner = false;
        ShortStatus = "";
        LargeAzimuth = "";
        LargeElevation = "";
        PlainText = "";
        MoonTransmitText = "---";
        MoonReceiveText = "---";
        RadioTransmitText = "---";
        RadioReceiveText = "---";
        OwnEchoText = "";
        DxSignalText = "";
        ShowDxSignal = false;
        HomeWindows = [];
        DxWindows = [];
        SharedWindows = [];
        PlanSummaryText = "";
        EmptyMessage = _l.Get(EmeTextBuilder.KeyEmptyNoPosition);
        AccessibleSummary = EmptyMessage;
        OnPropertyChanged(nameof(IsUp));
        OnPropertyChanged(nameof(RadioHeld));
        OnPropertyChanged(nameof(RadioHeldText));
    }

    /// <summary>A date and time in the application's choice of UTC or local time and 12 or 24 hour clock.</summary>
    internal string FormatTime(DateTime utc)
    {
        var settings = _settings.Current;
        var clock = PassDisplayFormat.FromSettings(settings.Use24HourClock);
        var culture = CultureInfo.CurrentCulture;
        var shown = settings.DisplayTimesInUtc ? utc : utc.ToLocalTime();
        // The operator's regional date and time order, as the OS shows it (for example dd/MM/yyyy in en-GB).
        var pattern = $"{culture.DateTimeFormat.ShortDatePattern} {PassDisplayFormat.GetTimePattern(clock, includeSeconds: false, culture)}";
        var text = shown.ToString(pattern, culture);
        return settings.DisplayTimesInUtc ? _l.Get(EmeTextBuilder.KeyValueTimeUtc, text) : text;
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        if (_solarFlux is not null)
            _solarFlux.Updated -= OnSolarFluxUpdated;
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
