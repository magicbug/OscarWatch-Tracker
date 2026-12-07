using System.Globalization;
using System.Text;
using OscarWatch.Core.Eme;
using OscarWatch.Core.Models;
using OscarWatch.Localization;

namespace OscarWatch.ViewModels;

/// <summary>
/// Builds the readable text for the Moon panel from a frame, using localised strings. The text carries
/// everything the panel shows, so nothing depends on colour: the Moon's state, the path loss class,
/// polarisation losses, and active warnings are all words.
/// </summary>
internal static class EmeTextBuilder
{
    public const string KeyWindowTitle = "Window.Moon.Title";
    public const string KeyEmptyNoPosition = "Moon.Empty.NoPosition";
    public const string KeyFrequencyInvalid = "Moon.FrequencyInvalid";
    public const string KeyDxLocatorInvalid = "Moon.DxLocatorInvalid";

    public const string KeySectionPosition = "Moon.Section.Position";
    public const string KeySectionEcho = "Moon.Section.Echo";
    public const string KeySectionPolarisation = "Moon.Section.Polarisation";
    public const string KeySectionMoon = "Moon.Section.Moon";
    public const string KeySectionVisibility = "Moon.Section.Visibility";
    public const string KeySectionDx = "Moon.Section.Dx";

    public const string KeyLabelAzimuth = "Moon.Label.Azimuth";
    public const string KeyLabelElevation = "Moon.Label.Elevation";
    public const string KeyLabelHourAngle = "Moon.Label.HourAngle";
    public const string KeyLabelGreenwichHourAngle = "Moon.Label.GreenwichHourAngle";
    public const string KeyLabelDeclination = "Moon.Label.Declination";
    public const string KeyLabelSublunar = "Moon.Label.Sublunar";
    public const string KeyLabelDistance = "Moon.Label.Distance";
    public const string KeyLabelRangeRate = "Moon.Label.RangeRate";
    public const string KeyLabelEchoDelay = "Moon.Label.EchoDelay";
    public const string KeyLabelOwnEcho = "Moon.Label.OwnEcho";
    public const string KeyLabelExtraLoss = "Moon.Label.ExtraLoss";
    public const string KeyLabelAbsoluteLoss = "Moon.Label.AbsoluteLoss";
    public const string KeyLabelPhase = "Moon.Label.Phase";
    public const string KeyLabelDiameter = "Moon.Label.Diameter";
    public const string KeyLabelNextPerigee = "Moon.Label.NextPerigee";
    public const string KeyLabelNextApogee = "Moon.Label.NextApogee";
    public const string KeyLabelLastApsis = "Moon.Label.LastApsis";
    public const string KeyLabelSunSeparation = "Moon.Label.SunSeparation";
    public const string KeyLabelGalacticSeparation = "Moon.Label.GalacticSeparation";
    public const string KeyLabelStatus = "Moon.Label.Status";
    public const string KeyLabelNext = "Moon.Label.Next";
    public const string KeyLabelTime = "Moon.Label.Time";
    public const string KeyLabelApparentElevation = "Moon.Label.ApparentElevation";
    public const string KeyLabelSkyNoise = "Moon.Label.SkyNoise";
    public const string KeyLabelGalacticPosition = "Moon.Label.GalacticPosition";
    public const string KeyLabelLibration = "Moon.Label.Libration";
    public const string KeyLabelTracking = "Moon.Label.Tracking";
    public const string KeyLabelDxStation = "Moon.Label.DxStation";
    public const string KeyLabelDxPosition = "Moon.Label.DxPosition";
    public const string KeyLabelDxMutual = "Moon.Label.DxMutual";
    public const string KeyLabelDxNext = "Moon.Label.DxNext";
    public const string KeyLabelSpatialOffset = "Moon.Label.SpatialOffset";
    public const string KeyLabelFaradayHome = "Moon.Label.FaradayHome";
    public const string KeyLabelFaradayDx = "Moon.Label.FaradayDx";
    public const string KeyLabelSolarFlux = "Moon.Label.SolarFlux";
    public const string KeyLabelTheyHearYou = "Moon.Label.TheyHearYou";
    public const string KeyLabelYouHearThem = "Moon.Label.YouHearThem";
    public const string KeyLabelOwnEchoPolar = "Moon.Label.OwnEchoPolar";

