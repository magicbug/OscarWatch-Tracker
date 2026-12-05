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