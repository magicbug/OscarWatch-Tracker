using System.Buffers.Binary;

namespace OscarWatch.Core.Ssdv.Fec;

/// <summary>Packet geometry for <c>daniestevez/ssdv-fec</c> systematic erasure FEC.</summary>
public enum SsdvErasurePacketFormat
{
    /// <summary>Standard 256-byte No-FEC SSDV (<c>0x55 0x67</c>, 240 data bytes at offset 12).</summary>
    StandardNoFec256,

    /// <summary>Longjiang-2 / DSLWP-B 218-byte SSDV (no sync/type/callsign, 208 data bytes at offset 6).</summary>
    Longjiang218
}

/// <summary>Outcome of attempting erasure FEC recovery.</summary>
public enum SsdvErasureDecodeStatus
{
    Ok,
    NotEnoughPackets,
    UnknownPacketCount,
    NoSystematicPacket,
    InconsistentMetadata
}

/// <summary>
/// Systematic erasure Forward Error Correction over <c>GF(2^16)</c> matching
/// <c>daniestevez/ssdv-fec</c>: reconstructs all <c>k</c> systematic SSDV packets from any
/// <c>k</c> distinct valid systematic + repair packets (flag bit <c>0x40</c>) via Lagrange
/// polynomial interpolation.
/// </summary>
public static class SsdvErasureFecCodec
{
    private const byte EoiFlag = 0x04;
    private const byte FecFlag = 0x40;

    private readonly record struct FormatSpec(
        int PacketLen,
        int DataOffset,
        int DataLen,
        int CrcDataOffset,
        int CrcDataLen,
        int CallsignOffset,
        int CallsignLen,
        int ImageIdOffset,
        bool UseLongjiang2Crc);

    private static FormatSpec SpecFor(SsdvErasurePacketFormat format) => format switch
    {
        SsdvErasurePacketFormat.StandardNoFec256 => new FormatSpec(
            PacketLen: 256,
            DataOffset: 12,
            DataLen: 240,
            CrcDataOffset: 1,
            CrcDataLen: 251,
            CallsignOffset: 2,
            CallsignLen: 4,
            ImageIdOffset: 6,
            UseLongjiang2Crc: false),
        SsdvErasurePacketFormat.Longjiang218 => new FormatSpec(
            PacketLen: 218,
            DataOffset: 6,
            DataLen: 208,
            CrcDataOffset: 0,
            CrcDataLen: 214,
            CallsignOffset: 0,
            CallsignLen: 0,
            ImageIdOffset: 0,
            UseLongjiang2Crc: true),
        _ => throw new ArgumentOutOfRangeException(nameof(format))
    };

    /// <summary>
    /// Encodes a repair (or systematic) packet for <paramref name="packetId"/> from the ordered list of
    /// <c>k</c> systematic packets using Lagrange interpolation over <c>GF(2^16)</c>.
    /// </summary>
    public static byte[] EncodePacket(
        IReadOnlyList<byte[]> systematicPackets,
        ushort packetId,
        SsdvErasurePacketFormat format)
    {
        ArgumentNullException.ThrowIfNull(systematicPackets);
        var k = systematicPackets.Count;
        if (k == 0 || k > ushort.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(systematicPackets), "Need 1..65535 systematic packets.");

        var spec = SpecFor(format);
        if (packetId < k)
        {
            var copy = new byte[spec.PacketLen];
            Buffer.BlockCopy(systematicPackets[packetId], 0, copy, 0, spec.PacketLen);
            return copy;
        }

        // Precompute barycentric weights w_j = 1 / prod_{m != j} (x_j - x_m).
        var weights = new Gf64k[k];
        for (var j = 0; j < k; j++)
            weights[j] = Gf64k.One / ComputeWjInv((ushort)j, (ushort)k);

        var x = new Gf64k(packetId);
        var lx = Gf64k.One;
        for (var j = 0; j < k; j++)
            lx *= x - new Gf64k((ushort)j);

        var output = new byte[spec.PacketLen];
        var first = systematicPackets[0];

        if (format == SsdvErasurePacketFormat.StandardNoFec256)
        {
            output[0] = SsdvPacket.SyncByte;
            output[1] = SsdvPacket.WireTypeBase + (byte)SsdvPacketType.NoFec;
        }

        if (spec.CallsignLen > 0)
            Buffer.BlockCopy(first, spec.CallsignOffset, output, spec.CallsignOffset, spec.CallsignLen);

        output[spec.ImageIdOffset] = first[spec.ImageIdOffset];
        BinaryPrimitives.WriteUInt16BigEndian(output.AsSpan(spec.ImageIdOffset + 1, 2), packetId);
        BinaryPrimitives.WriteUInt16BigEndian(output.AsSpan(spec.ImageIdOffset + 3, 2), (ushort)k);
        var cleanFlags = (byte)(first[spec.ImageIdOffset + 5] & ~(EoiFlag | FecFlag));
        output[spec.ImageIdOffset + 5] = (byte)(cleanFlags | FecFlag);

        var wordCount = spec.DataLen / 2;
        for (var r = 0; r < wordCount; r++)
        {
            var byteOffset = spec.DataOffset + 2 * r;
            var sum = Gf64k.Zero;
            for (var j = 0; j < k; j++)
            {
                var yj = new Gf64k(BinaryPrimitives.ReadUInt16BigEndian(systematicPackets[j].AsSpan(byteOffset, 2)));
                var term = (yj * weights[j]) / (x - new Gf64k((ushort)j));
                sum += term;
            }

            var value = (lx * sum).Value;
            BinaryPrimitives.WriteUInt16BigEndian(output.AsSpan(byteOffset, 2), value);
        }

        WriteCrc(output, spec);
        return output;
    }

