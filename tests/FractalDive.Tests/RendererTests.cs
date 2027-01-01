using System.Globalization;
using FractalDive.Core;

namespace FractalDive.Tests;

/// <summary>
/// Round 3 renderer tests. The deep-view test re-runs the Round 2 ladder
/// check against the PRODUCT renderer: same center, same 600-sample grid,
/// same System.Decimal direct-iteration oracle as spikes/Shared/Benchmark.cs.
/// </summary>
[Collection("GpuTests")]
public class RendererTests
{
    private const string LadderX = "-0.743643887037151";
    private const string LadderY = "0.131825904205330";

    private static int DecimalOracle(int x, int y, string centerX, string centerY,
        decimal span, int width, int height, int limit)
    {
        decimal cr = decimal.Parse(centerX, CultureInfo.InvariantCulture)
            + ((x + 0.5m) / width - 0.5m) * span;
        decimal ci = decimal.Parse(centerY, CultureInfo.InvariantCulture)
            + (0.5m - (y + 0.5m) / height) * (span * height / width);
        decimal r = 0, i = 0;
        for (int n = 1; n <= limit; n++)
        {
            (r, i) = (r * r - i * i + cr, 2 * r * i + ci);
            if (r * r + i * i > 4) return n;
        }
        return limit;
    }

    [Fact]
    public async Task DeepView_Perturbation_MatchesDecimalOracle()
    {
        var renderer = new ComputeSharpRenderer();
        Assert.True(renderer.HasDoublePrecision, "bench GPU must expose FP64");
        const int w = 1920, h = 1080, cap = 1500;
        var result = await renderer.RenderAsync(new RenderRequest(
            LadderX, LadderY, "0.000000003", w, h, cap, RenderQuality.Final));

        Assert.Equal("perturbation-fp64", result.Stats.Tier);
        Assert.True(result.Stats.OrbitLength > 0);

        int samples = 0, escaped = 0, mismatches = 0;
        for (int y = 27; y < h; y += 54)
        for (int x = 32; x < w; x += 64)
        {
            samples++;
            int expected = DecimalOracle(x, y, LadderX, LadderY, 3e-9m, w, h, cap);
            int gpu = result.Counts[y * w + x];
            if (expected < cap) escaped++;
            if (gpu != expected)
            {
                mismatches++;
                Assert.True(Math.Abs(gpu - expected) <= 1,
                    $"pixel ({x},{y}): GPU {gpu} vs oracle {expected} — beyond a graze");
            }
        }
        Assert.Equal(600, samples);
        Assert.True(escaped > 100, $"expected real escape coverage, got {escaped}");
        // The Round 2 spikes scored 0 mismatches at this span; allow at most
        // the single explained ±1 graze category, never a systematic error.
        Assert.True(mismatches <= 1, $"mismatches: {mismatches}");
    }

    [Fact]
    public async Task DefaultView_DirectFp64_LooksLikeMandelbrot()
    {
        var renderer = new ComputeSharpRenderer();
        const int w = 960, h = 540, cap = 256;
        var result = await renderer.RenderAsync(new RenderRequest(
            "-0.5", "0", "3.5", w, h, cap, RenderQuality.Final));
        Assert.Equal("direct-fp64", result.Stats.Tier);

        // Center of the main cardioid is interior; the top-left corner escapes fast.
        Assert.Equal(cap, result.Counts[(h / 2) * w + (w / 2)]);
        Assert.True(result.Counts[0] < 50, $"corner count {result.Counts[0]}");
        // Some escaped pixel carries a smooth (non-interior) value.
        Assert.Contains(result.Smooth, s => s >= 0);
    }

    /// <summary>
    /// Regression test for the ComputeSharp 3.2.0 capture bug found in
    /// Round 3: with a single leading buffer field, the DirectFp64 kernel's
    /// double captures (centerX/centerY) arrived as 0 and the view rendered
    /// centered on (0,0) — 600/600 oracle mismatches at span 0.03. The
    /// kernel now carries a dummy first buffer. These oracle checks keep
    /// the direct tier honest.
    /// </summary>
    [Fact]
    public async Task DirectFp64_MatchesDecimalOracle_AtDefaultView()
    {
        var renderer = new ComputeSharpRenderer();
        const int w = 1920, h = 1080, cap = 256;
        var result = await renderer.RenderAsync(new RenderRequest(
            "-0.5", "0", "3.5", w, h, cap, RenderQuality.Final));
        Assert.Equal("direct-fp64", result.Stats.Tier);
        int mismatches = 0;
        for (int y = 27; y < h; y += 54)
        for (int x = 32; x < w; x += 64)
        {
            int expected = DecimalOracle(x, y, "-0.5", "0", 3.5m, w, h, cap);
            int gpu = result.Counts[y * w + x];
            if (gpu != expected)
            {
                mismatches++;
                Assert.True(Math.Abs(gpu - expected) <= 1,
                    $"pixel ({x},{y}): GPU {gpu} vs oracle {expected}");
            }
        }
        Assert.True(mismatches <= 1, $"mismatches: {mismatches}");
    }

