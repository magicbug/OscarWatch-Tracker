namespace OscarWatch.Core.Ssdv.Fec;

/// <summary>
/// CCSDS Reed-Solomon (255, 223) codec over GF(2^8) matching <c>fsphil/ssdv</c> (<c>rs8.c</c>)
/// and Phil Karn's <c>encode_rs_8</c> / <c>decode_rs_8</c>:
/// primitive polynomial <c>0x187</c> (1 + x + x^2 + x^7 + x^8),
/// first consecutive root <c>fcr = 112</c>, primitive element <c>prim = 11</c>,
/// <c>iprim = 116</c>, and <c>nroots = 32</c> (corrects up to 16 byte errors).
/// Also provides CCSDS dual-basis conversion helpers for telemetry transfer frames.
/// </summary>
public static class CcsdsReedSolomon255
{
    public const int BlockLength = 255;
    public const int ParityLength = 32;
    public const int MaxDataLength = BlockLength - ParityLength; // 223
    public const int MaxCorrectableErrors = ParityLength / 2;    // 16

    private const int FieldPoly = 0x187;
    private const int Fcr = 112;
    private const int Prim = 11;
    private const int Iprim = 116;
    private const byte A0 = 255; // Index-form sentinel for zero

    private static readonly byte[] AlphaTo = new byte[256];
    private static readonly byte[] IndexOf = new byte[256];
    private static readonly byte[] GenPoly = new byte[ParityLength + 1];

    // CCSDS 131.0-B dual-basis transform tables (conventional <-> dual basis).
    private static readonly byte[] ConventionalToDual = new byte[256];
    private static readonly byte[] DualToConventional = new byte[256];

    static CcsdsReedSolomon255()
    {
        // Build GF(2^8) exp/log tables with primitive polynomial 0x187.
        IndexOf[0] = A0;
        AlphaTo[A0] = 0;

        var sr = 1;
        for (var i = 0; i < BlockLength; i++)
        {
            IndexOf[sr] = (byte)i;
            AlphaTo[i] = (byte)sr;
            sr <<= 1;
            if ((sr & 0x100) != 0)
                sr ^= FieldPoly;
            sr &= 0xFF;
        }

        // Build generator polynomial g(x) = prod_{i=0..31} (x - alpha^((FCR + i) * PRIM))
        // stored in index form (matching Phil Karn's rs8.c GENPOLY).
        var g = new byte[ParityLength + 1];
        g[0] = 1;
        for (int i = 0, root = Fcr * Prim; i < ParityLength; i++, root += Prim)
        {
            g[i + 1] = 1;
            for (var j = i; j > 0; j--)
            {
                if (g[j] != 0)
                    g[j] = (byte)(g[j - 1] ^ AlphaTo[Mod255(IndexOf[g[j]] + root)]);
                else
                    g[j] = g[j - 1];
            }

            g[0] = AlphaTo[Mod255(IndexOf[g[0]] + root)];
        }

        for (var i = 0; i <= ParityLength; i++)
            GenPoly[i] = IndexOf[g[i]];

        // Build CCSDS dual-basis conversion matrices (CCSDS 131.0-B-4 Annex F).
        // Tal1tab maps conventional -> dual using basis matrix rows [0x80, 0x7B, 0xAF, 0x99, 0xFA, 0x56, 0xEC, 0x8F]?
        // Exact CCSDS transform: dual_j = Trace(alpha^(117*j) * x) for j=0..7, or standard Phil Karn Taltab/Tal1tab.
        BuildDualBasisTables();
    }

    private static void BuildDualBasisTables()
    {
        // CCSDS 131.0-B-4 Annex F dual-basis transform:
        // gamma = alpha^117; for conventional element c, dual bit j (MSB first, j = 0..7)
        // is Tr(c * gamma^j), where Tr(x) = sum_{m=0}^7 x^(2^m).
        for (var c = 0; c < 256; c++)
        {
            byte dual = 0;
            for (var j = 0; j < 8; j++)
            {
                var prod = c == 0 ? (byte)0 : AlphaTo[Mod255(IndexOf[c] + 117 * j)];
                var tr = Trace(prod);
                if (tr != 0)
                    dual |= (byte)(1 << (7 - j));
            }

            ConventionalToDual[c] = dual;
            DualToConventional[dual] = (byte)c;
        }
    }

    private static int Trace(byte x)
    {
        byte sum = 0;
        var cur = x;
        for (var m = 0; m < 8; m++)
        {
            sum ^= cur;
            cur = cur == 0 ? (byte)0 : AlphaTo[Mod255(IndexOf[cur] * 2)];
        }

        return sum & 1;
    }

    private static int Mod255(int x)
    {
        while (x >= BlockLength)
        {
            x -= BlockLength;
            x = (x >> 8) + (x & 0xFF);
        }

        return x;
    }