    public const string KeyValueDegrees = "Moon.Value.Degrees";
    public const string KeyValuePosition = "Moon.Value.Position";
    public const string KeyValueKilometres = "Moon.Value.Kilometres";
    public const string KeyValueRangeRate = "Moon.Value.RangeRate";
    public const string KeyValueSeconds = "Moon.Value.Seconds";
    public const string KeyValueHertz = "Moon.Value.Hertz";
    public const string KeyValueDecibels = "Moon.Value.Decibels";
    public const string KeyValueExtraLoss = "Moon.Value.ExtraLoss";
    public const string KeyValuePhase = "Moon.Value.Phase";
    public const string KeyValueDiameter = "Moon.Value.Diameter";
    public const string KeyValueApsis = "Moon.Value.Apsis";
    public const string KeyValueLastApsis = "Moon.Value.LastApsis";
    public const string KeyValueSeparation = "Moon.Value.Separation";
    public const string KeyValueSeparationFlag = "Moon.Value.SeparationFlag";
    public const string KeyValueTimeUtc = "Moon.Value.TimeUtc";
    public const string KeyValueSkyNoise = "Moon.Value.SkyNoise";
    public const string KeyValueGalacticPosition = "Moon.Value.GalacticPosition";
    public const string KeyValueLibration = "Moon.Value.Libration";
    public const string KeyValueTracking = "Moon.Value.Tracking";
    public const string KeyValueDxPosition = "Moon.Value.DxPosition";
    public const string KeyValueSpatialOffset = "Moon.Value.SpatialOffset";
    public const string KeyValueSpatialCircular = "Moon.Value.SpatialCircular";
    public const string KeyValueSpatialNone = "Moon.Value.SpatialNone";
    public const string KeyValueFaradayRange = "Moon.Value.FaradayRange";
    public const string KeyValuePolarLeg = "Moon.Value.PolarLeg";
    public const string KeyValuePolarUnpredictable = "Moon.Value.PolarUnpredictable";
    public const string KeyValuePolarCircularNote = "Moon.Value.PolarCircularNote";
    public const string KeyValueSolarFluxNoaa = "Moon.Value.SolarFluxNoaa";
    public const string KeyValueSolarFluxManual = "Moon.Value.SolarFluxManual";
    public const string KeyValueSolarFluxDefault = "Moon.Value.SolarFluxDefault";
    public const string KeyValueDurationHoursMinutes = "Moon.Value.DurationHoursMinutes";
    public const string KeyValueDurationMinutes = "Moon.Value.DurationMinutes";

    public const string KeyFlagSun = "Moon.Flag.Sun";
    public const string KeyFlagGalactic = "Moon.Flag.Galactic";
    public const string KeyNoteNewMoon = "Moon.Note.NewMoon";
    public const string KeyNoteFreeSpace = "Moon.Note.FreeSpace";
    public const string KeyNoteElevation = "Moon.Note.Elevation";
    public const string KeyNoteSkyNoise = "Moon.Note.SkyNoise";
    public const string KeyNoteOneWayTheyHearYou = "Moon.Note.OneWayTheyHearYou";
    public const string KeyNoteOneWayYouHearThem = "Moon.Note.OneWayYouHearThem";

    public const string KeyNowAzEl = "Moon.Now.AzEl";
    public const string KeyNowOwnEcho = "Moon.Now.OwnEcho";
    public const string KeyNowDxSignal = "Moon.Now.DxSignal";
    public const string KeyNowSetsIn = "Moon.Now.SetsIn";
    public const string KeyNowRisesIn = "Moon.Now.RisesIn";
    public const string KeyNowWarningSun = "Moon.Now.WarningSun";
    public const string KeyNowWarningGalactic = "Moon.Now.WarningGalactic";
    public const string KeyCollapsedSummary = "Moon.Collapsed.Summary";
    public const string KeyCollapsedSummaryEcho = "Moon.Collapsed.SummaryEcho";
    public const string KeyPlanNextShared = "Moon.Plan.NextShared";
    public const string KeyPlanNoShared = "Moon.Plan.NoShared";
    public const string KeyPlanNextHome = "Moon.Plan.NextHome";
    public const string KeyPlanNoHome = "Moon.Plan.NoHome";

