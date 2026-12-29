using OscarWatch.Core.Hardware;
using OscarWatch.Core.Models;
using OscarWatch.Core.Services;
using OscarWatch.Core.Sstv;
using OscarWatch.Core.Sstv.Tx;
using OscarWatch.Hardware;
using OscarWatch.Sstv;
using OscarWatch.Tests.Hardware;

namespace OscarWatch.Tests.Sstv;

internal sealed class FakeSstvTxAudio(RecordingRigController rig) : ISstvTxAudio
{
    public bool Hang { get; set; }
    public Exception? OpenError { get; set; }
    public Exception? PlayError { get; set; }
    public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public bool IsOpen { get; private set; }
    public float Gain { get; set; }
    public long SamplesPlayed { get; set; }

    public IReadOnlyList<AudioInputDevice> GetOutputDevices() => [];

    public int Open(string? deviceId, string? deviceName)
    {
        if (OpenError is not null) throw OpenError;
        rig.Record("open");
        IsOpen = true;
        return 8000;
    }

    public async Task PlayAsync(SstvEncoderStream stream, CancellationToken cancellationToken)
    {
        rig.Record("play");
        SamplesPlayed = stream.Read(new float[8000 * 2]);
        Started.TrySetResult();
        if (PlayError is not null) throw PlayError;
        if (Hang) await Task.Delay(Timeout.Infinite, cancellationToken);
        rig.Record("drain");
    }

    public void Silence() { }
    public void Close() => IsOpen = false;
    public void Dispose() => Close();
}

internal sealed class FakeSstvTxHost(RecordingRigController rig) : ISstvTxHost
{
    public static readonly SstvTxStation Ready = new()
    {
        NoradId = "44909", SatelliteName = "RS-44", Transponder = "SSB Transponder", UplinkMode = "LSB",
        UplinkHz = 145_950_000, ElevationDeg = 30, Callsign = "MM9SQL", RigEnabled = true,
        UplinkRig = RigType.IcomIc9700, RigConnected = true, UplinkSupportsCatPtt = true,
    };

    public volatile SstvTxStation Station = Ready;
    public bool Receiving { get; set; }
    public SstvSettings Settings { get; init; } = new() { PttMethod = PttMethod.Cat, PttLeadMs = 0, PttTailMs = 0 };
    public SstvTxStation ReadStation() => Station;
    public string? DescribePortConflict(string port) => null;

    public Task<bool> PauseReceiveAsync()
    {
        var was = Receiving;
        if (was) { Receiving = false; rig.Record("rx:pause"); }
        return Task.FromResult(was);
    }

    public Task<bool> MonitorDownlinkAsync(SstvMode mode)
    {
        Receiving = true;
        rig.Record("rx:monitor");
        return Task.FromResult(true);
    }

    public void EndDownlinkMonitor() => rig.Record("rx:monitored");

    public Task ResumeReceiveAsync()
    {
        Receiving = true;
        rig.Record("rx:resume");
        return Task.CompletedTask;
    }
}

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class SstvTransmitCollection
{
    public const string Name = "SSTV transmit";
}

[Collection(SstvTransmitCollection.Name)]
public sealed class SstvTransmitServiceTests : IDisposable
{
    private static readonly SstvMode Mode = SstvModeTable.MartinM4;
    private static readonly SstvImage Image = new(Mode.Width, Mode.Height);
    private static readonly PttOptions Cat = new(PttMethod.Cat, PttLine.Rts, false, "", 0, 0);

    private readonly RecordingRigController _rig = new();
    private readonly FakeSstvTxAudio _audio;
    private readonly FakeSstvTxHost _host;
    private readonly SstvTransmitService _service;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ow-sstv-ptt-" + Guid.NewGuid().ToString("N"));
    private readonly PttSessionMarker _marker;

    public SstvTransmitServiceTests()
    {
        Directory.CreateDirectory(_dir);
        _marker = PttSessionMarker.ForSstv(Path.Combine(_dir, "settings.json"));
        _audio = new FakeSstvTxAudio(_rig);
        _host = new FakeSstvTxHost(_rig);
        _service = new SstvTransmitService(_rig, _audio, _host, _marker) { PollInterval = TimeSpan.FromMilliseconds(5) };
    }

