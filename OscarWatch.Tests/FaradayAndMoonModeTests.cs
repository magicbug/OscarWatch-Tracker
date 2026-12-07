using System.Net;
using System.Text;
using OscarWatch.Core.Eme;
using OscarWatch.Core.Models;
using OscarWatch.Core.Services;

namespace OscarWatch.Tests;

public sealed class FaradayAndMoonModeTests
{
    private static readonly StationPosition London = new(51.5074, -0.1278, 11);
    private static readonly DateTime EquinoxDaytime = new(2026, 3, 20, 12, 30, 0, DateTimeKind.Utc);
    private static readonly DateTime EquinoxNight = new(2026, 3, 20, 2, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void PiercePoint_zenith_is_overhead_and_below_horizon_returns_null()
    {
        var zenith = FaradayRotation.PiercePoint(London, azimuthDeg: 180, elevationDeg: 90);
        Assert.NotNull(zenith);
        Assert.Equal(London.LatitudeDeg, zenith.LatitudeDeg, 1e-3);
        Assert.Equal(London.LongitudeDeg, zenith.LongitudeDeg, 1e-3);
        Assert.Equal(1.0, zenith.SlantFactor, 1e-6);

        var low = FaradayRotation.PiercePoint(London, azimuthDeg: 180, elevationDeg: 10);
        Assert.NotNull(low);
        Assert.True(low.LatitudeDeg < London.LatitudeDeg, "Looking south shifts the pierce point south of the station.");
        Assert.True(low.SlantFactor > 2.0);

        Assert.Null(FaradayRotation.PiercePoint(London, azimuthDeg: 180, elevationDeg: -2.0));
    }

    [Fact]
    public void Faraday_scales_inversely_with_frequency_squared_across_bands()
    {
        var sample = MoonEphemeris.At(EquinoxDaytime, London.LatitudeDeg, London.LongitudeDeg, London.HeightMetres)!;
        var f144 = FaradayRotation.At(EquinoxDaytime, London, sample, frequencyMHz: 144.0, solarFluxSfu: 150.0);
        var f432 = FaradayRotation.At(EquinoxDaytime, London, sample, frequencyMHz: 432.0, solarFluxSfu: 150.0);
        var f1296 = FaradayRotation.At(EquinoxDaytime, London, sample, frequencyMHz: 1296.0, solarFluxSfu: 150.0);

        Assert.NotNull(f144);
        Assert.NotNull(f432);
        Assert.NotNull(f1296);

        Assert.Equal(9.0, f144.MagnitudeDeg / f432.MagnitudeDeg, 1e-6);
        Assert.Equal(81.0, f144.MagnitudeDeg / f1296.MagnitudeDeg, 1e-6);

        // Daytime mid-latitude sanity checks: 144 MHz is wide/unpredictable, 432 MHz is moderate, 1296 MHz is small.
        Assert.True(f144.HalfWidthDeg > FaradayRotation.UnpredictableHalfWidthDeg);
        Assert.InRange(f432.MagnitudeDeg, 5.0, 180.0);
        Assert.InRange(f1296.MagnitudeDeg, 0.2, 25.0);
    }

    [Fact]
    public void Faraday_increases_with_daytime_and_higher_solar_flux()
    {
        var sample = MoonEphemeris.At(EquinoxDaytime, London.LatitudeDeg, London.LongitudeDeg, London.HeightMetres)!;
        var dayHighFlux = FaradayRotation.At(EquinoxDaytime, London, sample, 432.0, solarFluxSfu: 200.0)!;
        var dayLowFlux = FaradayRotation.At(EquinoxDaytime, London, sample, 432.0, solarFluxSfu: 70.0)!;
        var nightLowFlux = FaradayRotation.At(EquinoxNight, London, sample, 432.0, solarFluxSfu: 70.0)!;

        Assert.True(dayHighFlux.MagnitudeDeg > dayLowFlux.MagnitudeDeg);
        Assert.True(dayLowFlux.MagnitudeDeg > nightLowFlux.MagnitudeDeg);
    }

    [Fact]
    public void Polarisation_summary_models_non_reciprocal_one_way_loss_and_circular_exemption()
    {
        var flux = new SolarFluxInfo(140, SolarFluxSource.CachedNoaa, EquinoxDaytime, EquinoxDaytime);
        var ipp = FaradayRotation.PiercePoint(London, azimuthDeg: 180, elevationDeg: 40)!;

        // Real ephemeris samples at London and Halifax, Nova Scotia when both see the Moon up with a non-zero parallactic difference.
        var homeSample = MoonEphemeris.At(EquinoxDaytime, London.LatitudeDeg, London.LongitudeDeg, London.HeightMetres)!;
        var dxSample = MoonEphemeris.At(EquinoxDaytime, 44.65, -63.57, 20.0)!;
        var spatial = PolarisationGeometry.SpatialOffsetDeg(homeSample, London.LatitudeDeg, dxSample, 44.65);
        Assert.True(Math.Abs(spatial) > 15.0);

        // Pick Faraday sum so (-spatial + faradaySum) = 90 deg (cross-polarised on Home -> DX) while (+spatial + faradaySum) != 90 deg.
        var targetFaradaySum = 90.0 + spatial;
        var homeFaraday = new FaradayEstimate(targetFaradaySum * 0.5, 10.0, 18.0, 24.0, 3.0e-5, ipp);
        var dxFaraday = new FaradayEstimate(targetFaradaySum * 0.5, 10.0, 18.0, 24.0, 3.0e-5, ipp);

        var summary = PolarisationGeometry.BuildSummary(
            circular: false,
            solarFlux: flux,
            homeSample: homeSample,
            homeLatitudeDeg: London.LatitudeDeg,
            homeFaraday: homeFaraday,
            dxSample: dxSample,
            dxLatitudeDeg: 44.65,
            dxFaraday: dxFaraday);

        Assert.False(summary.Circular);
        Assert.NotNull(summary.HomeToDx);
        Assert.NotNull(summary.DxToHome);
        Assert.NotNull(summary.OwnEcho);
        Assert.Equal(90.0, Math.Abs(summary.HomeToDx.OffsetDeg), 1e-6);
        Assert.Equal(PolarisationGeometry.MinimumLossDb, summary.HomeToDx.LossDb, 1e-6);
        Assert.True(summary.DxToHome.LossDb > -6.0);
        Assert.Equal(PolarisationAsymmetry.TheyHearYouPoorly, summary.Asymmetry);

        // Own echo is twice the home Faraday angle.
        Assert.Equal(PolarisationGeometry.WrapLinear(2.0 * homeFaraday.AngleDeg), summary.OwnEcho.OffsetDeg, 1e-6);

        // Swapping home and DX flips the spatial sign, flipping which station hears poorly.
        var flipped = PolarisationGeometry.BuildSummary(
            circular: false,
            solarFlux: flux,
            homeSample: dxSample,
            homeLatitudeDeg: 44.65,
            homeFaraday: dxFaraday,
            dxSample: homeSample,
            dxLatitudeDeg: London.LatitudeDeg,
            dxFaraday: homeFaraday);
        Assert.Equal(PolarisationAsymmetry.YouHearThemPoorly, flipped.Asymmetry);

        // Circular polarisation clears all mismatch legs and asymmetry warnings.
        var circular = PolarisationGeometry.BuildSummary(
            circular: true,
            solarFlux: flux,
            homeSample: homeSample,
            homeLatitudeDeg: London.LatitudeDeg,
            homeFaraday: homeFaraday,
            dxSample: dxSample,
            dxLatitudeDeg: 44.65,
            dxFaraday: dxFaraday);
        Assert.True(circular.Circular);
        Assert.Null(circular.HomeToDx);
        Assert.Null(circular.DxToHome);
        Assert.Null(circular.OwnEcho);
        Assert.Equal(PolarisationAsymmetry.None, circular.Asymmetry);
    }

    [Fact]
    public async Task NoaaSolarFluxService_parses_payload_caches_daily_and_falls_back_offline()
    {
        var now = new DateTime(2026, 12, 7, 14, 0, 0, DateTimeKind.Utc);
        var calls = 0;
        var shouldFail = false;

        using var http = new HttpClient(new StubHandler(_ =>
        {
            Interlocked.Increment(ref calls);
            if (shouldFail)
                return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);

            const string payload = """[{"Flux":"148","TimeStamp":"2026-12-07 06:00:00"}]""";
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json")
            };
        }));

