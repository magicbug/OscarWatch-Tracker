using Avalonia.Threading;
using OscarWatch.Core.Ft4;
using OscarWatch.Core.RemoteLink;
using OscarWatch.Core.Services;
using OscarWatch.Services;
using OscarWatch.ViewModels;

namespace OscarWatch.RemoteLink;

/// <summary>Adapts the existing FT4 modem and console for Remote Link.</summary>
public sealed class RemoteFt4Console : IRemoteFt4Console
{
    private readonly Ft4ViewModel _ft4;
    private readonly LiveTrackerSnapshotProvider _snapshot;
    private readonly ILiveTrackingService _tracking;
    private readonly FrequencyOverlayViewModel _frequencies;
    private readonly Func<IRemoteStationSelector?> _selector;
    private readonly Ft4CallAlert _callAlert = new();
    private readonly HashSet<string> _seenDecodeIds = new(StringComparer.Ordinal);
    private string? _alertPartner;
    private bool _alertsPrimed;

    public RemoteFt4Console(
        Ft4ViewModel ft4,
        LiveTrackerSnapshotProvider snapshot,
        ILiveTrackingService tracking,
        FrequencyOverlayViewModel frequencies,
        Func<IRemoteStationSelector?>? selector = null)
    {
        _ft4 = ft4;
        _snapshot = snapshot;
        _tracking = tracking;
        _frequencies = frequencies;
        _selector = selector ?? (() => null);
    }

    public RemoteLinkStationState ReadStation() => OnUi(ReadStationOnUi);

    public RemoteLinkModemState ReadModem() => OnUi(ReadModemOnUi);

    public IReadOnlyList<RemoteLinkDecode> ReadDecodes() => OnUi(() =>
    {
        var modem = _ft4.RemoteModem;
        var call = modem.OperatingIdentity().Callsign;
        var messages = modem.Decodes.ToArray();
        var mapped = RemoteLinkDecodeId.Map(messages, call);
        for (var i = 0; i < mapped.Count; i++)
            mapped[i].Highlight = HighlightName(_ft4.RemoteHighlight(messages[i]));
        return mapped;
    });

    private static string HighlightName(Ft4DecodeHighlightKind kind) => kind switch
    {
        Ft4DecodeHighlightKind.CallingMe => "callingMe",
        Ft4DecodeHighlightKind.Replying => "replying",
        Ft4DecodeHighlightKind.Cq => "cq",
        Ft4DecodeHighlightKind.NewCall => "newCall",
        Ft4DecodeHighlightKind.NewGrid => "newGrid",
        Ft4DecodeHighlightKind.PounceTarget => "pounceTarget",
        _ => "none"
    };

    public bool TryReadSpectrum(Span<float> binsDb)
    {
        // Copy into a local array because Span cannot cross the UI dispatcher.
        var copy = new float[binsDb.Length];
        var ok = OnUi(() => _ft4.RemoteModem.TryBuildSpectrum(copy));
        if (!ok)
            return false;
        copy.CopyTo(binsDb);
        return true;
    }

    public RemoteLinkResult StartSession() => OnUi(() =>
    {
        _ft4.RemoteStartSession();
        if (_ft4.RemoteModem.IsRunning)
            return RemoteLinkResult.Ok();
        var status = _ft4.RemoteStatus;
        return RemoteLinkResult.Fail(
            RemoteLinkProtocol.Errors.ModemUnavailable,
            string.IsNullOrWhiteSpace(status) ? "The FT4/FT8 modem could not start." : status);
    });

    public RemoteLinkResult StopSession() => OnUi(() =>
    {
        if (_ft4.RemoteWindowOpen)
        {
            return RemoteLinkResult.Fail(
                RemoteLinkProtocol.Errors.DesktopWindowOpen,
                "The desktop FT4 window is open.");
        }

        _ = _ft4.RemoteStopSessionAsync();
        return RemoteLinkResult.Ok();
    });

    public RemoteLinkResult SetRxHz(double hz) => OnUi(() =>
    {
        if (!RemoteLinkProtocol.IsAudioHz(hz))
            return InvalidHz();
        _ft4.RxAudioHz = hz;
        return RemoteLinkResult.Ok();
    });

    public RemoteLinkResult SetTxHz(double hz) => OnUi(() =>
    {
        if (!RemoteLinkProtocol.IsAudioHz(hz))
            return InvalidHz();
        _ft4.TxAudioHz = hz;
        return RemoteLinkResult.Ok();
    });

