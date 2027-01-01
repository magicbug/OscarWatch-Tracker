using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using OscarWatch.Core.Ft4;
using OscarWatch.Core.Models;
using OscarWatch.Core.RemoteLink;
using OscarWatch.Core.Services;
using Serilog;

namespace OscarWatch.RemoteLink;

/// <summary>
/// Authenticated Remote Link host. Socket work stays here so tracking, CAT and the FT4 modem
/// are not blocked by a slow or failed phone.
/// </summary>
public sealed class RemoteLinkService : IRemoteLinkService, IAsyncDisposable
{
    private static readonly ILogger Log = Serilog.Log.ForContext<RemoteLinkService>();
    private static readonly TimeSpan HandshakeTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan AuthTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan IdleTimeout = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan SocketCloseTimeout = TimeSpan.FromSeconds(2);
    private const int MaxClients = 4;

    private readonly Func<IRemoteFt4Console> _consoleFactory;
    private readonly Func<IRemoteTerminalConsole>? _terminalFactory;
    private readonly Func<IRemoteCwConsole>? _cwFactory;
    private readonly Func<IRemoteVoiceConsole>? _voiceFactory;
    private readonly ISettingsService? _settingsService;
    private readonly object _gate = new();
    private readonly SemaphoreSlim _lifecycle = new(1, 1);
    private readonly ConcurrentDictionary<string, ClientSession> _clients = new();
    private readonly object _waterfallGate = new();
    private readonly Queue<RemoteLinkWaterfallRow> _waterfall = new();
    private readonly object _terminalWaterfallGate = new();
    private readonly Queue<RemoteLinkWaterfallRow> _terminalWaterfall = new();
    private readonly object _cwWaterfallGate = new();
    private readonly Queue<RemoteLinkWaterfallRow> _cwWaterfall = new();

    private RemoteLinkSettings _settings = new();
    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _acceptLoop;
    private Task? _pump;
    private IRemoteFt4Console? _console;
    private IRemoteTerminalConsole? _terminal;
    private IRemoteCwConsole? _cw;
    private IRemoteVoiceConsole? _voice;
    private Task? _voicePump;
    private bool _voiceRxSubscribed;
    private string? _lastError;
    private string? _controllerId;
    private bool _remoteArmed;
    private bool _remotePounce;
    private bool _remoteHeld;
    private bool _remoteTerminalArmed;
    private bool _remoteCwArmed;
    private bool _remotePttArmed;
    private int _applyGeneration;
    private long _waterfallSeq;
    private long _terminalWaterfallSeq;
    private long _lastTerminalMessageId;
    private double _noiseFloorDb = double.NaN;
    private double _terminalNoiseFloorDb = double.NaN;
    private double _cwNoiseFloorDb = double.NaN;
    private long _cwWaterfallSeq;
    private string? _lastCwSignature;
    private string? _lastCwCopySignature;
    private string? _lastStationSignature;
    private string? _lastDecodeSignature;
    private DateTime _lastStationUtc = DateTime.MinValue;

    public RemoteLinkService(
        Func<IRemoteFt4Console> consoleFactory,
        ISettingsService? settingsService = null,
        Func<IRemoteTerminalConsole>? terminalFactory = null,
        Func<IRemoteCwConsole>? cwFactory = null,
        Func<IRemoteVoiceConsole>? voiceFactory = null)
    {
        _consoleFactory = consoleFactory;
        _settingsService = settingsService;
        _terminalFactory = terminalFactory;
        _cwFactory = cwFactory;
        _voiceFactory = voiceFactory;
    }

    public event Action? StateChanged;

    public bool IsListening
    {
        get { lock (_gate) return _listener is not null; }
    }

    public int ClientCount => _clients.Values.Count(c => c.Authenticated);

    public string? LastError
    {
        get { lock (_gate) return _lastError; }
    }

    public void ApplySettings(RemoteLinkSettings settings)
    {
        var copy = (settings ?? new RemoteLinkSettings()).Clone();
        copy.Port = RemoteLinkSettings.NormalizePort(copy.Port);
        copy.Token = RemoteLinkSettings.NormalizeToken(copy.Token);
        if (copy.Enabled && copy.Token.Length == 0)
        {
            copy.Token = RemoteLinkSettings.CreateToken();
            try
            {
                if (_settingsService is not null)
                {
                    _settingsService.Current.RemoteLink ??= new RemoteLinkSettings();
                    _settingsService.Current.RemoteLink.Token = copy.Token;
                    _settingsService.RequestSave();
                }
            }
            catch (Exception ex)
            {
                Log.Debug(ex, "Remote Link token could not be saved");
            }
        }

        lock (_gate)
        {
            var same = _settings.Enabled == copy.Enabled
                && _settings.Port == copy.Port
                && _settings.AllowLanClients == copy.AllowLanClients
                && string.Equals(_settings.Token, copy.Token, StringComparison.Ordinal)
                && (_listener is not null || !copy.Enabled);
            _settings = copy;
            if (same && _appliedOnce)
                return;
            _appliedOnce = true;
        }

        Interlocked.Increment(ref _applyGeneration);
        _ = Task.Run(ApplySettingsAsync);
    }

    private bool _appliedOnce;
    private IRemoteStationSelector? _stationSelector;
    private string? _lastSatellitesSignature;
    private string? _lastTranspondersSignature;
    private string? _lastFrequencySignature;

    public IRemoteStationSelector? StationSelector
    {
        get { lock (_gate) return _stationSelector; }
    }

    public void AttachStationSelector(IRemoteStationSelector selector)
    {
        lock (_gate)
            _stationSelector = selector;
    }

