using System.Globalization;

namespace FractalDive.Core;

/// <summary>
/// High-precision family orbits for perturbation rendering.
/// </summary>
public static class ReferenceOrbit
{
    /// <summary>
    /// Precision heuristic: enough bits to resolve one pixel pitch plus an
    /// 80-bit engineering margin, clamped to [160, 4096]. At span 3e-12 /
    /// width 1920 this gives 160 bits; at span ~1e-100 it gives ~424 bits,
    /// in line with Astra's cameraBits estimate (~408 + margin).
    /// </summary>
    public static int PrecisionBitsForSpan(string horizontalSpan, int width)
    {
        double span = double.TryParse(horizontalSpan, NumberStyles.Float,
            CultureInfo.InvariantCulture, out double s) ? s : 0.0;
        double pitch = span / Math.Max(1, width);
        int bits;
        if (pitch > 0)
            bits = (int)Math.Ceiling(Math.Log2(1.0 / pitch)) + 80;
        else
            bits = 1024; // span underflows double: extremely deep, be generous
        return Math.Clamp(bits, 160, 4096);
    }

    /// <summary>
    /// Iterate Z = Z^2 + C from Z = 0 at the given center, in BigFloat.
    /// Returns interleaved doubles [re0, im0, re1, im1, ...] where index 0 is
    /// Z0 = 0 and the final point is the first iterate past the REFERENCE
    /// bailout (if any), mirroring the spike layout. <paramref name="pointCount"/>
    /// is the number of orbit points (so the last valid index is pointCount - 1).
    /// </summary>
    public static double[] Compute(string centerX, string centerY,
        int maxIterations, int precisionBits, out int pointCount)
    {
        return ComputeFamily("mandelbrot", centerX, centerY, maxIterations, precisionBits, out pointCount);
    }

    /// <summary>Family reference orbit with two doubles per point [re, im].</summary>
    public static double[] ComputeFamily(string familyId, string centerX, string centerY,
        int maxIterations, int precisionBits, out int pointCount)
    {
        FractalOracle.ValidateFamily(familyId);
        return ComputeOrbit(familyId, centerX, centerY, maxIterations, precisionBits, false, out pointCount);
    }

    public static double[] ComputeDd(string familyId, string centerX, string centerY,
        int maxIterations, int precisionBits, out int pointCount)
    {
        FractalOracle.ValidateFamily(familyId);
        return ComputeOrbit(familyId, centerX, centerY, maxIterations, precisionBits, true, out pointCount);
    }

    private static double[] ComputeOrbit(string familyId, string centerX, string centerY,
        int maxIterations, int precisionBits, bool dd, out int pointCount)
    {
        var cr = BigFloat.Parse(centerX, precisionBits);
        var ci = BigFloat.Parse(centerY, precisionBits);
        // Reference bailout is |Z| > 1000 (|Z|^2 > 10^6), NOT the pixel
        // bailout |Z| > 2. A reference that escapes weakly — |Z| barely
        // over 2 — strands a shell of pixels: they outlive the orbit
        // without ever satisfying the Heiland-Allen rebase condition, the
        // kernels exhaust the orbit and report them as interior (Round 9
        // diagnosis: 549/3600 samples false-interior in one view, every
        // one with an oracle count above the orbit length, reference
        // escaping at |Z| = 2.09). Carried to |Z| > 1000, the reference's
        // escape step hands a bounded pixel a delta of ~1000 magnitude,
        // the rebase always fires, and the pixel keeps iterating on its
        // own orbit. Pixel escape counts are unaffected: each pixel's own
        // |z|^2 > 4 test is unchanged, and a non-escaping reference still
        // runs to maxIterations exactly as before.
        var bailoutSquared = BigFloat.FromInt(1_000_000, precisionBits);
        var r = BigFloat.Zero(precisionBits);
        var i = r;
        int stride = dd ? 4 : 2;
        var orbit = new List<double>((maxIterations + 1) * stride);
        void Append(BigFloat value)
        {
            if (dd)
            {
                var (hi, lo) = value.ToDoubleDouble();
                orbit.Add(hi);
                orbit.Add(lo);
            }
            else orbit.Add(value.ToDouble());
        }

        for (int n = 0; n <= maxIterations; n++)
        {
            if (n > 0) (r, i) = FractalOracle.Step(familyId, r, i, cr, ci);
            Append(r);
            Append(i);
            if (r * r + i * i > bailoutSquared) break;
        }
        pointCount = orbit.Count / stride;
        return orbit.ToArray();
    }
}
