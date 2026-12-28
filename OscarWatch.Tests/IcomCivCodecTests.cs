using OscarWatch.Core.Models;
using OscarWatch.Core.Radio;

namespace OscarWatch.Tests;

public class IcomCivCodecTests
{
    public static IEnumerable<object[]> FrequencyEncodeRows()
    {
        foreach (var row in GoldenFixtureLoader.Load().FrequencyEncode)
            yield return new object[] { row.Hz, row.PayloadHex };
    }

    [Theory]
    [MemberData(nameof(FrequencyEncodeRows))]
    public void EncodeSetFrequencyHz_matches_golden(long hz, string expectedHex)
    {
        var body = IcomCivCodec.EncodeSetFrequencyHz(hz);
        Assert.Equal(expectedHex, Convert.ToHexString(body).ToLowerInvariant());
    }

    [Fact]
    public void ParseCivAddressHex_parses_hex_values()
    {
        Assert.Equal(0x60, IcomCivCodec.ParseCivAddressHex("60"));
        Assert.Equal(0x60, IcomCivCodec.ParseCivAddressHex(null));
        Assert.Equal(0x7C, IcomCivCodec.ParseCivAddressHex("7C"));
        Assert.Equal(0xA2, IcomCivCodec.ParseCivAddressHex("A2"));
    }

    [Theory]
    [InlineData(145_950_000)]
    [InlineData(435_659_900)]
    [InlineData(432_146_000)]
    [InlineData(29_450_000)]
    public void DecodeFrequencyFromResponse_parses_bcd_digits_as_decimal_hz(long hz)
    {
        var body = IcomCivCodec.EncodeSetFrequencyHz(hz);
        var response = new byte[] { 0xFE, 0xFE, 0x60, 0x00, 0x00, body[1], body[2], body[3], body[4], body[5], 0xFB, 0xFD };
        var decoded = IcomCivCodec.DecodeFrequencyFromResponse(response);
        Assert.Equal(hz, decoded);
    }

    [Fact]
    public void DecodeFrequencyFromResponse_does_not_treat_digit_string_as_hex()
    {
        var decoded = IcomCivCodec.DecodeFrequencyFromResponse(
            BuildReadResponseFromHz(435_659_900));
        Assert.Equal(435_659_900, decoded);
        Assert.NotEqual(18_075_719_936, decoded);
    }

    [Theory]
    [InlineData(67.0, false, "1b000670")]
    [InlineData(67.0, true, "1b010670")]
    [InlineData(74.4, true, "1b010744")]
    [InlineData(141.3, false, "1b001413")]
    public void EncodeToneHz_matches_icom_civ_layout(double hz, bool squelchTone, string expectedHex)
    {
        var body = IcomCivCodec.EncodeToneHz(hz, squelchTone);
        Assert.Equal(expectedHex, Convert.ToHexString(body).ToLowerInvariant());
    }

    [Fact]
    public void BuildCommandFrame_wraps_body()
    {
        var frame = IcomCivCodec.BuildCommandFrame(0x60, [0x03]);
        Assert.Equal(0xFE, frame[0]);
        Assert.Equal(0x60, frame[2]);
        Assert.Equal(0x03, frame[4]);
        Assert.Equal(0xFD, frame[^1]);
    }

    [Theory]
    [InlineData("FM", "0605")]
    [InlineData("FMN", "0605")]
    [InlineData("fm", "0605")]
    [InlineData("USB", "0601")]
    [InlineData("LSB", "0600")]
    [InlineData("DATA-USB", "0601")]
    [InlineData("DATA-LSB", "0600")]
    [InlineData("DATA-FM", "0605")]
    [InlineData("FM-DATA", "0605")]
    [InlineData("CW", "0603")]
    public void EncodeSetModeCommand_maps_modes(string mode, string expectedHex)
    {
        var body = IcomCivCodec.EncodeSetModeCommand(mode);
        Assert.NotNull(body);
        Assert.Equal(expectedHex, Convert.ToHexString(body).ToLowerInvariant());
    }

    [Theory]
    [InlineData("FM")]
    [InlineData("FMN")]
    public void EncodeSetModeCommand_fm_never_uses_rtty_byte(string mode)
    {
        var body = IcomCivCodec.EncodeSetModeCommand(mode);
        Assert.NotNull(body);
        Assert.DoesNotContain((byte)0x04, body);
        Assert.Equal(0x05, body[1]);
    }

