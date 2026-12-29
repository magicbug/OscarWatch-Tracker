using OscarWatch.Core.Services;
using OscarWatch.Core.Sstv;
using OscarWatch.Recording;
using PortAudioSharp;
using Serilog;
using PaStream = PortAudioSharp.Stream;

namespace OscarWatch.Sstv;

/// <summary>Soundcard output for one SSTV transmission.</summary>
public interface ISstvTxAudio : IDisposable
{
    IReadOnlyList<AudioInputDevice> GetOutputDevices();

    /// <summary>Open the output playing silence. Returns its sample rate.</summary>
    int Open(string? deviceId, string? deviceName);

    /// <summary>Start playing. The task ends once the last sample has left the soundcard.</summary>
    Task PlayAsync(SstvEncoderStream stream, CancellationToken cancellationToken);

    /// <summary>Live output gain, 0 to 1, applied to a full-scale stream.</summary>
    float Gain { get; set; }

    long SamplesPlayed { get; }

    /// <summary>Silence the output at once. Safe from any thread.</summary>
    void Silence();

    void Close();
}

/// <summary>
/// PortAudio output that pulls straight from the encoder in the audio callback, so a busy
/// thread pool cannot leave gaps in the picture.
/// </summary>
public sealed class SstvTxAudio : ISstvTxAudio
{
    private static readonly ILogger Log = Serilog.Log.ForContext<SstvTxAudio>();
    private const double Latency = 0.1;

    private readonly object _gate = new();
    private PaStream? _output;
    private int _channels = 1;
    private float[] _scratch = new float[4096];
    private Playback? _playback;
    private float _gain = 0.35f;
    private long _played;
    private int _underflows;

    private sealed class Playback(SstvEncoderStream stream)
    {
        public SstvEncoderStream Stream { get; } = stream;
        public TaskCompletionSource Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    public float Gain
    {
        get => Volatile.Read(ref _gain);
        set => Volatile.Write(ref _gain, Math.Clamp(value, 0, 1));
    }

    public long SamplesPlayed => Interlocked.Read(ref _played);

    public IReadOnlyList<AudioInputDevice> GetOutputDevices()
    {
        lock (_gate)
        {
            if (!PortAudioRuntime.EnsureInitialized())
                return [];
            var candidates = new List<RecordingDeviceCandidate>();
            for (var i = 0; i < PortAudio.DeviceCount; i++)
            {
                var info = PortAudio.GetDeviceInfo(i);
                if (info.maxOutputChannels > 0)
                    candidates.Add(new RecordingDeviceCandidate(i, info.name ?? $"Output {i}", info.defaultLowOutputLatency));
            }

            return RecordingDeviceListBuilder.Build(candidates);
        }
    }

    public int Open(string? deviceId, string? deviceName)
    {
        lock (_gate)
        {
            Close();
            if (!PortAudioRuntime.EnsureInitialized())
                throw new InvalidOperationException("PortAudio is not available.");
            var index = Resolve(deviceId, deviceName);
            if (index < 0)
                throw new InvalidOperationException($"Output device '{deviceName}' is not available.");

            var info = PortAudio.GetDeviceInfo(index);
            var rate = (int)Math.Round(info.defaultSampleRate);
            if (rate is < SstvEncoder.MinSampleRate or > SstvEncoder.MaxSampleRate)
                rate = 48000;
            try
            {
                OpenStream(index, rate, 1);
            }
            catch (Exception ex) when (info.maxOutputChannels >= 2)
            {
                Log.Warning("SSTV mono output failed on '{Device}'; retrying stereo. {Reason}", info.name, ex.Message);
                OpenStream(index, rate, 2);
            }

            Log.Information("SSTV transmit output on '{Device}' at {Rate} Hz, {Channels} ch", info.name, rate, _channels);
            return rate;
        }
    }

