namespace OscarWatch.Core.Models;

/// <summary>Where a converter's local oscillator sits relative to the on-air frequency.</summary>
public enum TransverterLoSide
{
    /// <summary>LO below RF: IF = RF − LO. Sidebands are kept.</summary>
    Low,

    /// <summary>LO above RF: IF = LO − RF. The spectrum is inverted.</summary>
    High
}

/// <summary>One external transverter or LNB between a radio and its antenna.</summary>
public sealed class TransverterSettings
{
    public bool Enabled { get; set; } = true;

    public string Name { get; set; } = "";

    /// <summary>Nominal local oscillator frequency in Hz.</summary>
    public long LoHz { get; set; }

    public TransverterLoSide Side { get; set; } = TransverterLoSide.Low;

    /// <summary>Lowest on-air frequency this converter serves (inclusive).</summary>
    public long RfMinHz { get; set; }

    /// <summary>Highest on-air frequency this converter serves (inclusive).</summary>
    public long RfMaxHz { get; set; }

    /// <summary>LO error in parts per million.</summary>
    public double CalibrationPpm { get; set; }

    /// <summary>Fixed LO error in Hz, added after the ppm correction.</summary>
    public long CalibrationHz { get; set; }

    public TransverterSettings Clone() => (TransverterSettings)MemberwiseClone();

    /// <summary>Deep copy that tolerates a null list or null entries from hand-edited JSON.</summary>
    public static List<TransverterSettings> CloneList(IEnumerable<TransverterSettings?>? source) =>
        source?.Where(t => t is not null).Select(t => t!.Clone()).ToList() ?? [];
}