    public const string KeyStatusUp = "Moon.Status.Up";
    public const string KeyStatusDown = "Moon.Status.Down";
    public const string KeyStatusAboveMax = "Moon.Status.AboveMax";
    public const string KeyStatusHorizonMask = "Moon.Status.HorizonMask";
    public const string KeyShortUp = "Moon.Short.Up";
    public const string KeyShortDown = "Moon.Short.Down";
    public const string KeyNextRise = "Moon.Next.Rise";
    public const string KeyNextSet = "Moon.Next.Set";
    public const string KeyNextNone = "Moon.Next.None";

    public const string KeyApsisPerigee = "Moon.Apsis.Perigee";
    public const string KeyApsisApogee = "Moon.Apsis.Apogee";

    public const string KeyClassGood = "Moon.Class.Good";
    public const string KeyClassFair = "Moon.Class.Fair";
    public const string KeyClassPoor = "Moon.Class.Poor";
    public const string KeyClassBad = "Moon.Class.Bad";

    public const string KeyPhaseNew = "Moon.Phase.New";
    public const string KeyPhaseWaxingCrescent = "Moon.Phase.WaxingCrescent";
    public const string KeyPhaseFirstQuarter = "Moon.Phase.FirstQuarter";
    public const string KeyPhaseWaxingGibbous = "Moon.Phase.WaxingGibbous";
    public const string KeyPhaseFull = "Moon.Phase.Full";
    public const string KeyPhaseWaningGibbous = "Moon.Phase.WaningGibbous";
    public const string KeyPhaseLastQuarter = "Moon.Phase.LastQuarter";
    public const string KeyPhaseWaningCrescent = "Moon.Phase.WaningCrescent";

    public const string KeyAccessibleName = "Moon.Accessible.Name";
    public const string KeyAccessibleSummaryUp = "Moon.Accessible.Summary.Up";
    public const string KeyAccessibleSummaryDown = "Moon.Accessible.Summary.Down";
    public const string KeyAccessibleSummaryAboveMax = "Moon.Accessible.Summary.AboveMax";
    public const string KeyAccessibleSummaryHorizonMask = "Moon.Accessible.Summary.HorizonMask";
    public const string KeyCopyHeader = "Moon.Copy.Header";

    /// <summary>The words for a path loss class: "good", "fair", "poor" or "bad".</summary>
    public static string ClassWord(ILocalizationService l, PathLossClass c) => l.Get(c switch
    {
        PathLossClass.Good => KeyClassGood,
        PathLossClass.Fair => KeyClassFair,
        PathLossClass.Poor => KeyClassPoor,
        _ => KeyClassBad
    });

    public static string PhaseWord(ILocalizationService l, MoonPhaseName p) => l.Get(p switch
    {
        MoonPhaseName.New => KeyPhaseNew,
        MoonPhaseName.WaxingCrescent => KeyPhaseWaxingCrescent,
        MoonPhaseName.FirstQuarter => KeyPhaseFirstQuarter,
        MoonPhaseName.WaxingGibbous => KeyPhaseWaxingGibbous,
        MoonPhaseName.Full => KeyPhaseFull,
        MoonPhaseName.WaningGibbous => KeyPhaseWaningGibbous,
        MoonPhaseName.LastQuarter => KeyPhaseLastQuarter,
        _ => KeyPhaseWaningCrescent
    });

    /// <summary>Describes whether the Moon is up or which visibility limit currently excludes it.</summary>
    public static string StatusText(ILocalizationService l, EmeFrame f) => f.VisibilityStatus switch
    {
        MoonVisibilityStatus.Up => l.Get(KeyStatusUp, f.EffectiveFloorDeg),
        MoonVisibilityStatus.AboveMaximumElevation => l.Get(KeyStatusAboveMax, f.MaximumElevationDeg),
        MoonVisibilityStatus.BlockedByHorizonMask => l.Get(KeyStatusHorizonMask, f.EffectiveFloorDeg),
        _ => l.Get(KeyStatusDown, f.ElevationLimitDeg)
    };

