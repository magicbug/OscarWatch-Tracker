using OscarWatch.Core.Cw;
using OscarWatch.Core.Hardware;
using OscarWatch.Core.Models;
using OscarWatch.Core.Services;
using OscarWatch.Hardware;
using OscarWatch.Tests.Hardware;

namespace OscarWatch.Tests.Cw;

public sealed class CwKeyerServiceTests
{
    [Fact]
    public void Cat_line_keys_each_element_and_ends_key_up()
    {
        var rig = new RecordingRigController();
        var settings = Settings(RigType.YaesuFt817, cw => cw.Wpm = 60);
        using var keyer = new CwKeyerService(rig, settings);
        var finished = new ManualResetEventSlim();
        CwKeyerFinish? finish = null;
        keyer.Finished += (_, e) => { finish = e.Finish; finished.Set(); };

        Assert.Equal(CwKeyerStartResult.Started, keyer.Send(0, CwMessage.FromText("I")));
        Assert.True(finished.Wait(TimeSpan.FromSeconds(5)));

        Assert.Equal(CwKeyerFinish.Completed, finish);
        Assert.Equal(
            ["cwkey:dtr:off", "cwkey:dtr:on", "cwkey:dtr:off", "cwkey:dtr:on", "cwkey:dtr:off"],
            rig.Calls);
        Assert.False(keyer.IsSending);
    }

    [Fact]
    public void Stop_aborts_and_leaves_the_key_up()
    {
        var rig = new RecordingRigController();
        var settings = Settings(RigType.YaesuFt817, cw => cw.Wpm = 5);
        using var keyer = new CwKeyerService(rig, settings);
        CwKeyerFinish? finish = null;
        keyer.Finished += (_, e) => finish = e.Finish;

        Assert.Equal(CwKeyerStartResult.Started, keyer.Send(3, CwMessage.FromText("CQ CQ CQ")));
        Assert.Equal(3, keyer.ActiveSlot);
        Thread.Sleep(100);
        keyer.Stop();

        Assert.Equal(CwKeyerFinish.Aborted, finish);
        Assert.Equal("cwkey:dtr:off", rig.Calls[^1]);
        Assert.False(keyer.IsSending);
    }

    [Fact]
    public void Kenwood_macro_sends_text_without_rewriting_speed()
    {
        var rig = new RecordingRigController();
        var settings = Settings(RigType.KenwoodTs590sg, cw => cw.Wpm = 60);
        using var keyer = new CwKeyerService(rig, settings);
        var finished = new ManualResetEventSlim();
        keyer.Finished += (_, _) => finished.Set();

        Assert.Equal(CwKeyerStartResult.Started, keyer.Send(0, CwMessage.FromText("E")));
        Assert.True(finished.Wait(TimeSpan.FromSeconds(5)));

        Assert.Equal(["cwtext:E"], rig.Calls);
        Assert.DoesNotContain(rig.Calls, c => c.StartsWith("cwspeed:", StringComparison.Ordinal));
    }

    [Fact]
    public void SetWpm_pushes_speed_when_keyer_enabled()
    {
        var rig = new RecordingRigController();
        var settings = Settings(RigType.KenwoodTs590sg, cw => cw.Wpm = 20);
        using var keyer = new CwKeyerService(rig, settings);

        keyer.SetWpm(25);
        Assert.True(SpinWait.SpinUntil(
            () => rig.Calls.Contains("cwspeed:25"),
            TimeSpan.FromSeconds(15)));
        Assert.Equal(25, keyer.Wpm);
    }

    [Fact]
    public void SetWpm_does_not_push_when_keyer_disabled()
    {
        var rig = new RecordingRigController();
        var settings = Settings(RigType.IcomIc9700, cw =>
        {
            cw.Enabled = false;
            cw.Wpm = 20;
        });
        using var keyer = new CwKeyerService(rig, settings);

        keyer.SetWpm(25);
        Thread.Sleep(100);

        Assert.Equal(25, keyer.Wpm);
        Assert.Empty(rig.Calls);
    }

    [Fact]
    public void NotifyRigConnection_pushes_speed_once_on_connect()
    {
        var rig = new RecordingRigController();
        var settings = Settings(RigType.IcomIc9700, cw => cw.Wpm = 22);
        using var keyer = new CwKeyerService(rig, settings);

        keyer.NotifyRigConnection(false);
        keyer.NotifyRigConnection(true);
        Assert.True(SpinWait.SpinUntil(
            () => rig.Calls.Contains("cwspeed:22"),
            TimeSpan.FromSeconds(15)));

        keyer.NotifyRigConnection(true);
        Thread.Sleep(50);
        Assert.Equal(1, rig.Calls.Count(c => c == "cwspeed:22"));
    }

