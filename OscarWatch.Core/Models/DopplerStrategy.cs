namespace OscarWatch.Core.Models;

/// <summary>
/// Which radio legs receive automatic Doppler correction during CAT tracking.
/// </summary>
public enum DopplerStrategy
{
    /// <summary>Correct uplink and downlink (SatPC32 full Doppler).</summary>
    Full,

    /// <summary>Hold TX and adjust RX for both Doppler shifts on linear SSB/CW transponders.</summary>
    DownlinkOnly,

    /// <summary>Hold RX and adjust TX for both Doppler shifts on linear SSB/CW transponders.</summary>
    UplinkOnly,

    /// <summary>Legacy settings value. Migrated to <see cref="UplinkOnly"/> on load.</summary>
    RxIsofrequency
}