    /// <summary>Header status line with countdown to next rise or set when known.</summary>
    public static string LiveBannerText(ILocalizationService l, EmeFrame f, Func<DateTime, string> formatTime)
    {
        if (f.IsNextEventPending || f.Next is null)
            return StatusText(l, f);

        var remaining = f.Next.TimeUtc - f.TimeUtc;
        if (remaining <= TimeSpan.Zero)
            return StatusText(l, f);

        var duration = FormatDuration(l, remaining);
        return f.IsUp && f.Next.IsSet
            ? l.Get(KeyNowSetsIn, formatTime(f.Next.TimeUtc), duration)
            : !f.IsUp && !f.Next.IsSet
                ? l.Get(KeyNowRisesIn, formatTime(f.Next.TimeUtc), duration)
                : StatusText(l, f);
    }

    public static string FormatDuration(ILocalizationService l, TimeSpan span)
    {
        var totalMinutes = Math.Max(1, (int)Math.Round(span.TotalMinutes));
        var hours = totalMinutes / 60;
        var minutes = totalMinutes % 60;
        return hours > 0
            ? l.Get(KeyValueDurationHoursMinutes, hours, minutes)
            : l.Get(KeyValueDurationMinutes, minutes);
    }

    public static string? WarningBannerText(ILocalizationService l, EmeFrame f)
    {
        var parts = new List<string>(3);
        if (f.Sky is { SunTooClose: true } sun)
            parts.Add(l.Get(KeyNowWarningSun, sun.SunSeparationDeg));
        if (f.Sky is { GalacticCentreTooClose: true, GalacticCentreSeparationDeg: { } gal })
            parts.Add(l.Get(KeyNowWarningGalactic, gal));
        if (f.Polarisation?.Asymmetry == PolarisationAsymmetry.TheyHearYouPoorly)
            parts.Add(l.Get(KeyNoteOneWayTheyHearYou));
        else if (f.Polarisation?.Asymmetry == PolarisationAsymmetry.YouHearThemPoorly)
            parts.Add(l.Get(KeyNoteOneWayYouHearThem));
        return parts.Count == 0 ? null : string.Join(" ", parts);
    }

    public static string CollapsedSummary(ILocalizationService l, EmeFrame f, string radioRxText) =>
        f.OwnEchoShiftHz is { } echo
            ? l.Get(KeyCollapsedSummaryEcho, f.Sample.AzimuthDeg, f.Sample.ElevationDeg, radioRxText, echo)
            : l.Get(KeyCollapsedSummary, f.Sample.AzimuthDeg, f.Sample.ElevationDeg, radioRxText);

    public static string NextText(ILocalizationService l, EmeFrame f, Func<DateTime, string> formatTime) =>
        f.Next is null
            ? l.Get(KeyNextNone)
            : l.Get(f.Next.IsSet ? KeyNextSet : KeyNextRise, formatTime(f.Next.TimeUtc));

    public static IReadOnlyList<EarthViewStatusRow> PositionRows(ILocalizationService l, EmeFrame f)
    {
        var s = f.Sample;
        string Deg(double v) => l.Get(KeyValueDegrees, v);

        var rows = new List<EarthViewStatusRow>
        {
            new(l.Get(KeyLabelAzimuth), Deg(s.AzimuthDeg)),
            new(l.Get(KeyLabelElevation), Deg(s.ElevationDeg))
        };
        if (double.IsFinite(f.ApparentElevationDeg))
            rows.Add(new(l.Get(KeyLabelApparentElevation), Deg(f.ApparentElevationDeg)));
        rows.Add(new(l.Get(KeyLabelHourAngle), Deg(s.LocalHourAngleDeg)));
        rows.Add(new(l.Get(KeyLabelGreenwichHourAngle), Deg(s.GreenwichHourAngleDeg)));
        rows.Add(new(l.Get(KeyLabelDeclination), Deg(s.DeclinationDeg)));
        rows.Add(new(l.Get(KeyLabelSublunar), l.Get(KeyValuePosition, s.SublunarLatitudeDeg, s.SublunarLongitudeDeg)));
        rows.Add(new(null, l.Get(KeyNoteElevation)));
        return rows;
    }

