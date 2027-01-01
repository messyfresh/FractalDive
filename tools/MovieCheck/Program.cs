using System.Diagnostics;
using FractalDive.Core;

// MovieCheck — Round 5 acceptance harness. Drives the REAL movie engine
// (product renderer + FFmpeg) the way the app does, and prints the
// evidence Scout verifies:
//   MovieCheck acceptance [--policy keep|center] [--quality preview|final] [--out DIR] [--seconds 5]
//       Seahorse Valley 5 s / 30 fps / 1920x1080 movie from span 3.5e-6,
//       zooming x32 deeper toward the point at pixel (1440, 270).
//       Runs the grounded estimator first, prints estimate vs actual.
//   MovieCheck cancel [--out DIR]
//       Deep-target job (end span 3.5e-14) cancelled after 3 s; asserts
//       no final file, no temp file, log present.
static SceneSnapshot Scene(string x, string y, string span) =>
    new(x, y, span, CameraMath.ZoomForSpanString(span), "mandelbrot", "rainbow", "auto", 1);

string Arg(string name, string fallback)
{
    int i = Array.IndexOf(args, name);
    return i >= 0 && i + 1 < args.Length ? args[i + 1] : fallback;
}

string mode = args.Length > 0 ? args[0] : "acceptance";

if (mode == "acceptance")
{
    string qualityName = Arg("--quality", "final");
    if (args is [.., "--quality"] || qualityName is not ("preview" or "final"))
    {
        Console.Error.WriteLine("--quality requires preview or final.");
        return 2;
    }
    var quality = qualityName == "preview" ? RenderQuality.Preview : RenderQuality.Final;
    var policy = Arg("--policy", "keep") == "center"
        ? MovieCameraPolicy.CenterTheClick
        : MovieCameraPolicy.KeepClickedPointAtScreenPosition;
    string outDir = Arg("--out", MovieJobRunner.DefaultVideosDirectory);
    int seconds = int.Parse(Arg("--seconds", "5"));

    var scene = Scene("-0.743643887037151", "0.131825904205330", "0.0000035");
    var cam = FractalCamera.FromScene(scene);
    var endCam = FractalCamera.FromValues(cam.CenterX, cam.CenterY,
        cam.Span / BigFloat.FromInt(32, cam.Precision));
    var plan = MoviePlan.FromCamera(cam, scene, 1440, 270, 1920, 1080,
        fps: 30, frameCount: MoviePlan.FrameCountFor(30, seconds), policy, endCam.SpanString);

    Console.WriteLine($"PLAN policy={policy} frames={plan.FrameCount} endSpan={plan.EndSpan} quality={quality}");
    Console.WriteLine($"END  center=({plan.EndScene.CenterX}, {plan.EndScene.CenterY}) span={plan.EndScene.HorizontalSpan}");

    var renderer = new ComputeSharpRenderer();
    Console.WriteLine($"Renderer device: {renderer.DeviceName}, FP64={renderer.HasDoublePrecision}");

    var estSw = Stopwatch.StartNew();
    var estimate = await MovieEstimate.MeasureAsync(renderer, plan, quality);
    estSw.Stop();
    Console.WriteLine($"ESTIMATE {estimate.EstimatedSeconds:F1} s (measuring took {estSw.Elapsed.TotalSeconds:F1} s)");
    Console.WriteLine($"ESTIMATE-METHOD {estimate.Method}");

    var progress = new Progress<MovieProgress>(p =>
    {
        if (p.FramesDone % 15 == 0 || p.FramesDone == p.TotalFrames)
            Console.WriteLine($"  frame {p.FramesDone}/{p.TotalFrames} elapsed={p.Elapsed.TotalSeconds:F1}s " +
                              $"remaining~{p.EstimatedRemaining?.TotalSeconds:F0}s");
    });

    var runner = new MovieJobRunner(renderer);
    var wall = Stopwatch.StartNew();
    var result = await runner.RunAsync(plan, outDir, quality, estimate, progress);
    wall.Stop();

    Console.WriteLine($"RESULT success={result.Success} cancelled={result.Cancelled} encoder={result.EncoderUsed} " +
                      $"frames={result.FramesRendered} wall={wall.Elapsed.TotalSeconds:F2}s error={result.Error ?? "-"}");
    Console.WriteLine($"FILE {result.FinalPath ?? "(none)"}");
    Console.WriteLine($"LOG {result.LogPath}");
    if (result.Validation is { } v)
        Console.WriteLine($"FFPROBE codec={v.CodecName} {v.Width}x{v.Height} pix_fmt={v.PixFmt} " +
                          $"avg_frame_rate={v.AvgFrameRate} frames={v.FrameCount} duration={v.DurationSeconds:F3}");
    Console.WriteLine($"ESTIMATE-VS-ACTUAL estimate={estimate.EstimatedSeconds:F1}s actual-job={result.Elapsed.TotalSeconds:F1}s");
    return result.Success ? 0 : 1;
}

