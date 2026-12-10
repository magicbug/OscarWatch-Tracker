using OscarWatch.Core.Display;

namespace OscarWatch.Core.Recording;

public sealed record PassRecordingLibraryEntry(
    string AudioPath,
    string FileName,
    string SatelliteDisplayName,
    DateTime? FileNameUtcMinute,
    DateTime LastWriteUtc,
    long ByteLength,
    bool IsMp3,
    bool HasSidecar);

public static class PassRecordingLibrary
{
    public static IReadOnlyList<PassRecordingLibraryEntry> List(string? configuredFolder)
    {
        var folder = RecordingFileNameFormat.ResolveOutputFolder(configuredFolder);
        if (!Directory.Exists(folder))
            return [];

        var entries = new List<PassRecordingLibraryEntry>();
        foreach (var path in Directory.EnumerateFiles(folder, "*.*", SearchOption.TopDirectoryOnly))
        {
            var ext = Path.GetExtension(path);
            var isWav = ext.Equals(".wav", StringComparison.OrdinalIgnoreCase);
            var isMp3 = ext.Equals(".mp3", StringComparison.OrdinalIgnoreCase);
            if (!isWav && !isMp3)
                continue;

            FileInfo info;
            try
            {
                info = new FileInfo(path);
                if (!info.Exists)
                    continue;
            }
            catch
            {
                continue;
            }

            PassRecordingFileNameParser.TryParse(path, out var satName, out var utcMinute);
            var sidecar = PassRecordingSidecarStore.TryRead(path);
            if (sidecar is not null && !string.IsNullOrWhiteSpace(sidecar.SatelliteName))
                satName = PassRecordingFileNameParser.FormatSatelliteDisplayName(sidecar.SatelliteName);
            else if (!string.IsNullOrWhiteSpace(satName))
                satName = PassRecordingFileNameParser.FormatSatelliteDisplayName(satName);

            entries.Add(new PassRecordingLibraryEntry(
                path,
                info.Name,
                string.IsNullOrWhiteSpace(satName) ? info.Name : satName,
                utcMinute == default ? null : utcMinute,
                info.LastWriteTimeUtc,
                info.Length,
                isMp3,
                sidecar is not null));
        }

        return entries
            .OrderByDescending(e => e.FileNameUtcMinute ?? e.LastWriteUtc)
            .ThenByDescending(e => e.LastWriteUtc)
            .ToList();
    }
}
