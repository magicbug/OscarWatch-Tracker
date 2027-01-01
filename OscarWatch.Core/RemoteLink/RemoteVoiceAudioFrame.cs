using System.Buffers.Binary;

namespace OscarWatch.Core.RemoteLink;

/// <summary>
/// Binary Remote Link voice frame. Header is 16 bytes, little-endian, then one Opus packet.
/// </summary>
public readonly struct RemoteVoiceAudioFrame
{
    public const byte HeaderVersion = 1;
    public const int HeaderBytes = 16;
    public const int MaxPacketBytes = 1024;
    public const byte DirectionRx = 1;
    public const byte DirectionTx = 2;

    public RemoteVoiceAudioFrame(
        byte direction,
        byte peak,
        ushort sequence,
        uint timestampMs,
        ReadOnlyMemory<byte> payload)
    {
        Direction = direction;
        Peak = peak;
        Sequence = sequence;
        TimestampMs = timestampMs;
        Payload = payload;
    }

    public byte Direction { get; }
    public byte Peak { get; }
    public ushort Sequence { get; }
    public uint TimestampMs { get; }
    public ReadOnlyMemory<byte> Payload { get; }

    public bool IsRx => Direction == DirectionRx;
    public bool IsTx => Direction == DirectionTx;

    public static byte PeakToByte(double level0To1)
    {
        if (!double.IsFinite(level0To1) || level0To1 <= 0)
            return 0;
        if (level0To1 >= 1)
            return 255;
        return (byte)Math.Clamp((int)Math.Round(level0To1 * 255.0), 0, 255);
    }

    public static double PeakFromByte(byte peak) => peak / 255.0;

    public static bool TryParse(ReadOnlySpan<byte> frame, out RemoteVoiceAudioFrame parsed)
    {
        parsed = default;
        if (frame.Length < HeaderBytes)
            return false;
        if (frame[0] != HeaderVersion)
            return false;

        var direction = frame[1];
        if (direction is not DirectionRx and not DirectionTx)
            return false;

        var payloadLength = BinaryPrimitives.ReadUInt16LittleEndian(frame[10..]);
        if (payloadLength == 0 || payloadLength > MaxPacketBytes)
            return false;
        if (frame.Length != HeaderBytes + payloadLength)
            return false;

        parsed = new RemoteVoiceAudioFrame(
            direction,
            frame[2],
            BinaryPrimitives.ReadUInt16LittleEndian(frame[4..]),
            BinaryPrimitives.ReadUInt32LittleEndian(frame[6..]),
            frame.Slice(HeaderBytes, payloadLength).ToArray());
        return true;
    }

    public byte[] ToArray()
    {
        var payload = Payload.Span;
        var bytes = new byte[HeaderBytes + payload.Length];
        bytes[0] = HeaderVersion;
        bytes[1] = Direction;
        bytes[2] = Peak;
        bytes[3] = 0;
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(4), Sequence);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(6), TimestampMs);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(10), (ushort)payload.Length);
        payload.CopyTo(bytes.AsSpan(HeaderBytes));
        return bytes;
    }
}
