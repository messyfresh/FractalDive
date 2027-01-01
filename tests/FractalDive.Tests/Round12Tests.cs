using FractalDive.Core;

namespace FractalDive.Tests;

/// <summary>
/// Round 12 validators: deep DD dispatch for the family kernels
/// (tricorn / multibrot3 / multibrot4), fold-aware Burning Ship
/// perturbation and its vertical orientation flip, plus the camera's
/// FlipY plumbing.
/// </summary>
[Collection("GpuTests")]
public class Round12Tests
{
    private const int W = 480, H = 270;

    private static List<(int X, int Y)> SampleGrid()
    {
        var samples = new List<(int X, int Y)>();
        for (int y = 9; y < H; y += 18)
        for (int x = 16; x < W; x += 32)
            samples.Add((x, y));
        return samples;
    }

    private static List<(int X, int Y)> CoarseGrid()
    {
        var samples = new List<(int X, int Y)>();
        for (int y = 20; y < H; y += 40)
        for (int x = 20; x < W; x += 40)
            samples.Add((x, y));
        return samples;
    }

    private static (int Exact, int OffByOne, int Flips, int Other) TallyCount(
        int actual, int expected, int cap)
    {
        bool actualInterior = actual >= cap;
        bool expectedInterior = expected >= cap;
        if (actualInterior != expectedInterior) return (0, 0, 1, 0);
        int d = Math.Abs(actual - expected);
        if (d == 0) return (1, 0, 0, 0);
        if (d == 1) return (0, 1, 0, 0);
        return (0, 0, 0, 1);
    }

    private static (int Exact, int OffByOne, int Flips, int Other, int Samples)
        CompareFrameVsOracle(RenderResult frame, string familyId,
            string cx, string cy, string span, int cap)
    {
        int bits = ReferenceOrbit.PrecisionBitsForSpan(span, frame.Width) + 128;
        var samples = SampleGrid();
        var oracle = new int[samples.Count];
        Parallel.For(0, samples.Count, idx =>
        {
            var (x, y) = samples[idx];
            oracle[idx] = FractalOracle.EscapeCountForPixel(
                familyId, cx, cy, span, x, y, frame.Width, frame.Height, cap, bits);
        });
        int exact = 0, offByOne = 0, flips = 0, other = 0;
        for (int idx = 0; idx < samples.Count; idx++)
        {
            var (x, y) = samples[idx];
            var t = TallyCount(frame.Counts[y * frame.Width + x], oracle[idx], cap);
            exact += t.Exact;
            offByOne += t.OffByOne;
            flips += t.Flips;
            other += t.Other;
        }
        return (exact, offByOne, flips, other, samples.Count);
    }

    private static (string X, string Y) FindBoundaryCenter(
        FractalDef def, string spanText, int cap)
    {
        const int w = 48, h = 27, scanCap = 256;
        int bits = ReferenceOrbit.PrecisionBitsForSpan(def.DefaultSpan, w) + 128;
        var counts = new int[w * h];
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
            counts[y * w + x] = FractalOracle.EscapeCountForPixel(def.Id,
                def.DefaultCenterX, def.DefaultCenterY, def.DefaultSpan,
                x, y, w, h, scanCap, bits);

        var interior = new List<(int X, int Y, int Dist)>();
        var exterior = new List<(int X, int Y, int Count)>();
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            int c = counts[y * w + x];
            if (c < scanCap)
                exterior.Add((x, y, c));
            else
                interior.Add((x, y, (x - w / 2) * (x - w / 2) + (y - h / 2) * (y - h / 2)));
        }
        Assert.True(exterior.Count > 0, "default framing has no exterior pixels");
        interior.Sort((a, b) => a.Dist.CompareTo(b.Dist));
        exterior.Sort((a, b) => a.Count.CompareTo(b.Count));

        var interiorPts = new List<(BigFloat X, BigFloat Y)>();
        foreach (var p in interior.Take(12))
        {
            var (px, py) = FractalOracle.PixelParameter(def.DefaultCenterX,
                def.DefaultCenterY, def.DefaultSpan, p.X, p.Y, w, h, bits, def.Id);
            interiorPts.Add((px, py));
        }
        Assert.True(interiorPts.Count > 0, "default framing has no interior pixels");
        var anchor = interiorPts[0];
        foreach (var cand in interiorPts)
        {
            if (FractalOracle.EscapeCount(def.Id, cand.X, cand.Y, cap) >= cap)
            {
                anchor = cand;
                break;
            }
        }

