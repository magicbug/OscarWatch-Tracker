using System.Text.Json;
using System.Text.Json.Serialization;
using OscarWatch.Core.Models;
using OscarWatch.Core.Radio;
using OscarWatch.Localization;
using OscarWatch.Rig;
using OscarWatch.ViewModels;

namespace OscarWatch.Tests;

public sealed class TransverterTests
{
    private const long MHz = 1_000_000;

    private static TransverterSettings Lnb() => new()
    {
        Name = "LNB", LoHz = 9750 * MHz, RfMinHz = 10_489_500_000, RfMaxHz = 10_500 * MHz
    };

    private static TransverterSettings UhfLnb() => new()
    {
        Name = "LNB 432", LoHz = 10_057_500_000, RfMinHz = 10_489_500_000, RfMaxHz = 10_500 * MHz
    };

    private static TransverterSettings Upconverter() => new()
    {
        Name = "Up", LoHz = 2256 * MHz, RfMinHz = 2400 * MHz, RfMaxHz = 2410 * MHz
    };

    private static TransverterSettings HighSideUpconverter() => new()
    {
        Name = "Up high", LoHz = 2545 * MHz, Side = TransverterLoSide.High, RfMinHz = 2400 * MHz, RfMaxHz = 2410 * MHz
    };

    private static TransverterSettings HighSideLnb() => new()
    {
        Name = "LNB high", LoHz = 10_600 * MHz, Side = TransverterLoSide.High, RfMinHz = 10_489 * MHz, RfMaxHz = 10_500 * MHz
    };

    [Fact]
    public void Low_side_subtracts_lo()
    {
        Assert.True(TransverterConverter.TryRfToIf(Lnb(), 10_489_745_000, out var ifHz));
        Assert.Equal(739_745_000, ifHz);
        Assert.Equal(10_489_745_000, TransverterConverter.IfToRf(Lnb(), ifHz));
    }

    [Fact]
    public void High_side_subtracts_rf_from_lo()
    {
        Assert.True(TransverterConverter.TryRfToIf(HighSideLnb(), 10_489_745_000, out var ifHz));
        Assert.Equal(110_255_000, ifHz);
        Assert.Equal(10_489_745_000, TransverterConverter.IfToRf(HighSideLnb(), ifHz));
    }

    [Fact]
    public void Calibration_applies_ppm_then_hz()
    {
        var lnb = Lnb();
        lnb.CalibrationPpm = 2;
        lnb.CalibrationHz = -500;

        Assert.Equal(9750 * MHz + 19_500 - 500, TransverterConverter.ActualLoHz(lnb));
        Assert.True(TransverterConverter.TryRfToIf(lnb, 10_489_745_000, out var ifHz));
        Assert.Equal(739_745_000 - 19_000, ifHz);
        Assert.Equal(10_489_745_000, TransverterConverter.IfToRf(lnb, ifHz));
    }

    [Fact]
    public void First_enabled_match_wins_and_other_frequencies_pass_through()
    {
        var off = Lnb();
        off.Enabled = false;
        var first = UhfLnb();
        List<TransverterSettings> list = [off, first, Lnb()];

        Assert.Same(first, TransverterConverter.Select(list, 10_489_500_000));
        Assert.Null(TransverterConverter.Select(list, 435 * MHz));
        Assert.True(TransverterConverter.TryRfToIf(null, 435 * MHz, out var same));
        Assert.Equal(435 * MHz, same);
        Assert.Equal(435 * MHz, TransverterConverter.IfToRf(null, 435 * MHz));
    }

    [Theory]
    [InlineData(TransverterLoSide.Low, 100)]
    [InlineData(TransverterLoSide.Low, 90)]
    [InlineData(TransverterLoSide.High, 100)]
    [InlineData(TransverterLoSide.High, 110)]
    public void Non_positive_if_is_refused(TransverterLoSide side, int rfMHz)
    {
        var converter = new TransverterSettings { LoHz = 100 * MHz, Side = side, RfMinHz = 1, RfMaxHz = 200 * MHz };
        Assert.False(TransverterConverter.TryRfToIf(converter, rfMHz * MHz, out _));
    }

