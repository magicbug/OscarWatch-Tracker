namespace OscarWatch.Core.Ssdv.Fec;

/// <summary>
/// Reed-Solomon codec over GF(2^8) matching the IL2P (Improved Layer 2 Protocol) specification
/// and Dire Wolf (<c>il2p_init.c</c>): primitive polynomial <c>0x11D</c>, first consecutive
/// root <c>fcr = 0</c> (note: FX.25 uses <c>fcr = 1</c>), <c>prim = 1</c>, supporting
/// 2, 4, 6, 8, and 16 parity symbols.
/// </summary>
public static class Il2pReedSolomon
{
    private const int FieldPoly = 0x11D;
    private const int NMax = 255;

    private static readonly byte[] Exp = new byte[512];
    private static readonly byte[] Log = new byte[256];
    private static readonly Dictionary<int, byte[]> Generators;

    static Il2pReedSolomon()
    {
        var x = 1;
        for (var i = 0; i < NMax; i++)
        {
            Exp[i] = (byte)x;
            Exp[i + NMax] = (byte)x;
            Log[x] = (byte)i;
            x <<= 1;
            if ((x & 0x100) != 0)
                x ^= FieldPoly;
        }

        Exp[510] = Exp[0];
        Exp[511] = Exp[1];

        Generators = new Dictionary<int, byte[]>
        {
            [2] = BuildGenerator(2),
            [4] = BuildGenerator(4),
            [6] = BuildGenerator(6),
            [8] = BuildGenerator(8),
            [16] = BuildGenerator(16)
        };
    }

    private static byte Mul(byte a, byte b) =>
        a == 0 || b == 0 ? (byte)0 : Exp[Log[a] + Log[b]];

    private static byte Div(byte a, byte b)
    {
        if (b == 0)
            throw new DivideByZeroException();
        if (a == 0)
            return 0;
        var diff = Log[a] - Log[b];
        if (diff < 0)
            diff += NMax;
        return Exp[diff];
    }

    /// <summary>Builds g(x) = prod_{i=0..t-1} (x - alpha^i) for fcr = 0, highest degree first (g[0] = 1).</summary>
    private static byte[] BuildGenerator(int t)
    {
        var g = new byte[t + 1];
        g[0] = 1;
        for (var i = 0; i < t; i++)
        {
            var root = Exp[i]; // alpha^(fcr + i) with fcr = 0
            for (var j = i + 1; j >= 1; j--)
                g[j] ^= Mul(g[j - 1], root);
        }

        return g;
    }

    private static byte[] GeneratorFor(int checkBytes)
    {
        if (!Generators.TryGetValue(checkBytes, out var gen))
            throw new ArgumentOutOfRangeException(nameof(checkBytes), "IL2P RS supports 2, 4, 6, 8, or 16 parity bytes.");
        return gen;
    }

    public static void Encode(ReadOnlySpan<byte> data, Span<byte> parity, int checkBytes)
    {
        if (data.Length == 0 || data.Length + checkBytes > NMax)
            throw new ArgumentException("Invalid IL2P RS block length.", nameof(data));
        if (parity.Length < checkBytes)
            throw new ArgumentException("Parity span is too short.", nameof(parity));

        var gen = GeneratorFor(checkBytes);
        parity[..checkBytes].Clear();

        for (var i = 0; i < data.Length; i++)
        {
            var feedback = (byte)(data[i] ^ parity[0]);
            for (var j = 0; j < checkBytes - 1; j++)
                parity[j] = (byte)(parity[j + 1] ^ Mul(feedback, gen[j + 1]));
            parity[checkBytes - 1] = Mul(feedback, gen[checkBytes]);
        }
    }

