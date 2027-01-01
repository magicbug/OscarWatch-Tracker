using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OscarWatch.Core.Hardware;
using OscarWatch.Core.Models;
using OscarWatch.Core.Services;

namespace OscarWatch.ViewModels;

public partial class SettingsViewModel
{
    private readonly IRemoteVoiceService? _remoteVoice;
    private DispatcherTimer? _remoteVoiceMeterTimer;
    private RemoteVoiceSettings? _remoteVoiceBeforeTest;
    private bool _syncingRemoteVoiceLevels;
    private bool _remoteVoiceLevelsDraftDirty;

    public ObservableCollection<RecordingDeviceOption> RemoteVoiceInputOptions { get; } = [];
    public ObservableCollection<RecordingDeviceOption> RemoteVoiceOutputOptions { get; } = [];
    public ObservableCollection<RecordingDeviceOption> RemoteVoiceMonitorOptions { get; } = [];
    public IReadOnlyList<PttMethodOption> RemoteVoicePttMethodOptions { get; private set; } = [];
    public IReadOnlyList<PttLineOption> RemoteVoicePttLineOptions { get; private set; } = [];

    [ObservableProperty] private bool _remoteVoiceEnabled;
    [ObservableProperty] private bool _remoteVoiceUseFt4Devices = true;
    [ObservableProperty] private RecordingDeviceOption? _selectedRemoteVoiceInput;
    [ObservableProperty] private RecordingDeviceOption? _selectedRemoteVoiceOutput;
    [ObservableProperty] private RecordingDeviceOption? _selectedRemoteVoiceMonitor;
    [ObservableProperty] private PttMethodOption? _selectedRemoteVoicePttMethod;
    [ObservableProperty] private PttLineOption? _selectedRemoteVoicePttLine;
    [ObservableProperty] private bool _remoteVoicePttInvert;
    [ObservableProperty] private string _remoteVoiceSeparatePttPort = "";
    [ObservableProperty] private int _remoteVoicePttLeadMs = RemoteVoiceSettings.DefaultLeadMs;
    [ObservableProperty] private int _remoteVoicePttTailMs = RemoteVoiceSettings.DefaultTailMs;
    [ObservableProperty] private int _remoteVoiceTimeoutSeconds = RemoteVoiceSettings.DefaultTimeoutSeconds;
    [ObservableProperty] private double _remoteVoiceRxGain = RemoteVoiceSettings.DefaultRxGain;
    [ObservableProperty] private double _remoteVoiceTxLevel = RemoteVoiceSettings.DefaultTxLevel;
    [ObservableProperty] private bool _remoteVoiceMonitorRxOnPc;
    [ObservableProperty] private bool _remoteVoiceMonitorTxOnPc;
    [ObservableProperty] private bool _remoteVoiceUnkeyIfTxAudioStops = true;
    [ObservableProperty] private bool _remoteVoiceBlockWhenDigitalBusy = true;
    [ObservableProperty] private double _remoteVoiceRxMeter;
    [ObservableProperty] private double _remoteVoiceTxMeter;
    [ObservableProperty] private string _remoteVoiceStatus = "";
    [ObservableProperty] private string _remoteVoiceTestStatus = "";
    [ObservableProperty] private bool _remoteVoiceDevicesLoading;
    [ObservableProperty] private bool _remoteVoiceTestRunning;

    public bool RemoteVoiceDevicePickersEnabled => !RemoteVoiceUseFt4Devices;
    public bool ShowRemoteVoiceHandshakePtt =>
        SelectedRemoteVoicePttMethod?.Value is PttMethod.CatPortHandshake or PttMethod.SeparateComPort;
    public bool ShowRemoteVoiceSeparatePttPort =>
        SelectedRemoteVoicePttMethod?.Value == PttMethod.SeparateComPort;

    partial void OnRemoteVoiceUseFt4DevicesChanged(bool value) =>
        OnPropertyChanged(nameof(RemoteVoiceDevicePickersEnabled));