    [Fact]
    public void Macro_text_send_does_not_hold_doppler()
    {
        var rig = new RecordingRigController();
        var settings = Settings(RigType.IcomIc9700, cw => cw.Wpm = 60);
        using var keyer = new CwKeyerService(rig, settings);
        var finished = new ManualResetEventSlim();
        keyer.Finished += (_, _) => finished.Set();

        Assert.Equal(CwKeyerStartResult.Started, keyer.Send(0, CwMessage.FromText("E")));
        Assert.True(finished.Wait(TimeSpan.FromSeconds(5)));

        Assert.DoesNotContain(rig.Calls, c => c.StartsWith("cwdoppler:", StringComparison.Ordinal));
    }

    [Fact]
    public void Rejected_text_reports_rig_rejected()
    {
        var rig = new RecordingRigController { CwResult = false };
        var settings = Settings(RigType.IcomIc9700);
        using var keyer = new CwKeyerService(rig, settings);
        var finished = new ManualResetEventSlim();
        CwKeyerFinish? finish = null;
        keyer.Finished += (_, e) => { finish = e.Finish; finished.Set(); };

        keyer.Send(0, CwMessage.FromText("TEST"));
        Assert.True(finished.Wait(TimeSpan.FromSeconds(5)));

        Assert.Equal(CwKeyerFinish.RigRejected, finish);
        Assert.DoesNotContain(rig.Calls, c => c.StartsWith("cwdoppler:", StringComparison.Ordinal));
        Assert.Contains("cwstop", rig.Calls);
    }

    [Fact]
    public void Cat_line_send_does_not_hold_doppler()
    {
        var rig = new RecordingRigController();
        var settings = Settings(RigType.YaesuFt817, cw => cw.Wpm = 60);
        using var keyer = new CwKeyerService(rig, settings);
        var finished = new ManualResetEventSlim();
        keyer.Finished += (_, _) => finished.Set();

        Assert.Equal(CwKeyerStartResult.Started, keyer.Send(0, CwMessage.FromText("E")));
        Assert.True(finished.Wait(TimeSpan.FromSeconds(5)));

        Assert.DoesNotContain(rig.Calls, c => c.StartsWith("cwdoppler:", StringComparison.Ordinal));
    }

    [Fact]
    public void Rts_on_a_flow_control_cat_port_is_refused()
    {
        var rig = new RecordingRigController();
        var settings = Settings(RigType.YaesuFt991a, cw => cw.KeyLine = PttLine.Rts);
        using var keyer = new CwKeyerService(rig, settings);

        Assert.Equal(CwKeyerStartResult.RtsBlocked, keyer.Send(0, CwMessage.FromText("E")));
        Assert.Empty(rig.Calls);
    }

    [Fact]
    public void Separate_port_on_the_radio_port_is_refused()
    {
        var rig = new RecordingRigController();
        var settings = Settings(RigType.YaesuFt817, cw =>
        {
            cw.UseSeparatePort = true;
            cw.SeparatePort = "COM7";
        });
        settings.Current.Rig.Port = "COM7";
        using var keyer = new CwKeyerService(rig, settings);

        Assert.Equal(CwKeyerStartResult.PortConflict, keyer.Send(0, CwMessage.FromText("E")));
    }

