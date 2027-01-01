using FractalDive.Core;

namespace FractalDive.Tests;

public class BigFloatDecimalTests
{
    [Theory]
    [InlineData("-0.743643887037151")]
    [InlineData("3.5")]
    [InlineData("3.5e-100")]
    [InlineData("-2")]
    [InlineData("0.0000035")]
    [InlineData("1.23456789012345678901234567890123456789012345678901234567890123456789012345678901234567890123456789012345678901234567890123456789012345678901234567891")]
    public void CanonicalRoundTrip(string text)
    {
        var a = BigFloat.Parse(text, 700);
        Assert.Equal(0, a.CompareTo(BigFloat.Parse(a.ToCanonicalString(), 700)));
    }

    [Theory]
    [InlineData("999.5", 3, "1000")]
    [InlineData("-1.25", 2, "-1.3")]
    [InlineData("1e-6", 3, "0.000001")]
    [InlineData("1e-7", 3, "1.0e-7")]
    [InlineData("1e21", 3, "1000000000000000000000")]
    [InlineData("1e22", 3, "1.0e+22")]
    public void DecimalRounding(string text, int digits, string expected) =>
        Assert.Equal(expected, BigFloat.Parse(text, 128).ToDecimalString(digits));

    [Fact]
    public void BinaryConversions()
    {
        foreach (double d in new[] { Math.PI, -double.Epsilon, double.MaxValue, 0.0 })
            Assert.Equal(d, BigFloat.FromDouble(d, 128).ToDouble());
        var (hi, lo) = BigFloat.Parse("0.743643887037151", 256).ToDoubleDouble();
        Assert.InRange(Math.Abs(lo), double.Epsilon, Math.ScaleB(Math.Abs(hi), -52));
        var tiny = BigFloat.FromInt(-3, 128).Abs().ScaleByPow2(-1500);
        Assert.Equal((1.5f, -1499), tiny.ToFloatDecomposed());
        Assert.Equal(Math.Log2(3) - 1500, tiny.Log2Approx());
        Assert.Equal(double.NegativeInfinity, BigFloat.Zero(128).Log2Approx());
        Assert.Equal("0.33333333", (BigFloat.FromInt(1, 128) / BigFloat.FromInt(3, 128)).ToDecimalString(8));
        Assert.Throws<DivideByZeroException>(() => tiny / BigFloat.Zero(128));
    }

    [Fact]
    public void StrictEscapeAtMinusTwo()
    {
        var c = BigFloat.Parse("-2", 512);
        var step = BigFloat.Parse("1e-103", 512);
        var zero = BigFloat.Zero(512);
        Assert.Equal(1, FractalOracle.EscapeCount("mandelbrot", c - step, zero, 500));
        Assert.Equal(500, FractalOracle.EscapeCount("mandelbrot", c + step, zero, 500));
    }
}

public class DdOrbitTests
{
    [Fact]
    public void HighPartsMatchOriginalOrbit()
    {
        var req = DdRendererTests.Seahorse;
        var hi = ReferenceOrbit.Compute(req.CenterX, req.CenterY, 300, 256, out int count);
        var dd = ReferenceOrbit.ComputeDd("mandelbrot", req.CenterX, req.CenterY, 300, 256, out int ddCount);
        Assert.Equal(count, ddCount);
        Assert.Equal(count * 4, dd.Length);
        for (int j = 0; j < hi.Length; j++)
        {
            Assert.Equal(hi[j], dd[2 * j]);
            Assert.True(Math.Abs(dd[2 * j + 1]) < 1e-9);
        }
    }

    [Theory]
    [InlineData("tricorn", 1, -1)]
    [InlineData("multibrot3", -1, 3)]
    [InlineData("multibrot4", -3, 1)]
    public void FamilySecondIterate(string family, double real, double imaginary)
    {
        var dd = ReferenceOrbit.ComputeDd(family, "1", "1", 10, 160, out int count);
        Assert.Equal(real, dd[8]);
        Assert.Equal(imaginary, dd[10]);
        // Round 9: the reference orbit no longer stops at the first
        // |Z| > 2 iterate — it runs to the reference bailout |Z| > 1000
        // (see ReferenceOrbit.ComputeOrbit). The old counts (4 for
        // tricorn, 3 for the multibrots) encoded the stop-at-escape
        // behavior whose weak-escape shell caused false-interior pixels;
        // the second-iterate values above are the actual subject of this
        // test and are unchanged. New contract: the orbit runs PAST the
        // old stopping point and ends either at the iteration cap or
        // with a last point beyond the reference bailout.
        int oldCount = family == "tricorn" ? 4 : 3;
        Assert.True(count > oldCount,
            $"{family}: orbit count {count} should exceed the pre-Round-9 count {oldCount}");
        if (count <= 10)
        {
            double re = dd[4 * (count - 1)], im = dd[4 * (count - 1) + 2];
            double absLast = Math.Sqrt(re * re + im * im);
            Assert.True(absLast > 1000.0,
                $"{family}: last orbit point |Z| = {absLast:G4}, expected > 1000");
        }
    }

    [Fact]
    public void FamilySupport()
    {
        var one = BigFloat.FromInt(1, 128);
        Assert.Equal(2, FractalOracle.EscapeCount("burningship", -one, one, 10));
        Assert.Throws<ArgumentException>(() => FractalOracle.EscapeCount("unknown", one, one, 10));
        // Round 12: Burning Ship gained fold-aware perturbation, so ComputeDd
        // no longer throws for it — the orbit is computed like every family's
        // (this assertion previously pinned the Round 4 direct-only contract).
        var bsOrbit = ReferenceOrbit.ComputeDd("burningship", "0", "0", 10, 128, out int bsCount);
        Assert.True(bsCount >= 1 && bsOrbit.Length == bsCount * 4);
    }
}
