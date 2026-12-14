using OscarWatch.Core.Services;
using OscarWatch.Recording;
using PortAudioSharp;
using Serilog;
using PaStream = PortAudioSharp.Stream;

namespace OscarWatch.Recording;

/// <summary>
/// PortAudio receive-only capture for a decoder window (separate from FT4 and pass recording).
/// Each decoder owns its own instance so they can listen to different soundcards.
/// </summary>
public abstract class ReceiveAudioCapture : IDisposable
{
    private readonly ILogger Log;
    private readonly string _label;
    private readonly object _gate = new();
    private readonly FrameAlignedAudioRing _captureRing = new();
    private PaStream? _input;
    private const int FramesPerBuffer = 1024;
    /// <summary>Host buffer, in callback buffers. A smaller one overruns on some ALSA devices.</summary>
    private const int HostBuffers = 4;
    /// <summary>
    /// Floor for the shared-device retry. Matches FT4: a second open of a card that pass recording
    /// already holds (PulseAudio, PipeWire, ALSA dsnoop) rejects a large fixed buffer.
    /// </summary>
    private const double MinSharedInputLatencySeconds = 0.03;
    private int _captureSampleRate = 48000;
    private int _captureChannelCount = 1;
    private float _peak;
    private int _overflows;
    private long _droppedSamples;

    /// <param name="label">Decoder name for log lines, for example <c>SSTV</c>.</param>
    protected ReceiveAudioCapture(string label)
    {
        _label = label;
        Log = Serilog.Log.ForContext(GetType());
    }

    public bool IsAvailable => PortAudioRuntime.EnsureInitialized();

    public bool IsCapturing
    {
        get
        {
            lock (_gate)
                return _input is not null;
        }
    }

    public int CaptureSampleRate => _captureSampleRate;

    public int CaptureChannelCount => _captureChannelCount;

    /// <summary>Recent input peak (0 to 1). Reading it lets it decay, for a level meter.</summary>
    public double InputPeak
    {
        get
        {
            var peak = Volatile.Read(ref _peak);
            Volatile.Write(ref _peak, peak * 0.85f);
            return Math.Clamp(peak, 0, 1);
        }
    }

    public IReadOnlyList<AudioInputDevice> GetInputDevices()
    {
        if (!PortAudioRuntime.EnsureInitialized())
            return [];

        var candidates = new List<RecordingDeviceCandidate>();
        for (var i = 0; i < PortAudio.DeviceCount; i++)
        {
            var info = PortAudio.GetDeviceInfo(i);
            if (info.maxInputChannels <= 0)
                continue;
            candidates.Add(new RecordingDeviceCandidate(i, info.name ?? $"Input {i}", info.defaultLowInputLatency));
        }

        return RecordingDeviceListBuilder.Build(candidates);
    }

    public void StartCapture(string? deviceId, string? deviceDisplayName, int channelCount = 1)
    {
        var requestedChannels = Math.Clamp(channelCount, 1, 2);
        lock (_gate)
        {
            if (!PortAudioRuntime.EnsureInitialized())
                throw new InvalidOperationException("PortAudio is not available.");

            StopCaptureUnlocked();
            _captureRing.Clear();

            try
            {
                OpenCaptureWithFallback(deviceId, deviceDisplayName, requestedChannels);
            }
            catch (Exception ex) when (TryRefreshAndReopen(deviceId, deviceDisplayName, requestedChannels, ex))
            {
            }
        }
    }

    private void OpenCaptureWithFallback(string? deviceId, string? deviceDisplayName, int channelCount)
    {
        try
        {
            OpenCaptureUnlocked(deviceId, deviceDisplayName, channelCount, preferLowLatencyShared: true);
        }
        catch (Exception ex)
        {
            var lowLatency = ResolveDeviceIndex(deviceId, deviceDisplayName, preferLowLatencyShared: true);
            var shared = ResolveDeviceIndex(deviceId, deviceDisplayName, preferLowLatencyShared: false);
            if (shared < 0 || shared == lowLatency)
                throw;

            Log.Warning(ex, "{Decoder} low-latency capture open failed; retrying the shareable device", _label);
            StopCaptureUnlocked();
            OpenCaptureUnlocked(deviceId, deviceDisplayName, channelCount, preferLowLatencyShared: false);
        }
    }

