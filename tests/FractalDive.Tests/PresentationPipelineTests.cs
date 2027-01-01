using FractalDive.Core;

namespace FractalDive.Tests;

/// <summary>
/// Round 8 regression tests for the first hands-on bug (Scott + Cameron):
/// "when you zoom in a bit, during further zooms the screen goes black
/// and you can't see where you're zooming into. It also gets really
/// shaky."
///
/// Root cause (presentation layer): MainWindow and LabView read pointer
/// positions with GetPosition(theImage). Avalonia maps the point through
/// TransformToVisual — RenderTransform included — so while a gesture is
/// running (the image carries the frame-compensation transform) the app
/// was fed pixels of the DISPLAYED frame and treated them as pixels of
/// the CURRENT camera. A perfectly stationary cursor over an anchored
/// zoom survives that (anchor invariance), but the moment the pointer
/// moves mid-gesture — repositioning to aim, panning, double-tapping —
/// the anchor/grab point is computed from the wrong frame's pixel: the
/// view zooms toward a point the user is not pointing at, the content
/// under the cursor slides (shake), and repeated input walks the view
/// off its target into blank exterior or the palette-black interior
/// ("goes black"). The fix reads positions against the untransformed
/// canvas host. These tests lock the contract the fixed pipeline
/// relies on:
///   1. with host-space input, the anchored complex point stays under
///      the same host pixel for a whole continuous wheel-zoom gesture,
///      through the app's own FrameTransform presentation math, and the
///      gesture ends exactly on its target span;
///   2. the old displayed-frame-space input demonstrably walks the
///      anchor (the mechanism, pinned in executable form);
///   3. the preview frames the pipeline presents along such a zoom are
///      never blank/uniform, including across the span-0.01 tier
///      boundary into the rescaled-FP32 perturbation preview, and at
///      genuinely deep spans (1e-4 / 1e-6 / 1e-9) on the Seahorse
///      spiral — the frames Scott's refined report ("once I'm deeper
///      the screen goes black again while zooming") depends on. The
///      deep-black mechanism itself was pipeline starvation: every
///      150 ms throttle tick cancelled the in-flight render and bumped
///      the generation, so slower deep previews never landed; the
///      pipeline now coalesces requests (MainViewModel.RequestRender).
/// </summary>
[Collection("GpuTests")]
public class PresentationPipelineTests
{
    private const int W = 1280, H = 540;
    private const double HostPx = 549, HostPy = 270;

    /// <summary>Inverse of FractalCamera.PixelToComplex (double-narrowed; test spans only).</summary>
    private static (double Px, double Py) ComplexToPixel(FractalCamera cam, BigFloat x, BigFloat y)
    {
        double span = cam.Span.ToDouble();
        double spanY = span * H / W;
        double px = ((x - cam.CenterX).ToDouble() / span + 0.5) * W - 0.5;
        double py = (0.5 - (y - cam.CenterY).ToDouble() / spanY) * H - 0.5;
        return (px, py);
    }

