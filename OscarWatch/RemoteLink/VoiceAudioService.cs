using System.Runtime.InteropServices;
using OscarWatch.Core.Services;
using OscarWatch.Recording;
using PortAudioSharp;
using Serilog;
using PaStream = PortAudioSharp.Stream;

namespace OscarWatch.RemoteLink;

/// <summary>
/// PortAudio capture and playback for Remote Link voice. Prefers shareable WASAPI so
/// pass recording and decoders can keep the same USB codec.
/// </summary>
internal sealed class VoiceAudioService : IDisposable
{
    private static readonly ILogger Log = Serilog.Log.ForContext<VoiceAudioService>();
    internal const uint PreferredFramesPerBuffer = 512;
    private const double SharedLatencySeconds = 0.03;
    private const int RingSeconds = 2;

    private readonly object _gate = new();
    // Serialises stream start and stop. PortAudio Stop waits for the callback, and the
    // callback takes _gate, so Stop must not run while _gate is held.
    private readonly object _streamLock = new();
    private PaStream? _input;
    private PaStream? _output;
    private PaStream? _monitor;
    private float[] _captureRing = new float[48000 * RingSeconds];
    private float[] _playRing = new float[48000 * RingSeconds];
    private float[] _monitorRing = new float[48000 * RingSeconds];
    private int _captureWrite;
    private int _captureRead;
    private int _captureCount;
    private int _playWrite;
    private int _playRead;
    private int _playCount;
    private int _monitorWrite;
    private int _monitorRead;
    private int _monitorCount;
    private int _captureRate = 48000;
    private int _playRate = 48000;
    private int _monitorRate = 48000;
    private int _playChannels = 1;
    private int _monitorChannels = 1;
    private float _rxPeak;
    private float _txPeak;
    private bool _disposed;

    public bool IsAvailable => PortAudioRuntime.EnsureInitialized();
    public bool IsCapturing { get { lock (_gate) return _input is not null; } }
    public bool IsPlaying { get { lock (_gate) return _output is not null; } }
    public int CaptureSampleRate => _captureRate;
    public int PlaybackSampleRate => _playRate;
    public int MonitorSampleRate => _monitorRate;
    public double RxPeak => Volatile.Read(ref _rxPeak);
    public double TxPeak => Volatile.Read(ref _txPeak);

    public IReadOnlyList<AudioInputDevice> GetInputDevices() => ListDevices(input: true);
    public IReadOnlyList<AudioInputDevice> GetOutputDevices() => ListDevices(input: false);

    public void StartCapture(string? deviceId, string? deviceDisplayName)
    {
        lock (_streamLock)
        {
            CloseStream(DetachCapture());
            lock (_gate)
            {
                ThrowIfDisposed();
                if (!PortAudioRuntime.EnsureInitialized())
                    throw new InvalidOperationException("PortAudio is not available.");
                OpenStreamUnlocked(deviceId, deviceDisplayName, input: true, monitor: false);
            }
        }
    }

    public void StartPlayback(string? deviceId, string? deviceDisplayName)
    {
        lock (_streamLock)
        {
            CloseStream(DetachPlayback());
            lock (_gate)
            {
                ThrowIfDisposed();
                if (!PortAudioRuntime.EnsureInitialized())
                    throw new InvalidOperationException("PortAudio is not available.");
                OpenStreamUnlocked(deviceId, deviceDisplayName, input: false, monitor: false);
            }
        }
    }

    public void StartMonitor(string? deviceId, string? deviceDisplayName)
    {
        lock (_streamLock)
        {
            CloseStream(DetachMonitor());
            lock (_gate)
            {
                ThrowIfDisposed();
                if (!PortAudioRuntime.EnsureInitialized())
                    return;
                try
                {
                    OpenStreamUnlocked(deviceId, deviceDisplayName, input: false, monitor: true);
                }
                catch (Exception ex)
                {
                    Log.Debug(ex, "Remote voice monitor output could not open");
                }
            }
        }
    }

    public void StopCapture()
    {
        lock (_streamLock)
            CloseStream(DetachCapture());
    }

    public void StopPlayback()
    {
        lock (_streamLock)
            CloseStream(DetachPlayback());
    }

    public void StopMonitor()
    {
        lock (_streamLock)
            CloseStream(DetachMonitor());
    }

    public int ReadCapture(Span<float> destination)
    {
        lock (_gate)
        {
            var n = Math.Min(destination.Length, _captureCount);
            for (var i = 0; i < n; i++)
            {
                destination[i] = _captureRing[_captureRead];
                _captureRead = (_captureRead + 1) % _captureRing.Length;
            }
            _captureCount -= n;
            return n;
        }
    }

    public void WritePlayback(ReadOnlySpan<float> samples)
    {
        lock (_gate)
            WriteRing(samples, _playRing, ref _playWrite, ref _playRead, ref _playCount);
    }

