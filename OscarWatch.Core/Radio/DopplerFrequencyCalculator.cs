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

        var linearCombined = SupportsLinearCombinedDoppler(mode);

        if (linearCombined
            && (strategy == DopplerStrategy.UplinkOnly || strategy == DopplerStrategy.RxIsofrequency))
        {
            return ComputeRxCombinedUplink(
                mode,
                downlinkBase,
                uplinkBase,
                rangeRateKmPerSec,
                txRangeRate);
        }

        if (linearCombined && strategy == DopplerStrategy.DownlinkOnly)
        {
            return ComputeTxCombinedDownlink(
                mode,
                downlinkBase,
                uplinkBase,
                rangeRateKmPerSec,
                txRangeRate);
        }

        if (strategy == DopplerStrategy.RxIsofrequency)
            strategy = DopplerStrategy.UplinkOnly;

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
    /// True on translating linear transponders with USB, LSB or CW on both legs. Combined TX/RX fixed
    /// Doppler applies here. Data modes, FM, beacons, digipeaters and cross-mode rows stay on standard control.
    /// </summary>
    public static bool SupportsLinearCombinedDoppler(SatelliteTransponderMode mode) =>
        SupportsRxIsofrequency(mode);

    /// <summary>
    /// True when legacy <see cref="DopplerStrategy.RxIsofrequency"/> applied to this mode.
    /// </summary>
    public static bool SupportsRxIsofrequency(SatelliteTransponderMode mode)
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
    /// Centre frequency whose Doppler rate matches the combined slew on the moving leg in RX fixed
    /// (uplink) or TX fixed (downlink). NOR sums both legs; REV uses their separation.
    /// </summary>
    public static double LinearCombinedSlewCentreKHz(SatelliteTransponderMode mode) =>
        mode.DopplerCorrection == DopplerCorrection.Reverse
            ? Math.Abs(mode.UplinkKHz - mode.DownlinkKHz)
            : mode.UplinkKHz + mode.DownlinkKHz;

    /// <summary>
    /// Centre frequency whose Doppler rate matches the uplink slew in RX fixed on linear transponders.
    /// </summary>
    public static double RxIsofrequencyUplinkSlewCentreKHz(SatelliteTransponderMode mode) =>
        LinearCombinedSlewCentreKHz(mode);

    /// <summary>
    /// Inputs for <see cref="DopplerAdaptiveThreshold.EstimateMaxSlewHzPerSec"/> under the strategy actually
    /// in effect. RX fixed writes the TX leg at the combined rate; TX fixed writes the RX leg likewise.
    /// Shared by the CAT adaptive threshold and the Doppler pass log.
    /// </summary>
    public static (double UplinkCentreKHz, DopplerStrategy Strategy) ResolveSlewInputs(
        SatelliteTransponderMode mode,
        DopplerStrategy strategy)
    {
        if (SupportsLinearCombinedDoppler(mode))
        {
            if (strategy is DopplerStrategy.UplinkOnly or DopplerStrategy.RxIsofrequency)
                return (LinearCombinedSlewCentreKHz(mode), DopplerStrategy.UplinkOnly);

            if (strategy == DopplerStrategy.DownlinkOnly)
                return (LinearCombinedSlewCentreKHz(mode), DopplerStrategy.DownlinkOnly);
        }

        return (mode.UplinkKHz, strategy);
    }

    /// <summary>
    /// RX fixed on a linear transponder: downlink parked, uplink carries uplink plus reflected downlink Doppler.
    /// </summary>
    private static CorrectedFrequencies ComputeRxCombinedUplink(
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

    /// <summary>
    /// TX fixed on a linear transponder: uplink parked, downlink carries downlink plus reflected uplink Doppler.
    /// </summary>
    private static CorrectedFrequencies ComputeTxCombinedDownlink(
        SatelliteTransponderMode mode,
        double downlinkBase,
        double uplinkBase,
        double rangeRateKmPerSec,
        double txRangeRate)
    {
        var downlinkShiftKHz = ComputeShiftKHz(downlinkBase, rangeRateKmPerSec);
        var reflectedUplinkShiftKHz = ComputeShiftKHz(uplinkBase, txRangeRate);
        var combinedRxShiftKHz = downlinkShiftKHz + reflectedUplinkShiftKHz;

        return new CorrectedFrequencies(
            RadioTransmitKHz: uplinkBase,
            RadioReceiveKHz: downlinkBase + combinedRxShiftKHz,
            SatelliteTransmitKHz: uplinkBase - ComputeShiftKHz(uplinkBase, rangeRateKmPerSec),
            SatelliteReceiveKHz: downlinkBase,
            DopplerShiftKHz: combinedRxShiftKHz,
            IsBeaconOnly: false);
    }

    private static double ComputeShiftKHz(double centerKHz, double rangeRateKmPerSec) =>
        centerKHz * (-rangeRateKmPerSec / SpeedOfLightKmPerSec);
}