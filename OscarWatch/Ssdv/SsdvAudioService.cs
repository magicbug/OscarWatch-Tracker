using OscarWatch.Recording;

namespace OscarWatch.Ssdv;

/// <summary>Audio capture surface used by <see cref="SsdvReceiverService"/>.</summary>
public interface ISsdvAudioCapture
{
    bool IsAvailable { get; }
    bool IsCapturing { get; }
    int CaptureSampleRate { get; }
    int CaptureChannelCount { get; }
    void StartCapture(string? deviceId, string? deviceDisplayName, int channelCount = 1);
    void StopCapture();
    int ReadCaptureSamples(Span<float> destination);
}

/// <summary>PortAudio receive-only capture for OscarWatch SSDV.</summary>
public sealed class SsdvAudioService() : ReceiveAudioCapture("SSDV"), ISsdvAudioCapture;