    [Fact]
    public void ContinuousWheelZoom_AnchorStaysUnderCursor_ThroughTransformFeedback()
    {
        var camera = FractalCamera.FromStrings("-0.5", "0", "3.5");
        var (anchorX, anchorY) = camera.PixelToComplex(HostPx, HostPy, W, H);
        var displayed = camera.Clone();

        // 40 notches at factor 1.2 (a fast spin), animated with the app's
        // clock-driven step (16.7 ms ticks, tau ~ 65 ms).
        var targetSpan = camera.Span
            * BigFloat.FromDouble(Math.Pow(1.2, -40), camera.Precision);
        double logTgt = targetSpan.Log2Approx();

        bool settled = false;
        for (int tick = 0; tick < 600 && !settled; tick++)
        {
            double logCur = camera.Log2Span();
            double diff = logTgt - logCur;
            if (Math.Abs(diff) < 0.002)
            {
                camera.ZoomKeepingAnchor(anchorX, anchorY, HostPx, HostPy, W, H, targetSpan);
                settled = true;
            }
            else
            {
                // The fixed input contract: the anchor is recomputed from
                // the CURRENT camera at the SAME host pixel — it must be
                // the same complex point on every tick.
                var (ax, ay) = camera.PixelToComplex(HostPx, HostPy, W, H);
                Assert.Equal(anchorX.ToDecimalString(15), ax.ToDecimalString(15));
                Assert.Equal(anchorY.ToDecimalString(15), ay.ToDecimalString(15));
                double step = diff * (1.0 - Math.Exp(-16.7 / 65.0));
                camera.ZoomKeepingAnchor(ax, ay, HostPx, HostPy, W, H,
                    camera.SpanFromLog2(logCur + step));
            }

            // What the screen shows for the anchor point, through the
            // app's own presentation transform (last landed frame mapped
            // onto the current camera), stays at the host pixel.
            var (scale, tx, ty) = FrameTransform.Compute(
                displayed.CenterXString, displayed.CenterYString, displayed.SpanString,
                camera.CenterXString, camera.CenterYString, camera.SpanString, W, H);
            var (fx, fy) = ComplexToPixel(displayed, anchorX, anchorY);
            double sx = scale * fx + tx, sy = scale * fy + ty;
            Assert.True(Math.Abs(sx - HostPx) <= 2.0,
                $"tick {tick}: anchor screen x {sx:F2} vs host {HostPx}");
            Assert.True(Math.Abs(sy - HostPy) <= 2.0,
                $"tick {tick}: anchor screen y {sy:F2} vs host {HostPy}");

            // A fresh frame lands every ~10 ticks and becomes displayed.
            if (tick % 10 == 9) displayed = camera.Clone();
        }
        Assert.True(settled, "animation did not settle within 600 ticks");

        // The gesture ends exactly on the target span.
        double ratio = (camera.Span / targetSpan).ToDouble();
        Assert.InRange(ratio, 1 - 1e-9, 1 + 1e-9);
    }

    [Fact]
    public void DisplayedFrameSpaceInput_WouldWalkTheAnchor()
    {
        // The pre-fix defect, pinned. Mid-gesture the displayed frame lags
        // the camera (scale 8 here). The user moves the pointer to a new
        // host point H2, aiming at the feature they SEE there. What they
        // see at H2 is the displayed frame's pixel u = M^-1(H2). The old
        // code received u from GetPosition(image) and fed it to the
        // CURRENT camera as if it were a current-view pixel — anchoring
        // the zoom at u instead of H2, an error of |u - H2| that grows
        // with the transform's scale gap (hundreds of px here). Pan
        // deltas and double-tap anchors went through the same wrong
        // space. (A stationary cursor over an anchored zoom is the one
        // safe case: there u == H, by anchor invariance.)
        var displayed = FractalCamera.FromStrings("-0.5", "0", "3.5");
        var camera = FractalCamera.FromStrings("-0.5", "0", "3.5");
        var (ax, ay) = camera.PixelToComplex(HostPx, HostPy, W, H);
        camera.ZoomKeepingAnchor(ax, ay, HostPx, HostPy, W, H,
            camera.Span * BigFloat.FromDouble(1.0 / 8.0, camera.Precision));

        var (scale, tx, ty) = FrameTransform.Compute(
            displayed.CenterXString, displayed.CenterYString, displayed.SpanString,
            camera.CenterXString, camera.CenterYString, camera.SpanString, W, H);
        Assert.InRange(scale, 7.9, 8.1);

        const double h2x = 900, h2y = 400;
        double ux = (h2x - tx) / scale, uy = (h2y - ty) / scale;
        double err = Math.Sqrt((ux - h2x) * (ux - h2x) + (uy - h2y) * (uy - h2y));
        Assert.True(err > 50,
            $"expected the old input mapping to displace the anchor by >50 px, got {err:F1}");

        // The fixed read anchors exactly the point the user sees at H2:
        // the displayed frame's point at u and the current camera's point
        // at H2 are the same complex point (that identity is the
        // transform's defining property).
        var (seenX, seenY) = displayed.PixelToComplex(ux, uy, W, H);
        var (fixedX, fixedY) = camera.PixelToComplex(h2x, h2y, W, H);
        Assert.Equal(seenX.ToDecimalString(12), fixedX.ToDecimalString(12));
        Assert.Equal(seenY.ToDecimalString(12), fixedY.ToDecimalString(12));
    }

