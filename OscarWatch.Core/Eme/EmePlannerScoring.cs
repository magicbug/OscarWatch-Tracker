namespace OscarWatch.Core.Eme;

/// <summary>Quality scoring for EME planner days and windows (0 to 100).</summary>
public static class EmePlannerScoring
{
    public static EmePlannerOutlookBand BandFromScore(int score) => score switch
    {
        >= 75 => EmePlannerOutlookBand.Good,
        >= 50 => EmePlannerOutlookBand.Fair,
        >= 25 => EmePlannerOutlookBand.Poor,
        > 0 => EmePlannerOutlookBand.Bad,
        _ => EmePlannerOutlookBand.None
    };

    /// <summary>
    /// Combines degradation, declination, window length, sky noise, and Sun proximity into one score.
    /// </summary>
    public static int ScoreWindow(
        double extraLossDb,
        double declinationDeg,
        TimeSpan duration,
        SkyNoise? skyNoise,
        MoonSkyContext? skyContext,
        double? spatialPolOffsetDeg)
    {
        var path = PathComponent(extraLossDb);
        var decl = DeclinationComponent(declinationDeg);
        var length = DurationComponent(duration);
        var noise = SkyNoiseComponent(skyNoise);
        var sun = SunComponent(skyContext);
        var pol = PolComponent(spatialPolOffsetDeg);

        var weighted = path * 0.22 + decl * 0.15 + length * 0.23 + noise * 0.20 + sun * 0.20 + pol * 0.10;
        return (int)Math.Clamp(Math.Round(weighted * 100.0), 0, 100);
    }

    public static double PathComponent(double extraLossDb)
    {
        if (!double.IsFinite(extraLossDb))
            return 0.5;
        return EmeLinkMath.ClassOf(extraLossDb) switch
        {
            PathLossClass.Good => 1.0,
            PathLossClass.Fair => 0.75,
            PathLossClass.Poor => 0.45,
            _ => 0.2
        };
    }

    public static double DeclinationComponent(double declinationDeg)
    {
        if (!double.IsFinite(declinationDeg))
            return 0.5;
        return Math.Clamp(Math.Abs(declinationDeg) / 28.0, 0.0, 1.0);
    }

    public static double DurationComponent(TimeSpan duration)
    {
        if (duration <= TimeSpan.Zero)
            return 0.0;
        var hours = duration.TotalHours;
        return Math.Clamp(hours / 6.0, 0.0, 1.0);
    }

    public static double SkyNoiseComponent(SkyNoise? noise)
    {
        if (noise is null || !double.IsFinite(noise.SkyTemperatureK))
            return 0.6;
        const double cold = 25.0;
        const double hot = 250.0;
        var t = Math.Clamp(noise.SkyTemperatureK, cold, hot);
        return 1.0 - (t - cold) / (hot - cold);
    }

    public static double SunComponent(MoonSkyContext? sky)
    {
        if (sky is null)
            return 0.6;
        if (sky.SunTooClose)
            return 0.05;
        return Math.Clamp(sky.SunSeparationDeg / 35.0, 0.0, 1.0);
    }

    public static double PolComponent(double? spatialOffsetDeg)
    {
        if (spatialOffsetDeg is not { } o || !double.IsFinite(o))
            return 0.7;
        return 1.0 - Math.Clamp(Math.Abs(o) / 90.0, 0.0, 1.0);
    }

    public static PathLossClass PolLossBandFromOffset(double? spatialOffsetDeg)
    {
        if (spatialOffsetDeg is not { } o || !double.IsFinite(o))
            return PathLossClass.Fair;
        var abs = Math.Abs(o);
        return abs switch
        {
            < 22.5 => PathLossClass.Good,
            < 45.0 => PathLossClass.Fair,
            < 67.5 => PathLossClass.Poor,
            _ => PathLossClass.Bad
        };
    }
}