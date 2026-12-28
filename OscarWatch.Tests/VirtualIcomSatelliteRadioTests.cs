using OscarWatch.Core.Models;
using OscarWatch.Core.Radio;
using OscarWatch.Rig;

namespace OscarWatch.Tests;

public sealed class VirtualIcomSatelliteRadioTests
{
    [Fact]
    public void Ic9700_satellite_mode_uses_16_5a_and_rejects_1a_07()
    {
        var radio = VirtualIcomSatelliteRadio.Ic9700();
        radio.Open();

        AssertAck(radio.WriteCommand([0x16, 0x5A, 0x01]));
        Assert.True(radio.SatelliteMode);
        Assert.Equal(true, DecodeToggle(radio.WriteCommand([0x16, 0x5A]), 0x16, 0x5A));

        AssertNak(radio.WriteCommand([0x1A, 0x07, 0x01]));
        Assert.True(radio.SatelliteMode);
    }

    [Fact]
    public void Ic910_satellite_mode_uses_1a_07_and_rejects_16_5a()
    {
        var radio = VirtualIcomSatelliteRadio.Ic910();
        radio.Open();

        AssertAck(radio.WriteCommand([0x1A, 0x07, 0x01]));
        Assert.True(radio.SatelliteMode);
        Assert.Equal(true, DecodeToggle(radio.WriteCommand([0x1A, 0x07]), 0x1A, 0x07));

        AssertNak(radio.WriteCommand([0x16, 0x5A, 0x01]));
        Assert.True(radio.SatelliteMode);
    }

    [Fact]
    public void Split_is_rejected_in_satellite_mode()
    {
        var radio = VirtualIcomSatelliteRadio.Ic9700();
        radio.Open();
        AssertAck(radio.WriteCommand([0x16, 0x5A, 0x01]));

        AssertNak(radio.WriteCommand([0x0F, 0x01]));
        Assert.False(radio.SplitOn);
    }

    [Fact]
    public void Satellite_mode_on_is_ignored_while_split_is_on()
    {
        var radio = VirtualIcomSatelliteRadio.Ic910();
        radio.Open();
        AssertAck(radio.WriteCommand([0x0F, 0x01]));
        Assert.True(radio.SplitOn);

        AssertAck(radio.WriteCommand([0x1A, 0x07, 0x01]));
        Assert.False(radio.SatelliteMode);
        Assert.True(radio.SplitOn);
    }

    [Fact]
    public void Exchange_is_rejected_while_split_is_on()
    {
        var radio = VirtualIcomSatelliteRadio.Ic9700();
        radio.Open();
        AssertAck(radio.WriteCommand([0x0F, 0x01]));

        AssertNak(radio.WriteCommand([0x07, 0xB0]));
        Assert.Equal(0, radio.ExchangeCount);
        Assert.Equal(145_500_000, radio.VfoAHz);
    }

    [Fact]
    public void Satellite_frequency_write_naks_when_main_and_sub_would_share_a_band()
    {
        var radio = VirtualIcomSatelliteRadio.Ic9700();
        radio.Open();
        radio.SatMainHz = 435_700_000;
        radio.SatSubHz = 145_900_000;
        AssertAck(radio.WriteCommand([0x16, 0x5A, 0x01]));
        radio.WriteCommand([0x07, 0xD0]);

        AssertNak(radio.WriteCommand(IcomCivCodec.EncodeSetFrequencyHz(145_950_000)));
        Assert.Equal(435_700_000, radio.SatMainHz);

        AssertAck(radio.WriteCommand(IcomCivCodec.EncodeSetFrequencyHz(435_640_000)));
        Assert.Equal(435_640_000, radio.SatMainHz);
    }

    [Fact]
    public void Main_and_sub_reads_follow_the_selected_satellite_vfo()
    {
        var radio = VirtualIcomSatelliteRadio.Ic9700();
        radio.Open();
        radio.SatMainHz = 435_640_000;
        radio.SatSubHz = 145_965_000;
        AssertAck(radio.WriteCommand([0x16, 0x5A, 0x01]));

        radio.WriteCommand([0x07, 0xD0]);
        Assert.Equal(435_640_000, DecodeHz(radio.WriteCommand([0x03])));

        radio.WriteCommand([0x07, 0xD1]);
        Assert.Equal(145_965_000, DecodeHz(radio.WriteCommand([0x03])));
    }

