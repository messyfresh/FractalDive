using FractalDive.Core;

namespace FractalDive.Tests;

/// <summary>
/// Round 4 family validators (Astra-style): GPU family kernels checked
/// against the arbitrary-precision CPU oracle. Burning Ship ships
/// direct-only; Tricorn / Multibrot z^3 / z^4 must pass with their
/// perturbation kernels at span 1e-9 (their validated floor region).
///
/// Deep-check locations are found by BISECTION on the capped escape-time
/// function itself: from an interior anchor toward a fast-escaping
/// exterior pixel of the default framing, bisect (interior := count
/// reaches the deep cap) until the bracket is ~1e-16 wide. The result is
/// a point on the boundary of the capped function — exterior samples
/// near it escape within the cap by construction, so the check exercises
/// real escapes, not an all-interior view. Candidates are validated with
/// the oracle before the GPU render runs.
/// </summary>
[Collection("GpuTests")]
public class FamilySmokeTests
{
    private static (string X, string Y) FindDeepBoundaryCenter(FractalDef def)
    {
        const int w = 48, h = 27, scanCap = 256;
        int bits = ReferenceOrbit.PrecisionBitsForSpan(def.DefaultSpan, w) + 128;
        var counts = new int[w * h];
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
            counts[y * w + x] = FractalOracle.EscapeCountForPixel(def.Id,
                def.DefaultCenterX, def.DefaultCenterY, def.DefaultSpan,
                x, y, w, h, scanCap, bits);

        var exterior = new List<(int X, int Y, int Count)>();
        (int X, int Y) anchor = (w / 2, h / 2);
        int anchorDist = int.MaxValue;
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            if (counts[y * w + x] < scanCap)
                exterior.Add((x, y, counts[y * w + x]));
            else
            {
                int d = (x - w / 2) * (x - w / 2) + (y - h / 2) * (y - h / 2);
                if (d < anchorDist) { anchorDist = d; anchor = (x, y); }
            }
        }
        Assert.True(exterior.Count > 0, "default framing has no exterior pixels");
        exterior.Sort((p, q) => p.Count.CompareTo(q.Count));

        var (ax, ay) = FractalOracle.PixelParameter(def.DefaultCenterX,
            def.DefaultCenterY, def.DefaultSpan, anchor.X, anchor.Y, w, h, bits, def.Id);
        const int deepCap = 1401; // IterationPolicy cap at span 1e-9
        int deepBits = ReferenceOrbit.PrecisionBitsForSpan("1e-9", 96) + 128;

