using OscarWatch.Core.Hardware;
using OscarWatch.Core.Models;
using OscarWatch.Core.RemoteLink;
using OscarWatch.Core.Services;
using OscarWatch.Hardware;
using Serilog;

namespace OscarWatch.RemoteLink;

/// <summary>
/// Owns radio capture, phone TX playback, Opus, voice PTT, meters and the audio-loss watchdog.
/// </summary>
public sealed class RemoteVoiceService : IRemoteVoiceService, IRemoteVoiceConsole, IDisposable
{
    private static readonly ILogger Log = Serilog.Log.ForContext<RemoteVoiceService>();
    private static readonly TimeSpan SameBandHold = TimeSpan.FromSeconds(4);

    private readonly ISettingsService _settings;
    private readonly IRigController _rig;
    private readonly VoiceAudioService _audio = new();
    private readonly PttKeyer _ptt;
    private readonly object _gate = new();
    private readonly CancellationTokenSource _cts = new();

    private Func<RemoteVoiceStationSnapshot>? _readStation;
    private VoiceOpusCodec? _codec;
    private Task? _rxLoop;
    private Task? _txLoop;
    private Task? _watchdog;
    private int _listenCount;
    private bool _testReceive;
    private bool _testTransmit;
    private bool _keyed;
    private DateTime _keyedAtUtc;
    private DateTime _lastTxAudioUtc;
    private ushort _rxSequence;
    private string _manualPtt = "none";
    private double _rfPowerWatts = double.NaN;
    private DateTime _rfPowerReadUtc = DateTime.MinValue;
    private int _rfPowerReading;
    private bool _rfPowerKnown;
    private float[] _captureScratch = new float[4096];
    private float[] _opusScratch = new float[RemoteLinkProtocol.VoiceFrameSamples * 4];
    private int _opusFill;
    private bool _disposed;

    public RemoteVoiceService(ISettingsService settings, IRigController rig, PttSessionMarker? marker = null)
    {
        _settings = settings;
        _rig = rig;
        _ptt = new PttKeyer(rig, ReadPttOptions, "Remote voice", marker: marker);
        _ptt.SetManualPromptHandler(prompt => _manualPtt = prompt);
        _watchdog = Task.Run(() => WatchdogLoopAsync(_cts.Token));
    }

    public event Action? StateChanged;
    public event Action<byte[]>? RxFrameReady;

    public bool IsKeyed { get { lock (_gate) return _keyed; } }
    public double RxPeak => _audio.RxPeak;
    public double TxPeak => _audio.TxPeak;
    public bool InputReady => Settings.Enabled && _audio.IsAvailable && HasInputDevice();
    public bool OutputReady => Settings.Enabled && _audio.IsAvailable && HasOutputDevice();

    public IReadOnlyList<AudioInputDevice> GetInputDevices() => _audio.GetInputDevices();
    public IReadOnlyList<AudioInputDevice> GetOutputDevices() => _audio.GetOutputDevices();

    public void AttachStationContext(Func<RemoteVoiceStationSnapshot> readStation) =>
        _readStation = readStation;

    public void ApplySettings()
    {
        var enabled = Settings.Enabled && RemoteLinkEnabled;
        if (!enabled)
        {
            Halt();
            StopListenInternal(force: true);
            StopTests();
        }
        Notify();
    }

