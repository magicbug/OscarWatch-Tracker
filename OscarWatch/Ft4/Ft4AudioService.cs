using System.Diagnostics;
using OscarWatch.Core.Services;
using OscarWatch.Recording;
using PortAudioSharp;
using Serilog;
using PaStream = PortAudioSharp.Stream;

namespace OscarWatch.Ft4;

/// <summary>PortAudio capture + playback for the FT4 modem (separate from pass recording).</summary>
public sealed class Ft4AudioService : IDisposable
{
    private static readonly ILogger Log = Serilog.Log.ForContext<Ft4AudioService>();
    /// <summary>
    /// Shared buffer size for capture and playback (10.7 ms at 48 kHz) so macOS CoreAudio
    /// does not renegotiate the device's hardware buffer size between two streams on one USB codec.
    /// </summary>
    internal const uint PreferredFramesPerBuffer = 512;
    /// <summary>
    /// Minimum TX output latency (50 ms) so managed GC pauses do not starve CoreAudio's real-time
    /// callback (whose defaultLowOutputLatency is often 1–3 ms). Well inside FT4/FT8 DT tolerance.
    /// </summary>
    internal const double MinOutputLatencySeconds = 0.05;
    /// <summary>Cap when honouring defaultHighOutputLatency so Windows MME does not jump to ~200 ms.</summary>
    internal const double MaxPreferredOutputLatencySeconds = 0.10;
    internal const double MinInputLatencySeconds = 0.03;

    private readonly object _gate = new();
    private Ft4SampleRing _captureRing = new(48000 * 20);
    public const int MonitorSamples = 8192;
    private readonly float[] _monitorRing = new float[MonitorSamples];
    private int _monitorWrite;
    private int _monitorCount;
    private readonly object _monitorGate = new();
    private PaStream? _input;
    private PaStream? _output;
    private int _outputDeviceIndex = -1;
    private string _outputDeviceName = "";
    private int _outputChannels = 1;
    private TxBuffer? _tx;
    private float _playbackPeak;
    private long _totalOutputUnderflows;

    private sealed class TxBuffer
    {
        public TxBuffer(float[] samples) => Samples = samples;

        public float[] Samples { get; }
        public int Index;
        public int FirstToneIndex = -1;
        public long PublishedTimestamp;
        public int ToneCaptured;
        public int ToneLogged;
        public double FirstToneLeadInMs;
        public double FirstToneCallbackMs;
        public double FirstToneDacMs;
        public int OutputUnderflows;
        /// <summary>When true, playback wraps so a Tune tone stays up until stopped.</summary>
        public bool Loop;
    }
    private int _captureSampleRate = 48000;
    private int _playbackSampleRate = 48000;

    public bool IsAvailable => PortAudioRuntime.EnsureInitialized();

    private DateTime _devicePresenceCheckedUtc = DateTime.MinValue;
    private bool _devicesPresent;

    /// <summary>
    /// True when FT4 capture and playback are open. When the modem is stopped, true when
    /// PortAudio has at least one input device and one output device.
    /// </summary>
    public bool IsReady(bool sessionRunning)
    {
        if (!PortAudioRuntime.EnsureInitialized())
            return false;

        if (sessionRunning)
        {
            lock (_gate)
                return _input is not null && _output is not null;
        }

        lock (_gate)
        {
            var now = DateTime.UtcNow;
            if (now - _devicePresenceCheckedUtc < TimeSpan.FromSeconds(2) && now >= _devicePresenceCheckedUtc)
                return _devicesPresent;
        }

        var present = false;
        try
        {
            present = GetInputDevices().Count > 0 && GetOutputDevices().Count > 0;
        }
        catch
        {
            present = false;
        }

        lock (_gate)
        {
            _devicesPresent = present;
            _devicePresenceCheckedUtc = DateTime.UtcNow;
        }

        return present;
    }

    public int CaptureSampleRate => _captureSampleRate;
    public int PlaybackSampleRate => _playbackSampleRate;
    public long TotalOutputUnderflows => Interlocked.Read(ref _totalOutputUnderflows);

