using OscarWatch.Ft4;

namespace OscarWatch.Tests.Ft4;

public sealed class Ft4MonitorRingTests
{
    [Fact]
    public void Empty_and_clear_return_zero_samples()
    {
        var ring = new Ft4MonitorRing(64);
        var dst = new float[16];
        Assert.Equal(0, ring.CopyLatest(dst));

        ring.Write([1f, 2f, 3f]);
        Assert.Equal(3, ring.CopyLatest(dst));

        ring.Clear();
        Assert.Equal(0, ring.CopyLatest(dst));
    }

    [Fact]
    public void Wrap_around_and_oversized_write_return_newest_samples_in_order()
    {
        var ring = new Ft4MonitorRing(16);
        var batch = new float[10];
        for (var i = 0; i < 10; i++)
            batch[i] = i;
        ring.Write(batch);

        for (var i = 0; i < 10; i++)
            batch[i] = 10 + i;
        ring.Write(batch);

        var latest = new float[16];
        Assert.Equal(16, ring.CopyLatest(latest));
        for (var i = 0; i < 16; i++)
            Assert.Equal(4 + i, latest[i]);

        // Oversized single write (> capacity) keeps only the last 16 samples.
        var big = new float[40];
        for (var i = 0; i < big.Length; i++)
            big[i] = 100 + i;
        ring.Write(big);

        Assert.Equal(16, ring.CopyLatest(latest));
        for (var i = 0; i < 16; i++)
            Assert.Equal(124 + i, latest[i]);
    }

    [Fact]
    public async Task Concurrent_writer_and_reader_never_observe_torn_snapshot()
    {
        var ring = new Ft4MonitorRing(Ft4AudioService.MonitorSamples);
        var writerDone = new ManualResetEventSlim(false);

        var writer = Task.Run(() =>
        {
            var block = new float[512];
            long next = 0;
            for (var iter = 0; iter < 4000; iter++)
            {
                for (var i = 0; i < block.Length; i++)
                    block[i] = next++;
                ring.Write(block);
            }

            writerDone.Set();
        });

        var dst = new float[4096];
        var checkedSnapshots = 0;
        while (!writerDone.IsSet || checkedSnapshots < 50)
        {
            var n = ring.CopyLatest(dst);
            if (n > 0)
            {
                var first = dst[0];
                for (var i = 1; i < n; i++)
                    Assert.Equal(first + i, dst[i]);
                checkedSnapshots++;
            }

            if (writerDone.IsSet && checkedSnapshots >= 50)
                break;
        }

        await writer;
        Assert.True(checkedSnapshots >= 50);
    }
}
