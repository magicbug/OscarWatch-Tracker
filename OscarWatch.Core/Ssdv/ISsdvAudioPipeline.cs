namespace OscarWatch.Core.Ssdv;

/// <summary>
/// Reassembled non-SSDV JPEG image update (for example Geoscan v1/v2 raw JPEG fragments),
/// carrying both the source/image identity and whether the true JPEG end-of-image marker (<c>0xFF 0xD9</c>)
/// has actually been received (distinct from any synthetic trailing EOI appended for progressive preview).
/// </summary>
public sealed record SsdvRawJpegFrame(
    string SourceId,
    int ImageId,
    byte[] JpegBytes,
    bool HasEoi,
    bool IsGeneratedImageId = false);

/// <summary>
/// Pluggable RF demodulator + satellite framing pipeline that converts mono audio or stereo
/// complex I/Q samples into validated <see cref="SsdvPacket"/>s (or raw JPEG frames for
/// Geoscan-style payloads).
/// </summary>
public interface ISsdvAudioPipeline
{
    SsdvProfileId Profile { get; }
    bool RequiresComplexIq { get; }
    bool IsLocked { get; }
    double CarrierOffsetHz { get; }

    /// <summary>Feeds mono real baseband samples at <paramref name="sampleRate"/> Hz.</summary>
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