    [Theory]
    [InlineData("USB", "LSB")]
    [InlineData("LSB", "USB")]
    [InlineData("DATA-USB", "DATA-LSB")]
    [InlineData("DATA-LSB", "DATA-USB")]
    [InlineData("FM", "FM")]
    [InlineData("FM-N", "FM-N")]
    [InlineData("DATA-FM", "DATA-FM")]
    [InlineData("DV", "DV")]
    [InlineData("CW", "CW")]
    public void High_side_swaps_only_sidebands(string mode, string expected)
    {
        Assert.Equal(expected, TransverterConverter.ToRadioMode(HighSideLnb(), mode));
        Assert.Equal(mode, TransverterConverter.ToRadioMode(Lnb(), mode));
    }

    [Fact]
    public void Every_preset_converts_its_whole_range()
    {
        foreach (var preset in TransverterPreset.All)
        {
            var converter = new TransverterSettings
            {
                LoHz = preset.LoHz, Side = preset.Side, RfMinHz = preset.RfMinHz, RfMaxHz = preset.RfMaxHz
            };
            Assert.InRange(preset.ExampleHz, preset.RfMinHz, preset.RfMaxHz);
            Assert.True(TransverterConverter.TryRfToIf(converter, preset.RfMinHz, out _), preset.Name);
            Assert.True(TransverterConverter.TryRfToIf(converter, preset.RfMaxHz, out _), preset.Name);
        }
    }

    [Fact]
    public void Old_settings_json_has_no_converters()
    {
        var rig = JsonSerializer.Deserialize<RigSettings>("{\"Enabled\":true,\"Downlink\":{\"Port\":\"COM3\"}}")!;

        Assert.Empty(rig.DownlinkTransverters);
        Assert.Empty(rig.UplinkTransverters);
        Assert.Empty(rig.Downlink.Transverters);
    }

