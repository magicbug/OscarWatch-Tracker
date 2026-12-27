namespace OscarWatch.Core.Models;

/// <summary>
/// Which radio legs receive automatic Doppler correction during CAT tracking.
/// </summary>
public enum DopplerStrategy
{
    /// <summary>Correct uplink and downlink (SatPC32 full Doppler).</summary>
    Full,

    /// <summary>
    /// Downlink/RX only — uplink/TX fixed (SatPC32 TX-Fixed). On linear SSB/CW transponders the downlink
    /// also absorbs reflected uplink Doppler so TX-fixed stations stay steady on the RX dial.
    /// </summary>
    DownlinkOnly,

    /// <summary>
    /// Uplink/TX only — downlink/RX fixed (SatPC32 RX-Fixed). On linear SSB/CW transponders the uplink
    /// also absorbs reflected downlink Doppler so the operator's own signal stays on the RX dial.
    /// </summary>
    UplinkOnly,

    /// <summary>
    /// Legacy persisted value for the removed ISO control. Treated as <see cref="UplinkOnly"/> and migrated on load.
    /// </summary>
    RxIsofrequency
}
