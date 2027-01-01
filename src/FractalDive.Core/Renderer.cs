using System.Diagnostics;
using System.Globalization;
using ComputeSharp;

namespace FractalDive.Core;

public enum RenderQuality
{
    /// <summary>Interactive preview: reduced size/cap chosen by the caller; FP32 direct where safe.</summary>
    Preview,
    /// <summary>Full-quality frame: FP64 paths only.</summary>
    Final,
}

/// <summary>
/// One render job. Center/span are exact decimal TEXT (the scene format);
/// the renderer narrows to GPU types only after the high-precision
/// reference center has been subtracted (Astra §4).
/// </summary>
public sealed record RenderRequest(
    string CenterX,
    string CenterY,
    string HorizontalSpan,
    int Width,
    int Height,
    int IterationCap,
    RenderQuality Quality,
    string FamilyId = Fractals.MandelbrotId)
{
    public static RenderRequest FromScene(SceneSnapshot scene, int width, int height,
        int iterationCap, RenderQuality quality) =>
        new(scene.CenterX, scene.CenterY, scene.HorizontalSpan, width, height,
            iterationCap, quality, scene.FractalId);
}

public sealed record RenderStats(
    string Tier,
    int IterationCap,
    double RenderMs,
    int OrbitLength,
    int PrecisionBits);

public sealed record RenderResult(
    int Width,
    int Height,
    int[] Counts,
    float[] Smooth,
    RenderStats Stats);

public interface IFractalRenderer
{
    Task<RenderResult> RenderAsync(RenderRequest request, CancellationToken cancellationToken = default);
}

/// <summary>Per-pixel iteration data written by the GPU kernels. Smooth is -1 for interior pixels.</summary>
public struct PixelData
{
    public int Count;
    public float Smooth;
}

/// <summary>
/// ComputeSharp renderer with three tiers, chosen by horizontal span:
///   span &gt; 0.01, Final   → direct FP64 iteration
///   span &gt; 0.01, Preview → direct FP32 iteration
///   span &lt;= 0.01         → FP64 perturbation against a BigFloat reference
///                             orbit (Heiland-Allen rebasing, as validated by
///                             the Round 2 spikes), at whatever size/cap the
///                             caller asked for (preview = smaller + lower cap)
/// FP64 dispatches are banded (128 rows per dispatch) with cancellation
/// checks between bands, keeping individual dispatches short and Stop
/// responsive. If the device has no FP64 support, everything falls back to
/// FP32 direct and the tier string says so.
/// Known Round 3 limit: perturbation Δc is computed in double, so spans
/// below ~1e-300 would underflow; the interactive camera is decimal-based
/// (span &gt;= ~1e-28) and Round 4 owns the rescaled-delta path.
/// </summary>
public sealed class ComputeSharpRenderer : IFractalRenderer
{
    public const double PerturbationSpanThreshold = 0.01;
    private const int BandRows = 128;

    private readonly object _gpuLock = new();
    private readonly GraphicsDevice _device;
    private readonly bool _fp64;

    public ComputeSharpRenderer()
    {
        _device = GraphicsDevice.GetDefault();
        _fp64 = _device.IsDoublePrecisionSupportAvailable();
    }

    public string DeviceName => _device.Name;
    public bool HasDoublePrecision => _fp64;

    public Task<RenderResult> RenderAsync(RenderRequest request, CancellationToken cancellationToken = default) =>
        Task.Run(() => Render(request, cancellationToken), cancellationToken);

