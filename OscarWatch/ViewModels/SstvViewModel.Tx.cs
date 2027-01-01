using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OscarWatch.Core.Hardware;
using OscarWatch.Core.Sstv;
using OscarWatch.Core.Sstv.Tx;
using OscarWatch.Sstv;

namespace OscarWatch.ViewModels;

/// <summary>Transmit side of the SSTV window. Built the first time it is needed.</summary>
public partial class SstvViewModel : ISstvTxHost
{
    private SstvTxEnvironment? _txEnvironment;
    private SstvTxViewModel? _tx;
    private bool _windowOpen;
    private bool _resumeAutomatic;
    private long _downlinkVersion = -1;

    public SstvTxViewModel Tx => _tx ??= CreateTx();

    [ObservableProperty]
    private int _selectedTab;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStart), nameof(CanDecodeRecording))]
    [NotifyCanExecuteChangedFor(nameof(StartCommand), nameof(RedecodeLastSessionCommand))]
    private bool _isTransmitting;

    private SstvTxViewModel CreateTx()
    {
        var env = _txEnvironment;
        var service = new SstvTransmitService(_rig, env?.CreateAudio() ?? new SstvTxAudio(), this, env?.CreateMarker());
        var tx = new SstvTxViewModel(_settings, _l, this, service, () => PictureFolder, env is null ? null : env.TimeToLos,
            () => Rotator.SerialPortDiscovery.GetAvailablePorts(), env?.Logbook);
        _receiver.ShareOwnEcho = tx.ShareOwnEcho;
        tx.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SstvTxViewModel.ShareOwnEcho))
                _receiver.ShareOwnEcho = tx.ShareOwnEcho;
            if (e.PropertyName == nameof(SstvTxViewModel.IsTransmitting))
            {
                IsTransmitting = tx.IsTransmitting;
                UpdateKeepAwake();
            }
        };
        return tx;
    }

    partial void OnSelectedTabChanged(int value)
    {
        if (value == 1)
            Tx.RefreshGate();
    }

    partial void OnPictureFolderChanged(string value) => _tx?.RefreshLists();

    /// <summary>Put the selected received picture into the transmit layout.</summary>
    [RelayCommand]
    private void UseInTransmit()
    {
        if (SelectedGalleryItem is not { } item)
            return;
        Tx.InsertReceived(item.Picture.Decoded.Image);
        SelectedTab = 1;
    }

    SstvSettings ISstvTxHost.Settings => _settings.Current.Sstv;

    SstvTxStation ISstvTxHost.ReadStation()
    {
        var app = _settings.Current;
        var rig = _txEnvironment?.EffectiveRig(app.Rig) ?? app.Rig;
        var mode = _frequencyOverlay.SelectedMode;
        var conflict = app.Sstv.PttMethod == PttMethod.SeparateComPort
            && ((ISstvTxHost)this).DescribePortConflict(app.Sstv.SeparatePttPort ?? "") is not null;
        return SstvTxGate.Station(
            _tracker.FocusedNoradId,
            _tracker.GetCurrent(),
            beaconOnly: mode is null || mode.IsBeaconOnly || _frequencyOverlay.IsBeaconOnly,
            isMoon: _frequencyOverlay.IsMoonMode,
            rig,
            _rig.GetStatus(),
            _rig.UplinkSupportsCatPtt,
            app.GroundStation.Callsign,
            _txEnvironment?.OthersTransmitting()
                ?? (Hardware.TransmitActivity.TestRunning || Hardware.TransmitActivity.VoiceTransmitting),
            conflict);
    }

    string? ISstvTxHost.DescribePortConflict(string port) =>
        SerialPortConflictHelper.TryDescribeSstvSeparatePttConflict(_settings.Current, port, out var message) ? message : null;

    Task<bool> ISstvTxHost.PauseReceiveAsync() => OnUi(() =>
    {
        IsTransmitting = true;
        if (!IsRunning || _receiver.IsDecodingFile)
            return false;
        _resumeAutomatic = _startedByAuto;
        StopReceiver();
        LineText = "";
        LockText = "";
        TuningText = "";
        ClockText = "";
        LineProgressPercent = 0;
        _statusFollowsAutoStart = false;
        StatusText = _l.Get("Sstv.Tx.ReceivePaused");
        return true;
    });

    Task<bool> ISstvTxHost.MonitorDownlinkAsync(SstvMode mode) => OnUi(() =>
    {
        IsTransmitting = true;
        if (_disposed || !_windowOpen || IsBusyLoading || _receiver.IsDecodingFile)
            return false;
        _receiver.OwnEcho.Begin(mode.Id);
        if (!IsRunning)
            StartSession(automatic: AutoStartEnabled);
        // Skip whatever was on screen before this transmission.
        _receiver.TryGetPreview(ref _downlinkVersion);
        return IsRunning;
    });

    void ISstvTxHost.EndDownlinkMonitor() => _receiver.OwnEcho.End(DateTime.UtcNow);

    private void UpdateDownlink()
    {
        if (_tx is not { ShowingDownlink: true })
            return;
        var text = LineText.Length > 0 ? $"{StatusText}  {LineText}  {LockText}" : StatusText;
        _tx.ShowDownlink(_receiver.TryGetPreview(ref _downlinkVersion), text);
    }

    Task ISstvTxHost.ResumeReceiveAsync() => OnUi(() =>
    {
        if (!_disposed && _windowOpen && !IsRunning)
            StartSession(_resumeAutomatic);
        return true;
    });

    private static Task<T> OnUi<T>(Func<T> work) =>
        Dispatcher.UIThread.CheckAccess() ? Task.FromResult(work()) : Dispatcher.UIThread.InvokeAsync(work).GetTask();
}