    /// <summary>
    /// Computes 32 CCSDS Reed-Solomon parity bytes (conventional basis, matching <c>fsphil/ssdv</c>
    /// <c>encode_rs_8</c>) for <paramref name="data"/> (length <c>223 - pad</c>) and writes them
    /// into <paramref name="parity"/>.
    /// </summary>
    public static void Encode(ReadOnlySpan<byte> data, Span<byte> parity, int pad = 0)
    {
        if (pad < 0 || pad > MaxDataLength - 1)
            throw new ArgumentOutOfRangeException(nameof(pad), "Pad must be between 0 and 222.");

        var expectedDataLen = MaxDataLength - pad;
        if (data.Length != expectedDataLen)
            throw new ArgumentException($"Expected {expectedDataLen} data bytes for pad={pad}, got {data.Length}.", nameof(data));
        if (parity.Length < ParityLength)
            throw new ArgumentException($"Parity buffer must be at least {ParityLength} bytes.", nameof(parity));

        parity[..ParityLength].Clear();

        for (var i = 0; i < expectedDataLen; i++)
        {
            var feedback = IndexOf[data[i] ^ parity[0]];
            if (feedback != A0)
            {
                for (var j = 1; j < ParityLength; j++)
                    parity[j] ^= AlphaTo[Mod255(feedback + GenPoly[ParityLength - j])];
            }

            for (var j = 0; j < ParityLength - 1; j++)
                parity[j] = parity[j + 1];

            parity[ParityLength - 1] = feedback != A0
                ? AlphaTo[Mod255(feedback + GenPoly[0])]
                : (byte)0;
        }
    }

    /// <summary>
    /// Decodes a 255-byte (or shortened <c>255 - pad</c> byte) CCSDS RS(255, 223) codeword in place
    /// (conventional basis, matching <c>fsphil/ssdv</c> <c>decode_rs_8</c>).
    /// Returns the number of corrected byte errors (<c>0..16</c>), or <c>-1</c> if uncorrectable.
    /// </summary>
    public static int Decode(Span<byte> codeword, int pad = 0)
    {
        if (pad < 0 || pad > MaxDataLength - 1)
            return -1;

        var n = BlockLength - pad;
        if (codeword.Length != n)
            return -1;

        Span<byte> s = stackalloc byte[ParityLength];
        for (var i = 0; i < ParityLength; i++)
            s[i] = codeword[0];

        for (var j = 1; j < n; j++)
        {
            var dj = codeword[j];
            for (var i = 0; i < ParityLength; i++)
            {
                s[i] = s[i] == 0
                    ? dj
                    : (byte)(dj ^ AlphaTo[Mod255(IndexOf[s[i]] + (Fcr + i) * Prim)]);
            }
        }

        byte synError = 0;
        for (var i = 0; i < ParityLength; i++)
        {
            synError |= s[i];
            s[i] = IndexOf[s[i]];
        }

        if (synError == 0)
            return 0;

        Span<byte> lambda = stackalloc byte[ParityLength + 1];
        Span<byte> b = stackalloc byte[ParityLength + 1];
        Span<byte> t = stackalloc byte[ParityLength + 1];
        Span<byte> omega = stackalloc byte[ParityLength + 1];
        Span<byte> reg = stackalloc byte[ParityLength + 1];
        Span<byte> root = stackalloc byte[ParityLength];
        Span<byte> loc = stackalloc byte[ParityLength];

        lambda.Clear();
        lambda[0] = 1;
        for (var i = 0; i <= ParityLength; i++)
            b[i] = IndexOf[lambda[i]];

        var r = 0;
        var el = 0;
        while (++r <= ParityLength)
        {
            byte discrR = 0;
            for (var i = 0; i < r; i++)
            {
                if (lambda[i] != 0 && s[r - i - 1] != A0)
                    discrR ^= AlphaTo[Mod255(IndexOf[lambda[i]] + s[r - i - 1])];
            }

            discrR = IndexOf[discrR];
            if (discrR == A0)
            {
                for (var i = ParityLength; i > 0; i--)
                    b[i] = b[i - 1];
                b[0] = A0;
            }
            else
            {
                t[0] = lambda[0];
                for (var i = 0; i < ParityLength; i++)
                {
                    t[i + 1] = b[i] != A0
                        ? (byte)(lambda[i + 1] ^ AlphaTo[Mod255(discrR + b[i])])
                        : lambda[i + 1];
                }

                if (2 * el <= r - 1)
                {
                    el = r - el;
                    for (var i = 0; i <= ParityLength; i++)
                        b[i] = lambda[i] == 0 ? A0 : (byte)Mod255(IndexOf[lambda[i]] - discrR + BlockLength);
                }
                else
                {
                    for (var i = ParityLength; i > 0; i--)
                        b[i] = b[i - 1];
                    b[0] = A0;
                }

                t.CopyTo(lambda);
            }
        }

        var degLambda = 0;
        for (var i = 0; i <= ParityLength; i++)
        {
            lambda[i] = IndexOf[lambda[i]];
            if (lambda[i] != A0)
                degLambda = i;
        }

        if (degLambda == 0 || degLambda > MaxCorrectableErrors)
            return -1;

        // Chien search for roots of lambda(x).
        for (var i = 1; i <= ParityLength; i++)
            reg[i] = lambda[i];

        var count = 0;
        for (int i = 1, k = Iprim - 1; i <= BlockLength; i++, k = Mod255(k + Iprim))
        {
            byte q = 1;
            for (var j = degLambda; j > 0; j--)
            {
                if (reg[j] != A0)
                {
                    reg[j] = (byte)Mod255(reg[j] + j);
                    q ^= AlphaTo[reg[j]];
                }
            }

            if (q != 0)
                continue;

            root[count] = (byte)i;
            loc[count] = (byte)k;
            if (++count == degLambda)
                break;
        }

        if (degLambda != count)
            return -1;

        // Reject if any error falls inside the implicit zero-padded prefix.
        for (var j = 0; j < count; j++)
        {
            if (loc[j] < pad)
                return -1;
        }

        // Error evaluator polynomial omega(x) = s(x) * lambda(x) mod x^NROOTS.
        var degOmega = degLambda - 1;
        for (var i = 0; i <= degOmega; i++)
        {
            byte tmp = 0;
            for (var j = i; j >= 0; j--)
            {
                if (s[i - j] != A0 && lambda[j] != A0)
                    tmp ^= AlphaTo[Mod255(s[i - j] + lambda[j])];
            }

            omega[i] = IndexOf[tmp];
        }

        // Forney's algorithm to compute error magnitudes.
        Span<byte> magnitudes = stackalloc byte[count];
        for (var j = count - 1; j >= 0; j--)
        {
            byte num1 = 0;
            for (var i = degOmega; i >= 0; i--)
            {
                if (omega[i] != A0)
                    num1 ^= AlphaTo[Mod255(omega[i] + i * root[j])];
            }

            var num2 = AlphaTo[Mod255(root[j] * (Fcr - 1) + BlockLength)];
            byte den = 0;
            for (var i = Math.Min(degLambda, ParityLength - 1) & ~1; i >= 0; i -= 2)
            {
                if (lambda[i + 1] != A0)
                    den ^= AlphaTo[Mod255(lambda[i + 1] + i * root[j])];
            }

            if (den == 0)
                return -1;

            magnitudes[j] = num1 != 0
                ? AlphaTo[Mod255(IndexOf[num1] + IndexOf[num2] + BlockLength - IndexOf[den])]
                : (byte)0;
        }

        // Apply corrections on a temporary copy first, verify syndromes are all zero, then commit.
        Span<byte> candidate = stackalloc byte[n];
        codeword.CopyTo(candidate);
        for (var j = 0; j < count; j++)
            candidate[loc[j] - pad] ^= magnitudes[j];

        for (var i = 0; i < ParityLength; i++)
        {
            var syn = candidate[0];
            var step = (Fcr + i) * Prim;
            for (var j = 1; j < n; j++)
            {
                syn = syn == 0
                    ? candidate[j]
                    : (byte)(candidate[j] ^ AlphaTo[Mod255(IndexOf[syn] + step)]);
            }

            if (syn != 0)
                return -1;
        }

        candidate.CopyTo(codeword);
        return count;
    }

