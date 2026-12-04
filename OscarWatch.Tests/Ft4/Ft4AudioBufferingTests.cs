using OscarWatch.Ft4;

namespace OscarWatch.Tests.Ft4;

public sealed class Ft4AudioBufferingTests
{
    [Fact]
    public void SelectOutputLatency_lifts_tiny_coreaudio_defaults_to_minimum_headroom()
    {
        var latency = Ft4AudioService.SelectOutputLatency(
            defaultLowOutputLatency: 0.002,
            defaultHighOutputLatency: 0.015);

        Assert.Equal(Ft4AudioService.MinOutputLatencySeconds, latency, 6);
    }

    [Fact]
    public void SelectOutputLatency_caps_high_latency_for_windows_mme()
    {
        var latency = Ft4AudioService.SelectOutputLatency(
            defaultLowOutputLatency: 0.090,
            defaultHighOutputLatency: 0.180);

        Assert.Equal(Ft4AudioService.MaxPreferredOutputLatencySeconds, latency, 6);
    }

    [Fact]
    public void SelectOutputLatency_preserves_low_latency_when_already_above_cap()
    {
        var latency = Ft4AudioService.SelectOutputLatency(
            defaultLowOutputLatency: 0.140,
            defaultHighOutputLatency: 0.200);

        Assert.Equal(0.140, latency, 6);
    }

    [Fact]
    public void SelectOutputLatency_handles_non_finite_or_zero_device_values()
    {
        Assert.Equal(Ft4AudioService.MinOutputLatencySeconds, Ft4AudioService.SelectOutputLatency(0, 0), 6);
        Assert.Equal(Ft4AudioService.MinOutputLatencySeconds, Ft4AudioService.SelectOutputLatency(double.NaN, double.PositiveInfinity), 6);
    }

    [Fact]
    public void SelectInputLatency_lifts_tiny_defaults_without_shrinking_larger_ones()
    {
        Assert.Equal(Ft4AudioService.MinInputLatencySeconds, Ft4AudioService.SelectInputLatency(0.002), 6);
        Assert.Equal(0.060, Ft4AudioService.SelectInputLatency(0.060), 6);
    }

    [Fact]
    public void SampleRing_writes_reads_and_wraps_without_losing_order()
    {
        var ring = new Ft4SampleRing(8);

        Assert.Equal(5, ring.Write([1f, 2f, 3f, 4f, 5f]));
        Assert.Equal(5, ring.Count);

        var first = new float[3];
        Assert.Equal(3, ring.Read(first));
        Assert.Equal([1f, 2f, 3f], first);
        Assert.Equal(2, ring.Count);

        // Wraps past the end of the backing array.
        Assert.Equal(6, ring.Write([6f, 7f, 8f, 9f, 10f, 11f, 12f]));
        Assert.Equal(8, ring.Count);

        var rest = new float[10];
        Assert.Equal(8, ring.Read(rest));
        Assert.Equal([4f, 5f, 6f, 7f, 8f, 9f, 10f, 11f], rest[..8]);
        Assert.Equal(0, ring.Count);
    }

    [Fact]
    public void SampleRing_clear_resets_available_samples()
    {
        var ring = new Ft4SampleRing(4);
        ring.Write([1f, 2f, 3f]);
        ring.Clear();

        Assert.Equal(0, ring.Count);
        var buf = new float[4];
        Assert.Equal(0, ring.Read(buf));
    }
}
