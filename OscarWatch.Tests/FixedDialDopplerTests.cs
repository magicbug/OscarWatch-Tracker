using OscarWatch.Core.Models;
using OscarWatch.Core.Radio;

namespace OscarWatch.Tests;

/// <summary>
/// Fixed-dial Doppler on translating linear transponders.
/// </summary>
public class FixedDialDopplerTests
{
    private const double C = 299792.458;

    /// <summary>
    /// The operator's signal, sent on the computed radio TX, crosses the transponder and returns on the
    /// radio RX dial within 2 Hz, including a coupled +3.2 kHz passband trim.
    /// With different CAT delays the moving dial determines the time of the round trip.
    /// </summary>
    [Theory]
    [InlineData("NOR", 145_900.0, 435_850.0, 6.5, 6.5, "USB")]
    [InlineData("NOR", 145_900.0, 435_850.0, -6.5, -6.5, "USB")]
    [InlineData("NOR", 435_150.0, 145_950.0, 4.0, 4.0, "CW")]
    [InlineData("REV", 435_250.0, 145_960.0, 6.5, 6.5, "USB")]
    [InlineData("REV", 435_250.0, 145_960.0, -6.5, -6.5, "USB")]
    [InlineData("REV", 145_937.0, 435_667.0, -3.0, -3.0, "USB")]
    [InlineData("REV", 435_250.0, 145_960.0, 0.0, 0.0, "LSB")]
    [InlineData("REV", 432_150.0, 145_950.0, 5.5, 5.5, "CW")]
    // Unequal RX and TX rates (TX lead further ahead, or a second radio with a longer CAT delay).
    [InlineData("NOR", 145_900.0, 435_850.0, 6.5, 6.2, "USB")]
    [InlineData("NOR", 145_900.0, 435_850.0, -1.0, 1.0, "USB")]
    [InlineData("REV", 145_937.0, 435_667.0, -3.0, -3.4, "USB")]
    [InlineData("REV", 435_250.0, 145_960.0, 0.5, -0.5, "LSB")]
    [InlineData("REV", 432_150.0, 145_950.0, 5.5, 5.1, "CW")]
    public void Own_signal_returns_on_the_rx_dial_with_either_dial_fixed(
        string sense, double uplinkKHz, double downlinkKHz, double rangeRate, double txRangeRate, string downlinkMode)
    {
        var mode = Linear(sense, uplinkKHz, downlinkKHz, downlinkMode);
        Assert.True(DopplerFrequencyCalculator.SupportsTwoWayDoppler(mode));

        var uplinkTrim = sense == "REV" ? -3.2 : 3.2;
        CorrectedFrequencies Compute(DopplerStrategy strategy) => DopplerFrequencyCalculator.Compute(
            mode, rangeRate, 0, 0,
            passbandDownlinkAdjustKHz: 3.2,
            passbandUplinkAdjustKHz: uplinkTrim,
            strategy: strategy,
            transmitRangeRateKmPerSec: txRangeRate);

        var rxFixed = Compute(DopplerStrategy.UplinkOnly);
        Assert.Equal(downlinkKHz + 3.2, rxFixed.RadioReceiveKHz, 6);
        Assert.Equal(0, rxFixed.DopplerShiftKHz);
        CheckReturn(rxFixed, txRangeRate);

        var txFixed = Compute(DopplerStrategy.DownlinkOnly);
        Assert.Equal(uplinkKHz + uplinkTrim, txFixed.RadioTransmitKHz, 6);
        Assert.Equal(txFixed.RadioReceiveKHz - (downlinkKHz + 3.2), txFixed.DopplerShiftKHz, 6);
        CheckReturn(txFixed, rangeRate, checkSatelliteRow: true);

        void CheckReturn(CorrectedFrequencies result, double rate, bool checkSatelliteRow = false)
        {
            var factor = 1 - rate / C;
            var atSatelliteUplink = result.RadioTransmitKHz * factor;
            var satelliteDownlink = sense == "REV"
                ? downlinkKHz - (atSatelliteUplink - uplinkKHz)
                : downlinkKHz + (atSatelliteUplink - uplinkKHz);
            var heardOnGround = satelliteDownlink * factor;
            Assert.InRange((heardOnGround - result.RadioReceiveKHz) * 1000.0, -2.0, 2.0);
            if (checkSatelliteRow)
            {
                Assert.Equal(atSatelliteUplink, result.SatelliteTransmitKHz, 6);
                Assert.Equal(satelliteDownlink, result.SatelliteReceiveKHz, 6);
            }
        }
    }

