using System.Buffers.Binary;
using OscarWatch.Core.Sstv.Tx;

namespace OscarWatch.Sstv;

/// <summary>
/// Gives the transmit composer the Inter faces bundled with the UI, so callsigns draw the
/// same on every platform, even where the system has no fonts.
/// </summary>
internal static class SstvTxFonts
{
    private static readonly Lazy<int> Loaded = new(Load, LazyThreadSafetyMode.ExecutionAndPublication);

    public static int EnsureLoaded() => Loaded.Value;

    private static readonly Lazy<byte[]> LogoBytes = new(() =>
    {
        using var stream = typeof(SstvTxFonts).Assembly.GetManifestResourceStream("OscarWatch.sstv-logo.png")
            ?? throw new InvalidOperationException("The OscarWatch logo is missing.");
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    });

    /// <summary>The OscarWatch logo as a PNG.</summary>
    public static byte[] Logo => LogoBytes.Value;

    private static int Load()
    {
        try
        {
            var assembly = typeof(Avalonia.Fonts.Inter.InterFontCollection).Assembly;
            using var stream = assembly.GetManifestResourceStream("!AvaloniaResources");
            if (stream is null)
                return 0;
            using var copy = new MemoryStream();
            stream.CopyTo(copy);
            var faces = FindTrueTypeFaces(copy.GetBuffer().AsSpan(0, (int)copy.Length));
            var count = 0;
            foreach (var (weight, data) in faces)
            {
                if (weight is 400 or 700)
                {
                    SstvTxComposer.AddFallbackFont(data, bold: weight == 700);
                    count++;
                }
            }

            return count;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or ArgumentException)
        {
            Serilog.Log.Warning(ex, "Could not load the SSTV transmit fonts");
            return 0;
        }
    }

    /// <summary>Find whole TrueType files packed inside a resource blob.</summary>
    internal static List<(int Weight, byte[] Data)> FindTrueTypeFaces(ReadOnlySpan<byte> blob)
    {
        var faces = new List<(int, byte[])>();
        ReadOnlySpan<byte> magic = [0, 1, 0, 0];
        var at = 0;
        while (at < blob.Length - 12)
        {
            var next = blob[at..].IndexOf(magic);
            if (next < 0)
                break;
            at += next;
            var font = blob[at..];
            if (TryMeasure(font, out var length, out var weight))
            {
                faces.Add((weight, font[..length].ToArray()));
                at += length;
            }
            else
            {
                at++;
            }
        }

        return faces;
    }

    private static bool TryMeasure(ReadOnlySpan<byte> font, out int length, out int weight)
    {
        length = 0;
        weight = 0;
        if (font.Length < 12)
            return false;
        int tables = BinaryPrimitives.ReadUInt16BigEndian(font[4..]);
        if (tables is < 8 or > 40 || font.Length < 12 + tables * 16)
            return false;
        var head = false;
        for (var i = 0; i < tables; i++)
        {
            var entry = font.Slice(12 + i * 16, 16);
            long offset = BinaryPrimitives.ReadUInt32BigEndian(entry[8..]);
            long size = BinaryPrimitives.ReadUInt32BigEndian(entry[12..]);
            if (offset < 12 + tables * 16 || offset + size > font.Length)
                return false;
            length = (int)Math.Max(length, offset + size);
            if (entry[..4].SequenceEqual("head"u8))
                head = true;
            if (entry[..4].SequenceEqual("OS/2"u8) && size >= 6)
                weight = BinaryPrimitives.ReadUInt16BigEndian(font[((int)offset + 4)..]);
        }

        return head && weight > 0;
    }
}