    [Theory]
    [InlineData("FMN", "060502")]
    [InlineData("FM", "060501")]
    [InlineData("DATA-FM", "060501")]
    [InlineData("USB", "0601")]
    [InlineData("CW", "0603")]
    public void EncodeIc910SetModeCommand_maps_fm_filter_width(string mode, string expectedHex)
    {
        var body = IcomCivCodec.EncodeIc910SetModeCommand(mode);
        Assert.NotNull(body);
        Assert.Equal(expectedHex, Convert.ToHexString(body).ToLowerInvariant());
    }

    [Theory]
    [InlineData("DATA-USB", new[] { "0601", "1a060101" })]
    [InlineData("DATA-LSB", new[] { "0600", "1a060101" })]
    [InlineData("USB", new[] { "0601", "1a060000" })]
    [InlineData("LSB", new[] { "0600", "1a060000" })]
    [InlineData("FM", new[] { "0605" })]
    [InlineData("CW", new[] { "0603" })]
    [InlineData("DATA-FM", new[] { "0605", "1a060101" })]
    [InlineData("FM-DATA", new[] { "0605", "1a060101" })]
    public void EncodeSetModeWithDataCommands_includes_data_mode_for_digital_sideband(string mode, string[] expectedHex)
    {
        var commands = IcomCivCodec.EncodeSetModeWithDataCommands(mode);
        Assert.Equal(expectedHex.Length, commands.Length);
        for (var i = 0; i < expectedHex.Length; i++)
            Assert.Equal(expectedHex[i], Convert.ToHexString(commands[i]).ToLowerInvariant());
    }

    [Fact]
    public void EncodeSetDigitalVoiceModeCommand_is_06_17()
    {
        var body = IcomCivCodec.EncodeSetDigitalVoiceModeCommand();
        Assert.Equal("0617", Convert.ToHexString(body).ToLowerInvariant());
    }

    [Fact]
    public void EncodeSetModeCommand_does_not_emit_dv() =>
        Assert.Null(IcomCivCodec.EncodeSetModeCommand("DV"));

    [Fact]
    public void EncodeSetModeWithDataCommands_does_not_emit_dv() =>
        Assert.Empty(IcomCivCodec.EncodeSetModeWithDataCommands("DV"));

    [Theory]
    [InlineData(145_950_000, true)]
    [InlineData(29_450_000, true)]
    [InlineData(435_659_900, true)]
    [InlineData(1_269_500_000, true)]
    [InlineData(2_400_000_000, true)]
    [InlineData(5_760_000_000, true)]
    [InlineData(10_368_000_000, true)]
    [InlineData(100_000_000, false)]
    [InlineData(300_000_000, false)]
    [InlineData(2_000_000_000, false)]
    public void IsValidSatelliteFrequencyHz_accepts_amateur_satellite_bands(long hz, bool expected) =>
        Assert.Equal(expected, IcomCivCodec.IsValidSatelliteFrequencyHz(hz));

    [Fact]
    public void EncodeSetFrequencyHz_10ghz_uses_six_bcd_bytes()
    {
        var body = IcomCivCodec.EncodeSetFrequencyHz(10_368_000_000);
        Assert.Equal(7, body.Length);
        Assert.Equal(0x05, body[0]);
        Assert.Equal("05000000680301", Convert.ToHexString(body).ToLowerInvariant());
    }

    [Theory]
    [InlineData(0, 0x00, 0x00)]
    [InlineData(128, 0x01, 0x28)]
    [InlineData(255, 0x02, 0x55)]
    public void EncodeLevel255_matches_packed_bcd(int level, byte high, byte low)
    {
        var (h, l) = IcomCivCodec.EncodeLevel255(level);
        Assert.Equal(high, h);
        Assert.Equal(low, l);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(64)]
    [InlineData(128)]
    [InlineData(255)]
    public void DecodeLevel255FromResponse_round_trips(int level)
    {
        var (high, low) = IcomCivCodec.EncodeLevel255(level);
        var response = new byte[] { 0xFE, 0xFE, 0xE0, 0xA2, 0x14, 0x0A, high, low, 0xFD };
        Assert.Equal(level, IcomCivCodec.DecodeLevel255FromResponse(response));
    }

