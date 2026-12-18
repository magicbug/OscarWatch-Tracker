namespace OscarWatch.Core.Ssdv;

/// <summary>Key identifying a unique SSDV or raw-JPEG image stream (including wraparound generation).</summary>
public readonly record struct SsdvImageKey(string Callsign, int ImageId, int Generation = 0);

/// <summary>Per-packet reception state for UI coverage visualizations.</summary>
public enum SsdvPacketSlotState : byte
{
    Missing = 0,
    ReceivedClean = 1,
    ReceivedRepaired = 2,
    RecoveredByErasureFec = 3
}

/// <summary>Snapshot of an <see cref="SsdvImageSession"/>'s reception statistics.</summary>
public sealed record SsdvImageStats(
    string Callsign,
    int ImageId,
    int WidthPixels,
    int HeightPixels,
    byte Quality,
    SsdvSubsamplingMode Subsampling,
    int ReceivedPacketCount,
    int EstimatedTotalPackets,
    bool HasEoi,
    int TotalRsCorrectedBytes,
    int ErasureRecoveredPacketCount,
    SsdvPacketSlotState[] PacketMap);

/// <summary>Immutable snapshot of an <see cref="SsdvImageSession"/> taken under a lock.</summary>
public sealed record SsdvSessionCapture(
    SsdvImageKey Key,
    SsdvImageStats Stats,
    SsdvPacket[] SystematicPackets,
    SsdvPacket[] ErasureFecPackets,
    DateTime FirstPacketUtc,
    DateTime LastPacketUtc)
{
    public byte[] ReconstructJpeg() =>
        SystematicPackets.Length == 0
            ? []
            : SsdvJpegReconstructor.Reconstruct(SystematicPackets);

    public byte[] ExportRawPackets() =>
        SsdvImageSession.ExportRawPackets(SystematicPackets, ErasureFecPackets);
}

/// <summary>
/// Collects out-of-order, duplicated, or multi-pass <see cref="SsdvPacket"/>s belonging to a single
/// <see cref="SsdvImageKey"/> and progressively reconstructs a valid baseline JPEG.
/// </summary>
public sealed class SsdvImageSession
{
    private readonly SortedDictionary<ushort, SsdvPacket> _systematicPackets = new();
    private readonly SortedDictionary<ushort, SsdvPacket> _erasureFecPackets = new();

    private SsdvPacketHeader? _referenceHeader;
    private ushort? _eoiPacketId;
    private ushort _highestSystematicId;
    private int _totalRsCorrectedBytes;
    private int _erasureRecoveredCount;

    public SsdvImageSession(SsdvImageKey key)
    {
        Key = key;
    }

    public SsdvImageKey Key { get; }
    public DateTime FirstPacketUtc { get; private set; } = DateTime.UtcNow;
    public DateTime LastPacketUtc { get; private set; } = DateTime.UtcNow;
    public int SystematicPacketCount => _systematicPackets.Count;
    public int ErasureFecPacketCount => _erasureFecPackets.Count;
    public bool HasEoi => _eoiPacketId.HasValue;
    public ushort? EoiPacketId => _eoiPacketId;
    public int TotalRsCorrectedBytes => _totalRsCorrectedBytes;
    public int ErasureRecoveredCount => _erasureRecoveredCount;

    public int EstimatedTotalPackets => _eoiPacketId.HasValue
        ? _eoiPacketId.Value + 1
        : (_systematicPackets.Count > 0 ? _highestSystematicId + 1 : 0);

    public bool IsComplete
    {
        get
        {
            if (!_eoiPacketId.HasValue)
                return false;

            var eoi = _eoiPacketId.Value;
            if (_systematicPackets.Count < eoi + 1)
                return false;

            for (var id = 0; id <= eoi; id++)
            {
                if (!_systematicPackets.ContainsKey((ushort)id))
                    return false;
            }

            return true;
        }
    }

