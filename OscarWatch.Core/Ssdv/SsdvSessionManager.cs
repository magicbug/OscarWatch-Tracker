using OscarWatch.Core.Ssdv.Fec;

namespace OscarWatch.Core.Ssdv;

/// <summary>
/// Coordinates active <see cref="SsdvImageSession"/>s across interleaved or multi-pass
/// transmissions, automatically invoking <see cref="SsdvErasureFecCodec"/> when enough
/// erasure FEC packets arrive to recover missing systematic packets.
/// </summary>
public sealed class SsdvSessionManager
{
    private readonly Dictionary<SsdvImageKey, SsdvImageSession> _sessions = new();
    private readonly Dictionary<(string Callsign, int RawImageId), SsdvImageKey> _activeKeys = new();
    private readonly Dictionary<(string Callsign, int RawImageId), List<SsdvImageKey>> _generationsByBaseId = new();
    private readonly Dictionary<(string Callsign, int RawImageId), int> _nextGeneration = new();
    private readonly List<SsdvImageKey> _order = [];

    public SsdvImageKey? ActiveKey { get; private set; }
    public int TotalValidPackets { get; private set; }
    public int TotalRsCorrectedBytes { get; private set; }
    public int TotalErasureRecoveredPackets { get; private set; }

    public IReadOnlyList<SsdvImageSession> Sessions =>
        _order.Select(k => _sessions[k]).ToArray();

    public SsdvImageSession? ActiveSession =>
        ActiveKey is { } key && _sessions.TryGetValue(key, out var session) ? session : null;

    /// <summary>
    /// Scans raw bytes (e.g. a UDP datagram or an imported <c>.ssdv</c>/<c>.bin</c> file), extracts
    /// all valid standard SSDV packets, and ingests them into their corresponding image sessions.
    /// Returns the keys of all sessions that changed.
    /// </summary>
    public IReadOnlyList<SsdvImageKey> IngestRawBytes(
        ReadOnlySpan<byte> bytes,
        DateTime? receivedUtc = null,
        int packetSize = SsdvPacket.StandardPacketSize)
    {
        var extracted = new List<SsdvPacket>();
        SsdvPacketParser.ExtractPackets(bytes, extracted, packetSize);
        if (extracted.Count == 0)
            return [];

        var changed = new HashSet<SsdvImageKey>();
        foreach (var pkt in extracted)
        {
            if (IngestPacket(pkt, receivedUtc) is { } key)
                changed.Add(key);
        }

        return changed.ToArray();
    }

    /// <summary>
    /// Ingests a single validated <see cref="SsdvPacket"/>. Returns the updated
    /// <see cref="SsdvImageKey"/> if the session changed, or <see langword="null"/> if it was a duplicate.
    /// </summary>
    public SsdvImageKey? IngestPacket(SsdvPacket packet, DateTime? receivedUtc = null)
    {
        ArgumentNullException.ThrowIfNull(packet);

        var baseId = (packet.Header.Callsign, (int)packet.Header.ImageId);
        SsdvImageKey key;
        SsdvImageSession session;

        // 1) Always check exact retransmission matches across all retained generations first so an
        //    older generation's retransmitted packet never leaks into a newer generation's empty slot.
        if (TryFindIdenticalRetainedSession(baseId, packet, out var exactKey, out var exactSession))
        {
            key = exactKey;
            session = exactSession;
        }
        else if (_activeKeys.TryGetValue(baseId, out var currentKey)
            && _sessions.TryGetValue(currentKey, out var currentSession)
            && !currentSession.ConflictsWith(packet))
        {
            key = currentKey;
            session = currentSession;
        }
        else if (TryFindCompatibleRetainedSession(baseId, packet, out var retainedKey, out var retainedSession))
        {
            key = retainedKey;
            session = retainedSession;
        }
        else
        {
            _nextGeneration.TryGetValue(baseId, out var gen);
            _nextGeneration[baseId] = gen + 1;
            key = new SsdvImageKey(packet.Header.Callsign, packet.Header.ImageId, gen);
            session = new SsdvImageSession(key);
            _sessions[key] = session;
            _activeKeys[baseId] = key;
            if (!_generationsByBaseId.TryGetValue(baseId, out var genList))
            {
                genList = [];
                _generationsByBaseId[baseId] = genList;
            }

            genList.Add(key);
            _order.Add(key);
        }

        var changed = session.AddPacket(packet, receivedUtc);
        if (!changed)
            return null;

        TotalValidPackets++;
        TotalRsCorrectedBytes += packet.CorrectedErrors;
        ActiveKey = key;

        TryRunErasureRecovery(session, receivedUtc);
        return key;
    }