    [Theory]
    [InlineData(RigType.IcomIc7300, 0x00, 0x94, 0x00, 0x95, 0x00, 0x96)]
    [InlineData(RigType.IcomIc705, 0x01, 0x65, 0x01, 0x66, 0x01, 0x70)]
    [InlineData(RigType.IcomIc9700, 0x01, 0x79, 0x01, 0x80, 0x01, 0x84)]
    [InlineData(RigType.IcomIc905, 0x01, 0x76, 0x01, 0x77, 0x01, 0x81)]
    [InlineData(RigType.IcomIc7100, 0x01, 0x20, 0x01, 0x21, 0x01, 0x23)]
    public void TryGetClockCommands_returns_menu_ids_for_supported_models(
        RigType type,
        byte dateHigh,
        byte dateLow,
        byte timeHigh,
        byte timeLow,
        byte offsetHigh,
        byte offsetLow)
    {
        Assert.True(IcomCivCodec.TryGetClockCommands(type, out var commands));
        Assert.Equal(dateHigh, commands.DateHigh);
        Assert.Equal(dateLow, commands.DateLow);
        Assert.Equal(timeHigh, commands.TimeHigh);
        Assert.Equal(timeLow, commands.TimeLow);
        Assert.Equal(offsetHigh, commands.OffsetHigh);
        Assert.Equal(offsetLow, commands.OffsetLow);
    }

    [Theory]
    [InlineData(RigType.IcomIc910)]
    [InlineData(RigType.IcomIc9100)]
    [InlineData(RigType.IcomIc821h)]
    [InlineData(RigType.IcomIc820)]
    [InlineData(RigType.IcomIc706)]
    [InlineData(RigType.IcomIc706Mkii)]
    [InlineData(RigType.IcomIc706MkiiG)]
    [InlineData(RigType.YaesuFt847)]
    [InlineData(RigType.None)]
    public void TryGetClockCommands_returns_false_for_unsupported_models(RigType type) =>
        Assert.False(IcomCivCodec.TryGetClockCommands(type, out _));

    [Fact]
    public void EncodeSetDateCommand_uses_packed_bcd_for_local_civil_date()
    {
        var body = IcomCivCodec.EncodeSetDateCommand(
            0x01, 0x79, new DateTime(2026, 12, 1, 14, 30, 0, DateTimeKind.Unspecified));
        Assert.Equal("1a05017920261201", Convert.ToHexString(body).ToLowerInvariant());
    }

    [Fact]
    public void EncodeSetTimeCommand_uses_packed_bcd_hours_and_minutes()
    {
        var body = IcomCivCodec.EncodeSetTimeCommand(
            0x01, 0x80, new DateTime(2026, 12, 1, 14, 30, 45, DateTimeKind.Unspecified));
        Assert.Equal("1a0501801430", Convert.ToHexString(body).ToLowerInvariant());
    }

    [Fact]
    public void EncodeReadClockFieldCommand_is_1a05_plus_field_id()
    {
        var body = IcomCivCodec.EncodeReadClockFieldCommand(0x01, 0x84);
        Assert.Equal("1a050184", Convert.ToHexString(body).ToLowerInvariant());
    }

    [Theory]
    [InlineData(0x00, 0x02, 0x30, 2, 30)]
    [InlineData(0x01, 0x05, 0x00, -5, 0)]
    [InlineData(0x00, 0x00, 0x00, 0, 0)]
    public void DecodeUtcOffsetFromResponse_parses_hh_mm_and_sign(
        byte sign,
        byte hoursBcd,
        byte minutesBcd,
        int expectedHours,
        int expectedMinutes)
    {
        var response = new byte[]
        {
            0xFE, 0xFE, 0xE0, 0xA2,
            0x1A, 0x05, 0x01, 0x84,
            hoursBcd, minutesBcd, sign,
            0xFD
        };
        var offset = IcomCivCodec.DecodeUtcOffsetFromResponse(response, 0x01, 0x84);
        Assert.NotNull(offset);
        Assert.Equal(new TimeSpan(expectedHours, expectedMinutes, 0), offset);
    }

    [Fact]
    public void DecodeUtcOffsetFromResponse_returns_null_when_field_missing()
    {
        var response = new byte[] { 0xFE, 0xFE, 0x60, 0x00, 0xFB, 0xFD };
        Assert.Null(IcomCivCodec.DecodeUtcOffsetFromResponse(response, 0x01, 0x84));
    }

    private static byte[] BuildReadResponseFromHz(long hz)
    {
        var body = IcomCivCodec.EncodeSetFrequencyHz(hz);
        var frame = new byte[4 + body.Length + 2];
        frame[0] = 0xFE;
        frame[1] = 0xFE;
        frame[2] = 0x60;
        frame[3] = 0x00;
        frame[4] = 0x00;
        body.AsSpan(1).CopyTo(frame.AsSpan(5));
        frame[^2] = 0xFB;
        frame[^1] = 0xFD;
        return frame;
    }
}
