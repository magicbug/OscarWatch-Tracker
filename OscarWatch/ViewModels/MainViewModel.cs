using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Net;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using OscarWatch.Core.Display;
using OscarWatch.Core.Eme;
using OscarWatch.Core.Ft4;
using OscarWatch.Core.Hardware;
using OscarWatch.Core.Models;
using OscarWatch.Core.Radio;
using OscarWatch.Core.Rotator;
using OscarWatch.Core.Orbit;
using OscarWatch.Core.Recording;
using OscarWatch.Core.Services;
using OscarWatch.Controls;
using OscarWatch.Theme;
using OscarWatch.Diagnostics;
using OscarWatch.Cw;
using OscarWatch.Ft4;
using OscarWatch.Hardware;
using OscarWatch.Help;
using OscarWatch.Localization;
using OscarWatch.Orbit;
using OscarWatch.Services;
using OscarWatch.Views;
using Serilog;

namespace OscarWatch.ViewModels;

public partial class MainViewModel : ViewModelBase, OscarWatch.Core.RemoteLink.IRemoteStationSelector
{
    private static readonly ILogger Log = Serilog.Log.ForContext<MainViewModel>();
    private readonly ISettingsService _settings;
    private readonly ISettingsProfileService? _profiles;
    private readonly DualRadioLegSwapState _dualRadioLegSwap;
    private bool _settingsWindowOpen;
    private SettingsWindow? _openSettingsWindow;
    private readonly ITleService _tleService;
    private readonly TrackingOrchestrator _tracking;
    private readonly ILiveTrackingService _liveTracking;
    private readonly ISpeechService _speech;
    private readonly IAlertSoundService _alertSound;
    private readonly RisingPassAnnouncer _passAnnouncer;
    private readonly ScheduledPassReminder _scheduledPassReminder;
    private readonly PassRecordingCoordinator _passRecordingCoordinator;
    private readonly IAudioRecordingService _recording;
    private readonly IRecordingTaskScheduler _recordingTasks;
    private readonly Ft4ModemService _ft4Modem;
    private readonly IRotatorController _rotator;
    private readonly IRigController _rig;
    private PttSessionMarker? _frequencyPanelPttMarker;
    private DateTime _frequencyPanelPttKeyedAtUtc;
    private string? _frequencyPanelPttContext;
    private static readonly TimeSpan FrequencyPanelSameBandHold = TimeSpan.FromSeconds(4);
    private readonly IGpsService _gps;
    private readonly ICloudlogRadioSyncService _cloudlog;
    private readonly ICloudlogLookupService _cloudlogLookup;
    private readonly ISatelliteLinkBroadcastService _satelliteLink;
    private readonly IRemoteLinkService? _remoteLink;
    private readonly IRemoteVoiceService? _remoteVoice;
    private readonly IWsjtxUdpBroadcastService _wsjtxUdp;
    private readonly IDxKeeperForwardService _dxKeeper;
    private readonly IN3fjpForwardService _n3fjp;
    private readonly ISatelliteDatabaseSyncService _transponderDatabaseSync;
    private readonly IGitHubReleaseService _githubRelease;
    private readonly IHamsAtRovesService _hamsAtRoves;
    private readonly ISatelliteStatusReportService _satelliteStatus;
    private readonly ISatelliteDatabaseService _satelliteDatabase;
    private readonly ILocalizationService _l;
    private readonly LiveTrackerSnapshotProvider _trackerSnapshot;
    private readonly CwKeyerService? _cwKeyer;
    private readonly CwUplinkAlignService? _cwUplinkAlign;
    private readonly DispatcherTimer _timer;
    private DispatcherTimer? _appUpdateCheckTimer;
    private DispatcherTimer? _satelliteStatusRefreshTimer;
    private SatelliteCommunityCatalog? _communityStatusCatalog;
    private DateTime _communityStatusFetchedAtUtc;
    private bool _communityStatusFeatureUnavailable;
    private bool _communityStatusFetchInFlight;
    private DateTime _communityStatusLastWarnUtc = DateTime.MinValue;
    private static readonly TimeSpan AppUpdateCheckInterval = TimeSpan.FromHours(24);
    private string? _lastCloudlogErrorShown;
    private string? _recordingPassNoradId;
    private DateTime? _recordingPassAosUtc;
    private DateTime? _recordingStartedUtc;
    private string? _recordingTransmitterPassKey;
    private bool _isManualRecording;
    private string _activeRecordingSatelliteName = "";
    private DateTime? _recordingUiStartedUtc;
    private DateTime _lastGpsStationPersistUtc = DateTime.MinValue;

    public FrequencyOverlayViewModel Frequencies { get; }
    public DxStationOverlayViewModel DxStation { get; }
    private DispatcherTimer? _tleRefreshTimer;
    private DispatcherTimer? _passListRefreshTimer;
    private DispatcherTimer? _hamsAtRefreshTimer;
    private DispatcherTimer? _liveDisplayTimer;
    private static readonly TimeSpan PassListRefreshInterval = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan LiveDisplayInterval = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan ImminentPassWindow = TimeSpan.FromMinutes(15);
    public const double MapTimeOffsetMinMinutes = -120;
    public const double MapTimeOffsetMaxMinutes = 120;
    private const double MapTimeOffsetStepMinutes = 5;
    private const double MapTimeOffsetLargeStepMinutes = 15;
    private const string SupportUrl = "https://oscarwatch.org/support";
    /// <summary>Coalesce spinner clicks into one CAT write after the user pauses.</summary>

    [ObservableProperty]
    private string _statusText = "";

    [ObservableProperty]
    private string _utcClock = "";

    [ObservableProperty]
    private string _selectedSatelliteName = "—";

    [ObservableProperty]
    private string _azimuthText = "—";

    [ObservableProperty]
    private string _elevationText = "—";

    [ObservableProperty]
    private string _rangeText = "—";

    [ObservableProperty]
    private string _altitudeText = "—";

    [ObservableProperty]
    private bool _showHorizonBadge;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HorizonStatusText))]
    private bool _isSelectedAboveHorizon;

    public string HorizonStatusText => IsSelectedAboveHorizon
        ? "Above horizon"
        : "Below horizon";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSatelliteInEclipse))]
    private bool _showSunlightStatus;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSatelliteInEclipse))]
    private bool _isSatelliteSunlit;

    public bool IsSatelliteInEclipse => ShowSunlightStatus && !IsSatelliteSunlit;

    [ObservableProperty]
    private string _nextPassText = "—";

    [ObservableProperty]
    private string _nextPassCountdownCompactText = "—";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowNextPassTimeRange))]
    private string _nextPassTimeRangeText = "";

    public bool ShowNextPassTimeRange => !string.IsNullOrWhiteSpace(NextPassTimeRangeText);

    [ObservableProperty]
    private bool _showSatelliteNotice;

    [ObservableProperty]
    private string _satelliteNoticeText = "";

    [ObservableProperty]
    private bool _showRotatorStatus;

    [ObservableProperty]
    private string _rotatorAzimuthText = "—";

    [ObservableProperty]
    private string _rotatorElevationText = "—";

    [ObservableProperty]
    private bool _showRotatorElevation = true;

    [ObservableProperty]
    private string _rotatorLinkStatusText = "";

    [ObservableProperty]
    private bool _showRotatorLinkStatus;

    [ObservableProperty]
    private bool _isRotatorEndStopHeld;

    [ObservableProperty]
    private bool _isRotatorEndStopReversing;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ParkRotatorCommand))]
    [NotifyPropertyChangedFor(nameof(RotatorParkButtonText))]
    private bool _isRotatorParked;

    public string RotatorParkButtonText => IsRotatorParked
        ? _l.Get("Main.Rotator.Parked")
        : _l.Get("Main.Rotator.Park");

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ParkRotatorCommand))]
    [NotifyCanExecuteChangedFor(nameof(StopRotatorCommand))]
    [NotifyCanExecuteChangedFor(nameof(ResumeRotatorTrackingCommand))]
    private bool _canParkRotator;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StopRotatorCommand))]
    private bool _canStopRotator;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ResumeRotatorTrackingCommand))]
    private bool _isRotatorTrackingHeld;

    [ObservableProperty]
    private bool _isKeyholeAvoidanceActive;

    [ObservableProperty]
    private bool _isPrePositioning;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowRotatorStateBadge))]
    private string _rotatorStateBadgeText = "";

    [ObservableProperty]
    private bool _isRotatorStateActive;

    public bool ShowRotatorStateBadge => !string.IsNullOrWhiteSpace(RotatorStateBadgeText);

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ParkRotatorCommand))]
    [NotifyPropertyChangedFor(nameof(StandbyButtonText))]
    [NotifyPropertyChangedFor(nameof(StandbyButtonToolTip))]
    [NotifyPropertyChangedFor(nameof(SidebarModeTitle))]
    [NotifyPropertyChangedFor(nameof(ShowRotatorMenuItem))]
    [NotifyCanExecuteChangedFor(nameof(ToggleRigCatPauseCommand))]
    [NotifyCanExecuteChangedFor(nameof(OpenRotatorManualCommand))]
    private bool _isStandby;

    public string StandbyButtonText => IsStandby
        ? _l.Get("Main.Standby.Resume")
        : _l.Get("Main.Standby.Pause");

    public string StandbyButtonToolTip => IsStandby
        ? _l.Get("Main.Standby.ResumeTip")
        : _l.Get("Main.Standby.PauseTip");

    public string SidebarModeTitle => IsStandby
        ? _l.Get("Main.Standby.Pause")
        : _l.Get("Main.Live");

    public bool ShowRotatorMenuItem => IsStandby && _settings.Current.Rotator.Enabled;

    public bool ShowSetupWizardMenuItem =>
#if DEBUG
        true;
#else
        false;