    /// <summary>
    /// Recovers all <c>k</c> systematic packets from any collection of valid systematic and erasure FEC
    /// packets for a single image. Input packets may be out of order, contain duplicates, or include
    /// bad-CRC packets (which are ignored).
    /// </summary>
    public static SsdvErasureDecodeStatus TryDecode(
        IReadOnlyList<byte[]> inputPackets,
        SsdvErasurePacketFormat format,
        out byte[][] recoveredSystematicPackets)
    {
        ArgumentNullException.ThrowIfNull(inputPackets);
        recoveredSystematicPackets = [];
        var spec = SpecFor(format);

        // 1. Filter valid-CRC packets and deduplicate by PacketId.
        var uniqueById = new Dictionary<ushort, byte[]>();
        foreach (var pkt in inputPackets)
        {
            if (pkt is null || pkt.Length != spec.PacketLen)
                continue;
            if (!IsCrcValid(pkt, spec))
                continue;

            var packetId = BinaryPrimitives.ReadUInt16BigEndian(pkt.AsSpan(spec.ImageIdOffset + 1, 2));
            uniqueById.TryAdd(packetId, pkt);
        }

        if (uniqueById.Count == 0)
            return SsdvErasureDecodeStatus.NotEnoughPackets;

        var valid = uniqueById.Values.ToArray();

        // 2. Determine k (number of systematic packets) from EOI packet and/or FEC packets.
        ushort? eoiId = null;
        ushort? fecK = null;
        foreach (var pkt in valid)
        {
            var flags = pkt[spec.ImageIdOffset + 5];
            var isFec = (flags & FecFlag) != 0;
            var isEoi = (flags & EoiFlag) != 0;
            var packetId = BinaryPrimitives.ReadUInt16BigEndian(pkt.AsSpan(spec.ImageIdOffset + 1, 2));

            if (isEoi)
            {
                if (isFec || eoiId.HasValue)
                    return SsdvErasureDecodeStatus.InconsistentMetadata;
                eoiId = packetId;
            }

            if (isFec)
            {
                var kField = BinaryPrimitives.ReadUInt16BigEndian(pkt.AsSpan(spec.ImageIdOffset + 3, 2));
                if (kField == 0 || (fecK.HasValue && fecK.Value != kField))
                    return SsdvErasureDecodeStatus.InconsistentMetadata;
                fecK = kField;
            }
        }

        int k;
        if (eoiId.HasValue && fecK.HasValue)
        {
            if (eoiId.Value + 1 != fecK.Value)
                return SsdvErasureDecodeStatus.InconsistentMetadata;
            k = fecK.Value;
        }
        else if (eoiId.HasValue)
        {
            k = eoiId.Value + 1;
        }
        else if (fecK.HasValue)
        {
            k = fecK.Value;
        }
        else
        {
            return SsdvErasureDecodeStatus.UnknownPacketCount;
        }

        if (k <= 0 || valid.Length < k)
            return SsdvErasureDecodeStatus.NotEnoughPackets;

        // 3. Validate consistent ImageId, flags (excluding EOI & FEC), and extract width/height from a systematic packet.
        var imageId = valid[0][spec.ImageIdOffset];
        var cleanFlags = (byte)(valid[0][spec.ImageIdOffset + 5] & ~(EoiFlag | FecFlag));
        byte? widthMcu = null;
        byte? heightMcu = null;
        byte[]? callsignBytes = spec.CallsignLen > 0 ? valid[0][spec.CallsignOffset..(spec.CallsignOffset + spec.CallsignLen)] : null;

        foreach (var pkt in valid)
        {
            var flags = pkt[spec.ImageIdOffset + 5];
            var isFec = (flags & FecFlag) != 0;
            var packetId = BinaryPrimitives.ReadUInt16BigEndian(pkt.AsSpan(spec.ImageIdOffset + 1, 2));

            if (pkt[spec.ImageIdOffset] != imageId)
                return SsdvErasureDecodeStatus.InconsistentMetadata;
            if ((byte)(flags & ~(EoiFlag | FecFlag)) != cleanFlags)
                return SsdvErasureDecodeStatus.InconsistentMetadata;

            if (!isFec)
            {
                if (packetId >= k)
                    return SsdvErasureDecodeStatus.InconsistentMetadata;

                var w = pkt[spec.ImageIdOffset + 3];
                var h = pkt[spec.ImageIdOffset + 4];
                if (widthMcu.HasValue && (widthMcu.Value != w || heightMcu!.Value != h))
                    return SsdvErasureDecodeStatus.InconsistentMetadata;
                widthMcu = w;
                heightMcu = h;
            }
            else if (packetId < k)
            {
                return SsdvErasureDecodeStatus.InconsistentMetadata;
            }
        }

        if (!widthMcu.HasValue || !heightMcu.HasValue)
            return SsdvErasureDecodeStatus.NoSystematicPacket;

        // 4. Copy already-received systematic packets into output slots.
        var output = new byte[k][];
        var present = new bool[k];
        var presentCount = 0;
        foreach (var pkt in valid)
        {
            var isFec = (pkt[spec.ImageIdOffset + 5] & FecFlag) != 0;
            if (isFec)
                continue;

            var id = BinaryPrimitives.ReadUInt16BigEndian(pkt.AsSpan(spec.ImageIdOffset + 1, 2));
            output[id] = (byte[])pkt.Clone();
            if (!present[id])
            {
                present[id] = true;
                presentCount++;
            }
        }

        if (presentCount == k)
        {
            recoveredSystematicPackets = output;
            return SsdvErasureDecodeStatus.Ok;
        }

        // 5. Lagrange interpolation using the first k distinct valid packets.
        var basis = valid.AsSpan(0, k);
        var basisIds = new ushort[k];
        for (var j = 0; j < k; j++)
            basisIds[j] = BinaryPrimitives.ReadUInt16BigEndian(basis[j].AsSpan(spec.ImageIdOffset + 1, 2));

        var wordCount = spec.DataLen / 2;
        var scaledData = new Gf64k[k, wordCount];
        for (var j = 0; j < k; j++)
        {
            var xj = new Gf64k(basisIds[j]);
            var wjInv = Gf64k.One;
            for (var m = 0; m < k; m++)
            {
                if (m != j)
                    wjInv *= xj - new Gf64k(basisIds[m]);
            }

            var wj = Gf64k.One / wjInv;
            for (var r = 0; r < wordCount; r++)
            {
                var yj = new Gf64k(BinaryPrimitives.ReadUInt16BigEndian(basis[j].AsSpan(spec.DataOffset + 2 * r, 2)));
                scaledData[j, r] = yj * wj;
            }
        }

        for (var missingId = 0; missingId < k; missingId++)
        {
            if (present[missingId])
                continue;

            var x = new Gf64k((ushort)missingId);
            var lx = Gf64k.One;
            for (var j = 0; j < k; j++)
                lx *= x - new Gf64k(basisIds[j]);

            var pkt = new byte[spec.PacketLen];
            if (format == SsdvErasurePacketFormat.StandardNoFec256)
            {
                pkt[0] = SsdvPacket.SyncByte;
                pkt[1] = SsdvPacket.WireTypeBase + (byte)SsdvPacketType.NoFec;
            }

            if (callsignBytes is not null)
                Buffer.BlockCopy(callsignBytes, 0, pkt, spec.CallsignOffset, callsignBytes.Length);

            pkt[spec.ImageIdOffset] = imageId;
            BinaryPrimitives.WriteUInt16BigEndian(pkt.AsSpan(spec.ImageIdOffset + 1, 2), (ushort)missingId);
            pkt[spec.ImageIdOffset + 3] = widthMcu.Value;
            pkt[spec.ImageIdOffset + 4] = heightMcu.Value;
            pkt[spec.ImageIdOffset + 5] = missingId == k - 1 ? (byte)(cleanFlags | EoiFlag) : cleanFlags;

            for (var r = 0; r < wordCount; r++)
            {
                var sum = Gf64k.Zero;
                for (var j = 0; j < k; j++)
                    sum += scaledData[j, r] / (x - new Gf64k(basisIds[j]));

                BinaryPrimitives.WriteUInt16BigEndian(pkt.AsSpan(spec.DataOffset + 2 * r, 2), (lx * sum).Value);
            }

            WriteCrc(pkt, spec);
            output[missingId] = pkt;
        }

        recoveredSystematicPackets = output;
        return SsdvErasureDecodeStatus.Ok;
    }

