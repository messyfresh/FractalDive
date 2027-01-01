using System.Globalization;

namespace FractalDive.Core;

/// <summary>
/// High-precision Mandelbrot reference orbits for perturbation rendering
/// (Astra review §4). The orbit is iterated in <see cref="BigFloat"/> at a
/// precision derived from the view's pixel pitch, then narrowed to double
/// "hi" parts for the GPU kernel — the same contract the Round 2 spikes
/// validated against the decimal oracle.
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
    /// Z0 = 0 and the final point is the first escaping iterate (if any),
    /// mirroring the spike layout. <paramref name="pointCount"/> is the
    /// number of orbit points (so the last valid index is pointCount - 1).
    /// </summary>
    public static double[] Compute(string centerX, string centerY,
        int maxIterations, int precisionBits, out int pointCount)
    {
        var cr = BigFloat.Parse(centerX, precisionBits);
        var ci = BigFloat.Parse(centerY, precisionBits);
        var four = BigFloat.FromInt(4, precisionBits);
        var zr = BigFloat.Zero(precisionBits);
        var zi = BigFloat.Zero(precisionBits);

        var orbit = new List<double>((maxIterations + 1) * 2) { 0.0, 0.0 };
        for (int n = 1; n <= maxIterations; n++)
        {
            var r2 = zr * zr;
            var i2 = zi * zi;
            var twoRi = zr * zi;
            twoRi = twoRi + twoRi;
            var newR = r2 - i2 + cr;
            var newI = twoRi + ci;
            zr = newR;
            zi = newI;
            orbit.Add(zr.ToDouble());
            orbit.Add(zi.ToDouble());
            var norm = zr * zr + zi * zi;
            if (norm > four) break;
        }
        pointCount = orbit.Count / 2;
        return orbit.ToArray();
    }
}
