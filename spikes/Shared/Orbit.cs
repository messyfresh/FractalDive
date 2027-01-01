using System.Globalization;

readonly record struct DD(double Hi, double Lo = 0)
{
    static DD TwoSum(double a, double b)
    {
        double s = a + b, v = s - a;
        return new(s, (a - (s - v)) + (b - v));
    }

    public static DD operator +(DD a, DD b)
    {
        DD s = TwoSum(a.Hi, b.Hi);
        return TwoSum(s.Hi, s.Lo + (a.Lo + b.Lo));
    }

    public static DD operator -(DD a, DD b) => a + new DD(-b.Hi, -b.Lo);

    public static DD operator *(DD a, DD b)
    {
        double p = a.Hi * b.Hi;
        double error = Math.FusedMultiplyAdd(a.Hi, b.Hi, -p);
        return TwoSum(p, error + (a.Hi * b.Lo + a.Lo * b.Hi));
    }

    // Both integer operands for these fixed coordinates are exactly representable.
    public static DD Parse(string value)
    {
        long numerator = long.Parse(value.Replace(".", ""), CultureInfo.InvariantCulture);
        double denominator = Math.Pow(10, value.Length - value.IndexOf('.') - 1);
        double hi = numerator / denominator;
        return TwoSum(hi, Math.FusedMultiplyAdd(-hi, denominator, numerator) / denominator);
    }
}

static class View
{
    public const int Width = 1920, Height = 1080, Limit = 1500;
    public const decimal Span = 3e-12m;
    public const double SpanX = (double)Span, SpanY = SpanX * Height / Width;
    public const string Real = "-0.743643887037151", Imag = "0.131825904205330";

    public static double[] Orbit()
    {
        DD cr = DD.Parse(Real), ci = DD.Parse(Imag), r = default, i = default;
        double[] orbit = new double[2 * (Limit + 1)];
        for (int n = 1; n <= Limit; n++)
        {
            DD ri = r * i;
            (r, i) = (r * r - i * i + cr, ri + ri + ci);
            orbit[2 * n] = r.Hi;
            orbit[2 * n + 1] = i.Hi;
            DD norm = r * r + i * i;
            if (norm.Hi > 4 || (norm.Hi == 4 && norm.Lo > 0))
                return orbit[..(2 * (n + 1))];
        }
        return orbit;
    }
}