    public void Dispose()
    {
        _service.Dispose();
        Directory.Delete(_dir, true);
    }

    private async Task<Task<SstvTxResult>> StartHanging()
    {
        _audio.Hang = true;
        var run = _service.TransmitAsync(Mode, Image);
        await _audio.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        return run;
    }

    private static Task<SstvTxResult> Finish(Task<SstvTxResult> run) => run.WaitAsync(TimeSpan.FromSeconds(5));

    [Fact]
    public async Task Keys_plays_drains_and_unkeys_in_order()
    {
        _host.Receiving = true;
        var result = await Finish(_service.TransmitAsync(Mode, Image));
        Assert.Equal(SstvTxOutcome.Sent, result.Outcome);
        Assert.Equal(["rx:pause", "open", "ptt:on", "play", "drain", "ptt:off", "rx:resume"], _rig.Calls);
        Assert.False(_audio.IsOpen);
        Assert.False(_service.IsTransmitting);
        Assert.False(_marker.Exists);
        Assert.Equal(0.35f, _audio.Gain, 3);
    }

    [Fact]
    public async Task Vox_never_touches_cat_ptt()
    {
        _host.Settings.PttMethod = PttMethod.Vox;
        Assert.Equal(SstvTxOutcome.Sent, (await Finish(_service.TransmitAsync(Mode, Image))).Outcome);
        Assert.Equal(["open", "play", "drain"], _rig.Calls);
    }

    [Fact]
    public async Task Handshake_ptt_uses_the_chosen_line()
    {
        _host.Settings.PttMethod = PttMethod.CatPortHandshake;
        _host.Settings.PttLine = PttLine.Dtr;
        await Finish(_service.TransmitAsync(Mode, Image));
        Assert.Equal(["open", "dtr:on", "play", "drain", "dtr:off"], _rig.Calls);
    }

    [Fact]
    public async Task Abort_unkeys_at_once_and_restores_receive()
    {
        _host.Receiving = true;
        var run = await StartHanging();
        Assert.True(_marker.Exists);
        Assert.True(_service.Progress.Line > 0);
        Assert.Equal(SstvTxBlock.AlreadyTransmitting, _service.CheckGate());
        Assert.Equal(SstvTxBlock.AlreadyTransmitting, (await _service.TransmitAsync(Mode, Image)).Block);

        _service.Abort();
        Assert.Contains("ptt:off", _rig.Calls);
        Assert.Equal(SstvTxOutcome.Aborted, (await Finish(run)).Outcome);
        Assert.True(_host.Receiving);
        Assert.False(_marker.Exists);
    }

    [Fact]
    public async Task Abort_during_the_lead_never_plays()
    {
        _host.Settings.PttLeadMs = 2000;
        var run = _service.TransmitAsync(Mode, Image);
        while (!_rig.Calls.Contains("ptt:on")) await Task.Delay(2);
        _service.Abort();
        Assert.Equal(SstvTxOutcome.Aborted, (await Finish(run)).Outcome);
        Assert.DoesNotContain("play", _rig.Calls);
        Assert.Equal("ptt:off", _rig.Calls[^1]);
    }

    [Fact]
    public async Task Standby_or_shutdown_hook_unkeys()
    {
        var run = await StartHanging();
        TransmitActivity.AbortSstv();
        Assert.Contains("ptt:off", _rig.Calls);
        Assert.Equal(SstvTxOutcome.Aborted, (await Finish(run)).Outcome);
    }

    [Fact]
    public async Task Dispose_unkeys_without_restarting_receive()
    {
        _host.Receiving = true;
        var run = await StartHanging();
        _service.Dispose();
        Assert.Contains("ptt:off", _rig.Calls);
        Assert.Equal(SstvTxOutcome.Aborted, (await Finish(run)).Outcome);
        Assert.False(_host.Receiving);
    }

    [Fact]
    public async Task Changing_ptt_settings_mid_picture_still_unkeys_the_same_way()
    {
        var run = await StartHanging();
        _host.Settings.PttMethod = PttMethod.Vox;
        _service.Abort();
        await Finish(run);
        Assert.Contains("ptt:off", _rig.Calls);
    }

