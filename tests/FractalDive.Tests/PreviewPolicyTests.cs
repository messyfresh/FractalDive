using FractalDive.Core;

namespace FractalDive.Tests;

public class PreviewPolicyTests
{
    [Theory]
    [InlineData(256, 256)]
    [InlineData(496, 400)]
    [InlineData(800, 400)]
    [InlineData(1776, 888)]
    [InlineData(20000, 10000)]
    public void InitialCapScalesWithFinalCap(int finalCap, int expected) =>
        Assert.Equal(expected, PreviewPolicy.InitialCap(finalCap));

    [Fact]
    public void InitialCapNeverExceedsFinalCap()
    {
        foreach (int finalCap in new[] { 1, 100, 399, 400, 401, 5000 })
            Assert.True(PreviewPolicy.InitialCap(finalCap) <= finalCap);
    }

    [Theory]
    [InlineData(400, 1776, 800)]
    [InlineData(888, 1776, 1776)]
    [InlineData(1776, 1776, 1776)]
    [InlineData(10000, 20000, 20000)]
    public void NextCapDoublesUpToFinalCap(int currentCap, int finalCap, int expected) =>
        Assert.Equal(expected, PreviewPolicy.NextCap(currentCap, finalCap));

    [Fact]
    public void HalfAtOrAboveCapIsSaturated()
    {
        double saturation = PreviewPolicy.Saturation([0, 5, 400, 401], 400);
        Assert.Equal(0.5, saturation);
        Assert.True(PreviewPolicy.IsSaturated(saturation));
    }

    [Fact]
    public void QuarterAtCapIsBelowThreshold()
    {
        double saturation = PreviewPolicy.Saturation([0, 1, 2, 400], 400);
        Assert.Equal(0.25, saturation);
        Assert.False(PreviewPolicy.IsSaturated(saturation));
    }

    [Fact]
    public void EmptyCountsHaveZeroSaturation() =>
        Assert.Equal(0.0, PreviewPolicy.Saturation([], 400));

    private static Task<RenderResult> FakeRender(int capUsed, int[] counts) =>
        Task.FromResult(new RenderResult(2, 2, counts, new float[4], new RenderStats("fake", capUsed, 0, 0, 0)));

    [Fact]
    public async Task UnsaturatedPreviewRendersOnce()
    {
        int calls = 0;
        var preview = await SmartPreview.RenderAsync((cap, _) =>
        {
            calls++;
            return FakeRender(cap, [0, 1, 2, 3]);
        }, 1776);

        Assert.Equal(1, calls);
        Assert.Equal(0, preview.DeepenSteps);
        Assert.Equal(888, preview.CapUsed);
        Assert.Equal(0.0, preview.Saturation);
    }

    [Fact]
    public async Task SaturatedPreviewStopsAtFinalCap()
    {
        var caps = new List<int>();
        var preview = await SmartPreview.RenderAsync((cap, _) =>
        {
            caps.Add(cap);
            return FakeRender(cap, [cap, cap, cap, cap]);
        }, 1776);

        Assert.Equal(new[] { 888, 1776 }, caps);
        Assert.Equal(1, preview.DeepenSteps);
        Assert.Equal(1776, preview.CapUsed);
        Assert.Equal(1.0, preview.Saturation);
    }

    [Fact]
    public async Task PreCancelledTokenStopsBeforeFirstRender()
    {
        var ct = new CancellationToken(canceled: true);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            SmartPreview.RenderAsync((_, _) => throw new InvalidOperationException("Unexpected render."), 1776, ct));
    }
}
