using OscarWatch.Core.Models;
using OscarWatch.Rotator;

namespace OscarWatch.Tests;

public sealed class ProsistelCodecTests
{
    [Fact]
    public void Combo_goto_uses_tenths_and_unit_ids_A_and_B()
    {
        Assert.Equal("\u0002AG1800\r", ProsistelCodec.FormatGoto('A', 180.0, ProsistelProtocol.ComboAzEl));
        Assert.Equal("\u0002BG455\r", ProsistelCodec.FormatGoto('B', 45.5, ProsistelProtocol.ComboAzEl));
        Assert.Equal('B', ProsistelCodec.ElevationId(ProsistelProtocol.ComboAzEl));
        Assert.Equal(9777, ProsistelCodec.SoftStopAngle(ProsistelProtocol.ComboAzEl));
        Assert.Equal("\u0002AG9777\r", ProsistelCodec.FormatStop('A', ProsistelProtocol.ComboAzEl));
    }

    [Fact]
    public void Cbox_goto_uses_whole_degrees_and_unit_ids_A_and_E()
    {
        Assert.Equal("\u0002AG180\r", ProsistelCodec.FormatGoto('A', 180.4, ProsistelProtocol.CboxAzEl));
        Assert.Equal("\u0002EG45\r", ProsistelCodec.FormatGoto('E', 45.4, ProsistelProtocol.CboxAzEl));
        Assert.Equal('E', ProsistelCodec.ElevationId(ProsistelProtocol.CboxAzEl));
        Assert.Equal(977, ProsistelCodec.SoftStopAngle(ProsistelProtocol.CboxAzEl));
        Assert.Equal("\u0002AG977\r", ProsistelCodec.FormatStop('A', ProsistelProtocol.CboxAzEl));
    }

    [Fact]
    public void Formats_cpm_stop_and_position_query()
    {
        Assert.Equal("\u0002AS\r", ProsistelCodec.FormatStopCpm('A'));
        Assert.Equal("\u0002B?\r", ProsistelCodec.FormatQuery('B'));
    }

    [Theory]
    [InlineData("\u0002A,?,290,R", ProsistelProtocol.CboxAzEl, 290)]
    [InlineData("A,?,1000,R", ProsistelProtocol.ComboAzEl, 100.0)]
    [InlineData("\u0002B,?,0455,B\r", ProsistelProtocol.ComboAzEl, 45.5)]
    public void Parses_position_for_each_dialect(string reply, ProsistelProtocol protocol, double expected)
    {
        var unit = reply.Contains('B') && !reply.Contains("A,") ? 'B' : 'A';
        Assert.True(ProsistelCodec.TryParsePosition(reply, unit, protocol, out var degrees));
        Assert.Equal(expected, degrees, 3);
    }

    [Fact]
    public void Position_error_reply_is_rejected()
    {
        Assert.False(ProsistelCodec.TryParsePosition("\u0002B,?,E,00003", 'B', ProsistelProtocol.ComboAzEl, out _));
    }

    [Fact]
    public void Parses_goto_ack_and_reject()
    {
        Assert.True(ProsistelCodec.TryParseAck("\u0002A,G,R", 'A', 'G', out var accepted));
        Assert.True(accepted);
        Assert.True(ProsistelCodec.TryParseAck("A,G,E", 'A', 'G', out accepted));
        Assert.False(accepted);
        Assert.False(ProsistelCodec.TryParseAck("\u0002A,?,180,R", 'A', 'G', out _));
    }

    [Fact]
    public void Extracts_first_frame_and_leaves_cpm_remainder()
    {
        var buffer = "\u0002A,?,290,B\r\u0002A,G,R\r";
        Assert.True(ProsistelCodec.TryExtractFrame(buffer, out var first, out var rest));
        Assert.Equal("A,?,290,B", first);
        Assert.True(ProsistelCodec.TryExtractFrame(rest, out var second, out var tail));
        Assert.Equal("A,G,R", second);
        Assert.Equal("", tail);
        Assert.True(ProsistelCodec.Matches(first, 'A', '?'));
        Assert.True(ProsistelCodec.Matches(second, 'A', 'G'));
    }
}
