using OscarWatch.Core.Eme;

namespace OscarWatch.Core.Models;

/// <summary>Settings for the Moon and EME (Earth-Moon-Earth) features.</summary>
public sealed class EmeSettings
{
    public const double MinimumLimitDeg = -10.0;
    public const double MaximumLimitDeg = 90.0;
    public const double MaxOffsetKHz = 20.0;

    /// <summary>Tab identifiers for the Moon mode panel.</summary>
    public static readonly IReadOnlyList<string> Tabs = ["Now", "Path", "Polar", "Moon", "Plan", "Setup"];

    /// <summary>List the Moon's rise and set with the upcoming passes. Off by default.</summary>
    public bool ShowMoonInPasses { get; set; }

    /// <summary>Plot the Moon's sublunar position and 0 degree visibility footprint on the world map. On by default.</summary>
    public bool ShowMoonOnMap { get; set; } = true;

    /// <summary>
    /// The Moon counts as up when the elevation of its centre is at or above this, in degrees. Default 0 so a Moon
    /// on the horizon counts for ground gain. May be negative for a station with a negative horizon. The satellite
    /// minimum elevation is not used for the Moon.
    /// </summary>
    public double ElevationLimitDeg { get; set; }

    /// <summary>The Moon stops counting above this elevation, for an antenna that cannot reach the whole sky.</summary>
    public double MaximumElevationDeg { get; set; } = 90.0;

    /// <summary>Also apply the station's horizon mask to the Moon. Off by default.</summary>
    public bool UseHorizonMask { get; set; }

    /// <summary>Upper sideband for voice, and for digital modes on a radio with no USB-D.</summary>
    public const string UsbRadioMode = "USB";

    /// <summary>CW.</summary>
    public const string CwRadioMode = "CW";

    /// <summary>USB data (USB-D / DATA-USB) for Q65, JT65 and other digital EME modes.</summary>
    public const string DataRadioMode = "DATA-USB";

    /// <summary>The radio modes Track Moon can set: USB, CW, or Data.</summary>
    public static readonly IReadOnlyList<string> RadioModes = [UsbRadioMode, CwRadioMode, DataRadioMode];

    /// <summary>
    /// Doppler and VFO follow for Moon Data use the USB linear path. CAT still sends
    /// <see cref="DataRadioMode"/> so radios with USB-D stay in data mode.
    /// </summary>
    public static string DopplerModeFor(string? radioMode)
    {
        if (string.Equals(radioMode?.Trim(), DataRadioMode, StringComparison.OrdinalIgnoreCase))
            return UsbRadioMode;
        return string.IsNullOrWhiteSpace(radioMode) ? UsbRadioMode : radioMode.Trim();
    }

    /// <summary>
    /// Point the rotator at the Moon, tune the radio for the Moon's Doppler at real time, and switch the frequency
    /// panel into Moon mode. Off by default.
    /// </summary>
    public bool TrackMoon { get; set; }

    /// <summary>Last focused satellite NORAD ID before entering Moon mode, restored when switching back to Sat.</summary>
    public string? PreviousSatelliteNoradId { get; set; }

    /// <summary>Selected tab in the Moon mode panel.</summary>
    public string SelectedTab { get; set; } = Tabs[0];

    /// <summary>
    /// The other station's Maidenhead locator (4, 6 or 8 characters), or empty. With a locator the radio is tuned
    /// for the mutual Doppler of the two stations. Empty means your own echo.
    /// </summary>
    public string DxLocator { get; set; } = "";

    /// <summary>The mode Track Moon sets on the radio: one of <see cref="RadioModes"/>.</summary>
    public string RadioMode { get; set; } = UsbRadioMode;

    /// <summary>The band shown in Moon mode. One of the ids in <see cref="EmeBands"/>.</summary>
    public string SelectedBandId { get; set; } = EmeBands.Default.Id;

    /// <summary>The frequency, in megahertz, the operator last used on each band, keyed by band id.</summary>
    public Dictionary<string, double> FrequencyMHzByBand { get; set; } = new(StringComparer.Ordinal);

