using OscarWatch.Core.Models;

namespace OscarWatch.Core.Eme;

/// <summary>Builds an <see cref="EmeFrame"/>. Pure: the same inputs always give the same frame.</summary>
public static class EmeFrameBuilder
{
    /// <summary>
    /// The frame at <paramref name="utc"/>, or null when the Moon's position cannot be worked out (a station that
    /// is not a number, for example). <paramref name="mask"/> is applied only when the settings ask for it.
    /// When <paramref name="frequencyIsUsable"/> is false (the operator's entry is not a valid frequency) no
    /// Doppler or absolute path loss is worked out. With <paramref name="dx"/> the frame also holds the other
    /// station's view, and <paramref name="dxNext"/> is that station's next rise or set.
    /// </summary>
    public static EmeFrame? Build(
        DateTime utc, StationPosition station, EmeSettings eme, HorizonMask? mask, MoonNextEvent? next,
        bool frequencyIsUsable = true, bool isNextEventPending = false,
        EmeDxStation? dx = null, MoonNextEvent? dxNext = null,
        SolarFluxInfo? solarFlux = null)
    {
        var sample = MoonEphemeris.At(utc, station.LatitudeDeg, station.LongitudeDeg, station.HeightMetres);
        if (sample is null)
            return null;

        var band = eme.SelectedBandId;
        var mhz = eme.FrequencyMHzFor(band);
        double? frequency = frequencyIsUsable && EmeLinkMath.IsValidFrequency(mhz) ? mhz : null;
        var beamwidth = eme.BeamwidthFor(band);
        var circular = eme.IsCircular(band);
        var flux = solarFlux ?? eme.EffectiveSolarFlux();

        var rule = new MoonVisibilityRule(
            eme.ElevationLimitDeg, eme.MaximumElevationDeg, eme.UseHorizonMask ? mask : null);
        var visibilityStatus = rule.Evaluate(sample);
        var effectiveFloor = rule.Floor(sample.AzimuthDeg);
        var extra = EmeLinkMath.ExtraPathLossDb(sample.DistanceKm);
        var skyFrequency = frequency ?? mhz;

        double? librationSpread = null;
        if (frequency is { } fLib && MoonLibration.AngularRateRadPerS(utc, station) is { } omega)
            librationSpread = EmeLinkMath.LibrationSpreadHz(fLib * 1e6, omega);

        var homeFaraday = frequency is { } fFaraday
            ? FaradayRotation.At(utc, station, sample, fFaraday, flux.FluxSfu)
            : null;

        var dxFrame = dx is null ? null : BuildDx(utc, station, sample, eme, frequency, flux.FluxSfu, dx, dxNext, isNextEventPending);
        var polarisation = PolarisationGeometry.BuildSummary(
            circular,
            flux,
            sample,
            station.LatitudeDeg,
            homeFaraday,
            dxFrame?.Sample,
            dx?.Position.LatitudeDeg,
            dxFrame?.Faraday);

        var (skyContext, moonRaJ2000, moonDecJ2000) = MoonSkyContext.AtWithMoonEquatorial(
            utc, station, skyFrequency, beamwidth, sample.DistanceKm);
        var skyNoise = skyContext is not null
            ? GalacticSkyNoise.FromEquatorial(moonRaJ2000, moonDecJ2000, skyFrequency)
            : GalacticSkyNoise.At(utc, station, skyFrequency);

        return new EmeFrame(
            sample.TimeUtc,
            sample,
            visibilityStatus == MoonVisibilityStatus.Up,
            eme.ElevationLimitDeg,
            band,
            frequency,
            EmeLinkMath.EchoDelaySeconds(sample.DistanceKm),
            frequency is { } f ? EmeLinkMath.OwnEchoShiftHz(f * 1e6, sample.RangeRateKmPerS) : null,
            extra,
            EmeLinkMath.ClassOf(extra),
            frequency is { } g ? EmeLinkMath.AbsolutePathLossDb(g * 1e6, sample.DistanceKm) : null,
            circular,
            beamwidth,
            skyContext,
            next,
            visibilityStatus,
            eme.MaximumElevationDeg,
            effectiveFloor,
            isNextEventPending,
            AtmosphericRefraction.ApparentElevationDeg(sample.ElevationDeg),
            skyNoise,
            librationSpread,
            dxFrame,
            polarisation);
    }

    private static EmeDxFrame? BuildDx(
        DateTime utc, StationPosition station, MoonSample home, EmeSettings eme, double? frequencyMHz,
        double solarFluxSfu, EmeDxStation dx, MoonNextEvent? dxNext, bool isNextEventPending)
    {
        var p = dx.Position;
        var sample = MoonEphemeris.At(utc, p.LatitudeDeg, p.LongitudeDeg, p.HeightMetres);
        if (sample is null)
            return null;

        var dxRule = new MoonVisibilityRule(eme.ElevationLimitDeg, eme.MaximumElevationDeg, null);
        var up = dxRule.IsUp(sample);
        double? mutual = frequencyMHz is { } f
            ? EmeLinkMath.DxShiftHz(f * 1e6, home.RangeRateKmPerS, sample.RangeRateKmPerS)
            : null;
        double? offset = home.ElevationDeg >= 0 && sample.ElevationDeg >= 0
            ? PolarisationGeometry.SpatialOffsetDeg(home, station.LatitudeDeg, sample, p.LatitudeDeg)
            : null;
        var dxFaraday = frequencyMHz is { } fDx
            ? FaradayRotation.At(utc, p, sample, fDx, solarFluxSfu)
            : null;
        return new EmeDxFrame(dx.Locator, sample, up, mutual, dxNext, isNextEventPending, offset, dxFaraday);
    }
}
