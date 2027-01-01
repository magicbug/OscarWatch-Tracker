using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace OscarWatch.Core.RemoteLink;

public static class RemoteLinkProtocol
{
    public const int Version = 1;
    public const string Path = "/remote-link";
    public const int MaxClientMessageBytes = 16 * 1024;
    public const int WaterfallColumns = 400;
    public const int WaterfallHistoryRows = 120;
    public const double WaterfallMinHz = 200;
    public const double WaterfallMaxHz = 3000;
    public const double WaterfallRangeDb = 40;
    public const string WaterfallEncoding = "u8-db-base64";
    public const double TerminalWaterfallMinHz = 300;
    public const double TerminalWaterfallMaxHz = 3000;
    public const double TerminalWaterfallRangeDb = 25;
    public const int TerminalMessageSnapshotRows = 200;
    public const int TerminalMessageMaxLength = 67;
    public const double CwWaterfallMinHz = 0;
    public const double CwWaterfallMaxHz = 2000;
    public const double CwWaterfallRangeDb = 40;
    public const int CwTextMaxLength = 200;
    public const double MinAudioHz = 200;
    public const double MaxAudioHz = 3000;
    public const int VoiceSampleRateHz = 16000;
    public const int VoiceWideSampleRateHz = 24000;
    public const int VoiceFrameMs = 20;
    public const int VoiceFrameSamples = VoiceSampleRateHz * VoiceFrameMs / 1000;
    public const int MaxClientBinaryBytes = 16 + RemoteVoiceAudioFrame.MaxPacketBytes;
    public const int VoiceTxAudioTimeoutMs = 450;

    public static class Types
    {
        public const string Auth = "auth";
        public const string Ping = "ping";
        public const string Pong = "pong";
        public const string Hello = "hello";
        public const string Station = "station";
        public const string Modem = "modem";
        public const string Decode = "decode";
        public const string Waterfall = "waterfall";
        public const string Ok = "ok";
        public const string Error = "error";
        public const string ClaimControl = "claimControl";
        public const string StartSession = "startSession";
        public const string StopSession = "stopSession";
        public const string SetRxHz = "setRxHz";
        public const string SetTxHz = "setTxHz";
        public const string SetHoldTx = "setHoldTx";
        public const string Answer = "answer";
        public const string Cq = "cq";
        public const string EnableTx = "enableTx";
        public const string Halt = "halt";
        public const string SetEvenSlot = "setEvenSlot";
        public const string SetAutoReply = "setAutoReply";
        public const string ClearDecodes = "clearDecodes";
        public const string Audio = "audio";
        public const string Satellites = "satellites";
        public const string Transponders = "transponders";
        public const string CallAlert = "callAlert";
        public const string PassAlert = "passAlert";
        public const string SelectSatellite = "selectSatellite";
        public const string SelectTransponder = "selectTransponder";
        public const string SetCqModifier = "setCqModifier";
        public const string SendReport = "sendReport";
        public const string Send73 = "send73";
        public const string Pounce = "pounce";
        public const string CancelPounce = "cancelPounce";
        public const string Tune = "tune";
        public const string SetTxMessage = "setTxMessage";
        public const string SetSkipRrr = "setSkipRrr";
        public const string LogQso = "logQso";
        public const string DecodeAgain = "decodeAgain";
        public const string SetBlockedCallsigns = "setBlockedCallsigns";
        public const string SetTxLevel = "setTxLevel";
        public const string SetCallAlert = "setCallAlert";
        public const string SetPassScheduled = "setPassScheduled";
        public const string SetStandby = "setStandby";
        public const string SetAutoPassTracking = "setAutoPassTracking";
        public const string SetAutoPassStar = "setAutoPassStar";
        public const string Frequency = "frequency";
        public const string Terminal = "terminal";
        public const string TerminalMessage = "terminalMessage";
        public const string TerminalStations = "terminalStations";
        public const string TerminalWaterfall = "terminalWaterfall";
        public const string TerminalConnect = "terminalConnect";
        public const string TerminalDisconnect = "terminalDisconnect";
        public const string TerminalSend = "terminalSend";
        public const string TerminalSendMacro = "terminalSendMacro";
        public const string TerminalSendPosition = "terminalSendPosition";
        public const string TerminalLogCall = "terminalLogCall";
        public const string SetTerminalFormat = "setTerminalFormat";
        public const string SetTerminalTxDelay = "setTerminalTxDelay";
        public const string SetOperatingStyle = "setOperatingStyle";
        public const string SetDopplerStrategy = "setDopplerStrategy";
        public const string SetOffsetLeg = "setOffsetLeg";
        public const string SetOffset = "setOffset";
        public const string NudgeOffset = "nudgeOffset";
        public const string StoreOffset = "storeOffset";
        public const string SelectCtcss = "selectCtcss";
        public const string SetPassbandVisible = "setPassbandVisible";
        public const string NudgePassband = "nudgePassband";
        public const string TunePassband = "tunePassband";
        public const string SetDualRadioSwap = "setDualRadioSwap";
        public const string SetLeadTuningVisible = "setLeadTuningVisible";
        public const string SetLeadTuning = "setLeadTuning";
        public const string ReportSatelliteStatus = "reportSatelliteStatus";
        public const string SetMoonMode = "setMoonMode";
        public const string SetMoonBand = "setMoonBand";
        public const string SetMoonRadioMode = "setMoonRadioMode";
        public const string SetMoonTab = "setMoonTab";
        public const string SetMoonSetup = "setMoonSetup";
        public const string SetMoonLargeDigits = "setMoonLargeDigits";
        public const string SetPtt = "setPtt";
        public const string Cw = "cw";
        public const string CwCopy = "cwCopy";
        public const string CwWaterfall = "cwWaterfall";
        public const string CwStart = "cwStart";
        public const string CwStop = "cwStop";
        public const string CwClear = "cwClear";
        public const string CwTune = "cwTune";
        public const string CwResetTune = "cwResetTune";
        public const string CwSendMacro = "cwSendMacro";
        public const string CwSendText = "cwSendText";
        public const string CwStopSend = "cwStopSend";
        public const string CwAlign = "cwAlign";
        public const string CwUndoAlign = "cwUndoAlign";
        public const string CwSetWpm = "cwSetWpm";
        public const string CwFill = "cwFill";
        public const string CwLogQso = "cwLogQso";
        public const string Voice = "voice";
        public const string StartListen = "startListen";
        public const string StopListen = "stopListen";
        public const string SetVoicePtt = "setVoicePtt";
        public const string SetVoiceRxGain = "setVoiceRxGain";
        public const string SetVoiceTxLevel = "setVoiceTxLevel";
    }

