using OscarWatch.Core.Hardware;
using OscarWatch.Core.Models;
using OscarWatch.Core.Radio;
using OscarWatch.Core.Services;
using OscarWatch.Hardware;
using OscarWatch.Localization;
using OscarWatch.Rig;

namespace OscarWatch.Tests;

public sealed class Ft847OneWayCatTests
{
    private static RigSettings Settings() => new()
    {
        Enabled = true, Type = RigType.YaesuFt847, Port = "COM4", CatDelayMs = 0
    };

    private static RigController Controller(RecordingYaesuCatTransport transport) =>
        new(s => new YaesuFt847Driver(transport, 0, s.UsesFt847OneWayCat));

    [Fact]
    public async Task Settings_require_confirmation_and_revoke_it_on_port_or_model_change()
    {
        using var culture = TestUiCulture.Apply("en-GB");
        var service = new SettingsRecordingDevicesTests.TestSettingsService();
        service.Current.Rig = Settings();
        using var vm = SettingsRecordingDevicesTests.CreateViewModel(
            new SettingsRecordingDevicesTests.CountingAudioRecordingService(), service);
        var option = vm.RigFt847;
        Assert.True(option.IsVisible);
        Assert.False(option.IsChecked);
        option.IsChecked = true;
        Assert.Null(option.ConfirmedPort);
        await option.ConfirmAsync(_ => Task.FromResult(false));
        Assert.False(option.IsChecked);

        option.IsChecked = true;
        await option.ConfirmAsync(port => Task.FromResult(port == "COM4"));
        await vm.SaveAsync();
        var json = SettingsService.Serialize(service.Current);
        Assert.True(SettingsService.TryParse(json, out var saved, out var error), error);
        Assert.True(saved.Rig.Clone().UsesFt847OneWayCat);
        using var restored = SettingsRecordingDevicesTests.CreateViewModel(
            new SettingsRecordingDevicesTests.CountingAudioRecordingService(), service);
        Assert.Equal("COM4", restored.RigFt847.ConfirmedPort);
        vm.SelectedRigComPort = "COM6";
        Assert.False(option.IsChecked);
        vm.SelectedRigComPort = "COM4";
        Assert.Null(option.ConfirmedPort);
        option.IsChecked = true;
        await option.ConfirmAsync(_ => Task.FromResult(true));
        vm.SelectedRigTypeChoice = vm.RigTypeChoices.First(c => c.Value == RigType.KenwoodTs2000);
        Assert.False(option.IsVisible);
        Assert.Null(option.ConfirmedPort);
    }

    [Fact]
    public void Silent_radio_is_rejected_by_default_and_after_revocation_on_the_same_port()
    {
        var transport = new RecordingYaesuCatTransport { Silent = true };
        using var controller = Controller(transport);
        var settings = Settings();
        controller.Update(settings, null);
        Assert.Equal(RigStatusKind.IdentityMismatch, controller.GetStatus().StatusKind);
        Assert.Equal(1, transport.QueryCount);

        settings.Ft847OneWayPort = settings.Port;
        controller.RequireIdentityRecheck();
        controller.Update(settings, null);
        Assert.True(controller.GetStatus().IsConnected);
        Assert.Equal("Connected: one-way CAT (unverified)", RigStatusText.ToEnglish(controller.GetStatus()));
        controller.RequireIdentityRecheck();
        controller.Update(settings, null);
        Assert.Equal(1, transport.QueryCount);

        settings.Ft847OneWayPort = null;
        controller.Update(settings, null);
        Assert.Equal(RigStatusKind.IdentityMismatch, controller.GetStatus().StatusKind);
        Assert.False(controller.GetStatus().ShowOneWayWarning);
        Assert.Equal(2, transport.QueryCount);
    }

    [Fact]
    public void Factory_requires_the_exact_approved_port_for_single_and_dual_radios()
    {
        var settings = Settings();
        settings.Ft847OneWayPort = "COM3";
        using var normal = RigDriverFactory.Create(settings);
        Assert.False(Assert.IsType<YaesuFt847Driver>(normal).OneWayCat);
        settings.Ft847OneWayPort = settings.Port;
        using var legacy = RigDriverFactory.Create(settings);
        Assert.True(Assert.IsType<YaesuFt847Driver>(legacy).OneWayCat);
        var endpoint = new RigEndpointSettings { Type = settings.Type, Port = "COM4", Ft847OneWayPort = "COM4" };
        using var approved = RigDriverFactory.Create(endpoint);
        Assert.True(Assert.IsType<YaesuFt847Driver>(approved).OneWayCat);
        endpoint.Port = "COM5";
        using var other = RigDriverFactory.Create(endpoint);
        Assert.False(Assert.IsType<YaesuFt847Driver>(other).OneWayCat);
        endpoint.Type = RigType.YaesuFt818;
        endpoint.Port = "COM4";
        Assert.False(endpoint.UsesFt847OneWayCat);
    }

