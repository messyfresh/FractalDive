using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;

namespace FractalDive.Core;

/// <summary>Progress snapshot for a running movie job (frames are the unit Cameron sees).</summary>
public sealed record MovieProgress(
    int FramesDone, int TotalFrames, TimeSpan Elapsed, TimeSpan? EstimatedRemaining);

/// <summary>The ffprobe facts about a finished encode, checked against the frozen plan.</summary>
public sealed record MovieValidation(
    string CodecName, int Width, int Height, string PixFmt,
    string AvgFrameRate, int FrameCount, double DurationSeconds);

/// <summary>Outcome of a movie job. A job that did not fully succeed never produces a FinalPath.</summary>
public sealed record MovieJobResult(
    bool Success, bool Cancelled, string? FinalPath, string LogPath,
    string EncoderUsed, int FramesRendered, TimeSpan Elapsed,
    string? Error, MovieValidation? Validation);

/// <summary>
/// The Round 5 movie engine: renders a frozen <see cref="MoviePlan"/>
/// frame by frame at the plan's quality tier and streams the BGRA frames
/// through a bounded queue (3 frames) into FFmpeg's stdin — NVENC H.264
/// when the driver initializes it, libx264 otherwise (decided by a real
/// one-frame probe encode BEFORE the expensive rendering starts, so a
/// dead NVENC costs one frame, not the whole job). The encode lands in a
/// ".partial.mp4" temp file in the target folder; only after ffprobe
/// validation passes against the plan (codec, dimensions, pixel format,
/// frame rate, exact frame count, duration within one frame) is it moved
/// to its final unique name. Cancel/failure kill FFmpeg, delete the
/// temp, and still write the job log — a failed or cancelled job never
/// leaves a plausible-looking movie behind. The machine is kept awake
/// for the duration (WakeLock, released on every exit path).
/// </summary>
public sealed class MovieJobRunner
{
    private readonly IFractalRenderer _renderer;

    public MovieJobRunner(IFractalRenderer renderer) => _renderer = renderer;

