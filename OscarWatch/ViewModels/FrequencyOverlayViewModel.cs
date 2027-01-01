using System.Collections.ObjectModel;
using Avalonia;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OscarWatch.Core.Cloudlog;
using OscarWatch.Core.Cw;
using OscarWatch.Core.Display;
using OscarWatch.Core.Ft4;
using OscarWatch.Core.Models;
using OscarWatch.Core.Orbit;
using OscarWatch.Core.Radio;
using OscarWatch.Core.Services;
using OscarWatch.Localization;

namespace OscarWatch.ViewModels;

internal enum StyleOffsetChoice { Cancel, Stored, Carry }

internal sealed record StyleOffsetPrompt(
    string Satellite, bool ToCw, int PitchHz, OperatingStyleOffsets Stored, OperatingStyleOffsets Carried)
{
    public bool CanCarry =>
        Carried.RxKHz is >= FrequencyOverlayViewModel.OffsetMinKHz and <= FrequencyOverlayViewModel.OffsetMaxKHz
        && Carried.TxKHz is >= FrequencyOverlayViewModel.OffsetMinKHz and <= FrequencyOverlayViewModel.OffsetMaxKHz;
}

/// <summary>Snapshot of the live and persisted CW TX offset before automatic uplink alignment.</summary>
public sealed record CwTxTrimSnapshot(
    string? SatelliteStorageKey,
    string? SatelliteName,
    string ModeType,
    bool UseCwOffsetStorage,
    double LiveTransmitOffsetKHz,
    bool HadStoredOffset,
    double StoredTransmitOffsetKHz,
    bool PriorRememberOffsets);

public partial class FrequencyOverlayViewModel : ViewModelBase
{
    /// <summary>Maximum magnitude for RX/TX offset spinners and nudge keys (kHz).</summary>
    public const double OffsetMinKHz = -20.0;
    public const double OffsetMaxKHz = 20.0;

    private readonly ISettingsService _settings;
    private readonly ISatelliteDatabaseService _database;
    private readonly ILocalizationService _l;
    private readonly IOrbitPropagator? _propagator;
    private string? _currentSatelliteName;
    private string? _currentStorageKey;
    private string? _currentNoradId;
    private static readonly TimeSpan RangeRateCacheLifetime = TimeSpan.FromMilliseconds(150);

    private readonly record struct RangeRateCacheKey(
        SatelliteTrackState State,
        string? DownlinkMode,
        string? UplinkMode,
        bool LeadEnabled,
        double LeadMs,
        double LeadGainPercent,
        double RxCatDelayMs,
        double TxCatDelayMs,
        double SiteLatDeg,
        double SiteLonDeg,
        double SiteAltMeters);

    private sealed record RangeRateCacheEntry(
        RangeRateCacheKey Key,
        DateTime AtUtc,
        DopplerLeadRangeRates Rates);

    private SatelliteRadioEntry? _currentEntry;
    private SatelliteRadioEntry? _lastNoticeEntry;
    private DateTime _lastNoticeUtcDate = DateTime.MinValue;
    private string? _lastNoticeModeType;
    private volatile RangeRateCacheEntry? _cachedRangeRate;
    private bool _isLoadingSelection;

    /// <summary>Clock seam for deterministic range-rate cache lifetime testing.</summary>
    internal Func<DateTime> RangeRateClock { get; set; } = static () => DateTime.UtcNow;
    private double _lastRangeRateKmPerSec;
    private SatelliteTrackState? _lastTrackState;
    private DateTime _displayUtc = DateTime.UtcNow;
    private double _rigPassbandDownlinkAdjustKHz;
    private double _rigPassbandUplinkAdjustKHz;
    private bool _passbandSyncSuspended;
    private DateTime _optimisticPassbandUntilUtc = DateTime.MinValue;
    private bool _dopplerLeadActiveLatched;

