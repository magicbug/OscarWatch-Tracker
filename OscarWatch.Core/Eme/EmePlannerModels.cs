using OscarWatch.Core.Models;

namespace OscarWatch.Core.Eme;

/// <summary>Outlook band for a calendar day in the EME planner heatmap.</summary>
public enum EmePlannerOutlookBand
{
    Good,
    Fair,
    Poor,
    Bad,
    None
}

/// <summary>One calendar day in the planner outlook strip.</summary>
public sealed record EmePlannerDayOutlook(
    DateTime DateUtc,
    int QualityScore,
    EmePlannerOutlookBand Band,
    MoonPhaseName Phase,
    double IlluminatedPercent,
    bool PerigeeMarker,
    bool ApogeeMarker,
    IReadOnlyList<PassInfo> HomeWindows,
    IReadOnlyList<PassInfo> DxWindows,
    IReadOnlyList<(DateTime StartUtc, DateTime EndUtc)> MutualWindows);

/// <summary>A Moon window ranked for the planner list.</summary>
public sealed record EmePlannerRankedWindow(
    PassInfo Window,
    int QualityScore,
    bool IsMutual,
    DateTime StartUtc,
    DateTime EndUtc,
    double DegradationDb,
    double? SpatialPolOffsetDeg,
    double HomeMaxElDeg,
    double? DxMaxElDeg);

/// <summary>Instant sample for the elevation chart and tooltips.</summary>
public sealed record EmePlannerElevationSample(
    DateTime Utc,
    double? HomeElDeg,
    double? DxElDeg,
    double? DegradationDb,
    double? SkyTempK,
    double? SpatialPolOffsetDeg,
    double? MutualDopplerHz,
    bool SunProximityWarning,
    bool GalacticPlaneWarning,
    PathLossClass PolLossBand);

/// <summary>Polar sky arc for home and DX on a selected day.</summary>
public sealed record EmePlannerSkyViewData(
    IReadOnlyList<SkyPlotPathPoint> HomeArc,
    IReadOnlyList<SkyPlotPathPoint> DxArc,
    IReadOnlyList<SkyPlotPathPoint> MutualHomeArc,
    IReadOnlyList<SkyPlotPathPoint> MutualDxArc,
    DateTime CursorUtc,
    double CursorHomeAz,
    double CursorHomeEl,
    double CursorDxAz,
    double CursorDxEl);

/// <summary>Full computation result for a planner request.</summary>
public sealed record EmePlannerPlan(
    DateTime RangeStartUtc,
    DateTime RangeEndUtc,
    IReadOnlyList<EmePlannerDayOutlook> Days,
    IReadOnlyList<EmePlannerRankedWindow> RankedWindows,
    IReadOnlyList<PassInfo> HomeWindows,
    IReadOnlyList<PassInfo> DxWindows,
    IReadOnlyList<(DateTime StartUtc, DateTime EndUtc)> MutualWindows);