    partial void OnRemoteVoiceRxGainChanged(double value) => MarkRemoteVoiceLevelsDraftDirty();

    partial void OnRemoteVoiceTxLevelChanged(double value) => MarkRemoteVoiceLevelsDraftDirty();

    private void MarkRemoteVoiceLevelsDraftDirty()
    {
        if (!_syncingRemoteVoiceLevels)
            _remoteVoiceLevelsDraftDirty = true;
    }

    partial void OnSelectedRemoteVoicePttMethodChanged(PttMethodOption? value)
    {
        OnPropertyChanged(nameof(ShowRemoteVoiceHandshakePtt));
        OnPropertyChanged(nameof(ShowRemoteVoiceSeparatePttPort));
    }

    public void StopRemoteVoiceTests()
    {
        StopRemoteVoiceMeterTimer();
        _remoteVoice?.StopTests();
        RestoreRemoteVoiceAfterTest();
    }

    public void OnRemoteControlTabSelected()
    {
        EnsureRemoteVoicePttOptions();
        _ = RefreshRemoteVoiceDevicesAsync();
        StartRemoteVoiceMeterTimer();
        RefreshRemoteVoiceStatus();
    }

    [RelayCommand]
    private async Task RefreshRemoteVoiceDevicesAsync()
    {
        RemoteVoiceDevicesLoading = true;
        try
        {
            var previousIn = SelectedRemoteVoiceInput;
            var previousOut = SelectedRemoteVoiceOutput;
            var previousMon = SelectedRemoteVoiceMonitor;
            var inputs = _remoteVoice?.GetInputDevices() ?? [];
            var outputs = _remoteVoice?.GetOutputDevices() ?? [];

            RemoteVoiceInputOptions.Clear();
            RemoteVoiceOutputOptions.Clear();
            RemoteVoiceMonitorOptions.Clear();
            foreach (var device in inputs)
                RemoteVoiceInputOptions.Add(new RecordingDeviceOption(device.Id, device.DisplayName));
            foreach (var device in outputs)
            {
                var option = new RecordingDeviceOption(device.Id, device.DisplayName);
                RemoteVoiceOutputOptions.Add(option);
                RemoteVoiceMonitorOptions.Add(option);
            }

            SelectedRemoteVoiceInput = FindDevice(RemoteVoiceInputOptions, previousIn?.Id, previousIn?.DisplayName)
                ?? FindDevice(RemoteVoiceInputOptions, _settings.Current.RemoteVoice?.InputDeviceId, _settings.Current.RemoteVoice?.InputDeviceDisplayName);
            SelectedRemoteVoiceOutput = FindDevice(RemoteVoiceOutputOptions, previousOut?.Id, previousOut?.DisplayName)
                ?? FindDevice(RemoteVoiceOutputOptions, _settings.Current.RemoteVoice?.OutputDeviceId, _settings.Current.RemoteVoice?.OutputDeviceDisplayName);
            SelectedRemoteVoiceMonitor = FindDevice(RemoteVoiceMonitorOptions, previousMon?.Id, previousMon?.DisplayName)
                ?? FindDevice(RemoteVoiceMonitorOptions, _settings.Current.RemoteVoice?.MonitorDeviceId, _settings.Current.RemoteVoice?.MonitorDeviceDisplayName);
        }
        finally
        {
            RemoteVoiceDevicesLoading = false;
            RefreshRemoteVoiceStatus();
        }

        await Task.CompletedTask.ConfigureAwait(true);
    }