    public static TheoryData<string, SstvTxBlock> Interruptions => new()
    {
        { "los", SstvTxBlock.BelowHorizon },
        { "standby", SstvTxBlock.Standby },
        { "disconnect", SstvTxBlock.RigDisconnected },
        { "satellite", SstvTxBlock.SatelliteChanged },
        { "transponder", SstvTxBlock.SatelliteChanged },
        { "moon", SstvTxBlock.SatelliteChanged },
        { "busy", SstvTxBlock.OtherTransmitter },
    };

    [Theory]
    [MemberData(nameof(Interruptions))]
    public async Task Losing_the_uplink_stops_the_transmission(string what, SstvTxBlock expected)
    {
        var run = await StartHanging();
        var s = FakeSstvTxHost.Ready;
        _host.Station = what switch
        {
            "los" => s with { ElevationDeg = -0.5 },
            "standby" => s with { IsStandby = true },
            "disconnect" => s with { RigConnected = false },
            "satellite" => s with { NoradId = "27607" },
            "transponder" => s with { Transponder = "FT4" },
            "moon" => s with { IsMoon = true },
            _ => s with { OtherTransmitterBusy = true },
        };
        var result = await Finish(run);
        Assert.Equal(new SstvTxResult(SstvTxOutcome.Stopped, expected), result);
        Assert.Equal("ptt:off", _rig.Calls[^1]);
    }

    [Fact]
    public async Task Watchdog_unkeys()
    {
        _service.WatchdogFor = _ => TimeSpan.FromMilliseconds(50);
        var run = await StartHanging();
        Assert.Equal(SstvTxOutcome.Watchdog, (await Finish(run)).Outcome);
        Assert.Equal("ptt:off", _rig.Calls[^1]);
    }

    [Fact]
    public async Task Failures_unkey_and_clean_up()
    {
        _host.Receiving = true;
        _audio.PlayError = new IOException("gone");
        var result = await Finish(_service.TransmitAsync(Mode, Image));
        Assert.Equal(SstvTxOutcome.Failed, result.Outcome);
        Assert.Contains("ptt:off", _rig.Calls);
        Assert.True(_host.Receiving);

        _audio.OpenError = new InvalidOperationException("no device");
        result = await Finish(_service.TransmitAsync(Mode, Image));
        Assert.Equal("no device", result.Detail);
        Assert.True(_host.Receiving);
        Assert.False(_service.IsTransmitting);
    }

    [Fact]
    public async Task Same_band_hold_covers_the_airtime_and_is_released()
    {
        _rig.RequiresSameBandTransmitHold = true;
        _rig.SameBandHoldResult = true;
        await Finish(_service.TransmitAsync(Mode, Image));
        Assert.True(_rig.LastHold >= SstvTxGate.Airtime(Mode, Cat));
        Assert.Equal(["open", "hold", "ptt:on", "play", "drain", "ptt:off", "hold:release"], _rig.Calls);
    }

    [Fact]
    public async Task Failed_same_band_hold_refuses()
    {
        _rig.RequiresSameBandTransmitHold = true;
        var result = await Finish(_service.TransmitAsync(Mode, Image));
        Assert.Equal(SstvTxBlock.UplinkHoldFailed, result.Block);
        Assert.DoesNotContain("ptt:on", _rig.Calls);
    }

    [Fact]
    public async Task Refused_transmission_touches_nothing()
    {
        _host.Station = FakeSstvTxHost.Ready with { UplinkRig = RigType.Dummy };
        _host.Receiving = true;
        Assert.Equal(new SstvTxResult(SstvTxOutcome.Refused, SstvTxBlock.DummyUplink), await _service.TransmitAsync(Mode, Image));
        Assert.Empty(_rig.Calls);
    }

    [Fact]
    public async Task Other_features_see_sstv_as_busy()
    {
        var run = await StartHanging();
        Assert.True(TransmitActivity.BlocksOtherTransmitters(() => false));
        Assert.Equal(PttTestBlockReason.SstvBusy, PttTestSession.GetBlockReason(
            PttMethod.Cat, true, true, false, false, false, false, false, false, TransmitActivity.SstvTransmitting));
        _service.Abort();
        await Finish(run);
        Assert.False(TransmitActivity.BlocksOtherTransmitters(() => false));
    }

