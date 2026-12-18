using OscarWatch.Core.Models;
using OscarWatch.Core.Radio;
using OscarWatch.Rig;

namespace OscarWatch.Tests;

/// <summary>
/// RX isofrequency (issue #327): RX parked with no Doppler, uplink set so the operator's own signal
/// returns on the parked RX frequency. Linear transponders with a USB, LSB or CW downlink only.
/// </summary>
public class RxIsofrequencyDopplerTests
{
    private const double C = 299792.458;

    /// <summary>
    /// The operator's signal, sent on the computed radio TX, crosses the transponder and returns on the
    /// radio RX dial within 2 Hz at any range rate, including a coupled +3.2 kHz passband trim.
    /// </summary>
    [Theory]
    [InlineData("NOR", 145_900.0, 435_850.0, 6.5, "USB")]
    [InlineData("NOR", 145_900.0, 435_850.0, -6.5, "USB")]
    [InlineData("NOR", 435_150.0, 145_950.0, 4.0, "CW")]
    [InlineData("REV", 435_250.0, 145_960.0, 6.5, "USB")]
    [InlineData("REV", 435_250.0, 145_960.0, -6.5, "USB")]
    [InlineData("REV", 145_937.0, 435_667.0, -3.0, "USB")]
    [InlineData("REV", 435_250.0, 145_960.0, 0.0, "LSB")]
    [InlineData("REV", 432_150.0, 145_950.0, 5.5, "CW")]
    public void Own_signal_returns_on_the_parked_rx_frequency(
        string sense, double uplinkKHz, double downlinkKHz, double rangeRate, string downlinkMode)
    {
        var mode = Linear(sense, uplinkKHz, downlinkKHz, downlinkMode);
        Assert.True(DopplerFrequencyCalculator.SupportsRxIsofrequency(mode));

        // Coupled NOR/REV, as the RX dial capture and on-screen passband tune apply it.
        var r = DopplerFrequencyCalculator.Compute(
            mode, rangeRate, 0, 0,
            passbandDownlinkAdjustKHz: 3.2,
            passbandUplinkAdjustKHz: sense == "REV" ? -3.2 : 3.2,
            strategy: DopplerStrategy.RxIsofrequency);

        var k = -rangeRate / C;
        var atSatelliteUplink = r.RadioTransmitKHz * (1 + k);
        var satelliteDownlink = sense == "REV"
            ? downlinkKHz - (atSatelliteUplink - uplinkKHz)
            : downlinkKHz + (atSatelliteUplink - uplinkKHz);
        var heardOnGround = satelliteDownlink * (1 + k);

        Assert.Equal(downlinkKHz + 3.2, r.RadioReceiveKHz, 6);
        Assert.InRange((heardOnGround - r.RadioReceiveKHz) * 1000.0, -2.0, 2.0);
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
        }
    };

    [Theory]
    [MemberData(nameof(StandardDopplerModes))]
    public void Data_fm_beacon_and_digipeater_modes_keep_rx_fixed(SatelliteTransponderMode mode)
    {
        Assert.False(DopplerFrequencyCalculator.SupportsRxIsofrequency(mode));

        var rxFixed = DopplerFrequencyCalculator.Compute(mode, 5.0, 0.5, strategy: DopplerStrategy.UplinkOnly);
        var iso = DopplerFrequencyCalculator.Compute(mode, 5.0, 0.5, strategy: DopplerStrategy.RxIsofrequency);

        Assert.Equal(rxFixed, iso);
    }

    [Fact]
    public void Adaptive_threshold_slew_centre_carries_both_legs()
    {
        var nor = Linear("NOR", 145_900, 435_850, "USB");
        var rev = Linear("REV", 145_937.61, 435_667, "USB");

        Assert.Equal(145_900 + 435_850, DopplerFrequencyCalculator.RxIsofrequencyUplinkSlewCentreKHz(nor), 6);
        Assert.Equal(435_667 - 145_937.61, DopplerFrequencyCalculator.RxIsofrequencyUplinkSlewCentreKHz(rev), 6);
    }

    [Theory]
    [InlineData(DopplerStrategy.RxIsofrequency, true, DopplerStrategy.UplinkOnly)]
    [InlineData(DopplerStrategy.RxIsofrequency, false, DopplerStrategy.RxIsofrequency)]
    [InlineData(DopplerStrategy.Full, true, DopplerStrategy.Full)]
    [InlineData(DopplerStrategy.UplinkOnly, true, DopplerStrategy.UplinkOnly)]
    [InlineData(DopplerStrategy.DownlinkOnly, true, DopplerStrategy.DownlinkOnly)]
    public void Ft4_slot_gated_doppler_keeps_the_standard_method(
        DopplerStrategy selected, bool ft4SlotGated, DopplerStrategy expected) =>
        Assert.Equal(expected, RigController.ResolveCalculatorStrategy(selected, ft4SlotGated));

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
            UplinkMode = sense == "REV" ? "LSB" : "USB",
            DownlinkMode = downlinkMode,
            Doppler = sense
        };
}
