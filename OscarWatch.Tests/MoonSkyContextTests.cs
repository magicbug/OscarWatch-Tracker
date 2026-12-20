using CosineKitty;
using OscarWatch.Core.Eme;

namespace OscarWatch.Tests;

public sealed class MoonSkyContextTests
{
    private static readonly StationPosition London = new(51.5, -0.1, 50);
    private static DateTime Utc(int y, int mo, int d, int h = 0) => new(y, mo, d, h, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData(0, MoonPhaseName.New)]
    [InlineData(22.4, MoonPhaseName.New)]
    [InlineData(22.6, MoonPhaseName.WaxingCrescent)]
    [InlineData(45, MoonPhaseName.WaxingCrescent)]
    [InlineData(90, MoonPhaseName.FirstQuarter)]
    [InlineData(135, MoonPhaseName.WaxingGibbous)]
    [InlineData(180, MoonPhaseName.Full)]
    [InlineData(225, MoonPhaseName.WaningGibbous)]
    [InlineData(270, MoonPhaseName.LastQuarter)]
    [InlineData(315, MoonPhaseName.WaningCrescent)]
    [InlineData(337.4, MoonPhaseName.WaningCrescent)]
    [InlineData(337.6, MoonPhaseName.New)]
    [InlineData(359.9, MoonPhaseName.New)]
    [InlineData(-90, MoonPhaseName.LastQuarter)]
    [InlineData(450, MoonPhaseName.FirstQuarter)]
    public void The_phase_name_follows_the_phase_angle(double angle, MoonPhaseName expected) =>
        Assert.Equal(expected, MoonSkyContext.NameOf(angle));

    [Fact]
    public void Separation_between_directions_is_right_at_the_obvious_points()
    {
        Assert.Equal(0, MoonSkyContext.Separation(5, 20, 5, 20), 6);
        Assert.Equal(90, MoonSkyContext.Separation(0, 0, 6, 0), 6);
        Assert.Equal(180, MoonSkyContext.Separation(0, 0, 12, 0), 6);
        Assert.Equal(180, MoonSkyContext.Separation(3, 90, 9, -90), 6);
        Assert.Equal(60, MoonSkyContext.Separation(0, 0, 0, 60), 6);
    }

    [Fact]
    public void Illumination_and_phase_angle_agree_with_each_other()
    {
        // The lit fraction of the disc is (1 - cos(elongation)) / 2, with the elongation the angle from the Sun.
        for (var day = 0; day < 30; day += 3)
        {
            var c = MoonSkyContext.At(Utc(2026, 11, 1).AddDays(day), London, 144, null, 384_400)!;
            var expected = 50.0 * (1.0 - Math.Cos(c.PhaseAngleDeg * Math.PI / 180.0));
            Assert.Equal(expected, c.IlluminatedPercent, 3.0);
        }
    }

    [Fact]
    public void The_apparent_diameter_follows_the_distance()
    {
        var mean = MoonSkyContext.At(Utc(2026, 11, 16), London, 144, null, 384_400)!;
        var near = MoonSkyContext.At(Utc(2026, 11, 16), London, 144, null, 356_500)!;
        var far = MoonSkyContext.At(Utc(2026, 11, 16), London, 144, null, 406_700)!;
        // 2 asin(1737.4 / 384,400) = 0.5186 degrees = 31.1 arcminutes.
        Assert.Equal(31.1, mean.ApparentDiameterArcmin, 0.05);
        Assert.True(near.ApparentDiameterArcmin > mean.ApparentDiameterArcmin);
        Assert.True(far.ApparentDiameterArcmin < mean.ApparentDiameterArcmin);
        Assert.Equal(33.5, near.ApparentDiameterArcmin, 0.1);
        Assert.Equal(29.4, far.ApparentDiameterArcmin, 0.1);
    }

    [Fact]
    public void The_sun_separation_agrees_with_the_geocentric_elongation_to_within_parallax()
    {
        for (var day = 0; day < 30; day += 4)
        {
            var t = Utc(2026, 11, 1).AddDays(day);
            var c = MoonSkyContext.At(t, London, 144, null, 384_400)!;
            var elongation = Astronomy.AngleFromSun(Body.Moon, new AstroTime(t));
            Assert.Equal(elongation, c.SunSeparationDeg, 1.2);
        }
    }