    internal static double SelectOutputLatency(double defaultLowOutputLatency, double defaultHighOutputLatency)
    {
        var low = double.IsFinite(defaultLowOutputLatency) && defaultLowOutputLatency > 0
            ? defaultLowOutputLatency
            : 0;
        var high = double.IsFinite(defaultHighOutputLatency) && defaultHighOutputLatency > 0
            ? Math.Min(defaultHighOutputLatency, MaxPreferredOutputLatencySeconds)
            : 0;
        return Math.Max(low, Math.Max(high, MinOutputLatencySeconds));
    }

    internal static double SelectInputLatency(double defaultLowInputLatency)
    {
        var low = double.IsFinite(defaultLowInputLatency) && defaultLowInputLatency > 0
            ? defaultLowInputLatency
            : 0;
        return Math.Max(low, MinInputLatencySeconds);
    }

    /// <summary>Recent TX playback peak (0–1), decays when idle.</summary>
    public double PlaybackPeak
    {
        get
        {
            var peak = Volatile.Read(ref _playbackPeak);
            // Soft decay so the meter falls after the burst ends.
            var next = peak * 0.92f;
            if (next < 0.01f)
                next = 0f;
            Volatile.Write(ref _playbackPeak, next);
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
            candidates.Add(new RecordingDeviceCandidate(
                i,
                info.name ?? $"Input {i}",
                info.defaultLowInputLatency));
        }

        return RecordingDeviceListBuilder.Build(candidates);
    }

    public IReadOnlyList<AudioInputDevice> GetOutputDevices()
    {
        if (!PortAudioRuntime.EnsureInitialized())
            return [];

        var candidates = new List<RecordingDeviceCandidate>();
        for (var i = 0; i < PortAudio.DeviceCount; i++)
        {
            var info = PortAudio.GetDeviceInfo(i);
            if (info.maxOutputChannels <= 0)
                continue;
            candidates.Add(new RecordingDeviceCandidate(
                i,
                info.name ?? $"Output {i}",
                info.defaultLowOutputLatency));
        }

        return RecordingDeviceListBuilder.Build(candidates);
    }

    public void StartCapture(string? deviceId, string? deviceDisplayName = null)
    {
        lock (_gate)
        {
            if (!PortAudioRuntime.EnsureInitialized())
                throw new InvalidOperationException("PortAudio is not available.");

            StopCaptureUnlocked();
            _captureRing.Clear();

            try
            {
                OpenCaptureWithFallback(deviceId, deviceDisplayName);
            }
            catch (Exception ex) when (TryRefreshAndReopenCapture(deviceId, deviceDisplayName, ex))
            {
            }
        }
    }

    private void OpenCaptureWithFallback(string? deviceId, string? deviceDisplayName)
    {
        try
        {
            OpenCaptureUnlocked(deviceId, deviceDisplayName, preferLowLatencyShared: true);
        }
        catch (Exception ex)
        {
            var lowLatency = ResolveDeviceIndex(deviceId, deviceDisplayName, input: true, preferLowLatencyShared: true);
            var shared = ResolveDeviceIndex(deviceId, deviceDisplayName, input: true, preferLowLatencyShared: false);
            if (shared < 0 || shared == lowLatency)
                throw;

            Log.Warning(ex, "FT4 low-latency capture open failed; retrying the shareable device");
            StopCaptureUnlocked();
            OpenCaptureUnlocked(deviceId, deviceDisplayName, preferLowLatencyShared: false);
        }
    }

    private bool TryRefreshAndReopenCapture(string? deviceId, string? deviceDisplayName, Exception firstError)
    {
        StopCaptureUnlocked();
        if (!PortAudioRuntime.TryRefreshHost())
            throw firstError;

        Log.Information("FT4 retrying capture after refreshing the PortAudio host");
        OpenCaptureWithFallback(deviceId, deviceDisplayName);
        return true;
    }