    [RelayCommand]
    private async Task TestRemoteVoiceReceiveAsync()
    {
        if (_remoteVoice is null || RemoteVoiceTestRunning)
            return;

        RemoteVoiceTestRunning = true;
        RemoteVoiceTestStatus = _l.Get("Settings.RemoteControl.TestReceiveRunning");
        ApplyRemoteVoiceDraftToCurrent(persistRestore: true);
        try
        {
            await _remoteVoice.TestReceiveAsync().ConfigureAwait(true);
            RemoteVoiceTestStatus = _l.Get("Settings.RemoteControl.TestOk");
        }
        catch (Exception ex)
        {
            RemoteVoiceTestStatus = _l.Get("Settings.RemoteControl.TestFailed", ex.Message);
        }
        finally
        {
            RestoreRemoteVoiceAfterTest();
            RemoteVoiceTestRunning = false;
        }
    }

    [RelayCommand]
    private async Task TestRemoteVoiceTransmitAsync()
    {
        await RunRemoteVoiceTransmitTestAsync(keyRadio: false).ConfigureAwait(true);
    }

    [RelayCommand]
    private async Task TestRemoteVoiceTransmitAndKeyAsync()
    {
        await RunRemoteVoiceTransmitTestAsync(keyRadio: true).ConfigureAwait(true);
    }

    private async Task RunRemoteVoiceTransmitTestAsync(bool keyRadio)
    {
        if (_remoteVoice is null || RemoteVoiceTestRunning)
            return;

        RemoteVoiceTestRunning = true;
        RemoteVoiceTestStatus = _l.Get("Settings.RemoteControl.TestTransmitRunning");
        ApplyRemoteVoiceDraftToCurrent(persistRestore: true);
        try
        {
            await _remoteVoice.TestTransmitAsync(keyRadio).ConfigureAwait(true);
            RemoteVoiceTestStatus = _l.Get("Settings.RemoteControl.TestOk");
        }
        catch (Exception ex)
        {
            RemoteVoiceTestStatus = _l.Get("Settings.RemoteControl.TestFailed", ex.Message);
        }
        finally
        {
            RestoreRemoteVoiceAfterTest();
            RemoteVoiceTestRunning = false;
        }
    }

    private void LoadRemoteVoiceFromDraft()
    {
        EnsureRemoteVoicePttOptions();
        var voice = _settings.Current.RemoteVoice ?? new RemoteVoiceSettings();
        voice.Normalise();
        RemoteVoiceEnabled = voice.Enabled;
        RemoteVoiceUseFt4Devices = voice.UseFt4Devices;
        RemoteVoicePttInvert = voice.PttInvert;
        RemoteVoiceSeparatePttPort = voice.SeparatePttPort;
        RemoteVoicePttLeadMs = voice.PttLeadMs;
        RemoteVoicePttTailMs = voice.PttTailMs;
        RemoteVoiceTimeoutSeconds = voice.TimeoutSeconds;
        SyncRemoteVoiceLevelsFromCurrent(voice);
        RemoteVoiceMonitorRxOnPc = voice.MonitorRxOnPc;
        RemoteVoiceMonitorTxOnPc = voice.MonitorTxOnPc;
        RemoteVoiceUnkeyIfTxAudioStops = voice.UnkeyIfTxAudioStops;
        RemoteVoiceBlockWhenDigitalBusy = voice.BlockWhenDigitalBusy;
        SelectedRemoteVoicePttMethod = RemoteVoicePttMethodOptions.FirstOrDefault(o => o.Value == voice.PttMethod)
            ?? RemoteVoicePttMethodOptions.FirstOrDefault();
        SelectedRemoteVoicePttLine = RemoteVoicePttLineOptions.FirstOrDefault(o => o.Value == voice.PttLine)
            ?? RemoteVoicePttLineOptions.FirstOrDefault();
        RemoteVoiceTestStatus = "";
        RefreshRemoteVoiceStatus();
    }

