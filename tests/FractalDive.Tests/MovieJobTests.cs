using FractalDive.Core;

namespace FractalDive.Tests;

/// <summary>
/// Round 5 movie-engine tests: a real (small) end-to-end encode through
/// the product renderer + FFmpeg, the estimator's grounding measurement,
/// and the cancel discipline — a cancelled job leaves no movie, no temp
/// file, and untouched app state. GPU + FFmpeg tests: they follow the
/// same conventions as the existing renderer tests. If FFmpeg is absent
/// the encode tests return early (documented absence, not a pass claim).
/// </summary>
[Collection("GpuTests")]
public class MovieJobTests
{
    private static SceneSnapshot Scene(string x, string y, string span, string palette = "rainbow") =>
        new(x, y, span, CameraMath.ZoomForSpanString(span), "mandelbrot", palette, "auto", 1);

    private static string EndSpanFor(SceneSnapshot scene, double divisor)
    {
        var cam = FractalCamera.FromValues(
            BigFloat.Parse(scene.CenterX, 512), BigFloat.Parse(scene.CenterY, 512),
            BigFloat.Parse(scene.HorizontalSpan, 512) / BigFloat.FromInt((int)divisor, 512));
        return cam.SpanString;
    }

    [Fact]
    public async Task SmallMovie_EndToEnd_ValidatesAgainstPlan()
    {
        if (FfmpegLocator.FindFfmpeg() is null || FfmpegLocator.FindFfprobe() is null)
            return; // no FFmpeg on this machine: nothing to verify against

        var scene = Scene("-0.5", "0", "3.5");
        var cam = FractalCamera.FromScene(scene);
        var plan = MoviePlan.FromCamera(cam, scene, 360, 90, 480, 270,
            fps: 30, frameCount: MoviePlan.FrameCountFor(30, 1.0),
            MovieCameraPolicy.KeepClickedPointAtScreenPosition, EndSpanFor(scene, 8));
        Assert.Equal(30, plan.FrameCount);

        string dir = Path.Combine(Path.GetTempPath(), "FractalDiveTests", Guid.NewGuid().ToString("N"));
        var runner = new MovieJobRunner(new ComputeSharpRenderer());
        var result = await runner.RunAsync(plan, dir, RenderQuality.Final);

        Assert.True(result.Success, result.Error ?? "no error recorded");
        Assert.False(result.Cancelled);
        Assert.NotNull(result.FinalPath);
        Assert.True(File.Exists(result.FinalPath));
        Assert.Equal(30, result.FramesRendered);
        Assert.True(File.Exists(result.LogPath));
        string log = await File.ReadAllTextAsync(result.LogPath);
        Assert.Contains("Encoder:", log);

        var v = result.Validation!;
        Assert.Equal("h264", v.CodecName);
        Assert.Equal(480, v.Width);
        Assert.Equal(270, v.Height);
        Assert.Equal("yuv420p", v.PixFmt);
        Assert.Equal("30/1", v.AvgFrameRate);
        Assert.Equal(30, v.FrameCount);
        Assert.True(Math.Abs(v.DurationSeconds - 1.0) <= 1.0 / 30 + 0.02,
            $"duration {v.DurationSeconds} not within one frame of 1.0 s");
        Assert.Null(MovieJobRunner.ValidateAgainstPlan(v, plan));
    }

    [Fact]
    public async Task Estimate_MeasuresRealFrames_AndPredicts()
    {
        var scene = Scene("-0.5", "0", "3.5");
        var cam = FractalCamera.FromScene(scene);
        var plan = MoviePlan.FromCamera(cam, scene, 240, 135, 480, 270,
            fps: 30, frameCount: 30,
            MovieCameraPolicy.CenterTheClick, EndSpanFor(scene, 8));

        var estimate = await MovieEstimate.MeasureAsync(
            new ComputeSharpRenderer(), plan, RenderQuality.Final);

        Assert.True(estimate.StartFrameMs > 0);
        Assert.True(estimate.EndFrameMs > 0);
        Assert.True(estimate.EstimatedSeconds > 0);
        Assert.Contains("measured frame 0", estimate.Method);
        Assert.True(estimate.PredictRemainingMs(plan, 0) > estimate.PredictRemainingMs(plan, 29));
        Assert.True(estimate.PredictRemainingMs(plan, 30) >= 1000); // encode allowance remains
    }

    [Fact]
    public async Task CancelledMovie_LeavesNoFinalFile_AndStateUntouched()
    {
        if (FfmpegLocator.FindFfmpeg() is null || FfmpegLocator.FindFfprobe() is null)
            return;

        // State invariant: the job engine never touches the scene store.
        string dbDir = Path.Combine(Path.GetTempPath(), "FractalDiveTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dbDir);
        var known = Scene("-0.743643887037151", "0.131825904205330", "0.0000035", "ocean");
        using (var store = new SceneStore(Path.Combine(dbDir, "state.db")))
        {
            store.SaveScene(known);
        }

        // Deep target: the plan dives from span 3.5e-6 to 3.5e-14, deep
        // enough that 150 frames cannot finish before the cancel lands.
        var start = Scene("-0.743643887037151", "0.131825904205330", "0.0000035");
        var cam = FractalCamera.FromScene(start);
        var plan = MoviePlan.FromCamera(cam, start, 360, 90, 480, 270,
            fps: 30, frameCount: 150,
            MovieCameraPolicy.KeepClickedPointAtScreenPosition, "3.5e-14");

        string dir = Path.Combine(Path.GetTempPath(), "FractalDiveTests", Guid.NewGuid().ToString("N"));
        var runner = new MovieJobRunner(new ComputeSharpRenderer());
        using var cts = new CancellationTokenSource();
        var runTask = runner.RunAsync(plan, dir, RenderQuality.Final, null, null, cts.Token);
        cts.CancelAfter(TimeSpan.FromMilliseconds(1500));

        var finished = await Task.WhenAny(runTask, Task.Delay(TimeSpan.FromSeconds(180)));
        Assert.True(ReferenceEquals(finished, runTask), "job did not stop within 180 s of cancellation");
        var result = await runTask;

        Assert.True(result.Cancelled, $"expected a cancelled result, got success={result.Success} error={result.Error}");
        Assert.False(result.Success);
        Assert.Null(result.FinalPath);
        Assert.True(result.FramesRendered < 150, $"all frames rendered despite cancel ({result.FramesRendered})");
        Assert.Empty(Directory.GetFiles(dir, "*.mp4"));
        Assert.Empty(Directory.GetFiles(dir, "*.partial*"));
        Assert.True(File.Exists(result.LogPath), "job log should survive a cancel");

        using var store2 = new SceneStore(Path.Combine(dbDir, "state.db"));
        Assert.Equal(known, store2.LoadCurrent());
    }
}
