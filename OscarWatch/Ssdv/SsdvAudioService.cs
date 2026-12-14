using OscarWatch.Recording;

namespace OscarWatch.Ssdv;

/// <summary>PortAudio receive-only capture for OscarWatch SSDV.</summary>
public sealed class SsdvAudioService() : ReceiveAudioCapture("SSDV");
