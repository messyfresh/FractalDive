using System.Globalization;
using System.Numerics;

namespace FractalDive.Core;

/// <summary>
/// Arbitrary-precision binary floating point: value = Sign * Mantissa * 2^Exp,
/// with the mantissa normalized to exactly <see cref="Precision"/> bits (top
/// bit set) unless the value is zero. Built for reference-orbit computation,
/// where neither double (53 bits) nor decimal (~96 bits) has enough digits
/// once a view's pixel pitch drops below ~10^-28 (Astra review §4).
/// Operations round the exact result back to the operands' precision
/// (round-to-nearest on magnitude). All operands in one computation are
/// expected to share a precision; the left operand's precision wins.
/// </summary>
public readonly struct BigFloat : IComparable<BigFloat>
{
    public int Sign { get; }              // -1, 0, +1
    public BigInteger Mantissa { get; }   // >= 0; bit length == Precision unless zero
    public int Exp { get; }               // value = Sign * Mantissa * 2^Exp
    public int Precision { get; }

    private BigFloat(int sign, BigInteger mantissa, int exp, int precision)
    {
        Sign = sign;
        Mantissa = mantissa;
        Exp = exp;
        Precision = precision;
    }

    public static BigFloat Zero(int precision) => new(0, BigInteger.Zero, 0, precision);
    public bool IsZero => Sign == 0;

    private static int BitLength(BigInteger v) => v.IsZero ? 0 : (int)v.GetBitLength();

    private static (BigInteger Mantissa, int Exp) Normalize(BigInteger mantissa, int exp, int precision)
    {
        if (mantissa.IsZero) return (BigInteger.Zero, 0);
        int bl = BitLength(mantissa);
        if (bl > precision)
        {
            int drop = bl - precision;
            BigInteger keep = mantissa >> drop;
            BigInteger rem = mantissa - (keep << drop);
            BigInteger half = BigInteger.One << (drop - 1);
            if (rem >= half)
            {
                keep++;
                if (BitLength(keep) > precision) { keep >>= 1; drop++; }
            }
            return (keep, exp + drop);
        }
        if (bl < precision)
        {
            int shift = precision - bl;
            return (mantissa << shift, exp - shift);
        }
        return (mantissa, exp);
    }

    private static BigFloat Make(int sign, BigInteger mantissaMagnitude, int exp, int precision)
    {
        if (sign == 0 || mantissaMagnitude.IsZero) return Zero(precision);
        var (m, e) = Normalize(mantissaMagnitude, exp, precision);
        return new BigFloat(sign, m, e, precision);
    }

    /// <summary>Parse an invariant-culture decimal string (optional exponent) exactly, then round to <paramref name="precision"/> bits.</summary>
    public static BigFloat Parse(string text, int precision)
    {
        text = text.Trim();
        int sign = 1;
        if (text.StartsWith('-')) { sign = -1; text = text[1..]; }
        else if (text.StartsWith('+')) { text = text[1..]; }

        int exp10 = 0;
        int eIdx = text.IndexOfAny(['e', 'E']);
        if (eIdx >= 0)
        {
            exp10 = int.Parse(text[(eIdx + 1)..], CultureInfo.InvariantCulture);
            text = text[..eIdx];
        }
        int dot = text.IndexOf('.');
        string digits;
        int frac = 0;
        if (dot >= 0)
        {
            digits = text.Remove(dot, 1);
            frac = text.Length - dot - 1;
        }
        else digits = text;
        digits = digits.TrimStart('0');
        if (digits.Length == 0) return Zero(precision);

        BigInteger d = BigInteger.Parse(digits, CultureInfo.InvariantCulture);
        int k = exp10 - frac; // value = d * 10^k
        BigInteger num, den;
        if (k >= 0) { num = d * BigInteger.Pow(10, k); den = BigInteger.One; }
        else { num = d; den = BigInteger.Pow(10, -k); }

        // Scale so the quotient carries ~precision+2 bits, divide with
        // rounding, then let Make() do the final normalization.
        int shift = precision - (BitLength(num) - BitLength(den)) + 2;
        BigInteger n2, d2;
        int e;
        if (shift >= 0) { n2 = num << shift; d2 = den; e = -shift; }
        else { n2 = num; d2 = den << (-shift); e = -shift; }
        BigInteger q = BigInteger.DivRem(n2, d2, out BigInteger rem);
        if (rem + rem >= d2) q++;
        return Make(sign, q, e, precision);
    }

    public static BigFloat FromInt(int value, int precision) =>
        value == 0 ? Zero(precision) : Make(Math.Sign(value), BigInteger.Abs(value), 0, precision);

    public static BigFloat operator +(BigFloat a, BigFloat b)
    {
        if (a.IsZero) return b;
        if (b.IsZero) return a;
        int p = a.Precision;
        int e = Math.Min(a.Exp, b.Exp);
        BigInteger ma = a.Mantissa << (a.Exp - e);
        BigInteger mb = b.Mantissa << (b.Exp - e);
        BigInteger sum = a.Sign * ma + b.Sign * mb;
        if (sum.IsZero) return Zero(p);
        return Make(sum.Sign, BigInteger.Abs(sum), e, p);
    }

    public static BigFloat operator -(BigFloat a) =>
        a.IsZero ? a : new BigFloat(-a.Sign, a.Mantissa, a.Exp, a.Precision);

    public static BigFloat operator -(BigFloat a, BigFloat b) => a + (-b);

    public static BigFloat operator *(BigFloat a, BigFloat b)
    {
        if (a.IsZero || b.IsZero) return Zero(a.Precision);
        return Make(a.Sign * b.Sign, a.Mantissa * b.Mantissa, a.Exp + b.Exp, a.Precision);
    }

    public int CompareTo(BigFloat other)
    {
        if (Sign != other.Sign) return Sign.CompareTo(other.Sign);
        if (IsZero) return 0;
        // Same sign, both normalized to (possibly different) precisions:
        // magnitude is ordered first by Exp + bitlength(mantissa).
        int magA = Exp + BitLength(Mantissa);
        int magB = other.Exp + BitLength(other.Mantissa);
        int cmp;
        if (magA != magB) cmp = magA.CompareTo(magB);
        else
        {
            // Align mantissas to the smaller exponent and compare exactly.
            int e = Math.Min(Exp, other.Exp);
            BigInteger ma = Mantissa << (Exp - e);
            BigInteger mb = other.Mantissa << (other.Exp - e);
            cmp = ma.CompareTo(mb);
        }
        return Sign > 0 ? cmp : -cmp;
    }

    public static bool operator >(BigFloat a, BigFloat b) => a.CompareTo(b) > 0;
    public static bool operator <(BigFloat a, BigFloat b) => a.CompareTo(b) < 0;
    public static bool operator >=(BigFloat a, BigFloat b) => a.CompareTo(b) >= 0;
    public static bool operator <=(BigFloat a, BigFloat b) => a.CompareTo(b) <= 0;

    /// <summary>Nearest double to this value (round-to-nearest on the top 53 bits).</summary>
    public double ToDouble()
    {
        if (IsZero) return 0.0;
        int drop = Math.Max(0, BitLength(Mantissa) - 53);
        BigInteger top = Mantissa >> drop;
        if (drop > 0)
        {
            BigInteger rem = Mantissa - (top << drop);
            if (rem >= (BigInteger.One << (drop - 1)))
            {
                top++;
                if (BitLength(top) > 53) { top >>= 1; drop++; }
            }
        }
        double m = (double)top; // exact: <= 2^53
        return Sign * Math.ScaleB(m, Exp + drop);
    }

    public static BigFloat FromDouble(double value, int precision)
    {
        if (!double.IsFinite(value)) throw new ArgumentOutOfRangeException(nameof(value));
        if (value == 0) return Zero(precision);
        long bits = BitConverter.DoubleToInt64Bits(value);
        int exponent = (int)((bits >> 52) & 2047);
        long fraction = bits & ((1L << 52) - 1);
        if (exponent != 0) fraction |= 1L << 52;
        return Make(bits < 0 ? -1 : 1, fraction, Math.Max(1, exponent) - 1075, precision);
    }

    public (double Hi, double Lo) ToDoubleDouble()
    {
        double hi = ToDouble();
        return (hi, (this - FromDouble(hi, Precision)).ToDouble());
    }

    public BigFloat Abs() => Sign < 0 ? -this : this;

    public BigFloat ScaleByPow2(int k) =>
        IsZero ? this : new(Sign, Mantissa, Exp + k, Precision);

    public static BigFloat operator /(BigFloat a, BigFloat b)
    {
        if (b.IsZero) throw new DivideByZeroException();
        if (a.IsZero) return Zero(a.Precision);
        // Choose a shift giving exactly Precision bits before rounding.
        int shift = b.Precision - 1;
        BigInteger numerator = a.Mantissa << shift;
        if (numerator < (b.Mantissa << (a.Precision - 1)))
        {
            numerator <<= 1;
            shift++;
        }
        BigInteger q = BigInteger.DivRem(numerator, b.Mantissa, out var rem);
        if (rem + rem >= b.Mantissa) q++;
        return Make(a.Sign * b.Sign, q, a.Exp - b.Exp - shift, a.Precision);
    }

    private double NormalizedMagnitude() =>
        Math.ScaleB((double)(Mantissa >> (Precision - 53)), -52);

    public double Log2Approx() => IsZero ? double.NegativeInfinity :
        Exp + Precision - 1 + Math.Log2(NormalizedMagnitude());

    public (float Mantissa, int Exponent) ToFloatDecomposed()
    {
        if (IsZero) return (0, 0);
        float m = (float)NormalizedMagnitude();
        int e = Exp + Precision - 1;
        return m == 2 ? (Sign, e + 1) : (Sign * m, e);
    }

    public string ToCanonicalString() =>
        ToDecimalString((int)Math.Ceiling(Precision * Math.Log10(2)) + 2);

    public string ToDecimalString(int significantDigits)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(significantDigits);
        if (IsZero) return "0";
        var invariant = CultureInfo.InvariantCulture;
        BigInteger integer = Exp >= 0 ? Mantissa << Exp : Mantissa * BigInteger.Pow(5, -Exp);
        string digits = integer.ToString(invariant);
        int exp10 = digits.Length - 1 + Math.Min(Exp, 0);
        if (digits.Length > significantDigits)
        {
            bool up = digits[significantDigits] >= '5';
            digits = digits[..significantDigits];
            if (up)
            {
                digits = (BigInteger.Parse(digits, invariant) + 1).ToString(invariant);
                if (digits.Length > significantDigits) exp10++;
            }
        }
        digits = digits.TrimEnd('0');
        string sign = Sign < 0 ? "-" : "";
        if (exp10 is < -6 or > 21)
        {
            string fraction = digits.Length > 1 ? digits[1..] : "0";
            return $"{sign}{digits[0]}.{fraction}e{exp10.ToString("+0;-0", invariant)}";
        }
        if (exp10 < 0) return sign + "0." + new string('0', -1 - exp10) + digits;
        int point = exp10 + 1;
        return sign + (point >= digits.Length ? digits.PadRight(point, '0') : digits.Insert(point, "."));
    }

    public override string ToString() => ToDouble().ToString("R", CultureInfo.InvariantCulture);
}
