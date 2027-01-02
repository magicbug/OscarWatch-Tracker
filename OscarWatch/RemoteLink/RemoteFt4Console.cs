using System.Globalization;
using Avalonia.Threading;
using OscarWatch.Core.Display;
using OscarWatch.Core.Eme;
using OscarWatch.Core.Ft4;
using OscarWatch.Core.Models;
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
        Ft4DecodeHighlightKind.NewOnSatellite => "newOnSatellite",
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

    public RemoteLinkResult SetAutoPassTracking(bool enabled) => OnUi(() =>
    {
        var selector = _selector();
        if (selector is null)
            return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.Busy, "Auto tracking is not available.");
        if (!selector.TrySetAutoPassTracking(enabled))
            return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.Busy, "Auto tracking could not be changed.");
        return RemoteLinkResult.Ok();
    });

    public RemoteLinkResult SetAutoPassStar(string noradId, bool starred) => OnUi(() =>
    {
        var selector = _selector();
        if (selector is null)
            return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.Busy, "Auto tracking is not available.");
        var id = (noradId ?? "").Trim();
        if (id.Length == 0)
            return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.InvalidArgument, "noradId is required.");

        return selector.TrySetAutoPassStar(id, starred) switch
        {
            RemoteLinkStarResult.Ok => RemoteLinkResult.Ok(),
            RemoteLinkStarResult.SatelliteNotFound => RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.SatelliteNotFound, "That satellite is not in the tracked list."),
            _ => RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.Blocked, "That satellite cannot be starred for Auto tracking.")
        };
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

    public RemoteLinkFrequencyPanel ReadFrequency() => OnUi(ReadFrequencyOnUi);

    public RemoteLinkResult SetOperatingStyle(string style) => OnUi(() =>
    {
        if (!_frequencies.ShowOperatingStyleRow)
            return Unavailable("Voice and CW are not available for this transponder.");
        if (string.Equals(style, "voice", StringComparison.OrdinalIgnoreCase))
            _frequencies.SetCwUplink(false);
        else if (string.Equals(style, "cw", StringComparison.OrdinalIgnoreCase))
            _frequencies.SetCwUplink(true);
        else
            return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.InvalidArgument, "style must be voice or cw.");
        return RemoteLinkResult.Ok();
    });

    public RemoteLinkResult SetDopplerStrategy(string strategy) => OnUi(() =>
    {
        if (!_frequencies.ShowDopplerStrategyRow)
            return Unavailable("Doppler strategy is not available for this transponder.");
        var mapped = strategy?.Trim().ToLowerInvariant() switch
        {
            "full" => DopplerStrategy.Full,
            "tx" => DopplerStrategy.DownlinkOnly,
            "rx" or "iso" => DopplerStrategy.UplinkOnly,
            _ => (DopplerStrategy?)null
        };
        if (mapped is null)
            return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.InvalidArgument, "strategy must be full, tx or rx.");
        _frequencies.SetDopplerStrategy(mapped.Value);
        return RemoteLinkResult.Ok();
    });

    public RemoteLinkResult SetOffsetLeg(string leg) => OnUi(() =>
    {
        if (!TryOffsetLeg(leg, out var transmit))
            return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.InvalidArgument, "leg must be rx or tx.");
        if (_frequencies.IsMoonMode)
            _frequencies.Moon.IsTransmitOffsetSelected = transmit;
        else if (_frequencies.ShowOffsetLegToggle)
            _frequencies.IsTransmitOffsetSelected = transmit;
        else
            return Unavailable("The offset leg cannot be changed for this transponder.");
        return RemoteLinkResult.Ok();
    });

    public RemoteLinkResult SetOffset(string? leg, double offsetKHz) => OnUi(() =>
    {
        if (!double.IsFinite(offsetKHz))
            return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.InvalidArgument, "offsetKHz is required.");
        if (!TrySelectOffsetLeg(leg, out var error))
            return error;
        if (_frequencies.IsMoonMode)
            _frequencies.Moon.ActiveOffsetKHz = offsetKHz;
        else if (_frequencies.HasTransponderData)
            _frequencies.ActiveOffsetKHz = offsetKHz;
        else
            return Unavailable("There is no offset to set.");
        return RemoteLinkResult.Ok();
    });

    public RemoteLinkResult NudgeOffset(int deltaHz) => OnUi(() =>
    {
        if (deltaHz == 0)
            return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.InvalidArgument, "deltaHz is required.");
        if (_frequencies.IsMoonMode)
            _frequencies.Moon.ActiveOffsetKHz = _frequencies.Moon.ActiveOffsetKHz + deltaHz / 1000.0;
        else if (_frequencies.HasTransponderData)
            _frequencies.AdjustActiveOffsetHz(deltaHz);
        else
            return Unavailable("There is no offset to nudge.");
        return RemoteLinkResult.Ok();
    });

    public RemoteLinkResult StoreOffset() => OnUi(() =>
    {
        if (_frequencies.IsMoonMode)
            return Unavailable("Moon offsets are kept with the Moon band. There is no separate store.");
        if (!_frequencies.StoreOffsetCommand.CanExecute(null))
            return Unavailable("There is no offset to store.");
        _frequencies.StoreOffsetCommand.Execute(null);
        return RemoteLinkResult.Ok();
    });

    public RemoteLinkResult SelectCtcss(double toneHz) => OnUi(() =>
    {
        if (!_frequencies.ShowCtcssSelector)
            return Unavailable("This transponder has no CTCSS choice.");
        var tone = _frequencies.CtcssToneOptions.FirstOrDefault(option => Math.Abs(option.Hz - toneHz) < 0.05);
        if (tone is null)
            return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.InvalidArgument, "That CTCSS tone is not offered for this transponder.");
        _frequencies.SelectedCtcssTone = tone;
        return RemoteLinkResult.Ok();
    });

    public RemoteLinkResult SetPassbandVisible(bool visible) => OnUi(() =>
    {
        if (!_frequencies.HasTransponderData || _frequencies.PassbandState is null)
            return Unavailable("There is no passband diagram for this transponder.");
        _frequencies.ShowPassbandVisual = visible;
        return RemoteLinkResult.Ok();
    });

    public RemoteLinkResult NudgePassband(int deltaHz) => OnUi(() =>
    {
        if (!_frequencies.ShowPassbandTuneControls)
            return Unavailable("Passband tuning is not enabled.");
        if (deltaHz == 0)
            return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.InvalidArgument, "deltaHz is required.");
        _frequencies.NudgePassbandHz(deltaHz);
        return RemoteLinkResult.Ok();
    });

    public RemoteLinkResult TunePassband(double downlinkKHz) => OnUi(() =>
    {
        if (!_frequencies.ShowPassbandTuneControls)
            return Unavailable("Passband tuning is not enabled.");
        if (!double.IsFinite(downlinkKHz) || downlinkKHz <= 0)
            return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.InvalidArgument, "downlinkKHz is required.");
        _frequencies.TunePassbandToSatelliteDownlinkKHz(downlinkKHz);
        return RemoteLinkResult.Ok();
    });

    public RemoteLinkResult SetDualRadioSwap(bool swapped) => OnUi(() =>
    {
        if (!_frequencies.ShowDualRadioSwap)
            return Unavailable("Dual radio swap is not available.");
        if (_frequencies.DualRadioLegsSwapped != swapped)
            _frequencies.ToggleDualRadioSwapCommand.Execute(null);
        return _frequencies.DualRadioLegsSwapped == swapped
            ? RemoteLinkResult.Ok()
            : Unavailable("The dual radio legs could not be swapped.");
    });

    public RemoteLinkResult SetLeadTuningVisible(bool visible) => OnUi(() =>
    {
        if (!_frequencies.HasTransponderData || _frequencies.IsMoonMode)
            return Unavailable("Doppler lead tuning is not available.");
        _frequencies.ShowLeadTuningPanel = visible;
        return RemoteLinkResult.Ok();
    });

    public RemoteLinkResult SetLeadTuning(int? gainPercent, int? leadMs) => OnUi(() =>
    {
        if (!_frequencies.HasTransponderData || _frequencies.IsMoonMode)
            return Unavailable("Doppler lead tuning is not available.");
        if (gainPercent is null && leadMs is null)
            return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.InvalidArgument, "gainPercent or leadMs is required.");
        if (gainPercent is int gain)
        {
            if (gain is < 10 or > 100)
                return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.InvalidArgument, "gainPercent must be from 10 to 100.");
            _frequencies.ShowLeadTuningPanel = true;
            _frequencies.LiveLeadGainPercent = gain;
        }
        if (leadMs is int lead)
        {
            if (lead is < 0 or > 100)
                return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.InvalidArgument, "leadMs must be from 0 to 100.");
            _frequencies.ShowLeadTuningPanel = true;
            _frequencies.LiveLeadMs = lead;
        }
        return RemoteLinkResult.Ok();
    });

    public RemoteLinkResult ReportSatelliteStatus(string status)
    {
        var selector = OnUi(() => _selector());
        if (selector is null)
            return Unavailable("Satellite status reporting is not available.");
        var error = selector.ReportSatelliteStatusAsync(status).GetAwaiter().GetResult();
        return error is null
            ? RemoteLinkResult.Ok()
            : RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.Unavailable, error);
    }

    public RemoteLinkResult SetMoonMode(bool enabled) => OnUi(() =>
    {
        var selector = _selector();
        if (selector is null)
            return Unavailable("Moon tracking is not available.");
        if (enabled == _frequencies.IsMoonMode)
            return RemoteLinkResult.Ok();
        _ft4.RemoteHaltForStationChange();
        return selector.TrySetMoonMode(enabled)
            ? RemoteLinkResult.Ok()
            : Unavailable("Moon tracking could not be changed.");
    });

    public RemoteLinkResult SetMoonBand(string bandId) => OnUi(() =>
    {
        if (!_frequencies.IsMoonMode)
            return Unavailable("Moon tracking is not active.");
        var band = EmeBands.Find(bandId);
        if (band is null)
            return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.InvalidArgument, "That Moon band is not offered.");
        _frequencies.Moon.SelectedBand = band;
        return RemoteLinkResult.Ok();
    });

    public RemoteLinkResult SetMoonRadioMode(string radioMode) => OnUi(() =>
    {
        if (!_frequencies.IsMoonMode)
            return Unavailable("Moon tracking is not active.");
        var mode = (radioMode ?? "").Trim();
        if (string.Equals(mode, "data", StringComparison.OrdinalIgnoreCase))
            mode = EmeSettings.DataRadioMode;
        if (!EmeSettings.RadioModes.Any(item => string.Equals(item, mode, StringComparison.OrdinalIgnoreCase)))
            return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.InvalidArgument, "radioMode must be USB, CW, or DATA-USB.");
        _frequencies.Moon.SelectedRadioMode = EmeSettings.RadioModes.First(item =>
            string.Equals(item, mode, StringComparison.OrdinalIgnoreCase));
        return RemoteLinkResult.Ok();
    });

    public RemoteLinkResult SetMoonTab(string tab) => OnUi(() =>
    {
        if (!_frequencies.IsMoonMode)
            return Unavailable("Moon tracking is not active.");
        var match = EmeSettings.Tabs.FirstOrDefault(item => string.Equals(item, tab, StringComparison.OrdinalIgnoreCase));
        if (match is null)
            return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.InvalidArgument, "tab must be Now, Path, Polar, Moon, Plan, or Setup.");
        _frequencies.Moon.LargeDigits = false;
        _frequencies.Moon.SelectedTab = match;
        return RemoteLinkResult.Ok();
    });

    public RemoteLinkResult SetMoonSetup(string? frequencyText, string? locator, string? beamwidth, bool? circular) => OnUi(() =>
    {
        if (!_frequencies.IsMoonMode)
            return Unavailable("Moon tracking is not active.");
        if (frequencyText is null && locator is null && beamwidth is null && circular is null)
            return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.InvalidArgument, "A Moon setup field is required.");
        if (beamwidth is not null && !IsMoonBeamwidth(beamwidth))
            return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.InvalidArgument, "beamwidth must be greater than 0 and at most 180, or empty.");
        if (frequencyText is not null)
            _frequencies.Moon.FrequencyText = frequencyText;
        if (locator is not null)
            _frequencies.Moon.DxLocatorText = locator;
        if (beamwidth is not null)
            _frequencies.Moon.BeamwidthText = beamwidth;
        if (circular is bool value)
            _frequencies.Moon.IsCircular = value;
        if (!string.IsNullOrWhiteSpace(_frequencies.Moon.FrequencyError))
            return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.InvalidArgument, _frequencies.Moon.FrequencyError);
        if (!string.IsNullOrWhiteSpace(_frequencies.Moon.DxLocatorError))
            return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.InvalidArgument, _frequencies.Moon.DxLocatorError);
        return RemoteLinkResult.Ok();
    });

    public RemoteLinkResult SetMoonLargeDigits(bool enabled) => OnUi(() =>
    {
        if (!_frequencies.IsMoonMode)
            return Unavailable("Moon tracking is not active.");
        _frequencies.Moon.LargeDigits = enabled;
        return RemoteLinkResult.Ok();
    });

    public RemoteLinkResult SetPtt(bool keyed) => OnUi(() =>
    {
        var selector = _selector();
        if (selector is null)
            return Unavailable("PTT is not available.");
        return selector.TrySetFrequencyPanelPtt(keyed) switch
        {
            RemoteLinkPttResult.Ok => RemoteLinkResult.Ok(),
            RemoteLinkPttResult.Blocked => RemoteLinkResult.Fail(
                RemoteLinkProtocol.Errors.Blocked,
                "PTT is unavailable while FT4/FT8, Terminal, or CW is transmitting."),
            _ => Unavailable("Frequency panel PTT is not available.")
        };
    });

    public void ReleasePanelPtt() => OnUi(() =>
    {
        _selector()?.ReleaseFrequencyPanelPtt();
        return true;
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
        var selector = _selector();
        var health = selector?.ReadHealth() ?? new RemoteLinkStationHealth();
        var autoPass = selector?.ReadAutoPass() ?? new RemoteLinkAutoPassState();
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
            AutoPassTracking = autoPass.Enabled,
            AutoPassHold = autoPass.Hold,
            AutoPassHoldNoradId = autoPass.HoldNoradId,
            ModemEligible = Ft4SlotGate.IsFt4OperatingMode(mode),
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

    private RemoteLinkFrequencyPanel ReadFrequencyOnUi()
    {
        var moon = _frequencies.IsMoonMode;
        var panel = new RemoteLinkFrequencyPanel
        {
            MoonMode = moon,
            SatelliteName = moon ? "Moon" : _frequencies.SatelliteName,
            EmptyStateMessage = _frequencies.EmptyStateMessage,
            HasTransponderData = _frequencies.HasTransponderData,
            BeaconOnly = _frequencies.IsBeaconOnly,
            Notice = _frequencies.ShowSatelliteNotice ? _frequencies.SatelliteNoticeText : "",
            ShowCommunityStatus = _frequencies.ShowCommunityStatus,
            CommunityStatus = _frequencies.CommunityStatusText,
            CommunityStatusKind = CommunityKind(_frequencies.CommunityStatusKind),
            CommunityStatusStale = _frequencies.IsCommunityStatusStale,
            CanReportStatus = _frequencies.CanReportSatelliteStatus,
            ShowOperatingStyle = _frequencies.ShowOperatingStyleRow,
            OperatingStyle = !_frequencies.ShowOperatingStyleRow ? "" : _frequencies.IsCwUplink ? "cw" : "voice",
            SatelliteTransmitText = _frequencies.SatelliteTransmitText,
            SatelliteReceiveText = _frequencies.SatelliteReceiveText,
            RadioTransmitText = _frequencies.RadioTransmitText,
            RadioReceiveText = _frequencies.RadioReceiveText,
            RadioReceiveKHz = _frequencies.RadioReceiveKHz,
            DopplerShiftText = _frequencies.DopplerShiftText,
            ShowDopplerStrategy = _frequencies.ShowDopplerStrategyRow,
            DopplerStrategy = StrategyName(_frequencies.DopplerStrategy),
            ShowDopplerLead = _frequencies.ShowDopplerLeadIndicator,
            DopplerLeadActive = _frequencies.IsDopplerLeadActive,
            ShowLeadTuning = _frequencies.ShowLeadTuningPanel,
            LeadGainPercent = _frequencies.LiveLeadGainPercent,
            LeadMs = _frequencies.LiveLeadMs,
            ShowCtcss = _frequencies.ShowCtcssRow,
            CtcssSelectable = _frequencies.ShowCtcssSelector,
            CtcssText = _frequencies.ShowCtcssSelector
                ? FormatTone(_frequencies.SelectedCtcssTone)
                : _frequencies.SelectedCtcssText,
            CtcssHz = _frequencies.SelectedCtcssTone?.Hz,
            CtcssHint = _frequencies.ShowCtcssHint ? _frequencies.CtcssHintText : "",
            CtcssTones = _frequencies.CtcssToneOptions.Select(tone => new RemoteLinkCtcssTone
            {
                Role = tone.Role,
                Label = tone.Label,
                Hz = tone.Hz,
                Selected = ReferenceEquals(tone, _frequencies.SelectedCtcssTone)
            }).ToList(),
            ShowDualRadioSwap = _frequencies.ShowDualRadioSwap,
            DualRadioSwapped = _frequencies.DualRadioLegsSwapped,
            UplinkRadioLabel = _frequencies.ShowDualRadioLegLabels ? _frequencies.UplinkRadioLabel : "",
            DownlinkRadioLabel = _frequencies.ShowDualRadioLegLabels ? _frequencies.DownlinkRadioLabel : "",
            ShowPassband = _frequencies.ShowPassbandIndicator,
            PassbandHidden = _frequencies.ShowPassbandReveal,
            PassbandTuneEnabled = _frequencies.ShowPassbandTuneControls,
            PassbandBadge = _frequencies.PassbandBadgeText,
            PassbandStatus = _frequencies.PassbandStatusText,
            PassbandZone = ZoneName(_frequencies.PassbandState?.Zone),
            PassbandDownlinkKHz = _frequencies.PassbandState?.SatelliteDownlinkKHz,
            PassbandUplinkKHz = _frequencies.PassbandState?.SatelliteUplinkKHz,
            PassbandDownlinkMinKHz = _frequencies.PassbandState?.DownlinkMinKHz,
            PassbandDownlinkMaxKHz = _frequencies.PassbandState?.DownlinkMaxKHz,
            PassbandUplinkMinKHz = _frequencies.PassbandState?.UplinkMinKHz,
            PassbandUplinkMaxKHz = _frequencies.PassbandState?.UplinkMaxKHz,
            PassbandInverting = _frequencies.PassbandState?.IsInverting,
            PassbandWidthKHz = _frequencies.PassbandState?.WidthKHz,
            PassbandMarkerPosition = _frequencies.PassbandState?.DownlinkMarkerPosition,
            PassbandGutterFraction = _frequencies.PassbandState is null ? null : PassbandIndicatorCalculator.GutterFraction,
            PassbandOffsetFromCentreKHz = _frequencies.PassbandState?.OffsetFromCentreKHz,
            PassbandOutOfBandDeltaKHz = _frequencies.PassbandState?.OutOfBandDeltaKHz,
            PassbandSpots = _frequencies.PassbandState?.Spots.Select(spot => new RemoteLinkPassbandSpot
            {
                Label = spot.Label,
                DownlinkKHz = spot.DownlinkKHz,
                NormalizedPosition = spot.NormalizedPosition,
                SpanNormalized = spot.SpanNormalized,
                IsBeacon = spot.IsBeacon
            }).ToList(),
            PassbandDownlinkLeft = _frequencies.PassbandDownlinkLeftText,
            PassbandDownlinkCentre = _frequencies.PassbandDownlinkCentreText,
            PassbandDownlinkRight = _frequencies.PassbandDownlinkRightText,
            ShowPassbandUplinkScale = _frequencies.ShowPassbandUplinkScale,
            PassbandUplinkLeft = _frequencies.PassbandUplinkLeftText,
            PassbandUplinkCentre = _frequencies.PassbandUplinkCentreText,
            PassbandUplinkRight = _frequencies.PassbandUplinkRightText,
            ReceiveOffsetKHz = moon ? _frequencies.Moon.ReceiveOffsetKHz : _frequencies.ReceiveOffsetKHz,
            TransmitOffsetKHz = moon ? _frequencies.Moon.TransmitOffsetKHz : _frequencies.TransmitOffsetKHz,
            OffsetLeg = (moon ? _frequencies.Moon.IsTransmitOffsetSelected : _frequencies.IsTransmitOffsetSelected) ? "tx" : "rx",
            ShowOffsetLegToggle = moon || _frequencies.ShowOffsetLegToggle,
            OffsetHint = moon ? "" : _frequencies.OffsetAppliedHint,
            ShowPtt = _frequencies.CanUseRemotePtt,
            PttKeyed = _frequencies.IsPttKeyed,
            PttBlocked = _frequencies.PttBlocked,
            Moon = moon ? ReadMoonOnUi() : null
        };
        return panel;
    }

    private RemoteLinkMoonPanel ReadMoonOnUi()
    {
        var moon = _frequencies.Moon;
        return new RemoteLinkMoonPanel
        {
            BandId = moon.SelectedBand.Id,
            BandLabel = moon.SelectedBand.Label,
            Bands = moon.Bands.Select(band => new RemoteLinkMoonBand { Id = band.Id, Label = band.Label }).ToList(),
            RadioMode = moon.SelectedRadioMode,
            FrequencyText = moon.FrequencyText,
            FrequencyError = moon.FrequencyError,
            DxLocator = moon.DxLocatorText,
            DxLocatorError = moon.DxLocatorError,
            BeamwidthText = moon.BeamwidthText,
            Circular = moon.IsCircular,
            LargeDigits = moon.LargeDigits,
            Tab = moon.SelectedTab,
            MoonTransmitText = moon.MoonTransmitText,
            MoonReceiveText = moon.MoonReceiveText,
            RadioTransmitText = moon.RadioTransmitText,
            RadioReceiveText = moon.RadioReceiveText,
            OwnEchoText = moon.OwnEchoText,
            DxSignalText = moon.DxSignalText,
            ShowDxSignal = moon.ShowDxSignal,
            RadioHeld = moon.RadioHeld,
            RadioHeldText = moon.RadioHeldText,
            NowAzElText = moon.NowAzElText,
            ExtraLossValueText = moon.ExtraLossValueText,
            ExtraLossClassText = moon.ExtraLossClassText,
            ExtraLossLevel = moon.ExtraLossLevel,
            ShowSkyNoise = moon.ShowSkyNoiseNow,
            SkyNoiseText = moon.SkyNoiseNowText,
            SkyNoiseLevel = moon.SkyNoiseLevel,
            PolarisationLine1 = moon.PolarisationNowLine1,
            PolarisationLine2 = moon.ShowPolarisationNowLine2 ? moon.PolarisationNowLine2 : "",
            PathRows = Rows(moon.PathRows),
            PolarisationRows = Rows(moon.PolarisationRows),
            MoonRows = Rows(moon.MoonTabRows),
            PlanSummaryText = moon.PlanSummaryText,
            HomeWindows = Windows(moon.HomeWindows),
            DxWindows = Windows(moon.DxWindows),
            ReceiveOffsetKHz = moon.ReceiveOffsetKHz,
            TransmitOffsetKHz = moon.TransmitOffsetKHz,
            OffsetLeg = moon.IsTransmitOffsetSelected ? "tx" : "rx"
        };
    }

    private bool TrySelectOffsetLeg(string? leg, out RemoteLinkResult error)
    {
        error = RemoteLinkResult.Ok();
        if (string.IsNullOrWhiteSpace(leg))
            return true;
        if (!TryOffsetLeg(leg, out var transmit))
        {
            error = RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.InvalidArgument, "leg must be rx or tx.");
            return false;
        }

        if (_frequencies.IsMoonMode)
            _frequencies.Moon.IsTransmitOffsetSelected = transmit;
        else if (_frequencies.ShowOffsetLegToggle || !transmit)
            _frequencies.IsTransmitOffsetSelected = transmit;
        else
        {
            error = Unavailable("The offset leg cannot be changed for this transponder.");
            return false;
        }

        return true;
    }

    private static bool IsMoonBeamwidth(string beamwidth)
    {
        var text = beamwidth.Trim();
        if (text.Length == 0)
            return true;
        return (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var degrees)
                || double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out degrees))
            && degrees > 0
            && degrees <= 180;
    }

    private static bool TryOffsetLeg(string? leg, out bool transmit)
    {
        transmit = false;
        if (string.Equals(leg, "rx", StringComparison.OrdinalIgnoreCase))
            return true;
        if (string.Equals(leg, "tx", StringComparison.OrdinalIgnoreCase))
        {
            transmit = true;
            return true;
        }

        return false;
    }

    private static List<RemoteLinkMoonRow> Rows(IReadOnlyList<EarthViewStatusRow> rows) =>
        rows.Select(row => new RemoteLinkMoonRow { Label = row.Label ?? "", Value = row.Value }).ToList();

    private static List<RemoteLinkMoonWindow> Windows(IReadOnlyList<PassInfo> windows) =>
        windows.Select(window => new RemoteLinkMoonWindow
        {
            StartUtc = RemoteLinkProtocol.FormatUtc(window.AosUtc),
            EndUtc = RemoteLinkProtocol.FormatUtc(window.LosUtc)
        }).ToList();

    private static string FormatTone(CtcssToneOption? tone) =>
        tone is null ? "" : $"{tone.Label} {FrequencyDisplayFormat.FormatCtcssHz(tone.Hz)}";

    private static string StrategyName(DopplerStrategy strategy) => strategy switch
    {
        DopplerStrategy.DownlinkOnly => "tx",
        DopplerStrategy.UplinkOnly => "rx",
        _ => "full"
    };

    private static string ZoneName(PassbandZone? zone) => zone switch
    {
        PassbandZone.NearEdge => "nearEdge",
        PassbandZone.OutOfBand => "outOfBand",
        PassbandZone.InBand => "inBand",
        _ => ""
    };

    private static string CommunityKind(SatelliteCommunityStatusKind kind) => kind switch
    {
        SatelliteCommunityStatusKind.On => "on",
        SatelliteCommunityStatusKind.Off => "off",
        SatelliteCommunityStatusKind.TelemetryOnly => "telemetryOnly",
        _ => "unknown"
    };

    private static RemoteLinkResult Unavailable(string message) =>
        RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.Unavailable, message);

    private static T OnUi<T>(Func<T> work)
    {
        if (Dispatcher.UIThread.CheckAccess())
            return work();
        return Dispatcher.UIThread.Invoke(work);
    }
}
