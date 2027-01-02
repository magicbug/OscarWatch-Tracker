using OscarWatch.Core.Models;
using OscarWatch.Core.Services;

namespace OscarWatch.Tests;

public sealed class RotatorSettingsTests
{
    [Fact]
    public void Missing_end_stop_defaults_to_north_without_changing_calibration()
    {
        Assert.Equal(0, new RotatorSettings().AzimuthEndStopDeg);
        Assert.True(SettingsService.TryParse("""{"rotator":{"azimuthOffsetDeg":2.5}}""", out var parsed, out var error), error);
        Assert.Equal(0, parsed.Rotator.AzimuthEndStopDeg);
        Assert.Equal(2.5, parsed.Rotator.AzimuthOffsetDeg);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(360)]
    public void Invalid_end_stop_does_not_replace_valid_heading(int invalid)
    {
        var settings = new RotatorSettings { AzimuthEndStopDeg = 180 };
        settings.AzimuthEndStopDeg = invalid;
        Assert.Equal(180, settings.AzimuthEndStopDeg);
    }

    [Theory]
    [InlineData(180, 0)]
    [InlineData(0, 180)]
    [InlineData(359, 127)]
    [InlineData(127, 359)]
    public async Task Settings_editor_saves_end_stop_independently_of_calibration(int initial, int edited)
    {
        using var culture = TestUiCulture.Apply();
        var folder = Directory.CreateTempSubdirectory("oscarwatch-end-stop-");
        try
        {
            var path = Path.Combine(folder.FullName, "settings.json");
            using var settings = new SettingsService(path);
            settings.Current.Rotator.AzimuthEndStopDeg = initial;
            settings.Current.Rotator.AzimuthOffsetDeg = -2.5;
            using var vm = SettingsRecordingDevicesTests.CreateViewModel(new FakeAudioRecordingService(), settings);

            Assert.Equal(initial, vm.RotatorAzimuthEndStopDeg);
            vm.RotatorAzimuthEndStopDeg = edited;
            Assert.Equal(initial, settings.Current.Rotator.AzimuthEndStopDeg);
            await vm.SaveAsync();

            using var reloaded = new SettingsService(path);
            reloaded.Load();
            Assert.Null(reloaded.LoadError);
            Assert.Equal(edited, reloaded.Current.Rotator.AzimuthEndStopDeg);
            Assert.Equal(-2.5, reloaded.Current.Rotator.AzimuthOffsetDeg);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void Changing_end_stop_updates_smart_450_and_keeps_park_compass_bearing()
    {
        using var vm = SettingsRecordingDevicesTests.CreateViewModel(new FakeAudioRecordingService());
        var changed = new HashSet<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        vm.RotatorParkAzimuthDeg = 405;
        Assert.True(vm.RotatorSmartAzimuth450Active);

        vm.RotatorAzimuthEndStopDeg = 180;
        Assert.Contains(nameof(vm.IsRotatorSmartAzimuth450Enabled), changed);
        Assert.False(vm.IsRotatorSmartAzimuth450Enabled);
        Assert.False(vm.RotatorSmartAzimuth450Active);
        Assert.Equal(360, vm.RotatorParkAzimuthMaximum);
        Assert.Equal(45, vm.RotatorParkAzimuthDeg);

        vm.RotatorAzimuthEndStopDeg = 0;
        Assert.True(vm.IsRotatorSmartAzimuth450Enabled);
        Assert.True(vm.RotatorSmartAzimuth450Active);
        Assert.Equal(450, vm.RotatorParkAzimuthMaximum);

        vm.SelectedAzimuthRangeChoice = vm.AzimuthRangeChoices.Single(c => c.Value == RotatorAzimuthRange.Deg360);
        Assert.False(vm.IsRotatorSmartAzimuth450Enabled);
    }

    [Fact]
    public void End_stop_reversal_is_off_by_default_and_when_missing_from_json()
    {
        Assert.False(new RotatorSettings().ReverseAtAzimuthEndStop);
        Assert.True(SettingsService.TryParse("""{"rotator":{"azimuthEndStopDeg":180}}""", out var parsed, out var error), error);
        Assert.False(parsed.Rotator.ReverseAtAzimuthEndStop);
    }

    [Fact]
    public async Task Settings_editor_saves_end_stop_reversal()
    {
        using var culture = TestUiCulture.Apply();
        var folder = Directory.CreateTempSubdirectory("oscarwatch-end-stop-reversal-");
        try
        {
            var path = Path.Combine(folder.FullName, "settings.json");
            using var settings = new SettingsService(path);
            settings.Current.Rotator.AzimuthEndStopDeg = 180;
            using var vm = SettingsRecordingDevicesTests.CreateViewModel(new FakeAudioRecordingService(), settings);

            Assert.False(vm.RotatorReverseAtAzimuthEndStop);
            vm.RotatorReverseAtAzimuthEndStop = true;
            await vm.SaveAsync();

            using var reloaded = new SettingsService(path);
            reloaded.Load();
            Assert.Null(reloaded.LoadError);
            Assert.True(reloaded.Current.Rotator.ReverseAtAzimuthEndStop);
            Assert.Equal(180, reloaded.Current.Rotator.AzimuthEndStopDeg);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void End_stop_reversal_option_shows_only_for_a_non_north_stop()
    {
        using var vm = SettingsRecordingDevicesTests.CreateViewModel(new FakeAudioRecordingService());
        var changed = new HashSet<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        vm.RotatorAzimuthEndStopDeg = 0;
        Assert.False(vm.ShowRotatorEndStopReversal);

        vm.RotatorAzimuthEndStopDeg = 180;
        Assert.Contains(nameof(vm.ShowRotatorEndStopReversal), changed);
        Assert.True(vm.ShowRotatorEndStopReversal);

        vm.SelectedRotatorTypeChoice = vm.RotatorTypeChoices.Single(c => c.Value == RotatorType.AntRunner);
        Assert.False(vm.ShowRotatorEndStopReversal);
    }

    [Fact]
    public void AntRunner_hides_end_stop_and_does_not_apply_its_limits()
    {
        using var vm = SettingsRecordingDevicesTests.CreateViewModel(new FakeAudioRecordingService());
        vm.RotatorAzimuthEndStopDeg = 180;
        Assert.True(vm.ShowRotatorAzimuthEndStop);
        vm.SelectedRotatorTypeChoice = vm.RotatorTypeChoices.Single(c => c.Value == RotatorType.AntRunner);
        Assert.False(vm.ShowRotatorAzimuthEndStop);
        Assert.Equal(450, vm.RotatorParkAzimuthMaximum);
        vm.SelectedAzimuthRangeChoice = vm.AzimuthRangeChoices.Single(c => c.Value == RotatorAzimuthRange.Deg450);
        vm.RotatorAzimuthEndStopDeg = 0;
        Assert.False(vm.IsRotatorSmartAzimuth450Enabled);
    }

    [Fact]
    public void UsesNetworkEndpoint_true_for_urc()
    {
        var settings = new RotatorSettings
        {
            Type = RotatorType.UrcTcp,
            TransportKind = RotatorTransportKind.Serial
        };
        Assert.True(settings.UsesNetworkEndpoint);
        Assert.False(settings.UsesSerialPort);
    }

    [Fact]
    public void UsesNetworkEndpoint_true_for_spid_md01_even_when_transport_serial()
    {
        var settings = new RotatorSettings
        {
            Type = RotatorType.SpidMd01,
            TransportKind = RotatorTransportKind.Serial,
            NetworkHost = "192.168.0.10",
            NetworkPort = 23,
            Port = "COM3"
        };
        Assert.True(settings.UsesNetworkEndpoint);
        Assert.False(settings.UsesSerialPort);
        Assert.True(settings.HasConfiguredEndpoint);
    }

    [Fact]
    public void HasConfiguredEndpoint_requires_host_for_spid_md01()
    {
        var settings = new RotatorSettings
        {
            Type = RotatorType.SpidMd01,
            NetworkHost = "",
            NetworkPort = 23,
            Port = "COM3"
        };
        Assert.False(settings.HasConfiguredEndpoint);

        settings.NetworkHost = "192.168.0.10";
        Assert.True(settings.HasConfiguredEndpoint);
    }

    [Fact]
    public void UsesNetworkEndpoint_true_for_rotctl_tcp_even_when_transport_serial()
    {
        var settings = new RotatorSettings
        {
            Type = RotatorType.RotCtlTcp,
            TransportKind = RotatorTransportKind.Serial,
            NetworkHost = "g5500-hamlib-adaptor",
            NetworkPort = RotatorSettings.DefaultRotCtlNetworkPort,
            Port = "COM3"
        };
        Assert.Equal(4533, RotatorSettings.DefaultRotCtlNetworkPort);
        Assert.True(settings.UsesNetworkEndpoint);
        Assert.False(settings.UsesSerialPort);
        Assert.True(settings.HasConfiguredEndpoint);
        Assert.Empty(settings.GetConfiguredSerialPorts());
    }

    [Fact]
    public void HasConfiguredEndpoint_requires_host_for_rotctl_tcp()
    {
        var settings = new RotatorSettings
        {
            Type = RotatorType.RotCtlTcp,
            NetworkHost = "",
            NetworkPort = RotatorSettings.DefaultRotCtlNetworkPort,
            Port = "COM3"
        };
        Assert.False(settings.HasConfiguredEndpoint);

        settings.NetworkHost = "192.168.1.50";
        Assert.True(settings.HasConfiguredEndpoint);
    }

    [Fact]
    public void UsesNetworkEndpoint_true_for_tcp_serial_transport()
    {
        var settings = new RotatorSettings
        {
            Type = RotatorType.YaesuGs232,
            TransportKind = RotatorTransportKind.Tcp,
            NetworkHost = "192.168.1.20",
            NetworkPort = 4001
        };
        Assert.True(settings.UsesNetworkEndpoint);
        Assert.False(settings.UsesSerialPort);
        Assert.True(settings.HasConfiguredEndpoint);
    }

    [Fact]
    public void HasConfiguredEndpoint_requires_host_for_tcp_serial()
    {
        var settings = new RotatorSettings
        {
            Type = RotatorType.EasyComm,
            TransportKind = RotatorTransportKind.Tcp,
            NetworkHost = "",
            NetworkPort = 4001,
            Port = "COM3"
        };
        Assert.False(settings.HasConfiguredEndpoint);

        settings.NetworkHost = "127.0.0.1";
        Assert.True(settings.HasConfiguredEndpoint);
    }

    [Fact]
    public void UsesSerialPort_when_serial_transport()
    {
        var settings = new RotatorSettings
        {
            Type = RotatorType.Spid,
            TransportKind = RotatorTransportKind.Serial,
            Port = "COM5"
        };
        Assert.True(settings.UsesSerialPort);
        Assert.False(settings.UsesNetworkEndpoint);
        Assert.True(settings.HasConfiguredEndpoint);
    }

    [Fact]
    public void GreenHeron_requires_both_ports()
    {
        var settings = new RotatorSettings
        {
            Type = RotatorType.GreenHeronRt21,
            Port = "COM3",
            ElevationPort = ""
        };
        Assert.True(settings.UsesDualSerialPorts);
        Assert.True(settings.UsesSerialPort);
        Assert.False(settings.UsesNetworkEndpoint);
        Assert.False(settings.HasConfiguredEndpoint);

        settings.ElevationPort = "COM4";
        Assert.True(settings.HasConfiguredEndpoint);
        Assert.Equal(new[] { "COM3", "COM4" }, settings.GetConfiguredSerialPorts());
    }

    [Fact]
    public void ClampParkElevation_allows_minus_10_for_spid_only()
    {
        Assert.Equal(-10, RotatorSettings.ClampParkElevationDeg(
            RotatorType.Spid, RotatorElevationRange.Deg180, -10));
        Assert.Equal(-10, RotatorSettings.ClampParkElevationDeg(
            RotatorType.SpidMd01, RotatorElevationRange.Deg90, -40));
        Assert.Equal(90, RotatorSettings.ClampParkElevationDeg(
            RotatorType.Spid, RotatorElevationRange.Deg90, 120));
        Assert.Equal(0, RotatorSettings.ClampParkElevationDeg(
            RotatorType.YaesuGs232, RotatorElevationRange.Deg180, -10));
        Assert.Equal(0, RotatorSettings.ClampParkElevationDeg(
            RotatorType.EasyComm, RotatorElevationRange.Deg180, -10));
    }

    [Fact]
    public void Missing_prosistel_protocol_defaults_to_combo()
    {
        Assert.Equal(ProsistelProtocol.ComboAzEl, new RotatorSettings().ProsistelProtocol);
        Assert.True(SettingsService.TryParse("""{"rotator":{"type":"prosistel"}}""", out var parsed, out var error), error);
        Assert.Equal(RotatorType.Prosistel, parsed.Rotator.Type);
        Assert.Equal(ProsistelProtocol.ComboAzEl, parsed.Rotator.ProsistelProtocol);
    }

    [Fact]
    public void Selecting_prosistel_sets_9600_baud_and_shows_protocol()
    {
        using var vm = SettingsRecordingDevicesTests.CreateViewModel(new FakeAudioRecordingService());
        vm.SelectedRotatorTypeChoice = vm.RotatorTypeChoices.Single(c => c.Value == RotatorType.Prosistel);
        Assert.Equal(9600, vm.RotatorBaudRate);
        Assert.True(vm.ShowProsistelProtocolOption);
        Assert.False(vm.ShowRotatorAzimuthOnlyOption);
        vm.SelectedRotatorTypeChoice = vm.RotatorTypeChoices.Single(c => c.Value == RotatorType.YaesuGs232);
        Assert.False(vm.ShowProsistelProtocolOption);
    }

    [Fact]
    public async Task Settings_editor_saves_prosistel_protocol()
    {
        using var culture = TestUiCulture.Apply();
        var folder = Directory.CreateTempSubdirectory("oscarwatch-prosistel-");
        try
        {
            var path = Path.Combine(folder.FullName, "settings.json");
            using var settings = new SettingsService(path);
            using var vm = SettingsRecordingDevicesTests.CreateViewModel(new FakeAudioRecordingService(), settings);

            vm.SelectedRotatorTypeChoice = vm.RotatorTypeChoices.Single(c => c.Value == RotatorType.Prosistel);
            vm.SelectedProsistelProtocolChoice = vm.ProsistelProtocolChoices.Single(c => c.Value == ProsistelProtocol.CboxAzEl);
            await vm.SaveAsync();

            using var reloaded = new SettingsService(path);
            reloaded.Load();
            Assert.Null(reloaded.LoadError);
            Assert.Equal(RotatorType.Prosistel, reloaded.Current.Rotator.Type);
            Assert.Equal(ProsistelProtocol.CboxAzEl, reloaded.Current.Rotator.ProsistelProtocol);
            Assert.Equal(9600, reloaded.Current.Rotator.BaudRate);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void GreenHeron_ignores_tcp_transport_kind()
    {
        var settings = new RotatorSettings
        {
            Type = RotatorType.GreenHeronRt21,
            TransportKind = RotatorTransportKind.Tcp,
            Port = "COM3",
            ElevationPort = "COM4",
            NetworkHost = "127.0.0.1",
            NetworkPort = 4001
        };
        Assert.False(settings.UsesNetworkEndpoint);
        Assert.True(settings.UsesSerialPort);
        Assert.True(settings.HasConfiguredEndpoint);
    }
}
