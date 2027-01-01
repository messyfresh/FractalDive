namespace FractalDive.Core;

/// <summary>How a movie frames the clicked point as the span changes.</summary>
public enum MovieCameraPolicy
{
    KeepClickedPointAtScreenPosition,
    CenterTheClick,
}

/// <summary>
/// A frozen camera path. Each frame is evaluated independently from the start
/// scene and click, so later live camera gestures cannot change the movie.
/// Span varies geometrically at t = i / (FrameCount - 1) between explicit endpoints.
/// </summary>
public sealed record MoviePlan
{
    public SceneSnapshot StartScene { get; }
    public string TargetPointX { get; }
    public string TargetPointY { get; }
    public double TargetPixelX { get; }
    public double TargetPixelY { get; }
    public int Width { get; }
    public int Height { get; }
    public int Fps { get; }
    public int FrameCount { get; }
    public MovieCameraPolicy Policy { get; }
    public string EndSpan { get; }

    public double DurationSeconds => FrameCount / (double)Fps;
    public SceneSnapshot EndScene => FrameAt(FrameCount - 1);

    private readonly BigFloat _startSpan, _endSpan, _targetX, _targetY;

    private MoviePlan(SceneSnapshot startScene, string targetPointX, string targetPointY,
        double targetPixelX, double targetPixelY, int width, int height, int fps, int frameCount,
        MovieCameraPolicy policy, string endSpan)
    {
        StartScene = startScene;
        TargetPointX = targetPointX;
        TargetPointY = targetPointY;
        TargetPixelX = targetPixelX;
        TargetPixelY = targetPixelY;
        Width = width;
        Height = height;
        Fps = fps;
        FrameCount = frameCount;
        Policy = policy;
        EndSpan = endSpan;

        int precision = WorkingPrecision(startScene.HorizontalSpan, endSpan);
        _startSpan = BigFloat.Parse(startScene.HorizontalSpan, precision);
        _endSpan = BigFloat.Parse(endSpan, precision);
        _targetX = BigFloat.Parse(targetPointX, precision);
        _targetY = BigFloat.Parse(targetPointY, precision);
    }

    private static int WorkingPrecision(string startSpan, string endSpan) =>
        Math.Max(FractalCamera.PrecisionForSpan(BigFloat.Parse(startSpan, 512)),
                 FractalCamera.PrecisionForSpan(BigFloat.Parse(endSpan, 512)));

    public static int FrameCountFor(int fps, double seconds) =>
        Math.Max(2, (int)Math.Round(fps * seconds));

    /// <summary>Freeze a supplied complex point and its pixel in the starting frame.</summary>
    public static MoviePlan Create(SceneSnapshot startScene, string targetPointX,
        string targetPointY, double targetPixelX, double targetPixelY,
        int width, int height, int fps, int frameCount, MovieCameraPolicy policy, string endSpan)
    {
        int precision = WorkingPrecision(startScene.HorizontalSpan, endSpan);
        return new MoviePlan(startScene, BigFloat.Parse(targetPointX, precision).ToCanonicalString(),
            BigFloat.Parse(targetPointY, precision).ToCanonicalString(), targetPixelX, targetPixelY,
            width, height, fps, frameCount, policy, endSpan);
    }

    /// <summary>Capture the live camera's point at a pixel in the movie's own frame size.</summary>
    public static MoviePlan FromCamera(FractalCamera startCamera, SceneSnapshot startScene,
        double pixelX, double pixelY, int width, int height, int fps, int frameCount,
        MovieCameraPolicy policy, string endSpan)
    {
        var point = startCamera.PixelToComplex(pixelX, pixelY, width, height);
        return new MoviePlan(startScene, point.X.ToCanonicalString(), point.Y.ToCanonicalString(),
            pixelX, pixelY, width, height, fps, frameCount, policy, endSpan);
    }

    /// <summary>
    /// Evaluate the frozen plan at t = index / (FrameCount - 1). Return the start
    /// verbatim and assign the end explicitly to avoid interpolation drift.
    /// The default policy uses the live camera's precision and gesture path for
    /// the last frame to match interactive anchored zoom bit-for-bit.
    /// </summary>
    public SceneSnapshot FrameAt(int index)
    {
        if (index < 0 || index >= FrameCount) throw new ArgumentOutOfRangeException(nameof(index));
        if (index == 0) return StartScene;
        if (index == FrameCount - 1)
        {
            if (Policy == MovieCameraPolicy.CenterTheClick)
                return Snapshot(FractalCamera.FromValues(_targetX, _targetY, _endSpan));

            var camera = FractalCamera.FromScene(StartScene);
            var point = camera.PixelToComplex(TargetPixelX, TargetPixelY, Width, Height);
            camera.ZoomKeepingAnchor(point.X, point.Y, TargetPixelX, TargetPixelY, Width, Height,
                BigFloat.Parse(EndSpan, camera.Precision));
            return Snapshot(camera);
        }

        int precision = _startSpan.Precision;
        double t = index / (double)(FrameCount - 1);
        double logDelta = _endSpan.Log2Approx() - _startSpan.Log2Approx();
        var span = _startSpan * BigFloat.FromDouble(Math.Pow(2.0, t * logDelta), precision);
        BigFloat cx, cy;
        if (Policy == MovieCameraPolicy.KeepClickedPointAtScreenPosition)
        {
            double fx = (TargetPixelX + 0.5) / Width - 0.5;
            double fy = 0.5 - (TargetPixelY + 0.5) / Height;
            var spanY = span * BigFloat.FromInt(Height, precision) / BigFloat.FromInt(Width, precision);
            cx = _targetX - span * BigFloat.FromDouble(fx, precision);
            cy = _targetY - spanY * BigFloat.FromDouble(fy, precision);
        }
        else
        {
            var x0 = BigFloat.Parse(StartScene.CenterX, precision);
            var y0 = BigFloat.Parse(StartScene.CenterY, precision);
            if (_startSpan.CompareTo(_endSpan) == 0)
            {
                var fraction = BigFloat.FromDouble(t, precision);
                cx = x0 + (_targetX - x0) * fraction;
                cy = y0 + (_targetY - y0) * fraction;
            }
            else
            {
                var remaining = (span - _endSpan) / (_startSpan - _endSpan);
                cx = _targetX + (x0 - _targetX) * remaining;
                cy = _targetY + (y0 - _targetY) * remaining;
            }
        }
        return Snapshot(FractalCamera.FromValues(cx, cy, span));
    }

    private SceneSnapshot Snapshot(FractalCamera camera) =>
        new(camera.CenterXString, camera.CenterYString, camera.SpanString,
            CameraMath.ZoomForSpanString(camera.SpanString), StartScene.FractalId,
            StartScene.PaletteId, "auto", 1);

    private static int CapFor(SceneSnapshot scene) =>
        IterationPolicy.CapForZoom(CameraMath.ZoomForSpanString(scene.HorizontalSpan));

    public int IterationCapAt(int index) => CapFor(FrameAt(index));

    public RenderRequest RequestAt(int index, RenderQuality quality)
    {
        var scene = FrameAt(index);
        return RenderRequest.FromScene(scene, Width, Height, CapFor(scene), quality);
    }
}