    /// <summary>Returns <see langword="true"/> if this session already holds an identical copy of <paramref name="packet"/>.</summary>
    public bool HasIdenticalPacket(SsdvPacket packet)
    {
        ArgumentNullException.ThrowIfNull(packet);
        var h = packet.Header;
        if (h.IsErasureFec)
        {
            return _erasureFecPackets.TryGetValue(h.PacketId, out var existingFec)
                && existingFec.RawBytes.AsSpan().SequenceEqual(packet.RawBytes);
        }

        return _systematicPackets.TryGetValue(h.PacketId, out var existing)
            && existing.Header.WidthMcu == h.WidthMcu
            && existing.Header.HeightMcu == h.HeightMcu
            && existing.Header.Quality == h.Quality
            && existing.Header.Subsampling == h.Subsampling
            && existing.Header.McuOffset == h.McuOffset
            && existing.Header.McuId == h.McuId
            && existing.Header.IsEoi == h.IsEoi
            && existing.Payload.SequenceEqual(packet.Payload);
    }

    /// <summary>
    /// Returns <see langword="true"/> when <paramref name="packet"/> clearly belongs to a different image
    /// reusing the same <c>(Callsign, ImageId)</c> (for example after an 8-bit image ID wraparound or
    /// spacecraft reboot) rather than being a genuine retransmission of this session.
    /// </summary>
    public bool ConflictsWith(SsdvPacket packet)
    {
        ArgumentNullException.ThrowIfNull(packet);
        var h = packet.Header;

        if (h.IsErasureFec)
        {
            return _erasureFecPackets.TryGetValue(h.PacketId, out var existingFec)
                && !existingFec.RawBytes.AsSpan().SequenceEqual(packet.RawBytes);
        }

        if (_referenceHeader is { } r
            && (h.WidthMcu != r.WidthMcu
                || h.HeightMcu != r.HeightMcu
                || h.Quality != r.Quality
                || h.Subsampling != r.Subsampling))
        {
            return true;
        }

        if (_systematicPackets.TryGetValue(h.PacketId, out var existing))
        {
            return existing.Header.McuOffset != h.McuOffset
                || existing.Header.McuId != h.McuId
                || existing.Header.IsEoi != h.IsEoi
                || !existing.Payload.SequenceEqual(packet.Payload);
        }

        return false;
    }

    /// <summary>
    /// Adds a validated packet to this session. Deduplicates by <see cref="SsdvPacketHeader.PacketId"/>,
    /// replacing a previously stored packet only if the new packet had fewer RS errors.
    /// Returns <see langword="true"/> if the session state changed.
    /// </summary>
    public bool AddPacket(SsdvPacket packet, DateTime? receivedUtc = null)
    {
        ArgumentNullException.ThrowIfNull(packet);

        var now = receivedUtc ?? DateTime.UtcNow;
        if (_systematicPackets.Count == 0 && _erasureFecPackets.Count == 0)
            FirstPacketUtc = now;
        LastPacketUtc = now;

        var h = packet.Header;
        if (h.IsErasureFec)
        {
            if (_erasureFecPackets.ContainsKey(h.PacketId))
                return false;

            _erasureFecPackets[h.PacketId] = packet;
            _totalRsCorrectedBytes += packet.CorrectedErrors;
            return true;
        }

        if (_systematicPackets.TryGetValue(h.PacketId, out var existing))
        {
            if (existing.CorrectedErrors <= packet.CorrectedErrors && !existing.IsErasureRecovered)
                return false;

            _systematicPackets[h.PacketId] = packet;
            return true;
        }

        _systematicPackets[h.PacketId] = packet;
        _referenceHeader ??= h;
        if (h.PacketId > _highestSystematicId)
            _highestSystematicId = h.PacketId;
        if (h.IsEoi)
            _eoiPacketId = h.PacketId;

        _totalRsCorrectedBytes += packet.CorrectedErrors;
        if (packet.IsErasureRecovered)
            _erasureRecoveredCount++;

        return true;
    }