    /// <summary>Where finished movies live: %USERPROFILE%\Videos\FractalDive (created on demand).</summary>
    public static string DefaultVideosDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        "Videos", "FractalDive");

    public async Task<MovieJobResult> RunAsync(
        MoviePlan plan, string outputDirectory, RenderQuality quality,
        MovieEstimate? estimate = null,
        IProgress<MovieProgress>? progress = null,
        CancellationToken cancellationToken = default,
        string? interiorColorId = null)
    {
        var log = new List<string>();
        void Log(string line) => log.Add(line);
        var totalSw = Stopwatch.StartNew();

        Directory.CreateDirectory(outputDirectory);
        string baseName = UniqueBaseName(outputDirectory, plan);
        string finalPath = Path.Combine(outputDirectory, baseName + ".mp4");
        string tempPath = Path.Combine(outputDirectory, baseName + ".partial.mp4");
        string logPath = Path.Combine(outputDirectory, baseName + ".log.txt");

        string encoderUsed = "none";
        string probePath = Path.Combine(Path.GetTempPath(),
            $"FractalDive-probe-{Guid.NewGuid():N}.mp4");
        int framesRendered = 0;
        MovieValidation? validation = null;
        string? error = null;
        bool cancelled = false;
        string startTier = "", endTier = "";
        var frameMs = new List<double>();

        Log($"FractalDive movie job — {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        Log($"Plan: {plan.Width}x{plan.Height}, {plan.Fps} fps, {plan.FrameCount} frames " +
            $"({plan.DurationSeconds:F2} s), policy={plan.Policy}, quality={quality}");
        Log($"Start scene: center=({plan.StartScene.CenterX}, {plan.StartScene.CenterY}) " +
            $"span={plan.StartScene.HorizontalSpan} family={plan.StartScene.FractalId} palette={plan.StartScene.PaletteId}");
        Log($"End scene:   center=({plan.EndScene.CenterX}, {plan.EndScene.CenterY}) span={plan.EndScene.HorizontalSpan}");
        Log($"Target point P=({plan.TargetPointX}, {plan.TargetPointY}) at pixel " +
            $"({plan.TargetPixelX}, {plan.TargetPixelY}) of the start framing");
        Log(estimate is null
            ? "Estimate: none supplied"
            : $"Estimate: {estimate.EstimatedSeconds:F1} s — {estimate.Method}");

        string? ffmpeg = FfmpegLocator.FindFfmpeg();
        string? ffprobe = FfmpegLocator.FindFfprobe();
        Log($"FFmpeg: {ffmpeg ?? "NOT FOUND"}");
        Log($"FFprobe: {ffprobe ?? "NOT FOUND"}");

        try
        {
            if (ffmpeg is null)
                throw new InvalidOperationException(FfmpegLocator.MissingFfmpegMessage);

            using var wakeLock = new WakeLock();

            // ---- encoder probe: one black frame through the NVENC chain.
            encoderUsed = await ProbeEncoderAsync(ffmpeg, plan, probePath, Log, cancellationToken);
            Log($"Encoder: {encoderUsed}");

            if (File.Exists(tempPath)) File.Delete(tempPath);

            var args = BuildFfmpegArgs(plan, encoderUsed, tempPath);
            Log("FFmpeg args: " + string.Join(" ", args));

            var psi = new ProcessStartInfo(ffmpeg)
            {
                RedirectStandardInput = true,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            foreach (string a in args) psi.ArgumentList.Add(a);

            using var proc = new Process { StartInfo = psi };
            var stderr = new StringBuilder();
            proc.ErrorDataReceived += (_, e) => { if (e.Data is not null) { lock (stderr) stderr.AppendLine(e.Data); } };
            if (!proc.Start())
                throw new InvalidOperationException("FFmpeg process failed to start");
            proc.BeginErrorReadLine();
            _ = Task.Run(() => { try { proc.StandardOutput.ReadToEnd(); } catch { } });

            using var jobCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            using var killReg = cancellationToken.Register(() =>
            {
                try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
            });

            var channel = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(3)
            {
                SingleWriter = true,
                SingleReader = true,
                FullMode = BoundedChannelFullMode.Wait,
            });

            var renderSw = Stopwatch.StartNew();
            Exception? producerError = null;
            var producer = Task.Run(async () =>
            {
                try
                {
                    for (int i = 0; i < plan.FrameCount; i++)
                    {
                        jobCts.Token.ThrowIfCancellationRequested();
                        var fsw = Stopwatch.StartNew();
                        var req = plan.RequestAt(i, quality);
                        var result = await _renderer.RenderAsync(req, jobCts.Token);
                        if (i == 0) startTier = result.Stats.Tier;
                        if (i == plan.FrameCount - 1) endTier = result.Stats.Tier;
                        byte[] bgra = Palettes.ColorizeToArray(
                            result.Counts, result.Smooth, req.IterationCap, plan.StartScene.PaletteId, interiorColorId);
                        fsw.Stop();
                        lock (frameMs) frameMs.Add(fsw.Elapsed.TotalMilliseconds);
                        await channel.Writer.WriteAsync(bgra, jobCts.Token);
                        int done = Interlocked.Increment(ref framesRendered);
                        TimeSpan? remaining = estimate is not null
                            ? TimeSpan.FromMilliseconds(estimate.PredictRemainingMs(plan, done))
                            : done > 0
                                ? TimeSpan.FromMilliseconds(renderSw.Elapsed.TotalMilliseconds / done * (plan.FrameCount - done))
                                : null;
                        progress?.Report(new MovieProgress(done, plan.FrameCount, totalSw.Elapsed, remaining));
                    }
                }
                catch (Exception ex) { producerError = ex; }
                finally { channel.Writer.TryComplete(); }
            });

            Exception? consumerError = null;
            var consumer = Task.Run(async () =>
            {
                try
                {
                    await foreach (byte[] buf in channel.Reader.ReadAllAsync())
                    {
                        await proc.StandardInput.BaseStream.WriteAsync(buf, 0, buf.Length);
                    }
                    proc.StandardInput.Close();
                }
                catch (Exception ex) { consumerError = ex; jobCts.Cancel(); }
            });

            await Task.WhenAll(producer, consumer);
            renderSw.Stop();
            Log($"Render stage: {renderSw.Elapsed.TotalSeconds:F2} s, {framesRendered} frames" +
                (frameMs.Count > 0
                    ? $" (first {frameMs[0]:F0} ms, last {frameMs[^1]:F0} ms, median {Median(frameMs):F0} ms; tiers {startTier} -> {endTier})"
                    : ""));

            int exitCode;
            try
            {
                await proc.WaitForExitAsync(cancellationToken);
                exitCode = proc.ExitCode;
            }
            catch (OperationCanceledException)
            {
                try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
                // Wait for the kill to actually land: the temp file cannot
                // be deleted while FFmpeg still holds it open.
                try { await proc.WaitForExitAsync(); } catch { }
                throw;
            }
            Log($"FFmpeg exit code: {exitCode}");
            lock (stderr)
            {
                string tail = stderr.ToString();
                if (tail.Length > 2000) tail = tail[^2000..];
                Log("FFmpeg stderr (tail): " + tail.Trim());
            }

            if (cancellationToken.IsCancellationRequested)
                throw new OperationCanceledException(cancellationToken);
            if (producerError is not null && producerError is not OperationCanceledException)
                throw new InvalidOperationException("Frame rendering failed: " + producerError.Message, producerError);
            if (consumerError is not null)
                throw new InvalidOperationException("Writing frames to FFmpeg failed: " + consumerError.Message, consumerError);
            if (exitCode != 0)
                throw new InvalidOperationException($"FFmpeg exited with code {exitCode}");

            // ---- validate, then publish.
            if (ffprobe is null)
                throw new InvalidOperationException(FfmpegLocator.MissingFfprobeMessage);
            var valSw = Stopwatch.StartNew();
            validation = await ProbeAsync(ffprobe, tempPath);
            valSw.Stop();
            Log($"Validation ({valSw.Elapsed.TotalSeconds:F2} s): codec={validation.CodecName} " +
                $"{validation.Width}x{validation.Height} pix_fmt={validation.PixFmt} " +
                $"avg_frame_rate={validation.AvgFrameRate} frames={validation.FrameCount} " +
                $"duration={validation.DurationSeconds:F3} s");
            string? valError = ValidateAgainstPlan(validation, plan);
            if (valError is not null)
                throw new InvalidOperationException("Validation failed: " + valError);

            File.Move(tempPath, finalPath);
            Log($"Published: {finalPath}");
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
            error = "cancelled";
            Log("Outcome: CANCELLED");
        }
        catch (Exception ex)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                cancelled = true;
                error = "cancelled";
                Log("Outcome: CANCELLED");
            }
            else
            {
                error = ex.Message;
                Log("Outcome: FAILED — " + ex);
            }
        }
        finally
        {
            totalSw.Stop();
            DeleteWithRetry(tempPath);
            DeleteWithRetry(probePath);
        }

        bool success = !cancelled && error is null && validation is not null;
        Log($"Total wall clock: {totalSw.Elapsed.TotalSeconds:F2} s; frames rendered: {framesRendered}");
        try { await File.WriteAllLinesAsync(logPath, log); } catch { /* the log must never take the app down */ }

        return new MovieJobResult(
            success, cancelled, success ? finalPath : null, logPath,
            encoderUsed, framesRendered, totalSw.Elapsed,
            success ? null : error, validation);
    }

    // ---------------- encoder probe ----------------

    /// <summary>
    /// Push one black frame through the NVENC chain; if the driver refuses
    /// to initialize it, fall back to libx264 for the whole job.
    /// </summary>
    private static async Task<string> ProbeEncoderAsync(
        string ffmpeg, MoviePlan plan, string probePath, Action<string> log,
        CancellationToken cancellationToken)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var psi = new ProcessStartInfo(ffmpeg)
            {
                RedirectStandardInput = true,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            foreach (string a in BuildFfmpegArgs(plan, "h264_nvenc", probePath)) psi.ArgumentList.Add(a);
            using var proc = new Process { StartInfo = psi };
            var stderr = new StringBuilder();
            proc.ErrorDataReceived += (_, e) => { if (e.Data is not null) stderr.AppendLine(e.Data); };
            proc.Start();
            proc.BeginErrorReadLine();
            _ = Task.Run(() => { try { proc.StandardOutput.ReadToEnd(); } catch { } });
            byte[] black = new byte[plan.Width * plan.Height * 4];
            await proc.StandardInput.BaseStream.WriteAsync(black, 0, black.Length, cancellationToken);
            proc.StandardInput.Close();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(60));
            await proc.WaitForExitAsync(timeout.Token);
            sw.Stop();
            bool ok = proc.ExitCode == 0 && File.Exists(probePath);
            log($"NVENC probe: {(ok ? "ok" : "FAILED")} in {sw.Elapsed.TotalMilliseconds:F0} ms" +
                (ok ? "" : " — stderr tail: " + Tail(stderr.ToString(), 500)));
            try { if (File.Exists(probePath)) File.Delete(probePath); } catch { }
            return ok ? "h264_nvenc" : "libx264";
        }
        catch (Exception ex)
        {
            log($"NVENC probe threw ({ex.Message}); falling back to libx264");
            try { if (File.Exists(probePath)) File.Delete(probePath); } catch { }
            return "libx264";
        }
    }

    // ---------------- ffmpeg / ffprobe plumbing ----------------

    private static string[] BuildFfmpegArgs(MoviePlan plan, string encoder, string outputPath)
    {
        var args = new List<string>
        {
            "-y",
            "-f", "rawvideo",
            "-pixel_format", "bgra",
            "-video_size", $"{plan.Width}x{plan.Height}",
            "-framerate", plan.Fps.ToString(CultureInfo.InvariantCulture),
            "-i", "pipe:0",
            "-an",
            "-vf", "scale=out_color_matrix=bt709:out_range=tv,format=yuv420p",
            "-colorspace", "bt709",
            "-color_primaries", "bt709",
            "-color_trc", "bt709",
            "-color_range", "tv",
        };
        if (encoder == "h264_nvenc")
            args.AddRange(["-c:v", "h264_nvenc", "-preset", "p5", "-rc", "vbr", "-cq", "18", "-b:v", "0"]);
        else
            args.AddRange(["-c:v", "libx264", "-preset", "medium", "-crf", "18"]);
        args.AddRange(["-movflags", "+faststart", outputPath]);
        return args.ToArray();
    }

    /// <summary>Run ffprobe and parse the video stream facts (public: tools and tests validate with the same code).</summary>
    public static async Task<MovieValidation> ProbeAsync(string ffprobePath, string file)
    {
        var psi = new ProcessStartInfo(ffprobePath)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (string a in new[]
        {
            "-v", "error", "-select_streams", "v:0", "-count_frames",
            "-show_entries", "stream=codec_name,width,height,pix_fmt,avg_frame_rate,nb_read_frames,duration",
            "-of", "json", file,
        }) psi.ArgumentList.Add(a);
        using var proc = Process.Start(psi)!;
        string json = await proc.StandardOutput.ReadToEndAsync();
        await proc.WaitForExitAsync();
        using var doc = JsonDocument.Parse(json);
        var stream = doc.RootElement.GetProperty("streams")[0];
        string Get(string name) => stream.TryGetProperty(name, out var v) ? v.ToString() : "";
        return new MovieValidation(
            Get("codec_name"),
            int.Parse(Get("width"), CultureInfo.InvariantCulture),
            int.Parse(Get("height"), CultureInfo.InvariantCulture),
            Get("pix_fmt"),
            Get("avg_frame_rate"),
            int.Parse(Get("nb_read_frames"), CultureInfo.InvariantCulture),
            double.Parse(Get("duration"), CultureInfo.InvariantCulture));
    }

    /// <summary>Null when the validation matches the frozen plan; otherwise a plain description of the mismatch.</summary>
    public static string? ValidateAgainstPlan(MovieValidation v, MoviePlan plan)
    {
        if (v.CodecName != "h264") return $"codec is {v.CodecName}, expected h264";
        if (v.Width != plan.Width || v.Height != plan.Height)
            return $"dimensions are {v.Width}x{v.Height}, expected {plan.Width}x{plan.Height}";
        if (v.PixFmt != "yuv420p") return $"pix_fmt is {v.PixFmt}, expected yuv420p";
        if (v.AvgFrameRate != $"{plan.Fps}/1") return $"avg_frame_rate is {v.AvgFrameRate}, expected {plan.Fps}/1";
        if (v.FrameCount != plan.FrameCount) return $"frame count is {v.FrameCount}, expected {plan.FrameCount}";
        double expected = plan.FrameCount / (double)plan.Fps;
        if (Math.Abs(v.DurationSeconds - expected) > 1.0 / plan.Fps + 0.02)
            return $"duration is {v.DurationSeconds:F3} s, expected {expected:F3} s (within one frame)";
        return null;
    }

    // ---------------- names ----------------

    private static string UniqueBaseName(string directory, MoviePlan plan)
    {
        string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        double z0 = CameraMath.ZoomForSpanString(plan.StartScene.HorizontalSpan);
        double z1 = CameraMath.ZoomForSpanString(plan.EndSpan);
        string name = $"FractalDive-{stamp}-zoom{FormatZoom(z0)}to{FormatZoom(z1)}";
        string candidate = name;
        int n = 2;
        while (File.Exists(Path.Combine(directory, candidate + ".mp4"))
               || File.Exists(Path.Combine(directory, candidate + ".partial.mp4"))
               || File.Exists(Path.Combine(directory, candidate + ".log.txt")))
        {
            candidate = $"{name}-{n++}";
        }
        return candidate;
    }

    /// <summary>Filesystem-safe zoom label: thousands below 1e16, scientific above (mirrors the app's FormatZoom).</summary>
    public static string FormatZoom(double z)
    {
        if (z < 1e16) return z.ToString("N0", CultureInfo.InvariantCulture).Replace(",", "");
        int exp = (int)Math.Floor(Math.Log10(z));
        double m = z / Math.Pow(10, exp);
        return $"{m.ToString("0.00", CultureInfo.InvariantCulture)}e{exp}";
    }

    /// <summary>Delete a temp artifact, retrying briefly — a just-killed FFmpeg may hold the file for a few ms.</summary>
    private static void DeleteWithRetry(string path)
    {
        for (int attempt = 0; attempt < 10; attempt++)
        {
            try
            {
                if (!File.Exists(path)) return;
                File.Delete(path);
                return;
            }
            catch { Thread.Sleep(200); }
        }
    }

    private static double Median(List<double> values)
    {
        if (values.Count == 0) return 0;
        var copy = values.ToArray();
        Array.Sort(copy);
        return copy[copy.Length / 2];
    }

    private static string Tail(string text, int max)
    {
        string t = text.Trim();
        return t.Length <= max ? t : t[^max..];
    }
}
