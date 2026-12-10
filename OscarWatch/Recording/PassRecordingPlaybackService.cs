using System.Runtime.InteropServices;
using OscarWatch.Core.Recording;
using OscarWatch.Core.Services;
using PortAudioSharp;
using Serilog;

namespace OscarWatch.Recording;

/// <summary>
/// Streams a pass-recording WAV through PortAudio. Disk reads stay on a reader thread;
/// the PortAudio callback only copies from a small PCM ring.
/// </summary>
public sealed class PassRecordingPlaybackService : IDisposable
{
    private const int RingBufferBytes = 512 * 1024;
    private const uint PreferredFramesPerBuffer = 512;
    private const double MinOutputLatencySeconds = 0.05;
    private const double MaxOutputLatencySeconds = 0.10;
    private const double SharedRetryLatencySeconds = 0.03;

    private static readonly ILogger Log = Serilog.Log.ForContext<PassRecordingPlaybackService>();

    private readonly object _gate = new();
    private readonly object _initGate = new();
    private bool _disposed;
    private bool _initializationAttempted;
    private string? _initError;

    private PortAudioSharp.Stream? _stream;
    private FileStream? _file;
    private PassRecordingWavInfo? _wavInfo;
    private PcmRingBuffer? _ring;
    private Thread? _readerThread;
    private volatile bool _readerRunning;
    private volatile bool _playing;
    private volatile bool _deviceLost;
    private readonly AutoResetEvent _wakeReader = new(false);

    private long _framePosition;
    private long _seekFrame = -1;
    private int _fileChannels = 1;
    private int _fileSampleRate = 44100;
    private int _deviceChannels = 1;
    private int _deviceSampleRate = 44100;
    private float _gain = 1f;
    private string? _outputDeviceName;
    private float[]? _outputScratch;
    private short[]? _callbackScratch;

    public bool IsAvailable
    {
        get
        {
            EnsureInitialized();
            return PortAudioRuntime.IsInitialized;
        }
    }

    public string? UnavailableReason =>
        _initializationAttempted && !PortAudioRuntime.IsInitialized
            ? _initError ?? "PortAudio is not available."
            : null;

    public bool IsPlaying => _playing;
    public bool DeviceLost => _deviceLost;
    public string? OutputDeviceName => _outputDeviceName;
    public TimeSpan Duration { get; private set; }
    public TimeSpan Position
    {
        get
        {
            var rate = _fileSampleRate;
            if (rate <= 0)
                return TimeSpan.Zero;
            return TimeSpan.FromSeconds(Interlocked.Read(ref _framePosition) / (double)rate);
        }
    }

    public float Gain
    {
        get => _gain;
        set => _gain = Math.Clamp(value, 0f, 2f);
    }

    public event EventHandler? PlaybackEnded;
    public event EventHandler? DeviceLostChanged;

    public IReadOnlyList<AudioInputDevice> GetOutputDevices()
    {
        if (!EnsureInitialized())
            return [];

        var candidates = new List<RecordingDeviceCandidate>();
        for (var i = 0; i < PortAudio.DeviceCount; i++)
        {
            var info = PortAudio.GetDeviceInfo(i);
            if (info.maxOutputChannels <= 0)
                continue;
            candidates.Add(new RecordingDeviceCandidate(i, info.name, info.defaultLowOutputLatency));
        }

        return RecordingDeviceListBuilder.Build(candidates);
    }

    public void Open(string wavPath)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        Stop();

        if (!EnsureInitialized())
            throw new InvalidOperationException(_initError ?? "PortAudio is not available.");

        var info = PassRecordingWavInfoReader.Read(wavPath);
        if (info.BitsPerSample != 16)
            throw new InvalidDataException("Only 16-bit PCM WAV playback is supported.");

        lock (_gate)
        {
            _file = new FileStream(wavPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            _wavInfo = info;
            _fileChannels = info.Channels;
            _fileSampleRate = info.SampleRate;
            Duration = info.Duration;
            Interlocked.Exchange(ref _framePosition, 0);
            _seekFrame = 0;
            _deviceLost = false;
            _ring = new PcmRingBuffer(RingBufferBytes);
        }
    }