#endif

    [ObservableProperty]
    private bool _isPassRecordingActive;

    [ObservableProperty]
    private bool _isRecordingToggleBusy;

    [ObservableProperty]
    private bool _showRecordingNoDeviceNotice;

    [ObservableProperty]
    private string _recordingButtonText = "Rec";

    [ObservableProperty]
    private string _recordingButtonToolTip = "";

    [ObservableProperty]
    private string _recordingBannerTitle = "";

    [ObservableProperty]
    private string _recordingBannerDetail = "";

    [ObservableProperty]
    private string _recordingFormatBadge = "WAV";

    private bool? _rigCatPausedBeforeStandby;
    private bool _suppressCatPausePersist;
    private int _hardwareShutdownStarted;

    [ObservableProperty]
    private bool _showRigStatus;

    [ObservableProperty]
    private string _rigStatusText = "—";

    [ObservableProperty]
    private string _rigReceiveText = "—";

    [ObservableProperty]
    private string _rigTransmitText = "—";

    [ObservableProperty]
    private bool _isRigConnectedAndTracking;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RigCatPauseButtonText))]
    [NotifyPropertyChangedFor(nameof(RigCatPauseToolTip))]
    private bool _rigCatPaused;

    public string RigCatPauseButtonText => RigCatPaused
        ? _l.Get("Main.Radio.CatResume")
        : _l.Get("Main.Radio.CatPause");

    public string RigCatPauseToolTip => RigCatPaused
        ? _l.Get("Main.Radio.CatResume")
        : _l.Get("Main.Radio.CatPauseTip");

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ToggleRigCatPauseCommand))]
    private bool _showComPortConflict;

    [ObservableProperty]
    private string _comPortConflictText = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(GpsNoFix))]
    [NotifyPropertyChangedFor(nameof(GpsTimeInactive))]
    private bool _showGpsStatus;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(GpsNoFix))]
    private bool _gpsHasFix;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(GpsTimeInactive))]
    private bool _showGpsTimeStatus;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(GpsTimeInactive))]
    private bool _gpsTimeActive;

    [ObservableProperty]
    private string _gpsStatusText = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowSatelliteLinkOk))]
    [NotifyPropertyChangedFor(nameof(ShowSatelliteLinkWaiting))]
    [NotifyPropertyChangedFor(nameof(ShowSatelliteLinkError))]
    private bool _showSatelliteLinkStatus;

    [ObservableProperty]
    private string _satelliteLinkStatusText = "";

    [ObservableProperty]
    private string _satelliteLinkStatusTooltip = "";

    [ObservableProperty]
    private bool _showSatelliteLinkOk;

    [ObservableProperty]
    private bool _showSatelliteLinkWaiting;

    [ObservableProperty]
    private bool _showSatelliteLinkError;

    [ObservableProperty]
    private string _remoteLinkStatusText = "";

    [ObservableProperty]
    private string _remoteLinkStatusTooltip = "";

    [ObservableProperty]
    private bool _showRemoteLinkOk;

    [ObservableProperty]
    private bool _showRemoteLinkWaiting;

    [ObservableProperty]
    private bool _showRemoteLinkError;

    public bool GpsNoFix => ShowGpsStatus && !GpsHasFix;

    [ObservableProperty]
    private bool _showProfileSwitcher;

    [ObservableProperty]
    private string _windowTitle = "OscarWatch";

    [ObservableProperty]
    private string _profileStatusText = "";

    public bool GpsTimeInactive => ShowGpsTimeStatus && !GpsTimeActive;

    [ObservableProperty]
    private bool _soloFocusedSatellite;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(OpenFt4Command))]
    [NotifyCanExecuteChangedFor(nameof(OpenFt8Command))]
    private string? _focusedNoradId;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AutoPassTrackingToolTip))]
    private bool _isAutoPassTracking;

    private bool _autoPassApplyingFocus;
    private DateTime? _autoPassHoldUntilUtc;
    private bool _autoPassHoldWithoutPass;
    private string? _autoPassHoldNoradId;

    public string AutoPassTrackingToolTip
    {
        get
        {
            if (!IsAutoPassTracking)
                return _l.Get("Main.Passes.Auto.Tip");
            if (AutoPassTracker.IsHoldActive(DateTime.UtcNow, _autoPassHoldUntilUtc, _autoPassHoldWithoutPass))
                return _l.Get("Main.Passes.Auto.TipHold");
            return _l.Get("Main.Passes.Auto.TipOn");
        }
    }

    private string? _ts2000SatlWarningPassKey;

    /// <summary>Last pass identity pushed to the rotator (<c>NoradId|AosUtc</c> ticks).</summary>
    private string? _rotatorActivePassKey;
    private RotatorManualViewModel? _openManualRotator;

    public ObservableCollection<IPassListItem> Passes { get; } = [];
    private IReadOnlyList<PassInfo> _remoteLinkPasses = [];

    [ObservableProperty]
    private IReadOnlyList<PassInfo>? _timelinePasses;

    [ObservableProperty]
    private bool _displayTimesInUtc;

    [ObservableProperty]
    private bool _use24HourClock;

    [ObservableProperty]
    private IPassListItem? _selectedListItem;
    [ObservableProperty]
    private IReadOnlyList<SatelliteTrackState> _liveStates = [];

    [ObservableProperty]
    private GroundStation _groundStation = new();

    [ObservableProperty]
    private double _minimumElevationDeg = 5;

    [ObservableProperty]
    private IReadOnlyList<SkyPlotPathPoint> _skyPlotPassPath = [];

    [ObservableProperty]
    private double? _skyPlotRotatorAzimuthDeg;

    [ObservableProperty]
    private double? _skyPlotRotatorElevationDeg;

    [ObservableProperty]
    private bool _showFootprintMotionArrows = true;

    [ObservableProperty]
    private int _footprintFillOpacityPercent = FootprintAppearance.DefaultFillOpacityPercent;

    [ObservableProperty]
    private int _footprintRingOpacityPercent = FootprintAppearance.DefaultRingOpacityPercent;

    [ObservableProperty]
    private bool _footprintUseCustomOutlineColour;

    [ObservableProperty]
    private string _footprintOutlineColour = FootprintAppearance.DefaultOutlineColour;

    [ObservableProperty]
    private bool _showGreylineOverlay;

    [ObservableProperty]
    private bool _showMoonOnMap;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LiveTargetCardLabel))]
    private bool _isMoonMode;

    [ObservableProperty]
    private string _moonPhaseSummaryText = "";

    [ObservableProperty]
    private GeoCoordinate? _moonDxCoordinate;

    [ObservableProperty]
    private string _moonDxLocatorLabel = "";

    [ObservableProperty]
    private double? _moonSkyAzimuthDeg;

    [ObservableProperty]
    private double? _moonSkyElevationDeg;

    [ObservableProperty]
    private IReadOnlyList<SkyPlotPathPoint> _moonSkyArcPoints = [];

    private DateTime _moonSkyArcComputedUtc = DateTime.MinValue;
    private string _moonSkyArcKey = "";
    private int _moonSkyArcGeneration;
    private CancellationTokenSource? _moonSkyArcCts;
    private bool _suppressMoonFocusExit;
    private bool _restoringPassListSelection;
    private SatelliteRadioEntry? _lastMainNoticeEntry;
    private DateTime _lastMainNoticeUtcDate = DateTime.MinValue;

    public string LiveTargetCardLabel => IsMoonMode ? _l.Get("Body.Moon") : _l.Get("Main.Satellite");

    [ObservableProperty]
    private bool _showMultiTrackOverlay = true;

    [ObservableProperty]
    private DateTime _mapDisplayUtc = DateTime.UtcNow;

    /// <summary>Effective longitude at mid-map (0 = Greenwich). Bound to the world map control.</summary>
    [ObservableProperty]
    private double _mapCentreLongitude;

    [ObservableProperty]
    private MapCentreMode _mapCentreMode = MapCentreMode.Greenwich;

    [ObservableProperty]
    private MapBasemapStyle _mapBasemapStyle = MapBasemapStyle.BlueMarble;

    [ObservableProperty]
    private double _mapCentreCustomLongitudeDeg;

    [ObservableProperty]
    private bool _isSkyPlotExpanded = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPassesDockedVisible))]
    [NotifyCanExecuteChangedFor(nameof(DetachUpcomingPassesCommand))]
    [NotifyCanExecuteChangedFor(nameof(DockUpcomingPassesCommand))]
    private bool _isPassesExpanded = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPassesDockedVisible))]
    [NotifyCanExecuteChangedFor(nameof(DetachUpcomingPassesCommand))]
    [NotifyCanExecuteChangedFor(nameof(DockUpcomingPassesCommand))]
    private bool _isPassesDetached;

    /// <summary>Sidebar pass list is shown only when expanded and not in a floating window.</summary>
    public bool IsPassesDockedVisible => IsPassesExpanded && !IsPassesDetached;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTimelineDockedVisible))]
    [NotifyCanExecuteChangedFor(nameof(DetachPassElevationTimelineCommand))]
    private bool _isTimelineExpanded = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTimelineDockedVisible))]
    [NotifyCanExecuteChangedFor(nameof(DetachPassElevationTimelineCommand))]
    private bool _isTimelineDetached;

    /// <summary>Docked bottom panel is shown only when expanded and not in a floating window.</summary>
    public bool IsTimelineDockedVisible => IsTimelineExpanded && !IsTimelineDetached;

    [ObservableProperty]
    private int _timelineWindowMinutes = TimelineWindowLimits.DefaultMinutes;

    [ObservableProperty]
    private double _timelinePanelHeight = 110;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRovesDockedVisible))]
    [NotifyCanExecuteChangedFor(nameof(DetachUpcomingRovesCommand))]
    [NotifyCanExecuteChangedFor(nameof(DockUpcomingRovesCommand))]
    private bool _isHamsAtRovesExpanded = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRovesDockedVisible))]
    [NotifyCanExecuteChangedFor(nameof(DetachUpcomingRovesCommand))]
    [NotifyCanExecuteChangedFor(nameof(DockUpcomingRovesCommand))]
    private bool _isRovesDetached;

    /// <summary>Sidebar roves list is shown only when expanded and not in a floating window.</summary>
    public bool IsRovesDockedVisible => IsHamsAtRovesExpanded && !IsRovesDetached;

    [ObservableProperty]
    private double _hamsAtRovesPanelHeight = 180;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowHamsAtRovesStatus))]
    private string _hamsAtRovesStatusText = "";

    public bool ShowHamsAtRovesStatus => !string.IsNullOrWhiteSpace(HamsAtRovesStatusText);

    public ObservableCollection<HamsAtRoveRowViewModel> HamsAtRoves { get; } = [];

    public event Action? SidebarLayoutInvalidated;

    public bool ShowHamsAtRovesPanel =>
        _settings.Current.HamsAt.Enabled
        && !string.IsNullOrWhiteSpace(_settings.Current.HamsAt.ApiKey);

    public bool HasHamsAtApiKey =>
        !string.IsNullOrWhiteSpace(_settings.Current.HamsAt.ApiKey);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsMapTimeScrubbing))]
    [NotifyPropertyChangedFor(nameof(MapTimeStatusText))]
    private double _mapTimeOffsetMinutes;

    public bool IsMapTimeScrubbing => Math.Abs(MapTimeOffsetMinutes) >= 0.01;

    public string MapTimeStatusText
    {
        get
        {
            if (!IsMapTimeScrubbing)
                return _l.Get("Main.MapTimeStatus.Live");

            var offset = TimeSpan.FromMinutes(MapTimeOffsetMinutes);
            var sign = offset >= TimeSpan.Zero ? "+" : "−";
            var magnitude = offset.Duration();
            var spanText = magnitude >= TimeSpan.FromHours(1)
                ? $"{sign}{magnitude:h\\:mm\\:ss}"
                : $"{sign}{magnitude:m\\:ss}";
            return _l.Get("MapTime.FromNow", spanText);
        }
    }

    public MainViewModel(
        ISettingsService settings,
        ITleService tleService,
        TrackingOrchestrator tracking,
        ILiveTrackingService liveTracking,
        ISpeechService speech,
        IAlertSoundService alertSound,
        RisingPassAnnouncer passAnnouncer,
        ScheduledPassReminder scheduledPassReminder,
        PassRecordingCoordinator passRecordingCoordinator,
        IAudioRecordingService recording,
        IRecordingTaskScheduler recordingTasks,
        Ft4ModemService ft4Modem,
        IRotatorController rotator,
        IRigController rig,
        IGpsService gps,
        ICloudlogRadioSyncService cloudlog,
        ICloudlogLookupService cloudlogLookup,
        ISatelliteLinkBroadcastService satelliteLink,
        IWsjtxUdpBroadcastService wsjtxUdp,
        IDxKeeperForwardService dxKeeper,
        IN3fjpForwardService n3fjp,
        ISatelliteDatabaseSyncService transponderDatabaseSync,
        IGitHubReleaseService githubRelease,
        IHamsAtRovesService hamsAtRoves,
        ISatelliteStatusReportService satelliteStatus,
        ISatelliteDatabaseService satelliteDatabase,
        ILocalizationService localization,
        FrequencyOverlayViewModel frequencies,
        DxStationOverlayViewModel dxStation,
        LiveTrackerSnapshotProvider trackerSnapshot,
        ISettingsProfileService? profiles = null,
        CwKeyerService? cwKeyer = null,
        CwUplinkAlignService? cwUplinkAlign = null,
        DualRadioLegSwapState? dualRadioLegSwap = null,
        IRemoteLinkService? remoteLink = null,
        IRemoteVoiceService? remoteVoice = null)
    {
        _l = localization;
        _remoteLink = remoteLink;
        _remoteVoice = remoteVoice;
        _trackerSnapshot = trackerSnapshot;
        _cwKeyer = cwKeyer;
        _cwUplinkAlign = cwUplinkAlign;
        _statusText = _l.Get("Status.LoadingSettings");
        _settings = settings;
        _profiles = profiles;
        _dualRadioLegSwap = dualRadioLegSwap ?? new DualRadioLegSwapState();
        if (_profiles is not null)
            _profiles.Changed += RefreshProfileStatus;
        _tleService = tleService;
        _tracking = tracking;
        _liveTracking = liveTracking;
        _speech = speech;
        _alertSound = alertSound;
        _passAnnouncer = passAnnouncer;
        _scheduledPassReminder = scheduledPassReminder;
        _passRecordingCoordinator = passRecordingCoordinator;
        _recording = recording;
        _recordingTasks = recordingTasks;
        _ft4Modem = ft4Modem;
        _rotator = rotator;
        _rig = rig;
        _gps = gps;
        _cloudlog = cloudlog;
        _cloudlogLookup = cloudlogLookup;
        _satelliteLink = satelliteLink;
        _wsjtxUdp = wsjtxUdp;
        _dxKeeper = dxKeeper;
        _n3fjp = n3fjp;
        _cloudlog.StateChanged += OnCloudlogStateChanged;
        _satelliteLink.StateChanged += OnSatelliteLinkStateChanged;
        if (_remoteLink is not null)
        {
            _remoteLink.StateChanged += OnRemoteLinkStateChanged;
            _remoteLink.AttachStationSelector(this);
        }
        if (_remoteVoice is not null)
            _remoteVoice.StateChanged += OnRemoteVoiceStateChanged;
        _transponderDatabaseSync = transponderDatabaseSync;
        _githubRelease = githubRelease;
        _hamsAtRoves = hamsAtRoves;
        _satelliteStatus = satelliteStatus;
        _satelliteDatabase = satelliteDatabase;
        UpdateRecordingUiState();
        Frequencies = frequencies;
        if (_remoteVoice is not null)
        {
            _remoteVoice.AttachStationContext(ReadRemoteVoiceStation);
            _remoteVoice.ApplySettings();
        }
        DxStation = dxStation;
        Frequencies.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(FrequencyOverlayViewModel.SelectedMode)
                or nameof(FrequencyOverlayViewModel.SatelliteName))
            {
                OpenFt4Command.NotifyCanExecuteChanged();
                OpenFt8Command.NotifyCanExecuteChanged();
            }
        };
        Frequencies.OffsetsChanged += (_, reinitializePass) =>
        {
            RefreshRigFromOverlay(reinitializePass);
            UpdateCommunityStatusDisplays();
            _ = RefreshCommunityStatusAsync();
        };
        Frequencies.PassbandNudgeRequested += (_, downlinkDeltaKHz) =>
            _rig.NudgePassbandTrimKHz(downlinkDeltaKHz);
        Frequencies.PassbandTuneToDownlinkRequested += (_, targetSatelliteDownlinkKHz) =>
            _rig.SetPassbandSatelliteDownlinkKHz(targetSatelliteDownlinkKHz);
        Frequencies.PassbandTuneCancelRequested += (_, _) =>
            _rig.CancelPendingPassbandTunes();
        Frequencies.CommunityStatusContextChanged += (_, _) =>
        {
            UpdateCommunityStatusDisplays();
            _ = RefreshCommunityStatusAsync();
        };
        Frequencies.CtcssChanged += (_, _) => OnCtcssSelectorChanged();
        Frequencies.LeadTuningChanged += (_, _) => RefreshRigFromOverlay(reinitializePass: false);
        Frequencies.DualRadioSwapRequested += (_, _) => ToggleDualRadioLegSwap();
        Frequencies.PttRequested += (_, key) => SetFrequencyPanelPtt(key);
        _frequencyPanelPttMarker = PttSessionMarker.ForFrequencyPanel(_settings.SettingsPath);
        Frequencies.ReportSatelliteStatusRequested += (_, _) => _ = OpenSatelliteStatusReportAsync();
        Frequencies.MoonModeRequested += (_, enterMoon) =>
        {
            if (enterMoon)
                EnterMoonMode();
            else
                ExitMoonModeToPreviousSatellite();
        };
        Frequencies.Moon.TuningChanged += (_, _) => UpdateMoonDxMarker();
        Frequencies.Moon.OpenPlannerRequested += (_, _) => OpenEmePlanner();

        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) => Tick();

        _liveDisplayTimer = new DispatcherTimer { Interval = LiveDisplayInterval };
        _liveDisplayTimer.Tick += (_, _) => OnLiveDisplayTick();
    }

    private void OnCtcssSelectorChanged()
    {
        if (ShowComPortConflict || IsStandby)
            return;

        var focused = GetFocusedTrackState(_liveTracking.GetSnapshot(), FocusedNoradId);
        var context = BuildRigContext(focused);
        var rigSettings = GetRigSettingsForController();
        _rig.ApplySelectedCtcss(rigSettings, context);
        _rig.PublishContext(rigSettings, context, catPausedOverride: GetCatPausedOverride());
        RefreshRigUi(focused);
    }

    private void RefreshRigFromOverlay(bool reinitializePass = true)
    {
        if (ShowComPortConflict)
            return;

        var focused = GetFocusedTrackState(_liveTracking.GetSnapshot(), FocusedNoradId);
        var context = BuildRigContext(focused);
        _rig.PublishContext(GetRigSettingsForController(), context, reinitializePass, catPausedOverride: GetCatPausedOverride());
        RefreshRigUi(focused);
    }

    partial void OnIsSkyPlotExpandedChanged(bool value)
    {
        _settings.Current.SkyPlotExpanded = value;
        _settings.RequestSave();
    }

    partial void OnIsPassesExpandedChanged(bool value)
    {
        _settings.Current.PassesExpanded = value;
        _settings.RequestSave();
        // Collapsing the sidebar header must not dock a floating list window.
        SidebarLayoutInvalidated?.Invoke();
    }

    partial void OnIsPassesDetachedChanged(bool value)
    {
        _settings.Current.IsPassesDetached = value;
        _settings.RequestSave();
        if (value)
            EnsureDetachedPassesWindowOpen();
        else if (!_suppressPassesWindowClose)
            CloseDetachedPassesWindow();
        SidebarLayoutInvalidated?.Invoke();
    }

    [RelayCommand(CanExecute = nameof(CanDetachUpcomingPasses))]
    private void DetachUpcomingPasses()
    {
        IsPassesExpanded = true;
        IsPassesDetached = true;
    }

    private bool CanDetachUpcomingPasses() => !IsPassesDetached;

    [RelayCommand(CanExecute = nameof(CanDockUpcomingPasses))]
    private void DockUpcomingPasses()
    {
        IsPassesDetached = false;
        IsPassesExpanded = true;
    }

    private bool CanDockUpcomingPasses() => IsPassesDetached;

    /// <summary>Called when the floating upcoming passes window is closed by the operator.</summary>
    public void DockUpcomingPassesFromWindowClose()
    {
        if (!IsPassesDetached)
            return;

        _suppressPassesWindowClose = true;
        try
        {
            _openPassesWindow = null;
            IsPassesDetached = false;
            IsPassesExpanded = true;
        }
        finally
        {
            _suppressPassesWindowClose = false;
        }
    }

    private static UpcomingPassesWindow? _openPassesWindow;
    private bool _suppressPassesWindowClose;

    private void EnsureDetachedPassesWindowOpen()
    {
        if (!IsPassesDetached)
            return;

        if (_openPassesWindow is { IsVisible: true })
        {
            _openPassesWindow.Activate();
            return;
        }

        var window = new UpcomingPassesWindow { DataContext = this };
        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(_openPassesWindow, window))
                _openPassesWindow = null;
        };
        _openPassesWindow = window;
        if (App.MainWindow is null)
            window.Show();
        else
            window.Show(App.MainWindow);
    }

    private void CloseDetachedPassesWindow()
    {
        if (_openPassesWindow is null)
            return;

        var window = _openPassesWindow;
        _openPassesWindow = null;
        window.Close();
    }

    partial void OnIsTimelineExpandedChanged(bool value)
    {
        _settings.Current.IsTimelineExpanded = value;
        _settings.RequestSave();
        if (!value && IsTimelineDetached)
            DockPassElevationTimeline();
        else if (value && IsTimelineDetached)
            EnsureDetachedTimelineWindowOpen();
    }

    partial void OnIsTimelineDetachedChanged(bool value)
    {
        _settings.Current.IsTimelineDetached = value;
        _settings.RequestSave();
        if (value)
            EnsureDetachedTimelineWindowOpen();
        else if (!_suppressTimelineWindowClose)
            CloseDetachedTimelineWindow();
    }

    [RelayCommand]
    private void HidePassElevationTimeline() => IsTimelineExpanded = false;

    [RelayCommand(CanExecute = nameof(CanDetachPassElevationTimeline))]
    private void DetachPassElevationTimeline()
    {
        IsTimelineExpanded = true;
        IsTimelineDetached = true;
    }

    private bool CanDetachPassElevationTimeline() => !IsTimelineDetached;

    private void DockPassElevationTimeline()
    {
        IsTimelineDetached = false;
        IsTimelineExpanded = true;
    }

    /// <summary>Called when the floating timeline window is closed by the operator.</summary>
    public void DockPassElevationTimelineFromWindowClose()
    {
        if (!IsTimelineDetached)
            return;

        _suppressTimelineWindowClose = true;
        try
        {
            _openTimelineWindow = null;
            IsTimelineDetached = false;
            IsTimelineExpanded = true;
        }
        finally
        {
            _suppressTimelineWindowClose = false;
        }
    }

    private static PassElevationTimelineWindow? _openTimelineWindow;
    private bool _suppressTimelineWindowClose;

    private void EnsureDetachedTimelineWindowOpen()
    {
        if (!IsTimelineDetached || !IsTimelineExpanded)
            return;

        if (_openTimelineWindow is { IsVisible: true })
        {
            _openTimelineWindow.Activate();
            return;
        }

        var window = new PassElevationTimelineWindow { DataContext = this };
        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(_openTimelineWindow, window))
                _openTimelineWindow = null;
        };
        _openTimelineWindow = window;
        if (App.MainWindow is null)
            window.Show();
        else
            window.Show(App.MainWindow);
    }

    private void CloseDetachedTimelineWindow()
    {
        if (_openTimelineWindow is null)
            return;

        var window = _openTimelineWindow;
        _openTimelineWindow = null;
        window.Close();
    }

    partial void OnTimelineWindowMinutesChanged(int value)
    {
        var clamped = TimelineWindowLimits.Clamp(value);
        if (clamped != value)
        {
            TimelineWindowMinutes = clamped;
            return;
        }

        _settings.Current.TimelineWindowMinutes = value;
        _settings.RequestSave();
    }

    public const double TimelineMinPanelHeight = 80;
    public const double TimelineMaxPanelHeight = 280;
    public const double TimelineDefaultPanelHeight = 110;

    public void SetTimelinePanelHeight(double height, double? maxHeight = null)
    {
        var max = maxHeight ?? TimelineMaxPanelHeight;
        TimelinePanelHeight = Math.Clamp(height, TimelineMinPanelHeight, max);
    }

    public void PersistTimelinePanelHeight()
    {
        _settings.Current.TimelinePanelHeightPx = (int)Math.Round(TimelinePanelHeight);
        _settings.RequestSave();
    }

    partial void OnIsHamsAtRovesExpandedChanged(bool value)
    {
        _settings.Current.HamsAtRovesExpanded = value;
        _settings.RequestSave();
        // Collapsing the sidebar header must not dock a floating list window.
        SidebarLayoutInvalidated?.Invoke();
    }

    partial void OnIsRovesDetachedChanged(bool value)
    {
        _settings.Current.IsRovesDetached = value;
        _settings.RequestSave();
        if (value)
            EnsureDetachedRovesWindowOpen();
        else if (!_suppressRovesWindowClose)
            CloseDetachedRovesWindow();
        SidebarLayoutInvalidated?.Invoke();
    }

    [RelayCommand(CanExecute = nameof(CanDetachUpcomingRoves))]
    private void DetachUpcomingRoves()
    {
        IsHamsAtRovesExpanded = true;
        IsRovesDetached = true;
    }

    private bool CanDetachUpcomingRoves() => !IsRovesDetached;

    [RelayCommand(CanExecute = nameof(CanDockUpcomingRoves))]
    private void DockUpcomingRoves()
    {
        IsRovesDetached = false;
        IsHamsAtRovesExpanded = true;
    }

    private bool CanDockUpcomingRoves() => IsRovesDetached;

    /// <summary>Called when the floating upcoming roves window is closed by the operator.</summary>
    public void DockUpcomingRovesFromWindowClose()
    {
        if (!IsRovesDetached)
            return;

        _suppressRovesWindowClose = true;
        try
        {
            _openRovesWindow = null;
            IsRovesDetached = false;
            IsHamsAtRovesExpanded = true;
        }
        finally
        {
            _suppressRovesWindowClose = false;
        }
    }

    private static UpcomingRovesWindow? _openRovesWindow;
    private bool _suppressRovesWindowClose;

    private void EnsureDetachedRovesWindowOpen()
    {
        if (!IsRovesDetached)
            return;

        if (_openRovesWindow is { IsVisible: true })
        {
            _openRovesWindow.Activate();
            return;
        }

        var window = new UpcomingRovesWindow { DataContext = this };
        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(_openRovesWindow, window))
                _openRovesWindow = null;
        };
        _openRovesWindow = window;
        if (App.MainWindow is null)
            window.Show();
        else
            window.Show(App.MainWindow);
    }

    private void CloseDetachedRovesWindow()
    {
        if (_openRovesWindow is null)
            return;

        var window = _openRovesWindow;
        _openRovesWindow = null;
        window.Close();
    }

    public const double HamsAtRovesMinPanelHeight = 80;
    public const double HamsAtRovesMaxPanelHeight = 400;

    private void ApplyHamsAtSidebarSettings()
    {
        IsHamsAtRovesExpanded = _settings.Current.HamsAtRovesExpanded;
        IsRovesDetached = _settings.Current.IsRovesDetached;
        HamsAtRovesPanelHeight = Math.Clamp(
            _settings.Current.HamsAtRovesPanelHeightPx,
            HamsAtRovesMinPanelHeight,
            HamsAtRovesMaxPanelHeight);
        OnPropertyChanged(nameof(ShowHamsAtRovesPanel));
        OnPropertyChanged(nameof(HasHamsAtApiKey));
        SidebarLayoutInvalidated?.Invoke();
    }

    public void SetHamsAtRovesPanelHeight(double height, double? maxHeight = null)
    {
        var max = maxHeight ?? HamsAtRovesMaxPanelHeight;
        HamsAtRovesPanelHeight = Math.Clamp(height, HamsAtRovesMinPanelHeight, max);
    }

    public void PersistHamsAtRovesPanelHeight()
    {
        _settings.Current.HamsAtRovesPanelHeightPx = (int)Math.Round(HamsAtRovesPanelHeight);
        _settings.RequestSave();
    }

    partial void OnHamsAtRovesPanelHeightChanged(double value) =>
        SidebarLayoutInvalidated?.Invoke();

    public void OpenHamsAtRove(HamsAtRoveRowViewModel? row)
    {
        if (row is null || string.IsNullOrWhiteSpace(row.Url))
            return;

        Process.Start(new ProcessStartInfo
        {
            FileName = row.Url,
            UseShellExecute = true
        });
    }

    public async Task PostHamsAtActivationAsync(PassRowViewModel row)
    {
        if (App.MainWindow is null || row.IsCelestialBody)
            return;

        var posted = await HamsAtActivationCoordinator.PostAsync(
            App.MainWindow,
            row.Source,
            GroundStation,
            _settings.Current.GroundStation.Callsign,
            _settings.Current.HamsAt,
            _hamsAtRoves,
            _l,
            row.TimeRangeLine,
            row.DetailsLine,
            Frequencies,
            status => StatusText = status,
            RefreshHamsAtRovesAfterActivationAsync,
            App.Services.GetRequiredService<ISatelliteDatabaseService>(),
            _settings.Current.FrequencySelections,
            _settings.Current.Rig?.CwKeepSidebandDownlink == true).ConfigureAwait(true);

        if (posted)
            EnsurePassScheduled(row);
    }

    private void EnsurePassScheduled(PassRowViewModel row)
    {
        var current = _settings.Current.ScheduledPasses ?? [];
        if (ScheduledPassReminder.IsScheduled(current, row.NoradId, row.AosUtc))
        {
            ApplyScheduledFlagsToPassList();
            return;
        }

        _settings.Current.ScheduledPasses = ScheduledPassReminder.EnsureScheduled(
            current,
            row.NoradId,
            row.AosUtc);
        _settings.RequestSave();
        ApplyScheduledFlagsToPassList();
    }

    private async Task RefreshHamsAtRovesAfterActivationAsync()
    {
        if (!ShowHamsAtRovesPanel)
            return;

        _hamsAtRoves.InvalidateCache();
        await RefreshHamsAtRovesAsync(bypassCache: true).ConfigureAwait(false);
    }

    private const double MoonTrimAbsorbThresholdKHz = 0.1;
    private double? _moonTrimInFlightKHz;
    private DateTime _moonTrimInFlightUntilUtc = DateTime.MinValue;

    /// <summary>
    /// Track Moon only: when the operator tunes the radio across the band, the rig keeps that move as a manual trim.
    /// Move the trim into the band's working frequency so the Moon panel shows it and Doppler continues from there.
    /// Satellite tracking is not touched. Absorb while Track Moon is on even if the Moon is below limits, so the
    /// dial still updates the working frequency for the next window.
    /// </summary>
    private void TryAbsorbMoonPassbandTrim(RigConnectionStatus status)
    {
        if (!IsTrackingMoon || ShowComPortConflict || !status.IsConnected)
            return;

        var rx = status.ManualReceiveAdjustKHz;
        var tx = status.ManualTransmitAdjustKHz;

        // Wait until the rig has applied the last move, so the same trim is never counted twice.
        if (_moonTrimInFlightKHz is { } inFlight)
        {
            if (Math.Abs(rx - inFlight) > 1e-6 || DateTime.UtcNow >= _moonTrimInFlightUntilUtc)
                _moonTrimInFlightKHz = null;
            else
                return;
        }

        if (Math.Abs(rx) < MoonTrimAbsorbThresholdKHz)
            return;

        Frequencies.Moon.ShiftWorkingFrequencyKHz(rx);
        _moonSolutionAtUtc = DateTime.MinValue;
        _rig.PublishMoonContextAbsorbingTrim(
            GetRigSettingsForController(),
            BuildRigContext(null),
            rx,
            tx,
            GetCatPausedOverride());
        _moonTrimInFlightKHz = rx;
        _moonTrimInFlightUntilUtc = DateTime.UtcNow.AddSeconds(2);
    }

    private void RefreshRigUi(SatelliteTrackState? focused)
    {
        var rigStatus = _rig.GetStatus();
        _cwKeyer?.NotifyRigConnection(rigStatus.IsConnected);
        TryAbsorbMoonPassbandTrim(rigStatus);
        SyncOverlayPassbandFromRig();
        UpdateRigDisplay(rigStatus);
        PushCloudlogRadio(focused);
        PushSatelliteLink(focused);
    }

    public async Task InitializeAsync()
    {
        var startupStopwatch = Stopwatch.StartNew();

        // Phase 1: Parallel I/O — load settings and TLE concurrently
        StatusText = _l.Get("Status.LoadingSettingsFull");
        var phase1Stopwatch = Stopwatch.StartNew();

        var settingsTask = LoadSettingsSafeAsync();
        var tleTask = LoadTleSafeAsync();

        await Task.WhenAll(settingsTask, tleTask).ConfigureAwait(true);

        var settingsLoaded = await settingsTask.ConfigureAwait(true);
        var tleLoaded = await tleTask.ConfigureAwait(true);
        Log.Information(
            "Startup phase 1 (load settings+tle) completed in {ElapsedMs} ms (settingsLoaded={SettingsLoaded}, tleLoaded={TleLoaded})",
            phase1Stopwatch.ElapsedMilliseconds,
            settingsLoaded,
            tleLoaded);

        // Phase 2: Apply loaded settings and show window interactive
        var phase2Stopwatch = Stopwatch.StartNew();
        if (settingsLoaded)
        {
            AppThemeManager.Apply(_settings.Current.Theme);
            UiScaleManager.Apply(_settings.Current.UiScalePercent);
            RefreshGroundStationFromSettings();
            ShowFootprintMotionArrows = _settings.Current.ShowFootprintMotionArrows;
            ApplyFootprintAppearanceFromSettings();
            ShowGreylineOverlay = _settings.Current.ShowGreylineOverlay;
            ShowMoonOnMap = _settings.Current.Eme.ShowMoonOnMap;
            IsMoonMode = _settings.Current.Eme.TrackMoon;
            UpdateMoonDxMarker();
            ShowMultiTrackOverlay = _settings.Current.ShowMultiTrackOverlay;
            ApplyMapCentreFromSettings();
            ApplyMapBasemapStyleFromSettings();
            IsSkyPlotExpanded = _settings.Current.SkyPlotExpanded;
            IsPassesExpanded = _settings.Current.PassesExpanded;
            IsPassesDetached = _settings.Current.IsPassesDetached;
            IsAutoPassTracking = _settings.Current.AutoPassTrackingEnabled;
            IsTimelineExpanded = _settings.Current.IsTimelineExpanded;
            IsTimelineDetached = _settings.Current.IsTimelineDetached && IsTimelineExpanded;
            TimelineWindowMinutes = TimelineWindowLimits.Clamp(_settings.Current.TimelineWindowMinutes);
            TimelinePanelHeight = Math.Clamp(
                _settings.Current.TimelinePanelHeightPx,
                TimelineMinPanelHeight,
                TimelineMaxPanelHeight);
            DisplayTimesInUtc = _settings.Current.DisplayTimesInUtc;
            Use24HourClock = _settings.Current.Use24HourClock;
            ApplyHamsAtSidebarSettings();
            RigCatPaused = _settings.Current.Rig.CatUpdatesPaused;
            Frequencies.ReloadLayoutFromSettings();
            DxStation.ReloadLayoutFromSettings();
        }

        Log.Information("Startup phase 2 (apply settings to UI) completed in {ElapsedMs} ms", phase2Stopwatch.ElapsedMilliseconds);

        if (tleLoaded
            && TleSourceResolver.UsesNetwork(_settings.Current.TleSource)
            && _tleService.IsStale(_settings.Current.TleStaleHours))
        {
            try
            {
                var tleRefreshStopwatch = Stopwatch.StartNew();
                StatusText = _l.Get("Status.RefreshingTle");
                await _tleService.RefreshAsync().ConfigureAwait(true);
                Log.Information("Startup stale TLE refresh completed in {ElapsedMs} ms", tleRefreshStopwatch.ElapsedMilliseconds);
                TryBackfillEnabledSatelliteIds();
            }
            catch (Exception ex)
            {
                Log.Error(ex, "TLE refresh failed during startup");
                StatusText = _l.Get("Status.TleRefreshFailed", DescribeTleFailure(ex));
            }
        }

        _gps.Update(_settings.Current.Gps);
        ApplySatelliteLinkSettings();
        ApplyRemoteLinkSettings();
        ApplyWsjtxUdpSettings();
        ApplyDxKeeperSettings();
        ApplyN3fjpSettings();
        _liveTracking.Start();
        _liveTracking.RequestReload();
        Tick();
        _timer.Start();
        ConfigurePassListRefreshTimer();
        ConfigureHamsAtRefreshTimer();
        ConfigureSatelliteStatusRefreshTimer();
        _ = RefreshCommunityStatusAsync();
        _liveDisplayTimer?.Start();

        // Phase 3: Fire pass prediction on background thread (non-blocking)
        UpdateStatus();
        _ = Task.Run(async () =>
        {
            try
            {
                await RefreshPassesAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Background pass prediction failed during startup");
            }
        });

        _ = RefreshHamsAtRovesAsyncSafeAsync();
        Tick();

        if (_settings.Current.TransponderDatabaseCheckOnStartup)
            _ = RunStartupTransponderCheckAsync();

        ConfigureAppUpdateCheckTimer();

        if (_settings.Current.AppUpdateCheckEnabled)
            _ = RunStartupAppUpdateCheckAsync();

        Log.Information("Startup interactive initialization completed in {ElapsedMs} ms", startupStopwatch.ElapsedMilliseconds);
    }

    private async Task<bool> LoadSettingsSafeAsync()
    {
        try
        {
            await _settings.LoadAsync().ConfigureAwait(false);
            _profiles?.EnsureInitialized();
            RefreshProfileStatus();
            return true;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Settings load failed during startup — using defaults");
            return false;
        }
    }

    private async Task<bool> LoadTleSafeAsync()
    {
        try
        {
            await _tleService.EnsureLoadedAsync().ConfigureAwait(false);
            LogTleLoadDiagnostics();
            TryBackfillEnabledSatelliteIds();
            return true;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "TLE load failed during startup");
            return false;
        }
    }

    /// <summary>
    /// After the catalog is available, append normalised catalogue IDs for name-matched
    /// enabled satellites so TLE source renames do not drop selections.
    /// </summary>
    private void TryBackfillEnabledSatelliteIds()
    {
        if (!SatelliteCatalogMatching.TryMigrateEnabledSatelliteIds(_settings.Current, _tleService.Catalog))
            return;

        _settings.RequestSave();
    }

    private void LogTleLoadDiagnostics()
    {
        if (_tleService.LastLoadDiagnostics is not { } diagnostics)
            return;

        Log.Information(
            "TLE catalog loaded: source={Source}, origin={Origin}, parsed={ParsedCount}, skippedIncomplete={SkippedIncomplete}, skippedSanity={SkippedOrbitalSanity}, total={TotalRecords}",
            _tleService.ActiveSourceLabel,
            diagnostics.Origin,
            diagnostics.ParsedCount,
            diagnostics.SkippedIncomplete,
            diagnostics.SkippedOrbitalSanity,
            diagnostics.TotalRecords);
    }

    private async Task RunStartupAppUpdateCheckAsync()
    {
        try
        {
            await CheckForAppUpdateAsync(manual: false).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Startup application update check failed");
        }
    }

    private async Task RunStartupTransponderCheckAsync()
    {
        var checkStopwatch = Stopwatch.StartNew();
        try
        {
            await CheckTransponderDatabaseUpdatesAsync(showWhenUpToDate: false).ConfigureAwait(true);
            Log.Information("Startup transponder database check completed in {ElapsedMs} ms", checkStopwatch.ElapsedMilliseconds);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Startup transponder database check failed");
        }
    }

    private void Tick()
    {
        try
        {
            UpdateUtcClockDisplay();
            MapDisplayUtc = DateTime.UtcNow + TimeSpan.FromMinutes(MapTimeOffsetMinutes);
            MinimumElevationDeg = _settings.Current.MinimumElevationDeg;
            var mapStates = _liveTracking.GetSnapshot();

            var operationalStates = IsMapTimeScrubbing
                ? _liveTracking.GetLiveNowSnapshot()
                : mapStates;

            // Keep pass-list maintenance first so a later failure cannot leave expired rows stuck.
            UpdateNextPassCountdown();
            PruneExpiredPasses();
            ApplyAutoPassTracking(operationalStates);
            ProcessPassRecording(operationalStates);
            UpdateRecordingUiState();
            UpdatePassHighlightState();
            ProcessScheduledPassReminders();
            var focusedForOps = GetFocusedTrackState(operationalStates, FocusedNoradId);
            UpdateComPortConflictState();
            TryApplyGpsStationUpdate();
            UpdateGpsStatusDisplay();
            // Publish active pass before target so keyhole plans can build from the pass
            // NORAD id before the first track command.
            // Track Moon takes the rotator at live time. The satellite focus and the pass-based keyhole
            // planning are left alone, and the rotator holds when the Moon is outside the operator's limits.
            var trackingMoon = IsTrackingMoon;
            PublishActivePassForRotator(trackingMoon ? null : focusedForOps, trackingMoon);
            _rotator.Update(
                _settings.Current.Rotator,
                trackingMoon ? GetMoonTrackingSolution()?.RotatorTarget : EnrichRotatorTarget(focusedForOps));
            UpdateRotatorDisplay();

            if (ShowComPortConflict)
                _rig.Disconnect();

            RefreshRigUi(focusedForOps);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Main timer tick failed");
            try
            {
                PruneExpiredPasses();
                UpdatePassHighlightState();
            }
            catch (Exception pruneEx)
            {
                Log.Warning(pruneEx, "Pass list prune after tick failure also failed");
            }
        }
    }

    /// <summary>4 Hz: az/el/range readout and rig doppler context from the live tracking snapshot.</summary>
    private void OnLiveDisplayTick()
    {
        var mapStates = _liveTracking.GetSnapshot();
        SyncLiveStates(mapStates);
        UpdateLiveTelemetry(mapStates);

        if (!IsMapTimeScrubbing)
            ProcessVoiceAnnouncements(mapStates);

        var focusedForDisplay = GetFocusedTrackState(mapStates, FocusedNoradId);
        DxStation.Update(focusedForDisplay);

        if (ShowComPortConflict || !_settings.Current.Rig.Enabled)
        {
            Frequencies.Update(focusedForDisplay, MapDisplayUtc);
            RefreshFrequencyPanelPtt();
            return;
        }

        SyncOverlayPassbandFromRig();
        Frequencies.Update(focusedForDisplay, MapDisplayUtc);
        UpdateRigDisplay();
        RefreshFrequencyPanelPtt();
        if (IsMapTimeScrubbing)
        {
            var liveFocused = GetFocusedTrackState(_liveTracking.GetLiveNowSnapshot(), FocusedNoradId);
            PublishRigTrackingContext(liveFocused);
        }
        else
        {
            PublishRigTrackingContext(focusedForDisplay);
        }

        PushSatelliteLink(focusedForDisplay);
    }

    private void UpdateUtcClockDisplay()
    {
        var clockFormat = PassDisplayFormat.FromSettings(_settings.Current.Use24HourClock);
        var useUtc = _settings.Current.DisplayTimesInUtc;
        var now = DateTime.UtcNow;
        var label = PassDisplayFormat.FormatTimeZoneLabel(useUtc);
        if (!IsMapTimeScrubbing)
        {
            UtcClock = $"{PassDisplayFormat.FormatStatusClock(now, clockFormat, useUtc)} {label}";
            return;
        }

        var mapUtc = now + TimeSpan.FromMinutes(MapTimeOffsetMinutes);
        UtcClock = $"{PassDisplayFormat.FormatStatusClock(mapUtc, clockFormat, useUtc)} {label}  ({MapTimeStatusText})";
    }

    public void ApplyClockFormatFromSettings()
    {
        DisplayTimesInUtc = _settings.Current.DisplayTimesInUtc;
        Use24HourClock = _settings.Current.Use24HourClock;
        UpdateUtcClockDisplay();
        RefreshPassTimeDisplay();
        RefreshHamsAtRoveClockDisplay();
        UpdateNextPassCountdown();
    }

    /// <summary>
    /// Marks pass rows whose satellite has an element set at least the configured number of days old. The age
    /// comes from each element set's own epoch, so it is not the same as the catalogue download age in the footer.
    /// </summary>
    private void UpdateElementAgeDisplays()
    {
        var rows = Passes.OfType<PassRowViewModel>().ToList();
        if (rows.Count == 0)
            return;

        var warningDays = ElementAgeWarning.ClampDays(_settings.Current.ElementAgeWarningDays);
        var nowUtc = DateTime.UtcNow;
        var epochs = new Dictionary<string, DateTime>(StringComparer.Ordinal);
        foreach (var sat in _tleService.Catalog)
        {
            if (sat.EpochUtc is { } epoch)
                epochs[SatelliteCatalogMatching.NormalizeNoradId(sat.NoradId)] = epoch;
        }

        foreach (var row in rows)
        {
            if (epochs.TryGetValue(SatelliteCatalogMatching.NormalizeNoradId(row.NoradId), out var epochUtc)
                && ElementAgeWarning.WholeDaysOld(epochUtc, nowUtc) is { } days
                && ElementAgeWarning.IsOldEnough(epochUtc, nowUtc, warningDays))
                row.ApplyElementAge(days, epochUtc);
            else
                row.ClearElementAge();
        }
    }

    private void UpdateSatelliteNotice(string? satelliteName, string? noradId)
    {
        if (string.IsNullOrWhiteSpace(satelliteName) && string.IsNullOrWhiteSpace(noradId))
        {
            ClearSatelliteNotice();
            return;
        }

        var entry = _satelliteDatabase.TryGetEntry(satelliteName ?? "", noradId);
        var utcDate = MapDisplayUtc.Date;
        if (ReferenceEquals(entry, _lastMainNoticeEntry) && utcDate == _lastMainNoticeUtcDate)
            return;

        _lastMainNoticeEntry = entry;
        _lastMainNoticeUtcDate = utcDate;

        var text = SatelliteNoticeEvaluator.FormatActiveNoticeText(entry, MapDisplayUtc);
        if (string.IsNullOrWhiteSpace(text))
        {
            ShowSatelliteNotice = false;
            SatelliteNoticeText = "";
            return;
        }

        ShowSatelliteNotice = true;
        SatelliteNoticeText = text;
    }

    private void ClearSatelliteNotice()
    {
        _lastMainNoticeEntry = null;
        _lastMainNoticeUtcDate = DateTime.MinValue;
        ShowSatelliteNotice = false;
        SatelliteNoticeText = "";
    }

    /// <summary>
    /// Shows a warning icon on upcoming-pass rows whose AOS falls on a day with an active
    /// satellite operating notice (for example SO-131 Wednesday UTC FSK).
    /// </summary>
    private void UpdatePassNoticeDisplays()
    {
        var rows = Passes.OfType<PassRowViewModel>().ToList();
        if (rows.Count == 0)
            return;

        foreach (var row in rows)
        {
            var entry = _satelliteDatabase.TryGetEntry(row.SatelliteName, row.NoradId);
            var text = SatelliteNoticeEvaluator.FormatActiveNoticeText(entry, row.AosUtc);
            if (string.IsNullOrWhiteSpace(text))
                row.ClearNotice();
            else
                row.ApplyNotice(text);
        }
    }

    private void RefreshPassTimeDisplay()
    {
        var clockFormat = PassDisplayFormat.FromSettings(_settings.Current.Use24HourClock);
        var useUtc = _settings.Current.DisplayTimesInUtc;
        if (Passes.Count == 0)
            return;

        var rows = Passes.OfType<PassRowViewModel>().ToList();
        if (rows.Count == 0)
            return;

        var selectedRow = SelectedListItem as PassRowViewModel;
        var items = new List<IPassListItem>(rows.Count + 4);
        DateOnly? currentDay = null;
        foreach (var row in rows)
        {
            var day = PassDisplayFormat.GetDisplayDate(row.AosUtc, useUtc);
            if (currentDay != day)
            {
                currentDay = day;
                items.Add(new PassDayHeaderViewModel
                {
                    DateLabel = PassDisplayFormat.FormatDayHeader(row.AosUtc, useUtc: useUtc)
                });
            }

            items.Add(row.WithTimeDisplay(clockFormat, useUtc));
        }

        ApplyPassListHighlights(items);
        ReplacePassListKeepingSelection(items, selectedRow?.NoradId, selectedRow?.AosUtc);
        UpdateCommunityStatusDisplays();
        UpdateElementAgeDisplays();
        UpdatePassNoticeDisplays();
    }

    private void RefreshHamsAtRoveClockDisplay()
    {
        if (HamsAtRoves.Count == 0)
            return;

        var clockFormat = PassDisplayFormat.FromSettings(_settings.Current.Use24HourClock);
        var useUtc = _settings.Current.DisplayTimesInUtc;
        var rows = HamsAtRoves.ToList();
        HamsAtRoves.Clear();
        foreach (var row in rows)
            HamsAtRoves.Add(row.WithClockFormat(clockFormat, useUtc));
    }

    partial void OnMapTimeOffsetMinutesChanged(double value)
    {
        var clamped = Math.Clamp(value, MapTimeOffsetMinMinutes, MapTimeOffsetMaxMinutes);
        if (Math.Abs(clamped - value) > 0.001)
            MapTimeOffsetMinutes = clamped;

        _liveTracking.MapTimeOffset = TimeSpan.FromMinutes(MapTimeOffsetMinutes);
        _tracking.InvalidateVisualCache();
        MapDisplayUtc = DateTime.UtcNow + TimeSpan.FromMinutes(MapTimeOffsetMinutes);
        OnPropertyChanged(nameof(MapTimeStatusText));
        UpdateUtcClockDisplay();
    }

    [RelayCommand]
    private void ResetMapTimeToNow() => MapTimeOffsetMinutes = 0;

    [RelayCommand]
    private void StepMapTimeBackward() =>
        MapTimeOffsetMinutes = Math.Max(MapTimeOffsetMinMinutes, MapTimeOffsetMinutes - MapTimeOffsetStepMinutes);

    [RelayCommand]
    private void StepMapTimeForward() =>
        MapTimeOffsetMinutes = Math.Min(MapTimeOffsetMaxMinutes, MapTimeOffsetMinutes + MapTimeOffsetStepMinutes);

    [RelayCommand]
    private void StepMapTimeBackwardLarge() =>
        MapTimeOffsetMinutes = Math.Max(MapTimeOffsetMinMinutes, MapTimeOffsetMinutes - MapTimeOffsetLargeStepMinutes);

    [RelayCommand]
    private void StepMapTimeForwardLarge() =>
        MapTimeOffsetMinutes = Math.Min(MapTimeOffsetMaxMinutes, MapTimeOffsetMinutes + MapTimeOffsetLargeStepMinutes);

    private void SyncOverlayPassbandFromRig()
    {
        var rigStatus = _rig.GetStatus();
        Frequencies.SyncRigPassbandAdjustments(rigStatus.ManualReceiveAdjustKHz, rigStatus.ManualTransmitAdjustKHz);
    }

    private void PublishRigTrackingContext(SatelliteTrackState? focused = null)
    {
        if (!_settings.Current.Rig.Enabled || ShowComPortConflict)
            return;

        focused ??= GetFocusedTrackState(_liveTracking.GetSnapshot(), FocusedNoradId);
        _rig.PublishContext(GetRigSettingsForController(), BuildRigContext(focused), catPausedOverride: GetCatPausedOverride());
    }

    private bool IsTrackingMoon => _settings.Current.Eme?.TrackMoon == true;

    /// <summary>The radio's context: the Moon's Doppler while Track Moon is on, otherwise the focused satellite's.</summary>
    private RigTrackingContext? BuildRigContext(SatelliteTrackState? focused) =>
        IsTrackingMoon ? GetMoonTrackingSolution()?.RigContext : Frequencies.TryBuildRigTrackingContext(focused);

    private MoonTrackingSolution? _moonSolution;
    private DateTime _moonSolutionAtUtc = DateTime.MinValue;
    private static readonly TimeSpan MoonSolutionMaxAge = TimeSpan.FromMilliseconds(200);
    private IReadOnlyList<PassInfo>? _moonLinkWindows;
    private DateTime _moonLinkWindowsAtUtc = DateTime.MinValue;
    private string? _moonLinkWindowsKey;
    private static readonly TimeSpan MoonLinkWindowsMaxAge = TimeSpan.FromMinutes(5);

    /// <summary>
    /// The Moon at the real time (never the map time, so scrubbing the map cannot move hardware), or null when
    /// Track Moon is off or the Moon is outside the limits. Cached briefly because the rotator, the radio and the
    /// UI all ask within the same tick.
    /// </summary>
    private MoonTrackingSolution? GetMoonTrackingSolution()
    {
        var settings = _settings.Current;
        var eme = settings.Eme;
        if (eme is null || !eme.TrackMoon)
        {
            _moonSolution = null;
            _moonSolutionAtUtc = DateTime.MinValue;
            return null;
        }

        var now = DateTime.UtcNow;
        if (_moonSolutionAtUtc != DateTime.MinValue && now - _moonSolutionAtUtc < MoonSolutionMaxAge
            && now >= _moonSolutionAtUtc)
            return _moonSolution;

        var site = settings.GroundStation;
        var rig = settings.Rig;
        var leadSeconds = rig.DopplerCatLeadEnabled
            ? Math.Clamp(rig.DopplerCatLeadMs, 0, DopplerCatLead.UserLeadMsMax) / 1000.0
            : 0.0;
        _moonSolution = MoonTracking.Build(
            now,
            new StationPosition(site.LatitudeDeg, site.LongitudeDeg, site.AltitudeMetersAsl),
            eme,
            site.HorizonMask,
            leadSeconds);
        _moonSolutionAtUtc = now;
        return _moonSolution;
    }

    private RigSettings GetRigSettingsForController() =>
        _dualRadioLegSwap.Resolve(_settings.Current.Rig);

    private void ToggleDualRadioLegSwap()
    {
        if (!DualRadioLegSwap.CanSwap(_settings.Current.Rig))
        {
            ClearDualRadioLegSwap();
            return;
        }

        _dualRadioLegSwap.SetSwapped(!_dualRadioLegSwap.Swapped);
        Frequencies.SetDualRadioLegsSwapped(_dualRadioLegSwap.Swapped);
        RefreshRigFromOverlay(reinitializePass: true);
    }

    private void ClearDualRadioLegSwap()
    {
        if (!_dualRadioLegSwap.Swapped && !Frequencies.DualRadioLegsSwapped)
        {
            Frequencies.RefreshDualRadioSwapUi();
            return;
        }

        _dualRadioLegSwap.SetSwapped(false);
        Frequencies.SetDualRadioLegsSwapped(false);
    }

    private void SyncDualRadioLegSwapAfterSettings()
    {
        if (!DualRadioLegSwap.CanSwap(_settings.Current.Rig))
            ClearDualRadioLegSwap();
        else
            Frequencies.SetDualRadioLegsSwapped(_dualRadioLegSwap.Swapped);
    }

    private bool? GetCatPausedOverride()
    {
        var rig = _settings.Current.Rig;
        return RigCatPaused != rig.CatUpdatesPaused ? RigCatPaused : null;
    }

    private void PushCloudlogRadio(SatelliteTrackState? focused)
    {
        var cloudlog = _settings.Current.Cloudlog;
        if (!cloudlog.Enabled
            || string.IsNullOrWhiteSpace(cloudlog.BaseUrl)
            || string.IsNullOrWhiteSpace(cloudlog.ApiKey))
        {
            return;
        }

        // The radio is on the Moon while Track Moon is on, so the satellite's frequencies would be wrong.
        var update = Frequencies.TryBuildCloudlogUpdate(IsTrackingMoon ? null : focused);
        _cloudlog.Publish(cloudlog, update);
    }

    private void PushSatelliteLink(SatelliteTrackState? focused, bool force = false)
    {
        if (_settings.Current.SatelliteLink is not { Enabled: true } || !_satelliteLink.IsListening)
            return;

        if (IsTrackingMoon)
        {
            var moon = GetMoonTrackingSolution();
            if (moon is null)
            {
                _satelliteLink.Publish(null, null, force);
                return;
            }

            var now = DateTime.UtcNow;
            var emeFrame = BuildSatelliteLinkEmeFrame(now);
            var window = FindMoonLinkWindow(now);
            _satelliteLink.Publish(moon.RotatorTarget, moon.RigContext, force, emeFrame, window);
            return;
        }

        var context = Frequencies.TryBuildRigTrackingContext(focused);
        _satelliteLink.Publish(focused, context, force);
    }

    /// <summary>
    /// Live EME figures for Satellite link at wall-clock UTC (same clock as Moon hardware tracking).
    /// </summary>
    private EmeFrame? BuildSatelliteLinkEmeFrame(DateTime utc)
    {
        var settings = _settings.Current;
        var eme = settings.Eme;
        if (eme is null)
            return null;

        var site = settings.GroundStation;
        var station = new StationPosition(site.LatitudeDeg, site.LongitudeDeg, site.AltitudeMetersAsl);
        return EmeFrameBuilder.Build(
            utc,
            station,
            eme,
            site.HorizonMask,
            next: null,
            frequencyIsUsable: true,
            solarFlux: eme.EffectiveSolarFlux());
    }

    /// <summary>
    /// Current home Moon window if the Moon is up, otherwise the next rise/set window within 48 hours.
    /// </summary>
    private PassInfo? FindMoonLinkWindow(DateTime utc)
    {
        var settings = _settings.Current;
        var eme = settings.Eme;
        if (eme is null)
            return null;

        var site = settings.GroundStation;
        var station = new StationPosition(site.LatitudeDeg, site.LongitudeDeg, site.AltitudeMetersAsl);
        var rule = new MoonVisibilityRule(
            eme.ElevationLimitDeg,
            eme.MaximumElevationDeg,
            eme.UseHorizonMask ? site.HorizonMask : null);
        var key = string.Join(
            '|',
            site.LatitudeDeg.ToString("F4", System.Globalization.CultureInfo.InvariantCulture),
            site.LongitudeDeg.ToString("F4", System.Globalization.CultureInfo.InvariantCulture),
            eme.ElevationLimitDeg.ToString("F1", System.Globalization.CultureInfo.InvariantCulture),
            eme.MaximumElevationDeg.ToString("F1", System.Globalization.CultureInfo.InvariantCulture),
            eme.UseHorizonMask,
            utc.Date.Ticks);

        if (_moonLinkWindows is null
            || key != _moonLinkWindowsKey
            || utc - _moonLinkWindowsAtUtc > MoonLinkWindowsMaxAge
            || utc < _moonLinkWindowsAtUtc)
        {
            _moonLinkWindows = MoonWindows.Find(rule, station, utc.AddHours(-1), utc.AddHours(48));
            _moonLinkWindowsKey = key;
            _moonLinkWindowsAtUtc = utc;
        }

        PassInfo? next = null;
        foreach (var pass in _moonLinkWindows)
        {
            if (pass.AosUtc <= utc && utc < pass.LosUtc)
                return pass;
            if (pass.AosUtc > utc && (next is null || pass.AosUtc < next.AosUtc))
                next = pass;
        }

        return next;
    }

    private void ApplySatelliteLinkSettings()
    {
        _satelliteLink.ApplySettings(_settings.Current.SatelliteLink ?? new SatelliteLinkSettings());
        UpdateSatelliteLinkStatusDisplay();
    }

    IReadOnlyList<OscarWatch.Core.RemoteLink.RemoteLinkSatellite> OscarWatch.Core.RemoteLink.IRemoteStationSelector.ListSatellites()
    {
        var states = LiveStates.Count > 0 ? LiveStates : _liveTracking.GetSnapshot();
        var focused = FocusedNoradId ?? "";
        var now = PassUtc.Normalize(DateTime.UtcNow);
        var scheduled = _settings.Current.ScheduledPasses ?? [];
        IReadOnlyList<PassInfo> passes = _remoteLinkPasses.Count > 0
            ? _remoteLinkPasses
            : Passes.OfType<PassRowViewModel>().Select(p => p.Source).ToList();
        var nextPasses = OscarWatch.Core.RemoteLink.RemoteLinkPasses.NextBySatellite(passes, now, scheduled);
        return states
            .Select(track => new OscarWatch.Core.RemoteLink.RemoteLinkSatellite
            {
                NoradId = track.NoradId,
                Name = track.Name,
                AzimuthDeg = track.LookAngles?.AzimuthDeg,
                ElevationDeg = track.LookAngles?.ElevationDeg,
                Focused = !IsMoonMode && string.Equals(track.NoradId, focused, StringComparison.Ordinal),
                AutoStarred = AutoPassTracker.UsesStarredSet(_settings.Current.AutoPassNoradIds)
                    && AutoPassTracker.IsInAutoSet(track.NoradId, _settings.Current.AutoPassNoradIds)
                    && !string.Equals(track.NoradId, MoonWindows.MoonId, StringComparison.OrdinalIgnoreCase),
                NextPass = NextRemotePass(track.NoradId, nextPasses, now, scheduled)
            })
            .ToList();
    }

    private OscarWatch.Core.RemoteLink.RemoteLinkPass? NextRemotePass(
        string noradId,
        IReadOnlyDictionary<string, OscarWatch.Core.RemoteLink.RemoteLinkPass> nextPasses,
        DateTime now,
        IReadOnlyList<ScheduledPassEntry> scheduled)
    {
        if (string.Equals(noradId, MoonWindows.MoonId, StringComparison.OrdinalIgnoreCase))
        {
            var window = FindMoonLinkWindow(now);
            if (window is not null)
                return OscarWatch.Core.RemoteLink.RemoteLinkPasses.ToNextPass(window, now, scheduled);
        }

        return nextPasses.TryGetValue(noradId ?? "", out var pass) ? pass : null;
    }

    OscarWatch.Core.RemoteLink.RemoteLinkStationHealth OscarWatch.Core.RemoteLink.IRemoteStationSelector.ReadHealth()
    {
        var rig = _rig.GetStatus();
        var rotator = _rotator.GetPositionStatus();
        return new OscarWatch.Core.RemoteLink.RemoteLinkStationHealth
        {
            RigEnabled = _settings.Current.Rig?.Enabled == true,
            RigConnected = rig.IsConnected,
            CatPaused = RigCatPaused,
            RotatorEnabled = _settings.Current.Rotator?.Enabled == true,
            RotatorConnected = rotator.IsConnected
        };
    }

    bool OscarWatch.Core.RemoteLink.IRemoteStationSelector.TrySetStandby(bool enabled)
    {
        if (IsStandby != enabled)
            ToggleStandby();
        return IsStandby == enabled;
    }

    OscarWatch.Core.RemoteLink.RemoteLinkAutoPassState OscarWatch.Core.RemoteLink.IRemoteStationSelector.ReadAutoPass()
    {
        var hold = IsAutoPassTracking
            && AutoPassTracker.IsHoldActive(DateTime.UtcNow, _autoPassHoldUntilUtc, _autoPassHoldWithoutPass);
        return new OscarWatch.Core.RemoteLink.RemoteLinkAutoPassState
        {
            Enabled = IsAutoPassTracking,
            Hold = hold,
            HoldNoradId = hold ? _autoPassHoldNoradId ?? "" : ""
        };
    }

    bool OscarWatch.Core.RemoteLink.IRemoteStationSelector.TrySetAutoPassTracking(bool enabled)
    {
        IsAutoPassTracking = enabled;
        return IsAutoPassTracking == enabled;
    }

    OscarWatch.Core.RemoteLink.RemoteLinkStarResult OscarWatch.Core.RemoteLink.IRemoteStationSelector.TrySetAutoPassStar(
        string noradId,
        bool starred)
    {
        var id = (noradId ?? "").Trim();
        var states = LiveStates.Count > 0 ? LiveStates : _liveTracking.GetSnapshot();
        var match = states.FirstOrDefault(s => string.Equals(s.NoradId, id, StringComparison.OrdinalIgnoreCase));
        if (match is null)
            return OscarWatch.Core.RemoteLink.RemoteLinkStarResult.SatelliteNotFound;
        id = match.NoradId;
        if (string.Equals(id, MoonWindows.MoonId, StringComparison.OrdinalIgnoreCase))
            return OscarWatch.Core.RemoteLink.RemoteLinkStarResult.NotStarable;

        var current = _settings.Current.AutoPassNoradIds ?? [];
        var already = AutoPassTracker.IsInAutoSet(id, current) && AutoPassTracker.UsesStarredSet(current);
        if (already != starred)
        {
            _settings.Current.AutoPassNoradIds = [.. AutoPassTracker.ToggleStar(current, id)];
            _settings.RequestSave();
            ApplyAutoStarFlagsToPassList();
            if (IsAutoPassTracking)
                ApplyAutoPassTracking(_liveTracking.GetLiveNowSnapshot());
        }

        return OscarWatch.Core.RemoteLink.RemoteLinkStarResult.Ok;
    }

    OscarWatch.Core.RemoteLink.RemoteLinkPttResult OscarWatch.Core.RemoteLink.IRemoteStationSelector.TrySetFrequencyPanelPtt(bool keyed)
    {
        if (!keyed)
        {
            ReleaseFrequencyPanelPtt();
            return OscarWatch.Core.RemoteLink.RemoteLinkPttResult.Ok;
        }

        RefreshFrequencyPanelPtt();
        if (!Frequencies.CanUseRemotePtt)
            return OscarWatch.Core.RemoteLink.RemoteLinkPttResult.Unavailable;
        if (Frequencies.PttBlocked || FrequencyPanelTransmitBusy())
            return OscarWatch.Core.RemoteLink.RemoteLinkPttResult.Blocked;
        if (Frequencies.IsPttKeyed)
            return OscarWatch.Core.RemoteLink.RemoteLinkPttResult.Ok;

        if (_rig.RequiresSameBandTransmitHold
            && !_rig.TryHoldSameBandTransmit(FrequencyPanelSameBandHold, TimeSpan.FromSeconds(1)))
        {
            Log.Warning("Frequency panel PTT refused: same-band uplink hold did not start");
            return OscarWatch.Core.RemoteLink.RemoteLinkPttResult.Unavailable;
        }

        _rig.SetPtt(true);
        _frequencyPanelPttKeyedAtUtc = DateTime.UtcNow;
        _frequencyPanelPttContext = FrequencyPanelPttContext();
        _frequencyPanelPttMarker?.MarkKeyed("Frequency panel", PttMethod.Cat);
        Frequencies.SetPttKeyed(true);
        return OscarWatch.Core.RemoteLink.RemoteLinkPttResult.Ok;
    }

    void OscarWatch.Core.RemoteLink.IRemoteStationSelector.ReleaseFrequencyPanelPtt() =>
        ReleaseFrequencyPanelPtt();

    OscarWatch.Core.RemoteLink.RemoteLinkScheduleResult OscarWatch.Core.RemoteLink.IRemoteStationSelector.TrySetPassScheduled(
        string noradId,
        DateTime? aosUtc,
        bool scheduled)
    {
        var id = (noradId ?? "").Trim();
        var states = LiveStates.Count > 0 ? LiveStates : _liveTracking.GetSnapshot();
        if (!states.Any(s => string.Equals(s.NoradId, id, StringComparison.OrdinalIgnoreCase)))
            return OscarWatch.Core.RemoteLink.RemoteLinkScheduleResult.SatelliteNotFound;
        if (!ScheduledPassReminder.CanSchedule(id))
            return OscarWatch.Core.RemoteLink.RemoteLinkScheduleResult.NotSchedulable;

        var now = PassUtc.Normalize(DateTime.UtcNow);
        IReadOnlyList<PassInfo> passes = _remoteLinkPasses.Count > 0
            ? _remoteLinkPasses
            : Passes.OfType<PassRowViewModel>().Select(p => p.Source).ToList();
        var pass = OscarWatch.Core.RemoteLink.RemoteLinkPasses.FindPass(passes, id, aosUtc, now);
        if (pass is null)
            return OscarWatch.Core.RemoteLink.RemoteLinkScheduleResult.PassNotFound;

        var current = _settings.Current.ScheduledPasses ?? [];
        if (ScheduledPassReminder.IsScheduled(current, pass.NoradId, pass.AosUtc) != scheduled)
        {
            _settings.Current.ScheduledPasses = ScheduledPassReminder.Toggle(current, pass.NoradId, pass.AosUtc);
            _settings.RequestSave();
            ApplyScheduledFlagsToPassList();
        }

        return OscarWatch.Core.RemoteLink.RemoteLinkScheduleResult.Ok;
    }

    bool OscarWatch.Core.RemoteLink.IRemoteStationSelector.TrySetMoonMode(bool enabled)
    {
        if (enabled)
        {
            if (!IsMoonMode)
                EnterMoonMode();
        }
        else if (IsMoonMode)
        {
            ExitMoonModeToPreviousSatellite();
        }

        return IsMoonMode == enabled;
    }

    async Task<string?> OscarWatch.Core.RemoteLink.IRemoteStationSelector.ReportSatelliteStatusAsync(string status)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            return await Dispatcher.UIThread.InvokeAsync(
                () => ((OscarWatch.Core.RemoteLink.IRemoteStationSelector)this).ReportSatelliteStatusAsync(status));
        }

        if (!TryParseReportStatus(status, out var value))
            return "status must be on, off, or telemetryOnly.";

        var satellite = Frequencies.SatelliteName;
        var modeType = Frequencies.SelectedMode?.Type;
        if (string.IsNullOrWhiteSpace(satellite) || satellite == "\u2014" || string.IsNullOrWhiteSpace(modeType))
            return "There is no focused satellite mode to report.";
        if (!Frequencies.CanReportSatelliteStatus)
            return "A status report is not available for this satellite right now.";

        var cfg = _settings.Current.SatelliteStatus;
        if (cfg is not { Enabled: true } || string.IsNullOrWhiteSpace(cfg.ApiToken))
            return "Satellite status reporting is not configured.";

        var request = new SatelliteStatusReportRequest(
            satellite,
            modeType,
            value,
            DateTime.UtcNow,
            NormalizeReportGridsquare(_settings.Current.GroundStation.GridSquare),
            $"OscarWatch-Tracker/{AppVersionHelper.GetDisplayVersionText()}");

        SatelliteStatusReportResult result;
        try
        {
            result = await _satelliteStatus.SubmitReportAsync(cfg, request).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            return ex.Message;
        }

        if (!result.Ok)
            return string.IsNullOrWhiteSpace(result.Message) ? "The status report failed." : result.Message;

        await Dispatcher.UIThread.InvokeAsync(() => _ = RefreshCommunityStatusAsync(force: true));
        return null;
    }

    private static bool TryParseReportStatus(string? status, out SatelliteStatusValue value)
    {
        value = SatelliteStatusValue.On;
        if (string.Equals(status, "on", StringComparison.OrdinalIgnoreCase))
            return true;
        if (string.Equals(status, "off", StringComparison.OrdinalIgnoreCase))
        {
            value = SatelliteStatusValue.Off;
            return true;
        }
        if (string.Equals(status, "telemetryOnly", StringComparison.OrdinalIgnoreCase))
        {
            value = SatelliteStatusValue.TelemetryOnly;
            return true;
        }

        return false;
    }

    bool OscarWatch.Core.RemoteLink.IRemoteStationSelector.TryFocusSatellite(string noradId)
    {
        var states = LiveStates.Count > 0 ? LiveStates : _liveTracking.GetSnapshot();
        if (!states.Any(s => string.Equals(s.NoradId, noradId, StringComparison.Ordinal)))
            return false;

        if (IsMoonMode)
        {
            ExitMoonModeToSatellite(noradId);
            return true;
        }

        if (string.Equals(FocusedNoradId, noradId, StringComparison.Ordinal))
            ApplySatelliteFocus(noradId);
        else
            FocusedNoradId = noradId;
        BeginAutoPassHoldIfNeeded(noradId);
        return true;
    }

    private void ApplyRemoteLinkSettings()
    {
        try
        {
            _remoteLink?.ApplySettings(_settings.Current.RemoteLink ?? new RemoteLinkSettings());
            _remoteVoice?.ApplySettings();
            UpdateRemoteLinkStatusDisplay();
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "Remote Link settings could not be applied");
        }
    }

    private void OnRemoteLinkStateChanged()
    {
        Dispatcher.UIThread.Post(UpdateRemoteLinkStatusDisplay, DispatcherPriority.Normal);
    }

    private void UpdateRemoteLinkStatusDisplay()
    {
        ShowRemoteLinkOk = false;
        ShowRemoteLinkWaiting = false;
        ShowRemoteLinkError = false;
        var settings = _settings.Current.RemoteLink ?? new RemoteLinkSettings();
        if (_remoteLink is null || !settings.Enabled)
            return;

        var port = RemoteLinkSettings.NormalizePort(settings.Port);
        var bindScope = settings.AllowLanClients
            ? _l.Get("Main.RemoteLink.Bind.Lan")
            : _l.Get("Main.RemoteLink.Bind.Local");
        var error = _remoteLink.LastError;

        if (!string.IsNullOrWhiteSpace(error) && !_remoteLink.IsListening)
        {
            ShowRemoteLinkError = true;
            RemoteLinkStatusText = _l.Get("Main.RemoteLink.Error");
            RemoteLinkStatusTooltip = _l.Get("Main.RemoteLink.Tooltip.Error", error);
            return;
        }

        var clients = _remoteLink.ClientCount;
        if (clients > 0)
        {
            ShowRemoteLinkOk = true;
            var voiceTx = _remoteVoice?.IsKeyed == true;
            RemoteLinkStatusText = voiceTx
                ? _l.Get("Main.RemoteLink.VoiceTx", clients)
                : _l.Get("Main.RemoteLink.Clients", clients);
            RemoteLinkStatusTooltip = _l.Get("Main.RemoteLink.Tooltip.Clients", port, bindScope, clients);
            return;
        }

        ShowRemoteLinkWaiting = true;
        RemoteLinkStatusText = _l.Get("Main.RemoteLink.Waiting");
        RemoteLinkStatusTooltip = _l.Get("Main.RemoteLink.Tooltip.Waiting", port, bindScope);
    }

    private void ApplyWsjtxUdpSettings()
    {
        _wsjtxUdp.ApplySettings(_settings.Current.WsjtxUdp ?? new WsjtxUdpSettings());
    }

    private void ApplyDxKeeperSettings()
    {
        _dxKeeper.ApplySettings(_settings.Current.DxKeeper ?? new DxKeeperSettings());
    }

    private void ApplyN3fjpSettings()
    {
        _n3fjp.ApplySettings(_settings.Current.N3fjp ?? new N3fjpSettings());
    }

    private void OnSatelliteLinkStateChanged()
    {
        Dispatcher.UIThread.Post(UpdateSatelliteLinkStatusDisplay, DispatcherPriority.Normal);
    }

    private void UpdateSatelliteLinkStatusDisplay()
    {
        var settings = _settings.Current.SatelliteLink ?? new SatelliteLinkSettings();
        ShowSatelliteLinkStatus = settings.Enabled;
        if (!settings.Enabled)
            return;

        var port = SatelliteLinkSettings.NormalizePort(settings.Port);
        var bindScope = settings.AllowLanClients
            ? _l.Get("Main.SatelliteLink.Bind.Lan")
            : _l.Get("Main.SatelliteLink.Bind.Local");
        var error = _satelliteLink.LastError;

        ShowSatelliteLinkOk = false;
        ShowSatelliteLinkWaiting = false;
        ShowSatelliteLinkError = false;

        if (!string.IsNullOrWhiteSpace(error) && !_satelliteLink.IsListening)
        {
            ShowSatelliteLinkError = true;
            SatelliteLinkStatusText = _l.Get("Main.SatelliteLink.Error");
            SatelliteLinkStatusTooltip = _l.Get("Main.SatelliteLink.Tooltip.Error", error);
            return;
        }

        var clients = _satelliteLink.ClientCount;
        if (clients > 0)
        {
            ShowSatelliteLinkOk = true;
            SatelliteLinkStatusText = _l.Get("Main.SatelliteLink.Clients", clients);
            SatelliteLinkStatusTooltip = _l.Get(
                "Main.SatelliteLink.Tooltip.Clients",
                port,
                bindScope,
                clients);
            return;
        }

        ShowSatelliteLinkWaiting = true;
        SatelliteLinkStatusText = _l.Get("Main.SatelliteLink.Waiting");
        SatelliteLinkStatusTooltip = _l.Get("Main.SatelliteLink.Tooltip.Waiting", port, bindScope);
    }

    private void OnCloudlogStateChanged()
    {
        Dispatcher.UIThread.Post(ApplyCloudlogStatus, DispatcherPriority.Normal);
    }

    private void ApplyCloudlogStatus()
    {
        var error = _cloudlog.LastError;
        if (!string.IsNullOrEmpty(error))
        {
            if (string.Equals(_lastCloudlogErrorShown, error, StringComparison.Ordinal))
                return;

            _lastCloudlogErrorShown = error;
            StatusText = _l.Get("Status.CloudlogError", error);
            return;
        }

        if (_lastCloudlogErrorShown is null)
            return;

        _lastCloudlogErrorShown = null;
        UpdateStatus();
    }

    private void UpdateComPortConflictState()
    {
        ShowComPortConflict = SerialPortConflictHelper.TryDescribeConflict(
            _settings.Current.Rotator,
            _settings.Current.Rig,
            _settings.Current.Gps,
            out var message);
        ComPortConflictText = ComPortConflictLocalizer.Localize(message, _l);
    }

    private void UpdateGpsStatusDisplay()
    {
        var gpsSettings = _settings.Current.Gps;
        var status = _gps.GetStatus();
        ShowGpsStatus = GpsStatusHelper.ShowGpsIndicator(gpsSettings);
        GpsHasFix = ShowGpsStatus && GpsStatusHelper.HasFix(status);
        ShowGpsTimeStatus = GpsStatusHelper.ShowGpsTimeIndicator(gpsSettings);
        GpsTimeActive = GpsStatusHelper.IsGpsTimeActive(gpsSettings, _gps.GetTrackingUtc());
        var grid = GpsStatusHelper.GridSquareForStatus(gpsSettings, GroundStation.GridSquare);
        GpsStatusText = grid is not null
            ? _l.Get("Main.Gps.StatusWithGrid", grid)
            : _l.Get("Main.Gps.Status");
        OnPropertyChanged(nameof(GpsNoFix));
        OnPropertyChanged(nameof(GpsTimeInactive));
    }

    private void TryApplyGpsStationUpdate()
    {
        var gpsSettings = _settings.Current.Gps;
        if (!gpsSettings.AutoUpdateStation || !gpsSettings.Enabled)
            return;

        var status = _gps.GetStatus();
        if (!status.HasFix
            || status.LatitudeDeg is not { } lat
            || status.LongitudeDeg is not { } lon)
            return;

        var gs = _settings.Current.GroundStation;
        var altChanged = gpsSettings.UseGpsAltitude
            && status.AltitudeMeters is { } alt
            && Math.Abs(gs.AltitudeMetersAsl - alt) > 0.5;
        var posChanged = Math.Abs(gs.LatitudeDeg - lat) > 0.00005
            || Math.Abs(gs.LongitudeDeg - lon) > 0.00005
            || altChanged;

        if (!posChanged)
            return;

        gs.LatitudeDeg = lat;
        gs.LongitudeDeg = lon;
        if (gpsSettings.UseGpsAltitude && status.AltitudeMeters is { } newAlt)
            gs.AltitudeMetersAsl = newAlt;

        _settings.SyncGridFromLatLon();
        _settings.SyncActiveStationFromGroundStation();
        RefreshGroundStationFromSettings();
        _liveTracking.RequestReload();

        if (DateTime.UtcNow - _lastGpsStationPersistUtc >= TimeSpan.FromSeconds(60))
        {
            _settings.RequestSave();
            _lastGpsStationPersistUtc = DateTime.UtcNow;
        }
    }

    partial void OnRigCatPausedChanged(bool value)
    {
        if (!_suppressCatPausePersist && _settings.Current.Rig.CatUpdatesPaused != value)
        {
            _settings.Current.Rig.CatUpdatesPaused = value;
            _settings.RequestSave();
        }

        SyncRigAfterOperationalModeChange();
    }

    private void SetRigCatPausedWithoutPersist(bool value)
    {
        _suppressCatPausePersist = true;
        try
        {
            RigCatPaused = value;
        }
        finally
        {
            _suppressCatPausePersist = false;
        }
    }

    internal bool PrepareForShutdown()
    {
        if (!IsStandby || _rigCatPausedBeforeStandby is not { } wasPaused)
            return false;

        if (_settings.Current.Rig.CatUpdatesPaused == wasPaused)
            return false;

        _settings.Current.Rig.CatUpdatesPaused = wasPaused;
        return true;
    }

    /// <summary>Disconnect CAT/rotator/GPS hardware before process exit so COM ports are released cleanly.</summary>
    internal void DisconnectHardwareForShutdown()
    {
        if (Interlocked.Exchange(ref _hardwareShutdownStarted, 1) != 0)
            return;

        CancelMoonSkyArcSearch();
        AppShutdownWatchdog.Start();

        // Stop UI ticks first so they cannot re-publish Update and reopen ports after Disconnect.
        _timer.Stop();
        _liveDisplayTimer?.Stop();

        try
        {
            OscarWatch.Hardware.TransmitActivity.AbortSstv();
            ReleaseFrequencyPanelPtt();
            _remoteVoice?.Halt();
            _cwUplinkAlign?.AbortForStandby();
            _cwKeyer?.Stop();
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "CW keyer stop during shutdown failed");
        }

        try
        {
            CancelPassRefresh();
            _liveTracking.Dispose();
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "Live tracking dispose during shutdown failed");
        }

        try
        {
            _rig.DisconnectAndWait();
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Rig disconnect during shutdown failed");
        }

        try
        {
            _rotator.DisconnectAndWait();
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Rotator disconnect during shutdown failed");
        }

        try
        {
            if (_recording.IsRecording)
                _recording.StopAsync().Wait(TimeSpan.FromSeconds(3));
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Recording stop during shutdown failed");
        }

        try
        {
            _gps.DisconnectAndWait();
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "GPS disconnect during shutdown failed");
        }
    }

    internal Task SaveSettingsAsync() => _settings.SaveAsync();

    private void UpdateRotatorDisplay()
    {
        if (!_settings.Current.Rotator.Enabled)
        {
            ShowRotatorStatus = false;
            SkyPlotRotatorAzimuthDeg = null;
            SkyPlotRotatorElevationDeg = null;
            return;
        }

        ShowRotatorStatus = true;
        ShowRotatorElevation = !_settings.Current.Rotator.IsAzimuthOnly;
        var status = _rotator.GetPositionStatus();
        IsRotatorEndStopHeld = status.IsEndStopHeld;
        IsRotatorEndStopReversing = status.IsEndStopReversing;
        _openManualRotator?.ApplyStatus(status);
        RotatorAzimuthText = FormatRotatorAzimuthText(status);
        RotatorElevationText = FormatRotatorElevationText(status);
        var rotatorIdentityMismatch = status.ConnectionKind == RotatorConnectionKind.IdentityMismatch;
        ShowRotatorLinkStatus = rotatorIdentityMismatch;
        RotatorLinkStatusText = rotatorIdentityMismatch
            ? _l.Get(
                "Hardware.IdentityMismatch",
                status.ConnectionDetail ?? "",
                DeviceIdentityNames.Rotator(_settings.Current.Rotator.Type))
            : "";
        IsRotatorParked = status.IsParked;
        CanParkRotator = status.IsConnected;
        CanStopRotator = status.IsConnected;
        IsRotatorTrackingHeld = status.IsTrackingHeld;
        IsKeyholeAvoidanceActive = status.IsKeyholeAvoidanceActive;
        IsPrePositioning = status.IsPrePositioning;
        if (!status.IsConnected)
        {
            RotatorStateBadgeText = "";
            IsRotatorStateActive = false;
        }
        else if (status.IsParked)
        {
            RotatorStateBadgeText = _l.Get("Main.Rotator.Parked");
            IsRotatorStateActive = false;
        }
        else if (status.IsPrePositioning)
        {
            RotatorStateBadgeText = "Pre-slew";
            IsRotatorStateActive = true;
        }
        else if (status.IsKeyholeAvoidanceActive)
        {
            RotatorStateBadgeText = "Keyhole";
            IsRotatorStateActive = true;
        }
        else if (status.IsTrackingHeld)
        {
            RotatorStateBadgeText = "Held";
            IsRotatorStateActive = false;
        }
        else if (IsStandby)
        {
            RotatorStateBadgeText = _l.Get("Main.Standby.Pause");
            IsRotatorStateActive = false;
        }
        else
        {
            RotatorStateBadgeText = "Tracking";
            IsRotatorStateActive = true;
        }
        UpdateSkyPlotRotatorPosition(status);
    }

    private void UpdateSkyPlotRotatorPosition(RotatorPositionStatus status)
    {
        if (!status.IsConnected)
        {
            SkyPlotRotatorAzimuthDeg = null;
            SkyPlotRotatorElevationDeg = null;
            return;
        }

        var beam = ResolveSkyPlotRotatorBeam(status, _settings.Current.Rotator.AzimuthOffsetDeg);
        SkyPlotRotatorAzimuthDeg = beam.AzimuthDeg;
        SkyPlotRotatorElevationDeg = beam.ElevationDeg;
    }

    private void UpdateSkyPlotPassPath()
    {
        var pass = FindSkyPlotPass(FocusedNoradId);
        SkyPlotPassPath = pass is null
            ? []
            : _tracking.BuildSkyPlotPassPath(pass, GroundStation);
    }

    internal static PassInfo? FindSkyPlotPass(string? noradId, IReadOnlyList<PassInfo> candidates, DateTime utcNow)
    {
        if (string.IsNullOrEmpty(noradId) || candidates.Count == 0)
            return null;

        var inProgress = candidates.FirstOrDefault(p =>
            string.Equals(p.NoradId, noradId, StringComparison.Ordinal)
            && p.AosUtc <= utcNow
            && utcNow < p.LosUtc);
        if (inProgress is not null)
            return inProgress;

        return candidates.FirstOrDefault(p =>
            string.Equals(p.NoradId, noradId, StringComparison.Ordinal)
            && p.LosUtc > utcNow);
    }

    private PassInfo? FindSkyPlotPass(string? noradId)
    {
        var candidates = TimelinePasses
            ?? Passes.OfType<PassRowViewModel>().Select(p => p.Source).ToList();
        return FindSkyPlotPass(noradId, candidates, DateTime.UtcNow);
    }

    /// <summary>
    /// Sky-plot rotator marker uses live polled azimuth (compass), not the commanded heading.
    /// CompassAzimuthDeg is the target satellite bearing, set as soon as Rotate or tracking starts.
    /// </summary>
    internal static int? ResolveSkyPlotRotatorAzimuthDeg(RotatorPositionStatus status, double azimuthOffsetDeg)
    {
        if (!status.IsConnected)
            return null;

        if (status.AzimuthDeg is { } mechanical)
            return (int)Math.Round(RotatorAzimuthPlanner.Normalize360(mechanical - azimuthOffsetDeg));

        return status.CompassAzimuthDeg
            ?? (status.CommandedAzimuthDeg is { } commanded
                ? (int)Math.Round(RotatorAzimuthPlanner.Normalize360(commanded - azimuthOffsetDeg))
                : null);
    }

    /// <summary>
    /// Sky-plot beam position. Flip mode commands azimuth + 180° and elevation 180° − sky
    /// elevation, so the marker is converted back to the direction the antenna is looking.
    /// </summary>
    internal static (int? AzimuthDeg, int? ElevationDeg) ResolveSkyPlotRotatorBeam(
        RotatorPositionStatus status,
        double azimuthOffsetDeg)
    {
        var azimuth = ResolveSkyPlotRotatorAzimuthDeg(status, azimuthOffsetDeg);
        double? elevation = status.ElevationDeg ?? status.CommandedElevationDeg;
        if (azimuth is null || elevation is null)
            return (null, null);

        if (status.IsKeyholeAvoidanceActive || status.IsPrePositioning)
        {
            azimuth = (int)Math.Round(RotatorAzimuthPlanner.Normalize360(azimuth.Value + 180.0));
            elevation = 180.0 - elevation.Value;
        }

        return (azimuth, (int)Math.Round(Math.Max(0, elevation.Value)));
    }

    internal static string FormatRotatorAzimuthText(RotatorPositionStatus status)
    {
        if (!status.IsConnected)
            return "—";

        if (status.CommandedAzimuthDeg is { } commanded
            && status.CompassAzimuthDeg is { } compass
            && commanded != compass)
            return $"{commanded}° ({compass}° sat)";

        // SPID reports signed angles down to -180°; 360-450° stays as the extended dial.
        if (status.AzimuthDeg is { } polled)
            return polled < 0
                ? $"{(int)Math.Round(RotatorAzimuthPlanner.Normalize360(polled))}°"
                : $"{polled}°";

        if (status.CommandedAzimuthDeg is { } commandedOnly)
            return $"{commandedOnly}°";

        return "—";
    }

    internal static string FormatRotatorElevationText(RotatorPositionStatus status)
    {
        if (!status.IsConnected)
            return "—";

        if (status.ElevationDeg is { } polled)
            return $"{polled}°";

        if (status.CommandedElevationDeg is { } commanded)
            return $"{commanded}°";

        return "—";
    }

    [RelayCommand]
    private void SetLiveMode()
    {
        if (IsStandby)
            ToggleStandby();
    }

    [RelayCommand]
    private void SetStandbyMode()
    {
        if (!IsStandby)
            ToggleStandby();
    }

    [RelayCommand]
    private void ToggleStandby()
    {
        IsStandby = !IsStandby;
        _trackerSnapshot.IsStandby = IsStandby;

        if (IsStandby)
        {
            OscarWatch.Hardware.TransmitActivity.AbortSstv();
            ReleaseFrequencyPanelPtt();
            _cwUplinkAlign?.AbortForStandby();
            _cwKeyer?.Stop();
            _rig.ReleaseForStandby();
            _rigCatPausedBeforeStandby = RigCatPaused;
            if (!RigCatPaused)
                SetRigCatPausedWithoutPersist(true);
            _rotator.SetStandby(true, _settings.Current.Rotator);
            StopPassRecordingForStandby();
            UpdatePassHighlightState();
        }
        else
        {
            var restorePaused = _rigCatPausedBeforeStandby ?? false;
            _rigCatPausedBeforeStandby = null;
            RigCatPaused = restorePaused;
            _rig.RequireIdentityRecheck();
            _rotator.SetStandby(false, _settings.Current.Rotator);
            RefreshRigFromOverlay(reinitializePass: true);
        }

        UpdateRotatorDisplay();
    }

    [RelayCommand(CanExecute = nameof(CanParkRotator))]
    private void ParkRotator()
    {
        _rotator.Park(_settings.Current.Rotator);
        UpdateRotatorDisplay();
    }

    [RelayCommand(CanExecute = nameof(CanStopRotator))]
    private void StopRotator()
    {
        _rotator.Stop(_settings.Current.Rotator);
        UpdateRotatorDisplay();
    }

    [RelayCommand(CanExecute = nameof(IsRotatorTrackingHeld))]
    private void ResumeRotatorTracking()
    {
        _rotator.ResumeTracking(_settings.Current.Rotator);
        UpdateRotatorDisplay();
    }

    [RelayCommand(CanExecute = nameof(ShowRotatorMenuItem))]
    private async Task OpenRotatorManualAsync()
    {
        var vm = App.Services.GetRequiredService<RotatorManualViewModel>();
        vm.Initialize(UpdateRotatorDisplay);
        var window = new RotatorManualWindow { DataContext = vm };
        if (App.MainWindow is null)
            return;

        _openManualRotator = vm;
        try
        {
            await window.ShowDialog(App.MainWindow);
        }
        finally
        {
            _openManualRotator = null;
            UpdateRotatorDisplay();
        }
    }

    [RelayCommand(CanExecute = nameof(CanToggleRigCatPause))]
    private void ToggleRigCatPause() => RigCatPaused = !RigCatPaused;

    private bool CanToggleRigCatPause() => !IsStandby && !ShowComPortConflict;

    private void UpdateRigDisplay(RigConnectionStatus? status = null)
    {
        if (!_settings.Current.Rig.Enabled)
        {
            ShowRigStatus = false;
            return;
        }

        ShowRigStatus = true;
        if (ShowComPortConflict)
        {
            RigStatusText = ComPortConflictText;
            RigReceiveText = "—";
            RigTransmitText = "—";
            IsRigConnectedAndTracking = false;
            return;
        }

        status ??= _rig.GetStatus();
        RigStatusText = RigStatusLocalizer.Localize(_l, status);
        RigReceiveText = FormatSidebarFrequency(status.LastReceiveHz, Frequencies.RadioReceiveText, status.IsConnected);
        RigTransmitText = FormatSidebarFrequency(status.LastTransmitHz, Frequencies.RadioTransmitText, status.IsConnected);
        IsRigConnectedAndTracking = status.IsConnected && !RigCatPaused && !IsStandby;
        TryShowTs2000SatlWarning(status);
    }

    private void SetFrequencyPanelPtt(bool key)
    {
        if (!key)
        {
            ReleaseFrequencyPanelPtt();
            return;
        }

        if (!Frequencies.ShowPttButton)
            return;

        ((OscarWatch.Core.RemoteLink.IRemoteStationSelector)this).TrySetFrequencyPanelPtt(true);
    }

    private void ReleaseFrequencyPanelPtt()
    {
        if (!Frequencies.IsPttKeyed && _frequencyPanelPttMarker?.Exists != true)
            return;

        _rig.SetPtt(false);
        _frequencyPanelPttMarker?.Clear();
        _frequencyPanelPttKeyedAtUtc = default;
        _frequencyPanelPttContext = null;
        Frequencies.SetPttKeyed(false);
    }

    private void RefreshFrequencyPanelPtt()
    {
        var status = _rig.GetStatus();
        var available = _settings.Current.Rig.Enabled
            && _settings.Current.Rig.FrequencyPanelPttEnabled
            && !IsStandby
            && !ShowComPortConflict
            && status.IsConnected
            && _rig.UplinkSupportsCatPtt
            && status.StatusKind != RigStatusKind.Ts790SameBandDownlinkOnly;
        var blocked = FrequencyPanelTransmitBusy();

        if (Frequencies.IsPttKeyed)
        {
            var timeout = FrequencyPanelPttTimeout.Resolve(_settings.Current.Rig.FrequencyPanelPttTimeoutSeconds);
            var expired = _frequencyPanelPttKeyedAtUtc != default
                && DateTime.UtcNow - _frequencyPanelPttKeyedAtUtc >= timeout;
            var contextChanged = !string.Equals(_frequencyPanelPttContext, FrequencyPanelPttContext(), StringComparison.Ordinal);
            var offered = available
                && (Frequencies.IsMoonMode || (Frequencies.HasTransponderData && !Frequencies.IsBeaconOnly));
            if (!offered || blocked || expired || contextChanged)
            {
                if (expired)
                    Log.Warning("Frequency panel PTT watchdog unkeyed the radio after {Seconds} s", timeout.TotalSeconds);
                ReleaseFrequencyPanelPtt();
            }
            else if (_rig.RequiresSameBandTransmitHold)
            {
                _rig.TryHoldSameBandTransmit(FrequencyPanelSameBandHold, TimeSpan.FromMilliseconds(250));
            }
        }

        Frequencies.SetPttAvailability(available, blocked);
        Frequencies.SetRemoteVoiceKeyed(_remoteVoice?.IsKeyed == true);
        if (Frequencies.IsPttKeyed)
            Frequencies.SetPttKeyed(true);
    }

    private void OnRemoteVoiceStateChanged()
    {
        Dispatcher.UIThread.Post(() =>
        {
            RefreshFrequencyPanelPtt();
            UpdateRemoteLinkStatusDisplay();
        }, DispatcherPriority.Normal);
    }

    private OscarWatch.Core.RemoteLink.RemoteVoiceStationSnapshot ReadRemoteVoiceStation()
    {
        var rig = _rig.GetStatus();
        var elevation = Frequencies.TryGetFocusedElevationDeg();
        var mode = Frequencies.SelectedMode;
        var linear = mode is not null && OscarWatch.Core.Radio.TransponderOperatingModes.SupportsCwUplinkToggle(mode);
        return new OscarWatch.Core.RemoteLink.RemoteVoiceStationSnapshot
        {
            Standby = IsStandby,
            RigEnabled = _settings.Current.Rig?.Enabled == true,
            RigConnected = rig.IsConnected,
            CatPaused = RigCatPaused,
            BeaconOnly = Frequencies.IsBeaconOnly,
            BelowHorizon = elevation is null || elevation < 0,
            SameBandDownlinkOnly = rig.StatusKind == RigStatusKind.Ts790SameBandDownlinkOnly,
            PanelPttKeyed = _frequencyPanelPttKeyedAtUtc != default,
            Ft4Running = _ft4Modem.IsRunning || _ft4Modem.IsTransmissionActive,
            TerminalTx = IsTerminalTransmitting(),
            CwTx = _cwKeyer?.IsSending == true,
            SstvTx = OscarWatch.Hardware.TransmitActivity.SstvTransmitting,
            FullDuplex = linear,
            OperatingStyle = Frequencies.IsCwOperatingStyleSelected ? "cw" : Frequencies.IsVoiceOperatingStyleSelected ? "voice" : "",
            RfPowerAvailable = rig.IsConnected
        };
    }

    private bool FrequencyPanelTransmitBusy() =>
        OscarWatch.Hardware.TransmitActivity.BlocksOtherTransmitters(OtherTransmitterBusy);

    /// <summary>True when anything other than SSTV has the transmitter.</summary>
    internal bool OtherThanSstvTransmitting() =>
        _frequencyPanelPttKeyedAtUtc != default
        || _cwUplinkAlign?.IsActive == true
        || OscarWatch.Hardware.TransmitActivity.VoiceTransmitting
        || OtherTransmitterBusy();

    private bool OtherTransmitterBusy()
    {
        if (OscarWatch.Hardware.TransmitActivity.VoiceTransmitting)
            return true;
        if (_ft4Modem.IsRunning || _ft4Modem.IsTransmissionActive)
            return true;
        if (_cwKeyer?.IsSending == true)
            return true;

        try
        {
            var terminal = App.Services?.GetService<OscarWatch.Terminal.TerminalService>();
            if (terminal?.BuiltInModem?.IsTransmitting == true)
                return true;
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "Frequency panel PTT could not read Terminal transmit state");
        }

        return false;
    }

    private static bool IsTerminalTransmitting()
    {
        try
        {
            var terminal = App.Services?.GetService<OscarWatch.Terminal.TerminalService>();
            return terminal?.BuiltInModem?.IsTransmitting == true;
        }
        catch
        {
            return false;
        }
    }

    private string FrequencyPanelPttContext() =>
        Frequencies.IsMoonMode
            ? "moon"
            : $"{Frequencies.SatelliteName}|{Frequencies.SelectedMode?.Type}";

    private void TryShowTs2000SatlWarning(RigConnectionStatus status)
    {
        if (status.StatusKind != RigStatusKind.Ts2000SatlUnconfirmed)
            return;

        var passKey = FocusedNoradId;
        if (string.IsNullOrWhiteSpace(passKey)
            || string.Equals(_ts2000SatlWarningPassKey, passKey, StringComparison.Ordinal))
            return;

        _ts2000SatlWarningPassKey = passKey;
        _ = ShowTs2000SatlWarningAsync();
    }

    private async Task ShowTs2000SatlWarningAsync()
    {
        if (App.MainWindow is null)
            return;

        try
        {
            await Ts2000SatlWarningDialog.ShowAsync(App.MainWindow, _l).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Failed to show TS-2000 SATL warning dialogue");
        }
    }

    private static string FormatSidebarFrequency(long? rigHz, string overlayText, bool rigConnected)
    {
        if (rigHz is { } hz && IcomCivCodec.IsValidSatelliteFrequencyHz(hz))
            return FrequencyDisplayFormat.FormatMHz(hz / 1000.0).Trim();

        if (rigConnected && !string.IsNullOrWhiteSpace(overlayText) && overlayText != "—")
            return overlayText.Trim();

        return "—";
    }

    private void ConfigurePassListRefreshTimer()
    {
        _passListRefreshTimer?.Stop();
        _passListRefreshTimer = new DispatcherTimer { Interval = PassListRefreshInterval };
        _passListRefreshTimer.Tick += async (_, _) => await RefreshPassesAsync();
        _passListRefreshTimer.Start();
    }

    private void ConfigureHamsAtRefreshTimer()
    {
        _hamsAtRefreshTimer?.Stop();
        _hamsAtRefreshTimer = null;

        if (!ShowHamsAtRovesPanel)
            return;

        var minutes = Math.Clamp(_settings.Current.HamsAt.RefreshIntervalMinutes, 1, 120);
        _hamsAtRefreshTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(minutes) };
        _hamsAtRefreshTimer.Tick += async (_, _) => await RefreshHamsAtRovesAsync();
        _hamsAtRefreshTimer.Start();
    }

    private async Task RefreshHamsAtRovesAsyncSafeAsync()
    {
        try
        {
            await RefreshHamsAtRovesAsync().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Warning(ex, "Hams.at rove refresh failed");
        }
    }

    private async Task RefreshHamsAtRovesAsync(bool bypassCache = false)
    {
        if (!ShowHamsAtRovesPanel)
        {
            HamsAtRoves.Clear();
            HamsAtRovesStatusText = "";
            return;
        }

        var result = await _hamsAtRoves.FetchUpcomingAsync(
            _settings.Current.HamsAt,
            bypassCache: bypassCache).ConfigureAwait(false);
        if (!result.Ok)
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                HamsAtRovesStatusText = FormatHamsAtError(result);
            });
            return;
        }

        var workable = result.Alerts.Where(a => a.IsWorkable).ToArray();
        var clockFormat = PassDisplayFormat.FromSettings(_settings.Current.Use24HourClock);
        var cloudlog = _settings.Current.Cloudlog;
        var checkGrids = _cloudlogLookup.CanCheckGrids(cloudlog);
        var rows = new List<HamsAtRoveRowViewModel>(workable.Length);

        foreach (var alert in workable)
        {
            IReadOnlyList<CloudlogGridCheckResult>? gridChecks = null;
            if (checkGrids && alert.Grids.Count > 0)
            {
                var checks = new List<CloudlogGridCheckResult>();
                foreach (var grid in HamsAtRoveRowViewModel.UniqueGrids(alert.Grids))
                {
                    var check = await _cloudlogLookup.CheckGridWorkedAsync(cloudlog, grid).ConfigureAwait(false);
                    if (check is not null)
                        checks.Add(check);
                }

                if (checks.Count > 0)
                    gridChecks = checks;
            }

            rows.Add(HamsAtRoveRowViewModel.From(
                alert,
                _settings.Current.DisplayTimesInUtc,
                clockFormat,
                gridChecks));
        }

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            HamsAtRoves.Clear();
            foreach (var row in rows)
                HamsAtRoves.Add(row);

            HamsAtRovesStatusText = HamsAtRoves.Count == 0
                ? _l.Get("Main.HamsAtRoves.Empty")
                : "";
        });
    }

    private string FormatHamsAtError(HamsAtFetchResult result) => result.ErrorKind switch
    {
        HamsAtFetchErrorKind.InvalidApiKey => _l.Get("Main.HamsAtRoves.InvalidApiKey"),
        HamsAtFetchErrorKind.RateLimited => _l.Get("Main.HamsAtRoves.RateLimited"),
        HamsAtFetchErrorKind.Timeout => _l.Get("Main.HamsAtRoves.Timeout"),
        HamsAtFetchErrorKind.Unavailable => _l.Get("Main.HamsAtRoves.Unavailable"),
        HamsAtFetchErrorKind.Network => _l.Get("Main.HamsAtRoves.Network"),
        HamsAtFetchErrorKind.UnexpectedResponse => _l.Get("Main.HamsAtRoves.UnexpectedResponse"),
        _ => _l.Get("Main.HamsAtRoves.LoadFailed")
    };

    private void PruneExpiredPasses()
    {
        var now = PassUtc.Normalize(DateTime.UtcNow);
        var removedAny = false;

        for (var i = Passes.Count - 1; i >= 0; i--)
        {
            if (Passes[i] is PassRowViewModel p && PassUtc.Normalize(p.LosUtc) <= now)
            {
                Passes.RemoveAt(i);
                removedAny = true;
            }
        }

        if (!removedAny)
            return;

        // Remove orphaned day headers (reverse scan)
        for (var i = Passes.Count - 1; i >= 0; i--)
        {
            if (Passes[i] is PassDayHeaderViewModel
                && (i + 1 >= Passes.Count || Passes[i + 1] is PassDayHeaderViewModel))
                Passes.RemoveAt(i);
        }
    }

    private void PublishActivePassForRotator(SatelliteTrackState? focused, bool suppress = false)
    {
        if (!_settings.Current.Rotator.Enabled || suppress)
        {
            if (_rotatorActivePassKey is not null)
            {
                _rotatorActivePassKey = null;
                _rotator.SetActivePass(null);
            }

            return;
        }

        var noradId = focused?.NoradId ?? FocusedNoradId;
        var pass = FindSkyPlotPass(noradId);
        var key = pass is null
            ? null
            : $"{pass.NoradId}|{pass.AosUtc.Ticks}";

        if (string.Equals(key, _rotatorActivePassKey, StringComparison.Ordinal))
            return;

        _rotatorActivePassKey = key;
        _rotator.SetActivePass(pass);
    }

    private SatelliteTrackState? EnrichRotatorTarget(SatelliteTrackState? state)
    {
        if (state is null || state.LookAngles is null)
            return state;

        var rotator = _settings.Current.Rotator;
        if (!rotator.Enabled || !rotator.SmartAzimuth450 || !rotator.SupportsSmartAzimuth450)
            return state;

        var ahead = _tracking.TryGetAheadAzimuthDeg(state.NoradId);
        if (ahead is null)
            return state;

        return new SatelliteTrackState
        {
            Name = state.Name,
            NoradId = state.NoradId,
            PaletteIndex = state.PaletteIndex,
            Subpoint = state.Subpoint,
            LookAngles = state.LookAngles,
            AheadAzimuthDeg = ahead,
            MotionHeadingDeg = state.MotionHeadingDeg,
            GroundTrack = state.GroundTrack,
            Footprint = state.Footprint,
            FootprintRadiusDeg = state.FootprintRadiusDeg,
            IsSunlit = state.IsSunlit
        };
    }

    private static SatelliteTrackState? GetFocusedTrackState(IReadOnlyList<SatelliteTrackState> states, string? focusedNoradId)
    {
        if (string.IsNullOrEmpty(focusedNoradId))
            return null;

        for (var i = 0; i < states.Count; i++)
        {
            if (string.Equals(states[i].NoradId, focusedNoradId, StringComparison.Ordinal))
                return states[i];
        }

        return null;
    }

    private void ProcessVoiceAnnouncements(IReadOnlyList<SatelliteTrackState> states)
    {
        var voiceSettings = _settings.Current.VoiceAnnouncements;
        if (voiceSettings is null || !voiceSettings.Enabled)
            return;

        if (!_speech.IsAvailable)
            return;

        _passAnnouncer.Process(states, voiceSettings, text =>
        {
            Log.Information("Voice announcement: {Text}", text);
            var voiceName = voiceSettings.VoiceName;
            _ = SpeakAnnouncementAsync(text, voiceName);
        });
    }

    private void ProcessScheduledPassReminders()
    {
        var schedule = _settings.Current.PassSchedule ?? new PassScheduleSettings();
        if (!schedule.SoundEnabled && !schedule.AlertEnabled)
            return;

        var scheduled = _settings.Current.ScheduledPasses;
        if (scheduled is null || scheduled.Count == 0)
            return;

        var upcoming = Passes.OfType<PassRowViewModel>().Select(p => p.Source).ToList();
        var hasMoonReminders = scheduled.Any(e =>
            string.Equals(e.NoradId, MoonWindows.MoonId, StringComparison.OrdinalIgnoreCase) && e.LosUtc is not null);
        if (upcoming.Count == 0 && !hasMoonReminders)
            return;

        var now = DateTime.UtcNow;
        var due = _scheduledPassReminder.Process(
            now,
            scheduled,
            upcoming,
            schedule.LeadMinutesBeforeAos);

        foreach (var pass in due)
        {
            _satelliteLink.PublishPassAlert(pass, now);
            try
            {
                _remoteLink?.PublishPassAlert(pass, now);
            }
            catch (Exception ex)
            {
                Log.Debug(ex, "Remote Link pass alert failed");
            }
            ShowScheduledPassAlert(pass, schedule);
        }
    }

    private void ShowScheduledPassAlert(PassInfo pass, PassScheduleSettings schedule)
    {
        Log.Information(
            "Scheduled pass reminder: {Satellite} AOS {AosUtc:u}",
            pass.SatelliteName,
            PassUtc.Normalize(pass.AosUtc));

        if (schedule.SoundEnabled)
        {
            try
            {
                _alertSound.PlayAlert();
            }
            catch (Exception ex)
            {
                Log.Debug(ex, "Scheduled pass alert sound failed");
            }
        }

        if (!schedule.AlertEnabled)
            return;

        var owner = App.MainWindow;
        try
        {
            owner?.Activate();
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "Failed to activate main window for scheduled pass alert");
        }

        var useUtc = _settings.Current.DisplayTimesInUtc;
        var clockFormat = PassDisplayFormat.FromSettings(_settings.Current.Use24HourClock);
        var aosText = PassDisplayFormat.FormatLocal(pass.AosUtc, clockFormat, useUtc: useUtc);
        var countdown = PassDisplayFormat.FormatCountdownToAos(DateTime.UtcNow, pass.AosUtc);
        var plotData = TryBuildScheduledPassPolarPlot(pass);
        ScheduledPassAlertWindow.Show(
            owner,
            pass.SatelliteName,
            countdown,
            aosText,
            plotData,
            _settings.Current.MinimumElevationDeg,
            GroundStation.HorizonMask,
            useUtc,
            _settings.Current.Use24HourClock);
    }

    private PassPolarPlotData? TryBuildScheduledPassPolarPlot(PassInfo pass)
    {
        try
        {
            var satellite = _tleService.Catalog.FirstOrDefault(s => s.NoradId == pass.NoradId);
            if (satellite is null)
                return null;

            var propagator = App.Services.GetRequiredService<IOrbitPropagator>();
            if (!propagator.HasSatellite(pass.NoradId))
                propagator.LoadSatellite(satellite);

            return PassPolarPlotBuilder.Build(
                satellite,
                propagator,
                GroundStation,
                pass,
                useFullPass: true,
                pass.AosUtc,
                pass.LosUtc,
                _settings.Current.MinimumElevationDeg,
                includeMutualMarkers: false);
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "Scheduled pass polar plot build failed for {Satellite}", pass.SatelliteName);
            return null;
        }
    }

    public void ToggleAutoPassStar(PassRowViewModel row)
    {
        if (row.IsCelestialBody)
            return;

        _settings.Current.AutoPassNoradIds = [.. AutoPassTracker.ToggleStar(
            _settings.Current.AutoPassNoradIds,
            row.NoradId)];
        _settings.RequestSave();
        ApplyAutoStarFlagsToPassList();
        if (IsAutoPassTracking)
            ApplyAutoPassTracking(_liveTracking.GetLiveNowSnapshot());
    }

    public void TogglePassScheduled(PassRowViewModel row)
    {
        if (row.IsCelestialBody)
            return;
        var updated = ScheduledPassReminder.Toggle(
            _settings.Current.ScheduledPasses ?? [],
            row.NoradId,
            row.AosUtc);
        _settings.Current.ScheduledPasses = updated;
        _settings.RequestSave();
        ApplyScheduledFlagsToPassList();
    }

    public bool IsPassContextScheduled(PassRowViewModel? row) =>
        row is not null
        && ScheduledPassReminder.IsScheduled(
            _settings.Current.ScheduledPasses ?? [],
            row.NoradId,
            row.AosUtc);

    private void ApplyScheduledFlagsToPassList()
    {
        var scheduled = _settings.Current.ScheduledPasses ?? [];
        foreach (var pass in Passes.OfType<PassRowViewModel>())
            pass.IsScheduled = ScheduledPassReminder.IsScheduled(scheduled, pass.NoradId, pass.AosUtc);
    }

    partial void OnIsAutoPassTrackingChanged(bool value)
    {
        if (!value)
            ClearAutoPassHold();
        else
            ApplyAutoPassTracking(_liveTracking.GetLiveNowSnapshot());

        if (_settings.Current.AutoPassTrackingEnabled != value)
        {
            _settings.Current.AutoPassTrackingEnabled = value;
            _settings.RequestSave();
        }

        OnPropertyChanged(nameof(AutoPassTrackingToolTip));
    }

    private void ApplyAutoPassTracking(IReadOnlyList<SatelliteTrackState> states)
    {
        if (!IsAutoPassTracking || IsStandby || IsMoonMode)
            return;

        var now = DateTime.UtcNow;
        if (AutoPassTracker.IsHoldActive(now, _autoPassHoldUntilUtc, _autoPassHoldWithoutPass))
        {
            if (!string.IsNullOrEmpty(_autoPassHoldNoradId)
                && !string.Equals(FocusedNoradId, _autoPassHoldNoradId, StringComparison.Ordinal))
            {
                ApplyAutoPassFocus(_autoPassHoldNoradId);
            }

            return;
        }

        if (_autoPassHoldUntilUtc is not null || _autoPassHoldWithoutPass)
            ClearAutoPassHold();

        var chosen = AutoPassTracker.ChooseNoradId(
            now,
            BuildAutoPassCandidates(),
            BuildAutoPassElevations(states),
            _settings.Current.AutoPassNoradIds,
            FocusedNoradId);
        if (string.IsNullOrEmpty(chosen)
            || string.Equals(FocusedNoradId, chosen, StringComparison.Ordinal))
        {
            return;
        }

        ApplyAutoPassFocus(chosen);
    }

    private void ApplyAutoPassFocus(string noradId)
    {
        _autoPassApplyingFocus = true;
        try
        {
            if (string.Equals(FocusedNoradId, noradId, StringComparison.Ordinal))
                ApplySatelliteFocus(noradId);
            else
                FocusedNoradId = noradId;
        }
        finally
        {
            _autoPassApplyingFocus = false;
        }
    }

    private void BeginAutoPassHoldIfNeeded(string? noradId)
    {
        if (_autoPassApplyingFocus || !IsAutoPassTracking || IsStandby || IsMoonMode)
            return;
        if (string.IsNullOrWhiteSpace(noradId))
            return;

        var now = DateTime.UtcNow;
        var holding = AutoPassTracker.IsHoldActive(now, _autoPassHoldUntilUtc, _autoPassHoldWithoutPass);
        if (!holding)
        {
            var chosen = AutoPassTracker.ChooseNoradId(
                now,
                BuildAutoPassCandidates(),
                BuildAutoPassElevations(_liveTracking.GetLiveNowSnapshot()),
                _settings.Current.AutoPassNoradIds,
                FocusedNoradId);
            if (string.Equals(noradId, chosen, StringComparison.Ordinal))
                return;
        }

        _autoPassHoldNoradId = noradId;
        _autoPassHoldUntilUtc = AutoPassTracker.HoldUntilUtc(noradId, now, BuildAutoPassCandidates());
        _autoPassHoldWithoutPass = _autoPassHoldUntilUtc is null;
        OnPropertyChanged(nameof(AutoPassTrackingToolTip));
    }

    private void ClearAutoPassHold()
    {
        _autoPassHoldNoradId = null;
        _autoPassHoldUntilUtc = null;
        _autoPassHoldWithoutPass = false;
        OnPropertyChanged(nameof(AutoPassTrackingToolTip));
    }

    private List<AutoPassCandidate> BuildAutoPassCandidates()
    {
        var candidates = new List<AutoPassCandidate>();
        foreach (var row in Passes.OfType<PassRowViewModel>())
        {
            candidates.Add(new AutoPassCandidate(
                row.NoradId,
                row.AosUtc,
                row.LosUtc,
                row.Source.MaxElevationDeg,
                row.IsCelestialBody));
        }

        return candidates;
    }

    private static Dictionary<string, double?> BuildAutoPassElevations(IReadOnlyList<SatelliteTrackState> states)
    {
        var elevations = new Dictionary<string, double?>(StringComparer.Ordinal);
        foreach (var state in states)
        {
            elevations[state.NoradId] = state.LookAngles is { } look && double.IsFinite(look.ElevationDeg)
                ? look.ElevationDeg
                : null;
        }

        return elevations;
    }

    private void ApplyAutoStarFlagsToPassList()
    {
        var starred = _settings.Current.AutoPassNoradIds;
        var limitToStars = AutoPassTracker.UsesStarredSet(starred);
        foreach (var pass in Passes.OfType<PassRowViewModel>())
        {
            pass.IsAutoStarred = !pass.IsCelestialBody
                && limitToStars
                && AutoPassTracker.IsInAutoSet(pass.NoradId, starred);
        }
    }

    private void RematchScheduledPasses(IReadOnlyList<PassInfo> upcoming, DateTime coveredUntilUtc)
    {
        var rematched = ScheduledPassReminder.RematchAndPrune(
            _settings.Current.ScheduledPasses ?? [],
            upcoming,
            DateTime.UtcNow,
            coveredUntilUtc);
        var previous = _settings.Current.ScheduledPasses ?? [];
        if (ScheduledPassListsEqual(previous, rematched))
            return;

        _settings.Current.ScheduledPasses = rematched;
        _settings.RequestSave();
    }

    private static bool ScheduledPassListsEqual(
        IReadOnlyList<ScheduledPassEntry> a,
        IReadOnlyList<ScheduledPassEntry> b)
    {
        if (a.Count != b.Count)
            return false;

        for (var i = 0; i < a.Count; i++)
        {
            if (!string.Equals(a[i].NoradId, b[i].NoradId, StringComparison.Ordinal))
                return false;
            if (PassUtc.Normalize(a[i].AosUtc) != PassUtc.Normalize(b[i].AosUtc))
                return false;
        }

        return true;
    }

    private async Task SpeakAnnouncementAsync(string text, string voiceName)
    {
        var selectedVoice = string.IsNullOrWhiteSpace(voiceName) ? null : voiceName;
        try
        {
            await _speech.SpeakAsync(
                text,
                selectedVoice).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // Bluetooth/headset handover can transiently fail TTS output.
            // Retry once after a short delay and let the OS pick the default voice.
            Log.Warning(ex, "Voice announcement failed; retrying with default voice: {Text}", text);

            try
            {
                await Task.Delay(TimeSpan.FromMilliseconds(1200)).ConfigureAwait(false);
                await _speech.SpeakAsync(text, voiceName: null).ConfigureAwait(false);
                Log.Information("Voice announcement retry succeeded: {Text}", text);
            }
            catch (Exception retryEx)
            {
                Log.Warning(retryEx, "Voice announcement retry failed: {Text}", text);
            }
        }
    }

    private void UpdatePassHighlightState()
    {
        SyncRecordingPassIdentity();
        var now = DateTime.UtcNow;
        foreach (var pass in Passes.OfType<PassRowViewModel>())
            pass.UpdateDisplay(now, ImminentPassWindow, IsPassBeingRecorded(pass));
    }

    /// <summary>
    /// Apply REC / pass badges to rows before they hit the bound collection so a list rebuild
    /// cannot flash an empty or non-REC badge for a frame.
    /// </summary>
    private void ApplyPassListHighlights(IReadOnlyList<IPassListItem> items)
    {
        var rows = items.OfType<PassRowViewModel>().ToList();
        SyncRecordingPassIdentity(rows.Select(p => p.Source).ToList());
        var now = DateTime.UtcNow;
        foreach (var pass in rows)
            pass.UpdateDisplay(now, ImminentPassWindow, IsPassBeingRecorded(pass));
    }

    private void ReplacePassList(IReadOnlyList<IPassListItem> items)
    {
        var common = Math.Min(Passes.Count, items.Count);
        for (var i = 0; i < common; i++)
        {
            if (!ReferenceEquals(Passes[i], items[i]))
                Passes[i] = items[i];
        }

        for (var i = common; i < items.Count; i++)
            Passes.Add(items[i]);

        for (var i = Passes.Count - 1; i >= items.Count; i--)
            Passes.RemoveAt(i);
    }

    /// <summary>
    /// Rebuild the sidebar rows and put the previous highlight back. The restored row is a
    /// new object, so selection-changed must not treat that as a fresh satellite click.
    /// </summary>
    private void ReplacePassListKeepingSelection(
        IReadOnlyList<IPassListItem> items,
        string? selectedNorad,
        DateTime? selectedAos,
        Action? afterReplace = null)
    {
        _restoringPassListSelection = true;
        try
        {
            ReplacePassList(items);
            afterReplace?.Invoke();
            if (selectedNorad is not null)
                SelectedListItem = PassListSelection.FindMatchingRow(Passes, selectedNorad, selectedAos);
        }
        finally
        {
            _restoringPassListSelection = false;
        }
    }

    /// <summary>Remember which list row started recording so later passes with the same name stay unhighlighted.</summary>
    private void SyncRecordingPassIdentity(IReadOnlyList<PassInfo>? candidatePasses = null)
    {
        if (!_recording.IsRecording || AudioRecordingSessions.IsManualTest(_recording))
        {
            _recordingPassNoradId = null;
            _recordingPassAosUtc = null;
            _recordingStartedUtc = null;
            _recordingTransmitterPassKey = null;
            return;
        }

        var noradId = _recording.ActiveNoradId;
        if (string.IsNullOrEmpty(noradId))
        {
            _recordingPassNoradId = null;
            _recordingPassAosUtc = null;
            _recordingStartedUtc = null;
            _recordingTransmitterPassKey = null;
            return;
        }

        if (!string.Equals(_recordingPassNoradId, noradId, StringComparison.Ordinal))
        {
            _recordingPassNoradId = noradId;
            _recordingPassAosUtc = null;
            _recordingStartedUtc = DateTime.UtcNow;
        }

        _recordingStartedUtc ??= DateTime.UtcNow;

        // Re-bind after every pass-list refresh — predicted AOS can shift while recording continues.
        // Keep the previous AOS if lookup briefly fails so the REC badge does not flicker to Passing.
        var pass = FindPassForRecording(noradId, DateTime.UtcNow, candidatePasses);
        _recordingPassNoradId = noradId;
        if (pass is not null)
            _recordingPassAosUtc = pass.AosUtc;
    }

    private void StopPassRecordingForStandby()
    {
        if (_recording.IsRecording
            && !AudioRecordingSessions.IsManualTest(_recording)
            && !_isManualRecording)
        {
            _recordingTasks.Schedule(() => _recording.StopAsync(), "stop recording (standby)");
        }

        _passRecordingCoordinator.ResetTracking();
    }

    private bool IsPassBeingRecorded(PassRowViewModel pass) =>
        PassSidebarMerge.IsPassRecordingTarget(
            pass.Source,
            _recordingPassNoradId,
            _recordingPassAosUtc,
            _recordingStartedUtc,
            DateTime.UtcNow,
            isRecording: !IsStandby
                && _recording.IsRecording
                && !AudioRecordingSessions.IsManualTest(_recording));

    private PassInfo? FindPassForRecording(
        string noradId,
        DateTime utcNow,
        IReadOnlyList<PassInfo>? candidatePasses = null)
    {
        var rows = candidatePasses
            ?? Passes.OfType<PassRowViewModel>().Select(p => p.Source).ToList();
        return PassSidebarMerge.FindPassForRecording(rows, noradId, utcNow, _recordingStartedUtc);
    }

    private void ProcessPassRecording(IReadOnlyList<SatelliteTrackState> states)
    {
        var settings = _settings.Current.PassRecording ?? new PassRecordingSettings();

        // FT4 opens the same downlink capture path; keep pass recording off while the modem runs.
        if (_ft4Modem.IsRunning)
        {
            if (_recording.IsRecording && !AudioRecordingSessions.IsManualTest(_recording))
            {
                _isManualRecording = false;
                _recordingTasks.Schedule(() => _recording.StopAsync(), "stop recording (FT4 modem)");
            }

            _passRecordingCoordinator.ResetTracking();
            return;
        }

        if (_isManualRecording)
        {
            if (!_recording.IsRecording || AudioRecordingSessions.IsManualTest(_recording))
            {
                _isManualRecording = false;
            }
            else
            {
                NotifyRecordingTransmitterIfChanged();
                return;
            }
        }

        if (!settings.Enabled)
        {
            if (_recording.IsRecording && !AudioRecordingSessions.IsManualTest(_recording))
                _recordingTasks.Schedule(() => _recording.StopAsync(), "stop recording (disabled in settings UI)");
            _passRecordingCoordinator.ResetTracking();
            return;
        }

        if (IsStandby)
        {
            StopPassRecordingForStandby();
            return;
        }

        var focusedNorad = FocusedNoradId;
        var focused = string.IsNullOrEmpty(focusedNorad)
            ? null
            : states.FirstOrDefault(s => string.Equals(s.NoradId, focusedNorad, StringComparison.Ordinal));

        PassInfo? pass = null;
        if (!string.IsNullOrEmpty(focusedNorad))
            pass = FindPassForRecording(focusedNorad, DateTime.UtcNow);

        var (deviceId, deviceDisplayName, usingTerminalInput) = PassRecordingCaptureDevice.Resolve(
            settings,
            _settings.Current.Terminal?.BuiltIn,
            Frequencies.SelectedMode?.Type);

        // Packet/APRS leaves satellite mode on many radios; capture must follow Terminal's input
        // (often a USB data CODEC) instead of the sat-mode Recording device (for example DAX).
        if (_recording.IsRecording
            && !AudioRecordingSessions.IsManualTest(_recording)
            && PassRecordingCaptureDevice.ActiveDeviceDiffers(
                _recording.ActiveDeviceId,
                _recording.ActiveDeviceDisplayName,
                deviceId,
                deviceDisplayName))
        {
            _recordingTasks.Schedule(
                () => _recording.StopAsync(),
                usingTerminalInput
                    ? "stop recording (switch to Terminal input for packet)"
                    : "stop recording (switch to Settings recording input)");
            _passRecordingCoordinator.ResetTracking();
            return;
        }

        var captureSettings = settings;
        if (!string.Equals(settings.DeviceId, deviceId, StringComparison.Ordinal)
            || !string.Equals(settings.DeviceDisplayName, deviceDisplayName, StringComparison.Ordinal))
        {
            captureSettings = new PassRecordingSettings
            {
                Enabled = settings.Enabled,
                DeviceId = deviceId,
                DeviceDisplayName = deviceDisplayName,
                Format = settings.Format,
                Container = settings.Container,
                StartElevationDeg = settings.StartElevationDeg,
                StopElevationDeg = settings.StopElevationDeg,
                OutputFolder = settings.OutputFolder,
                PlaybackDeviceId = settings.PlaybackDeviceId,
                PlaybackDeviceDisplayName = settings.PlaybackDeviceDisplayName
            };
        }

        var startInfo = new PassRecordingStartInfo
        {
            PredictedAosUtc = pass?.AosUtc,
            PredictedLosUtc = pass?.LosUtc,
            StartElevationDeg = settings.StartElevationDeg,
            StopElevationDeg = settings.StopElevationDeg,
            InitialTransmitter = BuildCurrentTransmitterEvent()
        };

        _passRecordingCoordinator.Process(
            focusedNorad,
            focused,
            captureSettings,
            _recording,
            DateTime.UtcNow,
            startInfo,
            isManualRecording: _isManualRecording);

        NotifyRecordingTransmitterIfChanged();
    }

    [RelayCommand]
    private async Task ToggleManualRecordingAsync()
    {
        if (IsRecordingToggleBusy)
            return;

        IsRecordingToggleBusy = true;
        try
        {
            if (_recording.IsRecording && !AudioRecordingSessions.IsManualTest(_recording))
            {
                if (!_isManualRecording)
                    _passRecordingCoordinator.SuppressAutoRestartForCurrentPass(_recording.ActiveNoradId);

                _isManualRecording = false;
                await _recording.StopAsync().ConfigureAwait(true);
                StatusText = _l.Get("Main.Record.Stopped");
                UpdateRecordingUiState();
                UpdatePassHighlightState();
                return;
            }

            if (_ft4Modem.IsRunning)
            {
                StatusText = _l.Get("Main.Record.Ft4Busy");
                return;
            }

            var settings = _settings.Current.PassRecording ?? new PassRecordingSettings();
            var (deviceId, deviceDisplayName, _) = PassRecordingCaptureDevice.Resolve(
                settings,
                _settings.Current.Terminal?.BuiltIn,
                Frequencies.SelectedMode?.Type);

            var captureSettings = new PassRecordingSettings
            {
                Enabled = settings.Enabled,
                DeviceId = deviceId,
                DeviceDisplayName = deviceDisplayName,
                Format = settings.Format,
                Container = settings.Container,
                StartElevationDeg = settings.StartElevationDeg,
                StopElevationDeg = settings.StopElevationDeg,
                OutputFolder = settings.OutputFolder,
                PlaybackDeviceId = settings.PlaybackDeviceId,
                PlaybackDeviceDisplayName = settings.PlaybackDeviceDisplayName
            };

            if (!AudioRecordingSessions.HasConfiguredInputDevice(captureSettings))
            {
                ShowRecordingNoDeviceNotice = true;
                StatusText = _l.Get("Main.Record.NoDeviceStatus");
                return;
            }

            ShowRecordingNoDeviceNotice = false;

            var utcNow = DateTime.UtcNow;
            var hasSatFocus = !IsMoonMode && !string.IsNullOrWhiteSpace(FocusedNoradId);
            var noradId = hasSatFocus ? FocusedNoradId : null;
            var satName = hasSatFocus
                ? (LiveStates.FirstOrDefault(s => string.Equals(s.NoradId, noradId, StringComparison.Ordinal))?.Name
                    ?? SelectedSatelliteName)
                : null;

            PassInfo? pass = hasSatFocus && !string.IsNullOrEmpty(noradId)
                ? FindPassForRecording(noradId, utcNow)
                : null;

            var startInfo = new PassRecordingStartInfo
            {
                PredictedAosUtc = pass?.AosUtc,
                PredictedLosUtc = pass?.LosUtc,
                StartElevationDeg = captureSettings.StartElevationDeg,
                StopElevationDeg = captureSettings.StopElevationDeg,
                InitialTransmitter = BuildCurrentTransmitterEvent()
            };

            _isManualRecording = true;
            _activeRecordingSatelliteName = string.IsNullOrWhiteSpace(satName)
                ? AudioRecordingSessions.ManualRecordingFallbackName
                : satName.Trim();
            _recordingUiStartedUtc = utcNow;

            try
            {
                await PassRecordingCoordinator.StartManualRecordingAsync(
                    noradId,
                    satName,
                    captureSettings,
                    _recording,
                    utcNow,
                    startInfo).ConfigureAwait(true);

                StatusText = _l.Get("Main.Record.Started", _activeRecordingSatelliteName);
            }
            catch (Exception ex)
            {
                _isManualRecording = false;
                _activeRecordingSatelliteName = "";
                _recordingUiStartedUtc = null;
                Log.Warning(ex, "Manual pass recording failed to start");
                StatusText = _l.Get("Main.Record.StartFailed", ex.Message);
            }

            UpdateRecordingUiState();
            UpdatePassHighlightState();
        }
        finally
        {
            IsRecordingToggleBusy = false;
        }
    }

    [RelayCommand]
    private async Task OpenRecordingSettingsAsync()
    {
        ShowRecordingNoDeviceNotice = false;
        await OpenSettingsAsync("Recording").ConfigureAwait(true);
    }

    [RelayCommand]
    private void DismissRecordingNoDeviceNotice()
    {
        ShowRecordingNoDeviceNotice = false;
    }

    private void UpdateRecordingUiState()
    {
        var active = _recording.IsRecording && !AudioRecordingSessions.IsManualTest(_recording);
        if (!active)
        {
            _isManualRecording = false;
            _activeRecordingSatelliteName = "";
            _recordingUiStartedUtc = null;
            IsPassRecordingActive = false;
            RecordingButtonText = _l.Get("Main.Record.Button");
            RecordingButtonToolTip = _l.Get("Main.Record.Tooltip.Idle");
            RecordingBannerTitle = "";
            RecordingBannerDetail = "";
            return;
        }

        ShowRecordingNoDeviceNotice = false;
        _recordingUiStartedUtc ??= _recordingStartedUtc ?? DateTime.UtcNow;
        var elapsed = DateTime.UtcNow - _recordingUiStartedUtc.Value;
        if (elapsed < TimeSpan.Zero)
            elapsed = TimeSpan.Zero;

        var elapsedText = elapsed.TotalHours >= 1
            ? $"{(int)elapsed.TotalHours}:{elapsed.Minutes:00}:{elapsed.Seconds:00}"
            : $"{elapsed.Minutes:00}:{elapsed.Seconds:00}";

        var satLabel = _activeRecordingSatelliteName;
        if (string.IsNullOrWhiteSpace(satLabel))
        {
            var activeNorad = _recording.ActiveNoradId;
            satLabel = LiveStates.FirstOrDefault(s => string.Equals(s.NoradId, activeNorad, StringComparison.Ordinal))?.Name
                ?? (string.IsNullOrWhiteSpace(SelectedSatelliteName)
                    ? AudioRecordingSessions.ManualRecordingFallbackName
                    : SelectedSatelliteName);
        }

        var container = _settings.Current.PassRecording?.Container ?? RecordingContainerFormat.Wav;
        RecordingFormatBadge = container == RecordingContainerFormat.Mp3 ? "MP3" : "WAV";
        IsPassRecordingActive = true;
        RecordingButtonText = _l.Get("Main.Record.StopButton", elapsedText);
        RecordingButtonToolTip = _isManualRecording
            ? _l.Get("Main.Record.Tooltip.StopManual")
            : _l.Get("Main.Record.Tooltip.StopAuto");
        RecordingBannerTitle = _isManualRecording
            ? _l.Get("Main.Record.Banner.ManualTitle", satLabel)
            : _l.Get("Main.Record.Banner.AutoTitle", satLabel);

        var fileName = string.IsNullOrWhiteSpace(_recording.ActiveOutputPath)
            ? ""
            : Path.GetFileName(_recording.ActiveOutputPath);
        RecordingBannerDetail = string.IsNullOrWhiteSpace(fileName)
            ? _l.Get("Main.Record.Banner.ActiveFallback")
            : _l.Get("Main.Record.Banner.FileDetail", fileName);
    }

    private PassRecordingTransmitterEvent? BuildCurrentTransmitterEvent()
    {
        var mode = Frequencies.SelectedMode;
        if (mode is null)
            return null;

        return new PassRecordingTransmitterEvent
        {
            Utc = DateTime.UtcNow,
            ModeType = mode.Type ?? "",
            UplinkKHz = mode.UplinkKHz,
            DownlinkKHz = mode.DownlinkKHz,
            UplinkMode = mode.UplinkMode ?? "",
            DownlinkMode = mode.DownlinkMode ?? ""
        };
    }

    private void NotifyRecordingTransmitterIfChanged()
    {
        if (!_recording.IsRecording || AudioRecordingSessions.IsManualTest(_recording))
        {
            _recordingTransmitterPassKey = null;
            return;
        }

        var evt = BuildCurrentTransmitterEvent();
        if (evt is null)
            return;

        var key = evt.PassKey;
        if (string.Equals(_recordingTransmitterPassKey, key, StringComparison.Ordinal))
            return;

        _recordingTransmitterPassKey = key;
        _recording.NotifyTransmitterChange(evt);
    }

    /// <summary>
    /// Publishes the tracking worker snapshot to map/sky-plot bindings.
    /// Assigns the list reference once (no ObservableCollection clear/re-add churn).
    /// </summary>
    private void SyncLiveStates(IReadOnlyList<SatelliteTrackState> states)
    {
        if (ReferenceEquals(LiveStates, states))
            return;

        LiveStates = states;
    }

    private void UpdateLiveTelemetry(IReadOnlyList<SatelliteTrackState> states)
    {
        if (IsTrackingMoon)
        {
            UpdateMoonLiveTelemetry();
            return;
        }

        var target = GetFocusedTrackState(states, FocusedNoradId);

        if (target is null)
        {
            SelectedSatelliteName = "—";
            AzimuthText = "—";
            ElevationText = "—";
            RangeText = "—";
            AltitudeText = "—";
            ShowHorizonBadge = false;
            IsSelectedAboveHorizon = false;
            MoonPhaseSummaryText = "";
            ShowSunlightStatus = false;
            ClearSatelliteNotice();
            return;
        }

        SelectedSatelliteName = target.Name;
        AltitudeText = $"{target.Subpoint.AltitudeKm:F0} km";
        MoonPhaseSummaryText = "";
        ShowSunlightStatus = true;
        IsSatelliteSunlit = target.IsSunlit;
        UpdateSatelliteNotice(target.Name, target.NoradId);

        if (target.LookAngles is not { } la)
        {
            AzimuthText = "—";
            ElevationText = _l.Get("Main.Elevation.BelowHorizon");
            RangeText = "—";
            ShowHorizonBadge = true;
            IsSelectedAboveHorizon = false;
            return;
        }

        AzimuthText = $"{la.AzimuthDeg:F1}°";
        ElevationText = $"{la.ElevationDeg:F1}°";
        RangeText = $"{la.RangeKm:F0} km";
        ShowHorizonBadge = true;
        IsSelectedAboveHorizon = la.ElevationDeg >= 0;
    }

    private void UpdateMoonLiveTelemetry()
    {
        SelectedSatelliteName = _l.Get("Body.Moon");
        ShowSunlightStatus = false;
        ClearSatelliteNotice();

        var frame = Frequencies.Moon.Frame;
        if (frame is null)
        {
            Frequencies.Moon.Refresh();
            frame = Frequencies.Moon.Frame;
        }

        if (frame is null)
        {
            AzimuthText = "—";
            ElevationText = "—";
            RangeText = "—";
            AltitudeText = "—";
            ShowHorizonBadge = false;
            IsSelectedAboveHorizon = false;
            MoonPhaseSummaryText = "";
            MoonSkyAzimuthDeg = null;
            MoonSkyElevationDeg = null;
            return;
        }

        AzimuthText = $"{frame.Sample.AzimuthDeg:F1}°";
        ElevationText = $"{frame.Sample.ElevationDeg:F1}°";
        RangeText = $"{frame.Sample.DistanceKm:N0} km";
        AltitudeText = "";
        ShowHorizonBadge = true;
        IsSelectedAboveHorizon = frame.Sample.ElevationDeg >= 0;
        MoonPhaseSummaryText = Frequencies.Moon.PhaseTitleText;
        NextPassText = Frequencies.Moon.LiveBannerText;
        NextPassCountdownCompactText = Frequencies.Moon.LiveBannerText;
        NextPassTimeRangeText = "";
        MoonSkyAzimuthDeg = frame.Sample.AzimuthDeg;
        MoonSkyElevationDeg = frame.Sample.ElevationDeg;
        EnsureMoonSkyArc(frame.TimeUtc);
    }

    private void CancelMoonSkyArcSearch()
    {
        Interlocked.Increment(ref _moonSkyArcGeneration);
        var previous = Interlocked.Exchange(ref _moonSkyArcCts, null);
        if (previous is not null)
        {
            try { previous.Cancel(); } catch (ObjectDisposedException) { /* ignore */ }
        }
    }

    private void EnsureMoonSkyArc(DateTime utc)
    {
        var site = _settings.Current.GroundStation;
        var eme = _settings.Current.Eme;
        var key = $"{site.LatitudeDeg:F3}|{site.LongitudeDeg:F3}|{eme.ElevationLimitDeg:F1}|{eme.MaximumElevationDeg:F1}|{eme.UseHorizonMask}";
        if (key == _moonSkyArcKey && Math.Abs((utc - _moonSkyArcComputedUtc).TotalMinutes) < 15.0)
            return;

        _moonSkyArcKey = key;
        _moonSkyArcComputedUtc = utc;
        CancelMoonSkyArcSearch();
        var generation = Volatile.Read(ref _moonSkyArcGeneration);
        var cts = new CancellationTokenSource();
        var token = cts.Token;
        var superseded = Interlocked.Exchange(ref _moonSkyArcCts, cts);
        if (superseded is not null)
        {
            try { superseded.Cancel(); } catch (ObjectDisposedException) { /* ignore */ }
        }

        var station = new StationPosition(site.LatitudeDeg, site.LongitudeDeg, site.AltitudeMetersAsl);
        var rule = new MoonVisibilityRule(
            eme.ElevationLimitDeg,
            eme.MaximumElevationDeg,
            null);

        _ = Task.Run(() =>
        {
            try
            {
                var points = MoonSkyArcBuilder.Build(station, rule, utc, token);
                if (token.IsCancellationRequested)
                    return;
                Dispatcher.UIThread.Post(() =>
                {
                    if (generation != Volatile.Read(ref _moonSkyArcGeneration) || !IsMoonMode)
                        return;
                    MoonSkyArcPoints = points;
                });
            }
            catch (OperationCanceledException)
            {
                // Superseded by a newer request, Moon mode exit, or shutdown.
            }
            finally
            {
                Interlocked.CompareExchange(ref _moonSkyArcCts, null, cts);
                cts.Dispose();
            }
        });
    }

    private void UpdateMoonDxMarker()
    {
        if (EmeDxStation.TryParse(_settings.Current.Eme.DxLocator) is { } dx)
        {
            MoonDxCoordinate = new GeoCoordinate(dx.Position.LatitudeDeg, dx.Position.LongitudeDeg);
            MoonDxLocatorLabel = dx.Locator;
        }
        else
        {
            MoonDxCoordinate = null;
            MoonDxLocatorLabel = "";
        }
    }

    partial void OnSelectedListItemChanged(IPassListItem? value)
    {
        if (!PassListSelection.ShouldApplyFocusFromListSelection(_restoringPassListSelection))
            return;

        if (value is not PassRowViewModel row)
            return;

        if (row.IsCelestialBody)
        {
            if (row.Source.Body == CelestialBodyKind.Moon)
                EnterMoonMode();
            return;
        }

        if (IsMoonMode)
        {
            ExitMoonModeToSatellite(row.NoradId);
            BeginAutoPassHoldIfNeeded(row.NoradId);
            return;
        }

        if (string.Equals(FocusedNoradId, row.NoradId, StringComparison.Ordinal))
        {
            ApplySatelliteFocus(row.NoradId);
            return;
        }

        FocusedNoradId = row.NoradId;
        BeginAutoPassHoldIfNeeded(row.NoradId);
    }

    partial void OnFocusedNoradIdChanged(string? value)
    {
        _liveTracking.FocusedNoradId = value;
        _trackerSnapshot.FocusedNoradId = value;
        BeginAutoPassHoldIfNeeded(value);

        if (string.IsNullOrEmpty(value))
        {
            if (!_suppressMoonFocusExit)
                SoloFocusedSatellite = false;
            SkyPlotPassPath = [];
            return;
        }

        if (IsMoonMode && !_suppressMoonFocusExit)
            ClearMoonModeForSatelliteFocus(value);

        ApplySatelliteFocus(value);
        UpdateSkyPlotPassPath();

        // Keep a later pass of this satellite selected (radar view / schedule) instead of
        // snapping to the first row, which auto-scrolls the sidebar up.
        if (PassListSelection.IsRowForSatellite(SelectedListItem, value))
            return;

        var pass = PassListSelection.FindMatchingRow(Passes, value, aosUtc: null);
        if (pass is not null && !ReferenceEquals(SelectedListItem, pass))
            SelectedListItem = pass;
    }

    private void ApplySatelliteFocus(string noradId)
    {
        var states = LiveStates.Count > 0 ? LiveStates : _liveTracking.GetSnapshot();
        if (states.Count == 0)
            return;

        UpdateLiveTelemetry(states);
        var focused = GetFocusedTrackState(states, noradId);
        Frequencies.Update(focused, MapDisplayUtc);
        DxStation.Update(focused);
        PushCloudlogRadio(focused);
        PushSatelliteLink(focused, force: true);
        RefreshRigFromOverlay(reinitializePass: true);
    }

    private void SyncRigAfterOperationalModeChange()
    {
        if (!_settings.Current.Rig.Enabled || ShowComPortConflict)
            return;

        PublishRigTrackingContext();
        var focused = GetFocusedTrackState(_liveTracking.GetSnapshot(), FocusedNoradId);
        RefreshRigUi(focused);
    }

    private void UpdateNextPassCountdown()
    {
        if (IsTrackingMoon)
        {
            NextPassText = Frequencies.Moon.LiveBannerText;
            NextPassCountdownCompactText = Frequencies.Moon.LiveBannerText;
            NextPassTimeRangeText = "";
            return;
        }

        var now = DateTime.UtcNow;
        var rows = Passes.OfType<PassRowViewModel>().Where(p => !p.IsCelestialBody);
        PassRowViewModel? next = null;
        if (!string.IsNullOrEmpty(FocusedNoradId))
        {
            next = rows.FirstOrDefault(p =>
                string.Equals(p.NoradId, FocusedNoradId, StringComparison.Ordinal)
                && PassUtc.Normalize(p.LosUtc) >= PassUtc.Normalize(now));
        }

        next ??= rows.FirstOrDefault(p => PassUtc.Normalize(p.LosUtc) >= PassUtc.Normalize(now))
                 ?? rows.FirstOrDefault();

        if (next is null
            || !PassDisplayFormat.TryGetSidebarCountdown(now, next.AosUtc, next.LosUtc, out var toLos, out var remaining))
        {
            NextPassText = _l.Get("Main.Pass.None");
            NextPassCountdownCompactText = NextPassText;
            NextPassTimeRangeText = "";
            return;
        }

        var countdown = PassDisplayFormat.FormatCountdownHms(remaining);
        NextPassText = toLos
            ? _l.Get("Main.Pass.LosIn", next.SatelliteName, countdown)
            : _l.Get("Main.Pass.AosIn", next.SatelliteName, countdown);

        var satPrefix = next.SatelliteName + " ";
        NextPassCountdownCompactText = string.Equals(next.SatelliteName, SelectedSatelliteName, StringComparison.Ordinal)
            && NextPassText.StartsWith(satPrefix, StringComparison.Ordinal)
            ? NextPassText[satPrefix.Length..]
            : NextPassText;

        var clockFormat = _settings.Current.Use24HourClock
            ? ClockDisplayFormat.TwentyFourHour
            : ClockDisplayFormat.TwelveHour;
        var (aos, los) = PassDisplayFormat.FormatLocalTimes(
            next.AosUtc,
            next.LosUtc,
            useUtc: _settings.Current.DisplayTimesInUtc,
            clockFormat: clockFormat);
        NextPassTimeRangeText = $"{aos}–{los}";
    }

    private void UpdateStatus()
    {
        var catalogCount = _tleService.Catalog.Count;
        var count = _tleService.GetEnabledSatellites(_settings.Current).Count;
        var source = _tleService.ActiveSourceLabel;
        var ageSpan = _tleService.LastFetchedUtc.HasValue
            ? (DateTime.UtcNow - _tleService.LastFetchedUtc.Value).ToString(@"hh\:mm")
            : null;
        var tleAge = ageSpan is not null
            ? _l.Get("Status.TleAge", ageSpan, source)
            : catalogCount > 0
                ? _l.Get("Status.TleCached", source)
                : _l.Get("Status.TleNotLoadedShort");

        StatusText = catalogCount == 0
            ? _l.Get("Status.NoTle")
            : count == 0
                ? _l.Get("Status.LineNoSatellites", tleAge)
                : _l.Get("Status.SatellitesEnabled", tleAge, count);
    }

    [RelayCommand]
    private async Task OpenPassPlanningAsync()
    {
        var vm = App.Services.GetRequiredService<PassPlanningViewModel>();
        vm.Initialize();
        var window = new PassPlanningWindow { DataContext = vm };
        if (App.MainWindow is null)
            return;

        var appliedActive = await window.ShowDialog<bool?>(App.MainWindow) == true;
        if (!string.IsNullOrWhiteSpace(vm.ProfileIdToActivate)
            && _profiles is not null
            && vm.ProfileIdToActivate != _profiles.ActiveProfileId)
        {
            await SwitchToProfileAsync(vm.ProfileIdToActivate, discardUnsavedSettings: false).ConfigureAwait(true);
        }
        else if (appliedActive)
        {
            RefreshGroundStationFromSettings();
        }

        await RefreshPassesAsync();
        if (appliedActive)
            Tick();
    }

    private static EmePlannerWindow? _openEmePlannerWindow;

    private void OpenEmePlanner()
    {
        if (App.MainWindow is null)
            return;

        if (_openEmePlannerWindow is { IsVisible: true })
        {
            _openEmePlannerWindow.Activate();
            return;
        }

        var vm = App.Services.GetRequiredService<EmePlannerViewModel>();
        vm.InitializeFromMoonPanel(Frequencies.Moon.SelectedBand, Frequencies.Moon.DxLocatorText);
        var window = new EmePlannerWindow { DataContext = vm };
        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(_openEmePlannerWindow, window))
                _openEmePlannerWindow = null;
            vm.Dispose();
        };
        _openEmePlannerWindow = window;
        window.Show(App.MainWindow);
    }

    [RelayCommand]
    private void ToggleSoloFocusedSatellite()
    {
        if (!SoloFocusedSatellite)
        {
            if (string.IsNullOrEmpty(FocusedNoradId))
            {
                var states = _liveTracking.GetSnapshot();
                if (states.Count == 0)
                    return;

                FocusedNoradId = states[0].NoradId;
            }
        }

        SoloFocusedSatellite = !SoloFocusedSatellite;
    }

    [RelayCommand]
    private async Task OpenMutualPassFinderAsync()
    {
        var vm = App.Services.GetRequiredService<MutualPassViewModel>();
        vm.Initialize();
        var window = new MutualPassWindow { DataContext = vm };
        if (App.MainWindow is null)
            return;

        await window.ShowDialog(App.MainWindow);
    }

    public bool CanOpenPassVisualizer(PassRowViewModel? row) =>
        row is not null && _tleService.Catalog.Any(s => s.NoradId == row.NoradId);

    public PassVisualizerViewModel? CreatePassVisualizerViewModel(PassRowViewModel row)
    {
        if (row.IsCelestialBody || !CanOpenPassVisualizer(row))
            return null;

        var vm = App.Services.GetRequiredService<PassVisualizerViewModel>();
        vm.Initialize(
            row.Source,
            GroundStation,
            _settings.Current.DisplayTimesInUtc,
            _settings.Current.Use24HourClock,
            MinimumElevationDeg);
        return vm;
    }

    [RelayCommand]
    private async Task OpenSunlightPredictionAsync()
    {
        var vm = App.Services.GetRequiredService<SunlightPredictionViewModel>();
        try
        {
            await vm.InitializeAsync();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "TLE load failed while opening sunlight prediction");
            StatusText = _l.Get("Status.TleReloadFailed", DescribeTleFailure(ex));
            return;
        }

        var window = new SunlightPredictionWindow { DataContext = vm };
        if (App.MainWindow is null)
            return;

        await window.ShowDialog(App.MainWindow);
    }

    [RelayCommand]
    private async Task OpenDopplerPassInsightsAsync()
    {
        var vm = App.Services.GetRequiredService<DopplerPassInsightsViewModel>();
        await vm.LoadLatestCommand.ExecuteAsync(null).ConfigureAwait(true);
        var window = new DopplerPassInsightsWindow { DataContext = vm };
        if (App.MainWindow is null)
            return;

        await window.ShowDialog(App.MainWindow);
    }

    private static QsoLogbookWindow? _openLogbookWindow;
    private static PassRecordingPlayerWindow? _openRecordingPlayerWindow;
    private static Ft4Window? _openFt4Window;
    private static EarthViewWindow? _openEarthViewWindow;

    [RelayCommand]
    private void OpenQsoLogbook()
    {
        _trackerSnapshot.FocusedNoradId = FocusedNoradId;
        if (_openLogbookWindow is { IsVisible: true })
        {
            _openLogbookWindow.Activate();
            return;
        }

        var vm = App.Services.GetRequiredService<QsoLogbookViewModel>();
        var window = new QsoLogbookWindow { DataContext = vm };
        window.Closed += (_, _) => _openLogbookWindow = null;
        _openLogbookWindow = window;
        if (App.MainWindow is null)
            return;

        window.Show(App.MainWindow);
    }

    [RelayCommand]
    private async Task OpenPassRecordingPlayerAsync()
    {
        if (_openRecordingPlayerWindow is { IsVisible: true })
        {
            _openRecordingPlayerWindow.Activate();
            return;
        }

        if (App.MainWindow is null)
            return;

        var vm = App.Services.GetRequiredService<PassRecordingPlayerViewModel>();
        await vm.InitializeAsync().ConfigureAwait(true);
        var window = new PassRecordingPlayerWindow { DataContext = vm };
        window.Closed += (_, _) => _openRecordingPlayerWindow = null;
        _openRecordingPlayerWindow = window;
        window.Show(App.MainWindow);
    }

    /// <summary>Opens the Earth View, or brings it to the front if it is already open.</summary>
    [RelayCommand]
    private void OpenEarthView()
    {
        if (_openEarthViewWindow is { IsVisible: true })
        {
            _openEarthViewWindow.Activate();
            return;
        }

        if (App.MainWindow is null)
            return;

        var vm = new EarthViewViewModel(
            App.Services.GetRequiredService<ISettingsService>(),
            App.Services.GetRequiredService<ILiveTrackingService>(),
            App.Services.GetRequiredService<ILocalizationService>());
        var window = new EarthViewWindow { DataContext = vm };
        window.Closed += (_, _) => _openEarthViewWindow = null;
        _openEarthViewWindow = window;
        window.Show(App.MainWindow);
    }

    /// <summary>Switches the frequency panel, rotator, and radio into Moon (EME) mode.</summary>
    [RelayCommand]
    private void OpenMoon() => EnterMoonMode();

    /// <summary>Toggles Moon mode when clicking the Moon marker on the map.</summary>
    [RelayCommand]
    private void ToggleMoonMode()
    {
        if (IsMoonMode)
            ExitMoonModeToPreviousSatellite();
        else
            EnterMoonMode();
    }

    public void EnterMoonMode()
    {
        MoonModeTransition.Enter(_settings.Current.Eme, FocusedNoradId);
        ShowMoonOnMap = true;
        IsMoonMode = true;
        _settings.RequestSave();

        _suppressMoonFocusExit = true;
        try
        {
            FocusedNoradId = null;
        }
        finally
        {
            _suppressMoonFocusExit = false;
        }

        UpdateMoonDxMarker();
        OscarWatch.Hardware.TransmitActivity.AbortSstv();
        ReleaseFrequencyPanelPtt();
        Frequencies.SetMoonMode(true);
        UpdateMoonLiveTelemetry();
        OpenFt4Command.NotifyCanExecuteChanged();
        OpenFt8Command.NotifyCanExecuteChanged();
        Tick();
        RefreshRigFromOverlay(reinitializePass: true);
    }

    public void ExitMoonModeToPreviousSatellite() => ExitMoonModeToSatellite(explicitNoradId: null);

    private void ExitMoonModeToSatellite(string? explicitNoradId)
    {
        var states = LiveStates.Count > 0 ? LiveStates : _liveTracking.GetSnapshot();
        var available = states.Select(s => s.NoradId).ToList();
        var targetNorad = MoonModeTransition.ExitToSatellite(_settings.Current.Eme, available, explicitNoradId);

        IsMoonMode = false;
        MoonSkyAzimuthDeg = null;
        MoonSkyElevationDeg = null;
        MoonSkyArcPoints = [];
        _moonSkyArcKey = "";
        CancelMoonSkyArcSearch();
        _settings.RequestSave();

        ReleaseFrequencyPanelPtt();
        Frequencies.SetMoonMode(false);
        OpenFt4Command.NotifyCanExecuteChanged();
        OpenFt8Command.NotifyCanExecuteChanged();

        if (!string.IsNullOrEmpty(targetNorad))
        {
            FocusedNoradId = targetNorad;
            if (string.Equals(FocusedNoradId, targetNorad, StringComparison.Ordinal))
                ApplySatelliteFocus(targetNorad);
        }
        else
        {
            UpdateLiveTelemetry(states);
            UpdateNextPassCountdown();
            Tick();
            RefreshRigFromOverlay(reinitializePass: true);
        }
    }

    private void ClearMoonModeForSatelliteFocus(string satelliteNoradId)
    {
        _settings.Current.Eme.TrackMoon = false;
        _settings.Current.Eme.PreviousSatelliteNoradId = satelliteNoradId;
        IsMoonMode = false;
        MoonSkyAzimuthDeg = null;
        MoonSkyElevationDeg = null;
        MoonSkyArcPoints = [];
        _moonSkyArcKey = "";
        CancelMoonSkyArcSearch();
        _settings.RequestSave();
        ReleaseFrequencyPanelPtt();
        Frequencies.SetMoonMode(false);
        OpenFt4Command.NotifyCanExecuteChanged();
        OpenFt8Command.NotifyCanExecuteChanged();
    }

    /// <summary>Toggles plotting the Moon and its 0° visibility footprint on the world map.</summary>
    [RelayCommand]
    private void ToggleShowMoonOnMap()
    {
        ShowMoonOnMap = !ShowMoonOnMap;
        _settings.Current.Eme.ShowMoonOnMap = ShowMoonOnMap;
        _settings.RequestSave();
    }

    [RelayCommand(CanExecute = nameof(CanOpenFt4))]
    private void OpenFt4() => OpenFt4Window(ft8: false);

    [RelayCommand(CanExecute = nameof(CanOpenFt8))]
    private void OpenFt8() => OpenFt4Window(ft8: true);

    /// <summary>
    /// Opens the shared FT4 / FT8 window. The protocol follows the selected transponder, so the
    /// menu item first selects the matching transponder when the satellite has one. An open window
    /// is reused and restarts its modem through the normal mode change path.
    /// Opening FT4 from an FM row, including the SO-131 repeater, selects the USB FT4 path.
    /// </summary>
    private void OpenFt4Window(bool ft8)
    {
        _trackerSnapshot.FocusedNoradId = FocusedNoradId;
        var wanted = ft8
            ? Frequencies.AvailableModes.FirstOrDefault(Ft4SlotGate.IsFt8Transponder)
            : Ft4TransponderPicker.PickFt4(
                Frequencies.AvailableModes,
                Frequencies.SelectedMode);
        if (wanted is not null && !ReferenceEquals(Frequencies.SelectedMode, wanted))
            Frequencies.SelectedMode = wanted;

        if (_openFt4Window is { IsVisible: true })
        {
            _openFt4Window.Activate();
            return;
        }

        var vm = App.Services.GetRequiredService<Ft4ViewModel>();
        var window = new Ft4Window { DataContext = vm };
        window.Closed += (_, _) => _openFt4Window = null;
        _openFt4Window = window;
        if (App.MainWindow is null)
            return;

        window.Show(App.MainWindow);
    }

    private static SstvWindow? _openSstvWindow;

    [RelayCommand]
    private void OpenSstv()
    {
        _trackerSnapshot.FocusedNoradId = FocusedNoradId;
        if (_openSstvWindow is { IsVisible: true })
        {
            _openSstvWindow.Activate();
            return;
        }

        var vm = App.Services.GetRequiredService<SstvViewModel>();
        var window = new SstvWindow { DataContext = vm };
        window.Closed += (_, _) => _openSstvWindow = null;
        _openSstvWindow = window;
        if (App.MainWindow is null)
            return;

        window.Show(App.MainWindow);
    }

    private static SsdvWindow? _openSsdvWindow;

    [RelayCommand]
    private void OpenSsdv()
    {
        _trackerSnapshot.FocusedNoradId = FocusedNoradId;
        if (_openSsdvWindow is { IsVisible: true })
        {
            _openSsdvWindow.Activate();
            return;
        }

        var vm = App.Services.GetRequiredService<SsdvViewModel>();
        var window = new SsdvWindow { DataContext = vm };
        window.Closed += (_, _) => _openSsdvWindow = null;
        _openSsdvWindow = window;
        if (App.MainWindow is null)
            return;

        window.Show(App.MainWindow);
    }

    private static CwWindow? _openCwWindow;

    [RelayCommand]
    private void OpenCw()
    {
        _trackerSnapshot.FocusedNoradId = FocusedNoradId;
        if (_openCwWindow is { IsVisible: true })
        {
            _openCwWindow.Activate();
            return;
        }

        var vm = App.Services.GetRequiredService<CwViewModel>();
        var window = new CwWindow { DataContext = vm };
        window.Closed += (_, _) => _openCwWindow = null;
        _openCwWindow = window;
        if (App.MainWindow is null)
            return;

        window.Show(App.MainWindow);
    }

    private static TerminalWindow? _openTerminalWindow;

    [RelayCommand]
    private void OpenTerminal()
    {
        _trackerSnapshot.FocusedNoradId = FocusedNoradId;
        if (_openTerminalWindow is { IsVisible: true })
        {
            _openTerminalWindow.Activate();
            return;
        }

        var vm = App.Services.GetRequiredService<TerminalViewModel>();
        vm.PrepareForShow();
        var window = new TerminalWindow { DataContext = vm };
        window.Closed += (_, _) => _openTerminalWindow = null;
        _openTerminalWindow = window;
        if (App.MainWindow is null)
            return;

        window.Show(App.MainWindow);
    }

    private bool CanOpenFt4() =>
        !IsTrackingMoon
        && (Ft4SatelliteEligibility.IsAllowed(
                Frequencies.SatelliteName,
                FocusedNoradId,
                Frequencies.SelectedMode)
            || Frequencies.AvailableModes.Any(mode =>
                Ft4SlotGate.IsFt4Transponder(mode)
                && Ft4SatelliteEligibility.IsAllowed(
                    Frequencies.SatelliteName,
                    FocusedNoradId,
                    mode)));

    private bool CanOpenFt8() =>
        !IsTrackingMoon
        && Frequencies.AvailableModes.Any(mode =>
            Ft4SlotGate.IsFt8Transponder(mode)
            && Ft4SatelliteEligibility.IsAllowed(
                Frequencies.SatelliteName,
                FocusedNoradId,
                mode));

    [RelayCommand]
    private Task OpenSettingsAsync() => OpenSettingsAsync(initialTabTag: null);

    private async Task OpenSettingsAsync(string? initialTabTag)
    {
        if (App.MainWindow is null)
            return;

        if (_openSettingsWindow is { IsVisible: true } open)
        {
            if (!string.IsNullOrWhiteSpace(initialTabTag))
                open.SelectTabByTag(initialTabTag);
            open.Activate();
            return;
        }

        var vm = App.Services.GetRequiredService<SettingsViewModel>();
        try
        {
            var window = new SettingsWindow { DataContext = vm };
            if (!string.IsNullOrWhiteSpace(initialTabTag))
                window.SelectTabByTag(initialTabTag);

            _settingsWindowOpen = true;
            _openSettingsWindow = window;
            var closed = new TaskCompletionSource<bool?>();
            window.Closed += (_, _) => closed.TrySetResult(window.CloseResult);
            PlaceSettingsBesideMap(window, App.MainWindow);
            window.Show(App.MainWindow);
            var saved = await closed.Task == true;

            if (saved || vm.ProfileSwitchedOnLastClose)
            {
                await ApplyPersistedSettingsAsync().ConfigureAwait(true);

                if ((vm.LanguageChangedOnLastSave || vm.LanguageChangedOnProfileSwitch)
                    && await LanguageRestartWindow.ShowAsync(App.MainWindow).ConfigureAwait(true))
                {
                    AppRestart.Request();
                }
            }
            else
            {
                RestoreMapAppearancePreview();
            }

            RefreshProfileStatus();
        }
        finally
        {
            _openSettingsWindow = null;
            _settingsWindowOpen = false;
            vm.Dispose();
        }
    }

    /// <summary>
    /// Puts Settings on the right of the main window so the tracking map stays visible
    /// while map appearance is previewed.
    /// </summary>
    private static void PlaceSettingsBesideMap(SettingsWindow window, Window owner)
    {
        var scaling = owner.RenderScaling;
        var settingsWidthPx = window.Width * scaling;
        var settingsHeightPx = window.Height * scaling;
        var ownerWidthPx = owner.Bounds.Width * scaling;
        var x = owner.Position.X + Math.Max(0, ownerWidthPx - settingsWidthPx - 12);
        var y = owner.Position.Y + 36 * scaling;

        var screen = owner.Screens.ScreenFromWindow(owner);
        if (screen is not null)
        {
            var work = screen.WorkingArea;
            x = Math.Clamp(x, work.X, Math.Max(work.X, work.X + work.Width - settingsWidthPx));
            y = Math.Clamp(y, work.Y, Math.Max(work.Y, work.Y + work.Height - settingsHeightPx));
        }

        window.Position = new PixelPoint((int)Math.Round(x), (int)Math.Round(y));
    }

    /// <summary>Puts the tracking map back to the last saved appearance after Settings is cancelled.</summary>
    private void RestoreMapAppearancePreview()
    {
        UiScaleManager.Apply(_settings.Current.UiScalePercent);
        ShowFootprintMotionArrows = _settings.Current.ShowFootprintMotionArrows;
        ApplyFootprintAppearanceFromSettings();
        ShowGreylineOverlay = _settings.Current.ShowGreylineOverlay;
        ShowMultiTrackOverlay = _settings.Current.ShowMultiTrackOverlay;
        ApplyMapCentreFromSettings();
        ApplyMapBasemapStyleFromSettings();
    }

    public async Task MaybeShowFirstRunSetupWizardAsync()
    {
        if (AppLaunch.IsSidecar || !_settings.CanPersist || _settings.Current.SetupWizardCompleted)
            return;

        await ShowSetupWizardDialogAsync().ConfigureAwait(true);
    }

    [RelayCommand(CanExecute = nameof(ShowSetupWizardMenuItem))]
    private Task OpenSetupWizardAsync() => ShowSetupWizardDialogAsync();

    private async Task ShowSetupWizardDialogAsync()
    {
        if (App.MainWindow is null || _settingsWindowOpen)
            return;

        var vm = App.Services.GetRequiredService<SetupWizardViewModel>();
        try
        {
            var window = new SetupWizardWindow { DataContext = vm };
            _settingsWindowOpen = true;
            var saved = await window.ShowDialog<bool?>(App.MainWindow) == true;

            if (saved)
            {
                await ApplyPersistedSettingsAsync().ConfigureAwait(true);
            }
            else
            {
                await vm.MarkCompletedWithoutOverwritingAsync().ConfigureAwait(true);
            }

            RefreshProfileStatus();
        }
        finally
        {
            _settingsWindowOpen = false;
            vm.Dispose();
        }
    }

    [RelayCommand]
    private async Task OpenProfileSwitcherAsync()
    {
        if (_profiles is null || App.MainWindow is null)
            return;

        if (_settingsWindowOpen)
        {
            await SimpleConfirmDialog.ShowAsync(
                App.MainWindow,
                _l.Get("Profiles.Confirm.TitleGeneric"),
                _l.Get("Profiles.Error.SettingsOpen"));
            return;
        }

        var target = await SettingsProfileUi.PromptSwitchTargetAsync(App.MainWindow, _profiles, _l)
            .ConfigureAwait(true);
        if (string.IsNullOrWhiteSpace(target?.SwitchToProfileId) || target.SwitchToProfileId == _profiles.ActiveProfileId)
        {
            RefreshProfileStatus();
            return;
        }

        var previousId = _profiles.ActiveProfileId;
        await SwitchToProfileAsync(target.SwitchToProfileId, discardUnsavedSettings: false).ConfigureAwait(true);
        if (!string.IsNullOrWhiteSpace(target.DeleteAfterSwitchId)
            && target.DeleteAfterSwitchId == previousId
            && _profiles.ActiveProfileId != previousId)
        {
            _profiles.Delete(previousId);
            RefreshProfileStatus();
        }
    }

    [RelayCommand]
    private async Task OpenManageProfilesAsync()
    {
        if (_profiles is null || App.MainWindow is null)
            return;

        var managed = await new ManageSettingsProfilesWindow(_profiles, _l)
            .ShowDialog<ManageSettingsProfilesResult?>(App.MainWindow);
        RefreshProfileStatus();
        if (!string.IsNullOrWhiteSpace(managed?.SwitchToProfileId)
            && managed.SwitchToProfileId != _profiles.ActiveProfileId)
        {
            var previousId = _profiles.ActiveProfileId;
            await SwitchToProfileAsync(managed.SwitchToProfileId, discardUnsavedSettings: false)
                .ConfigureAwait(true);
            if (!string.IsNullOrWhiteSpace(managed.DeleteAfterSwitchId)
                && managed.DeleteAfterSwitchId == previousId
                && _profiles.ActiveProfileId != previousId)
            {
                _profiles.Delete(previousId);
                RefreshProfileStatus();
            }
        }
    }

    internal async Task SwitchToProfileAsync(string profileId, bool discardUnsavedSettings)
    {
        if (_profiles is null || App.MainWindow is null)
            return;

        var recordingActive = _recording.IsRecording && !AudioRecordingSessions.IsManualTest(_recording);
        var catConnected = _rig.GetStatus().IsConnected;
        if (!await SettingsProfileUi.ConfirmSwitchAsync(
                App.MainWindow,
                _profiles,
                _l,
                profileId,
                recordingActive,
                catConnected,
                discardUnsavedSettings).ConfigureAwait(true))
            return;

        var previousLanguage = LocalizationCulture.NormalizeLanguageCode(_settings.Current.UiLanguage);
        try
        {
            await _profiles.SwitchAsync(profileId).ConfigureAwait(true);
            AppLaunch.ClaimActiveProfile(_profiles.ActiveProfileId);
        }
        catch (SettingsProfileException ex)
        {
            await SimpleConfirmDialog.ShowAsync(
                App.MainWindow,
                _l.Get("Profiles.Confirm.TitleGeneric"),
                SettingsProfileUi.LocalizeError(ex, _l));
            return;
        }

        await ApplyPersistedSettingsAsync().ConfigureAwait(true);
        RefreshProfileStatus();

        var newLanguage = LocalizationCulture.NormalizeLanguageCode(_settings.Current.UiLanguage);
        if (!string.Equals(previousLanguage, newLanguage, StringComparison.OrdinalIgnoreCase)
            && await LanguageRestartWindow.ShowAsync(App.MainWindow).ConfigureAwait(true))
        {
            AppRestart.Request();
        }
    }

    private void RefreshProfileStatus()
    {
        if (_profiles is null)
        {
            ShowProfileSwitcher = false;
            ProfileStatusText = "";
            WindowTitle = _l.Get("App.Title");
            return;
        }

        ShowProfileSwitcher = _profiles.HasMultipleProfiles;
        ProfileStatusText = _l.Get("Profiles.StatusBar", _profiles.ActiveProfileName);
        WindowTitle = AppLaunch.IsSidecar || _profiles.HasMultipleProfiles
            ? _l.Get("App.TitleWithProfile", _l.Get("App.Title"), _profiles.ActiveProfileName)
            : _l.Get("App.Title");
    }

    private async Task OpenSatelliteStatusReportAsync()
    {
        if (App.MainWindow is null)
            return;

        var satellite = Frequencies.SatelliteName;
        var modeType = Frequencies.SelectedMode?.Type;
        if (string.IsNullOrWhiteSpace(satellite)
            || satellite == "—"
            || string.IsNullOrWhiteSpace(modeType))
            return;

        var cfg = _settings.Current.SatelliteStatus;
        if (cfg is not { Enabled: true } || string.IsNullOrWhiteSpace(cfg.ApiToken))
            return;

        var elevationDeg = Frequencies.TryGetFocusedElevationDeg();
        if (!SatelliteStatusReportFormatting.IsElevationReportable(elevationDeg))
        {
            StatusText = _l.Get("SatStatus.Report.BelowElevation");
            return;
        }

        var window = new SatelliteStatusReportWindow(satellite, modeType, _l);
        var confirmed = await window.ShowDialog<bool?>(App.MainWindow).ConfigureAwait(true) == true;
        if (!confirmed)
            return;

        var request = new SatelliteStatusReportRequest(
            satellite,
            modeType,
            window.SelectedStatus,
            DateTime.UtcNow,
            NormalizeReportGridsquare(_settings.Current.GroundStation.GridSquare),
            $"OscarWatch-Tracker/{AppVersionHelper.GetDisplayVersionText()}");

        SatelliteStatusReportResult result;
        try
        {
            result = await _satelliteStatus.SubmitReportAsync(cfg, request).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            StatusText = _l.Get("SatStatus.Report.Failed", ex.Message);
            return;
        }

        StatusText = result.Ok
            ? (result.Stored
                ? _l.Get("SatStatus.Report.Stored")
                : _l.Get("SatStatus.Report.Duplicate"))
            : _l.Get("SatStatus.Report.Failed", result.Message);

        if (result.Ok)
            _ = RefreshCommunityStatusAsync(force: true);
    }

    private void ConfigureSatelliteStatusRefreshTimer()
    {
        _satelliteStatusRefreshTimer?.Stop();
        _satelliteStatusRefreshTimer = null;

        if (!_settings.Current.SatelliteStatus.Enabled)
        {
            ClearCommunityStatusUi();
            return;
        }

        _communityStatusFeatureUnavailable = false;

        _satelliteStatusRefreshTimer = new DispatcherTimer();
        // When the API previously returned 404, force retries so a temporary outage can recover.
        // Reschedule with a fresh jittered delay each tick so clients do not stay phase-locked.
        _satelliteStatusRefreshTimer.Tick += (_, _) =>
        {
            ScheduleNextCommunityStatusRefresh();
            _ = RefreshCommunityStatusAsync(force: _communityStatusFeatureUnavailable);
        };
        ScheduleNextCommunityStatusRefresh();
    }

    private void ScheduleNextCommunityStatusRefresh()
    {
        if (_satelliteStatusRefreshTimer is null)
            return;

        _satelliteStatusRefreshTimer.Stop();
        _satelliteStatusRefreshTimer.Interval = SatelliteStatusCommunityPresentation.NextRefreshDelay();
        _satelliteStatusRefreshTimer.Start();
    }

    private async Task RefreshCommunityStatusAsync(bool force = false)
    {
        if (!_settings.Current.SatelliteStatus.Enabled)
        {
            ClearCommunityStatusUi();
            return;
        }

        if (_communityStatusFeatureUnavailable && !force)
            return;

        var now = DateTime.UtcNow;
        if (!force
            && _communityStatusCatalog is not null
            && !SatelliteStatusCommunityPresentation.IsRefreshDue(_communityStatusFetchedAtUtc, now))
        {
            await Dispatcher.UIThread.InvokeAsync(UpdateCommunityStatusDisplays);
            return;
        }

        if (_communityStatusFetchInFlight)
            return;

        _communityStatusFetchInFlight = true;
        try
        {
            var settings = _settings.Current.SatelliteStatus;
            var result = await _satelliteStatus.FetchCommunityAsync(settings).ConfigureAwait(false);

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (result.FeatureUnavailable)
                {
                    _communityStatusFeatureUnavailable = true;
                    _communityStatusCatalog = null;
                    ClearCommunityStatusUi();
                    LogCommunityStatusWarn(
                        now,
                        "Community satellite status unavailable (HTTP {StatusCode}): {Message}",
                        result.HttpStatusCode,
                        result.Message);
                    return;
                }

                if (result.Ok && result.Catalog is not null)
                {
                    _communityStatusFeatureUnavailable = false;
                    _communityStatusCatalog = result.Catalog;
                    _communityStatusFetchedAtUtc = result.Catalog.FetchedAtUtc;
                    UpdateCommunityStatusDisplays();
                    Log.Information(
                        "Community satellite status refreshed: satellites={Count}, windowHours={WindowHours}, http={StatusCode}",
                        result.Catalog.Satellites.Count,
                        result.Catalog.WindowHours,
                        result.HttpStatusCode);
                    return;
                }

                // Soft fail: keep last-good while still within TTL; only clear once the cache expires.
                ApplyCommunityStatusSoftFailure(now, result.Message, result.HttpStatusCode, log: true);
            });
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Community satellite status fetch failed");
            await Dispatcher.UIThread.InvokeAsync(() =>
                ApplyCommunityStatusSoftFailure(DateTime.UtcNow, ex.Message, httpStatusCode: 0, log: false));
        }
        finally
        {
            _communityStatusFetchInFlight = false;
        }
    }

    private void ApplyCommunityStatusSoftFailure(DateTime nowUtc, string message, int httpStatusCode, bool log)
    {
        if (_communityStatusCatalog is not null
            && SatelliteStatusCommunityPresentation.IsCacheFresh(_communityStatusFetchedAtUtc, nowUtc))
        {
            UpdateCommunityStatusDisplays();
            if (log)
            {
                LogCommunityStatusWarn(
                    nowUtc,
                    "Community satellite status fetch failed (keeping last-good): http={StatusCode}, {Message}",
                    httpStatusCode,
                    message);
            }

            return;
        }

        _communityStatusCatalog = null;
        ClearCommunityStatusUi();
        if (log)
        {
            LogCommunityStatusWarn(
                nowUtc,
                "Community satellite status fetch failed (cleared stale cache): http={StatusCode}, {Message}",
                httpStatusCode,
                message);
        }
    }

    private void LogCommunityStatusWarn(DateTime nowUtc, string template, int httpStatusCode, string message)
    {
        if (nowUtc - _communityStatusLastWarnUtc <= TimeSpan.FromMinutes(5))
            return;

        _communityStatusLastWarnUtc = nowUtc;
        Log.Warning(template, httpStatusCode, message);
    }

    private void ClearCommunityStatusUi()
    {
        Frequencies.ClearCommunityStatus();
        foreach (var row in Passes.OfType<PassRowViewModel>())
            row.ClearCommunityStatus();
    }

    private void UpdateCommunityStatusDisplays()
    {
        // Keep painting last-good data even when the fetch cache is past TTL; RefreshCommunityStatusAsync
        // clears the catalog only after a failed refresh once the TTL has expired.
        if (!_settings.Current.SatelliteStatus.Enabled
            || _communityStatusFeatureUnavailable
            || _communityStatusCatalog is null)
        {
            ClearCommunityStatusUi();
            return;
        }

        var utcNow = DateTime.UtcNow;
        var catalog = _communityStatusCatalog;
        string Localize(string key, params object?[] args) =>
            args.Length == 0 ? _l.Get(key) : _l.Get(key, args!);

        // Overlay: selected mode.
        var satName = Frequencies.SatelliteName;
        var modeType = Frequencies.SelectedMode?.Type;
        if (string.IsNullOrWhiteSpace(satName)
            || satName == "—"
            || string.IsNullOrWhiteSpace(modeType))
        {
            Frequencies.ClearCommunityStatus();
        }
        else
        {
            var mode = catalog.TryGetMode(satName, modeType);
            if (mode is null)
            {
                Frequencies.ClearCommunityStatus();
            }
            else
            {
                var stale = SatelliteStatusCommunityPresentation.IsStale(mode.NewestReportUtc, utcNow);
                Frequencies.ApplyCommunityStatus(
                    show: true,
                    mode.Kind,
                    SatelliteStatusCommunityPresentation.ShortLabel(
                        mode.Kind,
                        (key, args) => Localize(key, args)),
                    SatelliteStatusCommunityPresentation.BuildOverlayToolTip(
                        mode,
                        catalog.WindowHours,
                        utcNow,
                        (key, args) => Localize(key, args)),
                    stale);
            }
        }

        // Pass list dots.
        foreach (var row in Passes.OfType<PassRowViewModel>())
        {
            var selections = _settings.Current.FrequencySelections;
            var resolvedMode = SatelliteStatusCommunityPresentation.ResolvePassRowModeType(
                row.SatelliteName,
                row.NoradId,
                selections,
                _satelliteDatabase);

            if (string.IsNullOrWhiteSpace(resolvedMode))
            {
                row.ClearCommunityStatus();
                continue;
            }

            var communitySat = catalog.TryGetSatellite(row.SatelliteName);
            // Prefer catalogue name from DB for lookup.
            var entry = _satelliteDatabase.TryGetEntry(row.SatelliteName, row.NoradId);
            var lookupName = entry?.Name ?? row.SatelliteName;
            communitySat ??= catalog.TryGetSatellite(lookupName);

            var modeStatus = catalog.TryGetMode(lookupName, resolvedMode)
                             ?? catalog.TryGetMode(row.SatelliteName, resolvedMode);
            if (modeStatus is null && communitySat is null)
            {
                row.ClearCommunityStatus();
                continue;
            }

            var kind = modeStatus?.Kind ?? SatelliteCommunityStatusKind.Unknown;
            var stale = SatelliteStatusCommunityPresentation.IsStale(modeStatus?.NewestReportUtc, utcNow);
            var storageKey = entry?.Name?.Trim() ?? row.SatelliteName.Trim();
            var fromSelection = selections.TryGetValue(storageKey, out var sel)
                                && string.Equals(sel.ModeType, resolvedMode, StringComparison.OrdinalIgnoreCase);

            var catalogueModes = SatelliteStatusCommunityPresentation.CatalogueModeTypes(
                row.SatelliteName,
                row.NoradId,
                _satelliteDatabase);

            var tip = SatelliteStatusCommunityPresentation.BuildPassToolTip(
                lookupName,
                resolvedMode,
                fromSelection,
                catalogueModes,
                communitySat,
                catalog.WindowHours,
                utcNow,
                (key, args) => Localize(key, args));

            var autoName = _l.Get(
                "SatStatus.Community.PassAutomation",
                lookupName,
                resolvedMode,
                SatelliteStatusCommunityPresentation.FullLabel(
                    kind,
                    modeStatus?.StatusLabel,
                    (key, args) => Localize(key, args)));

            row.ApplyCommunityStatus(kind, stale, tip, autoName);
        }
    }

    private static string? NormalizeReportGridsquare(string? grid) =>
        SatelliteStatusReportFormatting.NormalizeGridsquare(grid);

    [RelayCommand]
    private async Task ExportSettingsAsync()
    {
        if (App.MainWindow is null)
            return;

        var status = await AppDataFileCommands.ExportSettingsAsync(App.MainWindow, _settings, _l)
            .ConfigureAwait(true);
        if (status is not null)
            StatusText = status;
    }

    [RelayCommand]
    private async Task ImportSettingsAsync()
    {
        if (App.MainWindow is null)
            return;

        var (applied, status) = await AppDataFileCommands.ImportSettingsAsync(App.MainWindow, _settings, _l)
            .ConfigureAwait(true);
        if (status is not null)
            StatusText = status;

        if (applied)
            await ApplyPersistedSettingsAsync().ConfigureAwait(true);
    }

    [RelayCommand]
    private async Task ExportTransponderDatabaseAsync()
    {
        if (App.MainWindow is null)
            return;

        var status = await AppDataFileCommands.ExportTransponderDatabaseAsync(
                App.MainWindow,
                _transponderDatabaseSync,
                _l)
            .ConfigureAwait(true);
        if (status is not null)
            StatusText = status;
    }

    [RelayCommand]
    private async Task ImportTransponderDatabaseAsync()
    {
        if (App.MainWindow is null)
            return;

        var (applied, status) = await AppDataFileCommands.ImportTransponderDatabaseAsync(
                App.MainWindow,
                _transponderDatabaseSync,
                _l)
            .ConfigureAwait(true);

        if (status is not null)
            StatusText = status;

        if (applied)
        {
            Frequencies.ReloadFromDatabase();
            Tick();
        }
    }

    private async Task ApplyPersistedSettingsAsync()
    {
        UiScaleManager.Apply(_settings.Current.UiScalePercent);
        ConfigureTleAutoUpdateTimer();
        ConfigureAppUpdateCheckTimer();
        ApplyHamsAtSidebarSettings();
        ConfigureHamsAtRefreshTimer();
        await RefreshHamsAtRovesAsync().ConfigureAwait(true);
        ConfigureSatelliteStatusRefreshTimer();
        _ = RefreshCommunityStatusAsync();
        await ReloadTleCatalogAfterSettingsAsync().ConfigureAwait(true);
        _liveTracking.RequestReload();
        _rotator.Disconnect();
        // Non-blocking: DisconnectAndWait on the UI thread freezes/crashes if the rig worker
        // is busy (e.g. Yaesu set-command timeouts). Connect is re-enqueued below after drain.
        _rig.Disconnect();
        _gps.Disconnect();
        _gps.Update(_settings.Current.Gps);
        ApplySatelliteLinkSettings();
        ApplyRemoteLinkSettings();
        ApplyWsjtxUdpSettings();
        ApplyDxKeeperSettings();
        ApplyN3fjpSettings();
        _cloudlog.ResetThrottle();
        if (_recording.IsRecording && !AudioRecordingSessions.IsManualTest(_recording))
        {
            var deviceChanged = AudioRecordingSessions.DidCaptureDeviceChange(
                _recording,
                _settings.Current.PassRecording);
            if (deviceChanged || (!_isManualRecording && !_settings.Current.PassRecording.Enabled))
            {
                _isManualRecording = false;
                await _recording.StopAsync();
            }
        }

        if (AudioRecordingSessions.HasConfiguredInputDevice(_settings.Current.PassRecording))
            ShowRecordingNoDeviceNotice = false;
        _passRecordingCoordinator.ResetTracking();
        UpdateRecordingUiState();
        await RefreshPassesAsync();
        UpdateStatus();
        RefreshGroundStationFromSettings();
        ShowFootprintMotionArrows = _settings.Current.ShowFootprintMotionArrows;
        ApplyFootprintAppearanceFromSettings();
        ShowGreylineOverlay = _settings.Current.ShowGreylineOverlay;
        ShowMoonOnMap = _settings.Current.Eme.ShowMoonOnMap;
        IsMoonMode = _settings.Current.Eme.TrackMoon;
        _moonSkyArcKey = "";
        CancelMoonSkyArcSearch();
        UpdateMoonDxMarker();
        Frequencies.SetMoonMode(IsMoonMode);
        ShowMultiTrackOverlay = _settings.Current.ShowMultiTrackOverlay;
        ApplyMapCentreFromSettings();
        ApplyMapBasemapStyleFromSettings();
        if (IsStandby)
        {
            // Standby holds CAT paused without persisting it. Restore the saved choice on resume.
            _rigCatPausedBeforeStandby = _settings.Current.Rig.CatUpdatesPaused;
            SetRigCatPausedWithoutPersist(true);
        }
        else
        {
            RigCatPaused = _settings.Current.Rig.CatUpdatesPaused;
        }
        Frequencies.RefreshSatelliteStatusReportAvailability();
        Frequencies.ReloadLayoutFromSettings();
        _liveDisplayTimer?.Start();
        Tick();
        if (_settings.Current.Rig.Enabled && !ShowComPortConflict)
            RefreshRigFromOverlay(reinitializePass: true);
        OnPropertyChanged(nameof(ShowRotatorMenuItem));
        OpenRotatorManualCommand.NotifyCanExecuteChanged();
        SyncDualRadioLegSwapAfterSettings();
        RefreshProfileStatus();
    }

    private void ConfigureTleAutoUpdateTimer()
    {
        _tleRefreshTimer?.Stop();
        _tleRefreshTimer = null;

        if (_settings.Current.TleAutoUpdate != TleAutoUpdateMode.EverySixHours)
            return;

        _tleRefreshTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromHours(TleAutoUpdate.IntervalHours)
        };
        _tleRefreshTimer.Tick += async (_, _) => await MaybeAutoRefreshTlesAsync(force: true);
        _tleRefreshTimer.Start();
    }

    private async Task ReloadTleCatalogAfterSettingsAsync()
    {
        try
        {
            // No-op when the source is unchanged, so saving unrelated settings never re-downloads
            // (servers such as CelesTrak block clients that fetch too often).
            StatusText = _l.Get("Status.LoadingTle");
            await _tleService.EnsureLoadedAsync().ConfigureAwait(true);

            if (!string.IsNullOrWhiteSpace(TleSourceResolver.TryGetLocalFilePath(_settings.Current.TleSource)))
            {
                StatusText = _l.Get("Status.RefreshingTle");
                await _tleService.RefreshAsync().ConfigureAwait(true);
            }

            LogTleLoadDiagnostics();
            TryBackfillEnabledSatelliteIds();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "TLE reload after settings failed");
            StatusText = _l.Get("Status.TleReloadFailed", DescribeTleFailure(ex));
        }
    }

    private string DescribeTleFailure(Exception ex) =>
        ex is HttpRequestException { StatusCode: HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests }
            ? _l.Get("Status.TleDownloadBlocked", _tleService.ActiveSourceLabel)
            : ex.Message;

    private async Task MaybeAutoRefreshTlesAsync(bool force = false, bool manual = false)
    {
        var source = _settings.Current.TleSource;
        var rereadLocalFile = manual && TleSourceResolver.TryGetLocalFilePath(source) is not null;
        if (!TleSourceResolver.UsesNetwork(source) && !rereadLocalFile)
            return;

        var mode = _settings.Current.TleAutoUpdate;
        if (mode == TleAutoUpdateMode.Manual && !force)
            return;

        if (!force && !TleAutoUpdate.ShouldRefreshOnStartup(mode))
            return;

        if (!force && !_tleService.IsStale(TleAutoUpdate.IntervalHours))
            return;

        try
        {
            StatusText = _l.Get("Status.RefreshingTle");
            await _tleService.RefreshAsync().ConfigureAwait(true);
            TryBackfillEnabledSatelliteIds();
            _liveTracking.RequestReload();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "TLE auto-refresh failed");
            StatusText = _l.Get("Status.TleRefreshFailed", DescribeTleFailure(ex));
        }
    }

    /// <summary>Refresh the displayed station after callsign or locator is saved outside Settings.</summary>
    public void RefreshStationFromSettings()
    {
        RefreshGroundStationFromSettings();
        UpdateGpsStatusDisplay();
    }

    private void RefreshGroundStationFromSettings()
    {
        var gs = _settings.Current.GroundStation;
        GroundStation = new GroundStation
        {
            DisplayName = gs.DisplayName,
            LatitudeDeg = gs.LatitudeDeg,
            LongitudeDeg = gs.LongitudeDeg,
            AltitudeMetersAsl = gs.AltitudeMetersAsl,
            GridSquare = gs.GridSquare,
            HorizonMask = gs.HorizonMask?.Clone() ?? new HorizonMask()
        };
        RefreshMapCentreLongitude();
    }

    /// <summary>Applies persisted footprint fill, ring opacity, and optional outline colour.</summary>
    public void ApplyFootprintAppearanceFromSettings()
    {
        FootprintFillOpacityPercent = FootprintAppearance.ClampOpacityPercent(
            _settings.Current.FootprintFillOpacityPercent);
        FootprintRingOpacityPercent = FootprintAppearance.ClampOpacityPercent(
            _settings.Current.FootprintRingOpacityPercent);
        FootprintUseCustomOutlineColour = _settings.Current.FootprintUseCustomOutlineColour;
        FootprintOutlineColour = FootprintAppearance.NormalizeOutlineColour(
            _settings.Current.FootprintOutlineColour);
    }

    /// <summary>Applies the persisted Blue Marble or political basemap.</summary>
    public void ApplyMapBasemapStyleFromSettings() =>
        MapBasemapStyle = MapBasemapAssets.Normalise(_settings.Current.MapBasemapStyle);

    /// <summary>Applies persisted map-centre settings and recomputes the effective mid-map longitude.</summary>
    public void ApplyMapCentreFromSettings()
    {
        MapCentreMode = _settings.Current.MapCentreMode;
        MapCentreCustomLongitudeDeg = _settings.Current.MapCentreLongitudeDeg;
        RefreshMapCentreLongitude();
    }

    /// <summary>Live preview from Settings before save.</summary>
    public void PreviewMapCentre(MapCentreMode mode, double customLongitudeDeg, double stationLongitudeDeg)
    {
        MapCentreMode = mode;
        MapCentreCustomLongitudeDeg = customLongitudeDeg;
        MapCentreLongitude = ResolveMapCentreLongitude(mode, customLongitudeDeg, stationLongitudeDeg);
    }

    private void RefreshMapCentreLongitude()
    {
        var stationLon = GroundStation?.LongitudeDeg
            ?? _settings.Current.GroundStation.LongitudeDeg;
        MapCentreLongitude = ResolveMapCentreLongitude(
            MapCentreMode,
            MapCentreCustomLongitudeDeg,
            stationLon);
    }

    internal static double ResolveMapCentreLongitude(
        MapCentreMode mode,
        double customLongitudeDeg,
        double stationLongitudeDeg) =>
        mode switch
        {
            MapCentreMode.Station => stationLongitudeDeg,
            MapCentreMode.Custom => customLongitudeDeg,
            _ => 0.0
        };

    [RelayCommand]
    private void CloseApplication()
    {
        DisconnectHardwareForShutdown();
        if (Avalonia.Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.Shutdown();
    }

    [RelayCommand]
    private async Task OpenAboutAsync()
    {
        var window = new AboutWindow();
        if (App.MainWindow is null)
            window.Show();
        else
            await window.ShowDialog(App.MainWindow);
    }

    [RelayCommand]
    private void OpenRecordingsFolder()
    {
        try
        {
            RecordingFileNameFormat.OpenOutputFolder(_settings.Current.PassRecording.OutputFolder);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Could not open recordings directory");
            StatusText = _l.Get("Status.RecordingsFolderFailed");
        }
    }

    [RelayCommand]
    private void OpenLogsFolder()
    {
        try
        {
            AppLogging.OpenLogDirectory();
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Could not open log directory");
            StatusText = _l.Get("Status.LogsFolderFailed");
        }
    }

    [RelayCommand]
    private async Task CopyDiagnosticsAsync()
    {
        try
        {
            var text = DiagnosticsBundleBuilder.Build(_settings, _rig, _rotator);
            if (App.MainWindow?.Clipboard is not { } clipboard)
            {
                StatusText = _l.Get("Status.DiagnosticsCopyFailed");
                return;
            }

            await clipboard.SetTextAsync(text);
            StatusText = _l.Get("Status.DiagnosticsCopied");
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Could not copy diagnostics bundle");
            StatusText = _l.Get("Status.DiagnosticsCopyFailed");
        }
    }

    [RelayCommand]
    private void OpenHelp()
    {
        if (HelpLauncher.TryOpenHelp())
            return;

        Log.Warning("Could not open the operator guide at {Url}", HelpLauncher.BuildUrl());
        StatusText = _l.Get("Status.HelpMissing");
    }

    [RelayCommand]
    private void OpenSupport()
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = SupportUrl,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Could not open the support page");
            StatusText = _l.Get("Status.SupportOpenFailed");
        }
    }

    [RelayCommand]
    private async Task CheckForUpdatesAsync()
    {
        await CheckForAppUpdateAsync(manual: true).ConfigureAwait(true);
    }

    [RelayCommand]
    private async Task OpenReleaseNotesAsync()
    {
        if (App.MainWindow is null)
            return;

        try
        {
            StatusText = _l.Get("ReleaseNotes.Loading");
            var release = await _githubRelease.FetchLatestAsync().ConfigureAwait(true);
            await ReleaseNotesDialog.ShowAsync(App.MainWindow, release).ConfigureAwait(true);
            UpdateStatus();
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Failed to load release notes");
            StatusText = _l.Get("ReleaseNotes.LoadFailed", ex.Message);
        }
    }

    private void ConfigureAppUpdateCheckTimer()
    {
        _appUpdateCheckTimer?.Stop();
        _appUpdateCheckTimer = null;

        if (!_settings.Current.AppUpdateCheckEnabled)
            return;

        _appUpdateCheckTimer = new DispatcherTimer { Interval = AppUpdateCheckInterval };
        _appUpdateCheckTimer.Tick += async (_, _) =>
            await CheckForAppUpdateAsync(manual: false).ConfigureAwait(true);
        _appUpdateCheckTimer.Start();
    }

    private async Task CheckForAppUpdateAsync(bool manual)
    {
        if (App.MainWindow is null)
            return;

        if (!manual && !_settings.Current.AppUpdateCheckEnabled)
            return;

        var currentVersion = AppVersionHelper.GetCurrentVersion();
        if (currentVersion is null)
        {
            if (manual)
                StatusText = _l.Get("Status.AppUpdateFailed", "Unknown application version.");
            return;
        }

        try
        {
            if (manual)
                StatusText = _l.Get("Status.AppUpdateChecking");

            var result = await _githubRelease
                .CheckForUpdateAsync(currentVersion)
                .ConfigureAwait(true);

            switch (result.Kind)
            {
                case AppUpdateCheckResultKind.UpToDate:
                    if (manual)
                        StatusText = _l.Get("Status.AppUpdateUpToDate", AppVersionHelper.GetDisplayVersionText());
                    else
                        UpdateStatus();
                    return;

                case AppUpdateCheckResultKind.CheckFailed:
                    Log.Warning(result.Error, "Application update check failed");
                    if (manual)
                        StatusText = _l.Get("Status.AppUpdateFailed", result.Error?.Message ?? "Unknown error");
                    else
                        UpdateStatus();
                    return;

                case AppUpdateCheckResultKind.UpdateAvailable:
                    var release = result.Release!;
                    if (!manual
                        && string.Equals(
                            _settings.Current.DismissedAppUpdateTag,
                            release.TagName,
                            StringComparison.OrdinalIgnoreCase))
                    {
                        UpdateStatus();
                        return;
                    }

                    var dialogResult = await AppUpdateAvailableDialog.TryShowAsync(
                        App.MainWindow,
                        release,
                        AppVersionHelper.GetDisplayVersionText(),
                        _l).ConfigureAwait(true);

                    if (dialogResult == AppUpdateDialogResult.SkipVersion)
                    {
                        _settings.Current.DismissedAppUpdateTag = release.TagName;
                        _settings.RequestSave();
                    }

                    UpdateStatus();
                    return;
            }
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Application update check failed");
            if (manual)
                StatusText = _l.Get("Status.AppUpdateFailed", ex.Message);
            else
                UpdateStatus();
        }
    }

    [RelayCommand]
    private async Task OpenSatellitesAsync()
    {
        try
        {
            await _tleService.EnsureLoadedAsync();
            TryBackfillEnabledSatelliteIds();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "TLE load failed while opening Select Satellites");
            StatusText = _l.Get("Status.TleReloadFailed", DescribeTleFailure(ex));
        }

        var vm = App.Services.GetRequiredService<SatellitePickerViewModel>();
        var window = new SatellitePickerWindow { DataContext = vm };
        var saved = App.MainWindow is not null
            && await window.ShowDialog<bool>(App.MainWindow);

        if (saved)
        {
            _liveTracking.RequestReload();
            await RefreshPassesAsync();
            UpdateStatus();
        }
    }

    [RelayCommand]
    private async Task OpenSatelliteDatabaseAsync()
    {
        var vm = App.Services.GetRequiredService<SatelliteDatabaseEditorViewModel>();
        var window = new SatelliteDatabaseWindow { DataContext = vm };
        if (App.MainWindow is null)
            return;

        await window.ShowDialog<bool?>(App.MainWindow);
        Frequencies.ReloadFromDatabase();
        RefreshFocusedSatelliteNotice();
        Tick();
        await RefreshPassesAsync();
    }

    [RelayCommand]
    private async Task UpdateTransponderDatabaseAsync()
    {
        await CheckTransponderDatabaseUpdatesAsync(showWhenUpToDate: true);
    }

    private void RefreshFocusedSatelliteNotice()
    {
        var focused = GetFocusedTrackState(_liveTracking.GetSnapshot(), FocusedNoradId);
        if (focused is null)
            ClearSatelliteNotice();
        else
            UpdateSatelliteNotice(focused.Name, focused.NoradId);
    }

    private async Task CheckTransponderDatabaseUpdatesAsync(bool showWhenUpToDate)
    {
        if (App.MainWindow is null)
            return;

        try
        {
            StatusText = _l.Get("Status.TransponderChecking");
            var plan = await _transponderDatabaseSync.FetchMergePlanAsync().ConfigureAwait(true);
            if (!plan.HasChanges)
            {
                if (showWhenUpToDate)
                    StatusText = _l.Get("Status.TransponderUpToDate");
                else
                    UpdateStatus();

                return;
            }

            if (await TransponderDatabaseMergeDialog.TryShowAsync(App.MainWindow, plan, _transponderDatabaseSync))
            {
                Frequencies.ReloadFromDatabase();
                RefreshFocusedSatelliteNotice();
                Tick();
                await RefreshPassesAsync();
                StatusText = _l.Get("Status.TransponderUpdated");
            }
            else
            {
                UpdateStatus();
            }
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Transponder database update check failed");
            if (showWhenUpToDate)
                StatusText = _l.Get("Status.TransponderUpdateFailed", ex.Message);
            else
                UpdateStatus();
        }
    }

    [RelayCommand]
    private async Task RefreshTlesAsync()
    {
        await MaybeAutoRefreshTlesAsync(force: true, manual: true);
        await RefreshPassesAsync();
        UpdateStatus();
    }

    private readonly object _passRefreshLock = new();
    private int _passRefreshGeneration;
    private CancellationTokenSource? _passRefreshCts;

    private void CancelPassRefresh()
    {
        lock (_passRefreshLock)
        {
            Interlocked.Increment(ref _passRefreshGeneration);
            _passRefreshCts?.Cancel();
            _passRefreshCts?.Dispose();
            _passRefreshCts = null;
        }
    }

    private async Task RefreshPassesAsync()
    {
        int generation;
        CancellationToken ct;
        lock (_passRefreshLock)
        {
            _passRefreshCts?.Cancel();
            _passRefreshCts?.Dispose();
            _passRefreshCts = new CancellationTokenSource();
            ct = _passRefreshCts.Token;
            generation = Interlocked.Increment(ref _passRefreshGeneration);
        }

        try
        {
            var selectedRow = SelectedListItem as PassRowViewModel;
            var selectedNorad = selectedRow?.NoradId;
            var selectedAos = selectedRow?.AosUtc;
            var refreshUtc = DateTime.UtcNow;
            var trackingSettings = _settings.Current;
            var predictionHours = trackingSettings.PassPredictionHours;
            var minDurationMinutes = trackingSettings.UpcomingPassesMinDurationMinutes;
            var showMoonInPasses = trackingSettings.Eme?.ShowMoonInPasses == true;
            StationPosition? moonStation = null;
            MoonVisibilityRule? moonRule = null;
            if (showMoonInPasses)
            {
                var site = trackingSettings.GroundStation;
                var eme = trackingSettings.Eme!;
                moonStation = new StationPosition(site.LatitudeDeg, site.LongitudeDeg, site.AltitudeMetersAsl);
                moonRule = new MoonVisibilityRule(
                    eme.ElevationLimitDeg,
                    eme.MaximumElevationDeg,
                    eme.UseHorizonMask ? CelestialPassList.CloneMask(site.HorizonMask) : null);
            }

            var rematchHours = ScheduledPassHorizon.Hours(trackingSettings, refreshUtc);
            var predicted = await _tracking.GetPassesAsync(
                trackingSettings.GroundStation,
                trackingSettings.MinimumElevationDeg,
                rematchHours,
                minimumDurationMinutes: 0).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            var satellitePasses = PassSidebarMerge.WithinPredictionWindow(
                predicted,
                refreshUtc,
                predictionHours,
                minDurationMinutes);
            // Moon and Sun rise and set are worked out afresh each time off the UI thread,
            // so even with zero enabled satellites the dispatcher is never blocked.
            IReadOnlyList<PassInfo> celestialPasses = [];
            if (showMoonInPasses && moonStation is { } stationSnapshot && moonRule is { } ruleSnapshot)
            {
                var rawCelestial = await Task.Run(() =>
                    CelestialPassList.Build(stationSnapshot, ruleSnapshot, refreshUtc, predictionHours, ct), ct)
                    .ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                celestialPasses = PassSidebarMerge.WithinPredictionWindow(
                    rawCelestial,
                    refreshUtc,
                    predictionHours,
                    minDurationMinutes);
            }
            if (generation != Volatile.Read(ref _passRefreshGeneration))
                return;
            var passes = PassSidebarMerge.WithCelestialBodies(satellitePasses, celestialPasses);

            void Apply()
            {
                if (generation != Volatile.Read(ref _passRefreshGeneration) || ct.IsCancellationRequested)
                    return;

                var utcNow = PassUtc.Normalize(DateTime.UtcNow);
                var inProgress = Passes.OfType<PassRowViewModel>()
                    .Where(p => !p.IsCelestialBody
                        && PassUtc.Normalize(p.AosUtc) <= utcNow && PassUtc.Normalize(p.LosUtc) > utcNow)
                    .Select(p => p.Source)
                    .ToList();
                var merged = PassSidebarMerge.MergeInProgressPasses(passes, inProgress, utcNow)
                    .Where(p => PassUtc.Normalize(p.LosUtc) > utcNow)
                    .ToList();
            var rematchPasses = PassSidebarMerge.MergeInProgressPasses(predicted, inProgress, utcNow)
                .Where(p => PassUtc.Normalize(p.LosUtc) > utcNow)
                .ToList();
            _remoteLinkPasses = PassSidebarMerge.WithCelestialBodies(rematchPasses, celestialPasses).ToList();

                var useUtc = _settings.Current.DisplayTimesInUtc;
                var clockFormat = PassDisplayFormat.FromSettings(_settings.Current.Use24HourClock);
                var scheduled = _settings.Current.ScheduledPasses ?? [];
                var sidebarPasses = PassSidebarMerge.SelectForSidebar(merged);
                var items = new List<IPassListItem>(sidebarPasses.Count + 8);
                DateOnly? currentDay = null;
                foreach (var p in sidebarPasses)
                {
                    var day = PassDisplayFormat.GetDisplayDate(p.AosUtc, useUtc);
                    if (currentDay != day)
                    {
                        currentDay = day;
                        items.Add(new PassDayHeaderViewModel
                        {
                            DateLabel = PassDisplayFormat.FormatDayHeader(p.AosUtc, useUtc: useUtc)
                        });
                    }

                    var row = PassRowViewModel.From(p, clockFormat, useUtc);
                    row.IsScheduled = ScheduledPassReminder.IsScheduled(scheduled, p.NoradId, p.AosUtc);
                    row.IsAutoStarred = AutoPassTracker.UsesStarredSet(_settings.Current.AutoPassNoradIds)
                        && AutoPassTracker.IsInAutoSet(p.NoradId, _settings.Current.AutoPassNoradIds);
                    items.Add(row);
                }

                RematchScheduledPasses(rematchPasses, refreshUtc.AddHours(rematchHours));
                ApplyPassListHighlights(items);
                ReplacePassListKeepingSelection(
                    items,
                    selectedNorad,
                    selectedAos,
                    afterReplace: () =>
                    {
                        ApplyScheduledFlagsToPassList();
                        ApplyAutoStarFlagsToPassList();
                    });

                UpdateCommunityStatusDisplays();
                UpdateElementAgeDisplays();
                UpdatePassNoticeDisplays();

                // Update the timeline passes for the elevation timeline control
                TimelinePasses = merged.Where(p => !p.IsCelestialBody).Take(50).ToList();
                UpdateSkyPlotPassPath();
            }

            if (Dispatcher.UIThread.CheckAccess())
                Apply();
            else
                await Dispatcher.UIThread.InvokeAsync(Apply);
        }
        catch (OperationCanceledException)
        {
            // Superseded by a newer pass refresh or shutdown.
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Upcoming pass list refresh failed");
        }
    }
}

