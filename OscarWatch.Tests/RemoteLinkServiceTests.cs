using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using OscarWatch.Core.Ft4;
using OscarWatch.Core.Models;
using OscarWatch.Core.RemoteLink;
using OscarWatch.Core.Terminal;
using OscarWatch.RemoteLink;

namespace OscarWatch.Tests;

[Collection(NetworkRadioCollection.Name)]
public class RemoteLinkServiceTests
{
    [Fact]
    public void Settings_are_off_by_default_and_use_port_7374()
    {
        var settings = new RemoteLinkSettings();
        Assert.False(settings.Enabled);
        Assert.Equal(7374, settings.Port);
        Assert.False(settings.AllowLanClients);
        Assert.Equal("", settings.Token);
    }

    [Fact]
    public void Token_match_is_exact_after_trim()
    {
        var token = RemoteLinkSettings.CreateToken();
        Assert.True(RemoteLinkSettings.TokensMatch(token, " " + token + " "));
        Assert.False(RemoteLinkSettings.TokensMatch(token, token + "x"));
        Assert.False(RemoteLinkSettings.TokensMatch("", ""));
    }

    [Fact]
    public void Waterfall_encoder_packs_400_levels()
    {
        var bins = new float[400];
        Array.Fill(bins, -100f);
        bins[10] = -60f;
        var encoded = RemoteLinkWaterfallEncoder.Encode(bins, noiseFloorDb: -100);
        var decoded = RemoteLinkWaterfallEncoder.Decode(encoded);
        Assert.Equal(400, decoded.Length);
        Assert.Equal(0, decoded[0]);
        Assert.Equal(255, decoded[10]);
        Assert.Equal(200, RemoteLinkWaterfallEncoder.BinHz(0));
        Assert.Equal(3000, RemoteLinkWaterfallEncoder.BinHz(399));
    }

    [Fact]
    public void Decode_ids_stay_stable_when_a_newer_duplicate_arrives()
    {
        var slot = new DateTime(2026, 12, 23, 13, 20, 0, DateTimeKind.Utc);
        var older = new Ft4DecodedMessage(slot, "CQ G4ABC IO91", 1200, 0.5f, -8, "CQ", "G4ABC", "IO91", false);
        var newer = older with { };
        var first = RemoteLinkDecodeId.Map([older], "MM9SQL");
        var second = RemoteLinkDecodeId.Map([newer, older], "MM9SQL");
        Assert.Equal(first[0].Id, second[1].Id);
        Assert.NotEqual(second[0].Id, second[1].Id);
        Assert.True(RemoteLinkDecodeId.TryFind([newer, older], first[0].Id, out _));
    }

    [Fact]
    public void Protocol_ignores_unknown_fields()
    {
        Assert.True(RemoteLinkProtocol.TryParse(
            """{"type":"ping","version":1,"requestId":"1","future":true}""",
            out var message,
            out _));
        Assert.Equal("ping", message.Type);
        Assert.Equal("1", message.RequestId);
    }

    [Fact]
    public void Next_pass_prefers_the_pass_in_progress_then_the_earliest_upcoming()
    {
        var now = new DateTime(2026, 12, 23, 13, 0, 0, DateTimeKind.Utc);
        var ended = new PassInfo { SatelliteName = "RS-44", NoradId = "44909", AosUtc = now.AddMinutes(-20), LosUtc = now.AddMinutes(-10), MaxElevationDeg = 20 };
        var later = new PassInfo { SatelliteName = "RS-44", NoradId = "44909", AosUtc = now.AddHours(2), LosUtc = now.AddHours(2).AddMinutes(10), MaxElevationDeg = 40 };
        var current = new PassInfo { SatelliteName = "RS-44", NoradId = "44909", AosUtc = now.AddMinutes(-2), LosUtc = now.AddMinutes(8), MaxElevationDeg = 55, MaxElevationUtc = now.AddMinutes(3), AosAzimuthDeg = 10, LosAzimuthDeg = 200 };
        var issSoon = new PassInfo { SatelliteName = "ISS", NoradId = "25544", AosUtc = now.AddMinutes(30), LosUtc = now.AddMinutes(40), MaxElevationDeg = 30 };
        var issLater = new PassInfo { SatelliteName = "ISS", NoradId = "25544", AosUtc = now.AddHours(2), LosUtc = now.AddHours(2).AddMinutes(10), MaxElevationDeg = 60 };
        var scheduled = new List<ScheduledPassEntry> { new() { NoradId = "25544", AosUtc = issSoon.AosUtc } };

        var next = RemoteLinkPasses.NextBySatellite([later, ended, current, issLater, issSoon], now, scheduled);

        Assert.Equal(RemoteLinkProtocol.FormatUtc(current.AosUtc), next["44909"].AosUtc);
        Assert.True(next["44909"].InProgress);
        Assert.False(next["44909"].Scheduled);
        Assert.Equal(55, next["44909"].MaxElevationDeg);
        Assert.Equal(RemoteLinkProtocol.FormatUtc(issSoon.AosUtc), next["25544"].AosUtc);
        Assert.False(next["25544"].InProgress);
        Assert.True(next["25544"].Scheduled);
        Assert.False(next.ContainsKey("1"));
    }

    [Fact]
    public async Task Pass_alert_is_sent_to_authenticated_clients_and_next_pass_rides_on_satellites()
    {
        var aos = new DateTime(2026, 12, 23, 13, 30, 0, DateTimeKind.Utc);
        var console = new FakeConsole
        {
            NextPass = new RemoteLinkPass
            {
                AosUtc = RemoteLinkProtocol.FormatUtc(aos),
                LosUtc = RemoteLinkProtocol.FormatUtc(aos.AddMinutes(10)),
                MaxElevationDeg = 42.5,
                MaxElevationUtc = RemoteLinkProtocol.FormatUtc(aos.AddMinutes(5)),
                AosAzimuthDeg = 12,
                LosAzimuthDeg = 210,
                Scheduled = true
            }
        };
        var port = FreePort();
        await using var service = new RemoteLinkService(() => console);
        service.ApplySettings(new RemoteLinkSettings { Enabled = true, Port = port, Token = "secret-token" });
        await WaitUntilAsync(() => service.IsListening);

        using var client = new ClientWebSocket();
        await client.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/remote-link"), CancellationToken.None);
        await SendAsync(client, """{"type":"auth","version":1,"requestId":"a","token":"secret-token","wantControl":true}""");
        Assert.Equal("hello", TypeOf(await ReceiveAsync(client)));

        var satellites = await ReceiveUntilAsync(client, "satellites");
        var rows = satellites.GetProperty("satellites");
        var next = rows[0].GetProperty("nextPass");
        Assert.Equal("2026-12-23T13:30:00.000Z", next.GetProperty("aosUtc").GetString());
        Assert.Equal(42.5, next.GetProperty("maxElevationDeg").GetDouble());
        Assert.True(next.GetProperty("scheduled").GetBoolean());
        Assert.Equal(JsonValueKind.Null, rows[1].GetProperty("nextPass").ValueKind);

        service.PublishPassAlert(new PassInfo
        {
            SatelliteName = " RS-44 ",
            NoradId = "44909",
            AosUtc = aos,
            LosUtc = aos.AddMinutes(10),
            MaxElevationDeg = 42.5
        }, aos.AddMinutes(-5));

        var alert = await ReceiveUntilAsync(client, "passAlert");
        var pass = alert.GetProperty("pass");
        Assert.Equal("RS-44", pass.GetProperty("satellite").GetProperty("name").GetString());
        Assert.Equal("44909", pass.GetProperty("satellite").GetProperty("noradId").GetString());
        Assert.Equal("2026-12-23T13:30:00.000Z", pass.GetProperty("aosUtc").GetString());
        Assert.Equal("2026-12-23T13:40:00.000Z", pass.GetProperty("losUtc").GetString());
        Assert.Equal(42.5, pass.GetProperty("maxElevationDeg").GetDouble());
        Assert.Equal(300, pass.GetProperty("secondsUntilAos").GetInt32());

        await service.StopAsync();
    }

