using OscarWatch.Core.Models;

namespace OscarWatch.Core.Radio;

public static class DopplerFrequencyCalculator
{
    private const double SpeedOfLightKmPerSec = 299792.458;

    /// <summary>
    /// Applies the same doppler formula to downlink and uplink for NOR and REV.
    /// REV passband coupling is handled outside this type (Main dial mutates passband baselines).
    /// Receive/transmit offsets and passband trim adjust satellite nominals; doppler is applied on the radio row only.
    /// </summary>
    public static CorrectedFrequencies Compute(
        SatelliteTransponderMode mode,
        double rangeRateKmPerSec,
        double receiveOffsetKHz,
        double transmitOffsetKHz = 0,
        double passbandDownlinkAdjustKHz = 0,
        double passbandUplinkAdjustKHz = 0,
        DopplerStrategy strategy = DopplerStrategy.Full,
        double? transmitRangeRateKmPerSec = null)
    {
        var isBeaconOnly = mode.IsBeaconOnly;
        var txRangeRate = transmitRangeRateKmPerSec ?? rangeRateKmPerSec;

        var downlinkBase = mode.DownlinkKHz + receiveOffsetKHz + passbandDownlinkAdjustKHz;
        var uplinkBase = mode.UplinkKHz + transmitOffsetKHz + passbandUplinkAdjustKHz;

        if (strategy == DopplerStrategy.RxIsofrequency)
        {
            if (SupportsRxIsofrequency(mode))
            {
                return ComputeRxIsofrequency(
                    mode,
                    downlinkBase,
                    uplinkBase,
                    rangeRateKmPerSec,
                    txRangeRate);
            }

            strategy = DopplerStrategy.UplinkOnly;
        }

        var applyRxDoppler = strategy != DopplerStrategy.UplinkOnly;
        var applyTxDoppler = !isBeaconOnly && strategy != DopplerStrategy.DownlinkOnly;

        var shiftDown = applyRxDoppler ? ComputeShiftKHz(downlinkBase, rangeRateKmPerSec) : 0;
        var shiftUp = applyTxDoppler ? ComputeShiftKHz(uplinkBase, txRangeRate) : 0;

        var radioRx = downlinkBase + shiftDown;
        var radioTx = isBeaconOnly ? 0 : uplinkBase - shiftUp;

        return new CorrectedFrequencies(
            RadioTransmitKHz: radioTx,
            RadioReceiveKHz: radioRx,
            SatelliteTransmitKHz: uplinkBase,
            SatelliteReceiveKHz: downlinkBase,
            DopplerShiftKHz: shiftDown,
            IsBeaconOnly: isBeaconOnly);
    }

    /// <summary>
    /// True when <see cref="DopplerStrategy.RxIsofrequency"/> applies to this mode: a translating linear
    /// transponder with a USB, LSB or CW downlink. Data modes (FT4, FT8 and other DATA-USB/DATA-LSB
    /// entries) stay on the standard Doppler methods, as do FM, beacons and fixed-frequency digipeaters.
    /// </summary>
    public static bool SupportsRxIsofrequency(SatelliteTransponderMode mode)
    {
        if (mode.IsBeaconOnly || !SetupVfosPolicy.IsLinearMode(mode.DownlinkMode))
            return false;

        if (Math.Abs(mode.UplinkKHz - mode.DownlinkKHz) < 0.001)
            return false;

        var type = mode.Type;
        return !type.Contains("Digipeater", StringComparison.OrdinalIgnoreCase)
            && !type.Contains("FT4", StringComparison.OrdinalIgnoreCase)
            && !type.Contains("FT8", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Centre frequency whose Doppler rate matches the uplink slew in RX isofrequency, for the adaptive
    /// CAT threshold. The uplink carries both legs: uplink plus downlink on NOR, their difference on REV.
    /// </summary>
    public static double RxIsofrequencyUplinkSlewCentreKHz(SatelliteTransponderMode mode) =>
        mode.DopplerCorrection == DopplerCorrection.Reverse
            ? Math.Abs(mode.UplinkKHz - mode.DownlinkKHz)
            : mode.UplinkKHz + mode.DownlinkKHz;

    /// <summary>
    /// The RX stays on the parked frequency (no downlink Doppler), so the satellite frequency heard there
    /// moves with Doppler. The uplink is set to the satellite frequency that the transponder translates
    /// onto that heard frequency (same direction on NOR, opposite on REV), then corrected for its own
    /// Doppler, so the operator's signal comes back on the RX dial.
    /// </summary>
    private static CorrectedFrequencies ComputeRxIsofrequency(
        SatelliteTransponderMode mode,
        double downlinkBase,
        double uplinkBase,
        double rangeRateKmPerSec,
        double txRangeRate)
    {
        var heardDownlinkKHz = downlinkBase - ComputeShiftKHz(downlinkBase, rangeRateKmPerSec);
        var heardDeltaKHz = heardDownlinkKHz - downlinkBase;
        var satelliteUplinkKHz = mode.DopplerCorrection == DopplerCorrection.Reverse
            ? uplinkBase - heardDeltaKHz
            : uplinkBase + heardDeltaKHz;

        return new CorrectedFrequencies(
            RadioTransmitKHz: satelliteUplinkKHz - ComputeShiftKHz(satelliteUplinkKHz, txRangeRate),
            RadioReceiveKHz: downlinkBase,
            SatelliteTransmitKHz: satelliteUplinkKHz,
            SatelliteReceiveKHz: heardDownlinkKHz,
            DopplerShiftKHz: 0,
            IsBeaconOnly: false);
    }

    private static double ComputeShiftKHz(double centerKHz, double rangeRateKmPerSec) =>
        centerKHz * (-rangeRateKmPerSec / SpeedOfLightKmPerSec);
}
