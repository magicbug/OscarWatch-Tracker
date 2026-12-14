using System.Net;
using System.Net.Sockets;
using OscarWatch.Core.Ssdv;
using OscarWatch.Core.Sstv;
using Serilog;

namespace OscarWatch.Ssdv;

/// <summary>Snapshot pushed to the SSDV window whenever an image session updates.</summary>
public sealed record SsdvSessionSnapshot(
    SsdvImageKey Key,
    SsdvImageStats Stats,
    byte[] JpegBytes,
    DateTime LastPacketUtc,
    string? Satellite,
    string? SavedImagePath,
    string? SavedPacketsPath);

/// <summary>Live status of the SSDV receiver worker.</summary>
public sealed record SsdvReceiverStatus(
    bool IsRunning,
    SsdvProfileId ActiveProfile,
    bool IsUdpListening,
    int UdpPort,
    bool IsAudioCapturing,
    bool IsModemLocked,
    double CarrierOffsetHz,
    int TotalValidPackets,
    int TotalRsCorrectedBytes,
    int TotalErasureRecovered,
    string? LastError);

/// <summary>
/// Runs SSDV reception on background tasks: optional UDP raw-packet listener (for gr-satellites,
/// SatDump, LoRa gateways), PortAudio live capture into the selected RF pipeline, and offline
/// <c>.ssdv</c>/<c>.bin</c>/WAV decoding.
/// </summary>
public sealed class SsdvReceiverService : IDisposable
{
    private static readonly ILogger Log = Serilog.Log.ForContext<SsdvReceiverService>();
    private static readonly TimeSpan PreviewThrottle = TimeSpan.FromMilliseconds(200);

    private readonly SsdvAudioService _audio;
    private readonly Func<SsdvProfileId, ISsdvAudioPipeline?> _pipelineFactory;
    private readonly object _gate = new();
    private readonly SsdvSessionManager _sessions = new();
    private readonly Dictionary<SsdvImageKey, (string? ImagePath, string? PacketsPath)> _savedPaths = new();
    private readonly Dictionary<SsdvImageKey, RawJpegState> _rawJpegSessions = new();
    private byte _nextRawJpegImageId;
    private int _rawJpegUpdateCount;

    private CancellationTokenSource? _cts;
    private Task? _udpTask;
    private Task? _audioTask;
    private ISsdvAudioPipeline? _activePipeline;
    private SsdvSettings _activeSettings = new();
    private SsdvProfileId _activeProfile = SsdvProfileId.PacketStreamOnly;
    private bool _isUdpListening;
    private bool _isAudioCapturing;
    private string? _lastError;
    private DateTime _lastPreviewEmitUtc = DateTime.MinValue;

    public SsdvReceiverService(
        SsdvAudioService audio,
        Func<SsdvProfileId, ISsdvAudioPipeline?>? pipelineFactory = null)
    {
        _audio = audio;
        _pipelineFactory = pipelineFactory ?? SsdvPipelineFactory.Create;
    }

    public SsdvAudioService Audio => _audio;

    public Func<string?>? SatelliteNameProvider { get; set; }

    public bool IsRunning
    {
        get
        {
            lock (_gate)
                return _cts is not null && !_cts.IsCancellationRequested;
        }
    }

    public event Action<SsdvSessionSnapshot>? SessionUpdated;
    public event Action<SsdvReceiverStatus>? StatusChanged;

    public SsdvReceiverStatus GetStatus()
    {
        lock (_gate)
            return BuildStatusUnlocked();
    }