    [Fact]
    public void Separate_port_is_shared_between_ft4_ptt_and_cw_keyer_without_reopening()
    {
        var ports = new Dictionary<string, RecordingHandshakeSerialPort>(StringComparer.OrdinalIgnoreCase);
        var openCalls = 0;
        var pool = new HandshakePortPool(name =>
        {
            openCalls++;
            var port = new RecordingHandshakeSerialPort(name);
            ports[name] = port;
            return port;
        });

        var rig = new RecordingRigController();
        var settings = Settings(RigType.YaesuFt991a, cw =>
        {
            cw.Wpm = 60;
            cw.UseSeparatePort = true;
            cw.SeparatePort = "COM8";
            cw.KeyLine = PttLine.Dtr;
        });
        settings.Current.Rig.Port = "COM7";
        settings.Current.Ft4.PttMethod = PttMethod.SeparateComPort;
        settings.Current.Ft4.SeparatePttPort = "COM8";
        settings.Current.Ft4.PttLine = PttLine.Rts;

        using var ft4Ptt = new PttKeyer(
            rig,
            () => settings.Current.Ft4.ToPttOptions(),
            "FT4",
            port => SerialPortConflictHelper.TryDescribeFt4SeparatePttConflict(settings.Current, port, out var m) ? m : null,
            portPool: pool);
        using var cwKeyer = new CwKeyerService(rig, settings, pool);

        // FT4 keys RTS on COM8 and then unkeys, keeping its window lease open.
        ft4Ptt.KeyNow();
        Assert.True(ports["COM8"].RtsEnable);
        Assert.False(ports["COM8"].DtrEnable);
        ft4Ptt.UnkeyNow();
        Assert.False(ports["COM8"].RtsEnable);

        // With FT4's window still open, the Logbook CW keyer shares the same COM8 handle on DTR.
        var finished = new ManualResetEventSlim();
        CwKeyerFinish? finish = null;
        cwKeyer.Finished += (_, e) => { finish = e.Finish; finished.Set(); };

        Assert.Equal(CwKeyerStartResult.Started, cwKeyer.Send(0, CwMessage.FromText("E")));
        Assert.True(finished.Wait(TimeSpan.FromSeconds(5)));

        Assert.Equal(CwKeyerFinish.Completed, finish);
        Assert.Equal(1, openCalls);
        Assert.True(ports["COM8"].IsOpen);
        Assert.False(ports["COM8"].DtrEnable);
        Assert.Contains("dtr:True", ports["COM8"].Events);

        // Releasing FT4 leaves COM8 open while CW still holds a lease; releasing CW closes COM8.
        ft4Ptt.ReleasePort();
        Assert.True(ports["COM8"].IsOpen);

        cwKeyer.ReleasePort();
        Assert.False(ports["COM8"].IsOpen);
    }

    [Fact]
    public void ReleaseUnusedPort_closes_separate_port_when_cw_settings_change()
    {
        RecordingHandshakeSerialPort? created = null;
        var pool = new HandshakePortPool(name => created = new RecordingHandshakeSerialPort(name));
        var rig = new RecordingRigController();
        var settings = Settings(RigType.YaesuFt817, cw =>
        {
            cw.Wpm = 60;
            cw.UseSeparatePort = true;
            cw.SeparatePort = "COM8";
        });
        using var keyer = new CwKeyerService(rig, settings, pool);
        var finished = new ManualResetEventSlim();
        keyer.Finished += (_, _) => finished.Set();

        Assert.Equal(CwKeyerStartResult.Started, keyer.Send(0, CwMessage.FromText("E")));
        Assert.True(finished.Wait(TimeSpan.FromSeconds(5)));
        Assert.NotNull(created);
        Assert.True(created!.IsOpen);

        settings.Current.QsoLogbook.CwKeyer.UseSeparatePort = false;
        keyer.ReleaseUnusedPort();

        Assert.False(created.IsOpen);
    }

    [Fact]
    public void Line_keying_without_rig_control_is_refused()
    {
        var rig = new RecordingRigController();
        var settings = Settings(RigType.YaesuFt817);
        settings.Current.Rig.Enabled = false;
        using var keyer = new CwKeyerService(rig, settings);

        Assert.Equal(CwKeyerStartResult.RigNotConnected, keyer.Send(0, CwMessage.FromText("E")));
    }

    [Fact]
    public void Keyboard_line_keys_two_letters_with_a_character_gap()
    {
        var rig = new RecordingRigController();
        var settings = Settings(RigType.YaesuFt817, cw => cw.Wpm = 60);
        using var keyer = new CwKeyerService(rig, settings);
        var finished = new ManualResetEventSlim();
        var progressed = new List<string>();
        keyer.KeyboardProgress += (_, e) => progressed.Add(e.Symbol.Value);
        keyer.Finished += (_, _) => finished.Set();

        Assert.Equal(CwKeyerStartResult.Started, keyer.BeginKeyboard());
        Assert.True(keyer.IsKeyboardSession);
        Assert.True(keyer.Enqueue(CwSymbol.Character('E')));
        Assert.True(keyer.Enqueue(CwSymbol.Character('T')));
        // E = dit, T = dah; allow the session to drain then stop.
        Assert.True(SpinWait.SpinUntil(() => progressed.Count >= 2, TimeSpan.FromSeconds(5)));
        keyer.Stop();
        Assert.True(finished.Wait(TimeSpan.FromSeconds(5)));

        Assert.Equal(["E", "T"], progressed);
        Assert.Contains("cwkey:dtr:on", rig.Calls);
        Assert.Equal("cwkey:dtr:off", rig.Calls[^1]);
        Assert.False(keyer.IsSending);
    }

