using OscarWatch.Core.RemoteLink;

namespace OscarWatch.RemoteLink;

/// <summary>
/// Narrow adapter between Remote Link and the FT4/FT8 modem.
/// Implementations must not expose sockets.
/// </summary>
public interface IRemoteFt4Console
{
    RemoteLinkStationState ReadStation();

    RemoteLinkModemState ReadModem();

    IReadOnlyList<RemoteLinkDecode> ReadDecodes();

    /// <summary>Fill <paramref name="binsDb"/> with the latest passband magnitude row.</summary>
    bool TryReadSpectrum(Span<float> binsDb);

    RemoteLinkResult StartSession();

    RemoteLinkResult StopSession();

    RemoteLinkResult SetRxHz(double hz);

    RemoteLinkResult SetTxHz(double hz);

    RemoteLinkResult SetHoldTx(bool enabled);

    RemoteLinkResult Answer(string decodeId);

    RemoteLinkResult Cq(bool? evenSlot);

    RemoteLinkResult EnableTx(bool enabled);

    RemoteLinkResult Halt();

    RemoteLinkResult SetEvenSlot(bool evenSlot);

    RemoteLinkResult SetAutoReply(bool enabled);

    RemoteLinkResult ClearDecodes();

    /// <summary>Remote Link has no remaining clients. Release a session held only for Remote Link.</summary>
    void ReleaseRemoteSession(bool haltRemoteTransmit);

    /// <summary>Remote Link has at least one authenticated client.</summary>
    void HoldRemoteSession();

    IReadOnlyList<RemoteLinkSatellite> ReadSatellites();

    RemoteLinkResult SelectSatellite(string noradId);

    IReadOnlyList<RemoteLinkTransponder> ReadTransponders();

    RemoteLinkResult SelectTransponder(string transponderId);

    RemoteLinkResult SetCqModifier(string modifier);

    RemoteLinkResult SendReport();

    RemoteLinkResult Send73();

    RemoteLinkResult Pounce(string target);

    RemoteLinkResult CancelPounce();

    RemoteLinkResult Tune(bool enabled);

    RemoteLinkResult SetTxMessage(string text);

    RemoteLinkResult SetSkipRrr(bool enabled);

    RemoteLinkResult LogQso();

    RemoteLinkResult SetPassScheduled(string noradId, DateTime? aosUtc, bool scheduled);

    RemoteLinkResult SetStandby(bool enabled);

    RemoteLinkResult SetAutoPassTracking(bool enabled);

    RemoteLinkResult SetAutoPassStar(string noradId, bool starred);

    RemoteLinkResult DecodeAgain();

    RemoteLinkResult SetBlockedCallsigns(IReadOnlyList<string> callsigns);

    RemoteLinkResult SetTxLevel(double level);

    RemoteLinkResult SetCallAlert(bool enabled);

    /// <summary>Decode ids that should sound a call alert since the previous call.</summary>
    IReadOnlyList<string> TakeCallAlerts();

    RemoteLinkFrequencyPanel ReadFrequency();

    RemoteLinkResult SetOperatingStyle(string style);

    RemoteLinkResult SetDopplerStrategy(string strategy);

    RemoteLinkResult SetOffsetLeg(string leg);

    RemoteLinkResult SetOffset(string? leg, double offsetKHz);

    RemoteLinkResult NudgeOffset(int deltaHz);

    RemoteLinkResult StoreOffset();

    RemoteLinkResult SelectCtcss(double toneHz);

    RemoteLinkResult SetPassbandVisible(bool visible);

    RemoteLinkResult NudgePassband(int deltaHz);

    RemoteLinkResult TunePassband(double downlinkKHz);

    RemoteLinkResult SetDualRadioSwap(bool swapped);

    RemoteLinkResult SetLeadTuningVisible(bool visible);

    RemoteLinkResult SetLeadTuning(int? gainPercent, int? leadMs);

    RemoteLinkResult ReportSatelliteStatus(string status);

    RemoteLinkResult SetMoonMode(bool enabled);

    RemoteLinkResult SetMoonBand(string bandId);

    RemoteLinkResult SetMoonRadioMode(string radioMode);

    RemoteLinkResult SetMoonTab(string tab);

    RemoteLinkResult SetMoonSetup(string? frequencyText, string? locator, string? beamwidth, bool? circular);

    RemoteLinkResult SetMoonLargeDigits(bool enabled);

    RemoteLinkResult SetPtt(bool keyed);

    void ReleasePanelPtt();
}

public readonly record struct RemoteLinkResult(bool Success, string? Code = null, string? Message = null, string? LoggedCall = null)
{
    public static RemoteLinkResult Ok() => new(true);

    public static RemoteLinkResult Fail(string code, string message) => new(false, code, message);
}

public sealed class RemoteLinkStationState
{
    public string SatelliteName { get; init; } = "";
    public string NoradId { get; init; } = "";
    public string ModeType { get; init; } = "";
    public double UplinkHz { get; init; }
    public double DownlinkHz { get; init; }
    public string UplinkMode { get; init; } = "";
    public string DownlinkMode { get; init; } = "";
    public string UplinkBand { get; init; } = "";
    public string DownlinkBand { get; init; } = "";
    public double? AzimuthDeg { get; init; }
    public double? ElevationDeg { get; init; }
    public double? RangeRateKmPerSec { get; init; }
    public bool Standby { get; init; }
    public bool AutoPassTracking { get; init; }
    public bool AutoPassHold { get; init; }
    public string AutoPassHoldNoradId { get; init; } = "";
    public bool ModemEligible { get; init; }
    public string TransponderId { get; init; } = "";
    public bool RigEnabled { get; init; }
    public bool RigConnected { get; init; }
    public bool CatPaused { get; init; }
    public bool RotatorEnabled { get; init; }
    public bool RotatorConnected { get; init; }
    public bool AudioAvailable { get; init; }
}

public sealed class RemoteLinkModemState
{
    public bool Running { get; init; }
    public string Protocol { get; init; } = "FT4";
    public double SlotSeconds { get; init; }
    public double BurstSeconds { get; init; }
    public double EarlyDecodeSeconds { get; init; }
    public DateTime SlotStartUtc { get; init; }
    public bool SlotEven { get; init; }
    public bool IsTxSlot { get; init; }
    public double RxHz { get; init; }
    public double TxHz { get; init; }
    public bool HoldTx { get; init; }
    public bool PreferEvenSlot { get; init; }
    public bool AutoReply { get; init; }
    public string Phase { get; init; } = "idle";
    public bool TxArmed { get; init; }
    public bool Transmitting { get; init; }
    public bool Tuning { get; init; }
    public string TxMessage { get; init; } = "";
    public string TheirCall { get; init; } = "";
    public string TheirGrid { get; init; } = "";
    public string Status { get; init; } = "";
    public string Callsign { get; init; } = "";
    public string Grid { get; init; } = "";
    public bool DesktopWindowOpen { get; init; }
    public string CqModifier { get; init; } = "";
    public IReadOnlyList<string> CqModifiers { get; init; } = [];
    public bool SkipRrr { get; init; }
    public string PounceTarget { get; init; } = "";
    public bool PounceArmed { get; init; }
    public double TxLevel { get; init; }
    public bool CallAlertSoundEnabled { get; init; }
    public IReadOnlyList<string> BlockedCallsigns { get; init; } = [];
    public bool CanLog { get; init; }
    public string PttMethod { get; init; } = "vox";
    public string ManualPtt { get; init; } = "none";
    public string LastLoggedCall { get; init; } = "";
}