public interface IPassListItem;

public sealed class PassDayHeaderViewModel : IPassListItem
{
    public string DateLabel { get; init; } = "";
}

public partial class PassRowViewModel : ObservableObject, IPassListItem
{
    private static ILocalizationService L => LocalizationService.Instance;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowScheduleButton))]
    private PassRowHighlight _highlight;

    [ObservableProperty]
    private string _badgeText = "";

    [ObservableProperty]
    private bool _showBadge;

    [ObservableProperty]
    private bool _showPassProgress;

    [ObservableProperty]
    private double _passProgressPercent;

    [ObservableProperty]
    private bool _showCommunityStatusDot;

    [ObservableProperty]
    private bool _isCommunityStatusDotStale;

    [ObservableProperty]
    private double _communityStatusDotOpacity = 1.0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CommunityStatusIsOn))]
    [NotifyPropertyChangedFor(nameof(CommunityStatusIsOff))]
    [NotifyPropertyChangedFor(nameof(CommunityStatusIsTelem))]
    [NotifyPropertyChangedFor(nameof(CommunityStatusIsUnknown))]
    private SatelliteCommunityStatusKind _communityStatusKind = SatelliteCommunityStatusKind.Unknown;

    [ObservableProperty]
    private string _communityStatusToolTip = "";

    [ObservableProperty]
    private string _communityStatusAutomationName = "";
    [ObservableProperty]
    private bool _showElementAge;
    [ObservableProperty]
    private string _elementAgeText = "";
    [ObservableProperty]
    private string _elementAgeToolTip = "";
    [ObservableProperty]
    private string _elementAgeAutomationName = "";

    [ObservableProperty]
    private bool _showNotice;

    [ObservableProperty]
    private string _noticeToolTip = "";

    [ObservableProperty]
    private string _noticeAutomationName = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ScheduleGlyph))]
    [NotifyPropertyChangedFor(nameof(ScheduleToolTip))]
    [NotifyPropertyChangedFor(nameof(ScheduleAutomationName))]
    private bool _isScheduled;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AutoStarGlyph))]
    [NotifyPropertyChangedFor(nameof(AutoStarToolTip))]
    [NotifyPropertyChangedFor(nameof(AutoStarAutomationName))]
    private bool _isAutoStarred;

    public bool ShowAutoStarButton => !IsCelestialBody;

    public string AutoStarGlyph => IsAutoStarred ? "★" : "☆";

    public string AutoStarToolTip => IsAutoStarred
        ? L.Get("Pass.Auto.UnstarTooltip")
        : L.Get("Pass.Auto.StarTooltip");

    public string AutoStarAutomationName => IsAutoStarred
        ? L.Get("Pass.Auto.UnstarAutomation", SatelliteName)
        : L.Get("Pass.Auto.StarAutomation", SatelliteName);

    public string ScheduleGlyph => IsScheduled ? "●" : "○";

    public string ScheduleToolTip => IsScheduled
        ? L.Get("Pass.Schedule.RemoveTooltip")
        : L.Get("Pass.Schedule.AddTooltip");

    public string ScheduleAutomationName => IsScheduled
        ? L.Get("Pass.Schedule.Remove")
        : L.Get("Pass.Schedule.Add");

    /// <summary>True for the Moon or Sun rise and set rows, which are not satellite passes.</summary>
    public bool IsCelestialBody => Source is { IsCelestialBody: true };

    /// <summary>
    /// Hide schedule control once the pass has started (too late to mark), and for the Moon and Sun, whose
    /// reminders are for satellite passes.
    /// </summary>
    public bool ShowScheduleButton =>
        !IsCelestialBody && Highlight is not PassRowHighlight.InProgress and not PassRowHighlight.Recording;

    public bool CommunityStatusIsOn => CommunityStatusKind == SatelliteCommunityStatusKind.On;
    public bool CommunityStatusIsOff => CommunityStatusKind == SatelliteCommunityStatusKind.Off;
    public bool CommunityStatusIsTelem => CommunityStatusKind == SatelliteCommunityStatusKind.TelemetryOnly;
    public bool CommunityStatusIsUnknown => CommunityStatusKind == SatelliteCommunityStatusKind.Unknown;

    public PassInfo Source { get; init; } = null!;
    public string SatelliteName { get; init; } = "";
    public string NoradId { get; init; } = "";
    public string AosLocal { get; init; } = "";
    public string LosLocal { get; init; } = "";
    public string TcaLocal { get; init; } = "";
    public string TimeRangeLine { get; init; } = "";
    public string DetailsLine { get; init; } = "";
    public string DurationText { get; init; } = "";
    public string MaxElevationText { get; init; } = "";
    public string CompactTimeAndDurationText { get; init; } = "";
    public string CompactMaxElevationText { get; init; } = "";
    public DateTime AosUtc { get; init; }
    public DateTime LosUtc { get; init; }
    public DateTime MaxElevationUtc { get; init; }

    public void ClearCommunityStatus()
    {
        ShowCommunityStatusDot = false;
        IsCommunityStatusDotStale = false;
        CommunityStatusDotOpacity = 1.0;
        CommunityStatusKind = SatelliteCommunityStatusKind.Unknown;
        CommunityStatusToolTip = "";
        CommunityStatusAutomationName = "";
    }

    public void ApplyCommunityStatus(
        SatelliteCommunityStatusKind kind,
        bool stale,
        string toolTip,
        string automationName)
    {
        ShowCommunityStatusDot = true;
        CommunityStatusKind = kind;
        IsCommunityStatusDotStale = stale;
        CommunityStatusDotOpacity = stale ? 0.55 : 1.0;
        CommunityStatusToolTip = toolTip;
        CommunityStatusAutomationName = automationName;
    }

    public void ClearElementAge()
    {
        ShowElementAge = false;
        ElementAgeText = "";
        ElementAgeToolTip = "";
        ElementAgeAutomationName = "";
    }

    /// <summary>Marks this pass because the satellite's orbital elements are old (see <see cref="ElementAgeWarning"/>).</summary>
    public void ApplyElementAge(int days, DateTime epochUtc)
    {
        ShowElementAge = true;
        ElementAgeText = L.Get("Pass.ElementAge.Label", days);
        ElementAgeToolTip = L.Get("Pass.ElementAge.ToolTip", SatelliteName, days, epochUtc);
        ElementAgeAutomationName = L.Get("Pass.ElementAge.Automation", SatelliteName, days);
    }

    public void ClearNotice()
    {
        ShowNotice = false;
        NoticeToolTip = "";
        NoticeAutomationName = "";
    }

    /// <summary>Marks this pass because an operating notice applies at AOS (UTC day / schedule).</summary>
    public void ApplyNotice(string noticeText)
    {
        ShowNotice = true;
        NoticeToolTip = noticeText;
        NoticeAutomationName = L.Get("Pass.Notice.Automation", SatelliteName, noticeText);
    }

    public void UpdateDisplay(DateTime utcNow, TimeSpan imminentWindow, bool isRecording)
    {
        if (isRecording)
        {
            if (Highlight != PassRowHighlight.Recording)
                Highlight = PassRowHighlight.Recording;
            var recLabel = L.Get("Pass.Rec");
            if (BadgeText != recLabel)
                BadgeText = recLabel;
            if (!ShowBadge)
                ShowBadge = true;
            UpdatePassProgress(utcNow, active: true);
            return;
        }

        UpdateHighlight(utcNow, imminentWindow);
    }

    private void UpdatePassProgress(DateTime utcNow, bool active)
    {
        if (!active)
        {
            if (ShowPassProgress)
                ShowPassProgress = false;
            if (PassProgressPercent != 0)
                PassProgressPercent = 0;
            return;
        }

        var now = PassUtc.Normalize(utcNow);
        var aos = PassUtc.Normalize(AosUtc);
        var los = PassUtc.Normalize(LosUtc);
        var totalSeconds = Math.Max(1.0, (los - aos).TotalSeconds);
        var elapsedSeconds = (now - aos).TotalSeconds;
        var pct = Math.Clamp(elapsedSeconds / totalSeconds * 100.0, 0.0, 100.0);
        if (!ShowPassProgress)
            ShowPassProgress = true;
        if (Math.Abs(PassProgressPercent - pct) >= 0.5)
            PassProgressPercent = pct;
    }

    public void UpdateHighlight(DateTime utcNow, TimeSpan imminentWindow)
    {
        var now = PassUtc.Normalize(utcNow);
        var aos = PassUtc.Normalize(AosUtc);
        var los = PassUtc.Normalize(LosUtc);

        PassRowHighlight next;
        if (now > los)
            next = PassRowHighlight.None;
        else if (now >= aos)
            next = PassRowHighlight.InProgress;
        else if (aos - now <= imminentWindow)
            next = PassRowHighlight.Imminent;
        else
            next = PassRowHighlight.None;

        if (Highlight != next)
            Highlight = next;

        switch (next)
        {
            case PassRowHighlight.Imminent:
            {
                var countdown = PassDisplayFormat.FormatCountdownToAos(now, aos);
                if (BadgeText != countdown)
                    BadgeText = countdown;
                if (!ShowBadge)
                    ShowBadge = true;
                UpdatePassProgress(utcNow, active: false);
                break;
            }
            case PassRowHighlight.InProgress:
            {
                var passingLabel = L.Get("Pass.Passing");
                if (BadgeText != passingLabel)
                    BadgeText = passingLabel;
                if (!ShowBadge)
                    ShowBadge = true;
                UpdatePassProgress(utcNow, active: true);
                break;
            }
            default:
                if (ShowBadge)
                    ShowBadge = false;
                if (BadgeText.Length > 0)
                    BadgeText = "";
                UpdatePassProgress(utcNow, active: false);
                break;
        }
    }

    public static PassRowViewModel From(PassInfo p, ClockDisplayFormat clockFormat, bool useUtc)
    {
        var (aos, los) = PassDisplayFormat.FormatLocalTimes(p.AosUtc, p.LosUtc, useUtc: useUtc, clockFormat: clockFormat);

        return new()
        {
            Source = p,
            SatelliteName = CelestialBodyName(p) ?? p.SatelliteName,
            NoradId = p.NoradId,
            AosUtc = p.AosUtc,
            LosUtc = p.LosUtc,
            MaxElevationUtc = p.MaxElevationUtc,
            AosLocal = aos,
            LosLocal = los,
            TcaLocal = PassDisplayFormat.FormatLocal(p.MaxElevationUtc, clockFormat, useUtc: useUtc),
            TimeRangeLine = FormatPassTimeRangeLine(p.AosUtc, p.LosUtc, clockFormat, useUtc),
            DetailsLine = FormatPassDetailsLine(p.MaxElevationDeg, p.Duration),
            DurationText = FormatPassDurationText(p.Duration),
            MaxElevationText = FormatPassMaxElevationText(p.MaxElevationDeg),
            CompactTimeAndDurationText = $"{aos}–{los} · {FormatPassDurationValue(p.Duration)}",
            CompactMaxElevationText = $"Max {p.MaxElevationDeg:F0}°"
        };
    }

    /// <summary>The translated name for a Moon or Sun entry; null for a satellite.</summary>
    private static string? CelestialBodyName(PassInfo p) => p.Body switch
    {
        CelestialBodyKind.Moon => L.Get("Body.Moon"),
        _ => null
    };

    public PassRowViewModel WithTimeDisplay(ClockDisplayFormat clockFormat, bool useUtc)
    {
        var (aos, los) = PassDisplayFormat.FormatLocalTimes(AosUtc, LosUtc, useUtc: useUtc, clockFormat: clockFormat);
        return new()
        {
            Source = Source,
            SatelliteName = SatelliteName,
            NoradId = NoradId,
            AosUtc = AosUtc,
            LosUtc = LosUtc,
            MaxElevationUtc = MaxElevationUtc,
            AosLocal = aos,
            LosLocal = los,
            TcaLocal = PassDisplayFormat.FormatLocal(MaxElevationUtc, clockFormat, useUtc: useUtc),
            TimeRangeLine = FormatPassTimeRangeLine(AosUtc, LosUtc, clockFormat, useUtc),
            DetailsLine = DetailsLine,
            DurationText = DurationText,
            MaxElevationText = MaxElevationText,
            CompactTimeAndDurationText = $"{aos}–{los} · {FormatPassDurationValue(Source.Duration)}",
            CompactMaxElevationText = CompactMaxElevationText,
            Highlight = Highlight,
            BadgeText = BadgeText,
            ShowBadge = ShowBadge,
            ShowPassProgress = ShowPassProgress,
            PassProgressPercent = PassProgressPercent,
            IsScheduled = IsScheduled,
            IsAutoStarred = IsAutoStarred
        };
    }

    private static string FormatPassTimeRangeLine(
        DateTime aosUtc,
        DateTime losUtc,
        ClockDisplayFormat clockFormat,
        bool useUtc)
    {
        var (aos, los) = PassDisplayFormat.FormatLocalTimes(aosUtc, losUtc, useUtc: useUtc, clockFormat: clockFormat);
        return L.Get("Pass.TimeRange", aos, los);
    }

    private static string FormatPassDetailsLine(double maxElevationDeg, TimeSpan duration)
    {
        return L.Get("Pass.Details", FormatPassDurationValue(duration), $"{maxElevationDeg:F0}°");
    }

    private static string FormatPassDurationText(TimeSpan duration)
        => L.Get("Pass.Duration", FormatPassDurationValue(duration));

    private static string FormatPassMaxElevationText(double maxElevationDeg)
        => L.Get("Pass.MaxElevation", $"{maxElevationDeg:F0}°");

    private static string FormatPassDurationValue(TimeSpan duration)
    {
        var minutes = duration.TotalSeconds < 30
            ? 0
            : (int)Math.Round(duration.TotalMinutes, MidpointRounding.AwayFromZero);
        return minutes == 1
            ? L.Get("Pass.DurationOneMinute")
            : L.Get("Pass.DurationMinutes", minutes);
    }
}