    private void OpenCaptureUnlocked(string? deviceId, string? deviceDisplayName, bool preferLowLatencyShared)
    {
        var deviceIndex = ResolveDeviceIndex(deviceId, deviceDisplayName, input: true, preferLowLatencyShared);
        if (deviceIndex < 0)
        {
            throw new InvalidOperationException(
                "FT4 input soundcard is no longer available. " +
                "Open FT4 Settings, click Refresh, and re-select the input device.");
        }

        var info = PortAudio.GetDeviceInfo(deviceIndex);
        _captureSampleRate = (int)Math.Round(info.defaultSampleRate);
        if (_captureSampleRate < 8000)
            _captureSampleRate = 48000;

        var ringCapacity = _captureSampleRate * 20;
        if (_captureRing.Capacity != ringCapacity)
            _captureRing = new Ft4SampleRing(ringCapacity);
        else
            _captureRing.Clear();

        var param = new StreamParameters
        {
            device = deviceIndex,
            channelCount = 1,
            sampleFormat = SampleFormat.Float32,
            suggestedLatency = SelectInputLatency(info.defaultLowInputLatency),
            hostApiSpecificStreamInfo = IntPtr.Zero
        };

        var framesPerBuffer = PreferredFramesPerBuffer;
        try
        {
            _input = OpenStreamWithFrameFallback(
                inParams: param,
                outParams: null,
                sampleRate: _captureSampleRate,
                preferredFrames: PreferredFramesPerBuffer,
                callback: OnInput,
                out framesPerBuffer);
            _input.Start();
            PortAudioRuntime.NotifyStreamOpened();
        }
        catch
        {
            try { _input?.Dispose(); } catch { /* ignore */ }
            _input = null;
            throw;
        }

        Log.Information(
            "FT4 capture started on '{Device}' (index {Index}) at {Rate} Hz, latency asked {LatencyMs:0} ms, buffer {Frames} frames",
            info.name,
            deviceIndex,
            _captureSampleRate,
            param.suggestedLatency * 1000,
            framesPerBuffer);
    }

    public void StopCapture()
    {
        lock (_gate)
            StopCaptureUnlocked();
    }

    public int ReadCaptureSamples(Span<float> destination) => _captureRing.Read(destination);

    /// <summary>Copy the most recent monitor samples without consuming the decode queue.</summary>
    public int CopyMonitorSamples(Span<float> destination)
    {
        lock (_monitorGate)
        {
            var n = Math.Min(destination.Length, _monitorCount);
            if (n == 0)
                return 0;

            var start = (_monitorWrite - n + _monitorRing.Length) % _monitorRing.Length;
            for (var i = 0; i < n; i++)
                destination[i] = _monitorRing[(start + i) % _monitorRing.Length];
            return n;
        }
    }