    private bool TryRefreshAndReopen(string? deviceId, string? deviceDisplayName, int channelCount, Exception firstError)
    {
        StopCaptureUnlocked();
        if (!PortAudioRuntime.TryRefreshHost())
            throw firstError;

        Log.Information("{Decoder} retrying capture after refreshing the PortAudio host", _label);
        try
        {
            OpenCaptureWithFallback(deviceId, deviceDisplayName, channelCount);
            return true;
        }
        catch (Exception retryEx)
        {
            throw new AggregateException(firstError, retryEx);
        }
    }

    public void StopCapture()
    {
        lock (_gate)
            StopCaptureUnlocked();
    }

    /// <summary>
    /// Audio lost since the last call: callbacks where the soundcard reported an input overflow,
    /// and samples dropped because decoding fell more than 30 s behind.
    /// </summary>
    public (int Overflows, long DroppedSamples) TakeLostAudio() =>
        (Interlocked.Exchange(ref _overflows, 0), Interlocked.Exchange(ref _droppedSamples, 0));

    public int ReadCaptureSamples(Span<float> destination) =>
        _captureRing.Read(destination);

    private void OpenCaptureUnlocked(string? deviceId, string? deviceDisplayName, int channelCount, bool preferLowLatencyShared)
    {
        var deviceIndex = ResolveDeviceIndex(deviceId, deviceDisplayName, preferLowLatencyShared);
        if (deviceIndex < 0)
            throw new InvalidOperationException($"The {_label} input soundcard is no longer available. Re-select the input device.");

        var info = PortAudio.GetDeviceInfo(deviceIndex);
        if (info.maxInputChannels < channelCount)
            throw new InvalidOperationException(
                $"The {_label} input '{info.name}' only supports {info.maxInputChannels} channel(s), but {channelCount} channel(s) were requested.");

        _captureSampleRate = (int)Math.Round(info.defaultSampleRate);
        if (_captureSampleRate < 8000)
            _captureSampleRate = 48000;
        _captureChannelCount = channelCount;
        _captureRing.Configure(capacityFrames: _captureSampleRate * 30, channelCount: channelCount);

        Interlocked.Exchange(ref _overflows, 0);
        Interlocked.Exchange(ref _droppedSamples, 0);

        var attempts = BuildOpenAttempts(
            info.defaultLowInputLatency,
            info.defaultHighInputLatency,
            _captureSampleRate);
        Exception? lastError = null;
        var failed = new List<string>();
        foreach (var attempt in attempts)
        {
            var param = new StreamParameters
            {
                device = deviceIndex,
                channelCount = channelCount,
                sampleFormat = SampleFormat.Float32,
                suggestedLatency = attempt.SuggestedLatencySeconds,
                hostApiSpecificStreamInfo = IntPtr.Zero,
            };

            try
            {
                _input = new PaStream(
                    inParams: param,
                    outParams: null,
                    sampleRate: _captureSampleRate,
                    framesPerBuffer: attempt.FramesPerBuffer,
                    streamFlags: StreamFlags.ClipOff,
                    callback: OnInput,
                    userData: IntPtr.Zero);
                _input.Start();
                PortAudioRuntime.NotifyStreamOpened();
                Log.Information(
                    "{Decoder} capture started on '{Device}' (index {Index}) at {Rate} Hz, {Attempt}{Fallback}",
                    _label,
                    info.name,
                    deviceIndex,
                    _captureSampleRate,
                    DescribeOpenAttempt(attempt),
                    failed.Count == 0 ? "" : $" (after {failed.Count} rejected open(s): {string.Join("; ", failed)})");
                return;
            }
            catch (Exception ex)
            {
                lastError = ex;
                failed.Add(DescribeOpenAttempt(attempt));
                Log.Debug(
                    ex,
                    "{Decoder} capture open failed on '{Device}' with {Attempt}",
                    _label,
                    info.name,
                    failed[^1]);
                try { _input?.Dispose(); } catch { /* ignore */ }
                _input = null;
            }
        }

        throw lastError ?? new InvalidOperationException($"Could not open the {_label} input on '{info.name}'.");
    }

