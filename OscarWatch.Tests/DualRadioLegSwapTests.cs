using System.Xml.Linq;
using OscarWatch.Core.Models;
using OscarWatch.Core.Radio;

namespace OscarWatch.Tests;

public sealed class DualRadioLegSwapTests
{
    [Fact]
    public void CanSwap_requires_two_ordinary_dual_radios()
    {
        Assert.False(DualRadioLegSwap.CanSwap(new RigSettings { Enabled = true, DualRadioEnabled = false }));
        Assert.False(DualRadioLegSwap.CanSwap(Dual(RigType.SdrRigCtlTcp, RigType.YaesuFt818)));
        Assert.False(DualRadioLegSwap.CanSwap(Dual(RigType.YaesuFt991a, RigType.Dummy)));
        Assert.True(DualRadioLegSwap.CanSwap(Dual(RigType.YaesuFt991a, RigType.YaesuFt818)));
    }

    [Fact]
    public void ForController_swaps_cloned_legs_and_leaves_the_saved_settings_alone()
    {
        var saved = Dual(RigType.YaesuFt991a, RigType.YaesuFt818);
        saved.Downlink.Port = "COM20";
        saved.Uplink.Port = "COM21";

        var live = DualRadioLegSwap.ForController(saved, swapped: true);

        Assert.Equal(RigType.YaesuFt818, live.Downlink.Type);
        Assert.Equal("COM21", live.Downlink.Port);
        Assert.Equal(RigType.YaesuFt991a, live.Uplink.Type);
        Assert.Equal("COM20", live.Uplink.Port);
        Assert.Equal(RigType.YaesuFt991a, saved.Downlink.Type);
        Assert.Equal("COM20", saved.Downlink.Port);
        Assert.NotSame(saved, live);
        Assert.NotSame(saved.Downlink, live.Downlink);
    }

    [Fact]
    public void ForController_returns_the_saved_settings_when_swap_is_off_or_not_allowed()
    {
        var saved = Dual(RigType.YaesuFt991a, RigType.Dummy);
        Assert.Same(saved, DualRadioLegSwap.ForController(saved, swapped: false));
        Assert.Same(saved, DualRadioLegSwap.ForController(saved, swapped: true));
    }

    [Fact]
    public void Swap_control_sits_in_the_gutter_between_the_frequency_columns()
    {
        var view = XDocument.Load(Path.Combine(FindRepoRoot(), "OscarWatch", "Controls", "FrequencyOverlayControl.axaml"));
        var ns = view.Root!.Name.Namespace;

        var swapButtons = view.Descendants(ns + "Button")
            .Where(button => (string?)button.Attribute("Command") == "{Binding ToggleDualRadioSwapCommand}")
            .ToList();
        var swap = Assert.Single(swapButtons);
        Assert.Equal("1", (string?)swap.Attribute("Grid.Row"));
        Assert.Equal("2", (string?)swap.Attribute("Grid.Column"));
        Assert.Equal("-22,0,0,0", (string?)swap.Attribute("Margin"));
        Assert.Equal("{Binding ShowDualRadioSwap}", (string?)swap.Attribute("IsVisible"));
        Assert.Equal("{Binding DualRadioSwapToolTip}", (string?)swap.Attribute("ToolTip.Tip"));

        var grid = Assert.Single(
            view.Descendants(ns + "Grid"),
            element => (string?)element.Attribute("ColumnSpacing") == "{Binding FrequencyColumnSpacing}");
        Assert.Equal("52,*,*", (string?)grid.Attribute("ColumnDefinitions"));
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "OscarWatch.slnx")))
                return dir.FullName;

            dir = dir.Parent;
        }

        throw new InvalidOperationException("Could not locate the repository root from the test output directory.");
    }

    private static RigSettings Dual(RigType downlink, RigType uplink) => new()
    {
        Enabled = true,
        DualRadioEnabled = true,
        Downlink = new RigEndpointSettings { Type = downlink, Port = "COM3" },
        Uplink = new RigEndpointSettings { Type = uplink, Port = "COM4" }
    };
}
