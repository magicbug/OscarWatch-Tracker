namespace OscarWatch.Core.Radio;

/// <summary>
/// Shared NOR/REV passband trim maths for the radio dial and the on-screen passband tune.
/// A positive downlink nudge raises the downlink nominal. On reverse Doppler the uplink
/// nominal moves the other way; on normal Doppler both legs move together.
/// </summary>
public static class PassbandTrimMath
{
    public const double LimitKHz = 100.0;

    public static (double DownlinkAdjustKHz, double UplinkAdjustKHz) ApplyDownlinkNudge(
        double currentDownlinkAdjustKHz,
        double currentUplinkAdjustKHz,
        double downlinkDeltaKHz,
        bool reverse)
    {
        var newDown = Math.Clamp(currentDownlinkAdjustKHz + downlinkDeltaKHz, -LimitKHz, LimitKHz);
        var uplinkDelta = reverse ? -downlinkDeltaKHz : downlinkDeltaKHz;
        var newUp = Math.Clamp(currentUplinkAdjustKHz + uplinkDelta, -LimitKHz, LimitKHz);
        return (newDown, newUp);
    }
}
