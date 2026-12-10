using System.Text.Json.Serialization;

namespace OscarWatch.Core.Recording;

/// <summary>
/// Metadata written beside a pass recording so the player can place markers.
/// File name: <c>{stem}.oscarwatch.json</c> next to the WAV or MP3.
/// </summary>
public sealed class PassRecordingSidecar
{
    public const int CurrentVersion = 1;
    public const string FileSuffix = ".oscarwatch.json";

    public int Version { get; set; } = CurrentVersion;
    public string NoradId { get; set; } = "";
    public string SatelliteName { get; set; } = "";

    /// <summary>UTC of the first captured sample (when the stream opened).</summary>
    public DateTime FirstSampleUtc { get; set; }

    /// <summary>UTC of the last captured sample (updated on stop). Null while still recording.</summary>
    public DateTime? LastSampleUtc { get; set; }

    public int SampleRate { get; set; }
    public int Channels { get; set; }
    public double StartElevationDeg { get; set; }
    public double StopElevationDeg { get; set; }

    /// <summary>Predicted geometric AOS captured when recording started (may be before the first sample).</summary>
    public DateTime? PredictedAosUtc { get; set; }

    /// <summary>Predicted geometric LOS captured when recording started.</summary>
    public DateTime? PredictedLosUtc { get; set; }

    /// <summary>Whole PCM frames dropped from the capture ring (shortens the file without a gap marker).</summary>
    public long DroppedFrameCount { get; set; }

    public List<PassRecordingTransmitterEvent> Events { get; set; } = [];
}

public sealed class PassRecordingTransmitterEvent
{
    public DateTime Utc { get; set; }
    public string ModeType { get; set; } = "";
    public double UplinkKHz { get; set; }
    public double DownlinkKHz { get; set; }
    public string UplinkMode { get; set; } = "";
    public string DownlinkMode { get; set; } = "";

    [JsonIgnore]
    public string PassKey =>
        $"{ModeType}|{DownlinkKHz:0.###}|{UplinkKHz:0.###}";
}

/// <summary>Optional context passed into <see cref="OscarWatch.Core.Services.IAudioRecordingService.StartAsync"/>.</summary>
public sealed class PassRecordingStartInfo
{
    public DateTime? PredictedAosUtc { get; init; }
    public DateTime? PredictedLosUtc { get; init; }
    public double StartElevationDeg { get; init; }
    public double StopElevationDeg { get; init; }
    public PassRecordingTransmitterEvent? InitialTransmitter { get; init; }
}
