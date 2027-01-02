using System.Collections.ObjectModel;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OscarWatch.Core.Cloudlog;
using OscarWatch.Core.Display;
using OscarWatch.Core.Geo;
using OscarWatch.Core.Hardware;
using OscarWatch.Core.Models;
using OscarWatch.Core.Radio;
using OscarWatch.Core.Rotator;
using OscarWatch.Core.SatelliteLink;
using OscarWatch.Core.Services;
using OscarWatch.Localization;
using OscarWatch.Services;
using OscarWatch.Rig;
using OscarWatch.Rotator;
using OscarWatch.Controls;
using OscarWatch.Theme;

namespace OscarWatch.ViewModels;

public partial class SettingsViewModel : ViewModelBase, IDisposable
{
    private readonly ISettingsService _settings;
    private readonly ISettingsProfileService? _profiles;
    private bool _suppressProfileSelection;
    private readonly ILocalizationService _l;
    private readonly ISpeechService _speech;
    private readonly IAlertSoundService _alertSound;
    private readonly IAudioRecordingService _recording;
    private readonly OscarWatch.Core.Recording.FfmpegLocator _ffmpegLocator;
    private readonly ICloudlogRadioSyncService _cloudlog;
    private readonly ICloudlogLookupService _cloudlogLookup;
    private readonly IQrzCallbookService _qrzCallbook;
    private readonly IHamQthCallbookService _hamQthCallbook;
    private readonly IHamsAtRovesService _hamsAtRoves;
    private readonly IGpsService _gps;
    private readonly ISatelliteLinkBroadcastService _satelliteLink;
    private readonly IRemoteLinkService? _remoteLink;
    private readonly ISatelliteStatusReportService _satelliteStatus;
    private readonly ISolarFluxService? _solarFluxService;
    private readonly IRotatorController? _rotatorController;
    private readonly IRigController? _rigController;
    private readonly FlexDiscoveryService _flexDiscovery = new();
    private readonly GroundStation _draft = new();
    private bool _isSynchronizing;
    private bool _disposed;
    private string _uiLanguageAtOpen = LocalizationCulture.DefaultLanguage;
    private int _recordingDeviceLoadGeneration;

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _flexDiscovery.RadiosChanged -= OnFlexDiscoveryRadiosChanged;
        _flexDiscovery.Dispose();
        StopRemoteVoiceMeterTimer();
        if (_remoteVoice is not null)
            _remoteVoice.StateChanged -= OnRemoteVoiceLevelsChanged;
        _remoteVoice?.StopTests();
        RestoreRemoteVoiceAfterTest();
        GC.SuppressFinalize(this);
    }

    [ObservableProperty]
    private string _displayName = "";

    [ObservableProperty]
    private string _callsign = "";

    [ObservableProperty]
    private double _latitudeDeg;

    [ObservableProperty]
    private double _longitudeDeg;

    [ObservableProperty]
    private double _altitudeMeters;

    [ObservableProperty]
    private string _gridSquare = "";

    public ObservableCollection<HorizonMaskPoint> HorizonMaskPoints { get; } = [];

    [ObservableProperty]
    private double _minimumElevationDeg = 5;

    [ObservableProperty]
    private int _passPredictionHours = 48;
    [ObservableProperty]
    private int _elementAgeWarningDays = ElementAgeWarning.DefaultDays;
    [ObservableProperty]
    private bool _showMoonInPasses;
    [ObservableProperty]
    private bool _showMoonOnMap = true;
    [ObservableProperty]
    private double _moonElevationLimitDeg;
    [ObservableProperty]
    private double _moonMaximumElevationDeg = 90;
    [ObservableProperty]
    private bool _moonUseHorizonMask;
    [ObservableProperty]
    private bool _useManualSolarFlux;
    [ObservableProperty]
    private double _manualSolarFluxSfu = OscarWatch.Core.Eme.SolarFluxInfo.DefaultFluxSfu;
    [ObservableProperty]
    private string _solarFluxStatusText = "";
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RefreshSolarFluxCommand))]
    private bool _isRefreshingSolarFlux;

    [ObservableProperty]
    private int _upcomingPassesMinDurationMinutes;

    [ObservableProperty]
    private AppThemePreference _themePreference = AppThemePreference.System;

    [ObservableProperty]
    private int _uiScalePercent = UiScale.DefaultPercent;

    [ObservableProperty]
    private bool _showFootprintMotionArrows = true;

    [ObservableProperty]
    private int _footprintFillOpacityPercent = FootprintAppearance.DefaultFillOpacityPercent;

    [ObservableProperty]
    private int _footprintRingOpacityPercent = FootprintAppearance.DefaultRingOpacityPercent;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFootprintOutlineColourEnabled))]
    private bool _footprintUseCustomOutlineColour;

    [ObservableProperty]
    private Color _footprintOutlineColour = Colors.White;

    public bool IsFootprintOutlineColourEnabled => FootprintUseCustomOutlineColour;

    [ObservableProperty]
    private bool _showGreylineOverlay;

    [ObservableProperty]
    private bool _showMultiTrackOverlay = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCustomMapCentreLongitudeEnabled))]
    private MapCentreMode _mapCentreMode = MapCentreMode.Greenwich;

    [ObservableProperty]
    private double _mapCentreLongitudeDeg;

    [ObservableProperty]
    private MapBasemapStyle _mapBasemapStyle = MapBasemapStyle.BlueMarble;

    [ObservableProperty]
    private bool _use24HourClock;

    [ObservableProperty]
    private bool _displayTimesInUtc;

    public IReadOnlyList<string> ClockFormatLabels { get; }

    public IReadOnlyList<string> TimeDisplayLabels { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowLanguageRestartNote))]
    private LanguageOption? _selectedLanguage;

    public bool ShowLanguageRestartNote =>
        !string.Equals(
            LocalizationCulture.NormalizeLanguageCode(SelectedLanguage?.Code),
            _uiLanguageAtOpen,
            StringComparison.OrdinalIgnoreCase);

    public IReadOnlyList<LanguageOption> LanguageOptions { get; }

    [ObservableProperty]
    private TleSourceOption? _tleSourceOption;

    [ObservableProperty]
    private string _tleCustomUrl = "";

    [ObservableProperty]
    private string _tleLocalFilePath = "";

    [ObservableProperty]
    private TleAutoUpdateOption? _tleAutoUpdateOption;

    [ObservableProperty]
    private bool _transponderDatabaseCheckOnStartup = true;

    [ObservableProperty]
    private bool _appUpdateCheckEnabled = true;

    public IReadOnlyList<TleSourceOption> TleSourceOptions { get; }

    public string TleCustomUrlWatermark { get; } = TleSourceResolver.CelestrakAmsatJsonExampleUrl;

    public bool ShowTleCustomUrl => TleSourceOption?.Mode == TleSourceMode.CustomUrl;

    public bool ShowTleLocalFile => TleSourceOption?.Mode == TleSourceMode.LocalFile;

    [ObservableProperty]
    private bool _voiceAnnouncementsEnabled;

    [ObservableProperty]
    private double _announceElevationDeg = -3;

    [ObservableProperty]
    private SpeechVoiceOption? _selectedSpeechVoice;

    [ObservableProperty]
    private int _passScheduleLeadMinutes = PassScheduleSettings.DefaultLeadMinutesBeforeAos;

    [ObservableProperty]
    private bool _passScheduleSoundEnabled = true;

    [ObservableProperty]
    private bool _passScheduleAlertEnabled = true;

    [ObservableProperty]
    private bool _passRecordingEnabled;

    [ObservableProperty]
    private double _recordingStartElevationDeg = 5;

    [ObservableProperty]
    private double _recordingStopElevationDeg = 3;

    [ObservableProperty]
    private string _recordingOutputFolder = "";

    public string RecordingOutputFolderWatermark =>
        _l.Get("Settings.Recording.OutputWatermark", RecordingFileNameFormat.GetDefaultOutputFolderDisplay());

    [ObservableProperty]
    private string _recordingFolderUsageText = "";

    [ObservableProperty]
    private RecordingDeviceOption? _selectedRecordingDevice;

    [ObservableProperty]
    private RecordingFormatOption? _selectedRecordingFormat;

    [ObservableProperty]
    private RecordingContainerOption? _selectedRecordingContainer;

    [ObservableProperty]
    private string _recordingFfmpegStatus = "";

    [ObservableProperty]
    private string _recordingTestStatus = "";

    public ObservableCollection<RecordingDeviceOption> RecordingDeviceOptions { get; } = [];

    [ObservableProperty]
    private bool _recordingAvailable = true;

    [ObservableProperty]
    private bool _recordingDevicesLoading;

    [ObservableProperty]
    private bool _recordingDevicesLoaded;

    public bool RecordingUnavailable => RecordingDevicesLoaded && !RecordingAvailable;

    public bool RecordingInputEnabled => RecordingAvailable && !RecordingDevicesLoading;

    public string RecordingUnavailableText =>
        _recording.UnavailableReason ?? _l.Get("Settings.Recording.Unavailable");

    public IReadOnlyList<RecordingFormatOption> RecordingFormatOptions { get; }

    public IReadOnlyList<RecordingContainerOption> RecordingContainerOptions { get; }

    [ObservableProperty]
    private bool _rotatorEnabled;

    [ObservableProperty]
    private string? _selectedComPort;

    [ObservableProperty]
    private string? _selectedElevationComPort;

    [ObservableProperty]
    private int _rotatorBaudRate = 4800;

    [ObservableProperty]
    private string _rotatorNetworkHost = RotatorSettings.DefaultNetworkHost;

    [ObservableProperty]
    private int _rotatorNetworkPort = RotatorSettings.DefaultNetworkPort;

    [ObservableProperty]
    private int _rotatorAzimuthEndStopDeg;

    [ObservableProperty]
    private bool _rotatorReverseAtAzimuthEndStop;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRotatorNetworkTestStatus))]
    private string _rotatorNetworkTestStatus = "";

    public bool HasRotatorNetworkTestStatus => !string.IsNullOrEmpty(RotatorNetworkTestStatus);

    private int _rotatorNetworkTestRequestId;

    [ObservableProperty]
    private double _rotatorTrackStartElevationDeg = -3;

    [ObservableProperty]
    private double _rotatorParkAzimuthDeg;

    [ObservableProperty]
    private double _rotatorParkElevationDeg;

    [ObservableProperty]
    private bool _rotatorParkAfterPass = true;

    [ObservableProperty]
    private double _rotatorAzimuthOffsetDeg;

    [ObservableProperty]
    private double _rotatorElevationOffsetDeg;

    [ObservableProperty]
    private double _rotatorMovementThresholdDeg = 1.0;

    [ObservableProperty]
    private int _rotatorCommandGapMs = 200;

    public ObservableCollection<string> AvailableComPorts { get; } = [];

    public bool ShowLinuxSerialPortHint => OperatingSystem.IsLinux();

    public bool SpeechAvailable { get; }

    public bool SpeechUnavailable => !SpeechAvailable;

    public string VoicePreviewText { get; } = SatelliteNamePhonetics.SampleAnnouncementText;

    public IReadOnlyList<SpeechVoiceOption> SpeechVoiceOptions { get; }

    public IReadOnlyList<ThemeOption> ThemeOptions { get; }

    public IReadOnlyList<UiScaleOption> UiScaleOptions { get; }

    public IReadOnlyList<MapCentreModeOption> MapCentreModeOptions { get; }

    public IReadOnlyList<MapBasemapStyleOption> MapBasemapStyleOptions { get; }

    [ObservableProperty]
    private ThemeOption? _selectedThemeOption;

    [ObservableProperty]
    private UiScaleOption? _selectedUiScaleOption;

    [ObservableProperty]
    private MapCentreModeOption? _selectedMapCentreModeOption;

    [ObservableProperty]
    private MapBasemapStyleOption? _selectedMapBasemapStyleOption;

    public IReadOnlyList<TleAutoUpdateOption> TleAutoUpdateOptions { get; }

    public int[] RotatorBaudRateOptions { get; } = [600, 1200, 2400, 4800, 9600, 19200, 38400, 57600, 115200];

    public int[] RigBaudRateOptions { get; } = [1200, 2400, 4800, 9600, 19200, 38400, 57600, 115200];

    public IReadOnlyList<RotatorTypeOption> RotatorTypeChoices { get; }

    [ObservableProperty]
    private RotatorTypeOption? _selectedRotatorTypeChoice;

    public IReadOnlyList<ProsistelProtocolOption> ProsistelProtocolChoices { get; }

    [ObservableProperty]
    private ProsistelProtocolOption? _selectedProsistelProtocolChoice;

    public IReadOnlyList<RotatorTransportOption> RotatorTransportChoices { get; }

    [ObservableProperty]
    private RotatorTransportOption? _selectedRotatorTransportChoice;

    public IReadOnlyList<RotatorAzimuthOption> AzimuthRangeChoices { get; }

    public IReadOnlyList<RotatorElevationOption> ElevationRangeChoices { get; }

    [ObservableProperty]
    private RotatorAzimuthOption? _selectedAzimuthRangeChoice;

    [ObservableProperty]
    private RotatorElevationOption? _selectedElevationRangeChoice;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RotatorSmartAzimuth450Active))]
    private bool _rotatorSmartAzimuth450 = true;

    public bool IsRotatorSmartAzimuth450Enabled => RotatorSettings.SupportsNorthOverlap(
        SelectedRotatorTypeChoice?.Value ?? RotatorType.YaesuGs232,
        SelectedAzimuthRangeChoice?.Value ?? RotatorAzimuthRange.Deg450,
        RotatorAzimuthEndStopDeg);

    public bool RotatorSmartAzimuth450Active
    {
        get => IsRotatorSmartAzimuth450Enabled && RotatorSmartAzimuth450;
        set
        {
            if (IsRotatorSmartAzimuth450Enabled)
                RotatorSmartAzimuth450 = value;
        }
    }

    public bool ShowRotatorAzimuthEndStop => SelectedRotatorTypeChoice?.Value != RotatorType.AntRunner;
    public bool ShowRotatorEndStopReversal => ShowRotatorAzimuthEndStop && RotatorAzimuthEndStopDeg != 0;
    public double RotatorParkAzimuthMaximum => ShowRotatorAzimuthEndStop && !IsRotatorSmartAzimuth450Enabled ? 360 : 450;

    private double ToSupportedParkAzimuth(double azimuth) =>
        RotatorAzimuthEndStopDeg != 0 && RotatorParkAzimuthMaximum == 360 && azimuth > 360
            ? RotatorAzimuthPlanner.Normalize360(azimuth)
            : Math.Min(azimuth, RotatorParkAzimuthMaximum);

    public double RotatorParkElevationMinimum =>
        RotatorSettings.MinParkElevationDeg(SelectedRotatorTypeChoice?.Value ?? RotatorType.YaesuGs232);

    public double RotatorParkElevationMaximum =>
        (double)(SelectedElevationRangeChoice?.Value ?? RotatorElevationRange.Deg180);

    [ObservableProperty]
    private bool _rotatorAzimuthOnly;

    public bool ShowRotatorAzimuthOnlyOption =>
        SelectedRotatorTypeChoice?.Value == RotatorType.YaesuGs232;

    public bool ShowProsistelProtocolOption =>
        SelectedRotatorTypeChoice?.Value == RotatorType.Prosistel;

    public string RotatorTypeNote => SelectedRotatorTypeChoice?.Value switch
    {
        RotatorType.Spid => _l.Get("Settings.Rotator.TypeNote.Spid"),
        RotatorType.SpidMd01 => _l.Get("Settings.Rotator.TypeNote.SpidMd01"),
        RotatorType.EasyComm => _l.Get("Settings.Rotator.TypeNote.EasyComm"),
        RotatorType.Saebrt => _l.Get("Settings.Rotator.TypeNote.Saebrt"),
        RotatorType.UrcTcp => _l.Get("Settings.Rotator.TypeNote.Urc"),
        RotatorType.GreenHeronRt21 => _l.Get("Settings.Rotator.TypeNote.GreenHeron"),
        RotatorType.AntRunner => _l.Get("Settings.Rotator.TypeNote.AntRunner"),
        RotatorType.RotCtlTcp => _l.Get("Settings.Rotator.TypeNote.RotCtlTcp"),
        RotatorType.Prosistel => _l.Get("Settings.Rotator.TypeNote.Prosistel"),
        _ => _l.Get("Settings.Rotator.TypeNote.Gs232")
    };

    public bool IsRotatorAzimuthOnlyActive => ShowRotatorAzimuthOnlyOption && RotatorAzimuthOnly;

    public bool ShowRotatorElevationSettings => !IsRotatorAzimuthOnlyActive;

    public bool IsRotatorKeyholeSettingsVisible =>
        SelectedElevationRangeChoice?.Value == RotatorElevationRange.Deg180
        && !IsRotatorAzimuthOnlyActive;

    public bool ShowRotatorTransportFields =>
        SelectedRotatorTypeChoice?.Value is not (
            RotatorType.UrcTcp or RotatorType.SpidMd01 or RotatorType.RotCtlTcp or RotatorType.GreenHeronRt21);

    public bool ShowRotatorSerialFields =>
        ShowRotatorTransportFields
        && SelectedRotatorTransportChoice?.Value != RotatorTransportKind.Tcp;

    public bool ShowRotatorDualSerialFields =>
        SelectedRotatorTypeChoice?.Value == RotatorType.GreenHeronRt21;

    public bool ShowRotatorNetworkFields =>
        SelectedRotatorTypeChoice?.Value is RotatorType.UrcTcp or RotatorType.SpidMd01 or RotatorType.RotCtlTcp
        || (ShowRotatorTransportFields
            && SelectedRotatorTransportChoice?.Value == RotatorTransportKind.Tcp);

    public bool ShowRotatorUrcNetworkNote =>
        SelectedRotatorTypeChoice?.Value == RotatorType.UrcTcp;

    public bool ShowRotatorSpidMd01NetworkNote =>
        SelectedRotatorTypeChoice?.Value == RotatorType.SpidMd01;

    public bool ShowRotatorRotCtlNetworkNote =>
        SelectedRotatorTypeChoice?.Value == RotatorType.RotCtlTcp;

    public bool ShowRotatorTcpSerialNetworkNote =>
        ShowRotatorTransportFields
        && SelectedRotatorTransportChoice?.Value == RotatorTransportKind.Tcp;

    [ObservableProperty]
    private bool _rotatorKeyholeAvoidanceEnabled;

    [ObservableProperty]
    private double _rotatorSlewRateDegPerSec = 3.0;

    [ObservableProperty]
    private double _rotatorKeyholeThresholdDeg = 80.0;

    [ObservableProperty]
    private bool _rigEnabled;

    [ObservableProperty]
    private string? _selectedRigComPort;

    [ObservableProperty]
    private int _rigBaudRate = 19200;

    [ObservableProperty]
    private string _rigCivAddress = "60";

    [ObservableProperty]
    private int _rigDopplerThresholdFmHz = 350;

    [ObservableProperty]
    private int _rigDopplerThresholdLinearHz = 50;

    [ObservableProperty]
    private int _rigInteractiveDialSettleMs = InteractiveDialResumePolicy.DefaultSettleMs;

    [ObservableProperty]
    private int _rigInteractiveUplinkResumeMs = InteractiveDialResumePolicy.DefaultUplinkResumeMs;

    [ObservableProperty]
    private bool _rigDopplerAdaptiveThresholdEnabled = true;

    [ObservableProperty]
    private bool _rigDopplerPassLogEnabled;

    [ObservableProperty]
    private bool _rigPassbandOnScreenTuneEnabled;

    [ObservableProperty]
    private bool _rigFrequencyPanelPttEnabled;

    [ObservableProperty]
    private int _rigFrequencyPanelPttTimeoutSeconds = FrequencyPanelPttTimeout.DefaultSeconds;

    [ObservableProperty]
    private int _rigCatDelayMs = 50;

    [ObservableProperty]
    private bool _rigKenwoodHardwareRtsEnabled = true;

    [ObservableProperty]
    private bool _rigKenwoodTraceEnabled = true;

    [ObservableProperty]
    private bool _rigExitSatelliteModeOnClose = true;

    [ObservableProperty]
    private bool _rigDopplerCatLeadEnabled = true;

    [ObservableProperty]
    private int _rigDopplerCatLeadMs = RigSettings.DefaultDopplerCatLeadMs;

    [ObservableProperty]
    private int _rigDopplerCatLeadGainPercent = RigSettings.DefaultDopplerCatLeadGainPercent;

    [ObservableProperty]
    private bool _rigCwKeepSidebandDownlink;

    [ObservableProperty]
    private bool _dualRadioEnabled;

    [ObservableProperty]
    private RigTypeOption? _selectedRigTypeChoice;

    public Ft847OneWayOption RigFt847 { get; } = new();
    public Ft847OneWayOption DownlinkFt847 { get; } = new();
    public Ft847OneWayOption UplinkFt847 { get; } = new();

    [ObservableProperty]
    private Ic910PowerClassOption? _selectedIc910PowerClassChoice;

    [ObservableProperty]
    private Ic9700PowerClassOption? _selectedIc9700PowerClassChoice;

    [ObservableProperty]
    private RigTypeOption? _selectedDownlinkRigTypeChoice;

    [ObservableProperty]
    private RigTypeOption? _selectedUplinkRigTypeChoice;

    [ObservableProperty]
    private string? _selectedDownlinkComPort;

    [ObservableProperty]
    private string? _selectedUplinkComPort;

    [ObservableProperty]
    private int _downlinkBaudRate = RigSettings.Ft817818DefaultBaudRate;

    [ObservableProperty]
    private int _uplinkBaudRate = RigSettings.Ft817818DefaultBaudRate;

    [ObservableProperty]
    private RigRegionOption? _selectedDownlinkRegionChoice;

    [ObservableProperty]
    private RigRegionOption? _selectedUplinkRegionChoice;

    [ObservableProperty]
    private int _downlinkCatDelayMs = 50;

    [ObservableProperty]
    private int _uplinkCatDelayMs = 50;

    [ObservableProperty]
    private string _downlinkCivAddress = "";

    [ObservableProperty]
    private string _uplinkCivAddress = "";

    [ObservableProperty]
    private string _downlinkNetworkHost = RigEndpointSettings.SdrRigCtlDefaultHost;

    [ObservableProperty]
    private int _downlinkNetworkPort = RigEndpointSettings.SdrRigCtlDefaultPort;

    [ObservableProperty]
    private string _downlinkSdrTestStatus = "";

    [ObservableProperty]
    private string _rigNetworkHost = "";

    [ObservableProperty]
    private int _rigNetworkPort = RigSettings.FlexSmartSdrDefaultPort;

    [ObservableProperty]
    private string _rigFlexRadioSerial = "";

    [ObservableProperty]
    private string _rigFlexTestStatus = "";

    [ObservableProperty]
    private FlexAntennaPortOption? _selectedFlexVhfRxAnt;

    [ObservableProperty]
    private FlexAntennaPortOption? _selectedFlexUhfRxAnt;

    [ObservableProperty]
    private FlexAntennaPortOption? _selectedFlexVhfTxAnt;

    [ObservableProperty]
    private FlexAntennaPortOption? _selectedFlexUhfTxAnt;

    [ObservableProperty]
    private FlexDiscoveredRadioOption? _selectedFlexDiscoveredRadio;

    [ObservableProperty]
    private RigRegionOption? _selectedRigRegionChoice;

    [ObservableProperty]
    private bool _showComPortConflict;

    [ObservableProperty]
    private string _comPortConflictText = "";

    [ObservableProperty]
    private bool _showDualRadioIncomplete;

    [ObservableProperty]
    private string _dualRadioIncompleteText = "";

    [ObservableProperty]
    private bool _gpsEnabled;

    [ObservableProperty]
    private GpsConnectionOption? _selectedGpsConnectionChoice;

    [ObservableProperty]
    private string? _selectedGpsComPort;

    [ObservableProperty]
    private int _gpsBaudRate = GpsSettings.DefaultBaudRate;

    [ObservableProperty]
    private string _gpsdHost = GpsSettings.DefaultGpsdHost;

    [ObservableProperty]
    private int _gpsdPort = GpsSettings.DefaultGpsdPort;

    [ObservableProperty]
    private bool _gpsAutoUpdateStation;

    [ObservableProperty]
    private bool _gpsUseAltitude = true;

    [ObservableProperty]
    private bool _gpsUseTimeForTracking;

    [ObservableProperty]
    private bool _gpsUseTimeForFt4 = true;

    [ObservableProperty]
    private int _gpsMinSatellites = 3;

    [ObservableProperty]
    private string _gpsStatusText = "";

    public int[] GpsBaudRateOptions { get; } = [4800, 9600, 38400, 57600, 115200];

    public IReadOnlyList<GpsConnectionOption> GpsConnectionChoices { get; }

    public bool ShowGpsSerialFields =>
        SelectedGpsConnectionChoice?.Value != GpsConnectionKind.Gpsd;

    public bool ShowGpsGpsdFields =>
        SelectedGpsConnectionChoice?.Value == GpsConnectionKind.Gpsd;

    [ObservableProperty]
    private bool _cloudlogEnabled;

    [ObservableProperty]
    private string _cloudlogBaseUrl = "";

    [ObservableProperty]
    private string _cloudlogApiKey = "";

    [ObservableProperty]
    private string _cloudlogRadioName = "OscarWatch";

    [ObservableProperty]
    private int _cloudlogMinUpdateIntervalMs = CloudlogRadioPublishPolicy.DefaultKeepaliveIntervalMs;

    [ObservableProperty]
    private string _cloudlogTestStatus = "";

    [ObservableProperty]
    private bool _qrzEnabled;

    [ObservableProperty]
    private string _qrzUsername = "";

    [ObservableProperty]
    private string _qrzPassword = "";

    [ObservableProperty]
    private string _qrzTestStatus = "";

    [ObservableProperty]
    private bool _hamQthEnabled;

    [ObservableProperty]
    private string _hamQthUsername = "";

    [ObservableProperty]
    private string _hamQthPassword = "";

    [ObservableProperty]
    private string _hamQthTestStatus = "";

    [ObservableProperty]
    private bool _cloudlogCheckRoveGrids = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowCloudlogLogbookPicker))]
    private CloudlogLogbookOption? _selectedCloudlogLogbook;

    public ObservableCollection<CloudlogLogbookOption> CloudlogLogbooks { get; } = [];

    public bool ShowCloudlogLogbookPicker => CloudlogLogbooks.Count > 0;

    [ObservableProperty]
    private bool _satelliteLinkEnabled;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SatelliteLinkUrlPreview))]
    private int _satelliteLinkPort = SatelliteLinkSettings.DefaultPort;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SatelliteLinkUrlPreview))]
    private bool _satelliteLinkAllowLanClients;

    [ObservableProperty]
    private bool _satelliteLinkOnlyWhenInRange;

    [ObservableProperty]
    private int _satelliteLinkUpdateIntervalMs = SatelliteLinkSettings.DefaultUpdateIntervalMs;

    [ObservableProperty]
    private string _satelliteLinkTestStatus = "";

    public string SatelliteLinkUrlPreview =>
        SatelliteLinkListenPrefixBuilder.FormatEndpointPreview(new SatelliteLinkSettings
        {
            Port = SatelliteLinkPort,
            AllowLanClients = SatelliteLinkAllowLanClients
        });

    [ObservableProperty]
    private bool _remoteLinkEnabled;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RemoteLinkUrlPreview))]
    private int _remoteLinkPort = RemoteLinkSettings.DefaultPort;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RemoteLinkUrlPreview))]
    private bool _remoteLinkAllowLanClients;

    [ObservableProperty]
    private string _remoteLinkToken = "";

    [ObservableProperty]
    private string _remoteLinkTestStatus = "";

    public string RemoteLinkUrlPreview =>
        OscarWatch.Core.RemoteLink.RemoteLinkListenPrefixBuilder.FormatEndpointPreview(new RemoteLinkSettings
        {
            Port = RemoteLinkPort,
            AllowLanClients = RemoteLinkAllowLanClients
        });

    partial void OnRemoteLinkEnabledChanged(bool value)
    {
        if (value && string.IsNullOrWhiteSpace(RemoteLinkToken))
            RemoteLinkToken = RemoteLinkSettings.CreateToken();
    }

    [ObservableProperty]
    private bool _hamsAtEnabled;

    [ObservableProperty]
    private string _hamsAtApiKey = "";

    [ObservableProperty]
    private int _hamsAtRefreshIntervalMinutes = 10;

    [ObservableProperty]
    private string _hamsAtTestStatus = "";

    [ObservableProperty]
    private bool _satelliteStatusEnabled;

    [ObservableProperty]
    private bool _satelliteStatusAutoReportOnQso;

    [ObservableProperty]
    private string _satelliteStatusBaseUrl = "https://oscarwatch.org";

    [ObservableProperty]
    private string _satelliteStatusApiToken = "";

    [ObservableProperty]
    private string _satelliteStatusTestStatus = "";

    public IReadOnlyList<RigTypeOption> RigTypeChoices { get; }

    public IReadOnlyList<Ic910PowerClassOption> Ic910PowerClassChoices { get; }

    public IReadOnlyList<Ic9700PowerClassOption> Ic9700PowerClassChoices { get; }

    public IReadOnlyList<RigTypeOption> RigDualTypeChoices { get; }

    public IReadOnlyList<RigTypeOption> RigDualDownlinkTypeChoices { get; }

    public IReadOnlyList<RigTypeOption> RigDualUplinkTypeChoices { get; }

    public sealed record SettingsProfileChoice(string Id, string Name);

    public TransverterListSettingsViewModel RigReceiveTransverters { get; }
    public TransverterListSettingsViewModel RigTransmitTransverters { get; }
    public TransverterListSettingsViewModel DownlinkTransverters { get; }
    public TransverterListSettingsViewModel UplinkTransverters { get; }

    public KenwoodHfLegSettingsViewModel DownlinkKenwood { get; }

    public KenwoodHfLegSettingsViewModel UplinkKenwood { get; }

    /// <summary>IC-9700 serial or network control (single radio).</summary>
    public IcomLanSettingsViewModel RigIcomLan { get; }

    /// <summary>IC-705, IC-905 or IC-7300 serial or network control (downlink leg).</summary>
    public IcomLanSettingsViewModel DownlinkIcomLan { get; }

    /// <summary>IC-705, IC-905 or IC-7300 serial or network control (uplink leg).</summary>
    public IcomLanSettingsViewModel UplinkIcomLan { get; }

    public bool ShowDownlinkSerialFields =>
        DualRadioEnabled
        && SelectedDownlinkRigTypeChoice?.Value != RigType.SdrRigCtlTcp
        && DownlinkKenwood?.UsesLan != true
        && DownlinkIcomLan?.UsesLan != true;

    public bool ShowDownlinkSdrFields =>
        DualRadioEnabled
        && SelectedDownlinkRigTypeChoice?.Value == RigType.SdrRigCtlTcp;

    public bool ShowDownlinkSdrConsole =>
        DualRadioEnabled && SelectedDownlinkRigTypeChoice?.Value == RigType.SdrConsole;

    public bool ShowDownlinkRegion =>
        DualRadioEnabled
        && !RigSettings.IsSdrDownlinkEndpoint(SelectedDownlinkRigTypeChoice?.Value ?? RigType.None);

    public bool ShowUplinkSerialFields =>
        DualRadioEnabled
        && SelectedUplinkRigTypeChoice?.Value != RigType.Dummy
        && UplinkKenwood?.UsesLan != true
        && UplinkIcomLan?.UsesLan != true;

    public bool ShowRigKenwoodHfHint =>
        DualRadioEnabled
        && (RigSettings.IsKenwoodHfEndpoint(SelectedDownlinkRigTypeChoice?.Value ?? RigType.None)
            || RigSettings.IsKenwoodHfEndpoint(SelectedUplinkRigTypeChoice?.Value ?? RigType.None));

    public bool ShowRigSingleConfig => !DualRadioEnabled;

    public bool ShowRigDualConfig => DualRadioEnabled;

    public bool ShowRigSerialFields =>
        !DualRadioEnabled
        && SelectedRigTypeChoice?.Value is not (RigType.FlexSmartSdr or RigType.Dummy)
        && RigIcomLan?.UsesLan != true;

    public bool ShowRigFlexFields =>
        !DualRadioEnabled
        && SelectedRigTypeChoice?.Value == RigType.FlexSmartSdr;

    public bool ShowRigSdrConsole =>
        !DualRadioEnabled && SelectedRigTypeChoice?.Value == RigType.SdrConsole;

    public bool ShowRigRegion => ShowRigSerialFields && !ShowRigSdrConsole;

    public bool ShowRigCivAddress =>
        !DualRadioEnabled
        && SelectedRigTypeChoice?.Value is RigType.IcomIc910 or RigType.IcomIc9100 or RigType.IcomIc9700
            or RigType.IcomIc821h or RigType.IcomIc820;

    public bool ShowIc910PowerClass =>
        (!DualRadioEnabled && SelectedRigTypeChoice?.Value == RigType.IcomIc910)
        || (DualRadioEnabled
            && (SelectedDownlinkRigTypeChoice?.Value == RigType.IcomIc910
                || SelectedUplinkRigTypeChoice?.Value == RigType.IcomIc910));

    public bool ShowIc9700PowerClass =>
        (!DualRadioEnabled && SelectedRigTypeChoice?.Value == RigType.IcomIc9700)
        || (DualRadioEnabled
            && (SelectedDownlinkRigTypeChoice?.Value == RigType.IcomIc9700
                || SelectedUplinkRigTypeChoice?.Value == RigType.IcomIc9700));

    public bool ShowRigFt847CatHint =>
        (!DualRadioEnabled && SelectedRigTypeChoice?.Value == RigType.YaesuFt847)
        || (DualRadioEnabled
            && (SelectedDownlinkRigTypeChoice?.Value == RigType.YaesuFt847
                || SelectedUplinkRigTypeChoice?.Value == RigType.YaesuFt847));

    /// <summary>TS-2000 Trace and single-radio RTS options (satellite mode path).</summary>
    public bool ShowRigTs2000SingleOptions =>
        !DualRadioEnabled && SelectedRigTypeChoice?.Value == RigType.KenwoodTs2000;

    /// <summary>TS-790 single-radio RTS option (no TRACE / SATL).</summary>
    public bool ShowRigTs790SingleOptions =>
        !DualRadioEnabled && SelectedRigTypeChoice?.Value == RigType.KenwoodTs790;

    public bool ShowRigTs2000CatHint =>
        ShowRigTs2000SingleOptions
        || (DualRadioEnabled
            && (SelectedDownlinkRigTypeChoice?.Value == RigType.KenwoodTs2000
                || SelectedUplinkRigTypeChoice?.Value == RigType.KenwoodTs2000));

    public bool ShowRigTs790CatHint => ShowRigTs790SingleOptions;

    public bool ShowRigFlexHint =>
        SelectedRigTypeChoice?.Value == RigType.FlexSmartSdr;

    public bool ShowRigFlexDuplexWarning =>
        ShowRigFlexFields
        && SelectedFlexDiscoveredRadio is { Radio: not null } opt
        && !string.IsNullOrWhiteSpace(opt.Radio.Model)
        && !FlexDiscoveryCodec.LooksDuplexCapable(opt.Radio.Model);

    public ObservableCollection<FlexDiscoveredRadioOption> DiscoveredFlexRadios { get; } = [];

    public IReadOnlyList<FlexAntennaPortOption> FlexAntennaPortChoices { get; }

    public bool ShowRigFt817CatHint =>
        DualRadioEnabled
        && (SelectedDownlinkRigTypeChoice?.Value is RigType.YaesuFt817 or RigType.YaesuFt818
            || SelectedUplinkRigTypeChoice?.Value is RigType.YaesuFt817 or RigType.YaesuFt818);

    public bool ShowDownlinkCivAddress =>
        DualRadioEnabled
        && (SelectedDownlinkRigTypeChoice?.Value is RigType.IcomIc705 or RigType.IcomIc7300 or RigType.IcomIc905
            or RigType.IcomIc7100 or RigType.IcomId5200
            || RigSettings.IsIc706SeriesEndpoint(SelectedDownlinkRigTypeChoice?.Value ?? RigType.None)
            || RigSettings.IsIcomSatelliteCivEndpoint(SelectedDownlinkRigTypeChoice?.Value ?? RigType.None));

    public bool ShowUplinkCivAddress =>
        DualRadioEnabled
        && (SelectedUplinkRigTypeChoice?.Value is RigType.IcomIc705 or RigType.IcomIc7300 or RigType.IcomIc905
            or RigType.IcomIc7100 or RigType.IcomId5200
            || RigSettings.IsIc706SeriesEndpoint(SelectedUplinkRigTypeChoice?.Value ?? RigType.None)
            || RigSettings.IsIcomSatelliteCivEndpoint(SelectedUplinkRigTypeChoice?.Value ?? RigType.None));

    public bool ShowDownlinkIc705CivHint =>
        DualRadioEnabled && SelectedDownlinkRigTypeChoice?.Value == RigType.IcomIc705;

    public bool ShowDownlinkIc7300CivHint =>
        DualRadioEnabled && SelectedDownlinkRigTypeChoice?.Value == RigType.IcomIc7300;

    public bool ShowDownlinkIc905CivHint =>
        DualRadioEnabled && SelectedDownlinkRigTypeChoice?.Value == RigType.IcomIc905;

    public bool ShowDownlinkIc7100CivHint =>
        DualRadioEnabled && SelectedDownlinkRigTypeChoice?.Value == RigType.IcomIc7100;

    public bool ShowDownlinkId5200CivHint =>
        DualRadioEnabled && SelectedDownlinkRigTypeChoice?.Value == RigType.IcomId5200;

    public bool ShowDownlinkIc706CivHint =>
        DualRadioEnabled && SelectedDownlinkRigTypeChoice?.Value == RigType.IcomIc706;

    public bool ShowDownlinkIc706MkiiCivHint =>
        DualRadioEnabled && SelectedDownlinkRigTypeChoice?.Value == RigType.IcomIc706Mkii;

    public bool ShowDownlinkIc706MkiiGCivHint =>
        DualRadioEnabled && SelectedDownlinkRigTypeChoice?.Value == RigType.IcomIc706MkiiG;

    public bool ShowUplinkIc705CivHint =>
        DualRadioEnabled && SelectedUplinkRigTypeChoice?.Value == RigType.IcomIc705;

    public bool ShowUplinkIc7300CivHint =>
        DualRadioEnabled && SelectedUplinkRigTypeChoice?.Value == RigType.IcomIc7300;

    public bool ShowUplinkIc905CivHint =>
        DualRadioEnabled && SelectedUplinkRigTypeChoice?.Value == RigType.IcomIc905;

    public bool ShowUplinkIc7100CivHint =>
        DualRadioEnabled && SelectedUplinkRigTypeChoice?.Value == RigType.IcomIc7100;

    public bool ShowUplinkId5200CivHint =>
        DualRadioEnabled && SelectedUplinkRigTypeChoice?.Value == RigType.IcomId5200;

    public bool ShowUplinkIc706CivHint =>
        DualRadioEnabled && SelectedUplinkRigTypeChoice?.Value == RigType.IcomIc706;

    public bool ShowUplinkIc706MkiiCivHint =>
        DualRadioEnabled && SelectedUplinkRigTypeChoice?.Value == RigType.IcomIc706Mkii;

    public bool ShowUplinkIc706MkiiGCivHint =>
        DualRadioEnabled && SelectedUplinkRigTypeChoice?.Value == RigType.IcomIc706MkiiG;

    public bool ShowRigIc705CatHint =>
        DualRadioEnabled
        && (SelectedDownlinkRigTypeChoice?.Value == RigType.IcomIc705
            || SelectedUplinkRigTypeChoice?.Value == RigType.IcomIc705);

    public bool ShowRigIc7300CatHint =>
        DualRadioEnabled
        && (SelectedDownlinkRigTypeChoice?.Value == RigType.IcomIc7300
            || SelectedUplinkRigTypeChoice?.Value == RigType.IcomIc7300);

    public bool ShowRigIc905CatHint =>
        DualRadioEnabled
        && (SelectedDownlinkRigTypeChoice?.Value == RigType.IcomIc905
            || SelectedUplinkRigTypeChoice?.Value == RigType.IcomIc905);

    public bool ShowRigIc7100CatHint =>
        DualRadioEnabled
        && (SelectedDownlinkRigTypeChoice?.Value == RigType.IcomIc7100
            || SelectedUplinkRigTypeChoice?.Value == RigType.IcomIc7100);

    public bool ShowRigId5200CatHint =>
        DualRadioEnabled
        && (SelectedDownlinkRigTypeChoice?.Value == RigType.IcomId5200
            || SelectedUplinkRigTypeChoice?.Value == RigType.IcomId5200);

    public bool ShowRigIc706CatHint =>
        DualRadioEnabled
        && (SelectedDownlinkRigTypeChoice?.Value == RigType.IcomIc706
            || SelectedUplinkRigTypeChoice?.Value == RigType.IcomIc706);

    public bool ShowRigIc706MkiiCatHint =>
        DualRadioEnabled
        && (SelectedDownlinkRigTypeChoice?.Value == RigType.IcomIc706Mkii
            || SelectedUplinkRigTypeChoice?.Value == RigType.IcomIc706Mkii);

    public bool ShowRigIc706MkiiGCatHint =>
        DualRadioEnabled
        && (SelectedDownlinkRigTypeChoice?.Value == RigType.IcomIc706MkiiG
            || SelectedUplinkRigTypeChoice?.Value == RigType.IcomIc706MkiiG);

    public bool ShowRigFt857CatHint =>
        DualRadioEnabled
        && (SelectedDownlinkRigTypeChoice?.Value == RigType.YaesuFt857
            || SelectedUplinkRigTypeChoice?.Value == RigType.YaesuFt857);

    public bool ShowRigFt991CatHint =>
        DualRadioEnabled
        && (SelectedDownlinkRigTypeChoice?.Value is RigType.YaesuFt991 or RigType.YaesuFt991a
            || SelectedUplinkRigTypeChoice?.Value is RigType.YaesuFt991 or RigType.YaesuFt991a);

    public bool ShowRigFtx1CatHint =>
        DualRadioEnabled
        && (SelectedDownlinkRigTypeChoice?.Value == RigType.YaesuFtx1
            || SelectedUplinkRigTypeChoice?.Value == RigType.YaesuFtx1);

    public IReadOnlyList<RigRegionOption> RigRegionChoices { get; }

    public SettingsViewModel(
        ISettingsService settings,
        ILocalizationService localization,
        ISpeechService speech,
        IAlertSoundService alertSound,
        IAudioRecordingService recording,
        ICloudlogRadioSyncService cloudlog,
        ICloudlogLookupService cloudlogLookup,
        IQrzCallbookService qrzCallbook,
        IHamQthCallbookService hamQthCallbook,
        IHamsAtRovesService hamsAtRoves,
        IGpsService gps,
        ISatelliteLinkBroadcastService satelliteLink,
        ISatelliteStatusReportService satelliteStatus,
        OscarWatch.Core.Recording.FfmpegLocator? ffmpegLocator = null,
        ISolarFluxService? solarFluxService = null,
        IRotatorController? rotatorController = null,
        ISettingsProfileService? profiles = null,
        IRigController? rigController = null,
        IRemoteLinkService? remoteLink = null,
        IRemoteVoiceService? remoteVoice = null)
    {
        _l = localization;
        _remoteLink = remoteLink;
        _remoteVoice = remoteVoice;
        if (_remoteVoice is not null)
            _remoteVoice.StateChanged += OnRemoteVoiceLevelsChanged;
        RigReceiveTransverters = new(localization, "Settings.Radio.Transverter.UseReceive");
        RigTransmitTransverters = new(localization, "Settings.Radio.Transverter.UseTransmit", singleRadioUplink: true);
        DownlinkTransverters = new(localization, "Settings.Radio.Transverter.Use");
        UplinkTransverters = new(localization, "Settings.Radio.Transverter.Use");
        DownlinkKenwood = new KenwoodHfLegSettingsViewModel(localization, () => DualRadioEnabled);
        UplinkKenwood = new KenwoodHfLegSettingsViewModel(localization, () => DualRadioEnabled);
        DownlinkKenwood.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(KenwoodHfLegSettingsViewModel.UsesLan))
            {
                OnPropertyChanged(nameof(ShowDownlinkSerialFields));
                RefreshComPortConflictIfReady();
            }
        };
        UplinkKenwood.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(KenwoodHfLegSettingsViewModel.UsesLan))
            {
                OnPropertyChanged(nameof(ShowUplinkSerialFields));
                RefreshComPortConflictIfReady();
            }
        };
        RigIcomLan = new IcomLanSettingsViewModel(
            localization, () => !DualRadioEnabled, RigSettings.IsIcomLanSingleRadio, () => RigCivAddress);
        DownlinkIcomLan = new IcomLanSettingsViewModel(
            localization, () => DualRadioEnabled, RigSettings.IsIcomLanEndpoint, () => DownlinkCivAddress);
        UplinkIcomLan = new IcomLanSettingsViewModel(
            localization, () => DualRadioEnabled, RigSettings.IsIcomLanEndpoint, () => UplinkCivAddress);
        RigIcomLan.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(IcomLanSettingsViewModel.UsesLan))
            {
                OnPropertyChanged(nameof(ShowRigSerialFields));
                OnPropertyChanged(nameof(ShowRigRegion));
                RefreshComPortConflictIfReady();
            }
        };
        DownlinkIcomLan.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(IcomLanSettingsViewModel.UsesLan))
            {
                OnPropertyChanged(nameof(ShowDownlinkSerialFields));
                RefreshComPortConflictIfReady();
            }
        };
        UplinkIcomLan.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(IcomLanSettingsViewModel.UsesLan))
            {
                OnPropertyChanged(nameof(ShowUplinkSerialFields));
                RefreshComPortConflictIfReady();
            }
        };
        _cloudlogLookup = cloudlogLookup;
        _qrzCallbook = qrzCallbook;
        _hamQthCallbook = hamQthCallbook;
        _hamsAtRoves = hamsAtRoves;
        _gps = gps;
        _satelliteLink = satelliteLink;
        _satelliteStatus = satelliteStatus;
        _solarFluxService = solarFluxService;
        _rotatorController = rotatorController;
        _rigController = rigController;
        _ffmpegLocator = ffmpegLocator ?? new OscarWatch.Core.Recording.FfmpegLocator();
        LanguageOptions =
        [
            new LanguageOption(LocalizationCulture.DefaultLanguage, _l.Get("Settings.Language.English")),
            new LanguageOption(LocalizationCulture.JapaneseLanguage, _l.Get("Settings.Language.Japanese")),
            new LanguageOption(LocalizationCulture.PortugueseBrazilLanguage, _l.Get("Settings.Language.PortugueseBrazil")),
            new LanguageOption(LocalizationCulture.SimplifiedChineseLanguage, _l.Get("Settings.Language.SimplifiedChinese")),
            new LanguageOption(LocalizationCulture.SpanishLanguage, _l.Get("Settings.Language.Spanish")),
            new LanguageOption(LocalizationCulture.ThaiLanguage, _l.Get("Settings.Language.Thai")),
            new LanguageOption(LocalizationCulture.IndonesianLanguage, _l.Get("Settings.Language.Indonesian")),
            new LanguageOption(LocalizationCulture.RussianLanguage, _l.Get("Settings.Language.Russian")),
            new LanguageOption(LocalizationCulture.GermanLanguage, _l.Get("Settings.Language.German")),
            new LanguageOption(LocalizationCulture.ItalianLanguage, _l.Get("Settings.Language.Italian"))
        ];
        TleSourceOptions =
        [
            new(TleSourceMode.OscarWatch, _l.Get("Settings.Tle.Source.OscarWatch")),
            new(TleSourceMode.AmsatOrg, _l.Get("Settings.Tle.Source.Amsat")),
            new(TleSourceMode.CustomUrl, _l.Get("Settings.Tle.Source.CustomUrl")),
            new(TleSourceMode.LocalFile, _l.Get("Settings.Tle.Source.LocalFile"))
        ];
        TleAutoUpdateOptions =
        [
            new(TleAutoUpdateMode.Manual, _l.Get("Settings.Tle.Update.Manual")),
            new(TleAutoUpdateMode.OnStartup, _l.Get("Settings.Tle.Update.OnStartup")),
            new(TleAutoUpdateMode.EverySixHours, _l.Get("Settings.Tle.Update.EverySixHours"))
        ];
        ThemeOptions =
        [
            new(AppThemePreference.System, _l.Get("Settings.Theme.System")),
            new(AppThemePreference.Light, _l.Get("Settings.Theme.Light")),
            new(AppThemePreference.Dark, _l.Get("Settings.Theme.Dark"))
        ];
        UiScaleOptions = UiScale.AllowedPercents
            .Select(percent => new UiScaleOption(
                percent,
                percent == UiScale.DefaultPercent
                    ? _l.Get("Settings.UiScale.Default")
                    : _l.Get("Settings.UiScale.Percent", percent)))
            .ToArray();
        MapCentreModeOptions =
        [
            new(MapCentreMode.Greenwich, _l.Get("Settings.MapCentre.Greenwich")),
            new(MapCentreMode.Station, _l.Get("Settings.MapCentre.Station")),
            new(MapCentreMode.Custom, _l.Get("Settings.MapCentre.Custom"))
        ];
        MapBasemapStyleOptions =
        [
            new(MapBasemapStyle.BlueMarble, _l.Get("Settings.MapStyle.BlueMarble")),
            new(MapBasemapStyle.Political, _l.Get("Settings.MapStyle.Political"))
        ];
        ClockFormatLabels =
        [
            _l.Get("Settings.ClockFormat.12Hour"),
            _l.Get("Settings.ClockFormat.24Hour")
        ];
        TimeDisplayLabels =
        [
            _l.Get("Pass.Time.Local"),
            _l.Get("Pass.Time.Utc")
        ];
        RotatorTypeChoices =
        [
            new(RotatorType.YaesuGs232, "Yaesu GS-232"),
            new(RotatorType.Spid, "SPID (Rot1Prog / Rot2Prog)"),
            new(RotatorType.SpidMd01, "SPID MD-01 / MD-02 (TCP)"),
            new(RotatorType.EasyComm, "EasyComm"),
            new(RotatorType.Saebrt, "SAEBRTrack"),
            new(RotatorType.UrcTcp, "OZ9AAR URC (TCP)"),
            new(RotatorType.RotCtlTcp, "Network rotator (rotctld TCP)"),
            new(RotatorType.GreenHeronRt21, "Green Heron RT-21 Az-El"),
            new(RotatorType.AntRunner, "AntRunner (GRBL)"),
            new(RotatorType.Prosistel, "PRO.SIS.TEL (Prosistel)")
        ];
        ProsistelProtocolChoices =
        [
            new(ProsistelProtocol.ComboAzEl, _l.Get("Settings.Rotator.ProsistelProtocol.Combo")),
            new(ProsistelProtocol.CboxAzEl, _l.Get("Settings.Rotator.ProsistelProtocol.Cbox"))
        ];
        SelectedProsistelProtocolChoice = ProsistelProtocolChoices[0];
        RotatorTransportChoices =
        [
            new(RotatorTransportKind.Serial, _l.Get("Settings.Rotator.Transport.Serial")),
            new(RotatorTransportKind.Tcp, _l.Get("Settings.Rotator.Transport.Tcp"))
        ];
        AzimuthRangeChoices =
        [
            new(RotatorAzimuthRange.Deg360, _l.Get("Settings.Rotator.AzimuthRange360")),
            new(RotatorAzimuthRange.Deg450, _l.Get("Settings.Rotator.AzimuthRange450"))
        ];
        ElevationRangeChoices =
        [
            new(RotatorElevationRange.Deg90, _l.Get("Settings.Rotator.ElevationRange90")),
            new(RotatorElevationRange.Deg180, _l.Get("Settings.Rotator.ElevationRange180"))
        ];
        RigTypeChoices =
        [
            new(RigType.IcomIc910, "ICOM IC-910"),
            new(RigType.IcomIc9100, "ICOM IC-9100"),
            new(RigType.IcomIc9700, "ICOM IC-9700"),
            new(RigType.IcomIc821h, "ICOM IC-821H"),
            new(RigType.IcomIc820, "ICOM IC-820 / IC-820H"),
            new(RigType.YaesuFt847, "Yaesu FT-847"),
            new(RigType.KenwoodTs2000, "Kenwood TS-2000"),
            new(RigType.KenwoodTs790, "Kenwood TS-790"),
            new(RigType.FlexSmartSdr, _l.Get("Settings.Radio.FlexSmartSdr")),
            new(RigType.SdrConsole, _l.Get("Settings.Radio.SdrConsole")),
            new(RigType.Dummy, "Dummy Rig")
        ];
        RigDualTypeChoices =
        [
            new(RigType.YaesuFt817, "Yaesu FT-817"),
            new(RigType.YaesuFt818, "Yaesu FT-818"),
            new(RigType.YaesuFt847, "Yaesu FT-847"),
            new(RigType.YaesuFt857, "Yaesu FT-857 / FT-857D"),
            new(RigType.YaesuFt991, "Yaesu FT-991"),
            new(RigType.YaesuFt991a, "Yaesu FT-991A"),
            new(RigType.YaesuFtx1, "Yaesu FTX-1"),
            new(RigType.IcomIc705, "ICOM IC-705"),
            new(RigType.IcomIc7300, "ICOM IC-7300"),
            new(RigType.IcomIc905, "ICOM IC-905"),
            new(RigType.IcomIc7100, "ICOM IC-7100"),
            new(RigType.IcomId5200, "ICOM ID-5200"),
            new(RigType.IcomIc706, "ICOM IC-706"),
            new(RigType.IcomIc706Mkii, "ICOM IC-706MKII"),
            new(RigType.IcomIc706MkiiG, "ICOM IC-706MKIIG"),
            new(RigType.IcomIc910, "ICOM IC-910"),
            new(RigType.IcomIc9100, "ICOM IC-9100"),
            new(RigType.IcomIc9700, "ICOM IC-9700"),
            new(RigType.IcomIc821h, "ICOM IC-821H"),
            new(RigType.IcomIc820, "ICOM IC-820 / IC-820H"),
            new(RigType.KenwoodThD74, "Kenwood TH-D74"),
            new(RigType.KenwoodThD75, "Kenwood TH-D75"),
            new(RigType.KenwoodTs2000, "Kenwood TS-2000"),
            new(RigType.KenwoodTs990s, "Kenwood TS-990S"),
            new(RigType.KenwoodTs890s, "Kenwood TS-890S"),
            new(RigType.KenwoodTs590s, "Kenwood TS-590S"),
            new(RigType.KenwoodTs590sg, "Kenwood TS-590SG")
        ];
        RigDualDownlinkTypeChoices =
        [
            new(RigType.SdrRigCtlTcp, _l.Get("Settings.Radio.SdrRigCtl")),
            new(RigType.SdrConsole, _l.Get("Settings.Radio.SdrConsole")),
            .. RigDualTypeChoices
        ];
        RigDualUplinkTypeChoices =
        [
            new(RigType.Dummy, _l.Get("Settings.Radio.DummyUplink")),
            .. RigDualTypeChoices
        ];
        RigRegionChoices =
        [
            new(RigRegion.EU, "EU"),
            new(RigRegion.USA, "USA")
        ];
        Ic910PowerClassChoices =
        [
            new(Ic910PowerClass.H, _l.Get("Settings.Radio.Ic910PowerClass.H")),
            new(Ic910PowerClass.D, _l.Get("Settings.Radio.Ic910PowerClass.D")),
            new(Ic910PowerClass.Base, _l.Get("Settings.Radio.Ic910PowerClass.Base"))
        ];
        Ic9700PowerClassChoices =
        [
            new(Ic9700PowerClass.Export, _l.Get("Settings.Radio.Ic9700PowerClass.Export")),
            new(Ic9700PowerClass.Japan, _l.Get("Settings.Radio.Ic9700PowerClass.Japan")),
            new(Ic9700PowerClass.JapanS, _l.Get("Settings.Radio.Ic9700PowerClass.JapanS"))
        ];
        FlexAntennaPortChoices = BuildFlexAntennaPortChoices();
        GpsConnectionChoices =
        [
            new(GpsConnectionKind.Serial, _l.Get("Settings.Gps.Connection.Serial")),
            new(GpsConnectionKind.Gpsd, _l.Get("Settings.Gps.Connection.Gpsd"))
        ];
        RecordingFormatOptions =
        [
            new(RecordingFormatPreset.Mono44100, _l.Get("Settings.Recording.Format.Mono44100")),
            new(RecordingFormatPreset.Mono48000, _l.Get("Settings.Recording.Format.Mono48000")),
            new(RecordingFormatPreset.Stereo44100, _l.Get("Settings.Recording.Format.Stereo44100"))
        ];
        RecordingContainerOptions =
        [
            new(RecordingContainerFormat.Wav, _l.Get("Settings.Recording.FileFormat.Wav")),
            new(RecordingContainerFormat.Mp3, _l.Get("Settings.Recording.FileFormat.Mp3"))
        ];
        _settings = settings;
        _profiles = profiles;
        RefreshProfileChoices();
        _speech = speech;
        _alertSound = alertSound;
        _recording = recording;
        _cloudlog = cloudlog;
        SpeechAvailable = speech.IsAvailable;
        SpeechVoiceOptions = speech.GetAvailableVoices();
        CopyGroundStation(settings.Current.GroundStation, _draft);
        LoadFromDraft();
        SeedSavedComPorts();
        _flexDiscovery.RadiosChanged += OnFlexDiscoveryRadiosChanged;
        Dispatcher.UIThread.Post(MergeDiscoveredComPorts, DispatcherPriority.Background);
    }

    private void SeedSavedComPorts()
    {
        EnsureSavedPortListed(SelectedComPort);
        EnsureSavedPortListed(SelectedElevationComPort);
        EnsureSavedPortListed(SelectedRigComPort);
        EnsureSavedPortListed(SelectedDownlinkComPort);
        EnsureSavedPortListed(SelectedUplinkComPort);
        EnsureSavedPortListed(SelectedGpsComPort);
    }

    private void MergeDiscoveredComPorts()
    {
        foreach (var port in SerialPortDiscovery.GetAvailablePorts())
            EnsureSavedPortListed(port);
    }

    /// <summary>Called when the Recording tab is selected; probes PortAudio only then.</summary>
    public void OnRecordingTabSelected()
    {
        RefreshFfmpegStatus();
        if (!RecordingDevicesLoaded && !RecordingDevicesLoading)
            _ = RefreshRecordingDevicesAsync();
    }

    private void RefreshFfmpegStatus()
    {
        var probe = _ffmpegLocator.Probe(forceRefresh: true);
        RecordingFfmpegStatus = probe.IsAvailable
            ? _l.Get("Settings.Recording.FfmpegAvailable")
            : _l.Get("Settings.Recording.FfmpegUnavailable");
    }

    [RelayCommand]
    private async Task RefreshRecordingDevicesAsync()
    {
        var generation = Interlocked.Increment(ref _recordingDeviceLoadGeneration);
        RecordingDevicesLoading = true;
        OnPropertyChanged(nameof(RecordingInputEnabled));
        RecordingTestStatus = "";

        try
        {
            var previousId = SelectedRecordingDevice?.Id;
            var previousDisplayName = SelectedRecordingDevice?.DisplayName;

            var probeResult = await Task.Run(() =>
            {
                var available = _recording.TryInitialize();
                if (!available)
                {
                    return (
                        Available: false,
                        Devices: (IReadOnlyList<AudioInputDevice>)Array.Empty<AudioInputDevice>(),
                        Reason: _recording.UnavailableReason);
                }

                return (Available: true, Devices: _recording.GetInputDevices(), Reason: (string?)null);
            }).ConfigureAwait(true);

            if (generation != _recordingDeviceLoadGeneration)
                return;

            RecordingAvailable = probeResult.Available;
            RecordingDeviceOptions.Clear();
            foreach (var device in probeResult.Devices)
                RecordingDeviceOptions.Add(new RecordingDeviceOption(device.Id, device.DisplayName));

            SelectedRecordingDevice = FindRecordingDeviceOption(previousId, previousDisplayName);
            // Mark loaded only after options are populated so waiters never observe an empty list.
            RecordingDevicesLoaded = true;

            if (!probeResult.Available && !string.IsNullOrWhiteSpace(probeResult.Reason))
                RecordingTestStatus = probeResult.Reason;
        }
        catch (Exception ex)
        {
            if (generation != _recordingDeviceLoadGeneration)
                return;

            RecordingAvailable = false;
            RecordingDeviceOptions.Clear();
            RecordingTestStatus = ex.Message;
            RecordingDevicesLoaded = true;
        }
        finally
        {
            if (generation == _recordingDeviceLoadGeneration)
            {
                RecordingDevicesLoading = false;
                OnPropertyChanged(nameof(RecordingInputEnabled));
                OnPropertyChanged(nameof(RecordingUnavailable));
            }

            TestRecordingCommand.NotifyCanExecuteChanged();
        }
    }

    private void ApplySavedRecordingDevicePlaceholder(string? deviceId, string? deviceDisplayName)
    {
        RecordingDeviceOptions.Clear();
        if (string.IsNullOrWhiteSpace(deviceId) && string.IsNullOrWhiteSpace(deviceDisplayName))
        {
            SelectedRecordingDevice = null;
            return;
        }

        var id = string.IsNullOrWhiteSpace(deviceId) ? deviceDisplayName! : deviceId;
        var name = string.IsNullOrWhiteSpace(deviceDisplayName) ? deviceId! : deviceDisplayName;
        var placeholder = new RecordingDeviceOption(id, name);
        RecordingDeviceOptions.Add(placeholder);
        SelectedRecordingDevice = placeholder;
    }

    private RecordingDeviceOption? FindRecordingDeviceOption(string? deviceId, string? deviceDisplayName)
    {
        if (!string.IsNullOrWhiteSpace(deviceId))
        {
            var byId = RecordingDeviceOptions.FirstOrDefault(d =>
                string.Equals(d.Id, deviceId, StringComparison.OrdinalIgnoreCase));
            if (byId is not null)
                return byId;
        }

        if (!string.IsNullOrWhiteSpace(deviceDisplayName))
        {
            return RecordingDeviceOptions.FirstOrDefault(d =>
                string.Equals(d.DisplayName, deviceDisplayName, StringComparison.OrdinalIgnoreCase));
        }

        return null;
    }

    [RelayCommand]
    private void RefreshComPorts()
    {
        // Snapshot first: clearing the shared ItemsSource can null every ComboBox's
        // TwoWay Selected*ComPort binding, which would wipe radio/rotator/GPS together.
        var rotatorPort = SelectedComPort;
        var rotatorElevationPort = SelectedElevationComPort;
        var rigPort = SelectedRigComPort;
        var downlinkPort = SelectedDownlinkComPort;
        var uplinkPort = SelectedUplinkComPort;
        var gpsPort = SelectedGpsComPort;
        var rigOneWay = RigFt847.ConfirmedPort;
        var downOneWay = DownlinkFt847.ConfirmedPort;
        var upOneWay = UplinkFt847.ConfirmedPort;

        AvailableComPorts.Clear();
        foreach (var port in SerialPortDiscovery.GetAvailablePorts(forceRefresh: true))
            AvailableComPorts.Add(port);

        EnsureSavedPortListed(rotatorPort);
        EnsureSavedPortListed(rotatorElevationPort);
        EnsureSavedPortListed(rigPort);
        EnsureSavedPortListed(downlinkPort);
        EnsureSavedPortListed(uplinkPort);
        EnsureSavedPortListed(gpsPort);

        SelectedComPort = rotatorPort;
        SelectedElevationComPort = rotatorElevationPort;
        SelectedRigComPort = rigPort;
        SelectedDownlinkComPort = downlinkPort;
        SelectedUplinkComPort = uplinkPort;
        SelectedGpsComPort = gpsPort;
        RigFt847.Select(SelectedRigTypeChoice?.Value, rigPort, rigOneWay != null);
        DownlinkFt847.Select(SelectedDownlinkRigTypeChoice?.Value, downlinkPort, downOneWay != null);
        UplinkFt847.Select(SelectedUplinkRigTypeChoice?.Value, uplinkPort, upOneWay != null);
    }

    private void EnsureSavedPortListed(string? port)
    {
        if (string.IsNullOrWhiteSpace(port))
            return;

        if (AvailableComPorts.Any(existing =>
                string.Equals(existing, port, StringComparison.OrdinalIgnoreCase)))
            return;

        AvailableComPorts.Add(port.Trim());
    }

    public async Task<bool> SaveAsync()
    {
        LanguageChangedOnLastSave = false;

        var rigDraft = BuildRigSettingsForConflictCheck();
        if (DualRadioConfigHelper.IsIncomplete(rigDraft))
        {
            throw new InvalidOperationException(
                DualRadioConfigLocalizer.Localize(DualRadioConfigHelper.IncompleteCode(rigDraft), _l));
        }

        if (RigEnabled)
        {
            var transverterError = DualRadioEnabled
                ? DownlinkTransverters.FindSaveError() ?? UplinkTransverters.FindSaveError()
                : RigReceiveTransverters.FindSaveError() ?? RigTransmitTransverters.FindSaveError();
            if (transverterError is not null)
                throw new InvalidOperationException(transverterError);
        }

        var newLanguage = LocalizationCulture.NormalizeLanguageCode(
            SelectedLanguage?.Code ?? LocalizationCulture.DefaultLanguage);
        var languageChanged = !string.Equals(newLanguage, _uiLanguageAtOpen, StringComparison.OrdinalIgnoreCase);

        _settings.Current.GroundStation = new GroundStation
        {
            DisplayName = DisplayName,
            Callsign = MaidenheadLocator.NormalizeCallsign(Callsign),
            LatitudeDeg = LatitudeDeg,
            LongitudeDeg = LongitudeDeg,
            AltitudeMetersAsl = AltitudeMeters,
            GridSquare = NormalizeGridSquare(GridSquare),
            HorizonMask = BuildHorizonMaskFromEditor()
        };
        _settings.Current.MinimumElevationDeg = MinimumElevationDeg;
        _settings.Current.PassPredictionHours = PassPredictionHours;
        _settings.Current.UpcomingPassesMinDurationMinutes = UpcomingPassesMinDurationMinutes;
        _settings.Current.ElementAgeWarningDays = ElementAgeWarning.ClampDays(ElementAgeWarningDays);
        _settings.Current.Eme.ShowMoonInPasses = ShowMoonInPasses;
        _settings.Current.Eme.ShowMoonOnMap = ShowMoonOnMap;
        _settings.Current.Eme.ElevationLimitDeg = MoonElevationLimitDeg;
        _settings.Current.Eme.MaximumElevationDeg = MoonMaximumElevationDeg;
        _settings.Current.Eme.UseHorizonMask = MoonUseHorizonMask;
        _settings.Current.Eme.UseManualSolarFlux = UseManualSolarFlux;
        _settings.Current.Eme.ManualSolarFluxSfu = ManualSolarFluxSfu;
        _settings.Current.Eme.Normalise();
        _settings.Current.Theme = ThemePreference;
        _settings.Current.UiScalePercent = UiScale.ClampPercent(UiScalePercent);
        _settings.Current.UiLanguage = newLanguage;
        _settings.Current.ShowFootprintMotionArrows = ShowFootprintMotionArrows;
        _settings.Current.FootprintFillOpacityPercent = FootprintAppearance.ClampOpacityPercent(FootprintFillOpacityPercent);
        _settings.Current.FootprintRingOpacityPercent = FootprintAppearance.ClampOpacityPercent(FootprintRingOpacityPercent);
        _settings.Current.FootprintUseCustomOutlineColour = FootprintUseCustomOutlineColour;
        _settings.Current.FootprintOutlineColour = FootprintAppearance.NormalizeOutlineColour(
            $"#{FootprintOutlineColour.R:X2}{FootprintOutlineColour.G:X2}{FootprintOutlineColour.B:X2}");
        _settings.Current.ShowGreylineOverlay = ShowGreylineOverlay;
        _settings.Current.ShowMultiTrackOverlay = ShowMultiTrackOverlay;
        _settings.Current.MapCentreMode = MapCentreMode;
        _settings.Current.MapCentreLongitudeDeg = MapCentreLongitudeDeg;
        _settings.Current.MapBasemapStyle = MapBasemapAssets.Normalise(MapBasemapStyle);
        _settings.Current.Use24HourClock = Use24HourClock;
        _settings.Current.DisplayTimesInUtc = DisplayTimesInUtc;
        _settings.Current.TleSource = new TleSourceSettings
        {
            Mode = TleSourceOption?.Mode ?? TleSourceMode.OscarWatch,
            CustomUrl = TleCustomUrl.Trim(),
            LocalFilePath = TleLocalFilePath.Trim()
        };
        if (TleAutoUpdateOption is not null)
            _settings.Current.TleAutoUpdate = TleAutoUpdateOption.Mode;
        _settings.Current.TransponderDatabaseCheckOnStartup = TransponderDatabaseCheckOnStartup;
        _settings.Current.AppUpdateCheckEnabled = AppUpdateCheckEnabled;
        _settings.Current.VoiceAnnouncements = new VoiceAnnouncementSettings
        {
            Enabled = VoiceAnnouncementsEnabled,
            AnnounceElevationDeg = AnnounceElevationDeg,
            VoiceName = SelectedSpeechVoice?.Id ?? ""
        };
        _settings.Current.PassSchedule = new PassScheduleSettings
        {
            LeadMinutesBeforeAos = PassScheduleSettings.ClampLeadMinutes(PassScheduleLeadMinutes),
            SoundEnabled = PassScheduleSoundEnabled,
            AlertEnabled = PassScheduleAlertEnabled
        };
        var stopElevation = Math.Min(RecordingStopElevationDeg, RecordingStartElevationDeg);
        var existingRecording = _settings.Current.PassRecording ?? new PassRecordingSettings();
        _settings.Current.PassRecording = new PassRecordingSettings
        {
            Enabled = PassRecordingEnabled,
            DeviceId = SelectedRecordingDevice?.Id ?? "",
            DeviceDisplayName = SelectedRecordingDevice?.DisplayName ?? "",
            Format = SelectedRecordingFormat?.Value ?? RecordingFormatPreset.Mono44100,
            Container = SelectedRecordingContainer?.Value ?? RecordingContainerFormat.Wav,
            StartElevationDeg = RecordingStartElevationDeg,
            StopElevationDeg = stopElevation,
            OutputFolder = RecordingOutputFolder.Trim(),
            PlaybackDeviceId = existingRecording.PlaybackDeviceId,
            PlaybackDeviceDisplayName = existingRecording.PlaybackDeviceDisplayName
        };
        _settings.Current.Rotator = new RotatorSettings
        {
            Enabled = RotatorEnabled,
            Type = SelectedRotatorTypeChoice?.Value ?? RotatorType.YaesuGs232,
            ProsistelProtocol = SelectedProsistelProtocolChoice?.Value ?? ProsistelProtocol.ComboAzEl,
            TransportKind = SelectedRotatorTypeChoice?.Value is
                RotatorType.UrcTcp or RotatorType.SpidMd01 or RotatorType.RotCtlTcp or RotatorType.GreenHeronRt21
                ? RotatorTransportKind.Serial
                : SelectedRotatorTransportChoice?.Value ?? RotatorTransportKind.Serial,
            Port = SelectedComPort ?? "",
            ElevationPort = SelectedElevationComPort ?? "",
            BaudRate = RotatorBaudRate,
            NetworkHost = string.IsNullOrWhiteSpace(RotatorNetworkHost)
                ? RotatorSettings.DefaultNetworkHost
                : RotatorNetworkHost.Trim(),
            NetworkPort = ResolveRotatorNetworkPortForSave(
                SelectedRotatorTypeChoice?.Value ?? RotatorType.YaesuGs232,
                RotatorNetworkPort),
            AzimuthRange = SelectedAzimuthRangeChoice?.Value ?? RotatorAzimuthRange.Deg450,
            AzimuthEndStopDeg = RotatorAzimuthEndStopDeg,
            ReverseAtAzimuthEndStop = RotatorReverseAtAzimuthEndStop,
            ElevationRange = SelectedElevationRangeChoice?.Value ?? RotatorElevationRange.Deg180,
            TrackStartElevationDeg = Math.Clamp(RotatorTrackStartElevationDeg, -90, 90),
            ParkAzimuthDeg = ToSupportedParkAzimuth(RotatorParkAzimuthDeg),
            ParkElevationDeg = RotatorSettings.ClampParkElevationDeg(
                SelectedRotatorTypeChoice?.Value ?? RotatorType.YaesuGs232,
                SelectedElevationRangeChoice?.Value ?? RotatorElevationRange.Deg180,
                RotatorParkElevationDeg),
            ParkAfterPass = RotatorParkAfterPass,
            AzimuthOffsetDeg = RotatorAzimuthOffsetDeg,
            ElevationOffsetDeg = RotatorElevationOffsetDeg,
            SmartAzimuth450 = RotatorSmartAzimuth450,
            AzimuthOnly = RotatorAzimuthOnly,
            CommandGapMs = Math.Clamp(RotatorCommandGapMs, 0, 1000),
            KeyholeAvoidanceEnabled = RotatorKeyholeAvoidanceEnabled
                && SelectedElevationRangeChoice?.Value == RotatorElevationRange.Deg180
                && !IsRotatorAzimuthOnlyActive,
            SlewRateDegPerSec = RotatorSlewRateDegPerSec,
            KeyholeThresholdDeg = RotatorKeyholeThresholdDeg,
            MovementThresholdDeg = RotatorMovementThresholdDeg
        };
        _settings.Current.Rig = new RigSettings
        {
            Enabled = RigEnabled,
            DualRadioEnabled = DualRadioEnabled,
            DownlinkTransverters = RigReceiveTransverters.ToSettings(),
            UplinkTransverters = RigTransmitTransverters.ToSettings(),
            Downlink = new RigEndpointSettings
            {
                Type = SelectedDownlinkRigTypeChoice?.Value ?? RigType.YaesuFt817,
                Port = SelectedDownlinkComPort ?? "",
                Transverters = DownlinkTransverters.ToSettings(),
                Ft847OneWayPort = DownlinkFt847.ConfirmedPort,
                BaudRate = DownlinkBaudRate,
                Region = SelectedDownlinkRegionChoice?.Value ?? RigRegion.EU,
                CatDelayMs = DownlinkCatDelayMs,
                CivAddress = DownlinkCivAddress.Trim(),
                NetworkHost = DownlinkNetworkHost.Trim(),
                NetworkPort = DownlinkNetworkPort
            },
            Uplink = new RigEndpointSettings
            {
                Type = SelectedUplinkRigTypeChoice?.Value ?? RigType.YaesuFt818,
                Port = SelectedUplinkComPort ?? "",
                Transverters = UplinkTransverters.ToSettings(),
                Ft847OneWayPort = UplinkFt847.ConfirmedPort,
                BaudRate = UplinkBaudRate,
                Region = SelectedUplinkRegionChoice?.Value ?? RigRegion.EU,
                CatDelayMs = UplinkCatDelayMs,
                CivAddress = UplinkCivAddress.Trim()
            },
            Type = SelectedRigTypeChoice?.Value ?? RigType.None,
            Ic910PowerClass = SelectedIc910PowerClassChoice?.Value ?? Ic910PowerClass.H,
            Ic9700PowerClass = SelectedIc9700PowerClassChoice?.Value ?? Ic9700PowerClass.Export,
            Port = SelectedRigComPort ?? "",
            Ft847OneWayPort = RigFt847.ConfirmedPort,
            BaudRate = RigBaudRate,
            CivAddress = RigCivAddress.Trim(),
            NetworkHost = RigNetworkHost.Trim(),
            NetworkPort = RigNetworkPort is > 0 and <= 65535
                ? RigNetworkPort
                : RigSettings.FlexSmartSdrDefaultPort,
            FlexRadioSerial = RigFlexRadioSerial.Trim(),
            FlexVhfRxAnt = SelectedFlexVhfRxAnt?.Token ?? "",
            FlexUhfRxAnt = SelectedFlexUhfRxAnt?.Token ?? "",
            FlexVhfTxAnt = SelectedFlexVhfTxAnt?.Token ?? "",
            FlexUhfTxAnt = SelectedFlexUhfTxAnt?.Token ?? "",
            Region = SelectedRigRegionChoice?.Value ?? RigRegion.EU,
            DopplerThresholdFmHz = RigDopplerThresholdFmHz,
            DopplerThresholdLinearHz = RigDopplerThresholdLinearHz,
            InteractiveDialSettleMs = InteractiveDialResumePolicy.ResolveSettleMs(RigInteractiveDialSettleMs),
            InteractiveUplinkResumeMs = InteractiveDialResumePolicy.ResolveUplinkResumeMs(RigInteractiveUplinkResumeMs),
            DopplerAdaptiveThresholdEnabled = RigDopplerAdaptiveThresholdEnabled,
            DopplerPassLogEnabled = RigDopplerPassLogEnabled,
            PassbandOnScreenTuneEnabled = RigPassbandOnScreenTuneEnabled,
            FrequencyPanelPttEnabled = RigFrequencyPanelPttEnabled,
            FrequencyPanelPttTimeoutSeconds = FrequencyPanelPttTimeout.ResolveSeconds(RigFrequencyPanelPttTimeoutSeconds),
            CatDelayMs = RigCatDelayMs,
            KenwoodHardwareRtsEnabled = RigKenwoodHardwareRtsEnabled,
            KenwoodTraceEnabled = RigKenwoodTraceEnabled,
            DopplerCatLeadEnabled = RigDopplerCatLeadEnabled,
            DopplerCatLeadMs = RigDopplerCatLeadMs,
            DopplerCatLeadGainPercent = RigDopplerCatLeadGainPercent,
            CatUpdatesPaused = _settings.Current.Rig.CatUpdatesPaused,
            CwKeepSidebandDownlink = RigCwKeepSidebandDownlink,
            ExitSatelliteModeOnClose = RigExitSatelliteModeOnClose
        };
        DownlinkKenwood.ApplyTo(_settings.Current.Rig.Downlink);
        UplinkKenwood.ApplyTo(_settings.Current.Rig.Uplink);
        DownlinkIcomLan.ApplyTo(_settings.Current.Rig.Downlink);
        UplinkIcomLan.ApplyTo(_settings.Current.Rig.Uplink);
        RigIcomLan.ApplyTo(_settings.Current.Rig);
        _settings.Current.Cloudlog = new CloudlogSettings
        {
            Enabled = CloudlogEnabled,
            BaseUrl = CloudlogUrlHelper.NormalizeBaseUrl(CloudlogBaseUrl),
            ApiKey = CloudlogApiKey.Trim(),
            RadioName = string.IsNullOrWhiteSpace(CloudlogRadioName) ? "OscarWatch" : CloudlogRadioName.Trim(),
            MinUpdateIntervalMs = CloudlogRadioPublishPolicy.NormalizeKeepaliveIntervalMs(CloudlogMinUpdateIntervalMs),
            LogbookPublicSlug = SelectedCloudlogLogbook?.PublicSlug?.Trim() ?? "",
            CheckRoveGrids = CloudlogCheckRoveGrids
        };
        _settings.Current.Qrz = new QrzSettings
        {
            Enabled = QrzEnabled,
            Username = QrzUsername.Trim(),
            Password = QrzPassword
        };
        _settings.Current.HamQth = new HamQthSettings
        {
            Enabled = HamQthEnabled,
            Username = HamQthUsername.Trim(),
            Password = HamQthPassword
        };
        _settings.Current.HamsAt = new HamsAtSettings
        {
            Enabled = HamsAtEnabled,
            ApiKey = HamsAtApiKey.Trim(),
            RefreshIntervalMinutes = Math.Clamp(HamsAtRefreshIntervalMinutes, 1, 120)
        };
        _settings.Current.SatelliteStatus = new SatelliteStatusSettings
        {
            Enabled = SatelliteStatusEnabled,
            BaseUrl = string.IsNullOrWhiteSpace(SatelliteStatusBaseUrl)
                ? "https://oscarwatch.org"
                : SatelliteStatusBaseUrl.Trim().TrimEnd('/'),
            ApiToken = SatelliteStatusApiToken.Trim(),
            AutoReportOnQso = SatelliteStatusAutoReportOnQso
        };
        _settings.Current.Gps = new GpsSettings
        {
            Enabled = GpsEnabled,
            ConnectionKind = SelectedGpsConnectionChoice?.Value ?? GpsConnectionKind.Serial,
            Port = SelectedGpsComPort ?? "",
            BaudRate = GpsBaudRate,
            GpsdHost = GpsdHost.Trim(),
            GpsdPort = Math.Clamp(GpsdPort, 1, 65535),
            AutoUpdateStation = GpsAutoUpdateStation,
            UseGpsAltitude = GpsUseAltitude,
            UseGpsTimeForTracking = GpsUseTimeForTracking,
            UseGpsTimeForFt4 = GpsUseTimeForFt4,
            MinSatellites = Math.Clamp(GpsMinSatellites, 1, 20)
        };
        _gps.Update(_settings.Current.Gps);
        _settings.Current.SatelliteLink = new SatelliteLinkSettings
        {
            Enabled = SatelliteLinkEnabled,
            Port = SatelliteLinkSettings.NormalizePort(SatelliteLinkPort),
            AllowLanClients = SatelliteLinkAllowLanClients,
            OnlyWhenInRange = SatelliteLinkOnlyWhenInRange,
            UpdateIntervalMs = SatelliteLinkSettings.NormalizeUpdateIntervalMs(SatelliteLinkUpdateIntervalMs)
        };
        if (RemoteLinkEnabled && string.IsNullOrWhiteSpace(RemoteLinkToken))
            RemoteLinkToken = RemoteLinkSettings.CreateToken();
        _settings.Current.RemoteLink = new RemoteLinkSettings
        {
            Enabled = RemoteLinkEnabled,
            Port = RemoteLinkSettings.NormalizePort(RemoteLinkPort),
            AllowLanClients = RemoteLinkAllowLanClients,
            Token = RemoteLinkSettings.NormalizeToken(RemoteLinkToken)
        };
        SaveRemoteVoiceToCurrent();
        _cloudlog.ResetThrottle();
        _settings.SyncActiveStationFromGroundStation();
        AppThemeManager.Apply(ThemePreference);
        UiScaleManager.Apply(_settings.Current.UiScalePercent);
        await _settings.SaveAsync().ConfigureAwait(true);
        if (languageChanged)
            _uiLanguageAtOpen = newLanguage;

        LanguageChangedOnLastSave = languageChanged;
        return languageChanged;
    }

    public bool LanguageChangedOnLastSave { get; private set; }
    public bool LanguageChangedOnProfileSwitch { get; private set; }
    public bool ProfileSwitchedOnLastClose { get; private set; }

    public bool ShowProfileBar => _profiles is not null;

    public ObservableCollection<SettingsProfileChoice> ProfileChoices { get; } = [];

    [ObservableProperty]
    private SettingsProfileChoice? _selectedProfile;

    public void RefreshProfileChoices()
    {
        if (_profiles is null)
            return;

        _suppressProfileSelection = true;
        try
        {
            ProfileChoices.Clear();
            foreach (var entry in _profiles.Profiles)
                ProfileChoices.Add(new SettingsProfileChoice(entry.Id, entry.Name));
            SelectedProfile = ProfileChoices.FirstOrDefault(p => p.Id == _profiles.ActiveProfileId)
                ?? ProfileChoices.FirstOrDefault();
        }
        finally
        {
            _suppressProfileSelection = false;
        }
    }

    public async Task<bool> TrySwitchSelectedProfileAsync(Window owner)
    {
        if (_profiles is null || SelectedProfile is null || _suppressProfileSelection)
            return false;
        if (SelectedProfile.Id == _profiles.ActiveProfileId)
            return false;

        var recordingActive = _recording.IsRecording && !AudioRecordingSessions.IsManualTest(_recording);
        var catConnected = _rigController?.GetStatus().IsConnected == true;
        if (!await Views.SettingsProfileUi.ConfirmSwitchAsync(
                owner,
                _profiles,
                _l,
                SelectedProfile.Id,
                recordingActive,
                catConnected,
                discardUnsavedSettings: true).ConfigureAwait(true))
        {
            RefreshProfileChoices();
            return false;
        }

        var previousLanguage = LocalizationCulture.NormalizeLanguageCode(_settings.Current.UiLanguage);
        try
        {
            await _profiles.SwitchAsync(SelectedProfile.Id).ConfigureAwait(true);
            AppLaunch.ClaimActiveProfile(_profiles.ActiveProfileId);
        }
        catch (SettingsProfileException ex)
        {
            await Views.SimpleConfirmDialog.ShowAsync(
                owner,
                _l.Get("Profiles.Confirm.TitleGeneric"),
                Views.SettingsProfileUi.LocalizeError(ex, _l));
            RefreshProfileChoices();
            return false;
        }

        ProfileSwitchedOnLastClose = true;
        LanguageChangedOnProfileSwitch = !string.Equals(
            previousLanguage,
            LocalizationCulture.NormalizeLanguageCode(_settings.Current.UiLanguage),
            StringComparison.OrdinalIgnoreCase);
        return true;
    }

    public async Task CreateProfileAsync(Window owner, bool clonePreferred)
    {
        if (_profiles is null)
            return;

        var created = await new Views.NewSettingsProfileWindow(
                _profiles,
                _l,
                _profiles.ActiveProfileId,
                clonePreferred)
            .ShowDialog<Views.NewSettingsProfileResult?>(owner);
        if (created is null)
            return;

        RefreshProfileChoices();
        if (!created.SwitchAfterCreate)
            return;

        SelectedProfile = ProfileChoices.FirstOrDefault(p => p.Id == created.ProfileId);
        if (await TrySwitchSelectedProfileAsync(owner).ConfigureAwait(true))
            CloseSettingsOwner(owner);
    }

    public async Task RenameActiveProfileAsync(Window owner)
    {
        if (_profiles is null)
            return;

        var renamed = await new Views.RenameSettingsProfileWindow(
                _profiles,
                _l,
                _profiles.ActiveProfileId,
                _profiles.ActiveProfileName)
            .ShowDialog<bool>(owner);
        if (renamed)
            RefreshProfileChoices();
    }

    public async Task DeleteActiveProfileAsync(Window owner)
    {
        if (_profiles is null)
            return;

        if (_profiles.Profiles.Count <= 1)
        {
            await Views.SimpleConfirmDialog.ShowAsync(
                owner,
                _l.Get("Profiles.Delete.Title"),
                _l.Get("Profiles.Error.LastProfile"));
            return;
        }

        var currentId = _profiles.ActiveProfileId;
        var fallback = _profiles.Profiles.First(p => p.Id != currentId);
        if (!await Views.SimpleConfirmDialog.ShowAsync(
                owner,
                _l.Get("Profiles.Delete.Title"),
                _l.Get("Profiles.Delete.ActiveMessage", _profiles.ActiveProfileName, fallback.Name)))
            return;

        SelectedProfile = ProfileChoices.FirstOrDefault(p => p.Id == fallback.Id);
        if (!await TrySwitchSelectedProfileAsync(owner).ConfigureAwait(true))
            return;

        _profiles.Delete(currentId);
        CloseSettingsOwner(owner);
    }

    public async Task ManageProfilesAsync(Window owner)
    {
        if (_profiles is null)
            return;

        var managed = await new Views.ManageSettingsProfilesWindow(_profiles, _l)
            .ShowDialog<Views.ManageSettingsProfilesResult?>(owner);
        RefreshProfileChoices();
        if (string.IsNullOrWhiteSpace(managed?.SwitchToProfileId)
            || managed.SwitchToProfileId == _profiles.ActiveProfileId)
            return;

        var deleteAfter = managed.DeleteAfterSwitchId;
        SelectedProfile = ProfileChoices.FirstOrDefault(p => p.Id == managed.SwitchToProfileId);
        if (await TrySwitchSelectedProfileAsync(owner).ConfigureAwait(true))
        {
            if (!string.IsNullOrWhiteSpace(deleteAfter) && deleteAfter != _profiles.ActiveProfileId)
                _profiles.Delete(deleteAfter);
            CloseSettingsOwner(owner);
        }
    }

    private static void CloseSettingsOwner(Window owner)
    {
        if (owner is Views.SettingsWindow settings)
            settings.CloseWithResult(true);
        else
            owner.Close();
    }

    [RelayCommand(CanExecute = nameof(CanTestVoiceAnnouncement))]
    private async Task TestVoiceAnnouncementAsync()
    {
        var voiceName = SelectedSpeechVoice?.Id;
        await _speech.SpeakAsync(
            VoicePreviewText,
            string.IsNullOrWhiteSpace(voiceName) ? null : voiceName).ConfigureAwait(true);
    }

    private bool CanTestVoiceAnnouncement() => SpeechAvailable;

    [RelayCommand]
    private void TestPassScheduleSound() => _alertSound.PlayAlert();

    partial void OnUseManualSolarFluxChanged(bool value)
    {
        if (!_isSynchronizing)
            RefreshSolarFluxStatus();
    }

    partial void OnManualSolarFluxSfuChanged(double value)
    {
        if (!_isSynchronizing)
            RefreshSolarFluxStatus();
    }

    private bool CanRefreshSolarFlux() => !IsRefreshingSolarFlux && _solarFluxService is not null;

    [RelayCommand(CanExecute = nameof(CanRefreshSolarFlux))]
    private async Task RefreshSolarFluxAsync()
    {
        if (_solarFluxService is null)
            return;

        IsRefreshingSolarFlux = true;
        try
        {
            await _solarFluxService.RefreshAsync().ConfigureAwait(true);
            RefreshSolarFluxStatus();
        }
        finally
        {
            IsRefreshingSolarFlux = false;
        }
    }

    [RelayCommand]
    private void OpenMoonSettingsHelp() => OscarWatch.Help.HelpLauncher.TryOpenHelp("eme#limits");

    private void RefreshSolarFluxStatus()
    {
        var current = _settings.Current.Eme;
        var preview = new EmeSettings
        {
            CachedSolarFluxSfu = current.CachedSolarFluxSfu,
            CachedSolarFluxObservedUtc = current.CachedSolarFluxObservedUtc,
            CachedSolarFluxFetchedUtc = current.CachedSolarFluxFetchedUtc,
            UseManualSolarFlux = UseManualSolarFlux,
            ManualSolarFluxSfu = ManualSolarFluxSfu
        };
        preview.Normalise();
        SolarFluxStatusText = EmeTextBuilder.FormatSolarFlux(
            _l,
            preview.EffectiveSolarFlux(),
            utc => utc.ToUniversalTime().ToString("yyyy-MM-dd HH:mm 'UTC'", System.Globalization.CultureInfo.InvariantCulture));
    }

    private void LoadFromDraft()
    {
        _isSynchronizing = true;
        try
        {
            DisplayName = _draft.DisplayName;
            Callsign = MaidenheadLocator.NormalizeCallsign(_draft.Callsign);
            LatitudeDeg = _draft.LatitudeDeg;
            LongitudeDeg = _draft.LongitudeDeg;
            AltitudeMeters = _draft.AltitudeMetersAsl;
            GridSquare = NormalizeGridSquare(_draft.GridSquare);
            HorizonMaskPoints.Clear();
            foreach (var p in (_draft.HorizonMask ?? new HorizonMask()).Points)
                HorizonMaskPoints.Add(new HorizonMaskPoint(p.AzimuthDeg, p.ElevationDeg));
            MinimumElevationDeg = _settings.Current.MinimumElevationDeg;
            PassPredictionHours = _settings.Current.PassPredictionHours;
            UpcomingPassesMinDurationMinutes = _settings.Current.UpcomingPassesMinDurationMinutes;
            ElementAgeWarningDays = ElementAgeWarning.ClampDays(_settings.Current.ElementAgeWarningDays);
            ShowMoonInPasses = _settings.Current.Eme.ShowMoonInPasses;
            ShowMoonOnMap = _settings.Current.Eme.ShowMoonOnMap;
            MoonElevationLimitDeg = _settings.Current.Eme.ElevationLimitDeg;
            MoonMaximumElevationDeg = _settings.Current.Eme.MaximumElevationDeg;
            MoonUseHorizonMask = _settings.Current.Eme.UseHorizonMask;
            UseManualSolarFlux = _settings.Current.Eme.UseManualSolarFlux;
            ManualSolarFluxSfu = _settings.Current.Eme.ManualSolarFluxSfu;
            RefreshSolarFluxStatus();
            ThemePreference = _settings.Current.Theme;
            SelectedThemeOption = ThemeOptions.FirstOrDefault(o => o.Value == ThemePreference)
                ?? ThemeOptions[0];
            UiScalePercent = UiScale.ClampPercent(_settings.Current.UiScalePercent);
            SelectedUiScaleOption = UiScaleOptions.FirstOrDefault(o => o.Percent == UiScalePercent)
                ?? UiScaleOptions.First(o => o.Percent == UiScale.DefaultPercent);
            ShowFootprintMotionArrows = _settings.Current.ShowFootprintMotionArrows;
            FootprintFillOpacityPercent = FootprintAppearance.ClampOpacityPercent(
                _settings.Current.FootprintFillOpacityPercent);
            FootprintRingOpacityPercent = FootprintAppearance.ClampOpacityPercent(
                _settings.Current.FootprintRingOpacityPercent);
            FootprintUseCustomOutlineColour = _settings.Current.FootprintUseCustomOutlineColour;
            FootprintOutlineColour = ParseFootprintOutlineColour(_settings.Current.FootprintOutlineColour);
            ShowGreylineOverlay = _settings.Current.ShowGreylineOverlay;
            ShowMultiTrackOverlay = _settings.Current.ShowMultiTrackOverlay;
            MapCentreMode = _settings.Current.MapCentreMode;
            MapCentreLongitudeDeg = _settings.Current.MapCentreLongitudeDeg;
            SelectedMapCentreModeOption = MapCentreModeOptions.FirstOrDefault(o => o.Value == MapCentreMode)
                ?? MapCentreModeOptions[0];
            MapBasemapStyle = MapBasemapAssets.Normalise(_settings.Current.MapBasemapStyle);
            SelectedMapBasemapStyleOption = MapBasemapStyleOptions.FirstOrDefault(o => o.Value == MapBasemapStyle)
                ?? MapBasemapStyleOptions[0];
            Use24HourClock = _settings.Current.Use24HourClock;
            DisplayTimesInUtc = _settings.Current.DisplayTimesInUtc;
            var langCode = LocalizationCulture.NormalizeLanguageCode(_settings.Current.UiLanguage);
            _uiLanguageAtOpen = langCode;
            SelectedLanguage = LanguageOptions.FirstOrDefault(o =>
                string.Equals(o.Code, langCode, StringComparison.OrdinalIgnoreCase))
                ?? LanguageOptions[0];
            var tleSource = _settings.Current.TleSource ?? new TleSourceSettings();
            TleSourceOption = TleSourceOptions.FirstOrDefault(o => o.Mode == tleSource.Mode)
                ?? TleSourceOptions[0];
            TleCustomUrl = tleSource.CustomUrl;
            TleLocalFilePath = tleSource.LocalFilePath;
            TleAutoUpdateOption = TleAutoUpdateOptions.FirstOrDefault(o => o.Mode == _settings.Current.TleAutoUpdate)
                ?? TleAutoUpdateOptions[1];
            TransponderDatabaseCheckOnStartup = _settings.Current.TransponderDatabaseCheckOnStartup;
            AppUpdateCheckEnabled = _settings.Current.AppUpdateCheckEnabled;

            var voice = _settings.Current.VoiceAnnouncements ?? new VoiceAnnouncementSettings();
            VoiceAnnouncementsEnabled = voice.Enabled;
            AnnounceElevationDeg = voice.AnnounceElevationDeg;
            SelectedSpeechVoice = SpeechVoiceOptions.FirstOrDefault(v => v.Id == voice.VoiceName)
                ?? SpeechVoiceOptions.FirstOrDefault();

            var passSchedule = _settings.Current.PassSchedule ?? new PassScheduleSettings();
            PassScheduleLeadMinutes = PassScheduleSettings.ClampLeadMinutes(passSchedule.LeadMinutesBeforeAos);
            PassScheduleSoundEnabled = passSchedule.SoundEnabled;
            PassScheduleAlertEnabled = passSchedule.AlertEnabled;

            var recording = _settings.Current.PassRecording ?? new PassRecordingSettings();
            PassRecordingEnabled = recording.Enabled;
            RecordingStartElevationDeg = recording.StartElevationDeg;
            RecordingStopElevationDeg = recording.StopElevationDeg;
            RecordingOutputFolder = recording.OutputFolder;
            SelectedRecordingFormat = RecordingFormatOptions.FirstOrDefault(o => o.Value == recording.Format)
                ?? RecordingFormatOptions[0];
            SelectedRecordingContainer = RecordingContainerOptions.FirstOrDefault(o => o.Value == recording.Container)
                ?? RecordingContainerOptions[0];
            ApplySavedRecordingDevicePlaceholder(recording.DeviceId, recording.DeviceDisplayName);
            RecordingTestStatus = "";
            RecordingFfmpegStatus = "";
            RefreshRecordingFolderUsage();

            var rotator = _settings.Current.Rotator ?? new RotatorSettings();
            RotatorEnabled = rotator.Enabled;
            SelectedRotatorTypeChoice = RotatorTypeChoices.FirstOrDefault(o => o.Value == rotator.Type)
                ?? RotatorTypeChoices[0];
            SelectedProsistelProtocolChoice = ProsistelProtocolChoices.FirstOrDefault(o => o.Value == rotator.ProsistelProtocol)
                ?? ProsistelProtocolChoices[0];
            SelectedRotatorTransportChoice = RotatorTransportChoices.FirstOrDefault(o => o.Value == rotator.TransportKind)
                ?? RotatorTransportChoices[0];
            SelectedComPort = string.IsNullOrWhiteSpace(rotator.Port) ? null : rotator.Port;
            SelectedElevationComPort = string.IsNullOrWhiteSpace(rotator.ElevationPort)
                ? null
                : rotator.ElevationPort;
            RotatorBaudRate = rotator.BaudRate;
            RotatorNetworkHost = string.IsNullOrWhiteSpace(rotator.NetworkHost)
                ? RotatorSettings.DefaultNetworkHost
                : rotator.NetworkHost.Trim();
            RotatorNetworkPort = ResolveRotatorNetworkPortForSave(rotator.Type, rotator.NetworkPort);
            ClearRotatorNetworkTestStatus();
            SelectedAzimuthRangeChoice = AzimuthRangeChoices.FirstOrDefault(o => o.Value == rotator.AzimuthRange)
                ?? AzimuthRangeChoices[1];
            RotatorAzimuthEndStopDeg = rotator.AzimuthEndStopDeg;
            RotatorReverseAtAzimuthEndStop = rotator.ReverseAtAzimuthEndStop;
            SelectedElevationRangeChoice = ElevationRangeChoices.FirstOrDefault(o => o.Value == rotator.ElevationRange)
                ?? ElevationRangeChoices[1];
            RotatorTrackStartElevationDeg = rotator.TrackStartElevationDeg;
            RotatorParkAzimuthDeg = ToSupportedParkAzimuth(rotator.ParkAzimuthDeg);
            RotatorParkElevationDeg = rotator.ParkElevationDeg;
            ClampRotatorParkElevationToLimits();
            RotatorParkAfterPass = rotator.ParkAfterPass;
            RotatorAzimuthOffsetDeg = rotator.AzimuthOffsetDeg;
            RotatorElevationOffsetDeg = rotator.ElevationOffsetDeg;
            RotatorSmartAzimuth450 = rotator.SmartAzimuth450;
            RotatorAzimuthOnly = rotator.AzimuthOnly;
            RotatorCommandGapMs = rotator.CommandGapMs;
            RotatorKeyholeAvoidanceEnabled = rotator.KeyholeAvoidanceEnabled;
            RotatorSlewRateDegPerSec = rotator.SlewRateDegPerSec;
            RotatorKeyholeThresholdDeg = rotator.KeyholeThresholdDeg;
            RotatorMovementThresholdDeg = rotator.MovementThresholdDeg;

            var rig = _settings.Current.Rig ?? new RigSettings();
            rig.MigrateFt817818ToDualOnly();
            RigEnabled = rig.Enabled;
            DualRadioEnabled = rig.DualRadioEnabled;
            SelectedRigTypeChoice = RigTypeChoices.FirstOrDefault(o => o.Value == rig.Type)
                ?? RigTypeChoices[0];
            SelectedIc910PowerClassChoice = Ic910PowerClassChoices.FirstOrDefault(o => o.Value == rig.Ic910PowerClass)
                ?? Ic910PowerClassChoices[0];
            SelectedIc9700PowerClassChoice = Ic9700PowerClassChoices.FirstOrDefault(o => o.Value == rig.Ic9700PowerClass)
                ?? Ic9700PowerClassChoices[0];
            SelectedRigComPort = string.IsNullOrWhiteSpace(rig.Port) ? null : rig.Port;
            RigBaudRate = rig.BaudRate;
            RigCivAddress = rig.CivAddress;
            var singleIcomLan = RigSettings.IsIcomLanSingleRadio(rig.Type);
            RigNetworkHost = singleIcomLan ? "" : rig.NetworkHost ?? "";
            RigNetworkPort = rig.NetworkPort > 0 && !singleIcomLan ? rig.NetworkPort : RigSettings.FlexSmartSdrDefaultPort;
            RigIcomLan.Load(rig);
            RigFlexRadioSerial = rig.FlexRadioSerial ?? "";
            RigFlexTestStatus = "";
            SelectedFlexVhfRxAnt = SelectFlexAntennaPortChoice(rig.FlexVhfRxAnt);
            SelectedFlexUhfRxAnt = SelectFlexAntennaPortChoice(rig.FlexUhfRxAnt);
            SelectedFlexVhfTxAnt = SelectFlexAntennaPortChoice(rig.FlexVhfTxAnt);
            SelectedFlexUhfTxAnt = SelectFlexAntennaPortChoice(rig.FlexUhfTxAnt);
            SelectedRigRegionChoice = RigRegionChoices.FirstOrDefault(o => o.Value == rig.Region)
                ?? RigRegionChoices[0];
            RefreshDiscoveredFlexRadiosFromService();
            if (!string.IsNullOrWhiteSpace(rig.FlexRadioSerial))
            {
                SelectedFlexDiscoveredRadio = DiscoveredFlexRadios
                    .FirstOrDefault(o => string.Equals(o.Radio.Serial, rig.FlexRadioSerial, StringComparison.OrdinalIgnoreCase));
            }
            var down = rig.Downlink ?? new RigEndpointSettings();
            var up = rig.Uplink ?? new RigEndpointSettings();
            SelectedDownlinkRigTypeChoice = RigDualDownlinkTypeChoices.FirstOrDefault(o => o.Value == down.Type)
                ?? RigDualDownlinkTypeChoices.First(o => o.Value == RigType.YaesuFt817);
            SelectedUplinkRigTypeChoice = RigDualUplinkTypeChoices.FirstOrDefault(o => o.Value == up.Type)
                ?? RigDualUplinkTypeChoices[1];
            SelectedDownlinkComPort = string.IsNullOrWhiteSpace(down.Port) ? null : down.Port;
            SelectedUplinkComPort = string.IsNullOrWhiteSpace(up.Port) ? null : up.Port;
            RigFt847.Select(rig.Type, SelectedRigComPort, rig.UsesFt847OneWayCat);
            DownlinkFt847.Select(down.Type, SelectedDownlinkComPort, down.UsesFt847OneWayCat);
            UplinkFt847.Select(up.Type, SelectedUplinkComPort, up.UsesFt847OneWayCat);
            RigReceiveTransverters.Load(rig.DownlinkTransverters);
            RigTransmitTransverters.Load(rig.UplinkTransverters);
            DownlinkTransverters.Load(down.Transverters);
            UplinkTransverters.Load(up.Transverters);
            DownlinkKenwood.Load(down);
            UplinkKenwood.Load(up);
            DownlinkIcomLan.Load(down);
            UplinkIcomLan.Load(up);
            var downOwnsNetworkFields = RigSettings.IsKenwoodLanCapable(down.Type)
                || RigSettings.IsIcomLanEndpoint(down.Type);
            DownlinkNetworkHost = downOwnsNetworkFields
                ? RigEndpointSettings.SdrRigCtlDefaultHost
                : string.IsNullOrWhiteSpace(down.NetworkHost)
                ? RigEndpointSettings.SdrRigCtlDefaultHost
                : down.NetworkHost;
            DownlinkNetworkPort = down.NetworkPort > 0 && !downOwnsNetworkFields
                ? down.NetworkPort
                : RigEndpointSettings.SdrRigCtlDefaultPort;
            DownlinkSdrTestStatus = "";
            DownlinkBaudRate = down.BaudRate > 0 ? down.BaudRate : RigSettings.Ft817818DefaultBaudRate;
            UplinkBaudRate = up.BaudRate > 0 ? up.BaudRate : RigSettings.Ft817818DefaultBaudRate;
            SelectedDownlinkRegionChoice = RigRegionChoices.FirstOrDefault(o => o.Value == down.Region)
                ?? RigRegionChoices[0];
            SelectedUplinkRegionChoice = RigRegionChoices.FirstOrDefault(o => o.Value == up.Region)
                ?? RigRegionChoices[0];
            DownlinkCatDelayMs = down.CatDelayMs;
            UplinkCatDelayMs = up.CatDelayMs;
            DownlinkCivAddress = string.IsNullOrWhiteSpace(down.CivAddress)
                ? RigSettings.DefaultCivAddressFor(down.Type)
                : down.CivAddress;
            UplinkCivAddress = string.IsNullOrWhiteSpace(up.CivAddress)
                ? RigSettings.DefaultCivAddressFor(up.Type)
                : up.CivAddress;
            RigDopplerThresholdFmHz = rig.DopplerThresholdFmHz;
            RigDopplerThresholdLinearHz = rig.DopplerThresholdLinearHz;
            RigInteractiveDialSettleMs = InteractiveDialResumePolicy.ResolveSettleMs(rig.InteractiveDialSettleMs);
            RigInteractiveUplinkResumeMs = InteractiveDialResumePolicy.ResolveUplinkResumeMs(rig.InteractiveUplinkResumeMs);
            RigDopplerAdaptiveThresholdEnabled = rig.DopplerAdaptiveThresholdEnabled;
            RigDopplerPassLogEnabled = rig.DopplerPassLogEnabled;
            RigPassbandOnScreenTuneEnabled = rig.PassbandOnScreenTuneEnabled;
            RigFrequencyPanelPttEnabled = rig.FrequencyPanelPttEnabled;
            RigFrequencyPanelPttTimeoutSeconds = FrequencyPanelPttTimeout.ResolveSeconds(rig.FrequencyPanelPttTimeoutSeconds);
            RigCatDelayMs = rig.CatDelayMs;
            RigKenwoodHardwareRtsEnabled = rig.KenwoodHardwareRtsEnabled;
            RigKenwoodTraceEnabled = rig.KenwoodTraceEnabled;
            RigDopplerCatLeadEnabled = rig.DopplerCatLeadEnabled;
            RigDopplerCatLeadMs = Math.Clamp(rig.DopplerCatLeadMs, 0, DopplerCatLead.UserLeadMsMax);
            RigDopplerCatLeadGainPercent = rig.DopplerCatLeadGainPercent is > 0 and <= 100
                ? rig.DopplerCatLeadGainPercent
                : RigSettings.DefaultDopplerCatLeadGainPercent;
            RigCwKeepSidebandDownlink = rig.CwKeepSidebandDownlink;
            RigExitSatelliteModeOnClose = rig.ExitSatelliteModeOnClose;
            var cloudlog = _settings.Current.Cloudlog ?? new CloudlogSettings();
            CloudlogEnabled = cloudlog.Enabled;
            CloudlogBaseUrl = cloudlog.BaseUrl;
            CloudlogApiKey = cloudlog.ApiKey;
            CloudlogRadioName = string.IsNullOrWhiteSpace(cloudlog.RadioName) ? "OscarWatch" : cloudlog.RadioName;
            CloudlogMinUpdateIntervalMs = CloudlogRadioPublishPolicy.MigrateKeepaliveIntervalMs(cloudlog.MinUpdateIntervalMs);
            CloudlogCheckRoveGrids = cloudlog.CheckRoveGrids;
            CloudlogTestStatus = "";
            var qrz = _settings.Current.Qrz ?? new QrzSettings();
            QrzEnabled = qrz.Enabled;
            QrzUsername = qrz.Username;
            QrzPassword = qrz.Password;
            QrzTestStatus = "";
            var hamQth = _settings.Current.HamQth ?? new HamQthSettings();
            HamQthEnabled = hamQth.Enabled;
            HamQthUsername = hamQth.Username;
            HamQthPassword = hamQth.Password;
            HamQthTestStatus = "";
            CloudlogLogbooks.Clear();
            if (!string.IsNullOrWhiteSpace(cloudlog.LogbookPublicSlug))
            {
                var saved = new CloudlogLogbookOption(cloudlog.LogbookPublicSlug, cloudlog.LogbookPublicSlug, null);
                CloudlogLogbooks.Add(saved);
                SelectedCloudlogLogbook = saved;
            }
            else
            {
                SelectedCloudlogLogbook = null;
            }

            var satelliteLink = _settings.Current.SatelliteLink ?? new SatelliteLinkSettings();
            SatelliteLinkEnabled = satelliteLink.Enabled;
            SatelliteLinkPort = satelliteLink.Port > 0 ? satelliteLink.Port : SatelliteLinkSettings.DefaultPort;
            SatelliteLinkAllowLanClients = satelliteLink.AllowLanClients;
            SatelliteLinkOnlyWhenInRange = satelliteLink.OnlyWhenInRange;
            SatelliteLinkUpdateIntervalMs = satelliteLink.UpdateIntervalMs > 0
                ? satelliteLink.UpdateIntervalMs
                : SatelliteLinkSettings.DefaultUpdateIntervalMs;
            SatelliteLinkTestStatus = "";
            var remoteLink = _settings.Current.RemoteLink ?? new RemoteLinkSettings();
            RemoteLinkEnabled = remoteLink.Enabled;
            RemoteLinkPort = remoteLink.Port > 0 ? remoteLink.Port : RemoteLinkSettings.DefaultPort;
            RemoteLinkAllowLanClients = remoteLink.AllowLanClients;
            RemoteLinkToken = RemoteLinkSettings.NormalizeToken(remoteLink.Token);
            if (RemoteLinkEnabled && RemoteLinkToken.Length == 0)
                RemoteLinkToken = RemoteLinkSettings.CreateToken();
            RemoteLinkTestStatus = "";
            LoadRemoteVoiceFromDraft();

            var hamsAt = _settings.Current.HamsAt ?? new HamsAtSettings();
            HamsAtEnabled = hamsAt.Enabled;
            HamsAtApiKey = hamsAt.ApiKey;
            HamsAtRefreshIntervalMinutes = hamsAt.RefreshIntervalMinutes <= 0 ? 10 : hamsAt.RefreshIntervalMinutes;
            HamsAtTestStatus = "";
            var satStatus = _settings.Current.SatelliteStatus ?? new SatelliteStatusSettings();
            SatelliteStatusEnabled = satStatus.Enabled;
            SatelliteStatusAutoReportOnQso = satStatus.AutoReportOnQso;
            SatelliteStatusBaseUrl = string.IsNullOrWhiteSpace(satStatus.BaseUrl)
                ? "https://oscarwatch.org"
                : satStatus.BaseUrl;
            SatelliteStatusApiToken = satStatus.ApiToken;
            SatelliteStatusTestStatus = "";
            var gps = _settings.Current.Gps ?? new GpsSettings();
            GpsEnabled = gps.Enabled;
            SelectedGpsConnectionChoice =
                GpsConnectionChoices.FirstOrDefault(c => c.Value == gps.ConnectionKind)
                ?? GpsConnectionChoices[0];
            SelectedGpsComPort = string.IsNullOrWhiteSpace(gps.Port) ? null : gps.Port;
            GpsBaudRate = gps.BaudRate > 0 ? gps.BaudRate : GpsSettings.DefaultBaudRate;
            GpsdHost = string.IsNullOrWhiteSpace(gps.GpsdHost) ? GpsSettings.DefaultGpsdHost : gps.GpsdHost.Trim();
            GpsdPort = gps.GpsdPort > 0 ? gps.GpsdPort : GpsSettings.DefaultGpsdPort;
            GpsAutoUpdateStation = gps.AutoUpdateStation;
            GpsUseAltitude = gps.UseGpsAltitude;
            GpsUseTimeForTracking = gps.UseGpsTimeForTracking;
            GpsUseTimeForFt4 = gps.UseGpsTimeForFt4;
            GpsMinSatellites = gps.MinSatellites > 0 ? gps.MinSatellites : 3;
            PushDraftGpsToService();
            RefreshComPortConflict();
        }
        finally
        {
            _isSynchronizing = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanTestRecording))]
    private async Task TestRecordingAsync()
    {
        if (!RecordingDevicesLoaded)
            await RefreshRecordingDevicesAsync().ConfigureAwait(true);

        if (SelectedRecordingDevice is null)
        {
            RecordingTestStatus = _l.Get("Settings.Recording.SelectDeviceFirst");
            return;
        }

        var format = SelectedRecordingFormat?.Value ?? RecordingFormatPreset.Mono44100;
        var container = SelectedRecordingContainer?.Value ?? RecordingContainerFormat.Wav;
        var tempDir = Path.Combine(Path.GetTempPath(), "OscarWatch-recording-test");
        Directory.CreateDirectory(tempDir);
        var preferredPath = Path.Combine(
            tempDir,
            $"test-{DateTime.UtcNow:yyyyMMdd-HHmmss}{container.GetExtension()}");
        var capturePath = RecordingFileNameFormat.GetCaptureWavPath(preferredPath);

        try
        {
            TestRecordingCommand.NotifyCanExecuteChanged();
            RecordingTestStatus = _l.Get("Settings.Recording.TestInProgress");
            await _recording.StartAsync(
                AudioRecordingSessions.ManualTestNoradId,
                "Test",
                SelectedRecordingDevice.Id,
                format,
                capturePath,
                SelectedRecordingDevice.DisplayName,
                container).ConfigureAwait(true);
            await Task.Delay(TimeSpan.FromSeconds(5)).ConfigureAwait(true);
            await _recording.StopAsync().ConfigureAwait(true);
            var savedPath = _recording.LastCompletedOutputPath ?? capturePath;
            if (container == RecordingContainerFormat.Mp3
                && !savedPath.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase))
            {
                RecordingTestStatus = _ffmpegLocator.Probe().IsAvailable
                    ? _l.Get("Settings.Recording.TestSavedMp3Failed", savedPath)
                    : _l.Get("Settings.Recording.TestSavedMp3Fallback", savedPath);
            }
            else
            {
                RecordingTestStatus = _l.Get("Settings.Recording.TestSaved", savedPath);
            }
        }
        catch (Exception ex)
        {
            RecordingTestStatus = ex.Message;
            if (_recording.IsRecording)
                await _recording.StopAsync().ConfigureAwait(true);
        }
        finally
        {
            TestRecordingCommand.NotifyCanExecuteChanged();
        }
    }

    partial void OnSelectedRecordingDeviceChanged(RecordingDeviceOption? value) =>
        TestRecordingCommand.NotifyCanExecuteChanged();

    private bool CanTestRecording() =>
        RecordingAvailable
        && RecordingDevicesLoaded
        && SelectedRecordingDevice is not null
        && !_recording.IsRecording;

    partial void OnRecordingAvailableChanged(bool value)
    {
        OnPropertyChanged(nameof(RecordingUnavailable));
        OnPropertyChanged(nameof(RecordingInputEnabled));
        TestRecordingCommand.NotifyCanExecuteChanged();
    }

    partial void OnRecordingDevicesLoadingChanged(bool value)
    {
        OnPropertyChanged(nameof(RecordingInputEnabled));
        TestRecordingCommand.NotifyCanExecuteChanged();
    }

    partial void OnRecordingDevicesLoadedChanged(bool value)
    {
        OnPropertyChanged(nameof(RecordingUnavailable));
        TestRecordingCommand.NotifyCanExecuteChanged();
    }

    partial void OnTleSourceOptionChanged(TleSourceOption? value)
    {
        OnPropertyChanged(nameof(ShowTleCustomUrl));
        OnPropertyChanged(nameof(ShowTleLocalFile));
    }

    public async Task BrowseTleLocalFileAsync(Window owner)
    {
        var storage = TopLevel.GetTopLevel(owner)?.StorageProvider;
        if (storage is null)
            return;

        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = _l.Get("Settings.Browse.TleFile"),
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("TLE files")
                {
                    Patterns = ["*.txt", "*.tle", "*.*"]
                }
            ]
        }).ConfigureAwait(true);

        if (files.Count > 0)
            TleLocalFilePath = files[0].Path.LocalPath;
    }

    public async Task BrowseRecordingOutputFolderAsync(Window owner)
    {
        var storage = TopLevel.GetTopLevel(owner)?.StorageProvider;
        if (storage is null)
            return;

        var folders = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = _l.Get("Settings.Browse.RecordingFolder"),
            AllowMultiple = false
        }).ConfigureAwait(true);

        if (folders.Count > 0)
            RecordingOutputFolder = folders[0].Path.LocalPath;
    }

    partial void OnRecordingOutputFolderChanged(string value) => RefreshRecordingFolderUsage();

    [RelayCommand]
    private void OpenRecordingOutputFolder()
    {
        try
        {
            RecordingFileNameFormat.OpenOutputFolder(RecordingOutputFolder);
            RefreshRecordingFolderUsage();
        }
        catch
        {
            RecordingFolderUsageText = _l.Get("Settings.Recording.FolderUsageError");
        }
    }

    private void RefreshRecordingFolderUsage()
    {
        try
        {
            var (count, bytes, exists) = RecordingFileNameFormat.MeasureUsage(RecordingOutputFolder);
            if (!exists)
            {
                RecordingFolderUsageText = _l.Get("Settings.Recording.FolderUsageMissing");
                return;
            }

            if (count == 0)
            {
                RecordingFolderUsageText = _l.Get("Settings.Recording.FolderUsageEmpty");
                return;
            }

            var size = RecordingFileNameFormat.FormatByteSize(bytes);
            RecordingFolderUsageText = count == 1
                ? _l.Get("Settings.Recording.FolderUsageOne", size)
                : _l.Get("Settings.Recording.FolderUsageMany", count, size);
        }
        catch
        {
            RecordingFolderUsageText = _l.Get("Settings.Recording.FolderUsageError");
        }
    }

    [RelayCommand]
    private void OpenDopplerPassLogFolder() =>
        DopplerPassLogFileNameFormat.OpenLogDirectory(null);

    [RelayCommand]
    private void ApplyDownlinkSdrPlusPreset()
    {
        DownlinkNetworkHost = RigEndpointSettings.SdrRigCtlDefaultHost;
        DownlinkNetworkPort = RigEndpointSettings.SdrRigCtlDefaultPort;
    }

    [RelayCommand]
    private void ApplyDownlinkSdrConnectPreset()
    {
        DownlinkNetworkHost = RigEndpointSettings.SdrRigCtlDefaultHost;
        DownlinkNetworkPort = RigEndpointSettings.SdrConnectRigCtlPort;
    }

    [RelayCommand]
    public async Task TestRotatorNetworkConnectionAsync()
    {
        var requestId = ++_rotatorNetworkTestRequestId;
        var host = RotatorNetworkHost?.Trim() ?? "";
        var port = RotatorNetworkPort;

        if (string.IsNullOrWhiteSpace(host) || port is <= 0 or > 65535)
        {
            RotatorNetworkTestStatus = _l.Get("Settings.Rotator.NetworkEnterHostPort");
            return;
        }

        var type = SelectedRotatorTypeChoice?.Value ?? RotatorType.YaesuGs232;
        var transport = type is RotatorType.UrcTcp or RotatorType.SpidMd01 or RotatorType.RotCtlTcp or RotatorType.GreenHeronRt21
            ? RotatorTransportKind.Serial
            : SelectedRotatorTransportChoice?.Value ?? RotatorTransportKind.Serial;
        var draft = new RotatorSettings
        {
            Type = type,
            TransportKind = transport,
            NetworkHost = host,
            NetworkPort = port,
            AzimuthOnly = RotatorAzimuthOnly,
            CommandGapMs = RotatorCommandGapMs,
            ProsistelProtocol = SelectedProsistelProtocolChoice?.Value ?? ProsistelProtocol.ComboAzEl,
            AzimuthRange = SelectedAzimuthRangeChoice?.Value ?? RotatorAzimuthRange.Deg450,
            ElevationRange = SelectedElevationRangeChoice?.Value ?? RotatorElevationRange.Deg180
        };

        RotatorNetworkTestStatus = _l.Get("Settings.Rotator.NetworkTesting");

        var result = await Task.Run(() =>
            _rotatorController?.TryProbeNetworkConnection(draft, static s => RotatorNetworkConnectionTester.Test(s))
            ?? RotatorNetworkConnectionTester.Test(draft)).ConfigureAwait(true);

        if (requestId != _rotatorNetworkTestRequestId)
            return;

        RotatorNetworkTestStatus = result.Outcome switch
        {
            RotatorConnectionTestOutcome.ConnectedWithPosition when result.ElevationDeg is null =>
                _l.Get("Settings.Rotator.NetworkConnectionOkAzOnly", result.AzimuthDeg!),
            RotatorConnectionTestOutcome.ConnectedWithPosition =>
                _l.Get("Settings.Rotator.NetworkConnectionOkPosition", result.AzimuthDeg!, result.ElevationDeg!),
            RotatorConnectionTestOutcome.ConnectedNoPosition =>
                _l.Get("Settings.Rotator.NetworkConnectionNoPosition"),
            RotatorConnectionTestOutcome.ConnectedPositionFailed =>
                _l.Get("Settings.Rotator.NetworkConnectionPositionFailed", result.ErrorMessage ?? ""),
            _ => _l.Get("Settings.Rotator.NetworkConnectionFailed", result.ErrorMessage ?? "")
        };
    }

    [RelayCommand]
    public async Task TestDownlinkSdrConnectionAsync()
    {
        try
        {
            DownlinkSdrTestStatus = _l.Get("Settings.Radio.SdrTesting");
            if (string.IsNullOrWhiteSpace(DownlinkNetworkHost) || DownlinkNetworkPort is <= 0 or > 65535)
            {
                DownlinkSdrTestStatus = _l.Get("Settings.Radio.SdrEnterHostPort");
                return;
            }

            await Task.Run(() =>
            {
                using var driver = new RigCtlTcpDriver(DownlinkNetworkHost.Trim(), DownlinkNetworkPort);
                driver.Open();
                return driver.ReadFrequencyHz(RigVfo.Main);
            }).ConfigureAwait(true);

            DownlinkSdrTestStatus = _l.Get("Settings.Radio.SdrConnectionOk");
        }
        catch (Exception ex)
        {
            DownlinkSdrTestStatus = _l.Get("Settings.Radio.SdrConnectionFailed", ex.Message);
        }
    }

    [RelayCommand]
    private void RefreshFlexDiscovery()
    {
        try
        {
            _flexDiscovery.Start();
            RefreshDiscoveredFlexRadiosFromService();
            RigFlexTestStatus = DiscoveredFlexRadios.Count == 0
                ? _l.Get("Settings.Radio.FlexDiscoveryListening")
                : _l.Get("Settings.Radio.FlexDiscoveryFound", DiscoveredFlexRadios.Count);
        }
        catch (Exception ex)
        {
            RigFlexTestStatus = _l.Get("Settings.Radio.FlexDiscoveryFailed", ex.Message);
        }
    }

    [RelayCommand]
    public async Task TestFlexConnectionAsync()
    {
        try
        {
            RigFlexTestStatus = _l.Get("Settings.Radio.FlexTesting");
            if (string.IsNullOrWhiteSpace(RigNetworkHost) || RigNetworkPort is <= 0 or > 65535)
            {
                RigFlexTestStatus = _l.Get("Settings.Radio.FlexEnterHostPort");
                return;
            }

            await Task.Run(() =>
            {
                using var driver = new FlexRadioDriver(RigNetworkHost.Trim(), RigNetworkPort, RigCatDelayMs);
                driver.Open();
                return driver.IsConnected;
            }).ConfigureAwait(true);

            RigFlexTestStatus = _l.Get("Settings.Radio.FlexConnectionOk");
        }
        catch (Exception ex)
        {
            RigFlexTestStatus = _l.Get("Settings.Radio.FlexConnectionFailed", ex.Message);
        }
    }

    private void RefreshDiscoveredFlexRadiosFromService()
    {
        var previousSerial = SelectedFlexDiscoveredRadio?.Radio.Serial ?? RigFlexRadioSerial;
        DiscoveredFlexRadios.Clear();
        foreach (var radio in _flexDiscovery.Radios)
            DiscoveredFlexRadios.Add(new FlexDiscoveredRadioOption(radio, FlexDiscoveryCodec.FormatDisplayName(radio)));

        if (!string.IsNullOrWhiteSpace(previousSerial))
        {
            SelectedFlexDiscoveredRadio = DiscoveredFlexRadios
                .FirstOrDefault(o => string.Equals(o.Radio.Serial, previousSerial, StringComparison.OrdinalIgnoreCase));
        }
    }

    private void OnFlexDiscoveryRadiosChanged(object? sender, EventArgs e) =>
        Dispatcher.UIThread.Post(RefreshDiscoveredFlexRadiosFromService, DispatcherPriority.Background);

    public async Task TestSatelliteLinkAsync()
    {
        try
        {
            SatelliteLinkTestStatus = _l.Get("Settings.SatelliteLink.Testing");
            var settings = new SatelliteLinkSettings
            {
                Enabled = true,
                Port = SatelliteLinkSettings.NormalizePort(SatelliteLinkPort),
                AllowLanClients = SatelliteLinkAllowLanClients
            };

            var ok = await _satelliteLink.TestBindAsync(settings).ConfigureAwait(true);
            SatelliteLinkTestStatus = ok
                ? _l.Get("Settings.SatelliteLink.TestOk", settings.Port)
                : _l.Get("Settings.SatelliteLink.TestFailed", settings.Port, _satelliteLink.LastError ?? "");
        }
        catch (Exception ex)
        {
            SatelliteLinkTestStatus = ex.Message;
        }
    }

    public void OpenSatelliteLinkHelp() => Help.HelpLauncher.TryOpenHelp("satellite-link");

    public async Task TestRemoteLinkAsync()
    {
        try
        {
            RemoteLinkTestStatus = _l.Get("Settings.RemoteLink.Testing");
            if (_remoteLink is null)
            {
                RemoteLinkTestStatus = _l.Get("Settings.RemoteLink.TestFailed", RemoteLinkPort, "");
                return;
            }

            var settings = new RemoteLinkSettings
            {
                Enabled = true,
                Port = RemoteLinkSettings.NormalizePort(RemoteLinkPort),
                AllowLanClients = RemoteLinkAllowLanClients,
                Token = RemoteLinkSettings.NormalizeToken(RemoteLinkToken)
            };

            var ok = await _remoteLink.TestBindAsync(settings).ConfigureAwait(true);
            RemoteLinkTestStatus = ok
                ? _l.Get("Settings.RemoteLink.TestOk", settings.Port)
                : _l.Get("Settings.RemoteLink.TestFailed", settings.Port, _remoteLink.LastError ?? "");
        }
        catch (Exception ex)
        {
            RemoteLinkTestStatus = ex.Message;
        }
    }

    public void RegenerateRemoteLinkToken() => RemoteLinkToken = RemoteLinkSettings.CreateToken();

    public void OpenRemoteLinkHelp() => Help.HelpLauncher.TryOpenHelp("remote-link");

    public async Task TestHamsAtAsync()
    {
        try
        {
            HamsAtTestStatus = _l.Get("Settings.HamsAt.Testing");
            var settings = new HamsAtSettings
            {
                Enabled = true,
                ApiKey = HamsAtApiKey.Trim()
            };

            if (string.IsNullOrWhiteSpace(settings.ApiKey))
            {
                HamsAtTestStatus = _l.Get("Settings.HamsAt.EnterApiKey");
                return;
            }

            var (ok, message) = await _hamsAtRoves.TestConnectionAsync(settings).ConfigureAwait(true);
            HamsAtTestStatus = ok
                ? _l.Get("Settings.HamsAt.ConnectionOk", message)
                : _l.Get("Settings.HamsAt.ConnectionFailed", message);
        }
        catch (Exception ex)
        {
            HamsAtTestStatus = ex.Message;
        }
    }

    public async Task TestSatelliteStatusAsync()
    {
        try
        {
            SatelliteStatusTestStatus = _l.Get("Settings.SatelliteStatus.Testing");
            var settings = new SatelliteStatusSettings
            {
                Enabled = true,
                BaseUrl = SatelliteStatusBaseUrl.Trim(),
                ApiToken = SatelliteStatusApiToken.Trim()
            };

            if (string.IsNullOrWhiteSpace(settings.ApiToken))
            {
                SatelliteStatusTestStatus = _l.Get("Settings.SatelliteStatus.EnterApiToken");
                return;
            }

            var result = await _satelliteStatus.TestTokenAsync(settings).ConfigureAwait(true);
            SatelliteStatusTestStatus = result.Ok
                ? _l.Get("Settings.SatelliteStatus.ConnectionOk", result.Message)
                : _l.Get("Settings.SatelliteStatus.ConnectionFailed", result.Message);
        }
        catch (Exception ex)
        {
            SatelliteStatusTestStatus = ex.Message;
        }
    }

    public async Task TestQrzAsync()
    {
        try
        {
            QrzTestStatus = _l.Get("Settings.Qrz.Testing");
            var settings = new QrzSettings
            {
                Enabled = true,
                Username = QrzUsername.Trim(),
                Password = QrzPassword
            };

            if (!settings.HasCredentials)
            {
                QrzTestStatus = _l.Get("Settings.Qrz.EnterCredentials");
                return;
            }

            var result = await _qrzCallbook.TestConnectionAsync(settings).ConfigureAwait(true);
            QrzTestStatus = FormatQrzTestStatus(result);
        }
        catch (Exception ex)
        {
            QrzTestStatus = ex.Message;
        }
    }

    private string FormatQrzTestStatus(OscarWatch.Core.Qrz.QrzConnectionTestResult result)
    {
        if (result.Ok)
        {
            return string.IsNullOrWhiteSpace(result.SubscriptionExpires)
                ? _l.Get("Settings.Qrz.ConnectionOkNoExpiry")
                : _l.Get("Settings.Qrz.ConnectionOk", result.SubscriptionExpires);
        }

        if (result.SubscriptionRequired)
            return _l.Get("Settings.Qrz.SubscriptionRequired");

        if (string.Equals(result.ErrorMessage, "timeout", StringComparison.Ordinal))
            return _l.Get("Settings.Qrz.Timeout");

        return _l.Get("Settings.Qrz.ConnectionFailed", result.ErrorMessage ?? "");
    }

    public async Task TestHamQthAsync()
    {
        try
        {
            HamQthTestStatus = _l.Get("Settings.HamQth.Testing");
            var settings = new HamQthSettings
            {
                Enabled = true,
                Username = HamQthUsername.Trim(),
                Password = HamQthPassword
            };

            if (!settings.HasCredentials)
            {
                HamQthTestStatus = _l.Get("Settings.HamQth.EnterCredentials");
                return;
            }

            var result = await _hamQthCallbook.TestConnectionAsync(settings).ConfigureAwait(true);
            HamQthTestStatus = FormatHamQthTestStatus(result);
        }
        catch (Exception ex)
        {
            HamQthTestStatus = ex.Message;
        }
    }

    private string FormatHamQthTestStatus(OscarWatch.Core.HamQth.HamQthConnectionTestResult result)
    {
        if (result.Ok)
            return _l.Get("Settings.HamQth.ConnectionOk");

        if (string.Equals(result.ErrorMessage, "timeout", StringComparison.Ordinal))
            return _l.Get("Settings.HamQth.Timeout");

        return _l.Get("Settings.HamQth.ConnectionFailed", result.ErrorMessage ?? "");
    }

    public async Task TestCloudlogAsync()
    {
        try
        {
            CloudlogTestStatus = _l.Get("Settings.Cloudlog.Testing");
            var settings = new CloudlogSettings
            {
                Enabled = true,
                BaseUrl = CloudlogUrlHelper.NormalizeBaseUrl(CloudlogBaseUrl),
                ApiKey = CloudlogApiKey.Trim(),
                RadioName = string.IsNullOrWhiteSpace(CloudlogRadioName) ? "OscarWatch" : CloudlogRadioName.Trim(),
                LogbookPublicSlug = SelectedCloudlogLogbook?.PublicSlug ?? ""
            };

            if (string.IsNullOrWhiteSpace(settings.BaseUrl) || string.IsNullOrWhiteSpace(settings.ApiKey))
            {
                CloudlogTestStatus = _l.Get("Settings.Cloudlog.EnterCredentials");
                return;
            }

            var savedSlug = SelectedCloudlogLogbook?.PublicSlug;
            var logbooksResult = await _cloudlogLookup.FetchLogbooksAsync(settings).ConfigureAwait(true);
            if (!logbooksResult.Ok)
            {
                CloudlogTestStatus = _l.Get("Settings.Cloudlog.LoadFailed", logbooksResult.ErrorMessage ?? "");
                return;
            }

            CloudlogLogbooks.Clear();
            foreach (var logbook in logbooksResult.Logbooks)
                CloudlogLogbooks.Add(CloudlogLogbookOption.From(logbook));

            SelectedCloudlogLogbook = CloudlogLogbooks.FirstOrDefault(l =>
                !string.IsNullOrWhiteSpace(savedSlug)
                && string.Equals(l.PublicSlug, savedSlug, StringComparison.OrdinalIgnoreCase))
                ?? CloudlogLogbooks.FirstOrDefault();

            OnPropertyChanged(nameof(ShowCloudlogLogbookPicker));

            var radioOk = await _cloudlog.TestConnectionAsync(settings).ConfigureAwait(true);
            var logbookMessage = _l.Get("Settings.Cloudlog.LogbooksLoaded", logbooksResult.Logbooks.Count);
            CloudlogTestStatus = radioOk
                ? _l.Get("Settings.Cloudlog.ConnectionOkWithLogbooks", logbookMessage)
                : _l.Get("Settings.Cloudlog.LogbooksOnly", logbookMessage, _cloudlog.LastError ?? _l.Get("Settings.Cloudlog.ConnectionFailed"));
        }
        catch (Exception ex)
        {
            CloudlogTestStatus = ex.Message;
        }
    }

    [RelayCommand]
    private void RefreshGpsStatus()
    {
        var status = _gps.GetStatus();
        if (!GpsEnabled)
            GpsStatusText = _l.Get("Settings.Gps.StatusDisabled");
        else if (SelectedGpsConnectionChoice?.Value == GpsConnectionKind.Gpsd
                 && string.IsNullOrWhiteSpace(GpsdHost))
            GpsStatusText = _l.Get("Settings.Gps.StatusNoGpsdHost");
        else if (ShowGpsSerialFields && string.IsNullOrWhiteSpace(SelectedGpsComPort))
            GpsStatusText = _l.Get("Settings.Gps.StatusNoPort");
        else if (!status.IsConnected)
            GpsStatusText = string.IsNullOrWhiteSpace(status.Detail)
                ? _l.Get("Settings.Gps.StatusNotConnected")
                : _l.Get("Settings.Gps.StatusNotConnectedDetail", status.Detail);
        else if (!status.HasFix)
            GpsStatusText = _l.Get("Settings.Gps.StatusNoFix");
        else
            GpsStatusText = _l.Get(
                "Settings.Gps.StatusFix",
                status.LatitudeDeg!.Value.ToString("F4"),
                status.LongitudeDeg!.Value.ToString("F4"),
                status.Satellites ?? 0);
        ApplyGpsFixNowCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand(CanExecute = nameof(CanApplyGpsFix))]
    private void ApplyGpsFixNow()
    {
        var status = _gps.GetStatus();
        if (!status.HasFix || status.LatitudeDeg is null || status.LongitudeDeg is null)
            return;

        LatitudeDeg = status.LatitudeDeg.Value;
        LongitudeDeg = status.LongitudeDeg.Value;
        if (GpsUseAltitude && status.AltitudeMeters is { } alt)
            AltitudeMeters = alt;
    }

    private bool CanApplyGpsFix() =>
        GpsEnabled
        && _gps.GetStatus() is { HasFix: true, LatitudeDeg: not null, LongitudeDeg: not null };

    private void PushDraftGpsToService()
    {
        _gps.Update(BuildGpsSettingsDraft());
        RefreshGpsStatus();
    }

    private GpsSettings BuildGpsSettingsDraft() => new()
    {
        Enabled = GpsEnabled,
        ConnectionKind = SelectedGpsConnectionChoice?.Value ?? GpsConnectionKind.Serial,
        Port = SelectedGpsComPort ?? "",
        BaudRate = GpsBaudRate,
        GpsdHost = GpsdHost.Trim(),
        GpsdPort = Math.Clamp(GpsdPort, 1, 65535),
        AutoUpdateStation = GpsAutoUpdateStation,
        UseGpsAltitude = GpsUseAltitude,
        UseGpsTimeForTracking = GpsUseTimeForTracking,
        UseGpsTimeForFt4 = GpsUseTimeForFt4,
        MinSatellites = Math.Clamp(GpsMinSatellites, 1, 20)
    };

    private void RefreshComPortConflict()
    {
        var rotator = new RotatorSettings
        {
            Enabled = RotatorEnabled,
            Type = SelectedRotatorTypeChoice?.Value ?? RotatorType.YaesuGs232,
            TransportKind = SelectedRotatorTypeChoice?.Value is
                RotatorType.UrcTcp or RotatorType.SpidMd01 or RotatorType.RotCtlTcp or RotatorType.GreenHeronRt21
                ? RotatorTransportKind.Serial
                : SelectedRotatorTransportChoice?.Value ?? RotatorTransportKind.Serial,
            Port = SelectedComPort ?? "",
            ElevationPort = SelectedElevationComPort ?? ""
        };
        var rig = BuildRigSettingsForConflictCheck();
        var gps = BuildGpsSettingsDraft();
        ShowComPortConflict = SerialPortConflictHelper.TryDescribeConflict(rotator, rig, gps, out var message);
        ComPortConflictText = ComPortConflictLocalizer.Localize(message, _l);
        ShowDualRadioIncomplete = DualRadioConfigHelper.TryDescribeIncomplete(rig, out var incompleteCode);
        DualRadioIncompleteText = DualRadioConfigLocalizer.Localize(incompleteCode, _l);
    }

    partial void OnRotatorEnabledChanged(bool value) => RefreshComPortConflictIfReady();

    partial void OnSelectedRotatorTypeChoiceChanged(RotatorTypeOption? value)
    {
        NotifyRotatorConnectionVisibility();
        OnPropertyChanged(nameof(ShowRotatorAzimuthEndStop));
        NotifyRotatorTravelChanged();
        ClearRotatorNetworkTestStatus();

        if (_isSynchronizing || value is null)
            return;

        if (value.Value == RotatorType.Spid)
            RotatorBaudRate = 600;
        else if (value.Value is RotatorType.EasyComm or RotatorType.Saebrt or RotatorType.Prosistel)
            RotatorBaudRate = 9600;
        else if (value.Value == RotatorType.GreenHeronRt21)
        {
            RotatorBaudRate = 4800;
            SelectedElevationRangeChoice = ElevationRangeChoices.FirstOrDefault(
                o => o.Value == RotatorElevationRange.Deg90) ?? ElevationRangeChoices[0];
        }
        else if (value.Value == RotatorType.AntRunner)
        {
            RotatorBaudRate = 115200;
            SelectedAzimuthRangeChoice = AzimuthRangeChoices.FirstOrDefault(
                o => o.Value == RotatorAzimuthRange.Deg360) ?? AzimuthRangeChoices[0];
            SelectedElevationRangeChoice = ElevationRangeChoices.FirstOrDefault(
                o => o.Value == RotatorElevationRange.Deg180) ?? ElevationRangeChoices[0];
        }
        else if (value.Value == RotatorType.SpidMd01)
        {
            if (RotatorNetworkPort is RotatorSettings.DefaultNetworkPort or RotatorSettings.DefaultRotCtlNetworkPort or <= 0)
                RotatorNetworkPort = RotatorSettings.DefaultSpidMd01NetworkPort;
        }
        else if (value.Value == RotatorType.UrcTcp)
        {
            if (RotatorNetworkPort is RotatorSettings.DefaultSpidMd01NetworkPort or RotatorSettings.DefaultRotCtlNetworkPort or <= 0)
                RotatorNetworkPort = RotatorSettings.DefaultNetworkPort;
        }
        else if (value.Value == RotatorType.RotCtlTcp)
        {
            if (RotatorNetworkPort is RotatorSettings.DefaultNetworkPort or RotatorSettings.DefaultSpidMd01NetworkPort or <= 0)
                RotatorNetworkPort = RotatorSettings.DefaultRotCtlNetworkPort;
        }

        if (!_isSynchronizing)
            ClampRotatorParkElevationToLimits();

        RefreshComPortConflictIfReady();
    }

    partial void OnSelectedRotatorTransportChoiceChanged(RotatorTransportOption? value)
    {
        NotifyRotatorConnectionVisibility();
        ClearRotatorNetworkTestStatus();
        if (!_isSynchronizing)
            RefreshComPortConflictIfReady();
    }

    partial void OnRotatorNetworkHostChanged(string value) => ClearRotatorNetworkTestStatus();

    partial void OnRotatorNetworkPortChanged(int value) => ClearRotatorNetworkTestStatus();

    private void ClearRotatorNetworkTestStatus()
    {
        _rotatorNetworkTestRequestId++;
        if (!string.IsNullOrEmpty(RotatorNetworkTestStatus))
            RotatorNetworkTestStatus = "";
    }

    private void NotifyRotatorConnectionVisibility()
    {
        OnPropertyChanged(nameof(ShowRotatorTransportFields));
        OnPropertyChanged(nameof(ShowRotatorSerialFields));
        OnPropertyChanged(nameof(ShowRotatorDualSerialFields));
        OnPropertyChanged(nameof(ShowRotatorNetworkFields));
        OnPropertyChanged(nameof(ShowRotatorUrcNetworkNote));
        OnPropertyChanged(nameof(ShowRotatorSpidMd01NetworkNote));
        OnPropertyChanged(nameof(ShowRotatorRotCtlNetworkNote));
        OnPropertyChanged(nameof(ShowRotatorTcpSerialNetworkNote));
        OnPropertyChanged(nameof(RotatorTypeNote));
        OnPropertyChanged(nameof(ShowProsistelProtocolOption));
        OnPropertyChanged(nameof(RotatorParkElevationMinimum));
        NotifyRotatorAzimuthOnlyVisibility();
    }

    private void ClampRotatorParkElevationToLimits()
    {
        var clamped = RotatorSettings.ClampParkElevationDeg(
            SelectedRotatorTypeChoice?.Value ?? RotatorType.YaesuGs232,
            SelectedElevationRangeChoice?.Value ?? RotatorElevationRange.Deg180,
            RotatorParkElevationDeg);
        if (clamped != RotatorParkElevationDeg)
            RotatorParkElevationDeg = clamped;
    }

    private void NotifyRotatorAzimuthOnlyVisibility()
    {
        OnPropertyChanged(nameof(ShowRotatorAzimuthOnlyOption));
        OnPropertyChanged(nameof(IsRotatorAzimuthOnlyActive));
        OnPropertyChanged(nameof(ShowRotatorElevationSettings));
        OnPropertyChanged(nameof(IsRotatorKeyholeSettingsVisible));
    }

    partial void OnRotatorAzimuthOnlyChanged(bool value) => NotifyRotatorAzimuthOnlyVisibility();

    private static int ResolveRotatorNetworkPortForSave(RotatorType type, int port)
    {
        if (port is > 0 and <= 65535)
            return port;

        return type switch
        {
            RotatorType.SpidMd01 => RotatorSettings.DefaultSpidMd01NetworkPort,
            RotatorType.RotCtlTcp => RotatorSettings.DefaultRotCtlNetworkPort,
            _ => RotatorSettings.DefaultNetworkPort
        };
    }

    partial void OnRotatorAzimuthEndStopDegChanged(int value) => NotifyRotatorTravelChanged();

    partial void OnSelectedAzimuthRangeChoiceChanged(RotatorAzimuthOption? value) => NotifyRotatorTravelChanged();

    private void NotifyRotatorTravelChanged()
    {
        if (!_isSynchronizing)
            RotatorParkAzimuthDeg = ToSupportedParkAzimuth(RotatorParkAzimuthDeg);
        OnPropertyChanged(nameof(IsRotatorSmartAzimuth450Enabled));
        OnPropertyChanged(nameof(RotatorSmartAzimuth450Active));
        OnPropertyChanged(nameof(RotatorParkAzimuthMaximum));
        OnPropertyChanged(nameof(ShowRotatorEndStopReversal));
    }

    partial void OnSelectedElevationRangeChoiceChanged(RotatorElevationOption? value)
    {
        OnPropertyChanged(nameof(IsRotatorKeyholeSettingsVisible));
        OnPropertyChanged(nameof(RotatorParkElevationMaximum));
        if (value?.Value != RotatorElevationRange.Deg180)
            RotatorKeyholeAvoidanceEnabled = false;
        if (!_isSynchronizing)
            ClampRotatorParkElevationToLimits();
    }

    partial void OnRigEnabledChanged(bool value) => RefreshComPortConflictIfReady();
    partial void OnGpsEnabledChanged(bool value)
    {
        PushDraftGpsToServiceIfReady();
        RefreshComPortConflictIfReady();
    }

    partial void OnSelectedGpsConnectionChoiceChanged(GpsConnectionOption? value)
    {
        OnPropertyChanged(nameof(ShowGpsSerialFields));
        OnPropertyChanged(nameof(ShowGpsGpsdFields));
        PushDraftGpsToServiceIfReady();
        RefreshComPortConflictIfReady();
    }

    partial void OnSelectedGpsComPortChanged(string? value)
    {
        PushDraftGpsToServiceIfReady();
        RefreshComPortConflictIfReady();
    }

    partial void OnGpsBaudRateChanged(int value) => PushDraftGpsToServiceIfReady();

    partial void OnGpsdHostChanged(string value) => PushDraftGpsToServiceIfReady();

    partial void OnGpsdPortChanged(int value) => PushDraftGpsToServiceIfReady();
    partial void OnDualRadioEnabledChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowRigSingleConfig));
        OnPropertyChanged(nameof(ShowRigDualConfig));
        OnPropertyChanged(nameof(ShowRigSerialFields));
        OnPropertyChanged(nameof(ShowRigRegion));
        OnPropertyChanged(nameof(ShowRigSdrConsole));
        OnPropertyChanged(nameof(ShowDownlinkSdrConsole));
        OnPropertyChanged(nameof(ShowIc910PowerClass));
        OnPropertyChanged(nameof(ShowIc9700PowerClass));
        OnPropertyChanged(nameof(ShowRigCivAddress));
        OnPropertyChanged(nameof(ShowRigFt817CatHint));
        OnPropertyChanged(nameof(ShowRigFt847CatHint));
        OnPropertyChanged(nameof(ShowRigTs2000CatHint));
        OnPropertyChanged(nameof(ShowRigTs2000SingleOptions));
        OnPropertyChanged(nameof(ShowRigTs790CatHint));
        OnPropertyChanged(nameof(ShowRigTs790SingleOptions));
        OnPropertyChanged(nameof(ShowDownlinkCivAddress));
        OnPropertyChanged(nameof(ShowDownlinkSerialFields));
        OnPropertyChanged(nameof(ShowDownlinkSdrFields));
        OnPropertyChanged(nameof(ShowUplinkSerialFields));
        OnPropertyChanged(nameof(ShowUplinkCivAddress));
        OnPropertyChanged(nameof(ShowDownlinkIc705CivHint));
        OnPropertyChanged(nameof(ShowDownlinkIc7300CivHint));
        OnPropertyChanged(nameof(ShowDownlinkIc905CivHint));
        NotifyIc706SeriesVisibility();
        OnPropertyChanged(nameof(ShowUplinkIc705CivHint));
        OnPropertyChanged(nameof(ShowUplinkIc7300CivHint));
        OnPropertyChanged(nameof(ShowUplinkIc905CivHint));
        OnPropertyChanged(nameof(ShowRigIc705CatHint));
        OnPropertyChanged(nameof(ShowRigIc7300CatHint));
        OnPropertyChanged(nameof(ShowRigIc905CatHint));
        OnPropertyChanged(nameof(ShowRigFt857CatHint));
        OnPropertyChanged(nameof(ShowRigFt991CatHint));
        OnPropertyChanged(nameof(ShowRigFtx1CatHint));
        OnPropertyChanged(nameof(ShowRigKenwoodHfHint));
        OnPropertyChanged(nameof(ShowDownlinkRegion));
        DownlinkKenwood.NotifyDualRadioChanged();
        UplinkKenwood.NotifyDualRadioChanged();
        RigIcomLan.NotifyContextChanged();
        DownlinkIcomLan.NotifyContextChanged();
        UplinkIcomLan.NotifyContextChanged();
        RefreshComPortConflictIfReady();
    }

    partial void OnSelectedComPortChanged(string? value) => RefreshComPortConflictIfReady();
    partial void OnSelectedElevationComPortChanged(string? value) => RefreshComPortConflictIfReady();
    partial void OnSelectedRigComPortChanged(string? value)
    {
        RigFt847.Select(SelectedRigTypeChoice?.Value, value);
        RefreshComPortConflictIfReady();
    }

    partial void OnSelectedDownlinkComPortChanged(string? value)
    {
        DownlinkFt847.Select(SelectedDownlinkRigTypeChoice?.Value, value);
        RefreshComPortConflictIfReady();
    }

    partial void OnSelectedUplinkComPortChanged(string? value)
    {
        UplinkFt847.Select(SelectedUplinkRigTypeChoice?.Value, value);
        RefreshComPortConflictIfReady();
    }

    private IReadOnlyList<FlexAntennaPortOption> BuildFlexAntennaPortChoices()
    {
        var leaveUnchanged = _l.Get("Settings.Radio.FlexAntennaLeaveUnchanged");
        return
        [
            new("", leaveUnchanged),
            new("ANT1", "ANT1"),
            new("ANT2", "ANT2"),
            new("RX_A", "RX A"),
            new("RX_B", "RX B"),
            new("XVTR", "XVTR")
        ];
    }

    private FlexAntennaPortOption SelectFlexAntennaPortChoice(string? token)
    {
        var normalized = FlexAntennaPortResolver.NormalizeToken(token) ?? "";
        return FlexAntennaPortChoices.FirstOrDefault(o => o.Token == normalized)
            ?? FlexAntennaPortChoices[0];
    }

    partial void OnSelectedRigTypeChoiceChanged(RigTypeOption? value)
    {
        RigFt847.Select(value?.Value, SelectedRigComPort);
        RigReceiveTransverters.RigType = value?.Value ?? RigType.None;
        RigTransmitTransverters.RigType = value?.Value ?? RigType.None;
        RigIcomLan.RigType = value?.Value ?? RigType.None;
        OnPropertyChanged(nameof(ShowRigCivAddress));
        OnPropertyChanged(nameof(ShowIc910PowerClass));
        OnPropertyChanged(nameof(ShowIc9700PowerClass));
        OnPropertyChanged(nameof(ShowRigSerialFields));
        OnPropertyChanged(nameof(ShowRigRegion));
        OnPropertyChanged(nameof(ShowRigSdrConsole));
        OnPropertyChanged(nameof(ShowRigFlexFields));
        OnPropertyChanged(nameof(ShowRigFt847CatHint));
        OnPropertyChanged(nameof(ShowRigTs2000CatHint));
        OnPropertyChanged(nameof(ShowRigTs2000SingleOptions));
        OnPropertyChanged(nameof(ShowRigTs790CatHint));
        OnPropertyChanged(nameof(ShowRigTs790SingleOptions));
        OnPropertyChanged(nameof(ShowRigFlexHint));
        OnPropertyChanged(nameof(ShowRigFlexDuplexWarning));
        OnPropertyChanged(nameof(ShowRigFt817CatHint));
        RefreshComPortConflictIfReady();
        if (_isSynchronizing || value is null)
            return;

        if (value.Value is RigType.YaesuFt847 or RigType.KenwoodTs2000)
            RigBaudRate = RigSettings.Ft847Ts2000DefaultBaudRate;
        if (value.Value == RigType.SdrConsole)
            RigBaudRate = RigSettings.SdrConsoleDefaultBaudRate;
        if (value.Value == RigType.KenwoodTs790)
            RigBaudRate = RigSettings.Ts790DefaultBaudRate;

        if (value.Value == RigType.FlexSmartSdr)
        {
            if (RigNetworkPort is <= 0 or > 65535)
                RigNetworkPort = RigSettings.FlexSmartSdrDefaultPort;
            if (RigCatDelayMs < 50)
                RigCatDelayMs = 50;
            RefreshFlexDiscovery();
            return;
        }

        if (value.Value is not (RigType.IcomIc910 or RigType.IcomIc9100 or RigType.IcomIc9700 or RigType.IcomIc821h
            or RigType.IcomIc820))
            return;

        var suggested = RigSettings.DefaultCivAddressFor(value.Value);
        if (string.IsNullOrWhiteSpace(RigCivAddress)
            || RigCivAddress is "60" or "7C" or "A2" or "4C" or "42")
            RigCivAddress = suggested;
    }

    partial void OnSelectedFlexDiscoveredRadioChanged(FlexDiscoveredRadioOption? value)
    {
        OnPropertyChanged(nameof(ShowRigFlexDuplexWarning));
        if (_isSynchronizing || value is null)
            return;

        RigNetworkHost = value.Radio.IpAddress;
        RigNetworkPort = value.Radio.Port > 0 ? value.Radio.Port : RigSettings.FlexSmartSdrDefaultPort;
        RigFlexRadioSerial = value.Radio.Serial ?? "";
    }

    partial void OnSelectedDownlinkRigTypeChoiceChanged(RigTypeOption? value)
    {
        DownlinkFt847.Select(value?.Value, SelectedDownlinkComPort);
        DownlinkTransverters.RigType = value?.Value ?? RigType.None;
        OnPropertyChanged(nameof(ShowRigFt817CatHint));
        OnPropertyChanged(nameof(ShowRigFt847CatHint));
        OnPropertyChanged(nameof(ShowRigTs2000CatHint));
        OnPropertyChanged(nameof(ShowRigTs2000SingleOptions));
        OnPropertyChanged(nameof(ShowRigTs790CatHint));
        OnPropertyChanged(nameof(ShowRigTs790SingleOptions));
        OnPropertyChanged(nameof(ShowIc910PowerClass));
        OnPropertyChanged(nameof(ShowIc9700PowerClass));
        OnPropertyChanged(nameof(ShowDownlinkCivAddress));
        OnPropertyChanged(nameof(ShowDownlinkSerialFields));
        OnPropertyChanged(nameof(ShowDownlinkSdrFields));
        OnPropertyChanged(nameof(ShowDownlinkSdrConsole));
        OnPropertyChanged(nameof(ShowDownlinkIc705CivHint));
        OnPropertyChanged(nameof(ShowDownlinkIc7300CivHint));
        OnPropertyChanged(nameof(ShowDownlinkIc905CivHint));
        OnPropertyChanged(nameof(ShowDownlinkIc7100CivHint));
        OnPropertyChanged(nameof(ShowDownlinkId5200CivHint));
        NotifyIc706SeriesVisibility();
        OnPropertyChanged(nameof(ShowRigIc705CatHint));
        OnPropertyChanged(nameof(ShowRigIc7300CatHint));
        OnPropertyChanged(nameof(ShowRigIc905CatHint));
        OnPropertyChanged(nameof(ShowRigIc7100CatHint));
        OnPropertyChanged(nameof(ShowRigId5200CatHint));
        OnPropertyChanged(nameof(ShowRigFt857CatHint));
        OnPropertyChanged(nameof(ShowRigFt991CatHint));
        OnPropertyChanged(nameof(ShowRigFtx1CatHint));
        DownlinkKenwood.RigType = value?.Value ?? RigType.None;
        DownlinkIcomLan.RigType = value?.Value ?? RigType.None;
        OnPropertyChanged(nameof(ShowDownlinkSerialFields));
        OnPropertyChanged(nameof(ShowDownlinkRegion));
        OnPropertyChanged(nameof(ShowRigKenwoodHfHint));
        if (_isSynchronizing || value is null)
            return;

        if (RigSettings.IsKenwoodHfEndpoint(value.Value))
            DownlinkBaudRate = RigSettings.KenwoodHfDefaultBaudRate;

        if (value.Value == RigType.SdrConsole)
            DownlinkBaudRate = RigSettings.SdrConsoleDefaultBaudRate;

        if (value.Value is RigType.YaesuFt817 or RigType.YaesuFt818)
            DownlinkBaudRate = RigSettings.Ft817818DefaultBaudRate;

        if (value.Value == RigType.YaesuFt857)
            DownlinkBaudRate = RigSettings.Ft857DefaultBaudRate;

        if (value.Value is RigType.YaesuFt991 or RigType.YaesuFt991a)
            DownlinkBaudRate = RigSettings.Ft991DefaultBaudRate;

        if (value.Value == RigType.YaesuFtx1)
            DownlinkBaudRate = RigSettings.Ftx1DefaultBaudRate;
        if (RigSettings.IsKenwoodThD7xEndpoint(value.Value))
            DownlinkBaudRate = RigSettings.KenwoodThD7xDefaultBaudRate;

        if (value.Value == RigType.IcomIc705)
        {
            DownlinkBaudRate = RigSettings.Ic705DefaultBaudRate;
            if (ShouldSuggestCivAddress(DownlinkCivAddress))
                DownlinkCivAddress = RigSettings.DefaultCivAddressFor(RigType.IcomIc705);
        }

        if (value.Value == RigType.IcomIc7300)
        {
            DownlinkBaudRate = RigSettings.Ic7300DefaultBaudRate;
            if (ShouldSuggestCivAddress(DownlinkCivAddress))
                DownlinkCivAddress = RigSettings.DefaultCivAddressFor(RigType.IcomIc7300);
        }

        if (value.Value == RigType.IcomIc905)
        {
            DownlinkBaudRate = RigSettings.Ic905DefaultBaudRate;
            if (ShouldSuggestCivAddress(DownlinkCivAddress))
                DownlinkCivAddress = RigSettings.DefaultCivAddressFor(RigType.IcomIc905);
        }

        if (value.Value == RigType.IcomIc7100)
        {
            DownlinkBaudRate = RigSettings.Ic7100DefaultBaudRate;
            if (ShouldSuggestCivAddress(DownlinkCivAddress))
                DownlinkCivAddress = RigSettings.DefaultCivAddressFor(RigType.IcomIc7100);
        }

        if (value.Value == RigType.IcomId5200)
        {
            DownlinkBaudRate = RigSettings.Id5200DefaultBaudRate;
            if (ShouldSuggestCivAddress(DownlinkCivAddress))
                DownlinkCivAddress = RigSettings.DefaultCivAddressFor(RigType.IcomId5200);
        }

        if (RigSettings.IsIc706SeriesEndpoint(value.Value))
            ApplyIc706SeriesDefaults(value.Value, v => DownlinkBaudRate = v, v => DownlinkCivAddress = v, DownlinkCivAddress);

        ApplySatelliteDualDefaults(
            value.Value, v => DownlinkBaudRate = v, v => DownlinkCivAddress = v, DownlinkCivAddress);

        if (value.Value == RigType.SdrRigCtlTcp && DownlinkCatDelayMs < 100)
            DownlinkCatDelayMs = 100;
    }

    partial void OnSelectedUplinkRigTypeChoiceChanged(RigTypeOption? value)
    {
        UplinkFt847.Select(value?.Value, SelectedUplinkComPort);
        UplinkTransverters.RigType = value?.Value ?? RigType.None;
        if (!_isSynchronizing && RigSettings.IsSdrDownlinkEndpoint(value?.Value ?? RigType.None))
        {
            SelectedUplinkRigTypeChoice = RigDualUplinkTypeChoices.First(o => o.Value == RigType.YaesuFt818);
            return;
        }

        OnPropertyChanged(nameof(ShowRigFt817CatHint));
        OnPropertyChanged(nameof(ShowRigFt847CatHint));
        OnPropertyChanged(nameof(ShowRigTs2000CatHint));
        OnPropertyChanged(nameof(ShowRigTs2000SingleOptions));
        OnPropertyChanged(nameof(ShowRigTs790CatHint));
        OnPropertyChanged(nameof(ShowRigTs790SingleOptions));
        OnPropertyChanged(nameof(ShowIc910PowerClass));
        OnPropertyChanged(nameof(ShowIc9700PowerClass));
        OnPropertyChanged(nameof(ShowUplinkCivAddress));
        OnPropertyChanged(nameof(ShowUplinkSerialFields));
        OnPropertyChanged(nameof(ShowUplinkIc705CivHint));
        OnPropertyChanged(nameof(ShowUplinkIc7300CivHint));
        OnPropertyChanged(nameof(ShowUplinkIc905CivHint));
        OnPropertyChanged(nameof(ShowUplinkIc7100CivHint));
        OnPropertyChanged(nameof(ShowUplinkId5200CivHint));
        NotifyIc706SeriesVisibility();
        OnPropertyChanged(nameof(ShowRigIc705CatHint));
        OnPropertyChanged(nameof(ShowRigIc7300CatHint));
        OnPropertyChanged(nameof(ShowRigIc905CatHint));
        OnPropertyChanged(nameof(ShowRigIc7100CatHint));
        OnPropertyChanged(nameof(ShowRigId5200CatHint));
        OnPropertyChanged(nameof(ShowRigFt857CatHint));
        OnPropertyChanged(nameof(ShowRigFt991CatHint));
        OnPropertyChanged(nameof(ShowRigFtx1CatHint));
        UplinkKenwood.RigType = value?.Value ?? RigType.None;
        UplinkIcomLan.RigType = value?.Value ?? RigType.None;
        OnPropertyChanged(nameof(ShowUplinkSerialFields));
        OnPropertyChanged(nameof(ShowRigKenwoodHfHint));
        if (_isSynchronizing || value is null)
            return;

        if (value.Value is RigType.YaesuFt817 or RigType.YaesuFt818)
            UplinkBaudRate = RigSettings.Ft817818DefaultBaudRate;

        if (value.Value == RigType.YaesuFt857)
            UplinkBaudRate = RigSettings.Ft857DefaultBaudRate;

        if (value.Value is RigType.YaesuFt991 or RigType.YaesuFt991a)
            UplinkBaudRate = RigSettings.Ft991DefaultBaudRate;

        if (value.Value == RigType.YaesuFtx1)
            UplinkBaudRate = RigSettings.Ftx1DefaultBaudRate;
        if (RigSettings.IsKenwoodThD7xEndpoint(value.Value))
            UplinkBaudRate = RigSettings.KenwoodThD7xDefaultBaudRate;

        if (value.Value == RigType.IcomIc705)
        {
            UplinkBaudRate = RigSettings.Ic705DefaultBaudRate;
            if (ShouldSuggestCivAddress(UplinkCivAddress))
                UplinkCivAddress = RigSettings.DefaultCivAddressFor(RigType.IcomIc705);
        }

        if (value.Value == RigType.IcomIc7300)
        {
            UplinkBaudRate = RigSettings.Ic7300DefaultBaudRate;
            if (ShouldSuggestCivAddress(UplinkCivAddress))
                UplinkCivAddress = RigSettings.DefaultCivAddressFor(RigType.IcomIc7300);
        }

        if (value.Value == RigType.IcomIc905)
        {
            UplinkBaudRate = RigSettings.Ic905DefaultBaudRate;
            if (ShouldSuggestCivAddress(UplinkCivAddress))
                UplinkCivAddress = RigSettings.DefaultCivAddressFor(RigType.IcomIc905);
        }

        if (value.Value == RigType.IcomIc7100)
        {
            UplinkBaudRate = RigSettings.Ic7100DefaultBaudRate;
            if (ShouldSuggestCivAddress(UplinkCivAddress))
                UplinkCivAddress = RigSettings.DefaultCivAddressFor(RigType.IcomIc7100);
        }

        if (value.Value == RigType.IcomId5200)
        {
            UplinkBaudRate = RigSettings.Id5200DefaultBaudRate;
            if (ShouldSuggestCivAddress(UplinkCivAddress))
                UplinkCivAddress = RigSettings.DefaultCivAddressFor(RigType.IcomId5200);
        }

        if (RigSettings.IsIc706SeriesEndpoint(value.Value))
            ApplyIc706SeriesDefaults(value.Value, v => UplinkBaudRate = v, v => UplinkCivAddress = v, UplinkCivAddress);

        ApplySatelliteDualDefaults(
            value.Value, v => UplinkBaudRate = v, v => UplinkCivAddress = v, UplinkCivAddress);

        if (RigSettings.IsKenwoodHfEndpoint(value.Value))
            UplinkBaudRate = RigSettings.KenwoodHfDefaultBaudRate;
    }

    private static bool ShouldSuggestCivAddress(string? address) =>
        string.IsNullOrWhiteSpace(address)
        || address is "60" or "7C" or "A2" or "A4" or "94" or "AC" or "88" or "B8" or "48" or "4C" or "42" or "58";

    private void NotifyIc706SeriesVisibility()
    {
        OnPropertyChanged(nameof(ShowDownlinkIc706CivHint));
        OnPropertyChanged(nameof(ShowDownlinkIc706MkiiCivHint));
        OnPropertyChanged(nameof(ShowDownlinkIc706MkiiGCivHint));
        OnPropertyChanged(nameof(ShowUplinkIc706CivHint));
        OnPropertyChanged(nameof(ShowUplinkIc706MkiiCivHint));
        OnPropertyChanged(nameof(ShowUplinkIc706MkiiGCivHint));
        OnPropertyChanged(nameof(ShowRigIc706CatHint));
        OnPropertyChanged(nameof(ShowRigIc706MkiiCatHint));
        OnPropertyChanged(nameof(ShowRigIc706MkiiGCatHint));
    }

    private static void ApplySatelliteDualDefaults(
        RigType type,
        Action<int> setBaudRate,
        Action<string> setCivAddress,
        string? currentCivAddress)
    {
        if (!RigSettings.IsSatelliteDualEndpoint(type))
            return;

        setBaudRate(type switch
        {
            RigType.IcomIc9700 => RigSettings.Ic9700DefaultBaudRate,
            RigType.YaesuFt847 or RigType.KenwoodTs2000 => RigSettings.Ft847Ts2000DefaultBaudRate,
            RigType.KenwoodTs790 => RigSettings.Ts790DefaultBaudRate,
            _ => RigSettings.IcomSatelliteDefaultBaudRate
        });

        if (RigSettings.IsIcomSatelliteCivEndpoint(type) && ShouldSuggestCivAddress(currentCivAddress))
            setCivAddress(RigSettings.DefaultCivAddressFor(type));
    }

    private static void ApplyIc706SeriesDefaults(
        RigType type,
        Action<int> setBaudRate,
        Action<string> setCivAddress,
        string? currentCivAddress)
    {
        setBaudRate(RigSettings.Ic706SeriesDefaultBaudRate);
        if (ShouldSuggestCivAddress(currentCivAddress))
            setCivAddress(RigSettings.DefaultCivAddressFor(type));
    }

    internal RigSettings BuildRigSettingsForConflictCheck()
    {
        var rig = new RigSettings
        {
            Enabled = RigEnabled,
            DualRadioEnabled = DualRadioEnabled,
            Type = SelectedRigTypeChoice?.Value ?? RigType.None,
            Port = SelectedRigComPort ?? "",
            Connection = RigIcomLan.Connection,
            Downlink = new RigEndpointSettings
            {
                Type = SelectedDownlinkRigTypeChoice?.Value ?? RigType.YaesuFt817,
                Port = SelectedDownlinkComPort ?? "",
                NetworkHost = DownlinkNetworkHost.Trim(),
                NetworkPort = DownlinkNetworkPort
            },
            Uplink = new RigEndpointSettings
            {
                Type = SelectedUplinkRigTypeChoice?.Value ?? RigType.YaesuFt818,
                Port = SelectedUplinkComPort ?? ""
            }
        };

        DownlinkKenwood.ApplyTo(rig.Downlink);
        UplinkKenwood.ApplyTo(rig.Uplink);
        DownlinkIcomLan.ApplyTo(rig.Downlink);
        UplinkIcomLan.ApplyTo(rig.Uplink);
        RigIcomLan.ApplyTo(rig);
        return rig;
    }

    private void RefreshComPortConflictIfReady()
    {
        if (_isSynchronizing)
            return;
        RefreshComPortConflict();
    }

    private void PushDraftGpsToServiceIfReady()
    {
        if (_isSynchronizing)
            return;
        PushDraftGpsToService();
    }

    private static void CopyGroundStation(GroundStation source, GroundStation target)
    {
        target.DisplayName = source.DisplayName;
        target.Callsign = MaidenheadLocator.NormalizeCallsign(source.Callsign);
        target.LatitudeDeg = source.LatitudeDeg;
        target.LongitudeDeg = source.LongitudeDeg;
        target.AltitudeMetersAsl = source.AltitudeMetersAsl;
        target.GridSquare = NormalizeGridSquare(source.GridSquare);
        target.HorizonMask = source.HorizonMask?.Clone() ?? new HorizonMask();
    }

    private HorizonMask BuildHorizonMaskFromEditor()
    {
        var mask = new HorizonMask();
        foreach (var p in HorizonMaskPoints)
            mask.Points.Add(new HorizonMaskPoint(p.AzimuthDeg, p.ElevationDeg));
        mask.Normalize();
        return mask;
    }

    private static string NormalizeGridSquare(string? value) =>
        MaidenheadLocator.NormalizeGrids(value);

    private void SyncGridFromDraftLatLon()
    {
        _draft.LatitudeDeg = LatitudeDeg;
        _draft.LongitudeDeg = LongitudeDeg;
        _draft.GridSquare = NormalizeGridSquare(MaidenheadGrid.FromLatLon(LatitudeDeg, LongitudeDeg));
        var updated = _draft.GridSquare;
        if (!string.Equals(GridSquare, updated, StringComparison.Ordinal))
            GridSquare = updated;
    }

    partial void OnDisplayNameChanged(string value)
    {
        if (_isSynchronizing)
            return;

        _draft.DisplayName = value;
    }

    partial void OnCallsignChanged(string value)
    {
        if (_isSynchronizing)
            return;

        var normalized = MaidenheadLocator.NormalizeCallsign(value);
        if (!string.Equals(normalized, value, StringComparison.Ordinal))
        {
            _isSynchronizing = true;
            try
            {
                Callsign = normalized;
            }
            finally
            {
                _isSynchronizing = false;
            }
            return;
        }

        _draft.Callsign = normalized;
    }

    partial void OnLatitudeDegChanged(double value)
    {
        if (_isSynchronizing)
            return;

        _isSynchronizing = true;
        try
        {
            SyncGridFromDraftLatLon();
        }
        finally
        {
            _isSynchronizing = false;
        }
    }

    partial void OnLongitudeDegChanged(double value)
    {
        if (_isSynchronizing)
            return;

        _isSynchronizing = true;
        try
        {
            SyncGridFromDraftLatLon();
        }
        finally
        {
            _isSynchronizing = false;
        }

        if (MapCentreMode == MapCentreMode.Station)
            PushMapCentrePreview();
    }

    partial void OnSelectedThemeOptionChanged(ThemeOption? value)
    {
        if (_isSynchronizing || value is null)
            return;

        if (ThemePreference != value.Value)
            ThemePreference = value.Value;
    }

    partial void OnThemePreferenceChanged(AppThemePreference value)
    {
        if (_isSynchronizing)
            return;

        AppThemeManager.Apply(value);
        var option = ThemeOptions.FirstOrDefault(o => o.Value == value);
        if (option is not null && !ReferenceEquals(SelectedThemeOption, option))
            SelectedThemeOption = option;
    }

    partial void OnSelectedUiScaleOptionChanged(UiScaleOption? value)
    {
        if (_isSynchronizing || value is null)
            return;

        if (UiScalePercent != value.Percent)
            UiScalePercent = value.Percent;
    }

    partial void OnUiScalePercentChanged(int value)
    {
        if (_isSynchronizing)
            return;

        var clamped = UiScale.ClampPercent(value);
        if (clamped != value)
        {
            UiScalePercent = clamped;
            return;
        }

        UiScaleManager.Apply(clamped);
        var option = UiScaleOptions.FirstOrDefault(o => o.Percent == clamped);
        if (option is not null && !ReferenceEquals(SelectedUiScaleOption, option))
            SelectedUiScaleOption = option;
    }

    partial void OnShowFootprintMotionArrowsChanged(bool value)
    {
        if (_isSynchronizing)
            return;

        if (App.MainWindow?.DataContext is MainViewModel main)
            main.ShowFootprintMotionArrows = value;
    }

    partial void OnFootprintFillOpacityPercentChanged(int value)
    {
        var clamped = FootprintAppearance.ClampOpacityPercent(value);
        if (clamped != value)
        {
            FootprintFillOpacityPercent = clamped;
            return;
        }

        PreviewFootprintAppearance();
    }

    partial void OnFootprintRingOpacityPercentChanged(int value)
    {
        var clamped = FootprintAppearance.ClampOpacityPercent(value);
        if (clamped != value)
        {
            FootprintRingOpacityPercent = clamped;
            return;
        }

        PreviewFootprintAppearance();
    }

    partial void OnFootprintUseCustomOutlineColourChanged(bool value) => PreviewFootprintAppearance();

    partial void OnFootprintOutlineColourChanged(Color value) => PreviewFootprintAppearance();

    private void PreviewFootprintAppearance()
    {
        if (_isSynchronizing)
            return;

        if (App.MainWindow?.DataContext is not MainViewModel main)
            return;

        main.FootprintFillOpacityPercent = FootprintAppearance.ClampOpacityPercent(FootprintFillOpacityPercent);
        main.FootprintRingOpacityPercent = FootprintAppearance.ClampOpacityPercent(FootprintRingOpacityPercent);
        main.FootprintUseCustomOutlineColour = FootprintUseCustomOutlineColour;
        main.FootprintOutlineColour = FootprintAppearance.NormalizeOutlineColour(
            $"#{FootprintOutlineColour.R:X2}{FootprintOutlineColour.G:X2}{FootprintOutlineColour.B:X2}");
    }

    private static Color ParseFootprintOutlineColour(string? hex)
    {
        if (!FootprintAppearance.TryParseOutlineRgb(hex, out var r, out var g, out var b))
            return Colors.White;

        return Color.FromRgb(r, g, b);
    }

    partial void OnShowGreylineOverlayChanged(bool value)
    {
        if (_isSynchronizing)
            return;

        if (App.MainWindow?.DataContext is MainViewModel main)
            main.ShowGreylineOverlay = value;
    }

    partial void OnShowMultiTrackOverlayChanged(bool value)
    {
        if (_isSynchronizing)
            return;

        if (App.MainWindow?.DataContext is MainViewModel main)
            main.ShowMultiTrackOverlay = value;
    }

    partial void OnSelectedMapBasemapStyleOptionChanged(MapBasemapStyleOption? value)
    {
        if (_isSynchronizing || value is null)
            return;

        MapBasemapStyle = value.Value;
    }

    partial void OnMapBasemapStyleChanged(MapBasemapStyle value)
    {
        var style = MapBasemapAssets.Normalise(value);
        var option = MapBasemapStyleOptions.FirstOrDefault(o => o.Value == style);
        if (option is not null && !ReferenceEquals(SelectedMapBasemapStyleOption, option))
            SelectedMapBasemapStyleOption = option;

        if (_isSynchronizing)
            return;

        if (App.MainWindow?.DataContext is MainViewModel main)
            main.MapBasemapStyle = style;
    }

    partial void OnSelectedMapCentreModeOptionChanged(MapCentreModeOption? value)
    {
        if (_isSynchronizing || value is null)
            return;

        MapCentreMode = value.Value;
    }

    partial void OnMapCentreModeChanged(MapCentreMode value)
    {
        var option = MapCentreModeOptions.FirstOrDefault(o => o.Value == value);
        if (option is not null && !ReferenceEquals(SelectedMapCentreModeOption, option))
            SelectedMapCentreModeOption = option;

        PushMapCentrePreview();
    }

    partial void OnMapCentreLongitudeDegChanged(double value)
    {
        PushMapCentrePreview();
    }

    public bool IsCustomMapCentreLongitudeEnabled => MapCentreMode == MapCentreMode.Custom;

    private void PushMapCentrePreview()
    {
        if (_isSynchronizing)
            return;

        if (App.MainWindow?.DataContext is MainViewModel main)
            main.PreviewMapCentre(MapCentreMode, MapCentreLongitudeDeg, LongitudeDeg);
    }

    public int ClockFormatIndex
    {
        get => Use24HourClock ? 1 : 0;
        set
        {
            if (value is not (0 or 1) || Use24HourClock == (value == 1))
                return;

            Use24HourClock = value == 1;
        }
    }

    partial void OnUse24HourClockChanged(bool value)
    {
        if (_isSynchronizing)
            return;

        _settings.Current.Use24HourClock = value;
        if (App.MainWindow?.DataContext is MainViewModel main)
            main.ApplyClockFormatFromSettings();
    }

    public int TimeDisplayIndex
    {
        get => DisplayTimesInUtc ? 1 : 0;
        set
        {
            if (value is not (0 or 1) || DisplayTimesInUtc == (value == 1))
                return;

            DisplayTimesInUtc = value == 1;
        }
    }

    partial void OnDisplayTimesInUtcChanged(bool value)
    {
        if (_isSynchronizing)
            return;

        _settings.Current.DisplayTimesInUtc = value;
        if (App.MainWindow?.DataContext is MainViewModel main)
            main.ApplyClockFormatFromSettings();
    }

    partial void OnGridSquareChanged(string value)
    {
        if (_isSynchronizing)
            return;

        var normalized = NormalizeGridSquare(value);
        if (!string.Equals(value, normalized, StringComparison.Ordinal))
        {
            _isSynchronizing = true;
            try
            {
                GridSquare = normalized;
            }
            finally
            {
                _isSynchronizing = false;
            }

            return;
        }

        if (string.IsNullOrWhiteSpace(normalized))
            return;

        _isSynchronizing = true;
        try
        {
            _draft.GridSquare = normalized;
            if (normalized.Contains(',', StringComparison.Ordinal) || normalized.Length < 4)
                return;

            var (lat, lon) = MaidenheadGrid.ToLatLonCenter(_draft.GridSquare);
            _draft.LatitudeDeg = lat;
            _draft.LongitudeDeg = lon;
            if (!LatitudeDeg.Equals(lat))
                LatitudeDeg = lat;
            if (!LongitudeDeg.Equals(lon))
                LongitudeDeg = lon;
        }
        catch
        {
            // invalid grid square
        }
        finally
        {
            _isSynchronizing = false;
        }

        if (MapCentreMode == MapCentreMode.Station)
            PushMapCentrePreview();
    }
}

