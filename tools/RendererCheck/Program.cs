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

static void PrintViewStats(string label, RenderResult res, int capUsed, string paletteId)
{
    int n = res.Counts.Length;
    int interior = 0;
    var bands = new int[6];
    var bgra = Palettes.ColorizeToArray(res.Counts, res.Smooth, capUsed, paletteId);
    int black = 0, nearBlack = 0;
    var colors = new HashSet<int>();
    for (int i = 0; i < n; i++)
    {
        int c = res.Counts[i];
        if (c >= capUsed || res.Smooth[i] < 0f) interior++;
        if (c >= capUsed) bands[5]++;
        else if (c < 100) bands[0]++;
        else if (c < 400) bands[1]++;
        else if (c < 800) bands[2]++;
        else if (c < 1200) bands[3]++;
        else bands[4]++;
        int b = bgra[4 * i], g = bgra[4 * i + 1], r = bgra[4 * i + 2];
        colors.Add(b | (g << 8) | (r << 16));
        if (r == 0 && g == 0 && b == 0) black++;
        if (Math.Max(r, Math.Max(g, b)) <= 16) nearBlack++;
    }
    Console.WriteLine(
        $"STATS {label} tier={res.Stats.Tier} orbit={res.Stats.OrbitLength} " +
        $"bits={res.Stats.PrecisionBits} renderMs={res.Stats.RenderMs:F1} " +
        $"interiorFrac={interior / (double)n:F4} blackFrac={black / (double)n:F4} " +
        $"nearBlackFrac={nearBlack / (double)n:F4} distinctColors={colors.Count} " +
        $"bands=[{string.Join(",", bands.Select(v => (v / (double)n).ToString("F4")))}]");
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

if (args is ["--ladder"] or ["--ladder", _])
{
    var rungs = new (string Zoom, string Span)[]
    {
        ("1", "3.5"), ("1e6", "3.5e-6"), ("1e14", "3.5e-14"),
        ("1e20", "3.5e-20"), ("1e50", "3.5e-50"), ("1e100", "3.5e-100"),
    };
    if (args.Length == 2)
    {
        var labels = args[1].Split(',', StringSplitOptions.TrimEntries);
        foreach (string label in labels)
        {
            if (rungs.Any(rung => rung.Zoom == label)) continue;
            Console.Error.WriteLine($"Unknown ladder zoom label '{label}'.");
            return 2;
        }
        rungs = rungs.Where(rung => labels.Contains(rung.Zoom)).ToArray();
    }
    int badRungs = 0;
    foreach (var (zoomLabel, spanText) in rungs)
    {
        double zoom = double.Parse(zoomLabel, CultureInfo.InvariantCulture);
        int cap = IterationPolicy.CapForZoom(zoom);
        var preview = await renderer.RenderAsync(new RenderRequest(
            CenterX, CenterY, spanText, W, H, Math.Min(cap, 400), RenderQuality.Preview));
        var final = await renderer.RenderAsync(new RenderRequest(
            CenterX, CenterY, spanText, W, H, cap, RenderQuality.Final));
        int bits = ReferenceOrbit.PrecisionBitsForSpan(spanText, W) + 128;
        int samples = 0, escaped = 0, mismatches = 0;
        var details = new List<string>();
        for (int y = 27; y < H; y += 54)
        for (int x = 32; x < W; x += 64)
        {
            samples++;
            int expected = FractalOracle.EscapeCountForPixel(
                "mandelbrot", CenterX, CenterY, spanText, x, y, W, H, cap, bits);
            int gpu = final.Counts[y * W + x];
            if (expected < cap) escaped++;
            if (gpu != expected)
            {
                mismatches++;
                if (details.Count < 5)
                    details.Add($"  MISMATCH ({x},{y}) gpu={gpu} oracle={expected}");
            }
        }
        Console.WriteLine(
            $"RUNG zoom={zoomLabel} span={spanText} cap={cap} " +
            $"previewTier={preview.Stats.Tier} previewMs={preview.Stats.RenderMs:F1} " +
            $"finalTier={final.Stats.Tier} finalMs={final.Stats.RenderMs:F1} " +
            $"samples={samples} escaped={escaped} mismatches={mismatches}");
        foreach (string d in details) Console.WriteLine(d);
        if (mismatches > 1) badRungs++;
    }
    Console.WriteLine($"LADDER-DONE badRungs={badRungs}");
    return badRungs;
}

if (args is ["--sanity"])
{
    string leftCenter = "-2." + new string('0', 102) + "1";
    string rightCenter = "-1." + new string('9', 103);
    bool allOk = true;
    foreach (var (side, center, expected) in new[]
    {
        ("left", leftCenter, 1),
        ("right", rightCenter, 500),
    })
    {
        var result = await renderer.RenderAsync(new RenderRequest(
            center, "0", "1e-110", 1, 1, 500, RenderQuality.Final));
        int count = result.Counts[0];
        bool ok = count == expected;
        if (!ok) allOk = false;
        Console.WriteLine(
            $"SANITY-POINT side={side} tier={result.Stats.Tier} count={count} " +
            $"expected={expected} ok={(ok ? "true" : "false")}");
    }

    const int sw = 96, sh = 54, scap = 2000;
    const string sspan = "1e-103";
    var split = await renderer.RenderAsync(new RenderRequest(
        "-2", "0", sspan, sw, sh, scap, RenderQuality.Final));
    int sbits = ReferenceOrbit.PrecisionBitsForSpan(sspan, sw) + 128;
    int mismatches = 0, count1 = 0, interior = 0, samples = 0;
    for (int y = 0; y < sh; y++)
    for (int x = 0; x < sw; x++)
    {
        samples++;
        int gpu = split.Counts[y * sw + x];
        int expected = FractalOracle.EscapeCountForPixel(
            "mandelbrot", "-2", "0", sspan, x, y, sw, sh, scap, sbits);
        if (gpu != expected) mismatches++;
        if (gpu == 1) count1++;
        if (gpu == scap) interior++;
    }
    if (mismatches != 0) allOk = false;
    Console.WriteLine(
        $"SANITY-SPLIT tier={split.Stats.Tier} ms={split.Stats.RenderMs:F1} " +
        $"mismatches={mismatches} count1={count1} interior={interior} samples={samples}");
    Console.WriteLine($"SANITY-DONE ok={(allOk ? "true" : "false")}");
    return allOk ? 0 : 1;
}

if (args is ["--family", var familyId])
{
    if (!Fractals.IsKnown(familyId))
    {
        Console.WriteLine($"Unknown family: {familyId}");
        return 2;
    }
    var def = Fractals.Get(familyId);
    const int fw = 480, fh = 270;
    const string stage1Span = "0.003";
    const int stage1Cap = 512;
    var s1 = await renderer.RenderAsync(new RenderRequest(
        def.DefaultCenterX, def.DefaultCenterY, stage1Span,
        fw, fh, stage1Cap, RenderQuality.Final, def.Id));
    int s1mismatches = 0;
    for (int y = 13; y < fh; y += 27)
    for (int x = 16; x < fw; x += 32)
    {
        int expected = FractalOracle.EscapeCountForPixel(
            def.Id, def.DefaultCenterX, def.DefaultCenterY, stage1Span,
            x, y, fw, fh, stage1Cap, 256);
        if (s1.Counts[y * fw + x] != expected) s1mismatches++;
    }

    int bx = -1, by = -1;
    string boundarySpan = stage1Span;
    int[]? boundaryCounts = null;
    for (int y = 0; y < fh && bx < 0; y += 4)
    for (int x = 0; x < fw; x += 4)
    {
        int c = s1.Counts[y * fw + x];
        if (c < 10 || c >= stage1Cap) continue;
        bool boundary = false;
        if (x + 1 < fw)
        {
            int r = s1.Counts[y * fw + x + 1];
            if (r == stage1Cap || Math.Abs(r - c) >= 100) boundary = true;
        }
        if (!boundary && y + 1 < fh)
        {
            int b = s1.Counts[(y + 1) * fw + x];
            if (b == stage1Cap || Math.Abs(b - c) >= 100) boundary = true;
        }
        if (boundary) { bx = x; by = y; break; }
    }
    if (bx < 0)
    {
        // The default centers sit inside their sets, so a 0.003-span frame can
        // be entirely interior. Fall back to the family's default framing for
        // the boundary-pixel search so the deep stage still gets a real anchor.
        var fallback = await renderer.RenderAsync(new RenderRequest(
            def.DefaultCenterX, def.DefaultCenterY, def.DefaultSpan,
            fw, fh, stage1Cap, RenderQuality.Final, def.Id));
        boundaryCounts = fallback.Counts;
        boundarySpan = def.DefaultSpan;
        for (int y = 0; y < fh && bx < 0; y += 4)
        for (int x = 0; x < fw; x += 4)
        {
            int c = boundaryCounts[y * fw + x];
            if (c < 10 || c >= stage1Cap) continue;
            bool boundary = false;
            if (x + 1 < fw)
            {
                int r = boundaryCounts[y * fw + x + 1];
                if (r == stage1Cap || Math.Abs(r - c) >= 100) boundary = true;
            }
            if (!boundary && y + 1 < fh)
            {
                int b = boundaryCounts[(y + 1) * fw + x];
                if (b == stage1Cap || Math.Abs(b - c) >= 100) boundary = true;
            }
            if (boundary) { bx = x; by = y; break; }
        }
    }

    string cxStr = "none", cyStr = "none";
    string s2tier = "none";
    double s2ms = 0;
    int s2mismatches = 0;
    if (bx >= 0)
    {
        var (cxF, cyF) = FractalOracle.PixelParameter(
            def.DefaultCenterX, def.DefaultCenterY, boundarySpan, bx, by, fw, fh, 256);
        cxStr = cxF.ToDecimalString(40);
        cyStr = cyF.ToDecimalString(40);
        const string stage2Span = "1e-9";
        const int stage2Cap = 1000;
        var s2 = await renderer.RenderAsync(new RenderRequest(
            cxStr, cyStr, stage2Span, fw, fh, stage2Cap, RenderQuality.Final, def.Id));
        s2tier = s2.Stats.Tier;
        s2ms = s2.Stats.RenderMs;
        int s2bits = ReferenceOrbit.PrecisionBitsForSpan(stage2Span, fw) + 128;
        for (int y = 13; y < fh; y += 27)
        for (int x = 16; x < fw; x += 32)
        {
            int expected = FractalOracle.EscapeCountForPixel(
                def.Id, cxStr, cyStr, stage2Span, x, y, fw, fh, stage2Cap, s2bits);
            if (s2.Counts[y * fw + x] != expected) s2mismatches++;
        }
    }

    Console.WriteLine(
        $"FAMILY {def.Id} stage1 tier={s1.Stats.Tier} ms={s1.Stats.RenderMs:F1} " +
        $"samples=150 mismatches={s1mismatches} boundary=({cxStr}, {cyStr})");
    Console.WriteLine(
        $"FAMILY {def.Id} stage2 tier={s2tier} ms={s2ms:F1} " +
        $"samples=150 mismatches={s2mismatches}");
    bool bad = bx < 0 || s1mismatches > 1 || s2mismatches > 1;
    Console.WriteLine($"FAMILY-DONE {def.Id} bad={(bad ? 1 : 0)}");
    return bad ? 1 : 0;
}

if (args is ["--family-defaults"])
{
    const int dw = 480, dh = 270, dcap = 256;
    foreach (var def in Fractals.All)
    {
        var res = await renderer.RenderAsync(new RenderRequest(
            def.DefaultCenterX, def.DefaultCenterY, def.DefaultSpan,
            dw, dh, dcap, RenderQuality.Final, def.Id));
        int total = dw * dh;
        int interior = 0;
        var distinct = new HashSet<int>();
        for (int i = 0; i < total; i++)
        {
            int c = res.Counts[i];
            distinct.Add(c);
            if (c == dcap) interior++;
        }
        int escaped = total - interior;
        double interiorPct = 100.0 * interior / total;
        double escapedPct = 100.0 * escaped / total;
        Console.WriteLine(
            $"DEFAULT {def.Id} tier={res.Stats.Tier} ms={res.Stats.RenderMs:F1} " +
            $"distinctCounts={distinct.Count} interiorPct={interiorPct:F2} " +
            $"escapedPct={escapedPct:F2}");
    }
    Console.WriteLine("DEFAULTS-DONE");
    return 0;
}

if (args is ["--offset", var ocx, var ocy, var ospan, var odx, var ody])
{
    // Print the center reached by offsetting a view by (dx, dy) spans (BigFloat).
    const int obits = 512;
    var bcx = BigFloat.Parse(ocx, obits);
    var bcy = BigFloat.Parse(ocy, obits);
    var bsp = BigFloat.Parse(ospan, obits);
    int dx = int.Parse(odx, CultureInfo.InvariantCulture);
    int dy = int.Parse(ody, CultureInfo.InvariantCulture);
    var nx = bcx + bsp * BigFloat.FromInt(dx, obits);
    var ny = bcy + bsp * BigFloat.FromInt(dy, obits);
    Console.WriteLine($"CENTERX={nx.ToDecimalString(120)}");
    Console.WriteLine($"CENTERY={ny.ToDecimalString(120)}");
    return 0;
}

if (args is ["--viewstats", var vcx, var vcy, var vspan, var vpal, var vwS, var vhS, var vstepS])
{
    // Round 9 diagnosis mode: full-frame palette stats for the product
    // renderer's Final and (app-shaped) Preview of one exact view, plus
    // BigFloat-oracle sample grids compared against both.
    int vw = int.Parse(vwS, CultureInfo.InvariantCulture);
    int vh = int.Parse(vhS, CultureInfo.InvariantCulture);
    int vstep = int.Parse(vstepS, CultureInfo.InvariantCulture);
    double zoom = 3.5 / double.Parse(vspan, CultureInfo.InvariantCulture);
    int cap = IterationPolicy.CapForZoom(zoom);
    Console.WriteLine($"VIEW span={vspan} zoom={zoom:G6} cap={cap} size={vw}x{vh} palette={vpal}");

    var swF = System.Diagnostics.Stopwatch.StartNew();
    var fin = await renderer.RenderAsync(new RenderRequest(
        vcx, vcy, vspan, vw, vh, cap, RenderQuality.Final));
    swF.Stop();
    int pw = Math.Max(160, vw / 3), ph = Math.Max(90, vh / 3);
    int pcap = Math.Min(cap, 400);
    var swP = System.Diagnostics.Stopwatch.StartNew();
    var prev = await renderer.RenderAsync(new RenderRequest(
        vcx, vcy, vspan, pw, ph, pcap, RenderQuality.Preview));
    swP.Stop();
    PrintViewStats("FINAL", fin, cap, vpal);
    PrintViewStats("PREVIEW", prev, pcap, vpal);
    Console.WriteLine(
        $"TIMING finalWallMs={swF.Elapsed.TotalMilliseconds:F0} " +
        $"previewWallMs={swP.Elapsed.TotalMilliseconds:F0} previewSize={pw}x{ph} previewCap={pcap}");

    int bits = ReferenceOrbit.PrecisionBitsForSpan(vspan, vw) + 128;
    int centerCount = FractalOracle.EscapeCount("mandelbrot",
        BigFloat.Parse(vcx, bits), BigFloat.Parse(vcy, bits), cap);
    Console.WriteLine($"CENTER oracleCount={centerCount} (cap {cap}; == cap means interior)");
    {
        // The renderer's own reference orbit (its precision, its bailout):
        // how long is it, and how far out is its last point?
        int rbits = ReferenceOrbit.PrecisionBitsForSpan(vspan, vw);
        double[] rOrbit = ReferenceOrbit.Compute(vcx, vcy, cap, rbits, out int rPoints);
        double lzRe = rOrbit[2 * (rPoints - 1)], lzIm = rOrbit[2 * (rPoints - 1) + 1];
        double absLast = Math.Sqrt(lzRe * lzRe + lzIm * lzIm);
        Console.WriteLine(
            $"REF points={rPoints} last={rPoints - 1} absZLast={absLast:G6} bits={rbits}");
    }

    // Oracle grid vs the Final frame.
    var samples = new List<(int X, int Y)>();
    for (int y = vstep / 2; y < vh; y += vstep)
    for (int x = vstep / 2; x < vw; x += vstep)
        samples.Add((x, y));
    var oCounts = new int[samples.Count];
    var swO = System.Diagnostics.Stopwatch.StartNew();
    Parallel.For(0, samples.Count, idx =>
    {
        var (x, y) = samples[idx];
        oCounts[idx] = FractalOracle.EscapeCountForPixel(
            "mandelbrot", vcx, vcy, vspan, x, y, vw, vh, cap, bits);
    });
    swO.Stop();
    int oInt = 0, oIntAtPcap = 0, exact = 0, off1 = 0, offMore = 0,
        gpuFalseInterior = 0, gpuFalseEscape = 0, maxDelta = 0;
    int refLast = fin.Stats.OrbitLength - 1;
    int fiAboveRef = 0, fiAtOrBelowRef = 0, fiMinOc = int.MaxValue, fiMaxOc = int.MinValue;
    var oBands = new int[6];
    for (int idx = 0; idx < samples.Count; idx++)
    {
        var (x, y) = samples[idx];
        int oc = oCounts[idx];
        int gi = y * vw + x;
        int gc = fin.Counts[gi];
        bool oInterior = oc >= cap;
        bool gInterior = gc >= cap || fin.Smooth[gi] < 0f;
        if (oInterior) oInt++;
        if (oc > pcap) oIntAtPcap++;
        if (oc >= cap) oBands[5]++;
        else if (oc < 100) oBands[0]++;
        else if (oc < 400) oBands[1]++;
        else if (oc < 800) oBands[2]++;
        else if (oc < 1200) oBands[3]++;
        else oBands[4]++;
        if (gInterior && !oInterior)
        {
            gpuFalseInterior++;
            if (oc > refLast) fiAboveRef++; else fiAtOrBelowRef++;
            if (oc < fiMinOc) fiMinOc = oc;
            if (oc > fiMaxOc) fiMaxOc = oc;
        }
        else if (!gInterior && oInterior) gpuFalseEscape++;
        else if (!gInterior && !oInterior)
        {
            int d = Math.Abs(gc - oc);
            if (d == 0) exact++;
            else if (d == 1) off1++;
            else { offMore++; if (d > maxDelta) maxDelta = d; }
        }
    }
    Console.WriteLine(
        $"ORACLE-FINAL samples={samples.Count} bits={bits} ms={swO.Elapsed.TotalMilliseconds:F0} " +
        $"interiorFrac={oInt / (double)samples.Count:F4} interiorAt{pcap}Frac={oIntAtPcap / (double)samples.Count:F4} " +
        $"bands=[{string.Join(",", oBands.Select(v => (v / (double)samples.Count).ToString("F4")))}] " +
        $"exact={exact} offBy1={off1} offByMore={offMore} maxDelta={maxDelta} " +
        $"gpuFalseInterior={gpuFalseInterior} gpuFalseEscape={gpuFalseEscape} " +
        $"falseInteriorOracleCountRange=[{(gpuFalseInterior > 0 ? fiMinOc.ToString() : "-")},{(gpuFalseInterior > 0 ? fiMaxOc.ToString() : "-")}] " +
        $"falseInteriorAboveRefLast={fiAboveRef} falseInteriorAtOrBelowRefLast={fiAtOrBelowRef} refLast={refLast}");

    // Oracle grid vs the Preview frame (preview-resolution pixel centers).
    const int pstep = 8;
    int pbits = ReferenceOrbit.PrecisionBitsForSpan(vspan, pw) + 128;
    var pSamples = new List<(int X, int Y)>();
    for (int y = pstep / 2; y < ph; y += pstep)
    for (int x = pstep / 2; x < pw; x += pstep)
        pSamples.Add((x, y));
    var poCounts = new int[pSamples.Count];
    Parallel.For(0, pSamples.Count, idx =>
    {
        var (x, y) = pSamples[idx];
        poCounts[idx] = FractalOracle.EscapeCountForPixel(
            "mandelbrot", vcx, vcy, vspan, x, y, pw, ph, cap, pbits);
    });
    int poInt = 0, pExact = 0, pOff1 = 0, pOffMore = 0,
        gpuFalseBlack = 0, gpuFalseColor = 0, pMaxDelta = 0;
    for (int idx = 0; idx < pSamples.Count; idx++)
    {
        var (x, y) = pSamples[idx];
        int oc = poCounts[idx];
        int gi = y * pw + x;
        int gc = prev.Counts[gi];
        bool oInterior = oc > pcap;
        bool gInterior = gc >= pcap || prev.Smooth[gi] < 0f;
        if (oInterior) poInt++;
        if (gInterior && !oInterior) gpuFalseBlack++;
        else if (!gInterior && oInterior) gpuFalseColor++;
        else if (!gInterior && !oInterior)
        {
            int d = Math.Abs(gc - oc);
            if (d == 0) pExact++;
            else if (d == 1) pOff1++;
            else { pOffMore++; if (d > pMaxDelta) pMaxDelta = d; }
        }
    }
    Console.WriteLine(
        $"ORACLE-PREVIEW samples={pSamples.Count} bits={pbits} " +
        $"oracleInteriorAt{pcap}Frac={poInt / (double)pSamples.Count:F4} " +
        $"exact={pExact} offBy1={pOff1} offByMore={pOffMore} maxDelta={pMaxDelta} " +
        $"gpuFalseBlack={gpuFalseBlack} gpuFalseColor={gpuFalseColor}");
    Console.WriteLine("VIEWSTATS-DONE");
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