    public IReadOnlyCollection<SsdvPacket> GetSystematicPackets() => _systematicPackets.Values;

    public IReadOnlyCollection<SsdvPacket> GetErasureFecPackets() => _erasureFecPackets.Values;

    /// <summary>
    /// Captures an immutable snapshot of this session's packets, stats, and timestamps so callers can
    /// reconstruct JPEGs and export archives outside the synchronization lock without concurrent-enumeration races.
    /// </summary>
    public SsdvSessionCapture CaptureSnapshot()
    {
        var systematic = new SsdvPacket[_systematicPackets.Count];
        _systematicPackets.Values.CopyTo(systematic, 0);

        var erasure = new SsdvPacket[_erasureFecPackets.Count];
        _erasureFecPackets.Values.CopyTo(erasure, 0);

        return new SsdvSessionCapture(
            Key,
            GetStats(),
            systematic,
            erasure,
            FirstPacketUtc,
            LastPacketUtc);
    }

    /// <summary>Reconstructs the best available baseline JPEG from all received systematic packets.</summary>
    public byte[] ReconstructJpeg() =>
        _systematicPackets.Count == 0
            ? []
            : SsdvJpegReconstructor.Reconstruct(_systematicPackets.Values);

    /// <summary>Exports all stored packets (systematic + erasure FEC) concatenated for archival/re-decode.</summary>
    public byte[] ExportRawPackets()
    {
        var systematic = new SsdvPacket[_systematicPackets.Count];
        _systematicPackets.Values.CopyTo(systematic, 0);
        var erasure = new SsdvPacket[_erasureFecPackets.Count];
        _erasureFecPackets.Values.CopyTo(erasure, 0);
        return ExportRawPackets(systematic, erasure);
    }

    /// <summary>Concatenates systematic and erasure-FEC packets from an immutable snapshot.</summary>
    public static byte[] ExportRawPackets(
        ReadOnlySpan<SsdvPacket> systematicPackets,
        ReadOnlySpan<SsdvPacket> erasureFecPackets)
    {
        var totalBytes = 0;
        foreach (var p in systematicPackets)
            totalBytes += p.RawBytes.Length;
        foreach (var p in erasureFecPackets)
            totalBytes += p.RawBytes.Length;

        var buffer = new byte[totalBytes];
        var offset = 0;
        foreach (var p in systematicPackets)
        {
            Buffer.BlockCopy(p.RawBytes, 0, buffer, offset, p.RawBytes.Length);
            offset += p.RawBytes.Length;
        }

        foreach (var p in erasureFecPackets)
        {
            Buffer.BlockCopy(p.RawBytes, 0, buffer, offset, p.RawBytes.Length);
            offset += p.RawBytes.Length;
        }

        return buffer;
    }

    public SsdvImageStats GetStats()
    {
        var total = EstimatedTotalPackets;
        var map = new SsdvPacketSlotState[total];
        foreach (var (id, pkt) in _systematicPackets)
        {
            if (id < total)
            {
                map[id] = pkt.IsErasureRecovered
                    ? SsdvPacketSlotState.RecoveredByErasureFec
                    : pkt.CorrectedErrors > 0
                        ? SsdvPacketSlotState.ReceivedRepaired
                        : SsdvPacketSlotState.ReceivedClean;
            }
        }

        var r = _referenceHeader;
        return new SsdvImageStats(
            Callsign: Key.Callsign,
            ImageId: Key.ImageId,
            WidthPixels: r?.WidthPixels ?? 0,
            HeightPixels: r?.HeightPixels ?? 0,
            Quality: r?.Quality ?? 0,
            Subsampling: r?.Subsampling ?? SsdvSubsamplingMode.Yuv420,
            ReceivedPacketCount: _systematicPackets.Count,
            EstimatedTotalPackets: total,
            HasEoi: HasEoi,
            TotalRsCorrectedBytes: _totalRsCorrectedBytes,
            ErasureRecoveredPacketCount: _erasureRecoveredCount,
            PacketMap: map);
    }
}
