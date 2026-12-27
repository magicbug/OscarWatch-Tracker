using OscarWatch.Core.Hardware;
using OscarWatch.Core.Models;
using OscarWatch.Core.Radio;
using OscarWatch.Core.Services;
using OscarWatch.Hardware;
using OscarWatch.Rig;

namespace OscarWatch.Tests;

public sealed class SdrConsoleDriverTests
{
    private static RigSettings Standalone() => new()
    {
        Enabled = true, Type = RigType.SdrConsole, Port = "COM8", BaudRate = 57600, CatDelayMs = 0
    };

    private static RigTrackingContext Pass(double rate = 0)
    {
        var mode = new SatelliteTransponderMode
        {
            Type = "Voice", DownlinkKHz = 10_489_745, UplinkKHz = 2_400_245,
            DownlinkMode = "USB", UplinkMode = "USB", Doppler = "NOR"
        };
        return new RigTrackingContext
        {
            TrackState = new SatelliteTrackState
            {
                Name = "QO-100", NoradId = "43700", Subpoint = new GeoCoordinate(0, 0),
                LookAngles = new LookAngles(180, 30, 38000, rate)
            },
            Mode = mode,
            Corrected = DopplerFrequencyCalculator.Compute(mode, rate, 0)
        };
    }

    [Theory]
    [InlineData("FA10489745000;", 10_489_745_000)]
    [InlineData("FA02400245000;", 2_400_245_000)]
    [InlineData("FA00145900000;", 145_900_000)]
    public void Receiver_one_accepts_eleven_digits_without_changing_the_ts2000_limit(string reply, long hz)
    {
        var serial = new RecordingKenwoodCatTransport { FaReplyOverride = reply };
        using var driver = new SdrConsoleDriver(serial, 0);
        Assert.False(driver.TryConfirmIdentity());
        driver.Open();
        Assert.True(driver.TryConfirmIdentity());
        Assert.Equal(hz, driver.ReadFrequencyHz(RigVfo.VfoA));
        Assert.True(driver.SetFrequencyHz(hz));
        Assert.Equal(["FA;", "FA;", reply], serial.SentCommands);

        using var kenwood = new KenwoodTs2000Driver(new RecordingKenwoodCatTransport { FaHz = hz });
        kenwood.Open();
        Assert.Equal(hz <= 1_300_000_000, kenwood.TryConfirmIdentity());
    }

    [Theory]
    [InlineData("")]
    [InlineData("?;")]
    [InlineData("FA00000000000;")]
    [InlineData("FA10489745000")]
    [InlineData("FA1048974500;")]
    [InlineData("FA104897450000;")]
    [InlineData("FA10489x45000;")]
    [InlineData("FB10489745000;")]
    public void Invalid_identity_stops_before_any_control_command(string reply)
    {
        var serial = new RecordingKenwoodCatTransport { FaReplyOverride = reply };
        using var controller = new RigController(_ => new SdrConsoleDriver(serial, 0));
        controller.Update(Standalone(), Pass());
        Assert.Equal(RigStatusKind.IdentityMismatch, controller.GetStatus().StatusKind);
        Assert.Equal("SDR Console", controller.GetStatus().StatusDetail);
        Assert.Equal(["FA;"], serial.SentCommands);
    }

    [Theory]
    [InlineData("LSB", "MD1;")]
    [InlineData("DATA-USB", "MD2;")]
    [InlineData("CW", "MD3;")]
    [InlineData("FM", "MD4;")]
    [InlineData("CWR", "MD7;")]
    public void Mode_is_only_sent_for_active_receiver_one(string mode, string command)
    {
        var serial = new RecordingKenwoodCatTransport();
        using var driver = new SdrConsoleDriver(serial, 0);
        driver.Open();
        driver.SetMode(mode);
        serial.MainVfoSelect = '1';
        driver.SetMode(mode);
        driver.SetMode("unsupported");
        Assert.Equal(["FR;", command, "FR;"], serial.SentCommands);
    }

    [Fact]
    public void Never_keys_or_tunes_another_receiver_and_propagates_write_rejections()
    {
        var serial = new RecordingKenwoodCatTransport();
        using IRigDriver driver = new SdrConsoleDriver(serial, 0);
        driver.Open();
        Assert.False(driver.SupportsCatPtt);
        Assert.False(driver.SupportsVfoExchange);
        driver.SetPtt(true);
        driver.SetPtt(false);
        driver.SetSatelliteMode(true);
        driver.SetSplitOn(true);
        driver.SelectVfo(RigVfo.Sub);
        driver.SetMode("USB");
        Assert.False(driver.SetFrequencyHz(2_400_245_000));
        Assert.Null(driver.ReadFrequencyHz(RigVfo.VfoB));
        driver.SelectVfo(RigVfo.Main);
        Assert.False(driver.SetFrequencyHz(100_000_000_000));
        Assert.Empty(serial.SentCommands);
        serial.FailSets = true;
        Assert.False(driver.SetFrequencyHz(435_750_000));
    }

