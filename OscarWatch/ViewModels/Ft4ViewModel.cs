using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Threading;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OscarWatch.Controls;
using OscarWatch.Core.Display;
using OscarWatch.Core.Ft4;
using OscarWatch.Core.Hardware;
using OscarWatch.Core.Services;
using OscarWatch.Ft4;
using OscarWatch.Localization;
using OscarWatch.Rotator;
using Serilog;

namespace OscarWatch.ViewModels;

/// <summary>FT4 modem window: decode list, TX controls, and Doppler status.</summary>
public partial class Ft4ViewModel : ViewModelBase, IDisposable
{
    private static readonly ILogger Log = Serilog.Log.ForContext<Ft4ViewModel>();

    private readonly ISettingsService _settings;
    private readonly FrequencyOverlayViewModel _frequencyOverlay;
    private readonly ILiveTrackerSnapshotProvider _tracker;
    private readonly ILocalizationService _l;
    private readonly Ft4ModemService _modem;
    private readonly IQsoLogbookRepository _logbook;
    private readonly IActiveLogbookService _activeLogbook;
    private readonly DispatcherTimer _uiTimer;
    private int _waterfallTicksSinceRow;
    private bool _disposed;
    private bool _loadingDevices;
    private bool _loadingEchoCalibration;
    private bool _windowOpen;
    private IReadOnlySet<string> _workedCalls = new HashSet<string>(StringComparer.Ordinal);
    private IReadOnlySet<string> _workedGridFields = new HashSet<string>(StringComparer.Ordinal);
    private IReadOnlySet<string>? _workedOnThisSatellite;
    private int _workedSetsGeneration;
    private string _workedSetsScope = "";
    private readonly HashSet<string> _finishedPartners = new(StringComparer.Ordinal);
    private readonly IAlertSoundService _alertSound;
    private readonly Ft4CallAlert _callAlert = new();
    private string? _callAlertPartner;
    private string? _highlightPartner;
    private Ft4PounceTarget? _highlightPounce;

    public Ft4ViewModel(
        ISettingsService settings,
        FrequencyOverlayViewModel frequencyOverlay,
        ILiveTrackerSnapshotProvider tracker,
        ILocalizationService localization,
        Ft4ModemService modem,
        IQsoLogbookRepository logbook,
        IActiveLogbookService activeLogbook,
        IAlertSoundService alertSound)
    {
        _settings = settings;
        _frequencyOverlay = frequencyOverlay;
        _tracker = tracker;
        _l = localization;
        _modem = modem;
        _logbook = logbook;
        _activeLogbook = activeLogbook;
        _alertSound = alertSound;

        PttMethodOptions =
        [
            new PttMethodOption(PttMethod.Vox, _l.Get("Ft4.Ptt.Vox")),
            new PttMethodOption(PttMethod.Cat, _l.Get("Ft4.Ptt.Cat")),
            new PttMethodOption(PttMethod.CatPortHandshake, _l.Get("Ft4.Ptt.CatPortHandshake")),
            new PttMethodOption(PttMethod.SeparateComPort, _l.Get("Ft4.Ptt.SeparateComPort")),
            new PttMethodOption(PttMethod.Manual, _l.Get("Ft4.Ptt.Manual")),
        ];

        PttLineOptions =
        [
            new PttLineOption(PttLine.Rts, _l.Get("Ft4.Ptt.Rts")),
            new PttLineOption(PttLine.Dtr, _l.Get("Ft4.Ptt.Dtr")),
        ];

        WaterfallSpeedOptions =
        [
            new Ft4WaterfallSpeedOption(
                Ft4Settings.SlowWaterfallSpeed,
                WaterfallSpeedLabel("Ft4.WaterfallSpeed.Slow", Ft4Settings.SlowWaterfallSpeed)),
            new Ft4WaterfallSpeedOption(
                Ft4Settings.MediumWaterfallSpeed,
                WaterfallSpeedLabel("Ft4.WaterfallSpeed.Medium", Ft4Settings.MediumWaterfallSpeed)),
            new Ft4WaterfallSpeedOption(
                Ft4Settings.FastWaterfallSpeed,
                WaterfallSpeedLabel("Ft4.WaterfallSpeed.Fast", Ft4Settings.FastWaterfallSpeed)),
        ];

        DecodeLayoutOptions =
        [
            new Ft4DecodeLayoutOption(Ft4DecodeLayout.Basic, _l.Get("Ft4.DecodeLayout.Basic")),
            new Ft4DecodeLayoutOption(Ft4DecodeLayout.Advanced, _l.Get("Ft4.DecodeLayout.Advanced")),
        ];

        CqModifierOptions =
        [
            new Ft4CqModifierOption("", _l.Get("Ft4.CqModifier.None")),
            .. CqModifierPresets.Select(w => new Ft4CqModifierOption(w, w)),
            new Ft4CqModifierOption(null, _l.Get("Ft4.CqModifier.Custom")),
        ];

        var ft4 = _settings.Current.Ft4;
        var savedWord = ft4.CqModifier;
        _selectedCqModifier = CqModifierOptions.FirstOrDefault(o => o.Word == savedWord)
            ?? CqModifierOptions[^1];
        _customCqModifier = _selectedCqModifier.IsCustom ? savedWord : "";
        _skipRrr = ft4.SkipRrr;
        _apEnabled = ft4.ApEnabled;
        _txAudioHz = Math.Clamp(ft4.TxAudioHz, 200, 3000);
        _rxAudioHz = _txAudioHz;
        _txLevel = Math.Clamp(ft4.TxLevel, 0.05, 1.0);
        _holdTxFrequency = ft4.HoldTxFrequency;
        _autoReply = ft4.AutoReply;
        _callAlertSoundEnabled = ft4.CallAlertSoundEnabled;
        foreach (var call in Ft4BlockedCallsigns.Clean(ft4.BlockedCallsigns))
            BlockedCallsigns.Add(call);
        _autoLowerRfPower = ft4.AutoLowerRfPower;
        _audioDopplerTx = ft4.AudioDopplerTx;
        _audioDopplerRx = ft4.AudioDopplerRx;
        _parallelTxEchoDecode = ft4.ParallelTxEchoDecode;
        _saveSlotAudio = ft4.SaveSlotAudio;
        _showDtWsjtxConvention = ft4.ShowDtWsjtxConvention;
        _showSlotDividers = ft4.ShowSlotDividers;
        _newestDecodesAtBottom = ft4.NewestDecodesAtBottom;
        _workedLookupActiveLogbookOnly = _settings.Current.QsoLogbook.WorkedLookupActiveLogbookOnly;
        _useActiveLogbookStationIdentity = ft4.UseActiveLogbookStationIdentity;
        _txWatchdogMinutes = Ft4TxWatchdog.ClampMinutes(ft4.TxWatchdogMinutes);
        _pskReporterEnabled = ft4.PskReporterEnabled;
        _oscarWatchSpotsTokenAvailable = Ft4OscarWatchSpots.HasApiToken(_settings.Current.SatelliteStatus.ApiToken);
        _oscarWatchSpotsEnabled = ft4.OscarWatchSpotsEnabled && _oscarWatchSpotsTokenAvailable;
        if (ft4.OscarWatchSpotsEnabled && !_oscarWatchSpotsTokenAvailable)
        {
            ft4.OscarWatchSpotsEnabled = false;
            _settings.RequestSave();
        }
        _modem.RxAudioHz = _rxAudioHz;
        _pttLeadMs = Math.Clamp(ft4.PttLeadMs, 0, 2000);
        _pttTailMs = Math.Clamp(ft4.PttTailMs, 0, 2000);
        _decodeFontSize = Math.Clamp(ft4.DecodeFontSize, 10, 28);
        _selectedDecodeLayout = DecodeLayoutOptions.FirstOrDefault(o => o.Value == ft4.DecodeLayout)
            ?? DecodeLayoutOptions[0];
        _waterfallRangeDb = Ft4Settings.ClampWaterfallRangeDb(ft4.WaterfallRangeDb);
        _waterfallFlatten = ft4.WaterfallFlatten;
        _waterfallSlotLines = ft4.WaterfallSlotLines;
        var waterfallSpeed = Ft4Settings.ClampWaterfallSpeed(ft4.WaterfallSpeed);
        if (waterfallSpeed != ft4.WaterfallSpeed)
        {
            ft4.WaterfallSpeed = waterfallSpeed;
            _settings.RequestSave();
        }

        _selectedWaterfallSpeed = WaterfallSpeedOptions.First(o => o.Value == waterfallSpeed);
        _waterfallTicksSinceRow = Ft4Settings.WaterfallTicksPerRow(waterfallSpeed) - 1;
        _callingMeColour = Ft4DecodeHighlight.NormalizeColour(ft4.CallingMeColour)
            ?? Ft4DecodeHighlight.DefaultCallingMeColour;
        _replyingColour = Ft4DecodeHighlight.NormalizeColour(ft4.ReplyingColour)
            ?? Ft4DecodeHighlight.DefaultReplyingColour;
        _newCallColour = Ft4DecodeHighlight.NormalizeColour(ft4.NewCallColour)
            ?? Ft4DecodeHighlight.DefaultNewCallColour;
        _newOnSatelliteColour = Ft4DecodeHighlight.NormalizeColour(ft4.NewOnSatelliteColour)
            ?? Ft4DecodeHighlight.DefaultNewOnSatelliteColour;
        _newGridColour = Ft4DecodeHighlight.NormalizeColour(ft4.NewGridColour)
            ?? Ft4DecodeHighlight.DefaultNewGridColour;
        _cqColour = Ft4DecodeHighlight.NormalizeColour(ft4.CqColour)
            ?? Ft4DecodeHighlight.DefaultCqColour;
        _callingMeTextColour = Ft4DecodeHighlight.NormalizeColour(ft4.CallingMeTextColour) ?? "";
        _replyingTextColour = Ft4DecodeHighlight.NormalizeColour(ft4.ReplyingTextColour) ?? "";
        _newCallTextColour = Ft4DecodeHighlight.NormalizeColour(ft4.NewCallTextColour) ?? "";
        _newOnSatelliteTextColour = Ft4DecodeHighlight.NormalizeColour(ft4.NewOnSatelliteTextColour) ?? "";
        _newGridTextColour = Ft4DecodeHighlight.NormalizeColour(ft4.NewGridTextColour) ?? "";
        _cqTextColour = Ft4DecodeHighlight.NormalizeColour(ft4.CqTextColour) ?? "";
        _txTextColour = Ft4DecodeHighlight.NormalizeColour(ft4.TxTextColour)
            ?? Ft4DecodeHighlight.DefaultTxTextColour;
        _preferEvenSlot = false;
        _pttInvert = ft4.PttInvert;
        _selectedPttMethod = PttMethodOptions.FirstOrDefault(o => o.Value == ft4.PttMethod)
            ?? PttMethodOptions[0];
        _selectedPttLine = PttLineOptions.FirstOrDefault(o => o.Value == ft4.PttLine)
            ?? PttLineOptions[0];
        _separatePttPort = ft4.SeparatePttPort ?? "";

        StatusLine = _l.Get("Ft4.Status.Idle");
        _pounceCheckLabel = _l.Get("Ft4.Pounce");
        WaterfallStatusText = _l.Get("Ft4.Waterfall.Unavailable");
        SlotClockText = "-";
        DopplerUplinkText = "-";
        DopplerDownlinkText = "-";
        RefreshEchoTrimReadout();

        RefreshAudioDevices();
        RefreshPttPorts();

        _modem.SetManualPromptHandler(SetManualPttPrompt);
        _modem.Changed += OnModemChanged;
        ((INotifyCollectionChanged)_modem.Decodes).CollectionChanged += OnDecodesChanged;
        _logbook.QsosChanged += OnLogbookQsosChanged;
        _activeLogbook.Changed += OnActiveLogbookChanged;
        _ = RefreshWorkedSetsAsync();

        _uiTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(Ft4Settings.WaterfallUiTickMs) };
        _uiTimer.Tick += (_, _) => RefreshUiTick();
        SlotPeriodLabel = _l.Get("Ft4.Slot.Rx");
        SlotProgressText = "0%";

