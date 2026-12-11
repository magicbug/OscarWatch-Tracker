namespace OscarWatch.Tests;

public sealed class StandbyRotatorMenuTests
{
    [Fact]
    public void Sync_inserts_rotator_before_tools_only_while_standby_shows_it()
    {
        var items = new List<string> { "File", "Passes", "Rotator", "Tools" };

        var index = StandbyRotatorMenu.RemoveUntilNeeded(items, "Rotator");

        Assert.Equal(2, index);
        Assert.Equal(["File", "Passes", "Tools"], items);

        StandbyRotatorMenu.Sync(items, "Rotator", index, show: false);
        Assert.Equal(["File", "Passes", "Tools"], items);

        StandbyRotatorMenu.Sync(items, "Rotator", index, show: true);
        Assert.Equal(["File", "Passes", "Rotator", "Tools"], items);

        StandbyRotatorMenu.Sync(items, "Rotator", index, show: true);
        Assert.Equal(["File", "Passes", "Rotator", "Tools"], items);

        StandbyRotatorMenu.Sync(items, "Rotator", index, show: false);
        Assert.Equal(["File", "Passes", "Tools"], items);
    }
}
