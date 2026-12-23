using OscarWatch.Core.Models;
using OscarWatch.Core.Radio;

namespace OscarWatch.Core.Eme;

/// <summary>What Track Moon hands to the rotator and the radio at one instant.</summary>
/// <param name="RotatorTarget">
/// The Moon as a track state for the rotator: azimuth, and the elevation after refraction. It has no pass, so the
/// rotator's keyhole planning, which needs a satellite pass, does not run for it.
/// </param>
/// <param name="RigContext">The radio's frequencies with the Moon's Doppler, ready for the rig controller.</param>
/// <param name="Sample">The Moon at the time asked for, with geometric elevation.</param>
public sealed record MoonTrackingSolution(
    SatelliteTrackState RotatorTarget,
    RigTrackingContext RigContext,
    MoonSample Sample);

/// <summary>
/// Turns the Moon into a target the rotator and the radio already know how to follow. The rotator and radio code
/// is the satellite code: the Moon is a track state with look angles, and a one-transponder mode whose uplink and
/// downlink are the EME frequency. Nothing here calls the satellite propagator.
/// </summary>
public static class MoonTracking
{
    /// <summary>The id used where a satellite's catalogue number would be. It is not a number, so it cannot clash.</summary>
    public const string TargetId = MoonWindows.MoonId;

    public const string TargetName = "Moon";

    /// <summary>
    /// How far ahead the second azimuth sample is, in seconds. It gives the rotator a direction of travel for the
    /// north-crossing choice on a 450 degree rotator.
    /// </summary>
    public const double AheadSeconds = 2.0;

    /// <summary>
    /// The solution at <paramref name="utc"/>, or null when the Moon is outside the operator's limits (below the
    /// elevation limit, above the maximum, or behind the horizon mask) and the rotator and radio should be left
    /// alone. The caller supplies the real time: map time must never reach hardware.
    /// </summary>
    /// <param name="leadSeconds">
    /// How far ahead of <paramref name="utc"/> the Doppler is worked out, to allow for the delay of the CAT write.
    /// Zero for none.
    /// </param>
    public static MoonTrackingSolution? Build(
        DateTime utc, StationPosition station, EmeSettings eme, HorizonMask? mask, double leadSeconds = 0.0)
    {
        var sample = MoonEphemeris.At(utc, station.LatitudeDeg, station.LongitudeDeg, station.HeightMetres);
        if (sample is null)
            return null;

        var rule = new MoonVisibilityRule(
            eme.ElevationLimitDeg, eme.MaximumElevationDeg, eme.UseHorizonMask ? mask : null);
        if (!rule.IsUp(sample))
            return null;

        var ahead = MoonEphemeris.At(
            utc.AddSeconds(AheadSeconds), station.LatitudeDeg, station.LongitudeDeg, station.HeightMetres);

        var target = new SatelliteTrackState
        {
            Name = TargetName,
            NoradId = TargetId,
            Subpoint = new GeoCoordinate(
                sample.SublunarLatitudeDeg,
                sample.SublunarLongitudeDeg,
                Math.Max(0.0, sample.GeocentricDistanceKm - 6371.0)),
            LookAngles = new LookAngles(
                sample.AzimuthDeg,
                AtmosphericRefraction.ApparentElevationDeg(sample.ElevationDeg),
                sample.DistanceKm,
                sample.RangeRateKmPerS),
            AheadAzimuthDeg = ahead?.AzimuthDeg
        };

        return new MoonTrackingSolution(target, BuildRigContext(utc, station, eme, target, sample, leadSeconds), sample);
    }

    /// <summary>
    /// The range rates the radio is tuned for. Without a DX station both legs use this station's rate, so the
    /// transmit dial is raised and the receive dial lowered by the same amount, and your own echo lands on the
    /// receive dial. With one, receive uses both stations' rates (the other station sends on the nominal
    /// frequency) and transmit uses only this station's, so the Moon sees the nominal frequency.
    /// </summary>
    public static DopplerLeadRangeRates RangeRates(double homeKmPerS, double? dxKmPerS) =>
        dxKmPerS is { } dx
            ? new DopplerLeadRangeRates(homeKmPerS + dx, homeKmPerS, 0)
            : new DopplerLeadRangeRates(homeKmPerS, homeKmPerS, 0);

    private static RigTrackingContext BuildRigContext(
        DateTime utc, StationPosition station, EmeSettings eme, SatelliteTrackState target, MoonSample now,
        double leadSeconds)
    {
        var at = leadSeconds > 0 ? utc.AddSeconds(leadSeconds) : utc;
        var homeRate = leadSeconds > 0
            ? MoonEphemeris.At(at, station.LatitudeDeg, station.LongitudeDeg, station.HeightMetres)?.RangeRateKmPerS
                ?? now.RangeRateKmPerS
            : now.RangeRateKmPerS;

        double? dxRate = null;
        if (EmeDxStation.TryParse(eme.DxLocator) is { } dx)
        {
            var p = dx.Position;
            dxRate = MoonEphemeris.At(at, p.LatitudeDeg, p.LongitudeDeg, p.HeightMetres)?.RangeRateKmPerS;
        }

        var rates = RangeRates(homeRate, dxRate);
        var mode = Mode(eme);
        var band = EmeBands.Find(eme.SelectedBandId) ?? EmeBands.Default;
        var rxOffsetKHz = eme.ReceiveOffsetKHzFor(band.Id);
        var txOffsetKHz = eme.TransmitOffsetKHzFor(band.Id);
        var corrected = DopplerFrequencyCalculator.Compute(
            mode,
            rates.RxRangeRateKmPerSec,
            rxOffsetKHz,
            txOffsetKHz,
            0,
            0,
            DopplerStrategy.Full,
            rates.TxRangeRateKmPerSec);

        return new RigTrackingContext
        {
            TrackState = target,
            Mode = mode,
            Corrected = corrected,
            ReceiveOffsetKHz = rxOffsetKHz,
            TransmitOffsetKHz = txOffsetKHz,
            DopplerStrategy = DopplerStrategy.Full,
            FixedRangeRates = rates
        };
    }

    /// <summary>
    /// The one-transponder mode for the selected band: uplink and downlink both on the EME frequency,
    /// in the selected USB, CW or Data radio mode.
    /// </summary>
    public static SatelliteTransponderMode Mode(EmeSettings eme)
    {
        var band = EmeBands.Find(eme.SelectedBandId) ?? EmeBands.Default;
        var kHz = eme.FrequencyMHzFor(band.Id) * 1000.0;
        return new SatelliteTransponderMode
        {
            Type = $"EME {band.Label}",
            DownlinkKHz = kHz,
            UplinkKHz = kHz,
            DownlinkMode = eme.RadioMode,
            UplinkMode = eme.RadioMode,
            Doppler = "NOR"
        };
    }
}