    /// <summary>
    /// Encodes a CCSDS dual-basis RS(255, 223) codeword (used by CCSDS 131.0-B space telemetry frames
    /// such as AO-123 / BY70-4).
    /// </summary>
    public static void EncodeDualBasis(ReadOnlySpan<byte> dualData, Span<byte> dualParity, int pad = 0)
    {
        var dataLen = MaxDataLength - pad;
        if (dualData.Length != dataLen)
            throw new ArgumentException($"Expected {dataLen} data bytes for pad={pad}.", nameof(dualData));
        if (dualParity.Length < ParityLength)
            throw new ArgumentException($"Parity buffer must be at least {ParityLength} bytes.", nameof(dualParity));

        Span<byte> convData = stackalloc byte[dataLen];
        Span<byte> convParity = stackalloc byte[ParityLength];
        for (var i = 0; i < dataLen; i++)
            convData[i] = DualToConventional[dualData[i]];

        Encode(convData, convParity, pad);
        for (var i = 0; i < ParityLength; i++)
            dualParity[i] = ConventionalToDual[convParity[i]];
    }

    /// <summary>
    /// Decodes a CCSDS dual-basis RS(255, 223) codeword in place.
    /// Returns the number of corrected byte errors (<c>0..16</c>), or <c>-1</c> if uncorrectable.
    /// </summary>
    public static int DecodeDualBasis(Span<byte> dualCodeword, int pad = 0)
    {
        var n = BlockLength - pad;
        if (pad < 0 || pad > MaxDataLength - 1 || dualCodeword.Length != n)
            return -1;

        Span<byte> conv = stackalloc byte[n];
        for (var i = 0; i < n; i++)
            conv[i] = DualToConventional[dualCodeword[i]];

        var errors = Decode(conv, pad);
        if (errors < 0)
            return -1;

        for (var i = 0; i < n; i++)
            dualCodeword[i] = ConventionalToDual[conv[i]];

        return errors;
    }
}
