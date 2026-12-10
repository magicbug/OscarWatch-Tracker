using System.Text.Json;
using System.Text.Json.Serialization;

namespace OscarWatch.Core.Recording;

public static class PassRecordingSidecarStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static string GetPathForAudio(string audioPath)
    {
        if (string.IsNullOrWhiteSpace(audioPath))
            return "";

        var directory = Path.GetDirectoryName(audioPath) ?? "";
        var stem = Path.GetFileNameWithoutExtension(audioPath);
        return Path.Combine(directory, stem + PassRecordingSidecar.FileSuffix);
    }

    public static void Write(string audioPath, PassRecordingSidecar sidecar)
    {
        var path = GetPathForAudio(audioPath);
        if (string.IsNullOrEmpty(path))
            return;

        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        var json = JsonSerializer.Serialize(sidecar, JsonOptions);
        var temp = path + ".tmp";
        File.WriteAllText(temp, json);
        File.Move(temp, path, overwrite: true);
    }

    public static PassRecordingSidecar? TryRead(string audioPath)
    {
        var path = GetPathForAudio(audioPath);
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
            return null;

        try
        {
            var json = File.ReadAllText(path);
            return JsonSerializer.Deserialize<PassRecordingSidecar>(json, JsonOptions);
        }
        catch
        {
            return null;
        }
    }

    public static void Update(string audioPath, Action<PassRecordingSidecar> mutate)
    {
        var existing = TryRead(audioPath) ?? new PassRecordingSidecar();
        mutate(existing);
        Write(audioPath, existing);
    }

    /// <summary>
    /// After WAV→MP3 conversion the stem is unchanged, so the sidecar already sits beside the MP3.
    /// This helper is for rename cases where the stem changes.
    /// </summary>
    public static void MoveBeside(string fromAudioPath, string toAudioPath)
    {
        var from = GetPathForAudio(fromAudioPath);
        var to = GetPathForAudio(toAudioPath);
        if (string.IsNullOrEmpty(from) || string.IsNullOrEmpty(to) || from == to)
            return;

        if (!File.Exists(from))
            return;

        try
        {
            var directory = Path.GetDirectoryName(to);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);
            File.Move(from, to, overwrite: true);
        }
        catch
        {
            // Sidecar is best-effort; leave the original if the move fails.
        }
    }
}