public sealed class HamsAtRoveRowViewModel
{
    public string Callsign { get; init; } = "";
    public string GridsText { get; init; } = "";
    public string NeededGridsText { get; init; } = "";
    public string WorkedGridsText { get; init; } = "";
    public string TimeWindowText { get; init; } = "";
    public string SatelliteName { get; init; } = "";
    public string Comment { get; init; } = "";
    public bool ShowComment => !string.IsNullOrWhiteSpace(Comment);
    public bool HasGridLookup => !string.IsNullOrWhiteSpace(NeededGridsText) || !string.IsNullOrWhiteSpace(WorkedGridsText);
    public bool ShowGrids => !HasGridLookup && !string.IsNullOrWhiteSpace(GridsText);
    public bool ShowNeededGrids => !string.IsNullOrWhiteSpace(NeededGridsText);
    public bool ShowWorkedGrids => !string.IsNullOrWhiteSpace(WorkedGridsText);
    public bool ShowSatellite => !string.IsNullOrWhiteSpace(SatelliteName);
    public string Url { get; init; } = "";

    public DateTime AosUtc { get; init; }
    public DateTime LosUtc { get; init; }

    public static HamsAtRoveRowViewModel From(
        HamsAtUpcomingAlert alert,
        bool useUtc,
        ClockDisplayFormat clockFormat,
        IReadOnlyList<CloudlogGridCheckResult>? gridChecks = null) => new()
    {
        Callsign = alert.Callsign,
        GridsText = HamsAtDisplayFormat.FormatGrids(UniqueGrids(alert.Grids).ToArray()),
        NeededGridsText = FormatGridSubset(alert.Grids, gridChecks, worked: false),
        WorkedGridsText = FormatGridSubset(alert.Grids, gridChecks, worked: true),
        AosUtc = alert.AosUtc,
        LosUtc = alert.LosUtc,
        TimeWindowText = HamsAtDisplayFormat.FormatAlertWindow(
            alert.AosUtc,
            alert.LosUtc,
            useUtc,
            clockFormat),
        SatelliteName = alert.Satellite?.Name ?? "",
        Comment = alert.Comment,
        Url = alert.Url
    };