        foreach (var ext in exterior.Take(6))
        {
            var (bx, by) = FractalOracle.PixelParameter(def.DefaultCenterX,
                def.DefaultCenterY, def.DefaultSpan, ext.X, ext.Y, w, h, bits, def.Id);
            var lo = (X: ax, Y: ay);
            var hi = (X: bx, Y: by);
            for (int it = 0; it < 48; it++)
            {
                var mx = (lo.X + hi.X).ScaleByPow2(-1);
                var my = (lo.Y + hi.Y).ScaleByPow2(-1);
                int c = FractalOracle.EscapeCount(def.Id, mx, my, deepCap);
                if (c >= deepCap) lo = (mx, my); else hi = (mx, my);
            }
            string cx = hi.X.ToDecimalString(40), cy = hi.Y.ToDecimalString(40);
            int escaped = 0;
            for (int i = 0; i < 25; i++)
            {
                int x = (i % 5) * 23, y = (i / 5) * 13;
                int e = FractalOracle.EscapeCountForPixel(def.Id, cx, cy, "1e-9",
                    x, y, 96, 54, deepCap, deepBits);
                if (e < deepCap) escaped++;
            }
            if (escaped >= 3) return (cx, cy);
        }
        throw new InvalidOperationException(
            "No deep boundary candidate validated for " + def.Id);
    }

    [Theory]
    [InlineData("tricorn")]
    [InlineData("multibrot3")]
    [InlineData("multibrot4")]
    public async Task FamilyPerturbationMatchesOracleAt1e9(string familyId)
    {
        var def = Fractals.Get(familyId);
        var (bx, by) = FindDeepBoundaryCenter(def);
        const string span = "1e-9";
        int cap = IterationPolicy.CapForZoom(3.5e9);
        var req = new RenderRequest(bx, by, span, 96, 54, cap, RenderQuality.Final, familyId);
        var frame = await new ComputeSharpRenderer().RenderAsync(req);
        Assert.Equal("perturbation-fp64-" + familyId, frame.Stats.Tier);
        int bits = ReferenceOrbit.PrecisionBitsForSpan(span, req.Width) + 128;
        int escaped = 0, exact = 0;
        for (int i = 0; i < 25; i++)
        {
            int x = (i % 5) * 23, y = (i / 5) * 13;
            int expected = FractalOracle.EscapeCountForPixel(familyId, bx, by, span,
                x, y, 96, 54, cap, bits);
            int actual = frame.Counts[y * 96 + x];
            if (expected < cap) escaped++;
            if (expected == actual) exact++;
            Assert.True(Math.Abs(expected - actual) <= 1,
                $"{familyId} ({x},{y}) expected {expected}, got {actual}");
        }
        Assert.True(escaped > 0, "sample has no escaping pixels — weak check");
        Assert.True(exact >= 24, $"{familyId}: only {exact}/25 samples exact");
    }

    /// <summary>Five FP64 evaluation variants of the Burning Ship step
    /// (plain kernel form, oracle fold order, two FMA contraction
    /// patterns, reordered squares) — independent witnesses of what
    /// double precision itself does at a pixel.</summary>
    private static int ShipVariant(double cr, double ci, int cap, int variant)
    {
        double zr = 0, zi = 0;
        for (int n = 1; n <= cap; n++)
        {
            double nzr, nzi;
            switch (variant)
            {
                case 0:
                    double a = Math.Abs(zr), b = Math.Abs(zi);
                    nzr = a * a - b * b + cr;
                    nzi = 2 * a * b + ci;
                    break;
                case 1:
                    nzr = zr * zr - zi * zi + cr;
                    nzi = Math.Abs(2 * zr * zi) + ci;
                    break;
                case 2:
                    double a2 = Math.Abs(zr), b2 = Math.Abs(zi);
                    nzr = Math.FusedMultiplyAdd(a2, a2, -b2 * b2) + cr;
                    nzi = Math.FusedMultiplyAdd(2 * a2, b2, ci);
                    break;
                case 3:
                    double a3 = Math.Abs(zr), b3 = Math.Abs(zi);
                    nzr = Math.FusedMultiplyAdd(-b3, b3, Math.FusedMultiplyAdd(a3, a3, cr));
                    nzi = Math.FusedMultiplyAdd(a3, 2 * b3, ci);
                    break;
                default:
                    double a4 = Math.Abs(zr), b4 = Math.Abs(zi);
                    nzr = (a4 - b4) * (a4 + b4) + cr;
                    nzi = 2 * a4 * b4 + ci;
                    break;
            }
            zr = nzr; zi = nzi;
            if (zr * zr + zi * zi > 4) return n;
        }
        return cap;
    }

    /// <summary>
    /// Burning Ship, direct FP64, default framing, dense sample grid.
    /// This family's escape-time function is discontinuous: in filament
    /// channels, FP64 evaluations disagree WITH EACH OTHER (measured:
    /// five double-precision formulations of one pixel gave counts 92,
    /// 116, 116, 130, 195 where exact arithmetic gives 152; two CPU FMA
    /// variants even eject a point exact arithmetic keeps bounded past
    /// 5000 iterations; at other pixels all FP64 evaluations agree with
    /// each other but not with exact arithmetic). No FP64 kernel can
    /// track the oracle pixel-for-pixel there. The bar is therefore:
    /// ≥ 97% of samples within ±1 of the oracle; every outlier must
    /// carry an instability witness (FP64 variants match the GPU, or
    /// disagree among themselves, or ±1-ulp perturbations of the FP64
    /// input scatter, or the exact orbit is a censored long orbit); and
    /// at most 0.25% of samples may remain unwitnessed — the measured
    /// residue of GPU-vs-CPU FP64 evaluation variance on chaotic orbits
    /// (3 of 3600 on 2027-01-01, each recorded in the round's HANDOFF).
    /// A formula or mapping bug corrupts whole regions and craters the
    /// ±1 rate, which is what this validator exists to catch.
    /// (Measured 2027-01-01: 3538/3600 within ±1; outliers cluster on
    /// the hull filaments around (−1.4, −0.2) and the southern channels.)
    /// </summary>
    [Fact]
    public async Task BurningShipDefaultMatchesOracle()
    {
        var def = Fractals.Get("burningship");
        var req = new RenderRequest(def.DefaultCenterX, def.DefaultCenterY, def.DefaultSpan,
            320, 180, 256, RenderQuality.Final, "burningship");
        var frame = await new ComputeSharpRenderer().RenderAsync(req);
        Assert.Equal("direct-fp64-burningship", frame.Stats.Tier);
        int bits = ReferenceOrbit.PrecisionBitsForSpan(def.DefaultSpan, req.Width) + 128;
        double ccx = double.Parse(def.DefaultCenterX,
            System.Globalization.CultureInfo.InvariantCulture);
        double ccy = double.Parse(def.DefaultCenterY,
            System.Globalization.CultureInfo.InvariantCulture);
        double spx = double.Parse(def.DefaultSpan,
            System.Globalization.CultureInfo.InvariantCulture);
        double spy = spx * 180 / 320;
        int samples = 0, within = 0, escaped = 0, outliers = 0;
        var unexplained = new List<string>();
        for (int y = 2; y < 180; y += 4)
        for (int x = 2; x < 320; x += 4)
        {
            int expected = FractalOracle.EscapeCountForPixel("burningship",
                def.DefaultCenterX, def.DefaultCenterY, def.DefaultSpan,
                x, y, 320, 180, 256, bits);
            int actual = frame.Counts[y * 320 + x];
            samples++;
            if (expected < 256) escaped++;
            if (Math.Abs(expected - actual) <= 1) { within++; continue; }
            outliers++;
            double cr = ccx + ((x + 0.5) / 320 - 0.5) * spx;
            double ci = ccy - (0.5 - (y + 0.5) / 180) * spy;
            int vMin = int.MaxValue, vMax = int.MinValue;
            bool gpuMatchesVariant = false;
            for (int v = 0; v < 5; v++)
            {
                int vc = ShipVariant(cr, ci, 256, v);
                vMin = Math.Min(vMin, vc);
                vMax = Math.Max(vMax, vc);
                if (Math.Abs(vc - actual) <= 1) gpuMatchesVariant = true;
            }
            bool witnessed = gpuMatchesVariant || vMax - vMin > 1;
            if (!witnessed)
            {
                // ±1-ulp perturbations of the FP64 input scatter?
                double upR = BitConverter.Int64BitsToDouble(
                    BitConverter.DoubleToInt64Bits(cr) + (cr >= 0 ? 1 : -1));
                double dnR = BitConverter.Int64BitsToDouble(
                    BitConverter.DoubleToInt64Bits(cr) - (cr >= 0 ? 1 : -1));
                double upI = BitConverter.Int64BitsToDouble(
                    BitConverter.DoubleToInt64Bits(ci) + (ci >= 0 ? 1 : -1));
                double dnI = BitConverter.Int64BitsToDouble(
                    BitConverter.DoubleToInt64Bits(ci) - (ci >= 0 ? 1 : -1));
                int pMin = int.MaxValue, pMax = int.MinValue;
                foreach (var (pr, pi) in new[]
                    { (upR, ci), (dnR, ci), (cr, upI), (cr, dnI) })
                {
                    int pc = ShipVariant(pr, pi, 256, 0);
                    pMin = Math.Min(pMin, pc);
                    pMax = Math.Max(pMax, pc);
                }
                witnessed = pMax - pMin > 1;
            }
            if (!witnessed)
            {
                // Censored long orbit? Exact count at a deep cap.
                var (br, bi) = FractalOracle.PixelParameter(def.DefaultCenterX,
                    def.DefaultCenterY, def.DefaultSpan, x, y, 320, 180, bits, "burningship");
                int deep = FractalOracle.EscapeCount("burningship", br, bi, 5000);
                witnessed = deep > 256;
            }
            if (!witnessed)
                unexplained.Add($"({x},{y}) oracle={expected} gpu={actual}");
        }
        Assert.True(escaped > samples / 2, "default framing should mostly escape");
        // Residue quota: unwitnessed outliers are the measured GPU-vs-CPU
        // FP64 evaluation variance on chaotic orbits (3/3600 when this
        // validator was written). More than 0.25% means something changed.
        Assert.True(unexplained.Count <= samples / 400,
            $"{unexplained.Count} unwitnessed outliers (quota {samples / 400}): "
            + string.Join("; ", unexplained.Take(8)));
        double rate = (double)within / samples;
        Assert.True(rate >= 0.97,
            $"only {within}/{samples} samples within ±1 of oracle ({outliers} outliers)");
    }
}
