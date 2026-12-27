using OscarWatch.Core.Models;

namespace OscarWatch.Core.Radio;

public static class DopplerFrequencyCalculator
{
    private const double SpeedOfLightKmPerSec = 299792.458;

    /// <summary>
    /// Full corrects each leg independently. On a linear transponder, a fixed radio dial
    /// lets the signal move in the passband, so the other dial must follow both shifts.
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

        if (strategy is DopplerStrategy.DownlinkOnly or DopplerStrategy.UplinkOnly
            && SupportsTwoWayDoppler(mode))
        {
            return strategy == DopplerStrategy.DownlinkOnly
                ? ComputeTxFixed(mode, downlinkBase, uplinkBase, rangeRateKmPerSec)
                : ComputeRxFixed(mode, downlinkBase, uplinkBase, rangeRateKmPerSec, txRangeRate);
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
    /// True when either fixed dial can use two-way Doppler: a translating linear
    /// transponder with USB, LSB or CW on both the downlink and the uplink. Data modes (FT4, FT8 and other
    /// DATA-USB/DATA-LSB entries) stay on the standard Doppler methods, as do FM, beacons, fixed-frequency
    /// digipeaters and cross-mode rows with an FM or data uplink.
    /// </summary>
    public static bool SupportsTwoWayDoppler(SatelliteTransponderMode mode)
    {
        if (mode.IsBeaconOnly
            || !SetupVfosPolicy.IsLinearMode(mode.DownlinkMode)
            || !SetupVfosPolicy.IsLinearMode(mode.UplinkMode))
            return false;

        if (Math.Abs(mode.UplinkKHz - mode.DownlinkKHz) < 0.001)
            return false;

        var type = mode.Type;
        return !type.Contains("Digipeater", StringComparison.OrdinalIgnoreCase)
            && !type.Contains("FT4", StringComparison.OrdinalIgnoreCase)
            && !type.Contains("FT8", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The moving dial carries both legs: their sum on NOR, their separation on REV.
    /// </summary>
    public static double FixedDialSlewCentreKHz(SatelliteTransponderMode mode) =>
        mode.DopplerCorrection == DopplerCorrection.Reverse
            ? Math.Abs(mode.UplinkKHz - mode.DownlinkKHz)
            : mode.UplinkKHz + mode.DownlinkKHz;

    /// <summary>
    /// Use the combined centre on the moving leg for both the CAT threshold and the pass log.
    /// </summary>
    public static (double DownlinkCentreKHz, double UplinkCentreKHz) ResolveSlewInputs(
        SatelliteTransponderMode mode,
        DopplerStrategy strategy)
    {
        if (strategy == DopplerStrategy.Full || !SupportsTwoWayDoppler(mode))
            return (mode.DownlinkKHz, mode.UplinkKHz);

        var combined = FixedDialSlewCentreKHz(mode);
        return strategy == DopplerStrategy.DownlinkOnly
            ? (combined, mode.UplinkKHz)
            : (mode.DownlinkKHz, combined);
    }

    private static CorrectedFrequencies ComputeTxFixed(
        SatelliteTransponderMode mode,
        double downlinkBase,
        double uplinkBase,
        double rxRangeRate)
    {
        // TX is stationary. Predict the whole return path at the instant the RX write takes effect.
        var uplinkShift = ComputeShiftKHz(uplinkBase, rxRangeRate);
        var satelliteDownlink = mode.DopplerCorrection == DopplerCorrection.Reverse
            ? downlinkBase - uplinkShift
            : downlinkBase + uplinkShift;
        var radioRx = satelliteDownlink + ComputeShiftKHz(satelliteDownlink, rxRangeRate);

        return new CorrectedFrequencies(
            RadioTransmitKHz: uplinkBase,
            RadioReceiveKHz: radioRx,
            SatelliteTransmitKHz: uplinkBase + uplinkShift,
            SatelliteReceiveKHz: satelliteDownlink,
            DopplerShiftKHz: radioRx - downlinkBase,
            IsBeaconOnly: false);
    }

    /// <summary>
    /// The RX stays on the parked frequency (no downlink Doppler), so the satellite frequency heard there
    /// moves with Doppler. The uplink is set to the satellite frequency that the transponder translates
    /// onto that heard frequency (same direction on NOR, opposite on REV), then corrected for its own
    /// Doppler, so the operator's signal comes back on the RX dial.
    /// Both halves of the uplink correction use the TX range rate, so they predict the same instant (the
    /// one at which the TX VFO write takes effect) when CAT lead gives the RX and TX legs different rates.
    /// The RX rate is used only for the heard frequency shown on the panel.
    /// </summary>
    private static CorrectedFrequencies ComputeRxFixed(
        SatelliteTransponderMode mode,
        double downlinkBase,
        double uplinkBase,
        double rangeRateKmPerSec,
        double txRangeRate)
    {
        var heardDownlinkKHz = downlinkBase - ComputeShiftKHz(downlinkBase, rangeRateKmPerSec);
        var heardDeltaKHz = -ComputeShiftKHz(downlinkBase, txRangeRate);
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