    /// <summary>
    /// First the generous fixed buffer (avoids ALSA overruns when this is the only client).
    /// Then the host-chosen buffer, which is what a card already opened by pass recording will accept.
    /// </summary>
    internal static IReadOnlyList<CaptureOpenAttempt> BuildOpenAttempts(
        double defaultLowInputLatency,
        double defaultHighInputLatency,
        int sampleRate)
    {
        var rate = sampleRate < 8000 ? 48000 : sampleRate;
        var generous = Math.Max(
            PositiveOrZero(defaultHighInputLatency),
            HostBuffers * FramesPerBuffer / (double)rate);
        var shared = Math.Max(PositiveOrZero(defaultLowInputLatency), MinSharedInputLatencySeconds);
        var attempts = new List<CaptureOpenAttempt>(3)
        {
            new(FramesPerBuffer, generous),
        };
        AddDistinct(attempts, new CaptureOpenAttempt(PortAudio.FramesPerBufferUnspecified, generous));
        AddDistinct(attempts, new CaptureOpenAttempt(PortAudio.FramesPerBufferUnspecified, shared));
        return attempts;
    }

    private static void AddDistinct(List<CaptureOpenAttempt> attempts, CaptureOpenAttempt candidate)
    {
        foreach (var existing in attempts)
        {
            if (existing.FramesPerBuffer == candidate.FramesPerBuffer
                && Math.Abs(existing.SuggestedLatencySeconds - candidate.SuggestedLatencySeconds) < 0.0005)
                return;
        }

        attempts.Add(candidate);
    }

    private static double PositiveOrZero(double seconds) =>
        double.IsFinite(seconds) && seconds > 0 ? seconds : 0;

    private static string DescribeOpenAttempt(CaptureOpenAttempt attempt)
    {
        var frames = attempt.FramesPerBuffer == PortAudio.FramesPerBufferUnspecified
            ? "host buffer"
            : $"{attempt.FramesPerBuffer}-frame buffer";
        return $"{frames} at {attempt.SuggestedLatencySeconds * 1000:0} ms";
    }

    private StreamCallbackResult OnInput(
        IntPtr input,
        IntPtr output,
        uint frameCount,
        ref StreamCallbackTimeInfo timeInfo,
        StreamCallbackFlags statusFlags,
        IntPtr userData)
    {
        if ((statusFlags & StreamCallbackFlags.InputOverflow) != 0)
            Interlocked.Increment(ref _overflows);
        if (input == IntPtr.Zero)
            return StreamCallbackResult.Continue;

        unsafe
        {
            var channels = _captureChannelCount;
            var totalSamples = checked((int)frameCount * channels);
            var span = new ReadOnlySpan<float>(input.ToPointer(), totalSamples);
            var peak = Volatile.Read(ref _peak);
            for (var i = 0; i < totalSamples; i++)
            {
                var abs = Math.Abs(span[i]);
                if (abs > peak)
                    peak = abs;
            }

            Volatile.Write(ref _peak, peak);
            var dropped = _captureRing.Write(span);
            if (dropped > 0)
                Interlocked.Add(ref _droppedSamples, dropped);
        }

        return StreamCallbackResult.Continue;
    }

    private void StopCaptureUnlocked()
    {
        if (_input is null)
            return;

        try { _input.Stop(); } catch { /* ignore */ }
        try { _input.Dispose(); } catch { /* ignore */ }
        _input = null;
        PortAudioRuntime.NotifyStreamClosed();
    }

    private static int ResolveDeviceIndex(string? deviceId, string? deviceDisplayName, bool preferLowLatencyShared)
    {
        if (string.IsNullOrWhiteSpace(deviceId) && string.IsNullOrWhiteSpace(deviceDisplayName))
            return PortAudio.DefaultInputDevice;

        var snapshots = new List<RecordingDeviceResolver.InputDeviceSnapshot>();
        for (var i = 0; i < PortAudio.DeviceCount; i++)
        {
            var info = PortAudio.GetDeviceInfo(i);
            if (info.maxInputChannels <= 0)
                continue;
            snapshots.Add(new RecordingDeviceResolver.InputDeviceSnapshot(
                i,
                info.name ?? "",
                info.defaultLowInputLatency,
                info.maxInputChannels,
                PortAudioHostApi.GetTypeId(info.hostApi)));
        }

        return RecordingDeviceResolver.ResolveIndex(deviceId, deviceDisplayName, snapshots, preferLowLatencyShared);
    }

