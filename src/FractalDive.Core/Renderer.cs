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

public struct OrbitPointF
{
    public float Re;
    public float Im;
}

/// <summary>Direct shallow renders and banded perturbation against a BigFloat orbit.</summary>
public sealed class ComputeSharpRenderer : IFractalRenderer
{
    public const double PerturbationSpanThreshold = 0.01;
    private static readonly BigFloat DeepThreshold = BigFloat.Parse("0.01", 128);
    private static readonly BigFloat DdThreshold = BigFloat.Parse("1e-13", 128);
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

    private PixelData[] RenderDirectFamilyFp64(RenderRequest req, CancellationToken ct,
        int w, int h, int cap, double spanX, double spanY, int kind)
    {
        double cx = double.Parse(req.CenterX, CultureInfo.InvariantCulture);
        double cy = double.Parse(req.CenterY, CultureInfo.InvariantCulture);
        using var buffer = _device.AllocateReadWriteBuffer<PixelData>(w * h);
        // Dummy first buffer for the ComputeSharp capture bug (see DirectFp64Kernel).
        using var captureFix = _device.AllocateReadOnlyBuffer(new[] { 0.0 });
        for (int y0 = 0; y0 < h; y0 += BandRows)
        {
            ct.ThrowIfCancellationRequested();
            int rows = Math.Min(BandRows, h - y0);
            var kernel = new DirectFamilyFp64Kernel(
                captureFix, buffer, w, h, y0, cx, cy, spanX, spanY, cap, kind);
            _device.For(w, rows, kernel);
        }
        return buffer.ToArray();
    }

    private PixelData[] RenderDirectFamilyFp32(RenderRequest req,
        int w, int h, int cap, double spanX, double spanY, int kind)
    {
        float cx = float.Parse(req.CenterX, CultureInfo.InvariantCulture);
        float cy = float.Parse(req.CenterY, CultureInfo.InvariantCulture);
        using var buffer = _device.AllocateReadWriteBuffer<PixelData>(w * h);
        var kernel = new DirectFamilyFp32Kernel(
            buffer, w, h, 0, cx, cy, (float)spanX, (float)spanY, cap, kind);
        _device.For(w, h, kernel);
        return buffer.ToArray();
    }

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