    public void Start(SsdvSettings settings, SsdvProfileId resolvedProfile)
    {
        ArgumentNullException.ThrowIfNull(settings);

        Stop();

        var cts = new CancellationTokenSource();
        lock (_gate)
        {
            _cts = cts;
            _activeSettings = settings;
            _activeProfile = resolvedProfile;
            _lastError = null;
            _isUdpListening = false;
            _isAudioCapturing = false;
            _activePipeline = _pipelineFactory(resolvedProfile);
        }

        if (settings.UdpListenEnabled)
        {
            var port = SsdvSettings.ClampUdpPort(settings.UdpListenPort);
            _udpTask = Task.Run(() => RunUdpListenerAsync(port, cts.Token), cts.Token);
        }

        if (_activePipeline is not null && _audio.IsAvailable)
        {
            try
            {
                var channels = settings.InputChannelMode == SsdvInputChannelMode.StereoIq
                    || _activePipeline.RequiresComplexIq
                    ? 2
                    : 1;
                _audio.StartCapture(settings.InputDeviceId, settings.InputDeviceDisplayName, channels);
                lock (_gate)
                    _isAudioCapturing = true;
                _audioTask = Task.Run(() => RunAudioLoopAsync(_activePipeline, cts.Token), cts.Token);
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "SSDV audio capture failed to start");
                lock (_gate)
                    _lastError = ex.Message;
            }
        }

