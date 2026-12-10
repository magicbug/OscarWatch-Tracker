using OscarWatch.Core.Radio;

namespace OscarWatch.Tests.Radio;

public sealed class PassbandTrimMathTests
{
    [Fact]
    public void Normal_doppler_moves_both_legs_the_same_way()
    {
        var (down, up) = PassbandTrimMath.ApplyDownlinkNudge(0, 0, 2.5, reverse: false);
        Assert.Equal(2.5, down);
        Assert.Equal(2.5, up);
    }

    [Fact]
    public void Reverse_doppler_moves_the_uplink_the_other_way()
    {
        var (down, up) = PassbandTrimMath.ApplyDownlinkNudge(0, 0, 2.5, reverse: true);
        Assert.Equal(2.5, down);
        Assert.Equal(-2.5, up);
    }

    [Fact]
    public void Nudge_clamps_to_the_passband_trim_limit()
    {
        var (down, up) = PassbandTrimMath.ApplyDownlinkNudge(99, -99, 5, reverse: true);
        Assert.Equal(PassbandTrimMath.LimitKHz, down);
        Assert.Equal(-PassbandTrimMath.LimitKHz, up);
    }
}