    private RenderResult Render(RenderRequest req, CancellationToken ct)
    {
        lock (_gpuLock)
        {
            ct.ThrowIfCancellationRequested();
            int w = req.Width, h = req.Height, cap = req.IterationCap;
            double spanX = double.Parse(req.HorizontalSpan, CultureInfo.InvariantCulture);
            double spanY = spanX * h / w;

            var sw = Stopwatch.StartNew();
            PixelData[] pixels;
            string tier;
            int orbitLength = 0, precisionBits = 0;

            bool perturbation = _fp64 && spanX <= PerturbationSpanThreshold;
            if (perturbation)
            {
                tier = "perturbation-fp64";
                precisionBits = ReferenceOrbit.PrecisionBitsForSpan(req.HorizontalSpan, w);
                double[] orbit = ReferenceOrbit.Compute(
                    req.CenterX, req.CenterY, cap, precisionBits, out int pointCount);
                orbitLength = pointCount;
                using var orbitBuffer = _device.AllocateReadOnlyBuffer(orbit);
                using var buffer = _device.AllocateReadWriteBuffer<PixelData>(w * h);
                for (int y0 = 0; y0 < h; y0 += BandRows)
                {
                    ct.ThrowIfCancellationRequested();
                    int rows = Math.Min(BandRows, h - y0);
                    var kernel = new PerturbationKernel(
                        orbitBuffer, buffer, w, h, y0, spanX, spanY, cap, pointCount - 1);
                    _device.For(w, rows, kernel);
                }
                pixels = buffer.ToArray();
            }
            else if (_fp64 && req.Quality == RenderQuality.Final)
            {
                tier = "direct-fp64";
                double cx = double.Parse(req.CenterX, CultureInfo.InvariantCulture);
                double cy = double.Parse(req.CenterY, CultureInfo.InvariantCulture);
                using var buffer = _device.AllocateReadWriteBuffer<PixelData>(w * h);
                // Dummy first buffer for the kernel's ComputeSharp capture
                // bug (see DirectFp64Kernel). One element, never read for data.
                using var captureFix = _device.AllocateReadOnlyBuffer(new[] { 0.0 });
                for (int y0 = 0; y0 < h; y0 += BandRows)
                {
                    ct.ThrowIfCancellationRequested();
                    int rows = Math.Min(BandRows, h - y0);
                    var kernel = new DirectFp64Kernel(captureFix, buffer, w, h, y0, cx, cy, spanX, spanY, cap);
                    _device.For(w, rows, kernel);
                }
                pixels = buffer.ToArray();
            }
            else
            {
                tier = _fp64 ? "direct-fp32" : "direct-fp32-fallback-nofp64";
                float cx = float.Parse(req.CenterX, CultureInfo.InvariantCulture);
                float cy = float.Parse(req.CenterY, CultureInfo.InvariantCulture);
                using var buffer = _device.AllocateReadWriteBuffer<PixelData>(w * h);
                var kernel = new DirectFp32Kernel(buffer, w, h, 0, cx, cy, (float)spanX, (float)spanY, cap);
                _device.For(w, h, kernel);
                pixels = buffer.ToArray();
            }
            sw.Stop();

            var counts = new int[pixels.Length];
            var smooth = new float[pixels.Length];
            for (int i = 0; i < pixels.Length; i++)
            {
                counts[i] = pixels[i].Count;
                smooth[i] = pixels[i].Smooth;
            }
            return new RenderResult(w, h, counts, smooth,
                new RenderStats(tier, cap, sw.Elapsed.TotalMilliseconds, orbitLength, precisionBits));
        }
    }
}

/// <summary>FP64 perturbation kernel — the Round 2 spike kernel, promoted and banded.</summary>
[ThreadGroupSize(16, 8, 1)]
[RequiresDoublePrecisionSupport]
[GeneratedComputeShaderDescriptor]
internal readonly partial struct PerturbationKernel(
    ReadOnlyBuffer<double> orbit,
    ReadWriteBuffer<PixelData> pixels,
    int width,
    int height,
    int yOffset,
    double spanX,
    double spanY,
    int limit,
    int last) : IComputeShader
{
    public void Execute()
    {
        int x = ThreadIds.X;
        int y = ThreadIds.Y + yOffset;
        double cx = (((double)x + 0.5) / width - 0.5) * spanX;
        double cy = (0.5 - ((double)y + 0.5) / height) * spanY;
        double dr = 0, di = 0;
        int m = 0;
        PixelData pixel;
        pixel.Count = limit;
        pixel.Smooth = -1;
        for (int n = 1; n <= limit; n++)
        {
            double r = orbit[2 * m], i = orbit[2 * m + 1];
            double nextR = 2 * (r * dr - i * di) + (dr * dr - di * di) + cx;
            di = 2 * (r * di + i * dr) + 2 * dr * di + cy;
            dr = nextR;
            m++;
            double zr = orbit[2 * m] + dr, zi = orbit[2 * m + 1] + di;
            double norm = zr * zr + zi * zi;
            if (norm < dr * dr + di * di)
            {
                // Rebase (Heiland-Allen): pixel orbit becomes the reference.
                dr = zr;
                di = zi;
                m = 0;
            }
            if (norm > 4)
            {
                pixel.Count = n;
                pixel.Smooth = n + 1 - Hlsl.Log2(0.5f * Hlsl.Log2((float)norm));
                break;
            }
            if (m == last) break; // reference exhausted: treat as interior
        }
        pixels[y * width + x] = pixel;
    }
}

