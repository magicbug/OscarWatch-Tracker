using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace OscarWatch.Tests;

/// <summary>
/// Every <c>loc:Localize Key=...</c> in Avalonia AXAML must exist in British English <c>Strings.resx</c>.
/// </summary>
public sealed class AxamlLocalizationKeyTests
{
    private static readonly Regex LocalizeKey =
        new(@"loc:Localize\s+Key=([^\s}""'\]]+)", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    [Fact]
    public void Rotator_end_stop_editor_exposes_visible_label_and_hint_to_assistive_technology()
    {
        var view = XDocument.Load(Path.Combine(FindRepoRoot(), "OscarWatch", "Views", "SettingsWindow.axaml"));
        var ns = view.Root!.Name.Namespace;
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var rotator = Assert.Single(view.Descendants(ns + "StackPanel"),
            p => (string?)p.Attribute(x + "Name") == "SectionRotator");
        var editor = Assert.Single(rotator.Descendants(ns + "NumericUpDown"),
            n => ((string?)n.Attribute("Value"))?.Contains("RotatorAzimuthEndStopDeg", StringComparison.Ordinal) == true);

        Assert.Equal("0", (string?)editor.Attribute("Minimum"));
        Assert.Equal("359", (string?)editor.Attribute("Maximum"));
        Assert.Equal("Integer", (string?)editor.Attribute("ParsingNumberStyle"));
        Assert.Contains(editor.Ancestors(), a => (string?)a.Attribute("IsVisible") == "{Binding ShowRotatorAzimuthEndStop}");
        var visibleText = rotator.Descendants(ns + "TextBlock").Select(b => (string?)b.Attribute("Text")).OfType<string>();
        foreach (var attribute in new[] { "AutomationProperties.Name", "AutomationProperties.HelpText" })
        {
            var text = (string?)editor.Attribute(attribute);
            Assert.NotNull(text);
            Assert.Matches(LocalizeKey, text);
            Assert.Contains(text, visibleText);
        }
    }

    [Fact]
    public void Rotator_guard_reason_is_announced_in_main_and_manual_views()
    {
        var app = Path.Combine(FindRepoRoot(), "OscarWatch");
        foreach (var path in new[] { "MainWindow.axaml", Path.Combine("Views", "RotatorManualWindow.axaml") })
        {
            var view = XDocument.Load(Path.Combine(app, path));
            foreach (var (binding, key) in new[]
                     {
                         ("IsRotatorEndStopHeld", "Rotator.EndStopHeld"),
                         ("IsRotatorEndStopReversing", "Rotator.EndStopReversing")
                     })
            {
                var warning = Assert.Single(view.Descendants(view.Root!.Name.Namespace + "TextBlock"),
                    t => (string?)t.Attribute("IsVisible") == $"{{Binding {binding}}}");
                Assert.Equal($"{{loc:Localize Key={key}}}", (string?)warning.Attribute("Text"));
                Assert.Equal("Polite", (string?)warning.Attribute("AutomationProperties.LiveSetting"));
            }
        }
    }

    [Fact]
    public void Every_axaml_localize_key_exists_in_strings_resx()
    {
        var repoRoot = FindRepoRoot();
        var resourcesDir = Path.Combine(repoRoot, "OscarWatch", "Resources");
        var englishPath = Path.Combine(resourcesDir, "Strings.resx");
        Assert.True(File.Exists(englishPath), $"Missing {englishPath}");

        var englishKeys = LoadResxKeys(englishPath);
        var axamlDir = Path.Combine(repoRoot, "OscarWatch");
        var missing = new SortedDictionary<string, List<string>>(StringComparer.Ordinal);

        foreach (var axaml in Directory.EnumerateFiles(axamlDir, "*.axaml", SearchOption.AllDirectories))
        {
            var text = File.ReadAllText(axaml);
            foreach (Match match in LocalizeKey.Matches(text))
            {
                var key = match.Groups[1].Value;
                if (englishKeys.Contains(key))
                    continue;

                var relative = Path.GetRelativePath(repoRoot, axaml).Replace('\\', '/');
                if (!missing.TryGetValue(key, out var files))
                {
                    files = [];
                    missing[key] = files;
                }

                if (!files.Contains(relative, StringComparer.Ordinal))
                    files.Add(relative);
            }
        }

        Assert.True(
            missing.Count == 0,
            "AXAML localize keys missing from Strings.resx:" + Environment.NewLine
            + string.Join(
                Environment.NewLine,
                missing.Select(pair => $"  {pair.Key} ({string.Join(", ", pair.Value)})")));
    }

    private static HashSet<string> LoadResxKeys(string path)
    {
        var doc = XDocument.Load(path);
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var data in doc.Root!.Elements("data"))
        {
            var name = (string?)data.Attribute("name");
            if (!string.IsNullOrEmpty(name))
                keys.Add(name);
        }

        return keys;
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