    /// <summary>True or false where the operator has chosen circular or linear polarisation for a band; keyed by band id.</summary>
    public Dictionary<string, bool> CircularByBand { get; set; } = new(StringComparer.Ordinal);

    /// <summary>The half-power beamwidth of the operator's antenna in degrees, optional, keyed by band id.</summary>
    public Dictionary<string, double> BeamwidthDegByBand { get; set; } = new(StringComparer.Ordinal);

    /// <summary>Receive tuning offset in kHz per band, keyed by band id.</summary>
    public Dictionary<string, double> ReceiveOffsetKHzByBand { get; set; } = new(StringComparer.Ordinal);

    /// <summary>Transmit tuning offset in kHz per band, keyed by band id.</summary>
    public Dictionary<string, double> TransmitOffsetKHzByBand { get; set; } = new(StringComparer.Ordinal);

    /// <summary>Show azimuth and elevation in very large numbers in the Moon panel.</summary>
    public bool LargeDigits { get; set; }

    /// <summary>Cached 10.7 cm solar flux in SFU fetched from NOAA SWPC.</summary>
    public double? CachedSolarFluxSfu { get; set; }

    /// <summary>Observation timestamp reported by NOAA for <see cref="CachedSolarFluxSfu"/>.</summary>
    public DateTime? CachedSolarFluxObservedUtc { get; set; }

    /// <summary>When <see cref="CachedSolarFluxSfu"/> was last fetched in UTC.</summary>
    public DateTime? CachedSolarFluxFetchedUtc { get; set; }

    /// <summary>When true, <see cref="ManualSolarFluxSfu"/> is used instead of the cached NOAA value.</summary>
    public bool UseManualSolarFlux { get; set; }

    /// <summary>Operator-entered 10.7 cm solar flux in SFU used when <see cref="UseManualSolarFlux"/> is true.</summary>
    public double ManualSolarFluxSfu { get; set; } = SolarFluxInfo.DefaultFluxSfu;

    /// <summary>Last EME planner window size, in device-independent pixels.</summary>
    public int? WindowWidth { get; set; }

    /// <summary>Last EME planner window height, in device-independent pixels.</summary>
    public int? WindowHeight { get; set; }

    /// <summary>Last EME planner window left edge, in screen pixels.</summary>
    public int? WindowX { get; set; }

    /// <summary>Last EME planner window top edge, in screen pixels.</summary>
    public int? WindowY { get; set; }

    /// <summary>The frequency for <paramref name="bandId"/>: the one the operator entered, or the band's start value.</summary>
    public double FrequencyMHzFor(string bandId)
    {
        if (FrequencyMHzByBand.TryGetValue(bandId, out var f) && EmeLinkMath.IsValidFrequency(f))
            return f;
        return EmeBands.Find(bandId)?.NominalMHz ?? EmeBands.Default.NominalMHz;
    }

    /// <summary>True when the operator uses circular polarisation on <paramref name="bandId"/>.</summary>
    public bool IsCircular(string bandId) =>
        CircularByBand.TryGetValue(bandId, out var c) ? c : EmeBands.Find(bandId)?.DefaultCircular ?? false;

    /// <summary>The antenna beamwidth for <paramref name="bandId"/>, or null when none was entered.</summary>
    public double? BeamwidthFor(string bandId) =>
        BeamwidthDegByBand.TryGetValue(bandId, out var b) && double.IsFinite(b) && b > 0 && b <= 180 ? b : null;

    /// <summary>Receive offset in kHz for <paramref name="bandId"/>.</summary>
    public double ReceiveOffsetKHzFor(string bandId) =>
        ReceiveOffsetKHzByBand.TryGetValue(bandId, out var offset) && double.IsFinite(offset)
            ? Math.Clamp(offset, -MaxOffsetKHz, MaxOffsetKHz)
            : 0.0;