    private RemoteVoiceSettings BuildRemoteVoiceSettings() => new()
    {
        Enabled = RemoteVoiceEnabled,
        UseFt4Devices = RemoteVoiceUseFt4Devices,
        InputDeviceId = SelectedRemoteVoiceInput?.Id ?? "",
        InputDeviceDisplayName = SelectedRemoteVoiceInput?.DisplayName ?? "",
        OutputDeviceId = SelectedRemoteVoiceOutput?.Id ?? "",
        OutputDeviceDisplayName = SelectedRemoteVoiceOutput?.DisplayName ?? "",
        PttMethod = SelectedRemoteVoicePttMethod?.Value ?? PttMethod.Cat,
        PttLine = SelectedRemoteVoicePttLine?.Value ?? PttLine.Rts,
        PttInvert = RemoteVoicePttInvert,
        SeparatePttPort = RemoteVoiceSeparatePttPort ?? "",
        PttLeadMs = RemoteVoicePttLeadMs,
        PttTailMs = RemoteVoicePttTailMs,
        TimeoutSeconds = RemoteVoiceTimeoutSeconds,
        RxGain = ResolveRemoteVoiceRxGain(),
        TxLevel = ResolveRemoteVoiceTxLevel(),
        MonitorRxOnPc = RemoteVoiceMonitorRxOnPc,
        MonitorTxOnPc = RemoteVoiceMonitorTxOnPc,
        MonitorDeviceId = SelectedRemoteVoiceMonitor?.Id ?? "",
        MonitorDeviceDisplayName = SelectedRemoteVoiceMonitor?.DisplayName ?? "",
        UnkeyIfTxAudioStops = RemoteVoiceUnkeyIfTxAudioStops,
        BlockWhenDigitalBusy = RemoteVoiceBlockWhenDigitalBusy
    };

    private void SaveRemoteVoiceToCurrent()
    {
        var voice = BuildRemoteVoiceSettings();
        voice.Normalise();
        _settings.Current.RemoteVoice = voice;
    }

    private void EnsureRemoteVoicePttOptions()
    {
        if (RemoteVoicePttMethodOptions.Count > 0)
            return;

        RemoteVoicePttMethodOptions =
        [
            new PttMethodOption(PttMethod.Vox, _l.Get("Ft4.Ptt.Vox")),
            new PttMethodOption(PttMethod.Cat, _l.Get("Ft4.Ptt.Cat")),
            new PttMethodOption(PttMethod.CatPortHandshake, _l.Get("Ft4.Ptt.CatPortHandshake")),
            new PttMethodOption(PttMethod.SeparateComPort, _l.Get("Ft4.Ptt.SeparateComPort")),
            new PttMethodOption(PttMethod.Manual, _l.Get("Ft4.Ptt.Manual")),
        ];
        RemoteVoicePttLineOptions =
        [
            new PttLineOption(PttLine.Rts, _l.Get("Ft4.Ptt.Rts")),
            new PttLineOption(PttLine.Dtr, _l.Get("Ft4.Ptt.Dtr")),
        ];
        OnPropertyChanged(nameof(RemoteVoicePttMethodOptions));
        OnPropertyChanged(nameof(RemoteVoicePttLineOptions));
    }

    private void StartRemoteVoiceMeterTimer()
    {
        _remoteVoiceMeterTimer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        _remoteVoiceMeterTimer.Tick -= OnRemoteVoiceMeterTick;
        _remoteVoiceMeterTimer.Tick += OnRemoteVoiceMeterTick;
        _remoteVoiceMeterTimer.Start();
    }

    private void StopRemoteVoiceMeterTimer()
    {
        if (_remoteVoiceMeterTimer is null)
            return;
        _remoteVoiceMeterTimer.Stop();
        _remoteVoiceMeterTimer.Tick -= OnRemoteVoiceMeterTick;
    }

    private void OnRemoteVoiceMeterTick(object? sender, EventArgs e)
    {
        if (_remoteVoice is null)
            return;
        RemoteVoiceRxMeter = Math.Clamp(_remoteVoice.RxPeak, 0, 1);
        RemoteVoiceTxMeter = Math.Clamp(_remoteVoice.TxPeak, 0, 1);
        RefreshRemoteVoiceStatus();
        if (!_remoteVoiceLevelsDraftDirty)
            SyncRemoteVoiceLevelsFromCurrent(_settings.Current.RemoteVoice);
    }