    [Fact]
    public void The_sun_flag_is_ten_degrees_or_the_beamwidth_if_that_is_larger()
    {
        var t = Utc(2026, 11, 16);
        Assert.Equal(10, MoonSkyContext.At(t, London, 144, null, 384_400)!.SunFlagAngleDeg);
        Assert.Equal(10, MoonSkyContext.At(t, London, 144, 5, 384_400)!.SunFlagAngleDeg);
        Assert.Equal(15, MoonSkyContext.At(t, London, 144, 15, 384_400)!.SunFlagAngleDeg);
        Assert.Equal(10, MoonSkyContext.At(t, London, 144, double.NaN, 384_400)!.SunFlagAngleDeg);
    }

    [Fact]
    public void The_flag_is_raised_when_the_moon_is_inside_the_flag_angle()
    {
        // New Moon on 9 Nov 2026 is within about a degree or two of the Sun in the sky, and the full Moon is not.
        var days = Enumerable.Range(0, 30).Select(d => MoonSkyContext.At(Utc(2026, 11, 1).AddDays(d), London, 144, null, 384_400)!).ToList();
        Assert.Contains(days, c => c.SunTooClose);
        Assert.Contains(days, c => !c.SunTooClose);
        Assert.All(days, c => Assert.Equal(c.SunSeparationDeg < 10, c.SunTooClose));
    }

    [Theory]
    [InlineData(144, true)]
    [InlineData(999.9, true)]
    [InlineData(1000, false)]
    [InlineData(1296, false)]
    [InlineData(10368, false)]
    public void The_galactic_centre_is_only_worked_out_below_1_ghz(double mhz, bool present)
    {
        var c = MoonSkyContext.At(Utc(2026, 11, 16), London, mhz, null, 384_400)!;
        Assert.Equal(present, c.GalacticCentreSeparationDeg is not null);
        if (present)
            Assert.InRange(c.GalacticCentreSeparationDeg!.Value, 0, 180);
    }

    [Fact]
    public void The_moon_passes_close_to_the_galactic_centre_about_once_a_month()
    {
        // The Moon's path crosses the ecliptic about 5 degrees from the Galactic Centre's direction, so over a
        // year it comes within 10 degrees of it several times, and is often far away.
        var separations = Enumerable.Range(0, 365)
            .Select(d => MoonSkyContext.At(Utc(2026, 1, 1).AddDays(d), London, 144, null, 384_400)!.GalacticCentreSeparationDeg!.Value)
            .ToList();
        Assert.Contains(separations, s => s < 10);
        Assert.Contains(separations, s => s > 120);
    }

    [Fact]
    public void The_apsides_are_in_the_right_order_and_the_right_range()
    {
        for (var day = 0; day < 60; day += 5)
        {
            var t = Utc(2026, 11, 1).AddDays(day);
            var c = MoonSkyContext.At(t, London, 144, null, 384_400)!;
            Assert.True(c.NextPerigee.Utc > t && c.NextApogee.Utc > t);
            Assert.InRange(c.NextPerigee.DistanceKm, 356_300, 370_500);
            Assert.InRange(c.NextApogee.DistanceKm, 404_000, 406_800);
            // Successive apsides are between about 11 and 17 days apart, because the Sun disturbs the orbit.
            Assert.InRange(c.DaysSinceLastApsis, 0, 17.5);
            // The apsis that follows the last one is of the other kind, so it comes before the next of the same kind.
            Assert.Equal(c.LastApsisWasPerigee, c.NextApogee.Utc < c.NextPerigee.Utc);
        }
    }

    [Fact]
    public void A_station_or_distance_that_is_not_a_number_gives_no_context()
    {
        var t = Utc(2026, 11, 16);
        Assert.Null(MoonSkyContext.At(t, new StationPosition(double.NaN, 0, 0), 144, null, 384_400));
        Assert.Null(MoonSkyContext.At(t, London, 144, null, double.NaN));
        Assert.Null(MoonSkyContext.At(t, London, 144, null, 0));
    }