    [Fact]
    public async Task Shack_health_standby_schedule_and_log_confirmation_are_reported()
    {
        var console = new FakeConsole
        {
            Running = true,
            Highlight = "newGrid",
            NextPass = new RemoteLinkPass { AosUtc = "2026-12-23T13:30:00.000Z", LosUtc = "2026-12-23T13:40:00.000Z" }
        };
        var port = FreePort();
        await using var service = new RemoteLinkService(() => console);
        service.ApplySettings(new RemoteLinkSettings { Enabled = true, Port = port, Token = "secret-token" });
        await WaitUntilAsync(() => service.IsListening);

        using var client = new ClientWebSocket();
        await client.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/remote-link"), CancellationToken.None);
        await SendAsync(client, """{"type":"auth","version":1,"requestId":"a","token":"secret-token","wantControl":true}""");
        Assert.Equal("hello", TypeOf(await ReceiveAsync(client)));

        var station = await ReceiveUntilAsync(client, "station");
        Assert.True(station.GetProperty("rigConnected").GetBoolean());
        Assert.False(station.GetProperty("rotatorConnected").GetBoolean());
        Assert.True(station.GetProperty("audioAvailable").GetBoolean());
        Assert.False(station.GetProperty("standby").GetBoolean());

        var modem = await ReceiveUntilAsync(client, "modem");
        Assert.Equal("manual", modem.GetProperty("pttMethod").GetString());
        Assert.Equal("key", modem.GetProperty("manualPtt").GetString());

        var decode = await ReceiveUntilAsync(client, "decode");
        Assert.Equal("newGrid", decode.GetProperty("decodes")[0].GetProperty("highlight").GetString());

        await SendAsync(client, """{"type":"setPassScheduled","version":1,"requestId":"p","noradId":"44909","aosUtc":"2026-12-23T13:30:00.000Z","enabled":true}""");
        var ok = await ReceiveUntilAsync(client, "ok");
        Assert.Equal("p", ok.GetProperty("requestId").GetString());
        Assert.True(console.PassScheduled);
        var satellites = await ReceiveUntilAsync(client, "satellites");
        Assert.True(satellites.GetProperty("satellites")[0].GetProperty("nextPass").GetProperty("scheduled").GetBoolean());

        await SendAsync(client, """{"type":"logQso","version":1,"requestId":"l"}""");
        ok = await ReceiveUntilAsync(client, "ok");
        Assert.Equal("G4ABC", ok.GetProperty("loggedCall").GetString());
        modem = await ReceiveUntilAsync(client, "modem");
        Assert.Equal("G4ABC", modem.GetProperty("lastLoggedCall").GetString());

        console.LogSucceeds = false;
        await SendAsync(client, """{"type":"logQso","version":1,"requestId":"f"}""");
        var failed = await ReceiveUntilAsync(client, "error");
        Assert.Equal("logFailed", failed.GetProperty("code").GetString());

        console.TxArmed = true;
        await SendAsync(client, """{"type":"setStandby","version":1,"requestId":"b","enabled":true}""");
        ok = await ReceiveUntilAsync(client, "ok");
        Assert.Equal("b", ok.GetProperty("requestId").GetString());
        Assert.True(console.Standby);
        Assert.False(console.TxArmed);
        station = await ReceiveUntilAsync(client, "station");
        Assert.True(station.GetProperty("standby").GetBoolean());

        await service.StopAsync();
    }

    [Fact]
    public async Task Auto_pass_tracking_and_stars_are_reported_and_can_be_changed()
    {
        var console = new FakeConsole { Running = true };
        var port = FreePort();
        await using var service = new RemoteLinkService(() => console);
        service.ApplySettings(new RemoteLinkSettings { Enabled = true, Port = port, Token = "secret-token" });
        await WaitUntilAsync(() => service.IsListening);

        using var client = new ClientWebSocket();
        await client.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/remote-link"), CancellationToken.None);
        await SendAsync(client, """{"type":"auth","version":1,"requestId":"a","token":"secret-token","wantControl":true}""");
        Assert.Equal("hello", TypeOf(await ReceiveAsync(client)));

        var station = await ReceiveUntilAsync(client, "station");
        Assert.False(station.GetProperty("autoPassTracking").GetBoolean());
        Assert.False(station.GetProperty("autoPassHold").GetBoolean());
        Assert.Equal("", station.GetProperty("autoPassHoldNoradId").GetString());

        var satellites = await ReceiveUntilAsync(client, "satellites");
        Assert.False(satellites.GetProperty("satellites")[0].GetProperty("autoStarred").GetBoolean());

        await SendAsync(client, """{"type":"setAutoPassTracking","version":1,"requestId":"t","enabled":true}""");
        var ok = await ReceiveUntilAsync(client, "ok");
        Assert.Equal("t", ok.GetProperty("requestId").GetString());
        Assert.True(console.AutoPassTracking);
        station = await ReceiveUntilAsync(client, "station");
        Assert.True(station.GetProperty("autoPassTracking").GetBoolean());

        await SendAsync(client, """{"type":"setAutoPassStar","version":1,"requestId":"s","noradId":"44909","enabled":true}""");
        ok = await ReceiveUntilAsync(client, "ok");
        Assert.Equal("s", ok.GetProperty("requestId").GetString());
        Assert.Contains("44909", console.Starred);
        satellites = await ReceiveUntilAsync(client, "satellites");
        Assert.True(satellites.GetProperty("satellites")[0].GetProperty("autoStarred").GetBoolean());
        Assert.False(satellites.GetProperty("satellites")[1].GetProperty("autoStarred").GetBoolean());

        console.AutoPassHold = true;
        console.AutoPassHoldNoradId = "44909";
        await SendAsync(client, """{"type":"setAutoPassStar","version":1,"requestId":"u","noradId":"44909","enabled":false}""");
        ok = await ReceiveUntilAsync(client, "ok");
        Assert.Equal("u", ok.GetProperty("requestId").GetString());
        Assert.DoesNotContain("44909", console.Starred);
        station = await ReceiveUntilAsync(client, "station");
        Assert.True(station.GetProperty("autoPassHold").GetBoolean());
        Assert.Equal("44909", station.GetProperty("autoPassHoldNoradId").GetString());

        await SendAsync(client, """{"type":"setAutoPassStar","version":1,"requestId":"m","noradId":"99999","enabled":true}""");
        var missing = await ReceiveUntilAsync(client, "error");
        Assert.Equal("satelliteNotFound", missing.GetProperty("code").GetString());

        await SendAsync(client, """{"type":"setAutoPassTracking","version":1,"requestId":"x"}""");
        var invalid = await ReceiveUntilAsync(client, "error");
        Assert.Equal("invalidArgument", invalid.GetProperty("code").GetString());

        await service.StopAsync();
    }

    [Fact]
    public async Task Authenticated_client_receives_snapshot_and_can_operate()
    {
        var console = new FakeConsole();
        var port = FreePort();
        await using var service = new RemoteLinkService(() => console);
        service.ApplySettings(new RemoteLinkSettings { Enabled = true, Port = port, Token = "secret-token" });
        await WaitUntilAsync(() => service.IsListening);

        using var client = new ClientWebSocket();
        await client.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/remote-link"), CancellationToken.None);
        await SendAsync(client, """{"type":"auth","version":1,"requestId":"a","token":"secret-token","wantControl":true}""");

        var hello = await ReceiveAsync(client);
        Assert.Equal("hello", TypeOf(hello));
        Assert.Equal("control", hello.GetProperty("role").GetString());

        var seen = new HashSet<string>();
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (DateTime.UtcNow < deadline
               && !(seen.Contains("station") && seen.Contains("satellites") && seen.Contains("transponders")
                    && seen.Contains("frequency") && seen.Contains("modem") && seen.Contains("decode") && seen.Contains("waterfall")))
            seen.Add(TypeOf(await ReceiveAsync(client)));
        Assert.Contains("station", seen);
        Assert.Contains("satellites", seen);
        Assert.Contains("transponders", seen);
        Assert.Contains("modem", seen);
        Assert.Contains("decode", seen);
        Assert.Contains("waterfall", seen);
        Assert.Contains("frequency", seen);

        await SendAsync(client, """{"type":"setDopplerStrategy","version":1,"requestId":"d","strategy":"tx"}""");
        var ok = await ReceiveUntilAsync(client, "ok");
        Assert.Equal("d", ok.GetProperty("requestId").GetString());
        Assert.Equal("tx", console.Doppler);
        var frequency = await ReceiveUntilAsync(client, "frequency");
        Assert.Equal("tx", frequency.GetProperty("panel").GetProperty("dopplerStrategy").GetString());
        var panel = frequency.GetProperty("panel");
        Assert.Equal(0.5, panel.GetProperty("passbandMarkerPosition").GetDouble());
        Assert.Equal(0.12, panel.GetProperty("passbandGutterFraction").GetDouble());
        Assert.Equal("FT4", panel.GetProperty("passbandSpots")[0].GetProperty("label").GetString());

        await SendAsync(client, """{"type":"setOffset","version":1,"requestId":"o","leg":"rx","offsetKHz":1.25}""");
        ok = await ReceiveUntilAsync(client, "ok");
        Assert.Equal(1.25, console.OffsetKHz);

        await SendAsync(client, """{"type":"startSession","version":1,"requestId":"s"}""");
        ok = await ReceiveUntilAsync(client, "ok");
        Assert.Equal("s", ok.GetProperty("requestId").GetString());
        Assert.True(console.Running);

        await SendAsync(client, """{"type":"setRxHz","version":1,"requestId":"r","hz":1400}""");
        ok = await ReceiveUntilAsync(client, "ok");
        Assert.Equal("r", ok.GetProperty("requestId").GetString());
        Assert.Equal(1400, console.RxHz);

        await SendAsync(client, """{"type":"setTxHz","version":1,"requestId":"t","hz":1600}""");
        ok = await ReceiveUntilAsync(client, "ok");
        Assert.Equal("t", ok.GetProperty("requestId").GetString());
        Assert.Equal(1600, console.TxHz);

        await SendAsync(client, """{"type":"setHoldTx","version":1,"requestId":"h","enabled":false}""");
        ok = await ReceiveUntilAsync(client, "ok");
        Assert.Equal("h", ok.GetProperty("requestId").GetString());
        Assert.False(console.HoldTx);

        await SendAsync(client, """{"type":"cq","version":1,"requestId":"c","evenSlot":true}""");
        ok = await ReceiveUntilAsync(client, "ok");
        Assert.Equal("c", ok.GetProperty("requestId").GetString());
        Assert.True(console.TxArmed);

        await SendAsync(client, """{"type":"halt","version":1,"requestId":"x"}""");
        ok = await ReceiveUntilAsync(client, "ok");
        Assert.Equal("x", ok.GetProperty("requestId").GetString());
        Assert.False(console.TxArmed);

        await service.StopAsync();
        Assert.False(service.IsListening);
    }