    public RemoteVoiceState ReadState(bool youAreController, bool listening)
    {
        var settings = Settings;
        var station = ReadStation();
        var inputReady = InputReady;
        var outputReady = OutputReady;
        var available = settings.Enabled && RemoteLinkEnabled && inputReady;
        var listenAvailable = available;
        var talkAvailable = available && outputReady && PttReady(settings, station);
        var blockedReason = BlockedReason(station, settings, youAreController, talkAvailable);
        var blocked = blockedReason != "none";
        var keyed = IsKeyed;
        var timeoutSeconds = RemoteVoiceSettings.NormalizeTimeoutSeconds(settings.TimeoutSeconds);
        double remaining = 0;
        if (keyed)
        {
            DateTime keyedAt;
            lock (_gate)
                keyedAt = _keyedAtUtc;
            remaining = Math.Max(0, timeoutSeconds - (DateTime.UtcNow - keyedAt).TotalSeconds);
        }

        MaybeReadRfPower(station, keyed);

        string unavailable = "";
        string unavailableMessage = "";
        if (!settings.Enabled)
        {
            unavailable = "disabled";
            unavailableMessage = "Remote voice is off.";
        }
        else if (!RemoteLinkEnabled)
        {
            unavailable = "remoteLinkOff";
            unavailableMessage = "Remote Link is off.";
        }
        else if (!inputReady)
        {
            unavailable = "noAudio";
            unavailableMessage = "Radio input is not available.";
        }

        return new RemoteVoiceState
        {
            Available = available,
            ListenAvailable = listenAvailable,
            TalkAvailable = talkAvailable,
            Listening = listening,
            Keyed = keyed,
            Blocked = blocked,
            YouAreController = youAreController,
            BlockedReason = blockedReason,
            UnavailableReason = unavailable,
            UnavailableMessage = unavailableMessage,
            PttMethod = PttMethodName(settings.PttMethod),
            ManualPtt = _manualPtt,
            FullDuplex = station.FullDuplex,
            OperatingStyle = station.OperatingStyle ?? "",
            RxLevel = Math.Clamp(RxPeak, 0, 1),
            TxLevel = Math.Clamp(TxPeak, 0, 1),
            RfPowerWatts = _rfPowerKnown && double.IsFinite(_rfPowerWatts) ? _rfPowerWatts : null,
            RfPowerAvailable = _rfPowerKnown,
            TimeoutSeconds = timeoutSeconds,
            TimeoutRemainingSeconds = remaining,
            Codec = "opus",
            SampleRateHz = RemoteLinkProtocol.VoiceSampleRateHz,
            FrameMs = RemoteLinkProtocol.VoiceFrameMs,
            RxGain = RemoteVoiceSettings.NormalizeRxGain(settings.RxGain),
            TxLevelSetting = RemoteVoiceSettings.NormalizeTxLevel(settings.TxLevel),
            InputReady = inputReady,
            OutputReady = outputReady,
            ControllerKeyed = keyed
        };
    }

    public RemoteVoiceCommandResult StartListen()
    {
        if (!ReadState(true, false).ListenAvailable)
            return RemoteVoiceCommandResult.Fail("unavailable", "Remote voice listen is not available.");

        try
        {
            lock (_gate)
            {
                _listenCount++;
                if (_listenCount == 1)
                    StartCaptureUnlocked();
            }
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Remote voice listen could not open the radio input");
            StopListenInternal(force: true);
            return RemoteVoiceCommandResult.Fail("unavailable", "Radio input could not be opened.");
        }

        Notify();
        return RemoteVoiceCommandResult.Ok();
    }

    RemoteLinkResult IRemoteVoiceConsole.StartListen() => ToLink(StartListen());

    public RemoteVoiceCommandResult StopListen()
    {
        StopListenInternal(force: false);
        Notify();
        return RemoteVoiceCommandResult.Ok();
    }

    RemoteLinkResult IRemoteVoiceConsole.StopListen() => ToLink(StopListen());