    /// <summary>
    /// Decodes a shortened IL2P RS codeword (data + <paramref name="checkBytes"/> parity) in place.
    /// Returns the number of corrected byte errors (<c>0..checkBytes/2</c>), or <c>-1</c> if uncorrectable.
    /// </summary>
    public static int Decode(Span<byte> codeword, int checkBytes)
    {
        var n = codeword.Length;
        if (n <= checkBytes || n > NMax || !Generators.ContainsKey(checkBytes))
            return -1;

        // 1. Syndromes S[j] = R(alpha^j) for j = 0..checkBytes-1 (fcr = 0).
        Span<byte> syndromes = stackalloc byte[checkBytes];
        var anyNonZero = false;
        for (var j = 0; j < checkBytes; j++)
        {
            var root = Exp[j];
            byte s = 0;
            for (var i = 0; i < n; i++)
                s = (byte)(Mul(s, root) ^ codeword[i]);
            syndromes[j] = s;
            if (s != 0)
                anyNonZero = true;
        }

        if (!anyNonZero)
            return 0;

        // 2. Berlekamp-Massey for error locator polynomial Lambda(x).
        Span<byte> lambda = stackalloc byte[checkBytes + 1];
        Span<byte> prev = stackalloc byte[checkBytes + 1];
        Span<byte> temp = stackalloc byte[checkBytes + 1];
        lambda[0] = 1;
        prev[0] = 1;
        var l = 0;
        var m = 1;
        byte b = 1;

        for (var r = 0; r < checkBytes; r++)
        {
            var d = syndromes[r];
            for (var i = 1; i <= l; i++)
                d ^= Mul(lambda[i], syndromes[r - i]);

            if (d == 0)
            {
                m++;
                continue;
            }

            lambda.CopyTo(temp);
            var coef = Div(d, b);
            for (var i = 0; i + m <= checkBytes; i++)
            {
                if (prev[i] != 0)
                    lambda[i + m] ^= Mul(coef, prev[i]);
            }

            if (2 * l <= r)
            {
                l = r + 1 - l;
                temp.CopyTo(prev);
                b = d;
                m = 1;
            }
            else
            {
                m++;
            }
        }

        if (l == 0 || l > checkBytes / 2)
            return -1;

        // 3. Chien search over actual codeword positions pos = 0..n-1 (index = n - 1 - pos).
        Span<int> errorIndices = stackalloc int[l];
        Span<byte> errorLocs = stackalloc byte[l];
        var found = 0;
        for (var pos = 0; pos < n; pos++)
        {
            var xInv = pos == 0 ? (byte)1 : Exp[NMax - pos];
            byte eval = lambda[0];
            byte xPow = 1;
            for (var i = 1; i <= l; i++)
            {
                xPow = Mul(xPow, xInv);
                eval ^= Mul(lambda[i], xPow);
            }

            if (eval == 0)
            {
                if (found >= l)
                    return -1;
                errorIndices[found] = n - 1 - pos;
                errorLocs[found] = Exp[pos];
                found++;
            }
        }

        if (found != l)
            return -1;

        // 4. Error evaluator polynomial Omega(x) = S(x) * Lambda(x) mod x^checkBytes.
        Span<byte> omega = stackalloc byte[checkBytes];
        for (var i = 0; i < checkBytes; i++)
        {
            byte sum = 0;
            var maxJ = Math.Min(i, l);
            for (var j = 0; j <= maxJ; j++)
                sum ^= Mul(syndromes[i - j], lambda[j]);
            omega[i] = sum;
        }

        // 5. Forney's algorithm for fcr = 0: e_k = X_k * Omega(X_k^-1) / Lambda'(X_k^-1).
        Span<byte> candidate = stackalloc byte[n];
        codeword.CopyTo(candidate);

        for (var k = 0; k < l; k++)
        {
            var xLoc = errorLocs[k];
            var xInv = Div(1, xLoc);
            byte num = 0;
            byte xPow = 1;
            for (var i = 0; i < l; i++)
            {
                num ^= Mul(omega[i], xPow);
                xPow = Mul(xPow, xInv);
            }

            byte den = 0;
            var xInv2 = Mul(xInv, xInv);
            byte oddPow = 1;
            for (var i = 1; i <= l; i += 2)
            {
                den ^= Mul(lambda[i], oddPow);
                oddPow = Mul(oddPow, xInv2);
            }

            if (den == 0)
                return -1;

            // For fcr = 0, multiply by X_k^(1 - fcr) = X_k.
            var magnitude = Mul(xLoc, Div(num, den));
            candidate[errorIndices[k]] ^= magnitude;
        }

        // 6. Re-verify all syndromes are zero before committing corrections.
        for (var j = 0; j < checkBytes; j++)
        {
            var root = Exp[j];
            byte s = 0;
            for (var i = 0; i < n; i++)
                s = (byte)(Mul(s, root) ^ candidate[i]);
            if (s != 0)
                return -1;
        }

        candidate.CopyTo(codeword);
        return l;
    }
}
