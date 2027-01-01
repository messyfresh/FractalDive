namespace FractalDive.Core;

public static class FractalOracle
{
    public static int EscapeCount(string familyId, BigFloat cr, BigFloat ci, int cap)
    {
        ValidateFamily(familyId);
        var r = BigFloat.Zero(cr.Precision);
        var i = r;
        var four = BigFloat.FromInt(4, cr.Precision);
        for (int n = 1; n <= cap; n++)
        {
            (r, i) = Step(familyId, r, i, cr, ci);
            if (r * r + i * i > four) return n;
        }
        return cap;
    }

    internal static void ValidateFamily(string familyId)
    {
        if (familyId is not ("mandelbrot" or "tricorn" or "burningship" or "multibrot3" or "multibrot4"))
            throw new ArgumentException("Unknown fractal family.", nameof(familyId));
    }

    internal static (BigFloat, BigFloat) Step(string familyId, BigFloat r, BigFloat i,
        BigFloat cr, BigFloat ci)
    {
        var rr = r * r;
        var ii = i * i;
        switch (familyId)
        {
            case "multibrot3":
                var three = BigFloat.FromInt(3, r.Precision);
                return (rr * r - three * r * ii + cr, three * rr * i - ii * i + ci);
            case "multibrot4":
                var six = BigFloat.FromInt(6, r.Precision);
                return (rr * rr - six * rr * ii + ii * ii + cr,
                    (rr * r * i - r * (ii * i)).ScaleByPow2(2) + ci);
            default:
                var cross = (r * i).ScaleByPow2(1);
                if (familyId == "tricorn") cross = -cross;
                if (familyId == "burningship") cross = cross.Abs();
                return (rr - ii + cr, cross + ci);
        }
    }

    public static (BigFloat Cr, BigFloat Ci) PixelParameter(
        string centerX, string centerY, string horizontalSpan,
        int x, int y, int width, int height, int precisionBits,
        string? familyId = null)
    {
        var span = BigFloat.Parse(horizontalSpan, precisionBits);
        // Both axes have pitch span/width. Divide only after applying the half-pixel offset.
        BigFloat Offset(int twicePixels) => span * BigFloat.FromInt(twicePixels, precisionBits)
            / BigFloat.FromInt(width, precisionBits).ScaleByPow2(1);
        int yOffset = familyId == "burningship" ? 2 * y + 1 - height : height - 2 * y - 1;
        return (BigFloat.Parse(centerX, precisionBits) + Offset(2 * x + 1 - width),
                BigFloat.Parse(centerY, precisionBits) + Offset(yOffset));
    }

    public static int EscapeCountForPixel(string familyId,
        string centerX, string centerY, string horizontalSpan,
        int x, int y, int width, int height, int cap, int precisionBits)
    {
        var (cr, ci) = PixelParameter(centerX, centerY, horizontalSpan, x, y, width, height,
            precisionBits, familyId);
        return EscapeCount(familyId, cr, ci, cap);
    }
}