    public void WriteMonitor(ReadOnlySpan<float> samples)
    {
        lock (_gate)
            WriteRing(samples, _monitorRing, ref _monitorWrite, ref _monitorRead, ref _monitorCount);
    }

    public void Dispose()
    {
        lock (_streamLock)
        {
            lock (_gate)
            {
                if (_disposed)
                    return;
                _disposed = true;
            }

            CloseStream(DetachCapture());
            CloseStream(DetachPlayback());
            CloseStream(DetachMonitor());
        }
    }

    private void OpenStreamUnlocked(string? deviceId, string? deviceDisplayName, bool input, bool monitor)
    {
        var index = ResolveDeviceIndex(deviceId, deviceDisplayName, input);
        if (index < 0)
            index = input ? PortAudio.DefaultInputDevice : PortAudio.DefaultOutputDevice;
        if (index < 0)
            throw new InvalidOperationException(input ? "No radio input soundcard is available." : "No radio output soundcard is available.");

        var info = PortAudio.GetDeviceInfo(index);
        var rate = (int)Math.Round(info.defaultSampleRate);
        if (rate < 8000)
            rate = 48000;
        var channels = input ? 1 : Math.Clamp(info.maxOutputChannels >= 2 ? 2 : 1, 1, 2);

        var param = new StreamParameters
        {
            device = index,
            channelCount = input ? 1 : channels,
            sampleFormat = SampleFormat.Float32,
            suggestedLatency = SharedLatencySeconds,
            hostApiSpecificStreamInfo = IntPtr.Zero
        };

        StreamParameters? inParams = input ? param : null;
        StreamParameters? outParams = input ? null : param;
        PaStream stream;
        try
        {
            stream = new PaStream(
                inParams: inParams,
                outParams: outParams,
                sampleRate: rate,
                framesPerBuffer: PreferredFramesPerBuffer,
                streamFlags: StreamFlags.ClipOff,
                callback: input ? OnInput : monitor ? OnMonitor : OnOutput,
                userData: IntPtr.Zero);
        }
        catch
        {
            param.channelCount = 1;
            inParams = input ? param : null;
            outParams = input ? null : param;
            stream = new PaStream(
                inParams: inParams,
                outParams: outParams,
                sampleRate: rate,
                framesPerBuffer: PortAudio.FramesPerBufferUnspecified,
                streamFlags: StreamFlags.ClipOff,
                callback: input ? OnInput : monitor ? OnMonitor : OnOutput,
                userData: IntPtr.Zero);
            channels = 1;
        }

        stream.Start();
        PortAudioRuntime.NotifyStreamOpened();

        if (input)
        {
            _input = stream;
            _captureRate = rate;
            EnsureRing(ref _captureRing, rate);
            _captureWrite = _captureRead = _captureCount = 0;
        }
        else if (monitor)
        {
            _monitor = stream;
            _monitorRate = rate;
            _monitorChannels = channels;
            EnsureRing(ref _monitorRing, rate);
            _monitorWrite = _monitorRead = _monitorCount = 0;
        }
        else
        {
            _output = stream;
            _playRate = rate;
            _playChannels = channels;
            EnsureRing(ref _playRing, rate);
            _playWrite = _playRead = _playCount = 0;
        }

        Log.Information(
            "Remote voice {Kind} started on '{Device}' at {Rate} Hz",
            input ? "capture" : monitor ? "monitor" : "playback",
            info.name,
            rate);
    }

    private StreamCallbackResult OnInput(
        IntPtr input,
        IntPtr output,
        uint frameCount,
        ref StreamCallbackTimeInfo timeInfo,
        StreamCallbackFlags statusFlags,
        IntPtr userData)
    {
        if (input == IntPtr.Zero || frameCount == 0)
            return StreamCallbackResult.Continue;

        var samples = new float[frameCount];
        Marshal.Copy(input, samples, 0, (int)frameCount);
        var peak = 0f;
        lock (_gate)
        {
            for (var i = 0; i < samples.Length; i++)
            {
                var sample = samples[i];
                peak = Math.Max(peak, Math.Abs(sample));
                if (_captureCount == _captureRing.Length)
                {
                    _captureRead = (_captureRead + 1) % _captureRing.Length;
                    _captureCount--;
                }
                _captureRing[_captureWrite] = sample;
                _captureWrite = (_captureWrite + 1) % _captureRing.Length;
                _captureCount++;
            }
        }

        DecayPeak(ref _rxPeak, peak);
        return StreamCallbackResult.Continue;
    }

    private StreamCallbackResult OnOutput(
        IntPtr input,
        IntPtr output,
        uint frameCount,
        ref StreamCallbackTimeInfo timeInfo,
        StreamCallbackFlags statusFlags,
        IntPtr userData) =>
        FillOutput(output, frameCount, _playChannels, monitor: false);

    private StreamCallbackResult OnMonitor(
        IntPtr input,
        IntPtr output,
        uint frameCount,
        ref StreamCallbackTimeInfo timeInfo,
        StreamCallbackFlags statusFlags,
        IntPtr userData) =>
        FillOutput(output, frameCount, _monitorChannels, monitor: true);