    public static class Errors
    {
        public const string Unauthorized = "unauthorized";
        public const string AuthTimeout = "authTimeout";
        public const string UnsupportedVersion = "unsupportedVersion";
        public const string UnknownCommand = "unknownCommand";
        public const string InvalidArgument = "invalidArgument";
        public const string NotController = "notController";
        public const string ModemStopped = "modemStopped";
        public const string ModemUnavailable = "modemUnavailable";
        public const string DecodeNotFound = "decodeNotFound";
        public const string Blocked = "blocked";
        public const string DesktopWindowOpen = "desktopWindowOpen";
        public const string Busy = "busy";
        public const string Disabled = "disabled";
        public const string SatelliteNotFound = "satelliteNotFound";
        public const string TransponderNotFound = "transponderNotFound";
        public const string PassNotFound = "passNotFound";
        public const string LogFailed = "logFailed";
        public const string Unavailable = "unavailable";
    }

    public static class Roles
    {
        public const string Control = "control";
        public const string Watch = "watch";
    }

    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static string FormatUtc(DateTime utc)
    {
        var value = utc.Kind == DateTimeKind.Local ? utc.ToUniversalTime() : utc;
        return value.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
    }

    public static string Serialize(RemoteLinkMessage message)
    {
        message.Version = Version;
        if (string.IsNullOrWhiteSpace(message.TimestampUtc))
            message.TimestampUtc = FormatUtc(DateTime.UtcNow);
        return JsonSerializer.Serialize(message, JsonOptions);
    }