    public HamsAtRoveRowViewModel WithClockFormat(ClockDisplayFormat clockFormat, bool useUtc) => new()
    {
        Callsign = Callsign,
        GridsText = GridsText,
        NeededGridsText = NeededGridsText,
        WorkedGridsText = WorkedGridsText,
        AosUtc = AosUtc,
        LosUtc = LosUtc,
        TimeWindowText = HamsAtDisplayFormat.FormatAlertWindow(AosUtc, LosUtc, useUtc, clockFormat),
        SatelliteName = SatelliteName,
        Comment = Comment,
        Url = Url
    };

    private static string FormatGridSubset(
        IReadOnlyList<string> alertGrids,
        IReadOnlyList<CloudlogGridCheckResult>? gridChecks,
        bool worked)
    {
        if (gridChecks is null || gridChecks.Count == 0)
            return "";

        var lookup = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        foreach (var check in gridChecks)
        {
            var key = check.Grid.Trim();
            if (key.Length == 0)
                continue;
            lookup[key] = check.IsWorked;
        }

        if (lookup.Count == 0)
            return "";

        var selected = UniqueGrids(alertGrids)
            .Where(g => lookup.TryGetValue(g, out var isWorked) && isWorked == worked)
            .ToArray();

        return selected.Length == 0 ? "" : HamsAtDisplayFormat.FormatGrids(selected);
    }

    internal static IEnumerable<string> UniqueGrids(IEnumerable<string> grids)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var grid in grids)
        {
            var trimmed = grid.Trim();
            if (trimmed.Length == 0 || !seen.Add(trimmed))
                continue;
            yield return trimmed;
        }
    }
}
