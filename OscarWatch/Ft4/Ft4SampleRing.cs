namespace OscarWatch.Ft4;

/// <summary>
/// Lock-free single-producer, single-consumer float ring buffer for real-time audio capture.
/// Allocates once at construction so the PortAudio input callback performs zero heap allocations.
/// </summary>
internal sealed class Ft4SampleRing
{
    private readonly float[] _buffer;
    private long _writePos;
    private long _readPos;

    public Ft4SampleRing(int capacity)
    {
        if (capacity <= 0)
            throw new ArgumentOutOfRangeException(nameof(capacity));
        _buffer = new float[capacity];
    }

    public int Capacity => _buffer.Length;

    public int Count => (int)Math.Clamp(Volatile.Read(ref _writePos) - Volatile.Read(ref _readPos), 0, _buffer.Length);

    /// <summary>Reset indices when no producer/consumer is active (e.g. while the input stream is stopped).</summary>
    public void Clear()
    {
        Volatile.Write(ref _writePos, 0);
        Volatile.Write(ref _readPos, 0);
    }

    /// <summary>
    /// Producer side (PortAudio input callback). Copies up to free space and drops excess if the
    /// consumer has fallen completely behind.
    /// </summary>
    public int Write(ReadOnlySpan<float> samples)
    {
        if (samples.IsEmpty)
            return 0;

        var write = _writePos;
        var read = Volatile.Read(ref _readPos);
        var free = _buffer.Length - (int)(write - read);
        var toWrite = Math.Min(samples.Length, free);
        if (toWrite <= 0)
            return 0;

        var offset = (int)(write % _buffer.Length);
        var first = Math.Min(toWrite, _buffer.Length - offset);
        samples.Slice(0, first).CopyTo(_buffer.AsSpan(offset, first));
        if (toWrite > first)
            samples.Slice(first, toWrite - first).CopyTo(_buffer.AsSpan(0, toWrite - first));

        Volatile.Write(ref _writePos, write + toWrite);
        return toWrite;
    }

    /// <summary>Consumer side (modem capture loop).</summary>
    public int Read(Span<float> destination)
    {
        if (destination.IsEmpty)
            return 0;

        var read = _readPos;
        var write = Volatile.Read(ref _writePos);
        var available = (int)(write - read);
        var toRead = Math.Min(destination.Length, available);
        if (toRead <= 0)
            return 0;

        var offset = (int)(read % _buffer.Length);
        var first = Math.Min(toRead, _buffer.Length - offset);
        _buffer.AsSpan(offset, first).CopyTo(destination.Slice(0, first));
        if (toRead > first)
            _buffer.AsSpan(0, toRead - first).CopyTo(destination.Slice(first, toRead - first));

        Volatile.Write(ref _readPos, read + toRead);
        return toRead;
    }
}
