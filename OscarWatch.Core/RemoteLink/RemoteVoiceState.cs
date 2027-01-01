namespace OscarWatch.Core.RemoteLink;

/// <summary>Shack remote-voice state published on the <c>voice</c> event.</summary>
public sealed class RemoteVoiceState
{
    public bool Available { get; init; }
    public bool ListenAvailable { get; init; }
    public bool TalkAvailable { get; init; }
    public bool Listening { get; init; }
    public bool Keyed { get; init; }
    public bool Blocked { get; init; }
    public bool YouAreController { get; init; }
    public string BlockedReason { get; init; } = "none";
    public string UnavailableReason { get; init; } = "";
    public string UnavailableMessage { get; init; } = "";
    public string PttMethod { get; init; } = "cat";
    public string ManualPtt { get; init; } = "none";
    public bool FullDuplex { get; init; }
    public string OperatingStyle { get; init; } = "";
    public double RxLevel { get; init; }
    public double TxLevel { get; init; }
    public double? RfPowerWatts { get; init; }
    public bool RfPowerAvailable { get; init; }
    public int TimeoutSeconds { get; init; }
    public double TimeoutRemainingSeconds { get; init; }
    public string Codec { get; init; } = "opus";
    public int SampleRateHz { get; init; } = RemoteLinkProtocol.VoiceSampleRateHz;
    public int FrameMs { get; init; } = RemoteLinkProtocol.VoiceFrameMs;
    public double RxGain { get; init; }
    public double TxLevelSetting { get; init; }
    public bool InputReady { get; init; }
    public bool OutputReady { get; init; }
    public bool ControllerKeyed { get; init; }
}

/// <summary>Codec details advertised on <c>hello.audio</c>.</summary>
public sealed class RemoteLinkAudioInfo
{
    public string Codec { get; set; } = "opus";
    public int[] SampleRatesHz { get; set; } = [16000, 24000];
    public int DefaultSampleRateHz { get; set; } = RemoteLinkProtocol.VoiceSampleRateHz;
    public int FrameMs { get; set; } = RemoteLinkProtocol.VoiceFrameMs;
    public int Channels { get; set; } = 1;
    public int HeaderVersion { get; set; } = RemoteVoiceAudioFrame.HeaderVersion;
}

/// <summary>Station conditions that decide whether remote voice can listen or talk.</summary>
public sealed class RemoteVoiceStationSnapshot
{
    public bool Standby { get; init; }
    public bool RigEnabled { get; init; }
    public bool RigConnected { get; init; }
    public bool CatPaused { get; init; }
    public bool BeaconOnly { get; init; }
    public bool BelowHorizon { get; init; }
    public bool SameBandDownlinkOnly { get; init; }
    public bool PanelPttKeyed { get; init; }
    public bool Ft4Running { get; init; }
    public bool TerminalTx { get; init; }
    public bool CwTx { get; init; }
    public bool SstvTx { get; init; }
    public bool FullDuplex { get; init; }
    public string OperatingStyle { get; init; } = "";
    public bool RfPowerAvailable { get; init; }
}
