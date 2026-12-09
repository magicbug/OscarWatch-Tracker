using System.Numerics;

namespace OscarWatch.Core.Terminal.Modem;

/// <summary>Hardware-accelerated float dot product for FIR convolutions and polyphase resampling.</summary>
internal static class SimdDot
{
    public static float Dot(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        var i = 0;
        var sum = 0f;
        var width = Vector<float>.Count;
        if (Vector.IsHardwareAccelerated && a.Length >= width)
        {
            var acc = Vector<float>.Zero;
            var limit = a.Length - width;
            for (; i <= limit; i += width)
                acc += new Vector<float>(a.Slice(i, width)) * new Vector<float>(b.Slice(i, width));
            sum = Vector.Sum(acc);
        }

        for (; i < a.Length; i++)
            sum += a[i] * b[i];
        return sum;
    }
}
