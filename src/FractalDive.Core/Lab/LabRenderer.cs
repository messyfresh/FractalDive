using System.Diagnostics;
using System.Globalization;
using ComputeSharp;

namespace FractalDive.Core.Lab;

/// <summary>
/// One Lab render job. Center/span are exact decimal TEXT (the scene
/// format); the Lab camera is capped at span 1e-6, where a double still
/// resolves a pixel pitch (~5e-10 at the cap) with ~6e5 ulps to spare —
/// see LabSession for the cap reasoning — so narrowing to double here is
/// exact for every view the Lab can show.
/// </summary>
public sealed record LabRenderRequest(
    LabProgram Program,
    string CenterX,
    string CenterY,
    string HorizontalSpan,
    int Width,
    int Height,
    int IterationCap);

/// <summary>
/// The Equation Lab renderer: direct FP64 iteration of the compiled
/// equation bytecode. Perturbation is deliberately NOT used in the Lab
/// (Astra review §7): the zoom cap (span &gt;= 1e-6) keeps every Lab view
/// inside the range where direct FP64 is exact, so one honest kernel path
/// serves every equation Cameron can type. Reuses the product renderer's
/// infrastructure and conventions (PixelData, RenderResult, banded
/// dispatch with cancellation checks, the ComputeSharp capture-bug
/// workaround in the kernel below).
/// </summary>
public sealed class LabRenderer
{
    private const int BandRows = 128;

    private readonly object _gpuLock = new();
    private readonly GraphicsDevice _device;
    private readonly bool _fp64;

    public LabRenderer()
    {
        _device = GraphicsDevice.GetDefault();
        _fp64 = _device.IsDoublePrecisionSupportAvailable();
    }

    public string DeviceName => _device.Name;
    public bool HasDoublePrecision => _fp64;

    public Task<RenderResult> RenderAsync(LabRenderRequest request, CancellationToken cancellationToken = default) =>
        Task.Run(() => Render(request, cancellationToken), cancellationToken);

    private RenderResult Render(LabRenderRequest req, CancellationToken ct)
    {
        if (!_fp64)
            throw new InvalidOperationException(
                "The Equation Lab needs a graphics card with double precision (FP64).");
        lock (_gpuLock)
        {
            ct.ThrowIfCancellationRequested();
            int w = req.Width, h = req.Height, cap = req.IterationCap;
            double cx = double.Parse(req.CenterX, CultureInfo.InvariantCulture);
            double cy = double.Parse(req.CenterY, CultureInfo.InvariantCulture);
            double spanX = double.Parse(req.HorizontalSpan, CultureInfo.InvariantCulture);
            double spanY = spanX * h / w;
            int instructionCount = req.Program.Code.Length / 2;

            var sw = Stopwatch.StartNew();
            using var buffer = _device.AllocateReadWriteBuffer<PixelData>(w * h);
            // Dummy first buffer for the ComputeSharp capture bug (see the
            // kernel's comment). One element, never read for data.
            using var captureFix = _device.AllocateReadOnlyBuffer(new[] { 0.0 });
            using var code = _device.AllocateReadOnlyBuffer(req.Program.Code);
            // ComputeSharp refuses zero-length buffers, and a program like
            // z^2+c has no constants at all: pad with one dummy pair (never
            // indexed — operands only reference real constants).
            double[] constData = req.Program.Consts.Length > 0
                ? req.Program.Consts : new[] { 0.0, 0.0 };
            using var consts = _device.AllocateReadOnlyBuffer(constData);
            for (int y0 = 0; y0 < h; y0 += BandRows)
            {
                ct.ThrowIfCancellationRequested();
                int rows = Math.Min(BandRows, h - y0);
                var kernel = new LabDirectFp64Kernel(
                    captureFix, code, consts, buffer, w, h, y0,
                    cx, cy, spanX, spanY, cap, instructionCount);
                _device.For(w, rows, kernel);
            }
            var pixels = buffer.ToArray();
            sw.Stop();

            var counts = new int[pixels.Length];
            var smooth = new float[pixels.Length];
            for (int i = 0; i < pixels.Length; i++)
            {
                counts[i] = pixels[i].Count;
                smooth[i] = pixels[i].Smooth;
            }
            return new RenderResult(w, h, counts, smooth,
                new RenderStats("lab-fp64", cap, sw.Elapsed.TotalMilliseconds, 0, 53));
        }
    }
}

