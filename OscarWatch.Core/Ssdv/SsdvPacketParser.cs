using System.Buffers.Binary;
using OscarWatch.Core.Ssdv.Fec;

namespace OscarWatch.Core.Ssdv;

/// <summary>
/// Validates, Reed-Solomon corrects, and parses standard SSDV packets (<c>0x66</c> FEC and
/// <c>0x67</c> No-FEC) matching <c>fsphil/ssdv</c> <c>ssdv_dec_is_packet</c> and <c>ssdv_dec_header</c>.
/// </summary>
public static class SsdvPacketParser
{
    public const int MinFecPacketSize = SsdvPacket.HeaderSize + SsdvPacket.CrcSize + SsdvPacket.ReedSolomonSize + 1; // 52
    public const int MinNoFecPacketSize = SsdvPacket.HeaderSize + SsdvPacket.CrcSize + 1; // 20

    /// <summary>
    /// Attempts to validate (and Reed-Solomon repair when needed) a single raw SSDV packet.
    /// Works on a copy so <paramref name="rawPacket"/> is never mutated.
    /// </summary>
    public static bool TryParsePacket(ReadOnlySpan<byte> rawPacket, out SsdvPacket? packet)
    {
        packet = null;
        var packetSize = rawPacket.Length;
        if (packetSize < MinNoFecPacketSize || packetSize > SsdvPacket.StandardPacketSize)
            return false;

        var copy = rawPacket.ToArray();
        copy[0] = SsdvPacket.SyncByte;

        SsdvPacketType? validatedType = null;
        var correctedErrors = 0;

        // 1. Check clean No-FEC packet (0x67).
        if (copy[1] == SsdvPacket.WireTypeBase + (byte)SsdvPacketType.NoFec)
        {
            var payloadSize = packetSize - SsdvPacket.HeaderSize - SsdvPacket.CrcSize;
            var crcDataLen = SsdvPacket.HeaderSize + payloadSize - 1;
            if (HasValidCrc(copy, crcDataLen))
                validatedType = SsdvPacketType.NoFec;
        }
        // 2. Check clean Normal FEC packet (0x66) before invoking RS decoding.
        else if (copy[1] == SsdvPacket.WireTypeBase + (byte)SsdvPacketType.NormalFec && packetSize >= MinFecPacketSize)
        {
            var payloadSize = packetSize - SsdvPacket.HeaderSize - SsdvPacket.CrcSize - SsdvPacket.ReedSolomonSize;
            var crcDataLen = SsdvPacket.HeaderSize + payloadSize - 1;
            if (HasValidCrc(copy, crcDataLen))
                validatedType = SsdvPacketType.NormalFec;
        }

        // 3. Attempt CCSDS RS(255,223) correction for Normal FEC packets (even if byte 1 was corrupted).
        if (validatedType is null && packetSize >= MinFecPacketSize)
        {
            var payloadSize = packetSize - SsdvPacket.HeaderSize - SsdvPacket.CrcSize - SsdvPacket.ReedSolomonSize;
            var crcDataLen = SsdvPacket.HeaderSize + payloadSize - 1;

            copy[1] = SsdvPacket.WireTypeBase + (byte)SsdvPacketType.NormalFec;
            var pad = SsdvPacket.StandardPacketSize - packetSize;
            var errors = CcsdsReedSolomon255.Decode(copy.AsSpan(1, packetSize - 1), pad);
            if (errors >= 0 && HasValidCrc(copy, crcDataLen))
            {
                correctedErrors = errors;
                validatedType = SsdvPacketType.NormalFec;
            }
        }

        if (validatedType is null)
            return false;

        if (!TryParseHeader(copy, out var header))
            return false;

        if (header.Type != validatedType.Value)
            return false;

        // For non-erasure-FEC systematic SSDV packets, enforce fsphil/ssdv header sanity checks.
        if (!header.IsErasureFec)
        {
            if (header.WidthMcu == 0 || header.HeightMcu == 0)
                return false;

            if (header.McuId != SsdvPacketHeader.NoMcuSentinel)
            {
                if (header.McuId >= header.McuCount)
                    return false;
                if (header.McuOffset >= header.PayloadSize)
                    return false;
            }
        }
        else
        {
            // daniestevez/ssdv-fec repair packet: bytes 9..10 hold the 16-bit systematic count k,
            // EOI must not be set, and repair packet IDs must be >= k.
            var k = (header.WidthMcu << 8) | header.HeightMcu;
            if (header.IsEoi || k == 0 || header.PacketId < k)
                return false;
        }

        packet = new SsdvPacket(header, copy, correctedErrors);
        return true;
    }

