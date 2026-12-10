namespace OscarWatch.Core.Terminal.Modem;

/// <summary>Frequency-offset grid presets for parallel 1200 baud AFSK decoders.</summary>
public enum AfskFrequencyOffsetPreset
{
    /// <summary>Wide ±175 / ±350 Hz steps for residual FM CAT Doppler steps.</summary>
    SatelliteFm,

    /// <summary>Dense UZ7HO-style ±50 / ±100 Hz steps for narrowband drift or off-tune receivers.</summary>
    NarrowDrift,

    /// <summary>Combined ±75 / ±175 / ±350 Hz grid covering both narrow drift and wide FM steps.</summary>
    Hybrid
}

/// <summary>
/// Extra mark/space LO offsets for parallel 1200 baud AFSK decoders (Direwolf and UZ7HO style).
/// </summary>
public static class AfskFrequencyOffsetDecoders
{
    public const int MarkHz = 1200;
    public const int SpaceHz = 2200;

    /// <summary>Default non-zero offsets paired with the centre bank at 0 Hz (SatelliteFm preset).</summary>
    public static readonly int[] ExtraOffsetsHz = [-350, -175, 175, 350];

    public static readonly int[] NarrowDriftOffsetsHz = [-100, -50, 50, 100];

    public static readonly int[] HybridOffsetsHz = [-350, -175, -75, 75, 175, 350];

    public static int[] OffsetsFor(AfskFrequencyOffsetPreset preset) =>
        preset switch
        {
            AfskFrequencyOffsetPreset.NarrowDrift => NarrowDriftOffsetsHz,
            AfskFrequencyOffsetPreset.Hybrid => HybridOffsetsHz,
            _ => ExtraOffsetsHz
        };

    public static int ChannelCount(bool enabled, AfskFrequencyOffsetPreset preset = AfskFrequencyOffsetPreset.SatelliteFm) =>
        enabled ? 1 + OffsetsFor(preset).Length : 1;

    public static IEnumerable<int> AllOffsetsHz(bool enabled, AfskFrequencyOffsetPreset preset = AfskFrequencyOffsetPreset.SatelliteFm)
    {
        yield return 0;
        if (!enabled)
            yield break;
        foreach (var o in OffsetsFor(preset))
            yield return o;
    }
}