    /// <summary>Transmit offset in kHz for <paramref name="bandId"/>.</summary>
    public double TransmitOffsetKHzFor(string bandId) =>
        TransmitOffsetKHzByBand.TryGetValue(bandId, out var offset) && double.IsFinite(offset)
            ? Math.Clamp(offset, -MaxOffsetKHz, MaxOffsetKHz)
            : 0.0;

    /// <summary>Returns the solar flux figure that should drive the Faraday estimate right now.</summary>
    public SolarFluxInfo EffectiveSolarFlux()
    {
        if (UseManualSolarFlux)
            return new SolarFluxInfo(SolarFluxInfo.Clamp(ManualSolarFluxSfu), SolarFluxSource.ManualOverride);

        if (CachedSolarFluxSfu is { } cached && double.IsFinite(cached))
        {
            return new SolarFluxInfo(
                SolarFluxInfo.Clamp(cached),
                SolarFluxSource.CachedNoaa,
                CachedSolarFluxObservedUtc,
                CachedSolarFluxFetchedUtc);
        }

        return SolarFluxInfo.Default;
    }

    /// <summary>Clamps every value so an old or hand-edited settings file cannot cause trouble.</summary>
    public void Normalise()
    {
        ElevationLimitDeg = double.IsFinite(ElevationLimitDeg)
            ? Math.Clamp(ElevationLimitDeg, MinimumLimitDeg, MaximumLimitDeg)
            : 0.0;
        MaximumElevationDeg = double.IsFinite(MaximumElevationDeg)
            ? Math.Clamp(MaximumElevationDeg, ElevationLimitDeg, MaximumLimitDeg)
            : MaximumLimitDeg;

        DxLocator = EmeDxStation.IsValidLocator(DxLocator) ? DxLocator.Trim().ToUpperInvariant() : "";
        RadioMode = RadioModes.FirstOrDefault(m => string.Equals(m, RadioMode, StringComparison.OrdinalIgnoreCase))
            ?? RadioModes[0];
        SelectedTab = Tabs.FirstOrDefault(t => string.Equals(t, SelectedTab, StringComparison.OrdinalIgnoreCase))
            ?? Tabs[0];

        if (EmeBands.Find(SelectedBandId) is null)
            SelectedBandId = EmeBands.Default.Id;
        FrequencyMHzByBand = Cleaned(FrequencyMHzByBand, EmeLinkMath.IsValidFrequency);
        BeamwidthDegByBand = Cleaned(BeamwidthDegByBand, b => double.IsFinite(b) && b > 0 && b <= 180);
        ReceiveOffsetKHzByBand = CleanedOffsets(ReceiveOffsetKHzByBand);
        TransmitOffsetKHzByBand = CleanedOffsets(TransmitOffsetKHzByBand);
        CircularByBand = CircularByBand is null
            ? new(StringComparer.Ordinal)
            : CircularByBand.Where(kv => EmeBands.Find(kv.Key) is not null)
                .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);

        ManualSolarFluxSfu = SolarFluxInfo.Clamp(ManualSolarFluxSfu);
        if (CachedSolarFluxSfu is { } cached)
            CachedSolarFluxSfu = double.IsFinite(cached) ? SolarFluxInfo.Clamp(cached) : null;
    }

    private static Dictionary<string, double> Cleaned(Dictionary<string, double>? source, Func<double, bool> valid) =>
        source is null
            ? new(StringComparer.Ordinal)
            : source.Where(kv => EmeBands.Find(kv.Key) is not null && valid(kv.Value))
                .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);

    private static Dictionary<string, double> CleanedOffsets(Dictionary<string, double>? source) =>
        source is null
            ? new(StringComparer.Ordinal)
            : source.Where(kv => EmeBands.Find(kv.Key) is not null && double.IsFinite(kv.Value) && Math.Abs(kv.Value) > 1e-9)
                .ToDictionary(kv => kv.Key, kv => Math.Clamp(kv.Value, -MaxOffsetKHz, MaxOffsetKHz), StringComparer.Ordinal);
}
