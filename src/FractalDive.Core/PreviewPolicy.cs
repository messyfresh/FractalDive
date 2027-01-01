namespace FractalDive.Core;

/// <summary>
/// Round 9 showed that a flat 400-iteration cap painted slow-escape halos pure black
/// mid-gesture. Scott's view had escape counts in (400, 800] and a final cap of 1776.
/// Start at half the final cap, floored at 400 and never above the final cap.
/// Saturation is the fraction of unresolved pixels whose iteration counts reach
/// or exceed the cap. Measuring counts keeps the decision independent of color.
/// Double the cap while saturation is at least 0.5. Stop when the preview resolves
/// below that threshold, the final cap is reached (genuinely interior pixels can
/// legitimately remain black), or <see cref="MaxDeepenSteps"/> is exhausted.
/// </summary>
public static class PreviewPolicy
{
    public const int MinPreviewCap = 400;
    public const double SaturationThreshold = 0.5;
    public const int MaxDeepenSteps = 4;

    public static int InitialCap(int finalCap) =>
        Math.Min(finalCap, Math.Max(MinPreviewCap, finalCap / 2));

    public static int NextCap(int currentCap, int finalCap) =>
        Math.Min(finalCap, currentCap * 2);

    public static double Saturation(int[] counts, int capUsed)
    {
        if (counts.Length == 0) return 0.0;

        int unresolved = 0;
        foreach (int count in counts)
            if (count >= capUsed) unresolved++;

        return (double)unresolved / counts.Length;
    }

    public static bool IsSaturated(double saturation) => saturation >= SaturationThreshold;
}

public sealed record SmartPreviewResult(RenderResult Result, int CapUsed, int DeepenSteps, double Saturation);

public static class SmartPreview
{
    /// <summary>
    /// Returns only the terminal preview so a saturated intermediate frame is never
    /// presented. The caller keeps the previous frame visible via the Round 8 transform.
    /// </summary>
    public static async Task<SmartPreviewResult> RenderAsync(
        Func<int, CancellationToken, Task<RenderResult>> renderAtCap, int finalCap,
        CancellationToken ct = default)
    {
        int cap = PreviewPolicy.InitialCap(finalCap);
        int steps = 0;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var result = await renderAtCap(cap, ct);
            double saturation = PreviewPolicy.Saturation(result.Counts, cap);
            if (!PreviewPolicy.IsSaturated(saturation) || cap >= finalCap || steps >= PreviewPolicy.MaxDeepenSteps)
                return new SmartPreviewResult(result, cap, steps, saturation);

            cap = PreviewPolicy.NextCap(cap, finalCap);
            steps++;
        }
    }

    public static Task<SmartPreviewResult> RenderAsync(IFractalRenderer renderer,
        RenderRequest baseRequest, int finalCap, CancellationToken ct = default) =>
        RenderAsync((c, token) => renderer.RenderAsync(
            baseRequest with { IterationCap = c, Quality = RenderQuality.Preview }, token), finalCap, ct);
}
