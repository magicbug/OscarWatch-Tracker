using OscarWatch.Core.Ft4;

namespace OscarWatch.Core.Models;

public sealed class AppSettings
{
    public GroundStation GroundStation { get; set; } = new();
    public string ActiveStationId { get; set; } = "";
    public List<StationProfile> SavedStations { get; set; } = [];
    public List<string> EnabledSatelliteNames { get; set; } = ["ISS", "SO-50", "AO-91"];
    /// <summary>Catalogue IDs (NORAD / Alpha-5) for enabled satellites. Preferred over names when present.</summary>
    public List<string> EnabledSatelliteNoradIds { get; set; } = ["25544", "27607", "43017"];
    public double MinimumElevationDeg { get; set; } = 5.0;
    /// <summary>Lookahead for the main-window upcoming passes list and the pass elevation timeline.</summary>
    public int PassPredictionHours { get; set; } = 48;
    /// <summary>Moon and EME settings, including whether the Moon's rise and set join the upcoming passes.</summary>
    public EmeSettings Eme { get; set; } = new();
    /// <summary>
    /// Minimum length for the main-window upcoming passes list.
    /// 0 means no extra duration filter beyond elevation and the horizon mask.
    /// Independent of <see cref="PassFilterMinDurationMinutes"/>.
    /// </summary>
    public int UpcomingPassesMinDurationMinutes { get; set; }
    /// <summary>Minimum pass length saved for the pass planner. Not used by the main-window list.</summary>
    public int PassFilterMinDurationMinutes { get; set; } = 2;
    /// <summary>Lookahead saved for the pass planner. Not used by the main-window list.</summary>
    public int PassPlannerPredictionHours { get; set; } = 48;
    /// <summary>
    /// Minimum elevation saved for the pass planner.
    /// When null, the planner opens with <see cref="MinimumElevationDeg"/> until the operator saves planner filters.
    /// </summary>
    public double? PassPlannerMinElevationDeg { get; set; }
    /// <summary>When true, main UI times (status clock, sidebar passes, hams.at, sunlight) use UTC; otherwise local time.</summary>
    public bool DisplayTimesInUtc { get; set; }