    /// <summary>
    /// Converts a validated 218-byte Longjiang-2 systematic packet into a standard 256-byte
    /// Normal-FEC <see cref="SsdvPacket"/> (<c>0x55 0x66</c>) with regenerated CRC-32 and
    /// CCSDS RS(255,223) parity so it decodes in <see cref="SsdvJpegReconstructor"/> and
    /// round-trips cleanly through saved 256-byte <c>.ssdv</c> archives.
    /// </summary>
    public static bool TryConvertLongjiang2ToStandardPacket(
        ReadOnlySpan<byte> longjiang2Packet,
        string callsign,
        out SsdvPacket? standardPacket,
        bool isErasureRecovered = false)
    {
        standardPacket = null;
        var spec = SpecFor(SsdvErasurePacketFormat.Longjiang218);
        if (longjiang2Packet.Length != spec.PacketLen || !IsCrcValid(longjiang2Packet, spec))
            return false;

        var flags = longjiang2Packet[5];
        if ((flags & FecFlag) != 0)
            return false;

        // Longjiang-2 carries an exact 205-byte JPEG payload (bytes 9..213), matching standard 256-byte Normal-FEC (0x66).
        var raw = new byte[SsdvPacket.StandardPacketSize];
        raw[0] = SsdvPacket.SyncByte;
        raw[1] = SsdvPacket.WireTypeBase + (byte)SsdvPacketType.NormalFec;
        BinaryPrimitives.WriteUInt32BigEndian(raw.AsSpan(2, 4), SsdvCallsignCodec.Encode(callsign));
        // Copy bytes 0..213 (image_id, packet_id, width, height, flags, mcu_offset, mcu_id, 205 payload bytes) to raw[6..219].
        longjiang2Packet.Slice(0, 214).CopyTo(raw.AsSpan(6, 214));

        const int crcOffset = SsdvPacket.StandardPacketSize - SsdvPacket.ReedSolomonSize - SsdvPacket.CrcSize; // 220
        var crc = SsdvCrc32.Compute(raw.AsSpan(1, crcOffset - 1));
        BinaryPrimitives.WriteUInt32BigEndian(raw.AsSpan(crcOffset, SsdvPacket.CrcSize), crc);
        CcsdsReedSolomon255.Encode(
            raw.AsSpan(1, SsdvPacket.StandardPacketSize - 1 - SsdvPacket.ReedSolomonSize),
            raw.AsSpan(SsdvPacket.StandardPacketSize - SsdvPacket.ReedSolomonSize, SsdvPacket.ReedSolomonSize));

        if (!SsdvPacketParser.TryParsePacket(raw, out var parsed) || parsed is null)
            return false;

        standardPacket = new SsdvPacket(parsed.Header, parsed.RawBytes, parsed.CorrectedErrors, isErasureRecovered);
        return true;
    }

