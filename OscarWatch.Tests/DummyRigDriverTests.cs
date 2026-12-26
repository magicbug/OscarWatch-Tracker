using OscarWatch.Core.Models;
using OscarWatch.Rig;

namespace OscarWatch.Tests;

public class DummyRigDriverTests
{
    [Fact]
    public void SetFrequency_updates_in_memory()
    {
        using var rig = new DummyRigDriver();
        rig.Open();
        rig.SelectVfo(RigVfo.VfoA);
        rig.SetFrequencyHz(145_950_000);
        Assert.Equal(145_950_000, rig.ReadFrequencyHz(RigVfo.VfoA));
    }

    [Fact]
    public void SetPtt_keys_and_unkeys_the_dummy_radio()
    {
        using var rig = new DummyRigDriver();
        Assert.True(rig.SupportsCatPtt);
        rig.SetPtt(true);
        Assert.True(rig.IsTransmitting);
        rig.SetPtt(false);
        Assert.False(rig.IsTransmitting);
    }
}
