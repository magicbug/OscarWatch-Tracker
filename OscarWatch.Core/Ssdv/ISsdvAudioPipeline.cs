namespace OscarWatch.Core.Ssdv;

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
        Action<byte[]>? onRawJpeg = null);

    /// <summary>Feeds interleaved stereo I/Q samples (I0, Q0, I1, Q1, ...) at <paramref name="sampleRate"/> Hz.</summary>
    void ProcessComplexIq(
        ReadOnlySpan<float> interleavedIq,
        int sampleRate,
        Action<SsdvPacket> onPacket,
        Action<byte[]>? onRawJpeg = null);

    void Reset();
}