    [Fact]
    public void The_galactic_centre_constant_is_where_sagittarius_a_star_is()
    {
        // 17h 45m 40s, -29 deg 00' 28": the Sun is near it in the sky around 18 December.
        Assert.Equal(17.761, MoonSkyContext.GalacticCentreRaHours, 0.001);
        Assert.Equal(-29.008, MoonSkyContext.GalacticCentreDecDeg, 0.001);
    }

    [Fact]
    public void Apsis_bracket_cache_stays_accurate_across_crossings_and_reverse_queries()
    {
        // Query sequentially across 60 days (crossing ~4 apsides), then backwards and at exact crossing boundaries.
        var start = Utc(2026, 11, 1);
        var forward = Enumerable.Range(0, 60)
            .Select(d => MoonSkyContext.At(start.AddDays(d), London, 144, null, 384_400)!)
            .ToArray();

        for (var d = 59; d >= 0; d--)
        {
            var t = start.AddDays(d);
            var rev = MoonSkyContext.At(t, London, 144, null, 384_400)!;
            Assert.Equal(forward[d].NextPerigee.Utc, rev.NextPerigee.Utc);
            Assert.Equal(forward[d].NextPerigee.DistanceKm, rev.NextPerigee.DistanceKm, 9);
            Assert.Equal(forward[d].NextApogee.Utc, rev.NextApogee.Utc);
            Assert.Equal(forward[d].NextApogee.DistanceKm, rev.NextApogee.DistanceKm, 9);
            Assert.Equal(forward[d].LastApsisWasPerigee, rev.LastApsisWasPerigee);
            Assert.Equal(forward[d].DaysSinceLastApsis, rev.DaysSinceLastApsis, 12);
            Assert.Equal(forward[d].Phase, MoonSkyContext.PhaseAt(t));
        }

        // Exact crossing boundary: 1 second before vs 1 second after an apsis must advance cleanly.
        var firstNext = forward[0].NextPerigee.Utc < forward[0].NextApogee.Utc
            ? forward[0].NextPerigee.Utc
            : forward[0].NextApogee.Utc;
        var justBefore = MoonSkyContext.At(firstNext.AddSeconds(-1), London, 144, null, 384_400)!;
        var justAfter = MoonSkyContext.At(firstNext.AddSeconds(1), London, 144, null, 384_400)!;
        Assert.NotEqual(justBefore.LastApsisWasPerigee, justAfter.LastApsisWasPerigee);
        Assert.True(justAfter.DaysSinceLastApsis < 0.001);
        Assert.True(justAfter.NextPerigee.Utc > firstNext.AddSeconds(1));
        Assert.True(justAfter.NextApogee.Utc > firstNext.AddSeconds(1));
    }

