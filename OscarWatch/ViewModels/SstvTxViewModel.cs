using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OscarWatch.Core.Hardware;
using OscarWatch.Core.Services;
using OscarWatch.Core.Sstv;
using OscarWatch.Core.Sstv.Tx;
using OscarWatch.Localization;
using OscarWatch.Services;
using OscarWatch.Sstv;
using Serilog;

namespace OscarWatch.ViewModels;

public sealed record SstvTxChoice<T>(T Value, string Label)
{
    public override string ToString() => Label;
}

public sealed record SstvTxTemplateItem(string Label, SstvTxStarter? Starter, SstvTxTemplateInfo? Saved)
{
    public override string ToString() => Label;
}

public sealed record SstvTxHistoryItem(SstvTxHistoryEntry Entry, string Label)
{
    public override string ToString() => Label;
}

/// <summary>The transmit tab of OscarWatch SSTV: picture builder, templates, history and sending.</summary>
public sealed partial class SstvTxViewModel : ViewModelBase, IDisposable
{
    private static readonly ILogger Log = Serilog.Log.ForContext<SstvTxViewModel>();

    private readonly ISettingsService _settings;
    private readonly ILocalizationService _l;
    private readonly ISstvTxHost _host;
    private readonly SstvTransmitService _service;
    private readonly Func<string?, TimeSpan?> _timeToLos;
    private readonly Func<string> _folder;
    private readonly Func<IReadOnlyList<string>> _ports;
    private readonly QsoLogbookEntryBridge? _logbook;
    private readonly SstvTxComposer _composer = new();
    private CancellationTokenSource? _loopback;
    private bool _loadingDevices;
    private bool _dirty;
    private bool _confirmLong;
    private bool _disposed;
    private long _lastGateMs = long.MinValue / 2;
    private long _lastLosMs = long.MinValue / 2;
    private string? _losNorad;
    private (DateTime At, TimeSpan? Left) _los;
    private int _shownMinute = -1;
    private string _shownSatellite = "";

    public SstvTxViewModel(
        ISettingsService settings,
        ILocalizationService localization,
        ISstvTxHost host,
        SstvTransmitService service,
        Func<string> folder,
        Func<string?, TimeSpan?>? timeToLos = null,
        Func<IReadOnlyList<string>>? ports = null,
        QsoLogbookEntryBridge? logbook = null)
    {
        _logbook = logbook;
        _settings = settings;
        _l = localization;
        _host = host;
        _service = service;
        _folder = folder;
        _timeToLos = timeToLos ?? (_ => null);
        _ports = ports ?? (() => []);
        SstvTxFonts.EnsureLoaded();

        var s = settings.Current.Sstv;
        _selectedMode = s.GetTxMode();
        _txLevel = SstvSettings.ClampTxLevel(s.TxLevel);
        _pttLeadMs = Math.Clamp(s.PttLeadMs, 0, PttOptions.MaxTimingMs);
        _pttTailMs = Math.Clamp(s.PttTailMs, 0, PttOptions.MaxTimingMs);
        _pttInvert = s.PttInvert;
        _blockBelowHorizon = s.BlockTxBelowHorizon;
        _separatePttPort = s.SeparatePttPort ?? "";
        PttMethodOptions = Enum.GetValues<PttMethod>().Select(m => new PttMethodOption(m, _l.Get($"Ft4.Ptt.{m}"))).ToList();
        PttLineOptions = [new(PttLine.Rts, _l.Get("Ft4.Ptt.Rts")), new(PttLine.Dtr, _l.Get("Ft4.Ptt.Dtr"))];
        _selectedPttMethod = PttMethodOptions.FirstOrDefault(o => o.Value == s.PttMethod) ?? PttMethodOptions[0];
        _selectedPttLine = PttLineOptions.FirstOrDefault(o => o.Value == s.PttLine) ?? PttLineOptions[0];
        _shareOwnEcho = s.ShareOwnEcho;
        DuplexOptions = Enum.GetValues<SstvDuplexMode>().Select(m => new SstvTxChoice<SstvDuplexMode>(m, _l.Get($"Terminal.Modem.Duplex.{m}"))).ToList();
        _selectedDuplex = DuplexOptions.FirstOrDefault(o => o.Value == s.Duplex) ?? DuplexOptions[0];
        ToolOptions = Choices<SstvTxTool>("Sstv.Tx.Tool.");
        FitOptions = Choices<SstvTxFit>("Sstv.Tx.Fit.");
        AlignOptions = Choices<SstvTxAlign>("Sstv.Tx.Align.");
        _selectedTool = ToolOptions[0];
        FontOptions = [new("", _l.Get("Sstv.Tx.FontDefault")), .. SstvTxComposer.FontFamilies().Select(f => new SstvTxChoice<string>(f, f))];

        SstvTxDocument? draft = null;
        Try("load draft", () => draft = Store.LoadDraft() is { } d ? SstvTxStarterTemplates.RefreshLogo(d, () => SstvTxFonts.Logo) : null, quiet: true);
        Editor = new SstvTxEditor(draft ?? SstvTxStarterTemplates.Create(SstvTxStarter.CallsignBar))
        {
            Width = _selectedMode.Width,
            Height = _selectedMode.Height,
        };
        Editor.Changed += OnEdited;
        RefreshDevices();
        RefreshLists();
        SyncEditor();
        Render();
        RefreshGate();
    }

