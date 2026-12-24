using System.Globalization;
using Avalonia.Threading;
using OscarWatch.Core.Models;
using OscarWatch.Core.RemoteLink;
using OscarWatch.Core.Services;
using OscarWatch.Core.Terminal;
using OscarWatch.Core.Terminal.Uhm;
using OscarWatch.Services;
using OscarWatch.Terminal;
using OscarWatch.ViewModels;

namespace OscarWatch.RemoteLink;

/// <summary>Adapts OscarWatch Terminal for Remote Link.</summary>
public sealed class RemoteTerminalConsole : IRemoteTerminalConsole
{
    private static readonly TimeSpan PositionCooldown = TerminalViewModel.PositionCooldown;

    private readonly ISettingsService _settings;
    private readonly ILiveTrackerSnapshotProvider _tracker;
    private readonly FrequencyOverlayViewModel _frequencies;
    private readonly TerminalService _service;
    private DateTime _positionCooldownUntilUtc = DateTime.MinValue;
    private string _lastSendResult = "";
    private string _lastSendFailure = "";
    private CancellationTokenSource? _sendCts;

    public RemoteTerminalConsole(
        ISettingsService settings,
        ILiveTrackerSnapshotProvider tracker,
        FrequencyOverlayViewModel frequencies,
        TerminalService service)
    {
        _settings = settings;
        _tracker = tracker;
        _frequencies = frequencies;
        _service = service;
    }

    public void HoldRemoteSession() => _service.HoldRemoteSession();

    public void ReleaseRemoteSession(bool haltRemoteTransmit)
    {
        CancelRemoteSend();
        _ = _service.ReleaseRemoteSessionAsync(haltRemoteTransmit);
    }

    public void RefreshProfile() => OnUi(() =>
    {
        var norad = _tracker.FocusedNoradId;
        var snapshot = _tracker.GetCurrent();
        var name = string.IsNullOrWhiteSpace(snapshot.SatelliteName) ? _frequencies.SatelliteName : snapshot.SatelliteName;
        var modeTypes = _frequencies.AvailableModes.Select(m => m.Type ?? "").Append(snapshot.ModeType).ToList();
        var linkType = TerminalSatelliteProfiles.ClassifyLink(_frequencies.AvailableModes);
        var profile = TerminalSatelliteProfiles.Resolve(
            norad,
            name,
            modeTypes,
            _settings.Current.Terminal.SatelliteProfiles,
            linkType);
        _service.SetSatelliteContext(profile);
        return true;
    });

    public RemoteLinkTerminalState ReadState()
    {
        RefreshProfile();
        return OnUi(ReadStateOnUi);
    }

    public IReadOnlyList<RemoteLinkTerminalMessage> ReadMessages()
    {
        var log = _service.SnapshotLog();
        var take = Math.Min(log.Count, RemoteLinkProtocol.TerminalMessageSnapshotRows);
        return log.Skip(Math.Max(0, log.Count - take)).Select(ToMessage).ToList();
    }

    public IReadOnlyList<RemoteLinkTerminalStation> ReadStations() => OnUi(ReadStationsOnUi);

    public bool TryReadSpectrum(Span<float> binsDb)
    {
        var modem = _service.BuiltInModem;
        if (modem is null)
            return false;
        return modem.TryBuildSpectrum(binsDb, RemoteLinkProtocol.TerminalWaterfallMinHz, RemoteLinkProtocol.TerminalWaterfallMaxHz);
    }