    [Fact]
    public void Apsis_cache_is_consistent_under_parallel_interleaved_queries_and_year_boundaries()
    {
        // Regression for Peter's 2026-12-03 parallel cache-eviction finding: querying the same date before,
        // during, and after concurrent multi-year lookups must return identical apsis times and distances.
        var target = Utc(2026, 12, 3);
        var baseline = MoonSkyContext.At(target, London, 144, null, 384_400)!;

        Parallel.For(0, 120, i =>
        {
            var probe = Utc(2024, 1, 1).AddDays(i * 15);
            var c = MoonSkyContext.At(probe, London, 144, null, 384_400)!;
            Assert.True(c.NextPerigee.Utc > probe && c.NextApogee.Utc > probe);

            if (i % 5 == 0)
            {
                var recheck = MoonSkyContext.At(target, London, 144, null, 384_400)!;
                Assert.Equal(baseline.NextPerigee.Utc, recheck.NextPerigee.Utc);
                Assert.Equal(baseline.NextPerigee.DistanceKm, recheck.NextPerigee.DistanceKm, 9);
                Assert.Equal(baseline.NextApogee.Utc, recheck.NextApogee.Utc);
                Assert.Equal(baseline.NextApogee.DistanceKm, recheck.NextApogee.DistanceKm, 9);
                Assert.Equal(baseline.LastApsisWasPerigee, recheck.LastApsisWasPerigee);
                Assert.Equal(baseline.DaysSinceLastApsis, recheck.DaysSinceLastApsis, 12);
            }
        });

        // Year boundary continuity: 2026-12-31 23:59Z and 2027-01-01 00:01Z hit different yearly cache entries
        // and must agree on the shared bracketing apsides to well under 10 ms.
        var beforeNewYear = new DateTime(2026, 12, 31, 23, 59, 0, DateTimeKind.Utc);
        var afterNewYear = new DateTime(2027, 1, 1, 0, 1, 0, DateTimeKind.Utc);
        var ctxBefore = MoonSkyContext.At(beforeNewYear, London, 144, null, 384_400)!;
        var ctxAfter = MoonSkyContext.At(afterNewYear, London, 144, null, 384_400)!;
        Assert.Equal(ctxBefore.LastApsisWasPerigee, ctxAfter.LastApsisWasPerigee);
        var perigeeDiffSec = Math.Abs((ctxBefore.NextPerigee.Utc - ctxAfter.NextPerigee.Utc).TotalSeconds);
        var apogeeDiffSec = Math.Abs((ctxBefore.NextApogee.Utc - ctxAfter.NextApogee.Utc).TotalSeconds);
        Assert.True(perigeeDiffSec < 0.01, $"Perigee diff was {perigeeDiffSec:F6}s ({ctxBefore.NextPerigee.Utc:O} vs {ctxAfter.NextPerigee.Utc:O})");
        Assert.True(apogeeDiffSec < 0.01, $"Apogee diff was {apogeeDiffSec:F6}s ({ctxBefore.NextApogee.Utc:O} vs {ctxAfter.NextApogee.Utc:O})");
        Assert.Equal(ctxBefore.NextPerigee.DistanceKm, ctxAfter.NextPerigee.DistanceKm, 6);
        Assert.Equal(ctxBefore.NextApogee.DistanceKm, ctxAfter.NextApogee.DistanceKm, 6);
        var expectedDayDelta = (afterNewYear - beforeNewYear).TotalDays;
        Assert.True(Math.Abs((ctxAfter.DaysSinceLastApsis - ctxBefore.DaysSinceLastApsis) - expectedDayDelta) < 0.01 / 86400.0);

        // Refined cached apsides must agree closely with fresh uncached SearchLunarApsis across the calendar.
        DateTime[] sampleDates = [Utc(2026, 1, 1), Utc(2026, 6, 15), target, Utc(2026, 12, 31), Utc(2027, 1, 1)];
        foreach (var t in sampleDates)
        {
            var cached = MoonSkyContext.At(t, London, 144, null, 384_400)!;
            var now = new AstroTime(t);
            var raw = Astronomy.SearchLunarApsis(now.AddDays(-16.0));
            ApsisInfo? last = null;
            for (var i = 0; i < 6 && raw.time.ut <= now.ut; i++)
            {
                last = raw;
                raw = Astronomy.NextLunarApsis(raw);
            }
            var firstAfter = raw;
            var secondAfter = Astronomy.NextLunarApsis(firstAfter);
            var rawPerigee = firstAfter.kind == ApsisKind.Pericenter ? firstAfter : secondAfter;
            var rawApogee = firstAfter.kind == ApsisKind.Apocenter ? firstAfter : secondAfter;

            Assert.True(Math.Abs((cached.NextPerigee.Utc - rawPerigee.time.ToUtcDateTime()).TotalSeconds) < 1.5);
            Assert.True(Math.Abs((cached.NextApogee.Utc - rawApogee.time.ToUtcDateTime()).TotalSeconds) < 1.5);
            Assert.Equal(rawPerigee.dist_km, cached.NextPerigee.DistanceKm, 3);
            Assert.Equal(rawApogee.dist_km, cached.NextApogee.DistanceKm, 3);
            Assert.NotNull(last);
            Assert.Equal(last!.Value.kind == ApsisKind.Pericenter, cached.LastApsisWasPerigee);
            Assert.True(Math.Abs(cached.DaysSinceLastApsis - (now.ut - last.Value.time.ut)) < 1.5 / 86400.0);
        }
    }
}
