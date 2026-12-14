namespace OscarWatch.Core.Ssdv;

/// <summary>
/// IEEE 802.3 CRC-32 (<c>0xEDB88320</c>) used by <c>fsphil/ssdv</c> and
/// <c>daniestevez/ssdv-fec</c> (including the Longjiang-2 implicit-header seed).
/// </summary>
public static class SsdvCrc32
{
    private const uint Polynomial = 0xEDB88320u;

    /// <summary>
    /// Initial CRC state for Longjiang-2 / DSLWP-B 218-byte SSDV packets, which omit the
    /// packet type and callsign bytes on the wire while including them implicitly in the CRC.
    /// </summary>
    public const uint Longjiang2InitialValue = 0x4EE4FDE1u;

    private static readonly uint[] Table = BuildTable();

    private static uint[] BuildTable()
    {
        var table = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            var x = i;
            for (var bit = 0; bit < 8; bit++)
                x = (x & 1) != 0 ? (x >> 1) ^ Polynomial : x >> 1;
            table[i] = x;
        }

        return table;
    }

    public static uint Compute(ReadOnlySpan<byte> data) => Compute(data, 0xFFFFFFFFu);

    public static uint ComputeLongjiang2(ReadOnlySpan<byte> data) => Compute(data, Longjiang2InitialValue);

    public static uint Compute(ReadOnlySpan<byte> data, uint initialValue)
    {
        var crc = initialValue;
        for (var i = 0; i < data.Length; i++)
            crc = (crc >> 8) ^ Table[(crc ^ data[i]) & 0xFF];
        return crc ^ 0xFFFFFFFFu;
    }
}
