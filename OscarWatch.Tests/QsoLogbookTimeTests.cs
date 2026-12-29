using System.Globalization;
using OscarWatch.Core.Logbook;

namespace OscarWatch.Tests;

public sealed class QsoLogbookTimeTests
{
    private static readonly CultureInfo EnGb = CultureInfo.GetCultureInfo("en-GB");

    [Fact]
    public void FormatQsoUtc_always_uses_utc_not_local()
    {
        var utc = new DateTime(2020, 2, 12, 17, 10, 0, DateTimeKind.Utc);
        var formatted = QsoLogbookTime.FormatQsoUtc(utc, use24HourClock: true, EnGb);
        Assert.Equal("12/02/2020 17:10", formatted);
    }

    [Fact]
    public void FormatQsoUtc_uses_regional_date_order()
    {
        var utc = new DateTime(2020, 2, 12, 17, 10, 0, DateTimeKind.Utc);
        var culture = CultureInfo.GetCultureInfo("en-US");
        var formatted = QsoLogbookTime.FormatQsoUtc(utc, use24HourClock: true, culture);
        Assert.Equal("2/12/2020 17:10", formatted);
    }

    [Fact]
    public void NormalizeToUtc_converts_local_to_utc()
    {
        var local = new DateTime(2020, 2, 12, 17, 10, 0, DateTimeKind.Local);
        var normalized = QsoLogbookTime.NormalizeToUtc(local);
        Assert.Equal(DateTimeKind.Utc, normalized.Kind);
        Assert.Equal(local.ToUniversalTime(), normalized);
    }

    [Fact]
    public void FormatLiveUtcClock_uses_regional_format_and_utc_suffix()
    {
        var utc = new DateTime(2020, 2, 12, 17, 10, 5, DateTimeKind.Utc);
        Assert.Equal("12/02/2020 17:10:05 UTC", QsoLogbookTime.FormatLiveUtcClock(utc, use24HourClock: true, EnGb));
    }

    [Fact]
    public void FormatLiveUtcClock_respects_12_hour_setting()
    {
        var utc = new DateTime(2020, 2, 12, 17, 10, 5, DateTimeKind.Utc);
        var formatted = QsoLogbookTime.FormatLiveUtcClock(utc, use24HourClock: false, EnGb);
        Assert.Contains("5:10", formatted);
        Assert.Contains("PM", formatted, StringComparison.OrdinalIgnoreCase);
        Assert.EndsWith("UTC", formatted);
    }

    [Fact]
    public void TryCombineUtcCalendar_keeps_the_picker_date_when_the_offset_is_not_utc()
    {
        var date = new DateTimeOffset(2026, 10, 23, 0, 0, 0, TimeSpan.FromHours(1));
        Assert.True(QsoLogbookTime.TryCombineUtcCalendar(date, new TimeSpan(23, 30, 5), out var utc));
        Assert.Equal(new DateTime(2026, 10, 23, 23, 30, 5, DateTimeKind.Utc), utc);
    }

    [Fact]
    public void TryCombineUtcCalendar_rejects_a_time_outside_one_day()
    {
        var date = new DateTimeOffset(2026, 10, 23, 0, 0, 0, TimeSpan.Zero);
        Assert.False(QsoLogbookTime.TryCombineUtcCalendar(date, TimeSpan.FromHours(24), out _));
        Assert.False(QsoLogbookTime.TryCombineUtcCalendar(date, TimeSpan.FromMinutes(-1), out _));
    }

    [Theory]
    [InlineData("2026-12-29", 2026, 12, 29)]
    [InlineData("2026/12/29", 2026, 12, 29)]
    [InlineData("20261229", 2026, 12, 29)]
    public void TryParseManualUtcDate_accepts_standard_utc_date_formats(string text, int year, int month, int day)
    {
        Assert.True(QsoLogbookTime.TryParseManualUtcDate(text, out var date));
        Assert.Equal(new DateOnly(year, month, day), date);
    }

    [Theory]
    [InlineData("")]
    [InlineData("2026-13-01")]
    [InlineData("29-12-2026")]
    [InlineData("not-a-date")]
    public void TryParseManualUtcDate_rejects_invalid_dates(string text)
    {
        Assert.False(QsoLogbookTime.TryParseManualUtcDate(text, out _));
    }

    [Theory]
    [InlineData("14:22:05", 14, 22, 5)]
    [InlineData("14:22", 14, 22, 0)]
    [InlineData("9:05", 9, 5, 0)]
    [InlineData("1422", 14, 22, 0)]
    [InlineData("142205", 14, 22, 5)]
    [InlineData("14:22Z", 14, 22, 0)]
    [InlineData("14:22:05 UTC", 14, 22, 5)]
    public void TryParseManualUtcTime_accepts_compact_and_colon_formats(string text, int hour, int minute, int second)
    {
        Assert.True(QsoLogbookTime.TryParseManualUtcTime(text, out var time));
        Assert.Equal(new TimeOnly(hour, minute, second), time);
    }

    [Theory]
    [InlineData("")]
    [InlineData("25:00")]
    [InlineData("14:60")]
    [InlineData("14:22:99")]
    public void TryParseManualUtcTime_rejects_invalid_times(string text)
    {
        Assert.False(QsoLogbookTime.TryParseManualUtcTime(text, out _));
    }

    [Fact]
    public void TryParseManualUtc_builds_utc_datetime()
    {
        Assert.True(QsoLogbookTime.TryParseManualUtc("2026-12-29", "14:22:30", out var utc));
        Assert.Equal(new DateTime(2026, 12, 29, 14, 22, 30, DateTimeKind.Utc), utc);
        Assert.Equal(DateTimeKind.Utc, utc.Kind);
    }
}