    /// <summary>
    /// Open the TX output and leave it running with silence. Called when the modem starts
    /// so the soundcard is already awake at the next slot boundary.
    /// </summary>
    public void StartOutput(string? deviceId, string? deviceDisplayName = null)
    {
        lock (_gate)
        {
            if (!PortAudioRuntime.EnsureInitialized())
                return;

            try
            {
                EnsureOutputUnlocked(deviceId, deviceDisplayName);
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "FT4 output open failed");
            }
        }
    }

    /// <summary>
    /// Open (or confirm) the output and report its sample rate, so a burst can be synthesised
    /// at that rate and handed to <see cref="TryPlayPrepared"/> without resampling.
    /// </summary>
    public bool TryGetOutputSampleRate(string? deviceId, string? deviceDisplayName, out int sampleRate)
    {
        sampleRate = 0;
        lock (_gate)
        {
            try
            {
                if (!PortAudioRuntime.EnsureInitialized())
                    return false;

                EnsureOutputUnlocked(deviceId, deviceDisplayName);
                sampleRate = _playbackSampleRate;
                return true;
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "FT4 output open for TX prepare failed");
                return false;
            }
        }
    }

    /// <summary>Linear output gain for the operator's TX level setting.</summary>
    public static float OutputGain(double level) => (float)Math.Clamp(level, 0.01, 1.0);

    public void PlayPcm(
        float[] samples12k,
        double level,
        string? deviceId,
        string? deviceDisplayName = null,
        int startSample12k = 0)
    {
        lock (_gate)
        {
            if (!PortAudioRuntime.EnsureInitialized())
                throw new InvalidOperationException("PortAudio is not available.");

            EnsureOutputUnlocked(deviceId, deviceDisplayName);
            var scaled = ScaleForOutput(samples12k, level);
            var start = startSample12k <= 0
                ? 0
                : (int)Math.Round(startSample12k * (_playbackSampleRate / 12000.0));
            if (start >= scaled.Length)
                return;

            PublishPlayback(scaled, loop: false, start);
        }
    }

    /// <summary>
    /// Continuous sine at <paramref name="hz"/> for WSJT-X-style Tune.
    /// Stays up until <see cref="StopPlayback"/> (or a later one-shot burst replaces it).
    /// </summary>
    public void StartContinuousTone(
        double hz,
        double level,
        string? deviceId,
        string? deviceDisplayName = null)
    {
        if (!double.IsFinite(hz))
            hz = 1500;
        hz = Math.Clamp(hz, 200, 3000);

        lock (_gate)
        {
            if (!PortAudioRuntime.EnsureInitialized())
                throw new InvalidOperationException("PortAudio is not available.");

            EnsureOutputUnlocked(deviceId, deviceDisplayName);
            var rate = _playbackSampleRate;
            if (rate < 8000)
                rate = 48000;

            // One second of tone; the output callback wraps Index while Loop is set.
            var samples = new float[rate];
            var gain = (float)Math.Clamp(level, 0.01, 1.0);
            var omega = 2.0 * Math.PI * hz / rate;
            for (var i = 0; i < samples.Length; i++)
                samples[i] = (float)(gain * Math.Sin(omega * i));

            PublishPlayback(samples, loop: true);
        }
    }

    /// <summary>Start a buffer already at the output sample rate. Returns false if the stream is not at that rate.</summary>
    public bool TryPlayPrepared(float[] devicePcm, int sampleRate, int startSample = 0)
    {
        lock (_gate)
        {
            if (_output is null || _playbackSampleRate != sampleRate || devicePcm.Length == 0)
                return false;

            if (startSample < 0)
                startSample = 0;
            if (startSample >= devicePcm.Length)
                return false;

            PublishPlayback(devicePcm, loop: false, startSample);
            return true;
        }
    }

    private float[] ScaleForOutput(float[] samples12k, double level)
    {
        var scaled = Resample(samples12k, 12000, _playbackSampleRate);
        var gain = OutputGain(level);
        for (var i = 0; i < scaled.Length; i++)
            scaled[i] *= gain;
        return scaled;
    }

    private void PublishPlayback(float[] devicePcm, bool loop, int startSample = 0)
    {
        var firstTone = devicePcm.Length;
        for (var i = 0; i < devicePcm.Length; i++)
        {
            if (Math.Abs(devicePcm[i]) >= 0.02f)
            {
                firstTone = i;
                break;
            }
        }

        if (startSample < 0)
            startSample = 0;

        FlushTxDiagnosticsUnlocked(Volatile.Read(ref _tx));
        Volatile.Write(ref _playbackPeak, 0f);
        // The callback only advances Index, so swapping the reference is the handoff.
        // A late start sets Index so the rest of the burst stays on the period clock.
        Volatile.Write(ref _tx, new TxBuffer(devicePcm)
        {
            Index = loop ? 0 : startSample,
            FirstToneIndex = firstTone,
            PublishedTimestamp = Stopwatch.GetTimestamp(),
            Loop = loop
        });
    }

    /// <summary>
    /// Emit any first-tone timing or output-underflow diagnostics captured by the real-time
    /// audio callback. Safe to call from any non-audio thread while a burst is playing or done.
    /// </summary>
    public void FlushTxDiagnostics() => FlushTxDiagnosticsUnlocked(Volatile.Read(ref _tx));

    private void FlushTxDiagnosticsUnlocked(TxBuffer? tx)
    {
        if (tx is null)
            return;

        if (Volatile.Read(ref tx.ToneCaptured) == 1
            && Interlocked.CompareExchange(ref tx.ToneLogged, 1, 0) == 0)
        {
            Log.Information(
                "FT4 first tone sample: lead-in {LeadInMs:0} ms, callback {CallbackMs:0} ms after playback start, soundcard holds it {DacMs:0} ms",
                tx.FirstToneLeadInMs,
                tx.FirstToneCallbackMs,
                tx.FirstToneDacMs);
        }

        var underflows = Interlocked.Exchange(ref tx.OutputUnderflows, 0);
        if (underflows > 0)
        {
            Log.Warning(
                "FT4 TX audio output underflowed {Count} time(s) on '{Device}' ({Rate} Hz)",
                underflows,
                _outputDeviceName,
                _playbackSampleRate);
        }
    }

    public bool IsPlaying
    {
        get
        {
            var tx = Volatile.Read(ref _tx);
            if (tx is null)
                return false;
            if (tx.Loop)
                return true;
            return tx.Index < tx.Samples.Length;
        }
    }

    /// <summary>Drop the current burst. The output stream stays open so the next slot does not cold-start.</summary>
    public void StopPlayback()
    {
        lock (_gate)
            SilencePlaybackUnlocked();
    }

    public void StopOutput()
    {
        lock (_gate)
            StopOutputUnlocked();
    }

    private StreamCallbackResult OnInput(
        IntPtr input,
        IntPtr output,
        uint frameCount,
        ref StreamCallbackTimeInfo timeInfo,
        StreamCallbackFlags statusFlags,
        IntPtr userData)
    {
        if (input == IntPtr.Zero)
            return StreamCallbackResult.Continue;

        unsafe
        {
            var samples = new ReadOnlySpan<float>(input.ToPointer(), (int)frameCount);
            _captureRing.Write(samples);

            lock (_monitorGate)
            {
                var ring = _monitorRing;
                var n = samples.Length;
                if (n >= ring.Length)
                {
                    samples.Slice(n - ring.Length).CopyTo(ring);
                    _monitorWrite = 0;
                    _monitorCount = ring.Length;
                }
                else
                {
                    var first = Math.Min(n, ring.Length - _monitorWrite);
                    samples.Slice(0, first).CopyTo(ring.AsSpan(_monitorWrite, first));
                    if (n > first)
                        samples.Slice(first, n - first).CopyTo(ring.AsSpan(0, n - first));
                    _monitorWrite = (_monitorWrite + n) % ring.Length;
                    _monitorCount = Math.Min(_monitorCount + n, ring.Length);
                }
            }
        }

        return StreamCallbackResult.Continue;
    }

    private StreamCallbackResult OnOutput(
        IntPtr input,
        IntPtr output,
        uint frameCount,
        ref StreamCallbackTimeInfo timeInfo,
        StreamCallbackFlags statusFlags,
        IntPtr userData)
    {
        if (output == IntPtr.Zero)
            return StreamCallbackResult.Complete;

        unsafe
        {
            var ptr = (float*)output.ToPointer();
            var channels = _outputChannels;
            if (channels < 1)
                channels = 1;
            var tx = Volatile.Read(ref _tx);

            if ((statusFlags & StreamCallbackFlags.OutputUnderflow) != 0)
            {
                Interlocked.Increment(ref _totalOutputUnderflows);
                if (tx is not null && (tx.Loop || tx.Index < tx.Samples.Length))
                    Interlocked.Increment(ref tx.OutputUnderflows);
            }

            for (var frame = 0; frame < frameCount; frame++)
            {
                var sample = 0f;
                if (tx is not null)
                {
                    var i = tx.Index;
                    if (i >= tx.Samples.Length)
                    {
                        if (tx.Loop && tx.Samples.Length > 0)
                        {
                            i = 0;
                            tx.Index = 0;
                        }
                    }

                    if (i < tx.Samples.Length)
                    {
                        sample = tx.Samples[i];
                        tx.Index = i + 1;
                        if (i == tx.FirstToneIndex && Volatile.Read(ref tx.ToneCaptured) == 0)
                        {
                            tx.FirstToneCallbackMs = Stopwatch.GetElapsedTime(tx.PublishedTimestamp).TotalMilliseconds;
                            tx.FirstToneLeadInMs = _playbackSampleRate > 0
                                ? i * 1000.0 / _playbackSampleRate
                                : 0;
                            tx.FirstToneDacMs = (timeInfo.outputBufferDacTime - timeInfo.currentTime) * 1000.0;
                            Volatile.Write(ref tx.ToneCaptured, 1);
                        }
                    }
                }

                var dest = frame * channels;
                for (var c = 0; c < channels; c++)
                    ptr[dest + c] = sample;

                var abs = Math.Abs(sample);
                if (abs > _playbackPeak)
                    _playbackPeak = abs;
            }
        }

        // Keep the stream running. Closing it at the end of each burst makes the
        // next transmit wait while the soundcard wakes up.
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

    private void SilencePlaybackUnlocked()
    {
        var previous = Interlocked.Exchange(ref _tx, null);
        FlushTxDiagnosticsUnlocked(previous);
        Volatile.Write(ref _playbackPeak, 0f);
    }

    private void EnsureOutputUnlocked(string? deviceId, string? deviceDisplayName)
    {
        var deviceIndex = ResolveDeviceIndex(deviceId, deviceDisplayName, input: false);
        if (deviceIndex < 0)
        {
            throw new InvalidOperationException(
                "FT4 output soundcard is no longer available. " +
                "Open FT4 Settings, click Refresh, and re-select the output device.");
        }

        if (_output is not null && _outputDeviceIndex == deviceIndex)
            return;

        StopOutputUnlocked();

        var info = PortAudio.GetDeviceInfo(deviceIndex);
        _playbackSampleRate = (int)Math.Round(info.defaultSampleRate);
        if (_playbackSampleRate < 8000)
            _playbackSampleRate = 48000;

        try
        {
            TryOpenOutputUnlocked(deviceIndex, info);
        }
        catch (Exception ex)
        {
            var shared = ResolveDeviceIndex(deviceId, deviceDisplayName, input: false, preferLowLatencyShared: false);
            if (shared < 0 || shared == deviceIndex)
                throw;

            Log.Warning(ex, "FT4 low-latency output open failed; retrying the shareable device");
            StopOutputUnlocked();
            var sharedInfo = PortAudio.GetDeviceInfo(shared);
            _playbackSampleRate = (int)Math.Round(sharedInfo.defaultSampleRate);
            if (_playbackSampleRate < 8000)
                _playbackSampleRate = 48000;
            TryOpenOutputUnlocked(shared, sharedInfo);
        }
    }

    private void TryOpenOutputUnlocked(int deviceIndex, DeviceInfo info)
    {
        try
        {
            OpenOutputUnlocked(deviceIndex, info, channels: 1);
        }
        catch (Exception ex) when (info.maxOutputChannels >= 2)
        {
            Log.Warning(ex, "FT4 mono output open failed; retrying stereo");
            OpenOutputUnlocked(deviceIndex, info, channels: 2);
        }
    }

    private void OpenOutputUnlocked(int deviceIndex, DeviceInfo info, int channels)
    {
        var suggestedLatency = SelectOutputLatency(info.defaultLowOutputLatency, info.defaultHighOutputLatency);
        var param = new StreamParameters
        {
            device = deviceIndex,
            channelCount = channels,
            sampleFormat = SampleFormat.Float32,
            suggestedLatency = suggestedLatency,
            hostApiSpecificStreamInfo = IntPtr.Zero
        };

        PaStream? stream = null;
        uint framesPerBuffer;
        try
        {
            stream = OpenStreamWithFrameFallback(
                inParams: null,
                outParams: param,
                sampleRate: _playbackSampleRate,
                preferredFrames: PreferredFramesPerBuffer,
                callback: OnOutput,
                out framesPerBuffer);
            stream.Start();
            PortAudioRuntime.NotifyStreamOpened();
            _output = stream;
            _outputChannels = channels;
            _outputDeviceIndex = deviceIndex;
            _outputDeviceName = info.name ?? $"Output {deviceIndex}";
            stream = null;
        }
        finally
        {
            if (stream is not null)
            {
                try { stream.Dispose(); } catch { /* open failed */ }
            }
        }

        Log.Information(
            "FT4 output open on '{Device}' index {Index} hostApi {HostApi} type {HostApiType} at {Rate} Hz, {Channels} ch, latency asked {LatencyMs:0} ms (device low {LowLatencyMs:0.0} ms, high {HighLatencyMs:0.0} ms), buffer {Frames} frames",
            info.name,
            deviceIndex,
            info.hostApi,
            PortAudioHostApi.GetTypeId(info.hostApi),
            _playbackSampleRate,
            channels,
            suggestedLatency * 1000,
            info.defaultLowOutputLatency * 1000,
            info.defaultHighOutputLatency * 1000,
            framesPerBuffer);
    }

    private static PaStream OpenStreamWithFrameFallback(
        StreamParameters? inParams,
        StreamParameters? outParams,
        int sampleRate,
        uint preferredFrames,
        PaStream.Callback callback,
        out uint actualFrames)
    {
        try
        {
            var stream = new PaStream(
                inParams: inParams,
                outParams: outParams,
                sampleRate: sampleRate,
                framesPerBuffer: preferredFrames,
                streamFlags: StreamFlags.ClipOff,
                callback: callback,
                userData: IntPtr.Zero);
            actualFrames = preferredFrames;
            return stream;
        }
        catch (Exception ex) when (preferredFrames != PortAudio.FramesPerBufferUnspecified)
        {
            Log.Debug(
                ex,
                "FT4 PortAudio stream open with {Frames} frames/buffer failed; retrying unspecified",
                preferredFrames);
            var stream = new PaStream(
                inParams: inParams,
                outParams: outParams,
                sampleRate: sampleRate,
                framesPerBuffer: PortAudio.FramesPerBufferUnspecified,
                streamFlags: StreamFlags.ClipOff,
                callback: callback,
                userData: IntPtr.Zero);
            actualFrames = PortAudio.FramesPerBufferUnspecified;
            return stream;
        }
    }

    private void StopOutputUnlocked()
    {
        SilencePlaybackUnlocked();
        if (_output is null)
            return;

        try { _output.Stop(); } catch { /* ignore */ }
        try { _output.Dispose(); } catch { /* ignore */ }
        _output = null;
        _outputDeviceIndex = -1;
        _outputDeviceName = "";
        _outputChannels = 1;
        PortAudioRuntime.NotifyStreamClosed();
    }

    private static int ResolveDeviceIndex(
        string? deviceId,
        string? deviceDisplayName,
        bool input,
        bool preferLowLatencyShared = true)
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
            var latency = input ? info.defaultLowInputLatency : info.defaultLowOutputLatency;
            snapshots.Add(new RecordingDeviceResolver.InputDeviceSnapshot(
                i,
                info.name ?? "",
                latency,
                channels,
                PortAudioHostApi.GetTypeId(info.hostApi)));
        }

        // WASAPI when it is available: shared with other apps, and much faster to start
        // than the MME/DirectSound copy the pass-recording list prefers.
        return RecordingDeviceResolver.ResolveIndex(
            deviceId,
            deviceDisplayName,
            snapshots,
            preferLowLatencyShared);
    }

    private static float[] Resample(float[] input, int inRate, int outRate)
    {
        if (inRate == outRate)
            return (float[])input.Clone();

        var outLen = (int)((long)input.Length * outRate / inRate);
        var output = new float[outLen];
        for (var i = 0; i < outLen; i++)
        {
            var srcPos = i * (double)inRate / outRate;
            var i0 = (int)srcPos;
            var i1 = Math.Min(i0 + 1, input.Length - 1);
            var frac = srcPos - i0;
            output[i] = (float)(input[i0] * (1 - frac) + input[i1] * frac);
        }

        return output;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            StopCaptureUnlocked();
            StopOutputUnlocked();
        }
    }
}