public sealed record ThemeOption(AppThemePreference Value, string Label);

public sealed record UiScaleOption(int Percent, string Label);

public sealed record MapCentreModeOption(MapCentreMode Value, string Label);

public sealed record MapBasemapStyleOption(MapBasemapStyle Value, string Label);

public sealed record TleSourceOption(TleSourceMode Mode, string Label);

public sealed record TleAutoUpdateOption(TleAutoUpdateMode Mode, string Label);

public sealed record RotatorTypeOption(RotatorType Value, string Label);

public sealed record ProsistelProtocolOption(ProsistelProtocol Value, string Label);

public sealed record RotatorTransportOption(RotatorTransportKind Value, string Label);

public sealed record GpsConnectionOption(GpsConnectionKind Value, string Label);

public sealed record RotatorAzimuthOption(RotatorAzimuthRange Value, string Label);

public sealed record RotatorElevationOption(RotatorElevationRange Value, string Label);

public sealed record RigTypeOption(RigType Value, string Label);

public sealed record Ic910PowerClassOption(Ic910PowerClass Value, string Label);

public sealed record Ic9700PowerClassOption(Ic9700PowerClass Value, string Label);

public sealed record FlexDiscoveredRadioOption(FlexDiscoveredRadio Radio, string Label);

public sealed record FlexAntennaPortOption(string Token, string Label);

public sealed record RigRegionOption(RigRegion Value, string Label);

public sealed record RecordingDeviceOption(string Id, string DisplayName);

public sealed record RecordingFormatOption(RecordingFormatPreset Value, string Label);

public sealed record RecordingContainerOption(RecordingContainerFormat Value, string Label);

public sealed record CloudlogLogbookOption(string PublicSlug, string LogbookName, string? AccessLevel)
{
    public string DisplayName => string.IsNullOrWhiteSpace(AccessLevel)
        ? LogbookName
        : $"{LogbookName} ({AccessLevel})";

    public static CloudlogLogbookOption From(CloudlogLogbookInfo info) =>
        new(info.PublicSlug, info.LogbookName, info.AccessLevel);
}