    /// <summary>When true, pass planner and mutual pass dialogues use UTC; otherwise local. Independent of <see cref="DisplayTimesInUtc"/>.</summary>
    public bool PassPlannerUseUtcTime { get; set; }
    /// <summary>When true, UI times use 24-hour clock; otherwise 12-hour with AM/PM per culture.</summary>
    public bool Use24HourClock { get; set; }
    public int TleStaleHours { get; set; } = 6;
    /// <summary>Warn when a satellite's orbital element set is at least this many days old (see <see cref="ElementAgeWarning"/>).</summary>
    public int ElementAgeWarningDays { get; set; } = ElementAgeWarning.DefaultDays;
    public TleSourceSettings TleSource { get; set; } = new();
    public TleAutoUpdateMode TleAutoUpdate { get; set; } = TleAutoUpdateMode.OnStartup;
    /// <summary>On startup, check oscarwatch.org for new transponder database entries.</summary>
    public bool TransponderDatabaseCheckOnStartup { get; set; } = true;
    /// <summary>On startup and every 24 hours while running, check GitHub for a newer release.</summary>
    public bool AppUpdateCheckEnabled { get; set; } = true;
    /// <summary>Release tag the user skipped; suppresses automatic update prompts only.</summary>
    public string DismissedAppUpdateTag { get; set; } = "";
    /// <summary>True once the first-run setup wizard has been completed or skipped.</summary>
    public bool SetupWizardCompleted { get; set; }
    public AppThemePreference Theme { get; set; } = AppThemePreference.System;
    /// <summary>Whole-window UI scale as a percent. Allowed values are 80, 90, 100, 110, 125 and 150.</summary>
    public int UiScalePercent { get; set; } = UiScale.DefaultPercent;
    /// <summary>UI language code: <c>en-GB</c>, <c>ja</c>, <c>pt-BR</c>, <c>zh-CN</c>, <c>es</c>, <c>th</c>, <c>id</c>, <c>ru</c>, or <c>de</c>. Legacy <c>en</c> is treated as <c>en-GB</c>.</summary>
    public string UiLanguage { get; set; } = "en-GB";
    /// <summary>Show ground-track direction arrows inside satellite footprints on the world map.</summary>
    public bool ShowFootprintMotionArrows { get; set; } = true;
    /// <summary>Satellite footprint fill opacity on the world map, 0–100. Default matches the previous fixed alpha.</summary>
    public int FootprintFillOpacityPercent { get; set; } = FootprintAppearance.DefaultFillOpacityPercent;
    /// <summary>Satellite footprint ring opacity on the world map, 0–100. Default matches the previous fixed alpha.</summary>
    public int FootprintRingOpacityPercent { get; set; } = FootprintAppearance.DefaultRingOpacityPercent;
    /// <summary>When true, every satellite footprint ring uses <see cref="FootprintOutlineColour"/>.</summary>
    public bool FootprintUseCustomOutlineColour { get; set; }
    /// <summary>Custom footprint outline colour as <c>#RRGGBB</c>. Used only when <see cref="FootprintUseCustomOutlineColour"/> is true.</summary>
    public string FootprintOutlineColour { get; set; } = FootprintAppearance.DefaultOutlineColour;
    /// <summary>Show day/night greyline shading on the world map.</summary>
    public bool ShowGreylineOverlay { get; set; }
    /// <summary>Show a faded next-orbit ground track for the focused satellite on the world map.</summary>
    public bool ShowMultiTrackOverlay { get; set; } = true;
    /// <summary>How the world map chooses its centre longitude.</summary>
    public MapCentreMode MapCentreMode { get; set; } = MapCentreMode.Greenwich;
    /// <summary>Centre longitude when <see cref="MapCentreMode"/> is <see cref="MapCentreMode.Custom"/> (−180…180).</summary>
    public double MapCentreLongitudeDeg { get; set; }
    /// <summary>Blue Marble satellite imagery, or a political map of countries and borders.</summary>
    public MapBasemapStyle MapBasemapStyle { get; set; } = MapBasemapStyle.BlueMarble;
    public VoiceAnnouncementSettings VoiceAnnouncements { get; set; } = new();
    /// <summary>Lead time and sound/alert options for scheduled upcoming passes.</summary>
    public PassScheduleSettings PassSchedule { get; set; } = new();
    /// <summary>Passes marked Scheduled on the upcoming list (NORAD id + AOS UTC).</summary>
    public List<ScheduledPassEntry> ScheduledPasses { get; set; } = [];
    /// <summary>
    /// NORAD ids starred for Auto tracking. Empty means Auto follows every satellite in the upcoming list.
    /// </summary>
    public List<string> AutoPassNoradIds { get; set; } = [];
    /// <summary>When true, Auto tracking on the upcoming passes list is on.</summary>
    public bool AutoPassTrackingEnabled { get; set; }
    public Dictionary<string, SatelliteFrequencySelection> FrequencySelections { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public double FrequencyOverlayX { get; set; } = 12;
    public double FrequencyOverlayY { get; set; } = 12;
    public bool FrequencyOverlayCollapsed { get; set; }
    /// <summary>When true, the frequency panel draws the linear-transponder passband diagram.</summary>
    public bool ShowFrequencyPassband { get; set; } = true;
    public string RemoteStationGridSquare { get; set; } = "";
    public double DxOverlayX { get; set; } = 12;
    public double DxOverlayY { get; set; } = 56;
    public bool DxOverlayCollapsed { get; set; } = true;
    /// <summary>Whether the sidebar sky plot expander is open.</summary>
    public bool SkyPlotExpanded { get; set; } = true;
    /// <summary>Whether the sidebar upcoming passes expander is open.</summary>
    public bool PassesExpanded { get; set; } = true;
    /// <summary>When true, the upcoming passes list is in a floating window instead of the sidebar.</summary>
    public bool IsPassesDetached { get; set; }
    /// <summary>Floating upcoming passes window width.</summary>
    public int? PassesDetachedWindowWidth { get; set; }
    /// <summary>Floating upcoming passes window height.</summary>
    public int? PassesDetachedWindowHeight { get; set; }
    /// <summary>Floating upcoming passes window X position.</summary>
    public int? PassesDetachedWindowX { get; set; }
    /// <summary>Floating upcoming passes window Y position.</summary>
    public int? PassesDetachedWindowY { get; set; }
    /// <summary>Whether the pass elevation timeline panel below the map is expanded.</summary>
    public bool IsTimelineExpanded { get; set; } = true;
    /// <summary>When true, the pass elevation timeline is in a floating window instead of the docked panel.</summary>
    public bool IsTimelineDetached { get; set; }
    /// <summary>Lookahead duration in minutes for the pass elevation timeline (30–360). Updated by mouse-wheel zoom on the chart.</summary>
    public int TimelineWindowMinutes { get; set; } = TimelineWindowLimits.DefaultMinutes;
    /// <summary>Height in pixels of the pass elevation timeline when expanded.</summary>
    public int TimelinePanelHeightPx { get; set; } = 110;
    /// <summary>Floating pass elevation timeline window width.</summary>
    public int? TimelineDetachedWindowWidth { get; set; }
    /// <summary>Floating pass elevation timeline window height.</summary>
    public int? TimelineDetachedWindowHeight { get; set; }
    /// <summary>Floating pass elevation timeline window X position.</summary>
    public int? TimelineDetachedWindowX { get; set; }
    /// <summary>Floating pass elevation timeline window Y position.</summary>
    public int? TimelineDetachedWindowY { get; set; }
    /// <summary>Whether the sidebar hams.at roves expander is open.</summary>
    public bool HamsAtRovesExpanded { get; set; } = true;
    /// <summary>When true, the upcoming roves list is in a floating window instead of the sidebar.</summary>
    public bool IsRovesDetached { get; set; }
    /// <summary>Floating upcoming roves window width.</summary>
    public int? RovesDetachedWindowWidth { get; set; }
    /// <summary>Floating upcoming roves window height.</summary>
    public int? RovesDetachedWindowHeight { get; set; }
    /// <summary>Floating upcoming roves window X position.</summary>
    public int? RovesDetachedWindowX { get; set; }
    /// <summary>Floating upcoming roves window Y position.</summary>
    public int? RovesDetachedWindowY { get; set; }
    /// <summary>Height in pixels of the hams.at roves list when expanded.</summary>
    public int HamsAtRovesPanelHeightPx { get; set; } = 180;
    public int? MainWindowWidth { get; set; }
    public int? MainWindowHeight { get; set; }
    public int? MainWindowX { get; set; }
    public int? MainWindowY { get; set; }
    public bool MainWindowMaximized { get; set; }
    public HamsAtSettings HamsAt { get; set; } = new();
    public SatelliteStatusSettings SatelliteStatus { get; set; } = new();
    public RotatorSettings Rotator { get; set; } = new();
    public GpsSettings Gps { get; set; } = new();
    public RigSettings Rig { get; set; } = new();
    public CloudlogSettings Cloudlog { get; set; } = new();
    public QrzSettings Qrz { get; set; } = new();
    public HamQthSettings HamQth { get; set; } = new();
    public SatelliteLinkSettings SatelliteLink { get; set; } = new();
    /// <summary>Optional authenticated Remote Link WebSocket. Off by default.</summary>
    public RemoteLinkSettings RemoteLink { get; set; } = new();
    /// <summary>Radio audio and PTT for Remote Link voice. Off by default.</summary>
    public RemoteVoiceSettings RemoteVoice { get; set; } = new();
    /// <summary>Optional WSJT-X UDP feed of newly logged contacts. Edited from Logbook Settings.</summary>
    public WsjtxUdpSettings WsjtxUdp { get; set; } = new();
    /// <summary>Optional DXKeeper TCP feed of newly logged contacts. Edited from Logbook Settings.</summary>
    public DxKeeperSettings DxKeeper { get; set; } = new();
    /// <summary>Optional N3FJP TCP feed of newly logged contacts. Edited from Logbook Settings.</summary>
    public N3fjpSettings N3fjp { get; set; } = new();
    public PassRecordingSettings PassRecording { get; set; } = new();
    public Ft4Settings Ft4 { get; set; } = new();
    public OscarWatch.Core.Sstv.SstvSettings Sstv { get; set; } = new();
    public OscarWatch.Core.Ssdv.SsdvSettings Ssdv { get; set; } = new();
    public OscarWatch.Core.CwDecode.CwDecodeSettings CwDecoder { get; set; } = new();
    public OscarWatch.Core.Terminal.TerminalSettings Terminal { get; set; } = new();
    public QsoLogbookSettings QsoLogbook { get; set; } = new();
    /// <summary>Transponder conflicts the user confirmed keeping locally instead of the published version.</summary>
    public List<TransponderConflictAcknowledgment> TransponderConflictAcknowledgments { get; set; } = [];
}
