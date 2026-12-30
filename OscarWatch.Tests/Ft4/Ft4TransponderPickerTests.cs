using OscarWatch.Core.Ft4;
using OscarWatch.Core.Models;

namespace OscarWatch.Tests.Ft4;

public sealed class Ft4TransponderPickerTests
{
    private static readonly DateTime Wednesday = new(2026, 12, 30, 12, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Thursday = new(2026, 12, 31, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Wednesday_fm_selects_ft4_fm_row()
    {
        var fm = Mode("FM Repeater", "FM");
        var usb = Mode("FT4", "DATA-USB");
        var fmFt4 = Mode("FT4 FM", "DATA-FM");

        var picked = Ft4TransponderPicker.PickFt4(
            [fm, usb, fmFt4],
            fm,
            "SO-131",
            "101101",
            Wednesday);

        Assert.Same(fmFt4, picked);
    }

    [Fact]
    public void Wednesday_fm_stays_on_repeater_when_ft4_fm_row_is_missing()
    {
        var fm = Mode("FM Repeater", "FM");
        var usb = Mode("FT4", "DATA-USB");

        var picked = Ft4TransponderPicker.PickFt4(
            [fm, usb],
            fm,
            "SO-131",
            "101101",
            Wednesday);

        Assert.Same(fm, picked);
    }

    [Fact]
    public void Thursday_fm_selects_data_usb_ft4()
    {
        var fm = Mode("FM Repeater", "FM");
        var usb = Mode("FT4", "DATA-USB");
        var fmFt4 = Mode("FT4 FM", "DATA-FM");

        var picked = Ft4TransponderPicker.PickFt4(
            [fm, usb, fmFt4],
            fm,
            "SO-131",
            "101101",
            Thursday);

        Assert.Same(usb, picked);
    }

    [Fact]
    public void Usb_ft4_row_is_kept()
    {
        var usb = Mode("FT4", "DATA-USB");
        var fmFt4 = Mode("FT4 FM", "DATA-FM");

        var picked = Ft4TransponderPicker.PickFt4(
            [usb, fmFt4],
            usb,
            "SO-131",
            "101101",
            Wednesday);

        Assert.Same(usb, picked);
    }

    private static SatelliteTransponderMode Mode(string type, string radio) => new()
    {
        Type = type,
        UplinkMode = radio,
        DownlinkMode = radio
    };
}
