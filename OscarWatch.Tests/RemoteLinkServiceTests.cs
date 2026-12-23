using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using OscarWatch.Core.Ft4;
using OscarWatch.Core.Models;
using OscarWatch.Core.RemoteLink;
using OscarWatch.RemoteLink;

namespace OscarWatch.Tests;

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
        for (var i = 0; i < 6; i++)
            seen.Add(TypeOf(await ReceiveAsync(client)));
        Assert.Contains("station", seen);
        Assert.Contains("satellites", seen);
        Assert.Contains("transponders", seen);
        Assert.Contains("modem", seen);
        Assert.Contains("decode", seen);
        Assert.Contains("waterfall", seen);

        await SendAsync(client, """{"type":"startSession","version":1,"requestId":"s"}""");
        var ok = await ReceiveUntilAsync(client, "ok");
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
        Assert.Equal("control", (await ReceiveAsync(controller)).GetProperty("role").GetString());

        using var watcher = new ClientWebSocket();
        await watcher.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/remote-link"), CancellationToken.None);
        await SendAsync(watcher, """{"type":"auth","version":1,"requestId":"b","token":"secret-token"}""");
        Assert.Equal("watch", (await ReceiveAsync(watcher)).GetProperty("role").GetString());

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
    public async Task Disabled_service_does_not_listen()
    {
        await using var service = new RemoteLinkService(() => new FakeConsole());
        service.ApplySettings(new RemoteLinkSettings { Enabled = false, Port = FreePort(), Token = "secret-token" });
        await Task.Delay(200);
        Assert.False(service.IsListening);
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
        var deadline = DateTime.UtcNow.AddSeconds(5);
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

    private static async Task<JsonElement> ReceiveAsync(ClientWebSocket client)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var buffer = new byte[64 * 1024];
        var result = await client.ReceiveAsync(buffer, timeout.Token);
        using var doc = JsonDocument.Parse(Encoding.UTF8.GetString(buffer, 0, result.Count));
        return doc.RootElement.Clone();
    }

    private static async Task<JsonElement> ReceiveUntilAsync(ClientWebSocket client, string type)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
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

        public RemoteLinkStationState ReadStation() => new() { SatelliteName = "RS-44", ModemEligible = true };

        public RemoteLinkModemState ReadModem() => new()
        {
            Running = Running,
            RxHz = RxHz,
            TxHz = TxHz,
            HoldTx = HoldTx,
            TxArmed = TxArmed,
            SlotStartUtc = DateTime.UtcNow,
            Protocol = "FT4",
            SlotSeconds = 7.5
        };

        public IReadOnlyList<RemoteLinkDecode> ReadDecodes() => [];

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

        public IReadOnlyList<RemoteLinkSatellite> ReadSatellites() =>
        [
            new RemoteLinkSatellite { NoradId = "44909", Name = "RS-44", Focused = Focused == "44909" },
            new RemoteLinkSatellite { NoradId = "25544", Name = "ISS", Focused = Focused == "25544" }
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

        public RemoteLinkResult LogQso() => RemoteLinkResult.Ok();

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
    }
}
