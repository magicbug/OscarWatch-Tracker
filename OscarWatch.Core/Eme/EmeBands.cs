namespace OscarWatch.Core.Eme;

/// <summary>An amateur band used for EME, with the frequency a new setup starts from.</summary>
/// <param name="Id">Stable key used in settings.</param>
/// <param name="NominalMHz">The frequency used until the operator enters their own.</param>
/// <param name="DefaultCircular">True where dish stations normally use circular polarisation.</param>
/// <param name="BandName">The amateur band name, such as "70 cm". The frequency is entered separately.</param>
public sealed record EmeBand(string Id, double NominalMHz, bool DefaultCircular, string BandName)
{
    /// <summary>The label for the band, such as "2 m" or "70 cm". The frequency is shown and set separately.</summary>
    public string Label => BandName;
}

/// <summary>The EME bands from 50 MHz to 76 GHz.</summary>
public static class EmeBands
{
    /// <summary>
    /// The bands. Linear polarisation is the default below 1 GHz and circular from 1296 MHz up, where dishes are
    /// the usual antenna. Each start frequency is the band number, and the operator enters the frequency they
    /// actually use.
    /// </summary>
    public static IReadOnlyList<EmeBand> All { get; } =
    [
        new("50", 50, false, "6 m"),
        new("144", 144, false, "2 m"),
        new("222", 222, false, "1.25 m"),
        new("432", 432, false, "70 cm"),
        new("902", 902, false, "33 cm"),
        new("1296", 1296, true, "23 cm"),
        new("2320", 2320, true, "13 cm"),
        new("3400", 3400, true, "9 cm"),
        new("5760", 5760, true, "6 cm"),
        new("10368", 10368, true, "3 cm"),
        new("24000", 24000, true, "1.2 cm"),
        new("47000", 47000, true, "6 mm"),
        new("76000", 76000, true, "4 mm")
    ];

    public static EmeBand? Find(string? id) =>
        All.FirstOrDefault(b => string.Equals(b.Id, id, StringComparison.Ordinal));

    public static EmeBand Default => All[1];
}