    [Fact]
    public void Converters_round_trip_through_json()
    {
        var options = new JsonSerializerOptions { Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) } };
        var converter = HighSideLnb();
        converter.CalibrationPpm = 1.25;
        converter.CalibrationHz = -40;
        var rig = new RigSettings { DownlinkTransverters = [converter] };
        rig.Uplink.Transverters = [Upconverter()];

        var copy = JsonSerializer.Deserialize<RigSettings>(JsonSerializer.Serialize(rig, options), options)!;

        Assert.Equal(TransverterConverter.Signature(rig.DownlinkTransverters), TransverterConverter.Signature(copy.DownlinkTransverters));
        Assert.Equal(2256 * MHz, Assert.Single(copy.Uplink.Transverters).LoHz);
    }

    [Theory]
    [InlineData(RigType.KenwoodTs890s)]
    [InlineData(RigType.KenwoodTs590sg)]
    [InlineData(RigType.FlexSmartSdr)]
    public void Radios_that_own_their_transverter_are_not_wrapped(RigType type)
    {
        var rig = new RecordingRigDriver();
        Assert.Same(rig, TransverterRigDriver.Wrap(rig, new RigEndpointSettings { Type = type, Transverters = [Lnb()] }));
    }

    [Fact]
    public void Factory_wraps_only_when_a_converter_is_enabled()
    {
        var endpoint = new RigEndpointSettings { Type = RigType.IcomIc705, Port = "COM9" };
        using (var plain = RigDriverFactory.Create(endpoint))
            Assert.IsNotType<TransverterRigDriver>(plain);

        endpoint.Transverters = [Upconverter()];
        using var wrapped = RigDriverFactory.Create(endpoint);
        Assert.IsType<TransverterRigDriver>(wrapped);
        Assert.IsNotType<TransverterRigDriver>(RigDriverUnwrap.Inner(wrapped));
    }

    [Fact]
    public void Latched_converter_holds_past_the_range_edge()
    {
        var rig = new RecordingRigDriver();
        var driver = (TransverterRigDriver)TransverterRigDriver.Wrap(
            rig, new RigEndpointSettings { Type = RigType.SdrConsole, Transverters = [Lnb()] });
        driver.BeginPass(10_489_500_000, 0);

        Assert.True(driver.SetFrequencyHz(10_489_499_000));
        Assert.Equal(739_499_000, rig.MainHz);
        Assert.Equal(10_489_499_000, driver.ReadFrequencyHz(RigVfo.Main));
    }

    [Fact]
    public void Dual_radio_writes_doppler_as_if_and_reports_rf()
    {
        var down = new RecordingRigDriver();
        var up = new RecordingRigDriver();
        using var controller = DualController(down, up);
        var context = Context(Qo100(), rangeRate: 3);

        controller.Update(DualSettings(Lnb(), Upconverter()), context);

        var rxRf = (long)Math.Round(context.Corrected!.RadioReceiveKHz * 1000);
        var txRf = (long)Math.Round(context.Corrected.RadioTransmitKHz * 1000);
        Assert.InRange(Math.Abs(rxRf - 10_489_745_000), 100_000, 110_000);
        Assert.InRange(down.MainHz, rxRf - 9750 * MHz - 1, rxRf - 9750 * MHz + 1);
        Assert.InRange(up.MainHz, txRf - 2256 * MHz - 1, txRf - 2256 * MHz + 1);
        Assert.Equal(down.MainHz + 9750 * MHz, controller.GetStatus().LastReceiveHz);
        Assert.Equal(up.MainHz + 2256 * MHz, controller.GetStatus().LastTransmitHz);
    }

    [Fact]
    public void Dual_radio_high_side_inverts_dial_trim()
    {
        var down = new RecordingRigDriver();
        var up = new RecordingRigDriver();
        using var controller = DualController(down, up);

        controller.Update(DualSettings(HighSideLnb(), Upconverter()), Context(Qo100()));
        Assert.Equal("LSB", down.ModesByVfo.Values.Last());
        Assert.Equal("USB", up.ModesByVfo.Values.Last());
        Thread.Sleep(650);

        var txAfterInit = up.MainHz;
        for (var i = 0; i < 3; i++)
            controller.RunTrackingLoopOnce();
        down.MainHz += 2_000;
        for (var i = 0; i < 10; i++)
            controller.RunTrackingLoopOnce();

        var status = controller.GetStatus();
        Assert.InRange(status.ManualReceiveAdjustKHz, -2.1, -1.9);
        Assert.InRange(status.ManualTransmitAdjustKHz, -2.1, -1.9);
        Assert.True(up.MainHz < txAfterInit);
    }

    [Theory]
    [InlineData(145_000_000, 435_000_000, 1)]
    [InlineData(435_000_000, 145_000_000, 0)]
    [InlineData(1_270_000_000, 435_000_000, 1)]
    public void Single_radio_uses_each_list_on_its_vfo_and_swaps_by_if(long mainHz, long subHz, int exchanges)
    {
        var rig = new RecordingRigDriver { RigType = RigType.IcomIc9700, MainHz = mainHz, SubHz = subHz };
        using var controller = new RigController(_ => rig);
        var settings = SingleSettings(UhfLnb(), HighSideUpconverter());

        controller.Update(settings, Context(Qo100()));
        controller.DrainCommandQueueForTests();

        Assert.Equal(exchanges, rig.ExchangeVfoCallCount);
        Assert.Equal(432_245_000, rig.MainHz);
        Assert.Equal(144_755_000, rig.SubHz);
        Assert.Equal("USB", rig.ModesByVfo[RigVfo.Main]);
        Assert.Equal("LSB", rig.ModesByVfo[RigVfo.Sub]);
        Assert.Equal(10_489_745_000, controller.GetStatus().LastReceiveHz);
    }

    [Fact]
    public void Single_radio_split_layout_uses_the_transmit_list_on_vfo_b()
    {
        var rig = new RecordingRigDriver();
        using var controller = new RigController(_ => rig);
        var settings = SingleSettings(UhfLnb(), new TransverterSettings
        {
            LoHz = 1966 * MHz, RfMinHz = 2400 * MHz, RfMaxHz = 2410 * MHz
        });

        controller.Update(settings, Context(Qo100()));
        controller.DrainCommandQueueForTests();

        Assert.True(rig.LastSplitOn);
        Assert.Equal(432_245_000, rig.MainHz);
        Assert.Equal(434_245_000, rig.SubHz);
    }

    [Fact]
    public void Single_radio_beacon_moves_the_if_band_to_main()
    {
        var rig = new RecordingRigDriver { MainHz = 145_800_000, SubHz = 436_500_000 };
        using var controller = new RigController(_ => rig);
        var mode = Qo100();
        mode.UplinkKHz = 0;

        controller.Update(SingleSettings(UhfLnb(), Upconverter()), Context(mode));
        controller.DrainCommandQueueForTests();

        Assert.Equal(1, rig.ExchangeVfoCallCount);
        Assert.Equal(432_245_000, rig.MainHz);
    }

    [Fact]
    public void Out_of_range_if_reports_status_without_writing()
    {
        var down = new RecordingRigDriver();
        var up = new RecordingRigDriver();
        using var controller = DualController(down, up);
        var settings = DualSettings(Lnb(), Upconverter());
        settings.Downlink.Type = RigType.IcomIc7300;
        var context = Context(Qo100());

        controller.Update(settings, context);
        controller.Update(settings, context);
        controller.RunTrackingLoopOnce();

        var status = controller.GetStatus();
        Assert.Equal(RigStatusKind.TransverterIfOutOfRange, status.StatusKind);
        Assert.Equal("739.745", status.StatusDetail);
        Assert.Contains("7300", status.StatusPort);
        Assert.False(status.IsTracking);
        Assert.Equal(0, down.SetFrequencyCallCount);
        Assert.Equal(0, up.SetFrequencyCallCount);
    }

    [Fact]
    public void Settings_editor_previews_and_blocks_an_unreachable_if()
    {
        var list = new TransverterListSettingsViewModel(LocalizationService.Instance, "Settings.Radio.Transverter.Custom")
        {
            RigType = RigType.SdrConsole,
            UseConverters = true
        };
        var entry = Assert.Single(list.Entries);
        Assert.True(entry.HasError);

        entry.SelectedPreset = list.Presets[1];
        Assert.Contains("739.745", entry.Preview);
        Assert.Null(list.FindSaveError());

        list.RigType = RigType.IcomIc7300;
        entry.IsExpanded = false;
        Assert.NotNull(list.FindSaveError());
        Assert.True(entry.IsExpanded);

        entry.LoText = "10460";
        Assert.Null(list.FindSaveError());
        Assert.Null(entry.SelectedPreset!.Preset);

        entry.LoText = "10520";
        entry.SelectedSide = list.Sides[1];
        Assert.Contains("LSB", entry.Preview);
        Assert.Equal(TransverterLoSide.High, Assert.Single(list.ToSettings()).Side);

        list.UseConverters = false;
        Assert.False(Assert.Single(list.ToSettings()).Enabled);
    }

    private static RigController DualController(RecordingRigDriver down, RecordingRigDriver up) =>
        new(endpointFactory: ep => ep.Port == "COM_DL" ? down : up);

    private static RigSettings DualSettings(TransverterSettings rx, TransverterSettings tx) => new()
    {
        Enabled = true,
        DualRadioEnabled = true,
        DopplerThresholdLinearHz = 50,
        Downlink = new RigEndpointSettings { Type = RigType.SdrConsole, Port = "COM_DL", CatDelayMs = 0, Transverters = [rx] },
        Uplink = new RigEndpointSettings { Type = RigType.IcomIc705, Port = "COM_UL", CatDelayMs = 0, Transverters = [tx] }
    };

    private static RigSettings SingleSettings(TransverterSettings rx, TransverterSettings tx) => new()
    {
        Enabled = true,
        Type = RigType.IcomIc9700,
        Port = "COM1",
        CatDelayMs = 0,
        DownlinkTransverters = [rx],
        UplinkTransverters = [tx]
    };

    private static SatelliteTransponderMode Qo100() => new()
    {
        Type = "NB",
        DownlinkKHz = 10_489_745,
        UplinkKHz = 2_400_245,
        DownlinkMode = "USB",
        UplinkMode = "USB",
        Doppler = "NOR"
    };

    private static RigTrackingContext Context(SatelliteTransponderMode mode, double rangeRate = 0) => new()
    {
        TrackState = new SatelliteTrackState
        {
            Name = "QO-100",
            NoradId = "43700",
            Subpoint = new GeoCoordinate(0, 26),
            LookAngles = new LookAngles(160, 25, 38000, rangeRate)
        },
        Mode = mode,
        Corrected = DopplerFrequencyCalculator.Compute(mode, rangeRate, 0),
        DopplerStrategy = DopplerStrategy.Full
    };
}