    public RemoteLinkResult Connect()
    {
        RefreshProfile();
        if (_service.IsRunning)
            return RemoteLinkResult.Ok();
        _service.Start();
        return _service.IsRunning
            ? RemoteLinkResult.Ok()
            : RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.ModemUnavailable, "Terminal could not start.");
    }

    public async Task<RemoteLinkResult> DisconnectAsync()
    {
        if (_service.DesktopWindowOpen)
        {
            return RemoteLinkResult.Fail(
                RemoteLinkProtocol.Errors.DesktopWindowOpen,
                "The desktop Terminal window is open.");
        }

        CancelRemoteSend();
        await _service.StopAsync().ConfigureAwait(false);
        return RemoteLinkResult.Ok();
    }

    public async Task<RemoteLinkResult> SendAsync(string? to, string text, CancellationToken cancellationToken = default)
    {
        var body = (text ?? "").Trim();
        if (body.Length == 0)
            return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.InvalidArgument, "text is required.");
        if (body.Length > RemoteLinkProtocol.TerminalMessageMaxLength)
        {
            return RemoteLinkResult.Fail(
                RemoteLinkProtocol.Errors.InvalidArgument,
                "The message must be 67 characters or fewer.");
        }

        RefreshProfile();
        using var linked = LinkSend(cancellationToken);
        try
        {
            var result = await _service.SendAsync(NormaliseTo(to), body, linked.Token).ConfigureAwait(false);
            return Remember(result);
        }
        catch (OperationCanceledException)
        {
            return RememberHalted();
        }
    }

    public async Task<RemoteLinkResult> SendMacroAsync(int index, string? to, CancellationToken cancellationToken = default)
    {
        var macros = _settings.Current.Terminal.Macros;
        if (index < 0 || index >= macros.Count)
            return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.InvalidArgument, "index must be from 0 to 7.");

        var macro = macros[index];
        if (string.IsNullOrWhiteSpace(macro.Text))
            return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.InvalidArgument, $"F{index + 1} is empty.");

        if (string.Equals(macro.Text.Trim(), TerminalViewModel.PositionMacroToken, StringComparison.OrdinalIgnoreCase))
            return await SendPositionAsync(cancellationToken).ConfigureAwait(false);

        var destination = macro.SendsToCq ? TerminalMessageCodec.CqTo : (to ?? _service.CurrentToCall);
        var theirCall = IsBroadcast(destination) ? null : NormaliseTo(destination);
        var expanded = TerminalMessageCodec.ExpandMacro(macro.Text, _service.MyCall, _service.MyGrid, theirCall);
        return await SendAsync(destination, expanded, cancellationToken).ConfigureAwait(false);
    }

    public async Task<RemoteLinkResult> SendPositionAsync(CancellationToken cancellationToken = default)
    {
        var now = DateTime.UtcNow;
        if (now < _positionCooldownUntilUtc)
        {
            var wait = Math.Ceiling((_positionCooldownUntilUtc - now).TotalSeconds);
            return RemoteLinkResult.Fail(
                RemoteLinkProtocol.Errors.Busy,
                $"Wait {wait.ToString("0", CultureInfo.InvariantCulture)} s before sending position again.");
        }

        RefreshProfile();
        using var linked = LinkSend(cancellationToken);
        try
        {
            var (result, fix) = await _service.SendPositionAsync(DescribePosition, linked.Token).ConfigureAwait(false);
            if (result == TerminalSendResult.Sent && fix is not null)
                _positionCooldownUntilUtc = DateTime.UtcNow + PositionCooldown;
            return Remember(result);
        }
        catch (OperationCanceledException)
        {
            return RememberHalted();
        }
    }

    public async Task<RemoteLinkResult> LogCallAsync(string call)
    {
        var station = TerminalText.BaseCallsign(call);
        if (string.IsNullOrWhiteSpace(station) || !TerminalText.LooksLikeCallsign(station))
            return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.InvalidArgument, "call must be a callsign.");

        var record = await _service.LogCallAsync(station).ConfigureAwait(false);
        if (record is null)
            return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.LogFailed, $"The contact with {station} was not logged.");
        return new RemoteLinkResult(true, LoggedCall: station);
    }

    public RemoteLinkResult SetFormat(string format)
    {
        var parsed = format?.Trim().ToLowerInvariant() switch
        {
            "aprs" => TerminalMessageFormat.Aprs,
            "plain" => TerminalMessageFormat.PlainText,
            _ => (TerminalMessageFormat?)null
        };
        if (parsed is null)
            return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.InvalidArgument, "format must be aprs or plain.");

        return OnUi(() =>
        {
            RefreshProfile();
            var profile = _service.Profile;
            if (profile is null)
                return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.Unavailable, "No Terminal satellite profile is resolved.");
            if (profile.Format == parsed)
                return RemoteLinkResult.Ok();

            var overrides = _settings.Current.Terminal.SatelliteProfiles;
            var entry = overrides.FirstOrDefault(o => string.Equals(o.NoradId, profile.NoradId, StringComparison.Ordinal));
            if (entry is null)
            {
                entry = new TerminalSatelliteProfileSettings
                {
                    NoradId = profile.NoradId,
                    Name = profile.Name,
                    Path = profile.Path,
                    UhmName = profile.UhmName,
                    ModemHint = profile.ModemHint,
                    TxDelayMs = profile.TxDelayMs,
                };
                overrides.Add(entry);
            }

            entry.Format = parsed.Value;
            _settings.RequestSave();
            RefreshProfile();
            return RemoteLinkResult.Ok();
        });
    }

    public RemoteLinkResult SetTxDelay(int seconds)
    {
        if (seconds is < 0 or > 60)
            return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.InvalidArgument, "seconds must be from 0 to 60.");
        _settings.Current.Terminal.TxDelaySeconds = seconds;
        _settings.RequestSave();
        return RemoteLinkResult.Ok();
    }

    public RemoteLinkResult Halt()
    {
        CancelRemoteSend();
        _service.AbortTransmit();
        return RemoteLinkResult.Ok();
    }

    private RemoteLinkTerminalState ReadStateOnUi()
    {
        var terminal = _settings.Current.Terminal;
        terminal.Normalise();
        var profile = _service.Profile;
        var modem = _service.BuiltInModem;
        var connected = _service.TransportState == TerminalTransportState.Connected;
        var unsupported = _service.ProfileUnsupportedByBuiltIn;
        var belowHorizon = _service.BlockedBelowHorizon;
        var canTransmit = connected && !unsupported && !belowHorizon;
        var aprs = (profile?.Format ?? TerminalMessageFormat.Aprs) == TerminalMessageFormat.Aprs;
        var cooling = DateTime.UtcNow < _positionCooldownUntilUtc;
        var stats = _service.GetStatistics();
        var waterfallAvailable = modem is not null && connected;
        var macros = new List<RemoteLinkTerminalMacro>(TerminalSettings.MacroCount);
        for (var i = 0; i < terminal.Macros.Count && i < TerminalSettings.MacroCount; i++)
        {
            var macro = terminal.Macros[i];
            macros.Add(new RemoteLinkTerminalMacro
            {
                Index = i,
                Label = macro.Label ?? "",
                Text = macro.Text ?? "",
                SendsToCq = macro.SendsToCq
            });
        }

        return new RemoteLinkTerminalState
        {
            Running = _service.IsRunning,
            Connected = connected,
            Transport = terminal.Transport.ToString(),
            Modem = _service.ModemDescription ?? "",
            Status = _service.LastConnectionError ?? (connected ? "Connected" : _service.IsRunning ? "Connecting" : "Stopped"),
            Profile = profile is null ? "" : profile.Name,
            Format = aprs ? "aprs" : "plain",
            Path = profile?.Path ?? "",
            TxDelaySeconds = terminal.TxDelaySeconds,
            Callsign = _service.MyCall,
            Grid = _service.MyGrid,
            SatelliteName = profile?.Name ?? _tracker.GetCurrent().SatelliteName ?? "",
            BelowHorizon = belowHorizon,
            CanTransmit = canTransmit,
            CanSendPosition = canTransmit && aprs && profile is not null && _service.ResolvePosition() is not null && !cooling,
            DesktopWindowOpen = _service.DesktopWindowOpen,
            Transmitting = modem?.IsTransmitting == true,
            InputLevel = modem?.InputLevel ?? 0,
            Dcd = modem?.Dcd == true,
            DecodedFrames = modem?.DecodedFrames ?? 0,
            WaterfallAvailable = waterfallAvailable,
            LastSendResult = _lastSendResult,
            LastSendFailure = _lastSendFailure,
            UniqueCallsigns = stats.UniqueCallsigns,
            MyTx = stats.MyTx,
            MyRx = stats.MyRx,
            DigipeatSuccessPercent = stats.MyDigipeatSuccessPercent,
            Digipeated = stats.Digipeated,
            MedianDelaySeconds = stats.MedianDelaySeconds,
            Macros = macros
        };
    }

    private IReadOnlyList<RemoteLinkTerminalStation> ReadStationsOnUi()
    {
        var home = _settings.Current.GroundStation;
        return _service.GetStations().Select(s =>
        {
            double? distance = null;
            if (TerminalStationGeo.TryLocate(s.Position, s.Grid, out var lat, out var lon))
                distance = TerminalStationGeo.DistanceBearing(home.LatitudeDeg, home.LongitudeDeg, lat, lon).DistanceKm;

            return new RemoteLinkTerminalStation
            {
                Call = s.Call,
                Grid = s.Grid ?? "",
                State = s.State.ToString(),
                InQso = s.InQso,
                Logged = s.Logged,
                Uhm = s.Uhm.ToString(),
                CqCount = s.CqCount,
                TxCount = s.TxCount,
                LastHeardUtc = RemoteLinkProtocol.FormatUtc(s.LastHeardUtc),
                ElevationDeg = _service.ElevationFromGrid(s.Grid),
                DistanceKm = distance
            };
        }).ToList();
    }

    private RemoteLinkResult Remember(TerminalSendResult result)
    {
        if (result == TerminalSendResult.Sent)
        {
            _lastSendResult = "sent";
            _lastSendFailure = "";
            return RemoteLinkResult.Ok();
        }

        var failure = DescribeFailure(result);
        _lastSendResult = "failed";
        _lastSendFailure = failure.Message ?? "";
        return failure;
    }

    private RemoteLinkResult RememberHalted()
    {
        _lastSendResult = "failed";
        _lastSendFailure = "Terminal transmit halted.";
        return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.Busy, _lastSendFailure);
    }

    private RemoteLinkResult DescribeFailure(TerminalSendResult result)
    {
        return result switch
        {
            TerminalSendResult.NotConnected =>
                RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.ModemStopped, "The Terminal modem is stopped."),
            TerminalSendResult.NoCallsign =>
                RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.Unavailable, "Set a Terminal callsign before sending."),
            TerminalSendResult.InvalidDestination =>
                RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.InvalidArgument, "to is not a valid destination."),
            TerminalSendResult.EmptyMessage =>
                RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.InvalidArgument, "text is required."),
            TerminalSendResult.NotAprs =>
                RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.Blocked, "Position can be sent only in APRS format."),
            TerminalSendResult.NoPosition =>
                RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.Unavailable, "The station position is not known."),
            TerminalSendResult.BelowHorizon =>
                RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.Blocked, "The satellite is below the horizon."),
            TerminalSendResult.UnsupportedModem =>
                RemoteLinkResult.Fail(
                    RemoteLinkProtocol.Errors.Unavailable,
                    $"The built-in modem cannot work {_service.Profile?.Name ?? "this satellite"} ({_service.Profile?.ModemHint ?? "unsupported mode"})."),
            TerminalSendResult.ChannelBusy =>
                RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.Busy, "The channel stayed busy, so the frame was not sent."),
            TerminalSendResult.Watchdog =>
                RemoteLinkResult.Fail(
                    RemoteLinkProtocol.Errors.Busy,
                    $"The transmit watchdog dropped PTT after {_settings.Current.Terminal.BuiltIn.WatchdogSeconds} s."),
            TerminalSendResult.UplinkHoldFailed =>
                RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.Unavailable, "The radio did not move to the uplink before keying."),
            _ => RemoteLinkResult.Fail(
                RemoteLinkProtocol.Errors.Unavailable,
                string.IsNullOrWhiteSpace(_service.LastSendFailure) ? "The frame was not sent." : _service.LastSendFailure)
        };
    }

    private CancellationTokenSource LinkSend(CancellationToken cancellationToken)
    {
        var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Interlocked.Exchange(ref _sendCts, linked);
        return linked;
    }

    private void CancelRemoteSend()
    {
        try
        {
            _sendCts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private static RemoteLinkTerminalMessage ToMessage(TerminalLogEntry entry) => new()
    {
        Id = entry.Id,
        Utc = RemoteLinkProtocol.FormatUtc(entry.Utc),
        Kind = entry.Kind.ToString(),
        From = entry.From,
        To = entry.To,
        Text = entry.Text,
        DelaySec = entry.Delay?.TotalSeconds,
        Quality = entry.Quality,
        Monitor = entry.Monitor
    };

    private static string DescribePosition(TerminalPositionFix fix) =>
        $"Position {fix.Grid6}";

    private static string NormaliseTo(string? to) => (to ?? "").Trim().ToUpperInvariant();

    private static bool IsBroadcast(string? to)
    {
        var t = (to ?? "").Trim();
        return t.Length == 0
               || string.Equals(t, TerminalMessageCodec.CqTo, StringComparison.OrdinalIgnoreCase)
               || string.Equals(t, TerminalMessageCodec.AllTo, StringComparison.OrdinalIgnoreCase);
    }

    private static T OnUi<T>(Func<T> work)
    {
        if (Dispatcher.UIThread.CheckAccess())
            return work();
        return Dispatcher.UIThread.Invoke(work);
    }
}
