using System.Globalization;
using System.Text;

namespace OscarWatch.Core.Ssdv;

/// <summary>Persisted OscarWatch SSDV receive preferences.</summary>
public sealed class SsdvSettings
{
    public const int DefaultUdpPort = 12345;
    public const double DefaultAutoStartElevationDeg = -5;
    public const double MinAutoStartElevationDeg = -15;
    public const double MaxAutoStartElevationDeg = 30;

    /// <summary>Durable PortAudio device name for capture. Empty = system default.</summary>
    public string InputDeviceId { get; set; } = "";

    public string InputDeviceDisplayName { get; set; } = "";

    /// <summary>Mono baseband audio or stereo complex I/Q input.</summary>
    public SsdvInputChannelMode InputChannelMode { get; set; } = SsdvInputChannelMode.MonoAudio;

    /// <summary>Active demodulator/framing profile (Auto resolves from the focused satellite).</summary>
    public SsdvProfileId Profile { get; set; } = SsdvProfileId.Auto;

    /// <summary>When true (default), decoded SSDV images are automatically saved as JPEG.</summary>
    public bool AutoSaveImages { get; set; } = true;

    /// <summary>When true (default), raw 256-byte SSDV packets are archived alongside the JPEG for re-decoding/merging.</summary>
    public bool SaveRawPackets { get; set; } = true;

    /// <summary>Folder for saved SSDV images and raw packet files. Empty uses <see cref="SsdvPaths.GetDefaultDirectory"/>.</summary>
    public string OutputFolder { get; set; } = "";

    /// <summary>When true, listen on <see cref="UdpListenPort"/> for incoming raw SSDV packets (e.g. gr-satellites, SatDump, LoRa gateways).</summary>
    public bool UdpListenEnabled { get; set; } = true;

    /// <summary>Local UDP port for receiving raw SSDV packets.</summary>
    public int UdpListenPort { get; set; } = DefaultUdpPort;

    /// <summary>When true, keep the system awake while live SSDV reception is active.</summary>
    public bool KeepAwakeWhileListening { get; set; }

    public int? WindowWidth { get; set; }
    public int? WindowHeight { get; set; }

    public static int ClampUdpPort(int port) =>
        port is >= 1024 and <= 65535 ? port : DefaultUdpPort;
}

/// <summary>Resolved SSDV output folder plus fallback metadata.</summary>
public sealed record SsdvOutputDirectory(string Path, bool FellBack, string? Requested);

/// <summary>Output paths and filename formatting for saved SSDV pictures and packet archives.</summary>
public static class SsdvPaths
{
    /// <summary>%AppData%/OscarWatch/ssdv, beside the sstv and logs folders.</summary>
    public static string GetDefaultDirectory() =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "OscarWatch",
            "ssdv");

    public static SsdvOutputDirectory ResolveDirectory(string? configuredFolder)
    {
        var requested = string.IsNullOrWhiteSpace(configuredFolder) ? null : configuredFolder.Trim();
        if (requested is not null && Directory.Exists(requested) && IsWritable(requested))
            return new SsdvOutputDirectory(requested, FellBack: false, Requested: requested);

        var fallback = GetDefaultDirectory();
        Directory.CreateDirectory(fallback);
        return new SsdvOutputDirectory(fallback, FellBack: requested is not null, Requested: requested);
    }

    public static string PictureStem(DateTime receivedUtc, string? satellite, string callsign, int imageId)
    {
        var stamp = receivedUtc.ToUniversalTime().ToString("yyyyMMdd_HHmmss'Z'", CultureInfo.InvariantCulture);
        var parts = new List<string>(4) { stamp };

        var safeSat = SanitizeToken(satellite);
        if (safeSat.Length > 0)
            parts.Add(safeSat);

        var safeCall = SanitizeToken(callsign);
        parts.Add(safeCall.Length > 0 ? safeCall : "UNKNOWN");
        var idToken = imageId is >= 0 and <= 0xFF
            ? string.Create(CultureInfo.InvariantCulture, $"img{imageId:X2}")
            : string.Create(CultureInfo.InvariantCulture, $"img{imageId:X4}");
        parts.Add(idToken);

        return string.Join('_', parts);
    }

    public static string UniqueFilePath(string directory, string stem, string extension)
    {
        var candidate = Path.Combine(directory, stem + extension);
        if (!File.Exists(candidate))
            return candidate;

        for (var i = 2; i < 1000; i++)
        {
            var next = Path.Combine(directory, $"{stem}_{i}{extension}");
            if (!File.Exists(next))
                return next;
        }

        return Path.Combine(directory, $"{stem}_{Guid.NewGuid():N}{extension}");
    }

    private static string SanitizeToken(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return "";

        var sb = new StringBuilder(raw.Length);
        foreach (var ch in raw.Trim())
        {
            if (char.IsAsciiLetterOrDigit(ch) || ch == '-')
                sb.Append(ch);
            else if (ch is ' ' or '_')
                sb.Append('-');
        }

        return sb.ToString().Trim('-');
    }

    private static bool IsWritable(string directory)
    {
        try
        {
            var probe = Path.Combine(directory, $".ow-probe-{Guid.NewGuid():N}");
            using (File.Create(probe))
            {
            }

            File.Delete(probe);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
