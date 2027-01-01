namespace OscarWatch.Core.Models;

/// <summary>World-map satellite footprint fill, ring opacity, and optional outline colour.</summary>
public static class FootprintAppearance
{
    public const int DefaultFillOpacityPercent = 28;
    public const int DefaultRingOpacityPercent = 78;
    public const byte DefaultFillAlpha = 72;
    public const byte DefaultRingAlpha = 200;
    public const string DefaultOutlineColour = "#FFFFFF";

    public static int ClampOpacityPercent(int percent) => Math.Clamp(percent, 0, 100);

    /// <summary>
    /// Converts an opacity percent to an 8-bit alpha.
    /// The default percents keep the previous fixed alphas (72 fill, 200 ring).
    /// </summary>
    public static byte FillAlpha(int percent) =>
        OpacityPercentToAlpha(percent, DefaultFillOpacityPercent, DefaultFillAlpha);

    /// <summary>
    /// Converts an opacity percent to an 8-bit alpha.
    /// The default percents keep the previous fixed alphas (72 fill, 200 ring).
    /// </summary>
    public static byte RingAlpha(int percent) =>
        OpacityPercentToAlpha(percent, DefaultRingOpacityPercent, DefaultRingAlpha);

    public static byte OpacityPercentToAlpha(int percent) =>
        OpacityPercentToAlpha(percent, defaultPercent: -1, defaultAlpha: 0);

    /// <summary>Returns <c>#RRGGBB</c>, or <see cref="DefaultOutlineColour"/> when <paramref name="text"/> is not a colour.</summary>
    public static string NormalizeOutlineColour(string? text) =>
        TryParseOutlineRgb(text, out var r, out var g, out var b)
            ? $"#{r:X2}{g:X2}{b:X2}"
            : DefaultOutlineColour;

    public static bool TryParseOutlineRgb(string? text, out byte r, out byte g, out byte b)
    {
        r = 255;
        g = 255;
        b = 255;
        if (string.IsNullOrWhiteSpace(text))
            return false;

        var hex = text.Trim();
        if (hex.StartsWith('#'))
            hex = hex[1..];

        if (hex.Length is not (3 or 6 or 8))
            return false;

        foreach (var c in hex)
        {
            if (!Uri.IsHexDigit(c))
                return false;
        }

        if (hex.Length == 3)
            hex = $"{hex[0]}{hex[0]}{hex[1]}{hex[1]}{hex[2]}{hex[2]}";
        else if (hex.Length == 8)
            hex = hex[2..];

        r = Convert.ToByte(hex[..2], 16);
        g = Convert.ToByte(hex[2..4], 16);
        b = Convert.ToByte(hex[4..6], 16);
        return true;
    }

    public static (byte A, byte R, byte G, byte B) FillColour(
        byte satelliteR, byte satelliteG, byte satelliteB, int fillOpacityPercent) =>
        (FillAlpha(fillOpacityPercent), satelliteR, satelliteG, satelliteB);

    public static (byte A, byte R, byte G, byte B) RingColour(
        byte satelliteR,
        byte satelliteG,
        byte satelliteB,
        int ringOpacityPercent,
        bool useCustomOutlineColour,
        string? customOutlineColour)
    {
        var alpha = RingAlpha(ringOpacityPercent);
        if (useCustomOutlineColour && TryParseOutlineRgb(customOutlineColour, out var r, out var g, out var b))
            return (alpha, r, g, b);

        return (alpha, satelliteR, satelliteG, satelliteB);
    }

    private static byte OpacityPercentToAlpha(int percent, int defaultPercent, byte defaultAlpha)
    {
        percent = ClampOpacityPercent(percent);
        if (percent == defaultPercent)
            return defaultAlpha;

        return (byte)Math.Clamp((int)Math.Round(percent * 255.0 / 100.0), 0, 255);
    }
}
