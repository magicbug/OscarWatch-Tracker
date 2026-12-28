using OscarWatch.Core.Hardware;
using OscarWatch.Core.Terminal;
using OscarWatch.Core.Terminal.Modem;
using OscarWatch.Hardware;
using OscarWatch.Terminal;
using OscarWatch.Tests.Hardware;
using OscarWatch.Tests.Terminal.Modem;

namespace OscarWatch.Tests.Terminal;

[Collection(PacketAudioCollection.Name)]
public sealed class BuiltInModemTransportTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    private sealed class Harness : IAsyncDisposable
    {
        public Harness(Action<TerminalSettings>? configure = null, int sampleRate = 12000)
        {
            Settings.Transport = TerminalTransportKind.BuiltIn;
            Settings.ModemTxDelayMs = 50;
            Settings.ModemTxTailMs = 20;
            Settings.BuiltIn.PttMethod = PttMethod.Cat;
            Settings.BuiltIn.Duplex = TerminalDuplexMode.Full;
            // Default watchdog is 10 s. A loaded runner can delay the drain poll past that
            // even after the fake soundcard has already finished playing.
            Settings.BuiltIn.WatchdogSeconds = 30;
            configure?.Invoke(Settings);
            Settings.Normalise();
            Audio = new FakePacketAudio(sampleRate);
            Ptt = new PttKeyer(Rig, () => Settings.BuiltIn.ToPttOptions(), "Terminal");
            Modem = new BuiltInModemTransport(Audio, Ptt, () => Settings, Rig, new Random(1));
            Modem.FrameReceived += f =>
            {
                lock (Received)
                    Received.Add(f);
            };
        }

        public TerminalSettings Settings { get; } = new();
        public RecordingRigController Rig { get; } = new();
        public FakePacketAudio Audio { get; private set; } = new();
        public PttKeyer Ptt { get; }
        public BuiltInModemTransport Modem { get; }
        public List<TerminalReceivedFrame> Received { get; } = [];

        public Task StartAsync() => Modem.ConnectAsync(CancellationToken.None);

        public int KeyCount => Rig.Calls.Count(c => c == "ptt:on");

        public ValueTask DisposeAsync() => Modem.DisposeAsync();
    }

    [Theory]
    [InlineData(TerminalDuplexMode.Auto, TerminalLinkType.Simplex, true)]
    [InlineData(TerminalDuplexMode.Auto, TerminalLinkType.SameBand, true)]
    [InlineData(TerminalDuplexMode.Auto, TerminalLinkType.Crossband, false)]
    [InlineData(TerminalDuplexMode.Auto, TerminalLinkType.Unknown, true)]
    [InlineData(TerminalDuplexMode.Full, TerminalLinkType.Simplex, false)]
    [InlineData(TerminalDuplexMode.Half, TerminalLinkType.Crossband, true)]
    public void Auto_duplex_follows_the_link_type(TerminalDuplexMode mode, TerminalLinkType link, bool half) =>
        Assert.Equal(half, BuiltInModemTransport.ResolveHalfDuplex(mode, link));

    [Fact]
    public async Task Start_sends_cat_ptt_off_before_anything_else()
    {
        await using var h = new Harness();
        await h.StartAsync();

        Assert.True(h.Audio.Started);
        Assert.Equal(["ptt:off"], h.Rig.Calls);
        Assert.Equal("OscarWatch 1200 AFSK, full duplex", h.Modem.ModemDescription);
    }

    [Fact]
    public async Task Rig_reconnect_sends_cat_ptt_off_again()
    {
        await using var h = new Harness();
        await h.StartAsync();
        h.Rig.Connected = false;
        // The reconnect watch polls about once a second. A fixed pause can close
        // before that poll runs on a busy CI agent, so the rig stays down until a
        // poll has seen it drop.
        await WaitUntilAsync(() => h.Rig.DisconnectedStatusReads >= 1);
        h.Rig.Connected = true;

        await WaitUntilAsync(() => h.Rig.Calls.Count(c => c == "ptt:off") >= 2);
        Assert.Equal(0, h.KeyCount);
    }

    [Fact]
    public async Task A_frame_is_keyed_played_and_decodable()
    {
        await using var h = new Harness();
        await h.StartAsync();
        var frame = ModemTestSignals.UiFrame(":MM9SQL   :hello");

        await h.Modem.SendAsync(frame, 0, CancellationToken.None).WaitAsync(Timeout);

        Assert.Equal(["ptt:off", "ptt:on", "ptt:off"], h.Rig.Calls);
        var decoded = AfskReceiver.DecodeAll(h.Audio.Played, h.Audio.PlaybackSampleRate, AfskBitFixMode.Off);
        Assert.Equal(frame, Assert.Single(decoded).Ax25);
    }

    [Fact]
    public async Task G3ruh_frames_chained_while_keyed_use_one_scrambler_state()
    {
        await using var h = new Harness(
            s =>
            {
                s.BuiltIn.RateMode = BuiltInModemRateMode.G3ruh9600;
                s.BuiltIn.TxLevel9600 = 0.4;
            },
            sampleRate: 48000);
        await h.StartAsync();
        var first = ModemTestSignals.UiFrame(":MM9SQL   :9600 first");
        var second = ModemTestSignals.UiFrame(":MM9SQL   :9600 second");

        await SendChainedWhileKeyedAsync(h, first, second);

        Assert.Equal(1, h.KeyCount);
        var decoded = G3ruhReceiver.DecodeAll(h.Audio.Played, h.Audio.PlaybackSampleRate, AfskBitFixMode.Off);
        Assert.Equal([first, second], decoded.Select(d => d.Ax25).ToList());
    }

    [Fact]
    public async Task Frames_queued_while_keyed_are_chained_into_one_transmission()
    {
        await using var h = new Harness();
        await h.StartAsync();
        var first = ModemTestSignals.UiFrame(":MM9SQL   :first frame of the chain");
        var second = ModemTestSignals.UiFrame(":MM9SQL   :second frame");

        await SendChainedWhileKeyedAsync(h, first, second);

        Assert.Equal(1, h.KeyCount);
        var decoded = AfskReceiver.DecodeAll(h.Audio.Played, h.Audio.PlaybackSampleRate, AfskBitFixMode.Off);
        Assert.Equal([first, second], decoded.Select(d => d.Ax25).ToList());
    }

    [Fact]
    public async Task Failed_uplink_hold_means_no_transmission()
    {
        await using var h = new Harness();
        var pttCallsAtHold = -1;
        h.Modem.BeforeKey = (_, _) =>
        {
            pttCallsAtHold = h.KeyCount;
            return Task.FromResult(false);
        };
        await h.StartAsync();

        var ex = await Assert.ThrowsAsync<TerminalTransmitException>(() =>
            h.Modem.SendAsync(ModemTestSignals.UiFrame("x"), 0, CancellationToken.None).WaitAsync(Timeout));

        Assert.Equal(TerminalTransmitFailure.UplinkHoldFailed, ex.Failure);
        Assert.Equal(0, pttCallsAtHold);
        Assert.Equal(0, h.KeyCount);
        Assert.Empty(h.Audio.Played);
    }

    [Fact]
    public async Task Before_key_runs_before_ptt_and_gets_the_airtime()
    {
        await using var h = new Harness();
        var holds = new List<(TimeSpan Airtime, int Keys)>();
        h.Modem.BeforeKey = (airtime, _) =>
        {
            holds.Add((airtime, h.KeyCount));
            return Task.FromResult(true);
        };
        await h.StartAsync();

        await h.Modem.SendAsync(ModemTestSignals.UiFrame("hello"), 0, CancellationToken.None).WaitAsync(Timeout);

        var (airtime, keys) = Assert.Single(holds);
        Assert.Equal(0, keys);
        Assert.InRange(airtime.TotalMilliseconds, 200, 600);
        Assert.Equal(1, h.KeyCount);
    }

    [Fact]
    public async Task Watchdog_drops_ptt_on_an_over_long_transmission()
    {
        await using var h = new Harness(s => s.BuiltIn.WatchdogSeconds = 1);
        await h.StartAsync();
        var huge = ModemTestSignals.UiFrame(new string('A', 250));

        var ex = await Assert.ThrowsAsync<TerminalTransmitException>(() =>
            h.Modem.SendAsync(huge, 0, CancellationToken.None).WaitAsync(Timeout));

        Assert.Equal(TerminalTransmitFailure.Watchdog, ex.Failure);
        Assert.Equal("ptt:off", h.Rig.Calls[^1]);
        Assert.False(h.Ptt.IsKeyed);
        Assert.True(h.Audio.ClearCount > 0);
    }

    [Fact]
    public async Task Half_duplex_waits_for_a_busy_channel_then_gives_up()
    {
        await using var h = new Harness(s =>
        {
            s.BuiltIn.Duplex = TerminalDuplexMode.Half;
            s.BuiltIn.MaxChannelWaitMs = 400;
        });
        await h.StartAsync();

        using var feeding = new CancellationTokenSource();
        var busy = FeedFlagsAsync(h.Audio, feeding.Token);
        await WaitUntilAsync(() => h.Modem.Dcd);

        var ex = await Assert.ThrowsAsync<TerminalTransmitException>(() =>
            h.Modem.SendAsync(ModemTestSignals.UiFrame("x"), 0, CancellationToken.None).WaitAsync(Timeout));
        feeding.Cancel();
        await busy;

        Assert.Equal(TerminalTransmitFailure.ChannelBusy, ex.Failure);
        Assert.Equal(0, h.KeyCount);
    }

    [Fact]
    public async Task Half_duplex_own_digipeat_does_not_abandon_the_next_send()
    {
        await using var h = new Harness(s =>
        {
            s.BuiltIn.Duplex = TerminalDuplexMode.Half;
            s.BuiltIn.Persist = 255;
            s.BuiltIn.SlotTimeMs = 20;
            s.BuiltIn.TurnaroundGuardMs = 40;
            s.BuiltIn.MaxChannelWaitMs = 300;
            s.ModemTxDelayMs = 30;
            s.ModemTxTailMs = 10;
        });
        await h.StartAsync();

        await h.Modem.SendAsync(ModemTestSignals.UiFrame("CQ"), 0, CancellationToken.None).WaitAsync(Timeout);
        Assert.Equal(1, h.KeyCount);

        using var feeding = new CancellationTokenSource();
        var replay = FeedFlagsAsync(h.Audio, feeding.Token);
        await WaitUntilAsync(() => h.Modem.Dcd);

        var send = h.Modem.SendAsync(ModemTestSignals.UiFrame("again"), 0, CancellationToken.None);
        await Task.Delay(500);
        Assert.False(send.IsCompleted, "own digipeat must not use up the channel wait");

        feeding.Cancel();
        try { await replay; } catch (OperationCanceledException) { }
        h.Audio.Feed(new float[h.Audio.CaptureSampleRate / 5]);
        await send.WaitAsync(Timeout);

        Assert.Equal(2, h.KeyCount);
    }

    [Fact]
    public async Task Half_duplex_does_not_treat_open_squelch_hiss_as_a_busy_channel()
    {
        await using var h = new Harness(s =>
        {
            s.BuiltIn.Duplex = TerminalDuplexMode.Half;
            s.BuiltIn.Persist = 255;
            s.BuiltIn.SlotTimeMs = 20;
            s.BuiltIn.MaxChannelWaitMs = 800;
        });
        await h.StartAsync();

        using var feeding = new CancellationTokenSource();
        var hiss = FeedNoiseAsync(h.Audio, feeding.Token);
        await Task.Delay(250);

        await h.Modem.SendAsync(ModemTestSignals.UiFrame("through hiss"), 0, CancellationToken.None)
            .WaitAsync(Timeout);
        feeding.Cancel();
        try { await hiss; } catch (OperationCanceledException) { }

        Assert.Equal(1, h.KeyCount);
        Assert.False(h.Modem.Dcd);
    }

    [Fact]
    public async Task Half_duplex_blanks_receive_while_keyed_and_hears_the_reply_after_the_guard()
    {
        await using var h = new Harness(s =>
        {
            s.BuiltIn.Duplex = TerminalDuplexMode.Half;
            s.BuiltIn.TurnaroundGuardMs = 150;
        });
        await h.StartAsync();
        var duringTx = ModemTestSignals.UiFrame(":MM9SQL   :heard while keyed", source: "G4ABC");
        var afterTx = ModemTestSignals.UiFrame(":MM9SQL   :digipeated reply", source: "G4XYZ");

        var send = h.Modem.SendAsync(ModemTestSignals.UiFrame("my frame"), 0, CancellationToken.None);
        await WaitUntilAsync(() => h.Modem.IsTransmitting);
        h.Audio.Feed(ModemTestSignals.Transmission([duringTx], h.Audio.CaptureSampleRate));
        await send.WaitAsync(Timeout);
        await Task.Delay(250);
        h.Audio.Feed(ModemTestSignals.Transmission([afterTx], h.Audio.CaptureSampleRate));
        await WaitUntilAsync(() =>
        {
            lock (h.Received)
                return h.Received.Count > 0;
        });
        await Task.Delay(200);

        lock (h.Received)
            Assert.Equal(afterTx, Assert.Single(h.Received).Ax25);
    }

    [Fact]
    public async Task Half_duplex_keeps_listening_through_the_turnaround_guard()
    {
        await using var h = new Harness(s =>
        {
            s.BuiltIn.Duplex = TerminalDuplexMode.Half;
            s.BuiltIn.TurnaroundGuardMs = 1000;
        });
        await h.StartAsync();
        var reply = ModemTestSignals.UiFrame(":MM9SQL   :heard in the guard", source: "G4XYZ");

        await h.Modem.SendAsync(ModemTestSignals.UiFrame("my frame"), 0, CancellationToken.None);
        h.Audio.Feed(ModemTestSignals.Transmission([reply], h.Audio.CaptureSampleRate));
        await WaitUntilAsync(() =>
        {
            lock (h.Received)
                return h.Received.Count > 0;
        });

        lock (h.Received)
            Assert.Equal(reply, Assert.Single(h.Received).Ax25);
    }

    [Fact]
    public async Task Full_duplex_keeps_receiving_while_keyed()
    {
        await using var h = new Harness();
        await h.StartAsync();
        var heard = ModemTestSignals.UiFrame(":MM9SQL   :own digipeat", source: "G4ABC");

        var send = h.Modem.SendAsync(ModemTestSignals.UiFrame(new string('B', 120)), 0, CancellationToken.None);
        await WaitUntilAsync(() => h.Modem.IsTransmitting);
        h.Audio.Feed(ModemTestSignals.Transmission([heard], h.Audio.CaptureSampleRate));
        await WaitUntilAsync(() =>
        {
            lock (h.Received)
                return h.Received.Count > 0;
        });
        var stillKeyed = h.Modem.IsTransmitting;
        await send.WaitAsync(Timeout);

        Assert.True(stillKeyed);
        lock (h.Received)
        {
            var frame = Assert.Single(h.Received);
            Assert.Equal(heard, frame.Ax25);
            Assert.Equal(0, frame.RadioPort);
            Assert.NotNull(frame.Quality);
        }
    }

    private static async Task FeedFlagsAsync(FakePacketAudio audio, CancellationToken ct)
    {
        var modulator = new AfskStreamModulator(audio.CaptureSampleRate, 0.5);
        try
        {
            while (!ct.IsCancellationRequested)
            {
                audio.Feed(modulator.Append(HdlcEncoder.FlagBits(15)));
                await Task.Delay(100, ct);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private static async Task FeedNoiseAsync(FakePacketAudio audio, CancellationToken ct)
    {
        var chunk = new float[audio.CaptureSampleRate / 10];
        var seed = 17;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                Array.Clear(chunk);
                ModemTestSignals.AddNoise(chunk, 0.35, seed++);
                audio.Feed(chunk);
                await Task.Delay(50, ct);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    [Fact]
    public async Task A_silent_capture_stream_is_reopened()
    {
        await using var h = new Harness();
        h.Modem.CaptureStallTimeout = TimeSpan.FromMilliseconds(300);
        await h.StartAsync();

        await WaitUntilAsync(() => h.Audio.StartCount >= 2);
        Assert.True(h.Modem.CaptureRestarts >= 1);
    }

    [Fact]
    public async Task Flowing_capture_is_not_reopened()
    {
        await using var h = new Harness();
        // A busy CI runner can pause this thread for more than a few hundred milliseconds.
        // The limit has to sit above that, or a flowing stream looks like a dead soundcard.
        h.Modem.CaptureStallTimeout = TimeSpan.FromSeconds(3);
        await h.StartAsync();

        var chunk = new float[Math.Max(1, h.Audio.CaptureSampleRate / 50)];
        var until = DateTime.UtcNow + TimeSpan.FromSeconds(1);
        while (DateTime.UtcNow < until)
        {
            h.Audio.Feed(chunk);
            await Task.Delay(20);
        }

        Assert.Equal(1, h.Audio.StartCount);
        Assert.Equal(0, h.Modem.CaptureRestarts);
    }

    [Fact]
    public async Task Waterfall_spectrum_peaks_at_the_received_tone()
    {
        await using var h = new Harness();
        var bins = new float[271];
        Assert.False(h.Modem.TryBuildSpectrum(bins, 300, 3000));

        await h.StartAsync();
        var tone = new float[h.Audio.CaptureSampleRate / 2];
        for (var i = 0; i < tone.Length; i++)
            tone[i] = 0.5f * MathF.Sin(2 * MathF.PI * 1200 * i / h.Audio.CaptureSampleRate);
        h.Audio.Feed(tone);

        await WaitUntilAsync(() => h.Modem.TryBuildSpectrum(bins, 300, 3000));
        var peak = Array.IndexOf(bins, bins.Max());
        var peakHz = 300 + (3000 - 300) * peak / (double)(bins.Length - 1);
        Assert.InRange(peakHz, 1170, 1230);
    }

    [Fact]
    public async Task Half_duplex_waits_for_dwait_after_receive_dcd_clears()
    {
        await using var h = new Harness(s =>
        {
            s.BuiltIn.Duplex = TerminalDuplexMode.Half;
            s.BuiltIn.Persist = 255;
            s.BuiltIn.SlotTimeMs = 20;
            s.BuiltIn.DwaitMs = 200;
            s.BuiltIn.MaxChannelWaitMs = 2000;
        });
        await h.StartAsync();

        // Feed a tone burst to assert DCD, then silence so DCD drops and starts the DWAIT timer.
        var carrier = AfskModulator.TestTone(AfskTestTone.Alternating, 0.25, h.Audio.CaptureSampleRate, 0.5);
        h.Audio.Feed(carrier);
        await WaitUntilAsync(() => h.Modem.Dcd);

        h.Audio.Feed(new float[h.Audio.CaptureSampleRate / 2]);
        await WaitUntilAsync(() => !h.Modem.Dcd);

        var sw = System.Diagnostics.Stopwatch.StartNew();
        await h.Modem.SendAsync(ModemTestSignals.UiFrame("after dwait"), 0, CancellationToken.None).WaitAsync(Timeout);
        sw.Stop();

        Assert.True(sw.ElapsedMilliseconds >= 150, $"expected DWAIT hold (~200 ms), keyed after {sw.ElapsedMilliseconds} ms");
    }

    /// <summary>
    /// Holds the fake soundcard while the second frame is queued, so a stalled test thread
    /// cannot let the first transmission drain and unkey before the chain is built.
    /// </summary>
    private static async Task SendChainedWhileKeyedAsync(Harness h, byte[] first, byte[] second)
    {
        var margin = (long)(h.Audio.PlaybackSampleRate * BuiltInModemTransport.ChainMarginSeconds);
        h.Audio.HoldPlayback();
        try
        {
            var sendFirst = h.Modem.SendAsync(first, 0, CancellationToken.None);
            await WaitUntilAsync(() =>
                h.Modem.IsTransmitting && h.Audio.QueuedPlaybackSamples > margin);
            var playedBeforeSecond = h.Audio.Played.Length;
            var sendSecond = h.Modem.SendAsync(second, 0, CancellationToken.None);
            await WaitUntilAsync(() => h.Audio.Played.Length > playedBeforeSecond);
            h.Audio.ResumePlayback();
            await Task.WhenAll(sendFirst, sendSecond).WaitAsync(Timeout);
        }
        finally
        {
            h.Audio.ResumePlayback();
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + Timeout;
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
                throw new TimeoutException("Condition not met");
            await Task.Delay(5);
        }
    }
}