    [Theory]
    [InlineData(DopplerStrategy.Full)]
    [InlineData(DopplerStrategy.DownlinkOnly)]
    [InlineData(DopplerStrategy.UplinkOnly)]
    public void Linear_tracking_and_on_screen_tuning_work_without_a_single_poll(DopplerStrategy strategy)
    {
        var transport = new RecordingYaesuCatTransport { Silent = true };
        using var controller = Controller(transport);
        var settings = Settings();
        settings.Ft847OneWayPort = settings.Port;
        var mode = new SatelliteTransponderMode
        {
            Type = "Voice", DownlinkKHz = 435_750, UplinkKHz = 145_900,
            DownlinkMode = "USB", UplinkMode = "LSB", Doppler = "REV"
        };
        RigTrackingContext Pass(double rate) => new()
        {
            TrackState = new SatelliteTrackState
            {
                Name = "Test", NoradId = "12345", Subpoint = new GeoCoordinate(0, 0),
                LookAngles = new LookAngles(180, 25, 800, rate)
            },
            Mode = mode, DopplerStrategy = strategy, ReceiveOffsetKHz = 0.3, TransmitOffsetKHz = -0.4,
            Corrected = DopplerFrequencyCalculator.Compute(mode, rate, 0.3, -0.4, strategy: strategy)
        };
        long LastHz(byte opcode) =>
            YaesuFt847CatCodec.DecodeFrequency10Hz(transport.SentFrames.Last(f => f[4] == opcode));
        void CheckCommands(CorrectedFrequencies expected)
        {
            Assert.InRange(Math.Abs(LastHz(0x11) - expected.RadioReceiveKHz * 1000), 0, 6);
            Assert.InRange(Math.Abs(LastHz(0x21) - expected.RadioTransmitKHz * 1000), 0, 6);
        }

        controller.Update(settings, Pass(-6));
        Assert.True(controller.GetStatus().IsTracking);
        Assert.True(controller.GetStatus().ShowOneWayWarning);
        Assert.Contains(transport.SentFrames, f => f.SequenceEqual(YaesuFt847CatCodec.SatelliteModeOn.ToArray()));
        var next = Pass(6);
        controller.Update(settings, next);
        CheckCommands(next.Corrected);
        controller.NudgePassbandTrimKHz(1);
        controller.DrainCommandQueueForTests();
        controller.RunTrackingLoopOnce();
        CheckCommands(DopplerFrequencyCalculator.Compute(mode, 6, 0.3, -0.4, 1, -1, strategy));
        Assert.Equal(0, transport.QueryCount);
    }

    [Fact]
    public void Legacy_driver_never_reports_a_dial_sample_or_keys_the_cat_port()
    {
        var transport = new RecordingYaesuCatTransport();
        using var driver = new YaesuFt847Driver(transport, 0, oneWayCat: true);
        driver.Open();
        Assert.False(driver.TryConfirmIdentity());
        driver.SetFrequencyHz(145_900_000);
        Assert.Null(driver.ReadFrequencyHz(RigVfo.Main));
        Assert.Null(driver.ReadFrequencyHz(RigVfo.Sub));
        Assert.Equal(0, transport.QueryCount);
        Assert.False(driver.SupportsCatPtt);
        var count = transport.SentFrames.Count;
        driver.SetPtt(true);
        driver.SetPtt(false);
        Assert.False(driver.TrySetHandshakeLine(true, true));
        Assert.False(driver.TrySetHandshakeLine(false, true));
        Assert.Empty(transport.HandshakeLines);
        Assert.Equal(count, transport.SentFrames.Count);
    }

    [Theory]
    [InlineData(PttMethod.Cat)]
    [InlineData(PttMethod.CatPortHandshake)]
    public void Automated_ptt_does_not_report_a_successful_key(PttMethod method)
    {
        var transport = new RecordingYaesuCatTransport { Silent = true };
        using var controller = Controller(transport);
        var settings = Settings();
        settings.Ft847OneWayPort = settings.Port;
        controller.Update(settings, null);
        Assert.False(controller.UplinkSupportsCatPtt);
        using var keyer = new PttKeyer(controller, () => new PttOptions(method, PttLine.Rts, false, "", 0, 0), "Test");
        Assert.Throws<InvalidOperationException>(keyer.KeyNow);
        Assert.False(keyer.IsKeyed);
    }

    [Fact]
    public void Swapping_dual_legs_moves_the_exception_and_keeps_the_other_identity_check()
    {
        var legacy = new RecordingYaesuCatTransport { Silent = true };
        var normal = new RecordingYaesuCatTransport();
        using var controller = new RigController(endpointFactory: e =>
            new YaesuFt847Driver(e.Port == "COM4" ? legacy : normal, 0, e.UsesFt847OneWayCat));
        var settings = new RigSettings
        {
            Enabled = true, DualRadioEnabled = true,
            Downlink = new() { Type = RigType.YaesuFt847, Port = "COM4", Ft847OneWayPort = "COM4" },
            Uplink = new() { Type = RigType.YaesuFt847, Port = "COM5" }
        };
        controller.Update(settings, null);
        Assert.True(controller.GetStatus().OneWayDownlink);
        Assert.True(controller.UplinkSupportsCatPtt);
        Assert.Equal(1, normal.QueryCount);
        normal.NextQueryResponse = new byte[5];
        YaesuFt847CatCodec.EncodeFrequency10Hz(145_900_000, normal.NextQueryResponse);
        var swapped = DualRadioLegSwap.ForController(settings, swapped: true);
        controller.Update(swapped, null);
        Assert.True(controller.GetStatus().OneWayUplink);
        Assert.False(controller.UplinkSupportsCatPtt);
        Assert.Equal(2, normal.QueryCount);
        controller.RequireIdentityRecheck();
        controller.Update(swapped, null);
        Assert.Equal(RigStatusKind.IdentityMismatch, controller.GetStatus().StatusKind);
        Assert.Equal(3, normal.QueryCount);
        Assert.Equal(0, legacy.QueryCount);
    }
}