    [Theory]
    [InlineData("1")]
    [InlineData("0.3")]
    [InlineData("0.05")]
    [InlineData("0.008")]
    [InlineData("0.002")]
    public async Task ZoomPathPreviewFrames_AreNeverBlank(string targetSpan)
    {
        // Home onto the boundary from the default view (see HomeToSpan),
        // then render the preview at the target span. The original
        // version anchored the path on host pixel (549,270), whose
        // complex point sits in the cardioid neck: oracle-verified
        // all-interior at spans 0.3/0.05/0.008/0.002, so those frames
        // were correctly uniform - the geography was wrong, not the
        // renderer. A boundary-centred frame contains set and non-set
        // at every scale, which is what "never blank" has to mean.
        var renderer = new ComputeSharpRenderer();
        Assert.True(renderer.HasDoublePrecision, "bench GPU must expose FP64");
        var start = FractalCamera.FromStrings("-0.5", "0", "3.5");
        var camera = await HomeToSpan(renderer, start, targetSpan);

        const int w = 480, h = 270;
        int cap = Math.Min(IterationPolicy.CapForZoom(camera.ZoomRatio()), 400);
        var result = await renderer.RenderAsync(new RenderRequest(
            camera.CenterXString, camera.CenterYString, camera.SpanString,
            w, h, cap, RenderQuality.Preview));

        var bgra = Palettes.ColorizeToArray(result.Counts, result.Smooth, cap, Palettes.Rainbow.Id);
        var colors = new HashSet<int>();
        int interior = 0;
        for (int i = 0; i < result.Counts.Length; i++)
        {
            colors.Add(BitConverter.ToInt32(bgra, i * 4));
            if (result.Counts[i] >= cap || result.Smooth[i] < 0) interior++;
        }
        double interiorFrac = (double)interior / result.Counts.Length;
        Assert.True(colors.Count >= 40,
            $"span {targetSpan}: only {colors.Count} distinct colors - blank/uniform frame");
        Assert.True(interiorFrac is >= 0.02 and <= 0.90,
            $"span {targetSpan}: interior fraction {interiorFrac:P0} - no real structure");
    }

    [Theory]
    [InlineData("0.0001")]
    [InlineData("0.000001")]
    [InlineData("0.000000001")]
    public async Task DeepZoomPreviewFrames_AreNeverBlank(string targetSpan)
    {
        // Round 8, second symptom report: "once I'm deeper the screen
        // goes black again while zooming in." The deep preview tier is
        // the rescaled-FP32 perturbation path (span <= 0.01). These are
        // the frames that must keep landing mid-gesture at depth, so
        // they must contain real structure at a natural deep target.
        // The pre-fix pipeline starved these frames entirely
        // (cancel-and-discard on every 150 ms throttle tick - see
        // MainViewModel.RequestRender); this test pins that the frames
        // themselves are worth landing. A uniform/black frame fails on
        // distinct colors alone.
        //
        // The camera starts on the Seahorse Valley spiral centre (a
        // Misiurewicz point) at span 1e-4 and homes onto the boundary
        // for the deeper spans: the spiral centre itself sits inside
        // its minibrot at 1e-6/1e-9 (oracle-verified all-interior at
        // cap 400), so a fixed-centre frame there is correctly uniform
        // and cannot pin anything about the pipeline.
        var renderer = new ComputeSharpRenderer();
        Assert.True(renderer.HasDoublePrecision, "bench GPU must expose FP64");
        var start = FractalCamera.FromStrings(
            "-0.743643887030521", "0.131825904205330", "0.0001");
        var camera = await HomeToSpan(renderer, start, targetSpan);

        const int w = 480, h = 270;
        int cap = Math.Min(IterationPolicy.CapForZoom(camera.ZoomRatio()), 400);
        var result = await renderer.RenderAsync(new RenderRequest(
            camera.CenterXString, camera.CenterYString, camera.SpanString,
            w, h, cap, RenderQuality.Preview));
        Assert.Equal("perturbation-rescaled-fp32", result.Stats.Tier);

        var bgra = Palettes.ColorizeToArray(result.Counts, result.Smooth, cap, Palettes.Rainbow.Id);
        var colors = new HashSet<int>();
        int interior = 0;
        for (int i = 0; i < result.Counts.Length; i++)
        {
            colors.Add(BitConverter.ToInt32(bgra, i * 4));
            if (result.Counts[i] >= cap || result.Smooth[i] < 0) interior++;
        }
        double interiorFrac = (double)interior / result.Counts.Length;
        Assert.True(colors.Count >= 40,
            $"span {targetSpan}: only {colors.Count} distinct colors - blank/uniform frame");
        Assert.True(interiorFrac <= 0.98,
            $"span {targetSpan}: interior fraction {interiorFrac:P0} - frame is effectively all black interior");
        Assert.True(interiorFrac >= 0.001,
            $"span {targetSpan}: interior fraction {interiorFrac:P1} - no set structure in frame");
    }