    private static Gf64k ComputeWjInv(ushort j, ushort k)
    {
        var xj = new Gf64k(j);
        var prod = Gf64k.One;
        for (ushort m = 0; m < k; m++)
        {
            if (m != j)
                prod *= xj - new Gf64k(m);
        }

        return prod;
    }

    private static bool IsCrcValid(ReadOnlySpan<byte> packet, FormatSpec spec)
    {
        var crcData = packet.Slice(spec.CrcDataOffset, spec.CrcDataLen);
        var computed = spec.UseLongjiang2Crc
            ? SsdvCrc32.ComputeLongjiang2(crcData)
            : SsdvCrc32.Compute(crcData);
        var expected = BinaryPrimitives.ReadUInt32BigEndian(
            packet.Slice(spec.CrcDataOffset + spec.CrcDataLen, SsdvPacket.CrcSize));
        return computed == expected;
    }

    private static void WriteCrc(Span<byte> packet, FormatSpec spec)
    {
        var crcData = packet.Slice(spec.CrcDataOffset, spec.CrcDataLen);
        var computed = spec.UseLongjiang2Crc
            ? SsdvCrc32.ComputeLongjiang2(crcData)
            : SsdvCrc32.Compute(crcData);
        BinaryPrimitives.WriteUInt32BigEndian(
            packet.Slice(spec.CrcDataOffset + spec.CrcDataLen, SsdvPacket.CrcSize),
            computed);
    }
}