    public RemoteLinkResult SetHoldTx(bool enabled) => OnUi(() =>
    {
        _ft4.HoldTxFrequency = enabled;
        return RemoteLinkResult.Ok();
    });

    public RemoteLinkResult Answer(string decodeId) => OnUi(() =>
    {
        var modem = _ft4.RemoteModem;
        if (!modem.IsRunning)
            return Stopped();
        if (!RemoteLinkDecodeId.TryFind(modem.Decodes.ToArray(), decodeId, out var decode))
        {
            return RemoteLinkResult.Fail(
                RemoteLinkProtocol.Errors.DecodeNotFound,
                "That decode is no longer in the list.");
        }

        if (decode.IsTransmitted || decode.IsOwnEcho || decode.IsRejected)
        {
            return RemoteLinkResult.Fail(
                RemoteLinkProtocol.Errors.InvalidArgument,
                "That decode cannot be answered.");
        }

        _ft4.RemoteAnswer(decode);
        if (modem.Sequencer?.TransmitEnabled == true)
            return RemoteLinkResult.Ok();
        return RemoteLinkResult.Fail(
            RemoteLinkProtocol.Errors.Blocked,
            string.IsNullOrWhiteSpace(modem.Status) ? "The answer was not accepted." : modem.Status);
    });

    public RemoteLinkResult Cq(bool? evenSlot) => OnUi(() =>
    {
        var modem = _ft4.RemoteModem;
        if (!modem.IsRunning)
            return Stopped();
        if (evenSlot is bool even)
            _ft4.PreferEvenSlot = even;
        _ft4.RemoteStartCq();
        if (modem.Sequencer?.TransmitEnabled == true)
            return RemoteLinkResult.Ok();
        return RemoteLinkResult.Fail(
            RemoteLinkProtocol.Errors.Blocked,
            string.IsNullOrWhiteSpace(modem.Status) ? "CQ was not accepted." : modem.Status);
    });