    [Fact]
    public void Normal_and_satellite_memories_stay_independent()
    {
        var radio = VirtualIcomSatelliteRadio.Ic9700();
        radio.Open();
        radio.VfoAHz = 145_500_000;
        radio.SatMainHz = 435_600_000;

        Assert.Equal(145_500_000, DecodeHz(radio.WriteCommand([0x03])));

        AssertAck(radio.WriteCommand([0x16, 0x5A, 0x01]));
        radio.WriteCommand([0x07, 0xD0]);
        Assert.Equal(435_600_000, DecodeHz(radio.WriteCommand([0x03])));

        AssertAck(radio.WriteCommand([0x16, 0x5A, 0x00]));
        Assert.Equal(145_500_000, DecodeHz(radio.WriteCommand([0x03])));
    }

    [Fact]
    public void Ic910_data_command_is_rejected_and_fm_narrow_keeps_filter_2()
    {
        var radio = VirtualIcomSatelliteRadio.Ic910();
        radio.Open();

        AssertNak(radio.WriteCommand([0x1A, 0x06, 0x01, 0x01]));
        AssertAck(radio.WriteCommand([0x06, 0x05, 0x02]));
        Assert.Equal(0x05, radio.VfoAMode);
        Assert.Equal(0x02, radio.VfoAFilter);
    }

    [Fact]
    public void Ic9700_data_mode_is_stored_on_the_selected_vfo()
    {
        var radio = VirtualIcomSatelliteRadio.Ic9700();
        radio.Open();
        AssertAck(radio.WriteCommand([0x16, 0x5A, 0x01]));
        radio.WriteCommand([0x07, 0xD1]);

        AssertAck(radio.WriteCommand([0x06, 0x00]));
        AssertAck(radio.WriteCommand([0x1A, 0x06, 0x01, 0x01]));
        Assert.Equal(0x00, radio.SatSubMode);
        Assert.True(radio.SatSubDataOn);
        Assert.False(radio.SatMainDataOn);
    }

    [Fact]
    public void Ic910_without_ux910_rejects_23cm()
    {
        var radio = VirtualIcomSatelliteRadio.Ic910();
        radio.Ux910Installed = false;
        radio.Open();
        radio.VfoAHz = 1_260_000_000;
        radio.SubHz = 435_500_000;

        AssertNak(radio.WriteCommand(IcomCivCodec.EncodeSetFrequencyHz(1_261_000_000)));
    }

    [Fact]
    public void Ic9700_driver_enters_satellite_mode_with_16_5a()
    {
        var radio = VirtualIcomSatelliteRadio.Ic9700();
        using var driver = new IcomIc9700Driver(radio);
        driver.Open();
        driver.SetSatelliteMode(true);

        Assert.Contains("165a01", radio.SentCommandBodies);
        Assert.DoesNotContain("1a0701", radio.SentCommandBodies);
        Assert.True(radio.SatelliteMode);
        Assert.True(driver.TryReadSatelliteMode(out var active));
        Assert.True(active);
    }

    [Fact]
    public void Ic910_driver_enters_satellite_mode_with_1a_07()
    {
        var radio = VirtualIcomSatelliteRadio.Ic910();
        using var driver = new IcomIc910Driver(radio);
        driver.Open();
        driver.SetSatelliteMode(true);

        Assert.Contains("1a0701", radio.SentCommandBodies);
        Assert.DoesNotContain("165a01", radio.SentCommandBodies);
        Assert.True(radio.SatelliteMode);
        Assert.True(driver.TryReadSatelliteMode(out var active));
        Assert.True(active);
    }

    [Fact]
    public void Ic9700_driver_sets_ctcss_on_sub_in_satellite_mode()
    {
        var radio = VirtualIcomSatelliteRadio.Ic9700();
        using var driver = new IcomIc9700Driver(radio);
        driver.Open();
        driver.SetSatelliteMode(true);
        driver.SelectVfo(RigVfo.Sub, force: true);
        driver.SetToneHz(67.0, squelchTone: false);
        driver.SetToneOn(true);

        Assert.True(radio.SatSubToneOn);
        Assert.Equal(67.0, radio.SatSubToneHz);
        Assert.False(radio.SatMainToneOn);
    }

    private static void AssertAck(byte[] response) =>
        Assert.Contains((byte)0xFB, response);

    private static void AssertNak(byte[] response) =>
        Assert.Contains((byte)0xFA, response);

    private static bool? DecodeToggle(byte[] response, byte command, byte subCommand) =>
        IcomCivCodec.DecodeCommandToggleFromResponse(response, command, subCommand);

    private static long DecodeHz(byte[] response) =>
        IcomCivCodec.DecodeFrequencyFromResponse(response) ?? 0;
}
