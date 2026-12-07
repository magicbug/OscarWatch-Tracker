using System.Text.Json;
using OscarWatch.Core.Eme;
using OscarWatch.Core.Geo;
using OscarWatch.Core.Models;

namespace OscarWatch.Tests;

public sealed class MoonMapGeometryTests
{
    [Fact]
    public void At_returns_sublunar_point_and_geometric_horizon_ring_near_89_degrees()
    {
        var utc = new DateTime(2026, 6, 15, 12, 0, 0, DateTimeKind.Utc);
        var geometry = MoonMapGeometry.At(utc);

        Assert.NotNull(geometry);
        Assert.True(geometry.Subpoint.HasFinitePosition);
        Assert.InRange(geometry.Subpoint.LatitudeDeg, -30.0, 30.0);
        Assert.InRange(geometry.Subpoint.LongitudeDeg, -180.0, 180.0);
        Assert.InRange(geometry.HorizonRadiusDeg, 88.8, 89.3);
        Assert.Equal(MoonMapGeometry.DefaultRingSamples, geometry.Footprint.Count);

        foreach (var point in geometry.Footprint)
        {
            Assert.True(point.HasFinitePosition);
            var dist = SphericalGeo.AngularDistanceDeg(
                geometry.Subpoint.LatitudeDeg,
                geometry.Subpoint.LongitudeDeg,
                point.LatitudeDeg,
                point.LongitudeDeg);
            Assert.InRange(dist, geometry.HorizonRadiusDeg - 0.05, geometry.HorizonRadiusDeg + 0.05);
        }
    }

    [Fact]
    public void At_never_encloses_both_poles_and_projects_cleanly_across_lunar_month()
    {
        var start = new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc);
        var sawNorthCap = false;
        var sawSouthCap = false;
        var sawEquatorial = false;

        // Step every 2 hours across 28 days so we cover north cap, south cap, and equatorial crossing.
        for (var hour = 0; hour < 28 * 24; hour += 2)
        {
            var geom = MoonMapGeometry.At(start.AddHours(hour));
            Assert.NotNull(geom);
            Assert.True(geom.HorizonRadiusDeg < 90.0);

            var north = FootprintGeometry.ContainsNorthPole(geom.Subpoint, geom.HorizonRadiusDeg);
            var south = FootprintGeometry.ContainsSouthPole(geom.Subpoint, geom.HorizonRadiusDeg);
            Assert.False(north && south);

            if (north) sawNorthCap = true;
            else if (south) sawSouthCap = true;
            else sawEquatorial = true;

            foreach (var centreLon in new[] { 0.0, -90.0, 150.0 })
            {
                var pixels = FootprintGeometry.ProjectRingToMap(
                    geom.Subpoint,
                    geom.Footprint,
                    geom.HorizonRadiusDeg,
                    mapWidth: 1200,
                    mapHeight: 600,
                    centerLongitudeDeg: centreLon);

                Assert.True(pixels.Count >= geom.Footprint.Count);
                foreach (var (x, y) in pixels)
                {
                    Assert.True(double.IsFinite(x));
                    Assert.True(double.IsFinite(y));
                }

                if (north)
                {
                    Assert.Equal(0.5, pixels[0].Y, 2);
                    Assert.Equal(0.5, pixels[^1].Y, 2);
                }
                else if (south)
                {
                    Assert.Equal(599.5, pixels[0].Y, 2);
                    Assert.Equal(599.5, pixels[^1].Y, 2);
                }
            }
        }

        Assert.True(sawNorthCap, "Expected north polar cap regime during lunar month.");
        Assert.True(sawSouthCap, "Expected south polar cap regime during lunar month.");
        Assert.True(sawEquatorial, "Expected equatorial non-polar-cap regime during lunar month.");
    }

    [Theory]
    [InlineData(1700)]
    [InlineData(2300)]
    public void At_returns_null_for_dates_outside_ephemeris_range(int year)
    {
        var geom = MoonMapGeometry.At(new DateTime(year, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        Assert.Null(geom);
    }

    [Fact]
    public void EmeSettings_ShowMoonOnMap_defaults_true_and_roundtrips()
    {
        var settings = new EmeSettings();
        Assert.True(settings.ShowMoonOnMap);

        settings.ShowMoonOnMap = false;
        settings.Normalise();
        Assert.False(settings.ShowMoonOnMap);

        var json = JsonSerializer.Serialize(settings);
        var restored = JsonSerializer.Deserialize<EmeSettings>(json);
        Assert.NotNull(restored);
        Assert.False(restored.ShowMoonOnMap);
    }
}
