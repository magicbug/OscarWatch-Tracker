namespace OscarWatch.Core.Models;

/// <summary>A specific upcoming pass the operator has scheduled for a pre-AOS reminder.</summary>
public sealed class ScheduledPassEntry
{
    public string NoradId { get; set; } = "";

    public DateTime AosUtc { get; set; }

    /// <summary>Used for EME planner Moon reminders when the pass is not in the satellite pass list.</summary>
    public DateTime? LosUtc { get; set; }

    /// <summary>Label shown in the scheduled pass alert for EME windows.</summary>
    public string? DisplayName { get; set; }
}