    private StreamCallbackResult FillOutput(IntPtr output, uint frameCount, int channels, bool monitor)
    {
        if (output == IntPtr.Zero || frameCount == 0)
            return StreamCallbackResult.Continue;

        var frames = (int)frameCount;
        var buffer = new float[frames * Math.Max(channels, 1)];
        var peak = 0f;
        lock (_gate)
        {
            var ring = monitor ? _monitorRing : _playRing;
            ref var read = ref monitor ? ref _monitorRead : ref _playRead;
            ref var count = ref monitor ? ref _monitorCount : ref _playCount;
            for (var i = 0; i < frames; i++)
            {
                float sample = 0;
                if (count > 0)
                {
                    sample = ring[read];
                    read = (read + 1) % ring.Length;
                    count--;
                }
                peak = Math.Max(peak, Math.Abs(sample));
                if (channels <= 1)
                    buffer[i] = sample;
                else
                {
                    buffer[i * 2] = sample;
                    buffer[i * 2 + 1] = sample;
                }
            }
        }

        Marshal.Copy(buffer, 0, output, buffer.Length);
        if (!monitor)
            DecayPeak(ref _txPeak, peak);
        return StreamCallbackResult.Continue;
    }

    private PaStream? DetachCapture()
    {
        lock (_gate)
        {
            var stream = _input;
            _input = null;
            _captureCount = 0;
            return stream;
        }
    }

    private PaStream? DetachPlayback()
    {
        lock (_gate)
        {
            var stream = _output;
            _output = null;
            _playCount = 0;
            return stream;
        }
    }

    private PaStream? DetachMonitor()
    {
        lock (_gate)
        {
            var stream = _monitor;
            _monitor = null;
            _monitorCount = 0;
            return stream;
        }
    }

    private static void CloseStream(PaStream? stream)
    {
        if (stream is null)
            return;
        try { stream.Stop(); } catch { /* ignore */ }
        try { stream.Dispose(); } catch { /* ignore */ }
        PortAudioRuntime.NotifyStreamClosed();
    }

    private static IReadOnlyList<AudioInputDevice> ListDevices(bool input)
    {
        if (!PortAudioRuntime.EnsureInitialized())
            return [];

        var candidates = new List<RecordingDeviceCandidate>();
        for (var i = 0; i < PortAudio.DeviceCount; i++)
        {
            var info = PortAudio.GetDeviceInfo(i);
            var channels = input ? info.maxInputChannels : info.maxOutputChannels;
            if (channels <= 0)
                continue;
            candidates.Add(new RecordingDeviceCandidate(
                i,
                info.name ?? (input ? $"Input {i}" : $"Output {i}"),
                input ? info.defaultLowInputLatency : info.defaultLowOutputLatency));
        }

        return RecordingDeviceListBuilder.Build(candidates);
    }

    private static int ResolveDeviceIndex(string? deviceId, string? deviceDisplayName, bool input)
    {
        if (string.IsNullOrWhiteSpace(deviceId) && string.IsNullOrWhiteSpace(deviceDisplayName))
            return input ? PortAudio.DefaultInputDevice : PortAudio.DefaultOutputDevice;

        var snapshots = new List<RecordingDeviceResolver.InputDeviceSnapshot>();
        for (var i = 0; i < PortAudio.DeviceCount; i++)
        {
            var info = PortAudio.GetDeviceInfo(i);
            var channels = input ? info.maxInputChannels : info.maxOutputChannels;
            if (channels <= 0)
                continue;
            snapshots.Add(new RecordingDeviceResolver.InputDeviceSnapshot(
                i,
                info.name ?? "",
                input ? info.defaultLowInputLatency : info.defaultLowOutputLatency,
                channels,
                PortAudioHostApi.GetTypeId(info.hostApi)));
        }

        return RecordingDeviceResolver.ResolveIndex(deviceId, deviceDisplayName, snapshots, preferLowLatencyShared: true);
    }

    private static void WriteRing(ReadOnlySpan<float> samples, float[] ring, ref int write, ref int read, ref int count)
    {
        for (var i = 0; i < samples.Length; i++)
        {
            if (count == ring.Length)
            {
                read = (read + 1) % ring.Length;
                count--;
            }
            ring[write] = samples[i];
            write = (write + 1) % ring.Length;
            count++;
        }
    }

    private static void EnsureRing(ref float[] ring, int rate)
    {
        var needed = Math.Max(rate, 8000) * RingSeconds;
        if (ring.Length != needed)
            ring = new float[needed];
    }

    private static void DecayPeak(ref float field, float peak)
    {
        var current = Volatile.Read(ref field);
        var next = peak > current ? peak : current * 0.85f;
        Volatile.Write(ref field, next);
    }

    private void ThrowIfDisposed()
    {
        if (_disposed)
            throw new ObjectDisposedException(nameof(VoiceAudioService));
    }
}
