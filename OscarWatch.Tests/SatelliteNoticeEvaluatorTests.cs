using OscarWatch.Core.Models;
using OscarWatch.Core.Services;

namespace OscarWatch.Tests;

public class SatelliteNoticeEvaluatorTests
{
    [Fact]
    public void Wednesday_notice_is_active_only_on_wednesday_utc()
    {
        var entry = EntryWithNotice(
            "Wednesdays (UTC): FSK digital modes.",
            days: ["Wednesday"]);

        var wednesday = new DateTime(2026, 11, 18, 12, 0, 0, DateTimeKind.Utc); // Wednesday
        var thursday = new DateTime(2026, 11, 19, 12, 0, 0, DateTimeKind.Utc); // Thursday

        Assert.True(SatelliteNoticeEvaluator.HasActiveNotice(entry, wednesday));
        Assert.False(SatelliteNoticeEvaluator.HasActiveNotice(entry, thursday));
        Assert.Equal(
            "Wednesdays (UTC): FSK digital modes.",
            SatelliteNoticeEvaluator.FormatActiveNoticeText(entry, wednesday));
        Assert.Equal("", SatelliteNoticeEvaluator.FormatActiveNoticeText(entry, thursday));
    }

    [Fact]
    public void Notice_without_days_is_always_active()
    {
        var entry = EntryWithNotice("Always on notice.");

        var monday = new DateTime(2026, 11, 16, 8, 0, 0, DateTimeKind.Utc);
        Assert.True(SatelliteNoticeEvaluator.HasActiveNotice(entry, monday));
        Assert.Equal("Always on notice.", SatelliteNoticeEvaluator.FormatActiveNoticeText(entry, monday));
    }

    [Fact]
    public void Mode_filter_hides_notice_for_other_modes()
    {
        var entry = EntryWithNotice(
            "FM schedule",
            days: null,
            modes: ["FM Repeater"]);

        var utc = new DateTime(2026, 11, 18, 12, 0, 0, DateTimeKind.Utc);
        Assert.True(SatelliteNoticeEvaluator.HasActiveNotice(entry, utc, modeType: null));
        Assert.True(SatelliteNoticeEvaluator.HasActiveNotice(entry, utc, modeType: "FM Repeater"));
        Assert.False(SatelliteNoticeEvaluator.HasActiveNotice(entry, utc, modeType: "CW"));
    }

    [Fact]
    public void CanonicalizeDayOfWeek_accepts_case_insensitive_names()
    {
        Assert.Equal("Wednesday", SatelliteNoticeEvaluator.CanonicalizeDayOfWeek("wednesday"));
        Assert.Equal("Sunday", SatelliteNoticeEvaluator.CanonicalizeDayOfWeek("SUNDAY"));
        Assert.Null(SatelliteNoticeEvaluator.CanonicalizeDayOfWeek("Wed"));
        Assert.Null(SatelliteNoticeEvaluator.CanonicalizeDayOfWeek(""));
    }

    [Fact]
    public void Week_of_month_notice_matches_only_that_occurrence()
    {
        var entry = new SatelliteRadioEntry
        {
            Name = "SO-131",
            Modes =
            [
                new SatelliteTransponderMode
                {
                    Type = "FM Repeater",
                    DownlinkKHz = 436_888,
                    UplinkKHz = 145_925,
                    DownlinkMode = "FM",
                    UplinkMode = "FM"
                }
            ],
            Notices =
            [
                new SatelliteOperatingNotice
                {
                    Message = "1st Wednesday (UTC): Fast digital.",
                    DaysOfWeekUtc = ["Wednesday"],
                    WeeksOfMonth = [1]
                },
                new SatelliteOperatingNotice
                {
                    Message = "2nd Wednesday (UTC): Slow digital.",
                    DaysOfWeekUtc = ["Wednesday"],
                    WeeksOfMonth = [2]
                },
                new SatelliteOperatingNotice
                {
                    Message = "5th Wednesday (UTC): Slow digital.",
                    DaysOfWeekUtc = ["Wednesday"],
                    WeeksOfMonth = [5]
                }
            ]
        };

        // November 2026: Wednesdays are 4, 11, 18, 25 (no 5th Wednesday).
        var firstWednesday = new DateTime(2026, 11, 4, 12, 0, 0, DateTimeKind.Utc);
        var secondWednesday = new DateTime(2026, 11, 11, 12, 0, 0, DateTimeKind.Utc);
        var fourthWednesday = new DateTime(2026, 11, 25, 12, 0, 0, DateTimeKind.Utc);
        var thursday = new DateTime(2026, 11, 5, 12, 0, 0, DateTimeKind.Utc);
        // December 2026: Wednesdays are 2, 9, 16, 23, 30 (has a 5th Wednesday).
        var fifthWednesday = new DateTime(2026, 12, 30, 12, 0, 0, DateTimeKind.Utc);

        Assert.Equal(1, SatelliteNoticeEvaluator.WeekOfMonth(firstWednesday));
        Assert.Equal(2, SatelliteNoticeEvaluator.WeekOfMonth(secondWednesday));
        Assert.Equal(4, SatelliteNoticeEvaluator.WeekOfMonth(fourthWednesday));
        Assert.Equal(5, SatelliteNoticeEvaluator.WeekOfMonth(fifthWednesday));
        Assert.Equal(
            "1st Wednesday (UTC): Fast digital.",
            SatelliteNoticeEvaluator.FormatActiveNoticeText(entry, firstWednesday));
        Assert.Equal(
            "2nd Wednesday (UTC): Slow digital.",
            SatelliteNoticeEvaluator.FormatActiveNoticeText(entry, secondWednesday));
        Assert.Equal("", SatelliteNoticeEvaluator.FormatActiveNoticeText(entry, thursday));
        Assert.Equal("", SatelliteNoticeEvaluator.FormatActiveNoticeText(entry, fourthWednesday));
        Assert.Equal(
            "5th Wednesday (UTC): Slow digital.",
            SatelliteNoticeEvaluator.FormatActiveNoticeText(entry, fifthWednesday));
    }

    private static SatelliteRadioEntry EntryWithNotice(
        string message,
        IEnumerable<string>? days = null,
        IEnumerable<string>? modes = null,
        IEnumerable<int>? weeks = null) =>
        new()
        {
            Name = "SO-131",
            Modes =
            [
                new SatelliteTransponderMode
                {
                    Type = "FM Repeater",
                    DownlinkKHz = 436_888,
                    UplinkKHz = 145_925,
                    DownlinkMode = "FM",
                    UplinkMode = "FM"
                }
            ],
            Notices =
            [
                new SatelliteOperatingNotice
                {
                    Message = message,
                    DaysOfWeekUtc = days?.ToList(),
                    ModeTypes = modes?.ToList(),
                    WeeksOfMonth = weeks?.ToList()
                }
            ]
        };
}
