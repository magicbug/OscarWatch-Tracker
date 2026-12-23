namespace OscarWatch.Core.RemoteLink;

/// <summary>Packs a passband magnitude row into compact Remote Link waterfall bytes.</summary>
public static class RemoteLinkWaterfallEncoder
{
    public static string Encode(ReadOnlySpan<float> binsDb, double noiseFloorDb, double rangeDb = RemoteLinkProtocol.WaterfallRangeDb)
    {
        var columns = RemoteLinkProtocol.WaterfallColumns;
        Span<byte> packed = stackalloc byte[columns];
        var range = rangeDb <= 0 ? RemoteLinkProtocol.WaterfallRangeDb : rangeDb;
        var count = Math.Min(columns, binsDb.Length);
        for (var i = 0; i < count; i++)
        {
            var level = (binsDb[i] - noiseFloorDb) / range;
            if (!double.IsFinite(level) || level <= 0)
                packed[i] = 0;
            else if (level >= 1)
                packed[i] = 255;
            else
                packed[i] = (byte)Math.Round(level * 255);
        }

        return Convert.ToBase64String(packed);
    }

    public static byte[] Decode(string bins)
    {
        var packed = Convert.FromBase64String(bins);
        if (packed.Length != RemoteLinkProtocol.WaterfallColumns)
            throw new FormatException("Waterfall row must contain 400 bins.");
        return packed;
    }

    public static double BinHz(int index) =>
        RemoteLinkProtocol.WaterfallMinHz
        + (RemoteLinkProtocol.WaterfallMaxHz - RemoteLinkProtocol.WaterfallMinHz)
        * index / Math.Max(1, RemoteLinkProtocol.WaterfallColumns - 1);
}