        int digits = Math.Max(40, (int)Math.Ceiling(
            ReferenceOrbit.PrecisionBitsForSpan(spanText, W) * Math.Log10(2.0)) + 8);
        int checkBits = ReferenceOrbit.PrecisionBitsForSpan(spanText, 96) + 128;
        foreach (var ext in exterior.Take(6))
        {
            var (bx, by) = FractalOracle.PixelParameter(def.DefaultCenterX,
                def.DefaultCenterY, def.DefaultSpan, ext.X, ext.Y, w, h, bits, def.Id);
            var lo = anchor;
            var hi = (X: bx, Y: by);
            for (int it = 0; it < 48; it++)
            {
                var mx = (lo.X + hi.X).ScaleByPow2(-1);
                var my = (lo.Y + hi.Y).ScaleByPow2(-1);
                int c = FractalOracle.EscapeCount(def.Id, mx, my, cap);
                if (c >= cap) lo = (mx, my); else hi = (mx, my);
            }
            string cx = hi.X.ToDecimalString(digits);
            string cy = hi.Y.ToDecimalString(digits);
            int escaped = 0;
            for (int i = 0; i < 25; i++)
            {
                int x = (i % 5) * 23, y = (i / 5) * 13;
                int e = FractalOracle.EscapeCountForPixel(def.Id, cx, cy, spanText,
                    x, y, 96, 54, cap, checkBits);
                if (e < cap) escaped++;
            }
            if (escaped >= 3) return (cx, cy);
        }
        throw new InvalidOperationException(
            "No deep boundary candidate validated for " + def.Id + " at " + spanText);
    }

    [Theory]
    [InlineData("tricorn", "1e-14")]
    [InlineData("tricorn", "1e-20")]
    [InlineData("multibrot3", "1e-14")]
    [InlineData("multibrot3", "1e-20")]
    [InlineData("multibrot4", "1e-14")]
    [InlineData("multibrot4", "1e-20")]
    public async Task FamilyDdMatchesOracle(string familyId, string span)
    {
        var def = Fractals.Get(familyId);
        int cap = IterationPolicy.CapForZoom(CameraMath.ZoomForSpanString(span));
        var (cx, cy) = FindBoundaryCenter(def, span, cap);
        var req = new RenderRequest(cx, cy, span, W, H, cap, RenderQuality.Final, familyId);
        var frame = await new ComputeSharpRenderer().RenderAsync(req);
        Assert.Equal("perturbation-dd-" + familyId, frame.Stats.Tier);
        var (exact, offByOne, flips, other, samples) =
            CompareFrameVsOracle(frame, familyId, cx, cy, span, cap);
        Assert.True(flips == 0,
            $"{familyId} span {span}: {flips} classification flips " +
            $"(exact={exact}, offByOne={offByOne}, other={other}, samples={samples})");
        Assert.True(other <= Math.Max(2, 0.005 * samples),
            $"{familyId} span {span}: {other} other mismatches > budget " +
            $"(exact={exact}, offByOne={offByOne}, flips={flips}, samples={samples})");
    }

    [Theory]
    [InlineData("1e-10", "perturbation-fp64-burningship")]
    [InlineData("1e-20", "perturbation-dd-burningship")]
    public async Task BurningShipFoldStraddleMatchesOracle(string span, string expectedTier)
    {
        const string cx = "-0.5", cy = "0", familyId = "burningship";
        int cap = IterationPolicy.CapForZoom(CameraMath.ZoomForSpanString(span));
        var req = new RenderRequest(cx, cy, span, W, H, cap, RenderQuality.Final, familyId);
        var frame = await new ComputeSharpRenderer().RenderAsync(req);
        Assert.Equal(expectedTier, frame.Stats.Tier);
        var (exact, offByOne, flips, other, samples) =
            CompareFrameVsOracle(frame, familyId, cx, cy, span, cap);
        Assert.True(flips == 0,
            $"burningship fold (-0.5,0) span {span}: {flips} classification flips " +
            $"(exact={exact}, offByOne={offByOne}, other={other}, samples={samples})");
        Assert.True(other <= Math.Max(2, 0.005 * samples),
            $"burningship fold (-0.5,0) span {span}: {other} other mismatches > budget " +
            $"(exact={exact}, offByOne={offByOne}, flips={flips}, samples={samples})");
    }

    [Fact]
    public async Task BurningShipDefaultFlipConsistency()
    {
        var def = Fractals.Get("burningship");
        int cap = IterationPolicy.CapForZoom(CameraMath.ZoomForSpanString(def.DefaultSpan));
        var req = new RenderRequest(
            def.DefaultCenterX, def.DefaultCenterY, def.DefaultSpan,
            W, H, cap, RenderQuality.Final, def.Id);
        var frame = await new ComputeSharpRenderer().RenderAsync(req);
        Assert.Equal("direct-fp64-burningship", frame.Stats.Tier);
        int bits = ReferenceOrbit.PrecisionBitsForSpan(def.DefaultSpan, W) + 128;
        var samples = CoarseGrid();
        foreach (var (x, y) in samples)
        {
            int expected = FractalOracle.EscapeCountForPixel("burningship",
                def.DefaultCenterX, def.DefaultCenterY, def.DefaultSpan,
                x, y, W, H, cap, bits);
            int actual = frame.Counts[y * W + x];
            Assert.True(actual == expected,
                $"flip consistency ({x},{y}) renderer={actual} oracle={expected}");
        }
    }

    [Fact]
    public async Task BurningShipUprightContentProbeMatchesUnflippedMirror()
    {
        var def = Fractals.Get("burningship");
        int cap = IterationPolicy.CapForZoom(CameraMath.ZoomForSpanString(def.DefaultSpan));
        var req = new RenderRequest(
            def.DefaultCenterX, def.DefaultCenterY, def.DefaultSpan,
            W, H, cap, RenderQuality.Final, def.Id);
        var frame = await new ComputeSharpRenderer().RenderAsync(req);
        int bits = ReferenceOrbit.PrecisionBitsForSpan(def.DefaultSpan, W) + 128;
        var samples = CoarseGrid();
        foreach (var (x, y) in samples)
        {
            var (cr, ci) = FractalOracle.PixelParameter(
                def.DefaultCenterX, def.DefaultCenterY, def.DefaultSpan,
                x, H - 1 - y, W, H, bits, null);
            int expected = FractalOracle.EscapeCount("burningship", cr, ci, cap);
            int actual = frame.Counts[y * W + x];
            Assert.True(actual == expected,
                $"upright probe ({x},{y}) renderer={actual} unflipped-mirror={expected}");
        }
    }

    [Fact]
    public void CameraFlipYMirrorsPixelToComplex()
    {
        const int w = 1920, h = 1080;
        var plain = FractalCamera.FromStrings("-0.5", "0.25", "3.5");
        var flipped = FractalCamera.FromStrings("-0.5", "0.25", "3.5", true);
        Assert.False(plain.FlipY);
        Assert.True(flipped.FlipY);
        int p = plain.CenterY.Precision;
        var twoCy = BigFloat.Parse("0.5", p);
        foreach (var (px, py) in new[] { (0.0, 0.0), (300.0, 200.0), (959.5, 539.5), (1919.0, 1079.0) })
        {
            var (pxPlain, pyPlain) = plain.PixelToComplex(px, py, w, h);
            var (pxFlip, pyFlip) = flipped.PixelToComplex(px, py, w, h);
            Assert.Equal(pxPlain.ToDecimalString(40), pxFlip.ToDecimalString(40));
            var mirrored = twoCy - pyPlain;
            Assert.Equal(mirrored.ToDecimalString(40), pyFlip.ToDecimalString(40));
        }
    }

    [Fact]
    public void CameraFlipYPansOppositeDirection()
    {
        var plain = FractalCamera.FromStrings("-0.5", "0.1", "3.5");
        var flipped = FractalCamera.FromStrings("-0.5", "0.1", "3.5", true);
        plain.PanByPixels(10, 20, 1920);
        flipped.PanByPixels(10, 20, 1920);
        Assert.Equal(plain.CenterXString, flipped.CenterXString);
        var cy0 = BigFloat.Parse("0.1", 256);
        double plainDy = (BigFloat.Parse(plain.CenterYString, 256) - cy0).ToDouble();
        double flipDy = (BigFloat.Parse(flipped.CenterYString, 256) - cy0).ToDouble();
        Assert.True(plainDy != 0 && flipDy != 0, "pan did not move cy");
        Assert.True(Math.Sign(plainDy) != Math.Sign(flipDy),
            $"expected opposite cy directions: plain={plainDy:G6} flip={flipDy:G6}");
        Assert.InRange(Math.Abs(plainDy + flipDy), 0, Math.Abs(plainDy) * 1e-9);

        // Clone / CopyFrom preserve FlipY.
        Assert.True(flipped.Clone().FlipY);
        var copy = FractalCamera.FromStrings("-0.5", "0.1", "3.5");
        copy.CopyFrom(flipped);
        Assert.True(copy.FlipY);
    }

    [Fact]
    public void CameraFromSceneCarriesFamilyFlipY()
    {
        var ship = new SceneSnapshot("-0.45", "-0.55", "3.5", 1.0,
            "burningship", "rainbow", "auto", 1);
        Assert.True(FractalCamera.FromScene(ship).FlipY);
        var mandel = new SceneSnapshot("-0.5", "0", "3.5", 1.0,
            "mandelbrot", "rainbow", "auto", 1);
        Assert.False(FractalCamera.FromScene(mandel).FlipY);
    }
}