/// <summary>
/// FP64 direct iteration of a compiled Lab equation. Each iteration runs
/// the bytecode once on a 16-slot complex register stack. ComputeSharp
/// 3.2.0 cannot declare local arrays in a shader (error CMPS0031, probed
/// in Round 6), so the stack is 16 named register pairs (r0..r15, i0..i15)
/// with switch-based push/pop; the compiler guarantees the program's stack
/// depth fits (LabCompiler.MaxStackDepth) and ends at exactly 1.
///
/// Escape semantics match the rest of the app: z starts at 0, bailout
/// |z|^2 &gt; 4. Non-finite results (division by zero, overflow, NaN from
/// 0/0 or 0^negative) count as escaping at that iteration — the
/// !(norm &lt;= 4) test catches NaN as well as &gt; 4 — with a flat smooth
/// value of n. The leading captureFix buffer is the Round 3 ComputeSharp
/// capture-bug workaround: never read for data (token read only).
/// </summary>
[ThreadGroupSize(16, 8, 1)]
[RequiresDoublePrecisionSupport]
[GeneratedComputeShaderDescriptor]
internal readonly partial struct LabDirectFp64Kernel(
    ReadOnlyBuffer<double> captureFix,
    ReadOnlyBuffer<int> code,
    ReadOnlyBuffer<double> consts,
    ReadWriteBuffer<PixelData> pixels,
    int width,
    int height,
    int yOffset,
    double centerX,
    double centerY,
    double spanX,
    double spanY,
    int limit,
    int instructionCount) : IComputeShader
{
    public void Execute()
    {
        int x = ThreadIds.X;
        int y = ThreadIds.Y + yOffset;
        double fix = captureFix[0]; // token read for the capture bug above
        double cr = centerX + fix * 0.0 + (((double)x + 0.5) / width - 0.5) * spanX;
        double ci = centerY + (0.5 - ((double)y + 0.5) / height) * spanY;
        double zr = 0, zi = 0;
        double r0 = 0, i0 = 0;
        double r1 = 0, i1 = 0;
        double r2 = 0, i2 = 0;
        double r3 = 0, i3 = 0;
        double r4 = 0, i4 = 0;
        double r5 = 0, i5 = 0;
        double r6 = 0, i6 = 0;
        double r7 = 0, i7 = 0;
        double r8 = 0, i8 = 0;
        double r9 = 0, i9 = 0;
        double r10 = 0, i10 = 0;
        double r11 = 0, i11 = 0;
        double r12 = 0, i12 = 0;
        double r13 = 0, i13 = 0;
        double r14 = 0, i14 = 0;
        double r15 = 0, i15 = 0;
        double vr = 0, vi = 0, ar = 0, ai = 0, br = 0, bi = 0;
        PixelData pixel;
        pixel.Count = limit;
        pixel.Smooth = -1;
        for (int n = 1; n <= limit; n++)
        {
            int sp = 0;
            for (int pc = 0; pc < instructionCount; pc++)
            {
                int op = code[2 * pc];
                int arg = code[2 * pc + 1];
                    if (op == LabOpcodes.PushConst) { vr = consts[2 * arg]; vi = consts[2 * arg + 1];
                        switch (sp)
                        {
                            case 0: r0 = vr; i0 = vi; break;
                            case 1: r1 = vr; i1 = vi; break;
                            case 2: r2 = vr; i2 = vi; break;
                            case 3: r3 = vr; i3 = vi; break;
                            case 4: r4 = vr; i4 = vi; break;
                            case 5: r5 = vr; i5 = vi; break;
                            case 6: r6 = vr; i6 = vi; break;
                            case 7: r7 = vr; i7 = vi; break;
                            case 8: r8 = vr; i8 = vi; break;
                            case 9: r9 = vr; i9 = vi; break;
                            case 10: r10 = vr; i10 = vi; break;
                            case 11: r11 = vr; i11 = vi; break;
                            case 12: r12 = vr; i12 = vi; break;
                            case 13: r13 = vr; i13 = vi; break;
                            case 14: r14 = vr; i14 = vi; break;
                            case 15: r15 = vr; i15 = vi; break;
                        }
                        sp++;
                    }
                    else if (op == LabOpcodes.PushZ) { vr = zr; vi = zi;
                        switch (sp)
                        {
                            case 0: r0 = vr; i0 = vi; break;
                            case 1: r1 = vr; i1 = vi; break;
                            case 2: r2 = vr; i2 = vi; break;
                            case 3: r3 = vr; i3 = vi; break;
                            case 4: r4 = vr; i4 = vi; break;
                            case 5: r5 = vr; i5 = vi; break;
                            case 6: r6 = vr; i6 = vi; break;
                            case 7: r7 = vr; i7 = vi; break;
                            case 8: r8 = vr; i8 = vi; break;
                            case 9: r9 = vr; i9 = vi; break;
                            case 10: r10 = vr; i10 = vi; break;
                            case 11: r11 = vr; i11 = vi; break;
                            case 12: r12 = vr; i12 = vi; break;
                            case 13: r13 = vr; i13 = vi; break;
                            case 14: r14 = vr; i14 = vi; break;
                            case 15: r15 = vr; i15 = vi; break;
                        }
                        sp++;
                    }
                    else if (op == LabOpcodes.PushC) { vr = cr; vi = ci;
                        switch (sp)
                        {
                            case 0: r0 = vr; i0 = vi; break;
                            case 1: r1 = vr; i1 = vi; break;
                            case 2: r2 = vr; i2 = vi; break;
                            case 3: r3 = vr; i3 = vi; break;
                            case 4: r4 = vr; i4 = vi; break;
                            case 5: r5 = vr; i5 = vi; break;
                            case 6: r6 = vr; i6 = vi; break;
                            case 7: r7 = vr; i7 = vi; break;
                            case 8: r8 = vr; i8 = vi; break;
                            case 9: r9 = vr; i9 = vi; break;
                            case 10: r10 = vr; i10 = vi; break;
                            case 11: r11 = vr; i11 = vi; break;
                            case 12: r12 = vr; i12 = vi; break;
                            case 13: r13 = vr; i13 = vi; break;
                            case 14: r14 = vr; i14 = vi; break;
                            case 15: r15 = vr; i15 = vi; break;
                        }
                        sp++;
                    }
                    else if (op == LabOpcodes.Add) {
                        switch (sp)
                        {
                            case 2: ar = r0; ai = i0; br = r1; bi = i1; break;
                            case 3: ar = r1; ai = i1; br = r2; bi = i2; break;
                            case 4: ar = r2; ai = i2; br = r3; bi = i3; break;
                            case 5: ar = r3; ai = i3; br = r4; bi = i4; break;
                            case 6: ar = r4; ai = i4; br = r5; bi = i5; break;
                            case 7: ar = r5; ai = i5; br = r6; bi = i6; break;
                            case 8: ar = r6; ai = i6; br = r7; bi = i7; break;
                            case 9: ar = r7; ai = i7; br = r8; bi = i8; break;
                            case 10: ar = r8; ai = i8; br = r9; bi = i9; break;
                            case 11: ar = r9; ai = i9; br = r10; bi = i10; break;
                            case 12: ar = r10; ai = i10; br = r11; bi = i11; break;
                            case 13: ar = r11; ai = i11; br = r12; bi = i12; break;
                            case 14: ar = r12; ai = i12; br = r13; bi = i13; break;
                            case 15: ar = r13; ai = i13; br = r14; bi = i14; break;
                            case 16: ar = r14; ai = i14; br = r15; bi = i15; break;
                        }
                        vr = ar + br; vi = ai + bi;
                        switch (sp)
                        {
                            case 2: r0 = vr; i0 = vi; break;
                            case 3: r1 = vr; i1 = vi; break;
                            case 4: r2 = vr; i2 = vi; break;
                            case 5: r3 = vr; i3 = vi; break;
                            case 6: r4 = vr; i4 = vi; break;
                            case 7: r5 = vr; i5 = vi; break;
                            case 8: r6 = vr; i6 = vi; break;
                            case 9: r7 = vr; i7 = vi; break;
                            case 10: r8 = vr; i8 = vi; break;
                            case 11: r9 = vr; i9 = vi; break;
                            case 12: r10 = vr; i10 = vi; break;
                            case 13: r11 = vr; i11 = vi; break;
                            case 14: r12 = vr; i12 = vi; break;
                            case 15: r13 = vr; i13 = vi; break;
                            case 16: r14 = vr; i14 = vi; break;
                        }
                        sp--;
                    }
                    else if (op == LabOpcodes.Sub) {
                        switch (sp)
                        {
                            case 2: ar = r0; ai = i0; br = r1; bi = i1; break;
                            case 3: ar = r1; ai = i1; br = r2; bi = i2; break;
                            case 4: ar = r2; ai = i2; br = r3; bi = i3; break;
                            case 5: ar = r3; ai = i3; br = r4; bi = i4; break;
                            case 6: ar = r4; ai = i4; br = r5; bi = i5; break;
                            case 7: ar = r5; ai = i5; br = r6; bi = i6; break;
                            case 8: ar = r6; ai = i6; br = r7; bi = i7; break;
                            case 9: ar = r7; ai = i7; br = r8; bi = i8; break;
                            case 10: ar = r8; ai = i8; br = r9; bi = i9; break;
                            case 11: ar = r9; ai = i9; br = r10; bi = i10; break;
                            case 12: ar = r10; ai = i10; br = r11; bi = i11; break;
                            case 13: ar = r11; ai = i11; br = r12; bi = i12; break;
                            case 14: ar = r12; ai = i12; br = r13; bi = i13; break;
                            case 15: ar = r13; ai = i13; br = r14; bi = i14; break;
                            case 16: ar = r14; ai = i14; br = r15; bi = i15; break;
                        }
                        vr = ar - br; vi = ai - bi;
                        switch (sp)
                        {
                            case 2: r0 = vr; i0 = vi; break;
                            case 3: r1 = vr; i1 = vi; break;
                            case 4: r2 = vr; i2 = vi; break;
                            case 5: r3 = vr; i3 = vi; break;
                            case 6: r4 = vr; i4 = vi; break;
                            case 7: r5 = vr; i5 = vi; break;
                            case 8: r6 = vr; i6 = vi; break;
                            case 9: r7 = vr; i7 = vi; break;
                            case 10: r8 = vr; i8 = vi; break;
                            case 11: r9 = vr; i9 = vi; break;
                            case 12: r10 = vr; i10 = vi; break;
                            case 13: r11 = vr; i11 = vi; break;
                            case 14: r12 = vr; i12 = vi; break;
                            case 15: r13 = vr; i13 = vi; break;
                            case 16: r14 = vr; i14 = vi; break;
                        }
                        sp--;
                    }
                    else if (op == LabOpcodes.Mul) {
                        switch (sp)
                        {
                            case 2: ar = r0; ai = i0; br = r1; bi = i1; break;
                            case 3: ar = r1; ai = i1; br = r2; bi = i2; break;
                            case 4: ar = r2; ai = i2; br = r3; bi = i3; break;
                            case 5: ar = r3; ai = i3; br = r4; bi = i4; break;
                            case 6: ar = r4; ai = i4; br = r5; bi = i5; break;
                            case 7: ar = r5; ai = i5; br = r6; bi = i6; break;
                            case 8: ar = r6; ai = i6; br = r7; bi = i7; break;
                            case 9: ar = r7; ai = i7; br = r8; bi = i8; break;
                            case 10: ar = r8; ai = i8; br = r9; bi = i9; break;
                            case 11: ar = r9; ai = i9; br = r10; bi = i10; break;
                            case 12: ar = r10; ai = i10; br = r11; bi = i11; break;
                            case 13: ar = r11; ai = i11; br = r12; bi = i12; break;
                            case 14: ar = r12; ai = i12; br = r13; bi = i13; break;
                            case 15: ar = r13; ai = i13; br = r14; bi = i14; break;
                            case 16: ar = r14; ai = i14; br = r15; bi = i15; break;
                        }
                        vr = ar * br - ai * bi; vi = ar * bi + ai * br;
                        switch (sp)
                        {
                            case 2: r0 = vr; i0 = vi; break;
                            case 3: r1 = vr; i1 = vi; break;
                            case 4: r2 = vr; i2 = vi; break;
                            case 5: r3 = vr; i3 = vi; break;
                            case 6: r4 = vr; i4 = vi; break;
                            case 7: r5 = vr; i5 = vi; break;
                            case 8: r6 = vr; i6 = vi; break;
                            case 9: r7 = vr; i7 = vi; break;
                            case 10: r8 = vr; i8 = vi; break;
                            case 11: r9 = vr; i9 = vi; break;
                            case 12: r10 = vr; i10 = vi; break;
                            case 13: r11 = vr; i11 = vi; break;
                            case 14: r12 = vr; i12 = vi; break;
                            case 15: r13 = vr; i13 = vi; break;
                            case 16: r14 = vr; i14 = vi; break;
                        }
                        sp--;
                    }
                    else if (op == LabOpcodes.Div) {
                        switch (sp)
                        {
                            case 2: ar = r0; ai = i0; br = r1; bi = i1; break;
                            case 3: ar = r1; ai = i1; br = r2; bi = i2; break;
                            case 4: ar = r2; ai = i2; br = r3; bi = i3; break;
                            case 5: ar = r3; ai = i3; br = r4; bi = i4; break;
                            case 6: ar = r4; ai = i4; br = r5; bi = i5; break;
                            case 7: ar = r5; ai = i5; br = r6; bi = i6; break;
                            case 8: ar = r6; ai = i6; br = r7; bi = i7; break;
                            case 9: ar = r7; ai = i7; br = r8; bi = i8; break;
                            case 10: ar = r8; ai = i8; br = r9; bi = i9; break;
                            case 11: ar = r9; ai = i9; br = r10; bi = i10; break;
                            case 12: ar = r10; ai = i10; br = r11; bi = i11; break;
                            case 13: ar = r11; ai = i11; br = r12; bi = i12; break;
                            case 14: ar = r12; ai = i12; br = r13; bi = i13; break;
                            case 15: ar = r13; ai = i13; br = r14; bi = i14; break;
                            case 16: ar = r14; ai = i14; br = r15; bi = i15; break;
                        }
                        double dn = br * br + bi * bi;
                        vr = (ar * br + ai * bi) / dn; vi = (ai * br - ar * bi) / dn;
                        switch (sp)
                        {
                            case 2: r0 = vr; i0 = vi; break;
                            case 3: r1 = vr; i1 = vi; break;
                            case 4: r2 = vr; i2 = vi; break;
                            case 5: r3 = vr; i3 = vi; break;
                            case 6: r4 = vr; i4 = vi; break;
                            case 7: r5 = vr; i5 = vi; break;
                            case 8: r6 = vr; i6 = vi; break;
                            case 9: r7 = vr; i7 = vi; break;
                            case 10: r8 = vr; i8 = vi; break;
                            case 11: r9 = vr; i9 = vi; break;
                            case 12: r10 = vr; i10 = vi; break;
                            case 13: r11 = vr; i11 = vi; break;
                            case 14: r12 = vr; i12 = vi; break;
                            case 15: r13 = vr; i13 = vi; break;
                            case 16: r14 = vr; i14 = vi; break;
                        }
                        sp--;
                    }
                    else if (op == LabOpcodes.Neg) {
                        switch (sp)
                        {
                            case 1: ar = r0; ai = i0; break;
                            case 2: ar = r1; ai = i1; break;
                            case 3: ar = r2; ai = i2; break;
                            case 4: ar = r3; ai = i3; break;
                            case 5: ar = r4; ai = i4; break;
                            case 6: ar = r5; ai = i5; break;
                            case 7: ar = r6; ai = i6; break;
                            case 8: ar = r7; ai = i7; break;
                            case 9: ar = r8; ai = i8; break;
                            case 10: ar = r9; ai = i9; break;
                            case 11: ar = r10; ai = i10; break;
                            case 12: ar = r11; ai = i11; break;
                            case 13: ar = r12; ai = i12; break;
                            case 14: ar = r13; ai = i13; break;
                            case 15: ar = r14; ai = i14; break;
                            case 16: ar = r15; ai = i15; break;
                        }
                        vr = -ar; vi = -ai;
                        switch (sp)
                        {
                            case 1: r0 = vr; i0 = vi; break;
                            case 2: r1 = vr; i1 = vi; break;
                            case 3: r2 = vr; i2 = vi; break;
                            case 4: r3 = vr; i3 = vi; break;
                            case 5: r4 = vr; i4 = vi; break;
                            case 6: r5 = vr; i5 = vi; break;
                            case 7: r6 = vr; i6 = vi; break;
                            case 8: r7 = vr; i7 = vi; break;
                            case 9: r8 = vr; i8 = vi; break;
                            case 10: r9 = vr; i9 = vi; break;
                            case 11: r10 = vr; i10 = vi; break;
                            case 12: r11 = vr; i11 = vi; break;
                            case 13: r12 = vr; i12 = vi; break;
                            case 14: r13 = vr; i13 = vi; break;
                            case 15: r14 = vr; i14 = vi; break;
                            case 16: r15 = vr; i15 = vi; break;
                        }
                    }
                    else if (op == LabOpcodes.Pow) {
                        switch (sp)
                        {
                            case 1: ar = r0; ai = i0; break;
                            case 2: ar = r1; ai = i1; break;
                            case 3: ar = r2; ai = i2; break;
                            case 4: ar = r3; ai = i3; break;
                            case 5: ar = r4; ai = i4; break;
                            case 6: ar = r5; ai = i5; break;
                            case 7: ar = r6; ai = i6; break;
                            case 8: ar = r7; ai = i7; break;
                            case 9: ar = r8; ai = i8; break;
                            case 10: ar = r9; ai = i9; break;
                            case 11: ar = r10; ai = i10; break;
                            case 12: ar = r11; ai = i11; break;
                            case 13: ar = r12; ai = i12; break;
                            case 14: ar = r13; ai = i13; break;
                            case 15: ar = r14; ai = i14; break;
                            case 16: ar = r15; ai = i15; break;
                        }
                        if (arg == 0) { vr = 1; vi = 0; }
                        else {
                            int nn = arg; double baser = ar, basei = ai;
                            if (nn < 0) { double dd = baser * baser + basei * basei; baser /= dd; basei = -basei / dd; nn = -nn; }
                            double pr = 1, pj = 0;
                            while (nn > 0)
                            {
                                if ((nn & 1) == 1) { double tr = pr * baser - pj * basei; pj = pr * basei + pj * baser; pr = tr; }
                                nn >>= 1;
                                if (nn > 0) { double tr = baser * baser - basei * basei; basei = 2 * baser * basei; baser = tr; }
                            }
                            vr = pr; vi = pj;
                        }
                        switch (sp)
                        {
                            case 1: r0 = vr; i0 = vi; break;
                            case 2: r1 = vr; i1 = vi; break;
                            case 3: r2 = vr; i2 = vi; break;
                            case 4: r3 = vr; i3 = vi; break;
                            case 5: r4 = vr; i4 = vi; break;
                            case 6: r5 = vr; i5 = vi; break;
                            case 7: r6 = vr; i6 = vi; break;
                            case 8: r7 = vr; i7 = vi; break;
                            case 9: r8 = vr; i8 = vi; break;
                            case 10: r9 = vr; i9 = vi; break;
                            case 11: r10 = vr; i10 = vi; break;
                            case 12: r11 = vr; i11 = vi; break;
                            case 13: r12 = vr; i12 = vi; break;
                            case 14: r13 = vr; i13 = vi; break;
                            case 15: r14 = vr; i14 = vi; break;
                            case 16: r15 = vr; i15 = vi; break;
                        }
                    }
                    else if (op == LabOpcodes.Conj) {
                        switch (sp)
                        {
                            case 1: ar = r0; ai = i0; break;
                            case 2: ar = r1; ai = i1; break;
                            case 3: ar = r2; ai = i2; break;
                            case 4: ar = r3; ai = i3; break;
                            case 5: ar = r4; ai = i4; break;
                            case 6: ar = r5; ai = i5; break;
                            case 7: ar = r6; ai = i6; break;
                            case 8: ar = r7; ai = i7; break;
                            case 9: ar = r8; ai = i8; break;
                            case 10: ar = r9; ai = i9; break;
                            case 11: ar = r10; ai = i10; break;
                            case 12: ar = r11; ai = i11; break;
                            case 13: ar = r12; ai = i12; break;
                            case 14: ar = r13; ai = i13; break;
                            case 15: ar = r14; ai = i14; break;
                            case 16: ar = r15; ai = i15; break;
                        }
                        vr = ar; vi = -ai;
                        switch (sp)
                        {
                            case 1: r0 = vr; i0 = vi; break;
                            case 2: r1 = vr; i1 = vi; break;
                            case 3: r2 = vr; i2 = vi; break;
                            case 4: r3 = vr; i3 = vi; break;
                            case 5: r4 = vr; i4 = vi; break;
                            case 6: r5 = vr; i5 = vi; break;
                            case 7: r6 = vr; i6 = vi; break;
                            case 8: r7 = vr; i7 = vi; break;
                            case 9: r8 = vr; i8 = vi; break;
                            case 10: r9 = vr; i9 = vi; break;
                            case 11: r10 = vr; i10 = vi; break;
                            case 12: r11 = vr; i11 = vi; break;
                            case 13: r12 = vr; i12 = vi; break;
                            case 14: r13 = vr; i13 = vi; break;
                            case 15: r14 = vr; i14 = vi; break;
                            case 16: r15 = vr; i15 = vi; break;
                        }
                    }
                    else if (op == LabOpcodes.Fold) {
                        switch (sp)
                        {
                            case 1: ar = r0; ai = i0; break;
                            case 2: ar = r1; ai = i1; break;
                            case 3: ar = r2; ai = i2; break;
                            case 4: ar = r3; ai = i3; break;
                            case 5: ar = r4; ai = i4; break;
                            case 6: ar = r5; ai = i5; break;
                            case 7: ar = r6; ai = i6; break;
                            case 8: ar = r7; ai = i7; break;
                            case 9: ar = r8; ai = i8; break;
                            case 10: ar = r9; ai = i9; break;
                            case 11: ar = r10; ai = i10; break;
                            case 12: ar = r11; ai = i11; break;
                            case 13: ar = r12; ai = i12; break;
                            case 14: ar = r13; ai = i13; break;
                            case 15: ar = r14; ai = i14; break;
                            case 16: ar = r15; ai = i15; break;
                        }
                        vr = Hlsl.Abs(ar); vi = Hlsl.Abs(ai);
                        switch (sp)
                        {
                            case 1: r0 = vr; i0 = vi; break;
                            case 2: r1 = vr; i1 = vi; break;
                            case 3: r2 = vr; i2 = vi; break;
                            case 4: r3 = vr; i3 = vi; break;
                            case 5: r4 = vr; i4 = vi; break;
                            case 6: r5 = vr; i5 = vi; break;
                            case 7: r6 = vr; i6 = vi; break;
                            case 8: r7 = vr; i7 = vi; break;
                            case 9: r8 = vr; i8 = vi; break;
                            case 10: r9 = vr; i9 = vi; break;
                            case 11: r10 = vr; i10 = vi; break;
                            case 12: r11 = vr; i11 = vi; break;
                            case 13: r12 = vr; i12 = vi; break;
                            case 14: r13 = vr; i13 = vi; break;
                            case 15: r14 = vr; i14 = vi; break;
                            case 16: r15 = vr; i15 = vi; break;
                        }
                    }
            }
            zr = r0;
            zi = i0;
            double norm = zr * zr + zi * zi;
            if (!(norm <= 4.0))
            {
                pixel.Count = n;
                pixel.Smooth = norm < 1e38
                    ? n + 1 - Hlsl.Log2(0.5f * Hlsl.Log2((float)norm))
                    : n;
                break;
            }
        }
        pixels[y * width + x] = pixel;
    }
}

