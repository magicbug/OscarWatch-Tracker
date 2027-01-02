namespace OscarWatch.Ft4;

/// <summary>
/// Lock-free single-producer, single-consumer "latest N samples" overwrite ring buffer
/// for the FT4 waterfall monitor. The PortAudio input callback writes without locking,
/// blocking, or allocating; the UI thread snapshots a consistent window via a seqlock.
/// </summary>
internal sealed class Ft4MonitorRing
{
    private const int MaxCopyAttempts = 8;

    private readonly float[] _buffer;
    private readonly int _mask;
    private long _seq;
    private long _totalWritten;

    public Ft4MonitorRing(int capacity)
    {
        if (capacity <= 0 || (capacity & (capacity - 1)) != 0)
            throw new ArgumentOutOfRangeException(nameof(capacity), "Capacity must be a positive power of two.");

        _buffer = new float[capacity];
        _mask = capacity - 1;
    }

    public int Capacity => _buffer.Length;

    /// <summary>Reset when no producer callback is active (e.g. while capture is stopped).</summary>
    public void Clear()
    {
        var seq = _seq;
        Volatile.Write(ref _seq, seq + 1);
        Interlocked.MemoryBarrier();
        Volatile.Write(ref _totalWritten, 0);
        Volatile.Write(ref _seq, seq + 2);
    }

    /// <summary>Producer side (real-time audio callback): overwrite ring without locking or allocating.</summary>
    public void Write(ReadOnlySpan<float> samples)
    {
        if (samples.IsEmpty)
            return;

        var seq = _seq;
        Volatile.Write(ref _seq, seq + 1);
        Interlocked.MemoryBarrier();

        var total = _totalWritten;
        var cap = _buffer.Length;
        var n = samples.Length;
        if (n >= cap)
        {
            var tail = samples.Slice(n - cap, cap);
            var start = (int)((total + n - cap) & _mask);
            var first = cap - start;
            tail.Slice(0, first).CopyTo(_buffer.AsSpan(start, first));
            if (first < cap)
                tail.Slice(first).CopyTo(_buffer.AsSpan(0, cap - first));
        }
        else
        {
            var start = (int)(total & _mask);
            var first = Math.Min(n, cap - start);
            samples.Slice(0, first).CopyTo(_buffer.AsSpan(start, first));
            if (n > first)
                samples.Slice(first, n - first).CopyTo(_buffer.AsSpan(0, n - first));
        }

        _totalWritten = total + n;
        Volatile.Write(ref _seq, seq + 2);
    }

    /// <summary>
    /// Consumer side (UI/waterfall thread): copy up to <paramref name="destination"/>.Length
    /// of the newest samples into <paramref name="destination"/> without taking any lock.
    /// </summary>
    public int CopyLatest(Span<float> destination)
    {
        if (destination.IsEmpty)
            return 0;

        var cap = _buffer.Length;
        for (var attempt = 0; attempt < MaxCopyAttempts; attempt++)
        {
            var seq1 = Volatile.Read(ref _seq);
            if ((seq1 & 1) != 0)
            {
                Thread.SpinWait(16);
                continue;
            }

            var total = Volatile.Read(ref _totalWritten);
            var n = (int)Math.Min(destination.Length, Math.Min(total, cap));
            if (n > 0)
            {
                var start = (int)((total - n) & _mask);
                var first = Math.Min(n, cap - start);
                _buffer.AsSpan(start, first).CopyTo(destination.Slice(0, first));
                if (n > first)
                    _buffer.AsSpan(0, n - first).CopyTo(destination.Slice(first, n - first));
            }

            Interlocked.MemoryBarrier();
            if (Volatile.Read(ref _seq) == seq1)
                return n;
        }

        return 0;
    }
}