/// <summary>
/// Direct FP64 iteration for shallow views.
/// WARNING — ComputeSharp 3.2.0 capture bug (found in Round 3, reproduced
/// with a minimal probe): in a shader whose ONLY buffer field precedes the
/// scalar captures, double captures arrive as 0 (float captures are fine,
/// and two-or-more buffer fields are fine). The leading
/// <paramref name="captureFix"/> dummy buffer exists solely to put this
/// kernel in the two-buffer shape that loads captures correctly; it is
/// never read for data (the token read keeps the field alive). Do not
/// remove it without re-running the RendererCheck direct-tier views.
/// </summary>
[ThreadGroupSize(16, 8, 1)]
[RequiresDoublePrecisionSupport]
[GeneratedComputeShaderDescriptor]
internal readonly partial struct DirectFp64Kernel(
    ReadOnlyBuffer<double> captureFix,
    ReadWriteBuffer<PixelData> pixels,
    int width,
    int height,
    int yOffset,
    double centerX,
    double centerY,
    double spanX,
    double spanY,
    int limit) : IComputeShader
{
    public void Execute()
    {
        int x = ThreadIds.X;
        int y = ThreadIds.Y + yOffset;
        double fix = captureFix[0]; // token read for the capture bug above
        double cx = centerX + fix * 0.0 + (((double)x + 0.5) / width - 0.5) * spanX;
        double cy = centerY + (0.5 - ((double)y + 0.5) / height) * spanY;
        double zr = 0, zi = 0;
        PixelData pixel;
        pixel.Count = limit;
        pixel.Smooth = -1;
        for (int n = 1; n <= limit; n++)
        {
            double nzr = zr * zr - zi * zi + cx;
            zi = 2 * zr * zi + cy;
            zr = nzr;
            double norm = zr * zr + zi * zi;
            if (norm > 4)
            {
                pixel.Count = n;
                pixel.Smooth = n + 1 - Hlsl.Log2(0.5f * Hlsl.Log2((float)norm));
                break;
            }
        }
        pixels[y * width + x] = pixel;
    }
}

/// <summary>Direct FP32 iteration for previews at shallow views.</summary>
[ThreadGroupSize(16, 8, 1)]
[GeneratedComputeShaderDescriptor]
internal readonly partial struct DirectFp32Kernel(
    ReadWriteBuffer<PixelData> pixels,
    int width,
    int height,
    int yOffset,
    float centerX,
    float centerY,
    float spanX,
    float spanY,
    int limit) : IComputeShader
{
    public void Execute()
    {
        int x = ThreadIds.X;
        int y = ThreadIds.Y + yOffset;
        float cx = centerX + (((float)x + 0.5f) / width - 0.5f) * spanX;
        float cy = centerY + (0.5f - ((float)y + 0.5f) / height) * spanY;
        float zr = 0, zi = 0;
        PixelData pixel;
        pixel.Count = limit;
        pixel.Smooth = -1;
        for (int n = 1; n <= limit; n++)
        {
            float nzr = zr * zr - zi * zi + cx;
            zi = 2 * zr * zi + cy;
            zr = nzr;
            float norm = zr * zr + zi * zi;
            if (norm > 4)
            {
                pixel.Count = n;
                pixel.Smooth = n + 1 - Hlsl.Log2(0.5f * Hlsl.Log2(norm));
                break;
            }
        }
        pixels[y * width + x] = pixel;
    }
}
