using OscarWatch.Core.Models;
using OscarWatch.Core.Radio;
using OscarWatch.Core.Services;
using OscarWatch.Rig;

namespace OscarWatch.Tests;

public sealed class IcomId5200DriverTests
{
    private static (IcomId5200Driver Driver, RecordingIcomCivTransport Transport) Open()
    {
        var transport = new RecordingIcomCivTransport { MainHz = 145_850_000 };
        var driver = new IcomId5200Driver(transport);
        driver.Open();
        return (driver, transport);
    }

    [Fact]
    public void Vfo_select_only_enters_vfo_mode_and_never_moves_the_main_band()
    {
        var (driver, transport) = Open();

        driver.SelectVfo(RigVfo.Main, force: true);
        driver.SelectVfo(RigVfo.Sub, force: true);
        driver.SelectVfo(RigVfo.VfoB, force: true);

        Assert.All(transport.SentCommandBodies, body => Assert.Equal("07", body));
        Assert.False(driver.SupportsVfoExchange);
    }

    [Theory]
    [InlineData(435_795_130, 435_795_250)]
    [InlineData(145_850_100, 145_850_000)]
    [InlineData(145_850_125, 145_850_250)]
    [InlineData(437_800_700, 437_800_750)]
    public void Frequency_writes_round_to_the_250_hz_ci_v_resolution(long requestedHz, long sentHz)
    {
        var (driver, transport) = Open();

        Assert.True(driver.SetFrequencyHz(requestedHz));

        var expected = Convert.ToHexString(IcomCivCodec.EncodeSetFrequencyHz(sentHz)).ToLowerInvariant();
        Assert.Equal(expected, transport.SentCommandBodies.Last());
        Assert.Equal(sentHz, driver.ReadFrequencyHz(RigVfo.Main));
    }

    [Theory]
    [InlineData(29_400_000)]
    [InlineData(1_296_000_000)]
    [InlineData(220_000_000)]
    public void Frequencies_outside_2_m_and_70_cm_are_refused(long hz)
    {
        var (driver, transport) = Open();

        Assert.False(driver.SetFrequencyHz(hz));
        Assert.DoesNotContain(transport.SentCommandBodies, body => body.StartsWith("05"));
    }

    [Theory]
    [InlineData("FM", "060501")]
    [InlineData("FMN", "060502")]
    [InlineData("DATA-FM", "060501")]
    [InlineData("FM-DATA", "060501")]
    [InlineData("DV", "061701")]
    public void Mode_writes_use_the_documented_filter_byte_and_force_simplex(string mode, string modeBody)
    {
        var (driver, transport) = Open();

        driver.SetMode(mode);

        Assert.Equal([modeBody, "0f10"], transport.SentCommandBodies);
    }

    [Theory]
    [InlineData("USB")]
    [InlineData("LSB")]
    [InlineData("CW")]
    [InlineData("DATA-USB")]
    public void Modes_the_radio_lacks_send_no_mode_command(string mode)
    {
        var (driver, transport) = Open();

        driver.SetMode(mode);

        Assert.Equal(["0f10"], transport.SentCommandBodies);
    }

    [Fact]
    public void Split_on_is_ignored_and_split_off_sets_simplex()
    {
        var (driver, transport) = Open();

        driver.SetSplitOn(true);
        Assert.Empty(transport.SentCommandBodies);

        driver.SetSplitOn(false);
        Assert.Equal(["0f10"], transport.SentCommandBodies);
    }

    [Fact]
    public void Identity_check_reads_the_operating_frequency()
    {
        var (driver, transport) = Open();

        Assert.True(driver.TryConfirmIdentity());
        Assert.Equal(["03"], transport.SentCommandBodies);
    }

    [Fact]
    public void Factory_builds_a_dual_leg_and_refuses_single_radio()
    {
        Assert.True(RigSettings.IsDualCapableSerialEndpoint(RigType.IcomId5200));
        Assert.False(RigSettings.IsSatelliteDualEndpoint(RigType.IcomId5200));
        Assert.False(RigSettings.IsIcomLanCapable(RigType.IcomId5200));
        Assert.Equal("B8", RigSettings.DefaultCivAddressFor(RigType.IcomId5200));

        using var leg = RigDriverFactory.Create(new RigEndpointSettings
        {
            Type = RigType.IcomId5200,
            Port = "COM254",
            BaudRate = RigSettings.Id5200DefaultBaudRate
        });
        Assert.IsType<IcomId5200Driver>(leg);

        var single = new RigSettings { Type = RigType.IcomId5200, Port = "COM254" };
        var ex = Assert.Throws<InvalidOperationException>(() => RigDriverFactory.Create(single));
        Assert.Contains("Dual radio", ex.Message);
    }

    [Fact]
    public void Power_estimate_is_50_w_on_2_m_and_70_cm_only()
    {
        Assert.Equal(50, IcomRfPowerEstimator.MaxPowerWatts(RigType.IcomId5200, 145_900_000));
        Assert.Equal(50, IcomRfPowerEstimator.MaxPowerWatts(RigType.IcomId5200, 435_300_000));
        Assert.Null(IcomRfPowerEstimator.MaxPowerWatts(RigType.IcomId5200, 1_296_000_000));
    }

    [Fact]
    public async Task Radio_picker_offers_id5200_as_a_dual_leg_with_b8_and_9600_defaults()
    {
        using var culture = TestUiCulture.Apply("en-GB");
        var service = new SettingsRecordingDevicesTests.TestSettingsService();
        using var vm = SettingsRecordingDevicesTests.CreateViewModel(
            new SettingsRecordingDevicesTests.CountingAudioRecordingService(), service);
        vm.RigEnabled = true;
        Assert.DoesNotContain(vm.RigTypeChoices, c => c.Value == RigType.IcomId5200);

        vm.DualRadioEnabled = true;
        vm.SelectedDownlinkRigTypeChoice = vm.RigDualDownlinkTypeChoices.Single(c => c.Value == RigType.IcomId5200);
        vm.SelectedUplinkRigTypeChoice = vm.RigDualUplinkTypeChoices.Single(c => c.Value == RigType.IcomId5200);
        Assert.Equal(RigSettings.Id5200DefaultBaudRate, vm.DownlinkBaudRate);
        Assert.Equal(RigSettings.Id5200DefaultBaudRate, vm.UplinkBaudRate);
        Assert.Equal("B8", vm.DownlinkCivAddress);
        Assert.Equal("B8", vm.UplinkCivAddress);
        Assert.True(vm.ShowDownlinkCivAddress);
        Assert.True(vm.ShowUplinkCivAddress);
        Assert.True(vm.ShowDownlinkId5200CivHint);
        Assert.True(vm.ShowUplinkId5200CivHint);
        Assert.True(vm.ShowRigId5200CatHint);
        Assert.True(vm.ShowDownlinkSerialFields);

        vm.SelectedDownlinkComPort = "COM9";
        vm.SelectedUplinkComPort = "COM10";
        await vm.SaveAsync();
        var json = SettingsService.Serialize(service.Current);
        Assert.True(SettingsService.TryParse(json, out var saved, out var error), error);
        Assert.True(saved.Rig.IsDualRadioConfigured);
        Assert.Equal(RigType.IcomId5200, saved.Rig.Downlink.Type);
        using var downlink = RigDriverFactory.Create(saved.Rig.Downlink);
        Assert.IsType<IcomId5200Driver>(downlink);
        RigDriverFactory.EnsureValidDualEndpoint(saved.Rig.Uplink, isDownlink: false);
    }
}
