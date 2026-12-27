using OscarWatch.Core.Models;
using OscarWatch.Core.Radio;
using OscarWatch.Core.Services;
using OscarWatch.Rig;

namespace OscarWatch.Tests;

/// <summary>
/// Linear SSB/CW transponders: TX fixed applies combined Doppler on RX; RX fixed (and legacy ISO) on TX.
/// </summary>
public class LinearCombinedDopplerTests
{
    private const double C = 299792.458;

    [Theory]
    [InlineData("NOR", 145_900.0, 435_850.0, 6.5, 6.5, "USB")]
    [InlineData("NOR", 145_900.0, 435_850.0, -6.5, -6.5, "USB")]
    [InlineData("NOR", 435_150.0, 145_950.0, 4.0, 4.0, "CW")]
    [InlineData("REV", 435_250.0, 145_960.0, 6.5, 6.5, "USB")]
    [InlineData("REV", 435_250.0, 145_960.0, -6.5, -6.5, "USB")]
    [InlineData("REV", 145_937.0, 435_667.0, -3.0, -3.0, "USB")]
    [InlineData("REV", 435_250.0, 145_960.0, 0.0, 0.0, "LSB")]
    [InlineData("REV", 432_150.0, 145_950.0, 5.5, 5.5, "CW")]
    [InlineData("NOR", 145_900.0, 435_850.0, 6.5, 6.2, "USB")]
    [InlineData("NOR", 145_900.0, 435_850.0, -1.0, 1.0, "USB")]
    [InlineData("REV", 145_937.0, 435_667.0, -3.0, -3.4, "USB")]
    [InlineData("REV", 435_250.0, 145_960.0, 0.5, -0.5, "LSB")]
    [InlineData("REV", 432_150.0, 145_950.0, 5.5, 5.1, "CW")]
    public void Rx_fixed_own_signal_returns_on_the_parked_rx_frequency(
        string sense, double uplinkKHz, double downlinkKHz, double rangeRate, double txRangeRate, string downlinkMode)
    {
        var mode = Linear(sense, uplinkKHz, downlinkKHz, downlinkMode);
        Assert.True(DopplerFrequencyCalculator.SupportsLinearCombinedDoppler(mode));

        var r = DopplerFrequencyCalculator.Compute(
            mode, rangeRate, 0, 0,
            passbandDownlinkAdjustKHz: 3.2,
            passbandUplinkAdjustKHz: sense == "REV" ? -3.2 : 3.2,
            strategy: DopplerStrategy.UplinkOnly,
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

    [Theory]
    [InlineData(6.5, 6.5)]
    [InlineData(-6.5, -6.5)]
    [InlineData(6.5, 6.2)]
    [InlineData(-1.0, 1.0)]
    public void Tx_fixed_own_echo_matches_combined_rx_on_nor(double rangeRate, double txRangeRate)
    {
        const double uplinkKHz = 145_900.0;
        const double downlinkKHz = 435_850.0;
        var mode = Linear("NOR", uplinkKHz, downlinkKHz, "USB");

        var r = DopplerFrequencyCalculator.Compute(
            mode, rangeRate, 0, 0,
            passbandDownlinkAdjustKHz: 3.2,
            passbandUplinkAdjustKHz: 3.2,
            strategy: DopplerStrategy.DownlinkOnly,
            transmitRangeRateKmPerSec: txRangeRate);

        var kTx = -txRangeRate / C;
        var kRx = -rangeRate / C;
        var atSatelliteUplink = r.RadioTransmitKHz * (1 + kTx);
        var satelliteDownlink = downlinkKHz + (atSatelliteUplink - uplinkKHz);
        var heardOnDial = satelliteDownlink * (1 + kRx);

        Assert.Equal(uplinkKHz + 3.2, r.RadioTransmitKHz, 6);
        Assert.InRange((heardOnDial - r.RadioReceiveKHz) * 1000.0, -2.0, 2.0);
    }

    [Theory]
    [InlineData("REV", 145_937.0, 435_667.0, -3.0, -3.0, "USB")]
    [InlineData("REV", 145_937.0, 435_667.0, -3.0, -3.4, "USB")]
    [InlineData("REV", 435_250.0, 145_960.0, 0.5, -0.5, "LSB")]
    public void Tx_fixed_parks_uplink_and_applies_combined_rx_on_rev(
        string sense, double uplinkKHz, double downlinkKHz, double rangeRate, double txRangeRate, string downlinkMode)
    {
        var mode = Linear(sense, uplinkKHz, downlinkKHz, downlinkMode);
        const double passbandKHz = 3.2;

        var r = DopplerFrequencyCalculator.Compute(
            mode, rangeRate, 0, 0,
            passbandDownlinkAdjustKHz: passbandKHz,
            passbandUplinkAdjustKHz: -passbandKHz,
            strategy: DopplerStrategy.DownlinkOnly,
            transmitRangeRateKmPerSec: txRangeRate);

        var downlinkOnlyRx = downlinkKHz + passbandKHz
            + downlinkKHz * (-rangeRate / C);

        Assert.Equal(uplinkKHz - passbandKHz, r.RadioTransmitKHz, 6);
        Assert.NotEqual(downlinkOnlyRx, r.RadioReceiveKHz, 3);
    }

    [Fact]
    public void Rx_fixed_and_legacy_iso_match_on_linear_transponders()
    {
        var mode = Linear("REV", 145_937.61, 435_667, "USB");
        var rx = DopplerFrequencyCalculator.Compute(mode, 5.0, 0, strategy: DopplerStrategy.UplinkOnly);
        var iso = DopplerFrequencyCalculator.Compute(mode, 5.0, 0, strategy: DopplerStrategy.RxIsofrequency);
        Assert.Equal(rx, iso);
    }

    [Fact]
    public void Tx_fixed_uses_combined_downlink_not_downlink_doppler_only()
    {
        var mode = Linear("REV", 145_937.61, 435_667, "USB");

        var combined = DopplerFrequencyCalculator.Compute(mode, 5.0, 0, strategy: DopplerStrategy.DownlinkOnly);
        var downlinkDopplerOnlyRx = mode.DownlinkKHz + mode.DownlinkKHz * (-5.0 / C);

        Assert.Equal(mode.UplinkKHz, combined.RadioTransmitKHz, 6);
        Assert.NotEqual(downlinkDopplerOnlyRx, combined.RadioReceiveKHz, 3);
    }

  [Fact]
    public void Heard_frequency_uses_the_rx_rate_for_rx_fixed_display()
    {
        var mode = Linear("REV", 145_937.61, 435_667, "USB");

        var equal = DopplerFrequencyCalculator.Compute(
            mode, 5.0, 0, strategy: DopplerStrategy.UplinkOnly, transmitRangeRateKmPerSec: 5.0);
        var split = DopplerFrequencyCalculator.Compute(
            mode, 5.0, 0, strategy: DopplerStrategy.UplinkOnly, transmitRangeRateKmPerSec: 4.0);

        Assert.Equal(equal.SatelliteReceiveKHz, split.SatelliteReceiveKHz, 9);
        Assert.Equal(mode.DownlinkKHz * (1 + 5.0 / C), split.SatelliteReceiveKHz, 6);
        Assert.NotEqual(equal.RadioTransmitKHz, split.RadioTransmitKHz);
        Assert.Equal(mode.DownlinkKHz, split.RadioReceiveKHz, 9);
    }

    public static TheoryData<SatelliteTransponderMode> StandardDopplerModes() => new()
    {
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
        new SatelliteTransponderMode
        {
            Type = "FM Voice", UplinkKHz = 145_850, DownlinkKHz = 436_795,
            UplinkMode = "FM", DownlinkMode = "FM", Doppler = "NOR"
        },
        new SatelliteTransponderMode
        {
            Type = "Cross-mode", UplinkKHz = 145_880, DownlinkKHz = 435_880,
            UplinkMode = "FM", DownlinkMode = "USB", Doppler = "NOR"
        }
    };

    [Theory]
    [MemberData(nameof(StandardDopplerModes))]
    public void Non_linear_modes_keep_standard_tx_and_rx_fixed(SatelliteTransponderMode mode)
    {
        Assert.False(DopplerFrequencyCalculator.SupportsLinearCombinedDoppler(mode));

        var full = DopplerFrequencyCalculator.Compute(mode, 5.0, 0.5, strategy: DopplerStrategy.Full);
        var txFixed = DopplerFrequencyCalculator.Compute(mode, 5.0, 0.5, strategy: DopplerStrategy.DownlinkOnly);
        var rxFixed = DopplerFrequencyCalculator.Compute(mode, 5.0, 0.5, strategy: DopplerStrategy.UplinkOnly);

        Assert.Equal(full.RadioReceiveKHz, txFixed.RadioReceiveKHz, 6);
        Assert.Equal(mode.UplinkKHz, txFixed.RadioTransmitKHz, 6);
        Assert.Equal(mode.DownlinkKHz + 0.5, rxFixed.RadioReceiveKHz, 6);
        Assert.Equal(full.RadioTransmitKHz, rxFixed.RadioTransmitKHz, 6);
    }

    [Fact]
    public void Adaptive_threshold_slew_centre_carries_both_legs()
    {
        var nor = Linear("NOR", 145_900, 435_850, "USB");
        var rev = Linear("REV", 145_937.61, 435_667, "USB");

        Assert.Equal(145_900 + 435_850, DopplerFrequencyCalculator.LinearCombinedSlewCentreKHz(nor), 6);
        Assert.Equal(435_667 - 145_937.61, DopplerFrequencyCalculator.LinearCombinedSlewCentreKHz(rev), 6);
    }

    [Fact]
    public void Slew_inputs_use_combined_centre_for_tx_and_rx_fixed_on_linear_modes()
    {
        var rev = Linear("REV", 145_937.61, 435_667, "USB");
        var centre = 435_667 - 145_937.61;

        Assert.Equal((centre, DopplerStrategy.UplinkOnly), DopplerFrequencyCalculator.ResolveSlewInputs(rev, DopplerStrategy.UplinkOnly));
        Assert.Equal((centre, DopplerStrategy.DownlinkOnly), DopplerFrequencyCalculator.ResolveSlewInputs(rev, DopplerStrategy.DownlinkOnly));
        Assert.Equal((centre, DopplerStrategy.UplinkOnly), DopplerFrequencyCalculator.ResolveSlewInputs(rev, DopplerStrategy.RxIsofrequency));
    }

    [Fact]
    public void Cat_writes_treat_legacy_iso_as_rx_fixed()
    {
        Assert.Equal(DopplerStrategy.UplinkOnly, RigController.ResolveWriteStrategy(DopplerStrategy.RxIsofrequency));
    }

    [Fact]
    public void Settings_service_migrates_saved_iso_to_rx_fixed()
    {
        var settings = new AppSettings();
        var selection = new SatelliteFrequencySelection();
        selection.DopplerStrategyByMode["SSB"] = DopplerStrategy.RxIsofrequency;
        settings.FrequencySelections["RS-44"] = selection;

        SettingsService.ApplyNormalizationForTests(settings);

        Assert.Equal(DopplerStrategy.UplinkOnly, selection.DopplerStrategyByMode["SSB"]);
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