    public void Dispose()
    {
        lock (_gate)
            StopCaptureUnlocked();
        GC.SuppressFinalize(this);
    }
}

/// <summary>One PortAudio capture open to try, in order, until the soundcard accepts it.</summary>
internal readonly record struct CaptureOpenAttempt(uint FramesPerBuffer, double SuggestedLatencySeconds);

/// <summary>
/// Thread-safe, zero-allocation circular audio ring buffer that enqueues, reads, and trims
/// exclusively in whole multi-channel frames so stereo I/Q pairs can never split or swap channels.
/// </summary>
internal sealed class FrameAlignedAudioRing
{
    private readonly object _gate = new();
    private float[] _buffer = [];
    private int _channels = 1;
    private int _readPos;
    private int _writePos;
    private int _count;

    public void Configure(int capacityFrames, int channelCount)
    {
        var channels = Math.Clamp(channelCount, 1, 2);
        var capacityFloats = Math.Max(channels, checked(capacityFrames * channels));
        lock (_gate)
        {
            _channels = channels;
            _buffer = new float[capacityFloats];
            _readPos = 0;
            _writePos = 0;
            _count = 0;
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _readPos = 0;
            _writePos = 0;
            _count = 0;
        }
    }

    /// <summary>
    /// Appends <paramref name="samples"/> (truncated to whole frames if needed), dropping oldest whole
    /// frames atomically if the buffer would overflow. Returns the number of dropped float samples.
    /// </summary>
    public int Write(ReadOnlySpan<float> samples)
    {
        lock (_gate)
        {
            var capacity = _buffer.Length;
            var channels = _channels;
            if (capacity == 0)
                return samples.Length;

            var alignedLen = (samples.Length / channels) * channels;
            if (alignedLen == 0)
                return 0;

            var dropped = 0;
            if (alignedLen >= capacity)
            {
                // Incoming block alone fills or exceeds the buffer: keep the newest full frames.
                dropped = _count + (alignedLen - capacity);
                samples.Slice(alignedLen - capacity, capacity).CopyTo(_buffer);
                _readPos = 0;
                _writePos = 0;
                _count = capacity;
                return dropped;
            }

            var overflow = _count + alignedLen - capacity;
            if (overflow > 0)
            {
                // Round up to a whole frame boundary so I/Q pairs never split.
                var dropFloats = ((overflow + channels - 1) / channels) * channels;
                _readPos = (_readPos + dropFloats) % capacity;
                _count -= dropFloats;
                dropped = dropFloats;
            }

            var firstPart = Math.Min(alignedLen, capacity - _writePos);
            samples[..firstPart].CopyTo(_buffer.AsSpan(_writePos, firstPart));
            var remainder = alignedLen - firstPart;
            if (remainder > 0)
                samples.Slice(firstPart, remainder).CopyTo(_buffer.AsSpan(0, remainder));

            _writePos = (_writePos + alignedLen) % capacity;
            _count += alignedLen;
            return dropped;
        }
    }

    /// <summary>Reads up to the largest whole-frame count fitting in <paramref name="destination"/>.</summary>
    public int Read(Span<float> destination)
    {
        lock (_gate)
        {
            var capacity = _buffer.Length;
            var channels = _channels;
            if (capacity == 0 || _count == 0)
                return 0;

            var maxAligned = (destination.Length / channels) * channels;
            var toRead = Math.Min(_count, maxAligned);
            if (toRead <= 0)
                return 0;

            var firstPart = Math.Min(toRead, capacity - _readPos);
            _buffer.AsSpan(_readPos, firstPart).CopyTo(destination[..firstPart]);
            var remainder = toRead - firstPart;
            if (remainder > 0)
                _buffer.AsSpan(0, remainder).CopyTo(destination.Slice(firstPart, remainder));

            _readPos = (_readPos + toRead) % capacity;
            _count -= toRead;
            return toRead;
        }
    }
}
