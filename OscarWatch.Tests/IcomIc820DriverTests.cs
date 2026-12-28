using OscarWatch.Core.Models;
using OscarWatch.Rig;

namespace OscarWatch.Tests;

public sealed class IcomIc820DriverTests
{
    [Fact]
    public void RigType_is_IcomIc820()
    {
        var driver = new IcomIc820Driver("COM1", 19200, "42");
        Assert.Equal(RigType.IcomIc820, driver.RigType);
    }

    [Fact]
    public void Factory_creates_IcomIc820_driver()
    {
        var driver = RigDriverFactory.Create(new RigSettings { Type = RigType.IcomIc820 });
        Assert.IsType<IcomIc820Driver>(driver);
    }

    [Fact]
    public void SupportsVfoExchange_is_true_and_sends_07b0()
    {
        var transport = new RecordingIcomCivTransport();
        using var driver = new IcomIc820Driver(transport);
        transport.Open();
        driver.Open();

        Assert.True(driver.SupportsVfoExchange);
        Assert.True(((IRigDriver)driver).SupportsVfoExchange);

        transport.SentCommandBodies.Clear();
        driver.ExchangeVfos();
        Assert.Contains("07b0", transport.SentCommandBodies);
    }

    [Fact]
    public void Satellite_mode_maps_oscarwatch_main_to_radio_sub()
    {
        var transport = new RecordingIcomCivTransport();
        var driver = new IcomIc820Driver(transport);
        transport.Open();
        driver.Open();

        driver.SetSatelliteMode(true);
        driver.SelectVfo(RigVfo.Main, force: true);
        Assert.Contains("07d0", transport.SentCommandBodies);

        driver.SelectVfo(RigVfo.Sub, force: true);
        Assert.Contains("07d1", transport.SentCommandBodies);
    }

    [Fact]
    public void Non_satellite_mode_uses_ic820_main_sub_bytes()
    {
        var transport = new RecordingIcomCivTransport();
        var driver = new IcomIc820Driver(transport);
        transport.Open();
        driver.Open();

        driver.SetSatelliteMode(false);
        driver.SelectVfo(RigVfo.Main, force: true);
        Assert.Contains("07d1", transport.SentCommandBodies);

        driver.SelectVfo(RigVfo.Sub, force: true);
        Assert.Contains("07d0", transport.SentCommandBodies);
    }

    [Fact]
    public void SetSatelliteMode_tracks_vfo_mapping_without_sending_unsupported_1a07()
    {
        var transport = new RecordingIcomCivTransport();
        using var driver = new IcomIc820Driver(transport);
        transport.Open();
        driver.Open();

        var before = transport.CommandCount;
        driver.SetSatelliteMode(true);
        driver.SetSatelliteMode(false);
        Assert.Equal(before, transport.CommandCount);
        Assert.DoesNotContain("1a0701", transport.SentCommandBodies);
        Assert.DoesNotContain("1a0700", transport.SentCommandBodies);
    }

    [Fact]
    public void SetFrequencyHz_allows_vhf_and_uhf_only()
    {
        var transport = new RecordingIcomCivTransport();
        using var driver = new IcomIc820Driver(transport);
        transport.Open();
        driver.Open();

        Assert.True(driver.SetFrequencyHz(145_950_000));
        Assert.True(driver.SetFrequencyHz(435_140_000));

        var countBeforeInvalid = transport.SetFrequencyCommandCount;
        Assert.False(driver.SetFrequencyHz(29_450_000));
        Assert.False(driver.SetFrequencyHz(1_265_000_000));
        Assert.Equal(countBeforeInvalid, transport.SetFrequencyCommandCount);
    }

    [Fact]
    public void SetSplitOn_does_not_send_split_command()
    {
        var transport = new RecordingIcomCivTransport();
        var driver = new IcomIc820Driver(transport);
        transport.Open();
        driver.Open();

        var before = transport.CommandCount;
        driver.SetSplitOn(true);
        driver.SetSplitOn(false);
        Assert.Equal(before, transport.CommandCount);
    }

    [Fact]
    public void EstablishSatelliteVfoState_selects_radio_sub_for_downlink()
    {
        var transport = new RecordingIcomCivTransport();
        var driver = new IcomIc820Driver(transport);
        transport.Open();
        driver.Open();

        driver.SetSatelliteMode(true);
        transport.SentCommandBodies.Clear();
        driver.EstablishSatelliteVfoState();
        Assert.Equal("07d0", transport.SentCommandBodies[^1]);
    }
}