    [Fact]
    public void Heard_frequency_uses_the_rx_rate_and_the_uplink_uses_the_tx_rate()
    {
        var mode = Linear("REV", 145_937.61, 435_667, "USB");

        var equal = DopplerFrequencyCalculator.Compute(
            mode, 5.0, 0, strategy: DopplerStrategy.UplinkOnly, transmitRangeRateKmPerSec: 5.0);
        var split = DopplerFrequencyCalculator.Compute(
            mode, 5.0, 0, strategy: DopplerStrategy.UplinkOnly, transmitRangeRateKmPerSec: 4.0);

        // Display: the satellite frequency heard on the parked dial follows the RX rate only.
        Assert.Equal(equal.SatelliteReceiveKHz, split.SatelliteReceiveKHz, 9);
        Assert.Equal(mode.DownlinkKHz * (1 + 5.0 / C), split.SatelliteReceiveKHz, 6);
        // The uplink follows the TX rate on both halves of its correction.
        Assert.NotEqual(equal.RadioTransmitKHz, split.RadioTransmitKHz);
        Assert.Equal(mode.DownlinkKHz, split.RadioReceiveKHz, 9);
    }

    [Fact]
    public void Rs44_approach_uses_the_difference_for_both_fixed_dials_without_changing_full()
    {
        var mode = Linear("REV", 145_937.61, 435_667, "USB");

        var full = DopplerFrequencyCalculator.Compute(mode, -5.0, 0);
        var rxFixed = DopplerFrequencyCalculator.Compute(mode, -5.0, 0, strategy: DopplerStrategy.UplinkOnly);
        var txFixed = DopplerFrequencyCalculator.Compute(mode, -5.0, 0, strategy: DopplerStrategy.DownlinkOnly);

        Assert.Equal(435_674.266, full.RadioReceiveKHz, 3);
        Assert.Equal(145_935.176, full.RadioTransmitKHz, 3);
        Assert.Equal(435_671.832, txFixed.RadioReceiveKHz, 3);
        Assert.Equal(145_942.442, rxFixed.RadioTransmitKHz, 3);
    }

    public static TheoryData<SatelliteTransponderMode> StandardDopplerModes() => new()
    {
        // FT4 and FT8 entries use data modes.
        new SatelliteTransponderMode
        {
            Type = "FT4", UplinkKHz = 145_993.61, DownlinkKHz = 435_611,
            UplinkMode = "DATA-LSB", DownlinkMode = "DATA-USB", Doppler = "REV"
        },
        new SatelliteTransponderMode
        {
            Type = "FT8", UplinkKHz = 2_400_040, DownlinkKHz = 10_489_540,
            UplinkMode = "DATA-USB", DownlinkMode = "DATA-USB", Doppler = "NOR"
        },
        // Named FT4/FT8 even if the database lists a plain sideband.
        new SatelliteTransponderMode
        {
            Type = "FT4 calling", UplinkKHz = 145_993.61, DownlinkKHz = 435_611,
            UplinkMode = "LSB", DownlinkMode = "USB", Doppler = "REV"
        },
        new SatelliteTransponderMode
        {
            Type = "Digipeater", UplinkKHz = 435_309.3, DownlinkKHz = 435_309.3,
            UplinkMode = "USB", DownlinkMode = "USB", Doppler = "NOR"
        },
        new SatelliteTransponderMode
        {
            Type = "FM Voice", UplinkKHz = 145_850, DownlinkKHz = 436_795,
            UplinkMode = "FM", DownlinkMode = "FM", Doppler = "NOR"
        },
        new SatelliteTransponderMode
        {
            Type = "Beacon", DownlinkKHz = 435_850, DownlinkMode = "CW", Doppler = "NOR"
        },
        // Cross-mode rows: a linear downlink with an FM or data uplink is not a linear transponder.
        new SatelliteTransponderMode
        {
            Type = "Cross-mode", UplinkKHz = 145_880, DownlinkKHz = 435_880,
            UplinkMode = "FM", DownlinkMode = "USB", Doppler = "NOR"
        },
        new SatelliteTransponderMode
        {
            Type = "Cross-mode data", UplinkKHz = 145_880, DownlinkKHz = 435_880,
            UplinkMode = "DATA-USB", DownlinkMode = "USB", Doppler = "NOR"
        },
        new SatelliteTransponderMode
        {
            Type = "Cross-mode CW", UplinkKHz = 145_880, DownlinkKHz = 435_880,
            UplinkMode = "DATA-LSB", DownlinkMode = "CW", Doppler = "REV"
        }
    };

