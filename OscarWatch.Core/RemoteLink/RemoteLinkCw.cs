namespace OscarWatch.Core.RemoteLink;

/// <summary>OscarWatch CW operate state published to Remote Link clients.</summary>
public sealed class RemoteLinkCwState
{
    public bool Running { get; set; }
    public bool DesktopWindowOpen { get; set; }
    public string Status { get; set; } = "";
    public string PendingText { get; set; } = "";
    public double InputLevel { get; set; }
    public double? ToneHz { get; set; }
    public bool ToneOutOfBand { get; set; }
    public double? SpeedWpm { get; set; }
    public string DopplerText { get; set; } = "";
    public double BandOffsetHz { get; set; }
    public double BandMinHz { get; set; } = 400;
    public double BandMaxHz { get; set; } = 1200;
    public bool WaterfallAvailable { get; set; }
    public bool KeyerEnabled { get; set; }
    public bool KeyerVisible { get; set; }
    public int Wpm { get; set; }
    public bool Sending { get; set; }
    public bool Aligning { get; set; }
    public bool CanAlign { get; set; }
    public bool CanUndoAlign { get; set; }
    public string AlignStatus { get; set; } = "";
    public string TheirCall { get; set; } = "";
    public string TheirGrid { get; set; } = "";
    public bool CanLog { get; set; }
    public List<RemoteLinkCwMacro> Macros { get; set; } = [];
}

public sealed class RemoteLinkCwMacro
{
    public int Index { get; set; }
    public string Label { get; set; } = "";
    public string Text { get; set; } = "";
}

public sealed class RemoteLinkCwCopyLine
{
    public string Stamp { get; set; } = "";
    public List<RemoteLinkCwCopyWord> Words { get; set; } = [];
}

public sealed class RemoteLinkCwCopyWord
{
    public string Text { get; set; } = "";
    public string Highlight { get; set; } = "none";
    public string? Link { get; set; }
    public string? Value { get; set; }
}