    public RemoteVoiceCommandResult SetVoicePtt(bool keyed)
    {
        if (!keyed)
        {
            Unkey(tail: true);
            return RemoteVoiceCommandResult.Ok();
        }

        var state = ReadState(youAreController: true, listening: true);
        if (!state.TalkAvailable)
            return RemoteVoiceCommandResult.Fail("unavailable", state.UnavailableMessage.Length > 0
                ? state.UnavailableMessage
                : "Remote voice transmit is not available.");
        if (state.Blocked && state.BlockedReason != "manualPtt")
            return RemoteVoiceCommandResult.Fail("blocked", "Remote voice transmit is blocked.");

        try
        {
            EnsurePlayback();
            if (_rig.RequiresSameBandTransmitHold
                && !_rig.TryHoldSameBandTransmit(SameBandHold, TimeSpan.FromSeconds(1)))
            {
                return RemoteVoiceCommandResult.Fail("unavailable", "Same-band uplink hold did not start.");
            }

            _ptt.KeyAsync().GetAwaiter().GetResult();

            lock (_gate)
            {
                _keyed = true;
                _keyedAtUtc = DateTime.UtcNow;
                _lastTxAudioUtc = DateTime.UtcNow;
            }
            TransmitActivity.VoiceStarted();
            _manualPtt = Settings.PttMethod == PttMethod.Manual ? "unkey" : "none";
            Notify();
            return RemoteVoiceCommandResult.Ok();
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Remote voice PTT could not key");
            Unkey(tail: false);
            return RemoteVoiceCommandResult.Fail("unavailable", "Remote voice PTT could not key.");
        }
    }

    RemoteLinkResult IRemoteVoiceConsole.SetVoicePtt(bool keyed) => ToLink(SetVoicePtt(keyed));

    RemoteVoiceState IRemoteVoiceConsole.ReadState(bool youAreController, bool listening) =>
        ReadState(youAreController, listening);

    public void Halt()
    {
        Unkey(tail: false);
        _manualPtt = "none";
        Notify();
    }

