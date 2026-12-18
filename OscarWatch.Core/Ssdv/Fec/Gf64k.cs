namespace OscarWatch.Core.Ssdv.Fec;

/// <summary>
/// Finite field <c>GF(2^16)</c> arithmetic matching <c>daniestevez/ssdv-fec</c>:
/// constructed as the quadratic extension <c>GF(2^8)[y] / (y^2 + x^3*y + 1)</c> over
/// <c>GF(2^8) = GF(2)[x] / (x^8 + x^4 + x^3 + x^2 + 1)</c> (<c>0x11D</c>).
/// Encodes <c>(hi, lo)</c> as <c>(hi &lt;&lt; 8) | lo</c>.
/// </summary>
public readonly struct Gf64k : IEquatable<Gf64k>
{
    private const int Gf256Poly = 0x11D;
    private const byte PolyXCoeff = 1 << 3; // x^3 = 8

    private static readonly byte[] Exp256 = new byte[256];
    private static readonly byte[] Log256 = new byte[256];

    static Gf64k()
    {
        var x = 1;
        for (var i = 0; i < 255; i++)
        {
            Exp256[i] = (byte)x;
            Log256[x] = (byte)i;
            x <<= 1;
            if ((x & 0x100) != 0)
                x ^= Gf256Poly;
        }
    }

    public byte Hi { get; }
    public byte Lo { get; }

    public Gf64k(byte hi, byte lo)
    {
        Hi = hi;
        Lo = lo;
    }

    public Gf64k(ushort value)
    {
        Hi = (byte)(value >> 8);
        Lo = (byte)(value & 0xFF);
    }

    public ushort Value => (ushort)((Hi << 8) | Lo);

    public static Gf64k Zero => new(0, 0);
    public static Gf64k One => new(0, 1);

    public static Gf64k operator +(Gf64k a, Gf64k b) => new((byte)(a.Hi ^ b.Hi), (byte)(a.Lo ^ b.Lo));

    public static Gf64k operator -(Gf64k a, Gf64k b) => a + b;

    public static Gf64k operator *(Gf64k a, Gf64k b)
    {
        var overflow = Mul256(a.Hi, b.Hi);
        var hi = (byte)(Mul256(a.Hi, b.Lo) ^ Mul256(a.Lo, b.Hi) ^ Mul256(PolyXCoeff, overflow));
        var lo = (byte)(Mul256(a.Lo, b.Lo) ^ overflow);
        return new Gf64k(hi, lo);
    }

    public static Gf64k operator /(Gf64k a, Gf64k b)
    {
        if (b.Hi == 0 && b.Lo == 0)
            throw new DivideByZeroException("Division by zero in GF(2^16).");

        // Cramer's rule inverse in GF(2^8)[y] / (y^2 + x^3*y + 1).
        var discr = (byte)(Mul256(b.Lo, b.Lo) ^ Mul256(PolyXCoeff, Mul256(b.Hi, b.Lo)) ^ Mul256(b.Hi, b.Hi));
        var hiNum = (byte)(Mul256(a.Hi, b.Lo) ^ Mul256(a.Lo, b.Hi));
        var loNum = (byte)(Mul256(a.Lo, (byte)(b.Lo ^ Mul256(PolyXCoeff, b.Hi))) ^ Mul256(a.Hi, b.Hi));
        return new Gf64k(Div256(hiNum, discr), Div256(loNum, discr));
    }

    public static bool operator ==(Gf64k left, Gf64k right) => left.Equals(right);
    public static bool operator !=(Gf64k left, Gf64k right) => !left.Equals(right);

    public bool Equals(Gf64k other) => Hi == other.Hi && Lo == other.Lo;
    public override bool Equals(object? obj) => obj is Gf64k other && Equals(other);
    public override int GetHashCode() => Value.GetHashCode();
    public override string ToString() => $"0x{Value:X4}";

    internal static byte Mul256(byte a, byte b)
    {
        if (a == 0 || b == 0)
            return 0;
        var sum = Log256[a] + Log256[b];
        if (sum >= 255)
            sum -= 255;
        return Exp256[sum];
    }

    internal static byte Div256(byte a, byte b)
    {
        if (b == 0)
            throw new DivideByZeroException("Division by zero in GF(2^8).");
        if (a == 0)
            return 0;
        var diff = 255 + Log256[a] - Log256[b];
        if (diff >= 255)
            diff -= 255;
        return Exp256[diff];
    }
}
