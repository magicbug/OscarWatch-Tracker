using System.Reflection;
using CosineKitty;

namespace OscarWatch.Core.Eme;

/// <summary>
/// The sky noise behind the Moon.
/// </summary>
/// <param name="GalacticLongitudeDeg">Galactic longitude of the Moon, 0 to 360 degrees.</param>
/// <param name="GalacticLatitudeDeg">Galactic latitude of the Moon, minus 90 to plus 90 degrees.</param>
/// <param name="SkyTemperatureK">Brightness temperature of the sky behind the Moon at the operating frequency.</param>
/// <param name="ColdSkyTemperatureK">The coldest sky at that frequency, the reference for the rise in noise.</param>
/// <param name="ExtraNoiseDb">
/// How far the sky behind the Moon is above the coldest sky, in decibels, <c>10 log10 (T sky / T cold)</c>. A receiver
/// with noise of its own sees less than this, so it is the most the sky can cost, not a measure of the whole station.
/// </param>
public sealed record SkyNoise(
    double GalacticLongitudeDeg,
    double GalacticLatitudeDeg,
    double SkyTemperatureK,
    double ColdSkyTemperatureK,
    double ExtraNoiseDb);

/// <summary>
/// Galactic sky noise from the 2014 reprocessed Haslam 408 MHz all-sky map (Remazeilles et al. 2015, MNRAS 451,
/// 4311), averaged onto a 2 degree grid and scaled to the operating frequency with a spectral index of -2.6, plus
/// the 2.725 K cosmic microwave background. The grid is built by <c>tools/build_haslam_grid.py</c>. It is a guide
/// to when the galactic plane is behind the Moon: it ignores the Sun, the receiver and the antenna's sidelobes.
/// </summary>
public static class GalacticSkyNoise
{
    public const double ReferenceMHz = 408.0;
    public const double SpectralIndex = 2.6;
    public const double CosmicMicrowaveBackgroundK = 2.725;

    private const string ResourceName = "OscarWatch.Core.Eme.Haslam408Grid.bin";

    // J2000 position of the north galactic pole, and the galactic longitude of the north celestial pole.
    private const double PoleRaDeg = 192.85948;
    private const double PoleDecDeg = 27.12825;
    private const double NorthCelestialPoleLongitudeDeg = 122.93192;

    private static readonly Lazy<Grid> Data = new(Load);

    /// <summary>Galactic longitude (0 to 360) and latitude of a J2000 position.</summary>
    public static (double LongitudeDeg, double LatitudeDeg) ToGalactic(double raHoursJ2000, double decDegJ2000)
    {
        const double ToRad = Math.PI / 180.0;
        var ra = raHoursJ2000 * 15.0 * ToRad;
        var dec = decDegJ2000 * ToRad;
        var poleRa = PoleRaDeg * ToRad;
        var poleDec = PoleDecDeg * ToRad;

        var sinB = Math.Sin(dec) * Math.Sin(poleDec) + Math.Cos(dec) * Math.Cos(poleDec) * Math.Cos(ra - poleRa);
        var b = Math.Asin(Math.Clamp(sinB, -1.0, 1.0));
        var y = Math.Cos(dec) * Math.Sin(ra - poleRa);
        var x = Math.Sin(dec) * Math.Cos(poleDec) - Math.Cos(dec) * Math.Sin(poleDec) * Math.Cos(ra - poleRa);
        var l = NorthCelestialPoleLongitudeDeg - Math.Atan2(y, x) / ToRad;
        return (Wrap360(l), b / ToRad);
    }

    /// <summary>The 408 MHz brightness temperature in kelvin at a galactic position, interpolated between grid cells.</summary>
    public static double BrightnessAt408MHz(double longitudeDeg, double latitudeDeg)
    {
        var grid = Data.Value;
        var column = (Wrap360(longitudeDeg) - 1.0) / 2.0;
        var row = (Math.Clamp(latitudeDeg, -90.0, 90.0) + 89.0) / 2.0;
        row = Math.Clamp(row, 0.0, grid.Rows - 1.0);

        var c0 = (int)Math.Floor(column);
        var fc = column - c0;
        var r0 = (int)Math.Floor(row);
        var fr = row - r0;
        var r1 = Math.Min(r0 + 1, grid.Rows - 1);
        var cA = Mod(c0, grid.Columns);
        var cB = Mod(c0 + 1, grid.Columns);

        var low = Lerp(grid.Log10(r0, cA), grid.Log10(r0, cB), fc);
        var high = Lerp(grid.Log10(r1, cA), grid.Log10(r1, cB), fc);
        return Math.Pow(10.0, Lerp(low, high, fr));
    }

