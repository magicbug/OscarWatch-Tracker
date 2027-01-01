using OscarWatch.Core.Hardware;

namespace OscarWatch.Core.Models;

/// <summary>Radio audio, PTT and monitor settings for Remote Link voice. Off by default.</summary>
public sealed class RemoteVoiceSettings
{
    public const int DefaultTimeoutSeconds = 60;
    public const int MinTimeoutSeconds = 10;
    public const int MaxTimeoutSeconds = 600;
    public const int DefaultLeadMs = 80;
    public const int DefaultTailMs = 80;
    public const double DefaultRxGain = 1.0;
    public const double DefaultTxLevel = 0.5;

    /// <summary>Off by default. When false, Remote Link does not offer listen or talk audio.</summary>
    public bool Enabled { get; set; }

    /// <summary>When true, use the FT4/FT8 soundcards instead of the devices below.</summary>
    public bool UseFt4Devices { get; set; } = true;

    public string InputDeviceId { get; set; } = "";
    public string InputDeviceDisplayName { get; set; } = "";
    public string OutputDeviceId { get; set; } = "";
    public string OutputDeviceDisplayName { get; set; } = "";

    public PttMethod PttMethod { get; set; } = PttMethod.Cat;
    public PttLine PttLine { get; set; } = PttLine.Rts;
    public bool PttInvert { get; set; }
    public string SeparatePttPort { get; set; } = "";
    public int PttLeadMs { get; set; } = DefaultLeadMs;
    public int PttTailMs { get; set; } = DefaultTailMs;
    public int TimeoutSeconds { get; set; } = DefaultTimeoutSeconds;

    /// <summary>Gain applied to radio receive audio before it is sent to the phone. 0.05 to 2.</summary>
    public double RxGain { get; set; } = DefaultRxGain;

    /// <summary>Level of phone transmit audio played into the radio. 0.05 to 1.</summary>
    public double TxLevel { get; set; } = DefaultTxLevel;

    public bool MonitorRxOnPc { get; set; }
    public bool MonitorTxOnPc { get; set; }
    public string MonitorDeviceId { get; set; } = "";
    public string MonitorDeviceDisplayName { get; set; } = "";

    /// <summary>Unkey if phone transmit audio stops while keyed. On by default.</summary>
    public bool UnkeyIfTxAudioStops { get; set; } = true;

    /// <summary>Block voice TX while FT4, Terminal, CW, or SSTV has the transmitter. On by default.</summary>
    public bool BlockWhenDigitalBusy { get; set; } = true;

    public PttOptions ToPttOptions() =>
        new(PttMethod, PttLine, PttInvert, SeparatePttPort ?? "", PttLeadMs, PttTailMs);

    public static int NormalizeTimeoutSeconds(int seconds) =>
        seconds <= 0 ? DefaultTimeoutSeconds : Math.Clamp(seconds, MinTimeoutSeconds, MaxTimeoutSeconds);

    public static int NormalizeTimingMs(int ms) => Math.Clamp(ms, 0, PttOptions.MaxTimingMs);

    public static double NormalizeRxGain(double gain) =>
        double.IsFinite(gain) ? Math.Clamp(gain, 0.05, 2.0) : DefaultRxGain;

    public static double NormalizeTxLevel(double level) =>
        double.IsFinite(level) ? Math.Clamp(level, 0.05, 1.0) : DefaultTxLevel;

    public void Normalise()
    {
        InputDeviceId ??= "";
        InputDeviceDisplayName ??= "";
        OutputDeviceId ??= "";
        OutputDeviceDisplayName ??= "";
        SeparatePttPort ??= "";
        MonitorDeviceId ??= "";
        MonitorDeviceDisplayName ??= "";
        if (!Enum.IsDefined(PttMethod))
            PttMethod = PttMethod.Cat;
        if (!Enum.IsDefined(PttLine))
            PttLine = PttLine.Rts;
        PttLeadMs = NormalizeTimingMs(PttLeadMs);
        PttTailMs = NormalizeTimingMs(PttTailMs);
        TimeoutSeconds = NormalizeTimeoutSeconds(TimeoutSeconds);
        RxGain = NormalizeRxGain(RxGain);
        TxLevel = NormalizeTxLevel(TxLevel);
    }

    public RemoteVoiceSettings Clone() => new()
    {
        Enabled = Enabled,
        UseFt4Devices = UseFt4Devices,
        InputDeviceId = InputDeviceId ?? "",
        InputDeviceDisplayName = InputDeviceDisplayName ?? "",
        OutputDeviceId = OutputDeviceId ?? "",
        OutputDeviceDisplayName = OutputDeviceDisplayName ?? "",
        PttMethod = PttMethod,
        PttLine = PttLine,
        PttInvert = PttInvert,
        SeparatePttPort = SeparatePttPort ?? "",
        PttLeadMs = PttLeadMs,
        PttTailMs = PttTailMs,
        TimeoutSeconds = TimeoutSeconds,
        RxGain = RxGain,
        TxLevel = TxLevel,
        MonitorRxOnPc = MonitorRxOnPc,
        MonitorTxOnPc = MonitorTxOnPc,
        MonitorDeviceId = MonitorDeviceId ?? "",
        MonitorDeviceDisplayName = MonitorDeviceDisplayName ?? "",
        UnkeyIfTxAudioStops = UnkeyIfTxAudioStops,
        BlockWhenDigitalBusy = BlockWhenDigitalBusy
    };
}