    [Fact]
    public void Keyboard_line_word_gap_is_longer_than_a_character_gap()
    {
        var rig = new RecordingRigController();
        var settings = Settings(RigType.YaesuFt817, cw => cw.Wpm = 60);
        using var keyer = new CwKeyerService(rig, settings);
        var progressed = new List<string>();
        keyer.KeyboardProgress += (_, e) => progressed.Add(e.Symbol.IsWordGap ? " " : e.Symbol.Value);

        Assert.Equal(CwKeyerStartResult.Started, keyer.BeginKeyboard());
        Assert.True(keyer.Enqueue(CwSymbol.Character('E')));
        Assert.True(keyer.Enqueue(CwSymbol.WordGap));
        Assert.True(keyer.Enqueue(CwSymbol.Character('T')));
        Assert.True(SpinWait.SpinUntil(() => progressed.Count >= 3, TimeSpan.FromSeconds(5)));
        keyer.Stop();

        Assert.Equal(["E", " ", "T"], progressed);
    }

    [Fact]
    public void Keyboard_backspace_drops_unsent_symbol()
    {
        var rig = new RecordingRigController();
        var settings = Settings(RigType.YaesuFt817, cw => cw.Wpm = 5);
        using var keyer = new CwKeyerService(rig, settings);
        var progressed = new List<string>();
        var finished = new ManualResetEventSlim();
        keyer.KeyboardProgress += (_, e) =>
        {
            progressed.Add(e.Symbol.Value);
            // Hold the first symbol long enough to drop the second before it starts.
            Thread.Sleep(200);
        };
        keyer.Finished += (_, _) => finished.Set();

        Assert.Equal(CwKeyerStartResult.Started, keyer.BeginKeyboard());
        Assert.True(keyer.Enqueue(CwSymbol.Character('E')));
        Assert.True(keyer.Enqueue(CwSymbol.Character('T')));
        Assert.True(SpinWait.SpinUntil(() => progressed.Count >= 1, TimeSpan.FromSeconds(5)));
        Assert.True(keyer.TryDropLastUnsent());
        keyer.Stop();
        Assert.True(finished.Wait(TimeSpan.FromSeconds(5)));

        Assert.Equal(["E"], progressed);
        Assert.Equal("cwkey:dtr:off", rig.Calls[^1]);
    }

    [Fact]
    public void Keyboard_kenwood_batches_queued_symbols_and_stop_clears()
    {
        var rig = new RecordingRigController();
        var settings = Settings(RigType.KenwoodTs590sg, cw => cw.Wpm = 60);
        using var keyer = new CwKeyerService(rig, settings);
        var finished = new ManualResetEventSlim();
        keyer.Finished += (_, _) => finished.Set();

        Assert.Equal(CwKeyerStartResult.Started, keyer.BeginKeyboard());
        Assert.True(keyer.Enqueue(CwMessage.FromText("CQ")));
        Assert.True(SpinWait.SpinUntil(
            () => rig.Calls.Any(c => c.StartsWith("cwtext:", StringComparison.Ordinal)),
            TimeSpan.FromSeconds(5)));
        keyer.Stop();
        Assert.True(finished.Wait(TimeSpan.FromSeconds(5)));

        Assert.DoesNotContain(rig.Calls, c => c.StartsWith("cwspeed:", StringComparison.Ordinal));
        Assert.Contains("cwtext:CQ", rig.Calls);
        Assert.DoesNotContain("cwtext:C", rig.Calls);
        Assert.DoesNotContain("cwtext:Q", rig.Calls);
        Assert.Contains("cwstop", rig.Calls);
    }

    [Fact]
    public void Keyboard_kenwood_sends_a_second_piece_after_the_first_finishes()
    {
        var rig = new RecordingRigController();
        var settings = Settings(RigType.KenwoodTs590sg, cw => cw.Wpm = 60);
        using var keyer = new CwKeyerService(rig, settings);
        var progressed = new List<string>();
        keyer.KeyboardProgress += (_, e) => progressed.Add(e.Symbol.Value);

        Assert.Equal(CwKeyerStartResult.Started, keyer.BeginKeyboard());
        Assert.True(keyer.Enqueue(CwMessage.FromText("CQ")));
        Assert.True(SpinWait.SpinUntil(() => progressed.Count >= 2, TimeSpan.FromSeconds(5)));
        Assert.True(SpinWait.SpinUntil(
            () => rig.Calls.Contains("cwtext:CQ"),
            TimeSpan.FromSeconds(5)));

        Assert.True(keyer.Enqueue(CwSymbol.Character('X')));
        Assert.True(SpinWait.SpinUntil(
            () => rig.Calls.Contains("cwtext:X"),
            TimeSpan.FromSeconds(5)));

        keyer.Stop();

        Assert.Equal(["C", "Q", "X"], progressed);
        Assert.Contains("cwtext:CQ", rig.Calls);
        Assert.Contains("cwtext:X", rig.Calls);
    }