    internal void OnRemoteVoiceLevelsChanged()
    {
        if (_disposed || _remoteVoiceLevelsDraftDirty)
            return;

        Dispatcher.UIThread.Post(() =>
        {
            if (_disposed || _remoteVoiceLevelsDraftDirty)
                return;
            SyncRemoteVoiceLevelsFromCurrent(_settings.Current.RemoteVoice);
        });
    }

    private void SyncRemoteVoiceLevelsFromCurrent(RemoteVoiceSettings? voice)
    {
        voice ??= new RemoteVoiceSettings();
        voice.Normalise();
        _syncingRemoteVoiceLevels = true;
        try
        {
            RemoteVoiceRxGain = voice.RxGain;
            RemoteVoiceTxLevel = voice.TxLevel;
            _remoteVoiceLevelsDraftDirty = false;
        }
        finally
        {
            _syncingRemoteVoiceLevels = false;
        }
    }

    private double ResolveRemoteVoiceRxGain() =>
        _remoteVoiceLevelsDraftDirty
            ? RemoteVoiceRxGain
            : RemoteVoiceSettings.NormalizeRxGain(_settings.Current.RemoteVoice?.RxGain ?? RemoteVoiceRxGain);

    private double ResolveRemoteVoiceTxLevel() =>
        _remoteVoiceLevelsDraftDirty
            ? RemoteVoiceTxLevel
            : RemoteVoiceSettings.NormalizeTxLevel(_settings.Current.RemoteVoice?.TxLevel ?? RemoteVoiceTxLevel);

    private void RefreshRemoteVoiceStatus()
    {
        var remoteOn = RemoteLinkEnabled;
        var input = _remoteVoice?.InputReady == true || RemoteVoiceInputOptions.Count > 0;
        var cat = SelectedRemoteVoicePttMethod?.Value != PttMethod.Cat || _rigController?.GetStatus().IsConnected == true;
        RemoteVoiceStatus = _l.Get(
            "Settings.RemoteControl.Status",
            remoteOn ? _l.Get("Settings.RemoteControl.StatusRemoteOn") : _l.Get("Settings.RemoteControl.StatusRemoteOff"),
            input ? _l.Get("Settings.RemoteControl.StatusInputReady") : _l.Get("Settings.RemoteControl.StatusInputMissing"),
            cat ? _l.Get("Settings.RemoteControl.StatusPttReady") : _l.Get("Settings.RemoteControl.StatusPttMissing"));
    }

    private void ApplyRemoteVoiceDraftToCurrent(bool persistRestore)
    {
        if (persistRestore)
            _remoteVoiceBeforeTest ??= (_settings.Current.RemoteVoice ?? new RemoteVoiceSettings()).Clone();
        var voice = BuildRemoteVoiceSettings();
        voice.Normalise();
        _settings.Current.RemoteVoice = voice;
        _remoteVoice?.ApplySettings();
    }

    private void RestoreRemoteVoiceAfterTest()
    {
        if (_remoteVoiceBeforeTest is null)
            return;
        _settings.Current.RemoteVoice = _remoteVoiceBeforeTest;
        _remoteVoiceBeforeTest = null;
        _remoteVoice?.StopTests();
        _remoteVoice?.ApplySettings();
    }

    private static RecordingDeviceOption? FindDevice(
        ObservableCollection<RecordingDeviceOption> options,
        string? id,
        string? displayName)
    {
        if (!string.IsNullOrWhiteSpace(id))
        {
            var byId = options.FirstOrDefault(d => string.Equals(d.Id, id, StringComparison.OrdinalIgnoreCase));
            if (byId is not null)
                return byId;
        }

        if (!string.IsNullOrWhiteSpace(displayName))
            return options.FirstOrDefault(d => string.Equals(d.DisplayName, displayName, StringComparison.OrdinalIgnoreCase));
        return options.FirstOrDefault();
    }
}