    public SstvTxEditor Editor { get; }
    public IReadOnlyList<SstvMode> Modes => SstvModeTable.All;
    public IReadOnlyList<PttMethodOption> PttMethodOptions { get; }
    public IReadOnlyList<PttLineOption> PttLineOptions { get; }
    public ObservableCollection<Ft4AudioDeviceOption> OutputDeviceOptions { get; } = [];
    public ObservableCollection<string> PttPortOptions { get; } = [];
    public ObservableCollection<SstvTxTemplateItem> Templates { get; } = [];
    public ObservableCollection<SstvTxHistoryItem> History { get; } = [];

    /// <summary>The composed picture, exactly as it will be sent.</summary>
    public SstvImage? Preview { get; private set; }

    /// <summary>Raised when the canvas should redraw.</summary>
    public event Action? CanvasChanged;

    private SstvTxStore Store => new(_folder());
    private SstvSettings S => _settings.Current.Sstv;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DurationText), nameof(CanvasResolutionText))]
    private SstvMode _selectedMode;

    [ObservableProperty] private Ft4AudioDeviceOption? _selectedOutputDevice;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TxLevelPercentText))]
    private double _txLevel;
    [ObservableProperty] private int _pttLeadMs;
    [ObservableProperty] private int _pttTailMs;
    [ObservableProperty] private bool _pttInvert;
    [ObservableProperty] private bool _blockBelowHorizon;
    [ObservableProperty] private PttLineOption _selectedPttLine;
    [ObservableProperty] private string? _separatePttPort;
    public IReadOnlyList<SstvTxChoice<SstvDuplexMode>> DuplexOptions { get; }
    [ObservableProperty] private SstvTxChoice<SstvDuplexMode> _selectedDuplex;
    [ObservableProperty] private bool _shareOwnEcho;

    /// <summary>True while the side panel shows the live downlink rather than a loopback.</summary>
    [ObservableProperty] private bool _showingDownlink;

    public void ShowDownlink(SstvImage? image, string text)
    {
        if (!ShowingDownlink || _disposed)
            return;
        if (image is not null)
            LoopbackImage = image;
        LoopbackText = text;
    }
    [ObservableProperty] private string _portConflictText = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowLineOptions), nameof(ShowSeparatePort))]
    private PttMethodOption _selectedPttMethod;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ResetQsoCommand), nameof(LogQsoCommand))]
    private string _toCallsign = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ResetQsoCommand))]
    private string _report = "595";

    [ObservableProperty] private bool _showGuides;
    [ObservableProperty] private string _statusText = "";
    [ObservableProperty] private string _gateText = "";
    [ObservableProperty] private string _warningText = "";
    [ObservableProperty] private string _progressText = "";
    [ObservableProperty] private double _progressPercent;
    [ObservableProperty] private string _templateName = "";
    [ObservableProperty] private string _loopbackText = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEdit), nameof(IsGateReady), nameof(IsGateBlocked))]
    [NotifyCanExecuteChangedFor(nameof(TransmitCommand), nameof(AbortCommand), nameof(LoopbackCommand))]
    private bool _isTransmitting;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsGateReady), nameof(IsGateBlocked))]
    [NotifyCanExecuteChangedFor(nameof(TransmitCommand))]
    private bool _gateOpen;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(LoopbackCommand))]
    private bool _isLooping;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanDeleteTemplate))]
    [NotifyCanExecuteChangedFor(nameof(LoadTemplateCommand), nameof(DeleteTemplateCommand))]
    private SstvTxTemplateItem? _selectedTemplate;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanDeleteHistory))]
    [NotifyCanExecuteChangedFor(nameof(LoadHistoryCommand), nameof(DeleteHistoryCommand))]
    private SstvTxHistoryItem? _selectedHistory;

    [ObservableProperty] private SstvImage? _loopbackImage;

    public bool CanEdit => !IsTransmitting;
    public bool IsGateReady => GateOpen && !IsTransmitting;
    public bool IsGateBlocked => !GateOpen && !IsTransmitting;
    public bool ShowLineOptions => SelectedPttMethod?.Value is PttMethod.CatPortHandshake or PttMethod.SeparateComPort;
    public bool ShowSeparatePort => SelectedPttMethod?.Value == PttMethod.SeparateComPort;
    public string DurationText => $"{SelectedMode.Width}×{SelectedMode.Height}  {Clock(TimeSpan.FromSeconds(SstvEncoder.DurationSeconds(SelectedMode)))}";
    public string CanvasResolutionText => $"{SelectedMode.Width}×{SelectedMode.Height}";
    public string TxLevelPercentText => string.Create(CultureInfo.InvariantCulture, $"{Math.Round(TxLevel * 100):0}%");

    /// <summary>Fraction of the picture height already sent, or null when idle.</summary>
    public double? SentFraction { get; private set; }

    private static string Clock(TimeSpan t)
    {
        var s = (int)Math.Ceiling(t.TotalSeconds);
        return string.Create(CultureInfo.InvariantCulture, $"{s / 60}:{s % 60:00}");
    }

    private List<SstvTxChoice<T>> Choices<T>(string prefix) where T : struct, Enum =>
        Enum.GetValues<T>().Select(v => new SstvTxChoice<T>(v, _l.Get(prefix + v))).ToList();

    private SstvTxMacroContext Macros()
    {
        var gs = _settings.Current.GroundStation;
        return new SstvTxMacroContext(gs.Callsign ?? "", gs.GridSquare ?? "", _host.ReadStation().SatelliteName,
            DateTime.UtcNow, ToCallsign ?? "", Report ?? "", SelectedMode.Name);
    }

    private void Render(SstvTxMacroContext? macros = null)
    {
        if (_disposed)
            return;
        macros ??= Macros();
        _shownMinute = macros.Utc.Minute;
        _shownSatellite = macros.Satellite;
        Preview = _composer.Compose(Editor.Document, SelectedMode, macros);
        CanvasChanged?.Invoke();
    }

    private void Save(Action<SstvSettings> apply)
    {
        apply(S);
        _settings.RequestSave();
        RefreshGate();
    }

    partial void OnSelectedModeChanged(SstvMode value)
    {
        if (value is null)
            return;
        Editor.Width = value.Width;
        Editor.Height = value.Height;
        _confirmLong = false;
        LoopbackImage = null;
        LoopbackText = "";
        Save(s => s.TxMode = value.Id.ToString());
        Render();
    }

    partial void OnToCallsignChanged(string value) => Render();
    partial void OnReportChanged(string value) => Render();
    partial void OnShowGuidesChanged(bool value) => CanvasChanged?.Invoke();

    private bool CanResetQso() => !string.IsNullOrEmpty(ToCallsign) || !string.Equals(Report, "595", StringComparison.Ordinal);

    [RelayCommand(CanExecute = nameof(CanResetQso))]
    private void ResetQso()
    {
        ToCallsign = "";
        Report = "595";
    }

    private bool CanLogQso()
    {
        var call = ToCallsign?.Trim() ?? "";
        return _logbook is not null && call.Length > 0
            && !string.Equals(call.Split(' ')[0], "CQ", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Open the logbook with this contact filled in. The operator saves it there.</summary>
    [RelayCommand(CanExecute = nameof(CanLogQso))]
    private void LogQso()
    {
        if (_logbook is null || !CanLogQso())
            return;
        var call = ToCallsign.Trim().ToUpperInvariant();
        var result = _logbook.FillSstv(new SstvQsoDraft(call, Report?.Trim() ?? "", SelectedMode.Name));
        StatusText = result switch
        {
            QsoLogbookFillResult.Filled => _l.Get("Cw.Logbook.FilledCall", call),
            QsoLogbookFillResult.OpeningLogbook => _l.Get("Cw.Logbook.Opening", call),
            _ => _l.Get("Cw.Logbook.Editing"),
        };
    }

    partial void OnTxLevelChanged(double value)
    {
        _service.SetLevel(value);
        Save(s => s.TxLevel = SstvSettings.ClampTxLevel(value));
    }

    partial void OnPttLeadMsChanged(int value) => Save(s => s.PttLeadMs = value);
    partial void OnPttTailMsChanged(int value) => Save(s => s.PttTailMs = value);
    partial void OnPttInvertChanged(bool value) => Save(s => s.PttInvert = value);
    partial void OnShareOwnEchoChanged(bool value) => Save(s => s.ShareOwnEcho = value);

    partial void OnSelectedDuplexChanged(SstvTxChoice<SstvDuplexMode> value)
    {
        if (value is not null) Save(s => s.Duplex = value.Value);
    }

    partial void OnBlockBelowHorizonChanged(bool value) => Save(s => s.BlockTxBelowHorizon = value);

    partial void OnSelectedPttMethodChanged(PttMethodOption value)
    {
        if (value is not null) Save(s => s.PttMethod = value.Value);
    }

    partial void OnSelectedPttLineChanged(PttLineOption value)
    {
        if (value is not null) Save(s => s.PttLine = value.Value);
    }

    partial void OnSeparatePttPortChanged(string? value)
    {
        if (!_loadingDevices && value is not null) Save(s => s.SeparatePttPort = value);
    }

    partial void OnSelectedOutputDeviceChanged(Ft4AudioDeviceOption? value)
    {
        if (_loadingDevices || value is null)
            return;
        Save(s =>
        {
            s.OutputDeviceId = value.Id;
            s.OutputDeviceDisplayName = value.Id.Length == 0 ? "" : value.DisplayName;
        });
    }

    [RelayCommand]
    private void RefreshDevices()
    {
        _loadingDevices = true;
        try
        {
            OutputDeviceOptions.Clear();
            OutputDeviceOptions.Add(new Ft4AudioDeviceOption("", _l.Get("Ft4.Audio.SystemDefault")));
            Try("list outputs", () =>
            {
                foreach (var d in _service.Audio.GetOutputDevices())
                    OutputDeviceOptions.Add(new Ft4AudioDeviceOption(d.Id, d.DisplayName));
            }, quiet: true);
            var id = S.OutputDeviceId ?? "";
            var name = S.OutputDeviceDisplayName ?? "";
            var match = OutputDeviceOptions.FirstOrDefault(o => o.Id.Length > 0 && string.Equals(o.Id, id, StringComparison.OrdinalIgnoreCase))
                ?? OutputDeviceOptions.FirstOrDefault(o => o.Id.Length > 0 && name.Length > 0 && string.Equals(o.DisplayName, name, StringComparison.OrdinalIgnoreCase));
            if (match is null && id.Length > 0)
            {
                // Keep a missing radio soundcard selected, so audio is not quietly sent to the speakers.
                match = new Ft4AudioDeviceOption(id, name.Length > 0 ? name : id);
                OutputDeviceOptions.Add(match);
            }

            SelectedOutputDevice = match ?? OutputDeviceOptions[0];

            var port = S.SeparatePttPort ?? "";
            PttPortOptions.Clear();
            Try("list ports", () => { foreach (var p in _ports()) PttPortOptions.Add(p); }, quiet: true);
            if (port.Length > 0 && !PttPortOptions.Contains(port))
                PttPortOptions.Insert(0, port);
            SeparatePttPort = port.Length > 0 ? port : null;
        }
        finally
        {
            _loadingDevices = false;
        }
    }

    /// <summary>Called from the window timer.</summary>
    public void Tick()
    {
        if (_disposed)
            return;
        if (IsTransmitting)
        {
            var (fraction, line, remaining) = _service.Progress;
            ProgressPercent = fraction * 100;
            var text = line < 0 ? _l.Get("Sstv.Tx.Header") : _l.Get("Sstv.Line", line, SelectedMode.TransmittedLines);
            ProgressText = $"{text}  −{Clock(remaining)}";
            if (_service.ManualPrompt)
                StatusText = _l.Get("Ft4.ManualKey");
            SentFraction = Math.Max(0, line) / (double)SelectedMode.TransmittedLines;
            CanvasChanged?.Invoke();
            return;
        }

        var now = Environment.TickCount64;
        if (now - _lastGateMs < 1000)
            return;
        _lastGateMs = now;
        RefreshGate();
        if (DateTime.UtcNow.Minute != _shownMinute || _host.ReadStation().SatelliteName != _shownSatellite)
            Render();
    }

    public void RefreshGate()
    {
        if (_disposed || IsTransmitting)
            return;
        PortConflictText = ShowSeparatePort ? _host.DescribePortConflict(S.SeparatePttPort ?? "") ?? "" : "";
        var block = _service.CheckGate();
        GateOpen = block == SstvTxBlock.None;
        var station = _host.ReadStation();
        GateText = GateOpen
            ? _l.Get("Sstv.Tx.Ready", station.SatelliteName, station.Transponder, (station.UplinkHz / 1e6).ToString("0.000", CultureInfo.CurrentCulture))
                + ", " + _l.Get(_service.UsesFullDuplex(station) ? "Terminal.Modem.Duplex.FullShort" : "Terminal.Modem.Duplex.HalfShort")
            : BlockText(block);

        WarningText = "";
        if (!GateOpen)
        {
            _confirmLong = false;
            return;
        }

        var now = Environment.TickCount64;
        if (station.NoradId != _losNorad || now - _lastLosMs > 10000)
        {
            _losNorad = station.NoradId;
            _lastLosMs = now;
            _los = (DateTime.UtcNow, _timeToLos(station.NoradId));
        }

        if (_los.Left is { } left)
        {
            left -= DateTime.UtcNow - _los.At;
            if (left < TimeSpan.Zero) left = TimeSpan.Zero;
            if (SstvTxGate.OutlastsPass(SstvTxGate.Airtime(SelectedMode, S.ToPttOptions()), left))
                WarningText = _l.Get("Sstv.Tx.PassShort", Clock(left));
        }

        if (WarningText.Length == 0)
            _confirmLong = false;
    }

    private string BlockText(SstvTxBlock block) => _l.Get($"Sstv.Tx.Block.{block}");

    private bool CanTransmit() => GateOpen && !IsTransmitting;

    [RelayCommand(CanExecute = nameof(CanTransmit))]
    private async Task TransmitAsync()
    {
        RefreshGate();
        if (!GateOpen)
            return;
        if (WarningText.Length > 0 && !_confirmLong)
        {
            _confirmLong = true;
            StatusText = _l.Get("Sstv.Tx.ConfirmLong");
            return;
        }

        _confirmLong = false;
        Editor.PointerUp();
        var mode = SelectedMode;
        var macros = Macros();
        var doc = Editor.Document.Clone();
        Render(macros);
        var image = Preview!;
        var manual = S.PttMethod == PttMethod.Manual;
        ShowingDownlink = false;
        if (_service.UsesFullDuplex(_host.ReadStation()))
        {
            _loopback?.Cancel();
            LoopbackImage = null;
            LoopbackText = "";
            ShowingDownlink = true;
            SideTab = 2;
        }

        IsTransmitting = true;
        ProgressPercent = 0;
        ProgressText = "";
        StatusText = _l.Get("Sstv.Tx.Sending", mode.Name);
        SstvTxResult result;
        try
        {
            result = await _service.TransmitAsync(mode, image).ConfigureAwait(true);
        }
        finally
        {
            IsTransmitting = false;
            SentFraction = null;
            ProgressText = "";
            CanvasChanged?.Invoke();
        }

        if (_disposed)
            return;
        StatusText = result.Outcome switch
        {
            SstvTxOutcome.Sent => _l.Get("Sstv.Tx.Sent", mode.Name),
            SstvTxOutcome.Refused => BlockText(result.Block),
            SstvTxOutcome.Stopped => _l.Get("Sstv.Tx.Stopped", BlockText(result.Block)),
            SstvTxOutcome.Watchdog => _l.Get("Sstv.Tx.Watchdog"),
            SstvTxOutcome.Failed => _l.Get("Sstv.Tx.Failed", result.Detail ?? ""),
            _ => _l.Get("Sstv.Tx.Aborted"),
        };
        if (manual && result.Outcome != SstvTxOutcome.Refused)
            StatusText += " " + _l.Get("Ft4.ManualUnkey");
        if (result.Outcome == SstvTxOutcome.Sent)
        {
            Try("save history", () => Store.AddHistory(image, doc, mode, macros));
            RefreshLists();
        }

        RefreshGate();
    }

    [RelayCommand(CanExecute = nameof(IsTransmitting))]
    private void Abort() => _service.Abort();

    private bool CanLoopback() => !IsLooping && !IsTransmitting;

    [RelayCommand(CanExecute = nameof(CanLoopback))]
    private async Task LoopbackAsync()
    {
        var mode = SelectedMode;
        Render();
        var image = Preview!;
        using var cts = new CancellationTokenSource();
        _loopback = cts;
        IsLooping = true;
        ShowingDownlink = false;
        LoopbackImage = null;
        LoopbackText = _l.Get("Sstv.Tx.LoopbackRunning");
        SideTab = 2;
        try
        {
            var decoded = await Task.Run(() => SstvLoopback.Run(mode, image, cts.Token)).ConfigureAwait(true);
            if (_disposed || cts.IsCancellationRequested)
                return;
            LoopbackImage = decoded?.Image;
            LoopbackText = decoded is null
                ? _l.Get("Sstv.Tx.LoopbackFailed")
                : _l.Get("Sstv.Tx.LoopbackDone", decoded.Mode.Name, decoded.LockPercent);
        }
        catch (OperationCanceledException)
        {
            if (!ShowingDownlink)
                LoopbackText = "";
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "SSTV loopback failed");
            LoopbackText = _l.Get("Sstv.Tx.Failed", ex.Message);
        }
        finally
        {
            _loopback = null;
            IsLooping = false;
        }
    }

    [RelayCommand]
    private static void OpenHelp() => Help.HelpLauncher.TryOpenHelp("sstv#transmit");

    public void RefreshLists()
    {
        Templates.Clear();
        foreach (var starter in Enum.GetValues<SstvTxStarter>())
            Templates.Add(new SstvTxTemplateItem(_l.Get($"Sstv.Tx.Starter.{starter}"), starter, null));
        History.Clear();
        Try("list layouts", () =>
        {
            var store = Store;
            foreach (var t in store.ListTemplates())
                Templates.Add(new SstvTxTemplateItem(t.Name, null, t));
            foreach (var h in store.ListHistory())
            {
                var mode = Enum.TryParse<SstvModeId>(h.Mode, out var id) && Enum.IsDefined(id) ? SstvModeTable.Get(id).Name : h.Mode;
                var label = $"{h.SentUtc.ToString("yyyy-MM-dd HH:mm'Z'", CultureInfo.InvariantCulture)}  {mode}  {h.Satellite}";
                if (h.ToCallsign.Length > 0)
                    label += "  " + h.ToCallsign.ToUpperInvariant();
                History.Add(new SstvTxHistoryItem(h, label));
            }
        });
    }

    public bool CanDeleteTemplate => HasSavedTemplate();
    public bool CanDeleteHistory => HasHistory();

    private bool HasTemplate() => SelectedTemplate is not null;
    private bool HasSavedTemplate() => SelectedTemplate?.Saved is not null;
    private bool HasHistory() => SelectedHistory is not null;

    [RelayCommand(CanExecute = nameof(HasTemplate))]
    private void LoadTemplate()
    {
        if (SelectedTemplate is not { } t || !CanEdit)
            return;
        Try("load template", () =>
        {
            var doc = t.Starter is { } starter ? SstvTxStarterTemplates.Create(starter) : SstvTxStarterTemplates.RefreshLogo(Store.Load(t.Saved!.Path), () => SstvTxFonts.Logo);
            SstvTxStarterTemplates.CarryPhoto(Editor.Document, doc);
            if (t.Starter is not null)
                SstvTxStarterTemplates.CarryLogo(Editor.Document, doc);
            Editor.Replace(doc);
            if (t.Saved is not null)
                TemplateName = t.Saved.Name;
            StatusText = _l.Get("Sstv.Tx.Loaded", t.Label);
        });
    }

    [RelayCommand]
    private void SaveTemplate()
    {
        if (string.IsNullOrWhiteSpace(TemplateName))
        {
            StatusText = _l.Get("Sstv.Tx.NeedName");
            return;
        }

        Try("save template", () =>
        {
            var info = Store.SaveTemplate(TemplateName, Editor.Document);
            RefreshLists();
            SelectedTemplate = Templates.FirstOrDefault(t => t.Saved == info);
            StatusText = _l.Get("Sstv.Tx.TemplateSaved", info.Name);
        });
    }

    [RelayCommand(CanExecute = nameof(HasSavedTemplate))]
    private void DeleteTemplate()
    {
        if (SelectedTemplate?.Saved is { } t)
        {
            Try("delete template", () => Store.DeleteTemplate(t));
            RefreshLists();
        }
    }

    [RelayCommand(CanExecute = nameof(HasHistory))]
    private void LoadHistory()
    {
        if (SelectedHistory?.Entry is not { } h || !CanEdit)
            return;
        Try("load history", () =>
        {
            Editor.Replace(SstvTxStarterTemplates.RefreshLogo(Store.Load(h.DocumentPath), () => SstvTxFonts.Logo));
            ToCallsign = h.ToCallsign;
            Report = h.Report;
            if (Enum.TryParse<SstvModeId>(h.Mode, out var id) && Enum.IsDefined(id))
                SelectedMode = SstvModeTable.Get(id);
            StatusText = _l.Get("Sstv.Tx.Loaded", SelectedHistory!.Label);
        });
    }

    [RelayCommand(CanExecute = nameof(HasHistory))]
    private void DeleteHistory()
    {
        if (SelectedHistory?.Entry is { } h)
        {
            Try("delete history", () => Store.DeleteHistory(h));
            RefreshLists();
        }
    }

    public async Task ImportImageAsync(string path)
    {
        try
        {
            if (new FileInfo(path).Length > SstvTxStore.MaxFileBytes)
                throw new InvalidDataException(Path.GetFileName(path));
            var (data, w, h) = await Task.Run(() => SstvTxComposer.ImportImage(File.ReadAllBytes(path))).ConfigureAwait(true);
            if (!_disposed && CanEdit)
                PlaceImage(data, w, h, false);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "SSTV could not load {Path}", path);
            StatusText = _l.Get("Sstv.Tx.ImageFailed", Path.GetFileName(path));
        }
    }

    /// <summary>Put a received picture into the layout as an inset, as MMSSTV does for replies.</summary>
    public void InsertReceived(SstvImage image)
    {
        if (CanEdit)
            PlaceImage(SstvTxComposer.EncodePng(image), image.Width, image.Height, true);
    }

    private void PlaceImage(byte[] data, int w, int h, bool inset)
    {
        Editor.Tool = SstvTxTool.Select;
        Editor.PlaceImage(data, w, h, inset);
        SyncEditor();
        CanvasChanged?.Invoke();
    }

    public void ExportPng(string path) => Try("export", () =>
    {
        Render();
        SstvPngWriter.Save(Preview!, path);
        StatusText = _l.Get("Sstv.Picture.Saved", path);
    });

    /// <summary>The window is closing: stop sending and keep the layout.</summary>
    public void Close()
    {
        _service.Abort();
        _loopback?.Cancel();
        SaveDraft();
    }

    private void SaveDraft()
    {
        if (!_dirty)
            return;
        _dirty = false;
        Try("save draft", () => Store.SaveDraft(Editor.Document), quiet: true);
    }

    private void Try(string what, Action action, bool quiet = false)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "SSTV transmit: {What} failed", what);
            if (!quiet)
                StatusText = _l.Get("Sstv.Tx.Failed", ex.Message);
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        SaveDraft();
        _disposed = true;
        _loopback?.Cancel();
        _service.Dispose();
        _composer.Dispose();
    }
}
