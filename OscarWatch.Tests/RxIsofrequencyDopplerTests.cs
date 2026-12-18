using OscarWatch.Core.Models;
using OscarWatch.Core.Radio;
using OscarWatch.Rig;

namespace OscarWatch.Tests;

/// <summary>
/// RX isofrequency (issue #327): RX parked with no Doppler, uplink set so the operator's own signal
/// returns on the parked RX frequency. Linear transponders with USB, LSB or CW on both legs only.
/// </summary>
public class RxIsofrequencyDopplerTests
{
    private const double C = 299792.458;

    /// <summary>
    /// The operator's signal, sent on the computed radio TX, crosses the transponder and returns on the
    /// radio RX dial within 2 Hz at any range rate, including a coupled +3.2 kHz passband trim.
    /// The TX range rate may differ from the RX one (CAT lead with different RX and TX delays, or two
    /// radios): the signal crosses the satellite at the instant the TX write takes effect, so both legs
    /// of its path see the TX rate, and the return must still land on the parked dial.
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
    public void Own_signal_returns_on_the_parked_rx_frequency(
        string sense, double uplinkKHz, double downlinkKHz, double rangeRate, double txRangeRate, string downlinkMode)
    {
        var mode = Linear(sense, uplinkKHz, downlinkKHz, downlinkMode);
        Assert.True(DopplerFrequencyCalculator.SupportsRxIsofrequency(mode));

        // Coupled NOR/REV, as the RX dial capture and on-screen passband tune apply it.
        var r = DopplerFrequencyCalculator.Compute(
            mode, rangeRate, 0, 0,
            passbandDownlinkAdjustKHz: 3.2,
            passbandUplinkAdjustKHz: sense == "REV" ? -3.2 : 3.2,
            strategy: DopplerStrategy.RxIsofrequency,
            transmitRangeRateKmPerSec: txRangeRate);

        var k = -txRangeRate / C;
        var atSatelliteUplink = r.RadioTransmitKHz * (1 + k);
        var satelliteDownlink = sense == "REV"
            ? downlinkKHz - (atSatelliteUplink - uplinkKHz)
            : downlinkKHz + (atSatelliteUplink - uplinkKHz);
        var heardOnGround = satelliteDownlink * (1 + k);

        Assert.Equal(downlinkKHz + 3.2, r.RadioReceiveKHz, 6);
        Assert.InRange((heardOnGround - r.RadioReceiveKHz) * 1000.0, -2.0, 2.0);
    }

    [Fact]
    public void Heard_frequency_uses_the_rx_rate_and_the_uplink_uses_the_tx_rate()
    {
        var mode = Linear("REV", 145_937.61, 435_667, "USB");

        var equal = DopplerFrequencyCalculator.Compute(
            mode, 5.0, 0, strategy: DopplerStrategy.RxIsofrequency, transmitRangeRateKmPerSec: 5.0);
        var split = DopplerFrequencyCalculator.Compute(
            mode, 5.0, 0, strategy: DopplerStrategy.RxIsofrequency, transmitRangeRateKmPerSec: 4.0);

        // Display: the satellite frequency heard on the parked dial follows the RX rate only.
        Assert.Equal(equal.SatelliteReceiveKHz, split.SatelliteReceiveKHz, 9);
        Assert.Equal(mode.DownlinkKHz * (1 + 5.0 / C), split.SatelliteReceiveKHz, 6);
        // The uplink follows the TX rate on both halves of its correction.
        Assert.NotEqual(equal.RadioTransmitKHz, split.RadioTransmitKHz);
        Assert.Equal(mode.DownlinkKHz, split.RadioReceiveKHz, 9);
    }

    [Fact]
    public void Rx_fixed_is_unchanged_and_differs_from_isofrequency()
    {
        var mode = Linear("REV", 145_937.61, 435_667, "USB");

        var full = DopplerFrequencyCalculator.Compute(mode, 5.0, 0, strategy: DopplerStrategy.Full);
        var rxFixed = DopplerFrequencyCalculator.Compute(mode, 5.0, 0, strategy: DopplerStrategy.UplinkOnly);
        var iso = DopplerFrequencyCalculator.Compute(mode, 5.0, 0, strategy: DopplerStrategy.RxIsofrequency);

        Assert.Equal(full.RadioTransmitKHz, rxFixed.RadioTransmitKHz, 6);
        Assert.Equal(mode.DownlinkKHz, rxFixed.RadioReceiveKHz, 6);
        Assert.Equal(mode.DownlinkKHz, iso.RadioReceiveKHz, 6);
        Assert.NotEqual(rxFixed.RadioTransmitKHz, iso.RadioTransmitKHz);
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
    public void Data_fm_beacon_digipeater_and_cross_mode_rows_keep_rx_fixed(SatelliteTransponderMode mode)
    {
        Assert.False(DopplerFrequencyCalculator.SupportsRxIsofrequency(mode));

        var rxFixed = DopplerFrequencyCalculator.Compute(
            mode, 5.0, 0.5, strategy: DopplerStrategy.UplinkOnly, transmitRangeRateKmPerSec: 4.8);
        var iso = DopplerFrequencyCalculator.Compute(
            mode, 5.0, 0.5, strategy: DopplerStrategy.RxIsofrequency, transmitRangeRateKmPerSec: 4.8);

        Assert.Equal(rxFixed, iso);

        // The pass log and the adaptive threshold see RX fixed on its nominal uplink.
        Assert.Equal(
            (mode.UplinkKHz, DopplerStrategy.UplinkOnly),
            DopplerFrequencyCalculator.ResolveSlewInputs(mode, DopplerStrategy.RxIsofrequency));
    }

    [Fact]
    public void Adaptive_threshold_slew_centre_carries_both_legs()
    {
        var nor = Linear("NOR", 145_900, 435_850, "USB");
        var rev = Linear("REV", 145_937.61, 435_667, "USB");

        Assert.Equal(145_900 + 435_850, DopplerFrequencyCalculator.RxIsofrequencyUplinkSlewCentreKHz(nor), 6);
        Assert.Equal(435_667 - 145_937.61, DopplerFrequencyCalculator.RxIsofrequencyUplinkSlewCentreKHz(rev), 6);
    }

    [Fact]
    public void Slew_inputs_are_shared_and_unchanged_for_the_standard_strategies()
    {
        var rev = Linear("REV", 145_937.61, 435_667, "USB");

        // RX isofrequency: CAT writes the TX leg only (as RX fixed), slewing at the combined centre.
        Assert.Equal(
            (435_667 - 145_937.61, DopplerStrategy.UplinkOnly),
            DopplerFrequencyCalculator.ResolveSlewInputs(rev, DopplerStrategy.RxIsofrequency));

        foreach (var strategy in new[] { DopplerStrategy.Full, DopplerStrategy.DownlinkOnly, DopplerStrategy.UplinkOnly })
            Assert.Equal((rev.UplinkKHz, strategy), DopplerFrequencyCalculator.ResolveSlewInputs(rev, strategy));
    }

    [Fact]
    public void Cat_writes_treat_isofrequency_as_rx_fixed()
    {
        Assert.Equal(DopplerStrategy.UplinkOnly, RigController.ResolveWriteStrategy(DopplerStrategy.RxIsofrequency));
        Assert.Equal(DopplerStrategy.Full, RigController.ResolveWriteStrategy(DopplerStrategy.Full));
        Assert.Equal(DopplerStrategy.DownlinkOnly, RigController.ResolveWriteStrategy(DopplerStrategy.DownlinkOnly));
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
