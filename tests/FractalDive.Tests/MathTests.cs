using System.Globalization;
using FractalDive.Core;

namespace FractalDive.Tests;

/// <summary>
/// Round 3 math tests: BigFloat vs decimal/double, reference orbit vs a
/// decimal iteration, frame-transform mapping property, iteration policy.
/// </summary>
public class MathTests
{
    [Theory]
    [InlineData("-0.743643887037151")]
    [InlineData("0.131825904205330")]
    [InlineData("3")]
    [InlineData("-2.5")]
    [InlineData("0.000000003")]
    [InlineData("123456.7890123456789")]
    public void BigFloat_Parse_ToDouble_MatchesDoubleParse(string text)
    {
        var bf = BigFloat.Parse(text, 256);
        double expected = double.Parse(text, CultureInfo.InvariantCulture);
        double actual = bf.ToDouble();
        double rel = Math.Abs(actual - expected) / Math.Max(1.0, Math.Abs(expected));
        Assert.True(rel < 1e-15, $"{text}: BigFloat {actual:R} vs double {expected:R}");
    }

    [Fact]
    public void BigFloat_Arithmetic_StaysConsistent()
    {
        var a = BigFloat.Parse("1.234567890123456789", 256);
        var b = BigFloat.Parse("9.876543210987654321", 256);
        // (a + b) - b == a, and (a * b) / b == a in exact arithmetic; with
        // 256-bit rounding the double projections must agree tightly.
        var sumBack = (a + b) - b;
        Assert.True(Math.Abs(sumBack.ToDouble() - a.ToDouble()) < 1e-15);
        var prod = a * b;
        Assert.True(Math.Abs(prod.ToDouble() - a.ToDouble() * b.ToDouble()) < 1e-13);
        Assert.True(BigFloat.Parse("2", 128) > BigFloat.Parse("1.9999999999999999999", 128));
        Assert.True(BigFloat.Parse("-3", 128) < BigFloat.Parse("0.0001", 128));
        Assert.Equal(0.0, BigFloat.Zero(128).ToDouble());
    }

    [Fact]
    public void BigFloat_HighPrecision_BeatsDouble()
    {
        // 1 + 2^-100 must not collapse to 1 at 256 bits (it does in double).
        var tiny = BigFloat.Parse("0." + new string('0', 29) + "7881299347898367646537", 256); // ~2^-100
        var one = BigFloat.FromInt(1, 256);
        var sum = one + tiny;
        Assert.True(sum > one);
        Assert.True((sum - one).ToDouble() > 0.0);
    }

    [Fact]
    public void ReferenceOrbit_FirstPoints_MatchDecimalIteration()
    {
        const string cx = "-0.743643887037151";
        const string cy = "0.131825904205330";
        double[] orbit = ReferenceOrbit.Compute(cx, cy, 60, 256, out int points);
        Assert.True(points >= 41, $"orbit too short: {points}");

        decimal cr = decimal.Parse(cx, CultureInfo.InvariantCulture);
        decimal ci = decimal.Parse(cy, CultureInfo.InvariantCulture);
        decimal zr = 0, zi = 0;
        for (int n = 1; n <= 40; n++)
        {
            (zr, zi) = (zr * zr - zi * zi + cr, 2 * zr * zi + ci);
            double er = orbit[2 * n], ei = orbit[2 * n + 1];
            Assert.True(Math.Abs(er - (double)zr) < 1e-12,
                $"n={n} re: orbit {er:R} vs decimal {(double)zr:R}");
            Assert.True(Math.Abs(ei - (double)zi) < 1e-12,
                $"n={n} im: orbit {ei:R} vs decimal {(double)zi:R}");
        }
    }

    [Fact]
    public void PrecisionBits_GrowsWithDepth()
    {
        int shallow = ReferenceOrbit.PrecisionBitsForSpan("3.5", 1920);
        int deep = ReferenceOrbit.PrecisionBitsForSpan("0.000000003", 1920);
        int deepest = ReferenceOrbit.PrecisionBitsForSpan(
            "0." + new string('0', 99) + "1", 1920);
        // The 160-bit floor covers everything down to ~1e-15 pitch; beyond
        // that the pitch term takes over (span 1e-100 -> ~424 bits).
        Assert.Equal(160, shallow);
        Assert.Equal(160, deep);
        Assert.True(deepest > deep);
        Assert.True(deepest is >= 400 and <= 440);
    }

    [Fact]
    public void FrameTransform_MapsDisplayedPixelToCurrentPixel()
    {
        // Property test: for arbitrary displayed/current cameras, the
        // transform must map the displayed-frame pixel of any complex point
        // onto that point's current-view pixel.
        var cases = new[]
        {
            // (dispX, dispY, dispSpan, curX, curY, curSpan)
            (-0.5m, 0m, 3.5m, -0.5m, 0m, 1.75m),          // 2x center zoom
            (-0.5m, 0m, 3.5m, -0.75m, 0.2m, 0.875m),      // zoom + pan
            (-0.743643887037151m, 0.131825904205330m, 0.000003m,
             -0.743643887037151m, 0.131825904205330m, 0.000001m), // deep zoom
            (-0.5m, 0m, 1.0m, -0.5m, 0m, 3.5m),           // zoom out
        };
        const int w = 1920, h = 1080;
        var rng = new Random(42);
        foreach (var (dx, dy, ds, cx, cy, cs) in cases)
        {
            var (scale, tx, ty) = FrameTransform.Compute(dx, dy, ds, cx, cy, cs, w, h);
            for (int i = 0; i < 25; i++)
            {
                double px = rng.NextDouble() * w, py = rng.NextDouble() * h;
                var (zx, zy) = CameraMath.PixelToComplex(cx, cy, cs, w, h, px, py);
                // Where does that complex point sit in the displayed frame?
                decimal dispSpanY = ds * h / w;
                double qx = (double)((zx - dx) / ds + 0.5m) * w - 0.5;
                double qy = (double)(0.5m - (zy - dy) / dispSpanY) * h - 0.5;
                double mappedX = scale * qx + tx;
                double mappedY = scale * qy + ty;
                Assert.True(Math.Abs(mappedX - px) < 1e-6,
                    $"case span {ds}->{cs}: x {mappedX} vs {px}");
                Assert.True(Math.Abs(mappedY - py) < 1e-6,
                    $"case span {ds}->{cs}: y {mappedY} vs {py}");
            }
        }
    }

    [Fact]
    public void IterationPolicy_MatchesDocumentedFormula()
    {
        Assert.Equal(256, IterationPolicy.CapForZoom(1.0));
        Assert.Equal(256, IterationPolicy.CapForZoom(0.5));
        Assert.Equal(1696, IterationPolicy.CapForZoom(1e12));
        Assert.Equal(20000, IterationPolicy.CapForZoom(1e200));
        Assert.True(IterationPolicy.CapForZoom(1e6) > IterationPolicy.CapForZoom(1e3));
    }
}