    [Theory]
    [MemberData(nameof(StandardDopplerModes))]
    public void Data_fm_beacon_digipeater_and_cross_mode_rows_keep_single_leg_correction(SatelliteTransponderMode mode)
    {
        Assert.False(DopplerFrequencyCalculator.SupportsTwoWayDoppler(mode));

        var rxFixed = DopplerFrequencyCalculator.Compute(
            mode, 5.0, 0.5, strategy: DopplerStrategy.UplinkOnly, transmitRangeRateKmPerSec: 4.8);

        var txFixed = DopplerFrequencyCalculator.Compute(
            mode, 5.0, 0.5, strategy: DopplerStrategy.DownlinkOnly, transmitRangeRateKmPerSec: 4.8);
        var full = DopplerFrequencyCalculator.Compute(mode, 5.0, 0.5, transmitRangeRateKmPerSec: 4.8);
        Assert.Equal(full.RadioTransmitKHz, rxFixed.RadioTransmitKHz);
        Assert.Equal(mode.DownlinkKHz + 0.5, rxFixed.RadioReceiveKHz);
        Assert.Equal(full.RadioReceiveKHz, txFixed.RadioReceiveKHz);
        Assert.Equal(mode.UplinkKHz, txFixed.RadioTransmitKHz);

        // The pass log and the adaptive threshold see RX fixed on its nominal uplink.
        Assert.Equal(
            (mode.DownlinkKHz, mode.UplinkKHz),
            DopplerFrequencyCalculator.ResolveSlewInputs(mode, DopplerStrategy.UplinkOnly));
    }

    [Fact]
    public void Adaptive_threshold_slew_centre_carries_both_legs()
    {
        var nor = Linear("NOR", 145_900, 435_850, "USB");
        var rev = Linear("REV", 145_937.61, 435_667, "USB");

        Assert.Equal(145_900 + 435_850, DopplerFrequencyCalculator.FixedDialSlewCentreKHz(nor), 6);
        Assert.Equal(435_667 - 145_937.61, DopplerFrequencyCalculator.FixedDialSlewCentreKHz(rev), 6);
    }

    [Fact]
    public void Slew_inputs_use_the_combined_centre_only_for_the_moving_leg()
    {
        var rev = Linear("REV", 145_937.61, 435_667, "USB");

        const double combined = 435_667 - 145_937.61;
        Assert.Equal(
            (rev.DownlinkKHz, combined),
            DopplerFrequencyCalculator.ResolveSlewInputs(rev, DopplerStrategy.UplinkOnly));
        Assert.Equal(
            (combined, rev.UplinkKHz),
            DopplerFrequencyCalculator.ResolveSlewInputs(rev, DopplerStrategy.DownlinkOnly));
        Assert.Equal(
            (rev.DownlinkKHz, rev.UplinkKHz),
            DopplerFrequencyCalculator.ResolveSlewInputs(rev, DopplerStrategy.Full));
    }

    private static SatelliteTransponderMode Linear(string sense, double uplinkKHz, double downlinkKHz, string downlinkMode) =>
        new()
        {
            Type = "SSB Transponder",
            UplinkKHz = uplinkKHz,
            DownlinkKHz = downlinkKHz,
            UplinkMode = downlinkMode == "CW" ? "CW" : sense == "REV" ? "LSB" : "USB",
            DownlinkMode = downlinkMode,
            Doppler = sense
        };
}