    [ObservableProperty]
    private string _satelliteName = "—";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowLeadTuningPanelVisible))]
    [NotifyPropertyChangedFor(nameof(ShowPassbandIndicator))]
    [NotifyPropertyChangedFor(nameof(ShowPassbandReveal))]
    [NotifyPropertyChangedFor(nameof(ShowPassbandTuneControls))]
    [NotifyPropertyChangedFor(nameof(ShowPttButton))]
    private bool _hasTransponderData;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowPttButton))]
    private bool _isBeaconOnly;

    [ObservableProperty]
    private bool _showBelowHorizonDim;

    [ObservableProperty]
    private string _radioTransmitText = "—";

    [ObservableProperty]
    private string _radioReceiveText = "—";

    /// <summary>Doppler-corrected receive dial frequency, or null when nothing is tracked.</summary>
    public double? RadioReceiveKHz { get; private set; }

    /// <summary>Downlink Doppler shift in kHz, or null when nothing is tracked.</summary>
    public double? DownlinkDopplerKHz { get; private set; }

    [ObservableProperty]
    private string _satelliteTransmitText = "—";

    [ObservableProperty]
    private string _satelliteReceiveText = "—";

    [ObservableProperty]
    private string _dopplerShiftText = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowPassbandIndicator))]
    [NotifyPropertyChangedFor(nameof(ShowPassbandReveal))]
    [NotifyPropertyChangedFor(nameof(ShowPassbandTuneControls))]
    [NotifyPropertyChangedFor(nameof(PassbandIsInBand))]
    [NotifyPropertyChangedFor(nameof(PassbandIsNearEdge))]
    [NotifyPropertyChangedFor(nameof(PassbandIsOutOfBand))]
    private PassbandIndicatorState? _passbandState;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowPassbandIndicator))]
    [NotifyPropertyChangedFor(nameof(ShowPassbandReveal))]
    [NotifyPropertyChangedFor(nameof(ShowPassbandTuneControls))]
    private bool _showPassbandVisual = true;

    [ObservableProperty]
    private string _passbandBadgeText = "";

    [ObservableProperty]
    private string _passbandStatusText = "";

    [ObservableProperty]
    private bool _showPassbandUplinkScale;

    [ObservableProperty]
    private string _passbandUplinkLeftText = "";

    [ObservableProperty]
    private string _passbandUplinkCentreText = "";

    [ObservableProperty]
    private string _passbandUplinkRightText = "";

    [ObservableProperty]
    private string _passbandDownlinkLeftText = "";

    [ObservableProperty]
    private string _passbandDownlinkCentreText = "";

    [ObservableProperty]
    private string _passbandDownlinkRightText = "";

    public bool ShowPassbandIndicator =>
        ShowPassbandVisual && HasTransponderData && PassbandState is not null;

    /// <summary>
    /// Minus and plus under the passband bar, drag, and focused left/right. Off until the operator
    /// enables it under Settings, Radio.
    /// </summary>
    public bool ShowPassbandTuneControls =>
        ShowPassbandIndicator && _settings.Current.Rig.PassbandOnScreenTuneEnabled;

    /// <summary>One-line control that brings the passband diagram back after the operator hides it.</summary>
    public bool ShowPassbandReveal =>
        !ShowPassbandVisual && HasTransponderData && PassbandState is not null;

    public bool PassbandIsInBand => PassbandState?.Zone == PassbandZone.InBand;

    public bool PassbandIsNearEdge => PassbandState?.Zone == PassbandZone.NearEdge;

    public bool PassbandIsOutOfBand => PassbandState?.Zone == PassbandZone.OutOfBand;

    [ObservableProperty]
    private bool _showCtcssRow;

    [ObservableProperty]
    private bool _showCtcssSelector;

    [ObservableProperty]
    private bool _showCtcssStatic;

    [ObservableProperty]
    private string _selectedCtcssText = "";

    [ObservableProperty]
    private CtcssToneOption? _selectedCtcssTone;

    [ObservableProperty]
    private string _ctcssHintText = "";

    [ObservableProperty]
    private bool _showCtcssHint;

    [ObservableProperty]
    private bool _showOperatingStyleRow;

    private bool _isCwUplink;
    public bool IsCwUplink
    {
        get => _isCwUplink;
        private set => SetProperty(ref _isCwUplink, value);
    }

    internal Func<StyleOffsetPrompt, Task<StyleOffsetChoice>>? ChooseStyleOffsetsAsync { get; set; }
    private bool _choosingStyleOffsets;

    [ObservableProperty]
    private DopplerStrategy _dopplerStrategy = DopplerStrategy.Full;

    [ObservableProperty]
    private string _operatingStyleHint = "";

    [ObservableProperty]
    private string _dopplerStrategyHint = "";

    public ObservableCollection<CtcssToneOption> CtcssToneOptions { get; } = [];

    [ObservableProperty]
    private double _receiveOffsetKHz;

    [ObservableProperty]
    private double _transmitOffsetKHz;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActiveOffsetKHz))]
    [NotifyPropertyChangedFor(nameof(OffsetLabelText))]
    private bool _isTransmitOffsetSelected;

    [ObservableProperty]
    private string _offsetAppliedHint = "";

    [ObservableProperty]
    private double _overlayX = 12;

    [ObservableProperty]
    private double _overlayY = 12;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowLeadTuningPanelVisible))]
    [NotifyPropertyChangedFor(nameof(ShowPttButton))]
    private bool _isCollapsed;

    [ObservableProperty]
    private string _collapsedSummaryText = "";

    [ObservableProperty]
    private string _emptyStateMessage = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DopplerLeadToolTip))]
    private bool _showDopplerLeadIndicator;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DopplerLeadToolTip))]
    private bool _isDopplerLeadActive;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowLeadTuningPanelVisible))]
    private bool _showLeadTuningPanel;

    [ObservableProperty]
    private int _liveLeadGainPercent = 100;

    [ObservableProperty]
    private int _liveLeadMs;

    private bool _syncingLeadTuning;

    public bool ShowLeadTuningPanelVisible =>
        ShowLeadTuningPanel && !IsCollapsed && HasTransponderData;

    public string DopplerLeadToolTip =>
        !ShowDopplerLeadIndicator
            ? ""
            : IsDopplerLeadActive
                ? _l.Get("Freq.DopplerLeadActive")
                : _l.Get("Freq.DopplerLeadEnabled");

    public double OverlayMinWidth => IsCollapsed ? 220 : (IsMoonMode ? 480 : ShowDualRadioSwap ? 408 : 380);

    public double OverlayMaxWidth => IsCollapsed ? 720 : (IsMoonMode ? 560 : ShowDualRadioSwap ? 548 : 520);

    /// <summary>Wider gutter between the frequency columns while the dual-radio swap control is shown.</summary>
    public double FrequencyColumnSpacing => ShowDualRadioSwap ? 42 : 14;

    public string CollapseToggleGlyph => IsCollapsed ? "▶" : "▼";

    public string CollapseToggleToolTip => IsCollapsed
        ? _l.Get("Freq.CollapseExpand")
        : _l.Get("Freq.CollapseCompact");

    public bool ShowHeaderOperatingStyle => !IsMoonMode && ShowOperatingStyleRow && !IsCollapsed;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSatelliteMode))]
    [NotifyPropertyChangedFor(nameof(OverlayMinWidth))]
    [NotifyPropertyChangedFor(nameof(OverlayMaxWidth))]
    [NotifyPropertyChangedFor(nameof(ShowHeaderOperatingStyle))]
    [NotifyPropertyChangedFor(nameof(ShowDualRadioSwap))]
    [NotifyPropertyChangedFor(nameof(ShowDualRadioLegLabels))]
    [NotifyPropertyChangedFor(nameof(FrequencyColumnSpacing))]
    [NotifyPropertyChangedFor(nameof(ShowPttButton))]
    private bool _isMoonMode;

    public bool IsSatelliteMode => !IsMoonMode;

    public MoonPanelViewModel Moon { get; }

    /// <summary>Raised when the operator switches between Satellite and Moon mode in the panel header.</summary>
    public event EventHandler<bool>? MoonModeRequested;

    public bool IsVoiceOperatingStyleSelected => ShowOperatingStyleRow && !IsCwUplink;

    public bool IsCwOperatingStyleSelected => ShowOperatingStyleRow && IsCwUplink;

    public bool ShowDopplerStrategyRow => HasTransponderData && !IsBeaconOnly;

    public bool IsFullDopplerSelected => DopplerStrategy == DopplerStrategy.Full;

    public bool IsTxFixedDopplerSelected => DopplerStrategy == DopplerStrategy.DownlinkOnly;

    public bool IsRxFixedDopplerSelected => DopplerStrategy == DopplerStrategy.UplinkOnly;

    public bool ShowOffsetLegToggle => HasTransponderData && !IsBeaconOnly;

    public string OffsetLabelText => IsTransmitOffsetSelected
        ? _l.Get("Freq.TxOffsetKHz")
        : _l.Get("Freq.RxOffsetKHz");

    public double ActiveOffsetKHz
    {
        get => IsTransmitOffsetSelected ? TransmitOffsetKHz : ReceiveOffsetKHz;
        set
        {
            var clamped = Math.Clamp(value, OffsetMinKHz, OffsetMaxKHz);
            if (IsTransmitOffsetSelected)
                TransmitOffsetKHz = clamped;
            else
                ReceiveOffsetKHz = clamped;
        }
    }

    [ObservableProperty]
    private SatelliteTransponderMode? _selectedMode;

    [ObservableProperty]
    private bool _canReportSatelliteStatus;

    [ObservableProperty]
    private bool _showSatelliteNotice;

    [ObservableProperty]
    private string _satelliteNoticeText = "";

    [ObservableProperty]
    private bool _showCommunityStatus;

    [ObservableProperty]
    private string _communityStatusText = "?";

    [ObservableProperty]
    private string _communityStatusToolTip = "";

    [ObservableProperty]
    private bool _isCommunityStatusStale;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CommunityStatusIsOn))]
    [NotifyPropertyChangedFor(nameof(CommunityStatusIsOff))]
    [NotifyPropertyChangedFor(nameof(CommunityStatusIsTelem))]
    [NotifyPropertyChangedFor(nameof(CommunityStatusIsUnknown))]
    private SatelliteCommunityStatusKind _communityStatusKind = SatelliteCommunityStatusKind.Unknown;

    public bool CommunityStatusIsOn => CommunityStatusKind == SatelliteCommunityStatusKind.On;
    public bool CommunityStatusIsOff => CommunityStatusKind == SatelliteCommunityStatusKind.Off;
    public bool CommunityStatusIsTelem => CommunityStatusKind == SatelliteCommunityStatusKind.TelemetryOnly;
    public bool CommunityStatusIsUnknown => CommunityStatusKind == SatelliteCommunityStatusKind.Unknown;

    public ObservableCollection<SatelliteTransponderMode> AvailableModes { get; } = [];

    /// <summary>Raised when the operator requests a satellite status report from the frequency overlay.</summary>
    public event EventHandler? ReportSatelliteStatusRequested;

    /// <summary>Raised when the operator asks to exchange the dual-radio downlink and uplink radios.</summary>
    public event EventHandler? DualRadioSwapRequested;

    /// <summary>Raised when the operator presses the frequency-panel PTT button. The argument is the requested keyed state.</summary>
    public event EventHandler<bool>? PttRequested;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowPttButton))]
    private bool _pttAvailable;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PttButtonText))]
    [NotifyPropertyChangedFor(nameof(PttToolTip))]
    private bool _isPttKeyed;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PttToolTip))]
    private bool _pttBlocked;

    /// <summary>
    /// Frequency-panel PTT is offered. Settings, Radio must turn it on, the connected uplink
    /// radio must be able to key over CAT, and the current mode must be able to transmit.
    /// Collapse is a desktop layout choice and does not hide this from Remote Link.
    /// </summary>
    public bool CanUseRemotePtt =>
        _settings.Current.Rig.FrequencyPanelPttEnabled
        && PttAvailable
        && (IsMoonMode || (HasTransponderData && !IsBeaconOnly));

    /// <summary>
    /// PTT sits under the frequency table and passband controls. Hidden until Settings, Radio
    /// turns it on, the connected uplink radio can be keyed over CAT, and the panel is expanded.
    /// </summary>
    public bool ShowPttButton => (CanUseRemotePtt || RemoteVoiceKeyed) && !IsCollapsed;

    /// <summary>Remote Link voice has the uplink keyed. The panel shows TX even when panel PTT is off.</summary>
    public bool RemoteVoiceKeyed { get; private set; }

    public string PttButtonText => IsPttKeyed ? _l.Get("Freq.PttTx") : _l.Get("Freq.Ptt");

    public string PttToolTip =>
        PttBlocked
            ? _l.Get("Freq.PttBusyToolTip")
            : IsPttKeyed
                ? _l.Get("Freq.PttOnToolTip")
                : _l.Get("Freq.PttToolTip", FrequencyPanelPttTimeout.ResolveSeconds(_settings.Current.Rig.FrequencyPanelPttTimeoutSeconds));

    public void SetPttAvailability(bool available, bool blocked)
    {
        PttAvailable = available;
        PttBlocked = blocked;
        if ((!available || blocked) && IsPttKeyed && !RemoteVoiceKeyed)
            IsPttKeyed = false;
        OnPropertyChanged(nameof(CanUseRemotePtt));
        OnPropertyChanged(nameof(ShowPttButton));
    }

    public void SetPttKeyed(bool keyed) => IsPttKeyed = keyed || RemoteVoiceKeyed;

    public void SetRemoteVoiceKeyed(bool keyed)
    {
        RemoteVoiceKeyed = keyed;
        if (keyed)
            IsPttKeyed = true;
        OnPropertyChanged(nameof(ShowPttButton));
        OnPropertyChanged(nameof(PttButtonText));
    }

    [RelayCommand]
    private void TogglePtt()
    {
        if (!ShowPttButton || PttBlocked)
            return;

        PttRequested?.Invoke(this, !IsPttKeyed);
    }

    public bool ShowDualRadioSwap =>
        !IsMoonMode && DualRadioLegSwap.CanSwap(_settings.Current.Rig);

    public bool ShowDualRadioLegLabels =>
        !IsMoonMode && _settings.Current.Rig is { Enabled: true, DualRadioEnabled: true };

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DualRadioSwapToolTip))]
    private bool _dualRadioLegsSwapped;

    public string DualRadioSwapToolTip => DualRadioLegsSwapped
        ? _l.Get("Freq.SwapRadiosActiveToolTip")
        : _l.Get("Freq.SwapRadiosToolTip");

    public string UplinkRadioLabel
    {
        get
        {
            var rig = DualRadioLegSwap.ForController(_settings.Current.Rig, DualRadioLegsSwapped);
            return DualRadioLegSwap.Describe(rig.Uplink.Type);
        }
    }

    public string DownlinkRadioLabel
    {
        get
        {
            var rig = DualRadioLegSwap.ForController(_settings.Current.Rig, DualRadioLegsSwapped);
            return DualRadioLegSwap.Describe(rig.Downlink.Type);
        }
    }

    public void SetDualRadioLegsSwapped(bool swapped)
    {
        DualRadioLegsSwapped = swapped && DualRadioLegSwap.CanSwap(_settings.Current.Rig);
        RefreshDualRadioSwapUi();
    }

    public void RefreshDualRadioSwapUi()
    {
        if (DualRadioLegsSwapped && !DualRadioLegSwap.CanSwap(_settings.Current.Rig))
            DualRadioLegsSwapped = false;

        OnPropertyChanged(nameof(ShowDualRadioSwap));
        OnPropertyChanged(nameof(ShowDualRadioLegLabels));
        OnPropertyChanged(nameof(FrequencyColumnSpacing));
        OnPropertyChanged(nameof(OverlayMinWidth));
        OnPropertyChanged(nameof(OverlayMaxWidth));
        OnPropertyChanged(nameof(UplinkRadioLabel));
        OnPropertyChanged(nameof(DownlinkRadioLabel));
        OnPropertyChanged(nameof(DualRadioSwapToolTip));
        RefreshIfDisplay();
    }

    [RelayCommand]
    private void ToggleDualRadioSwap() => DualRadioSwapRequested?.Invoke(this, EventArgs.Empty);

    public FrequencyOverlayViewModel(
        ISettingsService settings,
        ISatelliteDatabaseService database,
        ILocalizationService localization,
        IOrbitPropagator? propagator = null,
        MoonPanelViewModel? moonPanel = null)
    {
        _settings = settings;
        _database = database;
        _l = localization;
        _propagator = propagator;
        Moon = moonPanel ?? new MoonPanelViewModel(settings, tracking: null, localization);
        Moon.TuningChanged += (_, _) =>
        {
            if (IsMoonMode)
                OffsetsChanged?.Invoke(this, true);
        };
        Moon.CollapsedSummaryChanged += (_, _) =>
        {
            if (IsMoonMode)
                CollapsedSummaryText = Moon.CollapsedSummaryText;
        };
        OverlayX = settings.Current.FrequencyOverlayX;
        OverlayY = settings.Current.FrequencyOverlayY;
        IsCollapsed = settings.Current.FrequencyOverlayCollapsed;
        ShowPassbandVisual = settings.Current.ShowFrequencyPassband;
        EmptyStateMessage = _l.Get("Freq.SelectSatelliteHint");
        CollapsedSummaryText = _l.Get("Freq.SelectSatellite");
        if (settings.Current.Eme.TrackMoon)
            SetMoonMode(true);
    }

    [RelayCommand]
    private void SelectSatelliteTarget()
    {
        if (!IsMoonMode)
            return;

        if (MoonModeRequested is { } handler)
            handler.Invoke(this, false);
        else
            SetMoonMode(false);
    }

    public void SetMoonMode(bool moonMode)
    {
        if (IsMoonMode == moonMode)
        {
            if (moonMode)
            {
                Moon.ReloadFromSettings();
                Moon.Refresh();
                CollapsedSummaryText = Moon.CollapsedSummaryText;
            }
            return;
        }

        IsMoonMode = moonMode;
        if (moonMode)
        {
            Moon.Start();
            CollapsedSummaryText = Moon.CollapsedSummaryText;
        }
        else
        {
            Moon.Stop();
            Update(_lastTrackState, _displayUtc);
            UpdateCollapsedSummaryText();
        }
        RequestOverlayReclamp();
    }

    [RelayCommand]
    private void HidePassband() => ShowPassbandVisual = false;

    [RelayCommand]
    private void ShowPassband() => ShowPassbandVisual = true;

    [RelayCommand]
    private void ToggleCollapse()
    {
        IsCollapsed = !IsCollapsed;
    }

    [RelayCommand]
    private Task SelectVoiceOperatingStyleAsync() => ChangeOperatingStyleAsync(false);

    [RelayCommand]
    private Task SelectCwOperatingStyleAsync() => ChangeOperatingStyleAsync(true);

    [RelayCommand]
    private Task ToggleCwUplinkAsync() => ChangeOperatingStyleAsync(!IsCwUplink);

    [RelayCommand]
    private void SelectFullDoppler() => SetDopplerStrategy(DopplerStrategy.Full);

    [RelayCommand]
    private void SelectTxFixedDoppler() => SetDopplerStrategy(DopplerStrategy.DownlinkOnly);

    [RelayCommand]
    private void SelectRxFixedDoppler() => SetDopplerStrategy(DopplerStrategy.UplinkOnly);

    [RelayCommand(CanExecute = nameof(CanExecuteReportSatelliteStatus))]
    private void ReportSatelliteStatus() => ReportSatelliteStatusRequested?.Invoke(this, EventArgs.Empty);

    private bool CanExecuteReportSatelliteStatus() => CanReportSatelliteStatus;

    public void RefreshSatelliteStatusReportAvailability() => UpdateCanReportSatelliteStatus();

    /// <summary>Elevation of the track state last applied to the overlay, if known.</summary>
    public double? TryGetFocusedElevationDeg() => _lastTrackState?.LookAngles?.ElevationDeg;

    public void ApplyCommunityStatus(
        bool show,
        SatelliteCommunityStatusKind kind,
        string shortText,
        string toolTip,
        bool stale)
    {
        ShowCommunityStatus = show;
        CommunityStatusKind = kind;
        CommunityStatusText = shortText;
        CommunityStatusToolTip = toolTip;
        IsCommunityStatusStale = stale;
    }

    public void ClearCommunityStatus() =>
        ApplyCommunityStatus(false, SatelliteCommunityStatusKind.Unknown, "?", "", false);

    private void RefreshSatelliteNotice()
    {
        if (string.IsNullOrWhiteSpace(_currentSatelliteName) && string.IsNullOrWhiteSpace(_currentNoradId))
        {
            ClearSatelliteNotice();
            return;
        }

        var entry = _database.TryGetEntry(_currentSatelliteName ?? "", _currentNoradId);
        var utcDate = _displayUtc.Date;
        var modeType = SelectedMode?.Type;
        if (ReferenceEquals(entry, _lastNoticeEntry)
            && utcDate == _lastNoticeUtcDate
            && string.Equals(modeType, _lastNoticeModeType, StringComparison.Ordinal))
        {
            return;
        }

        _lastNoticeEntry = entry;
        _lastNoticeUtcDate = utcDate;
        _lastNoticeModeType = modeType;

        var text = SatelliteNoticeEvaluator.FormatActiveNoticeText(
            entry,
            _displayUtc,
            modeType);
        var show = !string.IsNullOrWhiteSpace(text);
        var previousShow = ShowSatelliteNotice;

        ShowSatelliteNotice = show;
        SatelliteNoticeText = show ? text : "";

        if (previousShow != show)
            RequestOverlayReclamp();
    }

    private void ClearSatelliteNotice()
    {
        _lastNoticeEntry = null;
        _lastNoticeUtcDate = DateTime.MinValue;
        _lastNoticeModeType = null;
        var previousShow = ShowSatelliteNotice;
        ShowSatelliteNotice = false;
        SatelliteNoticeText = "";
        if (previousShow)
            RequestOverlayReclamp();
    }

    private void UpdateCanReportSatelliteStatus()
    {
        var cfg = _settings.Current.SatelliteStatus;
        var elevationDeg = _lastTrackState?.LookAngles?.ElevationDeg;
        var can = cfg is { Enabled: true }
                  && !string.IsNullOrWhiteSpace(cfg.ApiToken)
                  && !string.IsNullOrWhiteSpace(_currentSatelliteName)
                  && SelectedMode is not null
                  && !string.IsNullOrWhiteSpace(SelectedMode.Type)
                  && SatelliteStatusReportFormatting.IsElevationReportable(elevationDeg);

        if (CanReportSatelliteStatus == can)
            return;

        CanReportSatelliteStatus = can;
    }

    partial void OnCanReportSatelliteStatusChanged(bool value) =>
        ReportSatelliteStatusCommand.NotifyCanExecuteChanged();


    public void SetDopplerStrategy(DopplerStrategy strategy)
    {
        if (!ShowDopplerStrategyRow || DopplerStrategy == strategy)
            return;

        DopplerStrategy = strategy;
    }

    // Remote Link selects the stored pair directly. Only local operator commands can ask.
    public void SetCwUplink(bool cwUplink) => ApplyOperatingStyle(cwUplink, null);

    private async Task ChangeOperatingStyleAsync(bool toCw)
    {
        if (_choosingStyleOffsets || !ShowOperatingStyleRow || IsMoonMode || IsCwUplink == toCw
            || IsPttKeyed || PttBlocked || SelectedMode is not { } mode)
            return;

        var choose = ChooseStyleOffsetsAsync;
        var prompt = BuildStyleOffsetPrompt(mode, toCw);
        if (choose is null || prompt is null)
        {
            SetCwUplink(toCw);
            return;
        }

        var noradId = _currentNoradId;
        _choosingStyleOffsets = true;
        try
        {
            var choice = await choose(prompt);
            // Tracking and Remote Link can change the selection while the dialogue is open.
            if (choice == StyleOffsetChoice.Cancel || IsPttKeyed || PttBlocked || IsMoonMode
                || SelectedMode != mode || _currentNoradId != noradId || IsCwUplink == toCw
                || ChooseStyleOffsetsAsync != choose || BuildStyleOffsetPrompt(mode, toCw) != prompt)
                return;

            if (choice == StyleOffsetChoice.Stored)
                SetCwUplink(toCw);
            else if (choice == StyleOffsetChoice.Carry && prompt.CanCarry)
                ApplyOperatingStyle(toCw, prompt.Carried);
        }
        finally
        {
            _choosingStyleOffsets = false;
        }
    }

    private StyleOffsetPrompt? BuildStyleOffsetPrompt(SatelliteTransponderMode mode, bool toCw)
    {
        if (!DopplerFrequencyCalculator.SupportsTwoWayDoppler(mode))
            return null;

        var selection = GetOrCreateSelection();
        var live = new OperatingStyleOffsets(ReceiveOffsetKHz, TransmitOffsetKHz);
        if (live.Matches(StoredOffsets(selection, mode.Type, IsCwUplink)))
            return null;

        var pitch = CwKeyerSettings.ClampAlignTargetPitchHz(_settings.Current.QsoLogbook.CwKeyer.AlignTargetPitchHz);
        var carried = TransponderOperatingModes.CarryOffsets(mode, live, toCw, CwKeepSidebandDownlink, pitch);
        var stored = StoredOffsets(selection, mode.Type, toCw);
        return carried.Matches(stored) ? null : new StyleOffsetPrompt(SatelliteName, toCw, pitch, stored, carried);
    }

    partial void OnIsCollapsedChanged(bool value)
    {
        _settings.Current.FrequencyOverlayCollapsed = value;
        _settings.RequestSave();
        OnPropertyChanged(nameof(CollapseToggleGlyph));
        OnPropertyChanged(nameof(CollapseToggleToolTip));
        OnPropertyChanged(nameof(OverlayMinWidth));
        OnPropertyChanged(nameof(OverlayMaxWidth));
        OnPropertyChanged(nameof(ShowHeaderOperatingStyle));
        OnPropertyChanged(nameof(ShowPttButton));
        NotifyOperatingStyleSelectionChanged();
        RequestOverlayReclamp();
        if (value && IsPttKeyed)
            PttRequested?.Invoke(this, false);
    }

    partial void OnShowPassbandVisualChanged(bool value)
    {
        if (_settings.Current.ShowFrequencyPassband != value)
        {
            _settings.Current.ShowFrequencyPassband = value;
            _settings.RequestSave();
        }

        RequestOverlayReclamp();
    }

    /// <summary>Keep the full panel inside the map area (called after measure / resize).</summary>
    public void EnsureOverlayWithinHost(double hostWidth, double hostHeight, double overlayWidth, double overlayHeight)
    {
        if (hostWidth <= 0 || hostHeight <= 0 || overlayWidth <= 0 || overlayHeight <= 0)
            return;

        const double edge = 8;
        var maxX = Math.Max(edge, hostWidth - overlayWidth - edge);
        var maxY = Math.Max(edge, hostHeight - overlayHeight - edge);
        var x = Math.Clamp(OverlayX, edge, maxX);
        var y = Math.Clamp(OverlayY, edge, maxY);
        if (Math.Abs(x - OverlayX) > 0.5 || Math.Abs(y - OverlayY) > 0.5)
            SetOverlayPosition(x, y);
    }

    public void ReloadLayoutFromSettings()
    {
        OverlayX = _settings.Current.FrequencyOverlayX;
        OverlayY = _settings.Current.FrequencyOverlayY;
        IsCollapsed = _settings.Current.FrequencyOverlayCollapsed;
        ShowPassbandVisual = _settings.Current.ShowFrequencyPassband;
        SetMoonMode(_settings.Current.Eme.TrackMoon);
        OnPropertyChanged(nameof(OverlayMargin));
        OnPropertyChanged(nameof(ShowPassbandTuneControls));
        OnPropertyChanged(nameof(CanUseRemotePtt));
        OnPropertyChanged(nameof(ShowPttButton));
        OnPropertyChanged(nameof(PttToolTip));
        var previousStrategy = DopplerStrategy;
        ApplyDopplerStrategyForSelectedMode();
        if (DopplerStrategy != previousStrategy)
        {
            RefreshFrequencyDisplay();
            OffsetsChanged?.Invoke(this, false);
        }
        RequestOverlayReclamp();
    }

    public void ReloadFromDatabase()
    {
        _database.Reload();
        if (string.IsNullOrEmpty(_currentSatelliteName))
            return;

        LoadModesForSatellite(_currentSatelliteName, _currentNoradId);
        if (_lastTrackState is not null)
            Update(_lastTrackState, _displayUtc);
        else
            RefreshSatelliteNotice();
    }

    public void Update(SatelliteTrackState? state, DateTime? displayUtc = null)
    {
        RefreshDualRadioSwapUi();
        _lastTrackState = state;
        if (displayUtc.HasValue)
            _displayUtc = displayUtc.Value.Kind == DateTimeKind.Utc
                ? displayUtc.Value
                : DateTime.SpecifyKind(displayUtc.Value, DateTimeKind.Utc);
        else if (_displayUtc == default)
            _displayUtc = DateTime.UtcNow;

        if (state is null)
        {
            SatelliteName = "—";
            _currentNoradId = null;
            _currentSatelliteName = null;
            _currentStorageKey = null;
            _currentEntry = null;
            _passbandSyncSuspended = false;
            HasTransponderData = false;
            EmptyStateMessage = _l.Get("Freq.SelectSatelliteHint");
            ClearFrequencyDisplay();
            ClearSatelliteNotice();
            UpdateCanReportSatelliteStatus();
            return;
        }

        SatelliteName = state.Name;
        ShowBelowHorizonDim = state.LookAngles is null || state.LookAngles.ElevationDeg < 0;

        var satelliteChanged = !string.Equals(_currentNoradId, state.NoradId, StringComparison.Ordinal);
        if (satelliteChanged)
        {
            _currentNoradId = state.NoradId;
            _currentSatelliteName = state.Name;
            _currentStorageKey = ResolveStorageKey(state.Name, state.NoradId);
            _rigPassbandDownlinkAdjustKHz = 0;
            _rigPassbandUplinkAdjustKHz = 0;
            _passbandSyncSuspended = true;
            LoadModesForSatellite(state.Name, state.NoradId);
            RequestOverlayReclamp();
        }

        if (SelectedMode is null)
        {
            HasTransponderData = false;
            EmptyStateMessage = _l.Get("Freq.NoTransponder");
            ClearFrequencyDisplay();
            RefreshSatelliteNotice();
            UpdateCanReportSatelliteStatus();
            return;
        }

        HasTransponderData = true;
        IsBeaconOnly = SelectedMode.IsBeaconOnly;

        _lastRangeRateKmPerSec = state.LookAngles?.RangeRateKmPerSec ?? 0;
        ApplyFrequencyDisplay(state);
        // Mode load suppresses offset property changes, so the hint would stay on the
        // previous satellite until the TX/RX leg toggle rebuilds it. Tracking ticks
        // must not overwrite a Store Offset confirmation.
        if (satelliteChanged)
            UpdateOffsetAppliedHint();
        RefreshSatelliteNotice();
        UpdateCanReportSatelliteStatus();
    }

    private CorrectedFrequencies ComputeCorrected(
        double rxRangeRateKmPerSec,
        double? txRangeRateKmPerSec = null) =>
        DopplerFrequencyCalculator.Compute(
            SelectedMode!,
            rxRangeRateKmPerSec,
            ReceiveOffsetKHz,
            GetEffectiveTransmitOffsetKHz(),
            _rigPassbandDownlinkAdjustKHz,
            _rigPassbandUplinkAdjustKHz,
            DopplerStrategy,
            txRangeRateKmPerSec);

    private DopplerLeadRangeRates ResolveRangeRates(SatelliteTrackState state)
    {
        var rig = _settings.Current.Rig;
        var site = _settings.Current.GroundStation;
        var downlinkMode = SelectedMode?.DownlinkMode;
        var uplinkMode = SelectedMode?.UplinkMode;
        var now = RangeRateClock();

        var key = new RangeRateCacheKey(
            state,
            downlinkMode,
            uplinkMode,
            rig.DopplerCatLeadEnabled,
            rig.DopplerCatLeadMs,
            rig.DopplerCatLeadGainPercent,
            rig.ReceiveCatDelayMs(),
            rig.TransmitCatDelayMs(),
            site.LatitudeDeg,
            site.LongitudeDeg,
            site.AltitudeMetersAsl);

        var cached = _cachedRangeRate;
        if (cached is not null
            && cached.Key == key
            && now >= cached.AtUtc
            && (now - cached.AtUtc) < RangeRateCacheLifetime)
        {
            return cached.Rates;
        }

        var resolved = DopplerCatLead.ResolveRangeRates(
            _propagator,
            rig,
            site,
            state,
            now,
            downlinkMode,
            uplinkMode);
        _cachedRangeRate = new RangeRateCacheEntry(key, now, resolved);
        return resolved;
    }

    private void ApplyFrequencyDisplay(SatelliteTrackState state)
    {
        var snapshotRate = state.LookAngles?.RangeRateKmPerSec ?? 0;
        var leadRates = ResolveRangeRates(state);
        UpdateDopplerLeadIndicator(leadRates.LeadBlend, state.LookAngles?.ElevationDeg);
        var snapshotCorrected = ComputeCorrected(snapshotRate);
        var radioCorrected = ComputeCorrected(leadRates.RxRangeRateKmPerSec, leadRates.TxRangeRateKmPerSec);
        ApplyCorrectedDisplay(snapshotCorrected, radioCorrected);
    }

    private void UpdateDopplerLeadIndicator(double leadBlend, double? elevationDeg)
    {
        var aboveHorizon = elevationDeg is >= 0;
        var dataMode = TransponderCatModes.IsData(SelectedMode?.DownlinkMode)
            || TransponderCatModes.IsData(SelectedMode?.UplinkMode);
        ShowDopplerLeadIndicator = _settings.Current.Rig.DopplerCatLeadEnabled && aboveHorizon && !dataMode;
        if (!ShowDopplerLeadIndicator)
        {
            _dopplerLeadActiveLatched = false;
            IsDopplerLeadActive = false;
            return;
        }

        const double activateBlend = 0.08;
        const double deactivateBlend = 0.04;
        if (leadBlend >= activateBlend)
            _dopplerLeadActiveLatched = true;
        else if (leadBlend < deactivateBlend)
            _dopplerLeadActiveLatched = false;

        IsDopplerLeadActive = _dopplerLeadActiveLatched;
    }

    public CloudlogRadioUpdate? TryBuildCloudlogUpdate(SatelliteTrackState? state)
    {
        if (state is null || SelectedMode is null)
            return null;

        var (rxRate, txRate) = ResolveRangeRates(state);
        var corrected = ComputeCorrected(rxRate, txRate);

        return CloudlogRadioMapper.TryCreate(
            state.Name,
            SelectedMode,
            corrected,
            IsCwUplink,
            CwKeepSidebandDownlink);
    }

    public RigTrackingContext? TryBuildRigTrackingContext(SatelliteTrackState? state)
    {
        if (state is null || SelectedMode is null || state.LookAngles is null)
            return null;

        // Overlay modes reload when NoradId changes; don't drive CAT until synced.
        if (!string.Equals(state.NoradId, _currentNoradId, StringComparison.Ordinal))
            return null;

        var (rxRate, txRate) = ResolveRangeRates(state);
        var corrected = ComputeCorrected(rxRate, txRate);

        return new RigTrackingContext
        {
            TrackState = state,
            Mode = SelectedMode,
            Corrected = corrected,
            TransmitOffsetKHz = GetEffectiveTransmitOffsetKHz(),
            ReceiveOffsetKHz = ReceiveOffsetKHz,
            SelectedCtcssHz = GetActiveCtcssHz(),
            CwUplink = IsCwUplink,
            CwKeepSidebandDownlink = CwKeepSidebandDownlink,
            DopplerStrategy = DopplerStrategy
        };
    }

    /// <summary>
    /// Operator TX offset plus any FT4 echo-calibration for the current satellite mode.
    /// </summary>
    private double GetEffectiveTransmitOffsetKHz()
    {
        var txOffset = TransmitOffsetKHz;
        if (Ft4SlotGate.IsFt4OperatingMode(SelectedMode)
            && !string.IsNullOrWhiteSpace(_currentSatelliteName))
        {
            txOffset += _settings.Current.Ft4.GetUplinkCalibrationKHz(_currentSatelliteName, SelectedMode);
        }

        return txOffset;
    }

    private bool CwKeepSidebandDownlink =>
        _settings.Current.Rig?.CwKeepSidebandDownlink == true;

    /// <summary>Hz sent to the uplink VFO (combo selection, or the mode's only tone).</summary>
    public double? GetActiveCtcssHz()
    {
        if (SelectedCtcssTone is { } selected)
            return selected.Hz;

        if (SelectedMode is null || !SelectedMode.HasAnyCtcss)
            return null;

        if (SelectedMode.HasCtcss)
            return SelectedMode.CtcssHz;

        return SelectedMode.CtcssArmHz;
    }

    public Thickness OverlayMargin => new(OverlayX, OverlayY, 0, 0);

    public void SetOverlayPosition(double x, double y, bool persist = false)
    {
        OverlayX = x;
        OverlayY = y;
        OnPropertyChanged(nameof(OverlayMargin));
        if (!persist)
            return;

        _settings.Current.FrequencyOverlayX = x;
        _settings.Current.FrequencyOverlayY = y;
        _settings.RequestSave();
    }

    partial void OnOverlayXChanged(double value) => OnPropertyChanged(nameof(OverlayMargin));

    partial void OnOverlayYChanged(double value) => OnPropertyChanged(nameof(OverlayMargin));

    public void PersistOverlayPosition()
    {
        _settings.Current.FrequencyOverlayX = OverlayX;
        _settings.Current.FrequencyOverlayY = OverlayY;
        _settings.RequestSave();
    }

    /// <summary>Height may change when modes load; view reclamps on next layout pass.</summary>
    public event EventHandler? OverlayLayoutChanged;

    /// <summary>Downlink passband nudge in kHz for the rig thread (same NOR/REV pairing as the Main dial).</summary>
    public event EventHandler<double>? PassbandNudgeRequested;

    /// <summary>Absolute satellite-frame downlink (kHz) from a passband bar click or drag.</summary>
    public event EventHandler<double>? PassbandTuneToDownlinkRequested;

    /// <summary>Drop coalesced arrow / button passband nudges that have not reached the radio yet.</summary>
    public event EventHandler? PassbandTuneCancelRequested;

    /// <summary>TX/RX micro-adjust offsets changed — rig should refresh CAT promptly.</summary>
    /// <remarks>Event arg is <c>true</c> when transponder mode changed (full pass re-init); <c>false</c> for RX offset edits only.</remarks>
    public event EventHandler<bool>? OffsetsChanged;

    /// <summary>Raised when the overlay satellite or loaded modes change (community status chip should refresh from cache).</summary>
    public event EventHandler? CommunityStatusContextChanged;

    public event EventHandler? CtcssChanged;

    public event EventHandler? LeadTuningChanged;

    public void ToggleLeadTuningPanel()
    {
        ShowLeadTuningPanel = !ShowLeadTuningPanel;
    }

    partial void OnShowLeadTuningPanelChanged(bool value)
    {
        if (value)
            SyncLeadTuningFromSettings();
    }

    partial void OnLiveLeadGainPercentChanged(int value) => ApplyLiveLeadTuningToRig();

    partial void OnLiveLeadMsChanged(int value) => ApplyLiveLeadTuningToRig();

    private void SyncLeadTuningFromSettings()
    {
        var rig = _settings.Current.Rig;
        _syncingLeadTuning = true;
        LiveLeadGainPercent = rig.DopplerCatLeadGainPercent is > 0 and <= 100
            ? rig.DopplerCatLeadGainPercent
            : RigSettings.DefaultDopplerCatLeadGainPercent;
        LiveLeadMs = Math.Clamp(rig.DopplerCatLeadMs, 0, DopplerCatLead.UserLeadMsMax);
        _syncingLeadTuning = false;
    }

    private void ApplyLiveLeadTuningToRig()
    {
        if (_syncingLeadTuning)
            return;

        _settings.Current.Rig.DopplerCatLeadGainPercent = Math.Clamp(LiveLeadGainPercent, 1, 100);
        _settings.Current.Rig.DopplerCatLeadMs = Math.Clamp(LiveLeadMs, 0, DopplerCatLead.UserLeadMsMax);

        if (_lastTrackState is not null)
            ApplyFrequencyDisplay(_lastTrackState);

        LeadTuningChanged?.Invoke(this, EventArgs.Empty);
    }

    private void RequestOverlayReclamp() => OverlayLayoutChanged?.Invoke(this, EventArgs.Empty);

    partial void OnSelectedModeChanged(SatelliteTransponderMode? value)
    {
        if (_isLoadingSelection || string.IsNullOrEmpty(_currentSatelliteName))
            return;

        _rigPassbandDownlinkAdjustKHz = 0;
        _rigPassbandUplinkAdjustKHz = 0;

        if (_currentSatelliteName is not null)
        {
            ApplyOperatingStyleForSelectedMode();
            ApplyDopplerStrategyForSelectedMode();
            UpdateCtcssDisplay(restoreToneRole: GetOrCreateSelection().CtcssToneRole);
            ApplyOffsetsForSelectedMode();
            UpdateFromCurrentState();
        }

        if (value is not null)
            PersistSelection();

        OffsetsChanged?.Invoke(this, true);
        RefreshSatelliteNotice();
        RequestOverlayReclamp();
        StoreOffsetCommand.NotifyCanExecuteChanged();
        UpdateCanReportSatelliteStatus();
    }

    partial void OnReceiveOffsetKHzChanged(double value)
    {
        if (_isLoadingSelection)
            return;

        var clamped = Math.Clamp(value, OffsetMinKHz, OffsetMaxKHz);
        if (Math.Abs(value - clamped) > 0.0001)
        {
            ReceiveOffsetKHz = clamped;
            return;
        }

        OnPropertyChanged(nameof(ActiveOffsetKHz));
        ApplyOffsetEdit();
    }

    partial void OnTransmitOffsetKHzChanged(double value)
    {
        if (_isLoadingSelection)
            return;

        var clamped = Math.Clamp(value, OffsetMinKHz, OffsetMaxKHz);
        if (Math.Abs(value - clamped) > 0.0001)
        {
            TransmitOffsetKHz = clamped;
            return;
        }

        OnPropertyChanged(nameof(ActiveOffsetKHz));
        ApplyOffsetEdit();
    }

    partial void OnIsTransmitOffsetSelectedChanged(bool value)
    {
        if (_isLoadingSelection)
            return;

        OnPropertyChanged(nameof(ActiveOffsetKHz));
        OnPropertyChanged(nameof(OffsetLabelText));
        if (SelectedMode is not null)
        {
            GetOrCreateSelection().SetTransmitOffsetSelectedForMode(SelectedMode.Type, value);
            _settings.RequestSave();
        }

        RefreshFrequencyDisplay();
        OffsetsChanged?.Invoke(this, false);
    }

    /// <summary>Called when offset changes (spinner or step buttons).</summary>
    public void ApplyOffsetEdit()
    {
        RefreshFrequencyDisplay();
        OffsetsChanged?.Invoke(this, false);
    }

    /// <summary>Active offset nudge in Hz (RX or TX leg per toggle).</summary>
    public void AdjustActiveOffsetHz(int deltaHz)
    {
        ActiveOffsetKHz = Math.Clamp(ActiveOffsetKHz + deltaHz / 1000.0, OffsetMinKHz, OffsetMaxKHz);
    }

    /// <summary>Fine step for the on-screen passband tune (100 Hz on the downlink).</summary>
    public const int PassbandTuneStepHz = 100;

    /// <summary>Coarse step when Shift is held (1 kHz on the downlink).</summary>
    public const int PassbandTuneCoarseStepHz = 1000;

    [RelayCommand]
    private void NudgePassbandDown() => NudgePassbandHz(-PassbandTuneStepHz);

    [RelayCommand]
    private void NudgePassbandUp() => NudgePassbandHz(PassbandTuneStepHz);

    [RelayCommand]
    private void NudgePassbandDownCoarse() => NudgePassbandHz(-PassbandTuneCoarseStepHz);

    [RelayCommand]
    private void NudgePassbandUpCoarse() => NudgePassbandHz(PassbandTuneCoarseStepHz);

    /// <summary>Nudge the paired passband trim by a downlink delta in hertz.</summary>
    public void NudgePassbandHz(int deltaHz)
    {
        if (!ShowPassbandTuneControls || deltaHz == 0)
            return;

        ApplyOptimisticPassbandNudge(deltaHz / 1000.0);
        PassbandNudgeRequested?.Invoke(this, deltaHz / 1000.0);
    }

    /// <summary>
    /// Stop a held Left/Right key-repeat backlog and freeze the radio at the current marker.
    /// </summary>
    public void StopPassbandArrowTune()
    {
        if (!ShowPassbandTuneControls)
            return;

        PassbandTuneCancelRequested?.Invoke(this, EventArgs.Empty);
        if (PassbandState is null)
            return;

        // Commit the overlay's current satellite-frame downlink so pending steps do not keep walking.
        PassbandTuneToDownlinkRequested?.Invoke(this, PassbandState.SatelliteDownlinkKHz);
        _optimisticPassbandUntilUtc = DateTime.UtcNow.AddMilliseconds(2000);
    }

    /// <summary>
    /// Move the satellite-frame downlink marker to a frequency from a click or drag on the passband bar.
    /// Uses an absolute target (not a delta from the overlay's trim copy) so a stale UI trim cannot overshoot.
    /// </summary>
    public void TunePassbandToSatelliteDownlinkKHz(double targetDownlinkKHz)
    {
        if (!ShowPassbandTuneControls || SelectedMode is null || targetDownlinkKHz <= 0)
            return;

        var bare = DopplerFrequencyCalculator.Compute(
            SelectedMode,
            _lastRangeRateKmPerSec,
            ReceiveOffsetKHz,
            GetEffectiveTransmitOffsetKHz(),
            passbandDownlinkAdjustKHz: 0,
            passbandUplinkAdjustKHz: 0,
            DopplerStrategy);
        var neededDown = Math.Clamp(
            targetDownlinkKHz - bare.SatelliteReceiveKHz,
            -PassbandTrimMath.LimitKHz,
            PassbandTrimMath.LimitKHz);
        if (Math.Abs(neededDown - _rigPassbandDownlinkAdjustKHz) < 0.00005)
            return;

        ApplyOptimisticPassbandAbsolute(neededDown);
        PassbandTuneToDownlinkRequested?.Invoke(this, targetDownlinkKHz);
    }

    /// <summary>
    /// Move the marker and frequency readouts immediately so drag does not wait on CAT.
    /// The rig thread still applies the same delta and writes the radio when it can.
    /// </summary>
    private void ApplyOptimisticPassbandNudge(double downlinkDeltaKHz)
    {
        if (Math.Abs(downlinkDeltaKHz) < 1e-9)
            return;

        var reverse = PassbandState?.IsInverting == true
            || SelectedMode?.DopplerCorrection == DopplerCorrection.Reverse;
        (_rigPassbandDownlinkAdjustKHz, _rigPassbandUplinkAdjustKHz) = PassbandTrimMath.ApplyDownlinkNudge(
            _rigPassbandDownlinkAdjustKHz,
            _rigPassbandUplinkAdjustKHz,
            downlinkDeltaKHz,
            reverse);
        _optimisticPassbandUntilUtc = DateTime.UtcNow.AddMilliseconds(2000);
        RefreshFrequencyDisplay();
    }

    private void ApplyOptimisticPassbandAbsolute(double neededDownlinkAdjustKHz)
    {
        var reverse = PassbandState?.IsInverting == true
            || SelectedMode?.DopplerCorrection == DopplerCorrection.Reverse;
        _rigPassbandDownlinkAdjustKHz = neededDownlinkAdjustKHz;
        _rigPassbandUplinkAdjustKHz = reverse ? -neededDownlinkAdjustKHz : neededDownlinkAdjustKHz;
        _optimisticPassbandUntilUtc = DateTime.UtcNow.AddMilliseconds(2000);
        RefreshFrequencyDisplay();
    }

    /// <summary>Maps a 0–1 horizontal position on the passband bar to a tune.</summary>
    public void TunePassbandFromNormalizedBarPosition(double normalizedX)
    {
        if (PassbandState is null)
            return;

        if (!PassbandIndicatorCalculator.TryMapNormalizedPositionToDownlinkKHz(
                PassbandState, normalizedX, out var downlinkKHz))
            return;

        TunePassbandToSatelliteDownlinkKHz(downlinkKHz);
    }

    /// <summary>Receive offset nudge in Hz (applied to downlink nominal before doppler).</summary>
    public void AdjustReceiveOffsetHz(int deltaHz) => AdjustActiveOffsetHz(deltaHz);

    public string? CurrentSatelliteStorageName => _currentSatelliteName;

    public bool IsCwOffsetStorageActive => UseCwOffsetStorage();

    /// <summary>Capture the current satellite/mode TX offset (live and persisted) for one-click Undo.</summary>
    public CwTxTrimSnapshot? CaptureTxTrimSnapshot()
    {
        if (SelectedMode is null || (string.IsNullOrEmpty(_currentStorageKey) && string.IsNullOrEmpty(_currentSatelliteName)))
            return null;

        var key = _currentStorageKey ?? _currentSatelliteName;
        var modeType = SelectedMode.Type?.Trim() ?? "";
        var cw = UseCwOffsetStorage();

        var hadStored = false;
        double storedTx = 0;
        var priorRemember = true;

        if (!string.IsNullOrWhiteSpace(key)
            && _settings.Current.FrequencySelections.TryGetValue(key, out var selection))
        {
            priorRemember = selection.RememberOffsets;
            if (cw)
            {
                hadStored = selection.CwTransmitOffsetKHzByMode.TryGetValue(modeType, out storedTx);
            }
            else if (selection.ModeOffsets.TryGetValue(modeType, out var modeOffsets))
            {
                hadStored = true;
                storedTx = modeOffsets.TransmitOffsetKHz;
            }
            else if (modeType.Equals(selection.ModeType, StringComparison.OrdinalIgnoreCase)
                     && (selection.TransmitOffsetKHz != 0 || selection.ReceiveOffsetKHz != 0))
            {
                hadStored = true;
                storedTx = selection.TransmitOffsetKHz;
            }
        }

        return new CwTxTrimSnapshot(
            SatelliteStorageKey: key,
            SatelliteName: _currentSatelliteName,
            ModeType: modeType,
            UseCwOffsetStorage: cw,
            LiveTransmitOffsetKHz: TransmitOffsetKHz,
            HadStoredOffset: hadStored,
            StoredTransmitOffsetKHz: storedTx,
            PriorRememberOffsets: priorRemember);
    }

    /// <summary>
    /// Apply a CW uplink alignment TX trim immediately (updating CAT with Doppler on top)
    /// and persist it to the transponder's CW TX offset storage.
    /// </summary>
    public void ApplyAndPersistTxTrimKHz(double newTransmitOffsetKHz)
    {
        if (SelectedMode is null)
            return;

        var clamped = Math.Clamp(newTransmitOffsetKHz, OffsetMinKHz, OffsetMaxKHz);
        if (Math.Abs(TransmitOffsetKHz - clamped) > 0.00001)
            TransmitOffsetKHz = clamped;
        else
            ApplyOffsetEdit();

        var selection = GetOrCreateSelection();
        selection.RememberOffsets = true;
        selection.SetTransmitOffsetForMode(SelectedMode.Type, TransmitOffsetKHz, UseCwOffsetStorage());
        _settings.RequestSave();
    }

    /// <summary>Restore a previously captured TX trim snapshot if the same satellite and mode are still active.</summary>
    public bool TryRestoreTxTrimSnapshot(CwTxTrimSnapshot snapshot)
    {
        if (SelectedMode is null)
            return false;

        var currentKey = _currentStorageKey ?? _currentSatelliteName;
        if (!string.Equals(currentKey, snapshot.SatelliteStorageKey, StringComparison.OrdinalIgnoreCase))
            return false;
        if (!string.Equals(SelectedMode.Type?.Trim(), snapshot.ModeType, StringComparison.OrdinalIgnoreCase))
            return false;

        var clamped = Math.Clamp(snapshot.LiveTransmitOffsetKHz, OffsetMinKHz, OffsetMaxKHz);
        if (Math.Abs(TransmitOffsetKHz - clamped) > 0.00001)
            TransmitOffsetKHz = clamped;
        else
            ApplyOffsetEdit();

        var selection = GetOrCreateSelection();
        selection.RememberOffsets = snapshot.PriorRememberOffsets;
        if (snapshot.HadStoredOffset)
        {
            selection.SetTransmitOffsetForMode(snapshot.ModeType, snapshot.StoredTransmitOffsetKHz, snapshot.UseCwOffsetStorage);
        }
        else if (snapshot.UseCwOffsetStorage)
        {
            selection.CwTransmitOffsetKHzByMode.Remove(snapshot.ModeType);
        }
        else
        {
            selection.SetTransmitOffsetForMode(snapshot.ModeType, 0, cwOperatingStyle: false);
        }

        _settings.RequestSave();
        return true;
    }

    [RelayCommand(CanExecute = nameof(CanStoreOffset))]
    private void StoreOffset()
    {
        if (SelectedMode is null)
            return;

        var selection = GetOrCreateSelection();
        selection.RememberOffsets = true;
        var cw = UseCwOffsetStorage();
        if (IsTransmitOffsetSelected)
        {
            selection.SetTransmitOffsetForMode(SelectedMode.Type, TransmitOffsetKHz, cw);
            var hz = (int)Math.Round(TransmitOffsetKHz * 1000.0);
            OffsetAppliedHint = hz == 0
                ? _l.Get(cw ? "Freq.StoredOffsetClearedCwTx" : "Freq.StoredOffsetClearedTx")
                : _l.Get(cw ? "Freq.StoredOffsetCwTx" : "Freq.StoredOffsetTx", hz);
        }
        else
        {
            selection.SetReceiveOffsetForMode(SelectedMode.Type, ReceiveOffsetKHz, cw);
            var hz = (int)Math.Round(ReceiveOffsetKHz * 1000.0);
            OffsetAppliedHint = hz == 0
                ? _l.Get(cw ? "Freq.StoredOffsetClearedCw" : "Freq.StoredOffsetCleared")
                : _l.Get(cw ? "Freq.StoredOffsetCw" : "Freq.StoredOffset", hz);
        }

        _settings.RequestSave();
    }

    private bool CanStoreOffset() => HasTransponderData && SelectedMode is not null;

    partial void OnShowOperatingStyleRowChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowHeaderOperatingStyle));
        NotifyOperatingStyleSelectionChanged();
    }

    partial void OnHasTransponderDataChanged(bool value)
    {
        StoreOffsetCommand.NotifyCanExecuteChanged();
        NotifyDopplerStrategySelectionChanged();
        OnPropertyChanged(nameof(ShowOffsetLegToggle));
        OnPropertyChanged(nameof(ShowPassbandIndicator));
        OnPropertyChanged(nameof(ShowPassbandReveal));
        UpdateCollapsedSummaryText();
    }

    /// <summary>Recompute Radio/Sat frequencies from last track state and current offsets.</summary>
    public void RefreshFrequencyDisplay()
    {
        if (SelectedMode is null)
        {
            OffsetAppliedHint = "";
            return;
        }

        if (_lastTrackState is not null)
            ApplyFrequencyDisplay(_lastTrackState);
        else
            ApplyCorrectedDisplay(ComputeCorrected(_lastRangeRateKmPerSec), ComputeCorrected(_lastRangeRateKmPerSec));
        UpdateOffsetAppliedHint();
    }

    /// <summary>Main-dial passband trim from rig while tracking (updates downlink/uplink nominals).</summary>
    public void SyncRigPassbandAdjustments(double downlinkAdjustKHz, double uplinkAdjustKHz)
    {
        if (_passbandSyncSuspended)
        {
            if (Math.Abs(downlinkAdjustKHz) > 0.0001 || Math.Abs(uplinkAdjustKHz) > 0.0001)
                return;

            _passbandSyncSuspended = false;
        }

        if (Math.Abs(_rigPassbandDownlinkAdjustKHz - downlinkAdjustKHz) < 0.0001
            && Math.Abs(_rigPassbandUplinkAdjustKHz - uplinkAdjustKHz) < 0.0001)
        {
            _optimisticPassbandUntilUtc = DateTime.MinValue;
            // Moon may have been idle while satellite already held this trim; still push through.
            Moon.SyncRigPassbandAdjustments(downlinkAdjustKHz, uplinkAdjustKHz);
            return;
        }

        // On-screen tune updates the overlay first; ignore stale rig status until it catches up
        // (or the hold expires). Prevents the marker snapping back for a frame mid-click.
        if (DateTime.UtcNow < _optimisticPassbandUntilUtc)
            return;

        _rigPassbandDownlinkAdjustKHz = downlinkAdjustKHz;
        _rigPassbandUplinkAdjustKHz = uplinkAdjustKHz;
        RefreshFrequencyDisplay();
        Moon.SyncRigPassbandAdjustments(downlinkAdjustKHz, uplinkAdjustKHz);
    }

    private void ApplyCorrectedDisplay(CorrectedFrequencies snapshotCorrected, CorrectedFrequencies radioCorrected)
    {
        IsBeaconOnly = SelectedMode?.IsBeaconOnly == true;
        RadioTransmitText = IsBeaconOnly ? "—" : FrequencyDisplayFormat.FormatMHz(radioCorrected.RadioTransmitKHz);
        RadioReceiveText = FrequencyDisplayFormat.FormatMHz(radioCorrected.RadioReceiveKHz);
        RadioReceiveKHz = radioCorrected.RadioReceiveKHz;
        UpdateIfDisplay(radioCorrected);
        DownlinkDopplerKHz = snapshotCorrected.DopplerShiftKHz;
        SatelliteTransmitText = IsBeaconOnly ? "—" : FrequencyDisplayFormat.FormatMHz(snapshotCorrected.SatelliteTransmitKHz);
        SatelliteReceiveText = FrequencyDisplayFormat.FormatMHz(snapshotCorrected.SatelliteReceiveKHz);
        DopplerShiftText = FrequencyDisplayFormat.FormatDopplerKHz(snapshotCorrected.DopplerShiftKHz);
        UpdatePassbandDisplay(snapshotCorrected);
        UpdateCollapsedSummaryText(radioCorrected);
    }

    private void UpdatePassbandDisplay(CorrectedFrequencies snapshotCorrected)
    {
        var previousShow = ShowPassbandIndicator;
        var previousReveal = ShowPassbandReveal;
        var state = PassbandIndicatorCalculator.Build(
            _currentEntry,
            SelectedMode,
            AvailableModes,
            snapshotCorrected.SatelliteReceiveKHz,
            snapshotCorrected.IsBeaconOnly ? null : snapshotCorrected.SatelliteTransmitKHz);

        PassbandState = state;
        if (state is null)
        {
            ClearPassbandText();
            if (previousShow || previousReveal)
                RequestOverlayReclamp();
            return;
        }

        var widthStr = FormatPassbandWidth(state.WidthKHz, out var widthUnit);
        var invLabel = _l.Get(state.IsInverting ? "Freq.PassbandInv" : "Freq.PassbandNor");
        PassbandBadgeText = $"{widthStr} {widthUnit} · {invLabel}";

        var centreOffset = state.OffsetFromCentreKHz.ToString("+0.0;-0.0;0.0", System.Globalization.CultureInfo.InvariantCulture);
        PassbandStatusText = state.Zone switch
        {
            PassbandZone.OutOfBand when state.OutOfBandDeltaKHz < 0 =>
                _l.Get("Freq.PassbandOutBelow", Math.Abs(state.OutOfBandDeltaKHz).ToString("F1", System.Globalization.CultureInfo.InvariantCulture)),
            PassbandZone.OutOfBand =>
                _l.Get("Freq.PassbandOutAbove", Math.Abs(state.OutOfBandDeltaKHz).ToString("F1", System.Globalization.CultureInfo.InvariantCulture)),
            PassbandZone.NearEdge => _l.Get("Freq.PassbandNearEdge", centreOffset),
            _ => _l.Get("Freq.PassbandInBand", centreOffset)
        };

        var dlCentre = (state.DownlinkMinKHz + state.DownlinkMaxKHz) / 2.0;
        PassbandDownlinkLeftText = $"↓ {FrequencyDisplayFormat.FormatMHzCompact(state.DownlinkMinKHz)}";
        PassbandDownlinkCentreText = FrequencyDisplayFormat.FormatMHzCompact(dlCentre);
        PassbandDownlinkRightText = $"{FrequencyDisplayFormat.FormatMHzCompact(state.DownlinkMaxKHz)} ↓";

        if (state.UplinkMinKHz is > 0 && state.UplinkMaxKHz is > 0)
        {
            var ulMin = state.UplinkMinKHz.Value;
            var ulMax = state.UplinkMaxKHz.Value;
            var ulCentre = (ulMin + ulMax) / 2.0;
            var leftFreq = state.IsInverting ? ulMax : ulMin;
            var rightFreq = state.IsInverting ? ulMin : ulMax;
            ShowPassbandUplinkScale = true;
            PassbandUplinkLeftText = $"↑ {FrequencyDisplayFormat.FormatMHzCompact(leftFreq)}";
            PassbandUplinkCentreText = FrequencyDisplayFormat.FormatMHzCompact(ulCentre);
            PassbandUplinkRightText = $"{FrequencyDisplayFormat.FormatMHzCompact(rightFreq)} ↑";
        }
        else
        {
            ShowPassbandUplinkScale = false;
            PassbandUplinkLeftText = "";
            PassbandUplinkCentreText = "";
            PassbandUplinkRightText = "";
        }

        if (previousShow != ShowPassbandIndicator || previousReveal != ShowPassbandReveal)
            RequestOverlayReclamp();
    }

    /// <summary>Widths of 1 MHz and above are labelled in MHz. Narrower bands stay in kHz.</summary>
    private static string FormatPassbandWidth(double widthKHz, out string unit)
    {
        var invariant = System.Globalization.CultureInfo.InvariantCulture;
        if (widthKHz >= 1000)
        {
            unit = "MHz";
            var mhz = widthKHz / 1000.0;
            return Math.Abs(mhz % 1) < 0.05 ? mhz.ToString("F0", invariant) : mhz.ToString("F1", invariant);
        }

        unit = "kHz";
        return Math.Abs(widthKHz % 1) < 0.05
            ? widthKHz.ToString("F0", invariant)
            : widthKHz.ToString("F1", invariant);
    }

    private void ClearPassbandText()
    {
        PassbandBadgeText = "";
        PassbandStatusText = "";
        ShowPassbandUplinkScale = false;
        PassbandUplinkLeftText = "";
        PassbandUplinkCentreText = "";
        PassbandUplinkRightText = "";
        PassbandDownlinkLeftText = "";
        PassbandDownlinkCentreText = "";
        PassbandDownlinkRightText = "";
    }

    private void UpdateCollapsedSummaryText(CorrectedFrequencies? corrected = null)
    {
        if (IsMoonMode)
        {
            CollapsedSummaryText = Moon.CollapsedSummaryText;
            return;
        }

        if (!HasTransponderData || SelectedMode is null)
        {
            CollapsedSummaryText = _currentNoradId is null
                ? _l.Get("Freq.SelectSatellite")
                : _l.Get("Freq.CollapsedNoTransponder", SatelliteName);
            return;
        }

        var mode = SelectedMode.DisplayLabel;
        if (IsCwUplink && ShowOperatingStyleRow)
            mode += _l.Get("Freq.CwSuffix");

        if (corrected is null)
        {
            CollapsedSummaryText = SatelliteName;
            return;
        }

        if (IsBeaconOnly)
        {
            CollapsedSummaryText =
                $"{SatelliteName} · {mode} · {FrequencyDisplayFormat.FormatMHzCompact(corrected.RadioReceiveKHz)}";
            return;
        }

        CollapsedSummaryText =
            $"{SatelliteName} · {mode} · {FrequencyDisplayFormat.FormatMHzCompact(corrected.RadioTransmitKHz)} / {FrequencyDisplayFormat.FormatMHzCompact(corrected.RadioReceiveKHz)}";
    }

    private void UpdateOffsetAppliedHint()
    {
        if (SelectedMode is null)
        {
            OffsetAppliedHint = "";
            return;
        }

        var isRev = SelectedMode.DopplerCorrection == DopplerCorrection.Reverse;
        var hasRx = Math.Abs(ReceiveOffsetKHz) > 0.0001;
        var hasTx = !IsBeaconOnly && Math.Abs(TransmitOffsetKHz) > 0.0001;

        if (hasRx && hasTx)
        {
            var rxOffset = $"{ReceiveOffsetKHz:+0.000;-0.000;0} kHz";
            var txOffset = $"{TransmitOffsetKHz:+0.000;-0.000;0} kHz";
            OffsetAppliedHint = isRev
                ? _l.Get("Freq.OffsetOnBothLegsRev", rxOffset, txOffset)
                : _l.Get("Freq.OffsetOnBothLegs", rxOffset, txOffset);
            return;
        }

        if (hasRx)
        {
            var offset = $"{ReceiveOffsetKHz:+0.000;-0.000;0} kHz";
            OffsetAppliedHint = isRev
                ? _l.Get("Freq.OffsetOnDownlinkTuneUplink", offset)
                : _l.Get("Freq.OffsetOnDownlink", offset);
            return;
        }

        if (hasTx)
        {
            var offset = $"{TransmitOffsetKHz:+0.000;-0.000;0} kHz";
            OffsetAppliedHint = isRev
                ? _l.Get("Freq.OffsetOnUplinkTuneDownlink", offset)
                : _l.Get("Freq.OffsetOnUplink", offset);
            return;
        }

        var offsetHint = isRev
            ? _l.Get("Freq.DownlinkOnlyTuneUplink")
            : _l.Get("Freq.OffsetsDownlinkOnly");

        OffsetAppliedHint = DopplerStrategy switch
        {
            DopplerStrategy.DownlinkOnly => _l.Get("Freq.TxFixedOffsetHint", offsetHint),
            DopplerStrategy.UplinkOnly => _l.Get("Freq.RxFixedOffsetHint", offsetHint),
            _ => offsetHint
        };
    }

    partial void OnSelectedCtcssToneChanged(CtcssToneOption? value)
    {
        if (_isLoadingSelection)
            return;

        UpdateCtcssHint();
        PersistSelection();
        CtcssChanged?.Invoke(this, EventArgs.Empty);
        RequestOverlayReclamp();
    }

    private void LoadModesForSatellite(string name, string? noradId = null)
    {
        _isLoadingSelection = true;
        try
        {
            AvailableModes.Clear();
            SelectedMode = null;
            var entry = _database.TryGetEntry(name, noradId);
            _currentEntry = entry;
            if (entry is null || entry.Modes.Count == 0)
            {
                HasTransponderData = false;
                ClearFrequencyDisplay();
                return;
            }

            foreach (var mode in entry.Modes)
                AvailableModes.Add(mode);

            var selection = GetOrCreateSelection();
            SelectedMode = ResolveSelectedMode(selection);
            ApplyOperatingStyleForSelectedMode();
            ApplyDopplerStrategyForSelectedMode();
            ApplyOffsetsForSelectedMode();
            UpdateCtcssDisplay(restoreToneRole: selection.CtcssToneRole);
        }
        finally
        {
            _isLoadingSelection = false;
            RequestOverlayReclamp();
            CommunityStatusContextChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private SatelliteTransponderMode? ResolveSelectedMode(SatelliteFrequencySelection selection)
    {
        if (AvailableModes.Count == 0)
            return null;

        if (!string.IsNullOrWhiteSpace(selection.ModeType))
        {
            var byType = AvailableModes.FirstOrDefault(m =>
                m.Type.Equals(selection.ModeType, StringComparison.OrdinalIgnoreCase));
            if (byType is not null)
                return byType;
        }

        if (selection.ModeIndex >= 0 && selection.ModeIndex < AvailableModes.Count)
            return AvailableModes[selection.ModeIndex];

        return AvailableModes[0];
    }

    private SatelliteFrequencySelection GetOrCreateSelection()
    {
        var key = _currentStorageKey ?? _currentSatelliteName ?? "";
        if (string.IsNullOrWhiteSpace(key))
            return new SatelliteFrequencySelection();

        if (_settings.Current.FrequencySelections.TryGetValue(key, out var existing))
            return existing;

        var created = new SatelliteFrequencySelection();
        _settings.Current.FrequencySelections[key] = created;
        return created;
    }

    private string ResolveStorageKey(string tleName, string? noradId = null)
    {
        var entry = _database.TryGetEntry(tleName, noradId);
        return entry?.Name ?? tleName.Trim();
    }

    private static OperatingStyleOffsets StoredOffsets(SatelliteFrequencySelection selection, string type, bool cw) =>
        new(selection.GetReceiveOffsetForMode(type, cw), selection.GetTransmitOffsetForMode(type, cw));

    private void ApplyOffsetsForSelectedMode(OperatingStyleOffsets? carried = null)
    {
        if (SelectedMode is null)
            return;

        _isLoadingSelection = true;
        try
        {
            var selection = GetOrCreateSelection();
            var offsets = carried ?? StoredOffsets(selection, SelectedMode.Type, UseCwOffsetStorage());
            ReceiveOffsetKHz = offsets.RxKHz;
            TransmitOffsetKHz = offsets.TxKHz;
            IsTransmitOffsetSelected = !IsBeaconOnly
                && selection.GetTransmitOffsetSelectedForMode(SelectedMode.Type);
            OnPropertyChanged(nameof(ActiveOffsetKHz));
            OnPropertyChanged(nameof(OffsetLabelText));
            OnPropertyChanged(nameof(ShowOffsetLegToggle));
        }
        finally
        {
            _isLoadingSelection = false;
        }
    }

    private void PersistSelection()
    {
        if (string.IsNullOrEmpty(_currentStorageKey) && string.IsNullOrEmpty(_currentSatelliteName))
            return;
        if (SelectedMode is null)
            return;

        var selection = GetOrCreateSelection();
        selection.ModeType = SelectedMode.Type;
        selection.ModeIndex = AvailableModes.IndexOf(SelectedMode);
        if (selection.ModeIndex < 0)
            selection.ModeIndex = 0;
        if (SelectedCtcssTone is not null)
            selection.CtcssToneRole = SelectedCtcssTone.Role;
        if (SelectedMode is not null)
            selection.SetCwUplinkForMode(SelectedMode.Type, IsCwUplink);

        _settings.RequestSave();
    }

    private void PersistDopplerStrategy()
    {
        if (string.IsNullOrEmpty(_currentStorageKey) && string.IsNullOrEmpty(_currentSatelliteName))
            return;
        if (SelectedMode is null || SelectedMode.IsBeaconOnly)
            return;

        GetOrCreateSelection().SetDopplerStrategyForMode(SelectedMode.Type, DopplerStrategy);
        _settings.RequestSave();
    }

    partial void OnDopplerStrategyChanged(DopplerStrategy value)
    {
        if (_isLoadingSelection)
            return;

        UpdateDopplerStrategyHint();
        NotifyDopplerStrategySelectionChanged();
        PersistDopplerStrategy();
        RefreshFrequencyDisplay();
        OffsetsChanged?.Invoke(this, false);
        RequestOverlayReclamp();
    }

    partial void OnIsBeaconOnlyChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowDopplerStrategyRow));
        OnPropertyChanged(nameof(ShowOffsetLegToggle));
        NotifyDopplerStrategySelectionChanged();
        if (value && IsTransmitOffsetSelected)
            IsTransmitOffsetSelected = false;
    }

    private void ApplyOperatingStyle(bool cwUplink, OperatingStyleOffsets? carried)
    {
        if (!ShowOperatingStyleRow || IsCwUplink == cwUplink)
            return;

        IsCwUplink = cwUplink;
        UpdateOperatingStyleHint();
        NotifyOperatingStyleSelectionChanged();
        ApplyOffsetsForSelectedMode(carried);
        PersistSelection();
        RefreshFrequencyDisplay();
        OffsetsChanged?.Invoke(this, true);
        RequestOverlayReclamp();
    }

    private bool UseCwOffsetStorage() =>
        ShowOperatingStyleRow && IsCwUplink;

    private bool UseCwReceiveOffsetStorage() => UseCwOffsetStorage();

    private void ApplyOperatingStyleForSelectedMode()
    {
        if (SelectedMode is null)
        {
            ShowOperatingStyleRow = false;
            OperatingStyleHint = "";
            _isLoadingSelection = true;
            try
            {
                IsCwUplink = false;
            }
            finally
            {
                _isLoadingSelection = false;
            }

            return;
        }

        var show = TransponderOperatingModes.SupportsCwUplinkToggle(SelectedMode);
        ShowOperatingStyleRow = show;

        _isLoadingSelection = true;
        try
        {
            IsCwUplink = show && GetOrCreateSelection().GetCwUplinkForMode(SelectedMode.Type);
        }
        finally
        {
            _isLoadingSelection = false;
        }

        UpdateOperatingStyleHint();
        NotifyOperatingStyleSelectionChanged();
    }

    private void NotifyOperatingStyleSelectionChanged()
    {
        OnPropertyChanged(nameof(IsVoiceOperatingStyleSelected));
        OnPropertyChanged(nameof(IsCwOperatingStyleSelected));
    }

    private void ApplyDopplerStrategyForSelectedMode()
    {
        _isLoadingSelection = true;
        try
        {
            DopplerStrategy = SelectedMode is null || SelectedMode.IsBeaconOnly
                ? DopplerStrategy.Full
                : GetOrCreateSelection().GetDopplerStrategyForMode(SelectedMode.Type);
        }
        finally
        {
            _isLoadingSelection = false;
        }

        UpdateDopplerStrategyHint();
        NotifyDopplerStrategySelectionChanged();
    }

    private void NotifyDopplerStrategySelectionChanged()
    {
        OnPropertyChanged(nameof(ShowDopplerStrategyRow));
        OnPropertyChanged(nameof(IsFullDopplerSelected));
        OnPropertyChanged(nameof(IsTxFixedDopplerSelected));
        OnPropertyChanged(nameof(IsRxFixedDopplerSelected));
    }

    private void UpdateDopplerStrategyHint() =>
        DopplerStrategyHint = DopplerStrategy switch
        {
            DopplerStrategy.DownlinkOnly => _l.Get("Freq.DopplerTxFixedHint"),
            DopplerStrategy.UplinkOnly => _l.Get("Freq.DopplerRxFixedHint"),
            _ => _l.Get("Freq.DopplerFullHint")
        };

    private void UpdateOperatingStyleHint()
    {
        OperatingStyleHint = IsCwUplink && ShowOperatingStyleRow
            ? CwKeepSidebandDownlink
                ? _l.Get("Freq.OperatingCwSideband")
                : _l.Get("Freq.OperatingCwBoth")
            : ShowOperatingStyleRow
                ? _l.Get("Freq.OperatingVoice")
                : "";
    }

    private void UpdateFromCurrentState() => RefreshFrequencyDisplay();

    private void UpdateCtcssDisplay(string? restoreToneRole = null)
    {
        CtcssToneOptions.Clear();
        SelectedCtcssTone = null;

        if (SelectedMode is null || !SelectedMode.HasAnyCtcss)
        {
            ShowCtcssRow = false;
            ShowCtcssSelector = false;
            ShowCtcssStatic = false;
            SelectedCtcssText = "";
            CtcssHintText = "";
            ShowCtcssHint = false;
            return;
        }

        ShowCtcssRow = true;

        if (SelectedMode.HasCtcss && SelectedMode.HasCtcssArm)
        {
            var access = new CtcssToneOption("access", _l.Get("Freq.CtcssAccess"), SelectedMode.CtcssHz!.Value);
            var arm = new CtcssToneOption("arm", _l.Get("Freq.CtcssArm"), SelectedMode.CtcssArmHz!.Value);
            CtcssToneOptions.Add(access);
            CtcssToneOptions.Add(arm);

            ShowCtcssSelector = true;
            ShowCtcssStatic = false;
            SelectedCtcssText = "";

            var role = restoreToneRole ?? GetOrCreateSelection().CtcssToneRole;
            SelectedCtcssTone = role.Equals("arm", StringComparison.OrdinalIgnoreCase) ? arm : access;
        }
        else
        {
            ShowCtcssSelector = false;
            ShowCtcssStatic = true;
            SelectedCtcssText = SelectedMode.HasCtcss
                ? SelectedMode.CtcssAccessDisplay
                : SelectedMode.CtcssArmDisplay;
        }

        UpdateCtcssHint();
    }

    private void UpdateCtcssHint()
    {
        if (SelectedMode is null || !SelectedMode.HasAnyCtcss)
        {
            CtcssHintText = "";
            ShowCtcssHint = false;
            return;
        }

        var armSelected = SelectedCtcssTone?.Role.Equals("arm", StringComparison.OrdinalIgnoreCase) == true
            || (!ShowCtcssSelector && SelectedMode.HasCtcssArm && !SelectedMode.HasCtcss);

        CtcssHintText = armSelected ? SelectedMode.CtcssHintLine : "";
        ShowCtcssHint = !string.IsNullOrEmpty(CtcssHintText);
    }

    private void ClearFrequencyDisplay()
    {
        RadioTransmitText = "—";
        RadioReceiveText = "—";
        RadioReceiveKHz = null;
        UpdateIfDisplay(null);
        DownlinkDopplerKHz = null;
        SatelliteTransmitText = "—";
        SatelliteReceiveText = "—";
        DopplerShiftText = "";
        PassbandState = null;
        ClearPassbandText();
        ShowDopplerLeadIndicator = false;
        IsDopplerLeadActive = false;
        _dopplerLeadActiveLatched = false;
        IsBeaconOnly = false;
        ShowCtcssRow = false;
        ShowCtcssSelector = false;
        ShowCtcssStatic = false;
        SelectedCtcssText = "";
        CtcssToneOptions.Clear();
        SelectedCtcssTone = null;
        CtcssHintText = "";
        ShowCtcssHint = false;
        ShowOperatingStyleRow = false;
        IsCwUplink = false;
        OperatingStyleHint = "";
        DopplerStrategy = DopplerStrategy.Full;
        DopplerStrategyHint = "";
        ReceiveOffsetKHz = 0;
        TransmitOffsetKHz = 0;
        IsTransmitOffsetSelected = false;
        OffsetAppliedHint = "";
        NotifyDopplerStrategySelectionChanged();
        UpdateCollapsedSummaryText();
    }
}
