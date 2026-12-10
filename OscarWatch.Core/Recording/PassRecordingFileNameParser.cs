using System.Globalization;
using System.Text.RegularExpressions;
using OscarWatch.Core.Display;

namespace OscarWatch.Core.Recording;

public static partial class PassRecordingFileNameParser
{
    /// <summary>
    /// Parses <c>{satellite}-{yy-MM-dd-HH-mm}</c> (optional <c>-N</c> collision suffix) from a recording file name.
    /// The stamp is the UTC minute recording was requested, not the first sample.
    /// </summary>
    public static bool TryParse(
        string fileNameOrPath,
        out string satelliteName,
        out DateTime utcMinute)
    {
        satelliteName = "";
        utcMinute = default;

        var stem = Path.GetFileNameWithoutExtension(fileNameOrPath);
        if (string.IsNullOrWhiteSpace(stem))
            return false;

        var match = StampPattern().Match(stem);
        if (!match.Success)
            return false;

        var stamp = match.Groups["stamp"].Value;
        if (!DateTime.TryParseExact(
                stamp,
                "yy-MM-dd-HH-mm",
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out utcMinute))
            return false;

        var namePart = match.Groups["name"].Value;
        satelliteName = FormatSatelliteDisplayName(namePart);
        return satelliteName.Length > 0;
    }

    /// <summary>
    /// Turns a sanitised file-name stem (e.g. <c>rs-44</c>, <c>io-117</c>) into an operator-facing label
    /// like the main sidebar (<c>RS-44</c>, <c>IO-117</c>).
    /// </summary>
    public static string FormatSatelliteDisplayName(string? nameOrStem)
    {
        if (string.IsNullOrWhiteSpace(nameOrStem))
            return "";

        var trimmed = nameOrStem.Trim();
        // Prefer hyphenated callsign style over spaces from older parsers.
        trimmed = trimmed.Replace(' ', '-');
        while (trimmed.Contains("--", StringComparison.Ordinal))
            trimmed = trimmed.Replace("--", "-", StringComparison.Ordinal);

        return trimmed.Trim('-').ToUpperInvariant();
    }

    /// <summary>
    /// Matches a display satellite name against the sanitised stem used in file names.
    /// </summary>
    public static bool SatelliteNamesMatch(string? loggedSatName, string? fileSatelliteName)
    {
        if (string.IsNullOrWhiteSpace(loggedSatName) || string.IsNullOrWhiteSpace(fileSatelliteName))
            return false;

        var a = RecordingFileNameFormat.SanitizeSatelliteName(loggedSatName);
        var b = RecordingFileNameFormat.SanitizeSatelliteName(fileSatelliteName);
        return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    }

    [GeneratedRegex(
        @"^(?<name>.+)-(?<stamp>\d{2}-\d{2}-\d{2}-\d{2}-\d{2})(?:-\d+)?$",
        RegexOptions.CultureInvariant)]
    private static partial Regex StampPattern();
}
