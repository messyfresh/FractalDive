using FractalDive.Core;
using Xunit.Abstractions;

namespace FractalDive.Tests;

[Collection("GpuTests")]
public class DdRendererTests(ITestOutputHelper output)
{
    internal static readonly RenderRequest Seahorse = new(
        "-0.743643887037151", "0.131825904205330", "3.5e-20", 480, 270, 1500, RenderQuality.Final);

    [Fact]
    public async Task SeahorseMatchesOracle()
    {
        var req = Seahorse;
        var frame = await new ComputeSharpRenderer().RenderAsync(req);
        Assert.Equal("perturbation-dd", frame.Stats.Tier);
        int bits = ReferenceOrbit.PrecisionBitsForSpan(req.HorizontalSpan, req.Width);
        Assert.Equal(bits, frame.Stats.PrecisionBits);
        Assert.True(frame.Stats.OrbitLength > 1);
        int mismatches = 0;
        for (int y = 27; y < req.Height; y += 54)
        for (int x = 40; x < req.Width; x += 80)
        {
            int expected = FractalOracle.EscapeCountForPixel(req.FamilyId, req.CenterX, req.CenterY,
                req.HorizontalSpan, x, y, req.Width, req.Height, req.IterationCap, bits + 128);
            int actual = frame.Counts[y * req.Width + x];
            if (actual != expected) mismatches++;
            Assert.True(Math.Abs(expected - actual) <= 1, $"({x},{y}) expected {expected}, got {actual}");
        }
        output.WriteLine($"{mismatches} mismatches in 30 samples, {frame.Counts.Count(c => c < req.IterationCap)} early escapes");
        Assert.InRange(mismatches, 0, 1);
    }

    [Fact]
    public async Task LowPartDecidesStrictEscape()
    {
        var frame = await new ComputeSharpRenderer().RenderAsync(
            new RenderRequest("-2", "0", "1e-20", 3, 1, 32, RenderQuality.Final));
        Assert.Equal(new[] { 1, 32, 32 }, frame.Counts);
        Assert.True(frame.Smooth[0] >= 0);
    }

    [Fact]
    public async Task TierBoundariesAndFamilyDispatch()
    {
        var renderer = new ComputeSharpRenderer();
        var req = Seahorse with { Width = 4, Height = 2, IterationCap = 8 };
        foreach (string span in new[] { "0.01", "1e-13" })
            Assert.Equal("perturbation-fp64", (await renderer.RenderAsync(req with { HorizontalSpan = span })).Stats.Tier);
        foreach (string span in new[] { "9.9999999999999999999e-14", "1e-320" })
            Assert.Equal("perturbation-dd", (await renderer.RenderAsync(req with { HorizontalSpan = span })).Stats.Tier);
        // Round 4 follow-up: family dispatch replaced the interim
        // NotSupportedException for non-Mandelbrot families.
        // Round 12: Seahorse's span (3.5e-20) is below DdThreshold, so the
        // family dispatch now takes the DD family kernel.
        var tricorn = await renderer.RenderAsync(req with { FamilyId = "tricorn" });
        Assert.Equal("perturbation-dd-tricorn", tricorn.Stats.Tier);
    }
}

[Collection("GpuTests")]
public class RescaledPreviewTests(ITestOutputHelper output)
{
    [Fact]
    public async Task SeahorseTracksDd()
    {
        var renderer = new ComputeSharpRenderer();
        var req = DdRendererTests.Seahorse with { IterationCap = 400 };
        var preview = await renderer.RenderAsync(req with { Quality = RenderQuality.Preview });
        var final = await renderer.RenderAsync(req);
        Assert.Equal("perturbation-rescaled-fp32", preview.Stats.Tier);
        Assert.Equal("perturbation-dd", final.Stats.Tier);
        Assert.Equal(final.Stats.OrbitLength, preview.Stats.OrbitLength);
        Assert.Equal(final.Stats.PrecisionBits, preview.Stats.PrecisionBits);
        int total = req.Width * req.Height;
        int exact = 0, near = 0;
        for (int j = 0; j < total; j++)
        {
            int error = Math.Abs(preview.Counts[j] - final.Counts[j]);
            if (error == 0) exact++;
            if (error <= 8) near++;
        }
        string report = $"{exact}/{total} exact ({(double)exact / total:P5}), {near}/{total} within 8 ({(double)near / total:P5})";
        output.WriteLine(report);
        output.WriteLine($"{final.Counts.Count(c => c < 400)} early escapes");
        Assert.True(exact >= total * 0.90 && near >= total * 0.99, report);
    }

    [Fact]
    public async Task PreviewResolvesEscapesNearCusp()
    {
        var req = new RenderRequest("0.25", "0", "0.01", 9, 1, 256, RenderQuality.Preview);
        var frame = await new ComputeSharpRenderer().RenderAsync(req);
        for (int x = 0; x < req.Width; x++)
        {
            int expected = FractalOracle.EscapeCountForPixel(req.FamilyId, req.CenterX, req.CenterY,
                req.HorizontalSpan, x, 0, req.Width, 1, req.IterationCap, 160);
            Assert.InRange(Math.Abs(frame.Counts[x] - expected), 0, 1);
        }
    }
}
