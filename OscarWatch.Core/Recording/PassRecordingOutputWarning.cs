namespace OscarWatch.Core.Recording;

/// <summary>
/// Detects when the chosen playback output looks like a radio data / capture device.
/// Playback into that path can key a VOX-equipped rig.
/// </summary>
public static class PassRecordingOutputWarning
{
    public static bool ShouldWarn(
        string? playbackDeviceName,
        string? recordingInputDeviceName,
        IEnumerable<string?> transmitDeviceNames)
    {
        var playback = Normalise(playbackDeviceName);
        if (playback.Length == 0)
            return false;

        var recording = Normalise(recordingInputDeviceName);
        if (recording.Length > 0 && NamesOverlap(playback, recording))
            return true;

        foreach (var transmit in transmitDeviceNames)
        {
            var tx = Normalise(transmit);
            if (tx.Length > 0 && NamesOverlap(playback, tx))
                return true;
        }

        return false;
    }

    private static bool NamesOverlap(string a, string b) =>
        a.Equals(b, StringComparison.OrdinalIgnoreCase)
        || a.Contains(b, StringComparison.OrdinalIgnoreCase)
        || b.Contains(a, StringComparison.OrdinalIgnoreCase);

    private static string Normalise(string? name) =>
        string.IsNullOrWhiteSpace(name) ? "" : name.Trim();
}