    [Fact]
    public async Task Wrong_token_is_rejected()
    {
        var port = FreePort();
        await using var service = new RemoteLinkService(() => new FakeConsole());
        service.ApplySettings(new RemoteLinkSettings { Enabled = true, Port = port, Token = "secret-token" });
        await WaitUntilAsync(() => service.IsListening);

        using var client = new ClientWebSocket();
        await client.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/remote-link"), CancellationToken.None);
        await SendAsync(client, """{"type":"auth","version":1,"requestId":"a","token":"nope"}""");
        var reply = await ReceiveAsync(client);
        Assert.Equal("error", TypeOf(reply));
        Assert.Equal("unauthorized", reply.GetProperty("code").GetString());
        await service.StopAsync();
    }

    [Fact]
    public async Task Watcher_cannot_operate_but_can_halt()
    {
        var console = new FakeConsole { Running = true };
        var port = FreePort();
        await using var service = new RemoteLinkService(() => console);
        service.ApplySettings(new RemoteLinkSettings { Enabled = true, Port = port, Token = "secret-token" });
        await WaitUntilAsync(() => service.IsListening);

        using var controller = new ClientWebSocket();
        await controller.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/remote-link"), CancellationToken.None);
        await SendAsync(controller, """{"type":"auth","version":1,"requestId":"a","token":"secret-token"}""");
        Assert.Equal("control", (await ReceiveHelloAsync(controller)).GetProperty("role").GetString());

        using var watcher = new ClientWebSocket();
        await watcher.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/remote-link"), CancellationToken.None);
        await SendAsync(watcher, """{"type":"auth","version":1,"requestId":"b","token":"secret-token"}""");
        Assert.Equal("watch", (await ReceiveHelloAsync(watcher)).GetProperty("role").GetString());

        await SendAsync(watcher, """{"type":"cq","version":1,"requestId":"c"}""");
        var refused = await ReceiveUntilAsync(watcher, "error");
        Assert.Equal("notController", refused.GetProperty("code").GetString());

        console.TxArmed = true;
        await SendAsync(watcher, """{"type":"halt","version":1,"requestId":"d"}""");
        var halted = await ReceiveUntilAsync(watcher, "ok");
        Assert.Equal("d", halted.GetProperty("requestId").GetString());
        Assert.False(console.TxArmed);
        await service.StopAsync();
    }

    [Fact]
    public async Task Controller_disconnect_halts_remote_transmit()
    {
        var console = new FakeConsole { Running = true };
        var port = FreePort();
        await using var service = new RemoteLinkService(() => console);
        service.ApplySettings(new RemoteLinkSettings { Enabled = true, Port = port, Token = "secret-token" });
        await WaitUntilAsync(() => service.IsListening);

        using (var client = new ClientWebSocket())
        {
            await client.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/remote-link"), CancellationToken.None);
            await SendAsync(client, """{"type":"auth","version":1,"requestId":"a","token":"secret-token"}""");
            Assert.Equal("hello", TypeOf(await ReceiveAsync(client)));
            await SendAsync(client, """{"type":"enableTx","version":1,"requestId":"e","enabled":true}""");
            var ok = await ReceiveUntilAsync(client, "ok");
            Assert.Equal("e", ok.GetProperty("requestId").GetString());
            Assert.True(console.TxArmed);
            await client.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None);
        }