    [Fact]
    public async Task Ptt_test_is_visible_to_sstv()
    {
        using var test = new PttTestSession(_rig, Cat);
        var run = test.RunAsync();
        Assert.True(TransmitActivity.TestRunning);
        test.Cancel();
        await run;
    }

    [Fact]
    public void Every_gate_refuses()
    {
        var s = FakeSstvTxHost.Ready;
        var serial = Cat with { Method = PttMethod.SeparateComPort, SeparatePort = "COM9" };
        (SstvTxStation, PttOptions, SstvTxBlock)[] cases =
        [
            (s, Cat, SstvTxBlock.None),
            (s with { IsStandby = true }, Cat, SstvTxBlock.Standby),
            (s with { NoradId = null }, Cat, SstvTxBlock.NoSatellite),
            (s with { IsMoon = true }, Cat, SstvTxBlock.NoSatellite),
            (s with { UplinkHz = 0 }, Cat, SstvTxBlock.NoUplink),
            (s with { UplinkMode = "CW" }, Cat, SstvTxBlock.UnsupportedUplinkMode),
            (s with { UplinkMode = "DV" }, Cat, SstvTxBlock.UnsupportedUplinkMode),
            (s with { ElevationDeg = -1 }, Cat, SstvTxBlock.BelowHorizon),
            (s with { ElevationDeg = null }, Cat, SstvTxBlock.BelowHorizon),
            (s with { RigEnabled = false }, Cat, SstvTxBlock.RigDisabled),
            (s with { UplinkRig = RigType.Dummy }, Cat with { Method = PttMethod.Vox }, SstvTxBlock.DummyUplink),
            (s with { UplinkRig = RigType.SdrConsole }, Cat, SstvTxBlock.SdrConsole),
            (s with { SdrConsoleStandalone = true }, Cat, SstvTxBlock.SdrConsole),
            (s with { RigConnected = false }, Cat, SstvTxBlock.RigDisconnected),
            (s with { OneWayUplink = true }, Cat, SstvTxBlock.OneWayCat),
            (s with { OneWayUplink = true }, serial, SstvTxBlock.None),
            (s with { UplinkSupportsCatPtt = false }, Cat, SstvTxBlock.CatPttUnsupported),
            (s, serial with { SeparatePort = "" }, SstvTxBlock.NoPttPort),
            (s with { PttPortConflict = true }, serial, SstvTxBlock.PttPortConflict),
            (s with { OtherTransmitterBusy = true }, Cat, SstvTxBlock.OtherTransmitter),
            (s with { Callsign = " " }, Cat, SstvTxBlock.NoCallsign),
        ];
        foreach (var (station, ptt, expected) in cases)
            Assert.Equal(expected, SstvTxGate.Check(station, ptt, true));

        Assert.Equal(SstvTxBlock.None, SstvTxGate.Check(s with { ElevationDeg = -3 }, Cat, false));
        Assert.Equal(SstvTxBlock.None, SstvTxGate.CheckWhileSending(s, s with { ElevationDeg = null }, Cat, true));
    }

    [Fact]
    public void Station_reads_beacon_only_and_dual_radio_uplinks()
    {
        var snap = new LiveTrackerSnapshot("ISS", "FM", "FM", 145_800_000, 145_800_000, "2m", "2m", "SSTV (VHF)", 20);
        var rig = new RigSettings { Enabled = true, DualRadioEnabled = true };
        rig.Downlink.Type = RigType.IcomIc9700;
        rig.Uplink.Type = RigType.Dummy;
        var status = new RigConnectionStatus(true, true, RigStatusKind.Tracking, null, null, null, null);
        var station = SstvTxGate.Station("25544", snap, true, false, rig, status, true, "MM9SQL", false, false);
        Assert.Equal(0, station.UplinkHz);
        Assert.Equal(RigType.Dummy, station.UplinkRig);
    }

    [Fact]
    public void Watchdog_covers_every_mode_under_the_cap()
    {
        var slow = Cat with { LeadMs = 2000, TailMs = 2000 };
        foreach (var mode in SstvModeTable.All)
        {
            var air = SstvTxGate.Airtime(mode, slow);
            Assert.True(SstvTxGate.Watchdog(air) > air);
        }

        Assert.Equal(SstvTxGate.MaxTransmission, SstvTxGate.Watchdog(TimeSpan.FromHours(1)));
    }

