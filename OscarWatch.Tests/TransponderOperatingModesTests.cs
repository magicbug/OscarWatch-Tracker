using OscarWatch.Core.Cloudlog;
using OscarWatch.Core.Models;
using OscarWatch.Core.Radio;

namespace OscarWatch.Tests;

public class TransponderOperatingModesTests
{
    [Theory]
    [InlineData("USB", "NOR", false, 0.7, 0.7)]
    [InlineData("USB", "REV", false, 0.7, -0.7)]
    [InlineData("LSB", "NOR", false, -0.7, -0.7)]
    [InlineData("LSB", "REV", false, -0.7, 0.7)]
    [InlineData("USB", "REV", true, 0, -0.7)]
    [InlineData("LSB", "NOR", true, 0, -0.7)]
    public void Pitch_shift_follows_sideband_and_inversion_and_round_trips(
        string downlink, string sense, bool keepSideband, double rxDelta, double txDelta)
    {
        var mode = new SatelliteTransponderMode { DownlinkMode = downlink, Doppler = sense };
        var voice = new OperatingStyleOffsets(1.24, -0.38);
        var cw = TransponderOperatingModes.CarryOffsets(mode, voice, true, keepSideband, 700);
        Assert.Equal(voice.RxKHz + rxDelta, cw.RxKHz, 9);
        Assert.Equal(voice.TxKHz + txDelta, cw.TxKHz, 9);

        var back = TransponderOperatingModes.CarryOffsets(mode, cw, false, keepSideband, 700);
        Assert.Equal(voice.RxKHz, back.RxKHz, 9);
        Assert.Equal(voice.TxKHz, back.TxKHz, 9);
    }

    [Fact]
    public void SupportsCwUplinkToggle_true_for_linear_voice_not_fm_or_beacon()
    {
        var mode = new SatelliteTransponderMode
        {
            Type = "Voice U/V",
            DownlinkKHz = 145_960,
            UplinkKHz = 435_148,
            DownlinkMode = "USB",
            UplinkMode = "LSB",
            Doppler = "REV"
        };

        Assert.True(TransponderOperatingModes.SupportsCwUplinkToggle(mode));
    }

    [Fact]
    public void SupportsCwUplinkToggle_false_when_uplink_already_cw_in_database()
    {
        var mode = new SatelliteTransponderMode
        {
            Type = "CW Transponder",
            DownlinkKHz = 145_865,
            UplinkKHz = 435_110.1,
            DownlinkMode = "USB",
            UplinkMode = "CW",
            Doppler = "REV"
        };

        Assert.False(TransponderOperatingModes.SupportsCwUplinkToggle(mode));
    }

    [Fact]
    public void GetEffectiveModes_cw_on_both_vfos_when_sideband_not_kept()
    {
        var mode = new SatelliteTransponderMode
        {
            Type = "SSB Transponder",
            DownlinkKHz = 435_850,
            UplinkKHz = 145_950,
            DownlinkMode = "USB",
            UplinkMode = "LSB",
            Doppler = "REV"
        };

        var (tx, rx) = TransponderOperatingModes.GetEffectiveModes(mode, cwUplink: true, cwKeepSidebandDownlink: false);

        Assert.Equal("CW", tx);
        Assert.Equal("CW", rx);
    }

    [Fact]
    public void GetEffectiveModes_keeps_sideband_downlink_when_setting_enabled()
    {
        var mode = new SatelliteTransponderMode
        {
            Type = "SSB Transponder",
            DownlinkKHz = 435_850,
            UplinkKHz = 145_950,
            DownlinkMode = "USB",
            UplinkMode = "LSB",
            Doppler = "REV"
        };

        var (tx, rx) = TransponderOperatingModes.GetEffectiveModes(mode, cwUplink: true, cwKeepSidebandDownlink: true);

        Assert.Equal("CW", tx);
        Assert.Equal("USB", rx);
    }

    [Fact]
    public void CloudlogTryCreate_uses_cw_on_both_vfos_when_sideband_not_kept()
    {
        var mode = new SatelliteTransponderMode
        {
            Type = "Voice U/V",
            DownlinkKHz = 145_960,
            UplinkKHz = 435_148,
            DownlinkMode = "USB",
            UplinkMode = "LSB",
            Doppler = "REV"
        };

        var corrected = DopplerFrequencyCalculator.Compute(mode, 0, 0);
        var update = CloudlogRadioMapper.TryCreate("AO-73", mode, corrected, cwUplink: true, cwKeepSidebandDownlink: false);

        Assert.NotNull(update);
        Assert.Equal("CW", update.UplinkMode);
        Assert.Equal("CW", update.DownlinkMode);
    }

    [Fact]
    public void CloudlogTryCreate_keeps_usb_downlink_when_sideband_setting_enabled()
    {
        var mode = new SatelliteTransponderMode
        {
            Type = "Voice U/V",
            DownlinkKHz = 145_960,
            UplinkKHz = 435_148,
            DownlinkMode = "USB",
            UplinkMode = "LSB",
            Doppler = "REV"
        };

        var corrected = DopplerFrequencyCalculator.Compute(mode, 0, 0);
        var update = CloudlogRadioMapper.TryCreate("AO-73", mode, corrected, cwUplink: true, cwKeepSidebandDownlink: true);

        Assert.NotNull(update);
        Assert.Equal("CW", update.UplinkMode);
        Assert.Equal("USB", update.DownlinkMode);
    }
}