    public void Play(string? deviceId, string? deviceDisplayName)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_file is null || _wavInfo is null)
            throw new InvalidOperationException("No recording is open.");

        lock (_gate)
        {
            if (_playing)
                return;

            OpenOutputStream(deviceId, deviceDisplayName);
            _readerRunning = true;
            _playing = true;
            _deviceLost = false;
            _readerThread = new Thread(ReaderLoop)
            {
                IsBackground = true,
                Name = "OscarWatch.PassPlaybackReader"
            };
            _readerThread.Start();
            _wakeReader.Set();
        }
    }

    public void Pause()
    {
        lock (_gate)
        {
            if (!_playing)
                return;

            _playing = false;
            _readerRunning = false;
            _wakeReader.Set();
            JoinReaderUnlocked();
            StopOutputUnlocked();
        }
    }

    public void Stop()
    {
        lock (_gate)
        {
            _playing = false;
            _readerRunning = false;
            _wakeReader.Set();
            JoinReaderUnlocked();
            StopOutputUnlocked();
            try { _file?.Dispose(); } catch { /* ignore */ }
            _file = null;
            _wavInfo = null;
            _ring = null;
            Duration = TimeSpan.Zero;
            Interlocked.Exchange(ref _framePosition, 0);
            _seekFrame = -1;
            _outputDeviceName = null;
        }
    }

    public void Seek(TimeSpan position)
    {
        if (_wavInfo is null || _fileSampleRate <= 0)
            return;

        var frames = (long)Math.Clamp(
            position.TotalSeconds * _fileSampleRate,
            0,
            _wavInfo.FrameCount);
        Interlocked.Exchange(ref _seekFrame, frames);
        Interlocked.Exchange(ref _framePosition, frames);
        _wakeReader.Set();
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        Stop();
        _disposed = true;
        _wakeReader.Dispose();
    }

    private bool EnsureInitialized()
    {
        lock (_initGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _initializationAttempted = true;
            var ready = PortAudioRuntime.EnsureInitialized();
            _initError = ready ? null : "PortAudio is not available.";
            return ready;
        }
    }

    private void OpenOutputStream(string? deviceId, string? deviceDisplayName)
    {
        StopOutputUnlocked();

        var snapshots = EnumerateOutputSnapshots();
        var index = ResolveOutputIndex(deviceId, deviceDisplayName, snapshots, preferLowLatencyShared: true);
        if (index < 0)
            index = PortAudio.DefaultOutputDevice;
        if (index < 0)
            throw new InvalidOperationException("No audio output device is available.");

        var info = PortAudio.GetDeviceInfo(index);
        _deviceSampleRate = (int)Math.Round(info.defaultSampleRate);
        if (_deviceSampleRate < 8000)
            _deviceSampleRate = 48000;

        Exception? last = null;
        foreach (var channels in BuildChannelAttempts(info.maxOutputChannels))
        {
            try
            {
                TryOpenOutput(index, info, channels, PreferredFramesPerBuffer);
                return;
            }
            catch (Exception ex)
            {
                last = ex;
                Log.Debug(ex, "Pass playback open failed at {Channels} ch; retrying", channels);
            }
        }

        // Linux / shared retry with host-chosen buffer.
        try
        {
            var channels = Math.Min(2, Math.Max(1, info.maxOutputChannels));
            TryOpenOutput(index, info, channels, 0, SharedRetryLatencySeconds);
            return;
        }
        catch (Exception ex)
        {
            last = ex;
        }

        throw last ?? new InvalidOperationException("Could not open the audio output device.");
    }

    private static IEnumerable<int> BuildChannelAttempts(int maxChannels)
    {
        if (maxChannels >= 2)
        {
            yield return 2;
            yield return 1;
        }
        else if (maxChannels >= 1)
        {
            yield return 1;
        }
    }

    private void TryOpenOutput(
        int deviceIndex,
        DeviceInfo info,
        int channels,
        uint framesPerBuffer,
        double? latencyOverride = null)
    {
        var latency = latencyOverride
            ?? SelectOutputLatency(info.defaultLowOutputLatency, info.defaultHighOutputLatency);
        var param = new StreamParameters
        {
            device = deviceIndex,
            channelCount = channels,
            sampleFormat = SampleFormat.Float32,
            suggestedLatency = latency,
            hostApiSpecificStreamInfo = IntPtr.Zero
        };

        PortAudioSharp.Stream? stream = null;
        try
        {
            stream = new PortAudioSharp.Stream(
                inParams: null,
                outParams: param,
                sampleRate: _deviceSampleRate,
                framesPerBuffer: framesPerBuffer,
                streamFlags: StreamFlags.ClipOff,
                callback: OnOutput,
                userData: IntPtr.Zero);
            stream.Start();
            PortAudioRuntime.NotifyStreamOpened();
            _stream = stream;
            _deviceChannels = channels;
            _outputDeviceName = info.name ?? $"Output {deviceIndex}";
            _callbackScratch = new short[8192 * Math.Max(_fileChannels, channels)];
            stream = null;
        }
        finally
        {
            stream?.Dispose();
        }
    }

    private static double SelectOutputLatency(double low, double high)
    {
        var latency = low;
        if (latency < MinOutputLatencySeconds)
            latency = MinOutputLatencySeconds;
        if (latency > MaxOutputLatencySeconds)
            latency = Math.Min(high > 0 ? high : MaxOutputLatencySeconds, MaxOutputLatencySeconds);
        return latency;
    }

    private List<RecordingDeviceResolver.InputDeviceSnapshot> EnumerateOutputSnapshots()
    {
        var list = new List<RecordingDeviceResolver.InputDeviceSnapshot>();
        for (var i = 0; i < PortAudio.DeviceCount; i++)
        {
            var info = PortAudio.GetDeviceInfo(i);
            if (info.maxOutputChannels <= 0)
                continue;
            list.Add(new RecordingDeviceResolver.InputDeviceSnapshot(
                i,
                info.name,
                info.defaultLowOutputLatency,
                info.maxOutputChannels,
                PortAudioHostApi.GetTypeId(info.hostApi)));
        }

        return list;
    }

    private static int ResolveOutputIndex(
        string? deviceId,
        string? deviceDisplayName,
        IReadOnlyList<RecordingDeviceResolver.InputDeviceSnapshot> snapshots,
        bool preferLowLatencyShared)
    {
        if (string.IsNullOrWhiteSpace(deviceId) && string.IsNullOrWhiteSpace(deviceDisplayName))
            return -1;

        return RecordingDeviceResolver.ResolveIndex(
            deviceId,
            deviceDisplayName,
            snapshots,
            preferLowLatencyShared);
    }

    private StreamCallbackResult OnOutput(
        IntPtr input,
        IntPtr output,
        uint frameCount,
        ref StreamCallbackTimeInfo timeInfo,
        StreamCallbackFlags statusFlags,
        IntPtr userData)
    {
        if (output == IntPtr.Zero || !_playing || _ring is null)
        {
            WriteSilence(output, (int)frameCount * _deviceChannels);
            return StreamCallbackResult.Continue;
        }

        try
        {
            var frames = (int)frameCount;
            var deviceSamples = frames * _deviceChannels;
            if (_outputScratch is null || _outputScratch.Length < deviceSamples)
                _outputScratch = new float[deviceSamples];
            FillDeviceFrames(_outputScratch, frames);
            Marshal.Copy(_outputScratch, 0, output, deviceSamples);
            return StreamCallbackResult.Continue;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Pass playback output callback failed");
            MarkDeviceLost();
            WriteSilence(output, (int)frameCount * _deviceChannels);
            return StreamCallbackResult.Complete;
        }
    }

    private void FillDeviceFrames(float[] destination, int frames)
    {
        var fileRate = _fileSampleRate;
        var deviceRate = _deviceSampleRate;
        var fileCh = _fileChannels;
        var deviceCh = _deviceChannels;
        var gain = _gain;
        var ring = _ring;
        if (ring is null || fileRate <= 0 || deviceRate <= 0)
        {
            Array.Clear(destination, 0, frames * deviceCh);
            return;
        }

        var fileFramesNeeded = fileRate == deviceRate
            ? frames
            : (int)Math.Ceiling(frames * (double)fileRate / deviceRate) + 2;

        var bytesNeeded = fileFramesNeeded * fileCh * 2;
        if (_callbackScratch is null || _callbackScratch.Length < fileFramesNeeded * fileCh)
            _callbackScratch = new short[fileFramesNeeded * fileCh];

        var byteScratch = MemoryMarshal.AsBytes(_callbackScratch.AsSpan(0, fileFramesNeeded * fileCh));
        var got = ring.Read(byteScratch[..bytesNeeded]);
        var framesGot = got / (fileCh * 2);
        var scratch = _callbackScratch;

        for (var i = 0; i < frames; i++)
        {
            double src = fileRate == deviceRate
                ? i
                : i * (double)fileRate / deviceRate;
            var i0 = (int)src;
            var i1 = Math.Min(i0 + 1, Math.Max(0, framesGot - 1));
            var frac = (float)(src - i0);
            if (i0 >= framesGot)
            {
                for (var c = 0; c < deviceCh; c++)
                    destination[i * deviceCh + c] = 0;
                continue;
            }

            for (var c = 0; c < deviceCh; c++)
            {
                var sample = ReadMixedSample(scratch, framesGot, fileCh, deviceCh, i0, c);
                if (i1 != i0)
                {
                    var next = ReadMixedSample(scratch, framesGot, fileCh, deviceCh, i1, c);
                    sample += (next - sample) * frac;
                }

                sample *= gain;
                destination[i * deviceCh + c] = Math.Clamp(sample, -1f, 1f);
            }
        }

        if (framesGot > 0 && fileRate == deviceRate)
            Interlocked.Add(ref _framePosition, Math.Min(framesGot, frames));
        else if (framesGot > 0)
            Interlocked.Add(ref _framePosition, (long)Math.Round(frames * (double)fileRate / deviceRate));
    }

    private static float ReadMixedSample(
        short[] scratch,
        int framesGot,
        int fileCh,
        int deviceCh,
        int frame,
        int deviceChannel)
    {
        if (frame < 0 || frame >= framesGot)
            return 0;

        if (fileCh == 1)
            return scratch[frame] / 32768f;

        if (deviceCh == 1)
        {
            var sum = 0f;
            for (var c = 0; c < fileCh; c++)
                sum += scratch[frame * fileCh + c] / 32768f;
            return sum / fileCh;
        }

        var sourceChannel = Math.Min(deviceChannel, fileCh - 1);
        return scratch[frame * fileCh + sourceChannel] / 32768f;
    }

    private void ReaderLoop()
    {
        var buffer = new byte[16 * 1024];
        while (_readerRunning)
        {
            try
            {
                FileStream? file;
                PassRecordingWavInfo? info;
                PcmRingBuffer? ring;
                long seek;
                lock (_gate)
                {
                    file = _file;
                    info = _wavInfo;
                    ring = _ring;
                    seek = Interlocked.Read(ref _seekFrame);
                }

                if (file is null || info is null || ring is null)
                {
                    _wakeReader.WaitOne(50);
                    continue;
                }

                if (seek >= 0)
                {
                    var bytePos = info.DataOffset + seek * info.Channels * 2;
                    file.Position = Math.Min(bytePos, info.DataOffset + info.DataByteLength);
                    Interlocked.Exchange(ref _seekFrame, -1);
                    // Drop queued audio so seek is immediate.
                    while (ring.Read(buffer) > 0) { }
                }

                if (ring.Count > RingBufferBytes / 2)
                {
                    _wakeReader.WaitOne(20);
                    continue;
                }

                var end = info.DataOffset + info.DataByteLength;
                if (file.Position >= end)
                {
                    if (ring.Count == 0)
                    {
                        _playing = false;
                        PlaybackEnded?.Invoke(this, EventArgs.Empty);
                        break;
                    }

                    _wakeReader.WaitOne(20);
                    continue;
                }

                var toRead = (int)Math.Min(buffer.Length, end - file.Position);
                var read = file.Read(buffer, 0, toRead);
                if (read <= 0)
                {
                    if (ring.Count == 0)
                    {
                        _playing = false;
                        PlaybackEnded?.Invoke(this, EventArgs.Empty);
                        break;
                    }

                    _wakeReader.WaitOne(20);
                    continue;
                }

                // Align to frames.
                var frameBytes = Math.Max(1, _fileChannels) * 2;
                read -= read % frameBytes;
                if (read > 0)
                    ring.TryWrite(buffer.AsSpan(0, read));
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Pass playback reader failed");
                MarkDeviceLost();
                break;
            }
        }
    }

    private void MarkDeviceLost()
    {
        if (_deviceLost)
            return;
        _deviceLost = true;
        _playing = false;
        DeviceLostChanged?.Invoke(this, EventArgs.Empty);
    }

    private void JoinReaderUnlocked()
    {
        var thread = _readerThread;
        _readerThread = null;
        if (thread is null || !thread.IsAlive)
            return;
        if (!thread.Join(TimeSpan.FromSeconds(2)))
            Log.Debug("Pass playback reader did not stop within timeout");
    }

    private void StopOutputUnlocked()
    {
        if (_stream is null)
            return;

        try { _stream.Stop(); } catch (Exception ex) { Log.Debug(ex, "Pass playback stream stop"); }
        try { _stream.Dispose(); } catch (Exception ex) { Log.Debug(ex, "Pass playback stream dispose"); }
        _stream = null;
        PortAudioRuntime.NotifyStreamClosed();
    }

    private static void WriteSilence(IntPtr output, int samples)
    {
        if (output == IntPtr.Zero || samples <= 0)
            return;
        var silence = new float[samples];
        Marshal.Copy(silence, 0, output, samples);
    }
}
