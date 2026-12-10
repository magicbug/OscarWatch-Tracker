namespace OscarWatch.Core.Terminal.Modem;

/// <summary>
/// Reed-Solomon codec over GF(2^8) with primitive polynomial 0x11D (x^8 + x^4 + x^3 + x^2 + 1),
/// first consecutive root fcr = 1, primitive element alpha = 2. Matches the Stensat FX.25 v01.06
/// specification, Direwolf, and UZ7HO SoundModem.
/// </summary>
public static class ReedSolomon
{
    private const int FieldPoly = 0x11D;
    private const int NMax = 255;

    private static readonly byte[] Exp = new byte[512];
    private static readonly byte[] Log = new byte[256];
    private static readonly byte[] Gen16;
    private static readonly byte[] Gen32;
    private static readonly byte[] Gen64;

    static ReedSolomon()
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

        Gen16 = BuildGenerator(16);
        Gen32 = BuildGenerator(32);
        Gen64 = BuildGenerator(64);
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

    private static byte[] GeneratorFor(int checkBytes) => checkBytes switch
    {
        16 => Gen16,
        32 => Gen32,
        64 => Gen64,
        _ => throw new ArgumentOutOfRangeException(nameof(checkBytes), "FX.25 supports 16, 32, or 64 check bytes.")
    };

    /// <summary>Builds g(x) = prod_{i=1..t} (x - alpha^i), stored highest-degree first (g[0] = 1).</summary>
    private static byte[] BuildGenerator(int t)
    {
        var g = new byte[t + 1];
        g[0] = 1;
        for (var i = 1; i <= t; i++)
        {
            var root = Exp[i];
            for (var j = i; j >= 1; j--)
                g[j] ^= Mul(g[j - 1], root);
        }

        return g;
    }

    /// <summary>
    /// Computes <paramref name="checkBytes"/> Reed-Solomon parity bytes for <paramref name="data"/>
    /// (shortened systematic code with <c>255 - data.Length - checkBytes</c> implicit leading zeros)
    /// and writes them into <paramref name="parity"/>.
    /// </summary>
    public static void Encode(ReadOnlySpan<byte> data, Span<byte> parity, int checkBytes)
    {
        if (data.Length + checkBytes > NMax)
            throw new ArgumentException("Block length exceeds 255 bytes.");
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
    /// Decodes a shortened RS(N, N - checkBytes) codeword in place using Berlekamp-Massey, Chien search,
    /// and Forney's algorithm. Returns the number of corrected byte errors (0..checkBytes/2), or -1 if
    /// the codeword is uncorrectable.
    /// </summary>
    public static int Decode(Span<byte> codeword, int checkBytes)
    {
        var n = codeword.Length;
        if (n <= checkBytes || n > NMax)
            return -1;
        _ = GeneratorFor(checkBytes);

        // 1. Syndromes S[j] = R(alpha^(j+1)) for j = 0..checkBytes-1.
        Span<byte> syndromes = stackalloc byte[checkBytes];
        var anyNonZero = false;
        for (var j = 0; j < checkBytes; j++)
        {
            var root = Exp[j + 1];
            byte s = 0;
            for (var i = 0; i < n; i++)
                s = (byte)(Mul(s, root) ^ codeword[i]);
            syndromes[j] = s;
            if (s != 0)
                anyNonZero = true;
        }

        if (!anyNonZero)
            return 0;

        // 2. Berlekamp-Massey for error locator polynomial Lambda(x) (Lambda[0] = 1).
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

        // 3. Chien search over the N actual codeword positions (powers x = alpha^pos, pos = 0..n-1,
        // where index = n - 1 - pos). A root of Lambda(X^-1) = 0 means X_k = alpha^pos.
        Span<int> errorIndices = stackalloc int[l];
        Span<byte> errorLocs = stackalloc byte[l];
        var found = 0;
        for (var pos = 0; pos < n; pos++)
        {
            var xInv = Exp[NMax - pos]; // alpha^(-pos)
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

        // 5. Forney's algorithm for fcr = 1: e_k = Omega(X_k^-1) / Lambda'(X_k^-1).
        for (var k = 0; k < l; k++)
        {
            var xInv = Div(1, errorLocs[k]);
            byte num = 0;
            byte xPow = 1;
            for (var i = 0; i < l; i++)
            {
                num ^= Mul(omega[i], xPow);
                xPow = Mul(xPow, xInv);
            }

            // Formal derivative in GF(2^8): odd terms of Lambda(x) shifted down by 1.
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

            codeword[errorIndices[k]] ^= Div(num, den);
        }

        // 6. Verify all syndromes are now zero before accepting the correction.
        for (var j = 0; j < checkBytes; j++)
        {
            var root = Exp[j + 1];
            byte s = 0;
            for (var i = 0; i < n; i++)
                s = (byte)(Mul(s, root) ^ codeword[i]);
            if (s != 0)
                return -1;
        }

        return l;
    }
}