    [Fact]
    public void Keyboard_text_keeps_session_when_a_piece_is_rejected()
    {
        var rig = new RecordingRigController();
        var settings = Settings(RigType.IcomIc9700, cw => cw.Wpm = 60);
        using var keyer = new CwKeyerService(rig, settings);
        var finished = new ManualResetEventSlim();
        keyer.Finished += (_, _) => finished.Set();

        Assert.Equal(CwKeyerStartResult.Started, keyer.BeginKeyboard());
        rig.CwResult = false;
        Assert.True(keyer.Enqueue(CwSymbol.Character('E')));
        Assert.True(SpinWait.SpinUntil(
            () => rig.Calls.Contains("cwtext:E"),
            TimeSpan.FromSeconds(5)));

        Assert.True(keyer.IsKeyboardSession);
        Assert.False(finished.IsSet);
        Assert.DoesNotContain("cwstop", rig.Calls);

        rig.CwResult = true;
        Assert.True(keyer.Enqueue(CwSymbol.Character('T')));
        Assert.True(SpinWait.SpinUntil(
            () => rig.Calls.Contains("cwtext:T"),
            TimeSpan.FromSeconds(5)));

        keyer.Stop();
        Assert.True(finished.Wait(TimeSpan.FromSeconds(5)));
        Assert.Contains("cwstop", rig.Calls);
    }

    [Fact]
    public void Keyboard_text_holds_doppler_through_idle_tail_then_releases()
    {
        var rig = new RecordingRigController();
        var settings = Settings(RigType.KenwoodTs590sg, cw => cw.Wpm = 60);
        using var keyer = new CwKeyerService(rig, settings);

        Assert.Equal(CwKeyerStartResult.Started, keyer.BeginKeyboard());
        Assert.True(keyer.Enqueue(CwSymbol.Character('E')));
        Assert.True(SpinWait.SpinUntil(
            () => rig.Calls.Contains("cwtext:E"),
            TimeSpan.FromSeconds(5)));

        // While the idle tail is still open, Doppler stays held and a second letter is protected.
        Assert.Contains("cwdoppler:on", rig.Calls);
        var offBeforeTail = rig.Calls.Count(c => c == "cwdoppler:off");
        Assert.True(keyer.Enqueue(CwSymbol.Character('T')));
        Assert.True(SpinWait.SpinUntil(
            () => rig.Calls.Contains("cwtext:ET") || rig.Calls.Contains("cwtext:T"),
            TimeSpan.FromSeconds(5)));

        // After the tail with an empty queue, Doppler releases while the session stays open.
        Assert.True(SpinWait.SpinUntil(
            () => rig.Calls.Count(c => c == "cwdoppler:off") > offBeforeTail,
            TimeSpan.FromSeconds(5)));
        Assert.True(keyer.IsKeyboardSession);

        keyer.Stop();
    }

    [Fact]
    public void SendProbe_enforces_hard_time_cap_and_unkeys_line()
    {
        var rig = new RecordingRigController();
        var settings = Settings(RigType.YaesuFt817, cw => cw.Wpm = 5);
        using var keyer = new CwKeyerService(rig, settings);
        var finished = new ManualResetEventSlim();
        CwKeyerFinishedEventArgs? args = null;
        keyer.Finished += (_, e) => { args = e; finished.Set(); };

        Assert.Equal(
            CwKeyerStartResult.Started,
            keyer.SendProbe(CwMessage.FromText("MM9SQL/P"), TimeSpan.FromMilliseconds(300)));
        Assert.True(keyer.IsProbeSession);
        Assert.True(finished.Wait(TimeSpan.FromSeconds(5)));

        Assert.NotNull(args);
        Assert.Equal(CwKeyerService.ProbeSlot, args!.Slot);
        Assert.Equal(CwKeyerFinish.Aborted, args.Finish);
        Assert.True(args.TimedOut);
        Assert.Equal("cwkey:dtr:off", rig.Calls[^1]);
        Assert.False(keyer.IsSending);
    }