    public static IReadOnlyList<EarthViewStatusRow> PathRows(ILocalizationService l, EmeFrame f)
    {
        var s = f.Sample;
        var echo = new List<EarthViewStatusRow>
        {
            new(l.Get(KeyLabelDistance), l.Get(KeyValueKilometres, s.DistanceKm)),
            new(l.Get(KeyLabelRangeRate), l.Get(KeyValueRangeRate, s.RangeRateKmPerS)),
            new(l.Get(KeyLabelEchoDelay), l.Get(KeyValueSeconds, f.EchoDelaySeconds))
        };
        if (f.OwnEchoShiftHz is { } shift)
            echo.Add(new(l.Get(KeyLabelOwnEcho), l.Get(KeyValueHertz, shift)));
        echo.Add(new(l.Get(KeyLabelExtraLoss), l.Get(KeyValueExtraLoss, f.ExtraPathLossDb, ClassWord(l, f.LossClass))));
        if (f.AbsolutePathLossDb is { } absolute)
            echo.Add(new(l.Get(KeyLabelAbsoluteLoss), l.Get(KeyValueDecibels, absolute)));
        if (f.LibrationSpreadHz is { } spread)
            echo.Add(new(l.Get(KeyLabelLibration), l.Get(KeyValueLibration, spread)));
        if (f.SkyNoise is { } noise)
        {
            echo.Add(new(l.Get(KeyLabelSkyNoise), l.Get(KeyValueSkyNoise, noise.SkyTemperatureK, noise.ExtraNoiseDb)));
            echo.Add(new(null, l.Get(KeyNoteSkyNoise)));
        }
        echo.Add(new(null, l.Get(KeyNoteFreeSpace)));
        return echo;
    }

    public static IReadOnlyList<EarthViewStatusRow> PolarisationRows(
        ILocalizationService l, EmeFrame f, Func<DateTime, string> formatTime)
    {
        var rows = new List<EarthViewStatusRow>();
        var pol = f.Polarisation;
        if (f.Circular || pol is { Circular: true })
        {
            rows.Add(new(null, l.Get(KeyValuePolarCircularNote)));
            return rows;
        }

        if (pol is null)
            return rows;

        if (f.Dx is not null)
        {
            rows.Add(new(
                l.Get(KeyLabelSpatialOffset),
                pol.SpatialOffsetDeg is { } spatial
                    ? l.Get(KeyValueSpatialOffset, spatial)
                    : l.Get(KeyValueSpatialNone)));
        }

        if (pol.HomeFaraday is { } homeFaraday)
        {
            rows.Add(new(
                l.Get(KeyLabelFaradayHome),
                l.Get(KeyValueFaradayRange, homeFaraday.MagnitudeDeg, homeFaraday.MinMagnitudeDeg, homeFaraday.MaxMagnitudeDeg)));
        }

        if (pol.DxFaraday is { } dxFaraday)
        {
            rows.Add(new(
                l.Get(KeyLabelFaradayDx),
                l.Get(KeyValueFaradayRange, dxFaraday.MagnitudeDeg, dxFaraday.MinMagnitudeDeg, dxFaraday.MaxMagnitudeDeg)));
        }

        rows.Add(new(l.Get(KeyLabelSolarFlux), FormatSolarFlux(l, pol.SolarFlux, formatTime)));

        if (pol.HomeToDx is { } toDx)
            rows.Add(new(l.Get(KeyLabelTheyHearYou), FormatLeg(l, toDx)));
        if (pol.DxToHome is { } toHome)
            rows.Add(new(l.Get(KeyLabelYouHearThem), FormatLeg(l, toHome)));
        if (pol.OwnEcho is { } ownEcho)
            rows.Add(new(l.Get(KeyLabelOwnEchoPolar), FormatLeg(l, ownEcho)));

        if (pol.Asymmetry == PolarisationAsymmetry.TheyHearYouPoorly)
            rows.Add(new(null, l.Get(KeyNoteOneWayTheyHearYou)));
        else if (pol.Asymmetry == PolarisationAsymmetry.YouHearThemPoorly)
            rows.Add(new(null, l.Get(KeyNoteOneWayYouHearThem)));

        return rows;
    }

    public static string FormatLeg(ILocalizationService l, PolarisationLeg leg) =>
        leg.IsUnpredictable
            ? l.Get(KeyValuePolarUnpredictable)
            : l.Get(KeyValuePolarLeg, leg.OffsetDeg, leg.LossDb);

