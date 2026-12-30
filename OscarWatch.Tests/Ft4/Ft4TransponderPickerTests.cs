using OscarWatch.Core.Ft4;
using OscarWatch.Core.Models;

namespace OscarWatch.Tests.Ft4;

public sealed class Ft4TransponderPickerTests
{
    [Fact]
    public void Fm_repeater_selects_data_usb_ft4()
    {
        var fm = Mode("FM Repeater", "FM");
        var usb = Mode("FT4", "DATA-USB");

        var picked = Ft4TransponderPicker.PickFt4([fm, usb], fm);

        Assert.Same(usb, picked);
    }

    [Fact]
    public void Usb_ft4_row_is_kept()
    {
        var usb = Mode("FT4", "DATA-USB");
        var fm = Mode("FM Repeater", "FM");

        var picked = Ft4TransponderPicker.PickFt4([fm, usb], usb);

        Assert.Same(usb, picked);
    }

    [Fact]
    public void Fm_ft4_row_is_not_kept()
    {
        var usb = Mode("FT4", "DATA-USB");
        var fmFt4 = Mode("FT4 FM", "DATA-FM");

        var picked = Ft4TransponderPicker.PickFt4([usb, fmFt4], fmFt4);

        Assert.Same(usb, picked);
    }

    [Fact]
    public void Fm_ft4_row_alone_is_not_picked()
    {
        var fmFt4 = Mode("FT4 FM", "DATA-FM");

        var picked = Ft4TransponderPicker.PickFt4([fmFt4], fmFt4);

        Assert.Null(picked);
    }

    private static SatelliteTransponderMode Mode(string type, string radio) => new()
    {
        Type = type,
        UplinkMode = radio,
        DownlinkMode = radio
    };
}
