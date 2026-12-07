namespace OscarWatch.Controls;

/// <summary>
/// Stack-allocated buffer holding up to 3 wrap offsets (0, +w, -w) with a value-type enumerator.
/// Eliminates heap iterator state-machine allocations on the render path without unsafe span lifetimes.
/// </summary>
internal struct WrapOffsetBuffer
{
    private double _v0;
    private double _v1;
    private double _v2;
    private int _count;

    public readonly int Count => _count;

    public readonly double this[int index] => index switch
    {
        0 when _count > 0 => _v0,
        1 when _count > 1 => _v1,
        2 when _count > 2 => _v2,
        _ => throw new ArgumentOutOfRangeException(nameof(index))
    };

    public void Add(double value)
    {
        switch (_count)
        {
            case 0: _v0 = value; break;
            case 1: _v1 = value; break;
            case 2: _v2 = value; break;
            default:
                throw new InvalidOperationException("WrapOffsetBuffer capacity (3) exceeded.");
        }
        _count++;
    }

    public void AddUnique(double value)
    {
        for (var i = 0; i < _count; i++)
        {
            if (this[i] == value)
                return;
        }

        Add(value);
    }

    public readonly Enumerator GetEnumerator() => new(this);

    public readonly double[] ToArray()
    {
        if (_count == 0)
            return [];

        var result = new double[_count];
        for (var i = 0; i < _count; i++)
            result[i] = this[i];
        return result;
    }

    public struct Enumerator
    {
        private readonly WrapOffsetBuffer _buffer;
        private int _index;

        internal Enumerator(WrapOffsetBuffer buffer)
        {
            _buffer = buffer;
            _index = -1;
        }

        public readonly double Current => _buffer[_index];

        public bool MoveNext() => ++_index < _buffer._count;
    }
}