    public static string FormatSolarFlux(ILocalizationService l, SolarFluxInfo flux, Func<DateTime, string> formatTime) =>
        flux.Source switch
        {
            SolarFluxSource.CachedNoaa when (flux.ObservedUtc ?? flux.FetchedUtc) is { } stamp =>
                l.Get(KeyValueSolarFluxNoaa, flux.FluxSfu, formatTime(stamp)),
            SolarFluxSource.ManualOverride =>
                l.Get(KeyValueSolarFluxManual, flux.FluxSfu),
            _ =>
                l.Get(KeyValueSolarFluxDefault, flux.FluxSfu)
        };

    public static IReadOnlyList<EarthViewStatusRow> MoonTabRows(
        ILocalizationService l, EmeFrame f, Func<DateTime, string> formatTime)
    {
        var rows = new List<EarthViewStatusRow>();
        if (f.Sky is { } sky)
        {
            rows.Add(new(l.Get(KeyLabelPhase), l.Get(KeyValuePhase, PhaseWord(l, sky.Phase), sky.IlluminatedPercent)));
            rows.Add(new(l.Get(KeyLabelDiameter), l.Get(KeyValueDiameter, sky.ApparentDiameterArcmin)));
            rows.Add(new(l.Get(KeyLabelNextPerigee), l.Get(KeyValueApsis, formatTime(sky.NextPerigee.Utc), sky.NextPerigee.DistanceKm)));
            rows.Add(new(l.Get(KeyLabelNextApogee), l.Get(KeyValueApsis, formatTime(sky.NextApogee.Utc), sky.NextApogee.DistanceKm)));
            if (double.IsFinite(sky.DaysSinceLastApsis))
            {
                rows.Add(new(l.Get(KeyLabelLastApsis),
                    l.Get(KeyValueLastApsis, l.Get(sky.LastApsisWasPerigee ? KeyApsisPerigee : KeyApsisApogee), sky.DaysSinceLastApsis)));
            }
            rows.Add(new(l.Get(KeyLabelSunSeparation), sky.SunTooClose
                ? l.Get(KeyValueSeparationFlag, sky.SunSeparationDeg, l.Get(KeyFlagSun))
                : l.Get(KeyValueSeparation, sky.SunSeparationDeg)));
            if (sky.GalacticCentreSeparationDeg is { } galactic)
            {
                rows.Add(new(l.Get(KeyLabelGalacticSeparation), sky.GalacticCentreTooClose
                    ? l.Get(KeyValueSeparationFlag, galactic, l.Get(KeyFlagGalactic))
                    : l.Get(KeyValueSeparation, galactic)));
            }
            if (f.SkyNoise is { } noise)
            {
                rows.Add(new(l.Get(KeyLabelGalacticPosition),
                    l.Get(KeyValueGalacticPosition, noise.GalacticLongitudeDeg, noise.GalacticLatitudeDeg)));
            }
            if (sky.Phase == MoonPhaseName.New)
                rows.Add(new(null, l.Get(KeyNoteNewMoon)));
        }

        foreach (var posRow in PositionRows(l, f))
            rows.Add(posRow);

        return rows;
    }

    public static string PlanWindowSummary(
        ILocalizationService l,
        DateTime nowUtc,
        bool hasDx,
        IReadOnlyList<PassInfo> homeWindows,
        IReadOnlyList<(DateTime StartUtc, DateTime EndUtc)> sharedWindows,
        Func<DateTime, string> formatTime)
    {
        if (hasDx)
        {
            foreach (var (start, end) in sharedWindows)
            {
                if (end > nowUtc)
                    return l.Get(KeyPlanNextShared, formatTime(start), formatTime(end), FormatDuration(l, end - start));
            }
            return l.Get(KeyPlanNoShared);
        }

        foreach (var w in homeWindows)
        {
            if (w.LosUtc > nowUtc)
                return l.Get(KeyPlanNextHome, formatTime(w.AosUtc), formatTime(w.LosUtc), FormatDuration(l, w.LosUtc - w.AosUtc));
        }

        return l.Get(KeyPlanNoHome);
    }