if (mode == "frames")
{
    // Render the acceptance plan's frames 0 / 74 / 149 directly and save
    // PNGs, for comparison against frames extracted from the encoded MP4
    // (the plan gate: first/middle/last frames match the planned scenes).
    string outDir = Arg("--out", @"C:\Projects\FractalDive-tools");
    Directory.CreateDirectory(outDir);
    var scene = Scene("-0.743643887037151", "0.131825904205330", "0.0000035");
    var cam = FractalCamera.FromScene(scene);
    var endCam = FractalCamera.FromValues(cam.CenterX, cam.CenterY,
        cam.Span / BigFloat.FromInt(32, cam.Precision));
    var plan = MoviePlan.FromCamera(cam, scene, 1440, 270, 1920, 1080,
        fps: 30, frameCount: 150,
        MovieCameraPolicy.KeepClickedPointAtScreenPosition, endCam.SpanString);
    var renderer = new ComputeSharpRenderer();
    foreach (int i in new[] { 0, 74, 149 })
    {
        var req = plan.RequestAt(i, RenderQuality.Final);
        var result = await renderer.RenderAsync(req);
        var bgra = Palettes.ColorizeToArray(result.Counts, result.Smooth, req.IterationCap, scene.PaletteId);
        string path = Path.Combine(outDir, $"round5-plan-frame{i}.png");
        await File.WriteAllBytesAsync(path, PngWriter.EncodeBgra(1920, 1080, bgra));
        Console.WriteLine($"FRAME {i} tier={result.Stats.Tier} ms={result.Stats.RenderMs:F0} -> {path}");
    }
    return 0;
}

if (mode == "cancel")
{
    string outDir = Arg("--out", Path.Combine(Path.GetTempPath(), "FractalDiveMovieCheck", "cancel"));
    if (Directory.Exists(outDir)) Directory.Delete(outDir, recursive: true);

    var scene = Scene("-0.743643887037151", "0.131825904205330", "0.0000035");
    var cam = FractalCamera.FromScene(scene);
    var plan = MoviePlan.FromCamera(cam, scene, 1440, 270, 1920, 1080,
        fps: 30, frameCount: 150,
        MovieCameraPolicy.KeepClickedPointAtScreenPosition, "3.5e-14");

    var runner = new MovieJobRunner(new ComputeSharpRenderer());
    using var cts = new CancellationTokenSource();
    var runTask = runner.RunAsync(plan, outDir, RenderQuality.Final, null, null, cts.Token);
    cts.CancelAfter(TimeSpan.FromSeconds(3));
    var finished = await Task.WhenAny(runTask, Task.Delay(TimeSpan.FromSeconds(240)));
    if (!ReferenceEquals(finished, runTask))
    {
        Console.WriteLine("CANCEL-FAIL job did not stop within 240 s");
        return 1;
    }
    var result = await runTask;
    string[] mp4s = Directory.Exists(outDir) ? Directory.GetFiles(outDir, "*.mp4") : ["<dir missing>"];
    string[] partials = Directory.Exists(outDir) ? Directory.GetFiles(outDir, "*.partial*") : ["<dir missing>"];
    Console.WriteLine($"CANCEL cancelled={result.Cancelled} success={result.Success} frames={result.FramesRendered} elapsed={result.Elapsed.TotalSeconds:F1}s");
    Console.WriteLine($"CANCEL mp4s={mp4s.Length} partials={partials.Length} logExists={File.Exists(result.LogPath)}");
    bool ok = result.Cancelled && !result.Success && result.FinalPath is null
              && mp4s.Length == 0 && partials.Length == 0 && File.Exists(result.LogPath);
    Console.WriteLine(ok ? "CANCEL-PASS" : "CANCEL-FAIL");
    return ok ? 0 : 1;
}

Console.WriteLine("usage: MovieCheck acceptance [--policy keep|center] [--quality preview|final] [--out DIR] [--seconds 5] | MovieCheck cancel [--out DIR]");
return 2;
