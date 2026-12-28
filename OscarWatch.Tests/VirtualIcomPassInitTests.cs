using OscarWatch.Core.Models;
using OscarWatch.Core.Radio;
using OscarWatch.Rig;

namespace OscarWatch.Tests;

public sealed class VirtualIcomPassInitTests
{
    [Theory]
    [InlineData(RigType.IcomIc9700)]
    [InlineData(RigType.IcomIc910)]
    public void Cross_band_pass_init_puts_downlink_on_main_uplink_on_sub_and_ctcss_on_sub(RigType rigType)
    {
        var radio = VirtualIcomSatelliteRadio.For(rigType);
        radio.VfoAHz = 145_500_000;
        radio.SubHz = 435_500_000;
        radio.SatMainHz = 145_900_000;
        radio.SatSubHz = 435_700_000;
        using var controller = Connect(radio, rigType);

        var mode = new SatelliteTransponderMode
        {
            Type = "FM VOICE",
            DownlinkKHz = 436_795,
            UplinkKHz = 145_850,
            DownlinkMode = "FMN",
            UplinkMode = "FMN",
            CtcssHz = 67.0,
            Doppler = "NOR"
        };
        controller.Update(Settings(rigType), Context("SO-50", "25544", mode, selectedCtcssHz: 67.0));
        controller.DrainCommandQueueForTests();

        Assert.True(radio.SatelliteMode);
        Assert.False(radio.SplitOn);
        Assert.InRange(radio.SatMainHz, 436_000_000, 437_000_000);
        Assert.InRange(radio.SatSubHz, 145_000_000, 146_000_000);
        Assert.True(radio.SatSubToneOn);
        Assert.Equal(67.0, radio.SatSubToneHz);
        Assert.False(radio.SatMainToneOn);
        if (rigType == RigType.IcomIc9700)
        {
            Assert.Contains("165a01", radio.SentCommandBodies);
            Assert.DoesNotContain("1a0701", radio.SentCommandBodies);
        }
        else
        {
            Assert.Contains("1a0701", radio.SentCommandBodies);
            Assert.DoesNotContain("165a01", radio.SentCommandBodies);
            Assert.Equal(0x02, radio.SatMainFilter);
            Assert.Equal(0x02, radio.SatSubFilter);
        }
    }

    [Theory]
    [InlineData(RigType.IcomIc9700)]
    [InlineData(RigType.IcomIc910)]
    public void Same_band_pass_init_leaves_satellite_mode_and_uses_split(RigType rigType)
    {
        var radio = VirtualIcomSatelliteRadio.For(rigType);
        radio.VfoAHz = 145_500_000;
        radio.VfoBHz = 145_500_000;
        radio.SubHz = 435_500_000;
        using var controller = Connect(radio, rigType);

        var mode = new SatelliteTransponderMode
        {
            Type = "FM-DATA",
            DownlinkKHz = 437_825,
            UplinkKHz = 437_825,
            DownlinkMode = "FM",
            UplinkMode = "FM",
            Doppler = "NOR"
        };
        controller.Update(Settings(rigType), Context("AO-91", "43013", mode));
        controller.DrainCommandQueueForTests();

        Assert.False(radio.SatelliteMode);
        Assert.True(radio.SplitOn);
        Assert.Equal(437_825_000, radio.VfoAHz);
        Assert.Equal(437_825_000, radio.VfoBHz);
    }

    [Theory]
    [InlineData(RigType.IcomIc9700)]
    [InlineData(RigType.IcomIc910)]
    public void Beacon_pass_init_leaves_satellite_mode_and_puts_downlink_on_main(RigType rigType)
    {
        var radio = VirtualIcomSatelliteRadio.For(rigType);
        radio.VfoAHz = 145_800_000;
        radio.SubHz = 436_500_000;
        using var controller = Connect(radio, rigType);

        var mode = new SatelliteTransponderMode
        {
            Type = "SSTV (UHF)",
            DownlinkKHz = 437_550,
            UplinkKHz = 0,
            DownlinkMode = "FM",
            UplinkMode = "FM",
            Doppler = "NOR"
        };
        controller.Update(Settings(rigType), Context("ISS", "25544", mode));
        controller.DrainCommandQueueForTests();

        Assert.False(radio.SatelliteMode);
        Assert.False(radio.SplitOn);
        Assert.Equal(437_550_000, radio.VfoAHz);
    }

    [Fact]
    public void Ic9700_ft4_pass_init_turns_data_on_for_main_and_sub()
    {
        var radio = VirtualIcomSatelliteRadio.Ic9700();
        radio.VfoAHz = 145_500_000;
        radio.SatMainHz = 435_600_000;
        radio.SatSubHz = 145_950_000;
        using var controller = Connect(radio, RigType.IcomIc9700);

        var mode = new SatelliteTransponderMode
        {
            Type = "FT4",
            DownlinkKHz = 435_640,
            UplinkKHz = 145_965,
            DownlinkMode = "DATA-USB",
            UplinkMode = "DATA-LSB",
            Doppler = "REV"
        };
        controller.Update(Settings(RigType.IcomIc9700), Context("RS-44", "44909", mode));
        controller.DrainCommandQueueForTests();

        Assert.True(radio.SatelliteMode);
        Assert.Equal(435_640_000, radio.SatMainHz);
        Assert.Equal(145_965_000, radio.SatSubHz);
        Assert.Equal(0x01, radio.SatMainMode);
        Assert.Equal(0x00, radio.SatSubMode);
        Assert.True(radio.SatMainDataOn);
        Assert.True(radio.SatSubDataOn);
    }

    private static RigController Connect(VirtualIcomSatelliteRadio radio, RigType rigType)
    {
        IcomCivDriverBase driver = rigType switch
        {
            RigType.IcomIc9700 => new IcomIc9700Driver(radio),
            RigType.IcomIc9100 => new IcomIc9100Driver(radio),
            _ => new IcomIc910Driver(radio)
        };
        return new RigController(_ => driver);
    }

    private static RigSettings Settings(RigType rigType) => new()
    {
        Enabled = true,
        Type = rigType,
        Port = "COM9",
        CatDelayMs = 0,
        CivAddress = RigSettings.DefaultCivAddressFor(rigType)
    };

    private static RigTrackingContext Context(
        string name,
        string noradId,
        SatelliteTransponderMode mode,
        double? selectedCtcssHz = null) => new()
    {
        TrackState = new SatelliteTrackState
        {
            Name = name,
            NoradId = noradId,
            Subpoint = new GeoCoordinate(0, 0),
            LookAngles = new LookAngles(180, 20, 800, 0)
        },
        Mode = mode,
        Corrected = DopplerFrequencyCalculator.Compute(mode, 0, 0),
        SelectedCtcssHz = selectedCtcssHz
    };
}