    [Fact]
    public void Pass_time_left_is_found_and_compared()
    {
        var left = SstvTxGate.TimeToLos(t => 100 - t.TotalSeconds, TimeSpan.FromMinutes(6));
        Assert.InRange(left!.Value.TotalSeconds, 99, 101);
        Assert.Null(SstvTxGate.TimeToLos(_ => 40, TimeSpan.FromMinutes(6)));
        Assert.True(SstvTxGate.OutlastsPass(TimeSpan.FromSeconds(120), left));
        Assert.False(SstvTxGate.OutlastsPass(TimeSpan.FromSeconds(40), left));
        Assert.False(SstvTxGate.OutlastsPass(TimeSpan.FromSeconds(40), null));
    }

    [Fact]
    public void Auto_start_waits_for_the_transmission_to_end()
    {
        var auto = new SstvAutoStartCoordinator();
        var input = new SstvAutoStartInput(true, "44909", 20, -5, false, false, Transmitting: true);
        Assert.Equal(SstvAutoStartAction.None, auto.Process(input));
        Assert.Equal(SstvAutoStartAction.Start, auto.Process(input with { Transmitting = false }));
    }

    [Fact]
    public async Task Full_duplex_keeps_receiving()
    {
        _host.Station = FakeSstvTxHost.Ready with { DownlinkHz = 435_640_000 };
        _host.Receiving = true;
        var run = await StartHanging();
        Assert.True(_service.IsMonitoring);
        Assert.True(_host.Receiving);
        _service.Abort();
        await Finish(run);
        Assert.False(_service.IsMonitoring);
        Assert.Equal(["rx:monitor", "open", "ptt:on", "play", "ptt:off", "rx:monitored"], _rig.Calls);

        _host.Settings.Duplex = SstvDuplexMode.Half;
        _audio.Hang = false;
        await Finish(_service.TransmitAsync(Mode, Image));
        Assert.Contains("rx:pause", _rig.Calls);
    }

    [Theory]
    [InlineData(SstvDuplexMode.Auto, 145_950_000L, 435_640_000L, false, true)]
    [InlineData(SstvDuplexMode.Auto, 145_800_000L, 145_800_000L, false, false)]
    [InlineData(SstvDuplexMode.Auto, 145_900_000L, 145_800_000L, false, false)]
    [InlineData(SstvDuplexMode.Auto, 145_950_000L, 435_640_000L, true, false)]
    [InlineData(SstvDuplexMode.Auto, 145_950_000L, 0L, false, false)]
    [InlineData(SstvDuplexMode.Half, 145_950_000L, 435_640_000L, false, false)]
    [InlineData(SstvDuplexMode.Full, 145_800_000L, 145_800_000L, false, true)]
    public void Duplex_follows_the_link(SstvDuplexMode mode, long up, long down, bool hold, bool full) =>
        Assert.Equal(full, SstvTxGate.IsFullDuplex(mode, new SstvTxStation { UplinkHz = up, DownlinkHz = down }, hold));

    [Fact]
    public void Own_echo_is_recognised_for_a_short_while()
    {
        var echo = new SstvOwnEcho();
        var t = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        Assert.False(echo.Matches(SstvModeId.Robot36, t));
        echo.Begin(SstvModeId.Robot36);
        Assert.True(echo.Matches(SstvModeId.Robot36, t));
        Assert.False(echo.Matches(SstvModeId.Pd120, t));
        echo.End(t);
        Assert.True(echo.Matches(SstvModeId.Robot36, t.AddSeconds(5)));
        Assert.Null(echo.Expected(t.AddSeconds(30)));
    }

    [Fact]
    public void Settings_default_safely()
    {
        var s = new SstvSettings();
        Assert.True(s.BlockTxBelowHorizon);
        Assert.Same(SstvModeTable.Robot36, s.GetTxMode());
        s.TxMode = "999";
        Assert.Same(SstvModeTable.Robot36, s.GetTxMode());
        Assert.Equal(1.0, SstvSettings.ClampTxLevel(5));
        Assert.Equal(0.35, SstvSettings.ClampTxLevel(double.NaN));
    }
}
