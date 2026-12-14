namespace OscarWatch.Core.Ssdv;

/// <summary>Standard SSDV packet types (<c>0x66 + type</c> on the wire).</summary>
public enum SsdvPacketType : byte
{
    /// <summary>Normal mode with 32-byte CCSDS Reed-Solomon FEC (<c>0x66</c>).</summary>
    NormalFec = 0,

    /// <summary>No-FEC mode (<c>0x67</c>).</summary>
    NoFec = 1
}

/// <summary>JPEG chroma subsampling mode encoded in bits 1..0 of the SSDV flags byte.</summary>
public enum SsdvSubsamplingMode : byte
{
    /// <summary>2x2 (4:2:0, 4 Y blocks + Cb + Cr per MCU; SOF0 sampling 0x22).</summary>
    Yuv420 = 0,

    /// <summary>1x2 (4:2:2 vertical, 2 Y blocks + Cb + Cr per MCU; SOF0 sampling 0x12).</summary>
    Yuv422Vertical = 1,

    /// <summary>2x1 (4:2:2 horizontal, 2 Y blocks + Cb + Cr per MCU; SOF0 sampling 0x21).</summary>
    Yuv422Horizontal = 2,

    /// <summary>1x1 (4:4:4, 1 Y block + Cb + Cr per MCU; SOF0 sampling 0x11).</summary>
    Yuv444 = 3
}

/// <summary>Decoded header fields from a standard SSDV packet.</summary>
public readonly record struct SsdvPacketHeader(
    SsdvPacketType Type,
    uint CallsignCode,
    string Callsign,
    byte ImageId,
    ushort PacketId,
    int WidthPixels,
    int HeightPixels,
    byte WidthMcu,
    byte HeightMcu,
    bool IsEoi,
    bool IsErasureFec,
    byte Quality,
    SsdvSubsamplingMode Subsampling,
    byte Flags,
    byte McuOffset,
    ushort McuId,
    int McuCount,
    int PacketSize,
    int PayloadSize)
{
    /// <summary>Sentinel value for <see cref="McuId"/> when no new MCU starts inside this packet.</summary>
    public const ushort NoMcuSentinel = 0xFFFF;
}

/// <summary>A validated (and optionally Reed-Solomon repaired) SSDV packet.</summary>
public sealed class SsdvPacket
{
    public const int StandardPacketSize = 256;
    public const int HeaderSize = 15;
    public const int CrcSize = 4;
    public const int ReedSolomonSize = 32;
    public const byte SyncByte = 0x55;
    public const byte WireTypeBase = 0x66;

    public SsdvPacket(SsdvPacketHeader header, byte[] rawBytes, int correctedErrors = 0, bool isErasureRecovered = false)
    {
        ArgumentNullException.ThrowIfNull(rawBytes);
        Header = header;
        RawBytes = rawBytes;
        CorrectedErrors = correctedErrors;
        IsErasureRecovered = isErasureRecovered;
    }

    public SsdvPacketHeader Header { get; }
    public byte[] RawBytes { get; }
    public int CorrectedErrors { get; }
    public bool IsErasureRecovered { get; }

    public ReadOnlySpan<byte> Payload => RawBytes.AsSpan(HeaderSize, Header.PayloadSize);
}
