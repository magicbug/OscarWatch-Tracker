using System.Collections.Concurrent;
using CosineKitty;

namespace OscarWatch.Core.Eme;

/// <summary>The name of the Moon's phase, in eighths of the month.</summary>
public enum MoonPhaseName
{
    New,
    WaxingCrescent,
    FirstQuarter,
    WaxingGibbous,
    Full,
    WaningGibbous,
    LastQuarter,
    WaningCrescent
}

/// <summary>The Moon's phase, size, closeness to the Sun and the Galactic Centre, and its nearest apsides.</summary>
/// <param name="Phase">Phase name.</param>
/// <param name="PhaseAngleDeg">Ecliptic longitude of the Moon minus the Sun's, 0 (new) to 360.</param>
/// <param name="IlluminatedPercent">Percentage of the disc lit.</param>
/// <param name="ApparentDiameterArcmin">Apparent diameter at the station, in arcminutes.</param>
/// <param name="SunSeparationDeg">Topocentric angle between the Moon and the Sun.</param>
/// <param name="SunFlagAngleDeg">The angle under which the Sun's noise is flagged.</param>
/// <param name="GalacticCentreSeparationDeg">Angle to Sagittarius A, or null at 1 GHz and above where it does not matter.</param>
/// <param name="NextPerigee">Time and distance of the next perigee.</param>
/// <param name="NextApogee">Time and distance of the next apogee.</param>
/// <param name="LastApsisKind">Whether the most recent apsis was a perigee or an apogee.</param>
/// <param name="DaysSinceLastApsis">How long ago that was, in days.</param>
public sealed record MoonSkyContext(
    MoonPhaseName Phase,
    double PhaseAngleDeg,
    double IlluminatedPercent,
    double ApparentDiameterArcmin,
    double SunSeparationDeg,
    double SunFlagAngleDeg,
    double? GalacticCentreSeparationDeg,
    (DateTime Utc, double DistanceKm) NextPerigee,
    (DateTime Utc, double DistanceKm) NextApogee,
    bool LastApsisWasPerigee,
    double DaysSinceLastApsis)
{
    /// <summary>The Sun's noise swamps an echo when the Moon is this close to it, in degrees, unless the beam is wider.</summary>
    public const double DefaultSunFlagDeg = 10.0;

    /// <summary>The Galactic Centre flag angle in degrees.</summary>
    public const double GalacticFlagDeg = 10.0;

    /// <summary>Below this the Galactic Centre separation is shown, in MHz.</summary>
    public const double GalacticCentreBelowMHz = 1000.0;

    /// <summary>
    /// Sagittarius A*, J2000: right ascension 17h 45m 40.04s, declination -29 deg 00' 28.1". The position is
    /// well known and only needs to be right to a fraction of a degree here.
    /// </summary>
    public const double GalacticCentreRaHours = 17.0 + 45.0 / 60.0 + 40.04 / 3600.0;
    public const double GalacticCentreDecDeg = -(29.0 + 0.0 / 60.0 + 28.1 / 3600.0);

    private readonly record struct CachedApsis(double Ut, DateTime Utc, ApsisKind Kind, double DistanceKm);

    private const int MinCachedApsisYear = 1800;
    private const int MaxCachedApsisYear = 2200;
    private const int MaxCachedYears = 16;
    private const double ApsisRefineHalfWindowDays = 5.0 / 1440.0;
    private const int ApsisRefineIterations = 28;

    private static readonly ConcurrentDictionary<int, CachedApsis[]> YearlyApsisCache = new();

    public bool SunTooClose => SunSeparationDeg < SunFlagAngleDeg;
    public bool GalacticCentreTooClose => GalacticCentreSeparationDeg is { } g && g < GalacticFlagDeg;

    /// <summary>
    /// The Moon's context at <paramref name="utc"/>, or null when it cannot be worked out. The beam width, when
    /// given, widens the Sun flag angle if it is larger than 10 degrees. The Galactic Centre is worked out only
    /// below 1 GHz.
    /// </summary>
    public static MoonSkyContext? At(
        DateTime utc, StationPosition station, double frequencyMHz, double? beamwidthDeg, double moonDistanceKm) =>
        AtWithMoonEquatorial(utc, station, frequencyMHz, beamwidthDeg, moonDistanceKm).Context;

    internal static (MoonSkyContext? Context, double MoonRaJ2000Hours, double MoonDecJ2000Deg) AtWithMoonEquatorial(
        DateTime utc, StationPosition station, double frequencyMHz, double? beamwidthDeg, double moonDistanceKm)
    {
        if (!double.IsFinite(station.LatitudeDeg) || !double.IsFinite(station.LongitudeDeg)
            || !double.IsFinite(station.HeightMetres) || Math.Abs(station.LatitudeDeg) > 90
            || !double.IsFinite(moonDistanceKm) || moonDistanceKm <= 0)
            return (null, double.NaN, double.NaN);
        try
        {
            var time = new AstroTime(utc.Kind == DateTimeKind.Utc ? utc : DateTime.SpecifyKind(utc, DateTimeKind.Utc));
            var observer = new Observer(station.LatitudeDeg, station.LongitudeDeg, station.HeightMetres);

            var phaseAngle = Astronomy.MoonPhase(time);
            var illuminated = Astronomy.Illumination(Body.Moon, time).phase_fraction * 100.0;
            var diameter = 2.0 * Math.Asin(EmeLinkMath.MoonRadiusKm / moonDistanceKm) * 180.0 / Math.PI * 60.0;

            var moon = Astronomy.Equator(Body.Moon, time, observer, EquatorEpoch.J2000, Aberration.Corrected);
            var sun = Astronomy.Equator(Body.Sun, time, observer, EquatorEpoch.J2000, Aberration.Corrected);
            var sunSeparation = Separation(moon.ra, moon.dec, sun.ra, sun.dec);

            double? galactic = frequencyMHz < GalacticCentreBelowMHz
                ? Separation(moon.ra, moon.dec, GalacticCentreRaHours, GalacticCentreDecDeg)
                : null;

            var flag = beamwidthDeg is { } b && double.IsFinite(b) && b > DefaultSunFlagDeg ? b : DefaultSunFlagDeg;
            var (nextPerigee, nextApogee, lastWasPerigee, daysSince) = Apsides(time);
            var context = new MoonSkyContext(
                NameOf(phaseAngle), phaseAngle, illuminated, diameter, sunSeparation, flag, galactic,
                nextPerigee, nextApogee, lastWasPerigee, daysSince);
            return (context, moon.ra, moon.dec);
        }
        catch (ArgumentException)
        {
            return (null, double.NaN, double.NaN);
        }
        catch (InvalidOperationException)
        {
            return (null, double.NaN, double.NaN);
        }
    }

    /// <summary>
    /// Computes Sun proximity, Galactic Centre proximity, and Galactic sky noise in one J2000 Moon equator pass
    /// without running phase, illumination, or lunar apsis searches.
    /// </summary>
    internal static (bool SunTooClose, bool GalacticCentreTooClose, SkyNoise? SkyNoise) ProximityAndNoiseAt(
        DateTime utc, Observer observer, double frequencyMHz, double? beamwidthDeg)
    {
        if (utc.Year < 1800 || utc.Year > 2200)
            return (false, false, null);
        try
        {
            var time = new AstroTime(utc.Kind == DateTimeKind.Utc ? utc : DateTime.SpecifyKind(utc, DateTimeKind.Utc));
            var moon = Astronomy.Equator(Body.Moon, time, observer, EquatorEpoch.J2000, Aberration.Corrected);
            var sun = Astronomy.Equator(Body.Sun, time, observer, EquatorEpoch.J2000, Aberration.Corrected);
            var sunSeparation = Separation(moon.ra, moon.dec, sun.ra, sun.dec);
            var flag = beamwidthDeg is { } b && double.IsFinite(b) && b > DefaultSunFlagDeg ? b : DefaultSunFlagDeg;
            var sunTooClose = sunSeparation < flag;
            var galacticTooClose = frequencyMHz < GalacticCentreBelowMHz
                && Separation(moon.ra, moon.dec, GalacticCentreRaHours, GalacticCentreDecDeg) < GalacticFlagDeg;
            var noise = GalacticSkyNoise.FromEquatorial(moon.ra, moon.dec, frequencyMHz);
            return (sunTooClose, galacticTooClose, noise);
        }
        catch (ArgumentException)
        {
            return (false, false, null);
        }
        catch (InvalidOperationException)
        {
            return (false, false, null);
        }
    }

    public static MoonPhaseName NameOf(double phaseAngleDeg)
    {
        var a = ((phaseAngleDeg % 360.0) + 360.0) % 360.0;
        var index = (int)Math.Floor((a + 22.5) / 45.0) % 8;
        return (MoonPhaseName)index;
    }

    /// <summary>The Moon's phase name at <paramref name="utc"/> without computing illumination, separations, or apsides.</summary>
    public static MoonPhaseName? PhaseAt(DateTime utc)
    {
        if (utc.Year < 1800 || utc.Year > 2200)
            return null;
        try
        {
            var time = new AstroTime(utc.Kind == DateTimeKind.Utc ? utc : DateTime.SpecifyKind(utc, DateTimeKind.Utc));
            return NameOf(Astronomy.MoonPhase(time));
        }
        catch (ArgumentException)
        {
            return null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>Angle between two directions given as right ascension in hours and declination in degrees.</summary>
    public static double Separation(double ra1Hours, double dec1Deg, double ra2Hours, double dec2Deg)
    {
        const double ToRad = Math.PI / 180.0;
        var d1 = dec1Deg * ToRad;
        var d2 = dec2Deg * ToRad;
        var dRa = (ra1Hours - ra2Hours) * 15.0 * ToRad;
        var cos = Math.Sin(d1) * Math.Sin(d2) + Math.Cos(d1) * Math.Cos(d2) * Math.Cos(dRa);
        return Math.Acos(Math.Clamp(cos, -1.0, 1.0)) / ToRad;
    }

    private static ((DateTime, double), (DateTime, double), bool, double) Apsides(AstroTime now)
    {
        var year = now.ToUtcDateTime().Year;
        if (year is >= MinCachedApsisYear and <= MaxCachedApsisYear)
        {
            var apsides = GetOrBuildYearApsides(year);
            // Upper bound: first index with Ut > now.ut, preserving <= now.ut as the last apsis.
            int lo = 0, hi = apsides.Length;
            while (lo < hi)
            {
                var mid = lo + ((hi - lo) >> 1);
                if (apsides[mid].Ut <= now.ut)
                    lo = mid + 1;
                else
                    hi = mid;
            }

            if (lo > 0 && lo + 1 < apsides.Length)
                return FormatApsides(now, apsides[lo - 1], apsides[lo], apsides[lo + 1]);
        }

        // Fallback for extreme out-of-range years or unexpected boundary misses.
        var raw = Astronomy.SearchLunarApsis(now.AddDays(-16.0));
        var refined = RefineApsis(raw);
        CachedApsis? last = null;
        for (var i = 0; i < 6 && refined.Ut <= now.ut; i++)
        {
            last = refined;
            raw = Astronomy.NextLunarApsis(raw);
            refined = RefineApsis(raw);
        }
        var firstAfter = refined;
        var secondAfter = RefineApsis(Astronomy.NextLunarApsis(raw));
        return FormatApsides(now, last, firstAfter, secondAfter);
    }

    private static CachedApsis[] GetOrBuildYearApsides(int year)
    {
        if (YearlyApsisCache.TryGetValue(year, out var existing))
            return existing;

        var built = BuildYearApsides(year);
        if (YearlyApsisCache.Count >= MaxCachedYears)
            YearlyApsisCache.Clear();
        return YearlyApsisCache.GetOrAdd(year, built);
    }

    private static CachedApsis[] BuildYearApsides(int year)
    {
        // Pad before Jan 1 and keep two apsides past next Jan 1 so every instant in [Jan 1, next Jan 1)
        // is bracketed by (last, firstAfter, secondAfter) inside the immutable per-year table.
        var yearStart = new AstroTime(year, 1, 1, 0, 0, 0);
        var yearEnd = new AstroTime(year + 1, 1, 1, 0, 0, 0);
        var raw = Astronomy.SearchLunarApsis(yearStart.AddDays(-25.0));
        var list = new List<CachedApsis>(32);
        var afterYearEnd = 0;
        for (var i = 0; i < 40; i++)
        {
            var refined = RefineApsis(raw);
            list.Add(refined);
            if (refined.Ut > yearEnd.ut && ++afterYearEnd >= 2)
                break;
            raw = Astronomy.NextLunarApsis(raw);
        }
        return list.ToArray();
    }

    private static CachedApsis RefineApsis(ApsisInfo raw)
    {
        // Astronomy Engine's lunar apsis solver stops at ~1e-5 days (~0.9 s), so different starting seeds
        // can land on opposite sides of the true extremum (~1.4 s apart). Bisect the geocentric radial
        // velocity zero-crossing (r · v = 0) instead of a flat distance minimum so the extremum is
        // determined to sub-millisecond accuracy independently of the search seed.
        var sign = raw.kind == ApsisKind.Pericenter ? 1.0 : -1.0;
        var lo = raw.time.ut - ApsisRefineHalfWindowDays;
        var hi = raw.time.ut + ApsisRefineHalfWindowDays;
        if (RadialDot(lo) * sign < 0.0 && RadialDot(hi) * sign > 0.0)
        {
            for (var i = 0; i < ApsisRefineIterations; i++)
            {
                var mid = 0.5 * (lo + hi);
                if (RadialDot(mid) * sign < 0.0)
                    lo = mid;
                else
                    hi = mid;
            }

            var ut = 0.5 * (lo + hi);
            var refinedTime = new AstroTime(ut);
            var distKm = Astronomy.GeoMoon(refinedTime).Length() * Astronomy.KM_PER_AU;
            return new CachedApsis(ut, refinedTime.ToUtcDateTime(), raw.kind, distKm);
        }

        return new CachedApsis(raw.time.ut, raw.time.ToUtcDateTime(), raw.kind, raw.dist_km);
    }

    private static double RadialDot(double ut)
    {
        var s = Astronomy.GeoMoonState(new AstroTime(ut));
        return s.x * s.vx + s.y * s.vy + s.z * s.vz;
    }

    private static ((DateTime, double), (DateTime, double), bool, double) FormatApsides(
        AstroTime now, CachedApsis? last, CachedApsis firstAfter, CachedApsis secondAfter)
    {
        var perigee = firstAfter.Kind == ApsisKind.Pericenter ? firstAfter : secondAfter;
        var apogee = firstAfter.Kind == ApsisKind.Apocenter ? firstAfter : secondAfter;
        var lastWasPerigee = last is { } l ? l.Kind == ApsisKind.Pericenter : firstAfter.Kind == ApsisKind.Apocenter;
        var days = last is { } l2 ? now.ut - l2.Ut : double.NaN;
        return ((perigee.Utc, perigee.DistanceKm), (apogee.Utc, apogee.DistanceKm), lastWasPerigee, days);
    }
}