    public static bool TryParse(string json, out RemoteLinkMessage message, out string? error)
    {
        message = new RemoteLinkMessage();
        error = null;
        try
        {
            var parsed = JsonSerializer.Deserialize<RemoteLinkMessage>(json, JsonOptions);
            if (parsed is null || string.IsNullOrWhiteSpace(parsed.Type))
            {
                error = "Message type is missing.";
                return false;
            }

            message = parsed;
            return true;
        }
        catch (JsonException ex)
        {
            error = ex.Message;
            return false;
        }
    }

    public static bool IsKnownClientCommand(string? type) => type is
        Types.Auth or
        Types.Ping or
        Types.ClaimControl or
        Types.StartSession or
        Types.StopSession or
        Types.SetRxHz or
        Types.SetTxHz or
        Types.SetHoldTx or
        Types.Answer or
        Types.Cq or
        Types.EnableTx or
        Types.Halt or
        Types.SetEvenSlot or
        Types.SetAutoReply or
        Types.ClearDecodes or
        Types.SelectSatellite or
        Types.SelectTransponder or
        Types.SetCqModifier or
        Types.SendReport or
        Types.Send73 or
        Types.Pounce or
        Types.CancelPounce or
        Types.Tune or
        Types.SetTxMessage or
        Types.SetSkipRrr or
        Types.LogQso or
        Types.DecodeAgain or
        Types.SetBlockedCallsigns or
        Types.SetTxLevel or
        Types.SetCallAlert or
        Types.SetPassScheduled or
        Types.SetStandby or
        Types.SetAutoPassTracking or
        Types.SetAutoPassStar or
        Types.SetOperatingStyle or
        Types.SetDopplerStrategy or
        Types.SetOffsetLeg or
        Types.SetOffset or
        Types.NudgeOffset or
        Types.StoreOffset or
        Types.SelectCtcss or
        Types.SetPassbandVisible or
        Types.NudgePassband or
        Types.TunePassband or
        Types.SetDualRadioSwap or
        Types.SetLeadTuningVisible or
        Types.SetLeadTuning or
        Types.ReportSatelliteStatus or
        Types.SetMoonMode or
        Types.SetMoonBand or
        Types.SetMoonRadioMode or
        Types.SetMoonTab or
        Types.SetMoonSetup or
        Types.SetMoonLargeDigits or
        Types.SetPtt or
        Types.TerminalConnect or
        Types.TerminalDisconnect or
        Types.TerminalSend or
        Types.TerminalSendMacro or
        Types.TerminalSendPosition or
        Types.TerminalLogCall or
        Types.SetTerminalFormat or
        Types.SetTerminalTxDelay or
        Types.CwStart or
        Types.CwStop or
        Types.CwClear or
        Types.CwTune or
        Types.CwResetTune or
        Types.CwSendMacro or
        Types.CwSendText or
        Types.CwStopSend or
        Types.CwAlign or
        Types.CwUndoAlign or
        Types.CwSetWpm or
        Types.CwFill or
        Types.CwLogQso or
        Types.StartListen or
        Types.StopListen or
        Types.SetVoicePtt or
        Types.SetVoiceRxGain or
        Types.SetVoiceTxLevel;