        var stationGap = Ft4StationIdentity.Gap(StationCallsign, StationGrid);
        if (stationGap != Ft4StationGap.None)
            ShowStationSetup(stationGap);
    }

    public ObservableCollection<Ft4DecodeRowViewModel> Decodes { get; } = [];

    /// <summary>
    /// The same rows as <see cref="Decodes"/>, limited to calls to this station and its own sends.
    /// Shown in the second column of the advanced layout.
    /// </summary>
    public ObservableCollection<Ft4DecodeRowViewModel> CallsToMe { get; } = [];

    public ObservableCollection<Ft4AudioDeviceOption> InputDeviceOptions { get; } = [];

    public ObservableCollection<Ft4AudioDeviceOption> OutputDeviceOptions { get; } = [];

    public ObservableCollection<string> PttPortOptions { get; } = [];

    public ObservableCollection<EchoCalibrationListItem> EchoCalibrationEntries { get; } = [];

    /// <summary>Callsigns that are not answered automatically while calling CQ.</summary>
    public ObservableCollection<string> BlockedCallsigns { get; } = [];

    public IReadOnlyList<PttMethodOption> PttMethodOptions { get; }

    public IReadOnlyList<PttLineOption> PttLineOptions { get; }

    public IReadOnlyList<Ft4WaterfallSpeedOption> WaterfallSpeedOptions { get; }

    public IReadOnlyList<Ft4DecodeLayoutOption> DecodeLayoutOptions { get; }

    public bool IsAdvancedDecodeLayout => SelectedDecodeLayout?.Value == Ft4DecodeLayout.Advanced;

    /// <summary>Share of the decode area given to Band activity in the advanced layout.</summary>
    public double DecodeColumnShare => Ft4Settings.ClampDecodeColumnShare(_settings.Current.Ft4.DecodeColumnShare);

    public void SaveDecodeColumnShare(double share)
    {
        var clamped = Ft4Settings.ClampDecodeColumnShare(share);
        if (Math.Abs(_settings.Current.Ft4.DecodeColumnShare - clamped) < 0.001)
            return;

        _settings.Current.Ft4.DecodeColumnShare = clamped;
        _settings.RequestSave();
    }

    public string StationCallsign => OperatingIdentity().Callsign;

    public string StationGrid => OperatingIdentity().Grid;

    private (string Callsign, string Grid) OperatingIdentity() => _modem.OperatingIdentity();

    /// <summary>Example CQ using the operating callsign and grid (not the old CALL/GRID placeholders).</summary>
    public string TxMessageWatermark => BuildStationCq() ?? _l.Get("Ft4.TxMessage.Watermark");

    /// <summary>The CQ that Call CQ sends next, or null until the station has a call and grid.</summary>
    private string? BuildStationCq()
    {
        var call = StationCallsign;
        var grid = StationGrid;
        if (call.Length == 0 || grid.Length < 4)
            return null;
        return Ft4MessageCodec.BuildCq(call, grid[..4], _settings.Current.Ft4.CqModifier);
    }

    private static readonly string[] CqModifierPresets = ["POTA", "SOTA", "DX", "TEST"];

    public IReadOnlyList<Ft4CqModifierOption> CqModifierOptions { get; }

    [ObservableProperty] private Ft4CqModifierOption? _selectedCqModifier;
    [ObservableProperty] private string _customCqModifier = "";

    public bool IsCustomCqModifier => SelectedCqModifier?.IsCustom == true;

    /// <summary>Call CQ caption: CQ, or CQ POTA when a word is set.</summary>
    public string CallCqLabel
    {
        get
        {
            var word = _settings.Current.Ft4.CqModifier;
            return word.Length == 0 || Ft4MessageCodec.IsHashedCall(StationCallsign)
                ? _l.Get("Ft4.CallCq")
                : _l.Get("Ft4.CallCq.Directed", word);
        }
    }

    /// <summary>Full next CQ for the settings preview.</summary>
    public string NextCqPreview => BuildStationCq() ?? "-";

    /// <summary>Why the CQ word is not being sent as typed. Empty when there is nothing to say.</summary>
    public string CqModifierNote
    {
        get
        {
            if (IsCustomCqModifier)
            {
                var draft = Ft4MessageCodec.NormalizeCqModifier(CustomCqModifier);
                if (draft.Length > 0 && !Ft4MessageCodec.IsCqModifier(draft))
                    return _l.Get("Ft4.CqModifier.Invalid", draft, NextCqPreview);
            }

            var word = _settings.Current.Ft4.CqModifier;
            if (word.Length > 0 && Ft4MessageCodec.IsHashedCall(StationCallsign))
                return _l.Get("Ft4.CqModifier.CompoundCall", word);
            return "";
        }
    }

    public bool HasCqModifierNote => CqModifierNote.Length > 0;

    partial void OnSelectedCqModifierChanged(Ft4CqModifierOption? value) => ApplyCqModifier();

    partial void OnCustomCqModifierChanged(string value)
    {
        if (IsCustomCqModifier)
            ApplyCqModifier();
    }

    private void ApplyCqModifier()
    {
        var option = SelectedCqModifier;
        var word = option is null
            ? ""
            : option.IsCustom
                ? Ft4MessageCodec.NormalizeCqModifier(CustomCqModifier)
                : option.Word!;

        // An unpackable word is never stored, so Call CQ keeps the last one that can be sent.
        if (word.Length == 0 || Ft4MessageCodec.IsCqModifier(word))
        {
            var ft4 = _settings.Current.Ft4;
            if (!string.Equals(ft4.CqModifier, word, StringComparison.Ordinal))
            {
                var previousCq = BuildStationCq();
                ft4.CqModifier = word;
                _settings.RequestSave();
                RefreshIdleCq(previousCq);
            }
        }

        RefreshCqModifierDisplay();
    }

    /// <summary>
    /// Put the new CQ in the box when it still holds the old CQ or nothing. A contact in
    /// progress keeps its report or 73.
    /// </summary>
    private void RefreshIdleCq(string? previousCq)
    {
        var next = BuildStationCq();
        var seq = _modem.Sequencer;
        if (next is null || seq is null || seq.Phase == Ft4QsoPhase.InQso)
            return;

        var current = seq.CurrentTxMessage.Trim();
        if (current.Length > 0
            && !(previousCq is not null && current.Equals(previousCq, StringComparison.OrdinalIgnoreCase)))
            return;

        seq.SetTxMessage(next);
        CurrentTxMessage = next;
    }

    private void RefreshCqModifierDisplay()
    {
        OnPropertyChanged(nameof(IsCustomCqModifier));
        OnPropertyChanged(nameof(TxMessageWatermark));
        OnPropertyChanged(nameof(CallCqLabel));
        OnPropertyChanged(nameof(NextCqPreview));
        OnPropertyChanged(nameof(CqModifierNote));
        OnPropertyChanged(nameof(HasCqModifierNote));
    }

    public bool ShowHandshakePttOptions =>
        SelectedPttMethod?.Value is PttMethod.CatPortHandshake or PttMethod.SeparateComPort;

    public bool ShowSeparatePttPort =>
        SelectedPttMethod?.Value == PttMethod.SeparateComPort;

    public bool ShowSeparatePttConflict =>
        ShowSeparatePttPort && !string.IsNullOrWhiteSpace(SeparatePttConflictText);

    public bool HasDoppler =>
        !string.IsNullOrWhiteSpace(DopplerUplinkText) && DopplerUplinkText != "-"
        || !string.IsNullOrWhiteSpace(DopplerDownlinkText) && DopplerDownlinkText != "-";

    public bool HasEchoCalibrationSatellite => SelectedEchoCalibrationEntry is not null;

    [ObservableProperty] private string _waterfallStatusText = "";
    [ObservableProperty] private bool _stationSetupMissing;
    [ObservableProperty] private string _stationSetupMessage = "";
    private bool _waitingForStation;

    /// <summary>True when the station dialogue should focus the callsign rather than the locator.</summary>
    public bool StationSetupFocusCallsign { get; private set; }
    [ObservableProperty] private string _slotClockText = "";
    [ObservableProperty] private string _clockSourceText = "";
    [ObservableProperty] private string _slotPeriodLabel = "";
    [ObservableProperty] private string _slotProgressText = "";
    [ObservableProperty] private double _slotProgressPercent;
    [ObservableProperty] private bool _isTxSlot;
    [ObservableProperty] private string _dopplerUplinkText = "";
    [ObservableProperty] private string _dopplerDownlinkText = "";

    /// <summary>Stored uplink trim for the focused satellite and FT4 transponder, with units.</summary>
    [ObservableProperty] private string _echoTrimText = "";

    /// <summary>True when the focused transponder has a non-zero stored trim.</summary>
    [ObservableProperty] private bool _echoTrimActive;
    [ObservableProperty] private string _currentTxMessage = "";
    [ObservableProperty] private string _manualPttPrompt = "";
    [ObservableProperty] private string _statusLine = "";
    [ObservableProperty] private string _separatePttConflictText = "";
    [ObservableProperty] private double _txPlaybackPeakPercent;
    [ObservableProperty] private bool _skipRrr;
    [ObservableProperty] private bool _apEnabled = true;
    [ObservableProperty] private bool _preferEvenSlot;
    [ObservableProperty] private bool _holdTxFrequency = true;
    [ObservableProperty] private bool _autoReply = true;

    /// <summary>Play a sound when a station calls this operator to start a contact.</summary>
    [ObservableProperty] private bool _callAlertSoundEnabled;
    [ObservableProperty] private string _blockedCallsignDraft = "";
    [ObservableProperty] private string? _selectedBlockedCallsign;
    [ObservableProperty] private bool _autoLowerRfPower;
    [ObservableProperty] private bool _audioDopplerTx = true;
    [ObservableProperty] private bool _audioDopplerRx = true;
    [ObservableProperty] private bool _parallelTxEchoDecode = true;
    [ObservableProperty] private bool _saveSlotAudio;

    /// <summary>Show the DT column using the WSJT-X convention (0.5 s slot start removed).</summary>
    [ObservableProperty] private bool _showDtWsjtxConvention = true;

    /// <summary>Draw a thin rule above the first decode of each slot in Band activity and Calling me.</summary>
    [ObservableProperty] private bool _showSlotDividers = true;

    /// <summary>When true, Band activity and Calling me put new decodes at the bottom.</summary>
    [ObservableProperty] private bool _newestDecodesAtBottom;

    /// <summary>Shade new call / new grid against the active logbook only.</summary>
    [ObservableProperty] private bool _workedLookupActiveLogbookOnly;

    [ObservableProperty] private bool _useActiveLogbookStationIdentity;

    [ObservableProperty] private int _txWatchdogMinutes = Ft4TxWatchdog.DefaultMinutes;
    [ObservableProperty] private bool _pskReporterEnabled;

    /// <summary>True when Settings, OscarWatch has an API token, so spot reporting can be turned on.</summary>
    [ObservableProperty] private bool _oscarWatchSpotsTokenAvailable;

    [ObservableProperty] private bool _oscarWatchSpotsEnabled;
    [ObservableProperty] private int _pttLeadMs = 200;
    [ObservableProperty] private int _pttTailMs = 100;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DecodeFontSizeText))]
    private double _decodeFontSize = 12;

    public string DecodeFontSizeText => $"{Math.Round(DecodeFontSize):0}";

    [RelayCommand]
    private void DecreaseDecodeFontSize() => DecodeFontSize = Math.Max(10, DecodeFontSize - 1);

    [RelayCommand]
    private void IncreaseDecodeFontSize() => DecodeFontSize = Math.Min(28, DecodeFontSize + 1);

    public double SavedWaterfallHeightPx =>
        Ft4Settings.ClampWaterfallHeightPx(_settings.Current.Ft4.WaterfallHeightPx);

    public void SaveWaterfallHeightPx(double heightPx)
    {
        var clamped = Ft4Settings.ClampWaterfallHeightPx(heightPx);
        if (Math.Abs(_settings.Current.Ft4.WaterfallHeightPx - clamped) < 0.5)
            return;

        _settings.Current.Ft4.WaterfallHeightPx = clamped;
        _settings.RequestSave();
    }

    [ObservableProperty] private double _waterfallRangeDb = Ft4Settings.DefaultWaterfallRangeDb;
    [ObservableProperty] private bool _waterfallFlatten = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WaterfallSlotSeconds))]
    private bool _waterfallSlotLines = true;

    /// <summary>Slot length for the waterfall's slot lines, or 0 when they are turned off.</summary>
    public double WaterfallSlotSeconds => WaterfallSlotLines ? _modem.Profile.SlotSeconds : 0;

    /// <summary>Window title for the mode the session runs: FT4 or FT8.</summary>
    public string WindowTitle => _modem.Profile.IsFt4
        ? _l.Get("Window.Ft4.Title")
        : _l.Get("Window.Ft8.Title");

    [ObservableProperty] private Ft4WaterfallSpeedOption? _selectedWaterfallSpeed;
    [ObservableProperty] private Ft4DecodeLayoutOption? _selectedDecodeLayout;
    [ObservableProperty] private string _callingMeColour = Ft4DecodeHighlight.DefaultCallingMeColour;
    [ObservableProperty] private string _replyingColour = Ft4DecodeHighlight.DefaultReplyingColour;
    [ObservableProperty] private string _newCallColour = Ft4DecodeHighlight.DefaultNewCallColour;
    [ObservableProperty] private string _newOnSatelliteColour = Ft4DecodeHighlight.DefaultNewOnSatelliteColour;
    [ObservableProperty] private string _newGridColour = Ft4DecodeHighlight.DefaultNewGridColour;
    [ObservableProperty] private string _cqColour = Ft4DecodeHighlight.DefaultCqColour;
    [ObservableProperty] private string _callingMeTextColour = "";
    [ObservableProperty] private string _replyingTextColour = "";
    [ObservableProperty] private string _newCallTextColour = "";
    [ObservableProperty] private string _newOnSatelliteTextColour = "";
    [ObservableProperty] private string _newGridTextColour = "";
    [ObservableProperty] private string _cqTextColour = "";
    [ObservableProperty] private string _txTextColour = Ft4DecodeHighlight.DefaultTxTextColour;
    [ObservableProperty] private string? _qsoPartnerCall;
    [ObservableProperty] private EchoCalibrationListItem? _selectedEchoCalibrationEntry;
    [ObservableProperty] private double _echoCalibrationHz;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TxAudioBadgeText))]
    private double _txAudioHz = 1500;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RxAudioBadgeText))]
    private double _rxAudioHz = 1500;

    public string TxAudioBadgeText => $"TX {Math.Round(TxAudioHz):0} Hz";

    public string RxAudioBadgeText => $"RX {Math.Round(RxAudioHz):0} Hz";
    [ObservableProperty] private double _txLevel = 0.35;
    [ObservableProperty] private bool _txEnabled;
    [ObservableProperty] private bool _isTuning;
    [ObservableProperty] private bool _pttInvert;
    [ObservableProperty] private string _separatePttPort = "";
    [ObservableProperty] private PttMethodOption? _selectedPttMethod;
    [ObservableProperty] private PttLineOption? _selectedPttLine;
    [ObservableProperty] private Ft4AudioDeviceOption? _selectedInputDevice;
    [ObservableProperty] private Ft4AudioDeviceOption? _selectedOutputDevice;
    [ObservableProperty] private Ft4DecodeRowViewModel? _selectedDecode;
    [ObservableProperty] private float[]? _spectrumBins;

    partial void OnSkipRrrChanged(bool value)
    {
        _settings.Current.Ft4.SkipRrr = value;
        _settings.RequestSave();
    }

    partial void OnApEnabledChanged(bool value)
    {
        _settings.Current.Ft4.ApEnabled = value;
        _settings.RequestSave();
    }

    partial void OnAutoReplyChanged(bool value)
    {
        _settings.Current.Ft4.AutoReply = value;
        _settings.RequestSave();
        // The sequencer must see this tick immediately. A settings read alone
        // left CQ running after the box was cleared and ticked again.
        _modem.SetAutoReply(value);
    }

    partial void OnUseActiveLogbookStationIdentityChanged(bool value)
    {
        if (_settings.Current.Ft4.UseActiveLogbookStationIdentity == value)
            return;

        _settings.Current.Ft4.UseActiveLogbookStationIdentity = value;
        _settings.RequestSave();
        NotifyOperatingIdentityChanged();
    }

    partial void OnCallAlertSoundEnabledChanged(bool value)
    {
        _settings.Current.Ft4.CallAlertSoundEnabled = value;
        _settings.RequestSave();
    }

    [RelayCommand]
    private void TestCallAlertSound() => _alertSound.PlayCall();

    partial void OnBlockedCallsignDraftChanged(string value) =>
        AddBlockedCallsignCommand.NotifyCanExecuteChanged();

    partial void OnSelectedBlockedCallsignChanged(string? value) =>
        RemoveBlockedCallsignCommand.NotifyCanExecuteChanged();

    private bool CanAddBlockedCallsign()
    {
        var call = Ft4BlockedCallsigns.Normalize(BlockedCallsignDraft);
        if (call is null || BlockedCallsigns.Count >= Ft4BlockedCallsigns.MaxCount)
            return false;
        if (BlockedCallsigns.Any(c => c.Equals(call, StringComparison.OrdinalIgnoreCase)))
            return false;
        var mine = Ft4BlockedCallsigns.Normalize(StationCallsign);
        return mine is null || !call.Equals(mine, StringComparison.Ordinal);
    }

    [RelayCommand(CanExecute = nameof(CanAddBlockedCallsign))]
    private void AddBlockedCallsign()
    {
        var call = Ft4BlockedCallsigns.Normalize(BlockedCallsignDraft);
        if (call is null || !CanAddBlockedCallsign())
            return;

        BlockedCallsigns.Add(call);
        BlockedCallsignDraft = "";
        SelectedBlockedCallsign = call;
        PersistBlockedCallsigns();
        AddBlockedCallsignCommand.NotifyCanExecuteChanged();
    }

    private bool CanRemoveBlockedCallsign() => !string.IsNullOrWhiteSpace(SelectedBlockedCallsign);

    [RelayCommand(CanExecute = nameof(CanRemoveBlockedCallsign))]
    private void RemoveBlockedCallsign()
    {
        if (SelectedBlockedCallsign is null)
            return;

        BlockedCallsigns.Remove(SelectedBlockedCallsign);
        SelectedBlockedCallsign = null;
        PersistBlockedCallsigns();
        AddBlockedCallsignCommand.NotifyCanExecuteChanged();
    }

    private void PersistBlockedCallsigns()
    {
        // Replace the list. The sequencer reads it on the decode thread.
        _settings.Current.Ft4.BlockedCallsigns = BlockedCallsigns.ToList();
        _settings.RequestSave();
    }

    partial void OnAutoLowerRfPowerChanged(bool value)
    {
        _settings.Current.Ft4.AutoLowerRfPower = value;
        _settings.RequestSave();
    }

    partial void OnHoldTxFrequencyChanged(bool value)
    {
        _settings.Current.Ft4.HoldTxFrequency = value;
        _settings.RequestSave();

        // WSJT-X: without Hold Tx, TX follows RX. Snap them together when Hold is cleared.
        if (!value)
            TxAudioHz = RxAudioHz;
    }

    partial void OnAudioDopplerTxChanged(bool value)
    {
        _settings.Current.Ft4.AudioDopplerTx = value;
        _settings.RequestSave();
    }

    partial void OnAudioDopplerRxChanged(bool value)
    {
        _settings.Current.Ft4.AudioDopplerRx = value;
        _settings.RequestSave();
    }

    partial void OnParallelTxEchoDecodeChanged(bool value)
    {
        _settings.Current.Ft4.ParallelTxEchoDecode = value;
        _settings.RequestSave();
    }

    partial void OnSaveSlotAudioChanged(bool value)
    {
        _settings.Current.Ft4.SaveSlotAudio = value;
        _settings.RequestSave();
    }

    partial void OnShowDtWsjtxConventionChanged(bool value)
    {
        _settings.Current.Ft4.ShowDtWsjtxConvention = value;
        _settings.RequestSave();
        foreach (var row in Decodes)
            row.SetDtConvention(value);
    }

    partial void OnShowSlotDividersChanged(bool value)
    {
        _settings.Current.Ft4.ShowSlotDividers = value;
        _settings.RequestSave();
        MarkSlotDividers();
    }

    partial void OnNewestDecodesAtBottomChanged(bool value)
    {
        _settings.Current.Ft4.NewestDecodesAtBottom = value;
        _settings.RequestSave();
        SyncDecodeRows(_callAlertPartner);
    }

    partial void OnWorkedLookupActiveLogbookOnlyChanged(bool value)
    {
        if (_settings.Current.QsoLogbook.WorkedLookupActiveLogbookOnly == value)
            return;

        _settings.Current.QsoLogbook.WorkedLookupActiveLogbookOnly = value;
        _settings.RequestSave();
        _activeLogbook.NotifyWorkedLookupScopeChanged();
        _ = RefreshWorkedSetsAsync();
    }

    [RelayCommand]
    private void OpenSlotRecordingFolder()
    {
        try
        {
            DopplerPassLogFileNameFormat.OpenLogDirectory(_modem.SlotRecordingDirectory);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Could not open the FT4 slot recording folder");
        }
    }

    partial void OnTxWatchdogMinutesChanged(int value)
    {
        var clamped = Ft4TxWatchdog.ClampMinutes(value);
        if (clamped != value)
        {
            TxWatchdogMinutes = clamped;
            return;
        }

        _settings.Current.Ft4.TxWatchdogMinutes = clamped;
        _settings.RequestSave();
    }

    partial void OnPskReporterEnabledChanged(bool value)
    {
        _settings.Current.Ft4.PskReporterEnabled = value;
        _settings.RequestSave();
        _modem.ApplyPskReporterSettings();
    }

    partial void OnOscarWatchSpotsEnabledChanged(bool value)
    {
        if (value && !Ft4OscarWatchSpots.HasApiToken(_settings.Current.SatelliteStatus.ApiToken))
        {
            OscarWatchSpotsEnabled = false;
            return;
        }

        _settings.Current.Ft4.OscarWatchSpotsEnabled = value;
        _settings.RequestSave();
    }

    partial void OnPttLeadMsChanged(int value)
    {
        var clamped = Math.Clamp(value, 0, 2000);
        if (clamped != value)
        {
            PttLeadMs = clamped;
            return;
        }

        _settings.Current.Ft4.PttLeadMs = clamped;
        _settings.RequestSave();
    }

    partial void OnPttTailMsChanged(int value)
    {
        var clamped = Math.Clamp(value, 0, 2000);
        if (clamped != value)
        {
            PttTailMs = clamped;
            return;
        }

        _settings.Current.Ft4.PttTailMs = clamped;
        _settings.RequestSave();
    }

    partial void OnDecodeFontSizeChanged(double value)
    {
        var clamped = Math.Clamp(value, 10, 28);
        if (Math.Abs(clamped - value) > 0.01)
        {
            DecodeFontSize = clamped;
            return;
        }

        _settings.Current.Ft4.DecodeFontSize = clamped;
        _settings.RequestSave();
    }

    partial void OnWaterfallRangeDbChanged(double value)
    {
        var clamped = Ft4Settings.ClampWaterfallRangeDb(value);
        if (Math.Abs(clamped - value) > 0.01)
        {
            WaterfallRangeDb = clamped;
            return;
        }

        _settings.Current.Ft4.WaterfallRangeDb = clamped;
        _settings.RequestSave();
    }

    partial void OnWaterfallFlattenChanged(bool value)
    {
        if (_settings.Current.Ft4.WaterfallFlatten == value)
            return;

        _settings.Current.Ft4.WaterfallFlatten = value;
        _settings.RequestSave();
    }

    partial void OnWaterfallSlotLinesChanged(bool value)
    {
        if (_settings.Current.Ft4.WaterfallSlotLines == value)
            return;

        _settings.Current.Ft4.WaterfallSlotLines = value;
        _settings.RequestSave();
    }

    partial void OnSelectedWaterfallSpeedChanged(Ft4WaterfallSpeedOption? value)
    {
        if (value is null)
            return;

        var speed = Ft4Settings.ClampWaterfallSpeed(value.Value);
        _waterfallTicksSinceRow = Ft4Settings.WaterfallTicksPerRow(speed) - 1;
        if (_settings.Current.Ft4.WaterfallSpeed == speed)
            return;

        _settings.Current.Ft4.WaterfallSpeed = speed;
        _settings.RequestSave();
    }

    partial void OnSelectedDecodeLayoutChanged(Ft4DecodeLayoutOption? value)
    {
        OnPropertyChanged(nameof(IsAdvancedDecodeLayout));
        if (value is null || _settings.Current.Ft4.DecodeLayout == value.Value)
            return;

        _settings.Current.Ft4.DecodeLayout = value.Value;
        _settings.RequestSave();
    }

    private string WaterfallSpeedLabel(string key, int speed) =>
        _l.Get(key, Ft4Settings.WaterfallHistorySeconds(speed, Ft4WaterfallControl.HistoryRows));

    partial void OnCallingMeColourChanged(string value) =>
        CommitDecodeColour(
            value,
            Ft4DecodeHighlight.DefaultCallingMeColour,
            () => CallingMeColour,
            hex => CallingMeColour = hex,
            hex => _settings.Current.Ft4.CallingMeColour = hex);

    partial void OnReplyingColourChanged(string value) =>
        CommitDecodeColour(
            value,
            Ft4DecodeHighlight.DefaultReplyingColour,
            () => ReplyingColour,
            hex => ReplyingColour = hex,
            hex => _settings.Current.Ft4.ReplyingColour = hex);

    partial void OnNewCallColourChanged(string value) =>
        CommitDecodeColour(
            value,
            Ft4DecodeHighlight.DefaultNewCallColour,
            () => NewCallColour,
            hex => NewCallColour = hex,
            hex => _settings.Current.Ft4.NewCallColour = hex);

    partial void OnNewOnSatelliteColourChanged(string value) =>
        CommitDecodeColour(
            value,
            Ft4DecodeHighlight.DefaultNewOnSatelliteColour,
            () => NewOnSatelliteColour,
            hex => NewOnSatelliteColour = hex,
            hex => _settings.Current.Ft4.NewOnSatelliteColour = hex);

    partial void OnNewGridColourChanged(string value) =>
        CommitDecodeColour(
            value,
            Ft4DecodeHighlight.DefaultNewGridColour,
            () => NewGridColour,
            hex => NewGridColour = hex,
            hex => _settings.Current.Ft4.NewGridColour = hex);

    partial void OnCqColourChanged(string value) =>
        CommitDecodeColour(
            value,
            Ft4DecodeHighlight.DefaultCqColour,
            () => CqColour,
            hex => CqColour = hex,
            hex => _settings.Current.Ft4.CqColour = hex);

    partial void OnCallingMeTextColourChanged(string value) =>
        CommitDecodeColour(
            value,
            "",
            () => CallingMeTextColour,
            hex => CallingMeTextColour = hex,
            hex => _settings.Current.Ft4.CallingMeTextColour = hex,
            followTheme: true);

    partial void OnReplyingTextColourChanged(string value) =>
        CommitDecodeColour(
            value,
            "",
            () => ReplyingTextColour,
            hex => ReplyingTextColour = hex,
            hex => _settings.Current.Ft4.ReplyingTextColour = hex,
            followTheme: true);

    partial void OnNewCallTextColourChanged(string value) =>
        CommitDecodeColour(
            value,
            "",
            () => NewCallTextColour,
            hex => NewCallTextColour = hex,
            hex => _settings.Current.Ft4.NewCallTextColour = hex,
            followTheme: true);

    partial void OnNewOnSatelliteTextColourChanged(string value) =>
        CommitDecodeColour(
            value,
            "",
            () => NewOnSatelliteTextColour,
            hex => NewOnSatelliteTextColour = hex,
            hex => _settings.Current.Ft4.NewOnSatelliteTextColour = hex,
            followTheme: true);

    partial void OnNewGridTextColourChanged(string value) =>
        CommitDecodeColour(
            value,
            "",
            () => NewGridTextColour,
            hex => NewGridTextColour = hex,
            hex => _settings.Current.Ft4.NewGridTextColour = hex,
            followTheme: true);

    partial void OnCqTextColourChanged(string value) =>
        CommitDecodeColour(
            value,
            "",
            () => CqTextColour,
            hex => CqTextColour = hex,
            hex => _settings.Current.Ft4.CqTextColour = hex,
            followTheme: true);

    partial void OnTxTextColourChanged(string value) =>
        CommitDecodeColour(
            value,
            Ft4DecodeHighlight.DefaultTxTextColour,
            () => TxTextColour,
            hex => TxTextColour = hex,
            hex => _settings.Current.Ft4.TxTextColour = hex);

    partial void OnQsoPartnerCallChanged(string? value)
    {
        // Their lines were "replying" during the contact. Clearing the partner must
        // not repaint them as "calling me" after the QSO.
        var previous = Ft4MessageCodec.NormalizeCall(_highlightPartner ?? "");
        var next = Ft4MessageCodec.NormalizeCall(value ?? "");
        if (previous.Length > 0 && !previous.Equals(next, StringComparison.Ordinal))
            _finishedPartners.Add(previous);
        _highlightPartner = value;
        RefreshDecodeHighlights();
    }

    private int _colourCommitDepth;

    private void CommitDecodeColour(
        string value,
        string fallback,
        Func<string> current,
        Action<string> setCurrent,
        Action<string> store,
        bool followTheme = false)
    {
        if (_colourCommitDepth > 0)
            return;

        var normalized = Ft4DecodeHighlight.NormalizeColour(value) ?? fallback;
        if (followTheme && Ft4HexColorConverter.IsThemeForeground(normalized))
            normalized = "";
        _colourCommitDepth++;
        try
        {
            if (!string.Equals(current(), normalized, StringComparison.OrdinalIgnoreCase))
                setCurrent(normalized);
            store(normalized);
            _settings.RequestSave();
            RefreshDecodeHighlights();
        }
        finally
        {
            _colourCommitDepth--;
        }
    }

    partial void OnSelectedEchoCalibrationEntryChanged(EchoCalibrationListItem? value)
    {
        if (_loadingEchoCalibration)
            return;
        LoadEchoCalibrationHzForSelected();
        OnPropertyChanged(nameof(HasEchoCalibrationSatellite));
        ClearEchoCalibrationCommand.NotifyCanExecuteChanged();
    }

    partial void OnEchoCalibrationHzChanged(double value)
    {
        if (_loadingEchoCalibration)
            return;

        if (SelectedEchoCalibrationEntry is null)
            return;

        var clamped = Math.Clamp(value, -20000, 20000);
        if (Math.Abs(clamped - value) > 0.01)
        {
            EchoCalibrationHz = clamped;
            return;
        }

        ApplyEchoCalibrationKHzToEntry(SelectedEchoCalibrationEntry, clamped / 1000.0);
        _settings.RequestSave();
        RefreshEchoTrimReadout();
        ClearEchoCalibrationCommand.NotifyCanExecuteChanged();
        ClearAllEchoCalibrationsCommand.NotifyCanExecuteChanged();
    }

    partial void OnTxAudioHzChanged(double value)
    {
        if (!double.IsFinite(value))
        {
            TxAudioHz = 1500;
            return;
        }

        var clamped = Math.Clamp(value, 200, 3000);
        if (Math.Abs(clamped - value) > 0.01)
        {
            TxAudioHz = clamped;
            return;
        }

        _settings.Current.Ft4.TxAudioHz = clamped;
        if (_modem.Sequencer is not null)
            _modem.Sequencer.TxAudioHz = clamped;
        _settings.RequestSave();

        if (IsTuning)
            _modem.UpdateTuneFrequency();

        // Without Hold Tx, keep RX locked to TX (WSJT-X behaviour).
        if (!_settings.Current.Ft4.HoldTxFrequency)
            RxAudioHz = clamped;
    }

    partial void OnRxAudioHzChanged(double value)
    {
        if (!double.IsFinite(value))
        {
            RxAudioHz = TxAudioHz;
            return;
        }

        var clamped = Math.Clamp(value, 200, 3000);
        if (Math.Abs(clamped - value) > 0.01)
        {
            RxAudioHz = clamped;
            return;
        }

        _modem.RxAudioHz = clamped;
    }

    private void RefreshRxMarker()
    {
        // Follow the station we are in QSO with. The newest line on the band is often
        // someone else's contact, and chasing it walks the green bracket.
        var partner = _modem.Sequencer?.TheirCall;
        if (!string.IsNullOrWhiteSpace(partner)
            && TryPartnerRxHz(Decodes.Select(r => r.Message), partner, out var partnerHz))
        {
            RxAudioHz = partnerHz;
            return;
        }

        if (!string.IsNullOrWhiteSpace(partner))
            return;

        // No QSO yet. Without Hold Tx, RX stays on TX. With Hold Tx, keep the click.
        if (!_settings.Current.Ft4.HoldTxFrequency)
            RxAudioHz = TxAudioHz;
    }

    /// <summary>Newest receive decode from <paramref name="partner"/>, if the list has one.</summary>
    internal static bool TryPartnerRxHz(
        IEnumerable<Ft4DecodedMessage> decodes,
        string partner,
        out double hz)
    {
        foreach (var d in decodes)
        {
            if (!d.IsReceiveActivity || string.IsNullOrWhiteSpace(d.CallDe))
                continue;
            if (!d.CallDe.Equals(partner, StringComparison.OrdinalIgnoreCase))
                continue;
            if (!double.IsFinite(d.FreqHz))
                continue;

            hz = Math.Clamp(d.FreqHz, 200, 3000);
            return true;
        }

        hz = 0;
        return false;
    }

    partial void OnTxLevelChanged(double value)
    {
        var clamped = Math.Clamp(value, 0.05, 1.0);
        if (Math.Abs(clamped - value) > 0.0001)
        {
            TxLevel = clamped;
            return;
        }

        _settings.Current.Ft4.TxLevel = clamped;
        _settings.RequestSave();
    }

    partial void OnPreferEvenSlotChanged(bool value)
    {
        if (_modem.Sequencer is not null)
            _modem.Sequencer.PreferEvenSlot = value;
    }

    partial void OnSelectedPttMethodChanged(PttMethodOption? value)
    {
        if (value is null)
            return;
        _settings.Current.Ft4.PttMethod = value.Value;
        _settings.RequestSave();
        _modem.OnPttSettingsChanged();
        OnPropertyChanged(nameof(ShowHandshakePttOptions));
        OnPropertyChanged(nameof(ShowSeparatePttPort));
        RefreshSeparatePttConflict();
    }

    partial void OnSelectedPttLineChanged(PttLineOption? value)
    {
        if (value is null)
            return;
        _settings.Current.Ft4.PttLine = value.Value;
        _settings.RequestSave();
    }

    partial void OnPttInvertChanged(bool value)
    {
        _settings.Current.Ft4.PttInvert = value;
        _settings.RequestSave();
    }

    partial void OnSeparatePttPortChanged(string value)
    {
        _settings.Current.Ft4.SeparatePttPort = value?.Trim() ?? "";
        _settings.RequestSave();
        _modem.OnPttSettingsChanged();
        RefreshSeparatePttConflict();
    }

    partial void OnSeparatePttConflictTextChanged(string value) =>
        OnPropertyChanged(nameof(ShowSeparatePttConflict));

    private void RefreshSeparatePttConflict()
    {
        if (!ShowSeparatePttPort)
        {
            SeparatePttConflictText = "";
            return;
        }

        if (SerialPortConflictHelper.TryDescribeFt4SeparatePttConflict(
                _settings.Current,
                SeparatePttPort,
                out var message))
        {
            SeparatePttConflictText = ComPortConflictLocalizer.Localize(message, _l);
            return;
        }

        SeparatePttConflictText = "";
    }

    partial void OnSelectedInputDeviceChanged(Ft4AudioDeviceOption? value)
    {
        if (_loadingDevices || value is null)
            return;
        _settings.Current.Ft4.InputDeviceId = value.Id;
        _settings.Current.Ft4.InputDeviceDisplayName = value.DisplayName;
        _settings.RequestSave();
        if (_modem.IsRunning)
            _modem.RestartCaptureFromSettings();
        else if (_windowOpen)
            StartSession();
    }

    partial void OnSelectedOutputDeviceChanged(Ft4AudioDeviceOption? value)
    {
        if (_loadingDevices || value is null)
            return;
        _settings.Current.Ft4.OutputDeviceId = value.Id;
        _settings.Current.Ft4.OutputDeviceDisplayName = value.DisplayName;
        _settings.RequestSave();
        _modem.RestartOutputFromSettings();
    }

    partial void OnSelectedDecodeChanged(Ft4DecodeRowViewModel? value)
    {
        if (value is null)
            return;
        AnswerDecode(value.Message);
    }

    /// <summary>Selection in the calling-me column. Kept apart from <see cref="SelectedDecode"/>
    /// because a row from the full list may not be in this one.</summary>
    [ObservableProperty] private Ft4DecodeRowViewModel? _selectedCallToMe;

    partial void OnSelectedCallToMeChanged(Ft4DecodeRowViewModel? value)
    {
        if (value is null)
            return;
        AnswerDecode(value.Message);
    }

    public Task OnWindowOpenedAsync()
    {
        _windowOpen = true;
        _uiTimer.Start();
        try
        {
            RefreshAudioDevices();
            RefreshPttPorts();
            RefreshUiTick();
            _modem.SetWindowOpen(true);
            if (!_modem.IsRunning)
                StartSession();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "FT4 window open failed");
            StatusLine = _l.Get("Ft4.Status.InputUnavailable");
            WaterfallStatusText = _l.Get("Ft4.Waterfall.Unavailable");
        }

        return Task.CompletedTask;
    }

    public async Task OnWindowClosedAsync()
    {
        _windowOpen = false;
        _uiTimer.Stop();
        _modem.SetWindowOpen(false);
        if (_remoteSessionHeld)
            return;
        try
        {
            // Listening, transmit and the separate PTT port all stop with the window.
            await StopSessionAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "FT4 stop on window close failed");
        }
    }

    private bool _remoteSessionHeld;

    internal bool RemoteWindowOpen => _windowOpen;

    internal void HoldRemoteSession() => _remoteSessionHeld = true;

    internal async Task ReleaseRemoteSessionAsync(bool haltRemoteTransmit)
    {
        _remoteSessionHeld = false;
        if (haltRemoteTransmit && (_modem.IsTransmissionActive || TxEnabled || IsTuning))
            HaltTx();
        if (_windowOpen || !_modem.IsRunning)
            return;
        await StopSessionAsync().ConfigureAwait(true);
    }

    internal void RemoteStartSession()
    {
        _remoteSessionHeld = true;
        if (!_modem.IsRunning)
            StartSession();
    }

    internal async Task RemoteStopSessionAsync()
    {
        _remoteSessionHeld = false;
        if (!_windowOpen)
            await StopSessionAsync().ConfigureAwait(true);
    }

    internal void RemoteEnableTx() => EnableTx();

    internal void RemoteHaltTx() => HaltTx();

    internal void RemoteStartCq() => StartCq();

    internal void RemoteAnswer(Ft4DecodedMessage decode) => AnswerDecode(decode);

    internal void RemoteClearDecodes() => ClearDecodes();

    internal bool RemoteSendReport()
    {
        if (!CanSendStandardMessage())
            return false;
        SendReport();
        return _modem.Sequencer?.TransmitEnabled == true;
    }

    internal bool RemoteSend73()
    {
        if (!CanSendStandardMessage())
            return false;
        Send73();
        return _modem.Sequencer?.TransmitEnabled == true;
    }

    internal void RemoteTune(bool enabled)
    {
        if (enabled == IsTuning)
            return;
        if (enabled && !_modem.IsRunning)
            return;
        Tune();
    }

    internal bool RemoteSetCqModifier(string? modifier)
    {
        var word = Ft4MessageCodec.NormalizeCqModifier(modifier);
        if (word.Length > 0 && !Ft4MessageCodec.IsCqModifier(word))
            return false;

        var preset = CqModifierOptions.FirstOrDefault(o =>
            !o.IsCustom && string.Equals(o.Word, word, StringComparison.OrdinalIgnoreCase));
        if (preset is not null)
        {
            SelectedCqModifier = preset;
            return true;
        }

        var custom = CqModifierOptions.FirstOrDefault(o => o.IsCustom);
        if (custom is null)
            return false;
        CustomCqModifier = word;
        SelectedCqModifier = custom;
        ApplyCqModifier();
        return true;
    }

    internal string RemoteCqModifier => _settings.Current.Ft4.CqModifier ?? "";

    internal static IReadOnlyList<string> RemoteCqModifierPresets => CqModifierPresets;

    internal void RemoteSetTxMessage(string text)
    {
        var value = (text ?? "").Trim().ToUpperInvariant();
        CurrentTxMessage = value;
        _modem.Sequencer?.SetTxMessage(value);
    }

    internal void RemoteCancelPounce() => CancelPounce();

    internal bool CanLogRemote => CanManualLog;

    internal async Task<bool> RemoteLogQsoAsync()
    {
        var logged = await _modem.LogQsoAsync(manual: true, pendingTxMessage: CurrentTxMessage).ConfigureAwait(true);
        if (!string.IsNullOrWhiteSpace(_modem.Status))
            StatusLine = _modem.Status;
        else if (logged && _modem.Sequencer?.TheirCall is not null)
            StatusLine = _l.Get("Ft4.Logged", _modem.Sequencer.TheirCall);
        ManualLogCommand.NotifyCanExecuteChanged();
        return logged;
    }

    internal OscarWatch.Core.Ft4.Ft4DecodeHighlightKind RemoteHighlight(OscarWatch.Core.Ft4.Ft4DecodedMessage message) =>
        OscarWatch.Core.Ft4.Ft4DecodeHighlight.Classify(
            message,
            StationCallsign,
            QsoPartnerCall,
            _workedCalls,
            _workedGridFields,
            _finishedPartners,
            _highlightPounce,
            _workedOnThisSatellite);

    internal bool RemoteDecodeAgain() => _modem.DecodeLastSlotAgain();

    internal void RemoteSetBlockedCallsigns(IReadOnlyList<string> callsigns)
    {
        BlockedCallsigns.Clear();
        foreach (var call in callsigns)
            BlockedCallsigns.Add(call);
        PersistBlockedCallsigns();
    }

    internal void RemoteHaltForStationChange()
    {
        if (_modem.IsTransmissionActive || TxEnabled || IsTuning)
            HaltTx();
    }

    internal Ft4ModemService RemoteModem => _modem;

    internal string RemoteStatus => StatusLine ?? "";

    public void StartSession()
    {
        if (!_modem.NativeAvailable)
        {
            _waitingForStation = false;
            StationSetupMissing = false;
            StatusLine = _l.Get(Ft8Native.UnavailableMessageKey);
            WaterfallStatusText = _l.Get("Ft4.Waterfall.Unavailable");
            Log.Warning("FT4 native library unavailable: {Error}", Ft8Native.LoadError);
            return;
        }

        var stationGap = Ft4StationIdentity.Gap(StationCallsign, StationGrid);
        if (stationGap != Ft4StationGap.None)
        {
            ShowStationSetup(stationGap);
            return;
        }

        _waitingForStation = false;
        StationSetupMissing = false;

        try
        {
            _modem.Start();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "FT4 session start failed");
            StatusLine = _l.Get("Ft4.Status.InputUnavailable");
            WaterfallStatusText = _l.Get("Ft4.Waterfall.Unavailable");
            TuneCommand.NotifyCanExecuteChanged();
            return;
        }

        if (!_modem.IsRunning)
        {
            StatusLine = string.IsNullOrWhiteSpace(_modem.Status)
                ? _l.Get("Ft4.Status.InputUnavailable")
                : _modem.Status;
            WaterfallStatusText = _l.Get("Ft4.Waterfall.Unavailable");
            TuneCommand.NotifyCanExecuteChanged();
            return;
        }

        StatusLine = string.IsNullOrWhiteSpace(_modem.Status)
            ? _l.Get("Ft4.Status.Ready")
            : _modem.Status;
        WaterfallStatusText = _l.Get("Ft4.Waterfall.Listening");
        TuneCommand.NotifyCanExecuteChanged();
    }

    public async Task StopSessionAsync()
    {
        await _modem.StopAsync().ConfigureAwait(true);
        TxEnabled = false;
        IsTuning = false;
        StatusLine = _l.Get("Ft4.Status.Idle");
        WaterfallStatusText = _l.Get("Ft4.Waterfall.Unavailable");
        TuneCommand.NotifyCanExecuteChanged();
        HaltTxCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand(CanExecute = nameof(CanEnableTx))]
    private void EnableTx()
    {
        PushTxMessageToModem();
        _modem.SetAutoReply(AutoReply);
        _modem.EnableTx();
        TxEnabled = _modem.Sequencer?.TransmitEnabled == true;
        CurrentTxMessage = _modem.Sequencer?.CurrentTxMessage ?? CurrentTxMessage;
        StatusLine = string.IsNullOrWhiteSpace(_modem.Status)
            ? _l.Get("Ft4.Status.TxEnabled")
            : _modem.Status;
    }

    private bool CanEnableTx() => !TxEnabled && !IsTuning;

    [RelayCommand(CanExecute = nameof(CanSendStandardMessage))]
    private void SendReport()
    {
        if (!_modem.QueueReport(LatestPartnerSnr()))
            return;

        TxEnabled = _modem.Sequencer?.TransmitEnabled == true;
        CurrentTxMessage = _modem.Sequencer?.CurrentTxMessage ?? CurrentTxMessage;
        StatusLine = _modem.Status;
    }

    [RelayCommand(CanExecute = nameof(CanSendStandardMessage))]
    private void Send73()
    {
        if (!_modem.Queue73())
            return;

        TxEnabled = _modem.Sequencer?.TransmitEnabled == true;
        CurrentTxMessage = _modem.Sequencer?.CurrentTxMessage ?? CurrentTxMessage;
        StatusLine = _modem.Status;
    }

    private bool CanSendStandardMessage() =>
        !string.IsNullOrWhiteSpace(_modem.Sequencer?.TheirCall);

    private float? LatestPartnerSnr()
    {
        var partner = _modem.Sequencer?.TheirCall;
        if (string.IsNullOrWhiteSpace(partner))
            return null;

        foreach (var decode in Decodes)
        {
            if (!decode.Message.IsReceiveActivity || string.IsNullOrWhiteSpace(decode.Message.CallDe))
                continue;
            if (!decode.Message.CallDe.Equals(partner, StringComparison.OrdinalIgnoreCase))
                continue;
            return decode.Message.SnrDb;
        }

        return null;
    }

    [RelayCommand(CanExecute = nameof(CanHaltTx))]
    private void HaltTx()
    {
        _modem.HaltTx();
        SyncPounceState();
        TxEnabled = false;
        IsTuning = false;
        ManualPttPrompt = "";
        StatusLine = _modem.Status;
        TuneCommand.NotifyCanExecuteChanged();
    }

    /// <summary>CQ, a contact, or Tune is using the transmitter.</summary>
    public bool IsTransmissionActive => TxEnabled || IsTuning || _modem.IsTransmissionActive;

    /// <summary>Unkey and stop the audio immediately. Used when the operator closes the window.</summary>
    public void StopTransmissionNow()
    {
        _modem.StopTransmissionNow();
        TxEnabled = false;
        IsTuning = false;
        ManualPttPrompt = "";
        StatusLine = _modem.Status;
        TuneCommand.NotifyCanExecuteChanged();
        HaltTxCommand.NotifyCanExecuteChanged();
        EnableTxCommand.NotifyCanExecuteChanged();
    }

    private bool CanHaltTx() => TxEnabled || IsTuning;

    [RelayCommand(CanExecute = nameof(CanTune))]
    private void Tune()
    {
        if (IsTuning)
        {
            _modem.StopTune();
            IsTuning = false;
            StatusLine = _modem.Status;
            HaltTxCommand.NotifyCanExecuteChanged();
            TuneCommand.NotifyCanExecuteChanged();
            return;
        }

        if (!_modem.StartTune())
        {
            StatusLine = _modem.Status;
            return;
        }

        TxEnabled = false;
        IsTuning = true;
        StatusLine = _modem.Status;
        HaltTxCommand.NotifyCanExecuteChanged();
        TuneCommand.NotifyCanExecuteChanged();
        EnableTxCommand.NotifyCanExecuteChanged();
    }

    private bool CanTune() => _modem.IsRunning;

    partial void OnTxEnabledChanged(bool value)
    {
        EnableTxCommand.NotifyCanExecuteChanged();
        HaltTxCommand.NotifyCanExecuteChanged();
        TuneCommand.NotifyCanExecuteChanged();
    }

    partial void OnIsTuningChanged(bool value)
    {
        HaltTxCommand.NotifyCanExecuteChanged();
        TuneCommand.NotifyCanExecuteChanged();
        EnableTxCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand]
    private void StartCq()
    {
        // Rebuild from Settings â†’ Station so portable callsigns (e.g. MM9SQL/M) pack correctly.
        _modem.SetAutoReply(AutoReply);
        _modem.StartCq(PreferEvenSlot);
        // The text box is two-way. Losing focus to this button can push the previous
        // QSO text back after the CQ has been stored. Put the CQ on screen again
        // once that write has landed.
        ShowSequencerTxMessage();
        TxEnabled = _modem.Sequencer?.TransmitEnabled == true;
        StatusLine = string.IsNullOrWhiteSpace(_modem.Status)
            ? _l.Get("Ft4.Status.CallingCq")
            : _modem.Status;
        OnPropertyChanged(nameof(CanManualLog));
        ManualLogCommand.NotifyCanExecuteChanged();
    }

    private int _txMessagePublish;

    private void ShowSequencerTxMessage()
    {
        var publish = ++_txMessagePublish;
        CurrentTxMessage = _modem.Sequencer?.CurrentTxMessage ?? "";
        Dispatcher.UIThread.Post(() =>
        {
            if (publish != _txMessagePublish)
                return;

            var live = _modem.Sequencer?.CurrentTxMessage ?? "";
            if (!string.Equals(CurrentTxMessage, live, StringComparison.Ordinal))
                CurrentTxMessage = live;
        }, DispatcherPriority.Background);
    }

    private void PushTxMessageToModem()
    {
        var text = (CurrentTxMessage ?? "").Trim();
        if (text.Length == 0 || IsPlaceholderTxMessage(text))
            return;

        _modem.Sequencer?.SetTxMessage(text);
    }

    private bool IsPlaceholderTxMessage(string text) =>
        text.Equals("CQ CALL GRID", StringComparison.OrdinalIgnoreCase)
        || text.Equals(TxMessageWatermark, StringComparison.OrdinalIgnoreCase);

    [RelayCommand]
    private void AnswerDecode(Ft4DecodedMessage? decode)
    {
        if (decode is null || decode.IsTransmitted || decode.IsOwnEcho || decode.IsRejected)
            return;
        if (string.IsNullOrWhiteSpace(decode.CallDe)
            && decode.Text.Contains("<...>", StringComparison.Ordinal))
        {
            StatusLine = _l.Get("Ft4.Status.HashedCallUnknown");
            return;
        }

        _modem.Answer(decode);
        CurrentTxMessage = _modem.Sequencer?.CurrentTxMessage ?? "";
        TxEnabled = _modem.Sequencer?.TransmitEnabled == true;
        PreferEvenSlot = _modem.Sequencer?.PreferEvenSlot ?? PreferEvenSlot;
        if (!_settings.Current.Ft4.HoldTxFrequency)
            TxAudioHz = decode.FreqHz;
        RxAudioHz = Math.Clamp(decode.FreqHz, 200, 3000);
        StatusLine = _l.Get("Ft4.Status.Answering", decode.Text);
        OnPropertyChanged(nameof(CanManualLog));
        ManualLogCommand.NotifyCanExecuteChanged();
    }

    /// <summary>The armed pounce target as shown on the TX panel, or empty.</summary>
    [ObservableProperty] private string _pounceTargetText = "";

    [ObservableProperty] private bool _isPounceArmed;

    /// <summary>"Pounce" while off, "Pouncing: CALL" while armed.</summary>
    [ObservableProperty] private string _pounceCheckLabel = "";

    /// <summary>What the operator last entered in the pounce dialogue this session.</summary>
    public string LastPounceInput { get; private set; } = "";

    public void ArmPounce(Ft4PounceTarget target)
    {
        LastPounceInput = target.Value;
        _modem.ArmPounce(target);
        SyncPounceState();
        StatusLine = _modem.Status;
    }

    [RelayCommand]
    private void CancelPounce()
    {
        _modem.DisarmPounce();
        SyncPounceState();
        StatusLine = _modem.Status;
    }

    [RelayCommand]
    private void PounceOnDecode(Ft4DecodeRowViewModel? row)
    {
        var call = row?.Message.CallDe;
        if (row is null || !row.Message.IsReceiveActivity || string.IsNullOrWhiteSpace(call))
            return;

        if (!Ft4PounceTarget.TryParse(call, out var target))
        {
            StatusLine = _l.Get("Ft4.Status.PounceInvalid", call);
            return;
        }

        ArmPounce(target);
    }

    private void SyncPounceState()
    {
        var target = _modem.PounceTarget;
        IsPounceArmed = target is not null;
        PounceTargetText = target?.Value ?? "";
        PounceCheckLabel = target is null ? _l.Get("Ft4.Pounce") : _l.Get("Ft4.Pounce.Armed", target.Value);
        if (!ReferenceEquals(_highlightPounce, target))
        {
            _highlightPounce = target;
            RefreshDecodeHighlights();
        }

        if (_modem.TakePouncedDecode() is { } pounced)
        {
            if (!_settings.Current.Ft4.HoldTxFrequency)
                TxAudioHz = pounced.FreqHz;
            RxAudioHz = Math.Clamp(pounced.FreqHz, 200, 3000);
        }
    }

    [RelayCommand]
    private void ClearDecodes()
    {
        _modem.ClearDecodes();
        Decodes.Clear();
        CallsToMe.Clear();
        RxAudioHz = TxAudioHz;
        StatusLine = _l.Get("Ft4.Status.DecodesCleared");
    }

    [RelayCommand]
    private async Task SaveActivityAsync()
    {
        if (Decodes.Count == 0)
        {
            StatusLine = _l.Get("Ft4.Status.NoActivity");
            return;
        }

        var owner = App.MainWindow;
        var storage = Avalonia.Controls.TopLevel.GetTopLevel(owner)?.StorageProvider;
        if (storage is null)
        {
            StatusLine = _l.Get("Ft4.Status.SaveActivityFailed", "Storage unavailable.");
            return;
        }

        var stamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture);
        var file = await storage.SaveFilePickerAsync(new Avalonia.Platform.Storage.FilePickerSaveOptions
        {
            Title = _l.Get("Ft4.SaveActivity.Title"),
            SuggestedFileName = $"OscarWatch-FT4-{stamp}.txt",
            DefaultExtension = "txt",
            FileTypeChoices =
            [
                new Avalonia.Platform.Storage.FilePickerFileType(_l.Get("Ft4.SaveActivity.FileType"))
                {
                    Patterns = ["*.txt"],
                    MimeTypes = ["text/plain"]
                }
            ]
        }).ConfigureAwait(true);

        if (file is null)
            return;

        try
        {
            var text = _modem.BuildActivityText();
            await using var stream = await file.OpenWriteAsync().ConfigureAwait(true);
            await using var writer = new StreamWriter(stream);
            await writer.WriteAsync(text).ConfigureAwait(true);
            StatusLine = _l.Get("Ft4.Status.ActivitySaved", file.Name);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "FT4 save activity failed");
            StatusLine = _l.Get("Ft4.Status.SaveActivityFailed", ex.Message);
        }
    }

    [RelayCommand(CanExecute = nameof(CanManualLog))]
    private async Task ManualLogAsync()
    {
        await _modem.LogQsoAsync(manual: true, pendingTxMessage: CurrentTxMessage).ConfigureAwait(true);
        if (!string.IsNullOrWhiteSpace(_modem.Status))
            StatusLine = _modem.Status;
        else if (_modem.Sequencer?.TheirCall is not null)
            StatusLine = _l.Get("Ft4.Logged", _modem.Sequencer.TheirCall);
        ManualLogCommand.NotifyCanExecuteChanged();
    }

    public bool CanManualLog =>
        _modem.Sequencer?.TheirCall is not null
        && _modem.Sequencer.Phase is Ft4QsoPhase.InQso or Ft4QsoPhase.Finished;

    [RelayCommand]
    private void RefreshDevices()
    {
        RefreshAudioDevices();
        RefreshPttPorts();
    }

    /// <summary>Reload echo calibration rows and trim for the FT4 settings dialogue.</summary>
    public void RefreshEchoCalibration()
    {
        _loadingEchoCalibration = true;
        try
        {
            var focusedKey = ResolveFocusedTransponderKey();
            var keys = _settings.Current.Ft4.UplinkCalibrationKHzBySatellite
                .Keys
                .Where(k => !string.IsNullOrWhiteSpace(k))
                .Select(k => k.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (!string.IsNullOrEmpty(focusedKey)
                && !keys.Contains(focusedKey, StringComparer.OrdinalIgnoreCase))
                keys.Insert(0, focusedKey);

            EchoCalibrationEntries.Clear();
            foreach (var key in keys.OrderBy(EchoCalibrationListItem.BuildLabel, StringComparer.OrdinalIgnoreCase))
                EchoCalibrationEntries.Add(new EchoCalibrationListItem(key));

            var preferredKey = focusedKey;
            if (string.IsNullOrEmpty(preferredKey) && EchoCalibrationEntries.Count > 0)
                preferredKey = EchoCalibrationEntries[0].Key;

            SelectedEchoCalibrationEntry = EchoCalibrationEntries
                .FirstOrDefault(e => e.Key.Equals(preferredKey, StringComparison.OrdinalIgnoreCase));
            LoadEchoCalibrationHzForSelected();
        }
        finally
        {
            _loadingEchoCalibration = false;
        }

        OnPropertyChanged(nameof(HasEchoCalibrationSatellite));
        ClearEchoCalibrationCommand.NotifyCanExecuteChanged();
        ClearAllEchoCalibrationsCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand(CanExecute = nameof(CanClearEchoCalibration))]
    private void ClearEchoCalibration()
    {
        if (SelectedEchoCalibrationEntry is null)
            return;

        var label = SelectedEchoCalibrationEntry.Label;
        ApplyEchoCalibrationKHzToEntry(SelectedEchoCalibrationEntry, 0);
        _settings.RequestSave();
        RefreshEchoCalibration();
        RefreshEchoTrimReadout();
        StatusLine = _l.Get("Ft4.Status.EchoCleared", label);
    }

    private bool CanClearEchoCalibration() =>
        SelectedEchoCalibrationEntry is not null
        && Math.Abs(EchoCalibrationHz) > 0.01;

    [RelayCommand(CanExecute = nameof(CanClearAllEchoCalibrations))]
    private void ClearAllEchoCalibrations()
    {
        _settings.Current.Ft4.UplinkCalibrationKHzBySatellite.Clear();
        _settings.RequestSave();
        RefreshEchoCalibration();
        RefreshEchoTrimReadout();
        StatusLine = _l.Get("Ft4.Status.EchoClearedAll");
    }

    private bool CanClearAllEchoCalibrations() =>
        _settings.Current.Ft4.UplinkCalibrationKHzBySatellite.Count > 0;

    /// <summary>Waterfall double-click: decode the slot that just ended again, deep, over the whole slot.</summary>
    [RelayCommand]
    private void DecodeAgain() =>
        StatusLine = _modem.DecodeLastSlotAgain()
            ? _l.Get("Ft4.Status.DecodingAgain")
            : _l.Get("Ft4.Status.NothingToDecodeAgain");

    private void LoadEchoCalibrationHzForSelected()
    {
        var wasLoading = _loadingEchoCalibration;
        _loadingEchoCalibration = true;
        try
        {
            EchoCalibrationHz = SelectedEchoCalibrationEntry is null
                ? 0
                : ReadEchoCalibrationKHz(SelectedEchoCalibrationEntry) * 1000.0;
        }
        finally
        {
            _loadingEchoCalibration = wasLoading;
        }
    }

    /// <summary>
    /// Cumulative trim that is applied now, not the last correction.
    /// A trim on another satellite, or on a non-FT4 row, stays at zero.
    /// </summary>
    private void RefreshEchoTrimReadout()
    {
        var khz = 0d;
        var sat = ResolveFocusedSatelliteName();
        var mode = _frequencyOverlay.SelectedMode;
        if (sat is not null && Ft4SlotGate.IsFt4OperatingMode(mode))
            khz = _settings.Current.Ft4.GetUplinkCalibrationKHz(sat, mode);

        var signed = Ft4UplinkCalibration.FormatSignedHz(khz);
        EchoTrimText = _l.Get("Ft4.EchoTrim.Value", signed);
        EchoTrimActive = signed != "0";
    }

    private string? ResolveFocusedTransponderKey()
    {
        var sat = ResolveFocusedSatelliteName();
        var mode = _frequencyOverlay.SelectedMode;
        if (sat is null || !Ft4SlotGate.IsFt4OperatingMode(mode))
            return null;

        var key = Ft4UplinkCalibration.FormatTransponderKey(sat, mode);
        return key.Length > 0 ? key : null;
    }

    private double ReadEchoCalibrationKHz(EchoCalibrationListItem entry)
    {
        if (Ft4UplinkCalibration.TryParseTransponderKey(entry.Key, out var sat, out var mode))
            return _settings.Current.Ft4.GetUplinkCalibrationKHz(sat, mode);

        return _settings.Current.Ft4.GetUplinkCalibrationKHz(entry.Key);
    }

    private void ApplyEchoCalibrationKHzToEntry(EchoCalibrationListItem entry, double khz)
    {
        if (Ft4UplinkCalibration.TryParseTransponderKey(entry.Key, out var sat, out var mode))
            _settings.Current.Ft4.SetUplinkCalibrationKHz(sat, khz, mode);
        else
            _settings.Current.Ft4.SetUplinkCalibrationKHz(entry.Key, khz);
    }

    private string? ResolveFocusedSatelliteName()
    {
        var snap = _tracker.GetCurrent();
        if (!string.IsNullOrWhiteSpace(snap.SatelliteName)
            && snap.SatelliteName != "-"
            && snap.SatelliteName != "â€”")
            return snap.SatelliteName.Trim();

        var overlay = _frequencyOverlay.SatelliteName?.Trim();
        if (!string.IsNullOrWhiteSpace(overlay)
            && overlay != "-"
            && overlay != "â€”")
            return overlay;

        return null;
    }

    public void SetManualPttPrompt(string phase)
    {
        ManualPttPrompt = phase switch
        {
            "key" => _l.Get("Ft4.ManualKey"),
            "unkey" => _l.Get("Ft4.ManualUnkey"),
            _ => phase
        };
    }

    private void RefreshAudioDevices()
    {
        _loadingDevices = true;
        try
        {
            var defaultLabel = _l.Get("Ft4.Audio.SystemDefault");
            var savedIn = _settings.Current.Ft4.InputDeviceId ?? "";
            var savedInName = _settings.Current.Ft4.InputDeviceDisplayName ?? "";
            var savedOut = _settings.Current.Ft4.OutputDeviceId ?? "";
            var savedOutName = _settings.Current.Ft4.OutputDeviceDisplayName ?? "";

            InputDeviceOptions.Clear();
            InputDeviceOptions.Add(new Ft4AudioDeviceOption("", defaultLabel));
            foreach (var d in _modem.GetInputDevices())
                InputDeviceOptions.Add(new Ft4AudioDeviceOption(d.Id, d.DisplayName));

            OutputDeviceOptions.Clear();
            OutputDeviceOptions.Add(new Ft4AudioDeviceOption("", defaultLabel));
            foreach (var d in _modem.GetOutputDevices())
                OutputDeviceOptions.Add(new Ft4AudioDeviceOption(d.Id, d.DisplayName));

            SelectedInputDevice = FindAudioDeviceOption(InputDeviceOptions, savedIn, savedInName)
                ?? InputDeviceOptions[0];
            SelectedOutputDevice = FindAudioDeviceOption(OutputDeviceOptions, savedOut, savedOutName)
                ?? OutputDeviceOptions[0];
        }
        finally
        {
            _loadingDevices = false;
        }
    }

    private static Ft4AudioDeviceOption? FindAudioDeviceOption(
        IEnumerable<Ft4AudioDeviceOption> options,
        string? deviceId,
        string? deviceDisplayName)
    {
        if (!string.IsNullOrWhiteSpace(deviceId))
        {
            var byId = options.FirstOrDefault(o =>
                string.Equals(o.Id, deviceId, StringComparison.OrdinalIgnoreCase));
            if (byId is not null)
                return byId;
        }

        if (!string.IsNullOrWhiteSpace(deviceDisplayName))
        {
            var formattedSaved = OscarWatch.Recording.RecordingDeviceNameFormatter.Format(deviceDisplayName);
            var byDisplay = options.FirstOrDefault(o =>
            {
                if (string.IsNullOrWhiteSpace(o.Id))
                    return false;
                if (string.Equals(o.DisplayName, deviceDisplayName, StringComparison.OrdinalIgnoreCase))
                    return true;
                return string.Equals(
                    OscarWatch.Recording.RecordingDeviceNameFormatter.Format(o.DisplayName),
                    formattedSaved,
                    StringComparison.OrdinalIgnoreCase);
            });
            if (byDisplay is not null)
                return byDisplay;

            // Keep the saved choice visible when PortAudio no longer lists it.
            return new Ft4AudioDeviceOption(
                string.IsNullOrWhiteSpace(deviceId) ? deviceDisplayName : deviceId!,
                deviceDisplayName);
        }

        return null;
    }

    private void RefreshPttPorts()
    {
        var saved = _settings.Current.Ft4.SeparatePttPort?.Trim() ?? "";
        PttPortOptions.Clear();
        foreach (var port in SerialPortDiscovery.GetAvailablePorts(forceRefresh: true))
            PttPortOptions.Add(port);
        if (!string.IsNullOrEmpty(saved)
            && !PttPortOptions.Contains(saved, StringComparer.OrdinalIgnoreCase))
            PttPortOptions.Insert(0, saved);
        SeparatePttPort = saved;
        RefreshSeparatePttConflict();
    }

    private void OnModemChanged()
    {
        Dispatcher.UIThread.Post(() =>
        {
            OnPropertyChanged(nameof(WindowTitle));
            OnPropertyChanged(nameof(WaterfallSlotSeconds));
            if (!string.IsNullOrWhiteSpace(_modem.Status))
                StatusLine = _modem.Status;
            CurrentTxMessage = _modem.Sequencer?.CurrentTxMessage ?? CurrentTxMessage;
            TxEnabled = _modem.Sequencer?.TransmitEnabled == true;
            // Answering from a decode (pounce or auto reply) picks the slot opposite the caller.
            PreferEvenSlot = _modem.Sequencer?.PreferEvenSlot ?? PreferEvenSlot;
            IsTuning = _modem.IsTuning;
            // Posted after this slot's decode lines. Adopting the partner here, rather than
            // on the first inserted line, lets the opening call play when another station
            // in the same slot was shown first.
            NoteCallAlertPartner(_modem.Sequencer?.TheirCall);
            if (!string.IsNullOrEmpty(_modem.ManualPrompt))
                SetManualPttPrompt(_modem.ManualPrompt);
            SyncPounceState();
            OnPropertyChanged(nameof(CanManualLog));
            ManualLogCommand.NotifyCanExecuteChanged();
            SendReportCommand.NotifyCanExecuteChanged();
            Send73Command.NotifyCanExecuteChanged();
            // Auto echo calibration may have updated the stored trim.
            if (SelectedEchoCalibrationEntry is not null)
                LoadEchoCalibrationHzForSelected();
            ClearEchoCalibrationCommand.NotifyCanExecuteChanged();
            ClearAllEchoCalibrationsCommand.NotifyCanExecuteChanged();
        });
    }

    private void OnDecodesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        // Inserts are already posted to the UI thread. Syncing here paints the new
        // line in that same turn. A second post, or clearing and recreating every row,
        // left the background for the next decode to apply.
        if (Dispatcher.UIThread.CheckAccess())
            ShowDecodeListChange();
        else
            Dispatcher.UIThread.Post(ShowDecodeListChange);
    }

    private void ShowDecodeListChange()
    {
        // The sequencer has already chosen the caller before any line from this slot is
        // inserted, and one slot posts several lines. Adopting that partner on the first
        // line (often another station) made the real call look like a repeat, so the
        // sound stayed silent. OnModemChanged adopts the partner after these lines.
        var partnerBefore = _callAlertPartner;
        QsoPartnerCall = _modem.Sequencer?.TheirCall;
        SyncDecodeRows(partnerBefore);
        RefreshRxMarker();
    }

    private void NoteCallAlertPartner(string? partner)
    {
        if (!string.Equals(_callAlertPartner, partner, StringComparison.OrdinalIgnoreCase))
            _callAlert.NotePartnerChanged(_callAlertPartner, partner);
        _callAlertPartner = partner;
        QsoPartnerCall = partner;
    }

    private void MaybePlayCallAlert(Ft4DecodedMessage message, string? partnerBefore)
    {
        if (!CallAlertSoundEnabled)
            return;

        var age = DateTime.UtcNow - message.SlotUtc;
        if (age > Ft4CallAlert.RepeatQuietFor || age < TimeSpan.FromMinutes(-2))
            return;

        if (_callAlert.ShouldPlay(message, StationCallsign, partnerBefore))
            _alertSound.PlayCall();
    }

    /// <summary>
    /// Keep one row per modem message. New lines are inserted in place with their
    /// background already set, so existing rows are not thrown away and repainted later.
    /// Modem storage stays newest-first; the display may reverse that when
    /// <see cref="NewestDecodesAtBottom"/> is on.
    /// </summary>
    private void SyncDecodeRows(string? partnerBefore)
    {
        var messages = Ft4DecodeDisplayOrder.ForDisplay(_modem.Decodes, NewestDecodesAtBottom);
        var live = new HashSet<Ft4DecodedMessage>(messages, ReferenceEqualityComparer.Instance);
        for (var i = Decodes.Count - 1; i >= 0; i--)
        {
            if (!live.Contains(Decodes[i].Message))
                Decodes.RemoveAt(i);
        }

        for (var i = 0; i < messages.Count; i++)
        {
            var message = messages[i];
            if (i < Decodes.Count && ReferenceEquals(Decodes[i].Message, message))
                continue;

            var existing = -1;
            for (var j = i; j < Decodes.Count; j++)
            {
                if (ReferenceEquals(Decodes[j].Message, message))
                {
                    existing = j;
                    break;
                }
            }

            if (existing >= 0)
            {
                Decodes.Move(existing, i);
                continue;
            }

            var row = new Ft4DecodeRowViewModel(message, ShowDtWsjtxConvention, _modem.Profile.SlotSeconds);
            ApplyHighlight(row);
            Decodes.Insert(i, row);
            MaybePlayCallAlert(message, partnerBefore);
        }

        while (Decodes.Count > messages.Count)
            Decodes.RemoveAt(Decodes.Count - 1);

        SyncCallsToMeRows();
    }

    /// <summary>
    /// Keep <see cref="CallsToMe"/> as the matching rows of <see cref="Decodes"/>, in the same order.
    /// Rows are inserted in place so the list scrolls to a new line the same way as the full list.
    /// </summary>
    private void SyncCallsToMeRows()
    {
        var mine = StationCallsign;
        var wanted = Decodes.Where(r => Ft4CallingMeColumn.Includes(r.Message, mine)).ToList();
        var keep = new HashSet<Ft4DecodeRowViewModel>(wanted, ReferenceEqualityComparer.Instance);
        for (var i = CallsToMe.Count - 1; i >= 0; i--)
        {
            if (!keep.Contains(CallsToMe[i]))
                CallsToMe.RemoveAt(i);
        }

        for (var i = 0; i < wanted.Count; i++)
        {
            if (i < CallsToMe.Count && ReferenceEquals(CallsToMe[i], wanted[i]))
                continue;

            var existing = CallsToMe.IndexOf(wanted[i]);
            if (existing >= 0)
                CallsToMe.Move(existing, i);
            else
                CallsToMe.Insert(i, wanted[i]);
        }

        MarkSlotDividers();
    }

    /// <summary>
    /// Mark the first displayed row of each slot in Band activity and Calling me separately.
    /// The two lists share row objects, so each list uses its own neighbours.
    /// </summary>
    private void MarkSlotDividers()
    {
        if (!ShowSlotDividers)
        {
            foreach (var row in Decodes)
            {
                row.StartsBandSlot = false;
                row.StartsCallsToMeSlot = false;
            }

            return;
        }

        DateTime? previousBand = null;
        foreach (var row in Decodes)
        {
            var slot = row.Message.SlotUtc;
            row.StartsBandSlot = Ft4SlotDivider.StartsGroup(slot, previousBand);
            previousBand = slot;
        }

        DateTime? previousCalls = null;
        foreach (var row in CallsToMe)
        {
            var slot = row.Message.SlotUtc;
            row.StartsCallsToMeSlot = Ft4SlotDivider.StartsGroup(slot, previousCalls);
            previousCalls = slot;
        }

        // Rows only on Band activity must not keep a stale Calling me header flag.
        var inCalls = new HashSet<Ft4DecodeRowViewModel>(CallsToMe, ReferenceEqualityComparer.Instance);
        foreach (var row in Decodes)
        {
            if (!inCalls.Contains(row))
                row.StartsCallsToMeSlot = false;
        }
    }

    private void RefreshDecodeHighlights()
    {
        foreach (var row in Decodes)
            ApplyHighlight(row);
    }

    private void ApplyHighlight(Ft4DecodeRowViewModel row) =>
        row.RefreshHighlight(
            StationCallsign,
            QsoPartnerCall,
            CallingMeColour,
            ReplyingColour,
            NewCallColour,
            NewGridColour,
            CqColour,
            _workedCalls,
            _workedGridFields,
            _finishedPartners,
            CallingMeTextColour,
            ReplyingTextColour,
            NewCallTextColour,
            NewGridTextColour,
            CqTextColour,
            TxTextColour,
            _highlightPounce,
            NewOnSatelliteColour,
            NewOnSatelliteTextColour,
            _workedOnThisSatellite);

    private void OnLogbookQsosChanged(long logbookId) => _ = RefreshWorkedSetsAsync();

    private void OnActiveLogbookChanged()
    {
        WorkedLookupActiveLogbookOnly = _settings.Current.QsoLogbook.WorkedLookupActiveLogbookOnly;
        NotifyOperatingIdentityChanged();
        _ = RefreshWorkedSetsAsync();
    }

    private void NotifyOperatingIdentityChanged()
    {
        OnPropertyChanged(nameof(StationCallsign));
        OnPropertyChanged(nameof(StationGrid));
        RefreshCqModifierDisplay();
        SyncCallsToMeRows();
        _modem.NoteOperatingCallsign();
        TryStartWhenStationReady();
    }

    private void RefreshWorkedSetsIfScopeChanged()
    {
        if (!string.Equals(_workedSetsScope, CurrentWorkedSetsScope(), StringComparison.Ordinal))
            _ = RefreshWorkedSetsAsync();
    }

    private string CurrentWorkedSetsScope()
    {
        var sat = ResolveFocusedSatelliteName() ?? "";
        var mode = _modem.Profile.Mode ?? "";
        var book = !_settings.Current.QsoLogbook.WorkedLookupActiveLogbookOnly
            ? "all"
            : _activeLogbook.ActiveLogbookId?.ToString() ?? "none";
        return book + "\u001f" + sat + "\u001f" + mode;
    }

    private async Task RefreshWorkedSetsAsync()
    {
        var generation = Interlocked.Increment(ref _workedSetsGeneration);
        try
        {
            var lookupActiveOnly = _settings.Current.QsoLogbook.WorkedLookupActiveLogbookOnly;
            var (satellite, mode, logbookId) = await Dispatcher.UIThread.InvokeAsync(() =>
            {
                _workedSetsScope = CurrentWorkedSetsScope();
                return (
                    ResolveFocusedSatelliteName(),
                    _modem.Profile.Mode ?? "",
                    lookupActiveOnly ? _activeLogbook.ActiveLogbookId : null);
            });

            var (calls, grids) = await LoadWorkedCallAndGridFieldsAsync().ConfigureAwait(false);
            IReadOnlySet<string>? satelliteCalls = null;
            if (!string.IsNullOrWhiteSpace(satellite) && !string.IsNullOrWhiteSpace(mode))
            {
                if (lookupActiveOnly && logbookId is null)
                    satelliteCalls = new HashSet<string>(StringComparer.Ordinal);
                else
                    satelliteCalls = await _logbook.LoadWorkedCallsForSatelliteModeAsync(
                        satellite,
                        mode,
                        lookupActiveOnly ? logbookId : null).ConfigureAwait(false);
            }

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (generation != _workedSetsGeneration)
                    return;

                _workedCalls = calls;
                _workedGridFields = grids;
                _workedOnThisSatellite = satelliteCalls;
                RefreshDecodeHighlights();
            });
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "FT4 worked-call / grid refresh failed");
        }
    }

    private Task<(IReadOnlySet<string> Calls, IReadOnlySet<string> GridFields)> LoadWorkedCallAndGridFieldsAsync()
    {
        if (!_settings.Current.QsoLogbook.WorkedLookupActiveLogbookOnly)
            return _logbook.LoadWorkedCallAndGridFieldsAsync();

        if (_activeLogbook.ActiveLogbookId is not long id)
        {
            IReadOnlySet<string> empty = new HashSet<string>(StringComparer.Ordinal);
            return Task.FromResult((empty, empty));
        }

        return _logbook.LoadWorkedCallAndGridFieldsAsync(id);
    }

    private void SyncOscarWatchSpotAvailability()
    {
        var available = Ft4OscarWatchSpots.HasApiToken(_settings.Current.SatelliteStatus.ApiToken);
        if (available != OscarWatchSpotsTokenAvailable)
            OscarWatchSpotsTokenAvailable = available;
        if (!available && OscarWatchSpotsEnabled)
            OscarWatchSpotsEnabled = false;
    }

    public Ft4StationSetupViewModel CreateStationSetup() =>
        new(_settings, _l, StationSetupFocusCallsign);

    /// <summary>Call after station details are saved so listening can start without reopening the window.</summary>
    public void OnStationDetailsSaved()
    {
        NotifyOperatingIdentityChanged();
        if (_windowOpen && !_modem.IsRunning)
            StartSession();
    }

    private void ShowStationSetup(Ft4StationGap gap)
    {
        _waitingForStation = true;
        StationSetupFocusCallsign = gap != Ft4StationGap.Locator;
        var message = gap switch
        {
            Ft4StationGap.Callsign => _l.Get("Ft4.Station.NeedCallsign"),
            Ft4StationGap.Locator => _l.Get("Ft4.Station.NeedLocator"),
            _ => _l.Get("Ft4.Station.NeedBoth")
        };
        StationSetupMessage = message;
        StationSetupMissing = true;
        StatusLine = message;
        WaterfallStatusText = "";
    }

    private void TryStartWhenStationReady()
    {
        if (!_waitingForStation || _modem.IsRunning)
            return;
        if (Ft4StationIdentity.Gap(StationCallsign, StationGrid) != Ft4StationGap.None)
            return;

        _waitingForStation = false;
        StartSession();
    }

    private readonly float[] _spectrumBufA = new float[Ft4WaterfallControl.SpectrumColumns];
    private readonly float[] _spectrumBufB = new float[Ft4WaterfallControl.SpectrumColumns];
    private bool _useSpectrumBufA;
    private string? _lastTxMessageWatermark;
    private bool? _lastHasDoppler;
    private int _slowUiTickCounter;
    private const int SlowUiTickModulo = 10; // 100 ms * 10 = ~1 Hz for slow-changing status checks

    private void RefreshUiTick()
    {
        if (_windowOpen)
            TryStartWhenStationReady();

        var runSlowChecks = _slowUiTickCounter == 0;
        _slowUiTickCounter = (_slowUiTickCounter + 1) % SlowUiTickModulo;

        if (runSlowChecks)
            SyncOscarWatchSpotAvailability();

        var utc = Ft4Clock.UtcNow;
        var slotSeconds = _modem.Profile.SlotSeconds;
        var slotStart = Ft4SlotClock.SlotStartUtc(utc, slotSeconds);
        var into = Ft4SlotClock.SecondsIntoSlot(utc, slotSeconds);
        var even = Ft4SlotClock.IsEvenSlot(slotStart, slotSeconds);
        SlotClockText = $"{slotStart:HH:mm:ss.f} UTC  +{into:0.0}s  {(even ? "even" : "odd")}";
        if (runSlowChecks)
        {
            ClockSourceText = Ft4Clock.MeasuredOffset is not { } measured
                ? _l.Get("Ft4.ClockSource.Pc")
                : Ft4Clock.UsingGps
                    ? _l.Get("Ft4.ClockSource.Gps", -measured.TotalSeconds)
                    : _l.Get("Ft4.ClockSource.PcGpsAgrees");
        }

        var progress = Math.Clamp(100.0 * into / slotSeconds, 0, 100);
        SlotProgressPercent = progress;
        SlotProgressText = $"{progress:0}%";
        IsTxSlot = _modem.IsLiveTransmitSlot(utc);
        SlotPeriodLabel = IsTxSlot ? _l.Get("Ft4.Slot.Tx") : _l.Get("Ft4.Slot.Rx");

        var watermark = TxMessageWatermark;
        if (!string.Equals(watermark, _lastTxMessageWatermark, StringComparison.Ordinal))
        {
            _lastTxMessageWatermark = watermark;
            OnPropertyChanged(nameof(TxMessageWatermark));
        }

        DopplerUplinkText = string.IsNullOrWhiteSpace(_frequencyOverlay.RadioTransmitText)
            ? "-"
            : _frequencyOverlay.RadioTransmitText;
        DopplerDownlinkText = string.IsNullOrWhiteSpace(_frequencyOverlay.RadioReceiveText)
            ? "-"
            : _frequencyOverlay.RadioReceiveText;

        var hasDoppler = HasDoppler;
        if (_lastHasDoppler != hasDoppler)
        {
            _lastHasDoppler = hasDoppler;
            OnPropertyChanged(nameof(HasDoppler));
        }

        if (runSlowChecks)
        {
            RefreshEchoTrimReadout();
            RefreshWorkedSetsIfScopeChanged();
        }

        if (_modem.IsRunning)
        {
            if (runSlowChecks)
            {
                _modem.RefreshSatelliteEligibility();

                var snap = _tracker.GetCurrent();
                var sat = string.IsNullOrWhiteSpace(snap.SatelliteName) ? null : snap.SatelliteName;
                WaterfallStatusText = sat is null
                    ? _l.Get("Ft4.Waterfall.Listening")
                    : _l.Get("Ft4.Waterfall.ListeningSat", sat);
            }

            var speed = Ft4Settings.ClampWaterfallSpeed(
                SelectedWaterfallSpeed?.Value ?? Ft4Settings.DefaultWaterfallSpeed);
            _waterfallTicksSinceRow++;
            if (_waterfallTicksSinceRow >= Ft4Settings.WaterfallTicksPerRow(speed))
            {
                _waterfallTicksSinceRow = 0;
                var bins = _useSpectrumBufA ? _spectrumBufA : _spectrumBufB;
                if (_modem.TryBuildSpectrum(bins))
                {
                    _useSpectrumBufA = !_useSpectrumBufA;
                    SpectrumBins = bins;
                }
            }
        }

        TxPlaybackPeakPercent = Math.Clamp(_modem.TxPlaybackPeak * 100.0, 0, 100);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _uiTimer.Stop();
        _modem.Changed -= OnModemChanged;
        ((INotifyCollectionChanged)_modem.Decodes).CollectionChanged -= OnDecodesChanged;
        _logbook.QsosChanged -= OnLogbookQsosChanged;
        _activeLogbook.Changed -= OnActiveLogbookChanged;
        _ = StopSessionAsync();
    }
}

public sealed record Ft4WaterfallSpeedOption(int Value, string Label)
{
    public override string ToString() => Label;
}

public sealed record Ft4DecodeLayoutOption(Ft4DecodeLayout Value, string Label)
{
    public override string ToString() => Label;
}

/// <summary>A CQ word preset. <see cref="Word"/> is null for Custom.</summary>
public sealed record Ft4CqModifierOption(string? Word, string Label)
{
    public bool IsCustom => Word is null;

    public override string ToString() => Label;
}

public sealed record PttMethodOption(PttMethod Value, string Label)
{
    public override string ToString() => Label;
}

public sealed record PttLineOption(PttLine Value, string Label)
{
    public override string ToString() => Label;
}

public sealed record Ft4AudioDeviceOption(string Id, string DisplayName)
{
    public override string ToString() => DisplayName;
}

public sealed class EchoCalibrationListItem
{
    public EchoCalibrationListItem(string key)
    {
        Key = key;
        Label = BuildLabel(key);
    }

    public string Key { get; }

    public string Label { get; }

    public static string BuildLabel(string key) => Ft4UplinkCalibration.FormatDisplayLabel(key);

    public override string ToString() => Label;
}