    public RemoteLinkResult EnableTx(bool enabled) => OnUi(() =>
    {
        var modem = _ft4.RemoteModem;
        if (!enabled)
        {
            _ft4.RemoteHaltTx();
            return RemoteLinkResult.Ok();
        }

        if (!modem.IsRunning)
            return Stopped();
        if (modem.IsTuning)
            return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.Busy, "Tune is on.");

        _ft4.RemoteEnableTx();
        if (modem.Sequencer?.TransmitEnabled == true)
            return RemoteLinkResult.Ok();
        return RemoteLinkResult.Fail(
            RemoteLinkProtocol.Errors.Blocked,
            string.IsNullOrWhiteSpace(modem.Status) ? "Transmit was not enabled." : modem.Status);
    });

    public RemoteLinkResult Halt() => OnUi(() =>
    {
        _ft4.RemoteHaltTx();
        return RemoteLinkResult.Ok();
    });

    public RemoteLinkResult SetEvenSlot(bool evenSlot) => OnUi(() =>
    {
        _ft4.PreferEvenSlot = evenSlot;
        return RemoteLinkResult.Ok();
    });

    public RemoteLinkResult SetAutoReply(bool enabled) => OnUi(() =>
    {
        _ft4.AutoReply = enabled;
        return RemoteLinkResult.Ok();
    });

    public RemoteLinkResult ClearDecodes() => OnUi(() =>
    {
        _ft4.RemoteClearDecodes();
        return RemoteLinkResult.Ok();
    });

    public void HoldRemoteSession() => OnUi(() =>
    {
        _ft4.HoldRemoteSession();
        return true;
    });

    public void ReleaseRemoteSession(bool haltRemoteTransmit) => OnUi(() =>
    {
        _ = _ft4.ReleaseRemoteSessionAsync(haltRemoteTransmit);
        return true;
    });

    public IReadOnlyList<RemoteLinkSatellite> ReadSatellites() => OnUi(() =>
    {
        var selector = _selector();
        if (selector is not null)
            return selector.ListSatellites();

        var focused = _snapshot.FocusedNoradId ?? _tracking.FocusedNoradId ?? "";
        return _tracking.GetSnapshot()
            .Select(track => new RemoteLinkSatellite
            {
                NoradId = track.NoradId,
                Name = track.Name,
                AzimuthDeg = track.LookAngles?.AzimuthDeg,
                ElevationDeg = track.LookAngles?.ElevationDeg,
                Focused = string.Equals(track.NoradId, focused, StringComparison.Ordinal)
            })
            .ToList();
    });

    public RemoteLinkResult SelectSatellite(string noradId) => OnUi(() =>
    {
        var selector = _selector();
        if (selector is null)
            return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.Busy, "Satellite selection is not available.");
        var id = (noradId ?? "").Trim();
        if (id.Length == 0)
            return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.InvalidArgument, "noradId is required.");
        if (!selector.ListSatellites().Any(s => string.Equals(s.NoradId, id, StringComparison.Ordinal)))
            return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.SatelliteNotFound, "That satellite is not in the tracked list.");

        _ft4.RemoteHaltForStationChange();
        if (!selector.TryFocusSatellite(id))
            return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.SatelliteNotFound, "That satellite could not be selected.");
        return RemoteLinkResult.Ok();
    });

    public IReadOnlyList<RemoteLinkTransponder> ReadTransponders() => OnUi(ReadTranspondersOnUi);

    public RemoteLinkResult SelectTransponder(string transponderId) => OnUi(() =>
    {
        var id = (transponderId ?? "").Trim();
        if (id.Length == 0)
            return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.InvalidArgument, "transponderId is required.");
        var modes = _frequencies.AvailableModes;
        for (var i = 0; i < modes.Count; i++)
        {
            if (!string.Equals(TransponderId(modes, i), id, StringComparison.Ordinal))
                continue;
            _ft4.RemoteHaltForStationChange();
            _frequencies.SelectedMode = modes[i];
            return RemoteLinkResult.Ok();
        }

        return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.TransponderNotFound, "That transponder is not on the focused satellite.");
    });

    public RemoteLinkResult SetCqModifier(string modifier) => OnUi(() =>
        _ft4.RemoteSetCqModifier(modifier)
            ? RemoteLinkResult.Ok()
            : RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.InvalidArgument, "The CQ modifier must be up to 4 letters or 3 digits."));

    public RemoteLinkResult SendReport() => OnUi(() =>
    {
        if (!_ft4.RemoteModem.IsRunning)
            return Stopped();
        return _ft4.RemoteSendReport()
            ? RemoteLinkResult.Ok()
            : RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.Blocked, "There is no station to send a report to.");
    });

    public RemoteLinkResult Send73() => OnUi(() =>
    {
        if (!_ft4.RemoteModem.IsRunning)
            return Stopped();
        return _ft4.RemoteSend73()
            ? RemoteLinkResult.Ok()
            : RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.Blocked, "There is no station to send 73 to.");
    });

    public RemoteLinkResult Pounce(string target) => OnUi(() =>
    {
        if (!Ft4PounceTarget.TryParse(target, out var parsed))
            return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.InvalidArgument, "Pounce needs a callsign or a grid.");
        _ft4.ArmPounce(parsed);
        return RemoteLinkResult.Ok();
    });

    public RemoteLinkResult CancelPounce() => OnUi(() =>
    {
        _ft4.RemoteCancelPounce();
        return RemoteLinkResult.Ok();
    });

    public RemoteLinkResult Tune(bool enabled) => OnUi(() =>
    {
        if (enabled && !_ft4.RemoteModem.IsRunning)
            return Stopped();
        _ft4.RemoteTune(enabled);
        if (_ft4.RemoteModem.IsTuning == enabled)
            return RemoteLinkResult.Ok();
        return RemoteLinkResult.Fail(
            RemoteLinkProtocol.Errors.Blocked,
            string.IsNullOrWhiteSpace(_ft4.RemoteModem.Status) ? "Tune was not accepted." : _ft4.RemoteModem.Status);
    });

    public RemoteLinkResult SetTxMessage(string text) => OnUi(() =>
    {
        _ft4.RemoteSetTxMessage(text);
        return RemoteLinkResult.Ok();
    });

    public RemoteLinkResult SetSkipRrr(bool enabled) => OnUi(() =>
    {
        _ft4.SkipRrr = enabled;
        return RemoteLinkResult.Ok();
    });

    public RemoteLinkResult LogQso()
    {
        Task<bool>? pending = null;
        var theirCall = "";
        var started = OnUi(() =>
        {
            if (!_ft4.CanLogRemote)
                return false;
            theirCall = _ft4.RemoteModem.Sequencer?.TheirCall ?? "";
            pending = _ft4.RemoteLogQsoAsync();
            return true;
        });
        if (!started || pending is null)
            return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.Blocked, "There is no contact to log.");

        bool logged;
        try
        {
            // The log continues on the UI thread, so wait here only when this is not the UI thread.
            if (Dispatcher.UIThread.CheckAccess())
                return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.Busy, "The contact could not be logged.");
            logged = pending.Wait(TimeSpan.FromSeconds(10)) && pending.Result;
        }
        catch (Exception)
        {
            logged = false;
        }

        if (!logged)
        {
            var status = OnUi(() => _ft4.RemoteStatus);
            return RemoteLinkResult.Fail(
                RemoteLinkProtocol.Errors.LogFailed,
                string.IsNullOrWhiteSpace(status) ? "The contact was not logged." : status);
        }

        var loggedCall = OnUi(() => _ft4.RemoteModem.LastLoggedCall);
        return new RemoteLinkResult(true, LoggedCall: string.IsNullOrWhiteSpace(loggedCall) ? theirCall : loggedCall);
    }

    public RemoteLinkResult SetPassScheduled(string noradId, DateTime? aosUtc, bool scheduled) => OnUi(() =>
    {
        var selector = _selector();
        if (selector is null)
            return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.Busy, "Pass scheduling is not available.");
        var id = (noradId ?? "").Trim();
        if (id.Length == 0)
            return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.InvalidArgument, "noradId is required.");

        return selector.TrySetPassScheduled(id, aosUtc, scheduled) switch
        {
            RemoteLinkScheduleResult.Ok => RemoteLinkResult.Ok(),
            RemoteLinkScheduleResult.SatelliteNotFound => RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.SatelliteNotFound, "That satellite is not in the tracked list."),
            RemoteLinkScheduleResult.NotSchedulable => RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.Blocked, "That pass cannot be scheduled."),
            _ => RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.PassNotFound, "That pass is not in the predicted passes.")
        };
    });

    public RemoteLinkResult SetStandby(bool enabled) => OnUi(() =>
    {
        var selector = _selector();
        if (selector is null)
            return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.Busy, "Standby is not available.");
        if (enabled)
            _ft4.RemoteHaltForStationChange();
        if (!selector.TrySetStandby(enabled))
            return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.Busy, "Standby could not be changed.");
        return RemoteLinkResult.Ok();
    });

    public RemoteLinkResult DecodeAgain() => OnUi(() =>
        _ft4.RemoteDecodeAgain()
            ? RemoteLinkResult.Ok()
            : RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.Blocked, "There is no slot to decode again."));

    public RemoteLinkResult SetBlockedCallsigns(IReadOnlyList<string> callsigns) => OnUi(() =>
    {
        var cleaned = new List<string>();
        foreach (var call in callsigns)
        {
            var normalized = Ft4BlockedCallsigns.Normalize(call);
            if (normalized is null)
                return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.InvalidArgument, "Each blocked entry must be a callsign.");
            if (!cleaned.Contains(normalized, StringComparer.OrdinalIgnoreCase))
                cleaned.Add(normalized);
        }

        if (cleaned.Count > Ft4BlockedCallsigns.MaxCount)
            return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.InvalidArgument, "Too many blocked callsigns.");
        _ft4.RemoteSetBlockedCallsigns(cleaned);
        return RemoteLinkResult.Ok();
    });

    public RemoteLinkResult SetTxLevel(double level) => OnUi(() =>
    {
        if (!double.IsFinite(level) || level < 0.05 || level > 1.0)
            return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.InvalidArgument, "TX level must be from 0.05 to 1.");
        _ft4.TxLevel = level;
        return RemoteLinkResult.Ok();
    });

    public RemoteLinkResult SetCallAlert(bool enabled) => OnUi(() =>
    {
        _ft4.CallAlertSoundEnabled = enabled;
        return RemoteLinkResult.Ok();
    });

    public IReadOnlyList<string> TakeCallAlerts() => OnUi(() =>
    {
        var modem = _ft4.RemoteModem;
        var messages = modem.Decodes.ToArray();
        var mapped = RemoteLinkDecodeId.Map(messages, modem.OperatingIdentity().Callsign);
        var mine = modem.OperatingIdentity().Callsign;
        var partner = modem.Sequencer?.TheirCall;
        var alerts = new List<string>();
        var current = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < mapped.Count; i++)
            current.Add(mapped[i].Id);

        if (!_alertsPrimed)
        {
            _seenDecodeIds.Clear();
            foreach (var id in current)
                _seenDecodeIds.Add(id);
            _alertPartner = partner;
            _alertsPrimed = true;
            return alerts;
        }

        _callAlert.NotePartnerChanged(_alertPartner, partner);
        _alertPartner = partner;
        for (var i = mapped.Count - 1; i >= 0; i--)
        {
            if (_seenDecodeIds.Contains(mapped[i].Id))
                continue;
            var message = messages[i];
            var age = DateTime.UtcNow - message.SlotUtc;
            if (age > Ft4CallAlert.RepeatQuietFor || age < TimeSpan.FromMinutes(-2))
                continue;
            if (_callAlert.ShouldPlay(message, mine, partner))
                alerts.Add(mapped[i].Id);
        }

        _seenDecodeIds.Clear();
        foreach (var id in current)
            _seenDecodeIds.Add(id);
        return alerts;
    });

    private List<RemoteLinkTransponder> ReadTranspondersOnUi()
    {
        var modes = _frequencies.AvailableModes;
        var list = new List<RemoteLinkTransponder>(modes.Count);
        for (var i = 0; i < modes.Count; i++)
        {
            var mode = modes[i];
            var ft4 = Ft4SlotGate.IsFt4Transponder(mode);
            var ft8 = Ft4SlotGate.IsFt8Transponder(mode);
            list.Add(new RemoteLinkTransponder
            {
                Id = TransponderId(modes, i),
                Type = mode.Type ?? "",
                Label = mode.DisplayLabel,
                Summary = mode.SummaryLine,
                UplinkHz = mode.UplinkKHz * 1000,
                DownlinkHz = mode.DownlinkKHz * 1000,
                UplinkMode = mode.UplinkMode ?? "",
                DownlinkMode = mode.DownlinkMode ?? "",
                Protocol = ft8 ? "FT8" : ft4 ? "FT4" : null,
                ModemEligible = ft4 || ft8,
                Selected = ReferenceEquals(mode, _frequencies.SelectedMode)
            });
        }

        return list;
    }

    private string SelectedTransponderId()
    {
        var modes = _frequencies.AvailableModes;
        var index = _frequencies.SelectedMode is null ? -1 : modes.IndexOf(_frequencies.SelectedMode);
        return index < 0 ? "" : TransponderId(modes, index);
    }

    private static string TransponderId(IList<OscarWatch.Core.Models.SatelliteTransponderMode> modes, int index)
    {
        var mode = modes[index];
        return string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"{index}:{mode.Type}:{mode.DownlinkKHz:0.###}:{mode.UplinkKHz:0.###}:{mode.DownlinkMode}:{mode.UplinkMode}");
    }

    private RemoteLinkStationState ReadStationOnUi()
    {
        var snap = _snapshot.GetCurrent();
        var norad = _snapshot.FocusedNoradId ?? _tracking.FocusedNoradId ?? "";
        double? azimuth = null;
        double? elevation = snap.ElevationDeg;
        if (!string.IsNullOrWhiteSpace(norad))
        {
            var track = _tracking.GetSnapshot().FirstOrDefault(s =>
                string.Equals(s.NoradId, norad, StringComparison.Ordinal));
            if (track?.LookAngles is { } look)
            {
                azimuth = look.AzimuthDeg;
                elevation ??= look.ElevationDeg;
            }
        }

        var mode = _frequencies.SelectedMode;
        var health = _selector()?.ReadHealth() ?? new RemoteLinkStationHealth();
        bool audio;
        try
        {
            audio = _ft4.RemoteModem.IsAudioReady;
        }
        catch
        {
            audio = false;
        }

        return new RemoteLinkStationState
        {
            SatelliteName = snap.SatelliteName ?? "",
            NoradId = norad,
            ModeType = snap.ModeType ?? mode?.Type ?? "",
            UplinkHz = snap.UplinkHz,
            DownlinkHz = snap.DownlinkHz,
            UplinkMode = snap.Mode ?? "",
            DownlinkMode = snap.ModeRx ?? "",
            UplinkBand = snap.Band ?? "",
            DownlinkBand = snap.BandRx ?? "",
            AzimuthDeg = azimuth,
            ElevationDeg = elevation,
            RangeRateKmPerSec = snap.RangeRateKmPerSec,
            Standby = snap.IsStandby,
            ModemEligible = Ft4SlotGate.IsModemTransponder(mode),
            TransponderId = mode is null ? "" : SelectedTransponderId(),
            RigEnabled = health.RigEnabled,
            RigConnected = health.RigConnected,
            CatPaused = health.CatPaused,
            RotatorEnabled = health.RotatorEnabled,
            RotatorConnected = health.RotatorConnected,
            AudioAvailable = audio
        };
    }

    private RemoteLinkModemState ReadModemOnUi()
    {
        var modem = _ft4.RemoteModem;
        var profile = modem.IsRunning
            ? modem.Profile
            : Ft4ProtocolProfile.For(_frequencies.SelectedMode);
        var now = Ft4Clock.UtcNow;
        var slotStart = Ft4SlotClock.SlotStartUtc(now, profile.SlotSeconds);
        var seq = modem.Sequencer;
        var identity = modem.OperatingIdentity();
        var phase = seq?.Phase switch
        {
            Ft4QsoPhase.CallingCq => "callingCq",
            Ft4QsoPhase.InQso => "inQso",
            Ft4QsoPhase.Finished => "finished",
            _ => "idle"
        };

        return new RemoteLinkModemState
        {
            Running = modem.IsRunning,
            Protocol = profile.IsFt4 ? "FT4" : "FT8",
            SlotSeconds = profile.SlotSeconds,
            BurstSeconds = profile.BurstSeconds,
            EarlyDecodeSeconds = profile.EarlyDecodeSeconds,
            SlotStartUtc = slotStart,
            SlotEven = Ft4SlotClock.IsEvenSlot(slotStart, profile.SlotSeconds),
            IsTxSlot = modem.IsLiveTransmitSlot(now),
            RxHz = _ft4.RxAudioHz,
            TxHz = _ft4.TxAudioHz,
            HoldTx = _ft4.HoldTxFrequency,
            PreferEvenSlot = _ft4.PreferEvenSlot,
            AutoReply = _ft4.AutoReply,
            Phase = phase,
            TxArmed = seq?.TransmitEnabled == true,
            Transmitting = modem.IsTransmissionActive && (seq?.TransmitEnabled == true || modem.IsTuning),
            Tuning = modem.IsTuning,
            TxMessage = seq?.CurrentTxMessage ?? _ft4.CurrentTxMessage ?? "",
            TheirCall = seq?.TheirCall ?? "",
            TheirGrid = seq?.TheirGrid ?? "",
            Status = string.IsNullOrWhiteSpace(modem.Status) ? _ft4.RemoteStatus : modem.Status,
            Callsign = identity.Callsign ?? "",
            Grid = identity.Grid ?? "",
            DesktopWindowOpen = _ft4.RemoteWindowOpen,
            CqModifier = _ft4.RemoteCqModifier,
            CqModifiers = Ft4ViewModel.RemoteCqModifierPresets,
            SkipRrr = _ft4.SkipRrr,
            PounceTarget = modem.PounceTarget?.Value ?? "",
            PounceArmed = _ft4.IsPounceArmed,
            TxLevel = _ft4.TxLevel,
            CallAlertSoundEnabled = _ft4.CallAlertSoundEnabled,
            BlockedCallsigns = _ft4.BlockedCallsigns.ToArray(),
            CanLog = _ft4.CanLogRemote,
            PttMethod = PttMethodName(modem.PttMethod),
            ManualPtt = ManualPttName(modem.ManualPrompt),
            LastLoggedCall = modem.LastLoggedCall ?? ""
        };
    }

    private static string PttMethodName(OscarWatch.Core.Hardware.PttMethod method) => method switch
    {
        OscarWatch.Core.Hardware.PttMethod.Cat => "cat",
        OscarWatch.Core.Hardware.PttMethod.CatPortHandshake => "catPortHandshake",
        OscarWatch.Core.Hardware.PttMethod.SeparateComPort => "separateComPort",
        OscarWatch.Core.Hardware.PttMethod.Manual => "manual",
        _ => "vox"
    };

    private static string ManualPttName(string? prompt) => prompt switch
    {
        "key" => "key",
        "unkey" => "unkey",
        _ => "none"
    };

    private static RemoteLinkResult InvalidHz() =>
        RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.InvalidArgument, "Audio frequency must be from 200 to 3000 Hz.");

    private static RemoteLinkResult Stopped() =>
        RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.ModemStopped, "The FT4/FT8 modem is stopped.");

    private static T OnUi<T>(Func<T> work)
    {
        if (Dispatcher.UIThread.CheckAccess())
            return work();
        return Dispatcher.UIThread.Invoke(work);
    }
}