    public bool TryGetSession(SsdvImageKey key, out SsdvImageSession? session) =>
        _sessions.TryGetValue(key, out session);

    public void Clear()
    {
        _sessions.Clear();
        _activeKeys.Clear();
        _generationsByBaseId.Clear();
        _nextGeneration.Clear();
        _order.Clear();
        ActiveKey = null;
        TotalValidPackets = 0;
        TotalRsCorrectedBytes = 0;
        TotalErasureRecoveredPackets = 0;
    }

    private bool TryFindIdenticalRetainedSession(
        (string Callsign, int RawImageId) baseId,
        SsdvPacket packet,
        out SsdvImageKey matchedKey,
        out SsdvImageSession matchedSession)
    {
        matchedKey = default;
        matchedSession = null!;
        if (!_generationsByBaseId.TryGetValue(baseId, out var keys) || keys.Count == 0)
            return false;

        for (var i = keys.Count - 1; i >= 0; i--)
        {
            var k = keys[i];
            if (_sessions.TryGetValue(k, out var s) && s.HasIdenticalPacket(packet))
            {
                matchedKey = k;
                matchedSession = s;
                return true;
            }
        }

        return false;
    }

    private bool TryFindCompatibleRetainedSession(
        (string Callsign, int RawImageId) baseId,
        SsdvPacket packet,
        out SsdvImageKey matchedKey,
        out SsdvImageSession matchedSession)
    {
        matchedKey = default;
        matchedSession = null!;
        if (!_generationsByBaseId.TryGetValue(baseId, out var keys) || keys.Count == 0)
            return false;

        for (var i = keys.Count - 1; i >= 0; i--)
        {
            var k = keys[i];
            if (_sessions.TryGetValue(k, out var s) && !s.ConflictsWith(packet))
            {
                matchedKey = k;
                matchedSession = s;
                return true;
            }
        }

        return false;
    }

    private void TryRunErasureRecovery(SsdvImageSession session, DateTime? receivedUtc)
    {
        if (session.IsComplete || session.ErasureFecPacketCount == 0)
            return;

        // Collect all 256-byte No-FEC packets (systematic + erasure FEC) for this image.
        var candidates = new List<byte[]>(session.SystematicPacketCount + session.ErasureFecPacketCount);
        foreach (var p in session.GetSystematicPackets())
        {
            if (p.Header.Type == SsdvPacketType.NoFec && p.RawBytes.Length == SsdvPacket.StandardPacketSize)
                candidates.Add(p.RawBytes);
        }

        foreach (var p in session.GetErasureFecPackets())
        {
            if (p.Header.Type == SsdvPacketType.NoFec && p.RawBytes.Length == SsdvPacket.StandardPacketSize)
                candidates.Add(p.RawBytes);
        }

        if (candidates.Count == 0)
            return;

        var status = SsdvErasureFecCodec.TryDecode(
            candidates,
            SsdvErasurePacketFormat.StandardNoFec256,
            out var recovered);

        if (status != SsdvErasureDecodeStatus.Ok)
            return;

        foreach (var raw in recovered)
        {
            if (!SsdvPacketParser.TryParsePacket(raw, out var parsed) || parsed is null)
                continue;

            var wrapped = new SsdvPacket(parsed.Header, parsed.RawBytes, parsed.CorrectedErrors, isErasureRecovered: true);
            if (session.AddPacket(wrapped, receivedUtc))
                TotalErasureRecoveredPackets++;
        }
    }
}
