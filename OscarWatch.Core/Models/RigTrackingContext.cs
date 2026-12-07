using OscarWatch.Core.Radio;

namespace OscarWatch.Core.Models;

public sealed class RigTrackingContext
{
    public required SatelliteTrackState TrackState { get; init; }
    public required SatelliteTransponderMode Mode { get; init; }
    public required CorrectedFrequencies Corrected { get; init; }
    public double TransmitOffsetKHz { get; init; }
    public double ReceiveOffsetKHz { get; init; }
    public double? SelectedCtcssHz { get; init; }

    /// <summary>When true, uplink mode is CW for linear SSB voice database entries.</summary>
    public bool CwUplink { get; init; }

    public bool CwKeepSidebandDownlink { get; init; }

    public DopplerStrategy DopplerStrategy { get; init; } = DopplerStrategy.Full;

    /// <summary>
    /// Range rates already worked out for this context (the Moon). When set, the rig controller uses them as they
    /// are and does not ask the satellite propagator, which does not know the target.
    /// </summary>
    public DopplerLeadRangeRates? FixedRangeRates { get; init; }

    public string EffectiveUplinkMode =>
        TransponderOperatingModes.GetEffectiveUplinkMode(Mode, CwUplink);

    public string EffectiveDownlinkMode =>
        TransponderOperatingModes.GetEffectiveDownlinkMode(Mode, CwUplink, CwKeepSidebandDownlink);
}