    public static bool RequiresControl(string? type) => type is
        Types.StartSession or
        Types.StopSession or
        Types.SetRxHz or
        Types.SetTxHz or
        Types.SetHoldTx or
        Types.Answer or
        Types.Cq or
        Types.EnableTx or
        Types.SetEvenSlot or
        Types.SetAutoReply or
        Types.ClearDecodes or
        Types.SelectSatellite or
        Types.SelectTransponder or
        Types.SetCqModifier or
        Types.SendReport or
        Types.Send73 or
        Types.Pounce or
        Types.CancelPounce or
        Types.Tune or
        Types.SetTxMessage or
        Types.SetSkipRrr or
        Types.LogQso or
        Types.DecodeAgain or
        Types.SetBlockedCallsigns or
        Types.SetTxLevel or
        Types.SetCallAlert or
        Types.SetPassScheduled or
        Types.SetStandby or
        Types.SetAutoPassTracking or
        Types.SetAutoPassStar or
        Types.SetOperatingStyle or
        Types.SetDopplerStrategy or
        Types.SetOffsetLeg or
        Types.SetOffset or
        Types.NudgeOffset or
        Types.StoreOffset or
        Types.SelectCtcss or
        Types.SetPassbandVisible or
        Types.NudgePassband or
        Types.TunePassband or
        Types.SetDualRadioSwap or
        Types.SetLeadTuningVisible or
        Types.SetLeadTuning or
        Types.ReportSatelliteStatus or
        Types.SetMoonMode or
        Types.SetMoonBand or
        Types.SetMoonRadioMode or
        Types.SetMoonTab or
        Types.SetMoonSetup or
        Types.SetMoonLargeDigits or
        Types.SetPtt or
        Types.TerminalConnect or
        Types.TerminalDisconnect or
        Types.TerminalSend or
        Types.TerminalSendMacro or
        Types.TerminalSendPosition or
        Types.TerminalLogCall or
        Types.SetTerminalFormat or
        Types.SetTerminalTxDelay or
        Types.CwStart or
        Types.CwStop or
        Types.CwClear or
        Types.CwTune or
        Types.CwResetTune or
        Types.CwSendMacro or
        Types.CwSendText or
        Types.CwStopSend or
        Types.CwAlign or
        Types.CwUndoAlign or
        Types.CwSetWpm or
        Types.CwFill or
        Types.CwLogQso or
        Types.SetVoicePtt or
        Types.SetVoiceRxGain or
        Types.SetVoiceTxLevel;

    public static bool IsAudioHz(double hz) =>
        double.IsFinite(hz) && hz >= MinAudioHz && hz <= MaxAudioHz;

    public static RemoteLinkMessage Ok(string? requestId, string command) => new()
    {
        Type = Types.Ok,
        RequestId = requestId,
        Command = command
    };

    public static RemoteLinkMessage Error(string? requestId, string? command, string code, string message) => new()
    {
        Type = Types.Error,
        RequestId = requestId,
        Command = command,
        Code = code,
        Message = message
    };
}

/// <summary>One Remote Link JSON object. Unused fields stay null and are omitted.</summary>
public sealed class RemoteLinkMessage
{
    public string Type { get; set; } = "";
    public int Version { get; set; } = RemoteLinkProtocol.Version;
    public string TimestampUtc { get; set; } = "";
    public string? RequestId { get; set; }
    public string? Command { get; set; }
    public string? Code { get; set; }
    public string? Message { get; set; }

    public string? Token { get; set; }
    public string? ClientName { get; set; }
    public bool? WantControl { get; set; }

    public string? Server { get; set; }
    public string? ClientId { get; set; }
    public string? Role { get; set; }
    public string? ControllerClientId { get; set; }
    public RemoteLinkCapabilities? Capabilities { get; set; }
    public RemoteLinkWaterfallInfo? Waterfall { get; set; }
    public RemoteLinkAudioInfo? Audio { get; set; }

    public string? SatelliteName { get; set; }
    public string? NoradId { get; set; }
    public string? ModeType { get; set; }
    public double? UplinkHz { get; set; }
    public double? DownlinkHz { get; set; }
    public string? UplinkMode { get; set; }
    public string? DownlinkMode { get; set; }
    public string? UplinkBand { get; set; }
    public string? DownlinkBand { get; set; }
    public double? AzimuthDeg { get; set; }
    public double? ElevationDeg { get; set; }
    public double? RangeRateKmPerSec { get; set; }
    public bool? Standby { get; set; }
    public bool? AutoPassTracking { get; set; }
    public bool? AutoPassHold { get; set; }
    public string? AutoPassHoldNoradId { get; set; }
    public bool? ModemEligible { get; set; }
    public bool? RigEnabled { get; set; }
    public bool? RigConnected { get; set; }
    public bool? CatPaused { get; set; }
    public bool? RotatorEnabled { get; set; }
    public bool? RotatorConnected { get; set; }
    public bool? AudioAvailable { get; set; }
    public string? PttMethod { get; set; }
    public string? ManualPtt { get; set; }
    public string? AosUtc { get; set; }
    public string? LoggedCall { get; set; }
    public string? LastLoggedCall { get; set; }

