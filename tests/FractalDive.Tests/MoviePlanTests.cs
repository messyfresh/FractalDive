using FractalDive.Core;

namespace FractalDive.Tests;

public class MoviePlanTests
{
    private const int Width = 1920, Height = 1080;
    private const double PixelX = 1440, PixelY = 270;
    private const string EndSpan = "0.000000109375";
    private const MovieCameraPolicy Anchored = MovieCameraPolicy.KeepClickedPointAtScreenPosition;
    private static readonly SceneSnapshot Start = new(
        "-0.743643887037151", "0.131825904205330", "0.0000035",
        CameraMath.ZoomForSpanString("0.0000035"), "mandelbrot", "rainbow", "auto", 1);

    private static MoviePlan Plan(MovieCameraPolicy policy = Anchored) =>
        MoviePlan.FromCamera(FractalCamera.FromScene(Start), Start, PixelX, PixelY,
            Width, Height, 30, 150, policy, EndSpan);

    [Theory]
    [InlineData(30, 5.0, 150)]
    [InlineData(30, 10.0, 300)]
    [InlineData(24, 7.0, 168)]
    [InlineData(30, 2.5, 75)]
    [InlineData(30, 0.01, 2)]
    public void FrameCountFor(int fps, double seconds, int expected) =>
        Assert.Equal(expected, MoviePlan.FrameCountFor(fps, seconds));

    [Theory]
    [InlineData(Anchored)]
    [InlineData(MovieCameraPolicy.CenterTheClick)]
    public void FirstFrameIsStartVerbatim(MovieCameraPolicy policy) =>
        Assert.Same(Start, Plan(policy).FrameAt(0));

    private static void AssertLiveZoom(SceneSnapshot start, double x, double y,
        string endSpan, SceneSnapshot actual)
    {
        var camera = FractalCamera.FromScene(start);
        var point = camera.PixelToComplex(x, y, Width, Height);
        camera.ZoomKeepingAnchor(point.X, point.Y, x, y, Width, Height,
            BigFloat.Parse(endSpan, camera.Precision));
        Assert.Equal(camera.CenterXString, actual.CenterX);
        Assert.Equal(camera.CenterYString, actual.CenterY);
        Assert.Equal(camera.SpanString, actual.HorizontalSpan);
    }

    [Fact]
    public void DefaultPolicyFinalFrameMatchesLiveAnchoredZoom() =>
        AssertLiveZoom(Start, PixelX, PixelY, EndSpan, Plan().FrameAt(149));

    [Fact]
    public void DefaultPolicyKeepsPointAtSamePixel()
    {
        var plan = Plan();
        var point = FractalCamera.FromScene(Start).PixelToComplex(PixelX, PixelY, Width, Height);
        foreach (int i in new[] { 1, 37, 74, 148, 149 })
        {
            var camera = FractalCamera.FromScene(plan.FrameAt(i));
            var actual = camera.PixelToComplex(PixelX, PixelY, Width, Height);
            Assert.True(Math.Abs(((actual.X - point.X) / camera.Span).ToDouble()) < 1e-9);
            Assert.True(Math.Abs(((actual.Y - point.Y) / camera.SpanY(Width, Height)).ToDouble()) < 1e-9);
        }
    }

    [Fact]
    public void CenterPolicyEndsOnTheClick()
    {
        var start = FractalCamera.FromScene(Start);
        var point = start.PixelToComplex(PixelX, PixelY, Width, Height);
        var end = FractalCamera.FromScene(Plan(MovieCameraPolicy.CenterTheClick).FrameAt(149));
        var span = BigFloat.Parse(EndSpan, end.Precision);
        Assert.True(Math.Abs(((end.CenterX - point.X) / span).ToDouble()) < 1e-12);
        Assert.True(Math.Abs(((end.CenterY - point.Y) / span).ToDouble()) < 1e-12);
        Assert.True(Math.Abs(((end.Span - span) / span).ToDouble()) < 1e-30);

        // The click is 480.5 pixels right and 269.5 pixels above the starting center.
        Assert.Equal(480.5 / Width, ((end.CenterX - start.CenterX) / start.Span).ToDouble(), 12);
        Assert.Equal(269.5 / Height, ((end.CenterY - start.CenterY) / start.SpanY(Width, Height)).ToDouble(), 12);
    }

    [Fact]
    public void SpansDecreaseMonotonically()
    {
        var plan = Plan();
        BigFloat SpanAt(int index) => BigFloat.Parse(plan.FrameAt(index).HorizontalSpan, 256);
        var first = SpanAt(0);
        var previous = first;
        foreach (int i in new[] { 25, 50, 75, 100, 125, 149 })
        {
            var current = SpanAt(i);
            Assert.True(current.CompareTo(previous) < 0);
            previous = current;
        }
        double meanRatio = Math.Sqrt((BigFloat.Parse(EndSpan, 256) / first).ToDouble());
        Assert.True(Math.Abs((SpanAt(75) / first).ToDouble() / meanRatio - 1) < 0.02);
    }

    [Fact]
    public void DurationIsFrameCountOverFps()
    {
        var plan = Plan();
        Assert.Equal(5.0, plan.DurationSeconds);
        Assert.Equal(plan.FrameAt(149), plan.EndScene);
    }

    [Fact]
    public void DeepPlanStaysExact()
    {
        var start = new SceneSnapshot("-2", "0", "3.5e-20", CameraMath.ZoomForSpanString("3.5e-20"),
            "mandelbrot", "rainbow", "auto", 1);
        var plan = MoviePlan.FromCamera(FractalCamera.FromScene(start), start, 960, 540,
            Width, Height, 30, 150, Anchored, "3.5e-25");
        Assert.Same(start, plan.FrameAt(0));
        AssertLiveZoom(start, 960, 540, "3.5e-25", plan.FrameAt(149));
    }
}
