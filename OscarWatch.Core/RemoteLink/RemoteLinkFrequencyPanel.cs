namespace OscarWatch.Core.RemoteLink;

/// <summary>Frequency-panel state published to Remote Link clients.</summary>
public sealed class RemoteLinkFrequencyPanel
{
    public bool MoonMode { get; set; }
    public string SatelliteName { get; set; } = "";
    public string EmptyStateMessage { get; set; } = "";
    public bool HasTransponderData { get; set; }
    public bool BeaconOnly { get; set; }
    public string Notice { get; set; } = "";
    public bool ShowCommunityStatus { get; set; }
    public string CommunityStatus { get; set; } = "";
    public string CommunityStatusKind { get; set; } = "";
    public bool CommunityStatusStale { get; set; }
    public bool CanReportStatus { get; set; }
    public bool ShowOperatingStyle { get; set; }
    public string OperatingStyle { get; set; } = "";
    public string SatelliteTransmitText { get; set; } = "";
    public string SatelliteReceiveText { get; set; } = "";
    public string RadioTransmitText { get; set; } = "";
    public string RadioReceiveText { get; set; } = "";
    public double? RadioReceiveKHz { get; set; }
    public string DopplerShiftText { get; set; } = "";
    public bool ShowDopplerStrategy { get; set; }
    public string DopplerStrategy { get; set; } = "";
    // Older clients use this flag to decide whether to show a fourth button.
    public bool RxIsofrequencyAvailable => false;
    public bool ShowDopplerLead { get; set; }
    public bool DopplerLeadActive { get; set; }
    public bool ShowLeadTuning { get; set; }
    public int LeadGainPercent { get; set; }
    public int LeadMs { get; set; }
    public bool ShowCtcss { get; set; }
    public bool CtcssSelectable { get; set; }
    public string CtcssText { get; set; } = "";
    public double? CtcssHz { get; set; }
    public string CtcssHint { get; set; } = "";
    public List<RemoteLinkCtcssTone> CtcssTones { get; set; } = [];
    public bool ShowDualRadioSwap { get; set; }
    public bool DualRadioSwapped { get; set; }
    public string UplinkRadioLabel { get; set; } = "";
    public string DownlinkRadioLabel { get; set; } = "";
    public bool ShowPassband { get; set; }
    public bool PassbandHidden { get; set; }
    public bool PassbandTuneEnabled { get; set; }
    public string PassbandBadge { get; set; } = "";
    public string PassbandStatus { get; set; } = "";
    public string PassbandZone { get; set; } = "";
    public double? PassbandDownlinkKHz { get; set; }
    public double? PassbandUplinkKHz { get; set; }
    public double? PassbandDownlinkMinKHz { get; set; }
    public double? PassbandDownlinkMaxKHz { get; set; }
    public double? PassbandUplinkMinKHz { get; set; }
    public double? PassbandUplinkMaxKHz { get; set; }
    public bool? PassbandInverting { get; set; }
    public double? PassbandWidthKHz { get; set; }
    public double? PassbandMarkerPosition { get; set; }
    public double? PassbandGutterFraction { get; set; }
    public double? PassbandOffsetFromCentreKHz { get; set; }
    public double? PassbandOutOfBandDeltaKHz { get; set; }
    public List<RemoteLinkPassbandSpot>? PassbandSpots { get; set; }
    public string PassbandDownlinkLeft { get; set; } = "";
    public string PassbandDownlinkCentre { get; set; } = "";
    public string PassbandDownlinkRight { get; set; } = "";
    public bool ShowPassbandUplinkScale { get; set; }
    public string PassbandUplinkLeft { get; set; } = "";
    public string PassbandUplinkCentre { get; set; } = "";
    public string PassbandUplinkRight { get; set; } = "";
    public double ReceiveOffsetKHz { get; set; }
    public double TransmitOffsetKHz { get; set; }
    public string OffsetLeg { get; set; } = "rx";
    public bool ShowOffsetLegToggle { get; set; }
    public string OffsetHint { get; set; } = "";
    public bool ShowPtt { get; set; }
    public bool PttKeyed { get; set; }
    public bool PttBlocked { get; set; }
    public RemoteLinkMoonPanel? Moon { get; set; }
}

public sealed class RemoteLinkCtcssTone
{
    public string Role { get; set; } = "";
    public string Label { get; set; } = "";
    public double Hz { get; set; }
    public bool Selected { get; set; }
}

/// <summary>A sibling mode plotted on the passband diagram.</summary>
public sealed class RemoteLinkPassbandSpot
{
    public string Label { get; set; } = "";
    public double DownlinkKHz { get; set; }
    public double NormalizedPosition { get; set; }
    public double? SpanNormalized { get; set; }
    public bool IsBeacon { get; set; }
}

public sealed class RemoteLinkMoonPanel
{
    public string BandId { get; set; } = "";
    public string BandLabel { get; set; } = "";
    public List<RemoteLinkMoonBand> Bands { get; set; } = [];
    public string RadioMode { get; set; } = "";
    public string FrequencyText { get; set; } = "";
    public string FrequencyError { get; set; } = "";
    public string DxLocator { get; set; } = "";
    public string DxLocatorError { get; set; } = "";
    public string BeamwidthText { get; set; } = "";
    public bool Circular { get; set; }
    public bool LargeDigits { get; set; }
    public string Tab { get; set; } = "";
    public string MoonTransmitText { get; set; } = "";
    public string MoonReceiveText { get; set; } = "";
    public string RadioTransmitText { get; set; } = "";
    public string RadioReceiveText { get; set; } = "";
    public string OwnEchoText { get; set; } = "";
    public string DxSignalText { get; set; } = "";
    public bool ShowDxSignal { get; set; }
    public bool RadioHeld { get; set; }
    public string RadioHeldText { get; set; } = "";
    public string NowAzElText { get; set; } = "";
    public string ExtraLossValueText { get; set; } = "";
    public string ExtraLossClassText { get; set; } = "";
    public double ExtraLossLevel { get; set; }
    public bool ShowSkyNoise { get; set; }
    public string SkyNoiseText { get; set; } = "";
    public double SkyNoiseLevel { get; set; }
    public string PolarisationLine1 { get; set; } = "";
    public string PolarisationLine2 { get; set; } = "";
    public List<RemoteLinkMoonRow> PathRows { get; set; } = [];
    public List<RemoteLinkMoonRow> PolarisationRows { get; set; } = [];
    public List<RemoteLinkMoonRow> MoonRows { get; set; } = [];
    public string PlanSummaryText { get; set; } = "";
    public List<RemoteLinkMoonWindow> HomeWindows { get; set; } = [];
    public List<RemoteLinkMoonWindow> DxWindows { get; set; } = [];
    public double ReceiveOffsetKHz { get; set; }
    public double TransmitOffsetKHz { get; set; }
    public string OffsetLeg { get; set; } = "rx";
}

public sealed class RemoteLinkMoonBand
{
    public string Id { get; set; } = "";
    public string Label { get; set; } = "";
}

public sealed class RemoteLinkMoonRow
{
    public string Label { get; set; } = "";
    public string Value { get; set; } = "";
}

public sealed class RemoteLinkMoonWindow
{
    public string StartUtc { get; set; } = "";
    public string EndUtc { get; set; } = "";
}
