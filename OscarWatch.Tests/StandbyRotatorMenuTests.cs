using System.Xml.Linq;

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

    [Fact]
    public void Mac_rotator_menu_has_a_submenu_and_windows_menu_is_standby_only()
    {
        var view = XDocument.Load(Path.Combine(FindRepoRoot(), "OscarWatch", "MainWindow.axaml"));
        var ns = view.Root!.Name.Namespace;

        var macRotator = Assert.Single(
            view.Descendants(ns + "NativeMenuItem"),
            item => (string?)item.Attribute("Header") == "{loc:NativeMenuHeader Key=Menu.Rotator}");
        Assert.Null((string?)macRotator.Attribute("Command"));
        var submenu = Assert.Single(macRotator.Elements(ns + "NativeMenu"));
        var manual = Assert.Single(submenu.Elements(ns + "NativeMenuItem"));
        Assert.Equal("{loc:NativeMenuHeader Key=Menu.Rotator.Manual}", (string?)manual.Attribute("Header"));
        Assert.Equal("{Binding OpenRotatorManualCommand}", (string?)manual.Attribute("Command"));

        var windowsRotator = Assert.Single(
            view.Descendants(ns + "MenuItem"),
            item => (string?)item.Attribute("Header") == "{loc:Localize Key=Menu.Rotator}");
        Assert.Equal("{Binding ShowRotatorMenuItem}", (string?)windowsRotator.Attribute("IsVisible"));
        Assert.Equal("{Binding OpenRotatorManualCommand}", (string?)windowsRotator.Attribute("Command"));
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
}
