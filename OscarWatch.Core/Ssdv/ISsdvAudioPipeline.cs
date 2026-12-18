namespace OscarWatch.Core.Ssdv;

/// <summary>
/// Reassembled non-SSDV JPEG image update (for example Geoscan raw JPEG fragments).
/// <see cref="HasEoi"/> is the real JPEG end marker, not a synthetic marker added for preview.
/// </summary>
public sealed record SsdvRawJpegFrame(
    string SourceId,
    int ImageId,
    byte[] JpegBytes,
    bool HasEoi,
    bool IsGeneratedImageId = false);

/// <summary>
/// Pluggable RF demodulator and framing pipeline. Standard SSDV arrives as
/// <see cref="SsdvPacket"/>s. Geoscan-style pictures arrive as raw JPEG frames.
/// </summary>
public interface ISsdvAudioPipeline
{
    SsdvProfileId Profile { get; }

    /// <summary>True when this profile is only specified for stereo I/Q. Live capture still follows the operator's channel mode.</summary>
    bool RequiresComplexIq { get; }

    bool IsLocked { get; }
    double CarrierOffsetHz { get; }

    /// <summary>Feeds mono real baseband or audio samples at <paramref name="sampleRate"/> Hz.</summary>
    void ProcessMono(
        ReadOnlySpan<float> samples,
        int sampleRate,
        Action<SsdvPacket> onPacket,
        Action<SsdvRawJpegFrame>? onRawJpeg = null);

    /// <summary>Feeds interleaved stereo I/Q samples (I0, Q0, I1, Q1, ...) at <paramref name="sampleRate"/> Hz.</summary>
    void ProcessComplexIq(
        ReadOnlySpan<float> interleavedIq,
        int sampleRate,
        Action<SsdvPacket> onPacket,
        Action<SsdvRawJpegFrame>? onRawJpeg = null);

    void Reset();
}