    // ----- Boundary homing (Round 8 resume) -----
    //
    // FindBoundaryCentre renders the current camera and returns the
    // complex coordinate of a boundary pixel: an interior pixel next
    // to a fast-escaping one, on the fattest edge available (see the
    // selection comment inside), so the next, smaller frame is
    // guaranteed to straddle the boundary.
    // HomeToSpan centres on that point and shrinks the span in steps
    // of at most 100x, so the boundary (within one pixel of the anchor
    // at the previous scale) always stays inside the next frame. This
    // is the same self-calibrating anchor search RendererCheck's
    // --family mode uses; it replaces hand-picked coordinates, two of
    // which proved to be all-interior views when the gate finally ran.

    private static async Task<(string Cx, string Cy)> FindBoundaryCentre(
        ComputeSharpRenderer renderer, FractalCamera camera, int cap)
    {
        const int w = 480, h = 270;
        var result = await renderer.RenderAsync(new RenderRequest(
            camera.CenterXString, camera.CenterYString, camera.SpanString,
            w, h, cap, RenderQuality.Preview));
        var counts = result.Counts;
        // Anchor on the INTERIOR side of the boundary, on a fat edge:
        // an interior pixel next to a fast-escaping pixel, preferring
        // the pixel whose 5x5 neighbourhood is most interior (a
        // cardioid/bulb edge, not a hair-thin filament or the antenna
        // spike - centring on those leaves the set outside the next
        // frame entirely, as the first version of this search proved).
        int best = -1, bestFat = -1, bestEsc = int.MaxValue;
        long bestDist = long.MaxValue;
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            if (counts[y * w + x] < cap) continue;
            int esc = int.MaxValue;
            if (x + 1 < w) { int r = counts[y * w + x + 1]; if (r >= 10 && r < cap && r < esc) esc = r; }
            if (x > 0) { int l = counts[y * w + x - 1]; if (l >= 10 && l < cap && l < esc) esc = l; }
            if (y + 1 < h) { int b = counts[(y + 1) * w + x]; if (b >= 10 && b < cap && b < esc) esc = b; }
            if (y > 0) { int t = counts[(y - 1) * w + x]; if (t >= 10 && t < cap && t < esc) esc = t; }
            if (esc == int.MaxValue) continue;
            int fat = 0;
            for (int yy = Math.Max(0, y - 2); yy <= Math.Min(h - 1, y + 2); yy++)
            for (int xx = Math.Max(0, x - 2); xx <= Math.Min(w - 1, x + 2); xx++)
                if (counts[yy * w + xx] >= cap) fat++;
            long dx = x - w / 2, dy = y - h / 2, d = dx * dx + dy * dy;
            if (fat > bestFat || (fat == bestFat && (esc < bestEsc || (esc == bestEsc && d < bestDist))))
            {
                best = y * w + x;
                bestFat = fat;
                bestEsc = esc;
                bestDist = d;
            }
        }
        Assert.True(best >= 0,
            $"no boundary pixel found at centre ({camera.CenterXString},{camera.CenterYString}) span {camera.SpanString}");
        int bx = best % w, by = best / w;
        var (px, py) = camera.PixelToComplex(bx, by, w, h);
        return (px.ToDecimalString(40), py.ToDecimalString(40));
    }

    private static async Task<FractalCamera> HomeToSpan(
        ComputeSharpRenderer renderer, FractalCamera start, string targetSpan)
    {
        var camera = start;
        var target = BigFloat.Parse(targetSpan, camera.Precision);
        while ((camera.Span / target).ToDouble() > 1.0)
        {
            int cap = Math.Min(IterationPolicy.CapForZoom(camera.ZoomRatio()), 400);
            var (bcx, bcy) = await FindBoundaryCentre(renderer, camera, cap);
            double ratio = (camera.Span / target).ToDouble();
            string nextSpan = ratio <= 100.0
                ? targetSpan
                : (camera.Span * BigFloat.FromDouble(0.01, camera.Precision)).ToDecimalString(20);
            camera = FractalCamera.FromStrings(bcx, bcy, nextSpan);
        }
        return camera;
    }
}