    /// <summary>The facts in sections: position, echo and path, polarisation, the Moon today, DX, and rise and set.</summary>
    public static IReadOnlyList<EarthViewStatusSection> Sections(
        ILocalizationService l, EmeFrame f, Func<DateTime, string> formatTime, bool trackMoon = false)
    {
        var position = PositionRows(l, f);

        var s = f.Sample;
        var echo = new List<EarthViewStatusRow>
        {
            new(l.Get(KeyLabelDistance), l.Get(KeyValueKilometres, s.DistanceKm)),
            new(l.Get(KeyLabelRangeRate), l.Get(KeyValueRangeRate, s.RangeRateKmPerS)),
            new(l.Get(KeyLabelEchoDelay), l.Get(KeyValueSeconds, f.EchoDelaySeconds))
        };
        if (f.OwnEchoShiftHz is { } shift)
            echo.Add(new(l.Get(KeyLabelOwnEcho), l.Get(KeyValueHertz, shift)));
        echo.Add(new(l.Get(KeyLabelExtraLoss), l.Get(KeyValueExtraLoss, f.ExtraPathLossDb, ClassWord(l, f.LossClass))));
        if (f.AbsolutePathLossDb is { } absolute)
            echo.Add(new(l.Get(KeyLabelAbsoluteLoss), l.Get(KeyValueDecibels, absolute)));
        if (f.LibrationSpreadHz is { } spread)
            echo.Add(new(l.Get(KeyLabelLibration), l.Get(KeyValueLibration, spread)));
        echo.Add(new(null, l.Get(KeyNoteFreeSpace)));

        var sections = new List<EarthViewStatusSection>
        {
            new(l.Get(KeySectionPosition), position),
            new(l.Get(KeySectionEcho), echo)
        };

        var polarRows = PolarisationRows(l, f, formatTime);
        if (polarRows.Count > 0)
            sections.Add(new(l.Get(KeySectionPolarisation), polarRows));

        if (f.Sky is { } sky)
        {
            var moon = new List<EarthViewStatusRow>
            {
                new(l.Get(KeyLabelPhase), l.Get(KeyValuePhase, PhaseWord(l, sky.Phase), sky.IlluminatedPercent)),
                new(l.Get(KeyLabelDiameter), l.Get(KeyValueDiameter, sky.ApparentDiameterArcmin)),
                new(l.Get(KeyLabelNextPerigee), l.Get(KeyValueApsis, formatTime(sky.NextPerigee.Utc), sky.NextPerigee.DistanceKm)),
                new(l.Get(KeyLabelNextApogee), l.Get(KeyValueApsis, formatTime(sky.NextApogee.Utc), sky.NextApogee.DistanceKm))
            };
            if (double.IsFinite(sky.DaysSinceLastApsis))
                moon.Add(new(l.Get(KeyLabelLastApsis),
                    l.Get(KeyValueLastApsis, l.Get(sky.LastApsisWasPerigee ? KeyApsisPerigee : KeyApsisApogee), sky.DaysSinceLastApsis)));
            moon.Add(new(l.Get(KeyLabelSunSeparation), sky.SunTooClose
                ? l.Get(KeyValueSeparationFlag, sky.SunSeparationDeg, l.Get(KeyFlagSun))
                : l.Get(KeyValueSeparation, sky.SunSeparationDeg)));
            if (sky.GalacticCentreSeparationDeg is { } galactic)
                moon.Add(new(l.Get(KeyLabelGalacticSeparation), sky.GalacticCentreTooClose
                    ? l.Get(KeyValueSeparationFlag, galactic, l.Get(KeyFlagGalactic))
                    : l.Get(KeyValueSeparation, galactic)));
            if (f.SkyNoise is { } noise)
            {
                moon.Add(new(l.Get(KeyLabelGalacticPosition),
                    l.Get(KeyValueGalacticPosition, noise.GalacticLongitudeDeg, noise.GalacticLatitudeDeg)));
                moon.Add(new(l.Get(KeyLabelSkyNoise),
                    l.Get(KeyValueSkyNoise, noise.SkyTemperatureK, noise.ExtraNoiseDb)));
                moon.Add(new(null, l.Get(KeyNoteSkyNoise)));
            }
            if (sky.Phase == MoonPhaseName.New)
                moon.Add(new(null, l.Get(KeyNoteNewMoon)));
            sections.Add(new(l.Get(KeySectionMoon), moon));
        }

        var visibility = new List<EarthViewStatusRow>(4)
        {
            new(l.Get(KeyLabelStatus), StatusText(l, f))
        };
        if (!f.IsNextEventPending)
            visibility.Add(new(l.Get(KeyLabelNext), NextText(l, f, formatTime)));
        visibility.Add(new(l.Get(KeyLabelTime), formatTime(f.TimeUtc)));
        if (trackMoon)
            visibility.Add(new(l.Get(KeyLabelTracking), l.Get(KeyValueTracking)));

        if (f.Dx is { } dx)
            sections.Add(new(l.Get(KeySectionDx), DxRows(l, f, dx, formatTime)));
        sections.Add(new(l.Get(KeySectionVisibility), visibility));
        return sections;
    }