        await WaitUntilAsync(() => !console.TxArmed);
        Assert.False(console.TxArmed);
        await service.StopAsync();
    }

    [Fact]
    public async Task Controller_can_key_and_unkey_panel_ptt()
    {
        var console = new FakeConsole { ShowPtt = true };
        var port = FreePort();
        await using var service = new RemoteLinkService(() => console);
        service.ApplySettings(new RemoteLinkSettings { Enabled = true, Port = port, Token = "secret-token" });
        await WaitUntilAsync(() => service.IsListening);

        using var client = new ClientWebSocket();
        await client.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/remote-link"), CancellationToken.None);
        await SendAsync(client, """{"type":"auth","version":1,"requestId":"a","token":"secret-token"}""");
        Assert.Equal("hello", TypeOf(await ReceiveAsync(client)));

        var frequency = await ReceiveUntilAsync(client, "frequency");
        Assert.True(frequency.GetProperty("panel").GetProperty("showPtt").GetBoolean());
        Assert.False(frequency.GetProperty("panel").GetProperty("pttKeyed").GetBoolean());

        await SendAsync(client, """{"type":"setPtt","version":1,"requestId":"p","keyed":true}""");
        var keyed = await ReceiveUntilAsync(client, "ok");
        Assert.Equal("p", keyed.GetProperty("requestId").GetString());
        Assert.True(console.PttKeyed);
        frequency = await ReceiveUntilAsync(client, "frequency");
        Assert.True(frequency.GetProperty("panel").GetProperty("pttKeyed").GetBoolean());

        await SendAsync(client, """{"type":"setPtt","version":1,"requestId":"u","keyed":false}""");
        var unkeyed = await ReceiveUntilAsync(client, "ok");
        Assert.Equal("u", unkeyed.GetProperty("requestId").GetString());
        Assert.False(console.PttKeyed);
        await service.StopAsync();
    }

    [Fact]
    public async Task Watcher_cannot_set_ptt_but_halt_unkeys_it()
    {
        var console = new FakeConsole { ShowPtt = true, PttKeyed = true };
        var port = FreePort();
        await using var service = new RemoteLinkService(() => console);
        service.ApplySettings(new RemoteLinkSettings { Enabled = true, Port = port, Token = "secret-token" });
        await WaitUntilAsync(() => service.IsListening);

        using var controller = new ClientWebSocket();
        await controller.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/remote-link"), CancellationToken.None);
        await SendAsync(controller, """{"type":"auth","version":1,"requestId":"a","token":"secret-token"}""");
        Assert.Equal("control", (await ReceiveHelloAsync(controller)).GetProperty("role").GetString());

        using var watcher = new ClientWebSocket();
        await watcher.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/remote-link"), CancellationToken.None);
        await SendAsync(watcher, """{"type":"auth","version":1,"requestId":"b","token":"secret-token"}""");
        Assert.Equal("watch", (await ReceiveHelloAsync(watcher)).GetProperty("role").GetString());

        await SendAsync(watcher, """{"type":"setPtt","version":1,"requestId":"p","keyed":true}""");
        var refused = await ReceiveUntilAsync(watcher, "error");
        Assert.Equal("notController", refused.GetProperty("code").GetString());
        Assert.True(console.PttKeyed);

        await SendAsync(watcher, """{"type":"halt","version":1,"requestId":"h"}""");
        var halted = await ReceiveUntilAsync(watcher, "ok");
        Assert.Equal("h", halted.GetProperty("requestId").GetString());
        Assert.False(console.PttKeyed);
        await service.StopAsync();
    }

    [Fact]
    public async Task Controller_disconnect_unkeys_remote_panel_ptt()
    {
        var console = new FakeConsole { ShowPtt = true };
        var port = FreePort();
        await using var service = new RemoteLinkService(() => console);
        service.ApplySettings(new RemoteLinkSettings { Enabled = true, Port = port, Token = "secret-token" });
        await WaitUntilAsync(() => service.IsListening);

        using (var client = new ClientWebSocket())
        {
            await client.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/remote-link"), CancellationToken.None);
            await SendAsync(client, """{"type":"auth","version":1,"requestId":"a","token":"secret-token"}""");
            Assert.Equal("hello", TypeOf(await ReceiveAsync(client)));
            await SendAsync(client, """{"type":"setPtt","version":1,"requestId":"p","keyed":true}""");
            var ok = await ReceiveUntilAsync(client, "ok");
            Assert.Equal("p", ok.GetProperty("requestId").GetString());
            Assert.True(console.PttKeyed);
            await client.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None);
        }

        await WaitUntilAsync(() => !console.PttKeyed);
        Assert.False(console.PttKeyed);
        await service.StopAsync();
    }

    [Fact]
    public async Task Controller_can_choose_satellite_and_transponder()
    {
        var console = new FakeConsole();
        var port = FreePort();
        await using var service = new RemoteLinkService(() => console);
        service.ApplySettings(new RemoteLinkSettings { Enabled = true, Port = port, Token = "secret-token" });
        await WaitUntilAsync(() => service.IsListening);

        using var client = new ClientWebSocket();
        await client.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/remote-link"), CancellationToken.None);
        await SendAsync(client, """{"type":"auth","version":1,"requestId":"a","token":"secret-token"}""");
        Assert.Equal("hello", TypeOf(await ReceiveAsync(client)));

        var satellites = await ReceiveUntilAsync(client, "satellites");
        Assert.Equal(2, satellites.GetProperty("satellites").GetArrayLength());
        var transponders = await ReceiveUntilAsync(client, "transponders");
        Assert.Equal("FT4", transponders.GetProperty("transponders")[0].GetProperty("protocol").GetString());

        await SendAsync(client, """{"type":"selectSatellite","version":1,"requestId":"s","noradId":"25544"}""");
        var ok = await ReceiveUntilAsync(client, "ok");
        Assert.Equal("s", ok.GetProperty("requestId").GetString());
        Assert.Equal("25544", console.Focused);

        await SendAsync(client, """{"type":"selectTransponder","version":1,"requestId":"t","transponderId":"1:FT8"}""");
        ok = await ReceiveUntilAsync(client, "ok");
        Assert.Equal("t", ok.GetProperty("requestId").GetString());
        Assert.Equal("1:FT8", console.Transponder);

        await SendAsync(client, """{"type":"setCqModifier","version":1,"requestId":"m","modifier":"POTA"}""");
        ok = await ReceiveUntilAsync(client, "ok");
        Assert.Equal("POTA", console.Modifier);

        await SendAsync(client, """{"type":"pounce","version":1,"requestId":"p","target":"G4ABC"}""");
        ok = await ReceiveUntilAsync(client, "ok");
        Assert.Equal("G4ABC", console.PounceTarget);

        await SendAsync(client, """{"type":"setTxLevel","version":1,"requestId":"l","level":0.5}""");
        ok = await ReceiveUntilAsync(client, "ok");
        Assert.Equal(0.5, console.Level);

        await service.StopAsync();
    }

    [Fact]
    public async Task Terminal_snapshot_includes_state_messages_stations_and_macros()
    {
        var console = new FakeConsole();
        var terminal = new FakeTerminalConsole { WaterfallAvailable = true, Connected = true, Running = true };
        var port = FreePort();
        await using var service = new RemoteLinkService(() => console, terminalFactory: () => terminal);
        service.ApplySettings(new RemoteLinkSettings { Enabled = true, Port = port, Token = "secret-token" });
        await WaitUntilAsync(() => service.IsListening);

        using var client = new ClientWebSocket();
        await client.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/remote-link"), CancellationToken.None);
        await SendAsync(client, """{"type":"auth","version":1,"requestId":"a","token":"secret-token","wantControl":true}""");

        var hello = await ReceiveAsync(client);
        Assert.True(hello.GetProperty("capabilities").GetProperty("terminal").GetBoolean());

        JsonElement? terminalState = null;
        var seen = new HashSet<string>();
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (DateTime.UtcNow < deadline
               && !(seen.Contains("terminal") && seen.Contains("terminalMessage")
                    && seen.Contains("terminalStations") && seen.Contains("terminalWaterfall")))
        {
            var message = await ReceiveAsync(client);
            var type = TypeOf(message);
            seen.Add(type);
            if (type == "terminal")
                terminalState = message;
        }

        Assert.Contains("terminal", seen);
        Assert.Contains("terminalMessage", seen);
        Assert.Contains("terminalStations", seen);
        Assert.Contains("terminalWaterfall", seen);
        Assert.NotNull(terminalState);
        var macros = terminalState.Value.GetProperty("terminal").GetProperty("macros");
        Assert.Equal(8, macros.GetArrayLength());
        Assert.Equal("CQ {MYGRID4}", macros[0].GetProperty("text").GetString());
        Assert.True(macros[0].GetProperty("sendsToCq").GetBoolean());
        Assert.Equal("{MYGRID4} 599", macros[1].GetProperty("text").GetString());
        await service.StopAsync();
    }

    [Fact]
    public async Task Controller_can_operate_terminal()
    {
        var console = new FakeConsole();
        var terminal = new FakeTerminalConsole();
        var port = FreePort();
        await using var service = new RemoteLinkService(() => console, terminalFactory: () => terminal);
        service.ApplySettings(new RemoteLinkSettings { Enabled = true, Port = port, Token = "secret-token" });
        await WaitUntilAsync(() => service.IsListening);

        using var client = new ClientWebSocket();
        await client.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/remote-link"), CancellationToken.None);
        await SendAsync(client, """{"type":"auth","version":1,"requestId":"a","token":"secret-token","wantControl":true}""");
        await ReceiveUntilAsync(client, "terminal");

        await SendAsync(client, """{"type":"terminalConnect","version":1,"requestId":"c"}""");
        var ok = await ReceiveUntilAsync(client, "ok");
        Assert.Equal("c", ok.GetProperty("requestId").GetString());
        Assert.True(terminal.Running);

        await SendAsync(client, """{"type":"terminalSend","version":1,"requestId":"s","to":"CQ","text":"CQ IO85"}""");
        ok = await ReceiveUntilAsync(client, "ok");
        Assert.Equal("s", ok.GetProperty("requestId").GetString());
        Assert.Equal("CQ", terminal.LastTo);
        Assert.Equal("CQ IO85", terminal.LastText);

        await SendAsync(client, """{"type":"terminalSendMacro","version":1,"requestId":"m","index":1,"to":"G4ABC"}""");
        ok = await ReceiveUntilAsync(client, "ok");
        Assert.Equal("m", ok.GetProperty("requestId").GetString());
        Assert.Equal(1, terminal.LastMacroIndex);
        Assert.Equal("IO85 599", terminal.LastText);

        await SendAsync(client, """{"type":"terminalLogCall","version":1,"requestId":"l","call":"G4ABC"}""");
        ok = await ReceiveUntilAsync(client, "ok");
        Assert.Equal("G4ABC", ok.GetProperty("loggedCall").GetString());
        await service.StopAsync();
    }

    [Fact]
    public async Task Watcher_cannot_send_terminal_but_can_halt_it()
    {
        var console = new FakeConsole { Running = true };
        var terminal = new FakeTerminalConsole { Running = true, Connected = true, Transmitting = true };
        var port = FreePort();
        await using var service = new RemoteLinkService(() => console, terminalFactory: () => terminal);
        service.ApplySettings(new RemoteLinkSettings { Enabled = true, Port = port, Token = "secret-token" });
        await WaitUntilAsync(() => service.IsListening);

        using var controller = new ClientWebSocket();
        await controller.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/remote-link"), CancellationToken.None);
        await SendAsync(controller, """{"type":"auth","version":1,"requestId":"a","token":"secret-token"}""");
        Assert.Equal("control", (await ReceiveHelloAsync(controller)).GetProperty("role").GetString());

        using var watcher = new ClientWebSocket();
        await watcher.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/remote-link"), CancellationToken.None);
        await SendAsync(watcher, """{"type":"auth","version":1,"requestId":"b","token":"secret-token"}""");
        Assert.Equal("watch", (await ReceiveHelloAsync(watcher)).GetProperty("role").GetString());

        await SendAsync(watcher, """{"type":"terminalSend","version":1,"requestId":"s","to":"CQ","text":"CQ"}""");
        var refused = await ReceiveUntilAsync(watcher, "error");
        Assert.Equal("notController", refused.GetProperty("code").GetString());

        await SendAsync(watcher, """{"type":"halt","version":1,"requestId":"h"}""");
        var halted = await ReceiveUntilAsync(watcher, "ok");
        Assert.Equal("h", halted.GetProperty("requestId").GetString());
        Assert.False(terminal.Transmitting);
        await service.StopAsync();
    }

    [Fact]
    public async Task Terminal_disconnect_is_refused_while_the_desktop_window_is_open()
    {
        var console = new FakeConsole();
        var terminal = new FakeTerminalConsole { Running = true, DesktopWindowOpen = true };
        var port = FreePort();
        await using var service = new RemoteLinkService(() => console, terminalFactory: () => terminal);
        service.ApplySettings(new RemoteLinkSettings { Enabled = true, Port = port, Token = "secret-token" });
        await WaitUntilAsync(() => service.IsListening);

        using var client = new ClientWebSocket();
        await client.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/remote-link"), CancellationToken.None);
        await SendAsync(client, """{"type":"auth","version":1,"requestId":"a","token":"secret-token","wantControl":true}""");
        await ReceiveUntilAsync(client, "terminal");

        await SendAsync(client, """{"type":"terminalDisconnect","version":1,"requestId":"d"}""");
        var refused = await ReceiveUntilAsync(client, "error");
        Assert.Equal("desktopWindowOpen", refused.GetProperty("code").GetString());
        Assert.True(terminal.Running);
        await service.StopAsync();
    }

    [Fact]
    public async Task Cw_snapshot_includes_state_copy_and_macros()
    {
        var console = new FakeConsole();
        var cw = new FakeCwConsole { Running = true, WaterfallAvailable = true };
        var port = FreePort();
        await using var service = new RemoteLinkService(() => console, cwFactory: () => cw);
        service.ApplySettings(new RemoteLinkSettings { Enabled = true, Port = port, Token = "secret-token" });
        await WaitUntilAsync(() => service.IsListening);

        using var client = new ClientWebSocket();
        await client.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/remote-link"), CancellationToken.None);
        await SendAsync(client, """{"type":"auth","version":1,"requestId":"a","token":"secret-token","wantControl":true}""");

        var hello = await ReceiveAsync(client);
        Assert.True(hello.GetProperty("capabilities").GetProperty("cw").GetBoolean());

        JsonElement? cwState = null;
        var seen = new HashSet<string>();
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (DateTime.UtcNow < deadline
               && !(seen.Contains("cw") && seen.Contains("cwCopy") && seen.Contains("cwWaterfall")))
        {
            var message = await ReceiveAsync(client);
            var type = TypeOf(message);
            seen.Add(type);
            if (type == "cw")
                cwState = message;
        }

        Assert.Contains("cw", seen);
        Assert.Contains("cwCopy", seen);
        Assert.Contains("cwWaterfall", seen);
        Assert.NotNull(cwState);
        var macros = cwState.Value.GetProperty("cw").GetProperty("macros");
        Assert.Equal(12, macros.GetArrayLength());
        Assert.Equal("CQ SAT DE {MYCALL} {MYCALL}", macros[0].GetProperty("text").GetString());
        await service.StopAsync();
    }

    [Fact]
    public async Task Controller_can_operate_cw()
    {
        var console = new FakeConsole();
        var cw = new FakeCwConsole();
        var port = FreePort();
        await using var service = new RemoteLinkService(() => console, cwFactory: () => cw);
        service.ApplySettings(new RemoteLinkSettings { Enabled = true, Port = port, Token = "secret-token" });
        await WaitUntilAsync(() => service.IsListening);

        using var client = new ClientWebSocket();
        await client.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/remote-link"), CancellationToken.None);
        await SendAsync(client, """{"type":"auth","version":1,"requestId":"a","token":"secret-token","wantControl":true}""");
        await ReceiveUntilAsync(client, "cw");

        await SendAsync(client, """{"type":"cwStart","version":1,"requestId":"c"}""");
        var ok = await ReceiveUntilAsync(client, "ok");
        Assert.Equal("c", ok.GetProperty("requestId").GetString());
        Assert.True(cw.Running);

        await SendAsync(client, """{"type":"cwSendMacro","version":1,"requestId":"m","index":0}""");
        ok = await ReceiveUntilAsync(client, "ok");
        Assert.Equal(0, cw.LastMacroIndex);

        await SendAsync(client, """{"type":"cwSendText","version":1,"requestId":"t","text":"TU"}""");
        ok = await ReceiveUntilAsync(client, "ok");
        Assert.Equal("TU", cw.LastText);

        await SendAsync(client, """{"type":"cwFill","version":1,"requestId":"f","call":"G4ABC","locator":"IO91"}""");
        ok = await ReceiveUntilAsync(client, "ok");
        Assert.Equal("G4ABC", cw.TheirCall);

        await SendAsync(client, """{"type":"cwLogQso","version":1,"requestId":"l"}""");
        ok = await ReceiveUntilAsync(client, "ok");
        Assert.Equal("G4ABC", ok.GetProperty("loggedCall").GetString());
        await service.StopAsync();
    }

    [Fact]
    public async Task Watcher_cannot_send_cw_but_can_halt_it()
    {
        var console = new FakeConsole();
        var cw = new FakeCwConsole { Running = true, Sending = true };
        var port = FreePort();
        await using var service = new RemoteLinkService(() => console, cwFactory: () => cw);
        service.ApplySettings(new RemoteLinkSettings { Enabled = true, Port = port, Token = "secret-token" });
        await WaitUntilAsync(() => service.IsListening);

        using var controller = new ClientWebSocket();
        await controller.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/remote-link"), CancellationToken.None);
        await SendAsync(controller, """{"type":"auth","version":1,"requestId":"a","token":"secret-token"}""");
        Assert.Equal("control", (await ReceiveHelloAsync(controller)).GetProperty("role").GetString());

        using var watcher = new ClientWebSocket();
        await watcher.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/remote-link"), CancellationToken.None);
        await SendAsync(watcher, """{"type":"auth","version":1,"requestId":"b","token":"secret-token"}""");
        Assert.Equal("watch", (await ReceiveHelloAsync(watcher)).GetProperty("role").GetString());

        await SendAsync(watcher, """{"type":"cwSendText","version":1,"requestId":"s","text":"CQ"}""");
        var refused = await ReceiveUntilAsync(watcher, "error");
        Assert.Equal("notController", refused.GetProperty("code").GetString());

        await SendAsync(watcher, """{"type":"halt","version":1,"requestId":"h"}""");
        var halted = await ReceiveUntilAsync(watcher, "ok");
        Assert.Equal("h", halted.GetProperty("requestId").GetString());
        Assert.False(cw.Sending);
        await service.StopAsync();
    }

    [Fact]
    public async Task Cw_stop_is_refused_while_the_desktop_window_is_open()
    {
        var console = new FakeConsole();
        var cw = new FakeCwConsole { Running = true, DesktopWindowOpen = true };
        var port = FreePort();
        await using var service = new RemoteLinkService(() => console, cwFactory: () => cw);
        service.ApplySettings(new RemoteLinkSettings { Enabled = true, Port = port, Token = "secret-token" });
        await WaitUntilAsync(() => service.IsListening);

        using var client = new ClientWebSocket();
        await client.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/remote-link"), CancellationToken.None);
        await SendAsync(client, """{"type":"auth","version":1,"requestId":"a","token":"secret-token","wantControl":true}""");
        await ReceiveUntilAsync(client, "cw");

        await SendAsync(client, """{"type":"cwStop","version":1,"requestId":"d"}""");
        var refused = await ReceiveUntilAsync(client, "error");
        Assert.Equal("desktopWindowOpen", refused.GetProperty("code").GetString());
        Assert.True(cw.Running);
        await service.StopAsync();
    }

    [Fact]
    public async Task Disabled_service_does_not_listen()
    {
        await using var service = new RemoteLinkService(() => new FakeConsole());
        service.ApplySettings(new RemoteLinkSettings { Enabled = false, Port = FreePort(), Token = "secret-token" });
        await Task.Delay(200);
        Assert.False(service.IsListening);
    }

    [Fact]
    public async Task Hello_keeps_audio_false_when_voice_is_not_offered()
    {
        var port = FreePort();
        await using var service = new RemoteLinkService(() => new FakeConsole());
        service.ApplySettings(new RemoteLinkSettings { Enabled = true, Port = port, Token = "secret-token" });
        await WaitUntilAsync(() => service.IsListening);

        using var client = new ClientWebSocket();
        await client.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/remote-link"), CancellationToken.None);
        await SendAsync(client, """{"type":"auth","version":1,"requestId":"a","token":"secret-token","wantControl":true}""");
        var hello = await ReceiveHelloAsync(client);
        Assert.False(hello.GetProperty("capabilities").GetProperty("audio").GetBoolean());
        Assert.False(hello.GetProperty("capabilities").GetProperty("voiceTx").GetBoolean());
    }

    [Fact]
    public async Task Voice_hello_listen_ptt_and_halt_follow_the_wire_contract()
    {
        var voice = new FakeVoiceConsole();
        var port = FreePort();
        await using var service = new RemoteLinkService(() => new FakeConsole(), voiceFactory: () => voice);
        service.ApplySettings(new RemoteLinkSettings { Enabled = true, Port = port, Token = "secret-token" });
        await WaitUntilAsync(() => service.IsListening);

        using var client = new ClientWebSocket();
        await client.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/remote-link"), CancellationToken.None);
        await SendAsync(client, """{"type":"auth","version":1,"requestId":"a","token":"secret-token","wantControl":true}""");
        var hello = await ReceiveHelloAsync(client);
        Assert.True(hello.GetProperty("capabilities").GetProperty("audio").GetBoolean());
        Assert.True(hello.GetProperty("capabilities").GetProperty("voiceTx").GetBoolean());
        Assert.Equal("opus", hello.GetProperty("audio").GetProperty("codec").GetString());
        Assert.Equal(16000, hello.GetProperty("audio").GetProperty("defaultSampleRateHz").GetInt32());
        Assert.Equal(20, hello.GetProperty("audio").GetProperty("frameMs").GetInt32());
        Assert.Equal(1, hello.GetProperty("audio").GetProperty("headerVersion").GetInt32());

        var snapshot = await ReceiveUntilAsync(client, "voice");
        Assert.True(snapshot.GetProperty("listenAvailable").GetBoolean());
        Assert.True(snapshot.GetProperty("talkAvailable").GetBoolean());
        Assert.Equal("none", snapshot.GetProperty("blockedReason").GetString());
        Assert.Equal("opus", snapshot.GetProperty("codec").GetString());

        await SendAsync(client, """{"type":"startListen","version":1,"requestId":"l1"}""");
        var listenOk = await ReceiveUntilAsync(client, "ok");
        Assert.Equal("startListen", listenOk.GetProperty("command").GetString());
        Assert.True(voice.Listening);

        await SendAsync(client, """{"type":"setVoiceRxGain","version":1,"requestId":"g1","gain":1.25}""");
        var gainOk = await ReceiveUntilAsync(client, "ok");
        Assert.Equal("setVoiceRxGain", gainOk.GetProperty("command").GetString());
        Assert.Equal(1.25, voice.RxGain);
        await ReceiveVoiceLevelAsync(client, rxGain: 1.25, txLevelSetting: null);

        await SendAsync(client, """{"type":"setVoiceTxLevel","version":1,"requestId":"t1","level":0.4}""");
        var levelOk = await ReceiveUntilAsync(client, "ok");
        Assert.Equal("setVoiceTxLevel", levelOk.GetProperty("command").GetString());
        Assert.Equal(0.4, voice.TxLevel);
        await ReceiveVoiceLevelAsync(client, rxGain: 1.25, txLevelSetting: 0.4);

        await SendAsync(client, """{"type":"setVoicePtt","version":1,"requestId":"p1","keyed":true}""");
        var pttOk = await ReceiveUntilAsync(client, "ok");
        Assert.Equal("setVoicePtt", pttOk.GetProperty("command").GetString());
        Assert.True(voice.Keyed);

        var tx = new RemoteVoiceAudioFrame(RemoteVoiceAudioFrame.DirectionTx, 40, 1, 20, new byte[] { 7, 7, 7 }).ToArray();
        await client.SendAsync(tx, WebSocketMessageType.Binary, true, CancellationToken.None);
        await WaitUntilAsync(() => voice.AcceptedTx);

        await SendAsync(client, """{"type":"halt","version":1,"requestId":"h1"}""");
        await ReceiveUntilAsync(client, "ok");
        Assert.False(voice.Keyed);
        Assert.True(voice.Halted);
    }

    [Fact]
    public async Task Controller_disconnect_unkeys_remote_voice()
    {
        var voice = new FakeVoiceConsole();
        var port = FreePort();
        await using var service = new RemoteLinkService(() => new FakeConsole(), voiceFactory: () => voice);
        service.ApplySettings(new RemoteLinkSettings { Enabled = true, Port = port, Token = "secret-token" });
        await WaitUntilAsync(() => service.IsListening);

        using (var client = new ClientWebSocket())
        {
            await client.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/remote-link"), CancellationToken.None);
            await SendAsync(client, """{"type":"auth","version":1,"requestId":"a","token":"secret-token","wantControl":true}""");
            await ReceiveHelloAsync(client);
            await SendAsync(client, """{"type":"setVoicePtt","version":1,"requestId":"p","keyed":true}""");
            await ReceiveUntilAsync(client, "ok");
            Assert.True(voice.Keyed);
            await client.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None);
        }

        await WaitUntilAsync(() => !voice.Keyed);
        Assert.True(voice.Halted);
        await service.StopAsync();
    }

    [Fact]
    public async Task Watcher_can_listen_but_cannot_key_voice_ptt()
    {
        var voice = new FakeVoiceConsole();
        var port = FreePort();
        await using var service = new RemoteLinkService(() => new FakeConsole(), voiceFactory: () => voice);
        service.ApplySettings(new RemoteLinkSettings { Enabled = true, Port = port, Token = "secret-token" });
        await WaitUntilAsync(() => service.IsListening);

        using var controller = new ClientWebSocket();
        await controller.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/remote-link"), CancellationToken.None);
        await SendAsync(controller, """{"type":"auth","version":1,"requestId":"a","token":"secret-token","wantControl":true}""");
        await ReceiveHelloAsync(controller);

        using var watcher = new ClientWebSocket();
        await watcher.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/remote-link"), CancellationToken.None);
        await SendAsync(watcher, """{"type":"auth","version":1,"requestId":"b","token":"secret-token","wantControl":false}""");
        var hello = await ReceiveHelloAsync(watcher);
        Assert.Equal("watch", hello.GetProperty("role").GetString());

        await SendAsync(watcher, """{"type":"startListen","version":1,"requestId":"l1"}""");
        var listenOk = await ReceiveUntilAsync(watcher, "ok");
        Assert.Equal("startListen", listenOk.GetProperty("command").GetString());

        await SendAsync(watcher, """{"type":"setVoicePtt","version":1,"requestId":"p1","keyed":true}""");
        var error = await ReceiveUntilAsync(watcher, "error");
        Assert.Equal("notController", error.GetProperty("code").GetString());
        Assert.False(voice.Keyed);

        await SendAsync(watcher, """{"type":"setVoiceRxGain","version":1,"requestId":"g1","gain":1.1}""");
        var gainError = await ReceiveUntilAsync(watcher, "error");
        Assert.Equal("notController", gainError.GetProperty("code").GetString());
        Assert.Equal(1.0, voice.RxGain);
    }

    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (DateTime.UtcNow < deadline)
        {
            if (condition())
                return;
            await Task.Delay(20);
        }

        Assert.True(condition());
    }

    private static async Task SendAsync(ClientWebSocket client, string json)
    {
        var bytes = Encoding.UTF8.GetBytes(json);
        await client.SendAsync(bytes, WebSocketMessageType.Text, true, CancellationToken.None);
    }

    private static async Task<JsonElement> ReceiveHelloAsync(ClientWebSocket client)
    {
        var hello = await ReceiveAsync(client);
        Assert.Equal("hello", TypeOf(hello));
        return hello;
    }

    private static async Task<JsonElement> ReceiveAsync(ClientWebSocket client)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using var message = new MemoryStream();
        var buffer = new byte[16 * 1024];
        while (true)
        {
            var result = await client.ReceiveAsync(buffer, timeout.Token);
            if (result.MessageType == WebSocketMessageType.Close)
                throw new InvalidOperationException("Remote Link closed the socket.");
            if (result.MessageType != WebSocketMessageType.Text)
            {
                while (!result.EndOfMessage)
                    result = await client.ReceiveAsync(buffer, timeout.Token);
                message.SetLength(0);
                continue;
            }

            message.Write(buffer, 0, result.Count);
            if (result.EndOfMessage)
                break;
        }

        using var doc = JsonDocument.Parse(Encoding.UTF8.GetString(message.GetBuffer(), 0, (int)message.Length));
        return doc.RootElement.Clone();
    }

    private static async Task ReceiveVoiceLevelAsync(ClientWebSocket client, double rxGain, double? txLevelSetting)
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (DateTime.UtcNow < deadline)
        {
            var voice = await ReceiveUntilAsync(client, "voice");
            if (voice.GetProperty("rxGain").GetDouble() == rxGain
                && (txLevelSetting is null || voice.GetProperty("txLevelSetting").GetDouble() == txLevelSetting))
                return;
        }

        throw new TimeoutException("voice");
    }

    private static async Task<JsonElement> ReceiveUntilAsync(ClientWebSocket client, string type)
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (DateTime.UtcNow < deadline)
        {
            var message = await ReceiveAsync(client);
            if (TypeOf(message) == type)
                return message;
        }

        throw new TimeoutException(type);
    }

    private static string TypeOf(JsonElement message) => message.GetProperty("type").GetString() ?? "";

    private sealed class FakeConsole : IRemoteFt4Console
    {
        public bool Running;
        public double RxHz = 1500;
        public double TxHz = 1500;
        public bool HoldTx = true;
        public bool TxArmed;
        public bool Even;

        public RemoteLinkStationState ReadStation() => new()
        {
            SatelliteName = "RS-44",
            ModemEligible = true,
            Standby = Standby,
            AutoPassTracking = AutoPassTracking,
            AutoPassHold = AutoPassHold,
            AutoPassHoldNoradId = AutoPassHoldNoradId,
            RigEnabled = true,
            RigConnected = true,
            RotatorEnabled = true,
            RotatorConnected = false,
            AudioAvailable = true
        };

        public RemoteLinkModemState ReadModem() => new()
        {
            Running = Running,
            RxHz = RxHz,
            TxHz = TxHz,
            HoldTx = HoldTx,
            TxArmed = TxArmed,
            SlotStartUtc = DateTime.UtcNow,
            Protocol = "FT4",
            SlotSeconds = 7.5,
            PttMethod = "manual",
            ManualPtt = "key",
            LastLoggedCall = LastLoggedCall
        };

        public IReadOnlyList<RemoteLinkDecode> ReadDecodes() =>
            Highlight is null
                ? []
                : [new RemoteLinkDecode { Id = "d1", Text = "CQ G4ABC IO91", Highlight = Highlight }];

        public string? Highlight;

        public bool TryReadSpectrum(Span<float> binsDb)
        {
            binsDb.Fill(-90);
            return Running;
        }

        public RemoteLinkResult StartSession()
        {
            Running = true;
            return RemoteLinkResult.Ok();
        }

        public RemoteLinkResult StopSession()
        {
            Running = false;
            return RemoteLinkResult.Ok();
        }

        public RemoteLinkResult SetRxHz(double hz)
        {
            RxHz = hz;
            return RemoteLinkResult.Ok();
        }

        public RemoteLinkResult SetTxHz(double hz)
        {
            TxHz = hz;
            return RemoteLinkResult.Ok();
        }

        public RemoteLinkResult SetHoldTx(bool enabled)
        {
            HoldTx = enabled;
            return RemoteLinkResult.Ok();
        }

        public RemoteLinkResult Answer(string decodeId)
        {
            TxArmed = true;
            return RemoteLinkResult.Ok();
        }

        public RemoteLinkResult Cq(bool? evenSlot)
        {
            TxArmed = true;
            if (evenSlot is bool even)
                Even = even;
            return RemoteLinkResult.Ok();
        }

        public RemoteLinkResult EnableTx(bool enabled)
        {
            TxArmed = enabled;
            return RemoteLinkResult.Ok();
        }

        public RemoteLinkResult Halt()
        {
            TxArmed = false;
            return RemoteLinkResult.Ok();
        }

        public RemoteLinkResult SetEvenSlot(bool evenSlot)
        {
            Even = evenSlot;
            return RemoteLinkResult.Ok();
        }

        public RemoteLinkResult SetAutoReply(bool enabled) => RemoteLinkResult.Ok();

        public RemoteLinkResult ClearDecodes() => RemoteLinkResult.Ok();

        public void ReleaseRemoteSession(bool haltRemoteTransmit)
        {
            if (haltRemoteTransmit)
                TxArmed = false;
        }

        public void HoldRemoteSession()
        {
        }

        public string Focused = "44909";
        public string Transponder = "0:FT4";
        public string Modifier = "";
        public bool SkipRrr;
        public string PounceTarget = "";
        public double Level = 0.35;
        public bool CallAlert = true;
        public List<string> Blocked = [];
        public string TxMessage = "";
        public bool Tuning;

        public RemoteLinkPass? NextPass;

        public IReadOnlyList<RemoteLinkSatellite> ReadSatellites() =>
        [
            new RemoteLinkSatellite { NoradId = "44909", Name = "RS-44", Focused = Focused == "44909", AutoStarred = Starred.Contains("44909"), NextPass = NextPass },
            new RemoteLinkSatellite { NoradId = "25544", Name = "ISS", Focused = Focused == "25544", AutoStarred = Starred.Contains("25544") }
        ];

        public RemoteLinkResult SelectSatellite(string noradId)
        {
            if (noradId is not "44909" and not "25544")
                return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.SatelliteNotFound, "missing");
            Focused = noradId;
            return RemoteLinkResult.Ok();
        }

        public IReadOnlyList<RemoteLinkTransponder> ReadTransponders() =>
        [
            new RemoteLinkTransponder { Id = "0:FT4", Type = "FT4", Protocol = "FT4", ModemEligible = true, Selected = Transponder == "0:FT4" },
            new RemoteLinkTransponder { Id = "1:FT8", Type = "FT8", Protocol = "FT8", ModemEligible = true, Selected = Transponder == "1:FT8" }
        ];

        public RemoteLinkResult SelectTransponder(string transponderId)
        {
            if (transponderId is not "0:FT4" and not "1:FT8")
                return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.TransponderNotFound, "missing");
            Transponder = transponderId;
            return RemoteLinkResult.Ok();
        }

        public RemoteLinkResult SetCqModifier(string modifier)
        {
            Modifier = modifier;
            return RemoteLinkResult.Ok();
        }

        public RemoteLinkResult SendReport()
        {
            TxArmed = true;
            return RemoteLinkResult.Ok();
        }

        public RemoteLinkResult Send73()
        {
            TxArmed = true;
            return RemoteLinkResult.Ok();
        }

        public RemoteLinkResult Pounce(string target)
        {
            PounceTarget = target;
            return RemoteLinkResult.Ok();
        }

        public RemoteLinkResult CancelPounce()
        {
            PounceTarget = "";
            return RemoteLinkResult.Ok();
        }

        public RemoteLinkResult Tune(bool enabled)
        {
            Tuning = enabled;
            return RemoteLinkResult.Ok();
        }

        public RemoteLinkResult SetTxMessage(string text)
        {
            TxMessage = text;
            return RemoteLinkResult.Ok();
        }

        public RemoteLinkResult SetSkipRrr(bool enabled)
        {
            SkipRrr = enabled;
            return RemoteLinkResult.Ok();
        }

        public bool LogSucceeds = true;
        public string LastLoggedCall = "";

        public RemoteLinkResult LogQso()
        {
            if (!LogSucceeds)
                return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.LogFailed, "The contact was not logged.");
            LastLoggedCall = "G4ABC";
            return new RemoteLinkResult(true, LoggedCall: LastLoggedCall);
        }

        public bool Standby;
        public bool AutoPassTracking;
        public bool AutoPassHold;
        public string AutoPassHoldNoradId = "";
        public HashSet<string> Starred = new(StringComparer.Ordinal);
        public bool PassScheduled;

        public RemoteLinkResult SetPassScheduled(string noradId, DateTime? aosUtc, bool scheduled)
        {
            if (noradId is not "44909")
                return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.SatelliteNotFound, "missing");
            PassScheduled = scheduled;
            if (NextPass is not null)
                NextPass.Scheduled = scheduled;
            return RemoteLinkResult.Ok();
        }

        public RemoteLinkResult SetStandby(bool enabled)
        {
            Standby = enabled;
            if (enabled)
                TxArmed = false;
            return RemoteLinkResult.Ok();
        }

        public RemoteLinkResult SetAutoPassTracking(bool enabled)
        {
            AutoPassTracking = enabled;
            if (!enabled)
            {
                AutoPassHold = false;
                AutoPassHoldNoradId = "";
            }
            return RemoteLinkResult.Ok();
        }

        public RemoteLinkResult SetAutoPassStar(string noradId, bool starred)
        {
            if (noradId is not "44909" and not "25544")
                return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.SatelliteNotFound, "missing");
            if (starred)
                Starred.Add(noradId);
            else
                Starred.Remove(noradId);
            return RemoteLinkResult.Ok();
        }

        public RemoteLinkResult DecodeAgain() => RemoteLinkResult.Ok();

        public RemoteLinkResult SetBlockedCallsigns(IReadOnlyList<string> callsigns)
        {
            Blocked = callsigns.ToList();
            return RemoteLinkResult.Ok();
        }

        public RemoteLinkResult SetTxLevel(double level)
        {
            Level = level;
            return RemoteLinkResult.Ok();
        }

        public RemoteLinkResult SetCallAlert(bool enabled)
        {
            CallAlert = enabled;
            return RemoteLinkResult.Ok();
        }

        public IReadOnlyList<string> TakeCallAlerts() => [];

        public string Doppler = "full";
        public double OffsetKHz;
        public bool ShowPtt;
        public bool PttKeyed;
        public bool PttBlocked = false;

        public RemoteLinkFrequencyPanel ReadFrequency() => new()
        {
            SatelliteName = "RS-44",
            DopplerStrategy = Doppler,
            ReceiveOffsetKHz = OffsetKHz,
            ShowPtt = ShowPtt,
            PttKeyed = PttKeyed,
            PttBlocked = PttBlocked,
            ShowPassband = true,
            PassbandZone = "inBand",
            PassbandDownlinkKHz = 145960,
            PassbandDownlinkMinKHz = 145950,
            PassbandDownlinkMaxKHz = 145970,
            PassbandMarkerPosition = 0.5,
            PassbandGutterFraction = 0.12,
            PassbandSpots =
            [
                new RemoteLinkPassbandSpot
                {
                    Label = "FT4",
                    DownlinkKHz = 145960,
                    NormalizedPosition = 0.5,
                    SpanNormalized = 0.04,
                    IsBeacon = false
                }
            ]
        };

        public RemoteLinkResult SetOperatingStyle(string style) => RemoteLinkResult.Ok();

        public RemoteLinkResult SetDopplerStrategy(string strategy)
        {
            Doppler = strategy;
            return RemoteLinkResult.Ok();
        }

        public RemoteLinkResult SetOffsetLeg(string leg) => RemoteLinkResult.Ok();

        public RemoteLinkResult SetOffset(string? leg, double offsetKHz)
        {
            OffsetKHz = offsetKHz;
            return RemoteLinkResult.Ok();
        }

        public RemoteLinkResult NudgeOffset(int deltaHz) => RemoteLinkResult.Ok();
        public RemoteLinkResult StoreOffset() => RemoteLinkResult.Ok();
        public RemoteLinkResult SelectCtcss(double toneHz) => RemoteLinkResult.Ok();
        public RemoteLinkResult SetPassbandVisible(bool visible) => RemoteLinkResult.Ok();
        public RemoteLinkResult NudgePassband(int deltaHz) => RemoteLinkResult.Ok();
        public RemoteLinkResult TunePassband(double downlinkKHz) => RemoteLinkResult.Ok();
        public RemoteLinkResult SetDualRadioSwap(bool swapped) => RemoteLinkResult.Ok();
        public RemoteLinkResult SetLeadTuningVisible(bool visible) => RemoteLinkResult.Ok();
        public RemoteLinkResult SetLeadTuning(int? gainPercent, int? leadMs) => RemoteLinkResult.Ok();
        public RemoteLinkResult ReportSatelliteStatus(string status) => RemoteLinkResult.Ok();
        public RemoteLinkResult SetMoonMode(bool enabled) => RemoteLinkResult.Ok();
        public RemoteLinkResult SetMoonBand(string bandId) => RemoteLinkResult.Ok();
        public RemoteLinkResult SetMoonRadioMode(string radioMode) => RemoteLinkResult.Ok();
        public RemoteLinkResult SetMoonTab(string tab) => RemoteLinkResult.Ok();
        public RemoteLinkResult SetMoonSetup(string? frequencyText, string? locator, string? beamwidth, bool? circular) => RemoteLinkResult.Ok();
        public RemoteLinkResult SetMoonLargeDigits(bool enabled) => RemoteLinkResult.Ok();

        public RemoteLinkResult SetPtt(bool keyed)
        {
            if (!ShowPtt)
                return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.Unavailable, "Frequency panel PTT is not available.");
            if (keyed && PttBlocked)
                return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.Blocked, "PTT is unavailable while FT4/FT8, Terminal, or CW is transmitting.");
            PttKeyed = keyed;
            return RemoteLinkResult.Ok();
        }

        public void ReleasePanelPtt() => PttKeyed = false;
    }

    private sealed class FakeTerminalConsole : IRemoteTerminalConsole
    {
        public bool Running;
        public bool Connected;
        public bool DesktopWindowOpen;
        public bool Transmitting;
        public bool WaterfallAvailable;
        public string LastTo = "";
        public string LastText = "";
        public int LastMacroIndex = -1;
        public bool Held;

        public void HoldRemoteSession() => Held = true;

        public void ReleaseRemoteSession(bool haltRemoteTransmit)
        {
            Held = false;
            if (haltRemoteTransmit)
                Halt();
            if (!DesktopWindowOpen)
                Running = false;
        }

        public void RefreshProfile()
        {
        }

        public RemoteLinkTerminalState ReadState()
        {
            var macros = TerminalSettings.DefaultMacros();
            return new RemoteLinkTerminalState
            {
                Running = Running,
                Connected = Connected,
                Transmitting = Transmitting,
                DesktopWindowOpen = DesktopWindowOpen,
                WaterfallAvailable = WaterfallAvailable,
                Callsign = "MM9SQL",
                Grid = "IO85",
                Format = "aprs",
                Macros = macros.Select((m, i) => new RemoteLinkTerminalMacro
                {
                    Index = i,
                    Label = m.Label,
                    Text = m.Text,
                    SendsToCq = m.SendsToCq
                }).ToList()
            };
        }

        public IReadOnlyList<RemoteLinkTerminalMessage> ReadMessages() =>
        [
            new RemoteLinkTerminalMessage { Id = 1, Utc = "2026-12-24T13:20:00.000Z", Kind = "Cq", From = "G4ABC", To = "CQ", Text = "CQ IO91" }
        ];

        public IReadOnlyList<RemoteLinkTerminalStation> ReadStations() =>
        [
            new RemoteLinkTerminalStation { Call = "G4ABC", Grid = "IO91", State = "Cq", InQso = false }
        ];

        public bool TryReadSpectrum(Span<float> binsDb)
        {
            if (!WaterfallAvailable)
                return false;
            binsDb.Fill(-80);
            return true;
        }

        public RemoteLinkResult Connect()
        {
            Running = true;
            Connected = true;
            return RemoteLinkResult.Ok();
        }

        public Task<RemoteLinkResult> DisconnectAsync()
        {
            if (DesktopWindowOpen)
            {
                return Task.FromResult(RemoteLinkResult.Fail(
                    RemoteLinkProtocol.Errors.DesktopWindowOpen,
                    "The desktop Terminal window is open."));
            }

            Running = false;
            Connected = false;
            return Task.FromResult(RemoteLinkResult.Ok());
        }

        public Task<RemoteLinkResult> SendAsync(string? to, string text, CancellationToken cancellationToken = default)
        {
            LastTo = to ?? "";
            LastText = text;
            Transmitting = true;
            return Task.FromResult(RemoteLinkResult.Ok());
        }

        public Task<RemoteLinkResult> SendMacroAsync(int index, string? to, CancellationToken cancellationToken = default)
        {
            LastMacroIndex = index;
            var macros = TerminalSettings.DefaultMacros();
            var macro = macros[index];
            var destination = macro.SendsToCq ? TerminalMessageCodec.CqTo : to;
            var theirCall = string.IsNullOrWhiteSpace(destination) || destination is "CQ" or "ALL" ? null : destination;
            LastTo = destination ?? "";
            LastText = TerminalMessageCodec.ExpandMacro(macro.Text, "MM9SQL", "IO85", theirCall);
            return Task.FromResult(RemoteLinkResult.Ok());
        }

        public Task<RemoteLinkResult> SendPositionAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(RemoteLinkResult.Ok());

        public Task<RemoteLinkResult> LogCallAsync(string call) =>
            Task.FromResult(new RemoteLinkResult(true, LoggedCall: call));

        public RemoteLinkResult SetFormat(string format) => RemoteLinkResult.Ok();

        public RemoteLinkResult SetTxDelay(int seconds) => RemoteLinkResult.Ok();

        public RemoteLinkResult Halt()
        {
            Transmitting = false;
            return RemoteLinkResult.Ok();
        }
    }

    private sealed class FakeCwConsole : IRemoteCwConsole
    {
        public bool Running;
        public bool DesktopWindowOpen;
        public bool Sending;
        public bool WaterfallAvailable;
        public int LastMacroIndex = -1;
        public string LastText = "";
        public string TheirCall = "";
        public bool Held;

        public void HoldRemoteSession() => Held = true;

        public void ReleaseRemoteSession(bool haltRemoteTransmit)
        {
            Held = false;
            if (haltRemoteTransmit)
                Halt();
            if (!DesktopWindowOpen)
                Running = false;
        }

        public RemoteLinkCwState ReadState() => new()
        {
            Running = Running,
            DesktopWindowOpen = DesktopWindowOpen,
            Sending = Sending,
            WaterfallAvailable = WaterfallAvailable,
            Wpm = 20,
            KeyerVisible = true,
            Macros = Enumerable.Range(0, 12).Select(i => new RemoteLinkCwMacro
            {
                Index = i,
                Label = i == 0 ? "CQ" : "",
                Text = i == 0 ? "CQ SAT DE {MYCALL} {MYCALL}" : ""
            }).ToList()
        };

        public IReadOnlyList<RemoteLinkCwCopyLine> ReadCopy() =>
        [
            new RemoteLinkCwCopyLine
            {
                Stamp = "13:20:00",
                Words = [new RemoteLinkCwCopyWord { Text = "CQ", Highlight = "none" }]
            }
        ];

        public bool TryReadSpectrum(Span<float> binsDb)
        {
            if (!WaterfallAvailable)
                return false;
            binsDb.Fill(-80);
            return true;
        }

        public RemoteLinkResult Start()
        {
            Running = true;
            WaterfallAvailable = true;
            return RemoteLinkResult.Ok();
        }

        public RemoteLinkResult Stop()
        {
            if (DesktopWindowOpen)
            {
                return RemoteLinkResult.Fail(
                    RemoteLinkProtocol.Errors.DesktopWindowOpen,
                    "The desktop CW window is open.");
            }

            Running = false;
            return RemoteLinkResult.Ok();
        }

        public RemoteLinkResult Clear() => RemoteLinkResult.Ok();

        public RemoteLinkResult Tune(double hz) => RemoteLinkResult.Ok();

        public RemoteLinkResult ResetTune() => RemoteLinkResult.Ok();

        public RemoteLinkResult SendMacro(int index)
        {
            LastMacroIndex = index;
            Sending = true;
            return RemoteLinkResult.Ok();
        }

        public RemoteLinkResult SendText(string text)
        {
            LastText = text;
            Sending = true;
            return RemoteLinkResult.Ok();
        }

        public RemoteLinkResult StopSend()
        {
            Sending = false;
            return RemoteLinkResult.Ok();
        }

        public RemoteLinkResult Align() => RemoteLinkResult.Ok();

        public RemoteLinkResult UndoAlign() => RemoteLinkResult.Ok();

        public RemoteLinkResult SetWpm(int wpm) => RemoteLinkResult.Ok();

        public RemoteLinkResult Fill(string? call, string? grid)
        {
            TheirCall = call ?? "";
            return RemoteLinkResult.Ok();
        }

        public Task<RemoteLinkResult> LogAsync() =>
            Task.FromResult(new RemoteLinkResult(true, LoggedCall: TheirCall));

        public RemoteLinkResult Halt()
        {
            Sending = false;
            return RemoteLinkResult.Ok();
        }
    }

    private sealed class FakeVoiceConsole : IRemoteVoiceConsole
    {
        public bool Listening { get; private set; }
        public bool Keyed { get; private set; }
        public bool Halted { get; private set; }
        public bool AcceptedTx { get; private set; }
        public double RxGain { get; private set; } = 1.0;
        public double TxLevel { get; private set; } = 0.5;
        public bool IsKeyed => Keyed;

        public event Action<byte[]>? RxFrameReady;
        public event Action? StateChanged;

        public RemoteVoiceState ReadState(bool youAreController, bool listening) => new()
        {
            Available = true,
            ListenAvailable = true,
            TalkAvailable = true,
            Listening = listening || Listening,
            Keyed = Keyed,
            Blocked = !youAreController,
            YouAreController = youAreController,
            BlockedReason = youAreController ? "none" : "notController",
            PttMethod = "cat",
            ManualPtt = "none",
            FullDuplex = true,
            OperatingStyle = "voice",
            Codec = "opus",
            SampleRateHz = 16000,
            FrameMs = 20,
            RxGain = RxGain,
            TxLevelSetting = TxLevel,
            InputReady = true,
            OutputReady = true,
            ControllerKeyed = Keyed
        };

        public RemoteLinkResult SetVoiceRxGain(double gain)
        {
            if (!double.IsFinite(gain) || gain < 0.05 || gain > 2.0)
                return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.InvalidArgument, "Receive gain must be from 0.05 to 2.");
            RxGain = gain;
            StateChanged?.Invoke();
            return RemoteLinkResult.Ok();
        }

        public RemoteLinkResult SetVoiceTxLevel(double level)
        {
            if (!double.IsFinite(level) || level < 0.05 || level > 1.0)
                return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.InvalidArgument, "Transmit level must be from 0.05 to 1.");
            TxLevel = level;
            StateChanged?.Invoke();
            return RemoteLinkResult.Ok();
        }

        public RemoteLinkResult StartListen()
        {
            Listening = true;
            StateChanged?.Invoke();
            RxFrameReady?.Invoke([]);
            return RemoteLinkResult.Ok();
        }

        public RemoteLinkResult StopListen()
        {
            Listening = false;
            return RemoteLinkResult.Ok();
        }

        public RemoteLinkResult SetVoicePtt(bool keyed)
        {
            Keyed = keyed;
            StateChanged?.Invoke();
            return RemoteLinkResult.Ok();
        }

        public void Halt()
        {
            Keyed = false;
            Halted = true;
            StateChanged?.Invoke();
        }

        public bool TryAcceptTxFrame(RemoteVoiceAudioFrame frame)
        {
            AcceptedTx = frame.IsTx;
            return true;
        }
    }
}