    public bool TryAcceptTxFrame(RemoteVoiceAudioFrame frame)
    {
        if (!frame.IsTx || !IsKeyed)
            return false;

        try
        {
            EnsureCodec();
            var pcm = new float[_codec!.FrameSamples];
            var n = _codec.Decode(frame.Payload.Span, pcm);
            if (n <= 0)
                return false;

            var level = RemoteVoiceSettings.NormalizeTxLevel(Settings.TxLevel);
            for (var i = 0; i < n; i++)
                pcm[i] *= (float)level;

            var play = Resample(pcm.AsSpan(0, n), _codec.SampleRateHz, _audio.PlaybackSampleRate);
            _audio.WritePlayback(play);
            if (Settings.MonitorTxOnPc)
                _audio.WriteMonitor(Resample(pcm.AsSpan(0, n), _codec.SampleRateHz, MonitorRate()));

            lock (_gate)
                _lastTxAudioUtc = DateTime.UtcNow;
            return true;
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "Remote voice TX frame was dropped");
            return false;
        }
    }

    public async Task TestReceiveAsync(CancellationToken cancellationToken = default)
    {
        StopTests();
        _testReceive = true;
        StartCaptureUnlocked();
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(5), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _testReceive = false;
            MaybeStopCapture();
        }
    }

    public async Task TestTransmitAsync(bool keyRadio, CancellationToken cancellationToken = default)
    {
        StopTests();
        _testTransmit = true;
        try
        {
            EnsurePlayback();
            if (keyRadio)
            {
                var keyed = SetVoicePtt(true);
                if (!keyed.Success)
                    throw new InvalidOperationException(keyed.Message ?? "PTT could not key.");
            }

            var rate = Math.Max(_audio.PlaybackSampleRate, 8000);
            var samples = new float[rate / 50];
            var end = DateTime.UtcNow.AddSeconds(1.2);
            var phase = 0.0;
            while (DateTime.UtcNow < end)
            {
                cancellationToken.ThrowIfCancellationRequested();
                for (var i = 0; i < samples.Length; i++)
                {
                    samples[i] = (float)(Math.Sin(phase) * 0.2 * RemoteVoiceSettings.NormalizeTxLevel(Settings.TxLevel));
                    phase += 2 * Math.PI * 1000 / rate;
                }
                _audio.WritePlayback(samples);
                await Task.Delay(20, cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            if (keyRadio)
                Unkey(tail: true);
            _testTransmit = false;
            if (!_keyed)
                _audio.StopPlayback();
        }
    }

    public void StopTests()
    {
        _testReceive = false;
        _testTransmit = false;
        MaybeStopCapture();
        if (!_keyed)
            _audio.StopPlayback();
    }

    public void RefreshWatchdog()
    {
        if (!IsKeyed)
            return;

        var settings = Settings;
        var timeout = TimeSpan.FromSeconds(RemoteVoiceSettings.NormalizeTimeoutSeconds(settings.TimeoutSeconds));
        DateTime keyedAt;
        DateTime lastTx;
        lock (_gate)
        {
            keyedAt = _keyedAtUtc;
            lastTx = _lastTxAudioUtc;
        }

        if (DateTime.UtcNow - keyedAt >= timeout)
        {
            Log.Warning("Remote voice PTT watchdog unkeyed the radio after {Seconds} s", timeout.TotalSeconds);
            Unkey(tail: false);
            return;
        }

        if (settings.UnkeyIfTxAudioStops
            && DateTime.UtcNow - lastTx >= TimeSpan.FromMilliseconds(RemoteLinkProtocol.VoiceTxAudioTimeoutMs))
        {
            Log.Warning("Remote voice unkeyed because phone transmit audio stopped");
            Unkey(tail: false);
            return;
        }

        if (_rig.RequiresSameBandTransmitHold)
            _rig.TryHoldSameBandTransmit(SameBandHold, TimeSpan.FromMilliseconds(250));
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        try { _cts.Cancel(); } catch { /* ignore */ }
        Halt();
        StopListenInternal(force: true);
        _audio.Dispose();
        _ptt.Dispose();
        _codec?.Dispose();
        _cts.Dispose();
    }

    private RemoteVoiceSettings Settings
    {
        get
        {
            var settings = _settings.Current.RemoteVoice ?? new RemoteVoiceSettings();
            settings.Normalise();
            return settings;
        }
    }

    private bool RemoteLinkEnabled => _settings.Current.RemoteLink?.Enabled == true;

    private PttOptions ReadPttOptions() => Settings.ToPttOptions();

    private RemoteVoiceStationSnapshot ReadStation()
    {
        try
        {
            return _readStation?.Invoke() ?? new RemoteVoiceStationSnapshot();
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "Remote voice could not read station state");
            return new RemoteVoiceStationSnapshot();
        }
    }

    private void StartCaptureUnlocked()
    {
        if (_audio.IsCapturing)
            return;

        ResolveDevices(out var inputId, out var inputName, out _, out _);
        _audio.StartCapture(inputId, inputName);
        EnsureCodec();
        _opusFill = 0;
        if (Settings.MonitorRxOnPc || Settings.MonitorTxOnPc)
        {
            var monitorId = Settings.MonitorDeviceId;
            var monitorName = Settings.MonitorDeviceDisplayName;
            _audio.StartMonitor(monitorId, monitorName);
        }
        _rxLoop ??= Task.Run(() => RxLoopAsync(_cts.Token));
        _txLoop ??= Task.Run(() => TxKeepAliveAsync(_cts.Token));
    }

    private void StopListenInternal(bool force)
    {
        lock (_gate)
        {
            if (!force && _listenCount > 0)
                _listenCount--;
            if (force)
                _listenCount = 0;
        }
        MaybeStopCapture();
    }

    private void MaybeStopCapture()
    {
        lock (_gate)
        {
            if (_listenCount > 0 || _testReceive)
                return;
        }
        _audio.StopCapture();
        if (!Settings.MonitorTxOnPc || !_keyed)
            _audio.StopMonitor();
    }

    private void EnsurePlayback()
    {
        if (_audio.IsPlaying)
            return;
        ResolveDevices(out _, out _, out var outputId, out var outputName);
        _audio.StartPlayback(outputId, outputName);
        if (Settings.MonitorTxOnPc)
            _audio.StartMonitor(Settings.MonitorDeviceId, Settings.MonitorDeviceDisplayName);
    }

    private void EnsureCodec()
    {
        _codec ??= new VoiceOpusCodec(RemoteLinkProtocol.VoiceSampleRateHz);
    }

    private async Task RxLoopAsync(CancellationToken cancellationToken)
    {
        var frame = new float[RemoteLinkProtocol.VoiceFrameSamples];
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                if (!_audio.IsCapturing)
                {
                    await Task.Delay(20, cancellationToken).ConfigureAwait(false);
                    continue;
                }

                var read = _audio.ReadCapture(_captureScratch);
                if (read <= 0)
                {
                    await Task.Delay(5, cancellationToken).ConfigureAwait(false);
                    continue;
                }

                var gain = (float)RemoteVoiceSettings.NormalizeRxGain(Settings.RxGain);
                for (var i = 0; i < read; i++)
                    _captureScratch[i] *= gain;

                if (Settings.MonitorRxOnPc)
                    _audio.WriteMonitor(Resample(_captureScratch.AsSpan(0, read), _audio.CaptureSampleRate, MonitorRate()));

                var resampled = Resample(_captureScratch.AsSpan(0, read), _audio.CaptureSampleRate, RemoteLinkProtocol.VoiceSampleRateHz);
                foreach (var sample in resampled)
                {
                    _opusScratch[_opusFill++] = sample;
                    if (_opusFill < frame.Length)
                        continue;

                    EnsureCodec();
                    Array.Copy(_opusScratch, frame, frame.Length);
                    _opusFill = 0;
                    var packet = _codec!.Encode(frame);
                    if (packet.Length == 0)
                        continue;

                    ushort seq;
                    lock (_gate)
                    {
                        seq = _rxSequence++;
                    }

                    var bytes = new RemoteVoiceAudioFrame(
                        RemoteVoiceAudioFrame.DirectionRx,
                        RemoteVoiceAudioFrame.PeakToByte(RxPeak),
                        seq,
                        (uint)Environment.TickCount,
                        packet).ToArray();
                    try { RxFrameReady?.Invoke(bytes); }
                    catch (Exception ex) { Log.Debug(ex, "Remote voice RX publish failed"); }
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                Log.Debug(ex, "Remote voice capture loop failed");
                await Task.Delay(20, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private async Task TxKeepAliveAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                RefreshWatchdog();
                await Task.Delay(50, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private async Task WatchdogLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                RefreshWatchdog();
                await Task.Delay(100, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                Log.Debug(ex, "Remote voice watchdog failed");
            }
        }
    }

    private void Unkey(bool tail)
    {
        var wasKeyed = false;
        lock (_gate)
        {
            wasKeyed = _keyed;
            _keyed = false;
        }

        try
        {
            if (tail)
                _ptt.UnkeyAsync().GetAwaiter().GetResult();
            else
                _ptt.UnkeyNow();
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "Remote voice PTT unkey failed");
            _ptt.UnkeyNow();
        }

        if (wasKeyed)
            TransmitActivity.VoiceEnded();
        _rfPowerKnown = false;
        _rfPowerWatts = double.NaN;
        _rig.ReleaseSameBandTransmitHold();
        _manualPtt = Settings.PttMethod == PttMethod.Manual && wasKeyed ? "none" : _manualPtt;
        if (!_testTransmit)
            _audio.StopPlayback();
        Notify();
    }

    private void ResolveDevices(out string inputId, out string inputName, out string outputId, out string outputName)
    {
        var voice = Settings;
        if (voice.UseFt4Devices)
        {
            var ft4 = _settings.Current.Ft4 ?? new OscarWatch.Core.Ft4.Ft4Settings();
            inputId = ft4.InputDeviceId ?? "";
            inputName = ft4.InputDeviceDisplayName ?? "";
            outputId = ft4.OutputDeviceId ?? "";
            outputName = ft4.OutputDeviceDisplayName ?? "";
            return;
        }

        inputId = voice.InputDeviceId;
        inputName = voice.InputDeviceDisplayName;
        outputId = voice.OutputDeviceId;
        outputName = voice.OutputDeviceDisplayName;
    }

    private bool HasInputDevice()
    {
        try { return _audio.GetInputDevices().Count > 0; }
        catch { return false; }
    }

    private bool HasOutputDevice()
    {
        try { return _audio.GetOutputDevices().Count > 0; }
        catch { return false; }
    }

    private static bool PttReady(RemoteVoiceSettings settings, RemoteVoiceStationSnapshot station)
    {
        if (settings.PttMethod == PttMethod.Cat)
            return station.RigConnected;
        return true;
    }

    private static string BlockedReason(
        RemoteVoiceStationSnapshot station,
        RemoteVoiceSettings settings,
        bool youAreController,
        bool talkAvailable)
    {
        if (!youAreController)
            return "notController";
        if (!talkAvailable)
            return "noAudio";
        if (station.Standby)
            return "standby";
        if (!station.RigConnected && settings.PttMethod is PttMethod.Cat or PttMethod.CatPortHandshake)
            return "rigDisconnected";
        if (station.CatPaused)
            return "catPaused";
        if (station.BeaconOnly)
            return "beaconOnly";
        if (station.BelowHorizon)
            return "belowHorizon";
        if (station.SameBandDownlinkOnly)
            return "sameBandDownlinkOnly";
        if (settings.BlockWhenDigitalBusy)
        {
            if (station.PanelPttKeyed)
                return "panelPtt";
            if (station.Ft4Running)
                return "ft4Running";
            if (station.TerminalTx)
                return "terminalTx";
            if (station.CwTx)
                return "cwTx";
            if (station.SstvTx)
                return "sstvTx";
        }
        if (settings.PttMethod == PttMethod.Manual)
            return "manualPtt";
        return "none";
    }

    private void MaybeReadRfPower(RemoteVoiceStationSnapshot station, bool keyed)
    {
        if (!keyed || !station.RfPowerAvailable || station.CatPaused)
            return;
        if (DateTime.UtcNow - _rfPowerReadUtc < TimeSpan.FromSeconds(1))
            return;
        if (Interlocked.CompareExchange(ref _rfPowerReading, 1, 0) != 0)
            return;

        _rfPowerReadUtc = DateTime.UtcNow;
        _ = Task.Run(() =>
        {
            try
            {
                if (_rig.TryGetUplinkRfPowerWatts(out var watts))
                {
                    _rfPowerWatts = watts;
                    _rfPowerKnown = true;
                }
                else
                {
                    _rfPowerKnown = false;
                    _rfPowerWatts = double.NaN;
                }
            }
            catch (Exception ex)
            {
                Log.Debug(ex, "Remote voice RF power read skipped");
            }
            finally
            {
                Interlocked.Exchange(ref _rfPowerReading, 0);
            }
        });
    }

    private int MonitorRate() => 48000;

    private static float[] Resample(ReadOnlySpan<float> input, int inRate, int outRate)
    {
        if (inRate <= 0)
            inRate = 48000;
        if (outRate <= 0)
            outRate = 48000;
        if (inRate == outRate)
            return input.ToArray();

        var outLen = Math.Max(1, (int)((long)input.Length * outRate / inRate));
        var output = new float[outLen];
        for (var i = 0; i < outLen; i++)
        {
            var srcPos = i * (double)inRate / outRate;
            var i0 = (int)srcPos;
            var i1 = Math.Min(i0 + 1, input.Length - 1);
            var frac = (float)(srcPos - i0);
            var a = i0 < input.Length ? input[i0] : 0;
            var b = i1 < input.Length ? input[i1] : a;
            output[i] = a + (b - a) * frac;
        }
        return output;
    }

    private static string PttMethodName(PttMethod method) => method switch
    {
        PttMethod.Cat => "cat",
        PttMethod.CatPortHandshake => "catPortHandshake",
        PttMethod.SeparateComPort => "separateComPort",
        PttMethod.Manual => "manual",
        _ => "vox"
    };

    private static RemoteLinkResult ToLink(RemoteVoiceCommandResult result) =>
        result.Success
            ? RemoteLinkResult.Ok()
            : RemoteLinkResult.Fail(result.Code ?? "unavailable", result.Message ?? "Remote voice failed.");

    private void Notify()
    {
        try { StateChanged?.Invoke(); }
        catch (Exception ex) { Log.Debug(ex, "Remote voice state notify failed"); }
    }
}