    public bool? Running { get; set; }
    public string? Protocol { get; set; }
    public double? SlotSeconds { get; set; }
    public double? BurstSeconds { get; set; }
    public double? EarlyDecodeSeconds { get; set; }
    public string? SlotStartUtc { get; set; }
    public bool? SlotEven { get; set; }
    public bool? IsTxSlot { get; set; }
    public double? RxHz { get; set; }
    public double? TxHz { get; set; }
    public bool? HoldTx { get; set; }
    public bool? PreferEvenSlot { get; set; }
    public bool? AutoReply { get; set; }
    public string? Phase { get; set; }
    public bool? TxArmed { get; set; }
    public bool? Transmitting { get; set; }
    public bool? Tuning { get; set; }
    public string? TxMessage { get; set; }
    public string? TheirCall { get; set; }
    public string? TheirGrid { get; set; }
    public string? Status { get; set; }
    public string? Callsign { get; set; }
    public string? Grid { get; set; }
    public bool? YouAreController { get; set; }
    public bool? TxArmedByRemote { get; set; }
    public bool? DesktopWindowOpen { get; set; }

    public bool? Replace { get; set; }
    public List<RemoteLinkDecode>? Decodes { get; set; }

    public double? MinHz { get; set; }
    public double? MaxHz { get; set; }
    public int? Columns { get; set; }
    public string? Encoding { get; set; }
    public double? RangeDb { get; set; }
    public List<RemoteLinkWaterfallRow>? Rows { get; set; }

    public string? TransponderId { get; set; }
    public string? Modifier { get; set; }
    public string? CqModifier { get; set; }
    public List<string>? CqModifiers { get; set; }
    public string? Text { get; set; }
    public string? Target { get; set; }
    public string? PounceTarget { get; set; }
    public bool? PounceArmed { get; set; }
    public bool? SkipRrr { get; set; }
    public double? Level { get; set; }
    public double? Gain { get; set; }
    public double? TxLevel { get; set; }
    public bool? CallAlertSoundEnabled { get; set; }
    public List<string>? Callsigns { get; set; }
    public List<string>? BlockedCallsigns { get; set; }
    public bool? CanLog { get; set; }
    public List<RemoteLinkSatellite>? Satellites { get; set; }
    public RemoteLinkPassAlert? Pass { get; set; }
    public List<RemoteLinkTransponder>? Transponders { get; set; }
    public RemoteLinkFrequencyPanel? Panel { get; set; }
    public RemoteLinkTerminalState? Terminal { get; set; }
    public List<RemoteLinkTerminalMessage>? TerminalMessages { get; set; }
    public List<RemoteLinkTerminalStation>? TerminalStations { get; set; }
    public RemoteLinkCwState? Cw { get; set; }
    public List<RemoteLinkCwCopyLine>? CwCopy { get; set; }
    public string? To { get; set; }
    public string? Call { get; set; }
    public string? Format { get; set; }
    public int? Index { get; set; }
    public int? Seconds { get; set; }
    public int? Wpm { get; set; }
    public string? Style { get; set; }
    public string? Strategy { get; set; }
    public string? Leg { get; set; }
    public double? OffsetKHz { get; set; }
    public int? DeltaHz { get; set; }
    public double? ToneHz { get; set; }
    public double? DownlinkKHz { get; set; }
    public int? GainPercent { get; set; }
    public int? LeadMs { get; set; }
    public string? BandId { get; set; }
    public string? RadioMode { get; set; }
    public string? Tab { get; set; }
    public string? Locator { get; set; }
    public string? Beamwidth { get; set; }
    public bool? Circular { get; set; }
    public string? FrequencyText { get; set; }

    public double? Hz { get; set; }
    public bool? Enabled { get; set; }
    public bool? Keyed { get; set; }
    public string? DecodeId { get; set; }
    public bool? EvenSlot { get; set; }

    public bool? Available { get; set; }
    public bool? ListenAvailable { get; set; }
    public bool? TalkAvailable { get; set; }
    public bool? Listening { get; set; }
    public bool? Blocked { get; set; }
    public string? BlockedReason { get; set; }
    public string? UnavailableReason { get; set; }
    public string? UnavailableMessage { get; set; }
    public bool? FullDuplex { get; set; }
    public string? OperatingStyle { get; set; }
    public double? RxLevel { get; set; }
    public double? RxGain { get; set; }
    public double? TxLevelSetting { get; set; }
    public double? RfPowerWatts { get; set; }
    public bool? RfPowerAvailable { get; set; }
    public int? TimeoutSeconds { get; set; }
    public double? TimeoutRemainingSeconds { get; set; }
    public string? Codec { get; set; }
    public int? SampleRateHz { get; set; }
    public int? FrameMs { get; set; }
    public bool? InputReady { get; set; }
    public bool? OutputReady { get; set; }
    public bool? ControllerKeyed { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; set; }
}