    /// <summary>Parses header fields from a packet buffer without running FEC or CRC checks.</summary>
    public static bool TryParseHeader(ReadOnlySpan<byte> rawPacket, out SsdvPacketHeader header)
    {
        header = default;
        var packetSize = rawPacket.Length;
        if (packetSize < MinNoFecPacketSize || packetSize > SsdvPacket.StandardPacketSize)
            return false;

        var rawType = rawPacket[1];
        SsdvPacketType type;
        int payloadSize;
        if (rawType == SsdvPacket.WireTypeBase + (byte)SsdvPacketType.NormalFec)
        {
            if (packetSize < MinFecPacketSize)
                return false;
            type = SsdvPacketType.NormalFec;
            payloadSize = packetSize - SsdvPacket.HeaderSize - SsdvPacket.CrcSize - SsdvPacket.ReedSolomonSize;
        }
        else if (rawType == SsdvPacket.WireTypeBase + (byte)SsdvPacketType.NoFec)
        {
            type = SsdvPacketType.NoFec;
            payloadSize = packetSize - SsdvPacket.HeaderSize - SsdvPacket.CrcSize;
        }
        else
        {
            return false;
        }

        var callsignCode = BinaryPrimitives.ReadUInt32BigEndian(rawPacket.Slice(2, 4));
        var callsign = SsdvCallsignCodec.Decode(callsignCode);
        var imageId = rawPacket[6];
        var packetId = BinaryPrimitives.ReadUInt16BigEndian(rawPacket.Slice(7, 2));
        var widthMcu = rawPacket[9];
        var heightMcu = rawPacket[10];
        var flags = rawPacket[11];
        var isEoi = ((flags >> 2) & 1) != 0;
        var isErasureFec = (flags & 0x40) != 0;
        var quality = (byte)(((flags >> 3) & 7) ^ 4);
        var subsampling = (SsdvSubsamplingMode)(flags & 0x03);
        var mcuOffset = rawPacket[12];
        var mcuId = BinaryPrimitives.ReadUInt16BigEndian(rawPacket.Slice(13, 2));

        var mcuCount = widthMcu * heightMcu;
        if (subsampling is SsdvSubsamplingMode.Yuv422Vertical or SsdvSubsamplingMode.Yuv422Horizontal)
            mcuCount *= 2;
        else if (subsampling == SsdvSubsamplingMode.Yuv444)
            mcuCount *= 4;

        header = new SsdvPacketHeader(
            Type: type,
            CallsignCode: callsignCode,
            Callsign: callsign,
            ImageId: imageId,
            PacketId: packetId,
            WidthPixels: widthMcu << 4,
            HeightPixels: heightMcu << 4,
            WidthMcu: widthMcu,
            HeightMcu: heightMcu,
            IsEoi: isEoi,
            IsErasureFec: isErasureFec,
            Quality: quality,
            Subsampling: subsampling,
            Flags: flags,
            McuOffset: mcuOffset,
            McuId: mcuId,
            McuCount: mcuCount,
            PacketSize: packetSize,
            PayloadSize: payloadSize);
        return true;
    }

    /// <summary>
    /// Scans an arbitrary byte stream (such as a raw <c>.ssdv</c> or <c>.bin</c> capture with optional
    /// leading <c>0x55</c> sync padding or noise) and extracts all valid SSDV packets.
    /// </summary>
    public static int ExtractPackets(
        ReadOnlySpan<byte> stream,
        List<SsdvPacket> output,
        int packetSize = SsdvPacket.StandardPacketSize) =>
        ExtractPackets(stream, output, out _, packetSize);

    /// <summary>
    /// Scans an arbitrary byte stream, extracts all valid SSDV packets, and reports the end offset
    /// (<paramref name="consumedBytes"/>) of the final extracted packet so callers can retain trailing
    /// partial packet bytes across chunk boundaries.
    /// </summary>
    public static int ExtractPackets(
        ReadOnlySpan<byte> stream,
        List<SsdvPacket> output,
        out int consumedBytes,
        int packetSize = SsdvPacket.StandardPacketSize)
    {
        ArgumentNullException.ThrowIfNull(output);
        if (packetSize < MinNoFecPacketSize || packetSize > SsdvPacket.StandardPacketSize)
            throw new ArgumentOutOfRangeException(nameof(packetSize));

        var found = 0;
        var offset = 0;
        consumedBytes = 0;
        while (offset + packetSize <= stream.Length)
        {
            // Always attempt parsing on packet-aligned boundaries relative to the last validated
            // packet (or buffer start before any packet) so RS(255,223) can repair packets whose
            // sync and type bytes were both corrupted; apply fast-skip only on unaligned offsets.
            if (((offset - consumedBytes) % packetSize) != 0
                && stream[offset] != SsdvPacket.SyncByte
                && stream[offset + 1] != SsdvPacket.WireTypeBase
                && stream[offset + 1] != SsdvPacket.WireTypeBase + 1)
            {
                offset++;
                continue;
            }

            if (TryParsePacket(stream.Slice(offset, packetSize), out var packet) && packet is not null)
            {
                output.Add(packet);
                found++;
                offset += packetSize;
                consumedBytes = offset;
            }
            else
            {
                offset++;
            }
        }

        return found;
    }

    private static bool HasValidCrc(ReadOnlySpan<byte> packet, int crcDataLen)
    {
        var computed = SsdvCrc32.Compute(packet.Slice(1, crcDataLen));
        var expected = BinaryPrimitives.ReadUInt32BigEndian(packet.Slice(1 + crcDataLen, SsdvPacket.CrcSize));
        return computed == expected;
    }
}