    private void OpenStream(int index, int rate, int channels)
    {
        var param = new StreamParameters
        {
            device = index,
            channelCount = channels,
            sampleFormat = SampleFormat.Float32,
            suggestedLatency = Latency,
            hostApiSpecificStreamInfo = IntPtr.Zero,
        };
        _channels = channels;
        var stream = new PaStream(null, param, rate, PortAudio.FramesPerBufferUnspecified, StreamFlags.ClipOff, OnOutput, IntPtr.Zero);
        try
        {
            stream.Start();
        }
        catch
        {
            try { stream.Dispose(); } catch { /* open failed */ }
            throw;
        }

        PortAudioRuntime.NotifyStreamOpened();
        _output = stream;
    }

    public async Task PlayAsync(SstvEncoderStream stream, CancellationToken cancellationToken)
    {
        var playback = new Playback(stream);
        Interlocked.Exchange(ref _played, 0);
        _underflows = 0;
        Volatile.Write(ref _playback, playback);
        try
        {
            await playback.Done.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            await Task.Delay(TimeSpan.FromSeconds(Latency * 2), cancellationToken).ConfigureAwait(false);
            if (_underflows > 0)
                Log.Warning("SSTV transmit output underflowed {Count} times", _underflows);
        }
        finally
        {
            Interlocked.CompareExchange(ref _playback, null, playback);
        }
    }

    public void Silence() => Interlocked.Exchange(ref _playback, null)?.Done.TrySetCanceled();

    public void Close()
    {
        Silence();
        lock (_gate)
        {
            if (_output is null)
                return;
            try { _output.Abort(); } catch { /* ignore */ }
            try { _output.Dispose(); } catch { /* ignore */ }
            _output = null;
            PortAudioRuntime.NotifyStreamClosed();
        }
    }

    public void Dispose() => Close();

    private unsafe StreamCallbackResult OnOutput(
        IntPtr input, IntPtr output, uint frameCount, ref StreamCallbackTimeInfo timeInfo,
        StreamCallbackFlags statusFlags, IntPtr userData)
    {
        if (output == IntPtr.Zero)
            return StreamCallbackResult.Complete;
        var frames = (int)frameCount;
        var channels = _channels;
        var dest = new Span<float>((void*)output, frames * channels);
        dest.Clear();
        var playback = Volatile.Read(ref _playback);
        if (playback is null)
            return StreamCallbackResult.Continue;

        try
        {
            if ((statusFlags & StreamCallbackFlags.OutputUnderflow) != 0)
                _underflows++;
            var gain = Gain;
            var done = 0;
            while (done < frames)
            {
                var n = playback.Stream.Read(_scratch.AsSpan(0, Math.Min(_scratch.Length, frames - done)));
                if (n == 0)
                    break;
                for (var i = 0; i < n; i++)
                {
                    var v = _scratch[i] * gain;
                    for (var c = 0; c < channels; c++)
                        dest[(done + i) * channels + c] = v;
                }

                done += n;
            }

            Interlocked.Add(ref _played, done);
            if (playback.Stream.IsFinished)
                playback.Done.TrySetResult();
        }
        catch (Exception ex)
        {
            dest.Clear();
            playback.Done.TrySetException(ex);
        }

        return StreamCallbackResult.Continue;
    }

    private static int Resolve(string? deviceId, string? deviceName)
    {
        if (string.IsNullOrWhiteSpace(deviceId))
            return PortAudio.DefaultOutputDevice;
        var snapshots = new List<RecordingDeviceResolver.InputDeviceSnapshot>();
        for (var i = 0; i < PortAudio.DeviceCount; i++)
        {
            var info = PortAudio.GetDeviceInfo(i);
            if (info.maxOutputChannels > 0)
            {
                snapshots.Add(new RecordingDeviceResolver.InputDeviceSnapshot(
                    i, info.name ?? "", info.defaultLowOutputLatency, info.maxOutputChannels, PortAudioHostApi.GetTypeId(info.hostApi)));
            }
        }

        return RecordingDeviceResolver.ResolveIndex(deviceId, deviceName, snapshots, preferLowLatencyShared: true);
    }
}