        RaiseStatusChanged();
    }

    public void Stop()
    {
        CancellationTokenSource? cts;
        Task? udpTask;
        Task? audioTask;

        lock (_gate)
        {
            cts = _cts;
            _cts = null;
            udpTask = _udpTask;
            _udpTask = null;
            audioTask = _audioTask;
            _audioTask = null;
            _isUdpListening = false;
            _isAudioCapturing = false;
            _activePipeline = null;
        }

        if (cts is not null)
        {
            try { cts.Cancel(); } catch { /* ignore */ }
            _audio.StopCapture();
            try { udpTask?.Wait(TimeSpan.FromSeconds(1)); } catch { /* ignore */ }
            try { audioTask?.Wait(TimeSpan.FromSeconds(1)); } catch { /* ignore */ }
            cts.Dispose();
        }

        RaiseStatusChanged();
    }

    /// <summary>Imports a raw <c>.ssdv</c> or <c>.bin</c> packet file into the active sessions.</summary>
    public int ImportPacketFile(string filePath, SsdvSettings settings)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentNullException.ThrowIfNull(settings);

        var bytes = File.ReadAllBytes(filePath);
        return IngestPacketBytes(bytes, settings, forceEmit: true);
    }

    /// <summary>Decodes a mono audio or stereo I/Q WAV recording using the RF demodulator pipeline for <paramref name="profile"/>.</summary>
    public int DecodeWavFile(string filePath, SsdvProfileId profile, SsdvSettings settings)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentNullException.ThrowIfNull(settings);

        var pipeline = _pipelineFactory(profile);
        if (pipeline is null)
            throw new InvalidOperationException($"No built-in RF demodulator is available for profile '{profile}'.");

        var wav = SsdvWavReader.Read(filePath);
        var added = 0;
        var rawJpegUpdates = 0;
        SsdvImageKey? wavRawKey = null;

        void HandlePacket(SsdvPacket packet)
        {
            if (IngestParsedPacket(packet, settings, forceEmit: false))
                added++;
        }

        void HandleRawJpeg(byte[] jpegBytes)
        {
            wavRawKey = IngestRawJpeg(jpegBytes, wavRawKey, settings, forceEmit: false);
            if (wavRawKey.HasValue)
                rawJpegUpdates++;
        }

        if (wav.Channels == 2)
        {
            const int chunkFloats = 8192; // 4096 complex I/Q pairs
            for (var offset = 0; offset < wav.Samples.Length; offset += chunkFloats)
            {
                var len = Math.Min(chunkFloats, wav.Samples.Length - offset);
                len &= ~1; // keep even I/Q pair length
                if (len <= 0)
                    break;
                pipeline.ProcessComplexIq(
                    wav.Samples.AsSpan(offset, len),
                    wav.SampleRate,
                    HandlePacket,
                    HandleRawJpeg);
            }

            // Flush trailing silence so resampler/cluster delay lines emit the final frame.
            var flushPairs = Math.Clamp(wav.SampleRate / 20, 256, 8192);
            pipeline.ProcessComplexIq(new float[flushPairs * 2], wav.SampleRate, HandlePacket, HandleRawJpeg);
        }
        else
        {
            const int chunkSize = 4096;
            for (var offset = 0; offset < wav.Samples.Length; offset += chunkSize)
            {
                var len = Math.Min(chunkSize, wav.Samples.Length - offset);
                pipeline.ProcessMono(
                    wav.Samples.AsSpan(offset, len),
                    wav.SampleRate,
                    HandlePacket,
                    HandleRawJpeg);
            }

            var flushSamples = Math.Clamp(wav.SampleRate / 20, 256, 8192);
            pipeline.ProcessMono(new float[flushSamples], wav.SampleRate, HandlePacket, HandleRawJpeg);
        }

        // Flush final preview for all sessions touched.
        EmitAllSessions(settings);
        if (wavRawKey.HasValue)
            EmitAndPersistRawJpeg(wavRawKey.Value, settings, forceEmit: true);
        RaiseStatusChanged();
        return added + rawJpegUpdates;
    }

    /// <summary>Ingests raw SSDV packet bytes (e.g. from UDP or file) and updates active sessions.</summary>
    public int IngestPacketBytes(ReadOnlySpan<byte> bytes, SsdvSettings settings, bool forceEmit = false)
    {
        IReadOnlyList<SsdvImageKey> changedKeys;
        lock (_gate)
        {
            _activeSettings = settings;
            changedKeys = _sessions.IngestRawBytes(bytes, DateTime.UtcNow);
        }

        if (changedKeys.Count == 0)
            return 0;

        foreach (var key in changedKeys)
            EmitAndPersistSession(key, settings, forceEmit);

        RaiseStatusChanged();
        return changedKeys.Count;
    }

    public SsdvSessionSnapshot? SaveSessionToFolder(SsdvImageKey key, SsdvSettings settings)
    {
        SsdvImageSession? session;
        RawJpegState? rawState = null;
        lock (_gate)
        {
            if (!_sessions.TryGetSession(key, out session))
                _rawJpegSessions.TryGetValue(key, out rawState);
        }

        if (session is null && rawState is not null)
            return SaveRawJpegToFolder(key, rawState, settings);

        if (session is null)
            return null;

        var jpeg = session.ReconstructJpeg();
        if (jpeg.Length == 0)
            return null;

        var dir = SsdvPaths.ResolveDirectory(settings.OutputFolder).Path;
        var satellite = SatelliteNameProvider?.Invoke();
        var stem = SsdvPaths.PictureStem(session.FirstPacketUtc, satellite, key.Callsign, key.ImageId);

        string imagePath;
        string? packetsPath = null;
        lock (_gate)
        {
            if (_savedPaths.TryGetValue(key, out var existing) && existing.ImagePath is not null)
            {
                imagePath = existing.ImagePath;
                packetsPath = existing.PacketsPath;
            }
            else
            {
                imagePath = SsdvPaths.UniqueFilePath(dir, stem, ".jpg");
                if (settings.SaveRawPackets)
                    packetsPath = Path.ChangeExtension(imagePath, ".ssdv");
            }
        }

        File.WriteAllBytes(imagePath, jpeg);
        if (packetsPath is not null)
            File.WriteAllBytes(packetsPath, session.ExportRawPackets());

        lock (_gate)
            _savedPaths[key] = (imagePath, packetsPath);

        var snapshot = new SsdvSessionSnapshot(
            key,
            session.GetStats(),
            jpeg,
            session.LastPacketUtc,
            satellite,
            imagePath,
            packetsPath);

        SessionUpdated?.Invoke(snapshot);
        return snapshot;
    }

    public void ClearSessions()
    {
        lock (_gate)
        {
            _sessions.Clear();
            _savedPaths.Clear();
            _rawJpegSessions.Clear();
            _rawJpegUpdateCount = 0;
        }

        RaiseStatusChanged();
    }

    public void Dispose()
    {
        Stop();
    }

    private bool IngestParsedPacket(SsdvPacket packet, SsdvSettings settings, bool forceEmit)
    {
        SsdvImageKey? changedKey;
        lock (_gate)
        {
            _activeSettings = settings;
            changedKey = _sessions.IngestPacket(packet, DateTime.UtcNow);
        }

        if (changedKey is null)
            return false;

        EmitAndPersistSession(changedKey.Value, settings, forceEmit);
        return true;
    }

    private void EmitAllSessions(SsdvSettings settings)
    {
        SsdvImageKey[] keys;
        lock (_gate)
            keys = _sessions.Sessions.Select(s => s.Key).ToArray();

        foreach (var key in keys)
            EmitAndPersistSession(key, settings, forceEmit: true);
    }

    private void EmitAndPersistSession(SsdvImageKey key, SsdvSettings settings, bool forceEmit)
    {
        SsdvImageSession? session;
        bool shouldEmit;
        lock (_gate)
        {
            if (!_sessions.TryGetSession(key, out session) || session is null)
                return;

            var now = DateTime.UtcNow;
            shouldEmit = forceEmit || session.IsComplete || (now - _lastPreviewEmitUtc) >= PreviewThrottle;
            if (shouldEmit)
                _lastPreviewEmitUtc = now;
        }

        if (!shouldEmit)
            return;

        if (settings.AutoSaveImages)
        {
            SaveSessionToFolder(key, settings);
            return;
        }

        var jpeg = session.ReconstructJpeg();
        if (jpeg.Length == 0)
            return;

        string? imagePath = null;
        string? packetsPath = null;
        lock (_gate)
        {
            if (_savedPaths.TryGetValue(key, out var existing))
            {
                imagePath = existing.ImagePath;
                packetsPath = existing.PacketsPath;
            }
        }

        var snapshot = new SsdvSessionSnapshot(
            key,
            session.GetStats(),
            jpeg,
            session.LastPacketUtc,
            SatelliteNameProvider?.Invoke(),
            imagePath,
            packetsPath);

        SessionUpdated?.Invoke(snapshot);
    }

    private async Task RunUdpListenerAsync(int port, CancellationToken ct)
    {
        UdpClient? client = null;
        try
        {
            client = new UdpClient(new IPEndPoint(IPAddress.Any, port));
            lock (_gate)
                _isUdpListening = true;
            RaiseStatusChanged();
            Log.Information("SSDV UDP packet listener started on port {Port}", port);

            while (!ct.IsCancellationRequested)
            {
                var result = await client.ReceiveAsync(ct).ConfigureAwait(false);
                if (result.Buffer.Length > 0)
                {
                    SsdvSettings currentSettings;
                    lock (_gate)
                        currentSettings = _activeSettings;
                    IngestPacketBytes(result.Buffer, currentSettings);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Normal stop.
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "SSDV UDP listener stopped on port {Port}", port);
            lock (_gate)
                _lastError = $"UDP port {port}: {ex.Message}";
        }
        finally
        {
            try { client?.Dispose(); } catch { /* ignore */ }
            lock (_gate)
                _isUdpListening = false;
            RaiseStatusChanged();
        }
    }

    private async Task RunAudioLoopAsync(ISsdvAudioPipeline pipeline, CancellationToken ct)
    {
        var buffer = new float[4096];
        var leftoverValid = false;
        var leftoverSample = 0f;
        SsdvImageKey? liveRawKey = null;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var offset = leftoverValid ? 1 : 0;
                if (leftoverValid)
                    buffer[0] = leftoverSample;

                var read = _audio.ReadCaptureSamples(buffer.AsSpan(offset));
                if (read <= 0)
                {
                    await Task.Delay(15, ct).ConfigureAwait(false);
                    continue;
                }

                var total = offset + read;
                leftoverValid = false;

                SsdvSettings currentSettings;
                lock (_gate)
                    currentSettings = _activeSettings;

                void OnPacket(SsdvPacket packet)
                {
                    if (IngestParsedPacket(packet, currentSettings, forceEmit: false))
                        RaiseStatusChanged();
                }

                void OnRawJpeg(byte[] jpeg)
                {
                    var updatedKey = IngestRawJpeg(jpeg, liveRawKey, currentSettings, forceEmit: false);
                    if (updatedKey.HasValue)
                    {
                        liveRawKey = updatedKey;
                        RaiseStatusChanged();
                    }
                }

                if (_audio.CaptureChannelCount == 2)
                {
                    if ((total & 1) != 0)
                    {
                        leftoverSample = buffer[total - 1];
                        leftoverValid = true;
                        total--;
                    }

                    if (total > 0)
                        pipeline.ProcessComplexIq(buffer.AsSpan(0, total), _audio.CaptureSampleRate, OnPacket, OnRawJpeg);
                }
                else
                {
                    pipeline.ProcessMono(buffer.AsSpan(0, total), _audio.CaptureSampleRate, OnPacket, OnRawJpeg);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Normal stop.
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "SSDV audio demodulator loop failed");
            lock (_gate)
                _lastError = ex.Message;
        }
        finally
        {
            lock (_gate)
                _isAudioCapturing = false;
            RaiseStatusChanged();
        }
    }

    private void RaiseStatusChanged()
    {
        SsdvReceiverStatus status;
        lock (_gate)
            status = BuildStatusUnlocked();
        StatusChanged?.Invoke(status);
    }

    private SsdvImageKey? IngestRawJpeg(
        byte[] jpegBytes,
        SsdvImageKey? existingKey,
        SsdvSettings settings,
        bool forceEmit)
    {
        if (jpegBytes.Length < 4 || jpegBytes[0] != 0xFF || jpegBytes[1] != 0xD8)
            return null;

        var now = DateTime.UtcNow;
        SsdvImageKey key;
        lock (_gate)
        {
            _activeSettings = settings;
            if (existingKey.HasValue && _rawJpegSessions.TryGetValue(existingKey.Value, out var state))
            {
                key = existingKey.Value;
                state.JpegBytes = jpegBytes;
                state.LastPacketUtc = now;
                state.ChunkCount++;
                if (TryReadJpegDimensions(jpegBytes, out var w, out var h))
                {
                    state.Width = w;
                    state.Height = h;
                }
            }
            else
            {
                var sat = SatelliteNameProvider?.Invoke();
                var label = string.IsNullOrWhiteSpace(sat) ? "GEOSCAN" : sat.ToUpperInvariant();
                key = new SsdvImageKey(label, _nextRawJpegImageId++);
                TryReadJpegDimensions(jpegBytes, out var w, out var h);
                _rawJpegSessions[key] = new RawJpegState
                {
                    JpegBytes = jpegBytes,
                    FirstPacketUtc = now,
                    LastPacketUtc = now,
                    ChunkCount = 1,
                    Width = w,
                    Height = h
                };
            }

            _rawJpegUpdateCount++;
        }

        EmitAndPersistRawJpeg(key, settings, forceEmit);
        return key;
    }

    private void EmitAndPersistRawJpeg(SsdvImageKey key, SsdvSettings settings, bool forceEmit)
    {
        RawJpegState? state;
        bool shouldEmit;
        lock (_gate)
        {
            if (!_rawJpegSessions.TryGetValue(key, out state) || state is null)
                return;

            var now = DateTime.UtcNow;
            shouldEmit = forceEmit || (now - _lastPreviewEmitUtc) >= PreviewThrottle;
            if (shouldEmit)
                _lastPreviewEmitUtc = now;
        }

        if (!shouldEmit)
            return;

        if (settings.AutoSaveImages)
        {
            SaveRawJpegToFolder(key, state, settings);
            return;
        }

        string? imagePath = null;
        lock (_gate)
        {
            if (_savedPaths.TryGetValue(key, out var existing))
                imagePath = existing.ImagePath;
        }

        var snapshot = BuildRawJpegSnapshot(key, state, SatelliteNameProvider?.Invoke(), imagePath);
        SessionUpdated?.Invoke(snapshot);
    }

    private SsdvSessionSnapshot SaveRawJpegToFolder(SsdvImageKey key, RawJpegState state, SsdvSettings settings)
    {
        var dir = SsdvPaths.ResolveDirectory(settings.OutputFolder).Path;
        var satellite = SatelliteNameProvider?.Invoke();
        var stem = SsdvPaths.PictureStem(state.FirstPacketUtc, satellite, key.Callsign, key.ImageId);

        string imagePath;
        lock (_gate)
        {
            if (_savedPaths.TryGetValue(key, out var existing) && existing.ImagePath is not null)
                imagePath = existing.ImagePath;
            else
                imagePath = SsdvPaths.UniqueFilePath(dir, stem, ".jpg");
        }

        File.WriteAllBytes(imagePath, state.JpegBytes);
        lock (_gate)
            _savedPaths[key] = (imagePath, null);

        var snapshot = BuildRawJpegSnapshot(key, state, satellite, imagePath);
        SessionUpdated?.Invoke(snapshot);
        return snapshot;
    }

    private static SsdvSessionSnapshot BuildRawJpegSnapshot(
        SsdvImageKey key,
        RawJpegState state,
        string? satellite,
        string? imagePath)
    {
        var hasEoi = state.JpegBytes.Length >= 4
            && state.JpegBytes[^2] == 0xFF
            && state.JpegBytes[^1] == 0xD9;
        var stats = new SsdvImageStats(
            Callsign: key.Callsign,
            ImageId: key.ImageId,
            WidthPixels: state.Width,
            HeightPixels: state.Height,
            Quality: 4,
            Subsampling: SsdvSubsamplingMode.Yuv420,
            ReceivedPacketCount: state.ChunkCount,
            EstimatedTotalPackets: state.ChunkCount,
            HasEoi: hasEoi,
            TotalRsCorrectedBytes: 0,
            ErasureRecoveredPacketCount: 0,
            PacketMap: []);

        return new SsdvSessionSnapshot(
            key,
            stats,
            state.JpegBytes,
            state.LastPacketUtc,
            satellite,
            imagePath,
            SavedPacketsPath: null);
    }

    private static bool TryReadJpegDimensions(ReadOnlySpan<byte> jpeg, out int width, out int height)
    {
        width = 0;
        height = 0;
        if (jpeg.Length < 11 || jpeg[0] != 0xFF || jpeg[1] != 0xD8)
            return false;

        var pos = 2;
        while (pos + 4 < jpeg.Length)
        {
            if (jpeg[pos] != 0xFF)
            {
                pos++;
                continue;
            }

            while (pos < jpeg.Length && jpeg[pos] == 0xFF)
                pos++;
            if (pos >= jpeg.Length)
                break;

            var marker = jpeg[pos++];
            if (marker is 0xD8 or 0xD9 or 0x01 or (>= 0xD0 and <= 0xD7))
                continue;
            if (pos + 2 > jpeg.Length)
                break;

            var segLen = (jpeg[pos] << 8) | jpeg[pos + 1];
            if (segLen < 2 || pos + segLen > jpeg.Length)
                break;

            // SOF0 / SOF1 / SOF2 frame header contains height & width at +3..+6.
            if (marker is 0xC0 or 0xC1 or 0xC2 && segLen >= 7)
            {
                height = (jpeg[pos + 3] << 8) | jpeg[pos + 4];
                width = (jpeg[pos + 5] << 8) | jpeg[pos + 6];
                return width > 0 && height > 0;
            }

            pos += segLen;
        }

        return false;
    }

    private sealed class RawJpegState
    {
        public byte[] JpegBytes { get; set; } = [];
        public DateTime FirstPacketUtc { get; init; }
        public DateTime LastPacketUtc { get; set; }
        public int ChunkCount { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
    }

    private SsdvReceiverStatus BuildStatusUnlocked() => new(
        IsRunning: _cts is not null && !_cts.IsCancellationRequested,
        ActiveProfile: _activeProfile,
        IsUdpListening: _isUdpListening,
        UdpPort: SsdvSettings.ClampUdpPort(_activeSettings.UdpListenPort),
        IsAudioCapturing: _isAudioCapturing,
        IsModemLocked: _activePipeline?.IsLocked ?? false,
        CarrierOffsetHz: _activePipeline?.CarrierOffsetHz ?? 0,
        TotalValidPackets: _sessions.TotalValidPackets + _rawJpegUpdateCount,
        TotalRsCorrectedBytes: _sessions.TotalRsCorrectedBytes,
        TotalErasureRecovered: _sessions.TotalErasureRecoveredPackets,
        LastError: _lastError);
}