            var family = Fractals.Get(req.FamilyId);
            if (family.Id == Fractals.MandelbrotId)
            {
                var span = BigFloat.Parse(req.HorizontalSpan, 128);
                if (_fp64 && span <= DeepThreshold)
                {
                    bool preview = req.Quality == RenderQuality.Preview;
                    bool dd = !preview && span < DdThreshold;
                    precisionBits = ReferenceOrbit.PrecisionBitsForSpan(req.HorizontalSpan, w);
                    double[] orbit = dd
                        ? ReferenceOrbit.ComputeDd(req.FamilyId, req.CenterX, req.CenterY, cap, precisionBits, out orbitLength)
                        : ReferenceOrbit.Compute(req.CenterX, req.CenterY, cap, precisionBits, out orbitLength);
                    int last = orbitLength - 1;
                    var vertical = span * BigFloat.FromInt(h, 128) / BigFloat.FromInt(w, 128);
                    using var buffer = _device.AllocateReadWriteBuffer<PixelData>(w * h);
                    void Bands(Action<int, int> dispatch)
                    {
                        // A full DD band at 480 x 128 x 1500 lost the RTX 4070 device.
                        // Bound DD work to roughly six million pixel iterations per dispatch.
                        int band = BandRows;
                        if (dd)
                        {
                            long groupWork = 8L * w * Math.Max(1, cap);
                            band = 8 * (int)Math.Clamp(6_000_000 / groupWork, 1, BandRows / 8);
                        }
                        for (int y = 0; y < h; y += band)
                        {
                            ct.ThrowIfCancellationRequested();
                            dispatch(y, Math.Min(band, h - y));
                        }
                    }

                    if (preview)
                    {
                        tier = "perturbation-rescaled-fp32";
                        var points = new OrbitPointF[orbitLength];
                        for (int j = 0; j < points.Length; j++)
                            points[j] = new OrbitPointF { Re = (float)orbit[2 * j], Im = (float)orbit[2 * j + 1] };
                        using var reference = _device.AllocateReadOnlyBuffer(points);
                        var (mx, ex) = span.ToFloatDecomposed();
                        var (my, ey) = vertical.ToFloatDecomposed();
                        int exp = Math.Min(ex, ey);
                        mx = (float)Math.ScaleB(mx, ex - exp);
                        my = (float)Math.ScaleB(my, ey - exp);
                        Bands((y, rows) => _device.For(w, rows, new PerturbationRescaledFp32Kernel(
                            reference, buffer, w, h, y, mx, my, exp, cap, last, 0)));
                    }
                    else if (dd)
                    {
                        tier = "perturbation-dd";
                        using var reference = _device.AllocateReadOnlyBuffer(orbit);
                        var sx = span.ToDoubleDouble();
                        var sy = vertical.ToDoubleDouble();
                        Bands((y, rows) => _device.For(w, rows, new PerturbationDdKernel(
                            reference, buffer, w, h, y, sx.Hi, sx.Lo, sy.Hi, sy.Lo, cap, last)));
                    }
                    else
                    {
                        tier = "perturbation-fp64";
                        using var reference = _device.AllocateReadOnlyBuffer(orbit);
                        Bands((y, rows) => _device.For(w, rows, new PerturbationKernel(
                            reference, buffer, w, h, y, spanX, spanY, cap, last)));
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
            }
            else if (family.Id == Fractals.BurningShipId)
            {
                // Orientation flip: negate the vertical span wherever a BS pixel
                // mapping is built (mantissa for rescaled, hi/lo pair for DD).
                var span = BigFloat.Parse(req.HorizontalSpan, 128);
                if (!_fp64 || span > DeepThreshold)
                {
                    if (_fp64 && req.Quality == RenderQuality.Final)
                    {
                        tier = "direct-fp64-burningship";
                        pixels = RenderDirectFamilyFp64(req, ct, w, h, cap, spanX, -spanY, 2);
                    }
                    else
                    {
                        tier = "direct-fp32-burningship";
                        pixels = RenderDirectFamilyFp32(req, w, h, cap, spanX, -spanY, 2);
                    }
                }
                else
                {
                    bool preview = req.Quality == RenderQuality.Preview;
                    bool dd = !preview && span < DdThreshold;
                    precisionBits = ReferenceOrbit.PrecisionBitsForSpan(req.HorizontalSpan, w);
                    int last;
                    if (preview)
                    {
                        tier = "perturbation-rescaled-fp32-burningship";
                        double[] orbit = ReferenceOrbit.ComputeFamily(
                            Fractals.BurningShipId, req.CenterX, req.CenterY, cap, precisionBits, out orbitLength);
                        last = orbitLength - 1;
                        var points = new OrbitPointF[orbitLength];
                        for (int j = 0; j < points.Length; j++)
                            points[j] = new OrbitPointF { Re = (float)orbit[2 * j], Im = (float)orbit[2 * j + 1] };
                        using var reference = _device.AllocateReadOnlyBuffer(points);
                        using var buffer = _device.AllocateReadWriteBuffer<PixelData>(w * h);
                        var vertical = span * BigFloat.FromInt(h, 128) / BigFloat.FromInt(w, 128);
                        var (mx, ex) = span.ToFloatDecomposed();
                        var (my, ey) = vertical.ToFloatDecomposed();
                        int exp = Math.Min(ex, ey);
                        mx = (float)Math.ScaleB(mx, ex - exp);
                        my = -(float)Math.ScaleB(my, ey - exp);
                        for (int y0 = 0; y0 < h; y0 += BandRows)
                        {
                            ct.ThrowIfCancellationRequested();
                            int rows = Math.Min(BandRows, h - y0);
                            _device.For(w, rows, new PerturbationRescaledFp32Kernel(
                                reference, buffer, w, h, y0, mx, my, exp, cap, last, 2));
                        }
                        pixels = buffer.ToArray();
                    }
                    else if (dd)
                    {
                        tier = "perturbation-dd-burningship";
                        double[] orbit = ReferenceOrbit.ComputeDd(
                            Fractals.BurningShipId, req.CenterX, req.CenterY, cap, precisionBits, out orbitLength);
                        last = orbitLength - 1;
                        var vertical = span * BigFloat.FromInt(h, 128) / BigFloat.FromInt(w, 128);
                        var sx = span.ToDoubleDouble();
                        var sy = vertical.ToDoubleDouble();
                        using var reference = _device.AllocateReadOnlyBuffer(orbit);
                        using var buffer = _device.AllocateReadWriteBuffer<PixelData>(w * h);
                        long groupWork = 8L * w * Math.Max(1, cap);
                        int band = 8 * (int)Math.Clamp(6_000_000 / groupWork, 1, BandRows / 8);
                        for (int y0 = 0; y0 < h; y0 += band)
                        {
                            ct.ThrowIfCancellationRequested();
                            int rows = Math.Min(band, h - y0);
                            _device.For(w, rows, new PerturbationBurningShipDdKernel(
                                reference, buffer, w, h, y0,
                                sx.Hi, sx.Lo, -sy.Hi, -sy.Lo, cap, last));
                        }
                        pixels = buffer.ToArray();
                    }
                    else
                    {
                        tier = "perturbation-fp64-burningship";
                        double[] orbit = ReferenceOrbit.ComputeFamily(
                            Fractals.BurningShipId, req.CenterX, req.CenterY, cap, precisionBits, out orbitLength);
                        last = orbitLength - 1;
                        using var reference = _device.AllocateReadOnlyBuffer(orbit);
                        using var buffer = _device.AllocateReadWriteBuffer<PixelData>(w * h);
                        for (int y0 = 0; y0 < h; y0 += BandRows)
                        {
                            ct.ThrowIfCancellationRequested();
                            int rows = Math.Min(BandRows, h - y0);
                            _device.For(w, rows, new PerturbationBurningShipFp64Kernel(
                                reference, buffer, w, h, y0, spanX, -spanY, cap, last));
                        }
                        pixels = buffer.ToArray();
                    }
                }
            }
            else
            {
                int kind = family.Id switch
                {
                    Fractals.TricornId => 1,
                    Fractals.Multibrot3Id => 3,
                    Fractals.Multibrot4Id => 4,
                    _ => throw new NotSupportedException($"Unsupported render family {family.Id}."),
                };
                var span = BigFloat.Parse(req.HorizontalSpan, 128);
                if (!_fp64)
                {
                    tier = "direct-fp32-" + family.Id;
                    pixels = RenderDirectFamilyFp32(req, w, h, cap, spanX, spanY, kind);
                }
                else if (span > DeepThreshold)
                {
                    if (req.Quality == RenderQuality.Final)
                    {
                        tier = "direct-fp64-" + family.Id;
                        pixels = RenderDirectFamilyFp64(req, ct, w, h, cap, spanX, spanY, kind);
                    }
                    else
                    {
                        tier = "direct-fp32-" + family.Id;
                        pixels = RenderDirectFamilyFp32(req, w, h, cap, spanX, spanY, kind);
                    }
                }
                else
                {
                    bool preview = req.Quality == RenderQuality.Preview;
                    bool dd = !preview && span < DdThreshold;
                    precisionBits = ReferenceOrbit.PrecisionBitsForSpan(req.HorizontalSpan, w);
                    int last;
                    if (preview)
                    {
                        tier = "perturbation-rescaled-fp32-" + family.Id;
                        double[] orbit = ReferenceOrbit.ComputeFamily(
                            family.Id, req.CenterX, req.CenterY, cap, precisionBits, out orbitLength);
                        last = orbitLength - 1;
                        var points = new OrbitPointF[orbitLength];
                        for (int j = 0; j < points.Length; j++)
                            points[j] = new OrbitPointF { Re = (float)orbit[2 * j], Im = (float)orbit[2 * j + 1] };
                        using var reference = _device.AllocateReadOnlyBuffer(points);
                        using var buffer = _device.AllocateReadWriteBuffer<PixelData>(w * h);
                        var vertical = span * BigFloat.FromInt(h, 128) / BigFloat.FromInt(w, 128);
                        var (mx, ex) = span.ToFloatDecomposed();
                        var (my, ey) = vertical.ToFloatDecomposed();
                        int exp = Math.Min(ex, ey);
                        mx = (float)Math.ScaleB(mx, ex - exp);
                        my = (float)Math.ScaleB(my, ey - exp);
                        for (int y0 = 0; y0 < h; y0 += BandRows)
                        {
                            ct.ThrowIfCancellationRequested();
                            int rows = Math.Min(BandRows, h - y0);
                            _device.For(w, rows, new PerturbationRescaledFp32Kernel(
                                reference, buffer, w, h, y0, mx, my, exp, cap, last, kind));
                        }
                        pixels = buffer.ToArray();
                    }
                    else if (dd)
                    {
                        tier = "perturbation-dd-" + family.Id;
                        double[] orbit = ReferenceOrbit.ComputeDd(
                            family.Id, req.CenterX, req.CenterY, cap, precisionBits, out orbitLength);
                        last = orbitLength - 1;
                        var vertical = span * BigFloat.FromInt(h, 128) / BigFloat.FromInt(w, 128);
                        var sx = span.ToDoubleDouble();
                        var sy = vertical.ToDoubleDouble();
                        using var reference = _device.AllocateReadOnlyBuffer(orbit);
                        using var buffer = _device.AllocateReadWriteBuffer<PixelData>(w * h);
                        long groupWork = 8L * w * Math.Max(1, cap);
                        int band = 8 * (int)Math.Clamp(6_000_000 / groupWork, 1, BandRows / 8);
                        for (int y0 = 0; y0 < h; y0 += band)
                        {
                            ct.ThrowIfCancellationRequested();
                            int rows = Math.Min(band, h - y0);
                            _device.For(w, rows, new PerturbationFamilyDdKernel(
                                reference, buffer, w, h, y0,
                                sx.Hi, sx.Lo, sy.Hi, sy.Lo, cap, last, kind));
                        }
                        pixels = buffer.ToArray();
                    }
                    else
                    {
                        tier = "perturbation-fp64-" + family.Id;
                        double[] ddOrbit = ReferenceOrbit.ComputeDd(
                            family.Id, req.CenterX, req.CenterY, cap, precisionBits, out orbitLength);
                        last = orbitLength - 1;
                        var orbit = new double[orbitLength * 2];
                        for (int j = 0; j < orbitLength; j++)
                        {
                            orbit[2 * j] = ddOrbit[4 * j];
                            orbit[2 * j + 1] = ddOrbit[4 * j + 2];
                        }
                        using var buffer = _device.AllocateReadWriteBuffer<PixelData>(w * h);
                        using var reference = _device.AllocateReadOnlyBuffer(orbit);
                        for (int y0 = 0; y0 < h; y0 += BandRows)
                        {
                            ct.ThrowIfCancellationRequested();
                            int rows = Math.Min(BandRows, h - y0);
                            _device.For(w, rows, new PerturbationFamilyKernel(
                                reference, buffer, w, h, y0, spanX, spanY, cap, last, kind));
                        }
                        pixels = buffer.ToArray();
                    }
                }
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
/// FP64 perturbation kernel for families with a conjugate or derivative-scaled
/// delta recurrence (tricorn, multibrot3, multibrot4). Uses the hi-double
/// interleaved orbit [re0, im0, re1, im1, ...].
/// </summary>
[ThreadGroupSize(16, 8, 1)]
[RequiresDoublePrecisionSupport]
[GeneratedComputeShaderDescriptor]
internal readonly partial struct PerturbationFamilyKernel(
    ReadOnlyBuffer<double> orbit,
    ReadWriteBuffer<PixelData> pixels,
    int width,
    int height,
    int yOffset,
    double spanX,
    double spanY,
    int limit,
    int last,
    int kind) : IComputeShader
{
    private static Double2 Cmul(Double2 a, Double2 b) =>
        new Double2(a.X * b.X - a.Y * b.Y, a.X * b.Y + a.Y * b.X);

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
            Double2 z = new Double2(orbit[2 * m], orbit[2 * m + 1]);
            Double2 d = new Double2(dr, di);
            Double2 dc = new Double2(cx, cy);
            Double2 next;
            if (kind == 1)
            {
                // tricorn: delta' = conj(2*Z*delta + delta^2) + dc
                Double2 t = Cmul(z, d) * 2.0 + Cmul(d, d);
                next = new Double2(t.X, -t.Y) + dc;
            }
            else if (kind == 3)
            {
                // multibrot3: 3*Z^2*delta + 3*Z*delta^2 + delta^3 + dc
                Double2 z2 = Cmul(z, z);
                Double2 d2 = Cmul(d, d);
                next = Cmul(z2, d) * 3.0 + Cmul(z, d2) * 3.0 + Cmul(d2, d) + dc;
            }
            else
            {
                // multibrot4: 4*Z^3*delta + 6*Z^2*delta^2 + 4*Z*delta^3 + delta^4 + dc
                Double2 z2 = Cmul(z, z);
                Double2 z3 = Cmul(z2, z);
                Double2 d2 = Cmul(d, d);
                Double2 d3 = Cmul(d2, d);
                Double2 d4 = Cmul(d2, d2);
                next = Cmul(z3, d) * 4.0 + Cmul(z2, d2) * 6.0 + Cmul(z, d3) * 4.0 + d4 + dc;
            }
            dr = next.X;
            di = next.Y;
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
/// Direct FP64 iteration for family views (kind: 1 tricorn, 2 burningship,
/// 3 multibrot3, 4 multibrot4). Carries the same dummy leading buffer as
/// DirectFp64Kernel to work around the ComputeSharp 3.2.0 capture bug.
/// </summary>
[ThreadGroupSize(16, 8, 1)]
[RequiresDoublePrecisionSupport]
[GeneratedComputeShaderDescriptor]
internal readonly partial struct DirectFamilyFp64Kernel(
    ReadOnlyBuffer<double> captureFix,
    ReadWriteBuffer<PixelData> pixels,
    int width,
    int height,
    int yOffset,
    double centerX,
    double centerY,
    double spanX,
    double spanY,
    int limit,
    int kind) : IComputeShader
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
            double nzr, nzi;
            if (kind == 1)
            {
                nzr = zr * zr - zi * zi + cx;
                nzi = -2 * zr * zi + cy;
            }
            else if (kind == 2)
            {
                double a = zr < 0 ? -zr : zr;
                double b = zi < 0 ? -zi : zi;
                nzr = a * a - b * b + cx;
                nzi = 2 * a * b + cy;
            }
            else if (kind == 3)
            {
                double r2 = zr * zr, i2 = zi * zi;
                nzr = r2 * zr - 3 * zr * i2 + cx;
                nzi = 3 * r2 * zi - i2 * zi + cy;
            }
            else
            {
                double r2 = zr * zr, i2 = zi * zi;
                nzr = r2 * r2 - 6 * r2 * i2 + i2 * i2 + cx;
                nzi = 4 * r2 * zr * zi - 4 * zr * i2 * zi + cy;
            }
            zr = nzr;
            zi = nzi;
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

/// <summary>
/// Direct FP32 iteration for family previews (single-buffer shape; floats and
/// ints are unaffected by the FP64 capture bug).
/// </summary>
[ThreadGroupSize(16, 8, 1)]
[GeneratedComputeShaderDescriptor]
internal readonly partial struct DirectFamilyFp32Kernel(
    ReadWriteBuffer<PixelData> pixels,
    int width,
    int height,
    int yOffset,
    float centerX,
    float centerY,
    float spanX,
    float spanY,
    int limit,
    int kind) : IComputeShader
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
            float nzr, nzi;
            if (kind == 1)
            {
                nzr = zr * zr - zi * zi + cx;
                nzi = -2 * zr * zi + cy;
            }
            else if (kind == 2)
            {
                float a = zr < 0 ? -zr : zr;
                float b = zi < 0 ? -zi : zi;
                nzr = a * a - b * b + cx;
                nzi = 2 * a * b + cy;
            }
            else if (kind == 3)
            {
                float r2 = zr * zr, i2 = zi * zi;
                nzr = r2 * zr - 3 * zr * i2 + cx;
                nzi = 3 * r2 * zi - i2 * zi + cy;
            }
            else
            {
                float r2 = zr * zr, i2 = zi * zi;
                nzr = r2 * r2 - 6 * r2 * i2 + i2 * i2 + cx;
                nzi = 4 * r2 * zr * zi - 4 * zr * i2 * zi + cy;
            }
            zr = nzr;
            zi = nzi;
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

[ThreadGroupSize(16, 8, 1)]
[RequiresDoublePrecisionSupport]
[CompileOptions(CompileOptions.Default | CompileOptions.IeeeStrictness)]
[GeneratedComputeShaderDescriptor]
internal readonly partial struct PerturbationDdKernel(
    ReadOnlyBuffer<double> orbit,
    ReadWriteBuffer<PixelData> pixels,
    int width, int height, int yOffset,
    double spanXHi, double spanXLo, double spanYHi, double spanYLo,
    int limit, int last) : IComputeShader
{
    // IEEE strictness keeps reassociation from erasing the rounding errors.
    private static Double2 TwoSum(double a, double b)
    {
        double s = a + b;
        double v = s - a;
        return new Double2(s, (a - (s - v)) + (b - v));
    }

    private static Double2 QuickTwoSum(double a, double b)
    {
        double s = a + b;
        return new Double2(s, b - (s - a));
    }

    private static Double2 TwoProd(double a, double b)
    {
        double p = a * b;
        double sa = 134217729.0 * a;
        double sb = 134217729.0 * b;
        double ah = sa - (sa - a), al = a - ah;
        double bh = sb - (sb - b), bl = b - bh;
        return new Double2(p, (((ah * bh - p) + ah * bl) + al * bh) + al * bl);
    }

    private static Double2 DdAdd(Double2 a, Double2 b)
    {
        Double2 s = TwoSum(a.X, b.X);
        Double2 t = TwoSum(a.Y, b.Y);
        Double2 u = QuickTwoSum(s.X, s.Y + t.X);
        return QuickTwoSum(u.X, u.Y + t.Y);
    }

    private static Double2 DdNeg(Double2 a) => new Double2(-a.X, -a.Y);
    private static Double2 DdSub(Double2 a, Double2 b) => DdAdd(a, DdNeg(b));

    private static Double2 DdMul(Double2 a, Double2 b)
    {
        Double2 p = TwoProd(a.X, b.X);
        return QuickTwoSum(p.X, p.Y + (a.X * b.Y + a.Y * b.X));
    }

    private static Double2 DdMulDouble(Double2 a, double b)
    {
        Double2 p = TwoProd(a.X, b);
        return QuickTwoSum(p.X, p.Y + a.Y * b);
    }

    private static int DdCompare(Double2 a, Double2 b)
    {
        if (a.X < b.X) return -1;
        if (a.X > b.X) return 1;
        if (a.Y < b.Y) return -1;
        if (a.Y > b.Y) return 1;
        return 0;
    }

    private static Double2 Norm(Double2 r, Double2 i) => DdAdd(DdMul(r, r), DdMul(i, i));

    public void Execute()
    {
        int x = ThreadIds.X, y = ThreadIds.Y + yOffset;
        Double2 cx = DdMulDouble(new Double2(spanXHi, spanXLo), ((double)x + 0.5) / width - 0.5);
        Double2 cy = DdMulDouble(new Double2(spanYHi, spanYLo), 0.5 - ((double)y + 0.5) / height);
        Double2 dr = new Double2(0, 0), di = new Double2(0, 0);
        int m = 0;
        PixelData pixel;
        pixel.Count = limit;
        pixel.Smooth = -1;
        for (int n = 1; n <= limit; n++)
        {
            Double2 r = new Double2(orbit[4 * m], orbit[4 * m + 1]);
            Double2 i = new Double2(orbit[4 * m + 2], orbit[4 * m + 3]);
            Double2 lr = DdSub(DdMul(r, dr), DdMul(i, di));
            Double2 li = DdAdd(DdMul(r, di), DdMul(i, dr));
            Double2 qr = DdSub(DdMul(dr, dr), DdMul(di, di));
            Double2 qi = DdMul(dr, di);
            dr = DdAdd(DdAdd(lr * 2.0, qr), cx);
            di = DdAdd(DdAdd(li * 2.0, qi * 2.0), cy);
            m++;
            Double2 wr = DdAdd(new Double2(orbit[4 * m], orbit[4 * m + 1]), dr);
            Double2 wi = DdAdd(new Double2(orbit[4 * m + 2], orbit[4 * m + 3]), di);
            Double2 norm = Norm(wr, wi);
            if (DdCompare(norm, new Double2(4, 0)) > 0)
            {
                pixel.Count = n;
                pixel.Smooth = n + 1 - Hlsl.Log2(0.5f * Hlsl.Log2((float)norm.X));
                break;
            }
            if (DdCompare(norm, Norm(dr, di)) < 0)
            {
                dr = wr;
                di = wi;
                m = 0;
            }
            if (m == last) break;
        }
        pixels[y * width + x] = pixel;
    }
}

[ThreadGroupSize(16, 8, 1)]
[RequiresDoublePrecisionSupport]
[CompileOptions(CompileOptions.Default | CompileOptions.IeeeStrictness)]
[GeneratedComputeShaderDescriptor]
internal readonly partial struct PerturbationFamilyDdKernel(
    ReadOnlyBuffer<double> orbit,
    ReadWriteBuffer<PixelData> pixels,
    int width, int height, int yOffset,
    double spanXHi, double spanXLo, double spanYHi, double spanYLo,
    int limit, int last, int kind) : IComputeShader
{
    // IEEE strictness keeps reassociation from erasing the rounding errors.
    private static Double2 TwoSum(double a, double b)
    {
        double s = a + b;
        double v = s - a;
        return new Double2(s, (a - (s - v)) + (b - v));
    }

    private static Double2 QuickTwoSum(double a, double b)
    {
        double s = a + b;
        return new Double2(s, b - (s - a));
    }

    private static Double2 TwoProd(double a, double b)
    {
        double p = a * b;
        double sa = 134217729.0 * a;
        double sb = 134217729.0 * b;
        double ah = sa - (sa - a), al = a - ah;
        double bh = sb - (sb - b), bl = b - bh;
        return new Double2(p, (((ah * bh - p) + ah * bl) + al * bh) + al * bl);
    }

    private static Double2 DdAdd(Double2 a, Double2 b)
    {
        Double2 s = TwoSum(a.X, b.X);
        Double2 t = TwoSum(a.Y, b.Y);
        Double2 u = QuickTwoSum(s.X, s.Y + t.X);
        return QuickTwoSum(u.X, u.Y + t.Y);
    }

    private static Double2 DdNeg(Double2 a) => new Double2(-a.X, -a.Y);
    private static Double2 DdSub(Double2 a, Double2 b) => DdAdd(a, DdNeg(b));

    private static Double2 DdMul(Double2 a, Double2 b)
    {
        Double2 p = TwoProd(a.X, b.X);
        return QuickTwoSum(p.X, p.Y + (a.X * b.Y + a.Y * b.X));
    }

    private static Double2 DdMulDouble(Double2 a, double b)
    {
        Double2 p = TwoProd(a.X, b);
        return QuickTwoSum(p.X, p.Y + a.Y * b);
    }

    private static int DdCompare(Double2 a, Double2 b)
    {
        if (a.X < b.X) return -1;
        if (a.X > b.X) return 1;
        if (a.Y < b.Y) return -1;
        if (a.Y > b.Y) return 1;
        return 0;
    }

    private static Double2 Norm(Double2 r, Double2 i) => DdAdd(DdMul(r, r), DdMul(i, i));

    // Double4 packs the real DD pair in XY and the imaginary pair in ZW.
    private static Double4 DdCAdd(Double4 a, Double4 b) =>
        new Double4(DdAdd(a.XY, b.XY), DdAdd(a.ZW, b.ZW));

    private static Double4 DdCSub(Double4 a, Double4 b) =>
        new Double4(DdSub(a.XY, b.XY), DdSub(a.ZW, b.ZW));

    private static Double4 DdCMul(Double4 a, Double4 b) =>
        new Double4(DdSub(DdMul(a.XY, b.XY), DdMul(a.ZW, b.ZW)),
                    DdAdd(DdMul(a.XY, b.ZW), DdMul(a.ZW, b.XY)));

    private static Double4 DdCScale(Double4 a, double factor) =>
        new Double4(DdMulDouble(a.XY, factor), DdMulDouble(a.ZW, factor));

    public void Execute()
    {
        int x = ThreadIds.X, y = ThreadIds.Y + yOffset;
        Double2 cx = DdMulDouble(new Double2(spanXHi, spanXLo), ((double)x + 0.5) / width - 0.5);
        Double2 cy = DdMulDouble(new Double2(spanYHi, spanYLo), 0.5 - ((double)y + 0.5) / height);
        Double4 dc = new Double4(cx, cy);
        Double2 dr = new Double2(0, 0), di = new Double2(0, 0);
        int m = 0;
        PixelData pixel;
        pixel.Count = limit;
        pixel.Smooth = -1;
        for (int n = 1; n <= limit; n++)
        {
            Double2 r = new Double2(orbit[4 * m], orbit[4 * m + 1]);
            Double2 i = new Double2(orbit[4 * m + 2], orbit[4 * m + 3]);
            Double4 z = new Double4(r, i);
            Double4 d = new Double4(dr, di);
            Double4 d2 = DdCMul(d, d);
            Double4 next;
            if (kind == 1)
            {
                Double4 t = DdCAdd(DdCScale(DdCMul(z, d), 2.0), d2);
                next = DdCAdd(new Double4(t.XY, DdNeg(t.ZW)), dc);
            }
            else
            {
                Double4 z2 = DdCMul(z, z);
                Double4 d3 = DdCMul(d2, d);
                if (kind == 3)
                {
                    Double4 t1 = DdCScale(DdCMul(z2, d), 3.0);
                    Double4 t2 = DdCScale(DdCMul(z, d2), 3.0);
                    next = DdCAdd(DdCAdd(DdCAdd(t1, t2), d3), dc);
                }
                else
                {
                    Double4 t1 = DdCScale(DdCMul(DdCMul(z2, z), d), 4.0);
                    Double4 t2 = DdCScale(DdCMul(z2, d2), 6.0);
                    Double4 t3 = DdCScale(DdCMul(z, d3), 4.0);
                    Double4 t4 = DdCMul(d2, d2);
                    next = DdCAdd(DdCAdd(DdCAdd(DdCAdd(t1, t2), t3), t4), dc);
                }
            }
            dr = next.XY;
            di = next.ZW;
            m++;
            Double2 wr = DdAdd(new Double2(orbit[4 * m], orbit[4 * m + 1]), dr);
            Double2 wi = DdAdd(new Double2(orbit[4 * m + 2], orbit[4 * m + 3]), di);
            Double2 norm = Norm(wr, wi);
            if (DdCompare(norm, new Double2(4, 0)) > 0)
            {
                pixel.Count = n;
                pixel.Smooth = n + 1 - Hlsl.Log2(0.5f * Hlsl.Log2((float)norm.X));
                break;
            }
            if (DdCompare(norm, Norm(dr, di)) < 0)
            {
                dr = wr;
                di = wi;
                m = 0;
            }
            if (m == last) break;
        }
        pixels[y * width + x] = pixel;
    }
}

[ThreadGroupSize(16, 8, 1)]
[RequiresDoublePrecisionSupport]
[GeneratedComputeShaderDescriptor]
internal readonly partial struct PerturbationBurningShipFp64Kernel(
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
    private static double SignOf(double a) => a < 0 ? -1.0 : 1.0;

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
            double p = SignOf(r + dr) * SignOf(i + di);
            double q = SignOf(r) * SignOf(i);
            double nextR = 2 * (r * dr - i * di) + (dr * dr - di * di) + cx;
            // Cancel the common reference product analytically to retain tiny deltas.
            double crossDelta = r * di + i * dr + dr * di;
            if (p != q) crossDelta += 2 * r * i;
            di = 2 * p * crossDelta + cy;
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

[ThreadGroupSize(16, 8, 1)]
[RequiresDoublePrecisionSupport]
[CompileOptions(CompileOptions.Default | CompileOptions.IeeeStrictness)]
[GeneratedComputeShaderDescriptor]
internal readonly partial struct PerturbationBurningShipDdKernel(
    ReadOnlyBuffer<double> orbit,
    ReadWriteBuffer<PixelData> pixels,
    int width, int height, int yOffset,
    double spanXHi, double spanXLo, double spanYHi, double spanYLo,
    int limit, int last) : IComputeShader
{
    // IEEE strictness keeps reassociation from erasing the rounding errors.
    private static Double2 TwoSum(double a, double b)
    {
        double s = a + b;
        double v = s - a;
        return new Double2(s, (a - (s - v)) + (b - v));
    }

    private static Double2 QuickTwoSum(double a, double b)
    {
        double s = a + b;
        return new Double2(s, b - (s - a));
    }

    private static Double2 TwoProd(double a, double b)
    {
        double p = a * b;
        double sa = 134217729.0 * a;
        double sb = 134217729.0 * b;
        double ah = sa - (sa - a), al = a - ah;
        double bh = sb - (sb - b), bl = b - bh;
        return new Double2(p, (((ah * bh - p) + ah * bl) + al * bh) + al * bl);
    }

    private static Double2 DdAdd(Double2 a, Double2 b)
    {
        Double2 s = TwoSum(a.X, b.X);
        Double2 t = TwoSum(a.Y, b.Y);
        Double2 u = QuickTwoSum(s.X, s.Y + t.X);
        return QuickTwoSum(u.X, u.Y + t.Y);
    }

    private static Double2 DdNeg(Double2 a) => new Double2(-a.X, -a.Y);
    private static Double2 DdSub(Double2 a, Double2 b) => DdAdd(a, DdNeg(b));

    private static Double2 DdMul(Double2 a, Double2 b)
    {
        Double2 p = TwoProd(a.X, b.X);
        return QuickTwoSum(p.X, p.Y + (a.X * b.Y + a.Y * b.X));
    }

    private static Double2 DdMulDouble(Double2 a, double b)
    {
        Double2 p = TwoProd(a.X, b);
        return QuickTwoSum(p.X, p.Y + a.Y * b);
    }

    private static int DdCompare(Double2 a, Double2 b)
    {
        if (a.X < b.X) return -1;
        if (a.X > b.X) return 1;
        if (a.Y < b.Y) return -1;
        if (a.Y > b.Y) return 1;
        return 0;
    }

    private static Double2 Norm(Double2 r, Double2 i) => DdAdd(DdMul(r, r), DdMul(i, i));

    private static double DdSign(Double2 a) => DdCompare(a, new Double2(0, 0)) < 0 ? -1.0 : 1.0;

    public void Execute()
    {
        int x = ThreadIds.X, y = ThreadIds.Y + yOffset;
        Double2 cx = DdMulDouble(new Double2(spanXHi, spanXLo), ((double)x + 0.5) / width - 0.5);
        Double2 cy = DdMulDouble(new Double2(spanYHi, spanYLo), 0.5 - ((double)y + 0.5) / height);
        Double2 dr = new Double2(0, 0), di = new Double2(0, 0);
        int m = 0;
        PixelData pixel;
        pixel.Count = limit;
        pixel.Smooth = -1;
        for (int n = 1; n <= limit; n++)
        {
            Double2 r = new Double2(orbit[4 * m], orbit[4 * m + 1]);
            Double2 i = new Double2(orbit[4 * m + 2], orbit[4 * m + 3]);
            double p = DdSign(DdAdd(r, dr)) * DdSign(DdAdd(i, di));
            double q = DdSign(r) * DdSign(i);
            Double2 lr = DdSub(DdMul(r, dr), DdMul(i, di));
            Double2 li = DdAdd(DdMul(r, di), DdMul(i, dr));
            Double2 qr = DdSub(DdMul(dr, dr), DdMul(di, di));
            Double2 qi = DdMul(dr, di);
            dr = DdAdd(DdAdd(lr * 2.0, qr), cx);
            // 2*(p-q)*r*i is zero on the same fold and 4*p*r*i otherwise.
            Double2 crossDelta = DdAdd(li, qi);
            if (p != q) crossDelta = DdAdd(crossDelta, DdMul(r, i) * 2.0);
            di = DdAdd(crossDelta * (2.0 * p), cy);
            m++;
            Double2 wr = DdAdd(new Double2(orbit[4 * m], orbit[4 * m + 1]), dr);
            Double2 wi = DdAdd(new Double2(orbit[4 * m + 2], orbit[4 * m + 3]), di);
            Double2 norm = Norm(wr, wi);
            if (DdCompare(norm, new Double2(4, 0)) > 0)
            {
                pixel.Count = n;
                pixel.Smooth = n + 1 - Hlsl.Log2(0.5f * Hlsl.Log2((float)norm.X));
                break;
            }
            if (DdCompare(norm, Norm(dr, di)) < 0)
            {
                dr = wr;
                di = wi;
                m = 0;
            }
            if (m == last) break;
        }
        pixels[y * width + x] = pixel;
    }
}

[ThreadGroupSize(16, 8, 1)]
[GeneratedComputeShaderDescriptor]
internal readonly partial struct PerturbationRescaledFp32Kernel(
    ReadOnlyBuffer<OrbitPointF> orbit,
    ReadWriteBuffer<PixelData> pixels,
    int width, int height, int yOffset,
    float spanManX, float spanManY, int spanExp,
    int limit, int last, int kind) : IComputeShader
{
    private static Float2 Cmul(Float2 a, Float2 b) =>
        new Float2(a.X * b.X - a.Y * b.Y, a.X * b.Y + a.Y * b.X);

    private static bool IsZero(Float2 v) => v.X == 0 && v.Y == 0;

    private static int FloorLog2(Float2 v) => (int)Hlsl.Floor(Hlsl.Log2(Hlsl.Length(v)));

    private static int Effective(Float2 v, int exponent) =>
        IsZero(v) ? -1000000000 : exponent + FloorLog2(v);

    private static int SignProduct(Float2 v) =>
        (v.X < 0 ? -1 : 1) * (v.Y < 0 ? -1 : 1);

    // ComputeSharp 3.2 exposes vector ldexp directly.
    private static Float2 ScalePow2(Float2 v, int k) => Hlsl.Ldexp(v, k);

    private static Float2 Align(Float2 term, int exponent, int effective, int largest)
    {
        if (effective < largest - 60) return new Float2(0, 0);
        // Normalize by 2^(exponent-effective), then align by 2^(effective-largest).
        return ScalePow2(term, exponent - largest);
    }

    public void Execute()
    {
        int x = ThreadIds.X, y = ThreadIds.Y + yOffset;
        Float2 u = new Float2(((float)x + 0.5f) / width - 0.5f, 0.5f - ((float)y + 0.5f) / height);
        Float2 dc = u * new Float2(spanManX, spanManY);
        int dcEffective = IsZero(dc) ? -1000000000 : spanExp + FloorLog2(dc);
        Float2 m = new Float2(0, 0);
        Float2 prevW = new Float2(0, 0);
        int e = 0, index = 0;
        PixelData pixel;
        pixel.Count = limit;
        pixel.Smooth = -1;
        for (int n = 1; n <= limit; n++)
        {
            Float2 sum = dc;
            int largest = spanExp;
            if (!IsZero(m))
            {
                Float2 z = new Float2(orbit[index].Re, orbit[index].Im);
                if (kind == 0)
                {
                    Float2 linear = 2.0f * Cmul(z, m);
                    Float2 square = Cmul(m, m);
                    int le = IsZero(linear) ? -1000000000 : e + FloorLog2(linear);
                    int qe = 2 * e + FloorLog2(square);
                    largest = Hlsl.Max(le, Hlsl.Max(qe, dcEffective));
                    sum = Align(linear, e, le, largest) + Align(square, 2 * e, qe, largest)
                        + Align(dc, spanExp, dcEffective, largest);
                }
                else if (kind == 1 || kind == 2)
                {
                    Float2 linear = 2.0f * Cmul(z, m);
                    Float2 square = Cmul(m, m);
                    int le = Effective(linear, e);
                    int qe = Effective(square, 2 * e);
                    largest = Hlsl.Max(le, Hlsl.Max(qe, dcEffective));
                    int p = -1; // Tricorn conjugates only the quadratic terms.
                    Float2 jump = new Float2(0, 0);
                    int je = -1000000000;
                    if (kind == 2)
                    {
                        int q = SignProduct(z);
                        p = e < -50 ? q : SignProduct(prevW);
                        if (p != q)
                        {
                            // The fold jump is already in absolute units.
                            jump = new Float2(0, 4 * p * z.X * z.Y);
                            je = Effective(jump, 0);
                            largest = Hlsl.Max(largest, je);
                        }
                    }
                    sum = Align(linear, e, le, largest) + Align(square, 2 * e, qe, largest);
                    sum = new Float2(sum.X, p * sum.Y);
                    if (!IsZero(jump)) sum += Align(jump, 0, je, largest);
                    sum += Align(dc, spanExp, dcEffective, largest);
                }
                else
                {
                    Float2 z2 = Cmul(z, z);
                    Float2 m2 = Cmul(m, m);
                    Float2 m3 = Cmul(m2, m);
                    Float2 t1, t2, t3;
                    Float2 t4 = new Float2(0, 0);
                    if (kind == 3)
                    {
                        t1 = 3.0f * Cmul(z2, m);
                        t2 = 3.0f * Cmul(z, m2);
                        t3 = m3;
                    }
                    else
                    {
                        t1 = 4.0f * Cmul(Cmul(z2, z), m);
                        t2 = 6.0f * Cmul(z2, m2);
                        t3 = 4.0f * Cmul(z, m3);
                        t4 = Cmul(m2, m2);
                    }
                    int e1 = Effective(t1, e);
                    int e2 = Effective(t2, 2 * e);
                    int e3 = Effective(t3, 3 * e);
                    int e4 = Effective(t4, 4 * e);
                    largest = Hlsl.Max(dcEffective, Hlsl.Max(Hlsl.Max(e1, e2), Hlsl.Max(e3, e4)));
                    sum = Align(t1, e, e1, largest) + Align(t2, 2 * e, e2, largest)
                        + Align(t3, 3 * e, e3, largest);
                    if (kind == 4) sum += Align(t4, 4 * e, e4, largest);
                    sum += Align(dc, spanExp, dcEffective, largest);
                }
            }

            m = sum;
            e = 0;
            if (!IsZero(sum))
            {
                int k = FloorLog2(sum);
                m = ScalePow2(sum, -k);
                e = largest + k;
            }
            index++;
            Float2 w = new Float2(orbit[index].Re, orbit[index].Im);
            if (e >= -50) w += ScalePow2(m, e);
            prevW = w;
            float norm = Hlsl.Dot(w, w);
            if (norm > 4)
            {
                pixel.Count = n;
                pixel.Smooth = n + 1 - Hlsl.Log2(0.5f * Hlsl.Log2(norm));
                break;
            }
            if (IsZero(w))
            {
                m = w;
                e = 0;
                index = 0;
            }
            else if (!IsZero(m) && Hlsl.Log2(Hlsl.Length(w)) < e + Hlsl.Log2(Hlsl.Length(m)))
            {
                e = FloorLog2(w);
                m = ScalePow2(w, -e);
                index = 0;
            }
            if (index == last) break;
        }
        pixels[y * width + x] = pixel;
    }
}
