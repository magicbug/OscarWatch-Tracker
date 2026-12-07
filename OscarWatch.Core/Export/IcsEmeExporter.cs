using System.Text;
using OscarWatch.Core.Eme;
using OscarWatch.Core.Models;

namespace OscarWatch.Core.Export;

/// <summary>Calendar export for EME planner windows.</summary>
public static class IcsEmeExporter
{
    public static string BuildCalendar(
        IEnumerable<EmePlannerRankedWindow> windows,
        GroundStation station,
        string? dxLocator,
        string calendarName = "OscarWatch EME")
    {
        var sb = new StringBuilder();
        sb.AppendLine("BEGIN:VCALENDAR");
        sb.AppendLine("VERSION:2.0");
        sb.AppendLine("PRODID:-//OscarWatch//EME Planner//EN");
        sb.AppendLine("CALSCALE:GREGORIAN");
        sb.AppendLine($"X-WR-CALNAME:{Escape(calendarName)}");

        foreach (var entry in windows)
            AppendEvent(sb, entry, station, dxLocator);

        sb.AppendLine("END:VCALENDAR");
        return sb.ToString();
    }

    public static string BuildSingleEvent(
        EmePlannerRankedWindow window,
        GroundStation station,
        string? dxLocator)
    {
        var sb = new StringBuilder();
        sb.AppendLine("BEGIN:VCALENDAR");
        sb.AppendLine("VERSION:2.0");
        sb.AppendLine("PRODID:-//OscarWatch//EME Planner//EN");
        sb.AppendLine("CALSCALE:GREGORIAN");
        AppendEvent(sb, window, station, dxLocator);
        sb.AppendLine("END:VCALENDAR");
        return sb.ToString();
    }

    public static string BuildEventSummary(EmePlannerRankedWindow window) =>
        window.IsMutual
            ? $"EME mutual Moon window (score {window.QualityScore}, max {window.HomeMaxElDeg:F1}°)"
            : $"EME Moon window (score {window.QualityScore}, max {window.HomeMaxElDeg:F1}°)";

    public static string BuildEventDescription(EmePlannerRankedWindow window, string? dxLocator)
    {
        var lines = new List<string>
        {
            $"Quality score {window.QualityScore}/100",
            $"UTC {window.StartUtc:u} to {window.EndUtc:u}",
            $"Duration {window.EndUtc - window.StartUtc:hh\\:mm}",
            $"Degradation {window.DegradationDb:F1} dB",
            $"Max elevation {window.HomeMaxElDeg:F1}°"
        };
        if (window.SpatialPolOffsetDeg is { } pol)
            lines.Add($"Spatial polarisation offset {pol:F1}°");
        if (!string.IsNullOrWhiteSpace(dxLocator))
            lines.Add($"DX {dxLocator.Trim()}");
        return string.Join('\n', lines);
    }

    private static void AppendEvent(
        StringBuilder sb,
        EmePlannerRankedWindow window,
        GroundStation station,
        string? dxLocator)
    {
        var pass = window.Window;
        sb.AppendLine("BEGIN:VEVENT");
        sb.AppendLine($"UID:eme-{pass.AosUtc.Ticks}@oscarwatch.org");
        sb.AppendLine($"DTSTAMP:{IcsPassExporter.FormatUtc(DateTime.UtcNow)}");
        sb.AppendLine($"DTSTART:{IcsPassExporter.FormatUtc(pass.AosUtc)}");
        sb.AppendLine($"DTEND:{IcsPassExporter.FormatUtc(pass.LosUtc)}");
        sb.AppendLine($"SUMMARY:{Escape(BuildEventSummary(window))}");
        sb.AppendLine("DESCRIPTION:" + Escape(BuildEventDescription(window, dxLocator)));
        sb.AppendLine($"LOCATION:{Escape(IcsPassExporter.BuildEventLocation(station))}");
        sb.AppendLine("END:VEVENT");
    }

    private static string Escape(string value) =>
        value.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace(";", "\\;", StringComparison.Ordinal)
            .Replace(",", "\\,", StringComparison.Ordinal)
            .Replace("\r\n", "\\n", StringComparison.Ordinal)
            .Replace("\n", "\\n", StringComparison.Ordinal);
}