    /// <summary>The sky temperature at <paramref name="frequencyMHz"/> for a given 408 MHz brightness.</summary>
    public static double ScaleToFrequency(double brightnessAt408K, double frequencyMHz) =>
        brightnessAt408K * Math.Pow(frequencyMHz / ReferenceMHz, -SpectralIndex) + CosmicMicrowaveBackgroundK;

    /// <summary>The coldest sky anywhere at <paramref name="frequencyMHz"/>.</summary>
    public static double ColdSkyTemperatureK(double frequencyMHz) =>
        ScaleToFrequency(Data.Value.MinimumBrightnessK, frequencyMHz);

    /// <summary>The sky noise for a J2000 position, or null when the position or the frequency is not a number.</summary>
    public static SkyNoise? FromEquatorial(double raHoursJ2000, double decDegJ2000, double frequencyMHz)
    {
        if (!double.IsFinite(raHoursJ2000) || !double.IsFinite(decDegJ2000)
            || !double.IsFinite(frequencyMHz) || frequencyMHz <= 0)
            return null;
        var (l, b) = ToGalactic(raHoursJ2000, decDegJ2000);
        var sky = ScaleToFrequency(BrightnessAt408MHz(l, b), frequencyMHz);
        var cold = ColdSkyTemperatureK(frequencyMHz);
        return new SkyNoise(l, b, sky, cold, 10.0 * Math.Log10(sky / cold));
    }

    /// <summary>The sky noise behind the Moon at <paramref name="utc"/> as seen from the station.</summary>
    public static SkyNoise? At(DateTime utc, StationPosition station, double frequencyMHz)
    {
        if (!double.IsFinite(station.LatitudeDeg) || !double.IsFinite(station.LongitudeDeg)
            || !double.IsFinite(station.HeightMetres) || Math.Abs(station.LatitudeDeg) > 90
            || utc.Year < 1800 || utc.Year > 2200)
            return null;
        try
        {
            var time = new AstroTime(utc.Kind == DateTimeKind.Utc ? utc : DateTime.SpecifyKind(utc, DateTimeKind.Utc));
            var observer = new Observer(station.LatitudeDeg, station.LongitudeDeg, station.HeightMetres);
            var moon = Astronomy.Equator(Body.Moon, time, observer, EquatorEpoch.J2000, Aberration.Corrected);
            return FromEquatorial(moon.ra, moon.dec, frequencyMHz);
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

    private static Grid Load()
    {
        using var stream = typeof(GalacticSkyNoise).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"The sky noise grid {ResourceName} is not in the assembly.");
        using var reader = new BinaryReader(stream);
        var columns = reader.ReadUInt16();
        var rows = reader.ReadUInt16();
        var scale = reader.ReadUInt16();
        var values = new double[rows * columns];
        var minimum = double.MaxValue;
        for (var i = 0; i < values.Length; i++)
        {
            values[i] = reader.ReadUInt16() / (double)scale;
            minimum = Math.Min(minimum, values[i]);
        }
        return new Grid(columns, rows, values, Math.Pow(10.0, minimum));
    }

    private sealed class Grid(int columns, int rows, double[] log10Values, double minimumBrightnessK)
    {
        public int Columns { get; } = columns;
        public int Rows { get; } = rows;
        public double MinimumBrightnessK { get; } = minimumBrightnessK;
        public double Log10(int row, int column) => log10Values[row * Columns + column];
    }

    private static double Lerp(double a, double b, double t) => a + (b - a) * t;

    private static int Mod(int value, int modulus) => ((value % modulus) + modulus) % modulus;

    private static double Wrap360(double deg)
    {
        var d = deg % 360.0;
        return d < 0 ? d + 360.0 : d;
    }
}
