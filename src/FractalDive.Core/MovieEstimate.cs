using System.Diagnostics;

namespace FractalDive.Core;

/// <summary>
/// A grounded time estimate for a movie job (Round 5): measured, not
/// guessed. <see cref="MeasureAsync"/> renders ONE real frame at the
/// plan's start span and ONE at its end span, at the job's size and
/// quality tier — for a slow tier (e.g. double-double perturbation,
/// minutes per frame) that end-frame measurement IS the honest cost of
/// knowing. Per-frame cost for the frames in between is interpolated
/// linearly in log2(span) between the two measurements (render cost in
/// this app tracks depth/cap, which tracks log span), and an encode
/// allowance of 1 s + 15 ms/frame is added (NVENC wrote 150 frames in
/// ~2 s end-to-end in the Round 1 benchmark). The method string states
/// all of this in the job log.
/// </summary>
public sealed record MovieEstimate(
    double EstimatedSeconds,
    double StartFrameMs,
    double EndFrameMs,
    string Method)
{
    public const double EncodeFixedSeconds = 1.0;
    public const double EncodePerFrameSeconds = 0.015;

    /// <summary>Predicted render time for one frame, by log-span interpolation between the measured endpoints.</summary>
    public double PredictFrameMs(MoviePlan plan, int frameIndex)
    {
        if (plan.FrameCount <= 1) return StartFrameMs;
        double l0 = Log2Span(plan.FrameAt(0));
        double l1 = Log2Span(plan.FrameAt(plan.FrameCount - 1));
        if (Math.Abs(l0 - l1) < 1e-9) return (StartFrameMs + EndFrameMs) / 2.0;
        double li = Log2Span(plan.FrameAt(frameIndex));
        double frac = Math.Clamp((l0 - li) / (l0 - l1), 0.0, 1.0);
        return Math.Max(0.0, StartFrameMs + (EndFrameMs - StartFrameMs) * frac);
    }

    /// <summary>Predicted time to render frames [nextFrame, FrameCount) plus the encode allowance.</summary>
    public double PredictRemainingMs(MoviePlan plan, int nextFrame)
    {
        double ms = 0;
        for (int i = Math.Max(0, nextFrame); i < plan.FrameCount; i++)
            ms += PredictFrameMs(plan, i);
        return ms + (EncodeFixedSeconds + EncodePerFrameSeconds * plan.FrameCount) * 1000.0;
    }

    private static double Log2Span(SceneSnapshot scene) =>
        BigFloat.Parse(scene.HorizontalSpan, 128).Log2Approx();

    /// <summary>
    /// Measure the two endpoint frames of the plan with the given
    /// renderer at the given quality, then build the estimate.
    /// </summary>
    public static async Task<MovieEstimate> MeasureAsync(
        IFractalRenderer renderer, MoviePlan plan, RenderQuality quality,
        CancellationToken cancellationToken = default)
    {
        var sw = Stopwatch.StartNew();
        await renderer.RenderAsync(plan.RequestAt(0, quality), cancellationToken);
        sw.Stop();
        double startMs = sw.Elapsed.TotalMilliseconds;

        sw.Restart();
        await renderer.RenderAsync(plan.RequestAt(plan.FrameCount - 1, quality), cancellationToken);
        sw.Stop();
        double endMs = sw.Elapsed.TotalMilliseconds;

        var probe = new MovieEstimate(0, startMs, endMs, "");
        double totalMs = probe.PredictRemainingMs(plan, 0);
        string method =
            $"measured frame 0 ({startMs:F0} ms) and frame {plan.FrameCount - 1} ({endMs:F0} ms) " +
            $"at {plan.Width}x{plan.Height} quality={quality}; per-frame cost interpolated linearly " +
            $"in log2(span) between them; plus encode allowance {EncodeFixedSeconds:F0} s + " +
            $"{EncodePerFrameSeconds * 1000:F0} ms/frame";
        return probe with { EstimatedSeconds = totalMs / 1000.0, Method = method };
    }
}
