using FractalDive.Core;

namespace FractalDive.Tests;

/// <summary>
/// Round 9 regression tests: reference-orbit exhaustion false interior.
///
/// Diagnosis (docs/diagnosis/round9-deep-black.md): the reference orbit
/// stopped at the pixel bailout |Z| > 2. When the view center escapes
/// weakly (|Z| barely over 2 — 2.09 in the fixture below), pixels that
/// outlive the reference without triggering a Heiland-Allen rebase run
/// off the end of the orbit and are reported as interior (count = cap,
/// smooth = -1, painted pure black). In the fixture view — two spans
/// above the exact view Scott parked on, Jan 1, 2027 — 549 of 3600
/// oracle samples were false-interior (15.25%), every one with an oracle
/// escape count above the reference orbit length (484..740 vs last 483),
/// while the oracle interior fraction is 0. The fix carries the
/// reference orbit to |Z| > 1000 (ReferenceOrbit), so the escape step
/// hands bounded pixels a delta large enough to always rebase.
/// </summary>
[Collection("GpuTests")]
public class Round9ExhaustionTests
{
    // Scott's parked view (snapshot 1717) shifted +2 spans in +y.
    private const string CenterX =
        "-0.7075638040572137626026367863110255212038462146087091844513284659882529445021193376";
    private const string CenterY =
        "0.352255986136219163838702007270651404430261632845322745965381528710167661281508414896130150699";
    private const string Span =
        "7.500128024914909023510823833869485739269895266502996146102640594484996980650753495e-13";
    private const int Cap = 1776; // IterationPolicy cap at zoom 4.67e12.

    [Fact]
    public void ReferenceOrbitRunsPastPixelBailout()
    {
        double[] orbit = ReferenceOrbit.Compute(CenterX, CenterY, Cap, 256, out int points);
        // The center escapes (oracle count 483 at this center), so the
        // orbit must NOT stop at the first |Z| > 2 point: it runs until
        // |Z| > 1000, gaining points past the escape.
        int escape = FractalOracle.EscapeCount("mandelbrot",
            BigFloat.Parse(CenterX, 288), BigFloat.Parse(CenterY, 288), Cap);
        Assert.True(points - 1 > escape,
            $"orbit last index {points - 1} should exceed the escape iterate {escape}");
        double re = orbit[2 * (points - 1)], im = orbit[2 * (points - 1) + 1];
        double absLast = Math.Sqrt(re * re + im * im);
        Assert.True(absLast > 1000.0, $"last reference point |Z| = {absLast:G4}, expected > 1000");
    }

    [Fact]
    public async Task WeakEscapeViewHasNoFalseInterior()
    {
        var req = new RenderRequest(CenterX, CenterY, Span, 480, 270, Cap, RenderQuality.Final);
        var frame = await new ComputeSharpRenderer().RenderAsync(req);
        Assert.Equal("perturbation-fp64", frame.Stats.Tier);
        int bits = ReferenceOrbit.PrecisionBitsForSpan(Span, req.Width) + 128;
        int samples = 0, falseInterior = 0, falseEscape = 0, beyondOne = 0;
        for (int y = 9; y < req.Height; y += 18)
        for (int x = 16; x < req.Width; x += 32)
        {
            samples++;
            int expected = FractalOracle.EscapeCountForPixel("mandelbrot",
                CenterX, CenterY, Span, x, y, req.Width, req.Height, Cap, bits);
            int gi = y * req.Width + x;
            int actual = frame.Counts[gi];
            bool gpuInterior = actual >= Cap || frame.Smooth[gi] < 0f;
            bool oracleInterior = expected >= Cap;
            Assert.False(oracleInterior,
                $"fixture broken: oracle says interior at ({x},{y})");
            if (gpuInterior) falseInterior++;
            else if (oracleInterior) falseEscape++;
            else if (Math.Abs(actual - expected) > 1) beyondOne++;
        }
        Assert.Equal(0, falseInterior);
        Assert.Equal(0, falseEscape);
        // Count accuracy keeps the sibling tests' standard: at most one
        // sample beyond a +-1 graze.
        Assert.InRange(beyondOne, 0, 1);
        Assert.True(samples >= 200, $"grid too sparse: {samples}");
    }
}
