using System.Numerics;

namespace OscarWatch.Core.Ssdv.Fec;

/// <summary>
/// Streaming soft-decision Viterbi decoder for the NASA/CCSDS <c>K=7, r=1/2</c> convolutional code
/// (<c>G1 = 171_8</c> [<c>0x4F</c> LSB-newest], <c>G2 = 133_8</c> [<c>0x6D</c> LSB-newest],
/// with optional CCSDS <c>~G2</c> second-symbol inversion).
/// Uses a 64-state trellis with sliding traceback depth 42 and periodic path-metric renormalization.
/// </summary>
public sealed class ViterbiK7Decoder
{
    public const int NumStates = 64;
    public const int PolyG1 = 0x4F; // 1 + D + D^2 + D^3 + D^6 (171 octal)
    public const int PolyG2 = 0x6D; // 1 + D^2 + D^3 + D^5 + D^6 (133 octal)
    public const int TracebackDepth = 42;

    private const int HistoryMask = 63; // power-of-2 ring size 64 > TracebackDepth
    private const int HistorySize = 64;

    private readonly bool _invertG2;
    private readonly byte[] _branchOut0 = new byte[NumStates * 2]; // [state * 2 + inputBit] -> bit 0 (0 or 1)
    private readonly byte[] _branchOut1 = new byte[NumStates * 2]; // [state * 2 + inputBit] -> bit 1 (0 or 1)

    private float[] _metrics = new float[NumStates];
    private float[] _nextMetrics = new float[NumStates];
    private readonly byte[] _history = new byte[HistorySize * NumStates]; // predecessor state (0..63)
    private int _stepCount;
    private int _historyPos;

    public ViterbiK7Decoder(bool invertG2 = true)
    {
        _invertG2 = invertG2;
        BuildBranchTable();
        Reset();
    }

    public void Reset()
    {
        Array.Fill(_metrics, -1e6f);
        _metrics[0] = 0f;
        Array.Clear(_history);
        _stepCount = 0;
        _historyPos = 0;
    }

    /// <summary>
    /// Feeds one pair of soft BPSK symbols (<paramref name="sym0"/> = G1, <paramref name="sym1"/> = G2/~G2),
    /// where positive values indicate bit <c>1</c> and negative values indicate bit <c>0</c>.
    /// Returns <c>0</c> or <c>1</c> once the traceback pipeline is filled, or <c>-1</c> during initial fill.
    /// </summary>
    public int PushSymbolPair(float sym0, float sym1)
    {
        var s0 = Math.Clamp(sym0, -4f, 4f);
        var s1 = Math.Clamp(sym1, -4f, 4f);

        // Soft branch correlation for each of the 4 possible 2-bit symbol pairs (00, 01, 10, 11).
        var bm00 = -s0 - s1;
        var bm01 = -s0 + s1;
        var bm10 = +s0 - s1;
        var bm11 = +s0 + s1;

        var histOffset = _historyPos * NumStates;
        var maxMetric = float.NegativeInfinity;

        for (var nextState = 0; nextState < NumStates; nextState++)
        {
            var inputBit = nextState & 1;
            var prev0 = (nextState >> 1);
            var prev1 = prev0 | 32;

            var idx0 = (prev0 << 1) | inputBit;
            var out0A = _branchOut0[idx0];
            var out1A = _branchOut1[idx0];
            var metric0 = _metrics[prev0] + ((out0A, out1A) switch
            {
                (0, 0) => bm00,
                (0, 1) => bm01,
                (1, 0) => bm10,
                _ => bm11
            });

            var idx1 = (prev1 << 1) | inputBit;
            var out0B = _branchOut0[idx1];
            var out1B = _branchOut1[idx1];
            var metric1 = _metrics[prev1] + ((out0B, out1B) switch
            {
                (0, 0) => bm00,
                (0, 1) => bm01,
                (1, 0) => bm10,
                _ => bm11
            });

            if (metric0 >= metric1)
            {
                _nextMetrics[nextState] = metric0;
                _history[histOffset + nextState] = (byte)prev0;
                if (metric0 > maxMetric)
                    maxMetric = metric0;
            }
            else
            {
                _nextMetrics[nextState] = metric1;
                _history[histOffset + nextState] = (byte)prev1;
                if (metric1 > maxMetric)
                    maxMetric = metric1;
            }
        }

        // Swap metric buffers and renormalize periodically so metrics stay bounded over long passes.
        (_metrics, _nextMetrics) = (_nextMetrics, _metrics);
        if (Math.Abs(maxMetric) > 1000f)
        {
            for (var s = 0; s < NumStates; s++)
                _metrics[s] -= maxMetric;
        }

        _stepCount++;
        var outputBit = -1;
        if (_stepCount >= TracebackDepth)
        {
            var bestState = 0;
            var bestVal = _metrics[0];
            for (var s = 1; s < NumStates; s++)
            {
                if (_metrics[s] > bestVal)
                {
                    bestVal = _metrics[s];
                    bestState = s;
                }
            }

            var pos = _historyPos;
            var state = bestState;
            for (var t = 0; t < TracebackDepth - 1; t++)
            {
                state = _history[pos * NumStates + state];
                pos = (pos - 1) & HistoryMask;
            }

            outputBit = state & 1;
        }

        _historyPos = (_historyPos + 1) & HistoryMask;
        return outputBit;
    }

    /// <summary>Flushes remaining bits from the traceback buffer by feeding neutral (0, 0) tail symbols.</summary>
    public void Flush(Action<int> onBit)
    {
        for (var i = 0; i < TracebackDepth; i++)
        {
            var bit = PushSymbolPair(0f, 0f);
            if (bit >= 0)
                onBit(bit);
        }
    }

    /// <summary>
    /// Convolutionally encodes <paramref name="dataBytes"/> (MSB-first) into soft BPSK symbols
    /// (<c>+1f</c> for bit 1, <c>-1f</c> for bit 0), appending <paramref name="tailBits"/> zero flush bits.
    /// </summary>
    public static float[] Encode(ReadOnlySpan<byte> dataBytes, bool invertG2 = true, int tailBits = 8)
    {
        var totalBits = dataBytes.Length * 8 + tailBits;
        var symbols = new float[totalBits * 2];
        var state = 0;
        var outIdx = 0;

        for (var bitIdx = 0; bitIdx < totalBits; bitIdx++)
        {
            var inputBit = bitIdx < dataBytes.Length * 8
                ? (dataBytes[bitIdx >> 3] >> (7 - (bitIdx & 7))) & 1
                : 0;
            var reg = (state << 1) | inputBit;
            var c0 = BitOperations.PopCount((uint)(reg & PolyG1)) & 1;
            var c1 = BitOperations.PopCount((uint)(reg & PolyG2)) & 1;
            if (invertG2)
                c1 ^= 1;

            symbols[outIdx++] = c0 != 0 ? 1f : -1f;
            symbols[outIdx++] = c1 != 0 ? 1f : -1f;
            state = reg & 0x3F;
        }

        return symbols;
    }

    private void BuildBranchTable()
    {
        for (var state = 0; state < NumStates; state++)
        {
            for (var inputBit = 0; inputBit <= 1; inputBit++)
            {
                var reg = (state << 1) | inputBit;
                var c0 = BitOperations.PopCount((uint)(reg & PolyG1)) & 1;
                var c1 = BitOperations.PopCount((uint)(reg & PolyG2)) & 1;
                if (_invertG2)
                    c1 ^= 1;

                var idx = (state << 1) | inputBit;
                _branchOut0[idx] = (byte)c0;
                _branchOut1[idx] = (byte)c1;
            }
        }
    }
}