    public static List<EarthViewStatusRow> DxRows(
        ILocalizationService l, EmeFrame f, EmeDxFrame dx, Func<DateTime, string> formatTime)
    {
        var rows = new List<EarthViewStatusRow>
        {
            new(l.Get(KeyLabelDxStation), dx.Locator),
            new(l.Get(KeyLabelDxPosition), l.Get(KeyValueDxPosition, dx.Sample.AzimuthDeg, dx.Sample.ElevationDeg)),
            new(l.Get(KeyLabelStatus), l.Get(dx.IsUp ? KeyShortUp : KeyShortDown))
        };
        if (dx.MutualShiftHz is { } mutual)
            rows.Add(new(l.Get(KeyLabelDxMutual), l.Get(KeyValueHertz, mutual)));
        if (!dx.IsNextEventPending)
        {
            rows.Add(new(l.Get(KeyLabelDxNext), dx.Next is null
                ? l.Get(KeyNextNone)
                : l.Get(dx.Next.IsSet ? KeyNextSet : KeyNextRise, formatTime(dx.Next.TimeUtc))));
        }
        rows.Add(new(l.Get(KeyLabelSpatialOffset), f.Circular
            ? l.Get(KeyValueSpatialCircular)
            : dx.SpatialOffsetDeg is { } offset
                ? l.Get(KeyValueSpatialOffset, offset)
                : l.Get(KeyValueSpatialNone)));
        return rows;
    }

    public static string AccessibleName(ILocalizationService l) => l.Get(KeyAccessibleName);

    /// <summary>One sentence for a screen reader: up or why it is excluded, where, how good the path is, and any active noise warnings.</summary>
    public static string AccessibleSummary(ILocalizationService l, EmeFrame f)
    {
        var summary = l.Get(f.VisibilityStatus switch
            {
                MoonVisibilityStatus.Up => KeyAccessibleSummaryUp,
                MoonVisibilityStatus.AboveMaximumElevation => KeyAccessibleSummaryAboveMax,
                MoonVisibilityStatus.BlockedByHorizonMask => KeyAccessibleSummaryHorizonMask,
                _ => KeyAccessibleSummaryDown
            },
            f.Sample.AzimuthDeg, f.Sample.ElevationDeg, f.ExtraPathLossDb, ClassWord(l, f.LossClass));

        if (f.Sky is not { } sky || (!sky.SunTooClose && !sky.GalacticCentreTooClose))
            return summary;

        var sb = new StringBuilder(summary);
        if (sky.SunTooClose)
            sb.Append(' ').Append(l.Get(KeyFlagSun)).Append('.');
        if (sky.GalacticCentreTooClose)
            sb.Append(' ').Append(l.Get(KeyFlagGalactic)).Append('.');
        return sb.ToString();
    }

    /// <summary>The panel as plain text, one line per fact, for pasting into a message to another operator.</summary>
    public static string PlainText(
        ILocalizationService l, EmeFrame f, Func<DateTime, string> formatTime, bool trackMoon = false)
    {
        var sb = new StringBuilder();
        sb.AppendLine(l.Get(KeyCopyHeader, formatTime(f.TimeUtc)));
        foreach (var section in Sections(l, f, formatTime, trackMoon))
        {
            sb.AppendLine();
            sb.AppendLine(section.Heading);
            foreach (var row in section.Rows)
                sb.AppendLine(row.Label is null ? row.Value : $"{row.Label}: {row.Value}");
        }
        return sb.ToString().TrimEnd();
    }
}