    [Fact]
    public void SendProbe_enforces_hard_time_cap_and_stops_text_radio()
    {
        var rig = new RecordingRigController();
        var settings = Settings(RigType.KenwoodTs590sg, cw => cw.Wpm = 5);
        using var keyer = new CwKeyerService(rig, settings);
        var finished = new ManualResetEventSlim();
        CwKeyerFinishedEventArgs? args = null;
        keyer.Finished += (_, e) => { args = e; finished.Set(); };

        Assert.Equal(
            CwKeyerStartResult.Started,
            keyer.SendProbe(CwMessage.FromText("MM9SQL/P"), TimeSpan.FromMilliseconds(250)));
        Assert.True(finished.Wait(TimeSpan.FromSeconds(5)));

        Assert.NotNull(args);
        Assert.Equal(CwKeyerFinish.Aborted, args!.Finish);
        Assert.True(args.TimedOut);
        Assert.Contains("cwstop", rig.Calls);
        Assert.False(keyer.IsSending);
    }

    [Fact]
    public void SendProbe_aborts_running_macro_and_macro_aborts_running_probe()
    {
        var rig = new RecordingRigController();
        var settings = Settings(RigType.YaesuFt817, cw => cw.Wpm = 5);
        using var keyer = new CwKeyerService(rig, settings);
        var finishes = new List<CwKeyerFinishedEventArgs>();
        var gate = new object();
        keyer.Finished += (_, e) => { lock (gate) finishes.Add(e); };

        Assert.Equal(CwKeyerStartResult.Started, keyer.Send(0, CwMessage.FromText("CQ CQ CQ")));
        Assert.Equal(0, keyer.ActiveSlot);
        Thread.Sleep(50);

        Assert.Equal(
            CwKeyerStartResult.Started,
            keyer.SendProbe(CwMessage.FromText("MM9SQL"), TimeSpan.FromSeconds(5)));
        Assert.True(keyer.IsProbeSession);
        Thread.Sleep(50);

        Assert.Equal(CwKeyerStartResult.Started, keyer.Send(1, CwMessage.FromText("E")));
        Assert.Equal(1, keyer.ActiveSlot);
        keyer.Stop();

        lock (gate)
        {
            Assert.Contains(finishes, f => f.Slot == 0 && f.Finish == CwKeyerFinish.Aborted);
            Assert.Contains(finishes, f => f.Slot == CwKeyerService.ProbeSlot && f.Finish == CwKeyerFinish.Aborted && !f.TimedOut);
        }
        Assert.Equal("cwkey:dtr:off", rig.Calls[^1]);
    }

    private static FakeSettings Settings(RigType type, Action<CwKeyerSettings>? configure = null)
    {
        var settings = new FakeSettings();
        settings.Current.Rig.Enabled = true;
        settings.Current.Rig.Type = type;
        settings.Current.QsoLogbook.CwKeyer.Enabled = true;
        configure?.Invoke(settings.Current.QsoLogbook.CwKeyer);
        return settings;
    }

    private sealed class FakeSettings : ISettingsService
    {
        public AppSettings Current { get; } = new();
        public string SettingsPath => "";
        public string? LoadError => null;
        public bool CanPersist => true;
        public string SerializeCurrent() => "";
        public Task ReplaceAndSaveAsync(AppSettings imported, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
        public void Load() { }
        public Task LoadAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task SaveAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public void RequestSave() { }
        public Task FlushAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public void SyncGridFromLatLon() { }
        public void SyncLatLonFromGrid() { }
        public void EnsureSavedStations() { }
        public void ApplyActiveStation() { }
        public void SyncActiveStationFromGroundStation() { }
    }

    private sealed class RecordingHandshakeSerialPort(string portName) : IHandshakeSerialPort
    {
        private bool _dtr;
        private bool _rts;

        public string PortName { get; } = portName;
        public bool IsOpen { get; private set; }
        public List<string> Events { get; } = [];

        public bool DtrEnable
        {
            get => _dtr;
            set
            {
                _dtr = value;
                Events.Add($"dtr:{value}");
            }
        }

        public bool RtsEnable
        {
            get => _rts;
            set
            {
                _rts = value;
                Events.Add($"rts:{value}");
            }
        }

        public void Open() => IsOpen = true;

        public void Dispose() => IsOpen = false;
    }
}