    [Fact]
    public async Task DirectFp64_MatchesDecimalOracle_AtShallowBoundaryView()
    {
        var renderer = new ComputeSharpRenderer();
        const int w = 1920, h = 1080, cap = 768;
        var result = await renderer.RenderAsync(new RenderRequest(
            LadderX, LadderY, "0.03", w, h, cap, RenderQuality.Final));
        Assert.Equal("direct-fp64", result.Stats.Tier);
        int escaped = 0, mismatches = 0;
        for (int y = 27; y < h; y += 54)
        for (int x = 32; x < w; x += 64)
        {
            int expected = DecimalOracle(x, y, LadderX, LadderY, 0.03m, w, h, cap);
            int gpu = result.Counts[y * w + x];
            if (expected < cap) escaped++;
            if (gpu != expected)
            {
                mismatches++;
                Assert.True(Math.Abs(gpu - expected) <= 1,
                    $"pixel ({x},{y}): GPU {gpu} vs oracle {expected}");
            }
        }
        Assert.True(escaped > 100, $"escape coverage too low: {escaped}");
        Assert.True(mismatches <= 1, $"mismatches: {mismatches}");
    }

    [Fact]
    public async Task PreviewFp32_ApproximatesFinalFp64()
    {
        var renderer = new ComputeSharpRenderer();
        const int w = 480, h = 270, cap = 256;
        var preview = await renderer.RenderAsync(new RenderRequest(
            "-0.5", "0", "3.5", w, h, cap, RenderQuality.Preview));
        var final = await renderer.RenderAsync(new RenderRequest(
            "-0.5", "0", "3.5", w, h, cap, RenderQuality.Final));
        Assert.Equal("direct-fp32", preview.Stats.Tier);
        int total = 0, equal = 0, near = 0, worst = 0;
        for (int y = 7; y < h; y += 13)
        for (int x = 8; x < w; x += 16)
        {
            total++;
            int diff = Math.Abs(preview.Counts[y * w + x] - final.Counts[y * w + x]);
            if (diff == 0) equal++;
            if (diff <= 4) near++;
            worst = Math.Max(worst, diff);
        }
        // FP32 preview must track the FP64 final closely. Boundary pixels
        // are chaotic: a single orbit grazing the set edge can diverge by
        // many counts between precisions (measured worst diff 15 on one
        // sample, Round 3 bench) — that is a shade difference on one
        // preview pixel, not a correctness failure. The distribution is
        // what matters: >= 95% exact, >= 99% within +/-4.
        Assert.True(equal >= total * 0.95, $"only {equal}/{total} samples equal (worst diff {worst})");
        Assert.True(near >= total * 0.99, $"only {near}/{total} samples within +/-4 (worst diff {worst})");
    }

    [Fact]
    public async Task Preview_AtDeepSpan_StillUsesPerturbation()
    {
        var renderer = new ComputeSharpRenderer();
        var result = await renderer.RenderAsync(new RenderRequest(
            LadderX, LadderY, "0.000000003", 480, 270, 300, RenderQuality.Preview));
        Assert.Equal("perturbation-rescaled-fp32", result.Stats.Tier);
        Assert.Equal(480 * 270, result.Counts.Length);
    }

    [Fact]
    public async Task ShallowPreview_UsesFp32Direct()
    {
        var renderer = new ComputeSharpRenderer();
        var result = await renderer.RenderAsync(new RenderRequest(
            "-0.5", "0", "3.5", 480, 270, 256, RenderQuality.Preview));
        Assert.Equal("direct-fp32", result.Stats.Tier);
        Assert.Equal(256, result.Counts[270 / 2 * 480 + 480 / 2]); // cardioid center
    }
}