public sealed class RemoteLinkCapabilities
{
    public bool Watch { get; set; } = true;
    public bool Operate { get; set; } = true;
    public bool Relay { get; set; }
    public bool Audio { get; set; }
    public bool VoiceTx { get; set; }
    public bool Terminal { get; set; }
    public bool Cw { get; set; }
}

public sealed class RemoteLinkWaterfallInfo
{
    public double MinHz { get; set; } = RemoteLinkProtocol.WaterfallMinHz;
    public double MaxHz { get; set; } = RemoteLinkProtocol.WaterfallMaxHz;
    public int Columns { get; set; } = RemoteLinkProtocol.WaterfallColumns;
    public int HistoryRows { get; set; } = RemoteLinkProtocol.WaterfallHistoryRows;
    public string Encoding { get; set; } = RemoteLinkProtocol.WaterfallEncoding;
    public double RangeDb { get; set; } = RemoteLinkProtocol.WaterfallRangeDb;
}

public sealed class RemoteLinkDecode
{
    public string Id { get; set; } = "";
    public string SlotUtc { get; set; } = "";
    public string Text { get; set; } = "";
    public double FreqHz { get; set; }
    public double TimeSec { get; set; }
    public double DtSec { get; set; }
    public double SnrDb { get; set; }
    public string? CallTo { get; set; }
    public string? CallDe { get; set; }
    public string? Extra { get; set; }
    public bool IsOwnEcho { get; set; }
    public bool IsTransmitted { get; set; }
    public bool IsApriori { get; set; }
    public bool IsRejected { get; set; }
    public bool AddressedToMe { get; set; }
    public string Highlight { get; set; } = "none";
}

public sealed class RemoteLinkSatellite
{
    public string NoradId { get; set; } = "";
    public string Name { get; set; } = "";
    public double? AzimuthDeg { get; set; }
    public double? ElevationDeg { get; set; }
    public bool Focused { get; set; }

    /// <summary>True when this satellite is starred for Auto tracking.</summary>
    public bool AutoStarred { get; set; }

    /// <summary>Pass in progress, or the next pass. Written as null when none is predicted.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public RemoteLinkPass? NextPass { get; set; }
}

public sealed class RemoteLinkPass
{
    public string AosUtc { get; set; } = "";
    public string LosUtc { get; set; } = "";
    public double MaxElevationDeg { get; set; }
    public string MaxElevationUtc { get; set; } = "";
    public double AosAzimuthDeg { get; set; }
    public double LosAzimuthDeg { get; set; }
    public bool InProgress { get; set; }
    public bool Scheduled { get; set; }
}

public sealed class RemoteLinkPassAlert
{
    public RemoteLinkPassSatellite? Satellite { get; set; }
    public string AosUtc { get; set; } = "";
    public string LosUtc { get; set; } = "";
    public double MaxElevationDeg { get; set; }
    public int SecondsUntilAos { get; set; }
}

public sealed class RemoteLinkPassSatellite
{
    public string Name { get; set; } = "";
    public string NoradId { get; set; } = "";
}

public sealed class RemoteLinkTransponder
{
    public string Id { get; set; } = "";
    public string Type { get; set; } = "";
    public string Label { get; set; } = "";
    public string Summary { get; set; } = "";
    public double UplinkHz { get; set; }
    public double DownlinkHz { get; set; }
    public string UplinkMode { get; set; } = "";
    public string DownlinkMode { get; set; } = "";
    public string? Protocol { get; set; }
    public bool ModemEligible { get; set; }
    public bool Selected { get; set; }
}

public sealed class RemoteLinkWaterfallRow
{
    public long Seq { get; set; }
    public string TimestampUtc { get; set; } = "";
    public string Bins { get; set; } = "";
}
