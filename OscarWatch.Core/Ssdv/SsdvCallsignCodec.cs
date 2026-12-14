namespace OscarWatch.Core.Ssdv;

/// <summary>
/// Base-40 alphanumeric callsign codec used in standard 256-byte SSDV packet headers
/// (up to 6 characters packed into an unsigned 32-bit big-endian integer).
/// Matches <c>fsphil/ssdv</c> <c>encode_callsign</c> and <c>decode_callsign</c>.
/// </summary>
public static class SsdvCallsignCodec
{
    public const int MaxLength = 6;
    public const uint MaxValidCode = 0xF423FFFFu; // 40^6 - 1

    public static uint Encode(ReadOnlySpan<char> callsign)
    {
        var len = Math.Min(callsign.Length, MaxLength);
        uint code = 0;
        for (var i = len - 1; i >= 0; i--)
        {
            code *= 40;
            var ch = callsign[i];
            if (ch is >= 'A' and <= 'Z')
                code += (uint)(ch - 'A' + 14);
            else if (ch is >= 'a' and <= 'z')
                code += (uint)(ch - 'a' + 14);
            else if (ch is >= '0' and <= '9')
                code += (uint)(ch - '0' + 1);
        }

        return code;
    }

    public static string Decode(uint code)
    {
        if (code > MaxValidCode || code == 0)
            return "";

        Span<char> chars = stackalloc char[MaxLength];
        var count = 0;
        while (code > 0 && count < MaxLength)
        {
            var digit = code % 40;
            chars[count++] = digit switch
            {
                0 => '-',
                < 11 => (char)('0' + digit - 1),
                < 14 => '-',
                _ => (char)('A' + digit - 14)
            };
            code /= 40;
        }

        return new string(chars[..count]);
    }
}
