using System.Collections.Concurrent;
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
    string? SavedPacketsPath,
    long Revision = 0);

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
    public const string NoLiveInputMessage = "No live input enabled. Select an audio profile or enable UDP packet input.";

    private static readonly ILogger Log = Serilog.Log.ForContext<SsdvReceiverService>();
    private static readonly TimeSpan PreviewThrottle = TimeSpan.FromMilliseconds(200);

    private readonly SsdvAudioService _audio;
    private readonly ISsdvAudioCapture _audioCapture;
    private readonly Func<SsdvProfileId, ISsdvAudioPipeline?> _pipelineFactory;
    private readonly Action<string, byte[]> _fileWriter;
    private readonly object _gate = new();
    private readonly SemaphoreSlim _lifecycleGate = new(1, 1);
    private readonly ReaderWriterLockSlim _clearGate = new(LockRecursionPolicy.NoRecursion);
    private readonly SsdvSessionManager _sessions = new();
    private readonly Dictionary<SsdvImageKey, (string? ImagePath, string? PacketsPath)> _savedPaths = new();
    private readonly Dictionary<SsdvImageKey, string?> _sessionSatellites = new();
    private readonly HashSet<string> _reservedPaths = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<SsdvImageKey, object> _sessionPersistGates = new();
    private readonly HashSet<SsdvImageKey> _pendingSessionKeys = [];
    private readonly Dictionary<SsdvImageKey, RawJpegState> _rawJpegSessions = new();
    private readonly Dictionary<(long RunId, string Label, int ImageId), SsdvImageKey> _rawRunKeyMap = new();
    private readonly Dictionary<(string Label, int ImageId), int> _nextRawGeneration = new();
    private readonly Dictionary<string, int> _nextGeneratedRawIdBySource = new(StringComparer.Ordinal);
    private readonly HashSet<SsdvImageKey> _pendingRawKeys = [];
    private int _rawJpegUpdateCount;
    private readonly Timer _flushTimer;

    private CancellationTokenSource? _cts;
    private Task? _udpTask;
    private Task? _audioTask;
    private ISsdvAudioPipeline? _activePipeline;
    private SsdvSettings _activeSettings = new();
    private SsdvProfileId _activeProfile = SsdvProfileId.PacketStreamOnly;
    private bool _isUdpListening;
    private int _boundUdpPort;
    private bool _isAudioCapturing;
    private string? _lastError;
    private DateTime _lastPreviewEmitUtc = DateTime.MinValue;
    private long _sessionGeneration;
    private long _nextReceptionRunId;
    private long _activeRunId;
    private long _snapshotRevision;
    private bool _disposed;

    public SsdvReceiverService(
        SsdvAudioService audio,
        Func<SsdvProfileId, ISsdvAudioPipeline?>? pipelineFactory = null,
        Action<string, byte[]>? fileWriter = null,
        ISsdvAudioCapture? audioCapture = null)
    {
        _audio = audio;
        _audioCapture = audioCapture ?? audio;
        _pipelineFactory = pipelineFactory ?? SsdvPipelineFactory.Create;
        _fileWriter = fileWriter ?? File.WriteAllBytes;
        _flushTimer = new Timer(_ => FlushPendingUpdates(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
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

    public void Start(SsdvSettings settings, SsdvProfileId resolvedProfile) =>
        StartAsync(settings, resolvedProfile).GetAwaiter().GetResult();

    public async Task StartAsync(SsdvSettings settings, SsdvProfileId resolvedProfile)
    {
        ArgumentNullException.ThrowIfNull(settings);

        await _lifecycleGate.WaitAsync().ConfigureAwait(false);
        try
        {
            await StopCoreAsync().ConfigureAwait(false);

            var runId = Interlocked.Increment(ref _nextReceptionRunId);
            var boundUdpPort = SsdvSettings.ClampUdpPort(settings.UdpListenPort);
            var pipeline = _pipelineFactory(resolvedProfile);

            UdpClient? udpClient = null;
            string? udpError = null;
            if (settings.UdpListenEnabled)
            {
                try
                {
                    udpClient = new UdpClient(new IPEndPoint(IPAddress.Any, boundUdpPort));
                }
                catch (Exception ex)
                {
                    Log.Warning(ex, "SSDV UDP listener failed to bind port {Port}", boundUdpPort);
                    udpError = $"UDP port {boundUdpPort}: {ex.Message}";
                }
            }

            var audioStarted = false;
            string? audioError = null;
            if (pipeline is not null)
            {
                if (!_audioCapture.IsAvailable)
                {
                    audioError = "Audio input is not available.";
                }
                else
                {
                    try
                    {
                        var channels = settings.InputChannelMode == SsdvInputChannelMode.StereoIq ? 2 : 1;
                        _audioCapture.StartCapture(settings.InputDeviceId, settings.InputDeviceDisplayName, channels);
                        audioStarted = true;
                    }
                    catch (Exception ex)
                    {
                        Log.Warning(ex, "SSDV audio capture failed to start");
                        audioError = ex.Message;
                    }
                }
            }

            var udpStarted = udpClient is not null;
            if (!udpStarted && !audioStarted)
            {
                var combinedError = CombineErrors(audioError, udpError) ?? NoLiveInputMessage;
                lock (_gate)
                {
                    _activeSettings = settings;
                    _activeProfile = resolvedProfile;
                    _boundUdpPort = boundUdpPort;
                    _isUdpListening = false;
                    _isAudioCapturing = false;
                    _activePipeline = null;
                    _lastError = combinedError;
                }

                RaiseStatusChanged();
                return;
            }

            var cts = new CancellationTokenSource();
            var partialError = CombineErrors(audioError, udpError);
            lock (_gate)
            {
                _activeRunId = runId;
                _cts = cts;
                _activeSettings = settings;
                _activeProfile = resolvedProfile;
                _lastError = partialError;
                _isUdpListening = udpStarted;
                _boundUdpPort = boundUdpPort;
                _isAudioCapturing = audioStarted;
                _activePipeline = audioStarted ? pipeline : null;
            }

            // Do not pass cts.Token to Task.Run itself: rapid StopAsync must still let the worker
            // delegates enter their try/finally blocks so bound UDP sockets and capture streams are
            // always released.
            if (udpClient is not null)
                _udpTask = Task.Run(() => RunUdpListenerAsync(udpClient, boundUdpPort, runId, cts.Token));

            if (audioStarted && pipeline is not null)
                _audioTask = Task.Run(() => RunAudioLoopAsync(pipeline, runId, cts.Token));

            RaiseStatusChanged();
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    public void Stop() => StopAsync().GetAwaiter().GetResult();

    public async Task StopAsync()
    {
        await _lifecycleGate.WaitAsync().ConfigureAwait(false);
        try
        {
            await StopCoreAsync().ConfigureAwait(false);
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    private async Task StopCoreAsync()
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
            _activeRunId = 0;
            _isUdpListening = false;
            _isAudioCapturing = false;
            _activePipeline = null;
        }

        if (cts is not null)
        {
            try { cts.Cancel(); } catch { /* ignore */ }
            _audioCapture.StopCapture();
            if (udpTask is not null)
            {
                try { await udpTask.ConfigureAwait(false); } catch { /* ignore */ }
            }

            if (audioTask is not null)
            {
                try { await audioTask.ConfigureAwait(false); } catch { /* ignore */ }
            }

            cts.Dispose();
        }

        // Cancel any pending timer and flush throttled preview/autosave updates that arrived before Stop.
        try { _flushTimer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan); } catch (ObjectDisposedException) { /* ignore */ }
        FlushPendingUpdates();
        RaiseStatusChanged();
    }

    /// <summary>Imports a raw <c>.ssdv</c> or <c>.bin</c> packet file into the active sessions.</summary>
    public int ImportPacketFile(string filePath, SsdvSettings settings)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentNullException.ThrowIfNull(settings);

        var bytes = File.ReadAllBytes(filePath);
        return IngestPacketBytes(bytes, settings, forceEmit: true, satelliteOverride: null, useLiveSatellite: false);
    }

    /// <summary>Decodes a mono audio or stereo I/Q WAV recording using the RF demodulator pipeline for <paramref name="profile"/>.</summary>
    public int DecodeWavFile(string filePath, SsdvProfileId profile, SsdvSettings settings)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentNullException.ThrowIfNull(settings);

        var pipeline = _pipelineFactory(profile);
        if (pipeline is null)
            throw new InvalidOperationException($"No built-in RF demodulator is available for profile '{profile}'.");

        var added = 0;
        var runId = Interlocked.Increment(ref _nextReceptionRunId);

        void HandlePacket(SsdvPacket packet)
        {
            if (IngestParsedPacket(packet, settings, forceEmit: false, satellite: null))
                added++;
        }

        void HandleRawJpeg(SsdvRawJpegFrame frame)
        {
            if (IngestRawJpeg(frame, runId, settings, forceEmit: false, satellite: null).HasValue)
                added++;
        }

        var format = SsdvWavReader.Stream(filePath, (fmt, block) =>
        {
            if (fmt.Channels == 2)
                pipeline.ProcessComplexIq(block, fmt.SampleRate, HandlePacket, HandleRawJpeg);
            else
                pipeline.ProcessMono(block, fmt.SampleRate, HandlePacket, HandleRawJpeg);
        }, maxFramesPerBlock: 4096);

        // Flush trailing silence so resampler/filter delay lines emit the final frame.
        var flushFrames = Math.Clamp(format.SampleRate / 20, 256, 8192);
        if (format.Channels == 2)
            pipeline.ProcessComplexIq(new float[flushFrames * 2], format.SampleRate, HandlePacket, HandleRawJpeg);
        else
            pipeline.ProcessMono(new float[flushFrames], format.SampleRate, HandlePacket, HandleRawJpeg);

        // Flush final preview and autosave for every touched session.
        EmitAllSessions(settings);
        EmitAllRawSessions(settings);
        RaiseStatusChanged();
        return added;
    }

    /// <summary>Ingests raw SSDV packet bytes (e.g. from UDP or file) and updates active sessions.</summary>
    public int IngestPacketBytes(ReadOnlySpan<byte> bytes, SsdvSettings settings, bool forceEmit = false) =>
        IngestPacketBytes(bytes, settings, forceEmit, satelliteOverride: null, useLiveSatellite: true);

    private int IngestPacketBytes(
        ReadOnlySpan<byte> bytes,
        SsdvSettings settings,
        bool forceEmit,
        string? satelliteOverride,
        bool useLiveSatellite)
    {
        var liveSatellite = useLiveSatellite ? SatelliteNameProvider?.Invoke() : satelliteOverride;
        IReadOnlyList<SsdvImageKey> changedKeys;
        lock (_gate)
        {
            _activeSettings = settings;
            changedKeys = _sessions.IngestRawBytes(bytes, DateTime.UtcNow);
            foreach (var key in changedKeys)
                CaptureSessionSatelliteUnlocked(key, liveSatellite);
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
        ArgumentNullException.ThrowIfNull(settings);

        _clearGate.EnterReadLock();
        try
        {
            var persistGate = _sessionPersistGates.GetOrAdd(key, _ => new object());
            SsdvSessionSnapshot? snapshot;
            long capturedGeneration;
            long revision;
            string? pinnedSatellite;
            lock (persistGate)
            {
                SsdvSessionCapture? capture = null;
                lock (_gate)
                {
                    capturedGeneration = _sessionGeneration;
                    revision = ++_snapshotRevision;
                    _sessionSatellites.TryGetValue(key, out pinnedSatellite);
                    if (_sessions.TryGetSession(key, out var session) && session is not null)
                        capture = session.CaptureSnapshot();
                }

                if (capture is null)
                    return null;

                snapshot = SaveStandardSessionUnlocked(key, capture, capturedGeneration, revision, pinnedSatellite, settings);
            }

            if (snapshot is not null)
                SessionUpdated?.Invoke(snapshot);
            return snapshot;
        }
        finally
        {
            _clearGate.ExitReadLock();
        }
    }

    public void ClearSessions(Action? onClearedUnderLock = null)
    {
        // Write lock waits for every in-flight save or preview publish to complete before clearing,
        // ensuring no stale paths or snapshots can be committed after ClearSessions returns.
        _clearGate.EnterWriteLock();
        try
        {
            lock (_gate)
            {
                _sessionGeneration++;
                _sessions.Clear();
                _savedPaths.Clear();
                _sessionSatellites.Clear();
                _reservedPaths.Clear();
                _pendingSessionKeys.Clear();
                _rawJpegSessions.Clear();
                _rawRunKeyMap.Clear();
                _nextRawGeneration.Clear();
                _nextGeneratedRawIdBySource.Clear();
                _pendingRawKeys.Clear();
                _rawJpegUpdateCount = 0;
            }

            onClearedUnderLock?.Invoke();
        }
        finally
        {
            _clearGate.ExitWriteLock();
        }

        RaiseStatusChanged();
    }

    public void Dispose()
    {
        Stop();
        lock (_gate)
            _disposed = true;
        _flushTimer.Dispose();
        _clearGate.Dispose();
        _lifecycleGate.Dispose();
    }

    private SsdvSessionSnapshot? SaveStandardSessionUnlocked(
        SsdvImageKey key,
        SsdvSessionCapture capture,
        long capturedGeneration,
        long revision,
        string? satellite,
        SsdvSettings settings)
    {
        var jpeg = capture.ReconstructJpeg();
        if (jpeg.Length == 0)
            return null;

        var dir = SsdvPaths.ResolveDirectory(settings.OutputFolder).Path;
        var stem = SsdvPaths.PictureStem(capture.FirstPacketUtc, satellite, key.Callsign, key.ImageId);

        string imagePath;
        bool newlyReserved;
        lock (_gate)
        {
            if (_sessionGeneration != capturedGeneration)
                return null;
            (imagePath, newlyReserved) = ResolveOrReserveImagePathUnlocked(key, dir, stem);
        }

        // Always honor the current SaveRawPackets setting on each save, writing via temp file + atomic replace
        // so an interrupted write never truncates or corrupts a previously valid file on disk.
        var packetsPath = settings.SaveRawPackets ? Path.ChangeExtension(imagePath, ".ssdv") : null;
        var imageWritten = false;
        try
        {
            WriteFileAtomically(imagePath, jpeg);
            imageWritten = true;
            if (packetsPath is not null)
                WriteFileAtomically(packetsPath, capture.ExportRawPackets());
        }
        catch
        {
            lock (_gate)
            {
                if (_sessionGeneration == capturedGeneration)
                {
                    if (imageWritten)
                        _savedPaths[key] = (imagePath, null);
                    else if (newlyReserved)
                        _reservedPaths.Remove(imagePath);
                }
            }

            throw;
        }

        lock (_gate)
        {
            if (_sessionGeneration != capturedGeneration)
                return null;
            _savedPaths[key] = (imagePath, packetsPath);
        }

        return new SsdvSessionSnapshot(
            key,
            capture.Stats,
            jpeg,
            capture.LastPacketUtc,
            satellite,
            imagePath,
            packetsPath,
            revision);
    }

    private void WriteFileAtomically(string destinationPath, byte[] bytes)
    {
        var dir = Path.GetDirectoryName(destinationPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var tempPath = Path.Combine(
            string.IsNullOrEmpty(dir) ? "." : dir,
            $".{Path.GetFileName(destinationPath)}.{Guid.NewGuid():N}.tmp");

        try
        {
            _fileWriter(tempPath, bytes);
            File.Move(tempPath, destinationPath, overwrite: true);
        }
        catch
        {
            try
            {
                if (File.Exists(tempPath))
                    File.Delete(tempPath);
            }
            catch
            {
                // Ignore temp cleanup errors.
            }

            throw;
        }
    }

    private (string ImagePath, bool NewlyReserved) ResolveOrReserveImagePathUnlocked(
        SsdvImageKey key,
        string dir,
        string stem)
    {
        if (_savedPaths.TryGetValue(key, out var existing) && existing.ImagePath is not null)
            return (existing.ImagePath, false);

        string chosen;
        var candidate = Path.Combine(dir, stem + ".jpg");
        if (!File.Exists(candidate) && _reservedPaths.Add(candidate))
        {
            chosen = candidate;
        }
        else
        {
            chosen = "";
            for (var i = 2; i < 1000; i++)
            {
                var next = Path.Combine(dir, $"{stem}_{i}.jpg");
                if (!File.Exists(next) && _reservedPaths.Add(next))
                {
                    chosen = next;
                    break;
                }
            }

            if (chosen.Length == 0)
            {
                chosen = Path.Combine(dir, $"{stem}_{Guid.NewGuid():N}.jpg");
                _reservedPaths.Add(chosen);
            }
        }

        return (chosen, true);
    }

    private void CaptureSessionSatelliteUnlocked(SsdvImageKey key, string? satellite)
    {
        if (!_sessionSatellites.ContainsKey(key))
            _sessionSatellites[key] = string.IsNullOrWhiteSpace(satellite) ? null : satellite.Trim();
    }

    private bool IngestParsedPacket(SsdvPacket packet, SsdvSettings settings, bool forceEmit, string? satellite)
    {
        SsdvImageKey? changedKey;
        lock (_gate)
        {
            _activeSettings = settings;
            changedKey = _sessions.IngestPacket(packet, DateTime.UtcNow);
            if (changedKey.HasValue)
                CaptureSessionSatelliteUnlocked(changedKey.Value, satellite);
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
        var autoSave = settings.AutoSaveImages;
        _clearGate.EnterReadLock();
        try
        {
            SsdvSessionCapture? capture = null;
            string? imagePath = null;
            string? packetsPath = null;
            string? satellite = null;
            long revision = 0;

            lock (_gate)
            {
                if (!_sessions.TryGetSession(key, out var session) || session is null)
                    return;

                var now = DateTime.UtcNow;
                var shouldEmit = forceEmit || session.IsComplete || (now - _lastPreviewEmitUtc) >= PreviewThrottle;
                if (!shouldEmit)
                {
                    _pendingSessionKeys.Add(key);
                    ArmFlushTimerUnlocked();
                    return;
                }

                _pendingSessionKeys.Remove(key);
                _lastPreviewEmitUtc = now;

                if (!autoSave)
                {
                    revision = ++_snapshotRevision;
                    capture = session.CaptureSnapshot();
                    _sessionSatellites.TryGetValue(key, out satellite);
                    if (_savedPaths.TryGetValue(key, out var existing))
                    {
                        imagePath = existing.ImagePath;
                        packetsPath = existing.PacketsPath;
                    }
                }
            }

            if (!autoSave)
            {
                if (capture is null)
                    return;

                var jpeg = capture.ReconstructJpeg();
                if (jpeg.Length == 0)
                    return;

                var snapshot = new SsdvSessionSnapshot(
                    key,
                    capture.Stats,
                    jpeg,
                    capture.LastPacketUtc,
                    satellite,
                    imagePath,
                    packetsPath,
                    revision);

                SessionUpdated?.Invoke(snapshot);
                return;
            }
        }
        finally
        {
            _clearGate.ExitReadLock();
        }

        try
        {
            SaveSessionToFolder(key, settings);
            return;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "SSDV autosave failed for {Key}; publishing unsaved preview", key);
            lock (_gate)
                _lastError = ex.Message;
            RaiseStatusChanged();
        }

        PublishSessionPreview(key);
    }

    private void PublishSessionPreview(SsdvImageKey key)
    {
        _clearGate.EnterReadLock();
        try
        {
            SsdvSessionCapture? capture = null;
            string? imagePath = null;
            string? packetsPath = null;
            string? satellite = null;
            long revision;

            lock (_gate)
            {
                if (!_sessions.TryGetSession(key, out var session) || session is null)
                    return;

                revision = ++_snapshotRevision;
                capture = session.CaptureSnapshot();
                _sessionSatellites.TryGetValue(key, out satellite);
                if (_savedPaths.TryGetValue(key, out var existing))
                {
                    imagePath = existing.ImagePath;
                    packetsPath = existing.PacketsPath;
                }
            }

            var jpeg = capture.ReconstructJpeg();
            if (jpeg.Length == 0)
                return;

            var snapshot = new SsdvSessionSnapshot(
                key,
                capture.Stats,
                jpeg,
                capture.LastPacketUtc,
                satellite,
                imagePath,
                packetsPath,
                revision);

            SessionUpdated?.Invoke(snapshot);
        }
        finally
        {
            _clearGate.ExitReadLock();
        }
    }

    private void ArmFlushTimerUnlocked()
    {
        if (_disposed)
            return;
        try
        {
            _flushTimer.Change(PreviewThrottle, Timeout.InfiniteTimeSpan);
        }
        catch (ObjectDisposedException)
        {
            // Ignore races during disposal.
        }
    }

    private void FlushPendingUpdates()
    {
        SsdvImageKey[] sessionKeys;
        SsdvSettings currentSettings;

        SsdvImageKey[] rawKeys;
        lock (_gate)
        {
            if (_pendingSessionKeys.Count == 0 && _pendingRawKeys.Count == 0)
                return;

            sessionKeys = [.. _pendingSessionKeys];
            rawKeys = [.. _pendingRawKeys];
            _pendingSessionKeys.Clear();
            _pendingRawKeys.Clear();
            currentSettings = _activeSettings;
        }

        var hadError = false;
        foreach (var key in sessionKeys)
        {
            try
            {
                EmitAndPersistSession(key, currentSettings, forceEmit: true);
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "SSDV deferred session flush failed for {Key}", key);
                lock (_gate)
                    _lastError = ex.Message;
                hadError = true;
            }
        }

        foreach (var key in rawKeys)
        {
            try
            {
                EmitAndPersistRawJpeg(key, currentSettings, forceEmit: true);
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "SSDV deferred raw JPEG flush failed for {Key}", key);
                lock (_gate)
                    _lastError = ex.Message;
                hadError = true;
            }
        }

        if (hadError)
            RaiseStatusChanged();
    }

    private async Task RunUdpListenerAsync(UdpClient client, int port, long runId, CancellationToken ct)
    {
        try
        {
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
            {
                if (_activeRunId == runId)
                    _lastError = $"UDP port {port}: {ex.Message}";
            }
        }
        finally
        {
            try { client.Dispose(); } catch { /* ignore */ }
            var ownedRun = false;
            CancellationTokenSource? ctsToCancel = null;
            lock (_gate)
            {
                if (_activeRunId == runId)
                {
                    _isUdpListening = false;
                    if (!_isAudioCapturing)
                    {
                        _activeRunId = 0;
                        _activePipeline = null;
                        ctsToCancel = _cts;
                    }

                    ownedRun = true;
                }
            }

            if (ownedRun)
            {
                try { _audioCapture.StopCapture(); } catch { /* ignore */ }
            }

            try { ctsToCancel?.Cancel(); } catch { /* ignore */ }
            if (ownedRun)
                RaiseStatusChanged();
        }
    }

    private async Task RunAudioLoopAsync(ISsdvAudioPipeline pipeline, long receptionRunId, CancellationToken ct)
    {
        var buffer = new float[4096];
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var read = _audioCapture.ReadCaptureSamples(buffer);
                if (read <= 0)
                {
                    await Task.Delay(15, ct).ConfigureAwait(false);
                    continue;
                }

                SsdvSettings currentSettings;
                lock (_gate)
                    currentSettings = _activeSettings;

                var liveSatellite = SatelliteNameProvider?.Invoke();

                void OnPacket(SsdvPacket packet)
                {
                    if (IngestParsedPacket(packet, currentSettings, forceEmit: false, satellite: liveSatellite))
                        RaiseStatusChanged();
                }

                void OnRawJpeg(SsdvRawJpegFrame frame)
                {
                    if (IngestRawJpeg(frame, receptionRunId, currentSettings, forceEmit: false, satellite: liveSatellite).HasValue)
                        RaiseStatusChanged();
                }

                if (_audioCapture.CaptureChannelCount == 2)
                {
                    var evenRead = read & ~1;
                    if (evenRead > 0)
                        pipeline.ProcessComplexIq(buffer.AsSpan(0, evenRead), _audioCapture.CaptureSampleRate, OnPacket, OnRawJpeg);
                }
                else
                {
                    pipeline.ProcessMono(buffer.AsSpan(0, read), _audioCapture.CaptureSampleRate, OnPacket, OnRawJpeg);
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
            {
                if (_activeRunId == receptionRunId)
                    _lastError = ex.Message;
            }
        }
        finally
        {
            var ownedRun = false;
            CancellationTokenSource? ctsToCancel = null;
            lock (_gate)
            {
                if (_activeRunId == receptionRunId)
                {
                    _isAudioCapturing = false;
                    if (!_isUdpListening)
                    {
                        _activeRunId = 0;
                        _activePipeline = null;
                        ctsToCancel = _cts;
                    }

                    ownedRun = true;
                }
            }

            if (ownedRun)
            {
                try { _audioCapture.StopCapture(); } catch { /* ignore */ }
            }

            try { ctsToCancel?.Cancel(); } catch { /* ignore */ }
            if (ownedRun)
                RaiseStatusChanged();
        }
    }

    private static string? CombineErrors(string? first, string? second)
    {
        if (string.IsNullOrWhiteSpace(first))
            return string.IsNullOrWhiteSpace(second) ? null : second;
        if (string.IsNullOrWhiteSpace(second))
            return first;
        return $"{first} {second}";
    }

    private void RaiseStatusChanged()
    {
        SsdvReceiverStatus status;
        lock (_gate)
            status = BuildStatusUnlocked();
        StatusChanged?.Invoke(status);
    }

    private void EmitAllRawSessions(SsdvSettings settings)
    {
        SsdvImageKey[] keys;
        lock (_gate)
            keys = [.. _rawJpegSessions.Keys];

        foreach (var key in keys)
            EmitAndPersistRawJpeg(key, settings, forceEmit: true);
    }

    private SsdvImageKey? IngestRawJpeg(
        SsdvRawJpegFrame frame,
        long receptionRunId,
        SsdvSettings settings,
        bool forceEmit,
        string? satellite)
    {
        var jpegBytes = frame.JpegBytes;
        if (jpegBytes.Length < 4 || jpegBytes[0] != 0xFF || jpegBytes[1] != 0xD8)
            return null;

        var now = DateTime.UtcNow;
        var label = string.IsNullOrWhiteSpace(frame.SourceId) ? "GEOSCAN" : frame.SourceId.ToUpperInvariant();

        SsdvImageKey key;
        lock (_gate)
        {
            _activeSettings = settings;

            // Each WAV decode or live Start is its own run, so a later partial copy cannot
            // replace a complete picture that used the same Geoscan file id.
            var runKey = (receptionRunId, label, frame.ImageId);
            if (_rawRunKeyMap.TryGetValue(runKey, out key))
            {
                if (_rawJpegSessions.TryGetValue(key, out var existingState) && existingState.HasEoi)
                {
                    if (frame.HasEoi && jpegBytes.AsSpan().SequenceEqual(existingState.JpegBytes))
                        return null;

                    key = AllocateRawImageKeyUnlocked(label, frame);
                    _rawRunKeyMap[runKey] = key;
                }
            }
            else
            {
                key = AllocateRawImageKeyUnlocked(label, frame);
                _rawRunKeyMap[runKey] = key;
            }

            CaptureSessionSatelliteUnlocked(key, satellite);

            if (_rawJpegSessions.TryGetValue(key, out var state))
            {
                state.JpegBytes = jpegBytes;
                state.LastPacketUtc = now;
                state.ChunkCount++;
                state.HasEoi = state.HasEoi || frame.HasEoi;
                if (TryReadJpegDimensions(jpegBytes, out var w, out var h))
                {
                    state.Width = w;
                    state.Height = h;
                }
            }
            else
            {
                TryReadJpegDimensions(jpegBytes, out var width, out var height);
                _rawJpegSessions[key] = new RawJpegState
                {
                    JpegBytes = jpegBytes,
                    FirstPacketUtc = now,
                    LastPacketUtc = now,
                    ChunkCount = 1,
                    Width = width,
                    Height = height,
                    HasEoi = frame.HasEoi
                };
            }

            _rawJpegUpdateCount++;
        }

        EmitAndPersistRawJpeg(key, settings, forceEmit);
        return key;
    }

    private SsdvImageKey AllocateRawImageKeyUnlocked(string label, SsdvRawJpegFrame frame)
    {
        if (frame.IsGeneratedImageId)
        {
            _nextGeneratedRawIdBySource.TryGetValue(label, out var generatedId);
            _nextGeneratedRawIdBySource[label] = generatedId + 1;
            return new SsdvImageKey(label, generatedId);
        }

        var baseKey = (label, frame.ImageId);
        _nextRawGeneration.TryGetValue(baseKey, out var generation);
        _nextRawGeneration[baseKey] = generation + 1;
        return new SsdvImageKey(label, frame.ImageId, generation);
    }

    private void EmitAndPersistRawJpeg(SsdvImageKey key, SsdvSettings settings, bool forceEmit)
    {
        var save = false;
        _clearGate.EnterReadLock();
        try
        {
            RawJpegCapture? capture = null;
            string? imagePath = null;
            string? satellite = null;
            long revision = 0;

            lock (_gate)
            {
                if (!_rawJpegSessions.TryGetValue(key, out var state))
                    return;

                var now = DateTime.UtcNow;
                var shouldEmit = forceEmit || state.HasEoi || (now - _lastPreviewEmitUtc) >= PreviewThrottle;
                if (!shouldEmit)
                {
                    _pendingRawKeys.Add(key);
                    ArmFlushTimerUnlocked();
                    return;
                }

                _pendingRawKeys.Remove(key);
                _lastPreviewEmitUtc = now;
                if (settings.AutoSaveImages)
                {
                    save = true;
                }
                else
                {
                    revision = ++_snapshotRevision;
                    capture = state.CaptureSnapshot();
                    _sessionSatellites.TryGetValue(key, out satellite);
                    if (_savedPaths.TryGetValue(key, out var existing))
                        imagePath = existing.ImagePath;
                }
            }

            if (capture is not null)
                SessionUpdated?.Invoke(BuildRawJpegSnapshot(key, capture, satellite, imagePath, revision));
        }
        finally
        {
            _clearGate.ExitReadLock();
        }

        if (!save)
            return;

        try
        {
            SaveRawJpegToFolder(key, settings);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "SSDV raw JPEG autosave failed for {Key}; publishing unsaved preview", key);
            lock (_gate)
                _lastError = ex.Message;
            RaiseStatusChanged();
            PublishRawJpegPreview(key);
        }
    }

    private void PublishRawJpegPreview(SsdvImageKey key)
    {
        _clearGate.EnterReadLock();
        try
        {
            lock (_gate)
            {
                if (!_rawJpegSessions.TryGetValue(key, out var state))
                    return;

                var revision = ++_snapshotRevision;
                var capture = state.CaptureSnapshot();
                _sessionSatellites.TryGetValue(key, out var satellite);
                string? imagePath = null;
                if (_savedPaths.TryGetValue(key, out var existing))
                    imagePath = existing.ImagePath;

                SessionUpdated?.Invoke(BuildRawJpegSnapshot(key, capture, satellite, imagePath, revision));
            }
        }
        finally
        {
            _clearGate.ExitReadLock();
        }
    }

    private SsdvSessionSnapshot? SaveRawJpegToFolder(SsdvImageKey key, SsdvSettings settings)
    {
        _clearGate.EnterReadLock();
        try
        {
            var persistGate = _sessionPersistGates.GetOrAdd(key, _ => new object());
            lock (persistGate)
            {
                RawJpegCapture? capture;
                long capturedGeneration;
                long revision;
                string? satellite;
                lock (_gate)
                {
                    capturedGeneration = _sessionGeneration;
                    revision = ++_snapshotRevision;
                    _sessionSatellites.TryGetValue(key, out satellite);
                    if (!_rawJpegSessions.TryGetValue(key, out var state))
                        return null;
                    capture = state.CaptureSnapshot();
                }

                var dir = SsdvPaths.ResolveDirectory(settings.OutputFolder).Path;
                var stem = SsdvPaths.PictureStem(capture.FirstPacketUtc, satellite, key.Callsign, key.ImageId);
                string imagePath;
                bool newlyReserved;
                lock (_gate)
                {
                    if (_sessionGeneration != capturedGeneration)
                        return null;
                    (imagePath, newlyReserved) = ResolveOrReserveImagePathUnlocked(key, dir, stem);
                }

                try
                {
                    WriteFileAtomically(imagePath, capture.JpegBytes);
                }
                catch
                {
                    lock (_gate)
                    {
                        if (_sessionGeneration == capturedGeneration && newlyReserved)
                            _reservedPaths.Remove(imagePath);
                    }

                    throw;
                }

                lock (_gate)
                {
                    if (_sessionGeneration != capturedGeneration)
                        return null;
                    _savedPaths[key] = (imagePath, null);
                }

                var snapshot = BuildRawJpegSnapshot(key, capture, satellite, imagePath, revision);
                SessionUpdated?.Invoke(snapshot);
                return snapshot;
            }
        }
        finally
        {
            _clearGate.ExitReadLock();
        }
    }

    private static SsdvSessionSnapshot BuildRawJpegSnapshot(
        SsdvImageKey key,
        RawJpegCapture state,
        string? satellite,
        string? imagePath,
        long revision)
    {
        var stats = new SsdvImageStats(
            Callsign: key.Callsign,
            ImageId: key.ImageId,
            WidthPixels: state.Width,
            HeightPixels: state.Height,
            Quality: 4,
            Subsampling: SsdvSubsamplingMode.Yuv420,
            ReceivedPacketCount: state.ChunkCount,
            EstimatedTotalPackets: state.ChunkCount,
            HasEoi: state.HasEoi,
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
            SavedPacketsPath: null,
            revision);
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

    private sealed record RawJpegCapture(
        byte[] JpegBytes,
        DateTime FirstPacketUtc,
        DateTime LastPacketUtc,
        int ChunkCount,
        int Width,
        int Height,
        bool HasEoi);

    private sealed class RawJpegState
    {
        public byte[] JpegBytes { get; set; } = [];
        public DateTime FirstPacketUtc { get; init; }
        public DateTime LastPacketUtc { get; set; }
        public int ChunkCount { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
        public bool HasEoi { get; set; }

        public RawJpegCapture CaptureSnapshot() => new(
            JpegBytes,
            FirstPacketUtc,
            LastPacketUtc,
            ChunkCount,
            Width,
            Height,
            HasEoi);
    }

    private SsdvReceiverStatus BuildStatusUnlocked()
    {
        var running = _cts is not null && !_cts.IsCancellationRequested;
        return new(
            IsRunning: running,
            ActiveProfile: _activeProfile,
            IsUdpListening: _isUdpListening,
            UdpPort: running ? _boundUdpPort : SsdvSettings.ClampUdpPort(_activeSettings.UdpListenPort),
            IsAudioCapturing: _isAudioCapturing,
            IsModemLocked: _activePipeline?.IsLocked ?? false,
            CarrierOffsetHz: _activePipeline?.CarrierOffsetHz ?? 0,
            TotalValidPackets: _sessions.TotalValidPackets + _rawJpegUpdateCount,
            TotalRsCorrectedBytes: _sessions.TotalRsCorrectedBytes,
            TotalErasureRecovered: _sessions.TotalErasureRecoveredPackets,
            LastError: _lastError);
    }
}
