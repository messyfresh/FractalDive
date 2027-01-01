using System.Globalization;
using FractalDive.Core;

// RendererCheck — Round 3 ladder verification for the PRODUCT renderer.
// Re-runs the Round 2 spike checker design (same center, same 600-sample
// grid, same System.Decimal direct-iteration oracle as
// spikes/Shared/Benchmark.cs) against FractalDive.Core's ComputeSharpRenderer
// at the ladder spans, plus two direct-tier views.
// Usage: RendererCheck [span ...]   (default: 3e-3 3e-6 3e-9 3e-12)
// Exit code: number of views with more than 1 mismatch.

const string CenterX = "-0.743643887037151";
const string CenterY = "0.131825904205330";
const int W = 1920, H = 1080, Cap = 1500;

static int Oracle(int x, int y, string cx, string cy, decimal span, int limit, int w = W, int h = H)
{
    decimal cr = decimal.Parse(cx, CultureInfo.InvariantCulture)
        + ((x + 0.5m) / w - 0.5m) * span;
    decimal ci = decimal.Parse(cy, CultureInfo.InvariantCulture)
        + (0.5m - (y + 0.5m) / h) * (span * h / w);
    decimal r = 0, i = 0;
    for (int n = 1; n <= limit; n++)
    {
        (r, i) = (r * r - i * i + cr, 2 * r * i + ci);
        if (r * r + i * i > 4) return n;
    }
    return limit;
}

var renderer = new ComputeSharpRenderer();
Console.WriteLine($"DEVICE={renderer.DeviceName} FP64={renderer.HasDoublePrecision}");

if (args is ["--row", var rcx, var rcy, var rspan, var rcap, var rrow, var rwS, var rhS])
{
    int rw = int.Parse(rwS, CultureInfo.InvariantCulture);
    int rh = int.Parse(rhS, CultureInfo.InvariantCulture);
    int rcapN = int.Parse(rcap, CultureInfo.InvariantCulture);
    int rrowN = int.Parse(rrow, CultureInfo.InvariantCulture);
    decimal rSpanDec = decimal.Parse(rspan, CultureInfo.InvariantCulture);
    var rRes = await renderer.RenderAsync(new RenderRequest(
        rcx, rcy, rspan, rw, rh, rcapN, RenderQuality.Final));
    Console.WriteLine($"ROW TIER={rRes.Stats.Tier} ROW={rrowN}");
    for (int x = 0; x < rw; x++)
    {
        int g = rRes.Counts[rrowN * rw + x];
        int o = Oracle(x, rrowN, rcx, rcy, rSpanDec, rcapN, rw, rh);
        if (g != o) Console.WriteLine($"x={x} gpu={g} oracle={o}");
    }
    Console.WriteLine("ROW-DONE");
    return 0;
}

if (args is ["--ascii", var acx, var acy, var aspan, var acap])
{
    // Debug: side-by-side ASCII maps, product renderer vs decimal oracle.
    const int aw = 96, ah = 54;
    int acapN = int.Parse(acap, CultureInfo.InvariantCulture);
    decimal aSpanDec = decimal.Parse(aspan, CultureInfo.InvariantCulture);
    var aRes = await renderer.RenderAsync(new RenderRequest(
        acx, acy, aspan, aw, ah, acapN, RenderQuality.Final));
    Console.WriteLine($"ASCII TIER={aRes.Stats.Tier}");
    const string glyphs = " .:-=+*#%@";
    for (int y = 0; y < ah; y++)
    {
        var gpuRow = new char[aw];
        var oraRow = new char[aw];
        for (int x = 0; x < aw; x++)
        {
            int g = aRes.Counts[y * aw + x];
            int o = Oracle(x, y, acx, acy, aSpanDec, acapN, aw, ah);
            gpuRow[x] = g >= acapN ? '@' : glyphs[Math.Min(glyphs.Length - 1, g * (glyphs.Length - 1) / 40)];
            oraRow[x] = o >= acapN ? '@' : glyphs[Math.Min(glyphs.Length - 1, o * (glyphs.Length - 1) / 40)];
        }
        Console.WriteLine(new string(gpuRow) + " | " + new string(oraRow));
    }
    return 0;
}

string[] spans = args.Length > 0
    ? args
    : ["0.003", "0.000003", "0.000000003", "0.000000000003"];

int badViews = 0;
foreach (string spanText in spans)
{
    decimal span = decimal.Parse(spanText, CultureInfo.InvariantCulture);
    var result = await renderer.RenderAsync(new RenderRequest(
        CenterX, CenterY, spanText, W, H, Cap, RenderQuality.Final));
    int samples = 0, escaped = 0, mismatches = 0;
    var details = new List<string>();
    for (int y = 27; y < H; y += 54)
    for (int x = 32; x < W; x += 64)
    {
        samples++;
        int expected = Oracle(x, y, CenterX, CenterY, span, Cap);
        int gpu = result.Counts[y * W + x];
        if (expected < Cap) escaped++;
        if (gpu != expected)
        {
            mismatches++;
            if (details.Count < 5)
                details.Add($"({x},{y}) gpu={gpu} oracle={expected}");
        }
    }
    Console.WriteLine(
        $"SPAN={spanText} TIER={result.Stats.Tier} MS={result.Stats.RenderMs:F1} " +
        $"ORBIT={result.Stats.OrbitLength} BITS={result.Stats.PrecisionBits} " +
        $"SAMPLES={samples} ESCAPED={escaped} MISMATCHES={mismatches}");
    foreach (string d in details) Console.WriteLine($"  MISMATCH {d}");
    if (mismatches > 1) badViews++;
}

// Direct-tier supplementary views (default framing + a shallow boundary view).
foreach (var (cx, cy, spanText, cap) in new[]
{
    ("-0.5", "0", "3.5", 256),
    ("-0.743643887037151", "0.131825904205330", "0.03", 768),
})
{
    decimal span = decimal.Parse(spanText, CultureInfo.InvariantCulture);
    var result = await renderer.RenderAsync(new RenderRequest(
        cx, cy, spanText, W, H, cap, RenderQuality.Final));
    int samples = 0, escaped = 0, mismatches = 0;
    for (int y = 27; y < H; y += 54)
    for (int x = 32; x < W; x += 64)
    {
        samples++;
        int expected = Oracle(x, y, cx, cy, span, cap);
        int gpu = result.Counts[y * W + x];
        if (expected < cap) escaped++;
        if (gpu != expected) mismatches++;
    }
    Console.WriteLine(
        $"DIRECT SPAN={spanText} CENTER=({cx},{cy}) TIER={result.Stats.Tier} " +
        $"MS={result.Stats.RenderMs:F1} SAMPLES={samples} ESCAPED={escaped} MISMATCHES={mismatches}");
    if (mismatches > 1) badViews++;
}

Console.WriteLine($"BAD_VIEWS={badViews}");
return badViews;