    public async Task<bool> TestBindAsync(RemoteLinkSettings settings, CancellationToken cancellationToken = default)
    {
        await _lifecycle.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            RemoteLinkSettings resume;
            lock (_gate)
                resume = _settings;
            var wasListening = IsListening;
            if (wasListening)
                await StopHostAsync(haltRemote: false).ConfigureAwait(false);

            try
            {
                var probe = new TcpListener(
                    settings.AllowLanClients ? IPAddress.Any : IPAddress.Loopback,
                    RemoteLinkSettings.NormalizePort(settings.Port));
                probe.Start();
                probe.Stop();
                lock (_gate)
                    _lastError = null;
                return true;
            }
            catch (Exception ex)
            {
                lock (_gate)
                    _lastError = RemoteLinkListenPrefixBuilder.DescribeBindFailure(ex);
                Log.Debug(ex, "Remote Link bind test failed");
                return false;
            }
            finally
            {
                if (wasListening && resume.Enabled)
                {
                    try
                    {
                        await StartHostAsync(resume).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        lock (_gate)
                            _lastError = RemoteLinkListenPrefixBuilder.DescribeBindFailure(ex);
                        Log.Warning(ex, "Remote Link failed to resume after bind test");
                    }
                }

                NotifyStateChanged();
            }
        }
        finally
        {
            _lifecycle.Release();
        }
    }

    public async Task StopAsync()
    {
        await _lifecycle.WaitAsync().ConfigureAwait(false);
        try
        {
            await StopHostAsync(haltRemote: true).ConfigureAwait(false);
        }
        finally
        {
            _lifecycle.Release();
        }
    }

    public async ValueTask DisposeAsync() => await StopAsync().ConfigureAwait(false);

    private async Task ApplySettingsAsync()
    {
        await _lifecycle.WaitAsync().ConfigureAwait(false);
        try
        {
            while (true)
            {
                var generation = Volatile.Read(ref _applyGeneration);
                RemoteLinkSettings settings;
                lock (_gate)
                    settings = _settings;

                await StopHostAsync(haltRemote: true).ConfigureAwait(false);
                if (settings.Enabled)
                {
                    try
                    {
                        await StartHostAsync(settings).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        lock (_gate)
                            _lastError = RemoteLinkListenPrefixBuilder.DescribeBindFailure(ex);
                        Log.Warning(ex, "Remote Link failed to start");
                    }
                }
                else
                {
                    lock (_gate)
                        _lastError = null;
                }

                NotifyStateChanged();
                if (generation == Volatile.Read(ref _applyGeneration))
                    break;
            }
        }
        catch (Exception ex)
        {
            lock (_gate)
                _lastError = ex.Message;
            Log.Warning(ex, "Remote Link apply failed");
            NotifyStateChanged();
        }
        finally
        {
            _lifecycle.Release();
        }
    }

    private async Task StartHostAsync(RemoteLinkSettings settings)
    {
        var port = RemoteLinkSettings.NormalizePort(settings.Port);
        var satellite = _settingsService?.Current.SatelliteLink;
        if (satellite is { Enabled: true } && SatelliteLinkSettings.NormalizePort(satellite.Port) == port)
        {
            var clash = $"Port {port} is already used by Satellite Link.";
            lock (_gate)
                _lastError = clash;
            throw new InvalidOperationException(clash);
        }

        var listener = new TcpListener(settings.AllowLanClients ? IPAddress.Any : IPAddress.Loopback, port);
        try
        {
            listener.Start();
        }
        catch (Exception ex)
        {
            var detail = RemoteLinkListenPrefixBuilder.DescribeBindFailure(ex);
            lock (_gate)
                _lastError = detail;
            throw new InvalidOperationException(detail, ex);
        }

        var cts = new CancellationTokenSource();
        lock (_gate)
        {
            _listener = listener;
            _cts = cts;
            _lastError = null;
        }

        _acceptLoop = Task.Run(() => AcceptLoopAsync(listener, cts.Token));
        _pump = Task.Run(() => PumpAsync(cts.Token));
        _voicePump = Task.Run(() => VoicePumpAsync(cts.Token));
        SubscribeVoice();
        Log.Information(
            "Remote Link WebSocket listening on TCP {Bind}:{Port}",
            settings.AllowLanClients ? "0.0.0.0" : "127.0.0.1",
            port);
        await Task.CompletedTask.ConfigureAwait(false);
    }

    private async Task StopHostAsync(bool haltRemote)
    {
        TcpListener? listener;
        CancellationTokenSource? cts;
        Task? accept;
        Task? pump;
        Task? voicePump;
        lock (_gate)
        {
            listener = _listener;
            cts = _cts;
            accept = _acceptLoop;
            pump = _pump;
            voicePump = _voicePump;
            _listener = null;
            _cts = null;
            _acceptLoop = null;
            _pump = null;
            _voicePump = null;
        }
        UnsubscribeVoice();

        cts?.Cancel();
        try
        {
            listener?.Stop();
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "Remote Link listener stop");
        }

        foreach (var client in _clients.Values.ToArray())
        {
            if (client.Authenticated)
            {
                client.Enqueue(RemoteLinkProtocol.Serialize(RemoteLinkProtocol.Error(
                    null,
                    null,
                    RemoteLinkProtocol.Errors.Disabled,
                    "Remote Link was turned off.")), droppable: false);
            }
            client.Close();
        }

        if (accept is not null)
        {
            try { await accept.ConfigureAwait(false); }
            catch { /* listener stopped */ }
        }

        if (pump is not null)
        {
            try { await pump.ConfigureAwait(false); }
            catch { /* pump stopped */ }
        }

        if (voicePump is not null)
        {
            try { await voicePump.ConfigureAwait(false); }
            catch { /* voice pump stopped */ }
        }

        foreach (var client in _clients.Values.ToArray())
            await client.DisposeAsync().ConfigureAwait(false);
        _clients.Clear();

        if (haltRemote)
        {
            ReleaseConsole(haltRemote: _remoteArmed || _remotePounce || _remoteTerminalArmed || _remoteCwArmed);
            if (_remotePttArmed)
                SafeConsole(c => c.ReleasePanelPtt());
            SafeVoice(v => v.Halt());
        }

        lock (_gate)
        {
            _controllerId = null;
            _remoteArmed = false;
            _remotePounce = false;
            _remoteHeld = false;
            _remoteTerminalArmed = false;
            _remoteCwArmed = false;
            _remotePttArmed = false;
        }

        lock (_waterfallGate)
        {
            _waterfall.Clear();
            _noiseFloorDb = double.NaN;
        }

        lock (_terminalWaterfallGate)
        {
            _terminalWaterfall.Clear();
            _terminalNoiseFloorDb = double.NaN;
        }

        _lastTerminalMessageId = 0;
        lock (_cwWaterfallGate)
        {
            _cwWaterfall.Clear();
            _cwNoiseFloorDb = double.NaN;
        }

        _lastCwSignature = null;
        _lastCwCopySignature = null;

        _lastStationSignature = null;
        _lastDecodeSignature = null;
        cts?.Dispose();
    }

    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            TcpClient tcp;
            try
            {
                tcp = await listener.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (Exception ex)
            {
                if (cancellationToken.IsCancellationRequested)
                    break;
                lock (_gate)
                    _lastError = ex.Message;
                Log.Debug(ex, "Remote Link accept failed");
                NotifyStateChanged();
                try
                {
                    await Task.Delay(250, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                continue;
            }

            if (_clients.Count >= MaxClients)
            {
                tcp.Dispose();
                continue;
            }

            var session = new ClientSession(tcp);
            _clients[session.Id] = session;
            _ = Task.Run(() => RunClientAsync(session, cancellationToken));
        }
    }

    private async Task RunClientAsync(ClientSession session, CancellationToken hostToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(hostToken, session.Token);
        var token = linked.Token;
        try
        {
            var socket = await AcceptWebSocketAsync(session.Tcp, token).ConfigureAwait(false);
            if (socket is null)
                return;
            session.Socket = socket;
            session.StartWriter(token);

            using var authCts = CancellationTokenSource.CreateLinkedTokenSource(token);
            authCts.CancelAfter(AuthTimeout);
            string? first;
            try
            {
                first = await session.ReceiveTextAsync(authCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                await session.SendNowAsync(RemoteLinkProtocol.Serialize(RemoteLinkProtocol.Error(
                    null, null, RemoteLinkProtocol.Errors.AuthTimeout, "Authentication timed out."))).ConfigureAwait(false);
                return;
            }

            if (first is null || !RemoteLinkProtocol.TryParse(first, out var auth, out _))
            {
                await session.SendNowAsync(RemoteLinkProtocol.Serialize(RemoteLinkProtocol.Error(
                    null, null, RemoteLinkProtocol.Errors.Unauthorized, "Authentication is required."))).ConfigureAwait(false);
                return;
            }

            if (auth.Version != RemoteLinkProtocol.Version)
            {
                await session.SendNowAsync(RemoteLinkProtocol.Serialize(RemoteLinkProtocol.Error(
                    auth.RequestId, auth.Type, RemoteLinkProtocol.Errors.UnsupportedVersion, "Unsupported Remote Link version."))).ConfigureAwait(false);
                return;
            }

            string expected;
            lock (_gate)
                expected = _settings.Token;
            if (auth.Type != RemoteLinkProtocol.Types.Auth || !RemoteLinkSettings.TokensMatch(expected, auth.Token))
            {
                await session.SendNowAsync(RemoteLinkProtocol.Serialize(RemoteLinkProtocol.Error(
                    auth.RequestId, auth.Type, RemoteLinkProtocol.Errors.Unauthorized, "Access token rejected."))).ConfigureAwait(false);
                return;
            }

            session.Authenticated = true;
            session.Name = string.IsNullOrWhiteSpace(auth.ClientName) ? "Remote Link client" : auth.ClientName.Trim();
            lock (_gate)
            {
                session.WantControl = auth.WantControl != false;
                if (session.WantControl && _controllerId is null)
                    _controllerId = session.Id;
            }

            var console = Console();
            console.HoldRemoteSession();
            TryTerminal()?.HoldRemoteSession();
            TryTerminal()?.RefreshProfile();
            TryCw()?.HoldRemoteSession();
            lock (_gate)
                _remoteHeld = true;

            session.Enqueue(RemoteLinkProtocol.Serialize(BuildHello(session)), droppable: false);
            PublishVoiceSnapshot(session);
            PublishSnapshot(session);
            NotifyStateChanged();

            while (!token.IsCancellationRequested && socket.State == WebSocketState.Open)
            {
                using var idle = CancellationTokenSource.CreateLinkedTokenSource(token);
                idle.CancelAfter(IdleTimeout);
                IncomingMessage? incoming;
                try
                {
                    incoming = await session.ReceiveIncomingAsync(idle.Token, session.Authenticated && VoiceAudioOffered()).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!token.IsCancellationRequested)
                {
                    break;
                }

                if (incoming is null)
                    break;
                if (incoming.Binary is { } binary)
                {
                    HandleClientBinary(session, binary);
                    continue;
                }

                if (incoming.Text is null)
                    break;
                await HandleClientMessageAsync(session, incoming.Text).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "Remote Link client ended");
        }
        finally
        {
            DropClient(session);
            await session.DisposeAsync().ConfigureAwait(false);
            NotifyStateChanged();
        }
    }

    private void DropClient(ClientSession session)
    {
        _clients.TryRemove(session.Id, out _);
        bool release;
        bool halt;
            bool unkeyPtt;
            bool unkeyVoice;
        lock (_gate)
        {
            if (_controllerId == session.Id)
            {
                halt = _remoteArmed || _remotePounce || _remoteTerminalArmed || _remoteCwArmed;
                unkeyPtt = _remotePttArmed;
                unkeyVoice = TryVoice()?.IsKeyed == true;
                _remoteArmed = false;
                _remotePounce = false;
                _remoteTerminalArmed = false;
                _remoteCwArmed = false;
                _remotePttArmed = false;
                _controllerId = _clients.Values.FirstOrDefault(c => c.Authenticated && c.WantControl)?.Id;
            }
            else
            {
                halt = false;
                unkeyPtt = false;
                unkeyVoice = false;
            }

            release = !_clients.Values.Any(c => c.Authenticated) && _remoteHeld;
            if (release)
                _remoteHeld = false;
        }

        if (session.Listening)
        {
            session.Listening = false;
            SafeVoice(v => v.StopListen());
        }

        if (halt)
        {
            SafeConsole(c => c.Halt());
            SafeTerminal(t => t.Halt());
            SafeCw(c => c.Halt());
        }
        if (unkeyPtt)
            SafeConsole(c => c.ReleasePanelPtt());
        if (unkeyVoice)
            SafeVoice(v => v.Halt());
        if (release)
            ReleaseConsole(haltRemote: false);
    }

    private async Task HandleClientMessageAsync(ClientSession session, string text)
    {
        if (!RemoteLinkProtocol.TryParse(text, out var message, out var error))
        {
            session.Enqueue(RemoteLinkProtocol.Serialize(RemoteLinkProtocol.Error(
                null, null, RemoteLinkProtocol.Errors.InvalidArgument, error ?? "Invalid message.")), droppable: false);
            return;
        }

        if (message.Version != RemoteLinkProtocol.Version)
        {
            ReplyError(session, message, RemoteLinkProtocol.Errors.UnsupportedVersion, "Unsupported Remote Link version.");
            return;
        }

        if (!RemoteLinkProtocol.IsKnownClientCommand(message.Type) || message.Type == RemoteLinkProtocol.Types.Auth)
        {
            ReplyError(session, message, RemoteLinkProtocol.Errors.UnknownCommand, "Unknown command.");
            return;
        }

        if (message.Type == RemoteLinkProtocol.Types.Ping)
        {
            session.Enqueue(RemoteLinkProtocol.Serialize(new RemoteLinkMessage
            {
                Type = RemoteLinkProtocol.Types.Pong,
                RequestId = message.RequestId
            }), droppable: false);
            return;
        }

        if (message.Type == RemoteLinkProtocol.Types.ClaimControl)
        {
            lock (_gate)
            {
                session.WantControl = true;
                _controllerId = session.Id;
            }
            ReplyOk(session, message);
            PublishModemToAll();
            return;
        }

        if (RemoteLinkProtocol.RequiresControl(message.Type) && !IsController(session))
        {
            ReplyError(session, message, RemoteLinkProtocol.Errors.NotController, "This client is watching. Claim control before sending commands.");
            return;
        }

        if (IsLongTerminalCommand(message.Type))
        {
            _ = FinishTerminalCommandAsync(session, message);
            return;
        }

        if (message.Type == RemoteLinkProtocol.Types.CwLogQso)
        {
            _ = FinishCwLogAsync(session, message);
            return;
        }

        try
        {
            var result = Execute(session, message);
            ReplyCommand(session, message, result);
            PublishModemToAll();
            PublishTerminalToAll();
            PublishCwToAll();
            if (result.Success)
            {
                var console = Console();
                if (message.Type is RemoteLinkProtocol.Types.SelectSatellite or RemoteLinkProtocol.Types.SelectTransponder)
                {
                    PublishStation(console);
                    PublishCatalogues(console);
                }
                PublishFrequency(console);
            }
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "Remote Link command failed");
            ReplyError(session, message, RemoteLinkProtocol.Errors.Busy, "The command could not be completed.");
        }
    }

    private async Task FinishTerminalCommandAsync(ClientSession session, RemoteLinkMessage message)
    {
        try
        {
            var result = await ExecuteTerminalAsync(message).ConfigureAwait(false);
            ReplyCommand(session, message, result);
            PublishModemToAll();
            PublishTerminalToAll();
            PublishCwToAll();
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "Remote Link Terminal command failed");
            ReplyError(session, message, RemoteLinkProtocol.Errors.Busy, "The command could not be completed.");
        }
    }

    private static void ReplyCommand(ClientSession session, RemoteLinkMessage message, RemoteLinkResult result)
    {
        if (result.Success)
        {
            var reply = RemoteLinkProtocol.Ok(message.RequestId, message.Type);
            reply.LoggedCall = result.LoggedCall;
            session.Enqueue(RemoteLinkProtocol.Serialize(reply), droppable: false);
        }
        else
            ReplyError(session, message, result.Code ?? RemoteLinkProtocol.Errors.Busy, result.Message ?? "Command failed.");
    }

    private static bool IsLongTerminalCommand(string? type) => type is
        RemoteLinkProtocol.Types.TerminalDisconnect or
        RemoteLinkProtocol.Types.TerminalSend or
        RemoteLinkProtocol.Types.TerminalSendMacro or
        RemoteLinkProtocol.Types.TerminalSendPosition or
        RemoteLinkProtocol.Types.TerminalLogCall;

    private async Task<RemoteLinkResult> ExecuteTerminalAsync(RemoteLinkMessage message)
    {
        var terminal = TryTerminal();
        if (terminal is null)
            return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.Unavailable, "Terminal is not available.");

        switch (message.Type)
        {
            case RemoteLinkProtocol.Types.TerminalDisconnect:
                return await terminal.DisconnectAsync().ConfigureAwait(false);
            case RemoteLinkProtocol.Types.TerminalSend:
                if (string.IsNullOrWhiteSpace(message.Text))
                    return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.InvalidArgument, "text is required.");
                return await SendTerminalAsync(() => terminal.SendAsync(message.To, message.Text)).ConfigureAwait(false);
            case RemoteLinkProtocol.Types.TerminalSendMacro:
                if (message.Index is not int index)
                    return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.InvalidArgument, "index is required.");
                return await SendTerminalAsync(() => terminal.SendMacroAsync(index, message.To)).ConfigureAwait(false);
            case RemoteLinkProtocol.Types.TerminalSendPosition:
                return await SendTerminalAsync(() => terminal.SendPositionAsync()).ConfigureAwait(false);
            case RemoteLinkProtocol.Types.TerminalLogCall:
                if (string.IsNullOrWhiteSpace(message.Call))
                    return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.InvalidArgument, "call is required.");
                return await terminal.LogCallAsync(message.Call).ConfigureAwait(false);
            default:
                return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.UnknownCommand, "Unknown command.");
        }
    }

    private RemoteLinkResult Execute(ClientSession session, RemoteLinkMessage message)
    {
        var console = Console();
        switch (message.Type)
        {
            case RemoteLinkProtocol.Types.StartSession:
                return console.StartSession();
            case RemoteLinkProtocol.Types.StopSession:
                return console.StopSession();
            case RemoteLinkProtocol.Types.SetRxHz:
                if (message.Hz is not double rx)
                    return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.InvalidArgument, "hz is required.");
                return console.SetRxHz(rx);
            case RemoteLinkProtocol.Types.SetTxHz:
                if (message.Hz is not double tx)
                    return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.InvalidArgument, "hz is required.");
                return console.SetTxHz(tx);
            case RemoteLinkProtocol.Types.SetHoldTx:
                if (message.Enabled is not bool hold)
                    return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.InvalidArgument, "enabled is required.");
                return console.SetHoldTx(hold);
            case RemoteLinkProtocol.Types.Answer:
                if (string.IsNullOrWhiteSpace(message.DecodeId))
                    return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.InvalidArgument, "decodeId is required.");
                return Arm(console.Answer(message.DecodeId));
            case RemoteLinkProtocol.Types.Cq:
                return Arm(console.Cq(message.EvenSlot));
            case RemoteLinkProtocol.Types.EnableTx:
                if (message.Enabled == false)
                    return Disarm(console.Halt());
                return Arm(console.EnableTx(true));
            case RemoteLinkProtocol.Types.Halt:
                SafeTerminal(t => t.Halt());
                SafeCw(c => c.Halt());
                SafeConsole(c => c.ReleasePanelPtt());
                SafeVoice(v => v.Halt());
                lock (_gate)
                {
                    _remoteTerminalArmed = false;
                    _remoteCwArmed = false;
                    _remotePttArmed = false;
                }
                return Disarm(FrequencyChanged(console.Halt()));
            case RemoteLinkProtocol.Types.StartListen:
            {
                var voice = TryVoice();
                if (voice is null)
                    return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.Unavailable, "Remote voice is not available.");
                if (session.Listening)
                    return RemoteLinkResult.Ok();
                var listen = voice.StartListen();
                if (listen.Success)
                    session.Listening = true;
                return listen;
            }
            case RemoteLinkProtocol.Types.StopListen:
            {
                var voice = TryVoice();
                if (session.Listening)
                {
                    session.Listening = false;
                    voice?.StopListen();
                }
                return RemoteLinkResult.Ok();
            }
            case RemoteLinkProtocol.Types.SetVoicePtt:
            {
                if (message.Keyed is not bool voiceKeyed)
                    return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.InvalidArgument, "keyed is required.");
                var voice = TryVoice();
                if (voice is null)
                    return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.Unavailable, "Remote voice is not available.");
                return FrequencyChanged(voice.SetVoicePtt(voiceKeyed));
            }
            case RemoteLinkProtocol.Types.SetVoiceRxGain:
            {
                if (message.Gain is not double gain)
                    return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.InvalidArgument, "gain is required.");
                var voice = TryVoice();
                if (voice is null)
                    return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.Unavailable, "Remote voice is not available.");
                return voice.SetVoiceRxGain(gain);
            }
            case RemoteLinkProtocol.Types.SetVoiceTxLevel:
            {
                if (message.Level is not double voiceLevel)
                    return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.InvalidArgument, "level is required.");
                var voice = TryVoice();
                if (voice is null)
                    return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.Unavailable, "Remote voice is not available.");
                return voice.SetVoiceTxLevel(voiceLevel);
            }
            case RemoteLinkProtocol.Types.TerminalConnect:
            {
                var terminal = TryTerminal();
                if (terminal is null)
                    return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.Unavailable, "Terminal is not available.");
                terminal.RefreshProfile();
                return terminal.Connect();
            }
            case RemoteLinkProtocol.Types.SetTerminalFormat:
                if (string.IsNullOrWhiteSpace(message.Format))
                    return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.InvalidArgument, "format is required.");
                return TryTerminal()?.SetFormat(message.Format)
                    ?? RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.Unavailable, "Terminal is not available.");
            case RemoteLinkProtocol.Types.SetTerminalTxDelay:
                if (message.Seconds is not int seconds)
                    return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.InvalidArgument, "seconds is required.");
                return TryTerminal()?.SetTxDelay(seconds)
                    ?? RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.Unavailable, "Terminal is not available.");
            case RemoteLinkProtocol.Types.CwStart:
                return TryCw()?.Start()
                    ?? RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.Unavailable, "CW is not available.");
            case RemoteLinkProtocol.Types.CwStop:
                return TryCw()?.Stop()
                    ?? RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.Unavailable, "CW is not available.");
            case RemoteLinkProtocol.Types.CwClear:
                return TryCw()?.Clear()
                    ?? RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.Unavailable, "CW is not available.");
            case RemoteLinkProtocol.Types.CwTune:
                if (message.Hz is not double cwHz)
                    return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.InvalidArgument, "hz is required.");
                return TryCw()?.Tune(cwHz)
                    ?? RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.Unavailable, "CW is not available.");
            case RemoteLinkProtocol.Types.CwResetTune:
                return TryCw()?.ResetTune()
                    ?? RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.Unavailable, "CW is not available.");
            case RemoteLinkProtocol.Types.CwSendMacro:
                if (message.Index is not int cwIndex)
                    return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.InvalidArgument, "index is required.");
                return ArmCw(TryCw()?.SendMacro(cwIndex)
                    ?? RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.Unavailable, "CW is not available."));
            case RemoteLinkProtocol.Types.CwSendText:
                if (string.IsNullOrWhiteSpace(message.Text))
                    return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.InvalidArgument, "text is required.");
                return ArmCw(TryCw()?.SendText(message.Text)
                    ?? RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.Unavailable, "CW is not available."));
            case RemoteLinkProtocol.Types.CwStopSend:
                lock (_gate)
                    _remoteCwArmed = false;
                return TryCw()?.StopSend()
                    ?? RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.Unavailable, "CW is not available.");
            case RemoteLinkProtocol.Types.CwAlign:
                return ArmCw(TryCw()?.Align()
                    ?? RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.Unavailable, "CW is not available."));
            case RemoteLinkProtocol.Types.CwUndoAlign:
                return TryCw()?.UndoAlign()
                    ?? RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.Unavailable, "CW is not available.");
            case RemoteLinkProtocol.Types.CwSetWpm:
                if (message.Wpm is not int wpm)
                    return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.InvalidArgument, "wpm is required.");
                return TryCw()?.SetWpm(wpm)
                    ?? RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.Unavailable, "CW is not available.");
            case RemoteLinkProtocol.Types.CwFill:
                return TryCw()?.Fill(message.Call, message.Locator)
                    ?? RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.Unavailable, "CW is not available.");
            case RemoteLinkProtocol.Types.SetEvenSlot:
                if (message.EvenSlot is not bool even)
                    return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.InvalidArgument, "evenSlot is required.");
                return console.SetEvenSlot(even);
            case RemoteLinkProtocol.Types.SetAutoReply:
                if (message.Enabled is not bool auto)
                    return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.InvalidArgument, "enabled is required.");
                return console.SetAutoReply(auto);
            case RemoteLinkProtocol.Types.ClearDecodes:
                return console.ClearDecodes();
            case RemoteLinkProtocol.Types.SelectSatellite:
                if (string.IsNullOrWhiteSpace(message.NoradId))
                    return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.InvalidArgument, "noradId is required.");
                return DisarmIfStopped(console.SelectSatellite(message.NoradId));
            case RemoteLinkProtocol.Types.SelectTransponder:
                if (string.IsNullOrWhiteSpace(message.TransponderId))
                    return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.InvalidArgument, "transponderId is required.");
                return DisarmIfStopped(console.SelectTransponder(message.TransponderId));
            case RemoteLinkProtocol.Types.SetCqModifier:
                if (message.Modifier is null)
                    return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.InvalidArgument, "modifier is required.");
                return console.SetCqModifier(message.Modifier);
            case RemoteLinkProtocol.Types.SendReport:
                return Arm(console.SendReport());
            case RemoteLinkProtocol.Types.Send73:
                return Arm(console.Send73());
            case RemoteLinkProtocol.Types.Pounce:
                if (string.IsNullOrWhiteSpace(message.Target) && !string.IsNullOrWhiteSpace(message.DecodeId))
                {
                    var decode = console.ReadDecodes().FirstOrDefault(d =>
                        string.Equals(d.Id, message.DecodeId.Trim(), StringComparison.OrdinalIgnoreCase));
                    if (decode is null)
                        return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.DecodeNotFound, "That decode is no longer in the list.");
                    if (string.IsNullOrWhiteSpace(decode.CallDe))
                        return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.InvalidArgument, "That decode has no sending callsign.");
                    return RememberPounce(console.Pounce(decode.CallDe));
                }
                if (string.IsNullOrWhiteSpace(message.Target))
                    return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.InvalidArgument, "target is required.");
                return RememberPounce(console.Pounce(message.Target));
            case RemoteLinkProtocol.Types.CancelPounce:
                return console.CancelPounce();
            case RemoteLinkProtocol.Types.Tune:
                if (message.Enabled is not bool tune)
                    return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.InvalidArgument, "enabled is required.");
                return tune ? Arm(console.Tune(true)) : Disarm(console.Tune(false));
            case RemoteLinkProtocol.Types.SetTxMessage:
                if (message.Text is null)
                    return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.InvalidArgument, "text is required.");
                return console.SetTxMessage(message.Text);
            case RemoteLinkProtocol.Types.SetSkipRrr:
                if (message.Enabled is not bool skip)
                    return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.InvalidArgument, "enabled is required.");
                return console.SetSkipRrr(skip);
            case RemoteLinkProtocol.Types.LogQso:
                return console.LogQso();
            case RemoteLinkProtocol.Types.SetPassScheduled:
                if (string.IsNullOrWhiteSpace(message.NoradId))
                    return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.InvalidArgument, "noradId is required.");
                if (message.Enabled is not bool schedule)
                    return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.InvalidArgument, "enabled is required.");
                DateTime? aos = null;
                if (!string.IsNullOrWhiteSpace(message.AosUtc))
                {
                    if (!DateTime.TryParse(
                            message.AosUtc,
                            System.Globalization.CultureInfo.InvariantCulture,
                            System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal,
                            out var parsedAos))
                    {
                        return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.InvalidArgument, "aosUtc must be a UTC time.");
                    }
                    aos = parsedAos;
                }
                var scheduled = console.SetPassScheduled(message.NoradId, aos, schedule);
                if (scheduled.Success)
                    _lastSatellitesSignature = null;
                return scheduled;
            case RemoteLinkProtocol.Types.SetStandby:
                if (message.Enabled is not bool standby)
                    return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.InvalidArgument, "enabled is required.");
                var standbyResult = console.SetStandby(standby);
                if (!standbyResult.Success)
                    return standbyResult;
                _lastStationSignature = null;
                return standby ? Disarm(standbyResult) : standbyResult;
            case RemoteLinkProtocol.Types.SetAutoPassTracking:
                if (message.Enabled is not bool autoPass)
                    return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.InvalidArgument, "enabled is required.");
                var autoPassResult = console.SetAutoPassTracking(autoPass);
                if (autoPassResult.Success)
                {
                    _lastStationSignature = null;
                    _lastSatellitesSignature = null;
                }
                return autoPassResult;
            case RemoteLinkProtocol.Types.SetAutoPassStar:
                if (string.IsNullOrWhiteSpace(message.NoradId))
                    return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.InvalidArgument, "noradId is required.");
                if (message.Enabled is not bool starred)
                    return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.InvalidArgument, "enabled is required.");
                var starResult = console.SetAutoPassStar(message.NoradId, starred);
                if (starResult.Success)
                {
                    _lastStationSignature = null;
                    _lastSatellitesSignature = null;
                }
                return starResult;
            case RemoteLinkProtocol.Types.DecodeAgain:
                return console.DecodeAgain();
            case RemoteLinkProtocol.Types.SetBlockedCallsigns:
                if (message.Callsigns is null)
                    return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.InvalidArgument, "callsigns is required.");
                return console.SetBlockedCallsigns(message.Callsigns);
            case RemoteLinkProtocol.Types.SetTxLevel:
                if (message.Level is not double level)
                    return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.InvalidArgument, "level is required.");
                return console.SetTxLevel(level);
            case RemoteLinkProtocol.Types.SetCallAlert:
                if (message.Enabled is not bool alert)
                    return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.InvalidArgument, "enabled is required.");
                return console.SetCallAlert(alert);
            case RemoteLinkProtocol.Types.SetOperatingStyle:
                if (string.IsNullOrWhiteSpace(message.Style))
                    return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.InvalidArgument, "style is required.");
                return FrequencyChanged(console.SetOperatingStyle(message.Style));
            case RemoteLinkProtocol.Types.SetDopplerStrategy:
                if (string.IsNullOrWhiteSpace(message.Strategy))
                    return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.InvalidArgument, "strategy is required.");
                return FrequencyChanged(console.SetDopplerStrategy(message.Strategy));
            case RemoteLinkProtocol.Types.SetOffsetLeg:
                if (string.IsNullOrWhiteSpace(message.Leg))
                    return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.InvalidArgument, "leg is required.");
                return FrequencyChanged(console.SetOffsetLeg(message.Leg));
            case RemoteLinkProtocol.Types.SetOffset:
                if (message.OffsetKHz is not double offset)
                    return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.InvalidArgument, "offsetKHz is required.");
                return FrequencyChanged(console.SetOffset(message.Leg, offset));
            case RemoteLinkProtocol.Types.NudgeOffset:
                if (message.DeltaHz is not int offsetDelta)
                    return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.InvalidArgument, "deltaHz is required.");
                return FrequencyChanged(console.NudgeOffset(offsetDelta));
            case RemoteLinkProtocol.Types.StoreOffset:
                return FrequencyChanged(console.StoreOffset());
            case RemoteLinkProtocol.Types.SelectCtcss:
                if (message.ToneHz is not double tone)
                    return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.InvalidArgument, "toneHz is required.");
                return FrequencyChanged(console.SelectCtcss(tone));
            case RemoteLinkProtocol.Types.SetPassbandVisible:
                if (message.Enabled is not bool passbandVisible)
                    return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.InvalidArgument, "enabled is required.");
                return FrequencyChanged(console.SetPassbandVisible(passbandVisible));
            case RemoteLinkProtocol.Types.NudgePassband:
                if (message.DeltaHz is not int passbandDelta)
                    return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.InvalidArgument, "deltaHz is required.");
                return FrequencyChanged(console.NudgePassband(passbandDelta));
            case RemoteLinkProtocol.Types.TunePassband:
                if (message.DownlinkKHz is not double downlink)
                    return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.InvalidArgument, "downlinkKHz is required.");
                return FrequencyChanged(console.TunePassband(downlink));
            case RemoteLinkProtocol.Types.SetDualRadioSwap:
                if (message.Enabled is not bool swapped)
                    return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.InvalidArgument, "enabled is required.");
                return FrequencyChanged(console.SetDualRadioSwap(swapped));
            case RemoteLinkProtocol.Types.SetLeadTuningVisible:
                if (message.Enabled is not bool leadVisible)
                    return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.InvalidArgument, "enabled is required.");
                return FrequencyChanged(console.SetLeadTuningVisible(leadVisible));
            case RemoteLinkProtocol.Types.SetLeadTuning:
                return FrequencyChanged(console.SetLeadTuning(message.GainPercent, message.LeadMs));
            case RemoteLinkProtocol.Types.ReportSatelliteStatus:
                if (string.IsNullOrWhiteSpace(message.Status))
                    return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.InvalidArgument, "status is required.");
                return FrequencyChanged(console.ReportSatelliteStatus(message.Status));
            case RemoteLinkProtocol.Types.SetMoonMode:
                if (message.Enabled is not bool moon)
                    return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.InvalidArgument, "enabled is required.");
                var moonResult = console.SetMoonMode(moon);
                if (moonResult.Success)
                    _lastSatellitesSignature = null;
                return FrequencyChanged(moonResult);
            case RemoteLinkProtocol.Types.SetMoonBand:
                if (string.IsNullOrWhiteSpace(message.BandId))
                    return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.InvalidArgument, "bandId is required.");
                return FrequencyChanged(console.SetMoonBand(message.BandId));
            case RemoteLinkProtocol.Types.SetMoonRadioMode:
                if (string.IsNullOrWhiteSpace(message.RadioMode))
                    return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.InvalidArgument, "radioMode is required.");
                return FrequencyChanged(console.SetMoonRadioMode(message.RadioMode));
            case RemoteLinkProtocol.Types.SetMoonTab:
                if (string.IsNullOrWhiteSpace(message.Tab))
                    return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.InvalidArgument, "tab is required.");
                return FrequencyChanged(console.SetMoonTab(message.Tab));
            case RemoteLinkProtocol.Types.SetMoonSetup:
                return FrequencyChanged(console.SetMoonSetup(message.FrequencyText, message.Locator, message.Beamwidth, message.Circular));
            case RemoteLinkProtocol.Types.SetMoonLargeDigits:
                if (message.Enabled is not bool large)
                    return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.InvalidArgument, "enabled is required.");
                return FrequencyChanged(console.SetMoonLargeDigits(large));
            case RemoteLinkProtocol.Types.SetPtt:
                if (message.Keyed is not bool keyed)
                    return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.InvalidArgument, "keyed is required.");
                var pttResult = console.SetPtt(keyed);
                if (pttResult.Success)
                {
                    lock (_gate)
                        _remotePttArmed = keyed;
                }
                return FrequencyChanged(pttResult);
            default:
                return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.UnknownCommand, "Unknown command.");
        }

        RemoteLinkResult Arm(RemoteLinkResult result)
        {
            if (result.Success)
            {
                lock (_gate)
                    _remoteArmed = true;
            }
            return result;
        }

        RemoteLinkResult Disarm(RemoteLinkResult result)
        {
            if (result.Success)
            {
                lock (_gate)
                {
                    _remoteArmed = false;
                    _remotePounce = false;
                    _remoteTerminalArmed = false;
                }
            }
            return result;
        }


        RemoteLinkResult RememberPounce(RemoteLinkResult result)
        {
            if (result.Success)
            {
                lock (_gate)
                    _remotePounce = true;
            }
            return result;
        }

        RemoteLinkResult DisarmIfStopped(RemoteLinkResult result)
        {
            if (!result.Success)
                return result;
            lock (_gate)
                _remoteArmed = false;
            _lastSatellitesSignature = null;
            _lastTranspondersSignature = null;
            _lastStationSignature = null;
            return result;
        }
    }

    private async Task<RemoteLinkResult> SendTerminalAsync(Func<Task<RemoteLinkResult>> send)
    {
        lock (_gate)
            _remoteTerminalArmed = true;
        var result = await send().ConfigureAwait(false);
        if (!result.Success)
        {
            lock (_gate)
                _remoteTerminalArmed = false;
        }
        return result;
    }

    private bool IsController(ClientSession session)
    {
        lock (_gate)
            return _controllerId == session.Id;
    }

    private IRemoteFt4Console Console()
    {
        lock (_gate)
        {
            _console ??= _consoleFactory();
            return _console;
        }
    }

    private void SafeConsole(Action<IRemoteFt4Console> action)
    {
        try
        {
            var console = Console();
            action(console);
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "Remote Link console call failed");
        }
    }

    private IRemoteTerminalConsole? TryTerminal()
    {
        if (_terminalFactory is null)
            return null;
        lock (_gate)
        {
            _terminal ??= _terminalFactory();
            return _terminal;
        }
    }

    private void SafeTerminal(Action<IRemoteTerminalConsole> action)
    {
        try
        {
            var terminal = TryTerminal();
            if (terminal is not null)
                action(terminal);
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "Remote Link Terminal console call failed");
        }
    }

    private IRemoteCwConsole? TryCw()
    {
        if (_cwFactory is null)
            return null;
        lock (_gate)
        {
            _cw ??= _cwFactory();
            return _cw;
        }
    }

    private void SafeCw(Action<IRemoteCwConsole> action)
    {
        try
        {
            var cw = TryCw();
            if (cw is not null)
                action(cw);
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "Remote Link CW console call failed");
        }
    }

    private IRemoteVoiceConsole? TryVoice()
    {
        if (_voiceFactory is null)
            return null;
        lock (_gate)
        {
            _voice ??= _voiceFactory();
            return _voice;
        }
    }

    private void SafeVoice(Action<IRemoteVoiceConsole> action)
    {
        try
        {
            var voice = TryVoice();
            if (voice is not null)
                action(voice);
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "Remote Link voice console call failed");
        }
    }

    private bool VoiceAudioOffered()
    {
        try
        {
            var voice = TryVoice();
            return voice is not null && voice.ReadState(true, false).ListenAvailable;
        }
        catch
        {
            return false;
        }
    }

    private void SubscribeVoice()
    {
        var voice = TryVoice();
        if (voice is null || _voiceRxSubscribed)
            return;
        voice.RxFrameReady += OnVoiceRxFrame;
        voice.StateChanged += OnVoiceStateChanged;
        _voiceRxSubscribed = true;
    }

    private void UnsubscribeVoice()
    {
        if (!_voiceRxSubscribed)
            return;
        var voice = _voice;
        if (voice is not null)
        {
            voice.RxFrameReady -= OnVoiceRxFrame;
            voice.StateChanged -= OnVoiceStateChanged;
        }
        _voiceRxSubscribed = false;
    }

    private void OnVoiceRxFrame(byte[] frame)
    {
        foreach (var client in _clients.Values)
        {
            if (client.Authenticated && client.Listening)
                client.EnqueueAudio(frame);
        }
    }

    private void OnVoiceStateChanged() => PublishVoiceToAll();

    private void HandleClientBinary(ClientSession session, byte[] binary)
    {
        if (!RemoteVoiceAudioFrame.TryParse(binary, out var frame) || !frame.IsTx)
            return;
        if (!IsController(session))
            return;
        TryVoice()?.TryAcceptTxFrame(frame);
    }

    private async Task VoicePumpAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(100, cancellationToken).ConfigureAwait(false);
                if (_voiceFactory is null || !_clients.Values.Any(c => c.Authenticated))
                    continue;
                PublishVoiceToAll();
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                Log.Debug(ex, "Remote Link voice publish failed");
            }
        }
    }

    private void PublishVoiceSnapshot(ClientSession session)
    {
        try
        {
            var voice = TryVoice();
            if (voice is null)
                return;
            var state = voice.ReadState(IsController(session), session.Listening);
            if (!state.Available && !state.ListenAvailable && string.IsNullOrEmpty(state.UnavailableReason))
                return;
            session.Enqueue(RemoteLinkProtocol.Serialize(BuildVoice(state)), droppable: false);
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "Remote Link voice snapshot failed");
        }
    }

    private void PublishVoiceToAll()
    {
        try
        {
            var voice = TryVoice();
            if (voice is null)
                return;
            foreach (var client in _clients.Values)
            {
                if (!client.Authenticated)
                    continue;
                var state = voice.ReadState(IsController(client), client.Listening);
                client.Enqueue(
                    RemoteLinkProtocol.Serialize(BuildVoice(state)),
                    droppable: true,
                    coalesce: RemoteLinkProtocol.Types.Voice);
            }
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "Remote Link voice publish failed");
        }
    }

    private static RemoteLinkMessage BuildVoice(RemoteVoiceState state) => new()
    {
        Type = RemoteLinkProtocol.Types.Voice,
        Available = state.Available,
        ListenAvailable = state.ListenAvailable,
        TalkAvailable = state.TalkAvailable,
        Listening = state.Listening,
        Keyed = state.Keyed,
        Blocked = state.Blocked,
        YouAreController = state.YouAreController,
        BlockedReason = state.BlockedReason,
        UnavailableReason = string.IsNullOrEmpty(state.UnavailableReason) ? null : state.UnavailableReason,
        UnavailableMessage = string.IsNullOrEmpty(state.UnavailableMessage) ? null : state.UnavailableMessage,
        PttMethod = state.PttMethod,
        ManualPtt = state.ManualPtt,
        FullDuplex = state.FullDuplex,
        OperatingStyle = state.OperatingStyle,
        RxLevel = state.RxLevel,
        TxLevel = state.TxLevel,
        RfPowerWatts = state.RfPowerWatts,
        RfPowerAvailable = state.RfPowerAvailable,
        TimeoutSeconds = state.TimeoutSeconds,
        TimeoutRemainingSeconds = state.TimeoutRemainingSeconds,
        Codec = state.Codec,
        SampleRateHz = state.SampleRateHz,
        FrameMs = state.FrameMs,
        RxGain = state.RxGain,
        TxLevelSetting = state.TxLevelSetting,
        InputReady = state.InputReady,
        OutputReady = state.OutputReady,
        ControllerKeyed = state.ControllerKeyed
    };

    private RemoteLinkResult ArmCw(RemoteLinkResult result)
    {
        if (result.Success)
        {
            lock (_gate)
                _remoteCwArmed = true;
        }

        return result;
    }

    private async Task FinishCwLogAsync(ClientSession session, RemoteLinkMessage message)
    {
        try
        {
            var cw = TryCw();
            var result = cw is null
                ? RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.Unavailable, "CW is not available.")
                : await cw.LogAsync().ConfigureAwait(false);
            ReplyCommand(session, message, result);
            PublishCwToAll();
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "Remote Link CW log failed");
            ReplyError(session, message, RemoteLinkProtocol.Errors.Busy, "The command could not be completed.");
        }
    }

    private void ReleaseConsole(bool haltRemote)
    {
        IRemoteFt4Console? console;
        IRemoteTerminalConsole? terminal;
        IRemoteCwConsole? cw;
        lock (_gate)
        {
            console = _console;
            terminal = _terminal;
            cw = _cw;
        }

        if (console is not null)
        {
            try
            {
                console.ReleaseRemoteSession(haltRemote);
            }
            catch (Exception ex)
            {
                Log.Debug(ex, "Remote Link release failed");
            }
        }

        if (terminal is not null)
        {
            try
            {
                terminal.ReleaseRemoteSession(haltRemote);
            }
            catch (Exception ex)
            {
                Log.Debug(ex, "Remote Link Terminal release failed");
            }
        }

        if (cw is not null)
        {
            try
            {
                cw.ReleaseRemoteSession(haltRemote);
            }
            catch (Exception ex)
            {
                Log.Debug(ex, "Remote Link CW release failed");
            }
        }
    }

    private async Task PumpAsync(CancellationToken cancellationToken)
    {
        var bins = new float[RemoteLinkProtocol.WaterfallColumns];
        var tick = 0;
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(200, cancellationToken).ConfigureAwait(false);
                if (!_clients.Values.Any(c => c.Authenticated))
                    continue;

                var console = Console();
                tick++;
                PublishModem(console);
                if (tick % 5 == 0)
                {
                    PublishStation(console);
                    PublishCatalogues(console);
                    PublishFrequency(console);
                }
                PublishDecodes(console);
                PublishWaterfall(console, bins);
                PublishTerminal(bins, tick % 5 == 0);
                PublishCw(bins, tick % 5 == 0);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                Log.Debug(ex, "Remote Link publish failed");
            }
        }
    }

    private void PublishSnapshot(ClientSession session)
    {
        try
        {
            var console = Console();
            session.Enqueue(RemoteLinkProtocol.Serialize(BuildStation(console.ReadStation())), droppable: false);
            session.Enqueue(RemoteLinkProtocol.Serialize(BuildSatellites(console.ReadSatellites())), droppable: false);
            session.Enqueue(RemoteLinkProtocol.Serialize(BuildTransponders(console)), droppable: false);
            session.Enqueue(RemoteLinkProtocol.Serialize(BuildFrequency(console.ReadFrequency())), droppable: false);
            session.Enqueue(RemoteLinkProtocol.Serialize(BuildModem(console.ReadModem(), session.Id)), droppable: false);
            session.Enqueue(RemoteLinkProtocol.Serialize(BuildDecodes(console.ReadDecodes())), droppable: false);
            session.Enqueue(RemoteLinkProtocol.Serialize(BuildWaterfallSnapshot()), droppable: false);
            PublishTerminalSnapshot(session);
            PublishCwSnapshot(session);
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "Remote Link snapshot failed");
        }
    }

    private void PublishModemToAll()
    {
        try
        {
            PublishModem(Console());
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "Remote Link modem publish failed");
        }
    }

    private void PublishModem(IRemoteFt4Console console)
    {
        var state = console.ReadModem();
        lock (_gate)
        {
            if (_remotePounce && (state.TxArmed || state.Tuning))
            {
                _remoteArmed = true;
                _remotePounce = false;
            }
            else if (_remotePounce && !state.PounceArmed && !state.TxArmed)
            {
                _remotePounce = false;
            }

            if (_remoteArmed && !state.TxArmed && !state.Tuning)
                _remoteArmed = false;
        }

        var alerts = console.TakeCallAlerts();
        if (alerts.Count > 0)
        {
            var decodes = console.ReadDecodes();
            foreach (var alertId in alerts)
            {
                var decode = decodes.FirstOrDefault(d => d.Id == alertId);
                Broadcast(RemoteLinkProtocol.Serialize(new RemoteLinkMessage
                {
                    Type = RemoteLinkProtocol.Types.CallAlert,
                    DecodeId = alertId,
                    TheirCall = decode?.CallDe ?? "",
                    Text = decode?.Text ?? "",
                    CallAlertSoundEnabled = state.CallAlertSoundEnabled
                }), droppable: false);
            }
        }

        foreach (var client in _clients.Values)
        {
            if (!client.Authenticated)
                continue;
            client.Enqueue(RemoteLinkProtocol.Serialize(BuildModem(state, client.Id)), droppable: false, coalesce: RemoteLinkProtocol.Types.Modem);
        }
    }

    private void PublishStation(IRemoteFt4Console console)
    {
        var state = console.ReadStation();
        var message = BuildStation(state);
        var signature = string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"{state.SatelliteName}|{state.NoradId}|{state.ModeType}|{state.TransponderId}|{state.UplinkHz:0}|{state.DownlinkHz:0}|{state.UplinkMode}|{state.DownlinkMode}|{state.AzimuthDeg:0.0}|{state.ElevationDeg:0.0}|{state.Standby}|{state.AutoPassTracking}|{state.AutoPassHold}|{state.AutoPassHoldNoradId}|{state.ModemEligible}|{state.RigEnabled}|{state.RigConnected}|{state.CatPaused}|{state.RotatorEnabled}|{state.RotatorConnected}|{state.AudioAvailable}");
        var now = DateTime.UtcNow;
        if (signature == _lastStationSignature && now - _lastStationUtc < TimeSpan.FromSeconds(2))
            return;
        _lastStationSignature = signature;
        _lastStationUtc = now;
        Broadcast(RemoteLinkProtocol.Serialize(message), droppable: false, coalesce: RemoteLinkProtocol.Types.Station);
    }

    private void PublishCatalogues(IRemoteFt4Console console)
    {
        var satellites = console.ReadSatellites();
        var satelliteSignature = string.Join('\n', satellites.Select(s =>
            string.Create(
                System.Globalization.CultureInfo.InvariantCulture,
                $"{s.NoradId}|{s.Name}|{s.ElevationDeg:0.0}|{s.Focused}|{s.AutoStarred}|{s.NextPass?.AosUtc}|{s.NextPass?.LosUtc}|{s.NextPass?.MaxElevationDeg:0.0}|{s.NextPass?.InProgress}|{s.NextPass?.Scheduled}")));
        if (satelliteSignature != _lastSatellitesSignature)
        {
            _lastSatellitesSignature = satelliteSignature;
            Broadcast(RemoteLinkProtocol.Serialize(BuildSatellites(satellites)), droppable: false, coalesce: RemoteLinkProtocol.Types.Satellites);
        }

        var transponders = BuildTransponders(console);
        var transponderSignature = (transponders.NoradId ?? "") + "\n" + string.Join('\n', (transponders.Transponders ?? []).Select(t => t.Id + "|" + t.Selected));
        if (transponderSignature != _lastTranspondersSignature)
        {
            _lastTranspondersSignature = transponderSignature;
            Broadcast(RemoteLinkProtocol.Serialize(transponders), droppable: false, coalesce: RemoteLinkProtocol.Types.Transponders);
        }
    }

    public void PublishPassAlert(PassInfo pass, DateTime utcNow)
    {
        if (pass is null)
            return;

        try
        {
            lock (_gate)
            {
                if (!_settings.Enabled || _listener is null)
                    return;
            }

            if (!_clients.Values.Any(c => c.Authenticated))
                return;

            Broadcast(RemoteLinkProtocol.Serialize(RemoteLinkPasses.BuildAlert(pass, utcNow)), droppable: false);
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "Remote Link pass alert failed");
        }
    }

    private static RemoteLinkMessage BuildSatellites(IReadOnlyList<RemoteLinkSatellite> satellites) => new()
    {
        Type = RemoteLinkProtocol.Types.Satellites,
        Satellites = satellites.ToList()
    };

    private void PublishFrequency(IRemoteFt4Console console)
    {
        var panel = console.ReadFrequency();
        var signature = System.Text.Json.JsonSerializer.Serialize(panel, RemoteLinkProtocol.JsonOptions);
        if (signature == _lastFrequencySignature)
            return;
        _lastFrequencySignature = signature;
        Broadcast(RemoteLinkProtocol.Serialize(BuildFrequency(panel)), droppable: false, coalesce: RemoteLinkProtocol.Types.Frequency);
    }

    private static RemoteLinkMessage BuildFrequency(RemoteLinkFrequencyPanel panel) => new()
    {
        Type = RemoteLinkProtocol.Types.Frequency,
        Panel = panel
    };

    private RemoteLinkResult FrequencyChanged(RemoteLinkResult result)
    {
        if (result.Success)
            _lastFrequencySignature = null;
        return result;
    }

    private static RemoteLinkMessage BuildTransponders(IRemoteFt4Console console)
    {
        var station = console.ReadStation();
        return new RemoteLinkMessage
        {
            Type = RemoteLinkProtocol.Types.Transponders,
            NoradId = station.NoradId,
            Transponders = console.ReadTransponders().ToList()
        };
    }

    private void PublishDecodes(IRemoteFt4Console console)
    {
        var decodes = console.ReadDecodes();
        var signature = string.Join('\n', decodes.Select(d =>
            d.Id + "|" + d.Text + "|" + d.SnrDb.ToString(System.Globalization.CultureInfo.InvariantCulture) + "|" + d.Highlight));
        if (signature == _lastDecodeSignature)
            return;
        _lastDecodeSignature = signature;
        Broadcast(RemoteLinkProtocol.Serialize(BuildDecodes(decodes)), droppable: false, coalesce: RemoteLinkProtocol.Types.Decode);
    }

    private void PublishWaterfall(IRemoteFt4Console console, float[] bins)
    {
        if (!console.TryReadSpectrum(bins))
            return;

        var floor = Ft4SpectrumAnalyzer.EstimateNoiseFloorDb(bins);
        if (double.IsNaN(_noiseFloorDb))
            _noiseFloorDb = floor;
        else
            _noiseFloorDb = Ft4SpectrumAnalyzer.FollowNoiseFloor(_noiseFloorDb, floor);

        var row = new RemoteLinkWaterfallRow
        {
            Seq = Interlocked.Increment(ref _waterfallSeq),
            TimestampUtc = RemoteLinkProtocol.FormatUtc(DateTime.UtcNow),
            Bins = RemoteLinkWaterfallEncoder.Encode(bins, _noiseFloorDb)
        };
        lock (_waterfallGate)
        {
            _waterfall.Enqueue(row);
            while (_waterfall.Count > RemoteLinkProtocol.WaterfallHistoryRows)
                _waterfall.Dequeue();
        }

        var message = new RemoteLinkMessage
        {
            Type = RemoteLinkProtocol.Types.Waterfall,
            Replace = false,
            MinHz = RemoteLinkProtocol.WaterfallMinHz,
            MaxHz = RemoteLinkProtocol.WaterfallMaxHz,
            Columns = RemoteLinkProtocol.WaterfallColumns,
            Encoding = RemoteLinkProtocol.WaterfallEncoding,
            RangeDb = RemoteLinkProtocol.WaterfallRangeDb,
            Rows = [row]
        };
        Broadcast(RemoteLinkProtocol.Serialize(message), droppable: true);
    }

    private void Broadcast(string json, bool droppable, string? coalesce = null)
    {
        foreach (var client in _clients.Values)
        {
            if (client.Authenticated)
                client.Enqueue(json, droppable, coalesce);
        }
    }

    private RemoteLinkMessage BuildHello(ClientSession session)
    {
        string? controller;
        lock (_gate)
            controller = _controllerId;
        return new RemoteLinkMessage
        {
            Type = RemoteLinkProtocol.Types.Hello,
            Server = "OscarWatch",
            ClientId = session.Id,
            Role = controller == session.Id ? RemoteLinkProtocol.Roles.Control : RemoteLinkProtocol.Roles.Watch,
            ControllerClientId = controller,
            Capabilities = BuildCapabilities(),
            Waterfall = new RemoteLinkWaterfallInfo(),
            Audio = VoiceAudioOffered() ? new RemoteLinkAudioInfo() : null
        };
    }

    private RemoteLinkCapabilities BuildCapabilities()
    {
        var listen = false;
        var talk = false;
        try
        {
            var voice = TryVoice();
            if (voice is not null)
            {
                var state = voice.ReadState(youAreController: true, listening: false);
                listen = state.ListenAvailable;
                talk = state.TalkAvailable;
            }
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "Remote Link voice capabilities failed");
        }

        return new RemoteLinkCapabilities
        {
            Terminal = _terminalFactory is not null,
            Cw = _cwFactory is not null,
            Audio = listen,
            VoiceTx = talk
        };
    }

    private static RemoteLinkMessage BuildStation(RemoteLinkStationState state) => new()
    {
        Type = RemoteLinkProtocol.Types.Station,
        SatelliteName = state.SatelliteName,
        NoradId = state.NoradId,
        ModeType = state.ModeType,
        UplinkHz = state.UplinkHz,
        DownlinkHz = state.UplinkHz,
        UplinkMode = state.UplinkMode,
        DownlinkMode = state.DownlinkMode,
        UplinkBand = state.UplinkBand,
        DownlinkBand = state.DownlinkBand,
        AzimuthDeg = state.AzimuthDeg,
        ElevationDeg = state.ElevationDeg,
        RangeRateKmPerSec = state.RangeRateKmPerSec,
        Standby = state.Standby,
        AutoPassTracking = state.AutoPassTracking,
        AutoPassHold = state.AutoPassHold,
        AutoPassHoldNoradId = state.AutoPassHoldNoradId,
        ModemEligible = state.ModemEligible,
        TransponderId = state.TransponderId,
        RigEnabled = state.RigEnabled,
        RigConnected = state.RigConnected,
        CatPaused = state.CatPaused,
        RotatorEnabled = state.RotatorEnabled,
        RotatorConnected = state.RotatorConnected,
        AudioAvailable = state.AudioAvailable
    };

    private RemoteLinkMessage BuildModem(RemoteLinkModemState state, string clientId)
    {
        string? controller;
        bool remoteArmed;
        lock (_gate)
        {
            controller = _controllerId;
            remoteArmed = _remoteArmed;
        }

        return new RemoteLinkMessage
        {
            Type = RemoteLinkProtocol.Types.Modem,
            Running = state.Running,
            Protocol = state.Protocol,
            SlotSeconds = state.SlotSeconds,
            BurstSeconds = state.BurstSeconds,
            EarlyDecodeSeconds = state.EarlyDecodeSeconds,
            SlotStartUtc = RemoteLinkProtocol.FormatUtc(state.SlotStartUtc),
            SlotEven = state.SlotEven,
            IsTxSlot = state.IsTxSlot,
            RxHz = state.RxHz,
            TxHz = state.TxHz,
            HoldTx = state.HoldTx,
            PreferEvenSlot = state.PreferEvenSlot,
            AutoReply = state.AutoReply,
            Phase = state.Phase,
            TxArmed = state.TxArmed,
            Transmitting = state.Transmitting,
            Tuning = state.Tuning,
            TxMessage = state.TxMessage,
            TheirCall = state.TheirCall,
            TheirGrid = state.TheirGrid,
            Status = state.Status,
            Callsign = state.Callsign,
            Grid = state.Grid,
            ControllerClientId = controller,
            YouAreController = controller == clientId,
            TxArmedByRemote = remoteArmed,
            DesktopWindowOpen = state.DesktopWindowOpen,
            CqModifier = state.CqModifier,
            CqModifiers = state.CqModifiers.ToList(),
            SkipRrr = state.SkipRrr,
            PounceTarget = state.PounceTarget,
            PounceArmed = state.PounceArmed,
            TxLevel = state.TxLevel,
            CallAlertSoundEnabled = state.CallAlertSoundEnabled,
            BlockedCallsigns = state.BlockedCallsigns.ToList(),
            CanLog = state.CanLog,
            PttMethod = state.PttMethod,
            ManualPtt = state.ManualPtt,
            LastLoggedCall = state.LastLoggedCall
        };
    }

    private static RemoteLinkMessage BuildDecodes(IReadOnlyList<RemoteLinkDecode> decodes) => new()
    {
        Type = RemoteLinkProtocol.Types.Decode,
        Replace = true,
        Decodes = decodes.ToList()
    };

    private void PublishTerminalToAll()
    {
        var bins = new float[RemoteLinkProtocol.WaterfallColumns];
        PublishTerminal(bins, includeStations: true);
    }

    private void PublishTerminal(float[] bins, bool includeStations)
    {
        var terminal = TryTerminal();
        if (terminal is null)
            return;

        try
        {
            terminal.RefreshProfile();
            Broadcast(RemoteLinkProtocol.Serialize(BuildTerminal(terminal.ReadState())), droppable: false, coalesce: RemoteLinkProtocol.Types.Terminal);
            PublishTerminalMessages(terminal);
            if (includeStations)
            {
                Broadcast(
                    RemoteLinkProtocol.Serialize(BuildTerminalStations(terminal.ReadStations())),
                    droppable: false,
                    coalesce: RemoteLinkProtocol.Types.TerminalStations);
            }

            PublishTerminalWaterfall(terminal, bins);
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "Remote Link Terminal publish failed");
        }
    }

    private void PublishTerminalSnapshot(ClientSession session)
    {
        var terminal = TryTerminal();
        if (terminal is null)
            return;

        terminal.RefreshProfile();
        session.Enqueue(RemoteLinkProtocol.Serialize(BuildTerminal(terminal.ReadState())), droppable: false);
        session.Enqueue(RemoteLinkProtocol.Serialize(BuildTerminalMessages(terminal.ReadMessages(), replace: true)), droppable: false);
        session.Enqueue(RemoteLinkProtocol.Serialize(BuildTerminalStations(terminal.ReadStations())), droppable: false);
        session.Enqueue(RemoteLinkProtocol.Serialize(BuildTerminalWaterfallSnapshot()), droppable: false);
        var messages = terminal.ReadMessages();
        if (messages.Count > 0)
            _lastTerminalMessageId = messages[^1].Id;
    }

    private void PublishTerminalMessages(IRemoteTerminalConsole terminal)
    {
        var messages = terminal.ReadMessages();
        var fresh = messages.Where(m => m.Id > _lastTerminalMessageId).ToList();
        if (fresh.Count == 0)
            return;
        _lastTerminalMessageId = fresh[^1].Id;
        Broadcast(RemoteLinkProtocol.Serialize(BuildTerminalMessages(fresh, replace: false)), droppable: false);
    }

    private void PublishTerminalWaterfall(IRemoteTerminalConsole terminal, float[] bins)
    {
        var state = terminal.ReadState();
        if (!state.WaterfallAvailable || !terminal.TryReadSpectrum(bins))
            return;

        var floor = Ft4SpectrumAnalyzer.EstimateNoiseFloorDb(bins);
        if (double.IsNaN(_terminalNoiseFloorDb))
            _terminalNoiseFloorDb = floor;
        else
            _terminalNoiseFloorDb = Ft4SpectrumAnalyzer.FollowNoiseFloor(_terminalNoiseFloorDb, floor);

        var row = new RemoteLinkWaterfallRow
        {
            Seq = Interlocked.Increment(ref _terminalWaterfallSeq),
            TimestampUtc = RemoteLinkProtocol.FormatUtc(DateTime.UtcNow),
            Bins = RemoteLinkWaterfallEncoder.Encode(bins, _terminalNoiseFloorDb, RemoteLinkProtocol.TerminalWaterfallRangeDb)
        };
        lock (_terminalWaterfallGate)
        {
            _terminalWaterfall.Enqueue(row);
            while (_terminalWaterfall.Count > RemoteLinkProtocol.WaterfallHistoryRows)
                _terminalWaterfall.Dequeue();
        }

        Broadcast(RemoteLinkProtocol.Serialize(new RemoteLinkMessage
        {
            Type = RemoteLinkProtocol.Types.TerminalWaterfall,
            Replace = false,
            MinHz = RemoteLinkProtocol.TerminalWaterfallMinHz,
            MaxHz = RemoteLinkProtocol.TerminalWaterfallMaxHz,
            Columns = RemoteLinkProtocol.WaterfallColumns,
            Encoding = RemoteLinkProtocol.WaterfallEncoding,
            RangeDb = RemoteLinkProtocol.TerminalWaterfallRangeDb,
            Rows = [row]
        }), droppable: true);
    }

    private static RemoteLinkMessage BuildTerminal(RemoteLinkTerminalState state) => new()
    {
        Type = RemoteLinkProtocol.Types.Terminal,
        Terminal = state
    };

    private static RemoteLinkMessage BuildTerminalMessages(IReadOnlyList<RemoteLinkTerminalMessage> messages, bool replace) => new()
    {
        Type = RemoteLinkProtocol.Types.TerminalMessage,
        Replace = replace,
        TerminalMessages = messages.ToList()
    };

    private static RemoteLinkMessage BuildTerminalStations(IReadOnlyList<RemoteLinkTerminalStation> stations) => new()
    {
        Type = RemoteLinkProtocol.Types.TerminalStations,
        TerminalStations = stations.ToList()
    };

    private void PublishCwToAll()
    {
        var bins = new float[RemoteLinkProtocol.WaterfallColumns];
        PublishCw(bins, includeCopy: true);
    }

    private void PublishCw(float[] bins, bool includeCopy)
    {
        var cw = TryCw();
        if (cw is null)
            return;

        try
        {
            var state = cw.ReadState();
            var signature = System.Text.Json.JsonSerializer.Serialize(state, RemoteLinkProtocol.JsonOptions);
            if (signature != _lastCwSignature)
            {
                _lastCwSignature = signature;
                Broadcast(RemoteLinkProtocol.Serialize(new RemoteLinkMessage
                {
                    Type = RemoteLinkProtocol.Types.Cw,
                    Cw = state
                }), droppable: false, coalesce: RemoteLinkProtocol.Types.Cw);
            }

            if (includeCopy)
                PublishCwCopy(cw);
            PublishCwWaterfall(cw, bins);
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "Remote Link CW publish failed");
        }
    }

    private void PublishCwSnapshot(ClientSession session)
    {
        var cw = TryCw();
        if (cw is null)
            return;

        var state = cw.ReadState();
        session.Enqueue(RemoteLinkProtocol.Serialize(new RemoteLinkMessage
        {
            Type = RemoteLinkProtocol.Types.Cw,
            Cw = state
        }), droppable: false);
        session.Enqueue(RemoteLinkProtocol.Serialize(new RemoteLinkMessage
        {
            Type = RemoteLinkProtocol.Types.CwCopy,
            Replace = true,
            CwCopy = cw.ReadCopy().ToList()
        }), droppable: false);
        session.Enqueue(RemoteLinkProtocol.Serialize(BuildCwWaterfallSnapshot()), droppable: false);
    }

    private void PublishCwCopy(IRemoteCwConsole cw)
    {
        var copy = cw.ReadCopy();
        var signature = System.Text.Json.JsonSerializer.Serialize(copy, RemoteLinkProtocol.JsonOptions);
        if (signature == _lastCwCopySignature)
            return;
        _lastCwCopySignature = signature;
        Broadcast(RemoteLinkProtocol.Serialize(new RemoteLinkMessage
        {
            Type = RemoteLinkProtocol.Types.CwCopy,
            Replace = true,
            CwCopy = copy.ToList()
        }), droppable: false, coalesce: RemoteLinkProtocol.Types.CwCopy);
    }

    private void PublishCwWaterfall(IRemoteCwConsole cw, float[] bins)
    {
        var state = cw.ReadState();
        if (!state.WaterfallAvailable || !cw.TryReadSpectrum(bins))
            return;

        var floor = Ft4SpectrumAnalyzer.EstimateNoiseFloorDb(bins);
        if (double.IsNaN(_cwNoiseFloorDb))
            _cwNoiseFloorDb = floor;
        else
            _cwNoiseFloorDb = Ft4SpectrumAnalyzer.FollowNoiseFloor(_cwNoiseFloorDb, floor);

        var row = new RemoteLinkWaterfallRow
        {
            Seq = Interlocked.Increment(ref _cwWaterfallSeq),
            TimestampUtc = RemoteLinkProtocol.FormatUtc(DateTime.UtcNow),
            Bins = RemoteLinkWaterfallEncoder.Encode(bins, _cwNoiseFloorDb, RemoteLinkProtocol.CwWaterfallRangeDb)
        };
        lock (_cwWaterfallGate)
        {
            _cwWaterfall.Enqueue(row);
            while (_cwWaterfall.Count > RemoteLinkProtocol.WaterfallHistoryRows)
                _cwWaterfall.Dequeue();
        }

        Broadcast(RemoteLinkProtocol.Serialize(new RemoteLinkMessage
        {
            Type = RemoteLinkProtocol.Types.CwWaterfall,
            Replace = false,
            MinHz = RemoteLinkProtocol.CwWaterfallMinHz,
            MaxHz = RemoteLinkProtocol.CwWaterfallMaxHz,
            Columns = RemoteLinkProtocol.WaterfallColumns,
            Encoding = RemoteLinkProtocol.WaterfallEncoding,
            RangeDb = RemoteLinkProtocol.CwWaterfallRangeDb,
            Rows = [row]
        }), droppable: true);
    }

    private RemoteLinkMessage BuildCwWaterfallSnapshot()
    {
        List<RemoteLinkWaterfallRow> rows;
        lock (_cwWaterfallGate)
            rows = _cwWaterfall.ToList();
        return new RemoteLinkMessage
        {
            Type = RemoteLinkProtocol.Types.CwWaterfall,
            Replace = true,
            MinHz = RemoteLinkProtocol.CwWaterfallMinHz,
            MaxHz = RemoteLinkProtocol.CwWaterfallMaxHz,
            Columns = RemoteLinkProtocol.WaterfallColumns,
            Encoding = RemoteLinkProtocol.WaterfallEncoding,
            RangeDb = RemoteLinkProtocol.CwWaterfallRangeDb,
            Rows = rows
        };
    }

    private RemoteLinkMessage BuildTerminalWaterfallSnapshot()
    {
        List<RemoteLinkWaterfallRow> rows;
        lock (_terminalWaterfallGate)
            rows = _terminalWaterfall.ToList();
        return new RemoteLinkMessage
        {
            Type = RemoteLinkProtocol.Types.TerminalWaterfall,
            Replace = true,
            MinHz = RemoteLinkProtocol.TerminalWaterfallMinHz,
            MaxHz = RemoteLinkProtocol.TerminalWaterfallMaxHz,
            Columns = RemoteLinkProtocol.WaterfallColumns,
            Encoding = RemoteLinkProtocol.WaterfallEncoding,
            RangeDb = RemoteLinkProtocol.TerminalWaterfallRangeDb,
            Rows = rows
        };
    }

    private RemoteLinkMessage BuildWaterfallSnapshot()
    {
        List<RemoteLinkWaterfallRow> rows;
        lock (_waterfallGate)
            rows = _waterfall.ToList();
        return new RemoteLinkMessage
        {
            Type = RemoteLinkProtocol.Types.Waterfall,
            Replace = true,
            MinHz = RemoteLinkProtocol.WaterfallMinHz,
            MaxHz = RemoteLinkProtocol.WaterfallMaxHz,
            Columns = RemoteLinkProtocol.WaterfallColumns,
            Encoding = RemoteLinkProtocol.WaterfallEncoding,
            RangeDb = RemoteLinkProtocol.WaterfallRangeDb,
            Rows = rows
        };
    }

    private static void ReplyOk(ClientSession session, RemoteLinkMessage request) =>
        session.Enqueue(RemoteLinkProtocol.Serialize(RemoteLinkProtocol.Ok(request.RequestId, request.Type)), droppable: false);

    private static void ReplyError(ClientSession session, RemoteLinkMessage request, string code, string message) =>
        session.Enqueue(RemoteLinkProtocol.Serialize(RemoteLinkProtocol.Error(request.RequestId, request.Type, code, message)), droppable: false);

    private void NotifyStateChanged()
    {
        try
        {
            StateChanged?.Invoke();
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "Remote Link state listener failed");
        }
    }

    private static async Task<WebSocket?> AcceptWebSocketAsync(TcpClient tcp, CancellationToken cancellationToken)
    {
        var stream = tcp.GetStream();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(HandshakeTimeout);
        var header = await ReadHeadersAsync(stream, timeout.Token).ConfigureAwait(false);
        if (header is null)
            return null;

        var lines = header.Split("\r\n");
        var request = lines[0].Split(' ');
        if (request.Length < 2 || !request[0].Equals("GET", StringComparison.Ordinal))
            return null;
        var path = request[1];
        var query = path.IndexOf('?');
        if (query >= 0)
            path = path[..query];
        if (path is not "/" and not RemoteLinkProtocol.Path and not "/remote-link/")
            return null;

        string? key = null;
        foreach (var line in lines.Skip(1))
        {
            if (line.StartsWith("Sec-WebSocket-Key:", StringComparison.OrdinalIgnoreCase))
                key = line["Sec-WebSocket-Key:".Length..].Trim();
        }

        if (string.IsNullOrWhiteSpace(key))
            return null;

        var accept = Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
        var response = Encoding.ASCII.GetBytes(
            "HTTP/1.1 101 Switching Protocols\r\n" +
            "Connection: Upgrade\r\n" +
            "Upgrade: websocket\r\n" +
            $"Sec-WebSocket-Accept: {accept}\r\n\r\n");
        await stream.WriteAsync(response, timeout.Token).ConfigureAwait(false);
        await stream.FlushAsync(timeout.Token).ConfigureAwait(false);
        return WebSocket.CreateFromStream(stream, new WebSocketCreationOptions
        {
            IsServer = true,
            KeepAliveInterval = TimeSpan.FromSeconds(15)
        });
    }

    private static async Task<string?> ReadHeadersAsync(Stream stream, CancellationToken cancellationToken)
    {
        var buffer = new byte[4096];
        var length = 0;
        while (length < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(length, 1), cancellationToken).ConfigureAwait(false);
            if (read == 0)
                return null;
            length++;
            if (length >= 4
                && buffer[length - 4] == '\r'
                && buffer[length - 3] == '\n'
                && buffer[length - 2] == '\r'
                && buffer[length - 1] == '\n')
            {
                return Encoding.ASCII.GetString(buffer, 0, length);
            }
        }

        return null;
    }

    private sealed class ClientSession : IAsyncDisposable
    {
        private readonly object _queueGate = new();
        private readonly LinkedList<Outbound> _outbound = new();
        private readonly SemaphoreSlim _signal = new(0);
        private readonly CancellationTokenSource _cts = new();
        private Task? _writer;
        private int _closed;
        private const int QueueLimit = 48;

        public ClientSession(TcpClient tcp)
        {
            Tcp = tcp;
            Id = Guid.NewGuid().ToString("N");
        }

        public TcpClient Tcp { get; }
        public string Id { get; }
        public WebSocket? Socket { get; set; }
        public bool Authenticated { get; set; }
        public bool WantControl { get; set; }
        public bool Listening { get; set; }
        public string Name { get; set; } = "";
        public CancellationToken Token => _cts.Token;
        private readonly Queue<byte[]> _audio = new();
        private const int AudioQueueLimit = 15;

        public void StartWriter(CancellationToken token) =>
            _writer = Task.Run(() => WriteLoopAsync(token));

        public void Enqueue(string json, bool droppable, string? coalesce = null)
        {
            if (Volatile.Read(ref _closed) == 1)
                return;

            lock (_queueGate)
            {
                if (coalesce is not null)
                {
                    for (var node = _outbound.First; node is not null; node = node.Next)
                    {
                        if (node.Value.Coalesce == coalesce)
                        {
                            node.Value = new Outbound(json, coalesce, droppable);
                            return;
                        }
                    }
                }

                if (_outbound.Count >= QueueLimit)
                {
                    if (droppable)
                        return;
                    var drop = _outbound.First;
                    while (drop is not null && !drop.Value.Droppable)
                        drop = drop.Next;
                    if (drop is not null)
                        _outbound.Remove(drop);
                    else if (_outbound.First is not null)
                        _outbound.RemoveFirst();
                }

                _outbound.AddLast(new Outbound(json, coalesce, droppable));
            }

            try { _signal.Release(); }
            catch (ObjectDisposedException) { }
        }

        public Task SendNowAsync(string json)
        {
            Enqueue(json, droppable: false);
            return Task.CompletedTask;
        }

        public void EnqueueAudio(byte[] frame)
        {
            if (Volatile.Read(ref _closed) == 1)
                return;

            lock (_queueGate)
            {
                while (_audio.Count >= AudioQueueLimit)
                    _audio.Dequeue();
                _audio.Enqueue(frame);
            }

            try { _signal.Release(); }
            catch (ObjectDisposedException) { }
        }

        public async Task<string?> ReceiveTextAsync(CancellationToken cancellationToken)
        {
            var incoming = await ReceiveIncomingAsync(cancellationToken, allowBinary: false).ConfigureAwait(false);
            return incoming?.Text;
        }

        public async Task<IncomingMessage?> ReceiveIncomingAsync(CancellationToken cancellationToken, bool allowBinary)
        {
            var socket = Socket;
            if (socket is null)
                return null;

            var buffer = new byte[1024];
            using var message = new MemoryStream();
            WebSocketMessageType? type = null;
            while (true)
            {
                var result = await socket.ReceiveAsync(buffer, cancellationToken).ConfigureAwait(false);
                if (result.MessageType == WebSocketMessageType.Close)
                    return null;
                if (result.MessageType == WebSocketMessageType.Binary)
                {
                    if (!allowBinary)
                        return null;
                    type = WebSocketMessageType.Binary;
                }
                else if (result.MessageType != WebSocketMessageType.Text)
                {
                    return null;
                }
                else
                {
                    type = WebSocketMessageType.Text;
                }

                var limit = type == WebSocketMessageType.Binary
                    ? RemoteLinkProtocol.MaxClientBinaryBytes
                    : RemoteLinkProtocol.MaxClientMessageBytes;
                if (message.Length + result.Count > limit)
                    return null;
                message.Write(buffer, 0, result.Count);
                if (result.EndOfMessage)
                {
                    if (type == WebSocketMessageType.Binary)
                        return new IncomingMessage(null, message.ToArray());
                    return new IncomingMessage(Encoding.UTF8.GetString(message.GetBuffer(), 0, (int)message.Length), null);
                }
            }
        }

        public void Close()
        {
            if (Interlocked.Exchange(ref _closed, 1) == 1)
                return;
            try { _signal.Release(); }
            catch (ObjectDisposedException) { }
        }

        public async ValueTask DisposeAsync()
        {
            Close();
            if (_writer is not null)
            {
                try
                {
                    await _writer.WaitAsync(SocketCloseTimeout).ConfigureAwait(false);
                }
                catch
                {
                }
            }

            try { _cts.Cancel(); } catch { }

            var socket = Socket;
            if (socket is not null)
            {
                try
                {
                    if (socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
                    {
                        using var timeout = new CancellationTokenSource(SocketCloseTimeout);
                        await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", timeout.Token).ConfigureAwait(false);
                    }
                }
                catch
                {
                }
                socket.Dispose();
            }

            Tcp.Dispose();
            _cts.Dispose();
            _signal.Dispose();
        }

        private async Task WriteLoopAsync(CancellationToken token)
        {
            try
            {
                while (true)
                {
                    await _signal.WaitAsync(token).ConfigureAwait(false);
                    byte[]? audio = null;
                    Outbound? item = null;
                    lock (_queueGate)
                    {
                        if (_audio.Count > 0)
                            audio = _audio.Dequeue();
                        else if (_outbound.First is not null)
                        {
                            item = _outbound.First.Value;
                            _outbound.RemoveFirst();
                        }
                        else
                        {
                            if (Volatile.Read(ref _closed) == 1)
                                return;
                            continue;
                        }
                    }

                    var socket = Socket;
                    if (socket is null || socket.State != WebSocketState.Open)
                        return;
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                    timeout.CancelAfter(SocketCloseTimeout);
                    if (audio is not null)
                        await socket.SendAsync(audio, WebSocketMessageType.Binary, true, timeout.Token).ConfigureAwait(false);
                    else if (item is { } jsonItem)
                    {
                        var bytes = Encoding.UTF8.GetBytes(jsonItem.Json);
                        await socket.SendAsync(bytes, WebSocketMessageType.Text, true, timeout.Token).ConfigureAwait(false);
                    }
                    if (Volatile.Read(ref _closed) == 1)
                    {
                        lock (_queueGate)
                        {
                            if (_outbound.Count == 0)
                                return;
                        }
                    }
                }
            }
            catch
            {
                Close();
            }
        }

        private readonly record struct Outbound(string Json, string? Coalesce, bool Droppable);
    }

    private sealed record IncomingMessage(string? Text, byte[]? Binary);
}