    [Fact]
    public void Standalone_tracks_rx_and_keeps_the_uplink_as_a_calculation_only()
    {
        var serial = new RecordingKenwoodCatTransport { FaHz = 10_489_700_000 };
        using var controller = new RigController(_ => new SdrConsoleDriver(serial, 0));
        var settings = Standalone();
        controller.Update(settings, Pass());
        Assert.True(controller.GetStatus().IsTracking);
        Assert.False(controller.UplinkSupportsCatPtt);
        Assert.Equal(2_400_245_000, controller.GetStatus().LastTransmitHz);
        Assert.Contains("MD2;", serial.SentCommands);
        Assert.Equal(10_489_745_000, serial.FaHz);
        controller.NudgePassbandTrimKHz(1);
        controller.DrainCommandQueueForTests();
        Assert.Equal(10_489_746_000, serial.FaHz);
        Assert.Equal(2_400_246_000, controller.GetStatus().LastTransmitHz);
        using var ptt = new PttKeyer(controller, () => new PttOptions(PttMethod.Cat, PttLine.Rts, false, "", 0, 0), "Test");
        Assert.Throws<InvalidOperationException>(ptt.KeyNow);
        Assert.All(serial.SentCommands, command =>
            Assert.Contains(command, new[] { "FA;", "FR;", "MD2;", "FA10489745000;", "FA10489746000;" }));
    }

    [Fact]
    public void Dual_radio_tracks_both_sky_frequencies_independently_without_conversion()
    {
        var serial = new RecordingKenwoodCatTransport { FaHz = 10_489_700_000 };
        var tx = new RecordingRigDriver { RigType = RigType.IcomIc905 };
        using var controller = new RigController(endpointFactory: ep =>
            ep.Type == RigType.SdrConsole ? new SdrConsoleDriver(serial, 0) : tx);
        var settings = new RigSettings
        {
            Enabled = true, DualRadioEnabled = true,
            Downlink = new() { Type = RigType.SdrConsole, Port = "COM8", CatDelayMs = 0 },
            Uplink = new() { Type = RigType.IcomIc905, Port = "COM9", CatDelayMs = 0 }
        };
        controller.Update(settings, Pass());
        Assert.Equal(10_489_745_000, serial.FaHz);
        Assert.Equal(2_400_245_000, tx.MainHz);
        Assert.False(controller.GetStatus().SdrConsoleStandalone);
        var next = Pass(0.1);
        controller.Update(settings, next);
        Assert.Equal((long)Math.Round(next.Corrected.RadioReceiveKHz * 1000), serial.FaHz);
        Assert.Equal((long)Math.Round(next.Corrected.RadioTransmitKHz * 1000), tx.MainHz);
        Assert.DoesNotContain(serial.SentCommands, c => c.StartsWith("FB") || c.StartsWith("SA"));
        Assert.False(DualRadioLegSwap.CanSwap(settings));
        settings.Uplink.Type = RigType.SdrConsole;
        Assert.False(settings.IsDualRadioConfigured);
        controller.Update(settings, next);
        Assert.False(controller.GetStatus().IsConnected);
    }

    [Fact]
    public async Task Radio_picker_uses_serial_settings_in_single_and_downlink_only()
    {
        using var culture = TestUiCulture.Apply("en-GB");
        var service = new SettingsRecordingDevicesTests.TestSettingsService();
        using var vm = SettingsRecordingDevicesTests.CreateViewModel(
            new SettingsRecordingDevicesTests.CountingAudioRecordingService(), service);
        vm.RigEnabled = true;
        vm.SelectedRigTypeChoice = vm.RigTypeChoices.Single(c => c.Value == RigType.SdrConsole);
        vm.SelectedRigComPort = "COM8";
        Assert.Equal(57600, vm.RigBaudRate);
        Assert.True(vm.ShowRigSerialFields);
        Assert.True(vm.ShowRigSdrConsole);
        Assert.False(vm.ShowRigRegion);
        await vm.SaveAsync();
        using var single = RigDriverFactory.Create(service.Current.Rig);
        Assert.IsType<SdrConsoleDriver>(single);

        vm.DualRadioEnabled = true;
        vm.SelectedDownlinkRigTypeChoice = vm.RigDualDownlinkTypeChoices.Single(c => c.Value == RigType.SdrConsole);
        vm.SelectedUplinkRigTypeChoice = vm.RigDualUplinkTypeChoices.Single(c => c.Value == RigType.Dummy);
        Assert.DoesNotContain(vm.RigDualUplinkTypeChoices, c => c.Value == RigType.SdrConsole);
        Assert.Equal(57600, vm.DownlinkBaudRate);
        Assert.True(vm.ShowDownlinkSerialFields);
        Assert.True(vm.ShowDownlinkSdrConsole);
        Assert.False(vm.ShowDownlinkSdrFields);
        Assert.False(vm.ShowDownlinkRegion);
        Assert.False(vm.BuildRigSettingsForConflictCheck().Downlink.IsConfigured);
        vm.SelectedDownlinkComPort = "COM9";
        await vm.SaveAsync();
        var json = SettingsService.Serialize(service.Current);
        Assert.True(SettingsService.TryParse(json, out var saved, out var error), error);
        Assert.True(saved.Rig.IsDualRadioConfigured);
        Assert.Equal("COM9", saved.Rig.Downlink.SerialPortInUse);
        using var downlink = RigDriverFactory.Create(saved.Rig.Downlink);
        Assert.IsType<SdrConsoleDriver>(downlink);
        Assert.Throws<InvalidOperationException>(() => RigDriverFactory.EnsureValidDualEndpoint(saved.Rig.Downlink, false));
    }
}