        var settings = new FakeSettings();
        var service = new NoaaSolarFluxService(settings, http, () => now);

        var first = await service.EnsureFreshAsync();
        Assert.Equal(1, calls);
        Assert.Equal(148.0, first.Info.FluxSfu);
        Assert.Equal(SolarFluxSource.CachedNoaa, first.Info.Source);
        Assert.Equal(new DateTime(2026, 12, 7, 6, 0, 0, DateTimeKind.Utc), first.Info.ObservedUtc);

        // Within 24 hours, EnsureFreshAsync uses the cached value without hitting the network.
        now = now.AddHours(6);
        var cached = await service.EnsureFreshAsync();
        Assert.Equal(1, calls);
        Assert.Equal(148.0, cached.Info.FluxSfu);

        // Offline after 25 hours keeps the last cached value instead of failing.
        now = now.AddHours(20);
        shouldFail = true;
        var fallback = await service.EnsureFreshAsync();
        Assert.Equal(2, calls);
        Assert.Equal(148.0, fallback.Info.FluxSfu);
        Assert.Equal(SolarFluxSource.CachedNoaa, fallback.Info.Source);

        // Fresh install offline falls back to default 120 SFU.
        var freshOffline = new NoaaSolarFluxService(new FakeSettings(), http, () => now);
        var defaultFlux = await freshOffline.RefreshAsync();
        Assert.Equal(SolarFluxInfo.DefaultFluxSfu, defaultFlux.Info.FluxSfu);
        Assert.Equal(SolarFluxSource.DefaultFallback, defaultFlux.Info.Source);
    }

    [Fact]
    public void MoonModeTransition_remembers_previous_satellite_and_moon_tracking_holds_below_limits()
    {
        var eme = new EmeSettings();
        MoonModeTransition.Enter(eme, currentFocusedNoradId: "24278");
        Assert.True(eme.TrackMoon);
        Assert.Equal("24278", eme.PreviousSatelliteNoradId);

        // Re-entering while FocusedNoradId is cleared in Moon mode keeps the remembered satellite.
        MoonModeTransition.Enter(eme, currentFocusedNoradId: null);
        Assert.Equal("24278", eme.PreviousSatelliteNoradId);

        // Below limits: Moon mode stays active, while MoonTracking.Build returns null so hardware holds.
        eme.ElevationLimitDeg = 60.0;
        var held = MoonTracking.Build(EquinoxDaytime, London, eme, mask: null);
        Assert.True(eme.TrackMoon);
        Assert.Null(held);

        // Above limits: MoonTracking.Build returns live rotator and CAT solutions.
        eme.ElevationLimitDeg = 0.0;
        var active = MoonTracking.Build(EquinoxDaytime, London, eme, mask: null);
        Assert.NotNull(active);

        // Switching back via Sat restores FO-29 ("24278").
        var restored = MoonModeTransition.ExitToSatellite(eme, ["25544", "24278"]);
        Assert.False(eme.TrackMoon);
        Assert.Equal("24278", restored);

        // Explicit satellite click overrides the remembered satellite.
        MoonModeTransition.Enter(eme, currentFocusedNoradId: "24278");
        var explicitSat = MoonModeTransition.ExitToSatellite(eme, ["25544", "24278"], explicitNoradId: "25544");
        Assert.False(eme.TrackMoon);
        Assert.Equal("25544", explicitSat);
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }

    private sealed class FakeSettings : ISettingsService
    {
        public AppSettings Current { get; } = new();
        public string? LoadError => null;
        public bool CanPersist => true;
        public string SettingsPath => "";
        public string SerializeCurrent() => "{}";
        public Task ReplaceAndSaveAsync(AppSettings imported, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public void Load() { }
        public Task LoadAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task SaveAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public void RequestSave() { }
        public Task FlushAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public void SyncGridFromLatLon() { }
        public void SyncLatLonFromGrid() { }
        public void EnsureSavedStations() { }
        public void ApplyActiveStation() { }
        public void SyncActiveStationFromGroundStation() { }
    }
}
