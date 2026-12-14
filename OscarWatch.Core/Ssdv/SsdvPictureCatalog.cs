using System.Globalization;

namespace OscarWatch.Core.Ssdv;

/// <summary>A saved SSDV picture on disk, optionally paired with its raw <c>.ssdv</c> packet archive.</summary>
public sealed record SsdvStoredPicture(
    string ImagePath,
    string? PacketArchivePath,
    DateTime ReceivedUtc,
    string? Satellite,
    string Callsign,
    byte? ImageId,
    long Bytes);

/// <summary>Lists saved SSDV images in the SSDV output directory, newest first.</summary>
public static class SsdvPictureCatalog
{
    public static IReadOnlyList<SsdvStoredPicture> Scan(string directory)
    {
        if (!Directory.Exists(directory))
            return [];

        var list = new List<SsdvStoredPicture>();
        foreach (var path in Directory.EnumerateFiles(directory, "*.jpg")
                     .Concat(Directory.EnumerateFiles(directory, "*.jpeg"))
                     .Concat(Directory.EnumerateFiles(directory, "*.png")))
        {
            try
            {
                var info = new FileInfo(path);
                list.Add(Describe(path, info.LastWriteTimeUtc, info.Length));
            }
            catch (IOException)
            {
                // Deleted or locked while scanning.
            }
        }

        list.Sort((a, b) => b.ReceivedUtc.CompareTo(a.ReceivedUtc));
        return list;
    }

    public static SsdvStoredPicture Describe(string imagePath, DateTime fileTimeUtc, long bytes)
    {
        var dir = Path.GetDirectoryName(imagePath) ?? "";
        var stem = Path.GetFileNameWithoutExtension(imagePath);
        var archiveCandidate = Path.Combine(dir, stem + ".ssdv");
        var archivePath = File.Exists(archiveCandidate) ? archiveCandidate : null;

        var parts = stem.Split('_');
        if (parts.Length >= 4
            && parts[1].EndsWith('Z')
            && DateTime.TryParseExact(
                parts[0] + parts[1][..^1],
                "yyyyMMddHHmmss",
                CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal,
                out var utc))
        {
            var rest = parts[2..].ToList();
            if (rest.Count >= 3 && rest[^1].All(char.IsAsciiDigit))
                rest.RemoveAt(rest.Count - 1);

            if (rest.Count >= 2
                && rest[^1].StartsWith("img", StringComparison.OrdinalIgnoreCase)
                && byte.TryParse(rest[^1].AsSpan(3), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var imgId))
            {
                var callsign = rest[^2];
                var satellite = rest.Count > 2 ? string.Join('_', rest.Take(rest.Count - 2)) : null;
                return new SsdvStoredPicture(
                    imagePath,
                    archivePath,
                    DateTime.SpecifyKind(utc, DateTimeKind.Utc),
                    satellite,
                    callsign,
                    imgId,
                    bytes);
            }
        }

        return new SsdvStoredPicture(
            imagePath,
            archivePath,
            DateTime.SpecifyKind(fileTimeUtc, DateTimeKind.Utc),
            Satellite: null,
            Callsign: "",
            ImageId: null,
            Bytes: bytes);
    }
}
