using System.Diagnostics;
using FractalDive.Core;

namespace FractalDive.Tests;

/// <summary>
/// Round 10 regression tests: smart previews (PreviewPolicy / SmartPreview).
///
/// Round 9 diagnosis (docs/diagnosis/round9-deep-black.md): gesture
/// previews ran at a flat cap of 400 iterations. In a slow-escape halo --
/// every pixel escaping, but with counts above 400 -- every preview is
/// 100% pure black while the final frame is perfect, so the screen goes
/// black mid-gesture and only recovers when the gesture ends. The smart
/// preview starts at half the final cap (floored at the old 400) and
/// auto-deepens while the preview comes back saturated (half or more of
/// its pixels unresolved at the preview cap), bounded, up to the final
/// cap. Only the terminal preview is presented.
/// </summary>
[Collection("GpuTests")]
public class Round10SmartPreviewTests
{
    // Scott's parked view (state DB snapshot 1717, Jan 1, 2027): a
    // slow-escape halo, oracle interior fraction 0.0000, every sampled
    // count in (400, 800], final policy cap 1776.
    private const string ParkedX =
        "-0.7075638040572137626026367863110255212038462146087091844513284659882529445021193376";
    private const string ParkedY =
        "0.3522559861347191382337190254659492396634877356974687669120809294809471331626114155";
    private const string ParkedSpan =
        "7.500128024914909023510823833869485739269895266502996146102640594484996980650753495e-13";
    private const int ParkedCap = 1776;

    // App preview size for a 1920x1080 viewport (1/3 resolution).
    private const int PW = 640, PH = 360;

    private static double BlackFraction(RenderResult r, int capUsed)
    {
        var bgra = Palettes.ColorizeToArray(r.Counts, r.Smooth, capUsed, "rainbow");
        int black = 0;
        for (int i = 0; i < bgra.Length; i += 4)
            if (bgra[i] == 0 && bgra[i + 1] == 0 && bgra[i + 2] == 0) black++;
        return (double)black / (bgra.Length / 4);
    }

    private static double InteriorFraction(RenderResult r, int cap) =>
        PreviewPolicy.Saturation(r.Counts, cap);

    [Fact]
    public async Task ParkedView_SmartPreviewResolvesHalo()
    {
        var renderer = new ComputeSharpRenderer();
        var req = new RenderRequest(ParkedX, ParkedY, ParkedSpan, PW, PH, ParkedCap, RenderQuality.Preview);

        var smart = await SmartPreview.RenderAsync(renderer, req, ParkedCap);

        // The initial cap (half the final cap, 888) already exceeds every
        // escape count in this halo (~800 max), so the preview resolves:
        // terminal saturation below threshold, cap at or above 888, at
        // most one deepen step of slack for tier differences.
        Assert.True(smart.CapUsed >= 888, $"CapUsed {smart.CapUsed}, expected >= 888");
        Assert.InRange(smart.DeepenSteps, 0, 1);
        Assert.True(smart.Saturation < PreviewPolicy.SaturationThreshold,
            $"terminal saturation {smart.Saturation:F3}, expected resolved");
        double previewBlack = BlackFraction(smart.Result, smart.CapUsed);
        Assert.True(previewBlack < 0.05,
            $"smart preview black fraction {previewBlack:F4}, expected < 0.05 (was 1.0000 at the flat 400 cap)");

        // Classification agreement with the final tier at the same size:
        // a pixel the preview calls interior must be interior in the
        // final (and vice versa) on >= 99% of samples. In this halo both
        // are ~never interior.
        var final = await renderer.RenderAsync(req with { Quality = RenderQuality.Final });
        Assert.True(BlackFraction(final, ParkedCap) < 0.05, "fixture broken: final frame is dark");
        int samples = 0, flips = 0;
        for (int y = 4; y < PH; y += 9)
        for (int x = 4; x < PW; x += 16)
        {
            samples++;
            int i = y * PW + x;
            bool previewInterior = smart.Result.Counts[i] >= smart.CapUsed;
            bool finalInterior = final.Counts[i] >= ParkedCap;
            if (previewInterior != finalInterior) flips++;
        }
        Assert.True(samples >= 1000, $"grid too sparse: {samples}");
        Assert.True(flips <= Math.Max(1, samples / 100),
            $"classification flips {flips}/{samples}, expected <= 1%");
    }

