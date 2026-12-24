namespace OscarWatch.Core.RemoteLink;

/// <summary>Terminal operate state published to Remote Link clients.</summary>
public sealed class RemoteLinkTerminalState
{
    public bool Running { get; set; }
    public bool Connected { get; set; }
    public string Transport { get; set; } = "";
    public string Modem { get; set; } = "";
    public string Status { get; set; } = "";
    public string Profile { get; set; } = "";
    public string Format { get; set; } = "";
    public string Path { get; set; } = "";
    public int TxDelaySeconds { get; set; }
    public string Callsign { get; set; } = "";
    public string Grid { get; set; } = "";
    public string SatelliteName { get; set; } = "";
    public bool BelowHorizon { get; set; }
    public bool CanTransmit { get; set; }
    public bool CanSendPosition { get; set; }
    public bool DesktopWindowOpen { get; set; }
    public bool Transmitting { get; set; }
    public double InputLevel { get; set; }
    public bool Dcd { get; set; }
    public int DecodedFrames { get; set; }
    public bool WaterfallAvailable { get; set; }
    public string LastSendResult { get; set; } = "";
    public string LastSendFailure { get; set; } = "";
    public int UniqueCallsigns { get; set; }
    public int MyTx { get; set; }
    public int MyRx { get; set; }
    public double? DigipeatSuccessPercent { get; set; }
    public int Digipeated { get; set; }
    public double? MedianDelaySeconds { get; set; }
    public List<RemoteLinkTerminalMacro> Macros { get; set; } = [];
}

public sealed class RemoteLinkTerminalMacro
{
    public int Index { get; set; }
    public string Label { get; set; } = "";
    public string Text { get; set; } = "";
    public bool SendsToCq { get; set; }
}

public sealed class RemoteLinkTerminalMessage
{
    public long Id { get; set; }
    public string Utc { get; set; } = "";
    public string Kind { get; set; } = "";
    public string From { get; set; } = "";
    public string To { get; set; } = "";
    public string Text { get; set; } = "";
    public double? DelaySec { get; set; }
    public int? Quality { get; set; }
    public string Monitor { get; set; } = "";
}

public sealed class RemoteLinkTerminalStation
{
    public string Call { get; set; } = "";
    public string Grid { get; set; } = "";
    public string State { get; set; } = "";
    public bool InQso { get; set; }
    public bool Logged { get; set; }
    public string Uhm { get; set; } = "";
    public int CqCount { get; set; }
    public int TxCount { get; set; }
    public string LastHeardUtc { get; set; } = "";
    public double? ElevationDeg { get; set; }
    public double? DistanceKm { get; set; }
}