    [Fact]
    public async Task QuickShallowView_NoDeepenStaysFast()
    {
        // Default framing with a deliberately deep final cap (1000) so
        // the fraction rule engages: initial preview cap is 500. Escape
        // counts here are small and the true interior fraction is ~0.22,
        // well under the saturation threshold, so no deepen may trigger.
        var renderer = new ComputeSharpRenderer();
        var req = new RenderRequest("-0.5", "0", "3.5", PW, PH, 1000, RenderQuality.Preview);

        var sw = Stopwatch.StartNew();
        var smart = await SmartPreview.RenderAsync(renderer, req, 1000);
        sw.Stop();

        Assert.Equal(500, smart.CapUsed);
        Assert.Equal(0, smart.DeepenSteps);
        Assert.True(smart.Saturation < PreviewPolicy.SaturationThreshold,
            $"saturation {smart.Saturation:F3}, expected resolved without deepening");
        // Loose timing bound only: the mechanism (no extra renders) is
        // the assertion; the ~10 ms class must not regress materially.
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10),
            $"quick preview took {sw.Elapsed.TotalSeconds:F1}s");
    }

    [Fact]
    public async Task InteriorView_DeepensToFinalCapAndStaysDark()
    {
        // Deep inside the main cardioid (all four corners of this frame
        // satisfy the cardioid interior test): genuinely interior, so the
        // preview saturates at every cap, deepens to the final cap, and
        // terminates there legitimately dark -- bounded, no loop.
        var renderer = new ComputeSharpRenderer();
        var req = new RenderRequest("-0.5", "0", "0.25", PW, PH, ParkedCap, RenderQuality.Preview);

        var smart = await SmartPreview.RenderAsync(renderer, req, ParkedCap);

        Assert.Equal(ParkedCap, smart.CapUsed);
        Assert.InRange(smart.DeepenSteps, 1, PreviewPolicy.MaxDeepenSteps);
        double interior = InteriorFraction(smart.Result, ParkedCap);
        Assert.True(interior > 0.95, $"interior fraction {interior:F3}, expected > 0.95");
        double black = BlackFraction(smart.Result, smart.CapUsed);
        Assert.True(black > 0.95, $"black fraction {black:F3}, expected > 0.95 (legitimately dark)");
    }

    [Fact]
    public async Task Neighborhood_SmartPreviewsAreNotBlack()
    {
        // The eight Round 9 neighborhood views: center offsets of
        // +/-2 spans in x and y, and the same center at spans x10, x100,
        // /10, /100. Oracle interior is 0.0000 in all nine views (the
        // parked view itself is covered above); at the flat 400 cap
        // every one of these previews was 1.0000 black.
        const int bits = 288;
        var cx = BigFloat.Parse(ParkedX, bits);
        var cy = BigFloat.Parse(ParkedY, bits);
        var span = BigFloat.Parse(ParkedSpan, bits);
        var twoSpans = span * BigFloat.FromInt(2, bits);
        var ten = BigFloat.FromInt(10, bits);
        string S(BigFloat v) => v.ToDecimalString(80);

        var views = new (string Name, string X, string Y, string Span)[]
        {
            ("+2 spans x", S(cx + twoSpans), ParkedY, ParkedSpan),
            ("-2 spans x", S(cx - twoSpans), ParkedY, ParkedSpan),
            ("+2 spans y", ParkedX, S(cy + twoSpans), ParkedSpan),
            ("-2 spans y", ParkedX, S(cy - twoSpans), ParkedSpan),
            ("span x10", ParkedX, ParkedY, S(span * ten)),
            ("span x100", ParkedX, ParkedY, S(span * ten * ten)),
            ("span /10", ParkedX, ParkedY, S(span / ten)),
            ("span /100", ParkedX, ParkedY, S(span / ten / ten)),
        };

        var renderer = new ComputeSharpRenderer();
        foreach (var (name, x, y, s) in views)
        {
            var req = new RenderRequest(x, y, s, PW, PH, ParkedCap, RenderQuality.Preview);
            var smart = await SmartPreview.RenderAsync(renderer, req, ParkedCap);
            double black = BlackFraction(smart.Result, smart.CapUsed);
            Assert.True(black < 0.05,
                $"view {name}: smart preview black fraction {black:F4}, expected < 0.05 " +
                $"(capUsed {smart.CapUsed}, deepenSteps {smart.DeepenSteps})");
        }
    }
}
